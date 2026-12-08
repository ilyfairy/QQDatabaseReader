using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 显示用户内容 (昵称, 群名, 消息预览) 的 TextBlock. 普通文字照常用 M3 的固定行高;
/// 字形超出行框时 (见 <see cref="TextInkFit"/>) 改用自然行高重新排版, 这一行变高而不是被裁掉.
/// 只用 Text, 不支持 Inlines
/// </summary>
public class UserTextBlock : TextBlock
{
    // 沿用 TextBlock 的样式 (例如 TextBlock.sender-name)
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override TextLayout CreateTextLayout(string? text)
    {
        var layout = base.CreateTextLayout(text);
        if (string.IsNullOrEmpty(text) || double.IsNaN(LineHeight) || !TextInkFit.Overflows(layout))
            return layout;

        var maxWidth = layout.MaxWidth;
        var maxHeight = layout.MaxHeight;
        layout.Dispose();
        return new TextLayout(
            text,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize,
            Foreground,
            TextAlignment,
            TextWrapping,
            TextTrimming,
            TextDecorations,
            FlowDirection,
            maxWidth,
            maxHeight,
            double.NaN,
            LetterSpacing,
            MaxLines,
            FontFeatures,
            null);
    }
}
