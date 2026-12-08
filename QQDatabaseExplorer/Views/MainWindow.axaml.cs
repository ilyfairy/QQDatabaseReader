using Avalonia;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using ComposeAnimation;
using Material3Expressive.Components;
using Material3Expressive.Foundation.Overlays;
using MaterialSymbols;
using MaterialSymbols.Avalonia;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class MainWindow : Window, IOverlayHost
{
    /// <summary>导航栏的目的地, 按显示顺序排列; 下标即 <see cref="MainViewModel"/> 的页面下标</summary>
    private static readonly (int PageIndex, string Label, MaterialSymbolCodepoint Icon)[] Destinations =
    [
        (MainViewModel.MessageTabIndex, "消息", MaterialSymbolCodepoint.Chat),
        (MainViewModel.SearchTabIndex, "搜索", MaterialSymbolCodepoint.Search),
        (MainViewModel.DatabaseTabIndex, "数据源", MaterialSymbolCodepoint.Database),
        (MainViewModel.SettingsTabIndex, "设置", MaterialSymbolCodepoint.Settings),
    ];

    private readonly IDialogService _dialogService;
    private readonly ConfigService _configService;
    private readonly DatabaseConfigApplicationService _databaseConfigApplicationService;
    private readonly MainViewModel _mainViewModel;
    private readonly DatabaseTabViewModel _databaseViewModel;
    private readonly List<(int PageIndex, NavigationRailItem Item, MaterialSymbol Icon)> _railItems = [];

    public MainWindow(
        MainViewModel mainViewModel,
        MainView mainView,
        IDialogService dialogService,
        ConfigService configService,
        DatabaseConfigApplicationService databaseConfigApplicationService,
        DatabaseTabViewModel databaseViewModel)
    {
        AnimationScope.Initialize(this);
        DataContext = mainViewModel;
        _dialogService = dialogService;
        _configService = configService;
        _databaseConfigApplicationService = databaseConfigApplicationService;
        _mainViewModel = mainViewModel;
        _databaseViewModel = databaseViewModel;

        InitializeComponent();
        MenuShapes.Apply(OpenMenu);
        PageHost.Content = mainView;

        foreach (var (pageIndex, label, icon) in Destinations)
        {
            var symbol = new MaterialSymbol { Symbol = icon, Style = IconStyle.Rounded, Width = 24, Height = 24 };
            var item = new NavigationRailItem { Label = label, Icon = symbol };
            item.Click += (_, _) => _mainViewModel.SelectTab(pageIndex);
            _railItems.Add((pageIndex, item, symbol));
            Rail.Items.Add(item);
        }

        _mainViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedTabIndex))
                SyncRailSelection();
        };
        SyncRailSelection();

        // 根面板用来接住焦点, 本身没有焦点样式
        Root.Focusable = true;
        Root.FocusAdorner = null;
        Root.IsTabStop = false;
        AddHandler(PointerPressedEvent, Window_PointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// 输入框有焦点时点了它外面 (会话, 消息, 空白处), 输入框就失去焦点. 列表项等不抢焦点的地方被点了
    /// 焦点会一直留在输入框里, 一直显示聚焦的样子
    /// </summary>
    private void Window_PointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is not TextBox focused)
            return;

        if (e.Source is Visual source && (ReferenceEquals(source, focused) || focused.IsVisualAncestorOf(source)))
            return;

        Root.Focus(NavigationMethod.Pointer);
    }

    public void AddOverlay(Control overlay) => Root.Children.Add(overlay);

    public void RemoveOverlay(Control overlay) => Root.Children.Remove(overlay);

    public void ShowSnackbar(string message)
    {
        _ = Snackbars.State.ShowSnackbarAsync(message);
    }

    public void ShowImage(string path)
    {
        ImageViewer.Show(path);
    }

    private void SyncRailSelection()
    {
        foreach (var (pageIndex, item, icon) in _railItems)
        {
            var selected = pageIndex == _mainViewModel.SelectedTabIndex;
            item.IsSelected = selected;
            icon.Fill = selected ? 1 : 0;
        }
    }

    // ---------- 打开菜单 ----------

    private void OpenButton_Click(object? sender, RoutedEventArgs e)
    {
        // 没有打开任何数据库时关闭项不可用
        CloseAllItem.IsEnabled = _databaseViewModel.HasSources;
        OpenMenu.PlacementTarget = OpenButton;
        OpenMenu.IsOpen = true;
    }

    private void OpenMenu_DismissRequested(object? sender, DismissRequestedEventArgs e)
    {
        OpenMenu.IsOpen = false;
    }

    private Task OpenDatabaseAsync(DatabasePlatformType platformType)
    {
        OpenMenu.IsOpen = false;
        return _dialogService.ShowOpenDatabaseDialog(platformType: platformType);
    }

    private async void OpenQQNT_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.QQNT);

    private async void OpenAndroidQQNT_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.AndroidQQNT);

    private async void OpenAndroidMobileQQ_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.AndroidMobileQQ);

    private async void OpenPCQQ_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.PCQQ);

    private async void OpenIcalingua_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.Icalingua);

    private async void OpenWeCom_Click(object? sender, RoutedEventArgs e) => await OpenDatabaseAsync(DatabasePlatformType.WeCom);

    private async void SaveConfig_Click(object? sender, RoutedEventArgs e)
    {
        OpenMenu.IsOpen = false;
        await SaveConfigAsync();
    }

    private async void LoadConfig_Click(object? sender, RoutedEventArgs e)
    {
        OpenMenu.IsOpen = false;
        await LoadConfigAsync();
    }

    private async void CloseAll_Click(object? sender, RoutedEventArgs e)
    {
        OpenMenu.IsOpen = false;
        await _databaseViewModel.CloseAllDatabasesAsync();
    }

    public async Task SaveConfigAsync()
    {
        var filePath = await FilePickers.SaveFileAsync(StorageProvider, FilePickers.Keys.ConfigSave, new FilePickerSaveOptions
        {
            Title = "保存数据库配置",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("JSON 配置文件")
                {
                    Patterns = ["*.json"],
                },
            ],
        });
        if (filePath is null)
            return;

        try
        {
            await _configService.SaveToFileAsync(filePath);
            ShowSnackbar("数据库配置已保存");
        }
        catch (Exception ex)
        {
            await _dialogService.ShowMessageBox($"保存数据库配置失败:\n{ex.Message}", "错误");
        }
    }

    public async Task LoadConfigAsync()
    {
        if (_mainViewModel.IsLoadingConfig)
            return;

        var filePath = await FilePickers.OpenFileAsync(StorageProvider, FilePickers.Keys.ConfigOpen, new FilePickerOpenOptions
        {
            Title = "打开数据库配置",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON 配置文件")
                {
                    Patterns = ["*.json"],
                },
            ],
        });
        if (filePath is null || !File.Exists(filePath))
            return;

        try
        {
            var config = await _configService.LoadFromFileAsync(filePath);
            if (config is null)
                return;

            var errors = await _databaseConfigApplicationService.ApplyAsync(config);
            if (errors.Count > 0)
                await _dialogService.ShowMessageBox(CreateConfigApplyErrorMessage(errors), "错误");
        }
        catch (Exception ex)
        {
            await _dialogService.ShowMessageBox($"打开数据库配置失败:\n{ex.Message}", "错误");
        }
    }

    private static string CreateConfigApplyErrorMessage(IReadOnlyList<DatabaseConfigApplyError> errors)
    {
        return "部分数据库配置打开失败:\n" +
               string.Join("\n", errors.Select(static error => $"{error.Type}: {error.Message}"));
    }
}
