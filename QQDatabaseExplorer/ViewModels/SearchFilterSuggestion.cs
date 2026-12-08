using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>搜索页过滤框的一条补全建议: 一个会话和填进过滤框的号码</summary>
public sealed partial class SearchFilterSuggestion : ObservableObject
{
    public SearchFilterSuggestion(AvaQQGroup conversation, string number)
    {
        Conversation = conversation;
        Number = number;
    }

    public AvaQQGroup Conversation { get; }

    /// <summary>填进过滤框的号码 (群号, QQ 号或 Icalingua roomId 的绝对值)</summary>
    public string Number { get; }

    public string Name => Conversation.ListDisplayName;

    public string Subtitle => Conversation.HeaderSubtitle;

    /// <summary>键盘上下键选中的那一条, 回车填入</summary>
    [ObservableProperty]
    public partial bool IsHighlighted { get; set; }
}

internal static class SearchFilterSuggestionBuilder
{
    public const int MaxSuggestions = 8;

    /// <summary>
    /// 按名称或号码匹配已打开的会话. 号码以输入开头的排最前, 其次名称以输入开头, 名称包含输入, 号码包含输入;
    /// 同一档按最近消息时间排. 没有数字号码的会话 (企业微信, 只有 uid 的私聊) 不能用于过滤, 不列出
    /// </summary>
    public static IReadOnlyList<SearchFilterSuggestion> Build(IEnumerable<AvaQQGroup> conversations, string? text)
    {
        var query = text?.Trim() ?? string.Empty;
        if (query.Length == 0)
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matches = new List<(int Rank, int Time, AvaQQGroup Conversation, string Number)>();
        foreach (var conversation in conversations)
        {
            if (GetFilterNumber(conversation) is not { } number)
                continue;

            var name = conversation.DisplayName ?? string.Empty;
            var rank = number.StartsWith(query, StringComparison.Ordinal) ? 0
                : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1
                : name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 2
                : number.Contains(query, StringComparison.Ordinal) ? 3
                : -1;
            if (rank < 0)
                continue;

            // 同一个会话可能出现在多个数据库里
            if (!seen.Add((conversation.IsPrivateConversation ? "p:" : "g:") + number))
                continue;

            matches.Add((rank, conversation.LatestMessageTime, conversation, number));
        }

        return matches
            .OrderBy(static match => match.Rank)
            .ThenByDescending(static match => match.Time)
            .Take(MaxSuggestions)
            .Select(static match => new SearchFilterSuggestion(match.Conversation, match.Number))
            .ToArray();
    }

    private static string? GetFilterNumber(AvaQQGroup conversation)
    {
        var number = conversation.ConversationType switch
        {
            AvaConversationType.Group or AvaConversationType.PCQQGroup =>
                conversation.GroupId != 0 ? conversation.GroupId.ToString(CultureInfo.InvariantCulture) : null,
            AvaConversationType.Private or AvaConversationType.PCQQPrivate =>
                conversation.PrivateUin != 0 ? conversation.PrivateUin.ToString(CultureInfo.InvariantCulture) : null,
            AvaConversationType.AndroidMobileQQGroup or AvaConversationType.AndroidMobileQQPrivate =>
                conversation.AndroidMobileQQPeerUin,
            AvaConversationType.Icalingua =>
                conversation.IcalinguaRoomId != 0 ? Math.Abs(conversation.IcalinguaRoomId).ToString(CultureInfo.InvariantCulture) : null,
            _ => null,
        };

        return number is { Length: > 0 } && number.All(char.IsAsciiDigit) ? number : null;
    }
}
