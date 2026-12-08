using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class ChatExportDialog : UserControl
{
    private IStorageProvider StorageProvider => TopLevel.GetTopLevel(this)!.StorageProvider;

    public ChatExportDialogViewModel ViewModel { get; }

    private readonly IDialogService _dialogService;

    public ChatExportDialog(ChatExportDialogViewModel viewModel, ViewModelTokenService viewModelTokenService, IDialogService dialogService)
    {
        _dialogService = dialogService;
        ViewModel = viewModel;
        DataContext = viewModel;
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);
        InitializeComponent();

        // 开始或结束导出时选项和导出按钮会切换禁用, 焦点丢了就交给一直可用的关闭按钮, Esc 仍能关闭对话框
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatExportDialogViewModel.IsExporting))
                DialogFocus.KeepInside(this, CloseButton);
        };
    }

    private async void ChooseOutputDirectory_Click(object? sender, RoutedEventArgs e)
    {
        var path = await FilePickers.OpenFolderAsync(StorageProvider, FilePickers.Keys.ChatExportFolder, new FolderPickerOpenOptions
        {
            Title = "选择聊天记录导出目录",
            AllowMultiple = false,
        });
        if (path is not null)
            ViewModel.OutputDirectory = path;
    }

    /// <summary>格式列表是受控单选: 点哪一项就把格式写回 view model, 选中状态再由绑定刷新</summary>
    private void Format_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ChatExportFormat format } && ViewModel.CanEditOptions)
            ViewModel.SelectedFormat = format;
    }

    private void OpenResult_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Result is { PrimaryOutputPath: { Length: > 0 } primaryOutputPath } &&
            ShellFileLocator.ShowFileInFolder(primaryOutputPath))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(ViewModel.ResultDirectory))
            ShellFileLocator.ShowDirectory(ViewModel.ResultDirectory);
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel.CancelExport();
        _dialogService.Close(ViewModel.ViewModelToken);
    }
}
