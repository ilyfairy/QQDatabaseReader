using System.Buffers;
using System.Text;
using QQDatabaseReader;
using SQLitePCL;
using WeComDatabase.Core.Models;

namespace WeComDatabase.Core;

/// <summary>
/// 消息搜索：先在 SQLite 里对 content 原始字节做子串预筛，再解码候选消息、按显示的正文确认。
/// 系统提示的文字由成员名拼出，原始字节里没有，所以这些类型总是作为候选。
/// </summary>
public sealed partial class WeComMessageReader
{
    private const string SearchFunction = "wecom_contains";
    private const string SystemTypes = "503, 1002, 1022, 1043, 1073";
    private const int SearchBatchSize = 64;

    /// <summary>一个关键词的候选消息 (按时间降序) 和已确认的结果，快照变化时作废。</summary>
    private sealed record SearchCache(string Keyword, Header[] Candidates, Dictionary<long, bool> Matched);

    private SearchCache? _searchCache;

    private static void RegisterSearchFunction(RawDatabase database)
    {
        raw.sqlite3_create_function(database.Database, SearchFunction, 2, raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC, null, ContainsBytes);
    }

    /// <summary>wecom_contains(blob, pattern)：pattern 已按 ASCII 转为小写，内容同样折叠后比较。</summary>
    private static void ContainsBytes(sqlite3_context context, object userData, sqlite3_value[] args)
    {
        var content = raw.sqlite3_value_blob(args[0]);
        var pattern = raw.sqlite3_value_blob(args[1]);
        if (pattern.IsEmpty || content.Length < pattern.Length)
        {
            raw.sqlite3_result_int(context, pattern.IsEmpty ? 1 : 0);
            return;
        }
        if (content.IndexOf(pattern) >= 0)
        {
            raw.sqlite3_result_int(context, 1);
            return;
        }
        if (!pattern.ContainsAnyInRange((byte)'a', (byte)'z'))
        {
            raw.sqlite3_result_int(context, 0);
            return;
        }
        var folded = ArrayPool<byte>.Shared.Rent(content.Length);
        try
        {
            for (var index = 0; index < content.Length; index++)
                folded[index] = content[index] is >= (byte)'A' and <= (byte)'Z' ? (byte)(content[index] | 0x20) : content[index];
            raw.sqlite3_result_int(context, folded.AsSpan(0, content.Length).IndexOf(pattern) >= 0 ? 1 : 0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(folded);
        }
    }

    /// <summary>
    /// 一页搜索结果，按时间从新到旧。<paramref name="maxScanRows"/> 限制这一页最多检查的候选数，
    /// 达到上限时返回已找到的结果和继续的游标。
    /// </summary>
    public WeComSearchPage SearchMessages(string keyword, IReadOnlyCollection<long>? roomIds, int pageSize, WeComMessageCursor? cursor = null,
        int maxScanRows = 5000, CancellationToken cancellationToken = default)
    {
        keyword = keyword.Trim();
        if (keyword.Length == 0 || pageSize <= 0)
            return new([], null);
        return Run(() =>
        {
            var cache = Candidates(keyword, cancellationToken);
            var candidates = Filter(cache, roomIds, cursor).ToArray();
            var matches = new List<WeComMessage>();
            var scanned = 0;
            foreach (var batch in candidates.Chunk(SearchBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Verify(cache, batch, cancellationToken);
                var found = batch.Where(header => cache.Matched[header.Id]).Take(pageSize - matches.Count).ToArray();
                matches.AddRange(ReadMessages(found, cancellationToken));
                scanned += batch.Length;
                if (matches.Count >= pageSize || scanned >= maxScanRows)
                {
                    // 从本页最后检查到的位置继续，跳过的候选之后会再检查。
                    var last = matches.Count >= pageSize ? found[^1] : batch[^1];
                    var remaining = candidates.AsSpan(Array.IndexOf(candidates, last) + 1);
                    return new WeComSearchPage(matches, remaining.IsEmpty ? null : new WeComMessageCursor(last.Sent, last.Id));
                }
            }
            return new WeComSearchPage(matches, null);
        });
    }

    private SearchCache Candidates(string keyword, CancellationToken cancellationToken)
    {
        if (_searchCache is { } cached && cached.Keyword == keyword)
            return cached;
        // @成员在原始数据里只存名字，不带 @；只搜 @ 时无法预筛，所有消息都是候选。
        var pattern = Encoding.UTF8.GetBytes(keyword.Replace("@", ""));
        for (var index = 0; index < pattern.Length; index++)
            if (pattern[index] is >= (byte)'A' and <= (byte)'Z')
                pattern[index] |= 0x20;
        var ids = new List<Header>();
        using (var command = Command(""))
        {
            command.CommandText = $"SELECT rowid FROM message_table WHERE {SearchFunction}(content, {Bind(command, pattern)}) OR content_type IN ({SystemTypes})";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_headers.TryGetValue(rows.GetInt64(0), out var header))
                    ids.Add(header);
            }
        }
        // 语音转写存在 msg_voice2text 里，不在 content 中。
        foreach (var (rowId, transcript) in _voiceText)
            if (transcript.Contains(keyword, StringComparison.OrdinalIgnoreCase) && _headers.TryGetValue(rowId, out var voice))
                ids.Add(voice);
        var candidates = ids.Distinct().OrderByDescending(static header => header.Order).ToArray();
        return _searchCache = new SearchCache(keyword, candidates, new Dictionary<long, bool>());
    }

    private static IEnumerable<Header> Filter(SearchCache cache, IReadOnlyCollection<long>? roomIds, WeComMessageCursor? cursor)
    {
        var rooms = roomIds is { Count: > 0 } ? roomIds.ToHashSet() : null;
        var before = cursor is { } value ? (value.SendTime, value.RowId) : (long.MaxValue, long.MaxValue);
        return cache.Candidates.Where(header => header.Order.CompareTo(before) < 0 && (rooms is null || rooms.Contains(header.Room)));
    }

    private void Verify(SearchCache cache, IReadOnlyList<Header> headers, CancellationToken cancellationToken)
    {
        var pending = headers.Where(header => !cache.Matched.ContainsKey(header.Id)).ToArray();
        if (pending.Length == 0)
            return;
        var messages = ReadMessages(pending, cancellationToken).ToDictionary(static message => message.RowId);
        foreach (var header in pending)
            cache.Matched[header.Id] = messages.TryGetValue(header.Id, out var message) &&
                SearchText(message.Parts).Contains(cache.Keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>参与搜索的显示文字：正文、@成员、文件名、卡片和聊天记录内容；不含发送者名字。</summary>
    private static string SearchText(IEnumerable<WeComMessagePart> parts)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            text.Append(part.Text).Append('\n');
            if (part.Card is { } card)
                text.Append(card.Description).Append('\n');
            if (part.Forward is { } forward)
                foreach (var item in forward.Items)
                    text.Append(SearchText(item.Parts));
        }
        return text.ToString();
    }
}
