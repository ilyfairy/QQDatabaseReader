using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using QQDatabaseReader.Sqlite;

namespace WeComDatabase.Core.Services.Crypto;

/// <summary>企业微信在快照读取期间做了 checkpoint 或重置了 WAL，需要重新取快照后再查询。</summary>
public sealed class WeComSnapshotChangedException() : IOException("企业微信数据库在读取期间发生了变化。");

/// <summary>
/// 按 SQLite 请求从原库和 WAL 读取并解密页面，内存里只保存已提交 WAL 帧的位置。
/// 企业微信仍在写库时，checkpoint 会改写原库页面、WAL 重置会覆盖旧帧，所以每次查询后都用
/// <see cref="IsCurrent"/> 检查 -shm 中的 salt 和 checkpoint 进度，确认这次读到的仍是同一个快照。
/// 不写明文库、不创建 -shm，也不在数据库目录生成任何文件。
/// </summary>
internal sealed class WeComPageSource : IReadOnlySqliteFile
{
    private const int MaxSnapshotAttempts = 5;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly SafeFileHandle _main;
    private readonly SafeFileHandle? _wal;
    private readonly WxSqlite3Cipher? _cipher;
    private readonly Dictionary<int, long> _walPages = new();
    private readonly byte[] _encrypted;
    private readonly FileStamp _mainStamp;
    private readonly ShmState? _shm;
    private bool _disposed;

    private readonly record struct FileStamp(long Length, DateTime LastWriteTime)
    {
        public static FileStamp Read(SafeFileHandle handle) => new(RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle));
    }

    /// <summary>-shm 头里与快照一致性有关的字段：WAL salt 与 checkpoint 已尝试回写到的帧号。</summary>
    private readonly record struct ShmState(ulong Salt, uint BackfillAttempted, uint Change)
    {
        public static ShmState? Read(string databasePath)
        {
            Span<byte> header = stackalloc byte[136];
            try
            {
                using var stream = new FileStream(databasePath + "-shm", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || header[12] == 0)
                    return null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            // 两份索引头不一致说明写入方正在更新，按“状态未知”处理。
            if (!header[..48].SequenceEqual(header[48..96]))
                return new(0, uint.MaxValue, 0);
            return new(BinaryPrimitives.ReadUInt64LittleEndian(header[32..]), BinaryPrimitives.ReadUInt32LittleEndian(header[128..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
        }
    }

    public int PageSize { get; }
    public long Length { get; }
    internal long PageCount => Length / PageSize;

    /// <summary>快照里已提交的 WAL 帧数，以及这些帧所属的 WAL 轮次 (salt)。</summary>
    internal int CommittedFrames { get; }
    internal ulong? WalSalt { get; }
    private readonly int[] _framePages;

    private WeComPageSource(string path, SafeFileHandle main, SafeFileHandle? wal, WxSqlite3Cipher? cipher, int pageSize)
    {
        _path = path;
        _main = main;
        _wal = wal;
        _cipher = cipher;
        PageSize = pageSize;
        _encrypted = new byte[pageSize];
        _mainStamp = FileStamp.Read(main);
        _shm = ShmState.Read(path);
        var mainLength = _mainStamp.Length / pageSize * pageSize;
        var (frames, length, salt) = wal is null ? ([], mainLength, null) : IndexWal(wal, pageSize, mainLength);
        _framePages = frames;
        CommittedFrames = frames.Length;
        WalSalt = salt;
        Length = length;
    }

    public static WeComPageSource Open(string path, ReadOnlySpan<byte> key)
    {
        for (var attempt = 0; ; attempt++)
        {
            var source = OpenOnce(path, key);
            try
            {
                if (source.IsSnapshotConsistent() && source.IsCurrent())
                    return source;
            }
            catch
            {
                source.Dispose();
                throw;
            }
            source.Dispose();
            if (attempt + 1 >= MaxSnapshotAttempts)
                throw new IOException("企业微信数据库正在频繁写入，无法取得一致的只读快照，请稍后刷新。");
            Thread.Sleep(50 * (attempt + 1));
        }
    }

    private static WeComPageSource OpenOnce(string path, ReadOnlySpan<byte> key)
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        var main = File.OpenHandle(path, FileMode.Open, FileAccess.Read, share);
        SafeFileHandle? wal = null;
        WxSqlite3Cipher? cipher = null;
        try
        {
            Span<byte> header = stackalloc byte[32];
            if (RandomAccess.Read(main, header, 0) < header.Length)
                throw new InvalidDataException("数据库首页不完整。");
            var plain = WxSqlite3Cipher.IsPlain(header);
            var pageSize = plain ? PlainPageSize(header) : WxSqlite3Cipher.ReadPageSize(header);
            if (!plain)
            {
                if (key.Length == 0)
                    throw new InvalidDataException("企业微信数据库需要 16 字节密钥。");
                if (!WxSqlite3Cipher.IsKeyValid(header, key))
                    throw new InvalidDataException("密钥与企业微信数据库不匹配。");
                cipher = new WxSqlite3Cipher(key);
            }
            try
            {
                wal = File.OpenHandle(path + "-wal", FileMode.Open, FileAccess.Read, share);
            }
            catch (FileNotFoundException)
            {
            }
            return new WeComPageSource(path, main, wal, cipher, pageSize);
        }
        catch
        {
            cipher?.Dispose();
            wal?.Dispose();
            main.Dispose();
            throw;
        }
    }

    private static int PlainPageSize(ReadOnlySpan<byte> header)
    {
        var encoded = BinaryPrimitives.ReadUInt16BigEndian(header[16..]);
        return encoded == 1 ? 65536 : encoded is >= 512 && (encoded & (encoded - 1)) == 0 ? encoded : throw new InvalidDataException("数据库页大小无效。");
    }

    /// <summary>
    /// 只收录校验和连续、属于当前 salt 且已提交的帧；WAL 头无效时与 SQLite 一样视为没有 WAL。
    /// </summary>
    private (int[] Frames, long Length, ulong? Salt) IndexWal(SafeFileHandle wal, int pageSize, long mainLength)
    {
        var walLength = RandomAccess.GetLength(wal);
        Span<byte> header = stackalloc byte[32];
        if (walLength < 32 || RandomAccess.Read(wal, header, 0) < 32)
            return ([], mainLength, null);
        var magic = BinaryPrimitives.ReadUInt32BigEndian(header);
        if ((magic & ~1U) != 0x377f0682U || BinaryPrimitives.ReadInt32BigEndian(header[8..]) != pageSize)
            return ([], mainLength, null);
        var bigEndian = (magic & 1) != 0;
        var checksum = WalChecksum(header[..24], bigEndian, (0, 0));
        if (checksum != (BinaryPrimitives.ReadUInt32BigEndian(header[24..]), BinaryPrimitives.ReadUInt32BigEndian(header[28..])))
            return ([], mainLength, null);

        var salt = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        var frameSize = 24 + pageSize;
        var frame = new byte[frameSize];
        var frames = new List<int>();
        var pending = new List<(int Page, long Offset)>();
        var length = mainLength;
        for (long offset = 32; offset + frameSize <= walLength; offset += frameSize)
        {
            if (RandomAccess.Read(wal, frame, offset) < frameSize || BinaryPrimitives.ReadUInt64LittleEndian(frame.AsSpan(8)) != salt)
                break;
            checksum = WalChecksum(frame.AsSpan(0, 8), bigEndian, checksum);
            checksum = WalChecksum(frame.AsSpan(24), bigEndian, checksum);
            if (checksum != (BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(16)), BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(20))))
                break;
            var page = BinaryPrimitives.ReadInt32BigEndian(frame);
            var committedPages = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4));
            if (page <= 0)
                break;
            pending.Add((page, offset + 24));
            if (committedPages == 0)
                continue;
            foreach (var (pendingPage, pageOffset) in pending)
            {
                _walPages[pendingPage] = pageOffset;
                frames.Add(pendingPage);
            }
            pending.Clear();
            length = (long)committedPages * pageSize;
        }
        return (frames.ToArray(), length, frames.Count == 0 ? null : salt);
    }

    private static (uint, uint) WalChecksum(ReadOnlySpan<byte> data, bool bigEndian, (uint First, uint Second) value)
    {
        var (first, second) = value;
        for (var offset = 0; offset < data.Length; offset += 8)
        {
            first += (bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[offset..])) + second;
            second += (bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..])) + first;
        }
        return (first, second);
    }

    /// <summary>取快照时 checkpoint 还没有越过本快照的最后一帧，原库里其余页面才与 WAL 视图一致。</summary>
    private bool IsSnapshotConsistent() =>
        _shm is not { } shm || shm.BackfillAttempted != uint.MaxValue && (WalSalt is null || shm.Salt == WalSalt) && shm.BackfillAttempted <= CommittedFrames;

    /// <summary>自取快照以来，原库是否没有被 checkpoint 改写到本快照之外的内容、已读取的 WAL 帧是否仍在。</summary>
    public bool IsCurrent()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ShmState.Read(_path) is not { } now)
                return _shm is null && FileStamp.Read(_main) == _mainStamp;
            if (now.BackfillAttempted == uint.MaxValue)
                return false;
            if (_shm is { } then && then.Salt == now.Salt)
                return now.BackfillAttempted <= CommittedFrames;
            // 新的 WAL 轮次：只要还没有回写任何帧，原库就没有变化。
            return WalSalt is null && now.BackfillAttempted == 0 && FileStamp.Read(_main) == _mainStamp;
        }
    }

    /// <summary>取快照之后企业微信是否又提交过写入 (-shm 的变更计数、salt 或原库变化)。</summary>
    public bool HasChanges()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = ShmState.Read(_path);
            if (now != _shm || FileStamp.Read(_main) != _mainStamp)
                return true;
            // 没有 -shm 时企业微信没有打开这个库，只需要看 WAL 是否出现或变化。
            return now is null && (File.Exists(_path + "-wal") ? new FileInfo(_path + "-wal").Length : -1) != (_wal is null ? -1 : RandomAccess.GetLength(_wal));
        }
    }

    /// <summary>上一个快照之后新写入的页面；无法确定时返回 null，调用方需要全量比较。</summary>
    internal IReadOnlySet<int>? PagesWrittenSince(WeComPageSource previous)
    {
        if (previous.PageSize != PageSize)
            return null;
        if (previous.WalSalt is { } salt ? salt == WalSalt && previous.CommittedFrames <= CommittedFrames : previous._mainStamp == _mainStamp)
            return _framePages.Skip(previous.WalSalt is null ? 0 : previous.CommittedFrames).ToHashSet();
        return null;
    }

    /// <summary>解密后的一整页，供 B-tree 扫描使用。</summary>
    internal byte[] ReadTablePage(int number)
    {
        var page = new byte[PageSize];
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ReadPage(number, page);
        }
        return page;
    }

    public int Read(long offset, Span<byte> destination)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var available = (int)Math.Clamp(Length - offset, 0, destination.Length);
            if (available == 0)
                return 0;
            byte[]? page = null;
            var copied = 0;
            while (copied < available)
            {
                var position = offset + copied;
                var within = (int)(position % PageSize);
                var count = Math.Min(available - copied, PageSize - within);
                if (within == 0 && count == PageSize)
                {
                    ReadPage(checked((int)(position / PageSize + 1)), destination.Slice(copied, PageSize));
                }
                else
                {
                    page ??= new byte[PageSize];
                    ReadPage(checked((int)(position / PageSize + 1)), page);
                    page.AsSpan(within, count).CopyTo(destination[copied..]);
                }
                copied += count;
            }
            return available;
        }
    }

    private void ReadPage(int number, Span<byte> destination)
    {
        if (number <= 0 || number > PageCount)
            throw new InvalidDataException("SQLite 页面编号超出数据库范围。");
        var (file, offset) = _walPages.TryGetValue(number, out var walOffset) ? (_wal!, walOffset) : (_main, (long)(number - 1) * PageSize);
        var read = RandomAccess.Read(file, _encrypted, offset);
        if (read <= 0)
        {
            // 快照长度来自 WAL 提交帧，原库还没扩到这里时按 SQLite 的约定读出全零。
            destination[..PageSize].Clear();
            return;
        }
        if (read < PageSize)
            _encrypted.AsSpan(read).Clear();
        if (_cipher is null)
            _encrypted.CopyTo(destination);
        else
            _cipher.DecryptPage(number, _encrypted, destination);
        if (number == 1)
        {
            // WAL 已在页面源中合并，内存中的文件头改标为回滚日志模式，页数取快照长度。
            destination[18] = destination[19] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(destination[28..], checked((uint)PageCount));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _cipher?.Dispose();
            _wal?.Dispose();
            _main.Dispose();
        }
    }
}
