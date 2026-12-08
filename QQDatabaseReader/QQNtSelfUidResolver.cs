using QQDatabaseReader.Database;
using SQLitePCL;

namespace QQDatabaseReader;

/// <summary>
/// 找 QQNT nt_msg.db (PC 和 Android 同一种表结构) 所属账号 (本人) 的 nt_uid.
/// 只查最近联系人表 (几百行) 和按 (40027, 40003) 索引取的少量私聊消息, 不扫消息表
/// </summary>
internal static class QQNtSelfUidResolver
{
    private const int MaxSampledConversations = 64;
    private const int MessagesPerConversation = 32;
    private const int EnoughMessageVotes = 256;

    private static readonly string[] RecentContactTables = ["recent_contact_v3_table", "recent_contact_table"];

    /// <summary>先看最近联系人, 再抽样私聊消息. 读到损坏的页时跳过那一步或那个会话, 不抛异常</summary>
    public static string? Resolve(sqlite3 database, DatabaseSchema schema)
    {
        string? fromRecentContacts = null;
        try
        {
            fromRecentContacts = FromRecentContacts(database, schema);
        }
        catch (InvalidOperationException)
        {
            // 最近联系人表读不了, 改用私聊消息
        }

        return fromRecentContacts ?? FromPrivateMessages(database, schema);
    }

    /// <summary>
    /// 最近联系人表的私聊行 (40010 = 1) 记着最后一条消息: 发送者 (40020) 不是对方 (40021) 时就是本人
    /// </summary>
    public static string? FromRecentContacts(sqlite3 database, DatabaseSchema schema)
    {
        var table = RecentContactTables.FirstOrDefault(name => HasColumns(schema, name, "40010", "40020", "40021"));
        if (table is null)
            return null;

        var votes = new Dictionary<string, long>(StringComparer.Ordinal);
        Query(
            database,
            $"""
            SELECT "40020", count(*) FROM "{table}"
            WHERE "40010" = 1 AND "40020" <> '' AND "40020" <> "40021"
            GROUP BY "40020"
            """,
            static _ => { },
            statement =>
            {
                if (ReadText(statement, 0) is { Length: > 0 } sender)
                    votes[sender] = raw.sqlite3_column_int64(statement, 1);
            });
        return PickDominant(votes);
    }

    /// <summary>
    /// 私聊消息里不是对方 uid (40021) 发的就是本人. 按 40027 (会话 ID) 索引从新到旧跳着取会话,
    /// 每个会话按 (40027, 40003) 索引取最近几十条, 最多抽样 <see cref="MaxSampledConversations"/> 个会话
    /// </summary>
    public static string? FromPrivateMessages(sqlite3 database, DatabaseSchema schema)
    {
        if (!HasColumns(schema, "c2c_msg_table", "40027", "40003", "40020", "40021"))
            return null;

        var votes = new Dictionary<string, long>(StringComparer.Ordinal);
        long? conversationId = null;
        for (var sampled = 0; sampled < MaxSampledConversations; sampled++)
        {
            try
            {
                conversationId = NextConversationId(database, conversationId);
            }
            catch (InvalidOperationException)
            {
                break;
            }

            if (conversationId is not { } id)
                break;

            try
            {
                Query(
                    database,
                    $"""SELECT "40020", "40021" FROM c2c_msg_table WHERE "40027" = ?1 ORDER BY "40003" DESC LIMIT {MessagesPerConversation}""",
                    statement => raw.sqlite3_bind_int64(statement, 1, id),
                    statement =>
                    {
                        var sender = ReadText(statement, 0);
                        if (sender.Length > 0 && !string.Equals(sender, ReadText(statement, 1), StringComparison.Ordinal))
                            votes[sender] = votes.GetValueOrDefault(sender) + 1;
                    });
            }
            catch (InvalidOperationException)
            {
                // 这个会话有损坏的页, 跳过
            }

            if (votes.Count == 1 && votes.Values.First() >= EnoughMessageVotes)
                break;
        }

        return PickDominant(votes);
    }

    /// <summary>
    /// QQ 号换 nt_uid: nt_uid_mapping_table 的 1002 (QQ 号) 列, 只有新版 QQNT 有这一列.
    /// 这张表没有 1002 的索引, 但只有每个见过的账号一行, 只适合偶尔查一次; 查不到或对应多个 uid 时返回 null
    /// </summary>
    public static string? FindUidByUin(sqlite3 database, DatabaseSchema schema, long uin)
    {
        if (uin <= 0 || !HasColumns(schema, "nt_uid_mapping_table", "1002", "48902"))
            return null;

        var uids = new List<string>(2);
        Query(
            database,
            """SELECT DISTINCT "48902" FROM nt_uid_mapping_table WHERE "1002" = ?1 AND "48902" <> '' LIMIT 2""",
            statement => raw.sqlite3_bind_int64(statement, 1, uin),
            statement => uids.Add(ReadText(statement, 0)));
        return uids.Count == 1 ? uids[0] : null;
    }

    private static long? NextConversationId(sqlite3 database, long? before)
    {
        long? next = null;
        Query(
            database,
            before is null
                ? """SELECT "40027" FROM c2c_msg_table ORDER BY "40027" DESC LIMIT 1"""
                : """SELECT "40027" FROM c2c_msg_table WHERE "40027" < ?1 ORDER BY "40027" DESC LIMIT 1""",
            statement =>
            {
                if (before is { } value)
                    raw.sqlite3_bind_int64(statement, 1, value);
            },
            statement =>
            {
                if (raw.sqlite3_column_type(statement, 0) == raw.SQLITE_INTEGER)
                    next = raw.sqlite3_column_int64(statement, 0);
            });
        return next;
    }

    /// <summary>得票最多且占九成以上的那个; 没有票或分歧太大时返回 null</summary>
    private static string? PickDominant(Dictionary<string, long> votes)
    {
        if (votes.Count == 0)
            return null;

        var total = votes.Values.Sum();
        var top = votes.MaxBy(static pair => pair.Value);
        return top.Value * 10 >= total * 9 ? top.Key : null;
    }

    private static bool HasColumns(DatabaseSchema schema, string table, params string[] columns) =>
        columns.All(column => schema.HasColumn(table, column));

    private static string ReadText(sqlite3_stmt statement, int column) =>
        raw.sqlite3_column_type(statement, column) == raw.SQLITE_TEXT
            ? raw.sqlite3_column_text(statement, column).utf8_to_string()
            : string.Empty;

    private static void Query(sqlite3 database, string sql, Action<sqlite3_stmt> bind, Action<sqlite3_stmt> read)
    {
        if (raw.sqlite3_prepare_v2(database, sql, out var statement) != raw.SQLITE_OK)
            throw new InvalidOperationException(raw.sqlite3_errmsg(database).utf8_to_string());

        try
        {
            bind(statement);
            int rc;
            while ((rc = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
                read(statement);
            if (rc != raw.SQLITE_DONE)
                throw new InvalidOperationException(raw.sqlite3_errmsg(database).utf8_to_string());
        }
        finally
        {
            raw.sqlite3_finalize(statement);
        }
    }
}
