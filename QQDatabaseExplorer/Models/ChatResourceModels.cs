using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using MaterialSymbols;

namespace QQDatabaseExplorer.Models;

/// <summary>聊天资源的分类, 和资源页顶部的标签一一对应</summary>
public enum ChatResourceCategory
{
    Image,
    Sticker,
    Video,
    File,
}

/// <summary>资源页的日期范围</summary>
public enum ChatResourceDatePreset
{
    All,
    Today,
    Yesterday,
    Custom,
}

/// <summary>会话里的一个图片, 表情, 视频或文件, 指向它所在的消息</summary>
public sealed class ChatResourceItem
{
    public required ChatResourceCategory Category { get; init; }

    public required AvaQQMessage Message { get; init; }

    public required AvaQQMessageSegment Segment { get; init; }

    /// <summary>资源本身的本地路径 (图片, 视频或文件)</summary>
    public string? LocalPath { get; init; }

    /// <summary>缩略图来源: 图片本身或视频封面; 没有可显示的图时为 null</summary>
    public string? PreviewPath { get; init; }

    /// <summary>本地文件存在, 可以打开</summary>
    public bool IsAvailable { get; init; }

    public bool IsGif { get; init; }

    public string Name { get; init; } = string.Empty;

    public long? Size { get; init; }

    public DateTime Time { get; init; }

    /// <summary>去重用的键: 同一个文件在会话里多次出现时相同; 为 null 时不参与去重</summary>
    public string? DedupKey { get; init; }

    public bool IsVideo => Category == ChatResourceCategory.Video;

    public bool HasPreview => PreviewPath is not null;

    /// <summary>格子右下角的标记: 动图写 GIF, 视频写时长</summary>
    public string? Badge => Category switch
    {
        ChatResourceCategory.Video when Segment.VideoDurationMilliseconds is > 0 =>
            FormatDuration(Segment.VideoDurationMilliseconds.Value),
        ChatResourceCategory.Image or ChatResourceCategory.Sticker when IsGif => "GIF",
        _ => null,
    };

    public bool HasBadge => Badge is not null;

    /// <summary>没有缩略图时格子里的说明</summary>
    public string PlaceholderText => !IsAvailable
        ? Category switch
        {
            ChatResourceCategory.Video => "视频缺失",
            ChatResourceCategory.Sticker => "表情缺失",
            ChatResourceCategory.File => "文件缺失",
            _ => "图片缺失",
        }
        : Category == ChatResourceCategory.Video ? "没有封面" : "无法预览";

    public MaterialSymbolCodepoint PlaceholderSymbol => !IsAvailable
        ? Category == ChatResourceCategory.Video ? MaterialSymbolCodepoint.VideocamOff : MaterialSymbolCodepoint.HideImage
        : Category == ChatResourceCategory.Video ? MaterialSymbolCodepoint.Movie : MaterialSymbolCodepoint.Image;

    public string Extension
    {
        get
        {
            var extension = Path.GetExtension(Name);
            return extension.Length is > 1 and <= 8 ? extension[1..].ToUpperInvariant() : string.Empty;
        }
    }

    public MaterialSymbolCodepoint FileSymbol => Extension switch
    {
        "ZIP" or "RAR" or "7Z" or "TAR" or "GZ" or "XZ" or "BZ2" => MaterialSymbolCodepoint.FolderZip,
        "PDF" => MaterialSymbolCodepoint.PictureAsPdf,
        "MP3" or "WAV" or "FLAC" or "AAC" or "OGG" or "M4A" or "AMR" or "SILK" => MaterialSymbolCodepoint.AudioFile,
        "MP4" or "MKV" or "MOV" or "AVI" or "WMV" or "FLV" or "WEBM" => MaterialSymbolCodepoint.VideoFile,
        "JPG" or "JPEG" or "PNG" or "GIF" or "WEBP" or "BMP" or "HEIC" => MaterialSymbolCodepoint.Image,
        "APK" => MaterialSymbolCodepoint.Android,
        "EXE" or "MSI" => MaterialSymbolCodepoint.Terminal,
        "XLS" or "XLSX" or "CSV" => MaterialSymbolCodepoint.TableChart,
        "PPT" or "PPTX" => MaterialSymbolCodepoint.Slideshow,
        _ => MaterialSymbolCodepoint.Description,
    };

    /// <summary>文件行的第二行: 扩展名, 大小, 时间, 发送人</summary>
    public string FileSupportingText
    {
        get
        {
            var parts = new List<string>(4);
            if (Extension.Length > 0)
                parts.Add(Extension);
            parts.Add(!IsAvailable ? "文件缺失" : Size is { } size ? FormatSize(size) : "大小未知");
            parts.Add(Time.ToString("HH:mm", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(Message.Name))
                parts.Add(Message.Name);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>悬停提示: 发送人和完整时间</summary>
    public string ToolTipText
    {
        get
        {
            var time = Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(Message.Name) ? time : $"{Message.Name} · {time}";
        }
    }

    /// <summary>视频时长: 0:07, 12:30, 1:02:03</summary>
    public static string FormatDuration(int milliseconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(1, Math.Round(milliseconds / 1000.0)));
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    public static string FormatSize(long size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = size;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{size} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }
}

/// <summary>资源列表按行虚拟化: 一行是日期标题, 一排缩略图或一个文件</summary>
public abstract class ChatResourceRow;

public sealed class ChatResourceDayRow(string text) : ChatResourceRow
{
    public string Text { get; } = text;
}

public sealed class ChatResourceGridRow(IReadOnlyList<ChatResourceItem> items, int columns) : ChatResourceRow
{
    public IReadOnlyList<ChatResourceItem> Items { get; } = items;

    public int Columns { get; } = columns;
}

public sealed class ChatResourceFileRow(ChatResourceItem item) : ChatResourceRow
{
    public ChatResourceItem Item { get; } = item;
}
