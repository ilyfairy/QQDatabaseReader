using System.Globalization;
using System.Text;
using WeComDatabase.Core.Models;

namespace WeComDatabase.Core.Services;

/// <summary>被引用消息的 client_id 和引用时保存的内容。</summary>
internal sealed record ReplyReference(string ClientId, WeComReply Quote);

internal sealed record DecodedMessage(IReadOnlyList<WeComMessagePart> Parts, bool IsSystem, ReplyReference? Reply);

/// <summary>
/// 按 content_type 解析 message_table 的 content / extra_content / local_extra_content。
/// 字段含义来自对实际数据库的比对，见各分支注释；未知类型只显示类型名，不把协议字段拼成正文。
/// </summary>
internal sealed class MessageDecoder(Func<long, string> participantName)
{
    private const int MaxForwardDepth = 8;

    public DecodedMessage Decode(int type, long sender, object? content, object? extra, object? localExtra)
    {
        var bytes = content as byte[] ?? (content is string text ? Encoding.UTF8.GetBytes(text) : []);
        var proto = bytes.Length == 0 ? null : Proto.Parse(bytes);
        var reply = type is 0 or 2 && extra is byte[] extraBytes ? ReadReply(extraBytes) : null;
        if (SystemText(type, sender, bytes, proto) is { } system)
            return new([new(WeComPartKind.Text, system)], true, null);

        var parts = DecodeContent(type, bytes, proto, LocalPaths(localExtra), 0);
        if (reply is not null)
            parts = StripQuotePrefix(parts);
        return new(parts, sender == 0, reply);
    }

    /// <summary>类型对应的正文。<paramref name="proto"/> 为 null 时 <paramref name="bytes"/> 不是 protobuf。</summary>
    private IReadOnlyList<WeComMessagePart> DecodeContent(int type, ReadOnlySpan<byte> bytes, Proto? proto, IReadOnlyList<string> localPaths, int depth)
    {
        if (proto is null)
            return Proto.TryUtf8(bytes, out var raw) && !string.IsNullOrWhiteSpace(raw) ? [new(WeComPartKind.Text, Normalize(raw))] : [Placeholder(type)];

        switch (type)
        {
            case 0 or 2:
                if (TextParts(proto) is { Count: > 0 } text)
                    return text;
                // 少数文本消息实际存的是图片 (1 文件编号, 2 文件名, 5/6 宽高)。
                if (proto.Positive(5) is not null || proto.String(2) is not null)
                    return [Attachment(WeComPartKind.Image, proto, localPaths, name: proto.String(2) ?? "图片", references: [1, 10, 30])];
                // 短的纯文本有时恰好也能按 protobuf 解析。
                return Proto.TryUtf8(bytes, out var plain) && !string.IsNullOrWhiteSpace(plain) ? [new(WeComPartKind.Text, Normalize(plain))] : [Placeholder(type)];
            case 4 or 36:
                // 合并转发：1 是条目，2 是标题 (例如“群聊”、“张三和李四的聊天记录”)。
                return depth >= MaxForwardDepth ? [new(WeComPartKind.Text, "[聊天记录]")] : [Forward(proto, depth)];
            case 123:
                // 图文混排：1 是按顺序排列的子条目，结构与转发条目相同。
                return proto.Messages(1).SelectMany(item => ItemParts(item, depth, localPaths)).ToArray();
            case 7 or 14 or 101:
                // 14: 1 文件编号, 2 文件名, 4 大小, 5/6 宽高, 10/30 md5, 100 本地路径；7 是本机发送的图片；101 是外部联系人的图片，3 为地址。
                return [Attachment(WeComPartKind.Image, proto, localPaths, name: proto.String(2) ?? "图片", references: [1, 10, 30], url: type == 101 ? proto.String(3) : null)];
            case 8 or 15 or 20 or 34 or 102:
                // 文件：2 文件名, 4 大小, 100 本地路径；20 是大文件、34 是在线传输文件、102 是外部联系人的文件 (3 为地址)。
                return [Attachment(FileKind(proto.String(2)), proto, localPaths, name: proto.String(2) ?? "文件", references: [1], url: type == 102 ? proto.String(3) : null)];
            case 16:
                // 语音：1 文件编号, 4 大小, 7 时长。
                return [Attachment(WeComPartKind.Voice, proto, localPaths, name: "语音", references: [1])];
            case 22 or 23:
                // 视频：1 发送端路径, 2 文件编号, 3 大小, 4 时长, 5/6 宽高；22 的 107 是文件名。
                var videoName = proto.String(107) ?? FileName(proto.String(1)) ?? "视频";
                return [Attachment(WeComPartKind.Video, proto, localPaths, name: videoName, references: [2], sizeField: 3, durationField: 4)];
            case 29 or 104:
                // 表情：1 地址, 3 文件编号, 4 大小, 7/8 宽高。
                return [Attachment(WeComPartKind.Sticker, proto, localPaths, name: "表情", references: [1, 3], url: proto.String(1), widthField: 7, heightField: 8)];
            case 40 or 1018:
                // 通话：3 是“通话时长03:50”之类的说明。
                return [new(WeComPartKind.Text, "[通话] " + (proto.String(3) ?? ""))];
            case 132:
                return [new(WeComPartKind.Text, proto.Message(6)?.String(1) ?? Placeholder(type).Text)];
            default:
                return Card(type, proto) is { } card ? [new(WeComPartKind.Card, card.Title) { Card = card }] : [Placeholder(type)];
        }
    }

    private static WeComCard? Card(int type, Proto proto)
    {
        switch (type)
        {
            case 6:
                return new("位置", proto.String(4) ?? proto.String(3) ?? "位置", proto.String(3));
            case 13:
                var url = proto.String(1);
                return new(url?.Contains("doc.weixin.qq.com", StringComparison.OrdinalIgnoreCase) == true ? "文档" : "链接",
                    proto.String(3) ?? url ?? "链接", proto.String(4), url, proto.String(2));
            case 26:
                return new("红包", proto.String(2) ?? "红包", proto.String(11));
            case 31:
                var article = proto.Message(1);
                return new("图文", article?.String(1) ?? proto.String(5) ?? "图文", article?.String(3) ?? proto.String(6), article?.String(5), article?.String(2));
            case 38:
                return new("通知", proto.String(1) ?? "通知", proto.String(2), proto.String(3));
            case 41:
                return new("名片", proto.String(3) ?? "名片", proto.String(9) ?? proto.String(4), IconUrl: proto.String(2)) { IsContact = true };
            case 78:
                var app = proto.Message(107);
                return new("小程序", app?.String(7) ?? app?.String(10) ?? "小程序", app?.String(10), IconUrl: app?.String(6));
            case 141 or 146:
                var channel = proto.Message(127);
                return new(type == 146 ? "视频号直播" : "视频号", channel?.String(6) ?? channel?.String(5) ?? "视频号", channel?.String(5), channel?.String(7), channel?.String(4));
            case 145:
                return new("审批", proto.String(1) ?? "审批");
            case 501:
                return new("邀请", proto.String(2) ?? "邀请", proto.String(10), proto.String(6), proto.String(3));
            case 516 or 581:
                return new("日程", proto.String(4) ?? proto.String(5) ?? Title(proto) ?? "日程");
            case 561 or 573:
                return new("通知", proto.String(1) ?? "通知");
            case 565:
                return new("微盘", proto.String(4) ?? "微盘", proto.String(5));
            case 570:
                return new("公告", proto.Messages(1).Select(paragraph => paragraph.String(2)).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? "公告");
            case 579:
                var meeting = proto.Message(1);
                return new("会议", meeting?.String(4) ?? "会议", Url: meeting?.String(3));
            case 580:
                return new("会议", proto.String(8) ?? "会议邀请");
            default:
                return null;
        }
    }

    /// <summary>
    /// 系统提示。503/1022：1 是有序片段 {1 用户编号, 2 文字}；1001 原文是新群名；1002 原文是以分号分隔的被邀请人；
    /// 1043 {1 操作人, 2 新管理员}；1073 {1 用户, 2 动作, 3 会议名}；1011/1017/1052/1055 原文即提示文字。
    /// </summary>
    private string? SystemText(int type, long sender, ReadOnlySpan<byte> bytes, Proto? proto)
    {
        var raw = proto is null && Proto.TryUtf8(bytes, out var text) ? Normalize(text) : null;
        switch (type)
        {
            case 503 or 1022:
                return SegmentText(proto) ?? Title(proto) ?? "[系统通知]";
            case 1001:
                return raw is null ? "[群名称已修改]" : $"{participantName(sender)} 修改群名为“{raw}”";
            case 1002:
                var invited = raw?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var user) ? participantName(user) : id).ToArray();
                return invited is { Length: > 0 } ? $"{participantName(sender)} 邀请 {string.Join("、", invited)} 加入了群聊" : "[成员加入了群聊]";
            case 1043 when proto is not null:
                var operatorName = participantName(proto.Int(1));
                var admin = participantName(proto.Int(2));
                return proto.Int(3) == 0 ? $"{operatorName} 将 {admin} 设为群管理员" : $"{operatorName} 取消了 {admin} 的群管理员";
            case 1073 when proto is not null:
                return participantName(proto.Int(1)) + (proto.String(2) ?? " ") + (proto.String(3) ?? "");
            case 1011 or 1017 or 1052 or 1055:
                return raw ?? Title(proto) ?? "[应用消息]";
            case 1051 or 2101:
                return "[系统消息]";
            default:
                return null;
        }
    }

    private string? SegmentText(Proto? proto)
    {
        if (proto is null)
            return null;
        var result = new StringBuilder();
        foreach (var segment in proto.Messages(1))
        {
            if (segment.Int(1) is > 0 and var user)
                result.Append(participantName(user));
            foreach (var word in segment.All(2))
                result.Append(word.Text);
        }
        return result.Length == 0 ? null : result.ToString();
    }

    /// <summary>
    /// 文本段：1 {1 类型 (0 文字, 3 表情, 5/10 @成员), 2 内容}。@成员的内容是 {1 用户编号, 2 显示名}。
    /// 文字里偶尔夹着被打码成 0x7F 的字符，去掉这些控制字符后保留其余文字。
    /// </summary>
    private static IReadOnlyList<WeComMessagePart> TextParts(Proto proto)
    {
        var parts = new List<WeComMessagePart>();
        foreach (var part in proto.Messages(1))
        {
            var kind = part.Int(1);
            foreach (var body in part.All(2))
            {
                if (kind is 5 or 10 && body.Message is { } mention)
                {
                    var name = Proto.LenientText(mention.All(2).FirstOrDefault()) ?? "";
                    parts.Add(new(WeComPartKind.Mention, name.StartsWith('@') ? name : "@" + name) { MentionUserId = mention.Int(1) });
                }
                else if (body.Message is { } message && Proto.LenientText(message.All(1).FirstOrDefault()) is { } value)
                {
                    parts.Add(new(WeComPartKind.Text, value));
                }
                else if (body.Message is null && Proto.LenientText(body) is { } plain)
                {
                    parts.Add(new(WeComPartKind.Text, plain));
                }
            }
        }
        return Merge(parts);
    }

    /// <summary>
    /// 转发条目和图文混排子条目：5 类型, 101 文本段, 103~106 附件或卡片 (表情在 106), 107 嵌套记录或子条目。
    /// 混排消息的本地缓存路径记在整条消息的 local_extra_content 里，由 <paramref name="localPaths"/> 传入。
    /// </summary>
    private IEnumerable<WeComMessagePart> ItemParts(Proto item, int depth, IReadOnlyList<string>? localPaths = null)
    {
        var type = (int)item.Int(5);
        if (item.Message(101) is { } text)
            return StripQuotePrefix(TextParts(text));
        if (item.All(107).FirstOrDefault() is { WireType: 2 } nested)
        {
            var nestedProto = nested.Message;
            return type == 123 && nestedProto is not null
                ? nestedProto.Messages(1).SelectMany(child => ItemParts(child, depth + 1)).ToArray()
                : DecodeContent(type is 4 or 36 ? type : 4, nested.Bytes.Span, nestedProto, [], depth + 1);
        }
        var payload = Enumerable.Range(103, 4).SelectMany(item.All).FirstOrDefault(static field => field.WireType == 2 && field.Message is not null);
        if (payload.Message is { } content)
        {
            IReadOnlyList<string> paths = content.String(103) is { } local && IsLocalPath(local) ? [local, .. localPaths ?? []] : localPaths ?? [];
            return DecodeContent(type, payload.Bytes.Span, content, paths, depth + 1);
        }
        return [Placeholder(type)];
    }

    private WeComMessagePart Forward(Proto proto, int depth)
    {
        var items = proto.Messages(1).Select(item => new WeComForwardItem(
            item.String(11) ?? item.String(6) ?? (item.Int(1) is > 0 and var sender ? participantName(sender) : ""),
            item.String(12) ?? item.String(8),
            item.Int(2),
            ItemParts(item, depth).ToArray())).ToArray();
        var title = proto.String(2) ?? "聊天记录";
        return new(WeComPartKind.Forward, title) { Forward = new WeComForward(title, items) };
    }

    /// <summary>extra_content 1002：1 是引用时保存的消息 (结构同转发条目)，2 是被引用消息的 client_id。</summary>
    private ReplyReference? ReadReply(byte[] extra)
    {
        if (Proto.Parse(extra)?.Message(1002) is not { } reply || reply.String(2) is not { } clientId)
            return null;
        var quote = reply.Message(1);
        var parts = quote is null ? [] : ItemParts(quote, MaxForwardDepth - 1).ToArray();
        var sender = quote?.String(11) ?? (quote?.Int(1) is > 0 and var user ? participantName(user) : "");
        return new(clientId, new WeComReply(null, sender, quote?.Int(2) ?? 0, Preview(parts)));
    }

    /// <summary>旧客户端在正文前写了 “"张三：原文"\n------\n” 形式的引用文字，引用已单独显示，去掉这段。</summary>
    private static IReadOnlyList<WeComMessagePart> StripQuotePrefix(IReadOnlyList<WeComMessagePart> parts)
    {
        const string separator = "------\n";
        for (var index = 0; index < parts.Count; index++)
        {
            if (parts[index].Kind != WeComPartKind.Text)
                continue;
            var text = parts[index].Text;
            var end = text.IndexOf(separator, StringComparison.Ordinal);
            if (end < 0 || !text.TrimStart().StartsWith('"') && !text.TrimStart().StartsWith('“'))
                return parts;
            var rest = text[(end + separator.Length)..];
            var result = parts.Skip(index + 1).ToList();
            if (rest.Length > 0)
                result.Insert(0, new(WeComPartKind.Text, rest));
            return result.Count > 0 ? result : parts;
        }
        return parts;
    }

    private static WeComMessagePart Attachment(WeComPartKind kind, Proto proto, IReadOnlyList<string> localPaths, string name, int[] references,
        string? url = null, int sizeField = 4, int durationField = 7, int widthField = 5, int heightField = 6)
    {
        var paths = new List<string>();
        if (proto.String(100) is { } path && IsLocalPath(path))
            paths.Add(path);
        paths.AddRange(localPaths);
        var attachment = new WeComAttachment(
            Path.GetFileName(name),
            Math.Max(0, proto.Int(sizeField)),
            references.Select(proto.String).OfType<string>().Distinct(StringComparer.Ordinal).ToArray(),
            paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            Width = proto.Positive(widthField),
            Height = proto.Positive(heightField),
            Duration = kind is WeComPartKind.Voice or WeComPartKind.Video ? proto.Positive(durationField) : null,
            Url = url,
        };
        return new(kind, attachment.Name) { Attachment = attachment };
    }

    /// <summary>以文件发送的视频按视频显示；图片文件仍按文件显示，没下载时能看到文件名。</summary>
    private static WeComPartKind FileKind(string? name) => Path.GetExtension(name ?? "").ToLowerInvariant() switch
    {
        ".mp4" or ".mov" or ".mkv" or ".avi" or ".wmv" or ".webm" or ".m4v" => WeComPartKind.Video,
        _ => WeComPartKind.File,
    };

    private static IReadOnlyList<string> LocalPaths(object? localExtra) =>
        localExtra is byte[] bytes && Proto.Parse(bytes) is { } proto ? proto.Strings().Where(IsLocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];

    /// <summary>只接受本机盘符路径；UNC 路径会让查看消息时访问网络共享。</summary>
    internal static bool IsLocalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    private static string? FileName(string? path) => string.IsNullOrWhiteSpace(path) ? null : Path.GetFileName(path.Replace('\\', '/').TrimEnd('/')) is { Length: > 0 } name ? name : null;

    /// <summary>未知结构里第一个像标题的字符串：含中文或空格，不是地址、编号或十六进制串。</summary>
    private static string? Title(Proto? proto) => proto?.Strings().FirstOrDefault(static text =>
        text.Length is > 1 and <= 200 && !text.Contains("://", StringComparison.Ordinal) &&
        text.Any(static character => character == ' ' || character >= 0x3000) && !text.Any(char.IsControl));

    private static WeComMessagePart Placeholder(int type) => new(WeComPartKind.Text, type switch
    {
        0 or 2 => "",
        4 or 36 => "[聊天记录]",
        _ => $"[暂不支持的消息类型 {type}]",
    });

    private static IReadOnlyList<WeComMessagePart> Merge(List<WeComMessagePart> parts)
    {
        for (var index = parts.Count - 1; index > 0; index--)
        {
            if (parts[index].Kind == WeComPartKind.Text && parts[index - 1].Kind == WeComPartKind.Text)
            {
                parts[index - 1] = parts[index - 1] with { Text = parts[index - 1].Text + parts[index].Text };
                parts.RemoveAt(index);
            }
        }
        return parts;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>会话列表、引用和搜索结果里的单行摘要。</summary>
    public static string Preview(IEnumerable<WeComMessagePart> parts) => string.Concat(parts.Select(static part => part.Kind switch
    {
        WeComPartKind.Text or WeComPartKind.Mention => part.Text,
        WeComPartKind.Image => "[图片]",
        WeComPartKind.Video => "[视频]",
        WeComPartKind.Voice => "[语音]",
        WeComPartKind.Sticker => "[表情]",
        WeComPartKind.File => $"[文件] {part.Text}",
        WeComPartKind.Card => $"[{part.Card!.Kind}] {part.Text}",
        WeComPartKind.Forward => $"[聊天记录] {part.Text}",
        _ => "",
    })).Trim();
}
