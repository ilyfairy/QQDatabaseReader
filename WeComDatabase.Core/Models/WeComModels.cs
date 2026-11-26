using System.Text.Json.Serialization;

namespace WeComDatabase.Core.Models;

/// <summary>一个企业微信会话。RoomId 是由账号和会话编号算出的稳定数字编号，ConversationId 是原始编号 (S:/R:/...)。</summary>
public sealed record WeComConversation(
    long RoomId,
    string ConversationId,
    string DisplayName,
    bool IsGroup,
    long LatestMessageTime,
    string LatestMessageText,
    string AvatarUrl);

/// <summary>消息定位：按发送时间、再按行号排序。</summary>
public readonly record struct WeComMessageCursor(long SendTime, long RowId);

public sealed record WeComMessage(
    long RowId,
    long RoomId,
    long SenderId,
    string SenderName,
    string SenderAvatarUrl,
    int ContentType,
    long SendTime,
    bool IsSystem,
    IReadOnlyList<WeComMessagePart> Parts,
    WeComReply? Reply,
    string PreviewText)
{
    [JsonIgnore]
    public WeComMessageCursor Cursor => new(SendTime, RowId);
}

public enum WeComPartKind
{
    Text,
    Mention,
    Image,
    Video,
    Voice,
    File,
    Sticker,
    Card,
    Forward,
}

/// <summary>
/// 消息中的一段内容，按原顺序排列。文本里的 “[微笑]” 等表情保持原文，由显示层替换成图片。
/// </summary>
public sealed record WeComMessagePart(WeComPartKind Kind, string Text = "")
{
    /// <summary>@成员的用户编号。</summary>
    public long MentionUserId { get; init; }
    public WeComAttachment? Attachment { get; init; }
    public WeComCard? Card { get; init; }
    public WeComForward? Forward { get; init; }
}

/// <summary>
/// 图片、视频、语音、文件和表情。References 是缓存映射库里的键 (文件编号、md5 或表情地址)，
/// Paths 是消息里记录的本地路径；用 <see cref="WeComMessageReader.ResolveAttachment"/> 找到实际文件。
/// </summary>
public sealed record WeComAttachment(
    string Name,
    long Size,
    IReadOnlyList<string> References,
    IReadOnlyList<string> Paths)
{
    public int? Width { get; init; }
    public int? Height { get; init; }
    /// <summary>语音、视频时长，秒。</summary>
    public int? Duration { get; init; }
    /// <summary>外部联系人消息和表情的网络地址。</summary>
    public string? Url { get; init; }
}

/// <summary>链接、文档、位置、名片、通知等卡片；Kind 是给用户看的类别名，例如 “链接”。</summary>
public sealed record WeComCard(string Kind, string Title, string? Description = null, string? Url = null, string? IconUrl = null)
{
    public bool IsContact { get; init; }
}

/// <summary>合并转发的聊天记录，条目可以继续嵌套聊天记录。</summary>
public sealed record WeComForward(string Title, IReadOnlyList<WeComForwardItem> Items);

public sealed record WeComForwardItem(string SenderName, string? AvatarUrl, long SendTime, IReadOnlyList<WeComMessagePart> Parts);

/// <summary>被引用的消息；目标不在库里时 RowId 为 null，只显示引用时保存的内容。</summary>
public sealed record WeComReply(long? RowId, string SenderName, long SendTime, string PreviewText);

public sealed record WeComSender(long SenderId, string DisplayName, string AvatarUrl);

public sealed record WeComMessageDate(long DayStartTime, int MessageCount);

public sealed record WeComMessageFilter(
    long? StartTime,
    long? EndTimeExclusive,
    IReadOnlyList<long> DayStartTimes,
    IReadOnlyList<long> SenderIds)
{
    public static WeComMessageFilter Empty { get; } = new(null, null, [], []);
}

/// <summary>一页搜索结果。NextCursor 为 null 表示已经搜完。</summary>
public sealed record WeComSearchPage(IReadOnlyList<WeComMessage> Messages, WeComMessageCursor? NextCursor);
