using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Material3Expressive.Components;
using Material3Expressive.Foundation.Overlays;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels;
using QQDatabaseExplorer.Views;
using QQDatabaseReader;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 显示对话框. 表单和消息框是所属窗口内的 Material 对话框 (遮罩, 进出动画,
/// Esc 取消); 获取密钥的工具仍是独立窗口
/// </summary>
public class DialogService : IDialogService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly DatabaseConfigApplicationService _databaseConfigApplicationService;
    private readonly ViewModelTokenService _viewModelTokenService;

    /// <summary>按内容记录已打开的窗口内对话框, 让 <see cref="Close"/> 能凭 view model token 找到它们</summary>
    private readonly Dictionary<Control, Dialog> _openDialogs = new();

    /// <summary>消息框排队显示, 不互相叠在一起</summary>
    private readonly SemaphoreSlim _messageBoxGate = new(1, 1);

    public DialogService(
        IServiceProvider serviceProvider,
        DatabaseConfigApplicationService databaseConfigApplicationService,
        ViewModelTokenService viewModelTokenService)
    {
        _serviceProvider = serviceProvider;
        _databaseConfigApplicationService = databaseConfigApplicationService;
        _viewModelTokenService = viewModelTokenService;
    }

    public async Task ShowMessageBox(string message, string? title = null, ViewModelToken? ownerToken = null)
    {
        await _messageBoxGate.WaitAsync();
        try
        {
            var host = ResolveOverlayHost(ownerToken);
            if (host is null)
                return;

            var confirm = new Button
            {
                Content = "确定",
                Theme = FindTheme("MaterialTextButtonTheme"),
            };
            var dialog = new AlertDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? null : title,
                Content = new SelectableTextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 420,
                },
                ConfirmButton = confirm,
            };
            confirm.Click += (_, _) => dialog.IsOpen = false;
            dialog.DismissRequested += (_, _) => dialog.IsOpen = false;
            await PresentAsync(host, dialog, null);
        }
        finally
        {
            _messageBoxGate.Release();
        }
    }

    public async Task<bool> ShowConfirm(string title, string message, string confirmText, ViewModelToken? ownerToken = null)
    {
        var host = ResolveOverlayHost(ownerToken);
        if (host is null)
            return false;

        var confirmed = false;
        var confirm = new Button { Content = confirmText, Theme = FindTheme("MaterialTextButtonTheme") };
        var dismiss = new Button { Content = "取消", Theme = FindTheme("MaterialTextButtonTheme") };
        var dialog = new AlertDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            ConfirmButton = confirm,
            DismissButton = dismiss,
        };
        confirm.Click += (_, _) =>
        {
            confirmed = true;
            dialog.IsOpen = false;
        };
        dismiss.Click += (_, _) => dialog.IsOpen = false;
        dialog.DismissRequested += (_, _) => dialog.IsOpen = false;
        await PresentAsync(host, dialog, null);
        return confirmed;
    }

    public void ShowSnackbar(string message)
    {
        if (ResolveMainWindow() is MainWindow window)
            window.ShowSnackbar(message);
    }

    public void ShowImage(string path)
    {
        if (ResolveMainWindow() is MainWindow window)
            window.ShowImage(path);
    }

    public async Task ShowForwardedMessages(ForwardedMessageCard card, IReadOnlyList<AvaQQMessage> messages)
    {
        var view = new ForwardedMessageDialog(card, messages);
        view.CloseRequested += (_, _) =>
        {
            if (_openDialogs.TryGetValue(view, out var dialog))
                dialog.IsOpen = false;
        };
        var windowHeight = ResolveMainWindow()?.Bounds.Height ?? 800;
        await ShowDialog(view, null, width: 720, height: Math.Clamp(windowHeight - 96, 360, 860), padded: false);
    }

    public async Task ShowChatResources(ChatResourceBrowserViewModel viewModel)
    {
        var view = new ChatResourceBrowser(viewModel);
        view.CloseRequested += (_, _) =>
        {
            if (_openDialogs.TryGetValue(view, out var dialog))
                dialog.IsOpen = false;
        };
        var bounds = ResolveMainWindow()?.Bounds ?? new Rect(0, 0, 1280, 800);
        await ShowDialog(
            view,
            null,
            width: Math.Clamp(bounds.Width - 96, 560, 1180),
            height: Math.Clamp(bounds.Height - 72, 400, 880),
            padded: false,
            canDismiss: view.CanDismiss);
    }

    public async Task ShowOpenDatabaseDialog(
        string? databaseFilePath = null,
        DatabasePlatformType? platformType = null,
        ViewModelToken? ownerToken = null)
    {
        using var scope = _serviceProvider.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<OpenDatabaseDialogViewModel>();
        if (platformType is { } type)
        {
            viewModel.SetInitialPlatform(type);
        }

        if (!string.IsNullOrWhiteSpace(databaseFilePath))
        {
            viewModel.SetInitialDatabaseFile(databaseFilePath);
        }

        var dialog = scope.ServiceProvider.GetRequiredService<OpenDatabaseDialog>();
        await ShowDialog(dialog, ownerToken, width: 720, padded: false);
        if (viewModel.ResultConfig is { } config)
            await ApplyDatabaseConfigAsync(config, ownerToken);
    }

    public async Task<DatabaseConfig?> ShowEditDatabaseDialog(
        DatabaseConfig initialConfig,
        ViewModelToken? ownerToken = null)
    {
        using var scope = _serviceProvider.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<OpenDatabaseDialogViewModel>();
        viewModel.SetInitialConfig(initialConfig);

        var dialog = scope.ServiceProvider.GetRequiredService<OpenDatabaseDialog>();
        await ShowDialog(dialog, ownerToken, width: 720, padded: false);
        return viewModel.ResultConfig;
    }

    private async Task ApplyDatabaseConfigAsync(DatabaseConfig config, ViewModelToken? ownerToken)
    {
        try
        {
            await _databaseConfigApplicationService.ApplyAsync(config);
        }
        catch (Exception ex)
        {
            await ShowMessageBox($"打开 {config.Type} 数据库失败:\n{ex.Message}", "错误", ownerToken);
        }
    }

    public async Task ShowExportDatabaseDialog(IQQDatabase database, ViewModelToken? ownerToken = null)
    {
        if (database.DatabaseType == QQDatabaseType.IcalinguaMessage)
            return;

        using var scope = _serviceProvider.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<ExportDatabaseDialogViewModel>();
        viewModel.Database = database;

        var dialog = scope.ServiceProvider.GetRequiredService<ExportDatabaseDialog>();
        // 导出中取消按钮不可用, Esc 也不能关掉对话框, 否则导出会在看不见的地方继续
        await ShowDialog(dialog, ownerToken, width: 520, canDismiss: () => !viewModel.IsExporting);
    }

    public async Task ShowChatExportDialog(AvaQQGroup conversation, ViewModelToken? ownerToken = null)
    {
        await ShowChatExportDialog([conversation], ownerToken);
    }

    public async Task ShowChatExportDialog(IReadOnlyList<AvaQQGroup> conversations, ViewModelToken? ownerToken = null)
    {
        using var scope = _serviceProvider.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<ChatExportDialogViewModel>();
        viewModel.Initialize(conversations);

        var dialog = scope.ServiceProvider.GetRequiredService<ChatExportDialog>();
        try
        {
            // 和关闭按钮一样随时可以 Esc 关闭, 关闭后取消还在进行的导出
            await ShowDialog(dialog, ownerToken, width: 560);
        }
        finally
        {
            viewModel.CancelExport();
        }
    }

    public async Task<string> ShowQQDebuggerWindow(ViewModelToken? ownerToken = null)
    {
        using var scope = _serviceProvider.CreateScope();
        var viewModel = scope.ServiceProvider.GetRequiredService<QQDebuggerWindowViewModel>();
        var dialog = scope.ServiceProvider.GetRequiredService<QQDebuggerWindow>();

        await ShowWindowDialog(dialog, ownerToken);
        return viewModel.Key;
    }

    public void ShowPCQQKeyDumpWindow(ViewModelToken? ownerToken = null)
    {
        var scope = _serviceProvider.CreateScope();
        var dialog = scope.ServiceProvider.GetRequiredService<PCQQKeyDumpWindow>();
        dialog.Closed += (_, _) => scope.Dispose();
        ShowWindow(dialog, ownerToken);
    }

    public void Close(ViewModelToken ownerToken)
    {
        if (!_viewModelTokenService.Tokens.TryGetValue(ownerToken, out var owner))
            return;

        if (_openDialogs.TryGetValue(owner, out var dialog))
        {
            dialog.IsOpen = false;
            return;
        }

        if ((owner as Window ?? TopLevel.GetTopLevel(owner) as Window) is { } window)
        {
            window.Close();
        }
    }

    /// <summary>在窗口内的 Material 对话框里显示视图, 等到它关闭</summary>
    /// <param name="canDismiss">每次按 Esc 或返回键时询问能否关闭, 返回 false 时忽略这次请求</param>
    private async Task ShowDialog(
        Control content,
        ViewModelToken? ownerToken,
        double width,
        double height = double.NaN,
        bool padded = true,
        Func<bool>? canDismiss = null)
    {
        var host = ResolveOverlayHost(ownerToken)
            ?? throw new InvalidOperationException("A dialog owner window could not be resolved.");

        var surface = new Border
        {
            Child = content,
            Classes = { "dialog-surface" },
        };
        if (!padded)
            surface.Padding = default;
        if (!double.IsNaN(height))
            surface.Height = height;
        var dialog = new Dialog
        {
            Content = surface,
            Width = width,
            UsePlatformDefaultWidth = false,
            DismissOnPointerOutside = false,
        };
        dialog.DismissRequested += (_, _) =>
        {
            if (canDismiss?.Invoke() != false)
                dialog.IsOpen = false;
        };
        await PresentAsync(host, dialog, content);
    }

    private async Task PresentAsync(IOverlayHost host, Dialog dialog, Control? content)
    {
        var completion = new TaskCompletionSource();
        if (content is not null)
            _openDialogs[content] = dialog;

        dialog.PropertyChanged += (_, e) =>
        {
            // 退出动画期间 IsPresented 保持 true; 关闭后它变回 false 时对话框才算结束
            if (e.Property == Dialog.IsPresentedProperty && !dialog.IsPresented && !dialog.IsOpen)
                completion.TrySetResult();
        };

        host.AddOverlay(dialog);
        dialog.IsOpen = true;
        try
        {
            await completion.Task;
        }
        finally
        {
            if (content is not null)
                _openDialogs.Remove(content);

            // 让弹出层先完成分离, 再把对话框移出可视树
            Dispatcher.UIThread.Post(() => host.RemoveOverlay(dialog), DispatcherPriority.Background);
        }
    }

    private async Task ShowWindowDialog(Window dialog, ViewModelToken? ownerToken)
    {
        var owner = ResolveOwner(ownerToken) ?? ResolveMainWindow();
        if (owner is null)
            throw new InvalidOperationException("A dialog owner window could not be resolved.");

        await dialog.ShowDialog(owner);
    }

    private void ShowWindow(Window window, ViewModelToken? ownerToken)
    {
        var owner = ResolveOwner(ownerToken) ?? ResolveMainWindow();
        if (owner is null)
            window.Show();
        else
            window.Show(owner);
    }

    private IOverlayHost? ResolveOverlayHost(ViewModelToken? ownerToken)
    {
        if (ownerToken is not null &&
            _viewModelTokenService.Tokens.TryGetValue(ownerToken, out var owner) &&
            (owner as Window ?? TopLevel.GetTopLevel(owner) as Window) is IOverlayHost ownerHost)
        {
            return ownerHost;
        }

        return ResolveMainWindow() as IOverlayHost;
    }

    private Window? ResolveOwner(ViewModelToken? ownerToken)
    {
        if (ownerToken is not null &&
            _viewModelTokenService.Tokens.TryGetValue(ownerToken, out var owner) &&
            (owner as Window ?? TopLevel.GetTopLevel(owner) as Window) is { } ownerWindow)
        {
            return ownerWindow;
        }

        return ResolveMainWindow();
    }

    private Window? ResolveMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } mainWindow })
            return mainWindow;

        // 没有桌面生命周期的宿主 (headless 截图工具) 也能找到唯一的主窗口
        return _serviceProvider.GetService<MainWindow>();
    }

    private static Avalonia.Styling.ControlTheme? FindTheme(string key)
    {
        return Application.Current?.TryFindResource(key, out var theme) == true ? theme as Avalonia.Styling.ControlTheme : null;
    }
}

/// <summary>
/// 窗口内对话框的焦点. 获得焦点的控件变成禁用时 (比如点了导出, 导出按钮和选项随即禁用), Avalonia 会把焦点清空,
/// 焦点不在对话框里时对话框收不到 Esc 和 Tab. 这时把焦点交回对话框里一个可用的控件
/// </summary>
internal static class DialogFocus
{
    public static void KeepInside(Control dialog, Control fallback)
    {
        // 等禁用状态和焦点清空都处理完再看
        Dispatcher.UIThread.Post(() =>
        {
            if (!dialog.IsAttachedToVisualTree() || !fallback.IsEffectivelyEnabled || !fallback.IsEffectivelyVisible)
                return;

            var focused = TopLevel.GetTopLevel(dialog)?.FocusManager?.GetFocusedElement();
            // 焦点在别处 (比如叠在上面的消息框) 时不抢
            if (focused is Visual visual && !(dialog.IsVisualAncestorOf(visual) && focused is InputElement { IsEffectivelyEnabled: false }))
                return;

            fallback.Focus();
        }, DispatcherPriority.Input);
    }
}
