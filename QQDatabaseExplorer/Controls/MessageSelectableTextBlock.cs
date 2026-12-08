using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering;
using Avalonia.Utilities;
using Avalonia.VisualTree;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.Controls;

public class MessageSelectableTextBlock : SelectableTextBlock, ICustomHitTest
{
    private const double TextWrapSlack = 1;
    private const double ClickMovementThreshold = 4;
    private static readonly Cursor IBeamCursor = new(StandardCursorType.Ibeam);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);

    private readonly Dictionary<MessageMediaRun, Control> _mediaControls = new();
    private readonly Dictionary<MessageMediaRun, Rect> _mediaBounds = new();

    private TopLevel? _keyboardHost;
    private Color? _layoutBackdrop;
    private bool _hasAccentRuns;
    private bool _isOpeningLink;
    private bool _isPointerOver;
    private Point? _voicePointerPressedPosition;
    private AvaQQMessageSegment? _voicePointerPressedSegment;
    private Point _lastPointerPosition;

    static MessageSelectableTextBlock()
    {
        BackgroundProperty.OverrideDefaultValue<MessageSelectableTextBlock>(Brushes.Transparent);
        CursorProperty.OverrideDefaultValue<MessageSelectableTextBlock>(IBeamCursor);
        TextAlignmentProperty.OverrideDefaultValue<MessageSelectableTextBlock>(TextAlignment.Left);
    }

    /// <summary>
    /// 链接和 @提及 的颜色. 由主题 (Styles/MessageContent.axaml) 设置, 换配色时文字会重绘
    /// </summary>
    public static readonly StyledProperty<IBrush?> LinkForegroundProperty =
        AvaloniaProperty.Register<MessageSelectableTextBlock, IBrush?>(nameof(LinkForeground));

    /// <summary>
    /// 警告和不支持内容的颜色, 即主题的 error 角色
    /// </summary>
    public static readonly StyledProperty<IBrush?> WarningForegroundProperty =
        AvaloniaProperty.Register<MessageSelectableTextBlock, IBrush?>(nameof(WarningForeground));

    public IBrush? LinkForeground
    {
        get => GetValue(LinkForegroundProperty);
        set => SetValue(LinkForegroundProperty, value);
    }

    public IBrush? WarningForeground
    {
        get => GetValue(WarningForegroundProperty);
        set => SetValue(WarningForegroundProperty, value);
    }

    public MessageRenderDocument Document { get; private set; } = MessageRenderDocument.Empty;

    public event EventHandler<VoiceSegmentPressedEventArgs>? VoiceSegmentPressed;

    public bool HitTest(Point point)
    {
        // Avalonia normally hit-tests TextBlock by rendered glyphs. Messages need
        // browser-like selection where line whitespace and bubble padding can start a drag.
        return new Rect(Bounds.Size).Contains(point);
    }

    internal void SetDocument(MessageRenderDocument document)
    {
        Document = document;
        Text = document.Text;

        var selectionStart = Math.Clamp(SelectionStart, 0, document.Text.Length);
        var selectionEnd = Math.Clamp(SelectionEnd, 0, document.Text.Length);
        SetCurrentValue(SelectionStartProperty, selectionStart);
        SetCurrentValue(SelectionEndProperty, selectionEnd);

        SynchronizeMediaControls();
        InvalidateTextLayout();
    }

    public TextHitTestResult HitTestText(Point position)
    {
        var textPoint = position - GetTextOrigin();
        return TextLayout.HitTestPoint(textPoint);
    }

    public AvaQQMessageSegment? GetMediaSegmentAt(Point position, bool imageOnly)
    {
        var media = GetMediaAt(position, imageOnly);
        return media?.Segment;
    }

    public AvaQQMessageSegment? GetMediaSegmentAt(Point position, MessageMediaKind kind)
    {
        var media = kind == MessageMediaKind.Voice
            ? GetVoiceMediaAt(position)
            : GetMediaAt(position, kind);
        return media?.Segment;
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        // 链接和警告颜色要和文字背后的颜色 (气泡) 比对
        _layoutBackdrop = MessageContrast.FindBackdrop(this);

        var fontFamily = MessageInlineRenderer.ResolveTextFontFamily(FontFamily);
        var typeface = new Typeface(fontFamily, FontStyle, FontWeight, FontStretch);

        var defaultProperties = new GenericTextRunProperties(
            typeface,
            FontSize,
            TextDecorations,
            Foreground,
            fontFeatures: FontFeatures);

        // 字体层级设了固定行高 (BodyLarge 24), 会把含图片, 语音
        // 或卡片的行裁成这个高度. 这类文档改用随最高文字段增长的自然行高
        var lineHeight = HasBlockMedia() ? double.NaN : LineHeight;

        var textRuns = BuildTextRuns(defaultProperties);
        var textStyleOverrides = BuildSelectionStyleOverrides(typeface);
        var textSource = new MessageTextSource(textRuns, textStyleOverrides);
        var maxSize = GetFormatterMaxSize();

        var layout = Layout(lineHeight);
        // 装饰字符 (颜文字里的泰文, 爪哇文等) 用的后备字体比行高高, 固定行高下会画出行框被裁掉, 改用自然行高
        if (!double.IsNaN(lineHeight) && TextInkFit.Overflows(layout))
        {
            layout.Dispose();
            layout = Layout(double.NaN);
        }

        return layout;

        TextLayout Layout(double height)
        {
            var paragraphProperties = new GenericTextParagraphProperties(
                FlowDirection,
                TextAlignment,
                true,
                false,
                defaultProperties,
                TextWrapping,
                height,
                0,
                LetterSpacing);

            return new TextLayout(
                textSource,
                paragraphProperties,
                TextTrimming,
                maxSize.Width,
                maxSize.Height,
                MaxLines);
        }
    }

    private bool HasBlockMedia()
    {
        foreach (var span in Document.MediaSpans)
        {
            if (span.Media.Kind != MessageMediaKind.Face)
                return true;
        }

        return false;
    }

    private Size GetFormatterMaxSize()
    {
        var maxSize = GetMaxSizeFromConstraint();

        if (TextWrapping == TextWrapping.NoWrap ||
            !double.IsFinite(maxSize.Width) ||
            maxSize.Width <= 0)
        {
            return maxSize;
        }

        // 排版宽度留一点余量. 气泡按文字的自然宽度排列, 之后重新排版 (比如选中文字) 用的是排列后的宽度,
        // 经过像素取整可能比文字略窄, 最后一个字会被折到下一行, 而这一行超出控件高度被裁掉, 看起来就是字没了.
        // 表情等占位段在右边缘正好等于段落宽度时也会被折行 (Avalonia 12), 同样靠这个余量避免
        return maxSize.WithWidth(maxSize.Width + TextWrapSlack);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);

        foreach (var (media, control) in _mediaControls)
        {
            control.Measure(new Size(media.Width, media.Height));
        }

        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        ArrangeMediaControls();
        return arranged;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _voicePointerPressedPosition = null;
        _voicePointerPressedSegment = null;

        var pressedPosition = e.GetPosition(this);
        var pressedMedia = GetVoiceMediaAt(pressedPosition);

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            pressedMedia?.Segment is { IsVoiceAvailable: true } voiceSegment)
        {
            _voicePointerPressedPosition = pressedPosition;
            _voicePointerPressedSegment = voiceSegment;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            MessageInlineRenderer.GetLinkUrlAt(this, e.GetPosition(this)) is { Length: > 0 } url)
        {
            e.Handled = true;
            e.PreventGestureRecognition();
            _isOpeningLink = true;
            e.Pointer.Capture(this);
            _ = OpenLinkAsync(url);
            return;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_isOpeningLink)
        {
            e.Handled = true;
            e.PreventGestureRecognition();
            return;
        }

        base.OnPointerMoved(e);
        _lastPointerPosition = e.GetPosition(this);
        UpdateCursor(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_isOpeningLink)
        {
            _isOpeningLink = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            e.PreventGestureRecognition();
            return;
        }

        if (_voicePointerPressedPosition is { } pressedPosition &&
            _voicePointerPressedSegment is { IsVoiceAvailable: true } voiceSegment)
        {
            var releasePosition = e.GetPosition(this);
            _voicePointerPressedPosition = null;
            _voicePointerPressedSegment = null;
            var releaseMedia = GetVoiceMediaAt(releasePosition);
            var distance = Distance(pressedPosition, releasePosition);

            if (distance <= ClickMovementThreshold &&
                releaseMedia?.Segment == voiceSegment)
            {
                e.Pointer.Capture(null);
                e.Handled = true;
                e.PreventGestureRecognition();
                VoiceSegmentPressed?.Invoke(this, new VoiceSegmentPressedEventArgs(voiceSegment));
                return;
            }
        }

        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _isOpeningLink = false;
        _voicePointerPressedPosition = null;
        _voicePointerPressedSegment = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _isPointerOver = true;
        _lastPointerPosition = e.GetPosition(this);
        AttachKeyboardHost();
        UpdateCursor(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerOver = false;
        DetachKeyboardHost();
        Cursor = IBeamCursor;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 回收复用的控件可能落到另一种颜色的气泡里, 要重新检查强调色
        if (_hasAccentRuns)
            InvalidateTextLayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachKeyboardHost();
        _isPointerOver = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsCopyGesture(e) && TryCopySelectedPayload())
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
        UpdateCursorForKeyboard(e.KeyModifiers);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        UpdateCursorForKeyboard(e.KeyModifiers);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == FontSizeProperty ||
            change.Property == FontFamilyProperty ||
            change.Property == FontWeightProperty ||
            change.Property == FontStyleProperty ||
            change.Property == FontStretchProperty ||
            change.Property == ForegroundProperty ||
            change.Property == TextWrappingProperty ||
            change.Property == PaddingProperty ||
            change.Property == LineHeightProperty ||
            change.Property == LineSpacingProperty ||
            change.Property == TextAlignmentProperty ||
            change.Property == TextTrimmingProperty ||
            change.Property == MaxLinesProperty)
        {
            var segments = MessageInlineRenderer.GetSegments(this);
            if (segments is not null)
            {
                SetDocument(MessageInlineRenderer.CreateDocument(this, segments));
            }
        }
        else if (change.Property == LinkForegroundProperty ||
                 change.Property == WarningForegroundProperty)
        {
            // 文字段颜色在构建排版时才确定, 所以只需重建排版
            InvalidateTextLayout();
        }
    }

    private IReadOnlyList<TextRun> BuildTextRuns(TextRunProperties defaultProperties)
    {
        if (Document.Runs.Count == 0)
            return [];

        var textRuns = new List<TextRun>(Document.Runs.Count);
        _hasAccentRuns = false;
        foreach (var run in Document.Runs)
        {
            _hasAccentRuns |= run.Tone != MessageRenderRunTone.Default;
            if (run.Kind == MessageRenderRunKind.Text)
            {
                textRuns.Add(new TextCharacters(run.Text, CreateRunProperties(defaultProperties, run)));
                continue;
            }

            if (run.Media is { } media)
            {
                textRuns.Add(new MessageMediaTextRun(media, CreateRunProperties(defaultProperties, run)));
            }
        }

        return textRuns;
    }

    private TextRunProperties CreateRunProperties(TextRunProperties defaultProperties, MessageRenderRun run)
    {
        var foreground = GetRunForeground(run.Tone);
        if (foreground is null && !run.IsLink && !run.UsesEmojiFont)
            return defaultProperties;

        var typeface = run.UsesEmojiFont
            ? new Typeface(MessageInlineRenderer.EmojiFontFamily, FontStyle, FontWeight, FontStretch)
            : defaultProperties.Typeface;

        return new GenericTextRunProperties(
            typeface,
            defaultProperties.FontRenderingEmSize,
            run.IsLink ? Avalonia.Media.TextDecorations.Underline : TextDecorations,
            foreground ?? defaultProperties.ForegroundBrush,
            defaultProperties.BackgroundBrush,
            defaultProperties.BaselineAlignment,
            defaultProperties.CultureInfo,
            defaultProperties.FontFeatures);
    }

    private IBrush? GetRunForeground(MessageRenderRunTone tone)
    {
        var accent = tone switch
        {
            MessageRenderRunTone.Link => LinkForeground,
            MessageRenderRunTone.Warning => WarningForeground,
            _ => null,
        };

        return accent is null ? null : MessageContrast.ReadableAccent(accent, _layoutBackdrop, Foreground);
    }

    private IReadOnlyList<ValueSpan<TextRunProperties>>? BuildSelectionStyleOverrides(Typeface typeface)
    {
        var selectionStart = SelectionStart;
        var selectionEnd = SelectionEnd;
        var start = Math.Min(selectionStart, selectionEnd);
        var length = Math.Max(selectionStart, selectionEnd) - start;

        if (length <= 0 || SelectionForegroundBrush is null)
            return null;

        return
        [
            new ValueSpan<TextRunProperties>(
                start,
                length,
                new GenericTextRunProperties(
                    typeface,
                    FontSize,
                    foregroundBrush: SelectionForegroundBrush,
                    fontFeatures: FontFeatures))
        ];
    }

    private void SynchronizeMediaControls()
    {
        var currentMedia = Document.MediaSpans.Select(span => span.Media).ToHashSet();

        foreach (var pair in _mediaControls.ToArray())
        {
            if (currentMedia.Contains(pair.Key))
                continue;

            VisualChildren.Remove(pair.Value);
            LogicalChildren.Remove(pair.Value);
            _mediaControls.Remove(pair.Key);
            _mediaBounds.Remove(pair.Key);
        }

        foreach (var media in currentMedia)
        {
            if (_mediaControls.ContainsKey(media))
                continue;

            var control = MessageInlineRenderer.CreateMediaControl(media);
            _mediaControls.Add(media, control);
            VisualChildren.Add(control);
            LogicalChildren.Add(control);
        }
    }

    private void ArrangeMediaControls()
    {
        _mediaBounds.Clear();

        var textOrigin = GetTextOrigin();
        foreach (var line in TextLayout.TextLines)
        {
            var currentX = textOrigin.X + line.Start;
            foreach (var run in line.TextRuns)
            {
                if (run is MessageMediaTextRun mediaRun &&
                    _mediaControls.TryGetValue(mediaRun.Media, out var control))
                {
                    var offsetY = GetBaselineOffset(line, mediaRun);
                    var point = new Point(currentX, textOrigin.Y + GetLineTop(line) + offsetY);
                    var rect = new Rect(point, mediaRun.Size);
                    control.Arrange(rect);
                    _mediaBounds[mediaRun.Media] = rect;
                    currentX += mediaRun.Size.Width;
                    continue;
                }

                if (run is DrawableTextRun drawable)
                {
                    currentX += drawable.Size.Width;
                }
            }
        }
    }

    private Point GetTextOrigin()
    {
        var padding = Padding;
        if (UseLayoutRounding)
        {
            var scale = LayoutHelper.GetLayoutScale(this);
            padding = LayoutHelper.RoundLayoutThickness(padding, scale);
        }

        var top = padding.Top;
        var textHeight = TextLayout.Height;

        if (Bounds.Height < textHeight)
        {
            switch (VerticalAlignment)
            {
                case VerticalAlignment.Center:
                    top += (Bounds.Height - textHeight) / 2;
                    break;
                case VerticalAlignment.Bottom:
                    top += Bounds.Height - textHeight;
                    break;
            }
        }

        return new Point(padding.Left, top);
    }

    private double GetLineTop(TextLine targetLine)
    {
        var y = 0d;
        foreach (var line in TextLayout.TextLines)
        {
            if (ReferenceEquals(line, targetLine))
                return y;

            y += line.Height;
        }

        return y;
    }

    private static double GetBaselineOffset(TextLine textLine, DrawableTextRun textRun)
    {
        var baseline = textRun.Baseline;
        var baselineAlignment = textRun.Properties?.BaselineAlignment;

        var baselineOffset = -baseline;

        switch (baselineAlignment)
        {
            case BaselineAlignment.Baseline:
                baselineOffset += textLine.Baseline;
                break;
            case BaselineAlignment.Top:
            case BaselineAlignment.TextTop:
                baselineOffset += textLine.Height - textLine.Extent + textRun.Size.Height / 2;
                break;
            case BaselineAlignment.Center:
                baselineOffset += textLine.Height / 2 + baseline - textRun.Size.Height / 2;
                break;
            case BaselineAlignment.Subscript:
            case BaselineAlignment.Bottom:
            case BaselineAlignment.TextBottom:
                baselineOffset += textLine.Height - textRun.Size.Height + baseline;
                break;
            case BaselineAlignment.Superscript:
                baselineOffset += baseline;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(baselineAlignment), baselineAlignment, null);
        }

        return baselineOffset;
    }

    private static double Distance(Point first, Point second)
    {
        var x = first.X - second.X;
        var y = first.Y - second.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private MessageMediaRun? GetVoiceMediaAt(Point position)
    {
        var media = GetMediaAt(position, MessageMediaKind.Voice);
        if (media is not null)
            return media;

        if (!new Rect(Bounds.Size).Contains(position) ||
            Document.Text.Length != 1 ||
            Document.MediaSpans.Count != 1 ||
            Document.MediaSpans[0].Media.Kind != MessageMediaKind.Voice)
        {
            return null;
        }

        return Document.MediaSpans[0].Media;
    }

    private MessageMediaRun? GetMediaAt(Point position, bool imageOnly)
    {
        foreach (var pair in _mediaBounds)
        {
            if (imageOnly && pair.Key.Kind != MessageMediaKind.Image)
                continue;

            if (pair.Value.Contains(position))
                return pair.Key;
        }

        if (imageOnly)
            return null;

        var hit = HitTestText(position);
        if (!hit.IsInside)
            return null;

        return Document.GetMediaAt(hit.TextPosition, imageOnly);
    }

    private MessageMediaRun? GetMediaAt(Point position, MessageMediaKind kind)
    {
        foreach (var pair in _mediaBounds)
        {
            if (pair.Key.Kind != kind)
                continue;

            if (pair.Value.Contains(position))
                return pair.Key;
        }

        var hit = HitTestText(position);
        if (!hit.IsInside)
            return null;

        return Document.GetMediaAt(hit.TextPosition, kind);
    }

    private void UpdateCursor(PointerEventArgs e)
    {
        UpdateCursorForPosition(e.KeyModifiers, e.GetPosition(this));
    }

    private void UpdateCursorForKeyboard(KeyModifiers keyModifiers)
    {
        if (_isPointerOver)
            UpdateCursorForPosition(keyModifiers, _lastPointerPosition);
    }

    private void UpdateCursorForPosition(KeyModifiers keyModifiers, Point position)
    {
        if (GetMediaAt(position, imageOnly: true) is not null)
        {
            Cursor = ArrowCursor;
            return;
        }

        if (GetVoiceMediaAt(position)?.IsDisplayable == true)
        {
            Cursor = HandCursor;
            return;
        }

        if (GetMediaAt(position, MessageMediaKind.Video) is { Segment.IsVideoAvailable: true })
        {
            Cursor = HandCursor;
            return;
        }

        if (GetMediaAt(position, MessageMediaKind.ForwardedMessage) is not null)
        {
            Cursor = HandCursor;
            return;
        }

        if (GetMediaAt(position, MessageMediaKind.SharedContact) is not null)
        {
            Cursor = HandCursor;
            return;
        }

        if (GetMediaAt(position, MessageMediaKind.MiniApp) is not null)
        {
            Cursor = HandCursor;
            return;
        }

        var isLinkHover = keyModifiers.HasFlag(KeyModifiers.Control) &&
                          MessageInlineRenderer.GetLinkUrlAt(this, position) is { Length: > 0 };
        Cursor = isLinkHover ? HandCursor : IBeamCursor;
    }

    private void AttachKeyboardHost()
    {
        var host = TopLevel.GetTopLevel(this);
        if (ReferenceEquals(host, _keyboardHost))
            return;

        DetachKeyboardHost();
        if (host is null)
            return;

        _keyboardHost = host;
        host.AddHandler(KeyDownEvent, OnHostKeyChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        host.AddHandler(KeyUpEvent, OnHostKeyChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void DetachKeyboardHost()
    {
        if (_keyboardHost is null)
            return;

        _keyboardHost.RemoveHandler(KeyDownEvent, OnHostKeyChanged);
        _keyboardHost.RemoveHandler(KeyUpEvent, OnHostKeyChanged);
        _keyboardHost = null;
    }

    private void OnHostKeyChanged(object? sender, KeyEventArgs e)
    {
        UpdateCursorForKeyboard(e.KeyModifiers);
    }

    private bool TryCopySelectedPayload()
    {
        var payload = MessageInlineRenderer.GetSelectedPayload(this);
        if (!payload.HasContent)
            return false;

        var eventArgs = new RoutedEventArgs(CopyingToClipboardEvent);
        RaiseEvent(eventArgs);
        return eventArgs.Handled;
    }

    private static bool IsCopyGesture(KeyEventArgs e)
    {
        if (Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy is { } copyGestures)
        {
            foreach (var gesture in copyGestures)
            {
                if (gesture.Matches(e))
                    return true;
            }
        }

        return e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control);
    }

    private async Task OpenLinkAsync(string url)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        try
        {
            await launcher.LaunchUriAsync(uri);
        }
        catch
        {
            // Opening a link is best-effort; the message selection state has
            // already been isolated from this pointer sequence.
        }
    }

    private readonly struct MessageTextSource : ITextSource
    {
        private readonly IReadOnlyList<TextRun> _textRuns;
        private readonly IReadOnlyList<ValueSpan<TextRunProperties>>? _textModifier;

        public MessageTextSource(
            IReadOnlyList<TextRun> textRuns,
            IReadOnlyList<ValueSpan<TextRunProperties>>? textModifier)
        {
            _textRuns = textRuns;
            _textModifier = textModifier;
        }

        public TextRun? GetTextRun(int textSourceIndex)
        {
            var currentPosition = 0;

            foreach (var textRun in _textRuns)
            {
                if (textRun.Length == 0)
                    continue;

                if (textSourceIndex >= currentPosition + textRun.Length)
                {
                    currentPosition += textRun.Length;
                    continue;
                }

                if (textRun is TextCharacters textCharacters)
                {
                    var skip = Math.Max(0, textSourceIndex - currentPosition);
                    var properties = ApplyTextStyle(
                        textRun.Text.Slice(skip).Span,
                        textSourceIndex,
                        textCharacters.Properties,
                        _textModifier);

                    return new TextCharacters(textRun.Text.Slice(skip, properties.Length), properties.Value);
                }

                return textRun;
            }

            return new TextEndOfParagraph();
        }

        private static ValueSpan<TextRunProperties> ApplyTextStyle(
            ReadOnlySpan<char> text,
            int firstTextSourceIndex,
            TextRunProperties defaultProperties,
            IReadOnlyList<ValueSpan<TextRunProperties>>? textModifier)
        {
            if (textModifier is null || textModifier.Count == 0)
                return new ValueSpan<TextRunProperties>(firstTextSourceIndex, text.Length, defaultProperties);

            foreach (var modifier in textModifier)
            {
                var modifierEnd = modifier.Start + modifier.Length;
                if (modifierEnd <= firstTextSourceIndex)
                    continue;

                if (modifier.Start > firstTextSourceIndex)
                    return new ValueSpan<TextRunProperties>(
                        firstTextSourceIndex,
                        Math.Min(modifier.Start - firstTextSourceIndex, text.Length),
                        defaultProperties);

                return new ValueSpan<TextRunProperties>(
                    firstTextSourceIndex,
                    Math.Min(modifierEnd - firstTextSourceIndex, text.Length),
                    modifier.Value);
            }

            return new ValueSpan<TextRunProperties>(firstTextSourceIndex, text.Length, defaultProperties);
        }
    }

    private sealed class MessageMediaTextRun : DrawableTextRun
    {
        private static readonly ReadOnlyMemory<char> PlaceholderText = MessageInlineRenderer.PlaceholderChar.ToString().AsMemory();

        // Do not use InlineUIContainer here. Avalonia gives embedded controls
        // Length=1 but Text.Length=0, while SelectableTextBlock selection code
        // is text-length based. A real one-character run keeps layout, hit
        // testing, selection, and copy indexes on the same coordinate system.
        public MessageMediaTextRun(MessageMediaRun media, TextRunProperties properties)
        {
            Media = media;
            Properties = properties;
        }

        public MessageMediaRun Media { get; }
        public override int Length => 1;
        public override ReadOnlyMemory<char> Text => PlaceholderText;
        public override TextRunProperties Properties { get; }
        public override Size Size => new(Media.Width, Media.Height);
        public override double Baseline => Media.Baseline;

        public override void Draw(DrawingContext drawingContext, Point origin)
        {
        }
    }
}

public sealed class VoiceSegmentPressedEventArgs(AvaQQMessageSegment segment) : EventArgs
{
    public AvaQQMessageSegment Segment { get; } = segment;
}
