using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using WeComDatabase.Core;
using WeComDatabase.Core.Services;

namespace QQDatabaseExplorer.Services;

/// <summary>打开企业微信账号：解析路径、取得并校验密钥、建立读取器。</summary>
internal static class WeComDatabaseLoader
{
    public static bool IsValidKeyFormat(string value) => value.Trim() is { Length: 32 } key && key.All(Uri.IsHexDigit);

    /// <summary>账号目录：配置里有就用配置的，否则取 message.db 所在 Data 目录的上一级。</summary>
    public static string ResolveAccountDirectory(string messageDbPath, string? dataPath)
    {
        if (!string.IsNullOrWhiteSpace(dataPath))
            return Path.GetFullPath(dataPath);
        var dataDirectory = Path.GetDirectoryName(Path.GetFullPath(messageDbPath));
        return Path.GetDirectoryName(dataDirectory) ?? dataDirectory ?? string.Empty;
    }

    /// <summary>从当前用户正在运行、已登录的企业微信进程中读取 message.db 的密钥。</summary>
    public static Task<byte[]> ReadKeyAsync(string messageDbPath, IProgress<string>? progress, CancellationToken cancellationToken = default) =>
        KeyProbeService.ExtractAsync(Path.GetFullPath(messageDbPath), progress, cancellationToken);

    public static PreparedDatabaseConfig Prepare(WeComDatabaseConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.MessageDbPath))
            throw new InvalidDataException("请选择企业微信 message.db。");
        var messageDbPath = Path.GetFullPath(config.MessageDbPath);
        if (!File.Exists(messageDbPath))
            throw new FileNotFoundException($"企业微信 message.db 不存在：{messageDbPath}", messageDbPath);
        var accountDirectory = ResolveAccountDirectory(messageDbPath, config.DataPath);
        if (!Directory.Exists(accountDirectory))
            throw new DirectoryNotFoundException($"企业微信账号目录不存在：{accountDirectory}");

        byte[]? key = null;
        WeComMessageReader? reader = null;
        try
        {
            if (!WeComDatabaseService.IsPlainDatabase(messageDbPath))
            {
                key = string.IsNullOrWhiteSpace(config.Key)
                    ? ReadKeyAsync(messageDbPath, null).GetAwaiter().GetResult()
                    : ParseKey(config.Key);
                if (!WeComDatabaseService.IsKeyValid(messageDbPath, key))
                    throw new InvalidDataException("密钥与所选企业微信数据库不匹配。");
            }
            reader = new WeComMessageReader(messageDbPath, accountDirectory, key);
            reader.Initialize();

            // 只保存用户填写的密钥；留空时每次打开都从企业微信进程读取，不把读到的密钥写进配置。
            var savedConfig = new DatabaseConfig
            {
                Type = DatabasePlatformType.WeCom,
                WeCom = new WeComDatabaseConfig
                {
                    MessageDbPath = messageDbPath,
                    DataPath = accountDirectory,
                    Key = string.IsNullOrWhiteSpace(config.Key) ? null : config.Key.Trim().ToUpperInvariant(),
                },
            };
            return new PreparedDatabaseConfig(DatabasePlatformType.WeCom, savedConfig, null, null, null, null, null, null, null, null)
            {
                WeComMessageDatabase = reader,
            };
        }
        catch
        {
            reader?.Dispose();
            throw;
        }
        finally
        {
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] ParseKey(string value)
    {
        if (!IsValidKeyFormat(value))
            throw new InvalidDataException("企业微信数据库密钥应为 32 位十六进制文本。");
        return Convert.FromHexString(value.Trim());
    }
}
