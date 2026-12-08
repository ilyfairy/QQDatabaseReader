using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using QQDatabaseReader;
using QQDatabaseReader.Database;
using QQDatabaseReader.Sqlite;
using WeComDatabase.Core.Models;
using WeComDatabase.Core.Services;
using WeComDatabase.Core.Services.Crypto;

namespace WeComDatabase.Core;

/// <summary>
/// 只读读取 Windows 企业微信一个账号的 message.db。企业微信运行时也可以打开：每次查询都在一致的快照上进行，
/// <see cref="Refresh"/> 读取新的写入并返回发生变化的会话。所有公开方法线程安全。
/// </summary>
public sealed partial class WeComMessageReader : IQQDatabase
{
    private const string Projection = "SELECT rowid, sender_id, conversation_id, content_type, send_time, content, extra_content, local_extra_content FROM message_table";
    private const int DecodedCacheSize = 4096;

    // _gate 保护 SQLite 连接和消息索引，搜索、刷新时会持有较久；界面线程常用的会话列表和元数据
    // 用不可变对象整体替换，读取时不加锁，发送者编号映射单独加锁。
    private readonly object _gate = new();
    private readonly object _senderGate = new();
    private readonly byte[] _key;
    private readonly LocalAttachmentResolver _attachments;
    private readonly Dictionary<long, WeComMessage> _decoded = new();
    private readonly Queue<long> _decodedOrder = new();
    private Snapshot? _snapshot;
    private volatile WeComMetadata _metadata = null!;
    private MessageDecoder _decoder = null!;
    private Dictionary<long, string> _voiceText = new();
    private volatile ConversationList _conversations = ConversationList.Empty;

    private sealed record ConversationList(IReadOnlyList<WeComConversation> Items, IReadOnlyDictionary<long, WeComConversation> ById)
    {
        public static ConversationList Empty { get; } = new([], new Dictionary<long, WeComConversation>());
    }

    /// <summary>
    /// 当前快照：SQLite 连接、页面源和 message_table 的页面结构。
    /// 页面源由 RawDatabase 中的只读 VFS 持有，随 Database 一起释放。
    /// </summary>
    private sealed record Snapshot(RawDatabase Database, QQNTDbConnection Connection, WeComPageSource Source, WeComTablePages Pages) : IDisposable
    {
        public void Dispose()
        {
            Connection.Dispose();
            Database.Dispose();
        }
    }

    public WeComMessageReader(string messageDbPath, string accountDirectory, byte[]? key)
    {
        DatabaseFilePath = Path.GetFullPath(messageDbPath);
        AccountDirectory = Path.GetFullPath(accountDirectory);
        _key = key?.ToArray() ?? [];
        _attachments = new LocalAttachmentResolver(AccountDirectory);
    }

    public QQDatabaseType DatabaseType => QQDatabaseType.WeComMessage;
    public string DatabaseFilePath { get; }
    public string AccountDirectory { get; }
    /// <summary>当前快照的连接；企业微信写入后 <see cref="Refresh"/> 会换成新的连接，不要长期保存。</summary>
    public RawDatabase RawDatabase
    {
        get
        {
            lock (_gate)
                return CurrentSnapshot.Database;
        }
    }

    public long MessageCount { get { lock (_gate) return _headers.Count; } }

    /// <summary>
    /// 当前账号 (本人) 的用户编号, 取自账号目录名, 打开前或认不出时为 0.
    /// 消息的 <see cref="WeComMessage.SenderId"/> 等于它 (且不是系统消息) 就是本人发的
    /// </summary>
    public long CurrentUserId => _metadata is { } metadata ? metadata.CurrentUserId : 0;

    /// <summary>当前账号的名字；user.db 里没有时用账号目录名。</summary>
    public string AccountName =>
        _metadata is { } metadata && metadata.ParticipantName(metadata.CurrentUserId) is var name && name != "我"
            ? name
            : Path.GetFileName(AccountDirectory);

    private Snapshot CurrentSnapshot => _snapshot ?? throw new ObjectDisposedException(nameof(WeComMessageReader));

    public void Initialize()
    {
        lock (_gate)
        {
            if (_snapshot is not null)
                throw new InvalidOperationException("企业微信数据库已打开。");
            try
            {
                LoadMetadata();
                for (var attempt = 1; ; attempt++)
                {
                    _snapshot = OpenSnapshot(null, out _);
                    try
                    {
                        BuildIndex();
                        _voiceText = ReadVoiceText();
                        SetConversations(CreateConversations());
                        if (CurrentSnapshot.Source.IsCurrent())
                            break;
                    }
                    catch (Exception error) when (IsTornRead(error))
                    {
                    }
                    if (attempt >= 3)
                        throw new WeComSnapshotChangedException();
                    ClearIndex();
                    _snapshot.Dispose();
                    _snapshot = null;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// 读取名字和头像。某个附属库没读成功时保留已有的元数据，并清空时间戳让下次刷新重读；返回是否换成了新的元数据。
    /// </summary>
    private bool LoadMetadata()
    {
        var stamps = MetadataStamps();
        var metadata = WeComMetadata.Load(Path.GetDirectoryName(DatabaseFilePath)!, AccountDirectory, _key);
        _metadataStamps = metadata.IsComplete ? stamps : [];
        if (!metadata.IsComplete && _metadata is not null)
            return false;
        _metadata = metadata;
        _decoder = new MessageDecoder(metadata.ParticipantName);
        return true;
    }

    private Snapshot OpenSnapshot(Snapshot? previous, out HashSet<long> changedRows)
    {
        changedRows = [];
        var (database, source) = WeComDatabaseService.OpenRaw(DatabaseFilePath, _key);
        QQNTDbConnection? connection = null;
        try
        {
            connection = new QQNTDbConnection(database.Database, DatabaseFilePath);
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                // 解密后的页面缓存在 SQLite 里，翻页和搜索不必反复解密。
                command.CommandText = "PRAGMA cache_size=-32768";
                command.ExecuteNonQuery();
            }
            RegisterSearchFunction(database);
            var root = TableRoot(connection);
            var pages = previous is null
                ? WeComTablePages.Read(source, root)
                : WeComTablePages.Update(previous.Pages, source, root, source.PagesWrittenSince(previous.Source), out changedRows);
            return new Snapshot(database, connection, source, pages);
        }
        catch
        {
            connection?.Dispose();
            database.Dispose();
            throw;
        }
    }

    private static int TableRoot(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT rootpage FROM sqlite_master WHERE type='table' AND name='message_table'";
        return checked((int)(long)(command.ExecuteScalar() ?? throw new InvalidDataException("数据库里没有 message_table，不是企业微信消息库。")));
    }

    /// <summary>
    /// 在一致的快照上执行查询。企业微信在查询期间做了 checkpoint 时，换到新快照后重试；
    /// 换快照时发现的变化会在下一次 <see cref="Refresh"/> 中报告。
    /// </summary>
    private T Run<T>(Func<T> query)
    {
        lock (_gate)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var result = query();
                    if (CurrentSnapshot.Source.IsCurrent())
                        return result;
                }
                catch (Exception error) when (IsTornRead(error))
                {
                }
                if (attempt >= 3)
                    throw new WeComSnapshotChangedException();
                UpdateSnapshot();
            }
        }
    }

    private void Run(Action query) => Run(() =>
    {
        query();
        return true;
    });

    /// <summary>快照已被 checkpoint 改写时读到的页面可能不一致，SQLite 或页面解析的报错按需重试。</summary>
    private bool IsTornRead(Exception error) =>
        error is DbException or InvalidDataException or InvalidOperationException && _snapshot is { } snapshot && !snapshot.Source.IsCurrent();

    private DbCommand Command(string sql)
    {
        var command = CurrentSnapshot.Connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static string Bind(DbCommand command, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$p" + command.Parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return parameter.ParameterName;
    }

    public IReadOnlyList<WeComConversation> GetConversations() => _conversations.Items;

    public WeComConversation? GetConversation(long roomId) => _conversations.ById.GetValueOrDefault(roomId);

    private IReadOnlyList<WeComConversation> CreateConversations() => _rooms
        .Where(pair => _timelines[pair.Key].Count > 0)
        .Select(pair => CreateConversation(pair.Key, pair.Value))
        .ToArray();

    private void SetConversations(IEnumerable<WeComConversation> conversations)
    {
        var items = conversations.OrderByDescending(static conversation => conversation.LatestMessageTime).ToArray();
        _conversations = new ConversationList(items, items.ToDictionary(static conversation => conversation.RoomId));
    }

    private WeComConversation CreateConversation(long roomId, string conversationId)
    {
        var latest = _timelines[roomId].Values.LastOrDefault() is { } header ? ReadMessages([header]).FirstOrDefault() : null;
        var preview = latest is null ? "" : latest.IsSystem || !conversationId.StartsWith("R:", StringComparison.Ordinal) ? latest.PreviewText : $"{latest.SenderName}: {latest.PreviewText}";
        return new WeComConversation(roomId, conversationId, _metadata.ConversationTitle(conversationId), conversationId.StartsWith("R:", StringComparison.Ordinal),
            latest?.SendTime ?? 0, preview, _metadata.ConversationAvatar(conversationId));
    }

    public IReadOnlyList<WeComMessage> LoadLatestMessages(long roomId, int count, WeComMessageFilter? filter = null) =>
        Run(() => ReadMessages(SelectHeaders(roomId, count, descending: true, filter, after: null)).Reverse().ToArray());

    public IReadOnlyList<WeComMessage> LoadEarliestMessages(long roomId, int count, WeComMessageFilter? filter = null) =>
        Run(() => ReadMessages(SelectHeaders(roomId, count, descending: false, filter, after: null)));

    /// <summary>早于 <paramref name="before"/> 的消息，按时间升序返回。</summary>
    public IReadOnlyList<WeComMessage> LoadOlderMessages(long roomId, WeComMessageCursor before, int count, WeComMessageFilter? filter = null) =>
        Run(() => ReadMessages(SelectHeaders(roomId, count, descending: true, filter, after: before)).Reverse().ToArray());

    /// <summary>晚于 <paramref name="after"/> 的消息，按时间升序返回。</summary>
    public IReadOnlyList<WeComMessage> LoadNewerMessages(long roomId, WeComMessageCursor after, int count, WeComMessageFilter? filter = null) =>
        Run(() => ReadMessages(SelectHeaders(roomId, count, descending: false, filter, after: after)));

    public WeComMessage? LoadMessage(long roomId, long rowId) => Run(() =>
        _headers.TryGetValue(rowId, out var header) && header.Room == roomId ? ReadMessages([header]).FirstOrDefault() : null);

    public IReadOnlyList<WeComMessageDate> LoadMessageDates(long roomId)
    {
        lock (_gate)
        {
            if (!_timelines.TryGetValue(roomId, out var timeline))
                return [];
            return timeline.Values.GroupBy(static header => LocalDayStart(header.Sent)).OrderBy(static group => group.Key)
                .Select(static group => new WeComMessageDate(group.Key, group.Count())).ToArray();
        }
    }

    public IReadOnlyList<WeComSender> LoadSenders(long roomId)
    {
        lock (_gate)
        {
            if (!_timelines.TryGetValue(roomId, out var timeline))
                return [];
            return timeline.Values.Select(static header => header.Sender).Where(static sender => sender != 0).Distinct()
                .Select(sender => new WeComSender(sender, _metadata.ParticipantName(sender), _metadata.UserAvatar(sender))).ToArray();
        }
    }

    /// <summary>显示层的发送者编号是 32 位；同一账号内稳定且不重复。</summary>
    public uint SenderKey(long senderId) => SenderIndex(senderId);

    public long? SenderFromKey(uint key)
    {
        lock (_senderGate)
            return _originalSenders.TryGetValue(key, out var sender) ? sender : null;
    }

    /// <summary>附件的本地文件；企业微信还没有下载过时返回 null。</summary>
    public string? ResolveAttachment(WeComAttachment attachment) => _attachments.Resolve(attachment);

    /// <summary>头像的本地缓存文件，或保存在库里的头像图片；http 地址没有本地缓存时返回 false，由调用方下载。</summary>
    public bool TryGetAvatar(string url, out string? file, out byte[]? image) => _metadata.TryGetAvatar(url, out file, out image);

    internal static long LocalDayStart(long unixTime) =>
        new DateTimeOffset(DateTimeOffset.FromUnixTimeSeconds(unixTime).LocalDateTime.Date).ToUnixTimeSeconds();

    private IReadOnlyList<WeComMessage> ReadMessages(IReadOnlyList<Header> headers, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<long, WeComMessage>();
        foreach (var header in headers)
            if (_decoded.TryGetValue(header.Id, out var cached))
                result[header.Id] = cached;
        foreach (var batch in headers.Where(header => !result.ContainsKey(header.Id)).Chunk(256))
        {
            using var command = Command("");
            command.CommandText = Projection + " WHERE rowid IN (" + string.Join(',', batch.Select(header => Bind(command, header.Id))) + ")";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Decode(rows) is not { } message)
                    continue;
                result[message.RowId] = message;
                Cache(message);
            }
        }
        return headers.Select(header => result.GetValueOrDefault(header.Id)).OfType<WeComMessage>().ToArray();
    }

    private WeComMessage? Decode(DbDataReader row)
    {
        static object? Value(DbDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetValue(index);
        var rowId = row.GetInt64(0);
        if (!_headers.TryGetValue(rowId, out var header))
            return null;
        var type = row.IsDBNull(3) ? 0 : row.GetInt32(3);
        var decoded = _decoder.Decode(type, header.Sender, Value(row, 5), Value(row, 6), Value(row, 7));
        var parts = decoded.Parts;
        if (_voiceText.TryGetValue(rowId, out var transcript))
            parts = parts.Select(part => part.Kind == WeComPartKind.Voice ? part with { Text = transcript } : part).ToArray();
        var reply = decoded.Reply is { } reference ? reference.Quote with { RowId = ReplyTarget(header, reference.ClientId) } : null;
        var preview = MessageDecoder.Preview(parts);
        // 只有引用、没有正文的回复，摘要显示引用的内容。
        if (preview.Length == 0 && reply is not null)
            preview = "[回复] " + reply.PreviewText;
        return new WeComMessage(rowId, header.Room, header.Sender, _metadata.ParticipantName(header.Sender), _metadata.UserAvatar(header.Sender),
            type, header.Sent, decoded.IsSystem, parts, reply, preview);
    }

    /// <summary>被引用消息：同一会话里 client_id 相同且唯一的另一条消息。</summary>
    private long? ReplyTarget(Header header, string clientId)
    {
        if (!_clients.TryGetValue(header.Room, out var clients) || !clients.TryGetValue(clientId, out var ids))
            return null;
        var candidates = ids.Where(id => id != header.Id).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private void Cache(WeComMessage message)
    {
        if (_decoded.ContainsKey(message.RowId))
            return;
        while (_decoded.Count >= DecodedCacheSize && _decodedOrder.TryDequeue(out var old))
            _decoded.Remove(old);
        _decoded.Add(message.RowId, message);
        _decodedOrder.Enqueue(message.RowId);
    }

    /// <summary>msg_voice2text：企业微信转写过的语音文字。</summary>
    private Dictionary<long, string> ReadVoiceText()
    {
        var result = new Dictionary<long, string>();
        using (var check = Command("SELECT 1 FROM sqlite_master WHERE type='table' AND name='msg_voice2text'"))
            if (check.ExecuteScalar() is null)
                return result;
        using var command = Command("SELECT message_id, text FROM msg_voice2text WHERE text <> ''");
        using var rows = command.ExecuteReader();
        while (rows.Read())
            result[rows.GetInt64(0)] = rows.GetString(1);
        return result;
    }

    /// <summary>由账号和用户编号散列出的 32 位编号；极少数散列冲突时顺延，此时编号取决于出现顺序。</summary>
    private uint SenderIndex(long original)
    {
        lock (_senderGate)
        {
            if (_senderIds.TryGetValue(original, out var id))
                return id;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(AccountDirectory) + "|" + original.ToString(CultureInfo.InvariantCulture)));
            id = original == 0 ? 0 : Math.Max(1, BinaryPrimitives.ReadUInt32LittleEndian(hash));
            while (id != 0 && _originalSenders.ContainsKey(id))
                id = id == uint.MaxValue ? 1 : id + 1;
            _originalSenders[id] = original;
            _senderIds.Add(original, id);
            return id;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _snapshot?.Dispose();
            _snapshot = null;
            CryptographicOperations.ZeroMemory(_key);
            ClearIndex();
            _decoded.Clear();
            _decodedOrder.Clear();
            SetConversations([]);
        }
    }
}
