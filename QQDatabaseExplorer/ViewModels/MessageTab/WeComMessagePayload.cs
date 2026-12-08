using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using QQDatabaseExplorer.Models;
using QQDatabaseReader.Database;
using WeComDatabase.Core;
using WeComDatabase.Core.Models;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

// 发布时开启了裁剪，反射序列化不可用，消息载荷用源生成器序列化。
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WeComMessage))]
internal sealed partial class WeComMessageJsonContext : JsonSerializerContext;

/// <summary>企业微信消息在 MessageRecord.Content 中按 JSON 保存，显示、筛选和导出时再读出。</summary>
internal static class WeComMessagePayload
{
    public static byte[] ToContentBytes(WeComMessage message) =>
        JsonSerializer.SerializeToUtf8Bytes(message, WeComMessageJsonContext.Default.WeComMessage);

    public static WeComMessage? FromContent(byte[]? content)
    {
        if (content is not { Length: > 0 })
            return null;
        try
        {
            return JsonSerializer.Deserialize(content, WeComMessageJsonContext.Default.WeComMessage);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>本人: 原始 sender_id 是当前账号的用户编号 (SenderId 存的是映射后的 32 位编号, 不能拿来比较); 系统消息不算</summary>
    public static MessageRecord ToMessageRecord(WeComMessage message, AvaQQGroup conversation, WeComMessageReader reader) => new(
        message.RowId,
        message.RowId,
        message.SendTime,
        MessageType.Text,
        SubMessageType.Text,
        0,
        message.SenderId.ToString(),
        conversation.WeComConversationId ?? string.Empty,
        0,
        0,
        0,
        MessageConversationTime.ClampUnixTime(message.SendTime),
        message.SenderName,
        message.SenderName,
        ToContentBytes(message),
        null,
        null,
        0,
        reader.SenderKey(message.SenderId))
    {
        IsOwn = !message.IsSystem && message.SenderId != 0 && message.SenderId == reader.CurrentUserId,
    };

    /// <summary>消息内筛选用的文字：正文、@成员、文件名、卡片和聊天记录内容。</summary>
    public static string CreateSearchText(WeComMessage message)
    {
        var text = new StringBuilder();
        Append(text, message.Parts);
        return text.ToString();

        static void Append(StringBuilder text, System.Collections.Generic.IEnumerable<WeComMessagePart> parts)
        {
            foreach (var part in parts)
            {
                text.Append(part.Text).Append(' ');
                if (part.Card is { } card)
                    text.Append(card.Description).Append(' ');
                if (part.Forward is { } forward)
                    foreach (var item in forward.Items)
                        Append(text, item.Parts);
            }
        }
    }

    public static void AddContentKinds(System.Collections.Generic.HashSet<MessageContentKind> kinds, WeComMessage message)
    {
        if (message.IsSystem)
        {
            kinds.Add(MessageContentKind.System);
            return;
        }
        foreach (var part in message.Parts)
        {
            switch (part.Kind)
            {
                case WeComPartKind.Text or WeComPartKind.Mention when !string.IsNullOrWhiteSpace(part.Text):
                    kinds.Add(MessageContentKind.Text);
                    if (part.Text.Contains("://"))
                        kinds.Add(MessageContentKind.Link);
                    break;
                case WeComPartKind.Image:
                    kinds.Add(MessageContentKind.Image);
                    break;
                case WeComPartKind.Video:
                    kinds.Add(MessageContentKind.Video);
                    break;
                case WeComPartKind.Voice:
                    kinds.Add(MessageContentKind.Voice);
                    break;
                case WeComPartKind.File:
                    kinds.Add(MessageContentKind.File);
                    break;
                case WeComPartKind.Sticker:
                    kinds.Add(MessageContentKind.Sticker);
                    break;
                case WeComPartKind.Card or WeComPartKind.Forward:
                    kinds.Add(MessageContentKind.Card);
                    break;
            }
        }
        if (kinds.Count == 0 && message.Parts.Any())
            kinds.Add(MessageContentKind.Other);
    }
}
