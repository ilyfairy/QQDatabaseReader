using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Rendering.Composition;
using Avalonia.Controls;
using Avalonia.Input;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class MainView : UserControl
{
    // M3 的 fade through: 新页面淡入, 同时从 0.92 放大到 1, 用 emphasized decelerate 曲线
    private static readonly TimeSpan PageEnterDuration = TimeSpan.FromMilliseconds(300);
    private static readonly SplineEasing EmphasizedDecelerate = new(0.05, 0.7, 0.1, 1);

    private readonly IDialogService _dialogService;
    private readonly MainViewModel _viewModel;
    private readonly ContentControl[] _pages;

    public MainView(
        MainViewModel viewModel,
        MessageTab messageTab,
        DatabaseTab databaseTab,
        GroupMessageSearchView groupMessageSearchView,
        SettingsTab settingsTab,
        ViewModelTokenService viewModelTokenService,
        IDialogService dialogService)
    {
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);
        DataContext = viewModel;
        _dialogService = dialogService;
        _viewModel = viewModel;
        InitializeComponent();

        MessagePage.Content = messageTab;
        DatabasePage.Content = databaseTab;
        SearchPage.Content = groupMessageSearchView;
        SettingsPage.Content = settingsTab;

        // 按 MainViewModel.*TabIndex 索引
        _pages = [MessagePage, DatabasePage, SearchPage, SettingsPage];
        _viewModel.TabNavigationRequested += (_, index) => ShowPage(index);
        ShowPage(_viewModel.SelectedTabIndex);
    }

    private void ShowPage(int index)
    {
        for (var i = 0; i < _pages.Length; i++)
        {
            var page = _pages[i];
            var visible = i == index;
            if (page.IsVisible == visible)
                continue;

            page.IsVisible = visible;
            if (visible)
                PlayPageEnter(page);
        }
    }

    /// <summary>新页面的进入动画. 用合成器在渲染线程上跑, 页面第一次显示时 UI 线程忙着建界面也不会卡</summary>
    private void PlayPageEnter(Control page)
    {
        if (ElementComposition.GetElementVisual(page) is not { } visual)
            return;

        // 刚显示的页面还没排版, 用页面容器的大小算缩放中心
        var size = Pages.Bounds.Size;
        visual.CenterPoint = new Vector3D(size.Width / 2, size.Height / 2, 0);
        var compositor = visual.Compositor;

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, new CubicEaseOut());
        fade.Duration = TimeSpan.FromMilliseconds(210);

        var scale = compositor.CreateVector3DKeyFrameAnimation();
        scale.Target = "Scale";
        scale.InsertKeyFrame(0f, new Vector3D(0.92, 0.92, 1));
        scale.InsertKeyFrame(1f, new Vector3D(1, 1, 1), EmphasizedDecelerate);
        scale.Duration = PageEnterDuration;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Scale", scale);
    }

    private async void UserControl_Drop(object? sender, DragEventArgs e)
    {
        var file = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
        if (file is { })
        {
            var filePath = file.Path.LocalPath;
            if (!File.Exists(filePath))
                return;

            await _dialogService.ShowOpenDatabaseDialog(filePath, ownerToken: _viewModel.ViewModelToken);
        }
    }
}
