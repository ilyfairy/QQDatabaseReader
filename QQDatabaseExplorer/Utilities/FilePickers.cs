using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Services;

namespace QQDatabaseExplorer.Utilities;

/// <summary>
/// 选择文件/目录, 每个按钮各自记住上次所在的目录. 系统对话框 (Windows 的 IFileDialog) 默认整个程序
/// 共用一个 "上次位置": 打开配置文件后再导出, 下次打开配置文件就停在导出目录. 这里按按钮的键
/// (<see cref="Keys"/>) 把目录存进设置, 下次作为起始目录传给对话框; Avalonia 在 Windows 上用
/// SetFolder 设置起始目录, 优先于系统记的位置. 没有记录或目录已不存在时用调用方给的起始目录
/// </summary>
public static class FilePickers
{
    public static class Keys
    {
        public const string ConfigOpen = "config.open";
        public const string ConfigSave = "config.save";
        public const string ChatExportFolder = "chat-export.folder";
        public const string DatabaseExportFile = "database-export.file";
        public const string KeyDumpQQExecutable = "tools.key-dump.qq-exe";
        public const string DebuggerQQExecutable = "tools.debugger.qq-exe";

        /// <summary>打开数据库对话框里的按钮, 例如 Open("nt-msg")</summary>
        public static string Open(string button) => "open." + button;
    }

    private static AppSettingsService Settings => App.Host.Services.GetRequiredService<AppSettingsService>();

    public static async Task<string?> OpenFileAsync(IStorageProvider storageProvider, string key, FilePickerOpenOptions options)
    {
        if (!storageProvider.CanOpen)
            return null;

        options.SuggestedStartLocation = await GetStartFolderAsync(storageProvider, key, options.SuggestedStartLocation);
        var files = await storageProvider.OpenFilePickerAsync(options);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        return RememberFile(key, path);
    }

    public static async Task<string?> SaveFileAsync(IStorageProvider storageProvider, string key, FilePickerSaveOptions options)
    {
        if (!storageProvider.CanSave)
            return null;

        options.SuggestedStartLocation = await GetStartFolderAsync(storageProvider, key, options.SuggestedStartLocation);
        var file = await storageProvider.SaveFilePickerAsync(options);
        return RememberFile(key, file?.TryGetLocalPath());
    }

    public static async Task<string?> OpenFolderAsync(IStorageProvider storageProvider, string key, FolderPickerOpenOptions options)
    {
        if (!storageProvider.CanPickFolder)
            return null;

        options.SuggestedStartLocation = await GetStartFolderAsync(storageProvider, key, options.SuggestedStartLocation);
        var folders = await storageProvider.OpenFolderPickerAsync(options);
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path))
            return null;

        Remember(key, path);
        return path;
    }

    private static string? RememberFile(string key, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            Remember(key, folder);
        return path;
    }

    private static void Remember(string key, string folder)
    {
        Settings.SetPickerFolder(key, folder);
    }

    private static async Task<IStorageFolder?> GetStartFolderAsync(IStorageProvider storageProvider, string key, IStorageFolder? fallback)
    {
        if (Settings.GetPickerFolder(key) is not { Length: > 0 } folder || !Directory.Exists(folder))
            return fallback;

        try
        {
            return await storageProvider.TryGetFolderFromPathAsync(folder) ?? fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
