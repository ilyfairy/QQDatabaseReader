using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Material3Expressive.Components;
using Material3Expressive.Foundation.Overlays;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class DatabaseTab : UserControl
{
    private readonly DatabaseTabViewModel _viewModel;

    /// <summary>行菜单对应的文件</summary>
    private DatabaseSourceFile? _menuFile;

    public DatabaseTab(DatabaseTabViewModel viewModel, ViewModelTokenService viewModelTokenService)
    {
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        ScrollBarGutter.Attach(SourcesScroll, SourcesPanel, 24);
    }

    // ---------- 页面操作 ----------

    private async void CloseAll_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.CloseAllDatabasesAsync();
    }

    private void Menu_DismissRequested(object? sender, DismissRequestedEventArgs e)
    {
        if (sender is DropdownMenu menu)
            menu.IsOpen = false;
    }

    // ---------- 文件行 ----------

    private void File_Click(object? sender, RoutedEventArgs e)
    {
        // 只认整行的点击, 不认行内控件冒泡上来的 Click
        if (sender is Control { DataContext: DatabaseSourceFile file } row && ReferenceEquals(e.Source, sender))
            OpenFileMenu(row, file, pointer: null);
    }

    private void File_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: DatabaseSourceFile file } row)
        {
            // 右键时菜单出现在光标处; 键盘的菜单键没有位置, 出现在行下面
            OpenFileMenu(row, file, e.TryGetPosition(row, out var position) ? position : null);
            e.Handled = true;
        }
    }

    /// <param name="pointer">光标在行内的位置; 为 null 时菜单出现在行的左下方</param>
    private void OpenFileMenu(Control target, DatabaseSourceFile file, Point? pointer)
    {
        _menuFile = file;
        ExportMenuItem.IsVisible = file.CanExport;
        RemoveMenuItem.IsEnabled = file.CanRemove;
        RemoveMenuItem.SupportingText = file.CanRemove ? null : "随整组移除";
        FileMenu.PlacementTarget = target;
        // 菜单默认贴在行的下边缘左侧, 偏移量从那里算起
        FileMenu.Offset = pointer is { } p ? new Vector(p.X, p.Y - target.Bounds.Height) : default;
        FileMenu.IsOpen = true;
    }

    private async void ExportFile_Click(object? sender, RoutedEventArgs e)
    {
        FileMenu.IsOpen = false;
        if (_menuFile is { CanExport: true } file)
            await _viewModel.ExportDatabase(file.Item);
    }

    private void RemoveFile_Click(object? sender, RoutedEventArgs e)
    {
        FileMenu.IsOpen = false;
        if (_menuFile is { CanRemove: true } file)
            _viewModel.RemoveDatabase(file.Item);
    }
}

/// <summary>竖向滚动条出现时会占用内容右侧的宽度, 这时从内容的右边距里扣掉这部分, 让内容右边缘和上方的标题, 按钮对齐</summary>
internal static class ScrollBarGutter
{
    public static void Attach(ScrollViewer scrollViewer, Control content, double rightMargin)
    {
        scrollViewer.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollBar>("PART_VerticalScrollBar") is not { } bar)
                return;

            void Sync()
            {
                var right = Math.Max(0, rightMargin - (bar.IsVisible ? bar.Bounds.Width : 0));
                var margin = content.Margin;
                if (Math.Abs(margin.Right - right) > 0.5)
                    content.Margin = new Thickness(margin.Left, margin.Top, right, margin.Bottom);
            }

            bar.PropertyChanged += (_, args) =>
            {
                if (args.Property == Visual.BoundsProperty || args.Property == Visual.IsVisibleProperty)
                    Sync();
            };
            Sync();
        };
    }
}
