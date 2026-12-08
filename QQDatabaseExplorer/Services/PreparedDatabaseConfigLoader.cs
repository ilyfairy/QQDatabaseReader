using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using QQDatabaseReader;

namespace QQDatabaseExplorer.Services;

internal static class PreparedDatabaseConfigLoader
{
    public static Task<PreparedDatabaseConfig> PrepareAsync(DatabaseConfig config)
    {
        return Task.Run(() => Prepare(config));
    }

    private static PreparedDatabaseConfig Prepare(DatabaseConfig config)
    {
        return config.Type switch
        {
            DatabasePlatformType.PCQQ when config.PCQQ is { } pcqq =>
                PreparePCQQ(pcqq),
            DatabasePlatformType.AndroidMobileQQ when config.AndroidMobileQQ is { } androidMobile =>
                PrepareAndroidMobileQQ(androidMobile),
            DatabasePlatformType.Icalingua when config.Icalingua is { } icalingua =>
                PrepareIcalingua(icalingua),
            DatabasePlatformType.WeCom when config.WeCom is { } weCom =>
                WeComDatabaseLoader.Prepare(weCom),
            DatabasePlatformType.AndroidQQNT when config.AndroidQQNT is { } android =>
                PrepareQQNt(android, DatabasePlatformType.AndroidQQNT),
            DatabasePlatformType.QQNT when config.QQNT is { } qqnt =>
                PrepareQQNt(qqnt, DatabasePlatformType.QQNT),
            _ => PreparedDatabaseConfig.Empty(config.Type),
        };
    }

    private static PreparedDatabaseConfig PrepareQQNt(QQNTDatabaseConfig config, DatabasePlatformType platformType)
    {
        QQGroupInfoReader? groupInfoDatabase = null;
        QQProfileInfoReader? profileInfoDatabase = null;
        QQMessageReader? messageDatabase = null;
        QQAndroidMessageReader? androidMessageDatabase = null;
        QQGroupMessageFtsReader? groupMessageFtsDatabase = null;
        QQGroupMessageFtsReader? buddyMessageFtsDatabase = null;
        // 同一组数据库的 HMAC 算法相同; 旧配置没有这一项时按 HMAC_SHA1
        var hmac = config.CipherHmacAlgorithm.ToHashAlgorithmName();

        try
        {
            if (!string.IsNullOrWhiteSpace(config.GroupInfoDbPath))
                groupInfoDatabase = CreateGroupInfoDatabase(config.GroupInfoDbPath, config.GroupInfoDbPassword, hmac);

            if (!string.IsNullOrWhiteSpace(config.ProfileInfoDbPath))
                profileInfoDatabase = CreateProfileInfoDatabase(config.ProfileInfoDbPath, config.ProfileInfoDbPassword, hmac);

            if (!string.IsNullOrWhiteSpace(config.MessageDbPath) &&
                platformType is DatabasePlatformType.AndroidQQNT)
            {
                androidMessageDatabase = CreateAndroidMessageDatabase(config.MessageDbPath, config.MessageDbPassword, hmac);
            }
            else if (!string.IsNullOrWhiteSpace(config.MessageDbPath))
            {
                messageDatabase = CreateMessageDatabase(config.MessageDbPath, config.MessageDbPassword, hmac);
            }

            if (!string.IsNullOrWhiteSpace(config.GroupMessageFtsDbPath))
                groupMessageFtsDatabase = CreateGroupMessageFtsDatabase(
                    config.GroupMessageFtsDbPath,
                    config.GroupMessageFtsDbPassword,
                    hmac);

            if (!string.IsNullOrWhiteSpace(config.BuddyMessageFtsDbPath))
                buddyMessageFtsDatabase = CreateBuddyMessageFtsDatabase(
                    config.BuddyMessageFtsDbPath,
                    config.BuddyMessageFtsDbPassword,
                    hmac);

            // 旧版 QQNT 的消息表没有 QQ 号列, 按 nt_uid 从资料库换算
            if (profileInfoDatabase is not null)
            {
                if (messageDatabase is not null)
                    messageDatabase.UinResolver = profileInfoDatabase.FindUinByUid;
                if (androidMessageDatabase is not null)
                    androidMessageDatabase.UinResolver = profileInfoDatabase.FindUinByUid;
            }

            var self = ResolveQQNtSelf(config, messageDatabase, androidMessageDatabase, profileInfoDatabase);
            var ntDatabases = new PreparedNtDatabaseGroup(
                groupInfoDatabase,
                profileInfoDatabase,
                messageDatabase,
                androidMessageDatabase,
                groupMessageFtsDatabase,
                buddyMessageFtsDatabase,
                config.NtDataPath,
                config is AndroidQQNTDatabaseConfig android ? android.MobileQQPath : null,
                config is AndroidQQNTDatabaseConfig androidConfig ? androidConfig.ChatPicPath : null,
                config is AndroidQQNTDatabaseConfig androidNtConfig ? androidNtConfig.NtUid : null,
                config is AndroidQQNTDatabaseConfig androidRandConfig ? androidRandConfig.Rand : null)
            {
                SelfUid = self.Uid,
                SelfUin = self.Uin,
                ConfiguredSelfUin = config.SelfUin,
            };
            groupInfoDatabase = null;
            profileInfoDatabase = null;
            messageDatabase = null;
            androidMessageDatabase = null;
            groupMessageFtsDatabase = null;
            buddyMessageFtsDatabase = null;

            return new PreparedDatabaseConfig(
                platformType,
                CreateQQNTDatabaseConfig(config, platformType),
                ntDatabases,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
        }
        catch
        {
            groupInfoDatabase?.Dispose();
            profileInfoDatabase?.Dispose();
            messageDatabase?.Dispose();
            androidMessageDatabase?.Dispose();
            groupMessageFtsDatabase?.Dispose();
            buddyMessageFtsDatabase?.Dispose();
            throw;
        }
    }

    private static PreparedDatabaseConfig PreparePCQQ(PCQQDatabaseConfig config)
    {
        PCQQMessageReader? messageDatabase = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(config.MessageDbPath) &&
                !string.IsNullOrWhiteSpace(config.MessageDbKey))
            {
                messageDatabase = CreatePCQQMessageDatabase(
                    config.MessageDbPath,
                    config.MessageDbKey,
                    config.InfoDbPath,
                    config.InfoDbKey);
            }

            return new PreparedDatabaseConfig(
                DatabasePlatformType.PCQQ,
                CreatePCQQDatabaseConfig(config),
                null,
                messageDatabase,
                null,
                null,
                config.DataPath,
                null,
                null,
                null)
            {
                PCQQSelfUin = ResolvePCQQSelfUin(config, messageDatabase),
            };
        }
        catch
        {
            messageDatabase?.Dispose();
            throw;
        }
    }

    private static PreparedDatabaseConfig PrepareAndroidMobileQQ(AndroidMobileQQDatabaseConfig config)
    {
        AndroidMobileQQMessageReader? messageDatabase = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(config.RootPath) &&
                !string.IsNullOrWhiteSpace(config.SelfUin))
            {
                messageDatabase = CreateAndroidMobileQQMessageDatabase(config.RootPath, config.SelfUin);
            }

            return new PreparedDatabaseConfig(
                DatabasePlatformType.AndroidMobileQQ,
                CreateAndroidMobileQQDatabaseConfig(config),
                null,
                null,
                messageDatabase,
                null,
                null,
                config.MobileQQPath,
                config.ChatPicPath,
                null);
        }
        catch
        {
            messageDatabase?.Dispose();
            throw;
        }
    }

    private static PreparedDatabaseConfig PrepareIcalingua(IcalinguaDatabaseConfig config)
    {
        IcalinguaMessageReader? messageDatabase = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(config.DatabasePath))
            {
                messageDatabase = CreateIcalinguaMessageDatabase(config.DatabasePath, config.DataPath);
            }

            return new PreparedDatabaseConfig(
                DatabasePlatformType.Icalingua,
                CreateIcalinguaDatabaseConfig(config),
                null,
                null,
                null,
                messageDatabase,
                null,
                null,
                null,
                config.DataPath);
        }
        catch
        {
            messageDatabase?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// QQNT 本人: 配置里填了 QQ 号时以它为准, 换成 nt_uid (自动识别的 uid 正是这个号时直接用, 否则查 nt_uid_mapping_table,
    /// PC 再按资料库的 QQ 号索引查; 都查不到时只按 QQ 号比较). 没填时自动识别 (最近联系人, 私聊消息), 安卓最后用配置里的 NtUid.
    /// 识别出错不影响打开数据库
    /// </summary>
    private static QQNtSelfIdentity ResolveQQNtSelf(
        QQNTDatabaseConfig config,
        QQMessageReader? messageDatabase,
        QQAndroidMessageReader? androidMessageDatabase,
        QQProfileInfoReader? profileInfoDatabase)
    {
        var configuredUin = ParseSelfUin(config.SelfUin);
        var detectedUid = TryOrDefault(() => messageDatabase?.ResolveSelfUid() ?? androidMessageDatabase?.ResolveSelfUid());
        if (detectedUid is null &&
            androidMessageDatabase is not null &&
            config is AndroidQQNTDatabaseConfig { NtUid: { } ntUid } &&
            !string.IsNullOrWhiteSpace(ntUid))
        {
            detectedUid = ntUid.Trim();
        }

        if (configuredUin == 0)
            return detectedUid is null ? default : new QQNtSelfIdentity(detectedUid, FindUin(detectedUid));

        if (detectedUid is not null && FindUin(detectedUid) == configuredUin)
            return new QQNtSelfIdentity(detectedUid, configuredUin);

        var configuredUid = TryOrDefault(() =>
            messageDatabase?.FindUidByUin(configuredUin) ??
            androidMessageDatabase?.FindUidByUin(configuredUin) ??
            // 安卓资料库里同一个 QQ 号可能对应多个 uid, 只在 PC 上按资料库查
            (messageDatabase is not null ? profileInfoDatabase?.FindUidByUin(configuredUin) : null));
        return new QQNtSelfIdentity(configuredUid, configuredUin);

        uint FindUin(string uid)
        {
            var uin = profileInfoDatabase?.FindUinByUid(uid) ?? 0;
            return uin is > 0 and <= uint.MaxValue ? (uint)uin : 0;
        }

        static string? TryOrDefault(Func<string?> resolve)
        {
            try
            {
                return resolve();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>PCQQ 本人: 配置里填的 QQ 号, 否则看路径和抽样消息; 识别出错时为 0</summary>
    private static uint ResolvePCQQSelfUin(PCQQDatabaseConfig config, PCQQMessageReader? messageDatabase)
    {
        var configuredUin = ParseSelfUin(config.SelfUin);
        if (configuredUin != 0 || messageDatabase is null)
            return configuredUin;

        try
        {
            return messageDatabase.ResolveSelfUin();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>配置里的本人 QQ 号, 空或不是数字时为 0</summary>
    internal static uint ParseSelfUin(string? value)
    {
        return uint.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var uin) ? uin : 0;
    }

    private static QQGroupInfoReader CreateGroupInfoDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = password is null
            ? new QQGroupInfoReader(databasePath)
            : new QQGroupInfoReader(databasePath, password, cipherHmacAlgorithm: hmac);
        database.Initialize();
        return database;
    }

    private static QQMessageReader CreateMessageDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = password is null
            ? new QQMessageReader(databasePath)
            : new QQMessageReader(databasePath, password, cipherHmacAlgorithm: hmac);
        database.Initialize();
        return database;
    }

    private static QQAndroidMessageReader CreateAndroidMessageDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = password is null
            ? new QQAndroidMessageReader(databasePath)
            : new QQAndroidMessageReader(databasePath, password, cipherHmacAlgorithm: hmac);
        database.Initialize();
        return database;
    }

    private static QQProfileInfoReader CreateProfileInfoDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = password is null
            ? new QQProfileInfoReader(databasePath)
            : new QQProfileInfoReader(databasePath, password, cipherHmacAlgorithm: hmac);
        database.Initialize();
        return database;
    }

    private static QQGroupMessageFtsReader CreateGroupMessageFtsDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = string.IsNullOrWhiteSpace(password)
            ? new QQGroupMessageFtsReader(databasePath)
            : new QQGroupMessageFtsReader(databasePath, password, cipherHmacAlgorithm: hmac);
        database.Initialize();
        return database;
    }

    private static QQGroupMessageFtsReader CreateBuddyMessageFtsDatabase(string databasePath, string? password, HashAlgorithmName hmac)
    {
        var database = string.IsNullOrWhiteSpace(password)
            ? new QQGroupMessageFtsReader(databasePath, contentTableName: "buddy_msg_fts")
            : new QQGroupMessageFtsReader(databasePath, password, cipherHmacAlgorithm: hmac, contentTableName: "buddy_msg_fts");
        database.Initialize();
        return database;
    }

    private static PCQQMessageReader CreatePCQQMessageDatabase(
        string databasePath,
        string key,
        string? infoDbPath,
        string? infoDbKey)
    {
        var database = new PCQQMessageReader(databasePath, key, infoDbPath, infoDbKey);
        database.Initialize();
        return database;
    }

    private static AndroidMobileQQMessageReader CreateAndroidMobileQQMessageDatabase(string rootPath, string selfUin)
    {
        var database = new AndroidMobileQQMessageReader(rootPath, selfUin);
        database.Initialize();
        return database;
    }

    private static IcalinguaMessageReader CreateIcalinguaMessageDatabase(string databasePath, string? dataPath)
    {
        var database = new IcalinguaMessageReader(databasePath, dataPath);
        database.Initialize();
        return database;
    }

    private static DatabaseConfig CreateQQNTDatabaseConfig(QQNTDatabaseConfig config, DatabasePlatformType platformType)
    {
        if (platformType is DatabasePlatformType.AndroidQQNT)
        {
            var android = config as AndroidQQNTDatabaseConfig;
            return new DatabaseConfig
            {
                Type = DatabasePlatformType.AndroidQQNT,
                AndroidQQNT = new AndroidQQNTDatabaseConfig
                {
                    MobileQQPath = android?.MobileQQPath,
                    ChatPicPath = android?.ChatPicPath,
                    NtUid = android?.NtUid,
                    Rand = android?.Rand,
                    NtDataPath = config.NtDataPath,
                    MessageDbPath = config.MessageDbPath,
                    MessageDbPassword = config.MessageDbPassword,
                    GroupInfoDbPath = config.GroupInfoDbPath,
                    GroupInfoDbPassword = config.GroupInfoDbPassword,
                    GroupMessageFtsDbPath = config.GroupMessageFtsDbPath,
                    GroupMessageFtsDbPassword = config.GroupMessageFtsDbPassword,
                    BuddyMessageFtsDbPath = config.BuddyMessageFtsDbPath,
                    BuddyMessageFtsDbPassword = config.BuddyMessageFtsDbPassword,
                    ProfileInfoDbPath = config.ProfileInfoDbPath,
                    ProfileInfoDbPassword = config.ProfileInfoDbPassword,
                    CipherHmacAlgorithm = config.CipherHmacAlgorithm,
                    SelfUin = config.SelfUin,
                },
            };
        }

        return new DatabaseConfig
        {
            Type = DatabasePlatformType.QQNT,
            QQNT = new QQNTDatabaseConfig
            {
                NtDataPath = config.NtDataPath,
                MessageDbPath = config.MessageDbPath,
                MessageDbPassword = config.MessageDbPassword,
                GroupInfoDbPath = config.GroupInfoDbPath,
                GroupInfoDbPassword = config.GroupInfoDbPassword,
                GroupMessageFtsDbPath = config.GroupMessageFtsDbPath,
                GroupMessageFtsDbPassword = config.GroupMessageFtsDbPassword,
                BuddyMessageFtsDbPath = config.BuddyMessageFtsDbPath,
                BuddyMessageFtsDbPassword = config.BuddyMessageFtsDbPassword,
                ProfileInfoDbPath = config.ProfileInfoDbPath,
                ProfileInfoDbPassword = config.ProfileInfoDbPassword,
                CipherHmacAlgorithm = config.CipherHmacAlgorithm,
                SelfUin = config.SelfUin,
            },
        };
    }

    internal static DatabaseConfig CreatePCQQDatabaseConfig(PCQQDatabaseConfig config)
    {
        return new DatabaseConfig
        {
            Type = DatabasePlatformType.PCQQ,
            PCQQ = new PCQQDatabaseConfig
            {
                MessageDbPath = config.MessageDbPath,
                MessageDbKey = config.MessageDbKey,
                InfoDbPath = config.InfoDbPath,
                InfoDbKey = config.InfoDbKey,
                DataPath = config.DataPath,
                SelfUin = config.SelfUin,
            },
        };
    }

    internal static DatabaseConfig CreateAndroidMobileQQDatabaseConfig(AndroidMobileQQDatabaseConfig config)
    {
        return new DatabaseConfig
        {
            Type = DatabasePlatformType.AndroidMobileQQ,
            AndroidMobileQQ = new AndroidMobileQQDatabaseConfig
            {
                RootPath = config.RootPath,
                SelfUin = config.SelfUin,
                MobileQQPath = config.MobileQQPath,
                ChatPicPath = config.ChatPicPath,
            },
        };
    }

    internal static DatabaseConfig CreateIcalinguaDatabaseConfig(IcalinguaDatabaseConfig config)
    {
        return new DatabaseConfig
        {
            Type = DatabasePlatformType.Icalingua,
            Icalingua = new IcalinguaDatabaseConfig
            {
                DatabasePath = config.DatabasePath,
                DataPath = config.DataPath,
                SelfUin = config.SelfUin,
            },
        };
    }
}
