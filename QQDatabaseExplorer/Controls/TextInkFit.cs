using Avalonia.Media.TextFormatting;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 检查排好的文字有没有画出行框. M3 字体样式给的是固定行高, 昵称和消息里常见的装饰字符
/// (爪哇文, 泰仂文, 巴厘文等) 会落到上下留白很大的后备字体上, 固定行高下整行基线被往下推,
/// 字形画到行框外面, TextBlock 默认裁剪到自身边界, 结果下半截看不见
/// </summary>
internal static class TextInkFit
{
    // 允许的误差, 普通文字的字形离行框边缘至少还有零点几像素
    private const double Tolerance = 0.5;

    public static bool Overflows(TextLayout layout)
    {
        foreach (var line in layout.TextLines)
        {
            // OverhangAfter 是字形底边超出行框底边的距离, Extent 是字形的总高度
            var inkBottom = line.Height + line.OverhangAfter;
            var inkTop = inkBottom - line.Extent;
            if (inkBottom > line.Height + Tolerance || inkTop < -Tolerance)
                return true;
        }

        return false;
    }
}
