using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;

namespace QQDatabaseExplorer.Controls;

/// <summary>盖在主窗口上的全窗口图片查看器: 滚轮缩放, 拖动平移, Esc 或 Ctrl+W 关闭</summary>
public partial class ImageViewerOverlay : UserControl
{
    private IInputElement? _previousFocus;

    public ImageViewerOverlay()
    {
        InitializeComponent();
    }

    public void Show(string path)
    {
        _previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        Viewer.SourcePath = path;
        Viewer.ResetView();
        FileNameText.Text = Path.GetFileName(path);
        Opacity = 0;
        IsVisible = true;
        Opacity = 1;
        Focus();
    }

    public async void Hide()
    {
        if (!IsVisible)
            return;

        Opacity = 0;
        await Task.Delay(170);
        if (Opacity > 0)
            return;

        IsVisible = false;
        Viewer.SourcePath = null;
        _previousFocus?.Focus();
        _previousFocus = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape || (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            Hide();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void ResetView_Click(object? sender, RoutedEventArgs e) => Viewer.ResetView();

    private async void CopyImage_Click(object? sender, RoutedEventArgs e)
    {
        var clipboard = App.Host.Services.GetRequiredService<IClipboardService>();
        await clipboard.SetImageAsync(this, Viewer.SourcePath);
        App.Host.Services.GetRequiredService<IDialogService>().ShowSnackbar("已复制图片");
    }

    private void ShowInFolder_Click(object? sender, RoutedEventArgs e) => ShellFileLocator.ShowFileInFolder(Viewer.SourcePath);

    private void Close_Click(object? sender, RoutedEventArgs e) => Hide();
}
