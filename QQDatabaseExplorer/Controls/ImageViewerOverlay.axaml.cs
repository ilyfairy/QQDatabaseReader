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

    // 每次打开加一; 淡出结束时用它判断这次关闭期间有没有重新打开
    private int _showVersion;

    public ImageViewerOverlay()
    {
        InitializeComponent();
    }

    public void Show(string path)
    {
        _showVersion++;
        _previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        IsHitTestVisible = true;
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

        // 淡出期间查看器还盖在窗口上: 先不接收点击, 放掉它可能占着的鼠标捕获
        var version = _showVersion;
        IsHitTestVisible = false;
        Viewer.CancelPanning();
        Opacity = 0;
        await Task.Delay(170);
        // 原来这里看 Opacity 是否已经是 0, 界面忙时淡出动画还没走完, 查看器就一直留着:
        // 完全透明, 却拦住整个窗口的点击, 要再按一次 Esc 才消失
        if (version != _showVersion)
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
