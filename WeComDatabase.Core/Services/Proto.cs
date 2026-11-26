using System.Text;

namespace WeComDatabase.Core.Services;

/// <summary>企业微信消息载荷的 protobuf 字段，未知结构按字段号读取，不依赖 .proto 定义。</summary>
internal readonly record struct ProtoField(int Number, int WireType, ulong Value, ReadOnlyMemory<byte> Bytes)
{
    public string? Text => WireType == 2 && Proto.TryUtf8(Bytes.Span, out var text) ? text : null;
    public Proto? Message => WireType == 2 ? Proto.Parse(Bytes) : null;
}

internal sealed class Proto
{
    private const int MaxFields = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private Proto(List<ProtoField> fields) => Fields = fields;

    public IReadOnlyList<ProtoField> Fields { get; }

    /// <summary>整段都能按 protobuf 解析时返回字段，否则返回 null（例如本身就是 UTF-8 文本）。</summary>
    public static Proto? Parse(ReadOnlyMemory<byte> data)
    {
        var bytes = data.Span;
        var fields = new List<ProtoField>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            if (fields.Count >= MaxFields || !TryVarint(bytes, ref offset, out var tag) || tag >> 3 is 0 or > 536870911)
                return null;
            var number = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            switch (wire)
            {
                case 0:
                    if (!TryVarint(bytes, ref offset, out var value))
                        return null;
                    fields.Add(new(number, wire, value, default));
                    break;
                case 1 or 5:
                    var size = wire == 1 ? 8 : 4;
                    if (bytes.Length - offset < size)
                        return null;
                    fields.Add(new(number, wire, 0, data.Slice(offset, size)));
                    offset += size;
                    break;
                case 2:
                    if (!TryVarint(bytes, ref offset, out var length) || length > (ulong)(bytes.Length - offset))
                        return null;
                    fields.Add(new(number, wire, 0, data.Slice(offset, (int)length)));
                    offset += (int)length;
                    break;
                default:
                    return null;
            }
        }
        return new Proto(fields);
    }

    public IEnumerable<ProtoField> All(int number) => Fields.Where(field => field.Number == number);

    public string? String(int number) => All(number).Select(static field => field.Text).FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text));

    public long Int(int number) => All(number).Where(static field => field.WireType == 0).Select(static field => unchecked((long)field.Value)).FirstOrDefault();

    public int? Positive(int number) => Int(number) is > 0 and <= int.MaxValue and var value ? (int)value : null;

    public Proto? Message(int number) => Messages(number).FirstOrDefault();

    public IEnumerable<Proto> Messages(int number) =>
        All(number).Where(static field => field.WireType == 2).Select(static field => field.Message).OfType<Proto>();

    /// <summary>递归收集所有可读字符串，用于在本地扩展字段中找缓存路径。</summary>
    /// <remarks>以换行开头的嵌套消息也是合法 UTF-8，所以两种解释都收集。</remarks>
    public IEnumerable<string> Strings(int depth = 0)
    {
        foreach (var field in Fields.Where(static field => field.WireType == 2))
        {
            if (field.Text is { } text)
                yield return text;
            if (depth < 16 && field.Message is { } nested)
                foreach (var value in nested.Strings(depth + 1))
                    yield return value;
        }
    }

    /// <summary>正文字段：合法 UTF-8 即可，去掉其中的控制字符 (保留换行和制表符)。</summary>
    public static string? LenientText(ProtoField field)
    {
        if (field.WireType != 2 || field.Bytes.IsEmpty || field.Bytes.Length > 4_000_000)
            return null;
        string text;
        try
        {
            text = StrictUtf8.GetString(field.Bytes.Span);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        return text.Any(static character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'))
            ? string.Concat(text.Where(static character => !char.IsControl(character) || character is '\r' or '\n' or '\t'))
            : text;
    }

    public static bool TryUtf8(ReadOnlySpan<byte> bytes, out string text)
    {
        text = "";
        if (bytes.IsEmpty || bytes.Length > 4_000_000)
            return false;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        foreach (var character in text)
            if (char.IsControl(character) && character is not ('\r' or '\n' or '\t'))
                return false;
        return true;
    }

    private static bool TryVarint(ReadOnlySpan<byte> bytes, ref int offset, out ulong value)
    {
        value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (offset >= bytes.Length)
                return false;
            var item = bytes[offset++];
            value |= (ulong)(item & 0x7F) << shift;
            if ((item & 0x80) == 0)
                return true;
        }
        return false;
    }
}
