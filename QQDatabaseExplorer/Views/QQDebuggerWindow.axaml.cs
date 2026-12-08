using QQDatabaseExplorer.Utilities;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ComposeAnimation;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer;

public partial class QQDebuggerWindow : Window, IOverlayHost
{
    private readonly IClipboardService _clipboard;

    public QQDebuggerWindowViewModel ViewModel { get; }

    public QQDebuggerWindow(
        QQDebuggerWindowViewModel viewModel,
        ViewModelTokenService viewModelTokenService,
        IClipboardService clipboard)
    {
        AnimationScope.Initialize(this);
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        DataContext = viewModel;
        ViewModel = viewModel;
        _clipboard = clipboard;

        InitializeComponent();
    }

    // view model 的消息框在本窗口内打开, 而不是在被它挡住的主窗口里
    public void AddOverlay(Control overlay) => Root.Children.Add(overlay);

    public void RemoveOverlay(Control overlay) => Root.Children.Remove(overlay);

    private async void BrowseQQ_Click(object? sender, RoutedEventArgs e)
    {
        var path = await FilePickers.OpenFileAsync(StorageProvider, FilePickers.Keys.DebuggerQQExecutable, new FilePickerOpenOptions
        {
            Title = "选择 QQ.exe",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("QQ 程序") { Patterns = ["QQ.exe", "*.exe"] }],
        });
        if (path is not null)
            ViewModel.QQFilePath = path;
    }

    private async void CopyKey_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ViewModel.Key))
            await _clipboard.SetTextAsync(ViewModel.Key);
    }
}
