using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using QQDatabaseReader.Database;
using WeComDatabase.Core;

namespace QQDatabaseExplorer.Services;

public partial class QQDatabaseService
{
    private WeComDatabaseRuntimeGroup _weComDatabases = WeComDatabaseRuntimeGroup.Empty;

    public IReadOnlyList<WeComMessageReader> WeComMessageDatabases => _weComDatabases.Readers.ToArray();

    public WeComMessageReader? FindWeComDatabase(long roomId) => _weComDatabases.FindReader(roomId);

    private async Task ApplyPreparedWeComDatabaseAsync(PreparedDatabaseConfig prepared)
    {
        if (prepared.WeComMessageDatabase is not { } reader || prepared.Config is not { } config)
        {
            RebuildDatabaseGroups();
            return;
        }

        _weComDatabases = _weComDatabases.Add(reader, config, out var replaced);
        prepared.Detach();
        if (replaced is not null)
            NotifyDatabaseRemoved(replaced);
        RebuildDatabaseGroups();
        await NotifyDatabaseAddedAsync(reader);
    }

    /// <summary>编辑企业微信分组并换成另一个 message.db 后，移除原来的账号。</summary>
    public void RemoveReplacedWeComDatabase(LoadedDatabaseGroup group, DatabaseConfig updatedConfig)
    {
        if (group.PlatformType != DatabasePlatformType.WeCom ||
            group.Items.Select(static item => item.Database).OfType<WeComMessageReader>().FirstOrDefault() is not { } previous ||
            updatedConfig.WeCom?.MessageDbPath is not { } path ||
            string.Equals(Path.GetFullPath(path), previous.DatabaseFilePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        RemoveDatabase(previous);
    }

    private bool TryRemoveWeComDatabase(IQQDatabase database, out IQQDatabase? removedDatabase)
    {
        removedDatabase = null;
        if (database is not WeComMessageReader reader || _weComDatabases.FindConfig(reader) is null)
            return false;
        _weComDatabases = _weComDatabases.Remove(reader);
        removedDatabase = reader;
        return true;
    }

    private void RemoveWeComDatabases(IEnumerable<WeComMessageReader> readers)
    {
        foreach (var reader in readers.ToArray())
        {
            _weComDatabases = _weComDatabases.Remove(reader);
            NotifyDatabaseRemoved(reader);
        }
        RebuildDatabaseGroups();
    }

    private IEnumerable<DatabaseConfig> CreateCurrentWeComConfigs() => _weComDatabases.Entries.Select(static entry => entry.Config);
}
