using System;
using System.Collections.Generic;
using System.Linq;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

internal sealed class WeComMessageFilterOptionSource(QQDatabaseService databaseService) : IMessageFilterOptionSource
{
    public bool CanLoadDateOptions(AvaQQGroup conversation)
    {
        return ConversationTypeClassifier.IsWeCom(conversation);
    }

    public IReadOnlyList<MessageDateFilterOption> LoadDateOptions(AvaQQGroup conversation)
    {
        if (databaseService.FindWeComDatabase(conversation.WeComRoomId) is not { } database)
            return [];
        return database.LoadMessageDates(conversation.WeComRoomId)
            .Select(static day => new MessageDateFilterOption(MessageConversationTime.ClampUnixTime(day.DayStartTime), day.MessageCount))
            .ToArray();
    }

    public bool CanLoadSenderOptions(AvaQQGroup conversation)
    {
        return conversation.ConversationType == AvaConversationType.WeComGroup;
    }

    public IReadOnlyList<MessageSenderFilterOption>? TryLoadSenderOptions(AvaQQGroup conversation)
    {
        if (databaseService.FindWeComDatabase(conversation.WeComRoomId) is not { } database)
            return null;
        return database.LoadSenders(conversation.WeComRoomId)
            .Select(sender => new MessageSenderFilterOption(database.SenderKey(sender.SenderId), sender.DisplayName,
                PlatformId: sender.SenderId.ToString(), PlatformAvatarUrl: sender.AvatarUrl))
            .OrderBy(static sender => sender.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static sender => sender.SenderId)
            .ToArray();
    }
}
