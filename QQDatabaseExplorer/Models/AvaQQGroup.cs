using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace QQDatabaseExplorer.Models;

public partial class AvaQQGroup : ObservableObject
{
    [ObservableProperty]
    public partial AvaConversationType ConversationType { get; set; } = AvaConversationType.Group;

    [ObservableProperty]
    public partial uint GroupId { get; set; }

    [ObservableProperty]
    public partial long PrivateConversationId { get; set; }

    [ObservableProperty]
    public partial uint PrivateUin { get; set; }

    [ObservableProperty]
    public partial string? PrivateUid { get; set; }

    [ObservableProperty]
    public partial string? PCQQTableName { get; set; }

    [ObservableProperty]
    public partial bool PCQQHasInfo { get; set; }

    [ObservableProperty]
    public partial string? AndroidMobileQQTableName { get; set; }

    [ObservableProperty]
    public partial string? AndroidMobileQQPeerUin { get; set; }

    [ObservableProperty]
    public partial long IcalinguaRoomId { get; set; }

    [ObservableProperty]
    public partial string? IcalinguaDownloadPath { get; set; }

    /// <summary>企业微信会话编号，由账号和原始会话编号算出，跨账号唯一。</summary>
    [ObservableProperty]
    public partial long WeComRoomId { get; set; }

    /// <summary>企业微信原始会话编号，例如 R:123、S:1_2。</summary>
    [ObservableProperty]
    public partial string? WeComConversationId { get; set; }

    [ObservableProperty]
    public partial string? WeComAvatarUrl { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public string ConversationKey => ConversationType switch
    {
        AvaConversationType.Group => $"group:{GroupId}",
        AvaConversationType.Private => $"private:{PrivateConversationId}",
        AvaConversationType.PCQQGroup => $"pcqq-group:{GroupId}",
        AvaConversationType.PCQQPrivate => $"pcqq-private:{PrivateUin}",
        AvaConversationType.AndroidMobileQQGroup => $"android-mobileqq-group:{AndroidMobileQQPeerUin}",
        AvaConversationType.AndroidMobileQQPrivate => $"android-mobileqq-private:{AndroidMobileQQPeerUin}",
        AvaConversationType.Icalingua => $"icalingua:{IcalinguaRoomId}",
        AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate => $"wecom:{WeComRoomId}",
        _ => $"{ConversationType}:{GroupId}:{PrivateConversationId}",
    };

    public string DisplayName
    {
        get
        {
            var fallback = ConversationType == AvaConversationType.Private
                ? PrivateUin != 0 ? PrivateUin.ToString() : PrivateUid
                : ConversationType == AvaConversationType.PCQQPrivate
                    ? PrivateUin != 0 ? PrivateUin.ToString() : null
                    : ConversationType is AvaConversationType.AndroidMobileQQPrivate or AvaConversationType.AndroidMobileQQGroup
                        ? AndroidMobileQQPeerUin
                        : ConversationType == AvaConversationType.Icalingua
                            ? IcalinguaRoomId != 0 ? IcalinguaRoomId.ToString() : null
                            : ConversationType is AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate
                                ? WeComConversationId
                                : GroupId != 0 ? GroupId.ToString() : null;
            return GroupName | fallback ?? string.Empty;
        }
    }

    public string ListDisplayName => ListDisplayText.SingleLine(DisplayName, 48);

    public string ListLatestMessageText => ListDisplayText.SingleLine(LatestMessageText, 96);

    public string? AvatarUrl => ConversationType switch
    {
        AvaConversationType.Group => GroupId == 0 ? null : $"https://p.qlogo.cn/gh/{GroupId}/{GroupId}/640/",
        AvaConversationType.PCQQGroup => !PCQQHasInfo || GroupId == 0 ? null : $"https://p.qlogo.cn/gh/{GroupId}/{GroupId}/640/",
        AvaConversationType.AndroidMobileQQGroup => string.IsNullOrWhiteSpace(AndroidMobileQQPeerUin) ? null : $"https://p.qlogo.cn/gh/{AndroidMobileQQPeerUin}/{AndroidMobileQQPeerUin}/640/",
        AvaConversationType.Private or AvaConversationType.PCQQPrivate => PrivateUin == 0 ? null : $"http://q1.qlogo.cn/g?b=qq&nk={PrivateUin}&s=100",
        AvaConversationType.AndroidMobileQQPrivate => string.IsNullOrWhiteSpace(AndroidMobileQQPeerUin) ? null : $"http://q1.qlogo.cn/g?b=qq&nk={AndroidMobileQQPeerUin}&s=100",
        AvaConversationType.Icalingua => IcalinguaRoomId switch
        {
            < 0 => $"https://p.qlogo.cn/gh/{-IcalinguaRoomId}/{-IcalinguaRoomId}/0",
            > 0 => $"https://q1.qlogo.cn/g?b=qq&nk={IcalinguaRoomId}&s=140",
            _ => null,
        },
        AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate => WeComAvatarUrl,
        _ => null,
    };

    [ObservableProperty]
    public partial string? AvatarLocalPath { get; set; }

    /// <summary>Short time of the latest message for the list: 23:02, 昨天, 周三, 7月5日, 2023/7/5</summary>
    public string LatestMessageTimeText
    {
        get
        {
            if (LatestMessageTime <= 0)
                return string.Empty;

            var messageTime = DateTimeOffset.FromUnixTimeSeconds(LatestMessageTime).LocalDateTime;
            var today = DateTime.Now.Date;
            var days = (today - messageTime.Date).TotalDays;
            if (days < 1)
                return messageTime.ToString("HH:mm");
            if (days < 2)
                return "昨天";
            if (days < 7)
                return WeekdayNames[(int)messageTime.DayOfWeek];

            return messageTime.Year == today.Year
                ? $"{messageTime.Month}月{messageTime.Day}日"
                : $"{messageTime.Year}/{messageTime.Month}/{messageTime.Day}";
        }
    }

    /// <summary>最新一条消息的完整时间, 用于悬停提示</summary>
    public string LatestMessageFullTimeText => LatestMessageTime <= 0
        ? string.Empty
        : DateTimeOffset.FromUnixTimeSeconds(LatestMessageTime).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");

    private static readonly string[] WeekdayNames = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    /// <summary>一对一聊天 (Icalingua 里 id 为正数的 room 是私聊)</summary>
    public bool IsPrivateConversation => ConversationType switch
    {
        AvaConversationType.Private or AvaConversationType.PCQQPrivate or AvaConversationType.AndroidMobileQQPrivate or AvaConversationType.WeComPrivate => true,
        AvaConversationType.Icalingua => IcalinguaRoomId > 0,
        _ => false,
    };

    /// <summary>会话顶栏的第二行: 群号或对方号码</summary>
    public string HeaderSubtitle
    {
        get
        {
            var number = ConversationType switch
            {
                AvaConversationType.Group or AvaConversationType.PCQQGroup => GroupId != 0 ? GroupId.ToString() : null,
                AvaConversationType.Private or AvaConversationType.PCQQPrivate => PrivateUin != 0 ? PrivateUin.ToString() : PrivateUid,
                AvaConversationType.AndroidMobileQQGroup or AvaConversationType.AndroidMobileQQPrivate => AndroidMobileQQPeerUin,
                AvaConversationType.Icalingua => IcalinguaRoomId != 0 ? Math.Abs(IcalinguaRoomId).ToString() : null,
                _ => null,
            };
            if (ConversationType is AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate)
                return IsPrivateConversation ? "企业微信单聊" : "企业微信群聊";

            if (string.IsNullOrWhiteSpace(number))
                return IsPrivateConversation ? "私聊" : "群聊";

            return IsPrivateConversation ? $"QQ {number}" : $"群号 {number}";
        }
    }

    [ObservableProperty]
    public partial string? GroupName { get; set; }

    [ObservableProperty]
    public partial string LatestMessageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int LatestMessageTime { get; set; }

    partial void OnGroupIdChanged(uint value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
        OnPropertyChanged(nameof(AvatarUrl));
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnConversationTypeChanged(AvaConversationType value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
        OnPropertyChanged(nameof(AvatarUrl));
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnPrivateConversationIdChanged(long value)
    {
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnPrivateUinChanged(uint value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
        OnPropertyChanged(nameof(AvatarUrl));
    }

    partial void OnPrivateUidChanged(string? value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
    }

    partial void OnPCQQTableNameChanged(string? value)
    {
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnPCQQHasInfoChanged(bool value)
    {
        OnPropertyChanged(nameof(AvatarUrl));
    }

    partial void OnAndroidMobileQQTableNameChanged(string? value)
    {
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnAndroidMobileQQPeerUinChanged(string? value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
        OnPropertyChanged(nameof(AvatarUrl));
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnIcalinguaRoomIdChanged(long value)
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(IsPrivateConversation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
        OnPropertyChanged(nameof(AvatarUrl));
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnWeComRoomIdChanged(long value)
    {
        OnPropertyChanged(nameof(ConversationKey));
    }

    partial void OnWeComConversationIdChanged(string? value)
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
    }

    partial void OnWeComAvatarUrlChanged(string? value)
    {
        OnPropertyChanged(nameof(AvatarUrl));
    }

    partial void OnGroupNameChanged(string? value)
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ListDisplayName));
    }

    partial void OnLatestMessageTextChanged(string value)
    {
        OnPropertyChanged(nameof(ListLatestMessageText));
    }

    partial void OnLatestMessageTimeChanged(int value)
    {
        OnPropertyChanged(nameof(LatestMessageTimeText));
        OnPropertyChanged(nameof(LatestMessageFullTimeText));
    }
}

public enum AvaConversationType
{
    Group,
    Private,
    PCQQGroup,
    PCQQPrivate,
    AndroidMobileQQGroup,
    AndroidMobileQQPrivate,
    Icalingua,
    WeComGroup,
    WeComPrivate,
}
