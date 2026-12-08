using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.ComponentModel;
using System.Linq;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class GroupMessageSearchView : UserControl
{
    private const double LoadMoreThreshold = 260;
    private readonly GroupMessageSearchViewModel _viewModel;
    private readonly IClipboardService _clipboard;
    private ScrollViewer? _resultScrollViewer;
    private int _resetResultScrollRequestId;

    public GroupMessageSearchView(
        GroupMessageSearchViewModel viewModel,
        IClipboardService clipboard)
    {
        _viewModel = viewModel;
        _clipboard = clipboard;
        DataContext = viewModel;
        InitializeComponent();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        GroupFilterTextBox.AddHandler(KeyDownEvent, GroupFilterTextBox_KeyDown, RoutingStrategies.Tunnel);
        GroupFilterTextBox.GotFocus += (_, _) =>
        {
            _viewModel.UpdateFilterSuggestions();
            UpdateFilterSuggestionPopup();
        };
        GroupFilterTextBox.LostFocus += (_, _) => Dispatcher.UIThread.Post(UpdateFilterSuggestionPopup, DispatcherPriority.Background);
        FilterSuggestionPopup.Closed += (_, _) =>
        {
            // 点浮层外面 (轻触关闭) 时清掉建议, 再次输入或聚焦时重新列出
            if (!GroupFilterTextBox.IsKeyboardFocusWithin)
                _viewModel.DismissFilterSuggestions();
        };
        // 页面初始是隐藏的, 列表模板 (及其 ScrollViewer) 要第一次显示后才存在
        SearchResultListBox.TemplateApplied += (_, _) => AttachScrollViewers();
    }

    private async void QueryTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await _viewModel.Search();
    }

    private void ClearQuery_Click(object? sender, RoutedEventArgs e)
    {
        _viewModel.Clear();
        QueryTextBox.Focus();
    }

    // 上下键在补全建议间移动, 回车填入选中的建议; 没选建议时回车重新搜索, 使过滤生效. Esc 收起建议.
    // 在隧道阶段处理, 否则上下键先被输入框拿去移动光标
    private async void GroupFilterTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _viewModel.HasFilterSuggestions:
                e.Handled = true;
                _viewModel.MoveFilterSuggestionHighlight(1);
                return;
            case Key.Up when _viewModel.HasFilterSuggestions:
                e.Handled = true;
                _viewModel.MoveFilterSuggestionHighlight(-1);
                return;
            case Key.Escape when _viewModel.HasFilterSuggestions:
                e.Handled = true;
                _viewModel.DismissFilterSuggestions();
                return;
            case Key.Enter:
                e.Handled = true;
                if (_viewModel.HighlightedFilterSuggestion is { } suggestion)
                    await _viewModel.ApplyFilterSuggestionAsync(suggestion);
                else
                {
                    _viewModel.DismissFilterSuggestions();
                    await _viewModel.Search();
                }

                return;
        }
    }

    private async void FilterSuggestion_Click(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || sender is not Control { DataContext: SearchFilterSuggestion suggestion })
            return;

        await _viewModel.ApplyFilterSuggestionAsync(suggestion);
        GroupFilterTextBox.Focus();
        GroupFilterTextBox.CaretIndex = GroupFilterTextBox.Text?.Length ?? 0;
    }

    /// <summary>有建议且焦点在过滤框 (或正在点浮层) 时打开浮层</summary>
    private void UpdateFilterSuggestionPopup()
    {
        var show = _viewModel.HasFilterSuggestions &&
                   (GroupFilterTextBox.IsKeyboardFocusWithin || FilterSuggestionPanel.IsPointerOver);
        if (FilterSuggestionPopup.IsOpen != show)
            FilterSuggestionPopup.IsOpen = show;
    }

    private async void LocateResult_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaGroupMessageSearchResult result })
            return;

        e.Handled = true;
        await _viewModel.OpenResultInMessageTabAsync(result);
    }

    // 在选中的卡片上按回车和双击效果相同
    private async void SearchResultListBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || SearchResultListBox.SelectedItem is not AvaGroupMessageSearchResult result)
            return;

        e.Handled = true;
        await _viewModel.OpenResultInMessageTabAsync(result);
    }

    // 双击卡片和回车效果相同; 双击行尾的定位按钮已经由按钮自己处理
    private async void SearchResultListBox_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInsideButton(e.Source) || FindSearchResult(e.Source) is not { } result)
            return;

        e.Handled = true;
        await _viewModel.OpenResultInMessageTabAsync(result);
    }

    // 点击会话行选中它, 右边显示它的结果. 行内控件冒泡上来的 Click 不算
    private void SearchGroupItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: AvaGroupMessageSearchGroup group } && ReferenceEquals(e.Source, sender))
            _viewModel.SelectedGroup = group;
    }

    private void AttachScrollViewers()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_resultScrollViewer is not null)
                _resultScrollViewer.PropertyChanged -= OnResultScrollViewerPropertyChanged;

            _resultScrollViewer = FindScrollViewer(SearchResultListBox);
            if (_resultScrollViewer is not null)
                _resultScrollViewer.PropertyChanged += OnResultScrollViewerPropertyChanged;
        }, DispatcherPriority.Loaded);
    }

    private async void OnResultScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ScrollViewer.OffsetProperty || _resultScrollViewer is null)
            return;

        var maxOffset = Math.Max(0, _resultScrollViewer.Extent.Height - _resultScrollViewer.Viewport.Height);
        if (maxOffset - _resultScrollViewer.Offset.Y > LoadMoreThreshold)
            return;

        await _viewModel.LoadMoreResultsAsync();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GroupMessageSearchViewModel.HasFilterSuggestions))
            UpdateFilterSuggestionPopup();

        if (e.PropertyName == nameof(GroupMessageSearchViewModel.SelectedGroup))
        {
            ResetResultScrollToTop();
        }
    }

    private void ResetResultScrollToTop()
    {
        var requestId = ++_resetResultScrollRequestId;
        SetResultScrollToTop();

        Dispatcher.UIThread.Post(() =>
        {
            if (requestId == _resetResultScrollRequestId)
                SetResultScrollToTop();
        }, DispatcherPriority.Loaded);

        Dispatcher.UIThread.Post(() =>
        {
            if (requestId == _resetResultScrollRequestId)
                SetResultScrollToTop();
        }, DispatcherPriority.Background);
    }

    private void SetResultScrollToTop()
    {
        if (_resultScrollViewer is null)
            return;

        SmoothScrollViewer.CancelAnimation(_resultScrollViewer);
        _resultScrollViewer.Offset = _resultScrollViewer.Offset.WithY(0);
    }

    // 右键卡片 (含内边距) 时先选中它, 菜单在鼠标位置打开
    private void SearchResultListBox_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not
            { DataContext: AvaGroupMessageSearchResult result } owner)
            return;

        e.Handled = true;
        SearchResultListBox.SelectedItem = result;

        var copyMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = result.CanLocate,
        };
        copyMenuItem.Click += async (_, _) =>
        {
            var payload = await _viewModel.CreateSearchResultCopyPayloadAsync(result);
            await _clipboard.SetMessagePayloadAsync(owner, payload);
        };

        var locateMenuItem = new MenuItem
        {
            Header = "定位到聊天消息",
            IsEnabled = result.CanLocate,
        };
        // 目标被消息页的筛选排除时, 定位会自动清除那个会话的筛选 (MessageTabViewModel.JumpToConversationMessageAsync)
        locateMenuItem.Click += async (_, _) => await _viewModel.OpenResultInMessageTabAsync(result);

        var contextMenu = new ContextMenu
        {
            ItemsSource = new Control[]
            {
                copyMenuItem,
                new Separator(),
                locateMenuItem,
            },
        };

        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void SearchGroupItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var group = sender is Control { DataContext: AvaGroupMessageSearchGroup item }
            ? item
            : FindSearchGroup(e.Source);
        if (group is null || sender is not Control owner)
            return;

        e.Handled = true;

        var (header, id) = CreateCopyConversationIdMenu(group);
        var copyMenuItem = new MenuItem
        {
            Header = header,
            IsEnabled = !string.IsNullOrWhiteSpace(id),
        };
        copyMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(id))
                await _clipboard.SetTextAsync(id);
        };

        ContextMenuHelper.Open(owner, new ContextMenu
        {
            ItemsSource = new Control[] { copyMenuItem },
        });
    }

    private static AvaGroupMessageSearchResult? FindSearchResult(object? source)
    {
        return source switch
        {
            Control { DataContext: AvaGroupMessageSearchResult result } => result,
            Visual visual => visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(control => control.DataContext)
                .OfType<AvaGroupMessageSearchResult>()
                .FirstOrDefault(),
            _ => null,
        };
    }

    private static bool IsInsideButton(object? source)
    {
        return source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null;
    }

    private static AvaGroupMessageSearchGroup? FindSearchGroup(object? source)
    {
        return source switch
        {
            Control { DataContext: AvaGroupMessageSearchGroup group } => group,
            Visual visual => visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(control => control.DataContext)
                .OfType<AvaGroupMessageSearchGroup>()
                .FirstOrDefault(),
            _ => null,
        };
    }

    private static (string Header, string? Id) CreateCopyConversationIdMenu(AvaGroupMessageSearchGroup group)
    {
        return group.ConversationType switch
        {
            AvaConversationType.Group or AvaConversationType.PCQQGroup =>
                ("复制群号", group.GroupId == 0 ? null : group.GroupId.ToString()),
            AvaConversationType.Private or AvaConversationType.PCQQPrivate =>
                ("复制QQ号", group.PeerUin == 0 ? null : group.PeerUin.ToString()),
            AvaConversationType.AndroidMobileQQGroup =>
                ("复制群号", group.AndroidMobileQQPeerUin),
            AvaConversationType.AndroidMobileQQPrivate =>
                ("复制QQ号", group.AndroidMobileQQPeerUin),
            AvaConversationType.Icalingua when group.IcalinguaRoomId < 0 =>
                ("复制群号", (-group.IcalinguaRoomId).ToString()),
            AvaConversationType.Icalingua when group.IcalinguaRoomId > 0 =>
                ("复制QQ号", group.IcalinguaRoomId.ToString()),
            _ => ("复制QQ号", null),
        };
    }

    private static ScrollViewer? FindScrollViewer(Control control)
    {
        return control.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
    }

}
