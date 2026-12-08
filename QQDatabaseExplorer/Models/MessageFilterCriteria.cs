using System;
using System.Collections.Generic;
using System.Linq;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.Models;

public sealed record MessageFilterCriteria(
    int? StartTime,
    int? EndTimeExclusive,
    IReadOnlyList<int> SelectedDayStartTimes,
    IReadOnlyList<uint> SenderIds,
    IReadOnlyList<MessageContentKind> ContentKinds,
    string Text)
{
    public static MessageFilterCriteria Empty { get; } = new(null, null, Array.Empty<int>(), Array.Empty<uint>(), Array.Empty<MessageContentKind>(), string.Empty);

    public bool IsEmpty =>
        StartTime is null &&
        EndTimeExclusive is null &&
        SelectedDayStartTimes.Count == 0 &&
        SenderIds.Count == 0 &&
        ContentKinds.Count == 0 &&
        string.IsNullOrWhiteSpace(Text);

    public bool HasContentFilter =>
        ContentKinds.Count > 0 ||
        !string.IsNullOrWhiteSpace(Text);

    /// <summary>按内容比较条件是否相同 (record 自带的相等比较对列表只比引用)</summary>
    public bool HasSameConditions(MessageFilterCriteria other)
    {
        return StartTime == other.StartTime &&
               EndTimeExclusive == other.EndTimeExclusive &&
               SelectedDayStartTimes.SequenceEqual(other.SelectedDayStartTimes) &&
               SenderIds.SequenceEqual(other.SenderIds) &&
               ContentKinds.SequenceEqual(other.ContentKinds) &&
               string.Equals(Text, other.Text, StringComparison.Ordinal);
    }

    public static MessageFilterCriteria Create(
        int? startTime,
        int? endTimeExclusive,
        IEnumerable<int>? selectedDayStartTimes,
        IEnumerable<uint>? senderIds,
        IEnumerable<MessageContentKind>? contentKinds = null,
        string? text = null)
    {
        var normalizedDayStartTimes = selectedDayStartTimes?
            .Where(dayStartTime => dayStartTime > 0)
            .Distinct()
            .OrderBy(dayStartTime => dayStartTime)
            .ToArray() ?? [];
        var normalizedSenderIds = senderIds?
            .Where(senderId => senderId != 0)
            .Distinct()
            .OrderBy(senderId => senderId)
            .ToArray() ?? [];
        var normalizedContentKinds = contentKinds?
            .Distinct()
            .OrderBy(kind => kind)
            .ToArray() ?? [];
        var normalizedText = text?.Trim() ?? string.Empty;

        return new MessageFilterCriteria(startTime, endTimeExclusive, normalizedDayStartTimes, normalizedSenderIds, normalizedContentKinds, normalizedText);
    }

    public static MessageFilterCriteria CreateForSelectedDays(
        IEnumerable<int>? selectedDayStartTimes,
        IEnumerable<uint>? senderIds,
        IEnumerable<MessageContentKind>? contentKinds = null,
        string? text = null)
    {
        return Create(null, null, selectedDayStartTimes, senderIds, contentKinds, text);
    }

    public MessageQueryFilter ToQueryFilter()
    {
        return StartTime is null &&
               EndTimeExclusive is null &&
               SelectedDayStartTimes.Count == 0 &&
               SenderIds.Count == 0
            ? MessageQueryFilter.Empty
            : new MessageQueryFilter(StartTime, EndTimeExclusive, SelectedDayStartTimes, SenderIds);
    }
}

public enum MessageContentKind
{
    Text,
    Link,
    Image,
    Video,
    Sticker,
    Voice,
    File,
    System,
    Card,
    Other,
}

public static class MessageContentKindText
{
    public static string GetDisplayName(MessageContentKind kind)
    {
        return kind switch
        {
            MessageContentKind.Text => "文本",
            MessageContentKind.Link => "链接",
            MessageContentKind.Image => "图片",
            MessageContentKind.Video => "视频",
            MessageContentKind.Sticker => "Emoji表情",
            MessageContentKind.Voice => "语音",
            MessageContentKind.File => "文件",
            MessageContentKind.System => "系统消息",
            MessageContentKind.Card => "卡片",
            _ => "其它",
        };
    }
}

public sealed record MessageDateFilterOption(
    int DayStartTime,
    int MessageCount);

/// <param name="PlatformId">平台自己的用户编号 (例如企业微信)，此时 SenderId 只是映射值，显示和头像都用平台信息。</param>
public sealed record MessageSenderFilterOption(
    uint SenderId,
    string DisplayName,
    string? NtUid = null,
    string? PlatformId = null,
    string? PlatformAvatarUrl = null)
{
    public string DisplayId => PlatformId ?? SenderId.ToString();

    public string DisplayText => SenderId == 0
        ? DisplayName
        : string.IsNullOrWhiteSpace(DisplayName) || DisplayName == DisplayId
            ? DisplayId
            : $"{DisplayName} ({DisplayId})";

    public string? AvatarUrl => PlatformId is not null
        ? PlatformAvatarUrl
        : SenderId == 0
            ? null
            : $"http://q1.qlogo.cn/g?b=qq&nk={SenderId}&s=100";
}

/// <summary>会话可用的筛选项: 每天的消息数和可选为发送人的成员</summary>
public sealed record MessageFilterOptions(
    IReadOnlyList<MessageDateFilterOption> DateOptions,
    IReadOnlyList<MessageSenderFilterOption> SenderCandidates);
