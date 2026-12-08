using System;
using System.Collections.Generic;
using System.Globalization;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

/// <summary>
/// 为已加载的消息标记显示方式: 每天第一条消息前加日期标签, 同一发送人几分钟内的
/// 连续消息归为一组, 头像和名字只显示一次
/// </summary>
internal static class MessageRowGrouping
{
    private static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(5);

    public static void Apply(IReadOnlyList<AvaQQMessage> messages)
    {
        AvaQQMessage? previous = null;
        DateTime? previousDay = null;
        var today = DateTime.Now.Date;

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var time = message.MessageTime > 0
                ? DateTimeOffset.FromUnixTimeSeconds(message.MessageTime).LocalDateTime
                : (DateTime?)null;
            var day = time?.Date;

            var newDay = day is not null && day != previousDay;
            message.ShowDateSeparator = newDay;
            if (newDay)
                message.DateSeparatorText = FormatDay(day!.Value, today);

            message.IsContinuation = !newDay && previous is not null && IsSameGroup(previous, message);
            if (previous is not null)
                previous.HasContinuationAfter = message.IsContinuation;

            previous = message;
            if (day is not null)
                previousDay = day;
        }

        if (previous is not null)
            previous.HasContinuationAfter = false;
    }

    /// <summary>消息所在那天的标签 (和日期分隔上的文字一样), 消息没有时间时为 null</summary>
    public static string? DayLabel(AvaQQMessage message) =>
        MessageDay(message) is { } day ? FormatDay(day, DateTime.Now.Date) : null;

    /// <summary>消息是今天发的 (消息区顶部的浮动日期在今天的消息上不显示)</summary>
    public static bool IsToday(AvaQQMessage message) => MessageDay(message) == DateTime.Now.Date;

    private static DateTime? MessageDay(AvaQQMessage message) => message.MessageTime > 0
        ? DateTimeOffset.FromUnixTimeSeconds(message.MessageTime).LocalDateTime.Date
        : null;

    private static bool IsSameGroup(AvaQQMessage previous, AvaQQMessage message)
    {
        if (previous.IsSystemHint || message.IsSystemHint)
            return false;

        if (previous.IsOwnMessage != message.IsOwnMessage)
            return false;

        if (previous.SenderId != message.SenderId || !string.Equals(previous.Name, message.Name, StringComparison.Ordinal))
            return false;

        if (previous.MessageTime <= 0 || message.MessageTime <= 0)
            return false;

        var gap = TimeSpan.FromSeconds(message.MessageTime - previous.MessageTime);
        return gap >= TimeSpan.Zero && gap <= GroupWindow;
    }

    /// <summary>今年的写 "12月8日", 不是今年的加上年份 "2024年7月7日"</summary>
    private static string FormatDay(DateTime day, DateTime today)
    {
        return day.Year == today.Year
            ? string.Create(CultureInfo.InvariantCulture, $"{day.Month}月{day.Day}日")
            : string.Create(CultureInfo.InvariantCulture, $"{day.Year}年{day.Month}月{day.Day}日");
    }
}
