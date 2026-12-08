using System;
using System.Collections.Generic;
using System.Linq;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

/// <param name="Messages">符合条件的消息, 新的在前</param>
/// <param name="Anchor">已读到的最早一条消息, 下次从它之前接着读</param>
/// <param name="IsExhausted">已经读到会话最早的消息</param>
internal sealed record MessageScanPage(IReadOnlyList<MessageRecord> Messages, MessageRecord? Anchor, bool IsExhausted);

internal sealed class MessageTimelineQuery
{
    private readonly IReadOnlyList<IMessageTimelineProvider> _providers;

    public MessageTimelineQuery(IMessageDatabaseSource databaseSource)
    {
        _providers =
        [
            new PCQQMessageTimelineProvider(
                () => databaseSource.PCQQMessageDatabase,
                () => databaseSource.PCQQSelfUin),
            new AndroidMobileQQMessageTimelineProvider(() => databaseSource.AndroidMobileQQMessageDatabase),
            new IcalinguaMessageTimelineProvider(() => databaseSource.IcalinguaMessageDatabases),
            new WeComMessageTimelineProvider(databaseSource.FindWeComDatabase),
            new NtMessageTimelineProvider(
                () => databaseSource.MessageDatabase,
                () => databaseSource.AndroidMessageDatabase,
                () => databaseSource.NtSelf),
        ];
    }

    public List<MessageRecord> LoadInitialMessages(
        AvaQQGroup conversation,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue = null)
    {
        var provider = GetProvider(conversation);
        return filter.HasContentFilter
            ? LoadLatestWithContentFilter(provider, conversation, pageSize, filter, shouldContinue)
            : provider.LoadLatestMessages(conversation, pageSize, filter);
    }

    public List<MessageRecord> LoadEarliestMessages(
        AvaQQGroup conversation,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue = null)
    {
        var provider = GetProvider(conversation);
        return filter.HasContentFilter
            ? LoadEarliestWithContentFilter(provider, conversation, pageSize, filter, shouldContinue)
            : provider.LoadEarliestMessages(conversation, pageSize, filter);
    }

    public List<MessageRecord> LoadOlderMessages(
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue = null)
    {
        var provider = GetProvider(conversation);
        return filter.HasContentFilter
            ? LoadOlderWithContentFilter(provider, conversation, messageSeq, messageId, pageSize, filter, shouldContinue)
            : provider.LoadOlderMessages(conversation, messageSeq, messageId, pageSize, filter);
    }

    public List<MessageRecord> LoadNewerMessages(
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue = null)
    {
        var provider = GetProvider(conversation);
        return filter.HasContentFilter
            ? LoadNewerWithContentFilter(provider, conversation, messageSeq, messageId, pageSize, filter, shouldContinue)
            : provider.LoadNewerMessages(conversation, messageSeq, messageId, pageSize, filter);
    }

    public List<MessageRecord> LoadNewerOrEqualMessages(
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue = null)
    {
        var provider = GetProvider(conversation);
        return filter.HasContentFilter
            ? LoadNewerOrEqualWithContentFilter(provider, conversation, messageSeq, messageId, pageSize, filter, shouldContinue)
            : provider.LoadNewerOrEqualMessages(conversation, messageSeq, messageId, pageSize, filter);
    }

    public MessageRecord? LoadMessageById(
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        MessageFilterCriteria filter)
    {
        var provider = GetProvider(conversation);
        var message = provider.LoadMessage(conversation, messageSeq, messageId, filter);
        return message is not null && MessageContentFilterMatcher.Matches(conversation, message, filter)
            ? message
            : null;
    }

    public List<MessageRecord> LoadEarliestMessagesForExport(AvaQQGroup conversation, int pageSize)
    {
        return GetProvider(conversation).LoadEarliestMessages(
            conversation,
            pageSize,
            MessageFilterCriteria.Empty);
    }

    public List<MessageRecord> LoadNewerMessagesForExport(
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize)
    {
        return GetProvider(conversation).LoadNewerMessages(
            conversation,
            messageSeq,
            messageId,
            pageSize,
            MessageFilterCriteria.Empty);
    }

    /// <summary>
    /// 从 anchor (为 null 时从最新一条) 往更早的方向逐页读消息, 留下符合 match 的. 找到 targetCount 条,
    /// 读满 maxPages 页或读到最早一条时停下; 下次从返回的 Anchor 接着读. 聊天资源用它扫描整个会话,
    /// 每次只读有限的页数, 不长时间占着数据库
    /// </summary>
    public MessageScanPage ScanOlderMessages(
        AvaQQGroup conversation,
        MessageRecord? anchor,
        MessageFilterCriteria filter,
        Func<MessageRecord, bool> match,
        int pageSize,
        int targetCount,
        int maxPages,
        Func<bool> shouldContinue)
    {
        var provider = GetProvider(conversation);
        var result = new List<MessageRecord>();
        var previousAnchorKey = anchor is null ? string.Empty : CreateAnchorKey(anchor);
        for (var page = 0; page < maxPages && result.Count < targetCount && shouldContinue(); page++)
        {
            var rawPage = anchor is null
                ? provider.LoadLatestMessages(conversation, pageSize, filter)
                : provider.LoadOlderMessages(conversation, anchor.MessageSeq, anchor.MessageId, pageSize, filter);
            foreach (var message in rawPage)
            {
                if (match(message))
                    result.Add(message);
            }

            if (rawPage.Count == 0)
                return new MessageScanPage(OrderDescending(result).ToList(), anchor, true);

            anchor = SelectOldest(rawPage);
            var anchorKey = CreateAnchorKey(anchor);
            if (rawPage.Count < pageSize || string.Equals(anchorKey, previousAnchorKey, StringComparison.Ordinal))
                return new MessageScanPage(OrderDescending(result).ToList(), anchor, true);

            previousAnchorKey = anchorKey;
        }

        return new MessageScanPage(OrderDescending(result).ToList(), anchor, false);
    }

    private IMessageTimelineProvider GetProvider(AvaQQGroup conversation)
    {
        return _providers.First(provider => provider.CanLoad(conversation));
    }

    private static List<MessageRecord> LoadLatestWithContentFilter(
        IMessageTimelineProvider provider,
        AvaQQGroup conversation,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue)
    {
        return LoadWithContentFilter(
            conversation,
            pageSize,
            filter,
            () => provider.LoadLatestMessages(conversation, pageSize, filter),
            oldest => provider.LoadOlderMessages(conversation, oldest.MessageSeq, oldest.MessageId, pageSize, filter),
            SelectOldest,
            OrderAscending,
            shouldContinue);
    }

    private static List<MessageRecord> LoadEarliestWithContentFilter(
        IMessageTimelineProvider provider,
        AvaQQGroup conversation,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue)
    {
        return LoadWithContentFilter(
            conversation,
            pageSize,
            filter,
            () => provider.LoadEarliestMessages(conversation, pageSize, filter),
            newest => provider.LoadNewerMessages(conversation, newest.MessageSeq, newest.MessageId, pageSize, filter),
            SelectNewest,
            OrderAscending,
            shouldContinue);
    }

    private static List<MessageRecord> LoadOlderWithContentFilter(
        IMessageTimelineProvider provider,
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue)
    {
        return LoadWithContentFilter(
            conversation,
            pageSize,
            filter,
            () => provider.LoadOlderMessages(conversation, messageSeq, messageId, pageSize, filter),
            oldest => provider.LoadOlderMessages(conversation, oldest.MessageSeq, oldest.MessageId, pageSize, filter),
            SelectOldest,
            OrderAscending,
            shouldContinue);
    }

    private static List<MessageRecord> LoadNewerWithContentFilter(
        IMessageTimelineProvider provider,
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue)
    {
        return LoadWithContentFilter(
            conversation,
            pageSize,
            filter,
            () => provider.LoadNewerMessages(conversation, messageSeq, messageId, pageSize, filter),
            newest => provider.LoadNewerMessages(conversation, newest.MessageSeq, newest.MessageId, pageSize, filter),
            SelectNewest,
            OrderAscending,
            shouldContinue);
    }

    private static List<MessageRecord> LoadNewerOrEqualWithContentFilter(
        IMessageTimelineProvider provider,
        AvaQQGroup conversation,
        long messageSeq,
        long messageId,
        int pageSize,
        MessageFilterCriteria filter,
        Func<bool>? shouldContinue)
    {
        return LoadWithContentFilter(
            conversation,
            pageSize,
            filter,
            () => provider.LoadNewerOrEqualMessages(conversation, messageSeq, messageId, pageSize, filter),
            newest => provider.LoadNewerMessages(conversation, newest.MessageSeq, newest.MessageId, pageSize, filter),
            SelectNewest,
            OrderAscending,
            shouldContinue);
    }

    private static List<MessageRecord> LoadWithContentFilter(
        AvaQQGroup conversation,
        int pageSize,
        MessageFilterCriteria filter,
        Func<List<MessageRecord>> loadFirstPage,
        Func<MessageRecord, List<MessageRecord>> loadNextPage,
        Func<IReadOnlyList<MessageRecord>, MessageRecord> selectAnchor,
        Func<IEnumerable<MessageRecord>, IOrderedEnumerable<MessageRecord>> orderResult,
        Func<bool>? shouldContinue)
    {
        var result = new List<MessageRecord>(pageSize);
        shouldContinue ??= static () => true;
        if (!shouldContinue())
            return result;

        var rawPage = loadFirstPage();
        var previousAnchorKey = string.Empty;

        while (rawPage.Count > 0)
        {
            AddMatchingMessages(result, conversation, rawPage, filter, pageSize);
            if (result.Count >= pageSize || rawPage.Count < pageSize || !shouldContinue())
                break;

            var anchor = selectAnchor(rawPage);
            var anchorKey = CreateAnchorKey(anchor);
            if (string.Equals(anchorKey, previousAnchorKey, StringComparison.Ordinal))
                break;

            previousAnchorKey = anchorKey;
            rawPage = loadNextPage(anchor);
        }

        return orderResult(result).ToList();
    }

    private static void AddMatchingMessages(
        List<MessageRecord> result,
        AvaQQGroup conversation,
        IEnumerable<MessageRecord> rawPage,
        MessageFilterCriteria filter,
        int pageSize)
    {
        foreach (var message in rawPage)
        {
            if (result.Count >= pageSize)
                break;

            if (MessageContentFilterMatcher.Matches(conversation, message, filter))
                result.Add(message);
        }
    }

    private static string CreateAnchorKey(MessageRecord message)
    {
        return string.Join(':', message.MessageSeq, message.MessageId, message.MessageRandom);
    }

    private static MessageRecord SelectOldest(IReadOnlyList<MessageRecord> messages)
    {
        return messages
            .OrderBy(static message => message.MessageSeq)
            .ThenBy(static message => message.MessageId)
            .First();
    }

    private static MessageRecord SelectNewest(IReadOnlyList<MessageRecord> messages)
    {
        return messages
            .OrderBy(static message => message.MessageSeq)
            .ThenBy(static message => message.MessageId)
            .Last();
    }

    private static IOrderedEnumerable<MessageRecord> OrderAscending(IEnumerable<MessageRecord> messages)
    {
        return messages
            .OrderBy(static message => message.MessageSeq)
            .ThenBy(static message => message.MessageId);
    }

    private static IOrderedEnumerable<MessageRecord> OrderDescending(IEnumerable<MessageRecord> messages)
    {
        return messages
            .OrderByDescending(static message => message.MessageSeq)
            .ThenByDescending(static message => message.MessageId);
    }
}

