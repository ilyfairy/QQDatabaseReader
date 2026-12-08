using System;
using System.Collections.Generic;
using QQDatabaseExplorer.Models;
using QQDatabaseReader;
using QQDatabaseReader.Database;
using WeComDatabase.Core;

namespace QQDatabaseExplorer.Services;

internal sealed class PreparedNtDatabaseGroup : IDisposable
{
    public PreparedNtDatabaseGroup(
        QQGroupInfoReader? groupInfoDatabase,
        QQProfileInfoReader? profileInfoDatabase,
        QQMessageReader? messageDatabase,
        QQAndroidMessageReader? androidMessageDatabase,
        QQGroupMessageFtsReader? groupMessageFtsDatabase,
        QQGroupMessageFtsReader? buddyMessageFtsDatabase,
        string? ntDataPath,
        string? androidMobileQQPath,
        string? androidChatPicPath,
        string? androidNtUid,
        string? androidRand)
    {
        GroupInfoDatabase = groupInfoDatabase;
        ProfileInfoDatabase = profileInfoDatabase;
        MessageDatabase = messageDatabase;
        AndroidMessageDatabase = androidMessageDatabase;
        GroupMessageFtsDatabase = groupMessageFtsDatabase;
        BuddyMessageFtsDatabase = buddyMessageFtsDatabase;
        NtDataPath = ntDataPath;
        AndroidMobileQQPath = androidMobileQQPath;
        AndroidChatPicPath = androidChatPicPath;
        AndroidNtUid = androidNtUid;
        AndroidRand = androidRand;
    }

    public QQGroupInfoReader? GroupInfoDatabase { get; }

    public QQProfileInfoReader? ProfileInfoDatabase { get; }

    public QQMessageReader? MessageDatabase { get; }

    public QQAndroidMessageReader? AndroidMessageDatabase { get; }

    public QQGroupMessageFtsReader? GroupMessageFtsDatabase { get; }

    public QQGroupMessageFtsReader? BuddyMessageFtsDatabase { get; }

    public string? NtDataPath { get; }

    public string? AndroidMobileQQPath { get; }

    public string? AndroidChatPicPath { get; }

    public string? AndroidNtUid { get; }

    public string? AndroidRand { get; }

    /// <summary>本人 nt_uid, 打开时识别一次; 认不出为 null</summary>
    public string? SelfUid { get; init; }

    /// <summary>本人 QQ 号, 配置里填的或按 nt_uid 从资料库换算的; 不知道为 0</summary>
    public uint SelfUin { get; init; }

    /// <summary>配置里填的本人 QQ 号 (原文), 保存配置时写回</summary>
    public string? ConfiguredSelfUin { get; init; }

    public IEnumerable<IQQDatabase> Databases
    {
        get
        {
            if (GroupInfoDatabase is not null)
                yield return GroupInfoDatabase;
            if (ProfileInfoDatabase is not null)
                yield return ProfileInfoDatabase;
            if (MessageDatabase is not null)
                yield return MessageDatabase;
            if (AndroidMessageDatabase is not null)
                yield return AndroidMessageDatabase;
            if (GroupMessageFtsDatabase is not null)
                yield return GroupMessageFtsDatabase;
            if (BuddyMessageFtsDatabase is not null)
                yield return BuddyMessageFtsDatabase;
        }
    }

    public void Dispose()
    {
        BuddyMessageFtsDatabase?.Dispose();
        GroupMessageFtsDatabase?.Dispose();
        ProfileInfoDatabase?.Dispose();
        MessageDatabase?.Dispose();
        AndroidMessageDatabase?.Dispose();
        GroupInfoDatabase?.Dispose();
    }
}

internal sealed class PreparedDatabaseConfig : IDisposable
{
    private bool _isDetached;

    public PreparedDatabaseConfig(
        DatabasePlatformType platformType,
        DatabaseConfig? config,
        PreparedNtDatabaseGroup? ntDatabaseGroup,
        PCQQMessageReader? pcqqMessageDatabase,
        AndroidMobileQQMessageReader? androidMobileQQMessageDatabase,
        IcalinguaMessageReader? icalinguaMessageDatabase,
        string? pcqqDataPath,
        string? androidMobileQQMediaPath,
        string? androidMobileQQChatPicPath,
        string? icalinguaDataPath)
    {
        PlatformType = platformType;
        Config = config;
        NtDatabaseGroup = ntDatabaseGroup;
        PCQQMessageDatabase = pcqqMessageDatabase;
        AndroidMobileQQMessageDatabase = androidMobileQQMessageDatabase;
        IcalinguaMessageDatabase = icalinguaMessageDatabase;
        PCQQDataPath = pcqqDataPath;
        AndroidMobileQQMediaPath = androidMobileQQMediaPath;
        AndroidMobileQQChatPicPath = androidMobileQQChatPicPath;
        IcalinguaDataPath = icalinguaDataPath;
    }

    public DatabasePlatformType PlatformType { get; }

    public DatabaseConfig? Config { get; }

    public PreparedNtDatabaseGroup? NtDatabaseGroup { get; }

    public QQGroupInfoReader? GroupInfoDatabase => NtDatabaseGroup?.GroupInfoDatabase;

    public QQProfileInfoReader? ProfileInfoDatabase => NtDatabaseGroup?.ProfileInfoDatabase;

    public QQMessageReader? MessageDatabase => NtDatabaseGroup?.MessageDatabase;

    public QQAndroidMessageReader? AndroidMessageDatabase => NtDatabaseGroup?.AndroidMessageDatabase;

    public QQGroupMessageFtsReader? GroupMessageFtsDatabase => NtDatabaseGroup?.GroupMessageFtsDatabase;

    public QQGroupMessageFtsReader? BuddyMessageFtsDatabase => NtDatabaseGroup?.BuddyMessageFtsDatabase;

    public PCQQMessageReader? PCQQMessageDatabase { get; }

    public AndroidMobileQQMessageReader? AndroidMobileQQMessageDatabase { get; }

    public IcalinguaMessageReader? IcalinguaMessageDatabase { get; }

    public WeComMessageReader? WeComMessageDatabase { get; init; }

    /// <summary>PCQQ 本人 QQ 号, 打开时识别一次; 认不出为 0</summary>
    public uint PCQQSelfUin { get; init; }

    public string? NtDataPath => NtDatabaseGroup?.NtDataPath;

    public string? AndroidQQNtMobileQQPath => NtDatabaseGroup?.AndroidMobileQQPath;

    public string? AndroidQQNtChatPicPath => NtDatabaseGroup?.AndroidChatPicPath;

    public string? PCQQDataPath { get; }

    public string? AndroidMobileQQMediaPath { get; }

    public string? AndroidMobileQQChatPicPath { get; }

    public string? IcalinguaDataPath { get; }

    public static PreparedDatabaseConfig Empty(DatabasePlatformType platformType) =>
        new(platformType, null, null, null, null, null, null, null, null, null);

    public void Detach()
    {
        _isDetached = true;
    }

    public void Dispose()
    {
        if (_isDetached)
            return;

        NtDatabaseGroup?.Dispose();
        PCQQMessageDatabase?.Dispose();
        AndroidMobileQQMessageDatabase?.Dispose();
        IcalinguaMessageDatabase?.Dispose();
        WeComMessageDatabase?.Dispose();
    }
}
