using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaterialSymbols;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>一个生效中的筛选条件, 在消息上方显示为可删除的标签</summary>
public sealed record MessageFilterChip(string Kind, string Label, MaterialSymbolCodepoint Icon);

/// <summary><see cref="MessageFilterChip.Kind"/> 的取值, 筛选的每个部分各一个</summary>
public static class MessageFilterChipKind
{
    public const string Text = "text";
    public const string ContentKinds = "kinds";
    public const string Dates = "dates";
    public const string Senders = "senders";
}

public partial class MessageTabViewModel
{
    /// <summary>在面板里选中的发送人名字, 按会话和号码记录, 面板关闭后标签仍能显示名字</summary>
    private readonly Dictionary<(string ConversationKey, uint SenderId), string> _filterSenderNames = [];

    /// <summary>筛选侧面板显示在消息旁边</summary>
    [ObservableProperty]
    public partial bool IsFilterPanelOpen { get; set; }

    /// <summary>当前会话的筛选侧面板的 view model</summary>
    [ObservableProperty]
    public partial MessageFilterPanelViewModel? FilterPanelViewModel { get; set; }

    /// <summary>当前会话生效中的筛选条件</summary>
    public ObservableCollection<MessageFilterChip> ActiveFilterChips { get; } = [];

    [RelayCommand]
    private void RemoveFilterChip(MessageFilterChip? chip)
    {
        if (chip is null || SelectedGroup is not { } conversation)
            return;

        var filter = MessageFilter;
        var next = chip.Kind switch
        {
            MessageFilterChipKind.Text => MessageFilterCriteria.Create(filter.StartTime, filter.EndTimeExclusive, filter.SelectedDayStartTimes, filter.SenderIds, filter.ContentKinds, null),
            MessageFilterChipKind.ContentKinds => MessageFilterCriteria.Create(filter.StartTime, filter.EndTimeExclusive, filter.SelectedDayStartTimes, filter.SenderIds, null, filter.Text),
            MessageFilterChipKind.Dates => MessageFilterCriteria.Create(null, null, null, filter.SenderIds, filter.ContentKinds, filter.Text),
            MessageFilterChipKind.Senders => MessageFilterCriteria.Create(filter.StartTime, filter.EndTimeExclusive, filter.SelectedDayStartTimes, null, filter.ContentKinds, filter.Text),
            _ => filter,
        };
        if (!next.HasSameConditions(filter))
            _ = RunFilterApplyAsync(conversation, next);
    }

    partial void OnIsFilterPanelOpenChanged(bool value)
    {
        if (!value)
        {
            CloseFilterPanel();
            return;
        }

        if (SelectedGroup is not { } conversation)
        {
            IsFilterPanelOpen = false;
            return;
        }

        OpenFilterPanel(conversation);
    }

    // 在主 OnSelectedGroupChanged 之后运行, 那时 MessageFilter 已经切到新会话
    partial void OnSelectedGroupChanged(AvaQQGroup? oldValue, AvaQQGroup? newValue)
    {
        if (newValue is null)
        {
            IsFilterPanelOpen = false;
        }
        else if (IsFilterPanelOpen && FilterPanelViewModel?.ConversationKey != newValue.ConversationKey)
        {
            OpenFilterPanel(newValue);
        }

        RefreshActiveFilterChips();
    }

    partial void OnMessageFilterChanged(MessageFilterCriteria oldValue, MessageFilterCriteria newValue)
    {
        // 在别处做的改动 (删除标签, 清除全部, 跳转时清掉筛选) 同步到打开的面板
        if (FilterPanelViewModel is { } panel && panel.ConversationKey == SelectedGroup?.ConversationKey)
            panel.SyncFrom(newValue);

        RefreshActiveFilterChips();
    }

    partial void OnIsLoadingInitialMessagesChanged(bool oldValue, bool newValue)
    {
        if (FilterPanelViewModel is { } panel)
            panel.IsApplying = newValue;
    }

    private void OpenFilterPanel(AvaQQGroup conversation)
    {
        FilterPanelViewModel?.Detach();

        var supportsSenders = MessageFilterPanelViewModel.SupportsSenders(conversation.ConversationType);
        var filter = MessageFilter;
        var selectedSenders = filter.SenderIds
            .Select(id => new MessageSenderFilterOption(id, ResolveFilterSenderName(conversation, id) ?? id.ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        var panel = new MessageFilterPanelViewModel(
            conversation.ConversationKey,
            supportsSenders,
            filter,
            selectedSenders,
            OnFilterPanelCriteriaChanged,
            () => IsFilterPanelOpen = false)
        {
            IsApplying = IsLoadingInitialMessages,
        };
        FilterPanelViewModel = panel;
        _ = LoadFilterPanelOptionsAsync(conversation, panel, supportsSenders);
    }

    private void CloseFilterPanel()
    {
        if (FilterPanelViewModel is not { } panel)
            return;

        // 关闭前刚输入的文字仍然生效
        panel.FlushPendingText();
        panel.Detach();
        FilterPanelViewModel = null;
    }

    private async Task LoadFilterPanelOptionsAsync(AvaQQGroup conversation, MessageFilterPanelViewModel panel, bool supportsSenders)
    {
        var fallbackSenders = supportsSenders ? _senderCache.GetSenderFilterCandidates(conversation) : [];
        MessageFilterOptions options;
        try
        {
            // 和消息查询用同一个门, 不会在加载一页消息的同时读数据库
            options = await _messageDatabaseQueryRunner.RunAsync(() =>
            {
                var loaded = _messageFilterOptionProvider.LoadOptions(conversation, fallbackSenders);
                return supportsSenders ? loaded : loaded with { SenderCandidates = [] };
            });
        }
        catch (Exception)
        {
            options = new MessageFilterOptions([], fallbackSenders);
        }

        // 这期间面板已关闭或换到了别的会话
        if (!ReferenceEquals(FilterPanelViewModel, panel))
            return;

        panel.SetOptions(options);
        RefreshActiveFilterChips();
    }

    private void OnFilterPanelCriteriaChanged(MessageFilterPanelViewModel panel, MessageFilterCriteria criteria)
    {
        if (!ReferenceEquals(panel, FilterPanelViewModel) ||
            SelectedGroup is not { } conversation ||
            conversation.ConversationKey != panel.ConversationKey)
        {
            return;
        }

        foreach (var sender in panel.SelectedSenders)
        {
            if (panel.FindSenderName(sender.SenderId) is { } name)
                _filterSenderNames[(conversation.ConversationKey, sender.SenderId)] = name;
        }

        // 条件相同时 (输入相同文字后停顿, 清空本来就空的输入框) 不重新加载列表
        if (criteria.HasSameConditions(MessageFilter))
            return;

        _ = RunFilterApplyAsync(conversation, criteria);
    }

    /// <summary>
    /// 通过常规的重新加载应用筛选. 每次应用都开始新的加载版本, 所以较早发起
    /// 但较晚完成的慢请求会被加载器丢弃, 不会覆盖较新的结果
    /// </summary>
    private async Task RunFilterApplyAsync(AvaQQGroup conversation, MessageFilterCriteria criteria)
    {
        try
        {
            await ApplyMessageFilterAsync(conversation, criteria);
        }
        catch (Exception ex)
        {
            _dialogService.ShowSnackbar($"筛选失败: {ex.Message}");
        }
    }

    private void RefreshActiveFilterChips()
    {
        var conversation = SelectedGroup;
        IReadOnlyList<MessageFilterChip> chips = conversation is null
            ? []
            : MessageFilterChipFormatter.Create(MessageFilter, id => ResolveFilterSenderName(conversation, id));

        // 原地更新, 没变的标签保留原有控件
        for (var i = 0; i < chips.Count; i++)
        {
            if (i >= ActiveFilterChips.Count)
                ActiveFilterChips.Add(chips[i]);
            else if (ActiveFilterChips[i] != chips[i])
                ActiveFilterChips[i] = chips[i];
        }

        while (ActiveFilterChips.Count > chips.Count)
            ActiveFilterChips.RemoveAt(ActiveFilterChips.Count - 1);
    }

    private string? ResolveFilterSenderName(AvaQQGroup conversation, uint senderId)
    {
        if (FilterPanelViewModel is { } panel &&
            panel.ConversationKey == conversation.ConversationKey &&
            panel.FindSenderName(senderId) is { } panelName)
        {
            return panelName;
        }

        if (_filterSenderNames.TryGetValue((conversation.ConversationKey, senderId), out var rememberedName))
            return rememberedName;

        return _senderCache.GetSenderFilterCandidates(conversation)
            .FirstOrDefault(sender => sender.SenderId == senderId) is { } cached &&
               cached.DisplayName != cached.DisplayId
            ? cached.DisplayName
            : null;
    }
}

/// <summary>生效中的筛选条件的简短标签文字</summary>
internal static class MessageFilterChipFormatter
{
    private const int TextPreviewLength = 16;

    public static IReadOnlyList<MessageFilterChip> Create(MessageFilterCriteria filter, Func<uint, string?> resolveSenderName)
    {
        if (filter.IsEmpty)
            return [];

        var chips = new List<MessageFilterChip>(4);
        if (!string.IsNullOrWhiteSpace(filter.Text))
            chips.Add(new MessageFilterChip(MessageFilterChipKind.Text, $"包含 “{TrimText(filter.Text)}”", MaterialSymbolCodepoint.Search));

        if (filter.ContentKinds.Count > 0)
            chips.Add(new MessageFilterChip(MessageFilterChipKind.ContentKinds, FormatContentKinds(filter.ContentKinds), MaterialSymbolCodepoint.Category));

        if (FormatDates(filter) is { } dates)
            chips.Add(new MessageFilterChip(MessageFilterChipKind.Dates, dates, MaterialSymbolCodepoint.CalendarMonth));

        if (filter.SenderIds.Count > 0)
        {
            var label = filter.SenderIds.Count == 1
                ? $"发送人: {resolveSenderName(filter.SenderIds[0]) ?? filter.SenderIds[0].ToString(CultureInfo.InvariantCulture)}"
                : $"发送人 {filter.SenderIds.Count} 个";
            chips.Add(new MessageFilterChip(MessageFilterChipKind.Senders, label, MaterialSymbolCodepoint.Person));
        }

        return chips;
    }

    private static string FormatContentKinds(IReadOnlyList<MessageContentKind> kinds)
    {
        var names = kinds.Select(MessageContentKindText.GetDisplayName).ToArray();
        return names.Length <= 3
            ? string.Join(", ", names)
            : $"{names[0]}, {names[1]} 等 {names.Length} 种";
    }

    private static string? FormatDates(MessageFilterCriteria filter)
    {
        if (filter.SelectedDayStartTimes.Count > 0)
        {
            var dates = filter.SelectedDayStartTimes
                .Select(static day => DateTimeOffset.FromUnixTimeSeconds(day).LocalDateTime.Date)
                .Distinct()
                .Order()
                .ToArray();
            if (dates.Length == 1)
                return FormatDate(dates[0], IncludeYear(dates[0]));

            var isContinuous = dates.Zip(dates.Skip(1)).All(static pair => (pair.Second - pair.First).Days == 1);
            if (isContinuous)
                return FormatRange(dates[0], dates[^1]);

            return dates.Length == 2
                ? $"{FormatDate(dates[0], IncludeYear(dates[0]))}, {FormatDate(dates[1], dates[1].Year != dates[0].Year || IncludeYear(dates[1]))}"
                : $"{dates.Length} 天";
        }

        if (filter.StartTime is null && filter.EndTimeExclusive is null)
            return null;

        // 普通时间范围 (不是面板设置的, 留给在别处创建的筛选)
        var start = filter.StartTime is { } startTime
            ? FormatDate(DateTimeOffset.FromUnixTimeSeconds(startTime).LocalDateTime.Date, includeYear: true)
            : "最早";
        var end = filter.EndTimeExclusive is { } endTime
            ? FormatDate(DateTimeOffset.FromUnixTimeSeconds(endTime).LocalDateTime.Date.AddDays(-1), includeYear: true)
            : "最新";
        return $"{start} 至 {end}";
    }

    private static string FormatRange(DateTime start, DateTime end)
    {
        var startText = FormatDate(start, IncludeYear(start) || IncludeYear(end));
        var endText = FormatDate(end, end.Year != start.Year);
        return $"{startText} 至 {endText}";
    }

    /// <summary>今年的日期省略年份</summary>
    private static bool IncludeYear(DateTime date)
    {
        return date.Year != DateTime.Today.Year;
    }

    private static string FormatDate(DateTime date, bool includeYear)
    {
        return includeYear ? $"{date.Year}年{date.Month}月{date.Day}日" : $"{date.Month}月{date.Day}日";
    }

    private static string TrimText(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= TextPreviewLength ? trimmed : trimmed[..TextPreviewLength] + "…";
    }
}
