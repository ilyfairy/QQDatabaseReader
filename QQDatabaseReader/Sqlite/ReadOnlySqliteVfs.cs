using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SQLitePCL;

namespace QQDatabaseReader.Sqlite;

public interface IReadOnlySqliteFile : IDisposable
{
    long Length { get; }
    int Read(long offset, Span<byte> destination);
}

/// <summary>
/// 与 PCQQ 的 xRead 解密方式一致，将只读页面源交给 SQLite。此 VFS 拒绝全部文件创建、写入及删除；
/// 页面源负责提供已提交 WAL 的视图，SQLite 不会在原目录创建 WAL、SHM 或临时文件。
/// </summary>
public sealed unsafe class ReadOnlySqliteVfs : IDisposable
{
    private const int IoError = 10;
    private const int ShortRead = IoError | (2 << 8);
    private readonly object _gate = new();
    private readonly IReadOnlySqliteFile _source;
    private sqlite3_vfs* _vfs;
    private readonly sqlite3_vfs* _original;
    private GCHandle _handle;
    private int _openFiles;
    private bool _disposed;
    public string Name { get; } = "readonly-pages-" + Guid.NewGuid().ToString("N");

    private static readonly sqlite3_io_methods Methods = new()
    {
        iVersion = 1,
        xClose = &Close,
        xRead = &Read,
        xWrite = &Write,
        xTruncate = &Truncate,
        xSync = &Sync,
        xFileSize = &FileSize,
        xLock = &Lock,
        xUnlock = &Lock,
        xCheckReservedLock = &CheckLock,
        xFileControl = &FileControl,
        xSectorSize = &SectorSize,
        xDeviceCharacteristics = &DeviceCharacteristics,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct FileState { public sqlite3_file Base; public nint Handle; }

    public ReadOnlySqliteVfs(IReadOnlySqliteFile source)
    {
        _source = source;
        _original = (sqlite3_vfs*)raw.sqlite3_vfs_find(null);
        if (_original == null)
            throw new InvalidOperationException("SQLite 默认 VFS 未初始化。");
        _handle = GCHandle.Alloc(this);
        _vfs = (sqlite3_vfs*)NativeMemory.AllocZeroed((nuint)sizeof(sqlite3_vfs));
        *_vfs = new sqlite3_vfs
        {
            iVersion = 1,
            szOsFile = sizeof(FileState),
            mxPathname = _original->mxPathname,
            zName = (byte*)Marshal.StringToCoTaskMemUTF8(Name),
            pAppData = (void*)GCHandle.ToIntPtr(_handle),
            xOpen = &Open,
            xDelete = &Delete,
            xAccess = &Access,
            xFullPathname = &FullPath,
            xDlOpen = &DlOpen,
            xDlError = &DlError,
            xDlSym = &DlSym,
            xDlClose = &DlClose,
            xRandomness = &Randomness,
            xSleep = &Sleep,
            xCurrentTime = &CurrentTime,
            xGetLastError = &GetLastError,
        };
        var rc = raw.sqlite3_vfs_register((nint)_vfs, 0);
        if (rc != raw.SQLITE_OK)
        {
            Dispose();
            throw new InvalidOperationException($"注册只读 VFS 失败：{rc}");
        }
    }

    private static ReadOnlySqliteVfs Owner(sqlite3_vfs* vfs) => (ReadOnlySqliteVfs)GCHandle.FromIntPtr((nint)vfs->pAppData).Target!;
    private static ReadOnlySqliteVfs Owner(sqlite3_file* file) => (ReadOnlySqliteVfs)GCHandle.FromIntPtr(((FileState*)file)->Handle).Target!;

    [UnmanagedCallersOnly]
    private static int Open(sqlite3_vfs* vfs, SqliteUtf8String name, sqlite3_file* file, int flags, int* outputFlags)
    {
        try
        {
            if ((flags & raw.SQLITE_OPEN_MAIN_DB) == 0 || (flags & (raw.SQLITE_OPEN_CREATE | raw.SQLITE_OPEN_READWRITE)) != 0)
                return raw.SQLITE_READONLY;
            var owner = Owner(vfs);
            lock (owner._gate)
            {
                if (owner._disposed)
                    return raw.SQLITE_CANTOPEN;
                ((FileState*)file)->Handle = (nint)vfs->pAppData;
                file->pMethods = (sqlite3_io_methods*)Unsafe.AsPointer(ref Unsafe.AsRef(in Methods));
                owner._openFiles++;
            }
            if (outputFlags != null)
                *outputFlags = raw.SQLITE_OPEN_READONLY;
            return raw.SQLITE_OK;
        }
        catch
        {
            return IoError;
        }
    }

    [UnmanagedCallersOnly]
    private static int Close(sqlite3_file* file)
    {
        try
        {
            var owner = Owner(file);
            lock (owner._gate)
            {
                owner._openFiles--;
                owner.FreeIfClosed();
            }
            return raw.SQLITE_OK;
        }
        catch
        {
            return IoError;
        }
    }

    [UnmanagedCallersOnly]
    private static int Read(sqlite3_file* file, void* buffer, int length, long offset)
    {
        try
        {
            if (length < 0 || offset < 0)
                return IoError;
            var output = new Span<byte>(buffer, length);
            output.Clear();
            return Owner(file)._source.Read(offset, output) == length ? raw.SQLITE_OK : ShortRead;
        }
        catch
        {
            return IoError;
        }
    }

    [UnmanagedCallersOnly] private static int Write(sqlite3_file* f, void* b, int n, long o) => raw.SQLITE_READONLY;
    [UnmanagedCallersOnly] private static int Truncate(sqlite3_file* f, long n) => raw.SQLITE_READONLY;
    [UnmanagedCallersOnly] private static int Sync(sqlite3_file* f, int flags) => raw.SQLITE_OK;
    [UnmanagedCallersOnly]
    private static int FileSize(sqlite3_file* f, long* size)
    {
        try
        {
            *size = Owner(f)._source.Length;
            return raw.SQLITE_OK;
        }
        catch
        {
            return IoError;
        }
    }
    [UnmanagedCallersOnly] private static int Lock(sqlite3_file* f, int level) => raw.SQLITE_OK;
    [UnmanagedCallersOnly]
    private static int CheckLock(sqlite3_file* f, int* result)
    {
        *result = 0;
        return raw.SQLITE_OK;
    }
    [UnmanagedCallersOnly] private static int FileControl(sqlite3_file* f, int op, void* arg) => raw.SQLITE_NOTFOUND;
    [UnmanagedCallersOnly] private static int SectorSize(sqlite3_file* f) => 4096;
    [UnmanagedCallersOnly] private static int DeviceCharacteristics(sqlite3_file* f) => 0x2000; // SQLITE_IOCAP_IMMUTABLE
    [UnmanagedCallersOnly] private static int Delete(sqlite3_vfs* v, SqliteUtf8String n, int sync) => raw.SQLITE_READONLY;
    [UnmanagedCallersOnly]
    private static int Access(sqlite3_vfs* v, SqliteUtf8String n, int flags, int* result)
    {
        *result = 0;
        return raw.SQLITE_OK;
    }
    [UnmanagedCallersOnly]
    private static int FullPath(sqlite3_vfs* v, SqliteUtf8String n, int count, byte* output)
    {
        var p = Owner(v)._original;
        return p->xFullPathname(p, n, count, output);
    }
    [UnmanagedCallersOnly]
    private static void* DlOpen(sqlite3_vfs* v, SqliteUtf8String n)
    {
        var p = Owner(v)._original;
        return p->xDlOpen(p, n);
    }
    [UnmanagedCallersOnly]
    private static void DlError(sqlite3_vfs* v, int count, SqliteUtf8String output)
    {
        var p = Owner(v)._original;
        p->xDlError(p, count, output);
    }
    [UnmanagedCallersOnly]
    private static delegate* unmanaged<void> DlSym(sqlite3_vfs* v, void* h, SqliteUtf8String n)
    {
        var p = Owner(v)._original;
        return p->xDlSym(p, h, n);
    }
    [UnmanagedCallersOnly]
    private static void DlClose(sqlite3_vfs* v, void* h)
    {
        var p = Owner(v)._original;
        p->xDlClose(p, h);
    }
    [UnmanagedCallersOnly]
    private static int Randomness(sqlite3_vfs* v, int count, char* output)
    {
        var p = Owner(v)._original;
        return p->xRandomness(p, count, output);
    }
    [UnmanagedCallersOnly]
    private static int Sleep(sqlite3_vfs* v, int n)
    {
        var p = Owner(v)._original;
        return p->xSleep(p, n);
    }
    [UnmanagedCallersOnly]
    private static int CurrentTime(sqlite3_vfs* v, double* value)
    {
        var p = Owner(v)._original;
        return p->xCurrentTime(p, value);
    }
    [UnmanagedCallersOnly]
    private static int GetLastError(sqlite3_vfs* v, int count, char* output)
    {
        var p = Owner(v)._original;
        return p->xGetLastError(p, count, output);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            raw.sqlite3_vfs_unregister((nint)_vfs);
            FreeIfClosed();
        }
    }

    private void FreeIfClosed()
    {
        if (!_disposed || _openFiles != 0 || _vfs == null)
            return;
        _source.Dispose();
        Marshal.FreeCoTaskMem((nint)_vfs->zName.ptr);
        NativeMemory.Free(_vfs);
        _vfs = null;
        _handle.Free();
    }
}
