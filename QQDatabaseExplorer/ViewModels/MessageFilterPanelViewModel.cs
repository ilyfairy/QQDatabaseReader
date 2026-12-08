using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>
/// 消息页筛选侧面板的状态. 每次改动都立即上报 (输入的文字等短暂停顿后
/// 才上报); 消息页负责应用, 并按会话记住
/// </summary>
public sealed partial class MessageFilterPanelViewModel : ObservableObject
{
    private const int SenderCandidateLimit = 80;
    private static readonly TimeSpan TextApplyDelay = TimeSpan.FromMilliseconds(400);
    private static readonly char[] SenderIdSeparators = [',', '，', ';', '；', '、', ' ', '\t', '\r', '\n'];

    private readonly Action<MessageFilterPanelViewModel, MessageFilterCriteria> _criteriaChanged;
    private readonly Action _closeRequested;
    private readonly DispatcherTimer _textTimer;
    private readonly List<MessageSenderFilterOption> _allSenderCandidates = [];
    private readonly Dictionary<int, int> _messageCountByDay = [];
    private readonly HashSet<int> _selectedDays = [];
    private int? _rangeStart;
    private int? _rangeEndExclusive;
    private DateTime? _firstMonth;
    private DateTime? _lastMonth;
    private bool _syncing;
    private bool _detached;

    internal MessageFilterPanelViewModel(
        string conversationKey,
        bool supportsSenderFilter,
        MessageFilterCriteria filter,
        IReadOnlyList<MessageSenderFilterOption> selectedSenders,
        Action<MessageFilterPanelViewModel, MessageFilterCriteria> criteriaChanged,
        Action closeRequested)
    {
        ConversationKey = conversationKey;
        SupportsSenderFilter = supportsSenderFilter;
        _criteriaChanged = criteriaChanged;
        _closeRequested = closeRequested;
        _textTimer = new DispatcherTimer { Interval = TextApplyDelay };
        _textTimer.Tick += OnTextTimerTick;

        foreach (var kind in Enum.GetValues<MessageContentKind>())
            ContentKindOptions.Add(new MessageFilterKindOption(kind, MessageContentKindText.GetDisplayName(kind)));

        foreach (var sender in selectedSenders)
            SelectedSenders.Add(sender);

        ApplyFilterState(filter);
    }

    /// <summary>本面板编辑的会话</summary>
    public string ConversationKey { get; }

    /// <summary>群聊一类的会话可以按发送人筛选</summary>
    public bool SupportsSenderFilter { get; }

    /// <summary>还在从数据库读取每日消息数和候选发送人</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCalendar))]
    [NotifyPropertyChangedFor(nameof(ShowSenderCandidates))]
    [NotifyPropertyChangedFor(nameof(ShowNoSenderMatch))]
    public partial bool IsLoadingOptions { get; set; } = true;

    /// <summary>消息列表正在按当前条件重新加载</summary>
    [ObservableProperty]
    public partial bool IsApplying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilterText))]
    public partial string FilterText { get; set; } = string.Empty;

    public bool HasFilterText => !string.IsNullOrEmpty(FilterText);

    public ObservableCollection<MessageFilterKindOption> ContentKindOptions { get; } = [];

    public bool HasSelectedContentKinds => ContentKindOptions.Any(static option => option.IsSelected);

    // ===== 日历 =====

    public ObservableCollection<MessageFilterDayCell> DayCells { get; } = [];

    public ObservableCollection<MessageFilterMonthCell> MonthCells { get; } = [];

    /// <summary>日历显示的月份的第一天</summary>
    [ObservableProperty]
    public partial DateTime VisibleMonth { get; set; }

    /// <summary>日历显示一年的各个月份, 用来快速切换月份</summary>
    [ObservableProperty]
    public partial bool IsMonthPickerOpen { get; set; }

    [ObservableProperty]
    public partial int PickerYear { get; set; }

    public string CalendarTitle => IsMonthPickerOpen
        ? $"{PickerYear}年"
        : VisibleMonth == default ? string.Empty : $"{VisibleMonth.Year}年{VisibleMonth.Month}月";

    public bool ShowCalendar => !IsLoadingOptions;

    public bool ShowDayGrid => ShowCalendar && !IsMonthPickerOpen;

    public bool ShowMonthGrid => ShowCalendar && IsMonthPickerOpen;

    public bool CanShowPrevious => IsMonthPickerOpen
        ? _firstMonth is { } first && PickerYear > first.Year
        : _firstMonth is { } firstMonth && VisibleMonth > firstMonth;

    public bool CanShowNext => IsMonthPickerOpen
        ? _lastMonth is { } last && PickerYear < last.Year
        : _lastMonth is { } lastMonth && VisibleMonth < lastMonth;

    public bool HasSelectedDates => _selectedDays.Count > 0 || _rangeStart is not null || _rangeEndExclusive is not null;

    // ===== 发送人 =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSenderSearchText))]
    [NotifyPropertyChangedFor(nameof(CanAddManualSenders))]
    public partial string SenderSearchText { get; set; } = string.Empty;

    public bool HasSenderSearchText => !string.IsNullOrWhiteSpace(SenderSearchText);

    /// <summary>搜索文字里有可以直接添加的 QQ 号</summary>
    public bool CanAddManualSenders => ParseSenderIds(SenderSearchText).Length > 0;

    public ObservableCollection<MessageSenderFilterOption> SenderCandidates { get; } = [];

    public ObservableCollection<MessageSenderFilterOption> SelectedSenders { get; } = [];

    public bool HasSelectedSenders => SelectedSenders.Count > 0;

    public bool ShowSenderCandidates => !IsLoadingOptions && SenderCandidates.Count > 0;

    public bool ShowNoSenderMatch => !IsLoadingOptions && SenderCandidates.Count == 0 && HasSenderSearchText;

    public bool HasAnyCondition => !BuildCriteria().IsEmpty;

    /// <summary>某种会话类型能否按发送人筛选</summary>
    public static bool SupportsSenders(AvaConversationType conversationType)
    {
        return conversationType is AvaConversationType.Group
            or AvaConversationType.PCQQGroup
            or AvaConversationType.AndroidMobileQQGroup
            or AvaConversationType.Icalingua
            or AvaConversationType.WeComGroup;
    }

    /// <summary>面板当前显示的条件</summary>
    internal MessageFilterCriteria BuildCriteria()
    {
        return MessageFilterCriteria.Create(
            _rangeStart,
            _rangeEndExclusive,
            _selectedDays,
            SupportsSenderFilter ? SelectedSenders.Select(static sender => sender.SenderId) : null,
            ContentKindOptions.Where(static option => option.IsSelected).Select(static option => option.Kind),
            FilterText);
    }

    /// <summary>数据加载完后填充日历和候选发送人</summary>
    internal void SetOptions(MessageFilterOptions options)
    {
        _messageCountByDay.Clear();
        foreach (var option in options.DateOptions)
        {
            if (option.DayStartTime > 0)
                _messageCountByDay[option.DayStartTime] = _messageCountByDay.GetValueOrDefault(option.DayStartTime) + option.MessageCount;
        }

        if (_messageCountByDay.Count > 0)
        {
            _firstMonth = ToMonthStart(_messageCountByDay.Keys.Min());
            _lastMonth = ToMonthStart(_messageCountByDay.Keys.Max());
        }
        else
        {
            _firstMonth = null;
            _lastMonth = null;
        }

        _allSenderCandidates.Clear();
        _allSenderCandidates.AddRange(options.SenderCandidates
            .Where(static sender => sender.SenderId != 0)
            .DistinctBy(static sender => sender.SenderId)
            .OrderBy(static sender => sender.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static sender => sender.SenderId));

        // 之前选中的发送人可能只有号码作为名字
        for (var i = 0; i < SelectedSenders.Count; i++)
        {
            var known = _allSenderCandidates.FirstOrDefault(candidate => candidate.SenderId == SelectedSenders[i].SenderId);
            if (known is not null && known != SelectedSenders[i])
                SelectedSenders[i] = known;
        }

        IsMonthPickerOpen = false;
        VisibleMonth = ResolveInitialVisibleMonth();
        PickerYear = VisibleMonth.Year;
        RefreshDayCells();
        RefreshSenderCandidates();
        IsLoadingOptions = false;
        NotifyCalendarChanged();
    }

    /// <summary>显示在别处改动的条件 (删除了标签, "清除全部", 跳转时清掉了筛选)</summary>
    internal void SyncFrom(MessageFilterCriteria filter)
    {
        if (BuildCriteria().HasSameConditions(filter))
            return;

        var senders = filter.SenderIds
            .Select(id => SelectedSenders.FirstOrDefault(sender => sender.SenderId == id) ?? ResolveSenderOption(id))
            .ToArray();
        SelectedSenders.Clear();
        foreach (var sender in senders)
            SelectedSenders.Add(sender);

        ApplyFilterState(filter);
        foreach (var cell in DayCells)
            cell.IsSelected = cell.DayStartTime is { } day && _selectedDays.Contains(day);
        RefreshMonthCells();
        RefreshSenderCandidates();
        NotifyConditionsChanged();
    }

    /// <summary>让还在等停顿的输入文字立即生效</summary>
    internal void FlushPendingText()
    {
        if (_textTimer.IsEnabled)
            ReportChange();
    }

    /// <summary>面板已不在 (关闭或被替换), 不再上报任何改动</summary>
    internal void Detach()
    {
        _detached = true;
        _textTimer.Stop();
    }

    /// <summary>面板已知的发送人名字, 给消息上方的标签用</summary>
    internal string? FindSenderName(uint senderId)
    {
        var sender = SelectedSenders.FirstOrDefault(item => item.SenderId == senderId) ??
                     _allSenderCandidates.FirstOrDefault(item => item.SenderId == senderId);
        return sender is null || sender.DisplayName == sender.DisplayId ? null : sender.DisplayName;
    }

    partial void OnFilterTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasAnyCondition));
        if (_syncing || _detached)
            return;

        // 每次输入都重新计时, 用户停下后列表才重新加载
        _textTimer.Stop();
        _textTimer.Start();
    }

    partial void OnSenderSearchTextChanged(string value)
    {
        RefreshSenderCandidates();
    }

    partial void OnVisibleMonthChanged(DateTime value)
    {
        RefreshDayCells();
        NotifyCalendarChanged();
    }

    partial void OnIsMonthPickerOpenChanged(bool value)
    {
        if (value)
        {
            PickerYear = VisibleMonth == default ? DateTime.Today.Year : VisibleMonth.Year;
            RefreshMonthCells();
        }

        NotifyCalendarChanged();
    }

    partial void OnPickerYearChanged(int value)
    {
        RefreshMonthCells();
        NotifyCalendarChanged();
    }

    [RelayCommand]
    private void Close()
    {
        _closeRequested();
    }

    [RelayCommand]
    private void ApplyTextNow()
    {
        if (_textTimer.IsEnabled)
            ReportChange();
    }

    [RelayCommand]
    private void ClearText()
    {
        _syncing = true;
        FilterText = string.Empty;
        _syncing = false;
        ReportChange();
    }

    [RelayCommand]
    private void ToggleContentKind(MessageFilterKindOption? option)
    {
        if (option is null)
            return;

        option.IsSelected = !option.IsSelected;
        ReportChange();
    }

    [RelayCommand]
    private void ClearContentKinds()
    {
        foreach (var option in ContentKindOptions)
            option.IsSelected = false;
        ReportChange();
    }

    [RelayCommand]
    private void ToggleDate(MessageFilterDayCell? cell)
    {
        if (cell is not { DayStartTime: { } day, CanSelect: true })
            return;

        if (!_selectedDays.Add(day))
            _selectedDays.Remove(day);
        cell.IsSelected = _selectedDays.Contains(day);
        ReportChange();
    }

    [RelayCommand]
    private void ClearDates()
    {
        _selectedDays.Clear();
        _rangeStart = null;
        _rangeEndExclusive = null;
        foreach (var cell in DayCells)
            cell.IsSelected = false;
        RefreshMonthCells();
        ReportChange();
    }

    [RelayCommand]
    private void ShowPrevious()
    {
        if (!CanShowPrevious)
            return;

        if (IsMonthPickerOpen)
            PickerYear--;
        else
            VisibleMonth = VisibleMonth.AddMonths(-1);
    }

    [RelayCommand]
    private void ShowNext()
    {
        if (!CanShowNext)
            return;

        if (IsMonthPickerOpen)
            PickerYear++;
        else
            VisibleMonth = VisibleMonth.AddMonths(1);
    }

    [RelayCommand]
    private void ToggleMonthPicker()
    {
        if (_firstMonth is null)
            return;

        IsMonthPickerOpen = !IsMonthPickerOpen;
    }

    [RelayCommand]
    private void PickMonth(MessageFilterMonthCell? cell)
    {
        if (cell is not { HasMessages: true })
            return;

        VisibleMonth = new DateTime(cell.Year, cell.Month, 1);
        IsMonthPickerOpen = false;
    }

    [RelayCommand]
    private void AddSender(MessageSenderFilterOption? sender)
    {
        if (sender is null || SelectedSenders.Any(item => item.SenderId == sender.SenderId))
            return;

        SelectedSenders.Add(sender);
        SenderSearchText = string.Empty;
        RefreshSenderCandidates();
        ReportChange();
    }

    [RelayCommand]
    private void RemoveSender(MessageSenderFilterOption? sender)
    {
        var matched = sender is null ? null : SelectedSenders.FirstOrDefault(item => item.SenderId == sender.SenderId);
        if (matched is null)
            return;

        SelectedSenders.Remove(matched);
        RefreshSenderCandidates();
        ReportChange();
    }

    [RelayCommand]
    private void AddManualSenders()
    {
        var senderIds = ParseSenderIds(SenderSearchText);
        if (senderIds.Length == 0)
            return;

        foreach (var senderId in senderIds)
        {
            if (SelectedSenders.All(item => item.SenderId != senderId))
                SelectedSenders.Add(ResolveSenderOption(senderId));
        }

        SenderSearchText = string.Empty;
        RefreshSenderCandidates();
        ReportChange();
    }

    /// <summary>在发送人搜索框按回车: 添加输入的号码, 没有号码时添加第一个匹配项</summary>
    [RelayCommand]
    private void SubmitSenderSearch()
    {
        if (CanAddManualSenders)
            AddManualSenders();
        else if (HasSenderSearchText && SenderCandidates.Count > 0)
            AddSender(SenderCandidates[0]);
    }

    [RelayCommand]
    private void ClearSenders()
    {
        SelectedSenders.Clear();
        RefreshSenderCandidates();
        ReportChange();
    }

    [RelayCommand]
    private void ClearAll()
    {
        _syncing = true;
        FilterText = string.Empty;
        _syncing = false;
        foreach (var option in ContentKindOptions)
            option.IsSelected = false;
        _selectedDays.Clear();
        _rangeStart = null;
        _rangeEndExclusive = null;
        foreach (var cell in DayCells)
            cell.IsSelected = false;
        RefreshMonthCells();
        SelectedSenders.Clear();
        SenderSearchText = string.Empty;
        RefreshSenderCandidates();
        ReportChange();
    }

    private void OnTextTimerTick(object? sender, EventArgs e)
    {
        ReportChange();
    }

    /// <summary>上报当前条件; 实际没有变化时由使用方跳过</summary>
    private void ReportChange()
    {
        _textTimer.Stop();
        NotifyConditionsChanged();
        if (!_detached)
            _criteriaChanged(this, BuildCriteria());
    }

    private void ApplyFilterState(MessageFilterCriteria filter)
    {
        _syncing = true;
        _textTimer.Stop();
        FilterText = filter.Text;
        _syncing = false;

        foreach (var option in ContentKindOptions)
            option.IsSelected = filter.ContentKinds.Contains(option.Kind);

        // 当天没有消息 (或计数没读出来) 时也保留, 免得条件悄悄消失
        _selectedDays.Clear();
        _selectedDays.UnionWith(filter.SelectedDayStartTimes);
        _rangeStart = filter.StartTime;
        _rangeEndExclusive = filter.EndTimeExclusive;
    }

    private void NotifyConditionsChanged()
    {
        OnPropertyChanged(nameof(HasSelectedContentKinds));
        OnPropertyChanged(nameof(HasSelectedDates));
        OnPropertyChanged(nameof(HasSelectedSenders));
        OnPropertyChanged(nameof(HasAnyCondition));
    }

    private void NotifyCalendarChanged()
    {
        OnPropertyChanged(nameof(CalendarTitle));
        OnPropertyChanged(nameof(ShowDayGrid));
        OnPropertyChanged(nameof(ShowMonthGrid));
        OnPropertyChanged(nameof(CanShowPrevious));
        OnPropertyChanged(nameof(CanShowNext));
    }

    private void RefreshSenderCandidates()
    {
        var query = SenderSearchText.Trim();
        var selectedIds = SelectedSenders.Select(static sender => sender.SenderId).ToHashSet();
        var candidates = _allSenderCandidates
            .Where(sender => !selectedIds.Contains(sender.SenderId))
            .Where(sender =>
                query.Length == 0 ||
                sender.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                sender.DisplayId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (sender.NtUid?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .Take(SenderCandidateLimit)
            .ToArray();

        if (!candidates.SequenceEqual(SenderCandidates))
        {
            SenderCandidates.Clear();
            foreach (var candidate in candidates)
                SenderCandidates.Add(candidate);
        }

        OnPropertyChanged(nameof(ShowSenderCandidates));
        OnPropertyChanged(nameof(ShowNoSenderMatch));
        OnPropertyChanged(nameof(HasSelectedSenders));
    }

    private MessageSenderFilterOption ResolveSenderOption(uint senderId)
    {
        return _allSenderCandidates.FirstOrDefault(sender => sender.SenderId == senderId) ??
               new MessageSenderFilterOption(senderId, senderId.ToString(CultureInfo.InvariantCulture));
    }

    private static uint[] ParseSenderIds(string text)
    {
        return text
            .Split(SenderIdSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static value => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var senderId) ? senderId : 0)
            .Where(static senderId => senderId != 0)
            .Distinct()
            .ToArray();
    }

    /// <summary>第一个选中日期所在的月份, 没有选中时取最近有消息的月份</summary>
    private DateTime ResolveInitialVisibleMonth()
    {
        if (_selectedDays.Count > 0)
            return ToMonthStart(_selectedDays.Min());
        if (_rangeStart is { } rangeStart)
            return ToMonthStart(rangeStart);
        return _lastMonth ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
    }

    private void RefreshDayCells()
    {
        if (VisibleMonth == default)
            return;

        var monthStart = VisibleMonth;
        var leadingDays = ((int)monthStart.DayOfWeek + 6) % 7;
        var daysInMonth = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
        var today = DateTime.Today;
        var cells = new List<MessageFilterDayCell>(leadingDays + daysInMonth);
        for (var i = 0; i < leadingDays; i++)
            cells.Add(MessageFilterDayCell.Placeholder);

        for (var day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(monthStart.Year, monthStart.Month, day, 0, 0, 0, DateTimeKind.Local);
            var dayStartTime = (int)new DateTimeOffset(date).ToUnixTimeSeconds();
            cells.Add(new MessageFilterDayCell(
                dayStartTime,
                date,
                _messageCountByDay.GetValueOrDefault(dayStartTime),
                date == today,
                _selectedDays.Contains(dayStartTime)));
        }

        DayCells.Clear();
        foreach (var cell in cells)
            DayCells.Add(cell);
    }

    private void RefreshMonthCells()
    {
        if (!IsMonthPickerOpen)
            return;

        var year = PickerYear;
        var countByMonth = new int[13];
        foreach (var (day, count) in _messageCountByDay)
        {
            var date = DateTimeOffset.FromUnixTimeSeconds(day).LocalDateTime;
            if (date.Year == year)
                countByMonth[date.Month] += count;
        }

        var selectedMonths = _selectedDays
            .Select(static day => DateTimeOffset.FromUnixTimeSeconds(day).LocalDateTime)
            .Where(date => date.Year == year)
            .Select(static date => date.Month)
            .ToHashSet();

        MonthCells.Clear();
        for (var month = 1; month <= 12; month++)
        {
            MonthCells.Add(new MessageFilterMonthCell(
                year,
                month,
                countByMonth[month],
                VisibleMonth.Year == year && VisibleMonth.Month == month,
                selectedMonths.Contains(month)));
        }
    }

    private static DateTime ToMonthStart(int unixTime)
    {
        var date = DateTimeOffset.FromUnixTimeSeconds(unixTime).LocalDateTime;
        return new DateTime(date.Year, date.Month, 1);
    }
}

/// <summary>列表可以筛选的一种消息类型</summary>
public sealed partial class MessageFilterKindOption(MessageContentKind kind, string displayName) : ObservableObject
{
    public MessageContentKind Kind { get; } = kind;

    public string DisplayName { get; } = displayName;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>筛选日历中的一天, 或者月初第一天之前的空位</summary>
public sealed partial class MessageFilterDayCell : ObservableObject
{
    public static MessageFilterDayCell Placeholder => new(null, default, 0, false, false);

    public MessageFilterDayCell(int? dayStartTime, DateTime date, int messageCount, bool isToday, bool isSelected)
    {
        DayStartTime = dayStartTime;
        Date = date;
        MessageCount = messageCount;
        IsToday = isToday;
        IsSelected = isSelected;
    }

    public int? DayStartTime { get; }

    public DateTime Date { get; }

    public int MessageCount { get; }

    public bool IsToday { get; }

    public bool IsPlaceholder => DayStartTime is null;

    public bool HasMessages => MessageCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    public partial bool IsSelected { get; set; }

    /// <summary>没有消息的日期禁用, 但已选中的除外 (以便取消选择)</summary>
    public bool CanSelect => !IsPlaceholder && (HasMessages || IsSelected);

    public string DayText => IsPlaceholder ? string.Empty : Date.Day.ToString(CultureInfo.InvariantCulture);

    /// <summary>日期数字下的紧凑计数: 999, 1.2k, 12k</summary>
    public string CountText => MessageCount switch
    {
        <= 0 => string.Empty,
        < 1000 => MessageCount.ToString(CultureInfo.InvariantCulture),
        < 10000 => (MessageCount / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => (MessageCount / 1000).ToString(CultureInfo.InvariantCulture) + "k",
    };

    public string ToolTipText => IsPlaceholder
        ? string.Empty
        : HasMessages
            ? $"{Date.Year}年{Date.Month}月{Date.Day}日 · {MessageCount} 条消息"
            : $"{Date.Year}年{Date.Month}月{Date.Day}日 · 没有消息";
}

/// <summary>月份选择器中的一个月</summary>
public sealed class MessageFilterMonthCell(int year, int month, int messageCount, bool isCurrent, bool hasSelectedDays)
{
    public int Year { get; } = year;

    public int Month { get; } = month;

    public int MessageCount { get; } = messageCount;

    public bool HasMessages => MessageCount > 0;

    /// <summary>日期网格显示的月份</summary>
    public bool IsCurrent { get; } = isCurrent;

    public bool HasSelectedDays { get; } = hasSelectedDays;

    public string Label => $"{Month}月";

    public string ToolTipText => HasMessages ? $"{Year}年{Month}月 · {MessageCount} 条消息" : $"{Year}年{Month}月 · 没有消息";
}
