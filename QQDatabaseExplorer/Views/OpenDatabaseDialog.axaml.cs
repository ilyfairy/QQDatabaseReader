using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Material3Expressive.Foundation.Tokens;
using Material3Expressive.Tokens;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer;

public partial class OpenDatabaseDialog : UserControl
{
    private IStorageProvider StorageProvider => TopLevel.GetTopLevel(this)!.StorageProvider;

    public OpenDatabaseDialogViewModel ViewModel { get; }

    public OpenDatabaseDialog(OpenDatabaseDialogViewModel viewModel, ViewModelTokenService viewModelTokenService)
    {
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        ViewModel = viewModel;
        DataContext = viewModel;

        InitializeComponent();
    }

    // ---------- QQNT 和安卓 QQNT ----------

    private async void PickNtMessageDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 nt_msg.db", FilePickers.Keys.Open("nt-msg")) is { } filePath)
            ViewModel.UsePickedNtMessageDbPath(filePath);
    }

    private async void PickNtGroupInfoDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 group_info.db", FilePickers.Keys.Open("nt-group-info")) is { } filePath)
            ViewModel.UsePickedNtGroupInfoDbPath(filePath);
    }

    private async void PickNtProfileInfoDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 profile_info.db", FilePickers.Keys.Open("nt-profile-info")) is { } filePath)
            ViewModel.UsePickedNtProfileInfoDbPath(filePath);
    }

    private async void PickNtGroupMessageFtsDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 group_msg_fts.db", FilePickers.Keys.Open("nt-group-fts")) is { } filePath)
            ViewModel.UsePickedNtGroupMessageFtsDbPath(filePath);
    }

    private async void PickNtBuddyMessageFtsDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 buddy_msg_fts.db", FilePickers.Keys.Open("nt-buddy-fts")) is { } filePath)
            ViewModel.UsePickedNtBuddyMessageFtsDbPath(filePath);
    }

    /// <summary>Windows QQNT 选 nt_data, 安卓 QQNT 选 MobileQQ 目录</summary>
    private async void PickNtDataPathButton_Click(object? sender, RoutedEventArgs e)
    {
        var isAndroid = ViewModel.IsAndroidQQNT;
        if (await PickFolderAsync(
                isAndroid ? "选择 MobileQQ 目录" : "选择 nt_data 目录",
                FilePickers.Keys.Open(isAndroid ? "android-nt-mobileqq" : "nt-data")) is not { } folderPath)
            return;

        if (isAndroid)
            ViewModel.UsePickedAndroidQQNtMobileQQPath(folderPath);
        else
            ViewModel.NtDataPath = folderPath;
    }

    private async void PickAndroidQQNtChatPicPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 chatpic 目录", FilePickers.Keys.Open("android-nt-chatpic")) is { } folderPath)
            ViewModel.UsePickedAndroidQQNtChatPicPath(folderPath);
    }

    // ---------- 旧版安卓 QQ ----------

    private async void PickAndroidMobileQQRootPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 Android QQ 数据目录", FilePickers.Keys.Open("android-mobileqq-root")) is { } folderPath)
            ViewModel.AndroidMobileQQRootPath = folderPath;
    }

    private async void PickAndroidMobileQQMediaPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 MobileQQ 目录", FilePickers.Keys.Open("android-mobileqq-media")) is { } folderPath)
            ViewModel.UsePickedAndroidMobileQQMediaPath(folderPath);
    }

    private async void PickAndroidMobileQQChatPicPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 chatpic 目录", FilePickers.Keys.Open("android-mobileqq-chatpic")) is { } folderPath)
            ViewModel.UsePickedAndroidMobileQQChatPicPath(folderPath);
    }

    // ---------- PCQQ ----------

    private async void PickPCQQMessageDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 PCQQ Msg3.0.db", FilePickers.Keys.Open("pcqq-msg")) is { } filePath)
            ViewModel.UsePickedPCQQMessageDbPath(filePath);
    }

    private async void PickPCQQInfoDbButton_Click(object? sender, RoutedEventArgs e)
    {
        var filePath = await FilePickers.OpenFileAsync(StorageProvider, FilePickers.Keys.Open("pcqq-info"), new FilePickerOpenOptions
        {
            Title = "选择 PCQQ Info.db",
            AllowMultiple = false,
        });
        if (filePath is not null)
            ViewModel.UsePickedPCQQInfoDbPath(filePath);
    }

    private async void PickPCQQDataPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 PCQQ 数据目录", FilePickers.Keys.Open("pcqq-data")) is { } folderPath)
            ViewModel.PCQQDataPath = folderPath;
    }

    // ---------- Icalingua ----------

    private async void PickIcalinguaDatabaseButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择 Icalingua 数据库", FilePickers.Keys.Open("icalingua-db")) is { } filePath)
            ViewModel.IcalinguaDatabasePath = filePath;
    }

    private async void PickIcalinguaDataPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择 Icalingua 数据目录", FilePickers.Keys.Open("icalingua-data")) is { } folderPath)
            ViewModel.IcalinguaDataPath = folderPath;
    }

    // ---------- 企业微信 ----------

    private async void PickWeComMessageDbButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickDatabaseFileAsync("选择企业微信 message.db", FilePickers.Keys.Open("wecom-db")) is { } filePath)
            ViewModel.UsePickedWeComMessageDbPath(filePath);
    }

    private async void PickWeComDataPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("选择企业微信账号目录", FilePickers.Keys.Open("wecom-data")) is { } folderPath)
            ViewModel.UsePickedWeComDataPath(folderPath);
    }

    // ---------- 选择文件和目录 ----------

    /// <param name="key">按钮的键, 每个按钮各自记住上次的目录 (见 <see cref="FilePickers"/>)</param>
    private Task<string?> PickDatabaseFileAsync(string title, string key)
    {
        return FilePickers.OpenFileAsync(StorageProvider, key, new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("数据库文件")
                {
                    Patterns = ["*.db", "*.sqlite", "*.sqlite3"],
                },
                FilePickerFileTypes.All,
            ],
        });
    }

    private Task<string?> PickFolderAsync(string title, string key)
    {
        return FilePickers.OpenFolderAsync(StorageProvider, key, new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
    }
}

/// <summary>
/// 库的输入框和下拉框按 min(最小宽度 Token, 可用宽度) 量辅助文字, 默认 280; 拉伸到更宽的输入框里, 较长的辅助文字
/// 会按 280 折行, 多占几行空白. 在对话框的资源里把这个 Token 调大, 辅助文字就按实际可用宽度换行.
/// 只影响测量辅助文字和标签用的宽度, 输入框自身的 MinWidth 不变, 不会撑出容器; 只能用在宽度有限的布局里
/// </summary>
internal sealed class FullWidthTextFieldTokenSource : ITokenSource
{
    public bool TryGetToken(MaterialTokenKey key, ThemeVariant? theme, out object value)
    {
        if (ReferenceEquals(key, MaterialTokens.Comp.TextField.MinimumWidth))
        {
            value = 100_000d;
            return true;
        }

        value = null!;
        return false;
    }

    // 提供的值不会变
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}
