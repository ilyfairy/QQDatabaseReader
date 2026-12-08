using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>聊天资源的扫描位置: 下次从这条消息之前接着读</summary>
public sealed class ChatResourceScanCursor
{
    internal ChatResourceScanCursor(MessageScanPage page)
    {
        Page = page;
    }

    internal MessageScanPage Page { get; }
}

/// <param name="ScannedUntil">已经读到的最早一条消息的时间, 用来显示扫描进度</param>
public sealed record ChatResourceScanResult(
    IReadOnlyList<ChatResourceItem> Items,
    ChatResourceScanCursor? Cursor,
    bool IsExhausted,
    DateTime? ScannedUntil);

public partial class MessageTabViewModel
{
    // 每次扫描最多读 10 页原始消息或找到 60 条带资源的消息, 不长时间占着数据库, 消息页的加载可以插进来
    private const int ResourceScanPageSize = 200;
    private const int ResourceScanTargetCount = 60;
    private const int ResourceScanMaxPages = 10;

    public bool CanBrowseResources => SelectedGroup is { } conversation && _databaseAvailability.HasMessageDatabase(conversation);

    public ChatResourceBrowserViewModel? CreateResourceBrowser()
    {
        return SelectedGroup is { } conversation && _databaseAvailability.HasMessageDatabase(conversation)
            ? new ChatResourceBrowserViewModel(this, conversation)
            : null;
    }

    internal static bool SupportsStickerResources(AvaQQGroup conversation) =>
        ChatResourceMessageMatcher.SupportsStickers(conversation);

    /// <summary>从 cursor (为 null 时从最新的消息) 往更早扫描一段, 取出这一类资源, 新的在前</summary>
    internal async Task<ChatResourceScanResult> ScanResourcesAsync(
        AvaQQGroup conversation,
        ChatResourceCategory category,
        ChatResourceScanCursor? cursor,
        int? startTime,
        int? endTimeExclusive,
        CancellationToken cancellationToken)
    {
        var filter = MessageFilterCriteria.Create(startTime, endTimeExclusive, null, null);
        var scan = await _messageDatabaseQueryRunner.RunAsync(
            () => _messageTimelineFacade.ScanOlderMessages(
                conversation,
                cursor?.Page.Anchor,
                filter,
                message => ChatResourceMessageMatcher.Matches(conversation, message, category),
                ResourceScanPageSize,
                ResourceScanTargetCount,
                ResourceScanMaxPages,
                () => !cancellationToken.IsCancellationRequested),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var scannedUntil = scan.Anchor is { MessageTime: > 0 } anchor
            ? DateTimeOffset.FromUnixTimeSeconds(anchor.MessageTime).LocalDateTime
            : (DateTime?)null;
        var nextCursor = new ChatResourceScanCursor(scan);
        if (scan.Messages.Count == 0)
            return new ChatResourceScanResult([], nextCursor, scan.IsExhausted, scannedUntil);

        // 资源页不显示回复引用, 不用去查被回复的消息
        var displayMessages = await _messagePageDisplayBuilder.CreateAsync(
            conversation,
            scan.Messages,
            null,
            new Dictionary<ReplyTargetKey, MessageRecord>());
        cancellationToken.ThrowIfCancellationRequested();

        // QQNT 的群文件在消息里只显示成一行 "[文件]", 没有文件片段, 从原始消息里读文件名和大小
        var qqNtFileRecords = category == ChatResourceCategory.File && ChatResourceMessageMatcher.IsQqNt(conversation)
            ? scan.Messages.GroupBy(static message => message.MessageId).ToDictionary(static group => group.Key, static group => group.First())
            : null;
        var ntDataPath = _qqDatabaseService.NtDataPath;

        // 检查文件是否存在, 读 GIF 文件头都要碰磁盘, 放到后台
        var items = await Task.Run(() => displayMessages
            .OrderByDescending(static message => message.MessageSeq)
            .ThenByDescending(static message => message.MessageId)
            .SelectMany(message =>
            {
                var extracted = ChatResourceExtractor.Extract(message, category).ToList();
                if (extracted.Count == 0 && qqNtFileRecords?.GetValueOrDefault(message.MessageId) is { } record)
                    extracted.AddRange(ChatResourceExtractor.ExtractQqNtFiles(message, record, ntDataPath));
                return extracted;
            })
            .ToArray(), cancellationToken);
        return new ChatResourceScanResult(items, nextCursor, scan.IsExhausted, scannedUntil);
    }

    /// <summary>关掉资源页后跳到资源所在的消息; 消息被当前筛选条件排除时会自动清除筛选</summary>
    internal async Task LocateResourceAsync(AvaQQGroup conversation, ChatResourceItem item)
    {
        if (item.Message is not { MessageId: not 0 } message)
            return;

        await JumpToConversationMessageAsync(conversation, message.MessageId, message.MessageSeq, clearMessageFilter: false);
    }
}
