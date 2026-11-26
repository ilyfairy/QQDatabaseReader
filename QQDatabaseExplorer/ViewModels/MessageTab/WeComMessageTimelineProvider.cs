using System;
using System.Collections.Generic;
using System.Linq;
using QQDatabaseExplorer.Models;
using WeComDatabase.Core;
using WeComDatabase.Core.Models;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

/// <summary>企业微信消息分页；MessageSeq 是发送时间 (秒)，MessageId 是 message_table 行号。</summary>
internal sealed class WeComMessageTimelineProvider(Func<long, WeComMessageReader?> findDatabase) : IMessageTimelineProvider
{
    public bool CanLoad(AvaQQGroup conversation)
    {
        return ConversationTypeClassifier.IsWeCom(conversation);
    }

    public MessageRecord? LoadMessage(AvaQQGroup conversation, long messageSeq, long messageId, MessageFilterCriteria filter)
    {
        return findDatabase(conversation.WeComRoomId) is { } reader && reader.LoadMessage(conversation.WeComRoomId, messageId) is { } message
            ? WeComMessagePayload.ToMessageRecord(message, conversation, reader)
            : null;
    }

    public List<MessageRecord> LoadLatestMessages(AvaQQGroup conversation, int pageSize, MessageFilterCriteria filter)
    {
        return Load(conversation, (reader, room) => reader.LoadLatestMessages(room, pageSize, CreateFilter(reader, filter)));
    }

    public List<MessageRecord> LoadEarliestMessages(AvaQQGroup conversation, int pageSize, MessageFilterCriteria filter)
    {
        return Load(conversation, (reader, room) => reader.LoadEarliestMessages(room, pageSize, CreateFilter(reader, filter)));
    }

    public List<MessageRecord> LoadOlderMessages(AvaQQGroup conversation, long messageSeq, long messageId, int pageSize, MessageFilterCriteria filter)
    {
        return Load(conversation, (reader, room) => reader.LoadOlderMessages(room, new WeComMessageCursor(messageSeq, messageId), pageSize, CreateFilter(reader, filter)));
    }

    public List<MessageRecord> LoadNewerMessages(AvaQQGroup conversation, long messageSeq, long messageId, int pageSize, MessageFilterCriteria filter)
    {
        return Load(conversation, (reader, room) => reader.LoadNewerMessages(room, new WeComMessageCursor(messageSeq, messageId), pageSize, CreateFilter(reader, filter)));
    }

    public List<MessageRecord> LoadNewerOrEqualMessages(AvaQQGroup conversation, long messageSeq, long messageId, int pageSize, MessageFilterCriteria filter)
    {
        return LoadNewerMessages(conversation, messageSeq, messageId - 1, pageSize, filter);
    }

    private List<MessageRecord> Load(AvaQQGroup conversation, Func<WeComMessageReader, long, IReadOnlyList<WeComMessage>> load)
    {
        if (findDatabase(conversation.WeComRoomId) is not { } reader)
            return [];
        return load(reader, conversation.WeComRoomId).Select(message => WeComMessagePayload.ToMessageRecord(message, conversation, reader)).ToList();
    }

    /// <summary>显示层的发送者编号是 32 位映射值，换回企业微信的用户编号。</summary>
    private static WeComMessageFilter? CreateFilter(WeComMessageReader reader, MessageFilterCriteria filter)
    {
        var query = filter.ToQueryFilter();
        if (query.IsEmpty)
            return null;
        long[] senders = query.SenderIds.Select(reader.SenderFromKey).OfType<long>().ToArray();
        // 选中的发送者都不在这个账号里时不能退化成“不筛选发送者”。
        if (query.SenderIds.Count > 0 && senders.Length == 0)
            senders = [long.MinValue];
        return new WeComMessageFilter(
            query.StartTime,
            query.EndTimeExclusive,
            query.SelectedDayStartTimes.Select(static day => (long)day).ToArray(),
            senders);
    }
}
