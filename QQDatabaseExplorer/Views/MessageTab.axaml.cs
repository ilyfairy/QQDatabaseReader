using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Material3Expressive.Foundation.Interaction;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels.MessageTab;
using QQDatabaseExplorer.ViewModels;
using QQDatabaseReader.Archives;

namespace QQDatabaseExplorer.Views;

public partial class MessageTab : UserControl
{
    private const double LoadPreviousThreshold = 50;
    private const double LoadNextThreshold = 50;
    private const double ScrollDirectionEpsilon = 0.5;
    private const double ReturnToLatestVisibleDistance = 240;
    private const double MessageSelectionDragThreshold = 5;
    private const double MessageSelectionCommitMinSize = 8;
    private const int ScrollAnchorRestoreAttempts = 8;
    private static readonly TimeSpan JumpHighlightHoldDuration = TimeSpan.FromMilliseconds(460);
    private static readonly TimeSpan HoverTimeDelay = TimeSpan.FromSeconds(1);

    private readonly MessageTabViewModel _viewModel;
    private readonly IClipboardService _clipboard;
    private readonly IVoicePlaybackService _voicePlaybackService;
    private readonly Dictionary<Control, CancellationTokenSource> _hoverTimeDelays = new();
    private ScrollViewer? _groupScrollViewer;
    private ScrollViewer? _messageScrollViewer;
    private bool _isLoadingFromScroll;
    private int _scrollOffsetSuppressCount;
    private int _scrollToBottomRequestId;
    private int _scrollToMessageRequestId;
    private readonly Dictionary<AvaQQMessage, int> _messageJumpHighlightVersions = new();
    private Point? _messageSelectionStartPoint;
    private bool _isMessageSelectionDragging;
    private TopLevel? _shortcutHost;
    private bool _isCtrlPressed;

    private sealed record ScrollAnchor(AvaQQMessage Message, double RelativeY);

    public MessageTab(
        MessageTabViewModel viewModel,
        ViewModelTokenService viewModelTokenService,
        IClipboardService clipboard,
        IVoicePlaybackService voicePlaybackService)
    {
        viewModelTokenService.AutoRegister(viewModel.ViewModelToken, this);

        DataContext = viewModel;
        _viewModel = viewModel;
        _clipboard = clipboard;
        _voicePlaybackService = voicePlaybackService;
        viewModel.View = this;
        _voicePlaybackService.StateChanged += VoicePlaybackService_StateChanged;

        InitializeComponent();
        MenuShapes.Apply(ConversationMenu);

        // 日期标签和发送人分组取决于相邻消息, 所以已加载的消息范围一变就重算.
        // 一页消息会以很多次单条变更到达; 等这批变更结束后重新分组一次, 仍在下一次布局之前
        _viewModel.Messages.CollectionChanged += (_, _) => ScheduleMessageRegrouping();
        _viewModel.Groups.CollectionChanged += (_, _) => _viewModel.NotifyConversationListChanged();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MessageTabViewModel.SelectedGroup) or nameof(MessageTabViewModel.GroupSearchText))
                _viewModel.NotifyConversationListChanged();
        };

        AttachedToVisualTree += (_, _) =>
        {
            AttachMessageScrollViewer();
            AttachShortcutHost();
            _viewModel.SetWeComAutoRefresh(true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _viewModel.SetWeComAutoRefresh(false);
            DetachMessageScrollViewer();
            DetachShortcutHost();
            _voicePlaybackService.StateChanged -= VoicePlaybackService_StateChanged;
        };
    }

    private Task PlayOrStopVoiceSegmentAsync(AvaQQMessageSegment voiceSegment)
    {
        return voiceSegment.IsVoiceAvailable
            ? _voicePlaybackService.PlayOrStopAsync(voiceSegment.VoiceLocalPath)
            : Task.CompletedTask;
    }

    private void VoicePlaybackService_StateChanged(object? sender, VoicePlaybackStateChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => _viewModel.UpdateVoicePlaybackState(e.CurrentPlayingPath));
    }

    public void ScrollToBottom()
    {
        var requestId = ++_scrollToBottomRequestId;
        HideMessageItems();
        _ = ScrollToBottomAsync(requestId);
    }

    public void ScrollToBottomFast()
    {
        if (_messageScrollViewer is null)
            return;

        SmoothScrollViewer.ScrollTo(
            _messageScrollViewer,
            _messageScrollViewer.Offset.WithY(GetMaxVerticalOffset()),
            fast: true);
        UpdateReturnToLatestButtonVisibility();
    }

    public void ScrollToTop()
    {
        StopStickingToBottom();
        if (_messageScrollViewer is null)
            return;

        SmoothScrollViewer.ScrollTo(
            _messageScrollViewer,
            _messageScrollViewer.Offset.WithY(0),
            fast: true);
        UpdateReturnToLatestButtonVisibility();
    }

    public void ScrollToMessage(long messageId)
    {
        StopStickingToBottom();
        var requestId = ++_scrollToMessageRequestId;
        _ = ScrollToMessageAsync(messageId, requestId);
    }

    public void ScrollToMessageIfNeeded(long messageId)
    {
        StopStickingToBottom();
        var requestId = ++_scrollToMessageRequestId;
        _ = ScrollToMessageAsync(messageId, requestId, onlyWhenOutsideViewport: true);
    }

    public void HideMessagesUntilNextScrollToBottom()
    {
        _scrollToBottomRequestId++;
        _scrollToMessageRequestId++;
        HideMessageItems();
    }

    public void HideMessagesUntilNextMessageJump()
    {
        _scrollToBottomRequestId++;
        _scrollToMessageRequestId++;
        HideMessageItems();
    }

    public void ShowMessagesImmediately()
    {
        _scrollToBottomRequestId++;
        _scrollToMessageRequestId++;
        ShowMessageItems();
    }

    public async Task WaitForMessageRefreshFrameAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
    }

    private void AttachMessageScrollViewer()
    {
        Dispatcher.UIThread.Post(() =>
        {
            DetachMessageScrollViewer();
            _groupScrollViewer = GroupScrollViewer;
            GroupItemsControl.AddHandler(PointerPressedEvent, GroupItemsControl_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            _messageScrollViewer = MessageScrollViewer;
            if (_messageScrollViewer is not null)
            {
                _messageScrollViewer.PropertyChanged += OnMessageScrollViewerPropertyChanged;
                _messageScrollViewer.AddHandler(PointerWheelChangedEvent, OnMessageScrollWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
                _messageScrollViewer.AddHandler(PointerPressedEvent, OnMessageScrollPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            }

            UpdateReturnToLatestButtonVisibility();

            MessageItemsControl.AddHandler(
                Control.RequestBringIntoViewEvent,
                OnMessageContentRequestBringIntoView,
                RoutingStrategies.Bubble,
                handledEventsToo: true);
        }, DispatcherPriority.Loaded);
    }

    private void DetachMessageScrollViewer()
    {
        MessageItemsControl.RemoveHandler(Control.RequestBringIntoViewEvent, OnMessageContentRequestBringIntoView);
        _groupScrollViewer = null;

        if (_messageScrollViewer is not null)
        {
            _messageScrollViewer.PropertyChanged -= OnMessageScrollViewerPropertyChanged;
            _messageScrollViewer.RemoveHandler(PointerWheelChangedEvent, OnMessageScrollWheel);
            _messageScrollViewer.RemoveHandler(PointerPressedEvent, OnMessageScrollPointerPressed);
            _messageScrollViewer = null;
        }
    }

    private void OnMessageContentRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (e.TargetObject is Visual visual &&
            visual.FindAncestorOfType<ItemsControl>(includeSelf: true) == MessageItemsControl)
        {
            e.Handled = true;
        }
    }

    private void OnMessageScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.OffsetProperty)
        {
            OnMessageScrollOffsetChanged(e.GetNewValue<Vector>(), e.GetOldValue<Vector>());
            UpdateStickyDate();
        }
        else if (e.Property == ScrollViewer.ExtentProperty ||
                 e.Property == ScrollViewer.ViewportProperty)
        {
            KeepAtBottomIfSticky();
            KeepHeldScrollAnchor();
            UpdateReturnToLatestButtonVisibility();
            UpdateStickyDate();
        }
    }

    // ---------- 浮动日期 ----------

    // 和样式一致: 浮动日期的上边距 (Border.date-chip.sticky), 列表里日期分隔的上边距 (Border.date-chip)
    private const double StickyDateTop = 8;
    private const double DateChipTopMargin = 18;
    // 下一天的日期分隔离浮动日期这么近时开始把它往上顶
    private const double StickyDateGap = 6;
    private const double StickyDateFallbackHeight = 24;

    /// <summary>
    /// 顶部浮动日期显示最上面那条消息的日期. 列表没有虚拟化, 按容器位置二分找到顶部那条, 只看附近几条,
    /// 滚动时开销很小. 当天的日期分隔本身在顶部可见时隐藏; 下一天的分隔靠近时按距离往上顶
    /// </summary>
    private void UpdateStickyDate()
    {
        if (_messageScrollViewer is null ||
            MessageItemsControl.Opacity == 0 ||
            _viewModel.IsLoadingInitialMessages ||
            MessageItemsControl.ItemsPanelRoot is not { } panel ||
            _messageScrollViewer.Content is not Visual content ||
            panel.TranslatePoint(default, content) is not { } panelInContent)
        {
            StickyDateChip.IsVisible = false;
            return;
        }

        // 偏移刚变化时布局还没按新偏移排好, 不能直接取容器在视口里的位置; 用容器在内容里的位置减去当前偏移
        var originY = panelInContent.Y - _messageScrollViewer.Offset.Y;
        var items = MessageItemsControl.Items;
        var count = items.Count;
        double Top(int index) => MessageItemsControl.ContainerFromIndex(index) is { } container
            ? originY + container.Bounds.Y
            : double.NaN;

        // 最后一条顶边在浮动日期位置之上的消息
        var current = -1;
        for (int low = 0, high = count - 1; low <= high;)
        {
            var middle = (low + high) / 2;
            var top = Top(middle);
            if (double.IsNaN(top))
                break;

            if (top <= StickyDateTop)
            {
                current = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        if (current < 0)
        {
            StickyDateChip.IsVisible = false;
            return;
        }

        double ChipTop(int index) => Top(index) + ((AvaQQMessage)items[index]!).RowMargin.Top + DateChipTopMargin;

        // 顶部这条消息自带的日期分隔还没越过浮动日期的位置: 当前还是前一天, 这个分隔是接下来要顶上来的那个.
        // 越过后浮动日期换成新的一天, 列表里的分隔从它下面滑过去
        var dayIndex = current;
        if (items[current] is AvaQQMessage { ShowDateSeparator: true } && ChipTop(current) > StickyDateTop)
            dayIndex = current - 1;

        string? label = null;
        var isToday = false;
        for (var index = dayIndex; index >= 0 && label is null; index--)
        {
            if (items[index] is AvaQQMessage candidate)
            {
                label = MessageRowGrouping.DayLabel(candidate);
                isToday = MessageRowGrouping.IsToday(candidate);
            }
        }

        // 已加载的最早一天在顶部, 上面没有别的日期; 今天的消息不用显示日期
        if (label is null || isToday)
        {
            StickyDateChip.IsVisible = false;
            return;
        }

        var chipHeight = StickyDateChip.Bounds.Height > 0 ? StickyDateChip.Bounds.Height : StickyDateFallbackHeight;
        var pushLimit = StickyDateTop + chipHeight + StickyDateGap;
        var push = 0d;
        for (var index = dayIndex + 1; index < count; index++)
        {
            var top = Top(index);
            if (double.IsNaN(top) || top > pushLimit)
                break;

            if (items[index] is AvaQQMessage { ShowDateSeparator: true })
            {
                var chipTop = ChipTop(index);
                if (chipTop < pushLimit)
                    push = chipTop - pushLimit;
                break;
            }
        }

        StickyDateText.Text = label;
        if (StickyDateChip.RenderTransform is Avalonia.Media.TranslateTransform translate)
            translate.Y = push;
        StickyDateChip.IsVisible = true;
    }

    // 加载更早/更新的消息并对齐后, 新消息里的图片, 头像, 表情等可能在之后才定下尺寸, 把下面的内容推走.
    // 对齐后的一小段时间内内容高度变了就按锚点再对齐一次; 用户滚动或跳转时立即停止
    private static readonly TimeSpan HoldScrollAnchorDuration = TimeSpan.FromSeconds(1.5);
    private ScrollAnchor? _heldScrollAnchor;
    private DateTime _heldScrollAnchorUntil;
    private bool _heldScrollAnchorPending;

    private void HoldScrollAnchor(ScrollAnchor anchor)
    {
        _heldScrollAnchor = anchor;
        _heldScrollAnchorUntil = DateTime.UtcNow + HoldScrollAnchorDuration;
    }

    private void ReleaseScrollAnchor() => _heldScrollAnchor = null;

    private void KeepHeldScrollAnchor()
    {
        if (_heldScrollAnchor is null || _heldScrollAnchorPending)
            return;

        if (DateTime.UtcNow >= _heldScrollAnchorUntil)
        {
            _heldScrollAnchor = null;
            return;
        }

        _heldScrollAnchorPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _heldScrollAnchorPending = false;
            if (_heldScrollAnchor is not { } anchor ||
                _messageScrollViewer is null ||
                DateTime.UtcNow >= _heldScrollAnchorUntil ||
                !TryGetAnchorRelativeY(anchor.Message, out var relativeY))
            {
                return;
            }

            var delta = relativeY - anchor.RelativeY;
            if (Math.Abs(delta) > 0.5)
                SetVerticalOffset(_messageScrollViewer.Offset.Y + delta);
        }, DispatcherPriority.Loaded);
    }

    // 切换会话滚到最底部后, 图片等内容可能在之后才加载完把列表撑高, 最后几条就跑到视口下面.
    // 滚到底后的一小段时间内内容变高就重新贴底; 用户滚动或跳转到别的消息时立即停止
    private static readonly TimeSpan StickToBottomDuration = TimeSpan.FromSeconds(3);
    private DateTime _stickToBottomUntil;
    private bool _stickToBottomPending;

    private void StartStickingToBottom() => _stickToBottomUntil = DateTime.UtcNow + StickToBottomDuration;

    private void StopStickingToBottom() => _stickToBottomUntil = default;

    private void KeepAtBottomIfSticky()
    {
        if (_stickToBottomPending || DateTime.UtcNow >= _stickToBottomUntil || _viewModel.HasNewerMessages)
            return;

        _stickToBottomPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _stickToBottomPending = false;
            if (_messageScrollViewer is not null && DateTime.UtcNow < _stickToBottomUntil)
                SetVerticalOffset(GetMaxVerticalOffset());
        }, DispatcherPriority.Loaded);
    }

    private void OnMessageScrollWheel(object? sender, PointerWheelEventArgs e)
    {
        StopStickingToBottom();
        ReleaseScrollAnchor();
    }

    private void OnMessageScrollPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        StopStickingToBottom();
        ReleaseScrollAnchor();
    }

    private void OnMessageScrollOffsetChanged(Vector offset, Vector previousOffset)
    {
        UpdateReturnToLatestButtonVisibility(offset);

        // 不是代码设的偏移 (键盘翻页, 拖滚动条等) 说明用户在滚动, 不再保持锚点
        if (_scrollOffsetSuppressCount == 0)
            ReleaseScrollAnchor();

        if (_messageScrollViewer is null ||
            _scrollOffsetSuppressCount > 0 ||
            _isLoadingFromScroll ||
            _viewModel.IsLoadingPrevious ||
            _viewModel.IsLoadingNext)
        {
            return;
        }

        var offsetDeltaY = offset.Y - previousOffset.Y;
        if (offsetDeltaY < -ScrollDirectionEpsilon &&
            _viewModel.HasOlderMessages &&
            offset.Y <= LoadPreviousThreshold)
        {
            LoadPreviousMessagesFromScroll();
            return;
        }

        var maxOffset = GetMaxVerticalOffset();
        if (offsetDeltaY > ScrollDirectionEpsilon &&
            _viewModel.HasNewerMessages &&
            maxOffset - offset.Y <= LoadNextThreshold)
        {
            LoadNextMessagesFromScroll();
        }
    }

    private async Task ScrollToBottomAsync(int requestId)
    {
        try
        {
            ReleaseScrollAnchor();
            await WaitForMessageLayoutAsync();

            if (requestId != _scrollToBottomRequestId || _messageScrollViewer is null)
                return;

            SetVerticalOffset(GetMaxVerticalOffset());
            StartStickingToBottom();
        }
        finally
        {
            if (requestId == _scrollToBottomRequestId)
                ShowMessageItems();
        }
    }

    private void HideMessageItems()
    {
        MessageItemsControl.Opacity = 0;
        MessageItemsControl.IsHitTestVisible = false;
        UpdateReturnToLatestButtonVisibility();
        UpdateStickyDate();
    }

    private void ShowMessageItems()
    {
        MessageItemsControl.Opacity = 1;
        MessageItemsControl.IsHitTestVisible = true;
        UpdateReturnToLatestButtonVisibility();
        UpdateStickyDate();
    }

    public async Task ScrollToGroupAsync(AvaQQGroup group)
    {
        await WaitForMessageLayoutAsync();

        if (GroupItemsControl.ContainerFromItem(group) is null)
        {
            // 会话列表是虚拟化的, 不在视口附近的行还没有容器, 交给列表自己滚过去
            GroupItemsControl.ScrollIntoView(group);
            return;
        }

        if (_groupScrollViewer is null ||
            GroupItemsControl.ContainerFromItem(group) is not { } container ||
            container.TranslatePoint(new Point(0, 0), _groupScrollViewer) is not { } relativePoint)
        {
            return;
        }

        var viewportHeight = _groupScrollViewer.Viewport.Height;
        var top = relativePoint.Y;
        var bottom = top + container.Bounds.Height;
        if (top >= 0 && bottom <= viewportHeight)
            return;

        var targetOffset = top < 0
            ? _groupScrollViewer.Offset.Y + top - 8
            : _groupScrollViewer.Offset.Y + bottom - viewportHeight + 8;
        var maxOffset = Math.Max(0, _groupScrollViewer.Extent.Height - viewportHeight);
        _groupScrollViewer.Offset = _groupScrollViewer.Offset.WithY(Math.Clamp(targetOffset, 0, maxOffset));
    }

    private async Task ScrollToMessageAsync(long messageId, int requestId, bool onlyWhenOutsideViewport = false)
    {
        try
        {
            ReleaseScrollAnchor();
            await WaitForMessageLayoutAsync();

            if (requestId != _scrollToMessageRequestId)
                return;

            var item = MessageItemsControl.Items.Cast<object>()
                .OfType<AvaQQMessage>()
                .FirstOrDefault(v => v.MessageId == messageId);
            if (item is null)
                return;

            if (TryGetMessageRelativeBounds(item, out var relativeY, out var messageHeight))
            {
                var viewportHeight = _messageScrollViewer?.Viewport.Height ?? 0;
                if (onlyWhenOutsideViewport &&
                    relativeY >= 0 &&
                    relativeY + messageHeight <= viewportHeight)
                {
                    FlashJumpTarget(item, requestId);
                    return;
                }

                var targetCenterY = relativeY + messageHeight / 2;
                var targetOffsetY = (_messageScrollViewer?.Offset.Y ?? 0) + targetCenterY - viewportHeight / 2;
                if (onlyWhenOutsideViewport && _messageScrollViewer is not null)
                {
                    await SmoothScrollToVerticalOffsetAsync(targetOffsetY);
                }
                else
                {
                    SetVerticalOffset(targetOffsetY);
                }
            }

            FlashJumpTarget(item, requestId);
        }
        finally
        {
            if (requestId == _scrollToMessageRequestId)
                ShowMessageItems();
        }
    }

    private async void FlashJumpTarget(AvaQQMessage message, int scrollRequestId)
    {
        var version = _messageJumpHighlightVersions.GetValueOrDefault(message) + 1;
        _messageJumpHighlightVersions[message] = version;

        try
        {
            if (scrollRequestId != _scrollToMessageRequestId)
            {
                return;
            }

            message.IsJumpHighlightVisible = true;
            await Task.Delay(JumpHighlightHoldDuration);
        }
        finally
        {
            if (_messageJumpHighlightVersions.TryGetValue(message, out var currentVersion) &&
                currentVersion == version)
            {
                message.IsJumpHighlightVisible = false;
                _messageJumpHighlightVersions.Remove(message);
            }
        }
    }

    private async void LoadPreviousMessagesFromScroll()
    {
        if (_messageScrollViewer is null)
            return;

        SmoothScrollViewer.CancelAnimation(_messageScrollViewer);
        _isLoadingFromScroll = true;
        // 前面插入更早的消息后, 原来的第一条可能和新消息归为一组, 日期标签和头像名字会去掉, 高度变小.
        // 锚点用它下面的消息, 它变矮只露出更多上方的新内容, 已经看到的内容不动
        var capture = new LoadAnchorCapture(this, avoidFirstMessage: true);

        try
        {
            int addedCount;
            using (capture)
                addedCount = await _viewModel.LoadPreviousMessagesAsync();
            if (addedCount == 0)
            {
                SetVerticalOffset(0);
                return;
            }

            RestoreScrollAnchorAfterLoad(capture.Anchor, capture.Offset, capture.ExtentHeight);
            SmoothScrollViewer.CancelAnimation(_messageScrollViewer);
            UpdateReturnToLatestButtonVisibility();
        }
        catch (Exception ex)
        {
            ShowMessageToast($"加载历史消息失败: {ex.Message}");
        }
        finally
        {
            _isLoadingFromScroll = false;
        }
    }

    private async void LoadNextMessagesFromScroll()
    {
        if (_messageScrollViewer is null)
            return;

        SmoothScrollViewer.CancelAnimation(_messageScrollViewer);
        _isLoadingFromScroll = true;
        var capture = new LoadAnchorCapture(this, avoidFirstMessage: false);

        try
        {
            int addedCount;
            using (capture)
                addedCount = await _viewModel.LoadNextMessagesAsync();
            if (addedCount == 0)
            {
                SetVerticalOffset(GetMaxVerticalOffset());
                return;
            }

            RestoreScrollAnchorAfterLoad(capture.Anchor, capture.Offset, capture.ExtentHeight);
            SmoothScrollViewer.CancelAnimation(_messageScrollViewer);
            UpdateReturnToLatestButtonVisibility();
        }
        catch (Exception ex)
        {
            ShowMessageToast($"加载消息失败: {ex.Message}");
        }
        finally
        {
            _isLoadingFromScroll = false;
        }
    }

    /// <summary>
    /// 加载时记下滚动锚点. 查数据库要一会儿, 这期间用户可能还在滚动, 所以锚点不在开始加载时取,
    /// 而是在列表第一次变化 (新消息插进来, 布局还没更新) 时取, 那一刻的位置才是用户最后看到的.
    /// 列表一直没变 (没有更多消息) 时在结束时取
    /// </summary>
    private sealed class LoadAnchorCapture : IDisposable
    {
        private readonly MessageTab _owner;
        // 加载前的第一条, 要在插入前记下, 插入后第一条就是新消息了
        private readonly AvaQQMessage? _avoid;
        private bool _captured;

        public LoadAnchorCapture(MessageTab owner, bool avoidFirstMessage)
        {
            _owner = owner;
            _avoid = avoidFirstMessage
                ? owner.MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>().FirstOrDefault()
                : null;
            _owner._viewModel.Messages.CollectionChanged += OnMessagesChanged;
        }

        public ScrollAnchor? Anchor { get; private set; }
        public Vector Offset { get; private set; }
        public double ExtentHeight { get; private set; }

        private void OnMessagesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Capture();

        private void Capture()
        {
            if (_captured || _owner._messageScrollViewer is not { } scrollViewer)
                return;

            _captured = true;
            // 加载期间的滚轮动画到这里为止, 否则对齐之后还会接着滚
            SmoothScrollViewer.CancelAnimation(scrollViewer);
            Anchor = _owner.CaptureScrollAnchor(_avoid);
            Offset = scrollViewer.Offset;
            ExtentHeight = scrollViewer.Extent.Height;
        }

        public void Dispose()
        {
            _owner._viewModel.Messages.CollectionChanged -= OnMessagesChanged;
            Capture();
        }
    }

    /// <param name="avoid">尽量不选它做锚点 (加载更早消息前的第一条, 它的高度会变)</param>
    private ScrollAnchor? CaptureScrollAnchor(AvaQQMessage? avoid = null)
    {
        if (_messageScrollViewer is null)
            return null;

        var firstLoaded = avoid;
        Control? firstLoadedContainer = null;
        var firstLoadedRelativeY = 0d;

        Control? bestContainer = null;
        AvaQQMessage? bestMessage = null;
        var bestRelativeY = 0d;
        var bestDistance = double.PositiveInfinity;
        var viewportHeight = _messageScrollViewer.Viewport.Height;

        foreach (var message in MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>())
        {
            var container = MessageItemsControl.ContainerFromItem(message);
            if (container is null)
                continue;

            var point = container.TranslatePoint(new Point(0, 0), _messageScrollViewer);
            if (point is null)
                continue;

            var top = point.Value.Y;
            var bottom = top + container.Bounds.Height;
            if (bottom < 0 || top > viewportHeight)
                continue;

            if (ReferenceEquals(message, firstLoaded))
            {
                firstLoadedContainer = container;
                firstLoadedRelativeY = top;
                continue;
            }

            var distance = top >= 0 ? top : Math.Abs(bottom);
            if (distance >= bestDistance)
                continue;

            bestContainer = container;
            bestMessage = message;
            bestRelativeY = top;
            bestDistance = distance;
        }

        if (bestContainer is not null && bestMessage is not null)
            return new ScrollAnchor(bestMessage, bestRelativeY);

        // 视口里只有原来的第一条 (很高的消息) 时只能用它
        if (firstLoadedContainer is not null && firstLoaded is not null)
            return new ScrollAnchor(firstLoaded, firstLoadedRelativeY);

        var firstMessage = MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>().FirstOrDefault();
        return firstMessage is null
            ? null
            : new ScrollAnchor(firstMessage, 0);
    }

    private void RestoreScrollAnchorAfterLoad(ScrollAnchor? anchor, Vector fallbackOffset, double fallbackExtentHeight)
    {
        _scrollOffsetSuppressCount++;

        try
        {
            // 分组标记 (日期标签, 连续消息) 要在对齐之前更新, 否则对齐之后行高才变, 内容又跳一下
            FlushMessageRegrouping();
            ExecuteMessageLayoutPass();

            if (anchor is null)
            {
                RestoreFallbackOffset(fallbackOffset);
                ExecuteMessageLayoutPass();
                return;
            }

            // 每改一次偏移, 虚拟化列表会把新进入视口的行从估计高度换成实际高度, 锚点又挪一点, 所以多对几次.
            // 只要锚点还能找到就以它为准; 按总高度差估算的退路只在锚点找不到时用 (总高度里含估计值, 会差几百像素)
            var anchorFound = false;
            for (var attempt = 0; attempt < ScrollAnchorRestoreAttempts; attempt++)
            {
                if (_messageScrollViewer is null)
                    return;

                if (!TryGetAnchorRelativeY(anchor.Message, out var currentRelativeY))
                    break;

                anchorFound = true;
                HoldScrollAnchor(anchor);
                var delta = currentRelativeY - anchor.RelativeY;
                if (Math.Abs(delta) <= 0.5)
                    return;

                SetVerticalOffset(_messageScrollViewer.Offset.Y + delta);
                ExecuteMessageLayoutPass();
            }

            if (anchorFound)
                return;

            RestoreFallbackOffset(fallbackOffset, fallbackExtentHeight);
            ExecuteMessageLayoutPass();
        }
        finally
        {
            _scrollOffsetSuppressCount--;
        }
    }

    private bool TryGetAnchorRelativeY(AvaQQMessage message, out double relativeY)
    {
        return TryGetMessageRelativeBounds(message, out relativeY, out _);
    }

    private bool TryGetMessageRelativeBounds(AvaQQMessage message, out double relativeY, out double height)
    {
        relativeY = 0;
        height = 0;

        if (_messageScrollViewer is null || MessageItemsControl.ContainerFromItem(message) is not { } container)
            return false;

        var point = container.TranslatePoint(new Point(0, 0), _messageScrollViewer);
        if (point is null)
            return false;

        relativeY = point.Value.Y;
        height = container.Bounds.Height;
        return true;
    }

    private void RestoreFallbackOffset(Vector fallbackOffset)
    {
        SetVerticalOffset(fallbackOffset.Y);
    }

    private void RestoreFallbackOffset(Vector fallbackOffset, double fallbackExtentHeight)
    {
        if (_messageScrollViewer is null)
            return;

        var extentDelta = _messageScrollViewer.Extent.Height - fallbackExtentHeight;
        if (!double.IsFinite(extentDelta))
        {
            RestoreFallbackOffset(fallbackOffset);
            return;
        }

        SetVerticalOffset(fallbackOffset.Y + Math.Max(0, extentDelta));
    }

    private async Task WaitForMessageLayoutAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
    }

    private void ExecuteMessageLayoutPass()
    {
        if (!CheckAccess())
            return;

        this.GetLayoutManager()?.ExecuteLayoutPass();
    }

    private double GetMaxVerticalOffset()
    {
        if (_messageScrollViewer is null)
            return 0;

        var maxOffset = _messageScrollViewer.Extent.Height - _messageScrollViewer.Viewport.Height;
        return double.IsFinite(maxOffset) ? Math.Max(0, maxOffset) : 0;
    }

    private double ClampVerticalOffset(double offsetY)
    {
        return double.IsFinite(offsetY)
            ? Math.Clamp(offsetY, 0, GetMaxVerticalOffset())
            : 0;
    }

    private async Task SmoothScrollToVerticalOffsetAsync(double offsetY)
    {
        if (_messageScrollViewer is null)
            return;

        _scrollOffsetSuppressCount++;
        try
        {
            SmoothScrollViewer.ScrollTo(
                _messageScrollViewer,
                _messageScrollViewer.Offset.WithY(ClampVerticalOffset(offsetY)));
            await Task.Delay(TimeSpan.FromMilliseconds(240));
        }
        finally
        {
            _scrollOffsetSuppressCount--;
        }
    }

    private void SetVerticalOffset(double offsetY)
    {
        if (_messageScrollViewer is null || !double.IsFinite(offsetY))
            return;

        _scrollOffsetSuppressCount++;
        try
        {
            SmoothScrollViewer.CancelAnimation(_messageScrollViewer);
            var offset = _messageScrollViewer.Offset;
            _messageScrollViewer.Offset = offset.WithY(Math.Clamp(offsetY, 0, GetMaxVerticalOffset()));
        }
        finally
        {
            _scrollOffsetSuppressCount--;
            UpdateReturnToLatestButtonVisibility();
        }
    }

    private void UpdateReturnToLatestButtonVisibility()
    {
        UpdateReturnToLatestButtonVisibility(_messageScrollViewer?.Offset ?? default);
    }

    private void UpdateReturnToLatestButtonVisibility(Vector offset)
    {
        if (_messageScrollViewer is null)
        {
            ReturnToLatestButton.AnimatedVisible = false;
            JumpToEarliestButton.AnimatedVisible = false;
            return;
        }

        var hasMessages = MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>().Any();
        if (!hasMessages || MessageItemsControl.Opacity <= 0)
        {
            ReturnToLatestButton.AnimatedVisible = false;
            JumpToEarliestButton.AnimatedVisible = false;
            return;
        }

        var distanceToBottom = GetMaxVerticalOffset() - offset.Y;
        ReturnToLatestButton.AnimatedVisible =
            _viewModel.HasNewerMessages ||
            distanceToBottom > ReturnToLatestVisibleDistance;
        JumpToEarliestButton.AnimatedVisible = _isCtrlPressed;
    }

    private void AttachShortcutHost()
    {
        var host = TopLevel.GetTopLevel(this);
        if (host is null || ReferenceEquals(host, _shortcutHost))
            return;

        DetachShortcutHost();
        _shortcutHost = host;
        host.AddHandler(KeyDownEvent, ShortcutHost_KeyChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        host.AddHandler(KeyUpEvent, ShortcutHost_KeyChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void DetachShortcutHost()
    {
        if (_shortcutHost is not null)
        {
            _shortcutHost.RemoveHandler(KeyDownEvent, ShortcutHost_KeyChanged);
            _shortcutHost.RemoveHandler(KeyUpEvent, ShortcutHost_KeyChanged);
            _shortcutHost = null;
        }

        _isCtrlPressed = false;
        if (JumpToEarliestButton is not null)
        {
            JumpToEarliestButton.AnimatedVisible = false;
        }
    }

    private void ShortcutHost_KeyChanged(object? sender, KeyEventArgs e)
    {
        var isCtrlPressed = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (_isCtrlPressed == isCtrlPressed)
            return;

        _isCtrlPressed = isCtrlPressed;
        UpdateReturnToLatestButtonVisibility();
    }

    private void MessageSelectionHost_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsMessageSelectionIgnoredSource(e.Source))
        {
            e.Pointer.Capture(null);
            return;
        }

        var point = e.GetCurrentPoint(MessageSelectionHost);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        ClearMessageTextSelections();

        _messageSelectionStartPoint = e.GetPosition(MessageSelectionHost);
        _isMessageSelectionDragging = false;
        e.Pointer.Capture(MessageSelectionHost);
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    private void MessageSelectionHost_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (IsMessageSelectionIgnoredSource(e.Source))
        {
            FinishMessageSelectionDrag();
            return;
        }

        if (_messageSelectionStartPoint is not { } startPoint)
            return;

        var pointerPoint = e.GetCurrentPoint(MessageSelectionHost);
        if (!pointerPoint.Properties.IsLeftButtonPressed)
        {
            FinishMessageSelectionDrag();
            return;
        }

        var currentPoint = e.GetPosition(MessageSelectionHost);
        var dragDistance = currentPoint - startPoint;
        if (!_isMessageSelectionDragging &&
            Math.Max(Math.Abs(dragDistance.X), Math.Abs(dragDistance.Y)) < MessageSelectionDragThreshold)
        {
            return;
        }

        if (!_isMessageSelectionDragging)
        {
            _isMessageSelectionDragging = true;
        }

        var selectionRect = CreateNormalizedRect(startPoint, currentPoint);
        ShowMessageSelectionRectangle(selectionRect);
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    private void MessageSelectionHost_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (IsMessageSelectionIgnoredSource(e.Source))
        {
            e.Pointer.Capture(null);
            FinishMessageSelectionDrag();
            return;
        }

        if (_messageSelectionStartPoint is null)
            return;

        var releasePoint = e.GetPosition(MessageSelectionHost);
        if (_isMessageSelectionDragging)
        {
            var selectionRect = CreateNormalizedRect(_messageSelectionStartPoint.Value, releasePoint);
            if (IsValidMessageSelectionRect(selectionRect))
            {
                SelectMessagesIntersecting(selectionRect);
            }
        }
        else if (_viewModel.IsMessageMultiSelectMode)
        {
            if (TryGetMessageAtPoint(releasePoint) is { } message)
            {
                _viewModel.ToggleMessageSelection(message);
            }
            else
            {
                _viewModel.ClearMessageSelection();
            }
        }

        e.Pointer.Capture(null);
        FinishMessageSelectionDrag();
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    private void MessageSelectionHost_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        FinishMessageSelectionDrag();
    }

    private void FinishMessageSelectionDrag()
    {
        _messageSelectionStartPoint = null;
        _isMessageSelectionDragging = false;
        HideMessageSelectionRectangle();
    }

    private void ClearMessageTextSelections()
    {
        foreach (var textBlock in MessageItemsControl.GetVisualDescendants().OfType<MessageSelectableTextBlock>())
        {
            if (textBlock.SelectionStart != textBlock.SelectionEnd)
            {
                textBlock.ClearSelection();
            }
        }
    }

    private void ShowMessageSelectionRectangle(Rect rect)
    {
        Canvas.SetLeft(MessageSelectionRectangle, rect.X);
        Canvas.SetTop(MessageSelectionRectangle, rect.Y);
        MessageSelectionRectangle.Width = rect.Width;
        MessageSelectionRectangle.Height = rect.Height;
        MessageSelectionRectangle.IsVisible = true;
    }

    private void HideMessageSelectionRectangle()
    {
        MessageSelectionRectangle.IsVisible = false;
        MessageSelectionRectangle.Width = 0;
        MessageSelectionRectangle.Height = 0;
    }

    private void SelectMessagesIntersecting(Rect selectionRect)
    {
        if (_messageScrollViewer is null ||
            !IsValidMessageSelectionRect(selectionRect) ||
            TryGetMessageViewportRect() is not { } viewportRect)
        {
            return;
        }

        var effectiveSelectionRect = selectionRect.Intersect(viewportRect);
        if (effectiveSelectionRect.Width <= 0 || effectiveSelectionRect.Height <= 0)
            return;

        var selectedMessages = new List<AvaQQMessage>();
        foreach (var message in MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>())
        {
            if (!message.CanSelect)
                continue;

            var container = MessageItemsControl.ContainerFromItem(message);
            if (container is null || !container.IsVisible)
                continue;

            if (TryGetMessageSelectionRowRect(container) is not { } itemRect ||
                !HasPositiveIntersection(itemRect, viewportRect))
                continue;

            if (GetVerticalIntersection(effectiveSelectionRect, itemRect) >= MessageSelectionCommitMinSize)
            {
                selectedMessages.Add(message);
            }
        }

        _viewModel.AddSelectedMessages(selectedMessages);
    }

    private Rect? TryGetMessageSelectionRowRect(Control container)
    {
        var topLeft = container.TranslatePoint(new Point(0, 0), MessageSelectionHost);
        if (topLeft is null)
            return null;

        var rowRect = new Rect(
            new Point(0, topLeft.Value.Y),
            new Size(MessageSelectionHost.Bounds.Width, container.Bounds.Height));
        return IsFinitePositiveRect(rowRect) ? rowRect : null;
    }

    private AvaQQMessage? TryGetMessageAtPoint(Point point)
    {
        if (TryGetMessageViewportRect() is not { } viewportRect ||
            !IsPointInside(point, viewportRect))
        {
            return null;
        }

        foreach (var message in MessageItemsControl.Items.Cast<object>().OfType<AvaQQMessage>())
        {
            if (!message.CanSelect)
                continue;

            var container = MessageItemsControl.ContainerFromItem(message);
            if (container is null || !container.IsVisible)
                continue;

            if (TryGetMessageSelectionRowRect(container) is not { } rowRect ||
                !HasPositiveIntersection(rowRect, viewportRect))
            {
                continue;
            }

            if (point.Y >= rowRect.Top && point.Y <= rowRect.Bottom)
                return message;
        }

        return null;
    }

    private Rect? TryGetMessageViewportRect()
    {
        if (_messageScrollViewer is null)
            return null;

        var topLeft = _messageScrollViewer.TranslatePoint(new Point(0, 0), MessageSelectionHost);
        if (topLeft is null)
            return null;

        var rect = new Rect(topLeft.Value, _messageScrollViewer.Bounds.Size);
        return IsFinitePositiveRect(rect) ? rect : null;
    }

    private static bool IsValidMessageSelectionRect(Rect rect)
    {
        return rect.Width >= MessageSelectionCommitMinSize &&
               rect.Height >= MessageSelectionCommitMinSize;
    }

    private static Rect CreateNormalizedRect(Point startPoint, Point endPoint)
    {
        var left = Math.Min(startPoint.X, endPoint.X);
        var top = Math.Min(startPoint.Y, endPoint.Y);
        var right = Math.Max(startPoint.X, endPoint.X);
        var bottom = Math.Max(startPoint.Y, endPoint.Y);
        return new Rect(left, top, right - left, bottom - top);
    }

    private static bool HasPositiveIntersection(Rect first, Rect second)
    {
        return first.Left < second.Right &&
               first.Right > second.Left &&
               first.Top < second.Bottom &&
               first.Bottom > second.Top;
    }

    private static bool IsPointInside(Point point, Rect rect)
    {
        return point.X >= rect.Left &&
               point.X <= rect.Right &&
               point.Y >= rect.Top &&
               point.Y <= rect.Bottom;
    }

    private static double GetVerticalIntersection(Rect first, Rect second)
    {
        var top = Math.Max(first.Top, second.Top);
        var bottom = Math.Min(first.Bottom, second.Bottom);
        var height = bottom - top;
        return height > 0 ? height : 0;
    }

    private static bool IsFinitePositiveRect(Rect rect)
    {
        return double.IsFinite(rect.X) &&
               double.IsFinite(rect.Y) &&
               double.IsFinite(rect.Width) &&
               double.IsFinite(rect.Height) &&
               rect.Width > 0 &&
               rect.Height > 0;
    }

    private static bool IsMessageSelectionIgnoredSource(object? source)
    {
        if (source is not Visual visual)
            return false;

        return visual.FindAncestorOfType<MessageSelectableTextBlock>(includeSelf: true) is not null ||
               visual.FindAncestorOfType<Button>(includeSelf: true) is not null ||
               visual.GetSelfAndVisualAncestors()
                   .OfType<Control>()
                   .Any(control => string.Equals(control.Name, "ReplyPreviewBorder", StringComparison.Ordinal)) ||
               visual.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null;
    }

    private async void MessageItem_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        if (_viewModel.AlwaysShowMessageTime)
        {
            message.IsHoverTimeVisible = true;
            return;
        }

        CancelHoverTimeDelay(control);
        var cancellationTokenSource = new CancellationTokenSource();
        _hoverTimeDelays[control] = cancellationTokenSource;

        try
        {
            await Task.Delay(HoverTimeDelay, cancellationTokenSource.Token);
            if (!cancellationTokenSource.IsCancellationRequested)
            {
                message.IsHoverTimeVisible = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>最近一次在会话列表里按下时的修饰键. ListItem 的 Click 不带修饰键, 在按下时记下来</summary>
    private KeyModifiers _groupPressModifiers;

    private void GroupItemsControl_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _groupPressModifiers = e.KeyModifiers;
    }

    private void GroupItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQGroup group } || !ReferenceEquals(e.Source, sender))
            return;

        var modifiers = _groupPressModifiers;
        _groupPressModifiers = KeyModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift))
            _viewModel.SelectGroupRange(group, modifiers.HasFlag(KeyModifiers.Control));
        else if (modifiers.HasFlag(KeyModifiers.Control))
            _viewModel.ToggleGroupSelection(group);
        else
            _viewModel.SelectSingleGroup(group);
    }

    private void GroupItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQGroup group } control)
            return;

        e.Handled = true;

        var exportConversations = GetContextExportConversations(group);
        var copyId = GetConversationCopyId(group);
        var copyIdMenuItem = new MenuItem
        {
            Header = ConversationTypeClassifier.IsWeCom(group) ? "复制会话 ID" : IsPrivateConversation(group.ConversationType) ? "复制 QQ号" : "复制群号",
            IsEnabled = !string.IsNullOrWhiteSpace(copyId),
        };
        copyIdMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(copyId))
                await CopyTextToClipboard(copyId);
        };

        var copyNameMenuItem = new MenuItem
        {
            Header = IsPrivateConversation(group.ConversationType) ? "复制昵称" : "复制群名",
            IsEnabled = !string.IsNullOrWhiteSpace(group.GroupName),
        };
        copyNameMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(group.GroupName))
            {
                await CopyTextToClipboard(group.GroupName);
            }
        };

        var exportMenuItem = new MenuItem
        {
            Header = exportConversations.Count > 1 ? $"导出 {exportConversations.Count} 个聊天记录" : "导出聊天记录",
            IsEnabled = exportConversations.Count > 0,
        };
        exportMenuItem.Click += async (_, _) => await App.Host.Services.GetRequiredService<IDialogService>()
            .ShowChatExportDialog(exportConversations, _viewModel.ViewModelToken);

        var contextMenu = new ContextMenu
        {
            ItemsSource = new Control[] { copyIdMenuItem, copyNameMenuItem, new Separator(), exportMenuItem },
        };
        ContextMenuHelper.Open(control, contextMenu);
    }

    private IReadOnlyList<AvaQQGroup> GetContextExportConversations(AvaQQGroup group)
    {
        var selectedGroups = _viewModel.SelectedGroups
            .Where(_viewModel.CanExportConversation)
            .ToArray();

        return group.IsSelected && selectedGroups.Length > 0
            ? selectedGroups
            : _viewModel.CanExportConversation(group) ? [group] : [];
    }

    private static bool IsPrivateConversation(AvaConversationType conversationType)
    {
        return conversationType is AvaConversationType.Private or AvaConversationType.PCQQPrivate;
    }

    private static string GetConversationCopyId(AvaQQGroup group)
    {
        return group.ConversationType switch
        {
            AvaConversationType.Private or AvaConversationType.PCQQPrivate =>
                group.PrivateUin == 0 ? string.Empty : group.PrivateUin.ToString(),
            AvaConversationType.Icalingua when group.IcalinguaRoomId < 0 =>
                (-group.IcalinguaRoomId).ToString(),
            AvaConversationType.Icalingua when group.IcalinguaRoomId > 0 =>
                group.IcalinguaRoomId.ToString(),
            AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate => group.WeComConversationId ?? string.Empty,
            _ => group.GroupId == 0 ? string.Empty : group.GroupId.ToString(),
        };
    }

    private void MessageAvatar_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        e.Handled = true;

        // 企业微信的 SenderId 只是显示用的映射值，复制原始用户编号。
        var isWeCom = ConversationTypeClassifier.IsWeCom(message.ConversationType);
        var senderCopyId = isWeCom ? message.RawData?.SenderUid : message.SenderId.ToString();
        var copyQqIdMenuItem = new MenuItem
        {
            Header = isWeCom ? "复制用户 ID" : "复制 QQ号",
            IsEnabled = message.SenderId != 0 && !string.IsNullOrWhiteSpace(senderCopyId),
        };
        copyQqIdMenuItem.Click += async (_, _) => await CopyTextToClipboard(senderCopyId ?? string.Empty);

        var copyGroupNickNameMenuItem = new MenuItem
        {
            Header = "复制群昵称",
            IsEnabled = !string.IsNullOrWhiteSpace(message.Name),
        };
        copyGroupNickNameMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(message.Name))
            {
                await CopyTextToClipboard(message.Name);
            }
        };

        var menuItems = new List<Control> { copyQqIdMenuItem, copyGroupNickNameMenuItem };
        AddClearFilterAndJumpMenuItem(menuItems, message);

        var contextMenu = new ContextMenu
        {
            ItemsSource = menuItems,
        };
        ContextMenuHelper.Open(control, contextMenu);
    }

    private void MessageBubble_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        if (FindSourceSelectableTextBlock(e) is { } textBlock)
        {
            OpenMessageTextContextMenu(textBlock, message, e, textBlock);
            return;
        }

        if (TryGetMiniAppSegmentFromContextRequest(control, e) is { } sourceMiniAppSegment)
        {
            e.Handled = true;
            OpenMiniAppContextMenu(control, sourceMiniAppSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetImageSegmentFromContextRequest(control, e) is { } sourceImageSegment)
        {
            e.Handled = true;
            OpenImageContextMenu(control, sourceImageSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetVoiceSegmentFromContextRequest(control, e) is { } sourceVoiceSegment)
        {
            e.Handled = true;
            OpenVoiceContextMenu(control, sourceVoiceSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetVideoSegmentFromContextRequest(control, e) is { } sourceVideoSegment)
        {
            e.Handled = true;
            OpenVideoContextMenu(control, sourceVideoSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetFileSegmentFromContextRequest(control, e) is { } sourceFileSegment)
        {
            e.Handled = true;
            OpenFileContextMenu(control, sourceFileSegment, message.ProtobufBase64, message);
            return;
        }

        e.Handled = true;
        OpenCopyContextMenu(control, MessageCopyPayload.FromMessage(message), message.ProtobufBase64, message: message);
    }

    private void SystemHintSourceName_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        if (!message.SystemHintSourceIsUser &&
            !message.HasSystemHintSourceQqId)
        {
            return;
        }

        OpenSystemHintNameContextMenu(
            control,
            message,
            message.SystemHintSourceUin);
        e.Handled = true;
    }

    private void SystemHintTargetName_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        if (!message.SystemHintTargetIsUser)
            return;

        OpenSystemHintNameContextMenu(
            control,
            message,
            message.SystemHintTargetUin);
        e.Handled = true;
    }

    private async void SystemHint_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } ||
            !message.CanJumpToSystemHintTarget)
        {
            return;
        }

        e.Handled = true;
        await _viewModel.JumpToSystemHintTargetMessageAsync(message);
    }

    private async void MessageBubble_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control control ||
            TryGetImageSegmentFromTappedEvent(control, e) is not { } imageSegment ||
            imageSegment.ImageLocalPath is not { } imagePath ||
            !ArchiveFile.Exists(imagePath))
        {
            return;
        }

        if (!imageSegment.IsImageAvailable)
            return;

        e.Handled = true;
        await ShowImagePreviewDialog(imagePath);
    }

    private async void MessageBubble_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
        {
            return;
        }

        if (TryGetSharedContactSegmentFromTappedEvent(control, e)?.SharedContact?.JumpUrl is { Length: > 0 } jumpUrl)
        {
            e.Handled = true;
            await OpenUriAsync(jumpUrl);
            return;
        }

        if (TryGetMiniAppSegmentFromTappedEvent(control, e)?.MiniApp?.JumpUrl is { Length: > 0 } miniAppUrl)
        {
            e.Handled = true;
            await OpenUriAsync(miniAppUrl);
            return;
        }

        if (TryGetForwardedMessageSegmentFromTappedEvent(control, e) is { ForwardedMessage: { } card })
        {
            e.Handled = true;
            await ShowForwardedMessageDialog(card, message.ForwardedMessages);
            return;
        }

        if (TryGetVideoSegmentFromTappedEvent(control, e) is { } videoSegment)
        {
            e.Handled = true;
            await OpenVideoFileAsync(videoSegment);
            return;
        }

        if (TryGetFileSegmentFromTappedEvent(control, e) is { } fileSegment &&
            fileSegment.IsFileAvailable &&
            !string.IsNullOrWhiteSpace(fileSegment.FileLocalPath) &&
            ArchiveFile.Exists(fileSegment.FileLocalPath))
        {
            e.Handled = true;
            ShellFileLocator.ShowFileInFolder(fileSegment.FileLocalPath);
            return;
        }

        return;
    }

    private void MessageItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (!_viewModel.IsMessageMultiSelectMode ||
            _isMessageSelectionDragging ||
            sender is not Control { DataContext: AvaQQMessage message })
        {
            return;
        }

        if (e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        _viewModel.ToggleMessageSelection(message);
        e.Handled = true;
    }

    private void MessageText_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock { DataContext: AvaQQMessage message } textBlock)
            return;

        OpenMessageTextContextMenu(textBlock, message, e, textBlock);
    }

    private async void MessageText_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock textBlock)
            return;

        var imageSegment = TryGetImageSegmentFromTappedEvent(textBlock, e) ??
                           MessageInlineRenderer.GetImageSegmentAt(textBlock, e.GetPosition(textBlock));
        if (imageSegment?.ImageLocalPath is not { } imagePath || !ArchiveFile.Exists(imagePath))
            return;

        if (!imageSegment.IsImageAvailable)
            return;

        e.Handled = true;
        await ShowImagePreviewDialog(imagePath);
    }

    private async void MessageText_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock { DataContext: AvaQQMessage message } textBlock)
            return;

        var forwardedSegment = TryGetForwardedMessageSegmentFromTappedEvent(textBlock, e) ??
                               MessageInlineRenderer.GetForwardedMessageSegmentAt(textBlock, e.GetPosition(textBlock));
        if (forwardedSegment?.ForwardedMessage is { } card)
        {
            e.Handled = true;
            await ShowForwardedMessageDialog(card, message.ForwardedMessages);
            return;
        }

        var miniAppSegment = TryGetMiniAppSegmentFromTappedEvent(textBlock, e) ??
                             MessageInlineRenderer.GetMiniAppSegmentAt(textBlock, e.GetPosition(textBlock));
        if (miniAppSegment?.MiniApp?.JumpUrl is { Length: > 0 } miniAppUrl)
        {
            e.Handled = true;
            await OpenUriAsync(miniAppUrl);
            return;
        }

        var videoSegment = TryGetVideoSegmentFromTappedEvent(textBlock, e) ??
                           MessageInlineRenderer.GetVideoSegmentAt(textBlock, e.GetPosition(textBlock));
        if (videoSegment is not null)
        {
            e.Handled = true;
            await OpenVideoFileAsync(videoSegment);
            return;
        }

        var fileSegment = TryGetFileSegmentFromTappedEvent(textBlock, e) ??
                          MessageInlineRenderer.GetFileSegmentAt(textBlock, e.GetPosition(textBlock));
        if (fileSegment?.IsFileAvailable == true &&
            !string.IsNullOrWhiteSpace(fileSegment.FileLocalPath) &&
            ArchiveFile.Exists(fileSegment.FileLocalPath))
        {
            e.Handled = true;
            ShellFileLocator.ShowFileInFolder(fileSegment.FileLocalPath);
            return;
        }

        var sharedContactSegment = TryGetSharedContactSegmentFromTappedEvent(textBlock, e) ??
                                   MessageInlineRenderer.GetSharedContactSegmentAt(textBlock, e.GetPosition(textBlock));
        if (sharedContactSegment?.SharedContact?.JumpUrl is not { Length: > 0 } jumpUrl)
        {
            return;
        }

        e.Handled = true;
        await OpenUriAsync(jumpUrl);
    }

    private async void MessageText_VoiceSegmentPressed(object? sender, VoiceSegmentPressedEventArgs e)
    {
        await PlayOrStopVoiceSegmentAsync(e.Segment);
    }

    private async void ReplyPreview_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } ||
            message.Reply is null)
        {
            return;
        }

        e.Handled = true;
        await _viewModel.JumpToReplyMessageAsync(message);
    }

    private async void MessageText_CopyingToClipboard(object? sender, RoutedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock textBlock)
            return;

        var selectedPayload = MessageInlineRenderer.GetSelectedPayload(textBlock);
        if (!selectedPayload.HasContent)
            return;

        e.Handled = true;
        await CopyPayloadToClipboard(selectedPayload);
    }

    private void OpenMessageTextContextMenu(
        MessageSelectableTextBlock textBlock,
        AvaQQMessage message,
        ContextRequestedEventArgs e,
        Control menuOwner)
    {
        e.Handled = true;

        var selectedPayload = IsContextRequestInsideSelection(textBlock, e)
            ? MessageInlineRenderer.GetSelectedPayload(textBlock)
            : MessageCopyPayload.Empty;
        var mentionUin = TryGetMentionUinFromContextRequest(textBlock, message, e);
        if (selectedPayload.HasContent)
        {
            OpenCopyContextMenu(menuOwner, selectedPayload, message.ProtobufBase64, mentionUin, message);
            return;
        }

        if (TryGetImageSegmentFromContextRequest(textBlock, e) is { } imageSegment)
        {
            OpenImageContextMenu(menuOwner, imageSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetVoiceSegmentFromContextRequest(textBlock, e) is { } voiceSegment)
        {
            OpenVoiceContextMenu(menuOwner, voiceSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetVideoSegmentFromContextRequest(textBlock, e) is { } videoSegment)
        {
            OpenVideoContextMenu(menuOwner, videoSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetFileSegmentFromContextRequest(textBlock, e) is { } fileSegment)
        {
            OpenFileContextMenu(menuOwner, fileSegment, message.ProtobufBase64, message);
            return;
        }

        if (TryGetMiniAppSegmentFromContextRequest(textBlock, e) is { } miniAppSegment)
        {
            OpenMiniAppContextMenu(menuOwner, miniAppSegment, message.ProtobufBase64, message);
            return;
        }

        OpenCopyContextMenu(menuOwner, MessageCopyPayload.FromMessage(message), message.ProtobufBase64, mentionUin, message);
    }

    private void OpenMiniAppContextMenu(
        Control owner,
        AvaQQMessageSegment miniAppSegment,
        string? protobufBase64,
        AvaQQMessage message)
    {
        var contextMenu = new ContextMenu();
        var messagePayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = messagePayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(messagePayload);

        var copyLinkMenuItem = new MenuItem
        {
            Header = "复制链接",
            IsEnabled = !string.IsNullOrWhiteSpace(miniAppSegment.MiniApp?.JumpUrl),
        };
        copyLinkMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(miniAppSegment.MiniApp?.JumpUrl))
            {
                await CopyTextToClipboard(miniAppSegment.MiniApp.JumpUrl);
            }
        };

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            copyLinkMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void OpenImageContextMenu(
        Control owner,
        AvaQQMessageSegment imageSegment,
        string? protobufBase64,
        AvaQQMessage message)
    {
        if (!imageSegment.IsImageAvailable)
        {
            OpenCopyContextMenu(owner, MessageCopyPayload.FromMessage(message), protobufBase64, message: message);
            return;
        }

        var contextMenu = new ContextMenu();
        var messagePayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = messagePayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(messagePayload);

        var copyImageMenuItem = new MenuItem
        {
            Header = "复制图片",
            IsEnabled = !string.IsNullOrWhiteSpace(imageSegment.ImageLocalPath) &&
                        ArchiveFile.Exists(imageSegment.ImageLocalPath),
        };
        copyImageMenuItem.Click += async (_, _) => await CopyImageToClipboard(imageSegment.ImageLocalPath);

        var locateFileMenuItem = CreateLocateFileMenuItem(imageSegment.ImageLocalPath);

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            copyImageMenuItem,
            locateFileMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void OpenVoiceContextMenu(
        Control owner,
        AvaQQMessageSegment voiceSegment,
        string? protobufBase64,
        AvaQQMessage message)
    {
        var contextMenu = new ContextMenu();
        var messagePayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = messagePayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(messagePayload);

        var locateFileMenuItem = CreateLocateFileMenuItem(voiceSegment.VoiceLocalPath);

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            locateFileMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void OpenVideoContextMenu(
        Control owner,
        AvaQQMessageSegment videoSegment,
        string? protobufBase64,
        AvaQQMessage message)
    {
        var contextMenu = new ContextMenu();
        var messagePayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = messagePayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(messagePayload);

        var copyVideoMenuItem = new MenuItem
        {
            Header = "复制视频",
            IsEnabled = videoSegment.IsVideoAvailable &&
                        !string.IsNullOrWhiteSpace(videoSegment.VideoLocalPath) &&
                        ArchiveFile.Exists(videoSegment.VideoLocalPath),
        };
        copyVideoMenuItem.Click += async (_, _) => await CopyFileToClipboard(videoSegment.VideoLocalPath);

        var openVideoMenuItem = new MenuItem
        {
            Header = "打开视频",
            IsEnabled = videoSegment.IsVideoAvailable &&
                        !string.IsNullOrWhiteSpace(videoSegment.VideoLocalPath) &&
                        ArchiveFile.Exists(videoSegment.VideoLocalPath),
        };
        openVideoMenuItem.Click += async (_, _) => await OpenVideoFileAsync(videoSegment);

        var locateFileMenuItem = CreateLocateFileMenuItem(videoSegment.VideoLocalPath);

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            copyVideoMenuItem,
            openVideoMenuItem,
            locateFileMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void OpenFileContextMenu(
        Control owner,
        AvaQQMessageSegment fileSegment,
        string? protobufBase64,
        AvaQQMessage message)
    {
        var contextMenu = new ContextMenu();
        var messagePayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = messagePayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(messagePayload);

        var copyFileMenuItem = new MenuItem
        {
            Header = "复制文件",
            IsEnabled = fileSegment.IsFileAvailable &&
                        !string.IsNullOrWhiteSpace(fileSegment.FileLocalPath) &&
                        ArchiveFile.Exists(fileSegment.FileLocalPath),
        };
        copyFileMenuItem.Click += async (_, _) => await CopyFileToClipboard(fileSegment.FileLocalPath);

        var locateFileMenuItem = CreateLocateFileMenuItem(fileSegment.FileLocalPath);

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            copyFileMenuItem,
            locateFileMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private static MenuItem CreateLocateFileMenuItem(string? localPath)
    {
        var menuItem = new MenuItem
        {
            Header = "定位文件",
            IsEnabled = !string.IsNullOrWhiteSpace(localPath) && ArchiveFile.Exists(localPath),
        };
        menuItem.Click += (_, _) => ShellFileLocator.ShowFileInFolder(localPath);
        return menuItem;
    }

    private void OpenCopyContextMenu(
        Control owner,
        MessageCopyPayload copyPayload,
        string? protobufBase64,
        string? mentionUin = null,
        AvaQQMessage? message = null)
    {
        var contextMenu = new ContextMenu();
        var copyMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = copyPayload.HasContent,
        };
        copyMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(copyPayload);

        var copyMentionUinMenuItem = new MenuItem
        {
            Header = "复制被艾特QQ号",
            IsEnabled = IsNumericId(mentionUin),
        };
        copyMentionUinMenuItem.Click += async (_, _) =>
        {
            if (IsNumericId(mentionUin))
            {
                await CopyTextToClipboard(mentionUin!);
            }
        };

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                await CopyTextToClipboard(protobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(protobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(protobufBase64))
            {
                ShowProtobufAnalyzer(protobufBase64);
            }
        };

        var menuItems = new List<Control> { copyMenuItem };
        if (IsNumericId(mentionUin))
            menuItems.Add(copyMentionUinMenuItem);

        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        contextMenu.ItemsSource = menuItems;

        ContextMenuHelper.Open(owner, contextMenu);
    }

    private void AddClearFilterAndJumpMenuItem(List<Control> menuItems, AvaQQMessage? message)
    {
        if (!_viewModel.CanClearMessageFilterAndJumpToMessage(message))
            return;

        var menuItem = new MenuItem
        {
            Header = "清除筛选并跳转",
        };
        menuItem.Click += async (_, _) =>
        {
            if (message is not null)
                await _viewModel.ClearMessageFilterAndJumpToMessageAsync(message);
        };

        menuItems.Add(new Separator());
        menuItems.Add(menuItem);
    }

    private void OpenSystemHintNameContextMenu(
        Control owner,
        AvaQQMessage message,
        string uin)
    {
        var copyPayload = MessageCopyPayload.FromMessage(message);
        var copyMessageMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = copyPayload.HasContent,
        };
        copyMessageMenuItem.Click += async (_, _) => await CopyPayloadToClipboard(copyPayload);

        var copyQqIdMenuItem = new MenuItem
        {
            Header = "复制 QQ号",
            IsEnabled = IsNumericId(uin),
        };
        copyQqIdMenuItem.Click += async (_, _) =>
        {
            if (IsNumericId(uin))
            {
                await CopyTextToClipboard(uin);
            }
        };

        var copyProtobufMenuItem = new MenuItem
        {
            Header = "复制 Protobuf Base64",
            IsEnabled = !string.IsNullOrEmpty(message.ProtobufBase64),
        };
        copyProtobufMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(message.ProtobufBase64))
            {
                await CopyTextToClipboard(message.ProtobufBase64);
            }
        };

        var analyzeProtobufMenuItem = new MenuItem
        {
            Header = "分析 Protobuf",
            IsEnabled = !string.IsNullOrEmpty(message.ProtobufBase64),
        };
        analyzeProtobufMenuItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(message.ProtobufBase64))
            {
                ShowProtobufAnalyzer(message.ProtobufBase64);
            }
        };

        var menuItems = new List<Control>
        {
            copyMessageMenuItem,
            copyQqIdMenuItem,
        };
        AddClearFilterAndJumpMenuItem(menuItems, message);
        menuItems.AddRange(
        [
            new Separator(),
            copyProtobufMenuItem,
            analyzeProtobufMenuItem,
        ]);

        var contextMenu = new ContextMenu
        {
            ItemsSource = menuItems,
        };
        ContextMenuHelper.Open(owner, contextMenu);
    }

    private static bool IsNumericId(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && value.All(char.IsAsciiDigit);
    }

    private async void CopySelectedMessages_Click(object? sender, RoutedEventArgs e)
    {
        await CopySelectedMessagesToClipboard();
    }

    private void CancelMessageSelection_Click(object? sender, RoutedEventArgs e)
    {
        _viewModel.ClearMessageSelection();
    }

    private async void ReturnToLatestButton_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.ReturnToLatestMessagesAsync();
    }

    private async void JumpToEarliestButton_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.ReturnToEarliestMessagesAsync();
    }

    private async void ClearMessageFilterButton_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.ClearMessageFilterAsync();
    }

    private static MessageSelectableTextBlock? FindSourceSelectableTextBlock(ContextRequestedEventArgs e)
    {
        return e.Source switch
        {
            MessageSelectableTextBlock textBlock => textBlock,
            Visual visual => visual.FindAncestorOfType<MessageSelectableTextBlock>(includeSelf: true),
            _ => null,
        };
    }

    private static bool IsContextRequestInsideSelection(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (textBlock.SelectionStart == textBlock.SelectionEnd)
            return false;

        if (!e.TryGetPosition(textBlock, out var position))
            return true;

        var hit = textBlock.HitTestText(position);
        var firstSelection = Math.Min(textBlock.SelectionStart, textBlock.SelectionEnd);
        var lastSelection = Math.Max(textBlock.SelectionStart, textBlock.SelectionEnd);

        return hit.TextPosition >= firstSelection && hit.TextPosition <= lastSelection;
    }

    private string? TryGetMentionUinFromContextRequest(
        MessageSelectableTextBlock textBlock,
        AvaQQMessage message,
        ContextRequestedEventArgs e)
    {
        if (!e.TryGetPosition(textBlock, out var position))
            return null;

        var segment = MessageInlineRenderer.GetTextSegmentAt(textBlock, position);
        if (segment is not { IsMention: true })
            return null;

        var uin = _viewModel.ResolveMentionUin(message.GroupId, segment.MentionUid);
        return IsNumericId(uin) ? uin : null;
    }

    private static AvaQQMessageSegment? TryGetImageSegmentFromContextRequest(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (TryGetImageSegmentFromEventSource(e.Source) is { } imageSegment)
            return imageSegment;

        return e.TryGetPosition(textBlock, out var position)
            ? MessageInlineRenderer.GetImageSegmentAt(textBlock, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVoiceSegmentFromContextRequest(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (TryGetVoiceSegmentFromEventSource(e.Source) is { } voiceSegment)
            return voiceSegment;

        return e.TryGetPosition(textBlock, out var position)
            ? MessageInlineRenderer.GetVoiceSegmentAt(textBlock, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVideoSegmentFromContextRequest(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (TryGetVideoSegmentFromEventSource(e.Source) is { } videoSegment)
            return videoSegment;

        return e.TryGetPosition(textBlock, out var position)
            ? MessageInlineRenderer.GetVideoSegmentAt(textBlock, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetFileSegmentFromContextRequest(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (TryGetFileSegmentFromEventSource(e.Source) is { } fileSegment)
            return fileSegment;

        return e.TryGetPosition(textBlock, out var position)
            ? MessageInlineRenderer.GetFileSegmentAt(textBlock, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetMiniAppSegmentFromContextRequest(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (TryGetMiniAppSegmentFromEventSource(e.Source) is { } miniAppSegment)
            return miniAppSegment;

        return e.TryGetPosition(textBlock, out var position)
            ? MessageInlineRenderer.GetMiniAppSegmentAt(textBlock, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetImageSegmentFromContextRequest(Control root, ContextRequestedEventArgs e)
    {
        if (TryGetImageSegmentFromEventSource(e.Source) is { } imageSegment)
            return imageSegment;

        return e.TryGetPosition(root, out var position)
            ? MessageInlineRenderer.GetImageSegmentByBounds(root, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVoiceSegmentFromContextRequest(Control root, ContextRequestedEventArgs e)
    {
        if (TryGetVoiceSegmentFromEventSource(e.Source) is { } voiceSegment)
            return voiceSegment;

        return e.TryGetPosition(root, out var position)
            ? MessageInlineRenderer.GetVoiceSegmentByBounds(root, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVideoSegmentFromContextRequest(Control root, ContextRequestedEventArgs e)
    {
        if (TryGetVideoSegmentFromEventSource(e.Source) is { } videoSegment)
            return videoSegment;

        return e.TryGetPosition(root, out var position)
            ? MessageInlineRenderer.GetVideoSegmentByBounds(root, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetFileSegmentFromContextRequest(Control root, ContextRequestedEventArgs e)
    {
        if (TryGetFileSegmentFromEventSource(e.Source) is { } fileSegment)
            return fileSegment;

        return e.TryGetPosition(root, out var position)
            ? MessageInlineRenderer.GetFileSegmentByBounds(root, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetMiniAppSegmentFromContextRequest(Control root, ContextRequestedEventArgs e)
    {
        if (TryGetMiniAppSegmentFromEventSource(e.Source) is { } miniAppSegment)
            return miniAppSegment;

        return e.TryGetPosition(root, out var position)
            ? MessageInlineRenderer.GetMiniAppSegmentByBounds(root, position)
            : null;
    }

    private static AvaQQMessageSegment? TryGetImageSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetImageSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetImageSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetForwardedMessageSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetForwardedMessageSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetForwardedMessageSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetSharedContactSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetSharedContactSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetSharedContactSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetMiniAppSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetMiniAppSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetMiniAppSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetVideoSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetVideoSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetVideoSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetFileSegmentFromTappedEvent(Control root, TappedEventArgs e)
    {
        return TryGetFileSegmentFromEventSource(e.Source) ??
               MessageInlineRenderer.GetFileSegmentByBounds(root, e.GetPosition(root));
    }

    private static AvaQQMessageSegment? TryGetImageSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetImageSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVoiceSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetVoiceSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }

    private static AvaQQMessageSegment? TryGetVideoSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetVideoSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }

    private static AvaQQMessageSegment? TryGetFileSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetFileSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }

    private static AvaQQMessageSegment? TryGetForwardedMessageSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetForwardedMessageSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }

    private static AvaQQMessageSegment? TryGetSharedContactSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(control => control.DataContext)
                .OfType<AvaQQMessageSegment>()
                .FirstOrDefault(segment => segment.Type == AvaQQMessageSegmentType.SharedContact)
            : null;
    }

    private static AvaQQMessageSegment? TryGetMiniAppSegmentFromEventSource(object? source)
    {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(MessageInlineRenderer.GetMiniAppSegment)
                .FirstOrDefault(segment => segment is not null)
            : null;
    }


    private async Task CopyTextToClipboard(string text)
    {
        await _clipboard.SetTextAsync(text);
    }

    private async Task CopyPayloadToClipboard(MessageCopyPayload payload)
    {
        await _clipboard.SetMessagePayloadAsync(this, payload);
    }

    private async Task CopySelectedMessagesToClipboard()
    {
        var selectedMessages = _viewModel.SelectedMessages;
        if (selectedMessages.Count == 0)
            return;

        var payload = MessageBatchCopyPayload.FromMessages(selectedMessages);
        await CopyBatchPayloadToClipboard(payload);
        ShowMessageToast($"已复制 {selectedMessages.Count} 条消息");
        _viewModel.ClearMessageSelection();
    }

    private async Task CopyBatchPayloadToClipboard(MessageBatchCopyPayload payload)
    {
        await _clipboard.SetMessageBatchPayloadAsync(this, payload);
    }

    private bool _messageRegroupingPending;

    private void ScheduleMessageRegrouping()
    {
        if (_messageRegroupingPending)
            return;

        _messageRegroupingPending = true;
        Dispatcher.UIThread.Post(FlushMessageRegrouping, DispatcherPriority.Send);
    }

    /// <summary>有排队的分组更新就马上做 (加载后对齐滚动位置前要先做完)</summary>
    private void FlushMessageRegrouping()
    {
        if (!_messageRegroupingPending)
            return;

        _messageRegroupingPending = false;
        // 同步视图列表不支持 CopyTo, ToList() 会抛异常; 改为逐项枚举
        var messages = new List<AvaQQMessage>(_viewModel.Messages.Count);
        foreach (var message in _viewModel.Messages)
            messages.Add(message);
        MessageRowGrouping.Apply(messages);
    }

    internal void ShowMessageToast(string message)
    {
        App.Host.Services.GetRequiredService<IDialogService>().ShowSnackbar(message);
    }

    // ---------- 会话列表标题和消息顶栏 ----------

    private void ClearConversationSearch_Click(object? sender, RoutedEventArgs e)
    {
        _viewModel.GroupSearchText = string.Empty;
        ConversationSearchBox.Focus();
    }

    private void FilterToggle_CheckedChangeRequested(object? sender, Material3Expressive.Components.IconCheckedChangeEventArgs e)
    {
        _viewModel.IsFilterPanelOpen = e.Value;
    }

    private async void ChatResources_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.CreateResourceBrowser() is not { } browser)
            return;

        await App.Host.Services.GetRequiredService<IDialogService>().ShowChatResources(browser);
    }

    private async void ExportConversation_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGroup is not { } group)
            return;

        var conversations = GetContextExportConversations(group);
        if (conversations.Count == 0)
            return;

        await App.Host.Services.GetRequiredService<IDialogService>()
            .ShowChatExportDialog(conversations, _viewModel.ViewModelToken);
    }

    private void ConversationMore_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGroup is not { } group)
            return;

        var isPrivate = group.IsPrivateConversation;
        CopyConversationIdMenuItem.Content = ConversationTypeClassifier.IsWeCom(group) ? "复制会话 ID" : isPrivate ? "复制 QQ 号" : "复制群号";
        CopyConversationIdMenuItem.IsEnabled = !string.IsNullOrWhiteSpace(GetConversationCopyId(group));
        CopyConversationNameMenuItem.Content = isPrivate ? "复制昵称" : "复制群名";
        CopyConversationNameMenuItem.IsEnabled = !string.IsNullOrWhiteSpace(group.GroupName);
        ConversationMenu.PlacementTarget = ConversationMoreButton;
        ConversationMenu.IsOpen = true;
    }

    private void ConversationMenu_DismissRequested(object? sender, Material3Expressive.Foundation.Overlays.DismissRequestedEventArgs e)
    {
        ConversationMenu.IsOpen = false;
    }

    private async void CopyConversationId_Click(object? sender, RoutedEventArgs e)
    {
        ConversationMenu.IsOpen = false;
        if (_viewModel.SelectedGroup is { } group && GetConversationCopyId(group) is { Length: > 0 } id)
        {
            await CopyTextToClipboard(id);
            ShowMessageToast("已复制");
        }
    }

    private async void CopyConversationName_Click(object? sender, RoutedEventArgs e)
    {
        ConversationMenu.IsOpen = false;
        if (_viewModel.SelectedGroup?.GroupName is { Length: > 0 } name)
        {
            await CopyTextToClipboard(name);
            ShowMessageToast("已复制");
        }
    }

    private async void JumpToEarliestMenu_Click(object? sender, RoutedEventArgs e)
    {
        ConversationMenu.IsOpen = false;
        await _viewModel.ReturnToEarliestMessagesAsync();
    }

    private async void ReturnToLatestMenu_Click(object? sender, RoutedEventArgs e)
    {
        ConversationMenu.IsOpen = false;
        await _viewModel.ReturnToLatestMessagesAsync();
    }

    private async Task CopyImageToClipboard(string? imagePath)
    {
        await _clipboard.SetImageAsync(this, imagePath);
    }

    private async Task CopyFileToClipboard(string? filePath)
    {
        await _clipboard.SetFileAsync(this, filePath);
    }

    private Task ShowImagePreviewDialog(string imagePath)
    {
        App.Host.Services.GetRequiredService<IDialogService>().ShowImage(imagePath);
        return Task.CompletedTask;
    }

    private async Task OpenUriAsync(string url)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        try
        {
            await launcher.LaunchUriAsync(uri);
        }
        catch
        {
        }
    }

    private static Task OpenVideoFileAsync(AvaQQMessageSegment videoSegment)
    {
        if (!videoSegment.IsVideoAvailable ||
            string.IsNullOrWhiteSpace(videoSegment.VideoLocalPath) ||
            !ArchiveFile.Exists(videoSegment.VideoLocalPath))
        {
            return Task.CompletedTask;
        }

        try
        {
            // 归档里的视频先解到临时目录, 外部播放器只能打开真实文件
            Process.Start(new ProcessStartInfo
            {
                FileName = ArchiveFile.GetLocalPath(videoSegment.VideoLocalPath),
                UseShellExecute = true,
            });
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    private Task ShowForwardedMessageDialog(
        ForwardedMessageCard card,
        IReadOnlyList<AvaQQMessage> forwardedMessages)
    {
        return App.Host.Services.GetRequiredService<IDialogService>().ShowForwardedMessages(card, forwardedMessages);
    }

    private static void ShowProtobufAnalyzer(string protobufBase64)
    {
        try
        {
            var dialog = App.Host.Services.GetRequiredService<ProtobufAnalyzerDialog>();
            dialog.LoadProtobuf(protobufBase64);
            dialog.Show();
        }
        catch
        {
            var dialog = new ProtobufAnalyzerDialog();
            dialog.LoadProtobuf(protobufBase64);
            dialog.Show();
        }
    }

    private void MessageItem_PointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        CancelHoverTimeDelay(control);
        message.IsHoverTimeVisible = _viewModel.AlwaysShowMessageTime;
    }

    private void CancelHoverTimeDelay(Control control)
    {
        if (!_hoverTimeDelays.Remove(control, out var cancellationTokenSource))
            return;

        cancellationTokenSource.Cancel();
        cancellationTokenSource.Dispose();
    }
}
