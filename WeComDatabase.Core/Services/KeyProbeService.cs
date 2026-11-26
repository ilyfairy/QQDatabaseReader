using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WeComDatabase.Core.Services.Crypto;

namespace WeComDatabase.Core.Services;

/// <summary>
/// 在可信企业微信进程的私有可读写内存中查找能通过数据库首页校验的原始密钥。
/// 全部逻辑与阅读器一起编译，不依赖、不释放外部探针文件。
/// </summary>
public static class KeyProbeService
{
    private const string TrustedPublisherCommonName = "Tencent Technology (Shenzhen) Company Limited";
    private const ulong MaxScanBytes = 1024UL * 1024 * 1024;
    private const int ReadChunkBytes = 256 * 1024;
    private const int CarryBytes = 256;

    public static async Task<byte[]> ExtractAsync(string databasePath, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var prefix = await ReadPrefixAsync(databasePath, cancellationToken);
        progress?.Report("正在从已登录企业微信进程提取密钥…");
        string? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var candidate = await Task.Run(() => ScanProcesses(prefix, progress, cancellationToken), cancellationToken);
                if (candidate is not null)
                    return candidate;
                lastError = "当前企业微信进程中没有找到与数据库匹配的密钥。";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex.Message;
            }
            await Task.Delay(1000, cancellationToken);
        }
        throw new InvalidOperationException(lastError ?? "未能在当前企业微信进程中找到数据库密钥。");
    }

    private static byte[]? ScanProcesses(byte[] prefix, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        using var tester = new WxSqlite3Cipher.KeyTester(prefix);
        ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession);
        long scannedBytes = 0;
        var verifiedImages = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName("WXWork"))
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ProcessIdToSessionId((uint)process.Id, out var sessionId) && sessionId != currentSession)
                {
                    continue;
                }

                var imagePath = GetProcessImagePath(process.Id);
                if (imagePath is null)
                    continue;
                if (!verifiedImages.TryGetValue(imagePath, out var trusted))
                {
                    trusted = VerifyTencentSignedImage(imagePath);
                    verifiedImages[imagePath] = trusted;
                }
                if (!trusted)
                    continue;

                progress?.Report($"正在扫描企业微信进程 {process.Id}…");
                var key = ScanProcessMemory(process.Id, tester, ref scannedBytes, cancellationToken);
                if (key is not null)
                    return key;
                if (scannedBytes >= (long)MaxScanBytes)
                    break;
            }
        }
        return null;
    }

    private static byte[]? ScanProcessMemory(int processId, WxSqlite3Cipher.KeyTester tester, ref long scannedBytes, CancellationToken cancellationToken)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, (uint)processId);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            ulong address = 0;
            while (scannedBytes < (long)MaxScanBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var structSize = (nuint)Marshal.SizeOf<MemoryBasicInformation64>();
                if (VirtualQueryEx(process, (nint)address, out var region, structSize) == 0)
                    break;
                var regionStart = region.BaseAddress;
                var regionEnd = regionStart + region.RegionSize;
                if (regionEnd <= address)
                    break;
                var readablePrivateMemory = region.State == MemCommit &&
                    region.Type == MemPrivate &&
                    (region.Protect & 0xff) is PageReadWrite or PageWriteCopy &&
                    (region.Protect & (PageGuard | PageNoAccess)) == 0;
                if (readablePrivateMemory)
                {
                    var carry = new byte[CarryBytes];
                    var carryLength = 0;
                    var cursor = regionStart;
                    while (cursor < regionEnd && scannedBytes < (long)MaxScanBytes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var requested = (int)Math.Min((ulong)ReadChunkBytes, regionEnd - cursor);
                        var buffer = new byte[requested];
                        if (ReadProcessMemory(process, (nint)cursor, buffer, (nuint)requested, out var read) && read > 0)
                        {
                            var actual = (int)Math.Min(read, (nuint)requested);
                            scannedBytes += actual;
                            if (carryLength > 0)
                            {
                                var combined = new byte[carryLength + actual];
                                carry.AsSpan(0, carryLength).CopyTo(combined);
                                buffer.AsSpan(0, actual).CopyTo(combined.AsSpan(carryLength));
                                var found = FindKeyInBytes(combined, tester, cancellationToken);
                                if (found is not null)
                                    return found;
                            }
                            else
                            {
                                var found = FindKeyInBytes(buffer.AsSpan(0, actual), tester, cancellationToken);
                                if (found is not null)
                                    return found;
                            }
                            var keep = Math.Min(CarryBytes, actual);
                            carryLength = keep;
                            buffer.AsSpan(actual - keep, keep).CopyTo(carry);
                        }
                        cursor += (ulong)requested;
                    }
                }
                address = regionEnd;
            }
        }
        finally
        {
            CloseHandle(process);
        }
        return null;
    }

    private static byte[]? FindKeyInBytes(ReadOnlySpan<byte> bytes, WxSqlite3Cipher.KeyTester tester, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset <= bytes.Length - 16; offset += 8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = bytes.Slice(offset, 16);
            var nonAscii = 0;
            var distinct = 0;
            for (var index = 0; index < key.Length; index++)
            {
                if (key[index] is < 0x20 or > 0x7e)
                    nonAscii++;
                var duplicate = false;
                for (var previous = 0; previous < index; previous++)
                {
                    if (key[previous] == key[index])
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                    distinct++;
            }
            if (nonAscii >= 3 && distinct >= 11 && tester.Test(key))
            {
                return key.ToArray();
            }
        }
        return null;
    }

    private static async Task<byte[]> ReadPrefixAsync(string databasePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var prefix = new byte[32];
        var read = await stream.ReadAsync(prefix, cancellationToken);
        if (read != prefix.Length)
            throw new InvalidDataException("数据库首页不足 32 字节。");
        return prefix;
    }

    private static string? GetProcessImagePath(int processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            var buffer = new StringBuilder(32768);
            uint length = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(process, 0, buffer, ref length) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool VerifyTencentSignedImage(string imagePath)
    {
        if (!Path.GetFileName(imagePath).Equals("WXWork.exe", StringComparison.OrdinalIgnoreCase))
            return false;
        var pathPointer = Marshal.StringToHGlobalUni(imagePath);
        var fileInfoPointer = IntPtr.Zero;
        var dataPointer = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPointer,
            };
            fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceFile,
                File = fileInfoPointer,
                StateAction = WtdStateActionVerify,
                ProviderFlags = WtdCacheOnlyUrlRetrieval,
            };
            dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data, dataPointer, false);
            var action = WinTrustActionGenericVerifyV2;
            var status = WinVerifyTrust(IntPtr.Zero, ref action, dataPointer);
            // 二阶段调用需要保留 WINTRUST_DATA 的 hWVTStateData，暂不关闭状态。
            if (status != 0)
                return false;

            data = Marshal.PtrToStructure<WinTrustData>(dataPointer);
            var provider = WTHelperProvDataFromStateData(data.StateData);
            var signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            var providerCertificate = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
            var certificate = providerCertificate == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(providerCertificate, 8);
            var nameLength = certificate == IntPtr.Zero ? 0 : CertGetNameStringW(certificate, CertNameSimpleDisplay, 0, IntPtr.Zero, null, 0);
            if (nameLength <= 1)
                return false;
            var name = new StringBuilder((int)nameLength);
            return CertGetNameStringW(certificate, CertNameSimpleDisplay, 0, IntPtr.Zero, name, nameLength) > 1 &&
                name.ToString().Equals(TrustedPublisherCommonName, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (dataPointer != IntPtr.Zero)
            {
                var data = Marshal.PtrToStructure<WinTrustData>(dataPointer);
                data.StateAction = WtdStateActionClose;
                Marshal.StructureToPtr(data, dataPointer, false);
                var action = WinTrustActionGenericVerifyV2;
                WinVerifyTrust(IntPtr.Zero, ref action, dataPointer);
            }
            if (fileInfoPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(fileInfoPointer);
            if (dataPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(dataPointer);
            Marshal.FreeHGlobal(pathPointer);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const uint MemCommit = 0x1000;
    private const uint MemPrivate = 0x20000;
    private const uint PageNoAccess = 0x01;
    private const uint PageReadWrite = 0x04;
    private const uint PageWriteCopy = 0x08;
    private const uint PageGuard = 0x100;
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x100;
    private const uint CertNameSimpleDisplay = 4;

    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation64
    {
        public ulong BaseAddress;
        public ulong AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public ushort Alignment1;
        public ulong RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Alignment2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint Size;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr process, nint address, out MemoryBasicInformation64 buffer, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr process, nint address, [Out] byte[] buffer, nuint size, out nuint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref uint size);

    [DllImport("wintrust.dll", PreserveSig = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid actionId, IntPtr data);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr providerData, uint signerIndex, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificateIndex);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CertGetNameStringW(IntPtr certificateContext, uint type, uint flags, IntPtr typeParameter, StringBuilder? name, uint nameLength);
}
