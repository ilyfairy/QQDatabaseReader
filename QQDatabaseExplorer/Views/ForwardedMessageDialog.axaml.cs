using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels.MessageTab;

namespace QQDatabaseExplorer.Views;

/// <summary>
/// 在窗口内对话框中显示合并转发的聊天记录. 记录里嵌套的合并转发作为同一对话框的下一层打开;
/// 返回 (或 Esc) 回到上一层, 在第一层按 Esc 关闭对话框
/// </summary>
public partial class ForwardedMessageDialog : UserControl
{
    private readonly IClipboardService _clipboard;
    private readonly Stack<(string Title, IReadOnlyList<AvaQQMessage> Messages, Vector Offset)> _levels = new();
    private string _title = string.Empty;
    private IReadOnlyList<AvaQQMessage> _messages = [];

    public ForwardedMessageDialog(
        ForwardedMessageCard card,
        IReadOnlyList<AvaQQMessage> messages)
    {
        InitializeComponent();
        _clipboard = App.Host.Services.GetRequiredService<IClipboardService>();
        ShowLevel(CreateDialogTitle(card.Title), messages.Count > 0 ? messages : CreatePreviewFallback(card));
    }

    /// <summary>请对话框宿主关闭这个对话框</summary>
    public event EventHandler? CloseRequested;

    private void ShowLevel(string title, IReadOnlyList<AvaQQMessage> messages)
    {
        _title = title;
        _messages = messages;
        MessageRowGrouping.Apply(messages);
        TitleText.Text = title;
        SubtitleText.Text = _levels.Count > 0 ? $"第 {_levels.Count + 1} 层 · {messages.Count} 条消息" : $"{messages.Count} 条消息";
        BackButton.IsVisible = _levels.Count > 0;
        MessageItemsControl.ItemsSource = messages;
        MessageScrollViewer.Offset = default;
    }

    private void OpenNested(ForwardedMessageCard card, IReadOnlyList<AvaQQMessage> messages)
    {
        _levels.Push((_title, _messages, MessageScrollViewer.Offset));
        ShowLevel(CreateDialogTitle(card.Title), messages.Count > 0 ? messages : CreatePreviewFallback(card));
    }

    private bool GoBack()
    {
        if (_levels.Count == 0)
            return false;

        var (title, messages, offset) = _levels.Pop();
        ShowLevel(title, messages);
        Dispatcher.UIThread.Post(() => MessageScrollViewer.Offset = offset, DispatcherPriority.Background);
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 没被处理的 Escape 传到对话框时关闭它; 在嵌套层级时改为返回上一层
        if (e.Key == Key.Escape && GoBack())
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void Back_Click(object? sender, RoutedEventArgs e) => GoBack();

    private void Close_Click(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void MessageBubble_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AvaQQMessage message } control)
            return;

        if (FindSourceSelectableTextBlock(e) is { } textBlock)
        {
            OpenMessageTextContextMenu(textBlock, message, e, textBlock);
            return;
        }

        e.Handled = true;
        OpenCopyContextMenu(control, MessageCopyPayload.FromMessage(message), null);
    }

    private void MessageText_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock { DataContext: AvaQQMessage message } textBlock)
            return;

        OpenMessageTextContextMenu(textBlock, message, e, textBlock);
    }

    private async void MessageText_CopyingToClipboard(object? sender, RoutedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock textBlock)
            return;

        var selectedPayload = MessageInlineRenderer.GetSelectedPayload(textBlock);
        if (!selectedPayload.HasContent)
            return;

        e.Handled = true;
        await _clipboard.SetMessagePayloadAsync(this, selectedPayload);
    }

    private void MessageText_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not MessageSelectableTextBlock { DataContext: AvaQQMessage message } textBlock)
            return;

        var forwardedSegment = MessageInlineRenderer.GetForwardedMessageSegmentAt(textBlock, e.GetPosition(textBlock));
        if (forwardedSegment?.ForwardedMessage is { } card)
        {
            e.Handled = true;
            OpenNested(card, message.ForwardedMessages);
            return;
        }

        var miniAppSegment = MessageInlineRenderer.GetMiniAppSegmentAt(textBlock, e.GetPosition(textBlock));
        if (miniAppSegment?.MiniApp?.JumpUrl is { Length: > 0 } miniAppUrl)
        {
            e.Handled = true;
            _ = OpenUriAsync(miniAppUrl);
            return;
        }

        var sharedContactSegment = MessageInlineRenderer.GetSharedContactSegmentAt(textBlock, e.GetPosition(textBlock));
        if (sharedContactSegment?.SharedContact?.JumpUrl is not { Length: > 0 } jumpUrl)
            return;

        e.Handled = true;
        _ = OpenUriAsync(jumpUrl);
    }

    private void OpenMessageTextContextMenu(
        MessageSelectableTextBlock textBlock,
        AvaQQMessage message,
        ContextRequestedEventArgs e,
        Control menuOwner)
    {
        e.Handled = true;

        var selectedPayload = IsContextRequestInsideSelection(textBlock, e)
            ? MessageInlineRenderer.GetSelectedPayload(textBlock)
            : MessageCopyPayload.Empty;
        if (!selectedPayload.HasContent &&
            e.TryGetPosition(textBlock, out var position) &&
            MessageInlineRenderer.GetMiniAppSegmentAt(textBlock, position)?.MiniApp?.JumpUrl is { Length: > 0 } jumpUrl)
        {
            OpenCopyContextMenu(
                menuOwner,
                MessageCopyPayload.FromMessage(message),
                jumpUrl);
            return;
        }

        OpenCopyContextMenu(
            menuOwner,
            selectedPayload.HasContent ? selectedPayload : MessageCopyPayload.FromMessage(message),
            null);
    }

    private void OpenCopyContextMenu(Control owner, MessageCopyPayload copyPayload, string? linkUrl)
    {
        var copyMenuItem = new MenuItem
        {
            Header = "复制",
            IsEnabled = copyPayload.HasContent,
        };
        copyMenuItem.Click += async (_, _) => await _clipboard.SetMessagePayloadAsync(this, copyPayload);

        var copyLinkMenuItem = new MenuItem
        {
            Header = "复制链接",
            IsEnabled = !string.IsNullOrWhiteSpace(linkUrl),
        };
        copyLinkMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(linkUrl))
            {
                await _clipboard.SetTextAsync(linkUrl);
            }
        };

        var items = string.IsNullOrWhiteSpace(linkUrl)
            ? new Control[] { copyMenuItem }
            : [copyMenuItem, copyLinkMenuItem];

        ContextMenuHelper.Open(owner, new ContextMenu { ItemsSource = items });
    }

    private static MessageSelectableTextBlock? FindSourceSelectableTextBlock(ContextRequestedEventArgs e)
    {
        return e.Source switch
        {
            MessageSelectableTextBlock textBlock => textBlock,
            Visual visual => visual.FindAncestorOfType<MessageSelectableTextBlock>(includeSelf: true),
            _ => null,
        };
    }

    private static bool IsContextRequestInsideSelection(MessageSelectableTextBlock textBlock, ContextRequestedEventArgs e)
    {
        if (textBlock.SelectionStart == textBlock.SelectionEnd)
            return false;

        if (!e.TryGetPosition(textBlock, out var position))
            return true;

        var hit = textBlock.HitTestText(position);
        var firstSelection = Math.Min(textBlock.SelectionStart, textBlock.SelectionEnd);
        var lastSelection = Math.Max(textBlock.SelectionStart, textBlock.SelectionEnd);

        return hit.TextPosition >= firstSelection && hit.TextPosition <= lastSelection;
    }

    private async System.Threading.Tasks.Task OpenUriAsync(string url)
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
        }
    }

    private static string CreateDialogTitle(string? cardTitle)
    {
        if (string.IsNullOrWhiteSpace(cardTitle))
            return "群聊的转发记录";

        var title = cardTitle.Trim();
        return title.Contains("聊天记录", StringComparison.Ordinal)
            ? title.Replace("聊天记录", "转发记录", StringComparison.Ordinal)
            : title;
    }

    private static IReadOnlyList<AvaQQMessage> CreatePreviewFallback(ForwardedMessageCard card)
    {
        if (card.PreviewLines.Count == 0)
        {
            return
            [
                new AvaQQMessage
                {
                    Name = "系统",
                    Segments =
                    [
                        AvaQQMessageSegment.CreateUnsupportedText("[本地没有缓存完整转发内容，只能显示卡片摘要]")
                    ],
                    DisplayText = "[本地没有缓存完整转发内容，只能显示卡片摘要]",
                },
            ];
        }

        return card.PreviewLines
            .Select(line =>
            {
                var (name, text) = SplitPreviewLine(line);
                return new AvaQQMessage
                {
                    Name = name,
                    Segments = [AvaQQMessageSegment.CreateText(text)],
                    DisplayText = text,
                    IsHoverTimeVisible = true,
                };
            })
            .ToArray();
    }

    private static (string Name, string Text) SplitPreviewLine(string line)
    {
        var index = line.IndexOf(':');
        if (index <= 0 || index >= line.Length - 1)
            return ("预览", line);

        return (line[..index].Trim(), line[(index + 1)..].TrimStart());
    }
}
