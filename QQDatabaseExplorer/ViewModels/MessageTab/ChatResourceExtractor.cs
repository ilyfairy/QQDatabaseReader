using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseReader;
using QQDatabaseReader.Archives;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

/// <summary>扫描会话时先用数据库里的原始消息粗筛, 只有可能带这类资源的消息才生成显示用的消息</summary>
internal static class ChatResourceMessageMatcher
{
    /// <summary>这个平台的记录能不能区分表情包; 旧版 PCQQ 和旧版安卓 QQ 只有小黄脸, 表情包和图片存在一起</summary>
    public static bool SupportsStickers(AvaQQGroup conversation) =>
        !ConversationTypeClassifier.IsPCQQ(conversation) &&
        !ConversationTypeClassifier.IsAndroidMobileQQ(conversation);

    public static bool Matches(AvaQQGroup conversation, MessageRecord message, ChatResourceCategory category)
    {
        if (!MessageContentKindMatcher.Matches(conversation, message, [ToContentKind(category)]))
            return false;

        // QQNT 的 "表情" 也包括文字里的小黄脸, 资源页只要表情包
        if (category == ChatResourceCategory.Sticker && IsQqNt(conversation))
            return message.SubMessageType == SubMessageType.Sticker || HasMarketFace(message);

        return true;
    }

    private static MessageContentKind ToContentKind(ChatResourceCategory category) => category switch
    {
        ChatResourceCategory.Sticker => MessageContentKind.Sticker,
        ChatResourceCategory.Video => MessageContentKind.Video,
        ChatResourceCategory.File => MessageContentKind.File,
        _ => MessageContentKind.Image,
    };

    public static bool IsQqNt(AvaQQGroup conversation) =>
        !ConversationTypeClassifier.IsPCQQ(conversation) &&
        !ConversationTypeClassifier.IsAndroidMobileQQ(conversation) &&
        !ConversationTypeClassifier.IsIcalingua(conversation) &&
        !ConversationTypeClassifier.IsWeCom(conversation);

    private static bool HasMarketFace(MessageRecord message) =>
        QqNtMessageContentParser.TryParse(message.Content)?.Segments.Any(static segment => segment.IsMarketFace) == true;
}

/// <summary>从显示用的消息里取出某一类资源, 并检查本地文件是否还在</summary>
internal static class ChatResourceExtractor
{
    public static IEnumerable<ChatResourceItem> Extract(AvaQQMessage message, ChatResourceCategory category)
    {
        var time = message.MessageTime > 0
            ? DateTimeOffset.FromUnixTimeSeconds(message.MessageTime).LocalDateTime
            : DateTime.MinValue;

        foreach (var segment in message.Segments)
        {
            var item = category switch
            {
                ChatResourceCategory.Image when segment.Type == AvaQQMessageSegmentType.Image && !segment.IsSticker =>
                    CreateImage(message, segment, category, time),
                ChatResourceCategory.Sticker when segment.Type == AvaQQMessageSegmentType.Image && segment.IsSticker =>
                    CreateImage(message, segment, category, time),
                ChatResourceCategory.Video when segment.Type == AvaQQMessageSegmentType.Video =>
                    CreateVideo(message, segment, time),
                ChatResourceCategory.File when segment.Type == AvaQQMessageSegmentType.File =>
                    CreateFile(message, segment, time),
                _ => null,
            };
            if (item is not null)
                yield return item;
        }
    }

    private static ChatResourceItem CreateImage(AvaQQMessage message, AvaQQMessageSegment segment, ChatResourceCategory category, DateTime time)
    {
        var path = segment.ImageLocalPath;
        var available = segment.IsImageAvailable && Exists(path);
        return new ChatResourceItem
        {
            Category = category,
            Message = message,
            Segment = segment,
            LocalPath = path,
            PreviewPath = available ? path : null,
            IsAvailable = available,
            IsGif = available && IsGif(path!),
            Name = string.IsNullOrWhiteSpace(path) ? segment.DisplayText : Path.GetFileName(path),
            Time = time,
            DedupKey = CreatePathKey(path),
        };
    }

    private static ChatResourceItem CreateVideo(AvaQQMessage message, AvaQQMessageSegment segment, DateTime time)
    {
        var path = segment.VideoLocalPath;
        var available = segment.IsVideoAvailable && Exists(path);
        // 视频本身缺失时不显示封面, 格子里写 "视频缺失", 不然看起来和能播放的一样
        var cover = available && segment.IsVideoCoverAvailable && Exists(segment.VideoCoverLocalPath) ? segment.VideoCoverLocalPath : null;
        var name = FirstNonEmpty(segment.VideoFileName, Path.GetFileName(path), "视频");
        return new ChatResourceItem
        {
            Category = ChatResourceCategory.Video,
            Message = message,
            Segment = segment,
            LocalPath = path,
            PreviewPath = cover,
            IsAvailable = available,
            Name = name,
            Time = time,
            DedupKey = CreateNameKey(segment.VideoFileName) ?? CreatePathKey(path),
        };
    }

    /// <summary>
    /// QQNT 群文件: 文件名和大小在原始消息的文件元素里. 电脑版 QQ 默认把收到的文件存在 nt_data/File 下,
    /// 在那里找同名文件; 改过下载目录或没下载过的文件算缺失
    /// </summary>
    public static IEnumerable<ChatResourceItem> ExtractQqNtFiles(AvaQQMessage message, MessageRecord record, string? ntDataPath)
    {
        if (QqNtMessageContentParser.TryParse(record.Content) is not { } content)
            yield break;

        var time = message.MessageTime > 0
            ? DateTimeOffset.FromUnixTimeSeconds(message.MessageTime).LocalDateTime
            : DateTime.MinValue;
        foreach (var segment in content.Segments)
        {
            if (segment.Type != MessageSegmentType.File || string.IsNullOrWhiteSpace(segment.ImageFileName))
                continue;

            var name = segment.ImageFileName;
            string? path = null;
            // 文件名来自消息内容, 只接受不带目录的名字
            if (!string.IsNullOrWhiteSpace(ntDataPath) && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
                path = Path.Combine(ntDataPath, "File", name);

            var available = path is not null && File.Exists(path);
            var fileSegment = AvaQQMessageSegment.CreateFile(available ? path : null, name, segment.MediaFileSize, available);
            yield return CreateFile(message, fileSegment, time);
        }
    }

    private static ChatResourceItem CreateFile(AvaQQMessage message, AvaQQMessageSegment segment, DateTime time)
    {
        var path = segment.FileLocalPath;
        var available = segment.IsFileAvailable && Exists(path);
        var name = FirstNonEmpty(segment.FileName, Path.GetFileName(path), segment.DisplayText);
        return new ChatResourceItem
        {
            Category = ChatResourceCategory.File,
            Message = message,
            Segment = segment,
            LocalPath = path,
            IsAvailable = available,
            Name = name,
            Size = segment.FileSize ?? (available ? TryGetSize(path!) : null),
            Time = time,
            // 同名同大小的文件当作同一个
            DedupKey = $"f:{name.ToLowerInvariant()}:{segment.FileSize}",
        };
    }

    /// <summary>
    /// QQ 的图片和视频按内容的 MD5 命名, 同一张图在不同月份的目录里也是同一个名字 (缩略图带 _0 等后缀),
    /// 用名字开头的十六进制串去重; 不是这种名字时按完整路径
    /// </summary>
    private static string? CreatePathKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return CreateNameKey(Path.GetFileName(path)) ?? "p:" + Path.GetFullPath(path).ToLowerInvariant();
    }

    private static string? CreateNameKey(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var hexLength = 0;
        while (hexLength < fileName.Length && Uri.IsHexDigit(fileName[hexLength]))
            hexLength++;

        return hexLength >= 16 ? "h:" + fileName[..hexLength].ToLowerInvariant() : null;
    }

    private static bool Exists(string? path) => !string.IsNullOrWhiteSpace(path) && ArchiveFile.Exists(path);

    private static bool IsGif(string path)
    {
        try
        {
            return LocalImageFile.IsGifImage(path) || LocalImageFile.IsMarketFaceEncodedGifImage(path);
        }
        catch
        {
            return false;
        }
    }

    private static long? TryGetSize(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : null;
        }
        catch
        {
            return null;
        }
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
}
