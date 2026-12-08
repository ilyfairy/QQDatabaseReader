using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace QQDatabaseExplorer.Models;

/// <summary>
/// 应用程序配置，用于保存和恢复已打开的数据库状态。
/// 只保存用户在界面上输入的内容。
/// </summary>
public class AppConfig
{
    /// <summary>
    /// 已打开的数据库配置列表。当前界面一次只打开一个配置项，后续复合查询可扩展为多个同类配置。
    /// </summary>
    [JsonPropertyName("database")]
    public List<DatabaseConfig> Databases { get; set; } = [];
}

public class DatabaseConfig
{
    public DatabasePlatformType Type { get; set; } = DatabasePlatformType.QQNT;

    public QQNTDatabaseConfig? QQNT { get; set; }

    public PCQQDatabaseConfig? PCQQ { get; set; }

    public AndroidQQNTDatabaseConfig? AndroidQQNT { get; set; }

    public AndroidMobileQQDatabaseConfig? AndroidMobileQQ { get; set; }

    public IcalinguaDatabaseConfig? Icalingua { get; set; }

    public WeComDatabaseConfig? WeCom { get; set; }
}

public enum DatabasePlatformType
{
    PCQQ,
    QQNT,
    AndroidMobileQQ,
    AndroidQQNT,
    Icalingua,
    WeCom,
}

public class QQNTDatabaseConfig
{
    public string? NtDataPath { get; set; }

    public string? MessageDbPath { get; set; }

    public string? MessageDbPassword { get; set; }

    public string? GroupInfoDbPath { get; set; }

    public string? GroupInfoDbPassword { get; set; }

    public string? GroupMessageFtsDbPath { get; set; }

    public string? GroupMessageFtsDbPassword { get; set; }

    public string? BuddyMessageFtsDbPath { get; set; }

    public string? BuddyMessageFtsDbPassword { get; set; }

    public string? ProfileInfoDbPath { get; set; }

    public string? ProfileInfoDbPassword { get; set; }

    /// <summary>
    /// SQLCipher 的 HMAC 算法, 这一组数据库共用. 为空表示 HMAC_SHA1 (旧配置没有这一项)
    /// </summary>
    public QQNtHmacAlgorithm? CipherHmacAlgorithm { get; set; }

    /// <summary>
    /// 本人 QQ 号, 可选. 为空时自动识别; 填了就以它为准 (换成 nt_uid 后判断哪些消息是自己发的)
    /// </summary>
    public string? SelfUin { get; set; }
}

public enum QQNtHmacAlgorithm
{
    [JsonStringEnumMemberName("HMAC_SHA1")]
    HmacSha1,

    [JsonStringEnumMemberName("HMAC_SHA512")]
    HmacSha512,
}

public static class QQNtHmacAlgorithmExtensions
{
    public static HashAlgorithmName ToHashAlgorithmName(this QQNtHmacAlgorithm? algorithm) =>
        algorithm is QQNtHmacAlgorithm.HmacSha512 ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA1;

    /// <summary>不支持的算法 (界面上没有的选项) 返回 null</summary>
    public static QQNtHmacAlgorithm? ToQQNtHmacAlgorithm(this HashAlgorithmName? algorithm) =>
        algorithm == HashAlgorithmName.SHA512 ? QQNtHmacAlgorithm.HmacSha512
        : algorithm == HashAlgorithmName.SHA1 ? QQNtHmacAlgorithm.HmacSha1
        : null;
}

public class AndroidQQNTDatabaseConfig : QQNTDatabaseConfig
{
    public string? MobileQQPath { get; set; }

    public string? ChatPicPath { get; set; }

    public string? NtUid { get; set; }

    public string? Rand { get; set; }
}

public class PCQQDatabaseConfig
{
    public string? MessageDbPath { get; set; }

    public string? MessageDbKey { get; set; }

    public string? InfoDbPath { get; set; }

    public string? InfoDbKey { get; set; }

    public string? DataPath { get; set; }

    /// <summary>本人 QQ 号, 可选. 为空时从路径或消息自动识别</summary>
    public string? SelfUin { get; set; }
}

public class AndroidMobileQQDatabaseConfig
{
    public string? RootPath { get; set; }

    public string? SelfUin { get; set; }

    public string? MobileQQPath { get; set; }

    public string? ChatPicPath { get; set; }
}

public class WeComDatabaseConfig
{
    public string? MessageDbPath { get; set; }

    /// <summary>账号目录 (含 Data、Cache、CacheMapping)；为空时取 message.db 上两级目录。</summary>
    public string? DataPath { get; set; }

    /// <summary>32 位十六进制密钥；为空时从正在运行的企业微信读取。</summary>
    public string? Key { get; set; }
}

public class IcalinguaDatabaseConfig
{
    public string? DatabasePath { get; set; }

    public string? DataPath { get; set; }

    /// <summary>本人 QQ 号, 可选. 为空时取库文件名 eqq&lt;号码&gt;.db 里的号码</summary>
    public string? SelfUin { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppConfig))]
public sealed partial class AppConfigJsonContext : JsonSerializerContext;
