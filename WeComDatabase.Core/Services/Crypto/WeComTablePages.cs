using System.Buffers.Binary;

namespace WeComDatabase.Core.Services.Crypto;

/// <summary>
/// 缓存一张表的 B-tree 页面结构和每行记录的哈希，刷新时只重读新写入的页面，比较出增删改过的行号。
/// 不解析记录内容，记录本身仍由 SQLite 查询。
/// </summary>
internal sealed class WeComTablePages
{
    private abstract record Node;
    private sealed record Interior(int[] Children) : Node;
    private sealed record Leaf(long[] Rows, int[] Hashes, int[] OverflowPages) : Node;

    private readonly Dictionary<int, Node> _nodes = new();

    private WeComTablePages()
    {
    }

    public static WeComTablePages Read(WeComPageSource source, int rootPage) => Update(null, source, rootPage, null, out _);

    /// <summary>
    /// <paramref name="writtenPages"/> 为 null 时重读全部页面；否则只重读其中的页面，其余沿用上次的结构。
    /// </summary>
    public static WeComTablePages Update(WeComTablePages? previous, WeComPageSource source, int rootPage, IReadOnlySet<int>? writtenPages, out HashSet<long> changedRows)
    {
        var result = new WeComTablePages();
        var fresh = new Dictionary<long, int>();
        var reused = new HashSet<int>();
        var usable = source.PageSize - source.ReadTablePage(1)[20];
        var pending = new Stack<int>();
        pending.Push(rootPage);
        while (pending.TryPop(out var number))
        {
            if (number <= 0 || number > source.PageCount || result._nodes.ContainsKey(number))
                throw new InvalidDataException("SQLite 表页面树损坏。");
            var node = writtenPages is not null && previous?._nodes.GetValueOrDefault(number) is { } old && IsUnchanged(number, old, writtenPages)
                ? old
                : ReadNode(source, number, usable);
            result._nodes.Add(number, node);
            if (node is Interior interior)
            {
                foreach (var child in interior.Children)
                    pending.Push(child);
            }
            else if (ReferenceEquals(node, previous?._nodes.GetValueOrDefault(number)))
            {
                reused.Add(number);
            }
            else
            {
                var leaf = (Leaf)node;
                for (var index = 0; index < leaf.Rows.Length; index++)
                    fresh[leaf.Rows[index]] = leaf.Hashes[index];
            }
        }

        changedRows = [];
        if (previous is null)
            return result;
        // 沿用的叶子内容不变，行不会出现在别处；只需比较重读过的叶子和被替换掉的旧叶子。
        var replaced = new Dictionary<long, int>();
        foreach (var (number, node) in previous._nodes)
        {
            if (node is Leaf leaf && !reused.Contains(number))
                for (var index = 0; index < leaf.Rows.Length; index++)
                    replaced[leaf.Rows[index]] = leaf.Hashes[index];
        }
        foreach (var (row, hash) in fresh)
            if (!replaced.TryGetValue(row, out var oldHash) || oldHash != hash)
                changedRows.Add(row);
        foreach (var row in replaced.Keys)
            if (!fresh.ContainsKey(row))
                changedRows.Add(row);
        return result;
    }

    /// <summary>页面本身没有被写过；叶子还要求它的溢出页也没被写过 (原地更新可能只改溢出页)。</summary>
    private static bool IsUnchanged(int number, Node node, IReadOnlySet<int> writtenPages) =>
        !writtenPages.Contains(number) && (node is not Leaf leaf || leaf.OverflowPages.All(page => !writtenPages.Contains(page)));

    private static Node ReadNode(WeComPageSource source, int number, int usable)
    {
        var page = source.ReadTablePage(number).AsSpan();
        var header = number == 1 ? 100 : 0;
        if (page.Length < header + 8)
            throw new InvalidDataException("SQLite 表页面头不完整。");
        var kind = page[header];
        var cells = BinaryPrimitives.ReadUInt16BigEndian(page[(header + 3)..]);
        var pointers = header + (kind == 5 ? 12 : 8);
        if (kind is not (5 or 13) || pointers + cells * 2 > page.Length)
            throw new InvalidDataException("SQLite 表页面类型或单元目录无效。");

        if (kind == 5)
        {
            var children = new int[cells + 1];
            for (var cell = 0; cell < cells; cell++)
            {
                var offset = CellOffset(page, pointers, cells, cell);
                if (offset + 4 > page.Length)
                    throw new InvalidDataException("SQLite 子页面编号不完整。");
                children[cell] = BinaryPrimitives.ReadInt32BigEndian(page[offset..]);
            }
            children[cells] = BinaryPrimitives.ReadInt32BigEndian(page[(header + 8)..]);
            return new Interior(children);
        }

        var rows = new long[cells];
        var hashes = new int[cells];
        List<int>? overflowPages = null;
        for (var cell = 0; cell < cells; cell++)
        {
            var offset = CellOffset(page, pointers, cells, cell);
            var payload = Varint(page, ref offset);
            if (payload > int.MaxValue)
                throw new InvalidDataException("SQLite 记录长度无效。");
            rows[cell] = unchecked((long)Varint(page, ref offset));
            var hash = new HashCode();
            var maximum = usable - 35;
            if (payload <= (ulong)maximum)
            {
                if (offset + (int)payload > page.Length)
                    throw new InvalidDataException("SQLite 记录超出页面。");
                hash.AddBytes(page.Slice(offset, (int)payload));
            }
            else
            {
                var minimum = (usable - 12) * 32 / 255 - 23;
                var local = minimum + ((long)payload - minimum) % (usable - 4);
                if (local > maximum)
                    local = minimum;
                var pointer = checked(offset + (int)local);
                if (pointer + 4 > usable)
                    throw new InvalidDataException("SQLite 溢出页指针无效。");
                hash.AddBytes(page.Slice(offset, (int)local));
                overflowPages ??= [];
                var next = BinaryPrimitives.ReadInt32BigEndian(page[pointer..]);
                for (var remaining = (long)payload - local; remaining > 0; remaining -= usable - 4)
                {
                    if (next <= 0 || next > source.PageCount || overflowPages.Contains(next))
                        throw new InvalidDataException("SQLite 溢出页面链无效。");
                    overflowPages.Add(next);
                    var overflow = source.ReadTablePage(next);
                    hash.AddBytes(overflow.AsSpan(4, (int)Math.Min(remaining, usable - 4)));
                    next = BinaryPrimitives.ReadInt32BigEndian(overflow);
                }
                if (next != 0)
                    throw new InvalidDataException("SQLite 溢出页面链长度无效。");
            }
            hashes[cell] = hash.ToHashCode();
        }
        return new Leaf(rows, hashes, overflowPages?.ToArray() ?? []);
    }

    private static int CellOffset(ReadOnlySpan<byte> page, int pointers, int cells, int cell)
    {
        var offset = (int)BinaryPrimitives.ReadUInt16BigEndian(page[(pointers + cell * 2)..]);
        if (offset < pointers + cells * 2 || offset >= page.Length)
            throw new InvalidDataException("SQLite 表单元偏移无效。");
        return offset;
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int offset)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
        {
            if (offset >= data.Length)
                throw new InvalidDataException("SQLite 表单元整数不完整。");
            var current = data[offset++];
            value = value << 7 | (uint)(current & 127);
            if ((current & 128) == 0)
                return value;
        }
        if (offset >= data.Length)
            throw new InvalidDataException("SQLite 表单元整数不完整。");
        return value << 8 | data[offset++];
    }
}
