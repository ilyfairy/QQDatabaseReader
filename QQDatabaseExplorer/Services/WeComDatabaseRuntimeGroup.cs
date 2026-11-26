using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QQDatabaseExplorer.Models;
using WeComDatabase.Core;

namespace QQDatabaseExplorer.Services;

internal sealed record WeComDatabaseEntry(WeComMessageReader Reader, DatabaseConfig Config);

/// <summary>已打开的企业微信账号，每个账号一个 message.db；会话编号包含账号信息，按会话即可找到所属账号。</summary>
internal sealed record WeComDatabaseRuntimeGroup(IReadOnlyList<WeComDatabaseEntry> Entries)
{
    public static WeComDatabaseRuntimeGroup Empty { get; } = new([]);

    public IEnumerable<WeComMessageReader> Readers => Entries.Select(static entry => entry.Reader);

    public WeComMessageReader? FindReader(long roomId) =>
        roomId == 0 ? null : Entries.Select(static entry => entry.Reader).FirstOrDefault(reader => reader.GetConversation(roomId) is not null);

    /// <summary>同一个 message.db 再次打开时替换原来的条目，返回被替换的读取器。</summary>
    public WeComDatabaseRuntimeGroup Add(WeComMessageReader reader, DatabaseConfig config, out WeComMessageReader? replaced)
    {
        var previous = Entries.FirstOrDefault(entry => IsSameDatabase(entry.Reader, reader))?.Reader;
        replaced = previous;
        var entries = Entries.Where(entry => !ReferenceEquals(entry.Reader, previous)).ToList();
        entries.Add(new WeComDatabaseEntry(reader, config));
        return new WeComDatabaseRuntimeGroup(entries);
    }

    public WeComDatabaseRuntimeGroup Remove(WeComMessageReader reader) =>
        new(Entries.Where(entry => !ReferenceEquals(entry.Reader, reader)).ToArray());

    public DatabaseConfig? FindConfig(WeComMessageReader reader) =>
        Entries.FirstOrDefault(entry => ReferenceEquals(entry.Reader, reader))?.Config;

    private static bool IsSameDatabase(WeComMessageReader left, WeComMessageReader right) =>
        string.Equals(Path.GetFullPath(left.DatabaseFilePath), Path.GetFullPath(right.DatabaseFilePath), StringComparison.OrdinalIgnoreCase);
}
