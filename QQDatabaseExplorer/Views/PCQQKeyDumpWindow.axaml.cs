using QQDatabaseExplorer.Utilities;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ComposeAnimation;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class PCQQKeyDumpWindow : Window
{
    private readonly IClipboardService _clipboard;

    public PCQQKeyDumpWindowViewModel ViewModel { get; }

    public PCQQKeyDumpWindow(
        PCQQKeyDumpWindowViewModel viewModel,
        ViewModelTokenService viewModelTokenService,
        IClipboardService clipboard)
    {
        AnimationScope.Initialize(this);
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        DataContext = viewModel;
        ViewModel = viewModel;
        _clipboard = clipboard;

        InitializeComponent();

        // 跟随新的日志行, 除非用户正在选中文字准备复制
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.LogText) &&
                LogTextBlock.SelectionStart == LogTextBlock.SelectionEnd)
            {
                Dispatcher.UIThread.Post(LogScrollViewer.ScrollToEnd, DispatcherPriority.Background);
            }
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape || (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private async void BrowseQQ_Click(object? sender, RoutedEventArgs e)
    {
        var path = await FilePickers.OpenFileAsync(StorageProvider, FilePickers.Keys.KeyDumpQQExecutable, new FilePickerOpenOptions
        {
            Title = "选择 QQ.exe",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("QQ 程序") { Patterns = ["QQ.exe", "*.exe"] }],
        });
        if (path is not null)
            ViewModel.QQFilePath = path;
    }

    private async void CopyLog_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ViewModel.LogText))
            await _clipboard.SetTextAsync(ViewModel.LogText);
    }
}
