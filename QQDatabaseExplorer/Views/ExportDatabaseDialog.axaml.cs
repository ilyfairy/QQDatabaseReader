using QQDatabaseExplorer.Utilities;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer;

public partial class ExportDatabaseDialog : UserControl
{
    public ExportDatabaseDialogViewModel ViewModel { get; }

    public ExportDatabaseDialog(ExportDatabaseDialogViewModel viewModel, ViewModelTokenService viewModelTokenService)
    {
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        DataContext = viewModel;
        InitializeComponent();
        ViewModel = viewModel;

        // 导出期间按钮和输入框都禁用, 焦点会丢; 导出失败回到对话框时把焦点放回导出按钮, 让 Esc 和 Tab 继续可用
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExportDatabaseDialogViewModel.IsExporting))
                DialogFocus.KeepInside(this, ExportButton);
        };
    }

    private async void PickExportPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storageProvider)
            return;

        var startFolder = ViewModel.SuggestedFolder is { } folder
            ? await storageProvider.TryGetFolderFromPathAsync(folder)
            : null;
        // 上次导出过就从上次的目录开始, 否则从数据库所在的目录开始
        var path = await FilePickers.SaveFileAsync(storageProvider, FilePickers.Keys.DatabaseExportFile, new FilePickerSaveOptions
        {
            Title = "导出无加密数据库",
            SuggestedFileName = ViewModel.SuggestedFileName,
            SuggestedStartLocation = startFolder,
            DefaultExtension = "db",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("数据库文件")
                {
                    Patterns = ["*.db"],
                },
                FilePickerFileTypes.All,
            ],
        });

        if (path is not null)
            ViewModel.ExportFilePath = path;
    }
}
