using System.Data.Common;
using System.Globalization;

namespace WeComDatabase.Core.Services;

/// <summary>
/// 成员名、会话名和头像。来自账号 Data 目录的 user.db、session.db、company.db、avatar_store_v3.db 和 Avator 头像缓存；
/// 这些都是可选的附属库，某一份读不了只会少显示名字或头像，不影响打开消息库。
/// </summary>
internal sealed class WeComMetadata
{
    public const string AvatarScheme = "wecom-avatar:";
    private const string StoredAvatarPrefix = AvatarScheme + "//stored/";

    private readonly Dictionary<long, string> _users = new();
    private readonly Dictionary<long, string> _nicknames = new();
    private readonly Dictionary<long, string> _userAvatars = new();
    private readonly Dictionary<string, string> _conversations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _conversationAvatars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _storedAvatars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _avatarFiles = new(StringComparer.Ordinal);

    private WeComMetadata(long currentUserId) => CurrentUserId = currentUserId;

    public long CurrentUserId { get; }

    public static WeComMetadata Load(string dataDirectory, string accountDirectory, ReadOnlySpan<byte> key)
    {
        var metadata = new WeComMetadata(long.TryParse(Path.GetFileName(accountDirectory), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0);
        metadata.TryRead(Path.Combine(dataDirectory, "user.db"), key, static (target, connection) => target.ReadUsers(connection));
        metadata.TryRead(Path.Combine(dataDirectory, "session.db"), key, static (target, connection) => target.ReadSessions(connection));
        metadata.TryRead(Path.Combine(dataDirectory, "company.db"), key, static (target, connection) => target.ReadApplications(connection));
        metadata.TryRead(Path.Combine(dataDirectory, "avatar_store_v3.db"), key, static (target, connection) => target.ReadStoredAvatars(connection));
        var avatarDirectory = Path.Combine(accountDirectory, "Avator");
        if (Directory.Exists(avatarDirectory))
            foreach (var mapping in Directory.EnumerateFiles(avatarDirectory, "*.db"))
                metadata.TryRead(mapping, [], (target, connection) => target.ReadAvatarFiles(connection, avatarDirectory));
        return metadata;
    }

    /// <summary>所有存在的附属库都读成功了；否则调用方应保留旧的元数据并稍后重读。</summary>
    public bool IsComplete { get; private set; } = true;

    /// <summary>每次尝试读进新的对象，成功后再合并，快照不一致而重读时不会留下上一次读到的值。</summary>
    private void TryRead(string path, ReadOnlySpan<byte> key, Action<WeComMetadata, DbConnection> read)
    {
        if (!File.Exists(path))
            return;
        try
        {
            var result = WeComDatabaseService.Read(path, WeComDatabaseService.IsPlainDatabase(path) ? [] : key, connection =>
            {
                var target = new WeComMetadata(CurrentUserId);
                read(target, connection);
                return target;
            });
            Merge(_users, result._users);
            Merge(_nicknames, result._nicknames);
            Merge(_userAvatars, result._userAvatars);
            Merge(_conversations, result._conversations);
            Merge(_conversationAvatars, result._conversationAvatars);
            Merge(_storedAvatars, result._storedAvatars);
            Merge(_avatarFiles, result._avatarFiles);
        }
        catch (Exception error) when (error is DbException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            // 附属库版本不同或正在写入时，这一份的名字和头像暂时缺少。
            IsComplete = false;
        }
    }

    /// <summary>先读到的来源优先，与按 user.db、session.db、company.db 的顺序读取一致。</summary>
    private static void Merge<TKey, TValue>(Dictionary<TKey, TValue> target, Dictionary<TKey, TValue> source) where TKey : notnull
    {
        foreach (var (key, value) in source)
            target.TryAdd(key, value);
    }

    private void ReadUsers(DbConnection connection)
    {
        var tables = Tables(connection);
        if (tables.Contains("user_table"))
            foreach (var row in Rows(connection, "SELECT id, name, avator_url FROM user_table"))
            {
                Set(_users, row.Int(0), row.Text(1));
                if (HttpUrl(row.Text(2)) is { } url)
                    _userAvatars[row.Int(0)] = url;
            }
        // 外部联系人的备注优先于对方自己设置的名字。
        if (tables.Contains("external_user_relation_v3"))
            foreach (var row in Rows(connection, "SELECT user_id, remarks FROM external_user_relation_v3 WHERE remarks <> ''"))
                if (Clean(row.Text(1)) is { } remark)
                    _users[row.Int(0)] = remark;
        if (tables.Contains("room_robot"))
            foreach (var row in Rows(connection, "SELECT robotid, name, head_url FROM room_robot"))
            {
                Set(_users, row.Int(0), row.Text(1));
                if (HttpUrl(row.Text(2)) is { } url)
                    _userAvatars[row.Int(0)] = url;
            }
    }

    private void ReadSessions(DbConnection connection)
    {
        var tables = Tables(connection);
        if (tables.Contains("conversation_table"))
            foreach (var row in Rows(connection, "SELECT id, name, roomname_remark, personal_room_avatar_url FROM conversation_table"))
            {
                if ((Clean(row.Text(2)) ?? Clean(row.Text(1))) is { } title)
                    _conversations[row.Text(0)] = title;
                if (HttpUrl(row.Text(3)) is { } url)
                    _conversationAvatars[row.Text(0)] = url;
            }
        // 群昵称只用来补全 user_table 里没有的成员，例如群里的微信用户。
        if (tables.Contains("conversation_user_table"))
            foreach (var row in Rows(connection, "SELECT user_id, nick_name FROM conversation_user_table WHERE nick_name <> ''"))
                Set(_nicknames, row.Int(0), row.Text(1));
        if (tables.Contains("conversation_member_nickname_table"))
            foreach (var row in Rows(connection, "SELECT userid, nickname FROM conversation_member_nickname_table WHERE nickname <> ''"))
                Set(_nicknames, row.Int(0), row.Text(1));
    }

    /// <summary>company.db 的应用：business_id 是审批、打卡等系统账号的用户编号，pb_content 字段 6 是名称、7 是图标。</summary>
    private void ReadApplications(DbConnection connection)
    {
        if (!Tables(connection).Contains("application_info"))
            return;
        foreach (var row in Rows(connection, "SELECT business_id, pb_content FROM application_info WHERE business_id <> 0"))
        {
            if (row.Value(1) is not byte[] bytes || Proto.Parse(bytes) is not { } application)
                continue;
            Set(_users, row.Int(0), application.String(6));
            if (HttpUrl(application.String(7)) is { } url)
                _userAvatars.TryAdd(row.Int(0), url);
        }
    }

    private void ReadStoredAvatars(DbConnection connection)
    {
        if (!Tables(connection).Contains("conversation_avatar_table"))
            return;
        foreach (var row in Rows(connection, "SELECT conversation_id, buffer FROM conversation_avatar_table WHERE length(buffer) BETWEEN 1 AND 2097152"))
            if (row.Value(1) is byte[] bytes)
                _storedAvatars[row.Text(0)] = bytes;
    }

    /// <summary>Avator/*.db：key 是头像地址，file_name 是 Avator 目录下的缓存文件。</summary>
    private void ReadAvatarFiles(DbConnection connection, string avatarDirectory)
    {
        if (!Tables(connection).Contains("mapping"))
            return;
        var root = Path.GetFullPath(avatarDirectory) + Path.DirectorySeparatorChar;
        foreach (var row in Rows(connection, "SELECT key, file_name FROM mapping WHERE file_name <> ''"))
        {
            var path = Path.GetFullPath(Path.Combine(root, row.Text(1)));
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                _avatarFiles[row.Text(0)] = path;
        }
    }

    public string ParticipantName(long id)
    {
        if (_users.TryGetValue(id, out var name) || _nicknames.TryGetValue(id, out name))
            return name;
        if (id == CurrentUserId)
            return "我";
        return id switch
        {
            0 => "系统",
            < 1_000_000 => $"应用 {id}",
            _ => $"成员 {ShortId(id.ToString(CultureInfo.InvariantCulture))}",
        };
    }

    public string ConversationTitle(string conversationId)
    {
        if (_conversations.TryGetValue(conversationId, out var title))
            return title;
        if (conversationId == "FILEASSIST")
            return "文件传输助手";
        var id = conversationId.Length > 2 && conversationId[1] == ':' ? conversationId[2..] : conversationId;
        switch (conversationId[..Math.Min(2, conversationId.Length)])
        {
            case "S:":
                var names = id.Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var user) ? user : 0)
                    .Where(user => user != CurrentUserId || CurrentUserId == 0)
                    .Select(ParticipantName).Distinct().ToArray();
                return names.Length == 0 ? "单聊" : string.Join("、", names);
            case "Y:":
                return long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var application) ? ParticipantName(application) : id;
            case "R:":
                return $"群聊 · {ShortId(id)}";
            case "M:":
                return $"应用会话 · {ShortId(id)}";
            default:
                return ShortId(conversationId);
        }
    }

    /// <summary>单聊 S:a_b 中除当前账号外的另一方。</summary>
    public long? PrivatePeer(string conversationId)
    {
        if (CurrentUserId == 0 || !conversationId.StartsWith("S:", StringComparison.Ordinal))
            return null;
        var parts = conversationId[2..].Split('_');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second))
            return null;
        return first == CurrentUserId ? second : second == CurrentUserId ? first : null;
    }

    /// <summary>头像地址：http(s) 地址、本库保存的头像 (wecom-avatar://stored/…) 或占位图 (wecom-avatar:user 等)。</summary>
    public string UserAvatar(long id) => _userAvatars.GetValueOrDefault(id) ?? AvatarScheme + (id == 0 ? "system" : "user");

    public string ConversationAvatar(string conversationId)
    {
        if (_storedAvatars.ContainsKey(conversationId))
            return StoredAvatarPrefix + Uri.EscapeDataString(conversationId);
        if (_conversationAvatars.TryGetValue(conversationId, out var url))
            return url;
        if (conversationId == "FILEASSIST")
            return AvatarScheme + "file-transfer";
        if (PrivatePeer(conversationId) is { } peer)
            return UserAvatar(peer);
        if (conversationId.StartsWith("Y:", StringComparison.Ordinal) && long.TryParse(conversationId[2..], out var application))
            return UserAvatar(application);
        return AvatarScheme + (conversationId.StartsWith("R:", StringComparison.Ordinal) ? "group" : "user");
    }

    /// <summary>头像的本地文件或保存在库里的图片；都没有时返回 false，http 地址由调用方下载。</summary>
    public bool TryGetAvatar(string url, out string? file, out byte[]? image)
    {
        file = null;
        image = null;
        if (url.StartsWith(StoredAvatarPrefix, StringComparison.Ordinal))
            return _storedAvatars.TryGetValue(Uri.UnescapeDataString(url[StoredAvatarPrefix.Length..]), out image);
        if (_avatarFiles.TryGetValue(url, out var path) && File.Exists(path))
        {
            file = path;
            return true;
        }
        return false;
    }

    private static void Set(Dictionary<long, string> names, long id, string? value)
    {
        if (id != 0 && Clean(value) is { } name)
            names.TryAdd(id, name);
    }

    private static string? Clean(string? value)
    {
        var clean = value?.Trim();
        return string.IsNullOrEmpty(clean) || clean is "-" or "null" or "[]" ? null : clean.Length > 100 ? clean[..100] : clean;
    }

    private static string? HttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? value : null;

    private static string ShortId(string value) => value.Length <= 12 ? value : $"{value[..6]}…{value[^4..]}";

    private static HashSet<string> Tables(DbConnection connection) =>
        Rows(connection, "SELECT name FROM sqlite_master WHERE type = 'table'").Select(static row => row.Text(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<Row> Rows(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var values = new object?[reader.FieldCount];
            for (var index = 0; index < values.Length; index++)
                values[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            yield return new Row(values);
        }
    }

    private readonly record struct Row(object?[] Values)
    {
        public object? Value(int index) => Values[index];
        public string Text(int index) => Values[index] switch { null => "", byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes), var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" };
        public long Int(int index) => Values[index] switch { long value => value, int value => value, string text when long.TryParse(text, out var value) => value, _ => 0 };
    }
}
