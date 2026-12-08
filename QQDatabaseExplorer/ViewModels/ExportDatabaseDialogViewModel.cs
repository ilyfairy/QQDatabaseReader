using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.ViewModels;

public partial class ExportDatabaseDialogViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;

    /// <summary>要导出的数据库; 设置时在源文件旁边建议 "名称_decrypted.db"</summary>
    public IQQDatabase? Database
    {
        get;
        set
        {
            field = value;
            SourceName = value is null ? string.Empty : Path.GetFileName(value.DatabaseFilePath);
            SourcePath = value?.DatabaseFilePath ?? string.Empty;
            if (value is not null && string.IsNullOrWhiteSpace(ExportFilePath))
                ExportFilePath = SuggestExportPath(value.DatabaseFilePath);
        }
    }

    [ObservableProperty]
    public partial string SourceName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SourcePath { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial string ExportFilePath { get; set; } = string.Empty;

    /// <summary>0 到 100</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressFraction), nameof(ProgressText))]
    public partial double Progress { get; set; }

    public double ProgressFraction => Progress / 100;

    public string ProgressText => $"{Progress:0}%";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial bool IsExporting { get; private set; }

    public ViewModelToken ViewModelToken { get; } = new();

    public ExportDatabaseDialogViewModel(IDialogService dialogService)
    {
        _dialogService = dialogService;
    }

    /// <summary>保存对话框的起始目录: 建议路径所在的目录 (存在时)</summary>
    public string? SuggestedFolder => ExistingDirectory(Path.GetDirectoryName(ExportFilePath));

    public string SuggestedFileName => string.IsNullOrWhiteSpace(ExportFilePath)
        ? "decrypted.db"
        : Path.GetFileName(ExportFilePath);

    private bool CanExport() => !IsExporting && !string.IsNullOrWhiteSpace(ExportFilePath);

    [RelayCommand(CanExecute = nameof(CanExport))]
    public async Task Export()
    {
        if (string.IsNullOrWhiteSpace(ExportFilePath))
        {
            await _dialogService.ShowMessageBox("请输入文件名", "错误", ViewModelToken);
            return;
        }

        if (Database is null)
        {
            await _dialogService.ShowMessageBox("数据库未选择", "错误", ViewModelToken);
            return;
        }

        IsExporting = true;
        Progress = 0;
        try
        {
            long totalSize = 0;
            var exportProgress = new Progress<long>(value =>
            {
                var progress = totalSize <= 0 ? 0 : (double)value / totalSize * 100;
                Progress = Math.Min(progress, 99);
            });
            var database = Database;
            var exportFilePath = ExportFilePath;
            await Task.Run(() =>
            {
                database.RawDatabase.ExportToNewDatabase(
                    exportFilePath,
                    reportTotalRows: value => totalSize = value,
                    progress: exportProgress);
            });
            Progress = 100;
            _dialogService.Close(ViewModelToken);
            _dialogService.ShowSnackbar("导出成功");
        }
        catch (Exception ex)
        {
            Progress = 0;
            await _dialogService.ShowMessageBox(
                $"导出失败:\n{ex.Message}",
                "错误",
                ViewModelToken);
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _dialogService.Close(ViewModelToken);
    }

    private static string SuggestExportPath(string sourcePath)
    {
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(name))
            name = "database";

        // 源文件可能在 tar / zip 归档里, 这时放到归档所在的目录
        var folder = ExistingDirectory(Path.GetDirectoryName(sourcePath)) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(folder, name + "_decrypted.db");
    }

    private static string? ExistingDirectory(string? path)
    {
        while (!string.IsNullOrWhiteSpace(path))
        {
            if (Directory.Exists(path))
                return path;
            path = Path.GetDirectoryName(path);
        }

        return null;
    }
}
