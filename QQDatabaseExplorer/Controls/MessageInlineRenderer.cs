using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media.Immutable;
using MaterialColorUtilities.HCT;
using MaterialColorUtilities.Utils;
using MaterialSymbols;
using MaterialSymbols.Avalonia;
using QQDatabaseExplorer.Models;
using M3Symbol = Material3Expressive.Foundation.Rendering.MaterialSymbol;

namespace QQDatabaseExplorer.Controls;

public static class MessageInlineRenderer
{
    public const char PlaceholderChar = '\uFFFC';

    private const double FaceFontScale = 1.12;
    private const double FaceLineBoxScale = 1.18;
    private const double FaceBaselineScale = 0.88;
    private const double ImageMaxWidth = 240;
    private const double ImageMaxHeight = 180;
    private const double BrokenImageMinWidth = 88;
    private const double BrokenImageMinHeight = 72;
    private const double BrokenImageIconOnlySize = 40;
    private const double BrokenImageSmallWidth = 120;
    private const double BrokenImageSmallHeight = 100;
    // 缺失的图片保持宽高比但不按原尺寸显示, 免得丢了很多文件的备份满屏都是红块
    private const double BrokenImageMaxWidth = 160;
    private const double BrokenImageMaxHeight = 120;
    private const double VideoPlayButtonSize = 48;
    private const double VideoDurationMinWidth = 120;
    private const double VideoDurationMinHeight = 96;

    // 卡片: 1px 描边, 内边距 12, 文字行高按 M3 字体层级 (TitleSmall 20, BodySmall 和 LabelMedium 16)
    private const double MessageCardWidth = 270;
    private const double CardPadding = 12;
    private const double CardBorderThickness = 1;
    private const double CardChromeHeight = 2 * (CardPadding + CardBorderThickness);
    private const double CardTitleHeight = 20;
    private const double CardBodyLineHeight = 16;
    private const double CardSeparatorTopMargin = 10;
    private const double CardSeparatorHeight = 1;
    private const double CardFooterTopMargin = 8;
    private const double CardChevronSize = 18;
    private const double FileIconSize = 40;
    private const double FileIconGlyphSize = 22;
    private const double FileColumnSpacing = 12;
    private const double FileTextSpacing = 2;
    private const double FileCardHeight = CardChromeHeight + FileIconSize;
    private const double ForwardedCardTitleSpacing = 4;
    private const double ForwardedCardFooterHeight = 18;
    private const double SharedContactAvatarSize = 46;
    private const double SharedContactColumnSpacing = 12;
    private const double SharedContactTextSpacing = 2;
    private const double SharedContactFooterHeight = 16;
    private const double MiniAppCardWidth = 320;
    private const double MiniAppHeaderHeight = 20;
    private const double MiniAppHeaderSpacing = 6;
    private const double MiniAppIconSize = 18;
    private const double MiniAppTitleTopMargin = 8;
    private const double MiniAppTitleHeight = 2 * CardTitleHeight;
    private const double MiniAppHostTopMargin = 4;
    private const double MiniAppHostHeight = 18;
    private const double MiniAppPreviewTopMargin = 10;
    private const double MiniAppPreviewHeight = 166;
    private const double MiniAppFooterHeight = 16;
    private const double ReplyPreviewMaxWidth = 560;
    private const double ReplyPreviewMaxHeight = 70;

    // 拉丁字母用 Roboto (随 Material 主题附带), 中文用 Microsoft YaHei UI, 然后是 emoji 字体
    public static readonly FontFamily TextFontFamily = new("fonts:Roboto#Roboto, Microsoft YaHei UI, Segoe UI Emoji, fonts:QQDatabaseExplorerEmoji#Noto Color Emoji");
    public static readonly FontFamily EmojiFontFamily = new("Segoe UI Emoji, fonts:QQDatabaseExplorerEmoji#Noto Color Emoji, fonts:Roboto#Roboto, Microsoft YaHei UI");

    public static readonly AttachedProperty<IReadOnlyList<AvaQQMessageSegment>?> SegmentsProperty =
        AvaloniaProperty.RegisterAttached<MessageSelectableTextBlock, IReadOnlyList<AvaQQMessageSegment>?>(
            "Segments",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> ImageSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "ImageSegment",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> VoiceSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "VoiceSegment",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> VideoSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "VideoSegment",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> FileSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "FileSegment",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> ForwardedMessageSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "ForwardedMessageSegment",
            typeof(MessageInlineRenderer));

    public static readonly AttachedProperty<AvaQQMessageSegment?> MiniAppSegmentProperty =
        AvaloniaProperty.RegisterAttached<Control, AvaQQMessageSegment?>(
            "MiniAppSegment",
            typeof(MessageInlineRenderer));

    static MessageInlineRenderer()
    {
        SegmentsProperty.Changed.AddClassHandler<MessageSelectableTextBlock>((textBlock, e) =>
        {
            textBlock.SetDocument(CreateDocument(textBlock, e.GetNewValue<IReadOnlyList<AvaQQMessageSegment>?>()));
        });
    }

    public static IReadOnlyList<AvaQQMessageSegment>? GetSegments(MessageSelectableTextBlock textBlock)
    {
        return textBlock.GetValue(SegmentsProperty);
    }

    public static void SetSegments(MessageSelectableTextBlock textBlock, IReadOnlyList<AvaQQMessageSegment>? value)
    {
        textBlock.SetValue(SegmentsProperty, value);
    }

    public static AvaQQMessageSegment? GetImageSegment(Control control)
    {
        return control.GetValue(ImageSegmentProperty);
    }

    public static void SetImageSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(ImageSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetVoiceSegment(Control control)
    {
        return control.GetValue(VoiceSegmentProperty);
    }

    public static void SetVoiceSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(VoiceSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetVideoSegment(Control control)
    {
        return control.GetValue(VideoSegmentProperty);
    }

    public static void SetVideoSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(VideoSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetFileSegment(Control control)
    {
        return control.GetValue(FileSegmentProperty);
    }

    public static void SetFileSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(FileSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetForwardedMessageSegment(Control control)
    {
        return control.GetValue(ForwardedMessageSegmentProperty);
    }

    public static void SetForwardedMessageSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(ForwardedMessageSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetMiniAppSegment(Control control)
    {
        return control.GetValue(MiniAppSegmentProperty);
    }

    public static void SetMiniAppSegment(Control control, AvaQQMessageSegment? value)
    {
        control.SetValue(MiniAppSegmentProperty, value);
    }

    public static AvaQQMessageSegment? GetSharedContactSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.SharedContact);
    }

    public static AvaQQMessageSegment? GetMiniAppSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.MiniApp);
    }

    public static IReadOnlyList<AvaQQMessageSegment> CreateCompactPreviewSegments(
        IReadOnlyList<AvaQQMessageSegment> segments,
        int maxTextLength = 80)
    {
        if (segments.Count == 0)
            return [];

        var compactSegments = new List<AvaQQMessageSegment>();
        var remainingTextLength = maxTextLength;
        foreach (var segment in segments)
        {
            if (segment.Type == AvaQQMessageSegmentType.Image)
            {
                var imageText = string.IsNullOrWhiteSpace(segment.DisplayText) ? "[图片]" : segment.DisplayText;
                compactSegments.Add(AvaQQMessageSegment.CreateText(imageText, segment.Tone));
                remainingTextLength -= imageText.Length;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.Voice)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText(segment.DisplayText, segment.Tone));
                remainingTextLength -= segment.DisplayText.Length;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.Video)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText(segment.DisplayText, segment.Tone));
                remainingTextLength -= segment.DisplayText.Length;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.File)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText(segment.DisplayText, segment.Tone));
                remainingTextLength -= segment.DisplayText.Length;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.ForwardedMessage)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText("[转发消息]"));
                remainingTextLength -= 6;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.SharedContact)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText(segment.DisplayText));
                remainingTextLength -= segment.DisplayText.Length;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.MiniApp)
            {
                compactSegments.Add(AvaQQMessageSegment.CreateText(segment.DisplayText, linkUrl: segment.MiniApp?.JumpUrl));
                remainingTextLength -= segment.DisplayText.Length;
                continue;
            }

            var text = segment.DisplayText;
            if (string.IsNullOrEmpty(text))
                continue;

            if (remainingTextLength <= 0)
                break;

            if (text.Length > remainingTextLength)
                text = text[..remainingTextLength] + "...";

            compactSegments.Add(segment.Type == AvaQQMessageSegmentType.Unsupported
                ? AvaQQMessageSegment.CreateUnsupportedText(text)
                : AvaQQMessageSegment.CreateText(text, segment.Tone, segment.LinkUrl));
            remainingTextLength -= text.Length;
        }

        return compactSegments;
    }

    public static Size MeasurePreview(
        MessageSelectableTextBlock textBlock,
        IReadOnlyList<AvaQQMessageSegment>? segments)
    {
        if (segments is null || segments.Count == 0)
            return default;

        var document = CreateDocument(textBlock, CreateCompactPreviewSegments(segments));
        textBlock.SetDocument(document);
        textBlock.Measure(new Size(ReplyPreviewMaxWidth, ReplyPreviewMaxHeight));
        return textBlock.DesiredSize;
    }

    public static MessageRenderDocument CreateDocument(
        MessageSelectableTextBlock textBlock,
        IReadOnlyList<AvaQQMessageSegment>? segments)
    {
        if (segments is null || segments.Count == 0)
            return MessageRenderDocument.Empty;

        var faceMetrics = GetFaceMetrics(textBlock);
        var runs = new List<MessageRenderRun>();
        var copySpans = new List<MessageCopySpan>();
        var mediaSpans = new List<MessageMediaSpan>();
        var logicalText = new StringBuilder();
        var textPosition = 0;
        var needsLineBreak = false;

        foreach (var segment in segments)
        {
            if (segment.Type == AvaQQMessageSegmentType.QQFace &&
                !string.IsNullOrWhiteSpace(segment.FaceAssetPath))
            {
                if (needsLineBreak)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                    needsLineBreak = false;
                }

                AddFace(
                    runs,
                    copySpans,
                    mediaSpans,
                    logicalText,
                    segment.FaceAssetPath,
                    MessageCopyPart.CreateAssetImages(segment.DisplayText, [segment.FaceAssetPath], qqFaceId: segment.FaceId, isBlockImage: false),
                    faceMetrics,
                    ref textPosition);
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.Image)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddImage(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.Voice)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddVoice(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.Video)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddVideo(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.File)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddFile(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.ForwardedMessage &&
                segment.ForwardedMessage is not null)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddForwardedMessage(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.SharedContact &&
                segment.SharedContact is not null)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddSharedContact(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            if (segment.Type == AvaQQMessageSegmentType.MiniApp &&
                segment.MiniApp is not null)
            {
                if (textPosition > 0)
                {
                    AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                }

                AddMiniApp(runs, copySpans, mediaSpans, logicalText, segment, ref textPosition);
                needsLineBreak = true;
                continue;
            }

            var text = segment.DisplayText;
            if (string.IsNullOrEmpty(text))
                continue;

            if (needsLineBreak)
            {
                AddLineBreak(runs, copySpans, logicalText, ref textPosition);
                needsLineBreak = false;
            }

            AddTextSegment(runs, copySpans, mediaSpans, logicalText, segment, text, faceMetrics, ref textPosition);
        }

        return new MessageRenderDocument(logicalText.ToString(), runs, copySpans, mediaSpans);
    }

    public static string GetSelectedText(MessageSelectableTextBlock textBlock)
    {
        return GetSelectedPayload(textBlock).PlainText;
    }

    public static MessageCopyPayload GetSelectedPayload(MessageSelectableTextBlock textBlock)
    {
        var start = textBlock.SelectionStart;
        var end = textBlock.SelectionEnd;
        return start == end
            ? MessageCopyPayload.Empty
            : textBlock.Document.GetPayloadRange(start, end);
    }

    public static MessageCopyPayload GetPayload(MessageSelectableTextBlock textBlock)
    {
        return textBlock.Document.GetPayload();
    }

    public static string? GetLinkUrlAt(MessageSelectableTextBlock textBlock, Point position)
    {
        var hit = textBlock.HitTestText(position);
        return textBlock.Document.GetLinkUrlAt(hit.TextPosition);
    }

    public static AvaQQMessageSegment? GetTextSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        var hit = textBlock.HitTestText(position);
        return textBlock.Document.GetTextSegmentAt(hit.TextPosition);
    }

    public static AvaQQMessageSegment? GetImageSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, imageOnly: true);
    }

    public static AvaQQMessageSegment? GetForwardedMessageSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.ForwardedMessage);
    }

    public static AvaQQMessageSegment? GetVoiceSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.Voice);
    }

    public static AvaQQMessageSegment? GetVideoSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.Video);
    }

    public static AvaQQMessageSegment? GetFileSegmentAt(MessageSelectableTextBlock textBlock, Point position)
    {
        return textBlock.GetMediaSegmentAt(position, MessageMediaKind.File);
    }

    public static AvaQQMessageSegment? GetImageSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = GetImageSegment(control);
            if (segment is null)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetForwardedMessageSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = GetForwardedMessageSegment(control);
            if (segment is null)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetSharedContactSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = control.DataContext as AvaQQMessageSegment;
            if (segment?.Type != AvaQQMessageSegmentType.SharedContact)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetMiniAppSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = control.DataContext as AvaQQMessageSegment;
            if (segment?.Type != AvaQQMessageSegmentType.MiniApp)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetVoiceSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = control.DataContext as AvaQQMessageSegment;
            if (segment?.Type != AvaQQMessageSegmentType.Voice)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetVideoSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = GetVideoSegment(control);
            if (segment is null)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    public static AvaQQMessageSegment? GetFileSegmentByBounds(Visual root, Point position)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            var segment = GetFileSegment(control);
            if (segment is null)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), root);
            if (topLeft is null)
                continue;

            var bounds = new Rect(topLeft.Value, control.Bounds.Size);
            if (bounds.Contains(position))
                return segment;
        }

        return null;
    }

    private static void AddTextSegment(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        string text,
        FaceMetrics faceMetrics,
        ref int textPosition)
    {
        if (!CanReplaceUnicodeEmoji(segment))
        {
            AddTextRun(runs, copySpans, logicalText, segment, text, ref textPosition);
            return;
        }

        var runStart = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var elementIndex = enumerator.ElementIndex;
            var emojiFace = QQFaceCatalog.GetUnicodeEmoji(element);
            var emojiAssetPath = emojiFace?.AssetPath;
            if (string.IsNullOrWhiteSpace(emojiAssetPath))
                continue;

            if (elementIndex > runStart)
            {
                AddTextRun(runs, copySpans, logicalText, segment, text[runStart..elementIndex], ref textPosition);
            }

            AddFace(
                runs,
                copySpans,
                mediaSpans,
                logicalText,
                emojiAssetPath,
                MessageCopyPart.CreateText(element, segment.Tone, segment.LinkUrl),
                faceMetrics,
                ref textPosition);
            runStart = elementIndex + element.Length;
        }

        if (runStart < text.Length)
        {
            AddTextRun(runs, copySpans, logicalText, segment, text[runStart..], ref textPosition);
        }
    }

    private static bool CanReplaceUnicodeEmoji(AvaQQMessageSegment segment)
    {
        return segment.Type == AvaQQMessageSegmentType.Text &&
               segment.Tone == AvaQQMessageSegmentTone.Normal &&
               string.IsNullOrWhiteSpace(segment.LinkUrl);
    }

    private static void AddTextRun(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        string text,
        ref int textPosition)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var copyStart = textPosition;
        var part = MessageCopyPart.CreateText(text, segment.Tone, segment.LinkUrl, segment);
        var foreground = GetRunTone(segment);
        var isLink = segment.LinkUrl is not null;

        if (!EmojiTextRunHelper.MayContainEmojiFontText(text))
        {
            runs.Add(MessageRenderRun.CreateText(textPosition, text, foreground, isLink));
            textPosition += text.Length;
            copySpans.Add(new MessageCopySpan(copyStart, text.Length, part));
            logicalText.Append(text);
            return;
        }

        var runStart = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            if (!EmojiTextRunHelper.ShouldUseEmojiFont(element))
                continue;

            var elementIndex = enumerator.ElementIndex;
            if (elementIndex > runStart)
            {
                var plainText = text[runStart..elementIndex];
                runs.Add(MessageRenderRun.CreateText(textPosition, plainText, foreground, isLink));
                textPosition += plainText.Length;
            }

            runs.Add(MessageRenderRun.CreateEmojiText(textPosition, element, foreground, isLink));
            textPosition += element.Length;
            runStart = elementIndex + element.Length;
        }

        if (runStart < text.Length)
        {
            var plainText = text[runStart..];
            runs.Add(MessageRenderRun.CreateText(textPosition, plainText, foreground, isLink));
            textPosition += plainText.Length;
        }

        copySpans.Add(new MessageCopySpan(copyStart, text.Length, part));
        logicalText.Append(text);
    }

    private static void AddLineBreak(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        StringBuilder logicalText,
        ref int textPosition)
    {
        var lineBreakText = Environment.NewLine;
        runs.Add(MessageRenderRun.CreateText(textPosition, lineBreakText, MessageRenderRunTone.Default, false));
        copySpans.Add(new MessageCopySpan(textPosition, lineBreakText.Length, MessageCopyPart.CreateText(lineBreakText)));
        logicalText.Append(lineBreakText);
        textPosition += lineBreakText.Length;
    }

    private static void AddFace(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        string assetPath,
        MessageCopyPart copyPart,
        FaceMetrics metrics,
        ref int textPosition)
    {
        var media = MessageMediaRun.Face(textPosition, assetPath, copyPart, metrics.FaceSize, metrics.LineBoxSize, metrics.BaselineOffset);
        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddImage(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var isImageDisplayable = IsImageDisplayable(segment);
        var (width, height) = GetImageDisplaySize(segment.ImageWidth, segment.ImageHeight, segment.ImageMaxWidth, segment.ImageMaxHeight);
        if (!isImageDisplayable)
        {
            (width, height) = HasKnownImageSize(segment)
                ? LimitBrokenMediaSize(width, height)
                : (BrokenImageMinWidth, BrokenImageMinHeight);
        }

        var copyPart = MessageCopyPart.CreateImage(
            segment.DisplayText,
            isImageDisplayable ? segment.ImageLocalPath : null,
            segment.Tone);
        var media = MessageMediaRun.Image(textPosition, segment, copyPart, width, height, isImageDisplayable);

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddForwardedMessage(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var copyPart = MessageCopyPart.CreateText(segment.DisplayText);
        var height = GetForwardedCardHeight(segment.ForwardedMessage);
        var media = MessageMediaRun.ForwardedMessage(textPosition, segment, copyPart, MessageCardWidth, height);

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddVoice(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var copyPart = MessageCopyPart.CreateText(segment.DisplayText, segment.Tone);
        var media = MessageMediaRun.Voice(
            textPosition,
            segment,
            copyPart,
            GetVoiceCardWidth(segment),
            VoiceMessageInline.PreferredHeight,
            segment.IsVoiceAvailable);

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddVideo(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var isDisplayable = segment.IsVideoCoverAvailable &&
                            LocalMessageImage.CanDisplayImage(segment.VideoCoverLocalPath);
        var (width, height) = GetImageDisplaySize(segment.ImageWidth, segment.ImageHeight);
        if (!isDisplayable && !HasKnownImageSize(segment))
        {
            width = BrokenImageMinWidth;
            height = BrokenImageMinHeight;
        }
        else if (!isDisplayable && !segment.IsVideoAvailable)
        {
            (width, height) = LimitBrokenMediaSize(width, height);
        }

        var copyPart = MessageCopyPart.CreateFile(
            segment.DisplayText,
            segment.IsVideoAvailable ? segment.VideoLocalPath : null,
            segment.Tone);
        var media = MessageMediaRun.Video(textPosition, segment, copyPart, width, height, isDisplayable);

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddFile(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var copyPart = MessageCopyPart.CreateFile(
            segment.DisplayText,
            segment.IsFileAvailable ? segment.FileLocalPath : null,
            segment.Tone);
        var media = MessageMediaRun.File(textPosition, segment, copyPart, MessageCardWidth, FileCardHeight);

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static double GetVoiceCardWidth(AvaQQMessageSegment segment)
    {
        return VoiceMessageInline.GetPreferredWidth(segment);
    }

    private static void AddSharedContact(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var copyPart = MessageCopyPart.CreateText(segment.DisplayText);
        var media = MessageMediaRun.SharedContact(textPosition, segment, copyPart, MessageCardWidth, GetSharedContactCardHeight(segment.SharedContact));

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static void AddMiniApp(
        List<MessageRenderRun> runs,
        List<MessageCopySpan> copySpans,
        List<MessageMediaSpan> mediaSpans,
        StringBuilder logicalText,
        AvaQQMessageSegment segment,
        ref int textPosition)
    {
        var copyPart = MessageCopyPart.CreateText(segment.DisplayText, linkUrl: segment.MiniApp?.JumpUrl);
        var media = MessageMediaRun.MiniApp(textPosition, segment, copyPart, MiniAppCardWidth, GetMiniAppCardHeight(segment.MiniApp));

        runs.Add(MessageRenderRun.CreateMedia(media));
        copySpans.Add(MessageCopySpan.Placeholder(textPosition, copyPart));
        mediaSpans.Add(new MessageMediaSpan(textPosition, 1, media));
        logicalText.Append(PlaceholderChar);
        textPosition++;
    }

    private static MessageRenderRunTone GetRunTone(AvaQQMessageSegment segment)
    {
        if (!string.IsNullOrWhiteSpace(segment.LinkUrl))
            return MessageRenderRunTone.Link;

        if (segment.Tone == AvaQQMessageSegmentTone.Mention)
            return MessageRenderRunTone.Link;

        return segment.Tone == AvaQQMessageSegmentTone.Warning ||
               segment.Type == AvaQQMessageSegmentType.Unsupported
            ? MessageRenderRunTone.Warning
            : MessageRenderRunTone.Default;
    }

    /// <summary>
    /// 控件用的是默认字体或 Material 字体层级的字体时, 消息文字保留自己的回退链 (中文和 emoji 字体);
    /// 显式指定的其他字体照常使用
    /// </summary>
    public static FontFamily ResolveTextFontFamily(FontFamily fontFamily)
    {
        return Equals(fontFamily, FontFamily.Default) ||
               string.Equals(fontFamily.Name, "Roboto", StringComparison.OrdinalIgnoreCase)
            ? TextFontFamily
            : fontFamily;
    }

    private static FaceMetrics GetFaceMetrics(TextBlock textBlock)
    {
        var fontSize = double.IsFinite(textBlock.FontSize) && textBlock.FontSize > 0
            ? textBlock.FontSize
            : 14;

        var faceSize = double.Ceiling(fontSize * FaceFontScale);
        var lineBoxSize = double.Ceiling(fontSize * FaceLineBoxScale);
        if (lineBoxSize < faceSize)
        {
            lineBoxSize = faceSize;
        }

        var baselineOffset = double.Round(lineBoxSize * FaceBaselineScale, 2);
        return new FaceMetrics(faceSize, lineBoxSize, baselineOffset);
    }

    public static Control CreateMediaControl(MessageMediaRun media)
    {
        return media.Kind switch
        {
            MessageMediaKind.Image => CreateImageControl(media),
            MessageMediaKind.Voice => CreateVoiceControl(media),
            MessageMediaKind.Video => CreateVideoControl(media),
            MessageMediaKind.File => CreateFileControl(media),
            MessageMediaKind.ForwardedMessage => CreateForwardedMessageControl(media),
            MessageMediaKind.SharedContact => CreateSharedContactControl(media),
            MessageMediaKind.MiniApp => CreateMiniAppControl(media),
            _ => CreateFaceControl(media),
        };
    }

    // 以下代码只设置尺寸和结构. 颜色, 圆角和文字样式来自
    // Styles/MessageContent.axaml 里的样式类, 所以换主题或配色时会实时重绘

    private static Control CreateVoiceControl(MessageMediaRun media)
    {
        var segment = media.Segment;
        var control = new VoiceMessageInline
        {
            Segment = segment,
            Margin = new Thickness(0),
            DataContext = segment,
            IsHitTestVisible = false,
            Width = media.Width,
            Height = media.Height,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetVoiceSegment(control, segment);

        return control;
    }

    private static Control CreateVideoControl(MessageMediaRun media)
    {
        var segment = media.Segment;
        if (segment is null || (!media.IsDisplayable && !segment.IsVideoAvailable))
        {
            return CreateBrokenMediaControl(media, MaterialSymbolCodepoint.VideocamOff);
        }

        var content = new Grid
        {
            Width = media.Width,
            Height = media.Height,
            IsHitTestVisible = false,
        };

        if (media.IsDisplayable)
        {
            content.Children.Add(new LocalMessageImage
            {
                SourcePath = media.SourcePath,
                Width = media.Width,
                Height = media.Height,
                MaxWidth = media.Width,
                MaxHeight = media.Height,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
            });
        }

        if (segment.IsVideoAvailable)
        {
            content.Children.Add(CreatePlayButton(VideoPlayButtonSize));
            if (segment.VideoDurationMilliseconds is { } duration && duration > 0 &&
                media.Width >= VideoDurationMinWidth &&
                media.Height >= VideoDurationMinHeight)
            {
                content.Children.Add(CreateVideoDurationBadge(duration));
            }
        }
        else
        {
            content.Children.Add(CreateMissingPill("视频文件未找到"));
        }

        var control = new Border
        {
            Classes = { "msg-video" },
            Width = media.Width,
            Height = media.Height,
            MaxWidth = media.Width,
            MaxHeight = media.Height,
            Margin = new Thickness(0),
            ClipToBounds = true,
            UseLayoutRounding = true,
            IsHitTestVisible = false,
            Child = content,
        };
        if (!media.IsDisplayable)
            control.Classes.Add("no-cover");

        RenderOptions.SetBitmapInterpolationMode(control, BitmapInterpolationMode.HighQuality);
        SetVideoSegment(control, segment);
        return control;
    }

    private static Control CreatePlayButton(double size)
    {
        var iconSize = Math.Round(size * 0.6);
        return new Panel
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                new Border
                {
                    Classes = { "msg-scrim" },
                    CornerRadius = new CornerRadius(size / 2),
                    IsHitTestVisible = false,
                },
                CreateSymbol(MaterialSymbolCodepoint.PlayArrow, iconSize, "msg-play-icon", fill: 1),
            },
        };
    }

    private static Control CreateVideoDurationBadge(int durationMilliseconds)
    {
        var duration = TimeSpan.FromMilliseconds(Math.Max(1000, durationMilliseconds));
        var text = duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{(int)duration.TotalMinutes}:{duration.Seconds:00}";

        return new Panel
        {
            Margin = new Thickness(0, 0, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Children =
            {
                new Border
                {
                    Classes = { "msg-scrim" },
                    CornerRadius = new CornerRadius(999),
                    IsHitTestVisible = false,
                },
                new TextBlock
                {
                    Classes = { "msg-video-duration" },
                    Text = text,
                    Margin = new Thickness(8, 2),
                    IsHitTestVisible = false,
                },
            },
        };
    }

    private static Control CreateMissingPill(string text)
    {
        return new Border
        {
            Classes = { "msg-missing-pill" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
            },
        };
    }

    private static Control CreateFileControl(MessageMediaRun media)
    {
        var segment = media.Segment;
        var contentWidth = GetCardContentWidth(media.Width);
        var textWidth = Math.Max(1, contentWidth - FileIconSize - FileColumnSpacing);
        var fileName = string.IsNullOrWhiteSpace(segment?.FileName)
            ? "文件"
            : segment!.FileName!;
        var isAvailable = segment?.IsFileAvailable == true;
        var subtitle = isAvailable
            ? FormatFileSize(segment!.FileSize)
            : "文件未找到";

        var icon = new Border
        {
            Classes = { "msg-file-icon" },
            Width = FileIconSize,
            Height = FileIconSize,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = CreateSymbol(GetFileSymbol(fileName), FileIconGlyphSize, fill: 1),
        };

        var title = new TextBlock
        {
            Classes = { "msg-card-title" },
            Text = fileName,
            Width = textWidth,
            Height = CardTitleHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };

        var subtitleBlock = new TextBlock
        {
            Classes = { "msg-card-sub" },
            Text = subtitle,
            Width = textWidth,
            Height = CardBodyLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        if (!isAvailable)
            subtitleBlock.Classes.Add("missing");

        var textPanel = new StackPanel
        {
            Spacing = FileTextSpacing,
            Width = textWidth,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                title,
                subtitleBlock,
            },
        };
        Grid.SetColumn(textPanel, 2);

        var control = CreateCard(media, interactive: isAvailable);
        control.DataContext = segment;
        control.Child = new Grid
        {
            Width = contentWidth,
            ColumnDefinitions = new ColumnDefinitions
            {
                new(FileIconSize, GridUnitType.Pixel),
                new(FileColumnSpacing, GridUnitType.Pixel),
                new(1, GridUnitType.Star),
            },
            Children =
            {
                icon,
                textPanel,
            },
        };

        if (segment is not null)
            SetFileSegment(control, segment);

        return control;
    }

    private static MaterialSymbolCodepoint GetFileSymbol(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "pdf" => MaterialSymbolCodepoint.PictureAsPdf,
            "zip" or "rar" or "7z" or "tar" or "gz" or "tgz" or "bz2" or "xz" or "zst" or "cab" or "iso" =>
                MaterialSymbolCodepoint.FolderZip,
            "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "heic" or "heif" or "tif" or "tiff" or "svg" or "ico" or "psd" =>
                MaterialSymbolCodepoint.Image,
            "mp4" or "mkv" or "avi" or "mov" or "wmv" or "flv" or "webm" or "m4v" or "3gp" or "rmvb" =>
                MaterialSymbolCodepoint.Movie,
            "mp3" or "wav" or "flac" or "aac" or "ogg" or "m4a" or "wma" or "amr" or "silk" or "opus" or "ape" =>
                MaterialSymbolCodepoint.AudioFile,
            "doc" or "docx" or "odt" or "rtf" or "txt" or "md" or "wps" or "log" =>
                MaterialSymbolCodepoint.Description,
            "xls" or "xlsx" or "csv" or "ods" or "et" =>
                MaterialSymbolCodepoint.TableChart,
            "ppt" or "pptx" or "odp" or "key" or "dps" =>
                MaterialSymbolCodepoint.Slideshow,
            "c" or "cpp" or "h" or "hpp" or "cs" or "java" or "kt" or "py" or "js" or "ts" or "json" or "xml" or "html" or "htm" or
                "css" or "go" or "rs" or "sh" or "bat" or "ps1" or "lua" or "php" or "rb" or "swift" or "yml" or "yaml" or "toml" or
                "ini" or "sql" =>
                MaterialSymbolCodepoint.Code,
            "apk" or "apks" or "xapk" => MaterialSymbolCodepoint.Android,
            "exe" or "msi" or "dmg" or "pkg" or "deb" or "rpm" or "appimage" => MaterialSymbolCodepoint.InstallDesktop,
            "epub" or "mobi" or "azw3" => MaterialSymbolCodepoint.MenuBook,
            "ttf" or "otf" or "ttc" or "woff" or "woff2" => MaterialSymbolCodepoint.FontDownload,
            _ => MaterialSymbolCodepoint.Draft,
        };
    }

    private static string FormatFileSize(long? size)
    {
        if (size is not > 0)
            return "未知大小";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)size.Value;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{size.Value} {units[unitIndex]}"
            : $"{value:0.#} {units[unitIndex]}";
    }

    private static Control CreateFaceControl(MessageMediaRun media)
    {
        var grid = new Grid
        {
            Width = media.Width,
            Height = media.Height,
            ClipToBounds = false,
            UseLayoutRounding = true,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                new AnimatedAssetImage
                {
                    SourcePath = media.SourcePath,
                    Width = media.Width,
                    Height = media.Width,
                    Stretch = Stretch.Uniform,
                    ClipToBounds = false,
                    IsHitTestVisible = false,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };
        RenderOptions.SetBitmapInterpolationMode(grid, BitmapInterpolationMode.HighQuality);
        return grid;
    }

    private static Control CreateImageControl(MessageMediaRun media)
    {
        if (media.Segment is null || !media.IsDisplayable)
        {
            return CreateBrokenMediaControl(media, MaterialSymbolCodepoint.HideImage);
        }

        var control = new Border
        {
            Classes = { "msg-image" },
            Width = media.Width,
            Height = media.Height,
            MaxWidth = media.Width,
            MaxHeight = media.Height,
            Margin = new Thickness(0, 2, 0, 2),
            ClipToBounds = true,
            UseLayoutRounding = true,
            IsHitTestVisible = false,
            Child = new LocalMessageImage
            {
                SourcePath = media.SourcePath,
                Width = media.Width,
                Height = media.Height,
                MaxWidth = media.Width,
                MaxHeight = media.Height,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
            },
        };
        RenderOptions.SetBitmapInterpolationMode(control, BitmapInterpolationMode.HighQuality);
        SetImageSegment(control, media.Segment);
        return control;
    }

    private static Control CreateBrokenMediaControl(MessageMediaRun media, MaterialSymbolCodepoint symbol)
    {
        var width = media.Width;
        var height = media.Height;
        var compact = height < BrokenImageMinHeight || width < BrokenImageMinWidth;
        var small = height < BrokenImageSmallHeight || width < BrokenImageSmallWidth;
        var iconOnly = height < BrokenImageIconOnlySize || width < BrokenImageIconOnlySize;

        var panel = new StackPanel
        {
            Spacing = compact ? 2 : small ? 4 : 6,
            Margin = new Thickness(compact ? 4 : small ? 8 : 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var iconSize = iconOnly
            ? Math.Max(8, Math.Min(18, Math.Min(width, height) - 4))
            : compact ? 18 : small ? 20 : 24;
        var icon = CreateSymbol(symbol, iconSize, "msg-broken-icon");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(icon);

        if (!iconOnly)
        {
            panel.Children.Add(new TextBlock
            {
                Classes = { "msg-broken-text" },
                Text = GetMediaLabel(media.Segment?.DisplayText ?? media.CopyPart.Text),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = height >= BrokenImageMinHeight ? 2 : 1,
                IsHitTestVisible = false,
            });
        }

        var control = new Border
        {
            Classes = { "msg-broken-media" },
            Width = width,
            Height = height,
            MaxWidth = width,
            MaxHeight = height,
            Margin = new Thickness(0, 2, 0, 2),
            ClipToBounds = true,
            IsHitTestVisible = false,
            Child = panel,
        };
        if (compact)
            control.Classes.Add("compact");

        return control;
    }

    /// <summary>
    /// 媒体段去掉复制用方括号后的显示文字, 例如 "[图片已损坏]" 变成 "图片已损坏"
    /// </summary>
    private static string GetMediaLabel(string? text)
    {
        var label = text?.Trim() ?? string.Empty;
        if (label.Length > 2 && label[0] == '[' && label[^1] == ']')
            label = label[1..^1];

        // 占位块不大, "图片文件未找到" 会被截断, 说成 "图片未找到"
        return label.Replace("文件未找到", "未找到", StringComparison.Ordinal);
    }

    private static Control CreateForwardedMessageControl(MessageMediaRun media)
    {
        var card = media.Segment?.ForwardedMessage;
        var title = string.IsNullOrWhiteSpace(card?.Title) ? "聊天记录" : card!.Title;
        var footer = string.IsNullOrWhiteSpace(card?.Footer) ? "查看转发消息" : card!.Footer;
        var previewLines = GetForwardedPreviewLines(card);
        var contentWidth = GetCardContentWidth(media.Width);

        var grid = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto,Auto"),
            Width = contentWidth,
            IsHitTestVisible = false,
        };

        var titleBlock = new TextBlock
        {
            Classes = { "msg-card-title" },
            Text = title,
            Width = contentWidth,
            Height = CardTitleHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetRow(titleBlock, 0);
        grid.Children.Add(titleBlock);

        var previewPanel = new StackPanel
        {
            Spacing = 0,
            Margin = new Thickness(0, ForwardedCardTitleSpacing, 0, 0),
        };
        foreach (var line in previewLines)
        {
            previewPanel.Children.Add(new TextBlock
            {
                Classes = { "msg-card-sub" },
                Text = line,
                Width = contentWidth,
                Height = CardBodyLineHeight,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        if (previewLines.Length == 0)
        {
            previewPanel.Children.Add(new TextBlock
            {
                Classes = { "msg-card-sub", "empty" },
                Text = "暂无本地预览",
                Width = contentWidth,
                Height = CardBodyLineHeight,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        Grid.SetRow(previewPanel, 1);
        grid.Children.Add(previewPanel);

        var separator = CreateCardDivider(CardSeparatorTopMargin);
        Grid.SetRow(separator, 2);
        grid.Children.Add(separator);

        var footerRow = CreateCardFooter(footer, contentWidth, ForwardedCardFooterHeight, withChevron: true);
        footerRow.Margin = new Thickness(0, CardFooterTopMargin, 0, 0);
        Grid.SetRow(footerRow, 3);
        grid.Children.Add(footerRow);

        var control = CreateCard(media, interactive: true);
        control.Cursor = new Cursor(StandardCursorType.Hand);
        control.Child = grid;

        if (media.Segment is not null)
            SetForwardedMessageSegment(control, media.Segment);

        return control;
    }

    private static string[] GetForwardedPreviewLines(ForwardedMessageCard? card)
    {
        return card?.PreviewLines.Take(3).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray() ?? [];
    }

    private static double GetForwardedCardHeight(ForwardedMessageCard? card)
    {
        // 预览为空时也显示一行 "暂无本地预览"
        var lineCount = Math.Max(1, GetForwardedPreviewLines(card).Length);
        return CardChromeHeight +
               CardTitleHeight +
               ForwardedCardTitleSpacing +
               lineCount * CardBodyLineHeight +
               CardSeparatorTopMargin +
               CardSeparatorHeight +
               CardFooterTopMargin +
               ForwardedCardFooterHeight;
    }

    private static Control CreateSharedContactControl(MessageMediaRun media)
    {
        var card = media.Segment?.SharedContact;
        var title = string.IsNullOrWhiteSpace(card?.Title) ? "名片" : card!.Title;
        var subtitle = card?.Subtitle ?? string.Empty;
        var tag = string.IsNullOrWhiteSpace(card?.Tag) ? "推荐" : card!.Tag;
        var contentWidth = GetCardContentWidth(media.Width);
        var textWidth = Math.Max(1, contentWidth - SharedContactAvatarSize - SharedContactColumnSpacing);
        var subtitleLineCount = GetSharedContactSubtitleLineCount(card);

        var avatar = new Grid
        {
            Width = SharedContactAvatarSize,
            Height = SharedContactAvatarSize,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Classes = { "msg-card-avatar" },
                    CornerRadius = new CornerRadius(SharedContactAvatarSize / 2),
                },
                new AvatarImage
                {
                    SourceUrl = card?.AvatarUrl,
                    Width = SharedContactAvatarSize,
                    Height = SharedContactAvatarSize,
                    Stretch = Stretch.UniformToFill,
                },
            },
        };

        var titleBlock = new TextBlock
        {
            Classes = { "msg-card-title" },
            Text = title,
            Width = textWidth,
            Height = CardTitleHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var subtitleBlock = new TextBlock
        {
            Classes = { "msg-card-sub" },
            Text = subtitle,
            Width = textWidth,
            MaxHeight = subtitleLineCount * CardBodyLineHeight,
            TextWrapping = subtitleLineCount > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = subtitleLineCount,
            IsVisible = !string.IsNullOrWhiteSpace(subtitle),
        };

        var textPanel = new StackPanel
        {
            Spacing = SharedContactTextSpacing,
            Width = textWidth,
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleBlock,
                subtitleBlock,
            },
        };
        Grid.SetColumn(textPanel, 2);

        var body = new Grid
        {
            Width = contentWidth,
            Height = GetSharedContactBodyHeight(card),
            ColumnDefinitions = new ColumnDefinitions
            {
                new(SharedContactAvatarSize, GridUnitType.Pixel),
                new(SharedContactColumnSpacing, GridUnitType.Pixel),
                new(1, GridUnitType.Star),
            },
            ClipToBounds = true,
            Children =
            {
                avatar,
                textPanel,
            },
        };

        var separator = CreateCardDivider(CardSeparatorTopMargin);
        Grid.SetRow(separator, 1);

        var footer = CreateCardFooter(tag, contentWidth, SharedContactFooterHeight, withChevron: false);
        footer.Margin = new Thickness(0, CardFooterTopMargin, 0, 0);
        Grid.SetRow(footer, 2);

        var hasJumpUrl = !string.IsNullOrWhiteSpace(card?.JumpUrl);
        var control = CreateCard(media, interactive: hasJumpUrl);
        control.Cursor = hasJumpUrl ? new Cursor(StandardCursorType.Hand) : null;
        control.DataContext = media.Segment;
        control.Child = new Grid
        {
            Width = contentWidth,
            ClipToBounds = true,
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto"),
            Children =
            {
                body,
                separator,
                footer,
            },
        };

        return control;
    }

    private static double GetSharedContactBodyHeight(SharedContactCard? card)
    {
        return Math.Max(
            SharedContactAvatarSize,
            CardTitleHeight + SharedContactTextSpacing + GetSharedContactSubtitleLineCount(card) * CardBodyLineHeight);
    }

    private static double GetSharedContactCardHeight(SharedContactCard? card)
    {
        return CardChromeHeight +
               GetSharedContactBodyHeight(card) +
               CardSeparatorTopMargin +
               CardSeparatorHeight +
               CardFooterTopMargin +
               SharedContactFooterHeight;
    }

    private static int GetSharedContactSubtitleLineCount(SharedContactCard? card)
    {
        return card?.Kind == SharedContactCardKind.Group ? 2 : 1;
    }

    private static Control CreateMiniAppControl(MessageMediaRun media)
    {
        var card = media.Segment?.MiniApp;
        var appName = string.IsNullOrWhiteSpace(card?.AppName) ? "QQ小程序" : card!.AppName;
        var title = string.IsNullOrWhiteSpace(card?.Title) ? appName : card!.Title;
        var contentWidth = GetCardContentWidth(media.Width);

        var appIcon = new Border
        {
            Classes = { "msg-miniapp-icon" },
            Width = MiniAppIconSize,
            Height = MiniAppIconSize,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            IsHitTestVisible = false,
            Child = new RemoteImage
            {
                SourceUrl = card?.IconUrl,
                Width = MiniAppIconSize,
                Height = MiniAppIconSize,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
            },
        };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = MiniAppHeaderSpacing,
            Width = contentWidth,
            Height = MiniAppHeaderHeight,
            ClipToBounds = true,
            IsHitTestVisible = false,
            Children =
            {
                appIcon,
                new TextBlock
                {
                    Classes = { "msg-card-label" },
                    Text = appName,
                    Width = Math.Max(1, contentWidth - MiniAppIconSize - MiniAppHeaderSpacing),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                },
            },
        };
        Grid.SetRow(header, 0);

        var titleBlock = new TextBlock
        {
            Classes = { "msg-card-title" },
            Text = title,
            Width = contentWidth,
            Height = MiniAppTitleHeight,
            Margin = new Thickness(0, MiniAppTitleTopMargin, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            IsHitTestVisible = false,
        };
        Grid.SetRow(titleBlock, 1);

        var hasHostName = !string.IsNullOrWhiteSpace(card?.HostName);
        var host = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Width = contentWidth,
            Height = MiniAppHostHeight,
            Margin = new Thickness(0, MiniAppHostTopMargin, 0, 0),
            ClipToBounds = true,
            IsVisible = hasHostName,
            IsHitTestVisible = false,
            Children =
            {
                new TextBlock
                {
                    Classes = { "msg-card-sub" },
                    Text = card?.HostName ?? string.Empty,
                    MaxWidth = Math.Max(1, contentWidth - 32),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                },
                CreateBrandBadge("UP", "up"),
            },
        };
        Grid.SetRow(host, 2);

        // 小程序预览图自带画好的播放键, 不再叠加任何东西
        var preview = new Border
        {
            Classes = { "msg-miniapp-preview" },
            Width = contentWidth,
            Height = MiniAppPreviewHeight,
            Margin = new Thickness(0, MiniAppPreviewTopMargin, 0, 0),
            ClipToBounds = true,
            IsHitTestVisible = false,
            Child = new RemoteImage
            {
                SourceUrl = card?.PreviewUrl,
                Width = contentWidth,
                Height = MiniAppPreviewHeight,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
            },
        };
        Grid.SetRow(preview, 3);

        var separator = CreateCardDivider(CardSeparatorTopMargin);
        Grid.SetRow(separator, 4);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Width = contentWidth,
            Height = MiniAppFooterHeight,
            Margin = new Thickness(0, CardFooterTopMargin, 0, 0),
            // 不裁剪: 标记和这一行一样高 (16), 缩放后取整时标记的底边框正好落在裁剪线上被切掉
            ClipToBounds = false,
            IsHitTestVisible = false,
            Children =
            {
                CreateBrandBadge("QQ", "qq"),
                new TextBlock
                {
                    Classes = { "msg-card-label" },
                    Text = "QQ小程序",
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                },
            },
        };
        Grid.SetRow(footer, 5);

        var hasJumpUrl = !string.IsNullOrWhiteSpace(card?.JumpUrl);
        var control = CreateCard(media, interactive: hasJumpUrl);
        control.Cursor = hasJumpUrl ? new Cursor(StandardCursorType.Hand) : null;
        control.DataContext = media.Segment;
        control.Child = new Grid
        {
            Width = contentWidth,
            ClipToBounds = true,
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto,Auto,Auto,Auto"),
            Children =
            {
                header,
                titleBlock,
                host,
                preview,
                separator,
                footer,
            },
        };

        if (media.Segment is not null)
            SetMiniAppSegment(control, media.Segment);

        return control;
    }

    private static Control CreateBrandBadge(string text, string brandClass)
    {
        return new Border
        {
            Classes = { "msg-brand-badge", brandClass },
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            },
        };
    }

    private static double GetMiniAppCardHeight(MiniAppCard? card)
    {
        var hostHeight = string.IsNullOrWhiteSpace(card?.HostName)
            ? 0
            : MiniAppHostTopMargin + MiniAppHostHeight;

        return CardChromeHeight +
               MiniAppHeaderHeight +
               MiniAppTitleTopMargin +
               MiniAppTitleHeight +
               hostHeight +
               MiniAppPreviewTopMargin +
               MiniAppPreviewHeight +
               CardSeparatorTopMargin +
               CardSeparatorHeight +
               CardFooterTopMargin +
               MiniAppFooterHeight;
    }

    /// <summary>
    /// 各种富消息 (文件, 合并转发, 名片, 小程序) 所在的描边卡片.
    /// 内边距和边框宽度在这里设置, 因为上面的卡片高度是按它们算的
    /// </summary>
    private static Border CreateCard(MessageMediaRun media, bool interactive)
    {
        var card = new Border
        {
            Classes = { "msg-card" },
            Width = media.Width,
            Height = media.Height,
            Margin = new Thickness(0),
            Padding = new Thickness(CardPadding),
            BorderThickness = new Thickness(CardBorderThickness),
            ClipToBounds = true,
        };
        if (interactive)
            card.Classes.Add("interactive");

        return card;
    }

    private static double GetCardContentWidth(double cardWidth)
    {
        return Math.Max(1, cardWidth - 2 * (CardPadding + CardBorderThickness));
    }

    private static Border CreateCardDivider(double topMargin)
    {
        return new Border
        {
            Classes = { "msg-card-divider" },
            Height = CardSeparatorHeight,
            Margin = new Thickness(0, topMargin, 0, 0),
            IsHitTestVisible = false,
        };
    }

    private static Control CreateCardFooter(string text, double width, double height, bool withChevron)
    {
        var label = new TextBlock
        {
            Classes = { "msg-card-label" },
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };

        var footer = new DockPanel
        {
            Width = width,
            Height = height,
            LastChildFill = true,
            IsHitTestVisible = false,
        };

        if (withChevron)
        {
            var chevron = CreateSymbol(MaterialSymbolCodepoint.ChevronRight, CardChevronSize, "msg-card-chevron");
            chevron.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(chevron, Dock.Right);
            footer.Children.Add(chevron);
        }

        footer.Children.Add(label);
        return footer;
    }

    private static M3Symbol CreateSymbol(
        MaterialSymbolCodepoint symbol,
        double size,
        string? styleClass = null,
        double fill = 0)
    {
        // 用 M3E 的子类, `m3|MaterialSymbol` 选择器才能匹配. 只注册了 Rounded 字体系列
        var control = new M3Symbol
        {
            Symbol = symbol,
            Style = IconStyle.Rounded,
            Fill = fill,
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        if (styleClass is not null)
            control.Classes.Add(styleClass);

        return control;
    }

    private static bool IsImageDisplayable(AvaQQMessageSegment segment)
    {
        return segment.IsImageAvailable && LocalMessageImage.CanDisplayImage(segment.ImageLocalPath);
    }

    private static bool HasKnownImageSize(AvaQQMessageSegment segment)
    {
        return segment.ImageWidth is > 0 && segment.ImageHeight is > 0;
    }

    private static (double Width, double Height) GetImageDisplaySize(
        int? sourceWidth,
        int? sourceHeight,
        int? maxWidth = null,
        int? maxHeight = null)
    {
        var displayMaxWidth = maxWidth is > 0 ? maxWidth.Value : ImageMaxWidth;
        var displayMaxHeight = maxHeight is > 0 ? maxHeight.Value : ImageMaxHeight;
        var width = sourceWidth is > 0 ? sourceWidth.Value : displayMaxWidth;
        var height = sourceHeight is > 0 ? sourceHeight.Value : displayMaxHeight;
        var scale = Math.Min(displayMaxWidth / width, displayMaxHeight / height);
        if (!double.IsFinite(scale) || scale <= 0)
            scale = 1;

        scale = Math.Min(1, scale);
        return (RoundDisplaySize(width * scale), RoundDisplaySize(height * scale));
    }

    private static (double Width, double Height) LimitBrokenMediaSize(double width, double height)
    {
        var scale = Math.Min(1, Math.Min(BrokenImageMaxWidth / width, BrokenImageMaxHeight / height));
        return (RoundDisplaySize(width * scale), RoundDisplaySize(height * scale));
    }

    private static double RoundDisplaySize(double value)
    {
        return Math.Max(1, Math.Round(value, MidpointRounding.AwayFromZero));
    }

    private readonly record struct FaceMetrics(double FaceSize, double LineBoxSize, double BaselineOffset);
}

/// <summary>
/// 让强调色 (链接, 警告, 语音按钮) 在任何背景上都看得清.
/// 各配色方案在这点上差别很大: 2025 Vibrant 方案里自己的气泡 (PrimaryContainer) 在浅色模式下是中间色调,
/// 深色模式下是浅色, Primary 和 Error 色的链接在上面会看不见. 和背景色调太接近的强调色会沿 tone 轴挪开,
/// 保持色相和 (大部分) 彩度, 仍然看得出是同一种颜色
/// </summary>
internal static class MessageContrast
{
    // M3 的对比度按 tone 差值算: 40 约为 3:1, 50 约为 4.5:1
    public const double TextMinToneDelta = 45;
    public const double ShapeMinToneDelta = 40;
    private const double ColorfulChroma = 16;
    private const double AdjustedMinChroma = 48;

    private static readonly Dictionary<(Color Accent, int BackdropTone, double MinDelta), Color> AccentCache = new();

    /// <summary>
    /// 画在 visual 背后的颜色: 最近一个有不透明纯色背景的祖先, 比如气泡
    /// </summary>
    public static Color? FindBackdrop(Visual visual)
    {
        foreach (var ancestor in visual.GetVisualAncestors())
        {
            var brush = ancestor switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Avalonia.Controls.Primitives.TemplatedControl templated => templated.Background,
                _ => null,
            };

            if (brush is ISolidColorBrush { Color.A: > 0, Opacity: > 0 } solid)
                return solid.Color;
        }

        return null;
    }

    /// <summary>
    /// 在背景上看得清的强调色. 不知道背景时假定背景和文字颜色相反
    /// </summary>
    public static IBrush? ReadableAccent(IBrush? accent, Color? backdrop, IBrush? text, double minToneDelta = TextMinToneDelta)
    {
        if (accent is not ISolidColorBrush accentBrush)
            return accent;

        double backdropTone;
        if (backdrop is { } backdropColor)
            backdropTone = GetTone(backdropColor);
        else if (text is ISolidColorBrush textBrush)
            backdropTone = GetTone(textBrush.Color) < 50 ? 95 : 10;
        else
            return accent;

        var color = ReadableAccent(accentBrush.Color, backdropTone, minToneDelta);
        return color == accentBrush.Color
            ? accent
            : new ImmutableSolidColorBrush(color, accentBrush.Opacity);
    }

    private static Color ReadableAccent(Color accent, double backdropTone, double minToneDelta)
    {
        var key = (accent, (int)Math.Round(backdropTone), minToneDelta);
        if (AccentCache.TryGetValue(key, out var cached))
            return cached;

        var hct = ToHct(accent);
        var result = accent;
        if (Math.Abs(hct.Tone - backdropTone) < minToneDelta)
        {
            // 有余地时留在强调色原来所在的一侧 (比背景深或浅), 否则挪到另一侧
            var darker = backdropTone - minToneDelta;
            var lighter = backdropTone + minToneDelta;
            var target = hct.Tone <= backdropTone
                ? darker >= 0 ? darker : Math.Min(100, lighter)
                : lighter <= 100 ? lighter : Math.Max(0, darker);

            // 调深或调浅会让颜色变淡, 给鲜艳的强调色补回饱和度
            var chroma = hct.Chroma >= ColorfulChroma ? Math.Max(hct.Chroma, AdjustedMinChroma) : hct.Chroma;
            result = FromHct(hct.Hue, chroma, target, accent.A);
        }

        AccentCache[key] = result;
        return result;
    }

    /// <summary>
    /// 画在填充形状上的图标, 会和填充色混在一起时挪到 tone 轴的另一端
    /// </summary>
    public static IBrush? ReadableGlyph(IBrush? glyph, IBrush? fill)
    {
        if (glyph is not ISolidColorBrush glyphBrush || fill is not ISolidColorBrush fillBrush)
            return glyph;

        var glyphHct = ToHct(glyphBrush.Color);
        var fillTone = GetTone(fillBrush.Color);
        if (Math.Abs(glyphHct.Tone - fillTone) >= TextMinToneDelta)
            return glyph;

        var color = FromHct(glyphHct.Hue, glyphHct.Chroma, fillTone < 50 ? 98 : 10, glyphBrush.Color.A);
        return new ImmutableSolidColorBrush(color, glyphBrush.Opacity);
    }

    private static double GetTone(Color color) => ToHct(color).Tone;

    private static Hct ToHct(Color color) => Hct.From(new ArgbColor(255, color.R, color.G, color.B));

    private static Color FromHct(double hue, double chroma, double tone, byte alpha)
    {
        var argb = Hct.From(hue, chroma, tone).ToArgb();
        return Color.FromArgb(alpha, argb.Red, argb.Green, argb.Blue);
    }
}

public sealed class MessageRenderDocument
{
    public static MessageRenderDocument Empty { get; } = new(string.Empty, [], [], []);

    public MessageRenderDocument(
        string text,
        IReadOnlyList<MessageRenderRun> runs,
        IReadOnlyList<MessageCopySpan> copySpans,
        IReadOnlyList<MessageMediaSpan> mediaSpans)
    {
        Text = text;
        Runs = runs;
        CopySpans = copySpans;
        MediaSpans = mediaSpans;
    }

    public string Text { get; }
    public IReadOnlyList<MessageRenderRun> Runs { get; }
    public IReadOnlyList<MessageCopySpan> CopySpans { get; }
    public IReadOnlyList<MessageMediaSpan> MediaSpans { get; }

    public MessageCopyPayload GetPayload()
    {
        return CopySpans.Count == 0
            ? MessageCopyPayload.Empty
            : MessageCopyPayload.FromParts(CopySpans.Select(span => span.Part));
    }

    public MessageCopyPayload GetPayloadRange(int selectionStart, int selectionEnd)
    {
        if (CopySpans.Count == 0)
            return MessageCopyPayload.Empty;

        var start = Math.Min(selectionStart, selectionEnd);
        var end = Math.Max(selectionStart, selectionEnd);
        if (start == end)
            return MessageCopyPayload.Empty;

        var parts = new List<MessageCopyPart>();
        foreach (var span in CopySpans)
        {
            var spanEnd = span.Start + span.Length;
            var overlapStart = Math.Max(start, span.Start);
            var overlapEnd = Math.Min(end, spanEnd);
            if (overlapStart >= overlapEnd)
                continue;

            var overlapLength = overlapEnd - overlapStart;
            if (span.Part.Kind == MessageCopyPartKind.Text && span.Part.Text.Length == span.Length)
            {
                parts.Add(span.Part.WithText(span.Part.Text.Substring(overlapStart - span.Start, overlapLength)));
            }
            else if (overlapLength == span.Length)
            {
                parts.Add(span.Part);
            }
        }

        return MessageCopyPayload.FromParts(parts);
    }

    public string? GetLinkUrlAt(int textPosition)
    {
        foreach (var span in CopySpans)
        {
            if (string.IsNullOrWhiteSpace(span.Part.LinkUrl))
                continue;

            if (textPosition >= span.Start && textPosition < span.Start + span.Length)
                return span.Part.LinkUrl;
        }

        return null;
    }

    public AvaQQMessageSegment? GetTextSegmentAt(int textPosition)
    {
        foreach (var span in CopySpans)
        {
            if (span.Part.Segment is not { Type: AvaQQMessageSegmentType.Text } segment)
                continue;

            if (textPosition >= span.Start && textPosition < span.Start + span.Length)
                return segment;
        }

        return null;
    }

    public MessageMediaRun? GetMediaAt(int textPosition, bool imageOnly)
    {
        foreach (var span in MediaSpans)
        {
            if (textPosition < span.Start || textPosition >= span.Start + span.Length)
                continue;

            if (imageOnly && span.Media.Kind != MessageMediaKind.Image)
                return null;

            return span.Media;
        }

        return null;
    }

    public MessageMediaRun? GetMediaAt(int textPosition, MessageMediaKind kind)
    {
        foreach (var span in MediaSpans)
        {
            if (textPosition < span.Start || textPosition >= span.Start + span.Length)
                continue;

            return span.Media.Kind == kind ? span.Media : null;
        }

        return null;
    }
}

public sealed record MessageRenderRun(
    MessageRenderRunKind Kind,
    int Start,
    string Text,
    MessageRenderRunTone Tone,
    bool IsLink,
    bool UsesEmojiFont,
    MessageMediaRun? Media)
{
    public int Length => Kind == MessageRenderRunKind.Text ? Text.Length : 1;

    public static MessageRenderRun CreateText(int start, string text, MessageRenderRunTone tone, bool isLink)
    {
        return new MessageRenderRun(MessageRenderRunKind.Text, start, text, tone, isLink, false, null);
    }

    public static MessageRenderRun CreateEmojiText(int start, string text, MessageRenderRunTone tone, bool isLink)
    {
        return new MessageRenderRun(MessageRenderRunKind.Text, start, text, tone, isLink, true, null);
    }

    public static MessageRenderRun CreateMedia(MessageMediaRun media)
    {
        return new MessageRenderRun(MessageRenderRunKind.Media, media.Start, MessageInlineRenderer.PlaceholderChar.ToString(), MessageRenderRunTone.Default, false, false, media);
    }
}

/// <summary>
/// 文字段的颜色角色. 控件排版时才把它映射到主题画刷 (LinkForeground, WarningForeground),
/// 所以换主题后文档仍然有效
/// </summary>
public enum MessageRenderRunTone
{
    Default,
    Link,
    Warning,
}

public enum MessageRenderRunKind
{
    Text,
    Media,
}

public sealed record MessageMediaRun(
    MessageMediaKind Kind,
    int Start,
    string? SourcePath,
    AvaQQMessageSegment? Segment,
    MessageCopyPart CopyPart,
    double Width,
    double Height,
    double Baseline,
    bool IsDisplayable)
{
    public static MessageMediaRun Face(
        int start,
        string sourcePath,
        MessageCopyPart copyPart,
        double width,
        double height,
        double baseline)
    {
        return new MessageMediaRun(MessageMediaKind.Face, start, sourcePath, null, copyPart, width, height, baseline, true);
    }

    public static MessageMediaRun Image(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height,
        bool isDisplayable)
    {
        return new MessageMediaRun(MessageMediaKind.Image, start, segment.ImageLocalPath, segment, copyPart, width, height, Math.Round(height / 2, 2), isDisplayable);
    }

    public static MessageMediaRun Video(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height,
        bool isDisplayable)
    {
        return new MessageMediaRun(MessageMediaKind.Video, start, segment.VideoCoverLocalPath, segment, copyPart, width, height, Math.Round(height / 2, 2), isDisplayable);
    }

    public static MessageMediaRun File(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height)
    {
        return new MessageMediaRun(MessageMediaKind.File, start, null, segment, copyPart, width, height, height, true);
    }

    public static MessageMediaRun ForwardedMessage(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height)
    {
        return new MessageMediaRun(MessageMediaKind.ForwardedMessage, start, null, segment, copyPart, width, height, height, true);
    }

    public static MessageMediaRun SharedContact(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height)
    {
        return new MessageMediaRun(MessageMediaKind.SharedContact, start, null, segment, copyPart, width, height, height, true);
    }

    public static MessageMediaRun MiniApp(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height)
    {
        return new MessageMediaRun(MessageMediaKind.MiniApp, start, null, segment, copyPart, width, height, height, true);
    }

    public static MessageMediaRun Voice(
        int start,
        AvaQQMessageSegment segment,
        MessageCopyPart copyPart,
        double width,
        double height,
        bool isDisplayable)
    {
        return new MessageMediaRun(MessageMediaKind.Voice, start, segment.VoiceLocalPath, segment, copyPart, width, height, Math.Round(height * 0.78, 2), isDisplayable);
    }
}

public enum MessageMediaKind
{
    Face,
    Image,
    Voice,
    Video,
    File,
    ForwardedMessage,
    SharedContact,
    MiniApp,
}

public readonly record struct MessageCopySpan(int Start, int Length, MessageCopyPart Part)
{
    public static MessageCopySpan Placeholder(int start, MessageCopyPart part) => new(start, 1, part);
}

public readonly record struct MessageMediaSpan(int Start, int Length, MessageMediaRun Media);
