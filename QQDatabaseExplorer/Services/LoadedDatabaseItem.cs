using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using QQDatabaseReader;
using QQDatabaseReader.Database;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.Services;

public enum LoadedDatabaseItemKind
{
    Other,
    NtMessageDb,
    GroupInfoDb,
    ProfileInfoDb,
    GroupMessageFtsDb,
    BuddyMessageFtsDb,
    NtDataPath,
    MobileQQPath,
    AndroidQQNtChatPicPath,
    PCQQMessageDb,
    PCQQInfoDb,
    PCQQDataPath,
    AndroidMobileQQMessageDb,
    AndroidMobileQQSlowTableDb,
    AndroidMobileQQRootPath,
    AndroidMobileQQMobileQQPath,
    AndroidMobileQQChatPicPath,
    IcalinguaMessageDb,
    IcalinguaDataPath,
    WeComMessageDb,
    WeComAccountPath,
}

public sealed class LoadedDatabaseGroup
{
    public LoadedDatabaseGroup(DatabasePlatformType platformType, IEnumerable<LoadedDatabaseItem> items, DatabaseConfig? config = null, string? name = null)
    {
        PlatformType = platformType;
        Name = name ?? GetPlatformDisplayName(platformType);
        Items = new ObservableCollection<LoadedDatabaseItem>(items);
        Config = config;
    }

    public DatabasePlatformType PlatformType { get; }

    public string Name { get; }

    public ObservableCollection<LoadedDatabaseItem> Items { get; }

    public DatabaseConfig? Config { get; }

    private static string GetPlatformDisplayName(DatabasePlatformType platformType)
    {
        return platformType switch
        {
            DatabasePlatformType.AndroidMobileQQ => "AndroidQQ",
            DatabasePlatformType.WeCom => "企业微信",
            _ => platformType.ToString(),
        };
    }
}

public sealed class LoadedDatabaseItem
{
    public LoadedDatabaseItem(IQQDatabase database)
    {
        Database = database;
        FilePath = database.DatabaseFilePath;
        Name = GetDatabaseDisplayName(database.DatabaseType, FilePath);
        // 打开时报损坏, 已宽松打开 (常见是复制时末尾缺页), 提示有部分数据读不到
        if (database.RawDatabase.OpenedInRecoveryMode)
            Name += " (已损坏, 部分可读)";
        Kind = GetDatabaseItemKind(database.DatabaseType);
    }

    public LoadedDatabaseItem(string name, string filePath, IQQDatabase? database, LoadedDatabaseItemKind kind = LoadedDatabaseItemKind.Other)
    {
        Name = name;
        FilePath = filePath;
        Database = database;
        Kind = kind;
    }

    public string Name { get; }

    public string FilePath { get; }

    public IQQDatabase? Database { get; }

    public LoadedDatabaseItemKind Kind { get; }

    // 企业微信库只在内存中解密，不导出明文副本。
    public bool CanExport => Database is not null &&
                             Database.DatabaseType is not (QQDatabaseType.IcalinguaMessage or QQDatabaseType.WeComMessage) &&
                             Kind is not (LoadedDatabaseItemKind.IcalinguaMessageDb or LoadedDatabaseItemKind.WeComMessageDb);

    private static string GetDatabaseDisplayName(QQDatabaseType databaseType, string filePath)
    {
        return databaseType switch
        {
            QQDatabaseType.GroupInfo => "group_info.db",
            QQDatabaseType.GroupMessageFts => "group_msg_fts.db",
            QQDatabaseType.ProfileInfo => "profile_info.db",
            QQDatabaseType.PCQQMessage => "Msg3.0.db",
            QQDatabaseType.AndroidMobileQQMessage => Path.GetFileName(filePath),
            QQDatabaseType.IcalinguaMessage => GetIcalinguaDatabaseName(filePath),
            QQDatabaseType.WeComMessage => "message.db",
            QQDatabaseType.AndroidMessage => "nt_msg.db",
            QQDatabaseType.Message => "nt_msg.db",
            _ => databaseType.ToString(),
        };
    }

    private static LoadedDatabaseItemKind GetDatabaseItemKind(QQDatabaseType databaseType)
    {
        return databaseType switch
        {
            QQDatabaseType.GroupInfo => LoadedDatabaseItemKind.GroupInfoDb,
            QQDatabaseType.GroupMessageFts => LoadedDatabaseItemKind.GroupMessageFtsDb,
            QQDatabaseType.ProfileInfo => LoadedDatabaseItemKind.ProfileInfoDb,
            QQDatabaseType.PCQQMessage => LoadedDatabaseItemKind.PCQQMessageDb,
            QQDatabaseType.AndroidMobileQQMessage => LoadedDatabaseItemKind.AndroidMobileQQMessageDb,
            QQDatabaseType.IcalinguaMessage => LoadedDatabaseItemKind.IcalinguaMessageDb,
            QQDatabaseType.WeComMessage => LoadedDatabaseItemKind.WeComMessageDb,
            QQDatabaseType.AndroidMessage => LoadedDatabaseItemKind.NtMessageDb,
            QQDatabaseType.Message => LoadedDatabaseItemKind.NtMessageDb,
            _ => LoadedDatabaseItemKind.Other,
        };
    }

    public static string GetIcalinguaDatabaseName(string? filePath)
    {
        var fileName = string.IsNullOrWhiteSpace(filePath)
            ? null
            : Path.GetFileName(filePath);
        return string.IsNullOrWhiteSpace(fileName) ? "eqq*.db" : fileName;
    }
}
