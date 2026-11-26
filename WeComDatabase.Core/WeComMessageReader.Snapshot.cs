using System.Data.Common;
using WeComDatabase.Core.Services.Crypto;

namespace WeComDatabase.Core;

/// <summary>换到新的快照：只重读新写入的页面，按记录哈希找出增删改过的行，再更新内存索引。</summary>
public sealed partial class WeComMessageReader
{
    // 变化的行太多时 (例如 WAL 轮换后全量比较) 直接重读全表的索引字段。
    private const int FullReloadThreshold = 20_000;
    private static readonly string[] MetadataFiles = ["user.db", "session.db", "company.db", "avatar_store_v3.db"];

    private readonly HashSet<long> _changedRooms = new();
    private (long, DateTime)[] _metadataStamps = [];

    /// <summary>读取企业微信新的写入，返回内容或名称变化过的会话，包括新出现和已经没有消息的会话。</summary>
    public IReadOnlySet<long> Refresh()
    {
        lock (_gate)
        {
            if (!MetadataStamps().SequenceEqual(_metadataStamps) && LoadMetadata())
            {
                _decoded.Clear();
                _decodedOrder.Clear();
                _changedRooms.UnionWith(_rooms.Keys);
            }
            if (CurrentSnapshot.Source.HasChanges() || !CurrentSnapshot.Source.IsCurrent())
                UpdateSnapshot();
            // 出错时变化留在 _changedRooms 里，下次刷新再报告。
            if (_changedRooms.Count > 0)
                Run(() => UpdateConversations(_changedRooms));
            var changed = _changedRooms.ToHashSet();
            _changedRooms.Clear();
            return changed;
        }
    }

    private (long, DateTime)[] MetadataStamps()
    {
        var directory = Path.GetDirectoryName(DatabaseFilePath)!;
        return MetadataFiles.SelectMany(name => new[] { name, name + "-wal" }).Select(name => new FileInfo(Path.Combine(directory, name)))
            .Select(static file => file.Exists ? (file.Length, file.LastWriteTimeUtc) : (-1L, default)).ToArray();
    }

    private void UpdateSnapshot()
    {
        for (var attempt = 1; ; attempt++)
        {
            var previous = CurrentSnapshot;
            var next = OpenSnapshot(previous, out var changedRows);
            _snapshot = next;
            try
            {
                var full = changedRows.Count > FullReloadThreshold;
                var headers = ReadHeaders(full ? null : changedRows);
                _voiceText = ReadVoiceText();
                if (next.Source.IsCurrent())
                {
                    ApplyHeaders(full ? _headers.Keys.ToHashSet() : changedRows, headers);
                    previous.Dispose();
                    return;
                }
            }
            catch (Exception error) when (error is DbException or InvalidDataException or InvalidOperationException && !next.Source.IsCurrent())
            {
            }
            catch
            {
                _snapshot = previous;
                next.Dispose();
                throw;
            }
            // 新快照在读取期间又被改写，丢掉它，从旧快照重新比较。
            _snapshot = previous;
            next.Dispose();
            if (attempt >= 3)
                throw new WeComSnapshotChangedException();
        }
    }

    private void ApplyHeaders(IReadOnlyCollection<long> removed, IReadOnlyList<Header> added)
    {
        foreach (var id in removed)
        {
            if (_headers.TryGetValue(id, out var header))
                _changedRooms.Add(header.Room);
            RemoveHeader(id);
        }
        foreach (var header in added)
        {
            AddHeader(header);
            SenderIndex(header.Sender);
            _changedRooms.Add(header.Room);
        }
        // 引用、语音转写和名字都可能随之变化，缓存整体作废。
        _decoded.Clear();
        _decodedOrder.Clear();
        _searchCache = null;
    }

    private void UpdateConversations(IReadOnlySet<long> rooms)
    {
        var updated = _conversations.Items.Where(conversation => !rooms.Contains(conversation.RoomId)).ToList();
        foreach (var room in rooms)
            if (_rooms.TryGetValue(room, out var conversation) && _timelines[room].Count > 0)
                updated.Add(CreateConversation(room, conversation));
        SetConversations(updated);
    }
}
