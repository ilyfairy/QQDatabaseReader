using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>
/// 一个会话的聊天资源: 按分类和日期从新到旧扫描消息, 取出图片, 表情, 视频和文件.
/// 资源没有名字或描述可搜, 只提供分类, 日期, 去重和是否显示无效资源
/// </summary>
public sealed partial class ChatResourceBrowserViewModel : ObservableObject
{
    private readonly MessageTabViewModel _owner;

    /// <summary>扫描到的全部资源, 新的在前; 去重和隐藏无效资源只影响显示, 切换时不用重新扫描</summary>
    private readonly List<ChatResourceItem> _allItems = [];

    private readonly List<ChatResourceItem> _visibleItems = [];
    private readonly HashSet<string> _visibleKeys = new(StringComparer.Ordinal);
    private CancellationTokenSource? _scanCancellation;
    private ChatResourceScanCursor? _cursor;
    private Task? _loadTask;
    private int _columns = 6;

    // 正在补的最后一排缩略图, 新资源先填满它再开新行
    private List<ChatResourceItem>? _openRow;
    private int _openRowIndex = -1;
    private DateTime? _lastRowDay;

    internal ChatResourceBrowserViewModel(MessageTabViewModel owner, AvaQQGroup conversation)
    {
        _owner = owner;
        Conversation = conversation;
    }

    public AvaQQGroup Conversation { get; }

    public string ConversationName => Conversation.DisplayName;

    public ObservableCollection<ChatResourceRow> Rows { get; } = [];

    public IReadOnlyList<ChatResourceItem> VisibleItems => _visibleItems;

    /// <summary>扫描到的最新一条资源的日期 (含被隐藏的), 自定义日期时日历先翻到这个月</summary>
    public DateOnly? LatestResourceDay { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileCategory), nameof(UnitText), nameof(FooterText), nameof(EmptyText), nameof(EmptySymbol))]
    public partial ChatResourceCategory Category { get; set; } = ChatResourceCategory.Image;

    [ObservableProperty]
    public partial bool Deduplicate { get; set; }

    [ObservableProperty]
    public partial bool ShowInvalid { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDateFilter), nameof(CustomDateText), nameof(EmptyText))]
    public partial ChatResourceDatePreset DatePreset { get; set; } = ChatResourceDatePreset.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomDateText))]
    public partial DateOnly? CustomStart { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomDateText))]
    public partial DateOnly? CustomEnd { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(StatusText), nameof(FooterText))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(FooterText))]
    public partial bool HasMore { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial DateTime? ScannedUntil { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    public partial string? ErrorText { get; set; }

    /// <summary>无效资源被隐藏的个数, 列表为空时提示可以打开开关看</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(HasHiddenInvalid), nameof(HiddenInvalidText))]
    public partial int HiddenInvalidCount { get; set; }

    public bool HasHiddenInvalid => HiddenInvalidCount > 0 && !ShowInvalid;

    public string HiddenInvalidText => string.Create(CultureInfo.InvariantCulture, $"已隐藏 {HiddenInvalidCount:N0} {UnitText}本地缺失的");

    public bool HasError => ErrorText is not null;

    public bool IsFileCategory => Category == ChatResourceCategory.File;

    public bool HasDateFilter => DatePreset != ChatResourceDatePreset.All;

    public bool IsEmpty => !IsLoading && !HasMore && !HasError && _visibleItems.Count == 0;

    public string UnitText => Category switch
    {
        ChatResourceCategory.Image => "张",
        ChatResourceCategory.Sticker => "个",
        ChatResourceCategory.Video => "个",
        _ => "个",
    };

    public string FooterText => HasMore
        ? string.Create(CultureInfo.InvariantCulture, $"已显示 {_visibleItems.Count:N0} {UnitText}")
        : string.Create(CultureInfo.InvariantCulture, $"共 {_visibleItems.Count:N0} {UnitText}");

    /// <summary>扫描进度: 会话很长又没有几条资源时, 让人知道还在往前找</summary>
    public string? StatusText => IsLoading
        ? ScannedUntil is { } until ? $"正在读取, 已查到 {FormatDate(until)}" : "正在读取"
        : null;

    public string CustomDateText => DatePreset == ChatResourceDatePreset.Custom && CustomStart is { } start && CustomEnd is { } end
        ? start == end ? FormatDate(start) : $"{FormatDate(start)} – {FormatDate(end)}"
        : "自定义";

    public string EmptyText
    {
        get
        {
            if (Category == ChatResourceCategory.Sticker && !MessageTabViewModel.SupportsStickerResources(Conversation))
                return "这类聊天记录不区分表情包, 收藏的表情在 \"图片\" 里";

            var what = Category switch
            {
                ChatResourceCategory.Image => "图片",
                ChatResourceCategory.Sticker => "表情",
                ChatResourceCategory.Video => "视频",
                _ => "文件",
            };
            // 隐藏了多少缺失的资源写在底栏
            return HasDateFilter ? $"这段时间没有{what}" : $"没有{what}";
        }
    }

    public MaterialSymbols.MaterialSymbolCodepoint EmptySymbol => Category switch
    {
        ChatResourceCategory.Image => MaterialSymbols.MaterialSymbolCodepoint.Image,
        ChatResourceCategory.Sticker => MaterialSymbols.MaterialSymbolCodepoint.AddReaction,
        ChatResourceCategory.Video => MaterialSymbols.MaterialSymbolCodepoint.Videocam,
        _ => MaterialSymbols.MaterialSymbolCodepoint.Description,
    };

    // ---------- 条件变化 ----------

    partial void OnCategoryChanged(ChatResourceCategory value) => Restart();

    partial void OnDeduplicateChanged(bool value) => RebuildVisible();

    partial void OnShowInvalidChanged(bool value)
    {
        RebuildVisible();
        OnPropertyChanged(nameof(HasHiddenInvalid));
    }

    public void SelectDatePreset(ChatResourceDatePreset preset)
    {
        if (preset == ChatResourceDatePreset.Custom)
            return;

        if (DatePreset == preset)
            return;

        DatePreset = preset;
        Restart();
    }

    public void SetCustomRange(DateOnly start, DateOnly end)
    {
        if (end < start)
            (start, end) = (end, start);

        CustomStart = start;
        CustomEnd = end;
        DatePreset = ChatResourceDatePreset.Custom;
        Restart();
    }

    public void ClearDateFilter() => SelectDatePreset(ChatResourceDatePreset.All);

    /// <summary>列表宽度变化后每排能放的缩略图个数; 变化时重新排行</summary>
    public void SetColumns(int columns)
    {
        columns = Math.Max(1, columns);
        if (columns == _columns)
            return;

        _columns = columns;
        RebuildRows();
    }

    public void Close()
    {
        _scanCancellation?.Cancel();
        _scanCancellation = null;
    }

    public Task LocateAsync(ChatResourceItem item) => _owner.LocateResourceAsync(Conversation, item);

    // ---------- 加载 ----------

    public void Start() => Restart();

    /// <summary>接着往更早的消息扫描一段; 正在扫描或已经扫完时什么都不做</summary>
    public Task LoadMoreAsync()
    {
        if (_loadTask is { IsCompleted: false } || !HasMore || HasError || _scanCancellation is null)
            return _loadTask ?? Task.CompletedTask;

        _loadTask = LoadNextAsync(_scanCancellation.Token);
        return _loadTask;
    }

    public Task RetryAsync()
    {
        ErrorText = null;
        return LoadMoreAsync();
    }

    private void Restart()
    {
        _scanCancellation?.Cancel();
        _scanCancellation = new CancellationTokenSource();
        _cursor = null;
        _loadTask = null;
        _allItems.Clear();
        HiddenInvalidCount = 0;
        ScannedUntil = null;
        ErrorText = null;
        HasMore = true;
        IsLoading = false;
        RebuildVisible();
        _ = LoadMoreAsync();
    }

    private async Task LoadNextAsync(CancellationToken cancellationToken)
    {
        IsLoading = true;
        try
        {
            var (start, end) = GetTimeRange();
            var result = await _owner.ScanResourcesAsync(Conversation, Category, _cursor, start, end, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return;

            _cursor = result.Cursor;
            ScannedUntil = result.ScannedUntil;
            if (LatestResourceDay is null && DatePreset == ChatResourceDatePreset.All &&
                result.Items.FirstOrDefault(static item => item.Time != DateTime.MinValue) is { } latest)
            {
                LatestResourceDay = DateOnly.FromDateTime(latest.Time);
            }
            _allItems.AddRange(result.Items);
            AppendVisible(result.Items);
            HasMore = !result.IsExhausted;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                ErrorText = ex.Message;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
                IsLoading = false;
        }
    }

    private (int? Start, int? EndExclusive) GetTimeRange()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        return DatePreset switch
        {
            ChatResourceDatePreset.Today => ToRange(today, today),
            ChatResourceDatePreset.Yesterday => ToRange(today.AddDays(-1), today.AddDays(-1)),
            ChatResourceDatePreset.Custom when CustomStart is { } start && CustomEnd is { } end => ToRange(start, end),
            _ => (null, null),
        };

        static (int?, int?) ToRange(DateOnly start, DateOnly end) =>
            (ToUnix(start), ToUnix(end.AddDays(1)));

        static int ToUnix(DateOnly day) =>
            (int)new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).ToUnixTimeSeconds();
    }

    // ---------- 显示 ----------

    private bool IsVisible(ChatResourceItem item)
    {
        if (!item.IsAvailable && !ShowInvalid)
            return false;

        // 从新到旧扫描, 去重时留下最后一次出现的那个
        return !Deduplicate || item.DedupKey is null || _visibleKeys.Add(item.DedupKey);
    }

    private void RebuildVisible()
    {
        _visibleItems.Clear();
        _visibleKeys.Clear();
        var hidden = 0;
        foreach (var item in _allItems)
        {
            if (IsVisible(item))
                _visibleItems.Add(item);
            else if (!item.IsAvailable)
                hidden++;
        }

        HiddenInvalidCount = hidden;
        RebuildRows();
        OnVisibleItemsChanged();
    }

    private void AppendVisible(IReadOnlyList<ChatResourceItem> items)
    {
        var added = new List<ChatResourceItem>(items.Count);
        var hidden = 0;
        foreach (var item in items)
        {
            if (IsVisible(item))
                added.Add(item);
            else if (!item.IsAvailable)
                hidden++;
        }

        HiddenInvalidCount += hidden;
        _visibleItems.AddRange(added);
        AppendRows(added);
        OnVisibleItemsChanged();
    }

    private void OnVisibleItemsChanged()
    {
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void RebuildRows()
    {
        Rows.Clear();
        _openRow = null;
        _openRowIndex = -1;
        _lastRowDay = null;
        AppendRows(_visibleItems);
    }

    private void AppendRows(IReadOnlyList<ChatResourceItem> items)
    {
        var openRowChanged = false;
        foreach (var item in items)
        {
            var day = item.Time.Date;
            if (day != _lastRowDay)
            {
                FlushOpenRow(ref openRowChanged);
                _openRow = null;
                _lastRowDay = day;
                Rows.Add(new ChatResourceDayRow(item.Time == DateTime.MinValue ? "日期未知" : MessageRowGrouping.DayLabel(item.Message) ?? "日期未知"));
            }

            if (Category == ChatResourceCategory.File)
            {
                Rows.Add(new ChatResourceFileRow(item));
                continue;
            }

            if (_openRow is not null && _openRow.Count < _columns)
            {
                _openRow.Add(item);
                openRowChanged = true;
                continue;
            }

            FlushOpenRow(ref openRowChanged);
            _openRow = [item];
            Rows.Add(new ChatResourceGridRow([item], _columns));
            _openRowIndex = Rows.Count - 1;
        }

        FlushOpenRow(ref openRowChanged);
    }

    /// <summary>把补进最后一排的资源换成新的行对象, 一批资源只替换一次</summary>
    private void FlushOpenRow(ref bool changed)
    {
        if (!changed || _openRow is null || _openRowIndex < 0 || _openRowIndex >= Rows.Count)
        {
            changed = false;
            return;
        }

        Rows[_openRowIndex] = new ChatResourceGridRow(_openRow.ToArray(), _columns);
        changed = false;
    }

    private static string FormatDate(DateTime time) => FormatDate(DateOnly.FromDateTime(time));

    private static string FormatDate(DateOnly day) => day.Year == DateTime.Now.Year
        ? string.Create(CultureInfo.InvariantCulture, $"{day.Month}月{day.Day}日")
        : string.Create(CultureInfo.InvariantCulture, $"{day.Year}年{day.Month}月{day.Day}日");
}
