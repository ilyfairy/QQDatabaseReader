using System;
using QQDatabaseExplorer.Models;
using QQDatabaseReader;

namespace QQDatabaseExplorer.Services;

internal sealed record PCQQDatabaseRuntimeGroup(
    PCQQMessageReader? MessageDatabase,
    string? DataPath)
{
    public static PCQQDatabaseRuntimeGroup Empty { get; } = new(null, null);

    /// <summary>本人 QQ 号, 打开时识别一次 (见 PreparedDatabaseConfigLoader); 认不出为 0</summary>
    public uint SelfUin { get; init; }

    /// <summary>配置里填的本人 QQ 号, 原样写回配置</summary>
    public string? ConfiguredSelfUin { get; init; }

    public static PCQQDatabaseRuntimeGroup Create(
        PCQQMessageReader messageDatabase,
        string? dataPath,
        uint selfUin = 0,
        string? configuredSelfUin = null)
    {
        return new PCQQDatabaseRuntimeGroup(
            messageDatabase,
            NormalizeOptionalPath(dataPath))
        {
            SelfUin = selfUin,
            ConfiguredSelfUin = configuredSelfUin,
        };
    }

    public DatabaseConfig? CreateConfig()
    {
        if (MessageDatabase is not { } pcqqMessageDb)
            return null;

        return new DatabaseConfig
        {
            Type = DatabasePlatformType.PCQQ,
            PCQQ = new PCQQDatabaseConfig
            {
                MessageDbPath = pcqqMessageDb.RawDatabase.DatabaseFilePath,
                MessageDbKey = pcqqMessageDb.RawDatabase.PCQQKey is { } key
                    ? "hex:" + Convert.ToHexString(key)
                    : null,
                InfoDbPath = pcqqMessageDb.InfoDbPath,
                InfoDbKey = pcqqMessageDb.InfoDatabase?.Key is { } infoKey
                    ? "hex:" + Convert.ToHexString(infoKey)
                    : pcqqMessageDb.InfoDbKey,
                DataPath = DataPath,
                SelfUin = ConfiguredSelfUin,
            },
        };
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        return string.IsNullOrWhiteSpace(path)
            ? null
            : path;
    }
}
