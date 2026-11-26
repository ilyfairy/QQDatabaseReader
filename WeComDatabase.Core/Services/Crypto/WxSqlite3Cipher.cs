using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WeComDatabase.Core.Services.Crypto;

/// <summary>
/// wxSQLite3 AES-128-CBC 的逐页解密。企业微信 message.db、user.db 和 session.db 使用同一把原始密钥。
/// 实例复用同一个 AES 对象，不是线程安全的，由页面源加锁调用。
/// </summary>
internal sealed class WxSqlite3Cipher : IDisposable
{
    private const int Modulus = 2_147_483_399;
    private static ReadOnlySpan<byte> PlainHeader => "SQLite format 3\0"u8;

    private readonly byte[] _key;
    private readonly Aes _aes = Aes.Create();
    private readonly byte[] _material = new byte[24];

    public WxSqlite3Cipher(ReadOnlySpan<byte> key)
    {
        if (key.Length != 16)
            throw new InvalidDataException("企业微信数据库需要 16 字节密钥。");
        _key = key.ToArray();
    }

    public static bool IsPlain(ReadOnlySpan<byte> header) => header.StartsWith(PlainHeader);

    /// <summary>从首页前 32 字节读页大小：wxSQLite3 保留了明文的第 16~23 字节。</summary>
    public static int ReadPageSize(ReadOnlySpan<byte> header)
    {
        if (header.Length < 32)
            throw new InvalidDataException("数据库文件头部不足 32 字节。");
        var encoded = BinaryPrimitives.ReadUInt16BigEndian(header[16..]);
        var pageSize = encoded == 1 ? 65536 : encoded;
        if (pageSize < 512 || (pageSize & (pageSize - 1)) != 0)
            throw new InvalidDataException($"数据库页大小无效：{pageSize}。");
        return pageSize;
    }

    /// <summary>只解密首页第一个分组，与保留的明文片段比较；打开前校验用它。</summary>
    public static bool IsKeyValid(ReadOnlySpan<byte> header, ReadOnlySpan<byte> key)
    {
        if (header.Length < 32 || key.Length != 16 || IsPlain(header))
            return false;
        using var tester = new KeyTester(header);
        return tester.Test(key);
    }

    /// <summary>对同一个文件头反复测试候选密钥，复用 AES 对象；密钥探测会测试大量候选。</summary>
    internal sealed class KeyTester : IDisposable
    {
        private readonly Aes _aes = Aes.Create();
        private readonly byte[] _block = new byte[16];
        private readonly byte[] _expected;
        private readonly byte[] _iv = InitialVector(1);
        private readonly byte[] _material = new byte[24];

        public KeyTester(ReadOnlySpan<byte> header)
        {
            if (header.Length < 32)
                throw new InvalidDataException("数据库文件头部不足 32 字节。");
            header[8..16].CopyTo(_block);
            header[24..32].CopyTo(_block.AsSpan(8));
            _expected = header[16..24].ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(_material.AsSpan(16), 1);
            "sAlT"u8.CopyTo(_material.AsSpan(20));
        }

        public bool Test(ReadOnlySpan<byte> key)
        {
            key.CopyTo(_material);
            Span<byte> pageKey = stackalloc byte[16];
            MD5.HashData(_material, pageKey);
            _aes.SetKey(pageKey);
            Span<byte> plain = stackalloc byte[16];
            _aes.DecryptCbc(_block, _iv, plain, PaddingMode.None);
            return plain[..8].SequenceEqual(_expected);
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_material);
            _aes.Dispose();
        }
    }

    public static bool IsKeyValid(string path, ReadOnlySpan<byte> key)
    {
        Span<byte> header = stackalloc byte[32];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && IsKeyValid(header, key);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>把一页密文解密到 <paramref name="destination"/>；首页按 wxSQLite3 布局还原 SQLite 文件头。</summary>
    public void DecryptPage(int pageNumber, ReadOnlySpan<byte> encrypted, Span<byte> destination)
    {
        if (encrypted.Length % 16 != 0 || destination.Length < encrypted.Length)
            throw new InvalidDataException($"第 {pageNumber} 页长度无效。");
        if (pageNumber != 1)
        {
            Decrypt(pageNumber, encrypted, destination);
            return;
        }

        // 首页的第 16~23 字节以明文保存，对应密文被移到了第 8~15 字节。
        var shortened = encrypted.Length - 16;
        var buffer = new byte[shortened];
        encrypted[8..16].CopyTo(buffer);
        encrypted[24..].CopyTo(buffer.AsSpan(8));
        Decrypt(1, buffer, destination[16..]);
        if (!destination.Slice(16, 8).SequenceEqual(encrypted[16..24]))
            throw new InvalidDataException("数据库首页校验失败，密钥与数据库不匹配。");
        PlainHeader.CopyTo(destination);
    }

    private void Decrypt(int pageNumber, ReadOnlySpan<byte> encrypted, Span<byte> destination)
    {
        _key.CopyTo(_material, 0);
        BinaryPrimitives.WriteInt32LittleEndian(_material.AsSpan(16), pageNumber);
        "sAlT"u8.CopyTo(_material.AsSpan(20));
        Span<byte> pageKey = stackalloc byte[16];
        MD5.HashData(_material, pageKey);
        _aes.SetKey(pageKey);
        _aes.DecryptCbc(encrypted, InitialVector(pageNumber), destination, PaddingMode.None);
    }

    private static byte[] InitialVector(int seed)
    {
        var value = (long)seed + 1;
        Span<byte> material = stackalloc byte[16];
        for (var index = 0; index < 4; index++)
        {
            var quotient = value / 52_774;
            value = 40_692 * (value - 52_774 * quotient) - 3_791 * quotient;
            if (value < 0)
                value += Modulus;
            BinaryPrimitives.WriteUInt32LittleEndian(material[(index * 4)..], (uint)value);
        }
        return MD5.HashData(material);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_key);
        CryptographicOperations.ZeroMemory(_material);
        _aes.Dispose();
    }
}
