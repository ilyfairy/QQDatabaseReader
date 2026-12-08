using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Material3Expressive.Components;
using Material3Expressive.Foundation.Overlays;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;
using QQDatabaseReader.Archives;

namespace QQDatabaseExplorer.Views;

public partial class ChatResourceBrowser : UserControl
{
    // 缩略图格子至少这么宽 (含间距), 列数按列表宽度算
    private const double MinCellWidth = 124;
    private const double RowsHorizontalMargin = 28;
    // 离底部不到这么远就接着往前扫描
    private const double LoadMoreDistance = 480;

    private readonly ChatResourceBrowserViewModel _viewModel;
    private ChatResourceItem? _detailItem;

    public ChatResourceBrowser(ChatResourceBrowserViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        GalleryScroll.ScrollChanged += (_, _) => CheckLoadMore();
        GalleryScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
                UpdateColumns();
        };
        SyncCategoryTabs();
        SyncDateButtons();
    }

    /// <summary>请求关闭外层对话框 (关闭按钮或定位到消息)</summary>
    public event EventHandler? CloseRequested;

    /// <summary>对话框收到 Esc 时先问这里: 正在看图或选日期时只退出那一层, 返回 false</summary>
    public bool CanDismiss()
    {
        if (DateRangeDialog.IsOpen)
        {
            DateRangeDialog.IsOpen = false;
            return false;
        }

        if (DetailView.IsVisible)
        {
            CloseDetail();
            return false;
        }

        return true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateColumns();
        _viewModel.Start();
        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _viewModel.Close();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DetailView.IsVisible)
        {
            switch (e.Key)
            {
                case Key.Left:
                    StepDetail(-1);
                    e.Handled = true;
                    return;
                case Key.Right:
                    StepDetail(1);
                    e.Handled = true;
                    return;
            }
        }

        base.OnKeyDown(e);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ChatResourceBrowserViewModel.IsLoading) when !_viewModel.IsLoading:
                // 等这批资源排好版再看是否还没填满列表
                Dispatcher.UIThread.Post(CheckLoadMore, DispatcherPriority.Background);
                break;
            case nameof(ChatResourceBrowserViewModel.Category):
                SyncCategoryTabs();
                GalleryScroll.Offset = default;
                break;
            case nameof(ChatResourceBrowserViewModel.DatePreset):
            case nameof(ChatResourceBrowserViewModel.CustomStart):
                SyncDateButtons();
                GalleryScroll.Offset = default;
                break;
        }
    }

    private void UpdateColumns()
    {
        var width = GalleryScroll.Viewport.Width - RowsHorizontalMargin;
        if (width <= 0)
            return;

        _viewModel.SetColumns(Math.Max(2, (int)Math.Floor(width / MinCellWidth)));
    }

    private void CheckLoadMore()
    {
        if (!_viewModel.HasMore || _viewModel.IsLoading || _viewModel.HasError)
            return;

        var remaining = GalleryScroll.Extent.Height - GalleryScroll.Offset.Y - GalleryScroll.Viewport.Height;
        if (remaining <= LoadMoreDistance)
            _ = _viewModel.LoadMoreAsync();
    }

    // ---------- 顶部 ----------

    private void Close_Click(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void CategoryTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Tab { Tag: ChatResourceCategory category })
        {
            CloseDetail();
            _viewModel.Category = category;
            SyncCategoryTabs();
        }
    }

    private void SyncCategoryTabs()
    {
        var index = (int)_viewModel.Category;
        CategoryTabs.SelectedIndex = index;
        foreach (var tab in CategoryTabs.Items.OfType<Tab>())
            tab.IsSelected = tab.Tag is ChatResourceCategory category && category == _viewModel.Category;
    }

    private void DateAll_Click(object? sender, RoutedEventArgs e) => SelectDate(ChatResourceDatePreset.All);

    private void DateToday_Click(object? sender, RoutedEventArgs e) => SelectDate(ChatResourceDatePreset.Today);

    private void DateYesterday_Click(object? sender, RoutedEventArgs e) => SelectDate(ChatResourceDatePreset.Yesterday);

    private void ClearDate_Click(object? sender, RoutedEventArgs e) => SelectDate(ChatResourceDatePreset.All);

    private void SelectDate(ChatResourceDatePreset preset)
    {
        CloseDetail();
        _viewModel.SelectDatePreset(preset);
        // 点已选中的按钮时原生 ToggleButton 会自己取消选中, 这里按当前范围改回来
        SyncDateButtons();
    }

    private void DateCustom_Click(object? sender, RoutedEventArgs e)
    {
        SyncDateButtons();
        DateRangePicker.SelectedRange = _viewModel.CustomStart is { } start && _viewModel.CustomEnd is { } end
            ? new DateRange(start, end)
            : new DateRange(null, null);
        // 备份里的记录常是几年前的, 日历先翻到最近一条资源所在的月份
        DateRangePicker.DisplayedMonth = _viewModel.CustomEnd
            ?? _viewModel.LatestResourceDay
            ?? DateOnly.FromDateTime(DateTime.Now);
        DateRangeDialog.IsOpen = true;
    }

    private void DateRangeConfirm_Click(object? sender, RoutedEventArgs e)
    {
        if (DateRangePicker.SelectedRange is { Start: { } start } range)
        {
            CloseDetail();
            _viewModel.SetCustomRange(start, range.End ?? start);
        }

        DateRangeDialog.IsOpen = false;
        SyncDateButtons();
    }

    private void DateRangeCancel_Click(object? sender, RoutedEventArgs e) => DateRangeDialog.IsOpen = false;

    private void DateRangeDialog_DismissRequested(object? sender, DismissRequestedEventArgs e) => DateRangeDialog.IsOpen = false;

    private void SyncDateButtons()
    {
        DateAllButton.IsChecked = _viewModel.DatePreset == ChatResourceDatePreset.All;
        DateTodayButton.IsChecked = _viewModel.DatePreset == ChatResourceDatePreset.Today;
        DateYesterdayButton.IsChecked = _viewModel.DatePreset == ChatResourceDatePreset.Yesterday;
        DateCustomButton.IsChecked = _viewModel.DatePreset == ChatResourceDatePreset.Custom;
    }

    private void Retry_Click(object? sender, RoutedEventArgs e) => _ = _viewModel.RetryAsync();

    // ---------- 资源 ----------

    private void Cell_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ChatResourceItem item } cell)
            return;

        if (item.IsVideo)
        {
            if (item.IsAvailable)
                OpenExternally(item.LocalPath);
            else
                OpenItemMenu(cell, item, pointer: null);
            return;
        }

        if (item.IsAvailable)
            OpenDetail(item);
        else
            OpenItemMenu(cell, item, pointer: null);
    }

    private void Cell_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: ChatResourceItem item } cell)
        {
            OpenItemMenu(cell, item, e);
            e.Handled = true;
        }
    }

    private void FileRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ChatResourceFileRow { Item: var item } } row ||
            !ReferenceEquals(e.Source, sender))
        {
            return;
        }

        if (item.IsAvailable)
            ShellFileLocator.ShowFileInFolder(item.LocalPath);
        else
            OpenItemMenu(row, item, pointer: null);
    }

    private void FileRow_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: ChatResourceFileRow { Item: var item } } row)
        {
            OpenItemMenu(row, item, e);
            e.Handled = true;
        }
    }

    private void FileLocate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatResourceFileRow { Item: var item } })
            Locate(item);
        e.Handled = true;
    }

    private void OpenItemMenu(Control owner, ChatResourceItem item, ContextRequestedEventArgs? pointer)
    {
        var items = new List<Control>();
        if (item.Category is ChatResourceCategory.Image or ChatResourceCategory.Sticker)
        {
            items.Add(CreateMenuItem("查看", MaterialSymbols.MaterialSymbolCodepoint.ZoomIn, item.IsAvailable, () => OpenDetail(item)));
            items.Add(CreateMenuItem("复制图片", null, item.IsAvailable, () => _ = CopyImageAsync(item.LocalPath)));
        }
        else if (item.Category == ChatResourceCategory.Video)
        {
            items.Add(CreateMenuItem("打开视频", null, item.IsAvailable, () => OpenExternally(item.LocalPath)));
            items.Add(CreateMenuItem("复制视频", null, item.IsAvailable, () => _ = CopyFileAsync(item.LocalPath)));
        }
        else
        {
            items.Add(CreateMenuItem("打开文件", MaterialSymbols.MaterialSymbolCodepoint.OpenInNew, item.IsAvailable, () => OpenExternally(item.LocalPath)));
            items.Add(CreateMenuItem("复制文件", null, item.IsAvailable, () => _ = CopyFileAsync(item.LocalPath)));
        }

        items.Add(CreateMenuItem("定位文件", null, item.IsAvailable, () => ShellFileLocator.ShowFileInFolder(item.LocalPath)));
        items.Add(CreateMenuItem("定位到聊天消息", null, item.Message.MessageId != 0, () => Locate(item)));

        var menu = new ContextMenu { ItemsSource = items };
        ContextMenuHelper.Open(owner, menu);
    }

    private static MenuItem CreateMenuItem(string header, MaterialSymbols.MaterialSymbolCodepoint? icon, bool isEnabled, Action action)
    {
        var menuItem = new MenuItem { Header = header, IsEnabled = isEnabled };
        if (icon is { } symbol)
        {
            menuItem.Icon = new MaterialSymbols.Avalonia.MaterialSymbol
            {
                Symbol = symbol,
                Style = MaterialSymbols.Avalonia.IconStyle.Rounded,
                Width = 20,
                Height = 20,
            };
        }

        menuItem.Click += (_, _) => action();
        return menuItem;
    }

    private void Locate(ChatResourceItem item)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        _ = _viewModel.LocateAsync(item);
    }

    private async Task CopyImageAsync(string? path)
    {
        await App.Host.Services.GetRequiredService<IClipboardService>().SetImageAsync(this, path);
        App.Host.Services.GetRequiredService<IDialogService>().ShowSnackbar("已复制图片");
    }

    private async Task CopyFileAsync(string? path)
    {
        await App.Host.Services.GetRequiredService<IClipboardService>().SetFileAsync(this, path);
        App.Host.Services.GetRequiredService<IDialogService>().ShowSnackbar("已复制文件");
    }

    private static void OpenExternally(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !ArchiveFile.Exists(path))
            return;

        try
        {
            // 归档里的文件先解到临时目录, 外部程序只能打开真实文件
            Process.Start(new ProcessStartInfo
            {
                FileName = ArchiveFile.GetLocalPath(path),
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    // ---------- 查看图片 ----------

    /// <summary>查看器里能左右切换的资源: 当前列表里可以打开的图片或表情</summary>
    private List<ChatResourceItem> GetViewableItems() =>
        _viewModel.VisibleItems.Where(static item => item.IsAvailable && !item.IsVideo && item.Category != ChatResourceCategory.File).ToList();

    private void OpenDetail(ChatResourceItem item)
    {
        if (!item.IsAvailable || item.LocalPath is null)
            return;

        _detailItem = item;
        DetailViewer.SourcePath = item.LocalPath;
        DetailViewer.ResetView();
        // 文件名多是 MD5, 标题写发送人和时间
        DetailTitle.Text = string.IsNullOrWhiteSpace(item.Message.Name) ? item.Name : item.Message.Name;
        DetailSubtitle.Text = item.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        var items = GetViewableItems();
        var index = items.IndexOf(item);
        // 两端停用而不是隐藏, 按钮位置不跳
        DetailPrevButton.IsEnabled = index > 0;
        DetailNextButton.IsEnabled = index >= 0 && index < items.Count - 1;

        DetailView.IsVisible = true;
        Focus();
        // 查看器刚显示时还没排版, 等有了尺寸再按窗口缩放
        Dispatcher.UIThread.Post(DetailViewer.ResetView, DispatcherPriority.Loaded);

        // 看到列表末尾时接着扫描, 下一张才能接上
        if (index >= items.Count - 3)
            _ = _viewModel.LoadMoreAsync();
    }

    private void CloseDetail()
    {
        if (!DetailView.IsVisible)
            return;

        DetailView.IsVisible = false;
        DetailViewer.SourcePath = null;
        _detailItem = null;
        Focus();
    }

    private void StepDetail(int delta)
    {
        if (_detailItem is null)
            return;

        var items = GetViewableItems();
        var index = items.IndexOf(_detailItem) + delta;
        if (index >= 0 && index < items.Count)
            OpenDetail(items[index]);
    }

    private void DetailBack_Click(object? sender, RoutedEventArgs e) => CloseDetail();

    private void DetailPrev_Click(object? sender, RoutedEventArgs e) => StepDetail(-1);

    private void DetailNext_Click(object? sender, RoutedEventArgs e) => StepDetail(1);

    private void DetailFit_Click(object? sender, RoutedEventArgs e) => DetailViewer.ResetView();

    private void DetailCopy_Click(object? sender, RoutedEventArgs e) => _ = CopyImageAsync(_detailItem?.LocalPath);

    private void DetailShowInFolder_Click(object? sender, RoutedEventArgs e) => ShellFileLocator.ShowFileInFolder(_detailItem?.LocalPath);

    private void DetailLocate_Click(object? sender, RoutedEventArgs e)
    {
        if (_detailItem is { } item)
            Locate(item);
    }
}
