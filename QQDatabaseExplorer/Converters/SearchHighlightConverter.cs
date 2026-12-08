using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls.Documents;
using Avalonia.Data.Converters;

namespace QQDatabaseExplorer.Converters;

/// <summary>
/// 把搜索结果预览和搜索词转换成 inline; 含搜索词的部分
/// 加上 "hit" 类, 由页面上色. 拼音和首字母匹配没有字面命中, 保持原样
/// </summary>
public sealed class SearchHighlightConverter : IMultiValueConverter
{
    public static SearchHighlightConverter Instance { get; } = new();

    // 命中位置比这更靠后时截掉前文, 免得被卡片的行数限制截掉
    private const int MaxHitOffset = 60;
    private const int ContextBeforeHit = 20;

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = values.Count > 0 ? values[0] as string : null;
        var query = values.Count > 1 ? values[1] as string : null;
        var inlines = new InlineCollection();
        if (string.IsNullOrEmpty(text))
            return inlines;

        var ranges = FindHits(text, query);
        if (ranges.Count > 0 && ranges[0].Start > MaxHitOffset)
        {
            var cut = ranges[0].Start - ContextBeforeHit;
            if (char.IsLowSurrogate(text[cut]))
                cut--;

            text = "…" + text[cut..];
            var shift = cut - 1;
            ranges = ranges.Select(range => (range.Start - shift, range.Length)).ToList();
        }

        var position = 0;
        foreach (var (start, length) in ranges)
        {
            if (start > position)
                inlines.Add(new Run(text[position..start]));

            var hit = new Run(text.Substring(start, length));
            hit.Classes.Add("hit");
            inlines.Add(hit);
            position = start + length;
        }

        if (position < text.Length)
            inlines.Add(new Run(text[position..]));

        return inlines;
    }

    /// <summary>文本中每个搜索词的不重叠范围, 不区分大小写, 按文本顺序排列</summary>
    private static List<(int Start, int Length)> FindHits(string text, string? query)
    {
        var ranges = new List<(int Start, int Length)>();
        if (string.IsNullOrWhiteSpace(query))
            return ranges;

        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('"'))
            .Where(word => word.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var word in words)
        {
            var index = 0;
            while ((index = text.IndexOf(word, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                ranges.Add((index, word.Length));
                index += word.Length;
            }
        }

        ranges.Sort((left, right) => left.Start != right.Start
            ? left.Start.CompareTo(right.Start)
            : right.Length.CompareTo(left.Length));

        var merged = new List<(int Start, int Length)>();
        foreach (var range in ranges)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                var lastEnd = last.Start + last.Length;
                if (range.Start < lastEnd)
                {
                    var end = Math.Max(lastEnd, range.Start + range.Length);
                    merged[^1] = (last.Start, end - last.Start);
                    continue;
                }
            }

            merged.Add(range);
        }

        return merged;
    }
}
