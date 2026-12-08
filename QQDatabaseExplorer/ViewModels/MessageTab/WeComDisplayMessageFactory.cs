using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using WeComDatabase.Core;
using WeComDatabase.Core.Models;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

/// <summary>把企业微信消息的各段内容转换成显示段落；附件按需在本账号的缓存目录中查找。</summary>
internal sealed class WeComDisplayMessageFactory(
    Func<bool> alwaysShowMessageTime,
    Func<bool> highlightMentions,
    Func<long, WeComMessageReader?> findDatabase,
    Func<string?, bool> canPlayVoice,
    Func<string?, int?> getVoiceDurationMilliseconds)
{
    private const int StickerMaxSize = 180;
    private static readonly Regex FaceToken = new(@"\[[^\[\]\r\n]{1,24}\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp"];

    public AvaQQMessage Create(MessageRecord item, AvaQQGroup conversation)
    {
        var message = WeComMessagePayload.FromContent(item.Content);
        var reader = findDatabase(conversation.WeComRoomId);
        var segments = message is null ? [] : CreateSegments(message.Parts, reader);
        if (!MessageTextSegmentBuilder.HasDisplayContent(segments))
            segments = [AvaQQMessageSegment.CreateUnsupportedText(message?.PreviewText is { Length: > 0 } preview ? preview : "[企业微信消息]")];

        return new AvaQQMessage
        {
            MessageId = item.MessageId,
            MessageRandom = item.MessageRandom,
            MessageSeq = item.MessageSeq,
            ConversationType = conversation.ConversationType,
            ConversationKey = conversation.ConversationKey,
            PeerUid = conversation.WeComConversationId,
            DisplayText = MessageTextSegmentBuilder.CreateDisplayText(segments),
            Segments = segments,
            Reply = message?.Reply is { } reply ? CreateReply(reply) : null,
            ForwardedMessages = message is null ? [] : CreateForwardedMessages(message.Parts, reader),
            IsSystemHint = message?.IsSystem == true,
            IsOwnMessage = item.IsOwn && message?.IsSystem != true,
            Name = item.SendMemberName ?? string.Empty,
            MessageTime = item.MessageTime,
            SenderId = item.SenderId,
            CachedAvatarUrl = message?.SenderAvatarUrl,
            ProtobufContent = null,
            RawData = item.CreateRawData("WeCom"),
            IsHoverTimeVisible = alwaysShowMessageTime(),
            HighlightMentions = highlightMentions(),
        };
    }

    private List<AvaQQMessageSegment> CreateSegments(IEnumerable<WeComMessagePart> parts, WeComMessageReader? reader)
    {
        var segments = new List<AvaQQMessageSegment>();
        foreach (var part in parts)
        {
            switch (part.Kind)
            {
                case WeComPartKind.Text:
                    AddText(segments, part.Text);
                    break;
                case WeComPartKind.Mention:
                    segments.Add(AvaQQMessageSegment.CreateText(part.Text, isMention: true, mentionUid: part.MentionUserId.ToString()));
                    break;
                case WeComPartKind.Image or WeComPartKind.Sticker when part.Attachment is { } image:
                    segments.Add(CreateImage(image, reader, part.Kind == WeComPartKind.Sticker));
                    break;
                case WeComPartKind.Video when part.Attachment is { } video:
                    segments.Add(CreateVideo(video, reader));
                    break;
                case WeComPartKind.Voice when part.Attachment is { } voice:
                    var voicePath = reader?.ResolveAttachment(voice);
                    var playable = canPlayVoice(voicePath);
                    segments.Add(AvaQQMessageSegment.CreateVoice(voicePath, voice.Name, getVoiceDurationMilliseconds(voicePath) ?? voice.Duration * 1000, playable));
                    if (part.Text is { Length: > 0 } transcript && transcript != voice.Name)
                        segments.Add(AvaQQMessageSegment.CreateText("\n" + transcript));
                    break;
                case WeComPartKind.File when part.Attachment is { } file:
                    var filePath = reader?.ResolveAttachment(file);
                    segments.Add(AvaQQMessageSegment.CreateFile(filePath, file.Name, file.Size > 0 ? file.Size : null, filePath is not null));
                    break;
                case WeComPartKind.Card when part.Card is { } card:
                    segments.Add(card.IsContact
                        ? AvaQQMessageSegment.CreateSharedContact(new SharedContactCard(SharedContactCardKind.Friend, card.Title, card.Description ?? string.Empty,
                            "企业微信名片", card.IconUrl, card.Url, string.Empty))
                        : AvaQQMessageSegment.CreateMiniApp(new MiniAppCard(MiniAppCardKind.Generic, card.Kind, card.Title, card.Description,
                            HttpUrl(card.IconUrl), null, HttpUrl(card.Url), string.Empty)));
                    break;
                case WeComPartKind.Forward when part.Forward is { } forward:
                    segments.Add(AvaQQMessageSegment.CreateForwardedMessage(CreateForwardedCard(forward)));
                    break;
                default:
                    AddText(segments, part.Text);
                    break;
            }
        }
        return segments;
    }

    private AvaQQMessageSegment CreateImage(WeComAttachment image, WeComMessageReader? reader, bool sticker)
    {
        var path = reader?.ResolveAttachment(image);
        var segment = path is null
            ? AvaQQMessageSegment.CreateBrokenImage(image.Width, image.Height, sticker ? "[表情]" : "[图片文件未找到]",
                sticker ? StickerMaxSize : null, sticker ? StickerMaxSize : null)
            : CreateLocalImage(path, image, sticker);
        segment.IsSticker = sticker;
        return segment;
    }

    private static AvaQQMessageSegment CreateLocalImage(string path, WeComAttachment image, bool sticker)
    {
        var size = LocalImageFile.TryGetImageSize(path);
        return AvaQQMessageSegment.CreateImage(path, size?.Width ?? image.Width, size?.Height ?? image.Height, sticker ? "[表情]" : "[图片]",
            sticker ? StickerMaxSize : null, sticker ? StickerMaxSize : null);
    }

    /// <summary>视频的本地路径里可能同时有视频文件和缓存的封面图，分开查找。</summary>
    private static AvaQQMessageSegment CreateVideo(WeComAttachment video, WeComMessageReader? reader)
    {
        var covers = video.Paths.Where(IsImage).ToArray();
        var videoPath = reader?.ResolveAttachment(video with { Paths = video.Paths.Where(path => !IsImage(path)).ToArray() });
        var coverPath = covers.FirstOrDefault(File.Exists);
        return AvaQQMessageSegment.CreateVideo(videoPath, coverPath, video.Name, coverPath is null ? null : Path.GetFileName(coverPath),
            video.Width, video.Height, video.Duration * 1000, videoPath is not null, coverPath is not null);
    }

    private static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string? HttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? url : null;

    private static AvaReplyMessage CreateReply(WeComReply reply)
    {
        var segments = new List<AvaQQMessageSegment>();
        AddText(segments, reply.PreviewText);
        return new AvaReplyMessage
        {
            MessageId = reply.RowId ?? 0,
            MessageRandom = reply.RowId ?? 0,
            MessageSeq = reply.SendTime,
            SenderName = reply.SenderName,
            MessageTime = MessageConversationTime.ClampUnixTime(reply.SendTime),
            Segments = segments,
            PreviewText = reply.PreviewText,
        };
    }

    private IReadOnlyList<AvaQQMessage> CreateForwardedMessages(IEnumerable<WeComMessagePart> parts, WeComMessageReader? reader) =>
        parts.Where(static part => part.Kind == WeComPartKind.Forward).Select(static part => part.Forward).OfType<WeComForward>()
            .SelectMany(forward => forward.Items).Select(item => CreateForwardedMessage(item, reader)).ToArray();

    private AvaQQMessage CreateForwardedMessage(WeComForwardItem item, WeComMessageReader? reader)
    {
        var segments = CreateSegments(item.Parts, reader);
        if (!MessageTextSegmentBuilder.HasDisplayContent(segments))
            segments = [AvaQQMessageSegment.CreateUnsupportedText("[消息]")];
        return new AvaQQMessage
        {
            Name = item.SenderName,
            CachedAvatarUrl = item.AvatarUrl,
            MessageTime = MessageConversationTime.ClampUnixTime(item.SendTime),
            Segments = segments,
            ForwardedMessages = CreateForwardedMessages(item.Parts, reader),
            DisplayText = MessageTextSegmentBuilder.CreateDisplayText(segments),
            IsHoverTimeVisible = true,
            HighlightMentions = highlightMentions(),
        };
    }

    private static ForwardedMessageCard CreateForwardedCard(WeComForward forward)
    {
        var lines = forward.Items.Take(3).Select(static item => $"{item.SenderName}: {Preview(item.Parts)}").ToArray();
        return new ForwardedMessageCard(forward.Title, $"查看{forward.Items.Count}条转发消息", lines, null, null, null, forward.Items.Count, string.Empty);
    }

    private static string Preview(IEnumerable<WeComMessagePart> parts) => string.Concat(parts.Select(static part => part.Kind switch
    {
        WeComPartKind.Text or WeComPartKind.Mention => part.Text,
        WeComPartKind.Image => "[图片]",
        WeComPartKind.Sticker => "[表情]",
        WeComPartKind.Video => "[视频]",
        WeComPartKind.Voice => "[语音]",
        WeComPartKind.File => $"[文件] {part.Text}",
        WeComPartKind.Card => $"[{part.Card?.Kind}] {part.Text}",
        WeComPartKind.Forward => "[聊天记录]",
        _ => string.Empty,
    })).ReplaceLineEndings(" ").Trim();

    /// <summary>文字：链接可点击，“[微笑]” 等企业微信表情显示为图片。</summary>
    private static void AddText(List<AvaQQMessageSegment> segments, string text)
    {
        foreach (var part in MessageTextSegmentBuilder.CreateTextSegments(text))
        {
            if (part.LinkUrl is not null)
            {
                segments.Add(part);
                continue;
            }
            var plain = part.Text ?? string.Empty;
            var position = 0;
            foreach (Match match in FaceToken.Matches(plain))
            {
                if (WeComFaceCatalog.GetAssetPath(match.Value) is not { } asset)
                    continue;
                if (match.Index > position)
                    segments.Add(AvaQQMessageSegment.CreateText(plain[position..match.Index]));
                // 复用 QQ 表情的内联图片绘制；企业微信表情没有 QQ 表情编号。
                segments.Add(new AvaQQMessageSegment
                {
                    Type = AvaQQMessageSegmentType.QQFace,
                    FaceName = match.Value[1..^1],
                    FaceAssetPath = asset,
                });
                position = match.Index + match.Length;
            }
            if (position < plain.Length)
                segments.Add(AvaQQMessageSegment.CreateText(plain[position..]));
        }
    }
}
