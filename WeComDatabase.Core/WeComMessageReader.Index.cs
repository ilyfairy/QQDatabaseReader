using System.Buffers.Binary;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using WeComDatabase.Core.Models;

namespace WeComDatabase.Core;

/// <summary>message_table 的行号、会话、发送者和时间常驻内存，翻页和筛选不必扫表；正文按需查询。</summary>
public sealed partial class WeComMessageReader
{
    private sealed record Header(long Id, long Sender, long Room, long Sent, int Type, string ClientId)
    {
        internal (long, long) Order => (Sent, Id);
    }

    private bool _hasClientId;

    // 旧版表结构没有 client_id，这时引用消息无法定位到原消息，只显示引用内容。
    private string HeaderProjection => "SELECT rowid, sender_id, conversation_id, send_time, content_type, " + (_hasClientId ? "client_id" : "NULL") +
        " FROM message_table WHERE conversation_id IS NOT NULL";

    private readonly Dictionary<long, Header> _headers = new();
    private readonly Dictionary<long, string> _rooms = new();
    private readonly Dictionary<string, long> _roomIds = new(StringComparer.Ordinal);
    private readonly Dictionary<long, SortedList<(long, long), Header>> _timelines = new();
    private readonly Dictionary<long, Dictionary<string, List<long>>> _clients = new();
    private readonly Dictionary<long, uint> _senderIds = new();
    private readonly Dictionary<uint, long> _originalSenders = new();

    private void BuildIndex()
    {
        using (var columns = Command("SELECT 1 FROM pragma_table_info('message_table') WHERE name = 'client_id'"))
            _hasClientId = columns.ExecuteScalar() is not null;
        var headers = ReadHeaders(null);
        foreach (var header in headers.OrderBy(static header => header.Order))
            AddHeader(header);
        foreach (var sender in _headers.Values.Select(static header => header.Sender).Distinct().Order())
            SenderIndex(sender);
    }

    private void ClearIndex()
    {
        _headers.Clear();
        _rooms.Clear();
        _roomIds.Clear();
        _timelines.Clear();
        _clients.Clear();
        lock (_senderGate)
        {
            _senderIds.Clear();
            _originalSenders.Clear();
        }
    }

    /// <summary>读指定行 (null 表示全表) 的索引字段；新出现的会话在这里分配编号。</summary>
    private List<Header> ReadHeaders(IReadOnlyCollection<long>? rowIds)
    {
        var result = new List<Header>();
        var batches = rowIds is null ? [null] : rowIds.Chunk(500).Select(static batch => (long[]?)batch);
        foreach (var batch in batches)
        {
            using var command = Command(HeaderProjection);
            if (batch is not null)
                command.CommandText += " AND rowid IN (" + string.Join(',', batch.Select(id => Bind(command, id))) + ")";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                var conversation = rows.GetString(2);
                var sent = rows.IsDBNull(3) ? 0 : rows.GetInt64(3);
                result.Add(new Header(rows.GetInt64(0), rows.IsDBNull(1) ? 0 : rows.GetInt64(1), RoomId(conversation),
                    sent > 10_000_000_000 ? sent / 1000 : sent, rows.IsDBNull(4) ? 0 : rows.GetInt32(4), rows.IsDBNull(5) ? "" : Convert.ToString(rows.GetValue(5)) ?? ""));
            }
        }
        return result;
    }

    private long RoomId(string conversation)
    {
        if (_roomIds.TryGetValue(conversation, out var room))
            return room;
        room = StableRoomId(conversation);
        // 两个会话编号散列到同一个数字时顺延，保证同一次打开中唯一。
        while (_rooms.ContainsKey(room))
            room = room < 0 ? room - 1 : room + 1;
        _rooms.Add(room, conversation);
        _roomIds.Add(conversation, room);
        _timelines.Add(room, new());
        _clients.Add(room, new(StringComparer.Ordinal));
        return room;
    }

    /// <summary>由账号和会话编号散列出的编号，重新打开后不变 (极少数散列冲突时顺延)；群聊为负数。</summary>
    private long StableRoomId(string conversation)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(AccountDirectory) + "|" + conversation));
        var id = Math.Max(1, BinaryPrimitives.ReadInt64LittleEndian(hash) & long.MaxValue);
        return conversation.StartsWith("R:", StringComparison.Ordinal) ? -id : id;
    }

    private void AddHeader(Header header)
    {
        _headers[header.Id] = header;
        _timelines[header.Room][header.Order] = header;
        if (header.ClientId.Length == 0)
            return;
        var clients = _clients[header.Room];
        if (!clients.TryGetValue(header.ClientId, out var ids))
            clients[header.ClientId] = ids = [];
        ids.Add(header.Id);
    }

    private void RemoveHeader(long id)
    {
        if (!_headers.Remove(id, out var header))
            return;
        _timelines[header.Room].Remove(header.Order);
        if (header.ClientId.Length > 0 && _clients[header.Room].TryGetValue(header.ClientId, out var ids))
        {
            ids.Remove(id);
            if (ids.Count == 0)
                _clients[header.Room].Remove(header.ClientId);
        }
    }

    private static int Bound(IList<(long, long)> keys, (long, long) value, bool after)
    {
        var low = 0;
        var high = keys.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            var comparison = keys[middle].CompareTo(value);
            if (comparison < 0 || after && comparison == 0)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    /// <summary>
    /// 一个会话中按时间排列的消息头。<paramref name="after"/> 是游标：降序时取它之前的，升序时取它之后的。
    /// </summary>
    private IReadOnlyList<Header> SelectHeaders(long room, int limit, bool descending, WeComMessageFilter? filter, WeComMessageCursor? after)
    {
        if (limit <= 0 || !_timelines.TryGetValue(room, out var timeline))
            return [];
        var keys = timeline.Keys;
        var position = after is { } cursor
            ? descending ? Bound(keys, (cursor.SendTime, cursor.RowId), after: false) - 1 : Bound(keys, (cursor.SendTime, cursor.RowId), after: true)
            : descending ? timeline.Count - 1 : 0;
        var senders = filter?.SenderIds is { Count: > 0 } ids ? ids.ToHashSet() : null;
        var days = filter?.DayStartTimes is { Count: > 0 } starts ? starts.ToHashSet() : null;
        var result = new List<Header>();
        for (var index = position; index >= 0 && index < timeline.Count && result.Count < limit; index += descending ? -1 : 1)
        {
            var header = timeline.Values[index];
            if (filter is not null &&
                (filter.StartTime is { } start && header.Sent < start ||
                 filter.EndTimeExclusive is { } end && header.Sent >= end ||
                 senders is not null && !senders.Contains(header.Sender) ||
                 days is not null && !days.Contains(LocalDayStart(header.Sent))))
                continue;
            result.Add(header);
        }
        return result;
    }
}
