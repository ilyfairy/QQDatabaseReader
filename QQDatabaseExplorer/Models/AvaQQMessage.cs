using System;
using System.Collections.Generic;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace QQDatabaseExplorer.Models;

public partial class AvaQQMessage : ObservableObject
{
    private byte[]? _protobufContent;
    private string? _protobufBase64;
    private bool _highlightMentions;

    public string DisplayText { get; set; } = string.Empty;
    public IReadOnlyList<AvaQQMessageSegment> Segments { get; set; } = [];
    public IReadOnlyList<AvaQQMessage> ForwardedMessages { get; set; } = [];
    public AvaReplyMessage? Reply { get; set; }
    public int MessageTime { get; set; }
    public long MessageId { get; set; }
    public long MessageRandom { get; set; }
    public long MessageSeq { get; set; }
    public long PCQQMessageSeq { get; set; }
    public uint SenderId { get; set; }
    public uint GroupId { get; set; }
    public AvaConversationType ConversationType { get; set; } = AvaConversationType.Group;
    public string ConversationKey { get; set; } = string.Empty;
    public long PrivateConversationId { get; set; }
    public uint PrivateUin { get; set; }
    public string? PeerUid { get; set; }
    public string? CachedAvatarLocalPath { get; set; }
    public string? CachedAvatarUrl { get; set; }
    public bool IsRecalledMessage { get; set; }
    public bool IsSystemHint { get; set; }
    public string SystemHintSourceName { get; set; } = string.Empty;
    public string SystemHintSourceUin { get; set; } = string.Empty;
    public bool SystemHintSourceIsUser { get; set; } = true;
    public string SystemHintTargetName { get; set; } = string.Empty;
    public string SystemHintTargetUin { get; set; } = string.Empty;
    public bool SystemHintTargetIsUser { get; set; }
    public string SystemHintAction { get; set; } = string.Empty;
    public string SystemHintSuffix { get; set; } = string.Empty;
    public string? SystemHintActionImageUrl { get; set; }
    public long SystemHintTargetMessageSeq { get; set; }
    public int SystemHintFaceId { get; set; }
    public string? SystemHintFaceAssetPath { get; set; }
    public IReadOnlyList<AvaMessageReaction> Reactions { get; set; } = [];
    public AvaRawMessageData? RawData { get; set; }

    public bool HighlightMentions
    {
        get => _highlightMentions;
        set
        {
            if (SetProperty(ref _highlightMentions, value))
            {
                ApplyMentionHighlight(value);
            }
        }
    }

    public byte[]? ProtobufContent
    {
        get => _protobufContent;
        set
        {
            if (SetProperty(ref _protobufContent, value))
            {
                _protobufBase64 = null;
                OnPropertyChanged(nameof(ProtobufBase64));
            }
        }
    }

    public string? ProtobufBase64 => ProtobufContent is null
        ? null
        : _protobufBase64 ??= Convert.ToBase64String(ProtobufContent);

    public string? AvatarUrl => !string.IsNullOrWhiteSpace(CachedAvatarUrl)
        ? CachedAvatarUrl
        : SenderId == 0
            ? null
            : $"http://q1.qlogo.cn/g?b=qq&nk={SenderId}&s=100";

    public string? AvatarLocalPath => CachedAvatarLocalPath;

    public bool IsForwardedCardOnly =>
        Segments.Count == 1 && Segments[0].Type == AvaQQMessageSegmentType.ForwardedMessage;

    public bool IsCardOnly =>
        Segments.Count == 1 &&
        Segments[0].Type is AvaQQMessageSegmentType.ForwardedMessage
            or AvaQQMessageSegmentType.SharedContact
            or AvaQQMessageSegmentType.MiniApp
            or AvaQQMessageSegmentType.File;

    public bool IsImageOnly =>
        Segments.Count == 1 && Segments[0].Type == AvaQQMessageSegmentType.Image;

    /// <summary>只有一张卡片或图片时不画气泡, 除非有引用需要气泡</summary>
    public bool IsBubbleless => (IsCardOnly || IsImageOnly) && !HasReply;

    public bool IsVoiceOnly =>
        Segments.Count == 1 && Segments[0].Type == AvaQQMessageSegmentType.Voice;

    public bool IsVideoOnly =>
        Segments.Count == 1 && Segments[0].Type == AvaQQMessageSegmentType.Video;

    public bool HasReply => Reply is not null;

    public bool CanSelect => !IsSystemHint;

    public bool IsNormalMessage => !IsSystemHint;

    public bool HasSystemHintActionImage => !string.IsNullOrWhiteSpace(SystemHintActionImageUrl);

    public bool HasSystemHintAction => !string.IsNullOrWhiteSpace(SystemHintAction);

    public bool HasSystemHintUserSourceName => !string.IsNullOrWhiteSpace(SystemHintSourceName) && SystemHintSourceIsUser;

    public bool HasSystemHintSourceQqId => !string.IsNullOrWhiteSpace(SystemHintSourceUin);

    public bool HasSystemHintResolvedSourceName => !string.IsNullOrWhiteSpace(SystemHintSourceName) && HasSystemHintSourceQqId;

    public bool HasSystemHintPlainSourceName => !string.IsNullOrWhiteSpace(SystemHintSourceName) && !SystemHintSourceIsUser && !HasSystemHintSourceQqId;

    public bool HasSystemHintTargetName => !string.IsNullOrWhiteSpace(SystemHintTargetName);

    public bool HasSystemHintUserTargetName => HasSystemHintTargetName && SystemHintTargetIsUser;

    public bool HasSystemHintPlainTargetName => HasSystemHintTargetName && !SystemHintTargetIsUser;

    public bool HasSystemHintSuffix => !string.IsNullOrWhiteSpace(SystemHintSuffix);

    public bool HasSystemHintFace => !string.IsNullOrWhiteSpace(SystemHintFaceAssetPath);

    public bool HasStructuredSystemHint =>
        HasSystemHintUserSourceName ||
        HasSystemHintPlainSourceName ||
        HasSystemHintActionImage ||
        HasSystemHintAction ||
        HasSystemHintTargetName ||
        HasSystemHintFace ||
        HasSystemHintSuffix;

    public bool HasUnstructuredSystemHint => IsSystemHint && !HasStructuredSystemHint;

    public bool CanJumpToSystemHintTarget => SystemHintTargetMessageSeq > 0;

    public bool HasReactions => Reactions.Count > 0;

    public double MessageMinHeight => IsSystemHint ? 28 : 42;

    public Thickness MessageContentPadding => IsBubbleless
        ? new Thickness(0)
        : IsCardOnly || IsImageOnly
            ? new Thickness(6)
        : IsVideoOnly
            ? new Thickness(4)
        : IsVoiceOnly
            ? new Thickness(10, 6, 14, 6)
            : new Thickness(14, 9);

    /// <summary>气泡旁显示的时刻; 日期由日期标签显示</summary>
    public string ShortTimeText => MessageTime <= 0
        ? string.Empty
        : DateTimeOffset.FromUnixTimeSeconds(MessageTime).LocalDateTime.ToString("HH:mm");

    public string HoverTimeText
    {
        get
        {
            if (MessageTime <= 0)
                return string.Empty;

            var messageTime = DateTimeOffset.FromUnixTimeSeconds(MessageTime).LocalDateTime;
            var now = DateTime.Now;
            return messageTime.Year == now.Year
                ? messageTime.ToString("MM-dd HH:mm:ss")
                : messageTime.ToString("yyyy-MM-dd HH:mm:ss");
        }
    }

    [ObservableProperty]
    public partial bool IsHoverTimeVisible { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsJumpHighlightVisible { get; set; }

    /// <summary>由数据库所属账号发送; 靠右显示, 用主色</summary>
    public bool IsOwnMessage { get; set; }

    public bool IsOtherMessage => !IsOwnMessage;

    public Avalonia.Controls.Dock BubbleDock => IsOwnMessage ? Avalonia.Controls.Dock.Right : Avalonia.Controls.Dock.Left;

    public Avalonia.Layout.HorizontalAlignment BubbleAlignment =>
        IsOwnMessage ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left;

    /// <summary>与不久前的上一条消息发送人相同: 不再重复显示头像和名字</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSenderHeader), nameof(ShowAvatar), nameof(BubbleCornerRadius), nameof(RowMargin))]
    public partial bool IsContinuation { get; set; }

    /// <summary>下一条消息和它是同一组 (见 <see cref="IsContinuation"/>): 气泡和下一条衔接</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BubbleCornerRadius))]
    public partial bool HasContinuationAfter { get; set; }

    /// <summary>已加载列表中某天的第一条消息: 上方显示日期标签</summary>
    [ObservableProperty]
    public partial bool ShowDateSeparator { get; set; }

    [ObservableProperty]
    public partial string DateSeparatorText { get; set; } = string.Empty;

    public bool ShowSenderHeader => IsNormalMessage && !IsOwnMessage && (!IsContinuation || IsRecalledMessage);

    public bool ShowAvatar => IsNormalMessage && !IsOwnMessage && !IsContinuation;

    /// <summary>
    /// 头像一侧 (自己的消息为右侧) 的上角总是小圆角; 下角在同组还有下一条时也用小圆角, 和下一条衔接,
    /// 组里最后一条用大圆角. 另一侧都是大圆角
    /// </summary>
    public CornerRadius BubbleCornerRadius
    {
        get
        {
            const double small = 6;
            const double large = 20;
            var bottom = HasContinuationAfter ? small : large;
            return IsOwnMessage
                ? new CornerRadius(large, small, bottom, large)
                : new CornerRadius(small, large, large, bottom);
        }
    }

    public Thickness RowMargin => IsSystemHint
        ? new Thickness(0, 6)
        : IsContinuation ? new Thickness(0, 2, 0, 0) : new Thickness(0, 10, 0, 0);

    public void ApplyMentionHighlight(bool highlight)
    {
        foreach (var segment in Segments)
        {
            if (segment.Type != AvaQQMessageSegmentType.Text || !segment.IsMention)
                continue;

            segment.Tone = highlight ? AvaQQMessageSegmentTone.Mention : AvaQQMessageSegmentTone.Normal;
        }

        OnPropertyChanged(nameof(Segments));
    }
}
