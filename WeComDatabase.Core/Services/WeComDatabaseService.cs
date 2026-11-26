using System.Data.Common;
using QQDatabaseReader;
using QQDatabaseReader.Sqlite;
using WeComDatabase.Core.Services.Crypto;

namespace WeComDatabase.Core.Services;

/// <summary>只读打开企业微信数据库；解密后的页面只在内存中，不生成明文副本。</summary>
public static class WeComDatabaseService
{
    private const int MaxReadAttempts = 3;

    public static bool IsPlainDatabase(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[16];
        return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && WxSqlite3Cipher.IsPlain(header);
    }

    public static bool IsKeyValid(string path, ReadOnlySpan<byte> key) => WxSqlite3Cipher.IsKeyValid(path, key);

    internal static (RawDatabase Database, WeComPageSource Source) OpenRaw(string path, ReadOnlySpan<byte> key)
    {
        // RawDatabase 的静态构造负责初始化 SQLite 提供程序，只读 VFS 注册前必须先完成。
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(RawDatabase).TypeHandle);
        var source = WeComPageSource.Open(path, key);
        ReadOnlySqliteVfs vfs;
        try
        {
            vfs = new ReadOnlySqliteVfs(source);
        }
        catch
        {
            source.Dispose();
            throw;
        }
        // RawDatabase 接管 VFS，VFS 接管页面源。
        var database = new RawDatabase(path, vfs);
        try
        {
            database.Initialize();
            return (database, source);
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>在一个一致的快照上执行读取；读取期间企业微信做了 checkpoint 时重新取快照再读。</summary>
    internal static T Read<T>(string path, ReadOnlySpan<byte> key, Func<DbConnection, T> read)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (database, source) = OpenRaw(path, key);
            // 页面源随 database 一起释放，所以一致性检查要在 using 块里完成。
            using (database)
            using (var connection = new QQNTDbConnection(database.Database, path))
            {
                try
                {
                    connection.Open();
                    var result = read(connection);
                    if (source.IsCurrent())
                        return result;
                }
                catch (Exception error) when (error is DbException or InvalidDataException or InvalidOperationException && !source.IsCurrent())
                {
                    // 读取期间被 checkpoint 改写，换新快照重读。
                }
            }
            if (attempt >= MaxReadAttempts)
                throw new WeComSnapshotChangedException();
        }
    }
}
