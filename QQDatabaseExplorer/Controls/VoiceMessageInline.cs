using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using MaterialSymbols;
using MaterialSymbols.Avalonia;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 气泡里的语音消息: 圆形播放键, 一小段波形和时长.
/// 颜色来自 Styles/MessageContent.axaml (按钮用强调色角色, 波形和文字用从气泡继承的文字颜色),
/// 所以自己和别人的气泡在各种配色下都看得清
/// </summary>
public sealed class VoiceMessageInline : Control
{
    public const double PreferredHeight = 36;

    private const double ButtonSize = 32;
    private const double GlyphSize = 20;
    private const double WaveStart = ButtonSize + 10;
    private const double BarWidth = 3;
    private const double BarGap = 3;
    private const double TextGap = 10;
    private const double TrailingSpace = 4;

    private static readonly double[] WaveHeights = [6, 12, 18, 10, 15, 8];
    private static readonly double WaveEnd = WaveStart + WaveHeights.Length * (BarWidth + BarGap) - BarGap;
    private static readonly Dictionary<MaterialSymbolCodepoint, Geometry?> GlyphCache = new();

    public static readonly StyledProperty<AvaQQMessageSegment?> SegmentProperty =
        AvaloniaProperty.Register<VoiceMessageInline, AvaQQMessageSegment?>(nameof(Segment));

    /// <summary>
    /// 波形和时长的颜色, 像 TextBlock.Foreground 一样从周围文字继承
    /// </summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<VoiceMessageInline>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<VoiceMessageInline>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<VoiceMessageInline>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<VoiceMessageInline>();

    /// <summary>
    /// 播放键的填充色 (Primary)
    /// </summary>
    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<VoiceMessageInline, IBrush?>(nameof(AccentBrush));

    /// <summary>
    /// 按钮上播放和暂停图标的颜色 (OnPrimary)
    /// </summary>
    public static readonly StyledProperty<IBrush?> OnAccentBrushProperty =
        AvaloniaProperty.Register<VoiceMessageInline, IBrush?>(nameof(OnAccentBrush));

    /// <summary>
    /// 语音文件缺失时的文字颜色 (Error)
    /// </summary>
    public static readonly StyledProperty<IBrush?> MissingBrushProperty =
        AvaloniaProperty.Register<VoiceMessageInline, IBrush?>(nameof(MissingBrush));

    /// <summary>
    /// 语音文件缺失时的按钮填充色 (ErrorContainer)
    /// </summary>
    public static readonly StyledProperty<IBrush?> MissingContainerBrushProperty =
        AvaloniaProperty.Register<VoiceMessageInline, IBrush?>(nameof(MissingContainerBrush));

    /// <summary>
    /// 语音文件缺失时按钮上图标的颜色 (OnErrorContainer)
    /// </summary>
    public static readonly StyledProperty<IBrush?> OnMissingContainerBrushProperty =
        AvaloniaProperty.Register<VoiceMessageInline, IBrush?>(nameof(OnMissingContainerBrush));

    static VoiceMessageInline()
    {
        AffectsRender<VoiceMessageInline>(
            SegmentProperty,
            ForegroundProperty,
            FontFamilyProperty,
            FontSizeProperty,
            FontWeightProperty,
            AccentBrushProperty,
            OnAccentBrushProperty,
            MissingBrushProperty,
            MissingContainerBrushProperty,
            OnMissingContainerBrushProperty);
    }

    public AvaQQMessageSegment? Segment
    {
        get => GetValue(SegmentProperty);
        set => SetValue(SegmentProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush? OnAccentBrush
    {
        get => GetValue(OnAccentBrushProperty);
        set => SetValue(OnAccentBrushProperty, value);
    }

    public IBrush? MissingBrush
    {
        get => GetValue(MissingBrushProperty);
        set => SetValue(MissingBrushProperty, value);
    }

    public IBrush? MissingContainerBrush
    {
        get => GetValue(MissingContainerBrushProperty);
        set => SetValue(MissingContainerBrushProperty, value);
    }

    public IBrush? OnMissingContainerBrush
    {
        get => GetValue(OnMissingContainerBrushProperty);
        set => SetValue(OnMissingContainerBrushProperty, value);
    }

    /// <summary>
    /// 消息排版给语音段预留的宽度, 按标签文字估算, 不用做文字排版
    /// </summary>
    public static double GetPreferredWidth(AvaQQMessageSegment segment)
    {
        var text = GetLabel(segment);
        var textWidth = text.Sum(ch => ch < 128 ? 7.5 : 13d);
        var textStart = segment.IsVoiceAvailable ? WaveEnd + TextGap : WaveStart;
        return Math.Ceiling(textStart + textWidth + TrailingSpace);
    }

    private static string GetLabel(AvaQQMessageSegment? segment)
    {
        return segment?.IsVoiceAvailable == true
            ? segment.VoiceDurationMilliseconds is > 0
                ? AvaQQMessageSegment.FormatVoiceDuration(segment.VoiceDurationMilliseconds.Value)
                : "语音"
            : "语音未找到";
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == SegmentProperty)
        {
            if (change.OldValue is AvaQQMessageSegment oldSegment)
                oldSegment.PropertyChanged -= OnSegmentPropertyChanged;

            if (change.NewValue is AvaQQMessageSegment newSegment)
                newSegment.PropertyChanged += OnSegmentPropertyChanged;
        }

        base.OnPropertyChanged(change);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Segment is { } segment)
            segment.PropertyChanged -= OnSegmentPropertyChanged;

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 分离时已取消订阅, 被虚拟化重新挂上的控件要重新监听
        if (Segment is { } segment)
        {
            segment.PropertyChanged -= OnSegmentPropertyChanged;
            segment.PropertyChanged += OnSegmentPropertyChanged;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var segment = Segment;
        var isAvailable = segment?.IsVoiceAvailable == true;
        var isPlaying = isAvailable && segment!.IsVoicePlaying;
        var size = Bounds.Size;
        var centerY = size.Height / 2;
        var buttonCenter = new Point(ButtonSize / 2, centerY);
        var foreground = Foreground;
        var backdrop = MessageContrast.FindBackdrop(this);

        IBrush? textBrush;
        double textX;
        if (isAvailable)
        {
            // 强调色要和气泡拉开 (深色主题下偏浅的 Primary 落在浅色的自己气泡里时会调深)
            var accent = MessageContrast.ReadableAccent(AccentBrush, backdrop, foreground, MessageContrast.ShapeMinToneDelta);
            context.DrawEllipse(accent, null, buttonCenter, ButtonSize / 2, ButtonSize / 2);
            DrawGlyph(
                context,
                isPlaying ? MaterialSymbolCodepoint.Pause : MaterialSymbolCodepoint.PlayArrow,
                MessageContrast.ReadableGlyph(OnAccentBrush, accent),
                buttonCenter);

            // 播放时波形条用强调色, 在长列表里一眼能看出正在播放的消息
            var barBrush = isPlaying ? accent ?? foreground : foreground;
            if (barBrush is not null)
            {
                var barX = WaveStart;
                foreach (var height in WaveHeights)
                {
                    var bar = new Rect(barX, centerY - height / 2, BarWidth, height);
                    context.DrawRectangle(barBrush, null, new RoundedRect(bar, BarWidth / 2));
                    barX += BarWidth + BarGap;
                }
            }

            textBrush = foreground;
            textX = WaveEnd + TextGap;
        }
        else
        {
            context.DrawEllipse(MissingContainerBrush, null, buttonCenter, ButtonSize / 2, ButtonSize / 2);
            DrawGlyph(context, MaterialSymbolCodepoint.MicOff, OnMissingContainerBrush, buttonCenter);
            textBrush = MessageContrast.ReadableAccent(MissingBrush, backdrop, foreground);
            textX = WaveStart;
        }

        if (textBrush is null)
            return;

        var fontSize = double.IsFinite(FontSize) && FontSize > 0 ? FontSize : 12;
        var typeface = new Typeface(MessageInlineRenderer.ResolveTextFontFamily(FontFamily), FontStyle.Normal, FontWeight);
        var textLayout = new FormattedText(
            GetLabel(segment),
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            textBrush)
        {
            MaxTextWidth = Math.Max(1, size.Width - textX),
            TextAlignment = TextAlignment.Left,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        context.DrawText(textLayout, new Point(textX, centerY - textLayout.Height / 2));
    }

    private static void DrawGlyph(DrawingContext context, MaterialSymbolCodepoint symbol, IBrush? brush, Point center)
    {
        if (brush is null)
            return;

        var geometry = GetGlyph(symbol);
        if (geometry is null)
        {
            DrawFallbackGlyph(context, symbol, brush, center);
            return;
        }

        using (context.PushTransform(Matrix.CreateTranslation(center.X - GlyphSize / 2, center.Y - GlyphSize / 2)))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private static Geometry? GetGlyph(MaterialSymbolCodepoint symbol)
    {
        if (GlyphCache.TryGetValue(symbol, out var cached))
            return cached;

        Geometry? geometry;
        try
        {
            // 应用只注册了 Rounded 字体系列
            geometry = SymbolGeometry.Create(
                symbol,
                IconStyle.Rounded,
                new SymbolVariation(Weight: 400, Fill: 1, Grade: double.NaN, OpticalSize: GlyphSize),
                GlyphSize);
        }
        catch
        {
            geometry = null;
        }

        GlyphCache[symbol] = geometry;
        return geometry;
    }

    private static void DrawFallbackGlyph(DrawingContext context, MaterialSymbolCodepoint symbol, IBrush brush, Point center)
    {
        if (symbol == MaterialSymbolCodepoint.Pause)
        {
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(center.X - 4.5, center.Y - 6, 3.2, 12), 1.2));
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(center.X + 1.3, center.Y - 6, 3.2, 12), 1.2));
            return;
        }

        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            stream.BeginFigure(new Point(center.X - 3.5, center.Y - 6), isFilled: true);
            stream.LineTo(new Point(center.X - 3.5, center.Y + 6));
            stream.LineTo(new Point(center.X + 6, center.Y));
            stream.EndFigure(isClosed: true);
        }

        context.DrawGeometry(brush, null, geometry);
    }

    private void OnSegmentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AvaQQMessageSegment.IsVoicePlaying))
            InvalidateVisual();
    }
}
