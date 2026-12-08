using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using QQDatabaseReader.Archives;

namespace QQDatabaseExplorer.Utilities;

public static class ShellFileLocator
{
    public static bool ShowDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return false;

        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsShellFileLocator.ShowFileInFolder(directoryPath);

            var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            Process.Start(new ProcessStartInfo
            {
                FileName = opener,
                ArgumentList = { directoryPath },
                UseShellExecute = false,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool ShowFileInFolder(string? filePath)
    {
        // tar / zip 里的文件没法在文件管理器里定位, 改为定位归档文件本身
        if (!string.IsNullOrWhiteSpace(filePath) && ArchiveFile.TryResolve(filePath, out var archive, out _))
            filePath = archive.Path;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsShellFileLocator.ShowFileInFolder(filePath);

            // macOS 的访达可以直接选中文件
            if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    ArgumentList = { "-R", filePath },
                    UseShellExecute = false,
                });
                return true;
            }

            var directory = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(directory))
                return false;

            var opener = "xdg-open";
            Process.Start(new ProcessStartInfo
            {
                FileName = opener,
                ArgumentList = { directory },
                UseShellExecute = false,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static class WindowsShellFileLocator
    {
        public static bool ShowFileInFolder(string filePath)
        {
            var coInitializeResult = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
            var shouldUninitialize = coInitializeResult is S_OK or S_FALSE;

            var itemIdList = ILCreateFromPathW(Path.GetFullPath(filePath));
            if (itemIdList == IntPtr.Zero)
            {
                if (shouldUninitialize)
                    CoUninitialize();

                return false;
            }

            try
            {
                return SHOpenFolderAndSelectItems(itemIdList, 0, IntPtr.Zero, 0) == 0;
            }
            finally
            {
                ILFree(itemIdList);
                if (shouldUninitialize)
                    CoUninitialize();
            }
        }

        private const int S_OK = 0;
        private const int S_FALSE = 1;
        private const uint COINIT_APARTMENTTHREADED = 0x2;

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr ILCreateFromPathW(string pszPath);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern void ILFree(IntPtr pidl);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHOpenFolderAndSelectItems(
            IntPtr pidlFolder,
            uint cidl,
            IntPtr apidl,
            uint dwFlags);
    }
}
