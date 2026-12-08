using System;
using System.Linq;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;

namespace QQDatabaseExplorer.ViewModels;

public partial class MessageTabViewModel
{
    public async Task<MessageCopyPayload> CreateSearchResultCopyPayloadAsync(AvaGroupMessageSearchResult result)
    {
        if (!result.CanLocate)
            return MessageCopyPayload.Empty;

        var conversation = CreateSearchResultConversation(result);
        if (conversation is null || !_databaseAvailability.HasMessageDatabase(conversation))
            return MessageCopyPayload.Empty;

        var page = await _messageDatabaseQueryRunner.RunAsync(() =>
        {
            var targetMessage = LoadSearchResultTargetMessage(conversation, result);
            return targetMessage is null
                ? null
                : _messagePageLoader.CreatePage(conversation, [targetMessage], 1);
        });
        if (page is null)
            return MessageCopyPayload.Empty;

        var messages = await _messagePageDisplayBuilder.CreateAsync(conversation, page);
        var message = messages.FirstOrDefault(message => IsSearchResultTargetMessage(message, result)) ??
                      messages.FirstOrDefault();
        return message is null
            ? MessageCopyPayload.Empty
            : MessageCopyPayload.FromMessage(message);
    }

    public async Task JumpToReplyMessageAsync(AvaQQMessage sourceMessage)
    {
        if (sourceMessage.Reply is not { } reply)
            return;

        var targetConversation = _replyTargetConversationResolver.Resolve(sourceMessage, reply);
        if (targetConversation is not null &&
            targetConversation.ConversationKey != sourceMessage.ConversationKey)
        {
            await JumpToReplyMessageInConversationAsync(targetConversation, reply);
            return;
        }

        if (LoadedReplyTargetFinder.TryFind(
                _messages,
                _conversationList.ActiveConversationKey,
                sourceMessage.ConversationKey,
                sourceMessage.ConversationType,
                reply,
                out var loadedMessage))
        {
            View?.ScrollToMessageIfNeeded(loadedMessage.MessageId);
            return;
        }

        if (IsActiveConversationKey(sourceMessage.ConversationKey) &&
            SelectedGroup?.ConversationKey == sourceMessage.ConversationKey)
        {
            await JumpToMessageInActiveConversationAsync(sourceMessage, reply);
            return;
        }

        if (targetConversation is not null)
        {
            await JumpToReplyMessageInConversationAsync(targetConversation, reply);
            return;
        }

        if (sourceMessage.ConversationType == AvaConversationType.Group)
        {
            await JumpToMessageAsync(
                sourceMessage.GroupId,
                reply.MessageId,
                reply.MessageSeq,
                SelectedGroup?.GroupName);
        }
    }

    public async Task JumpToSystemHintTargetMessageAsync(AvaQQMessage sourceMessage)
    {
        if (sourceMessage.SystemHintTargetMessageSeq <= 0 ||
            !IsActiveConversationKey(sourceMessage.ConversationKey) ||
            SelectedGroup?.ConversationKey != sourceMessage.ConversationKey ||
            !_databaseAvailability.HasQQNtMessageDatabase)
        {
            return;
        }

        var loadedMatches = _messages
            .Where(message => message.MessageSeq == sourceMessage.SystemHintTargetMessageSeq)
            .Take(2)
            .ToArray();
        if (loadedMatches.Length == 1)
        {
            View?.ScrollToMessageIfNeeded(loadedMatches[0].MessageId);
            return;
        }

        var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
            sourceMessage.ConversationType switch
            {
                AvaConversationType.Group when sourceMessage.GroupId != 0 => _jumpTargetResolver.ResolveGroupTarget(
                    sourceMessage.GroupId,
                    [],
                    [],
                    [sourceMessage.SystemHintTargetMessageSeq]),
                AvaConversationType.Private when sourceMessage.PrivateConversationId != 0 => _jumpTargetResolver.ResolvePrivateTarget(
                    sourceMessage.PrivateConversationId,
                    [],
                    [],
                    [sourceMessage.SystemHintTargetMessageSeq]),
                _ => null,
            });

        if (targetMessage is null)
            return;

        var loadVersion = _messageLoadVersion.BeginNext();
        await LoadMessagesAroundAsync(
            SelectedGroup,
            targetMessage.MessageId,
            targetMessage.MessageSeq,
            loadVersion);
    }

    public bool CanClearMessageFilterAndJumpToMessage(AvaQQMessage? message)
    {
        return message is { MessageId: not 0, MessageSeq: > 0 } &&
               HasMessageFilter &&
               SelectedGroup is { } conversation &&
               string.Equals(conversation.ConversationKey, message.ConversationKey, StringComparison.Ordinal);
    }

    public async Task ClearMessageFilterAndJumpToMessageAsync(AvaQQMessage message)
    {
        if (!CanClearMessageFilterAndJumpToMessage(message) ||
            SelectedGroup is not { } conversation)
        {
            return;
        }

        ClearMessageFilter(conversation);
        var loadVersion = _messageLoadVersion.BeginNext();
        await LoadMessagesAroundAsync(conversation, message.MessageId, message.MessageSeq, loadVersion);
    }

    private async Task JumpToReplyMessageInConversationAsync(AvaQQGroup conversation, AvaReplyMessage reply)
    {
        if (ConversationTypeClassifier.IsIcalingua(conversation))
        {
            await JumpToIcalinguaMessageInConversationAsync(conversation, reply);
            return;
        }

        // 企业微信的引用在读取时已经定位到原消息行号；原消息不在库里时为 0，无法跳转。
        if (ConversationTypeClassifier.IsWeCom(conversation))
        {
            if (reply.MessageId != 0)
                await JumpToConversationMessageAsync(conversation, reply.MessageId, reply.MessageSeq, clearMessageFilter: false);
            return;
        }

        if (!_databaseAvailability.HasQQNtMessageDatabase)
        {
            return;
        }

        long messageId;
        long messageSeq;
        switch (conversation.ConversationType)
        {
            case AvaConversationType.Group:
            {
                var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                    _jumpTargetResolver.ResolveGroupTarget(
                        conversation.GroupId,
                        ReplyTargetMatcher.GetReplyMessageIdCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageRandomCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageSeqCandidates(reply, conversation.ConversationType),
                        reply));
                if (targetMessage is null)
                    return;

                messageId = targetMessage.MessageId;
                messageSeq = targetMessage.MessageSeq;
                break;
            }
            case AvaConversationType.Private:
            {
                var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                    _jumpTargetResolver.ResolvePrivateTarget(
                        conversation.PrivateConversationId,
                        ReplyTargetMatcher.GetReplyMessageIdCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageRandomCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageSeqCandidates(reply, conversation.ConversationType),
                        reply));
                if (targetMessage is null)
                    return;

                messageId = targetMessage.MessageId;
                messageSeq = targetMessage.MessageSeq;
                break;
            }
            default:
                return;
        }

        await JumpToConversationMessageAsync(conversation, messageId, messageSeq, clearMessageFilter: false);
    }

    private async Task JumpToMessageInActiveConversationAsync(AvaQQMessage sourceMessage, AvaReplyMessage reply)
    {
        if (sourceMessage.ConversationType == AvaConversationType.Icalingua)
        {
            if (SelectedGroup is not { } selectedGroup)
                return;

            await JumpToIcalinguaMessageInConversationAsync(selectedGroup, reply);
            return;
        }

        if (ConversationTypeClassifier.IsPCQQ(sourceMessage.ConversationType))
        {
            await JumpToPCQQMessageInActiveConversationAsync(sourceMessage, reply);
            return;
        }

        if (ConversationTypeClassifier.IsWeCom(sourceMessage.ConversationType))
        {
            if (SelectedGroup is { } selectedGroup)
                await JumpToReplyMessageInConversationAsync(selectedGroup, reply);
            return;
        }

        if (!_databaseAvailability.HasQQNtMessageDatabase)
            return;

        switch (sourceMessage.ConversationType)
        {
            case AvaConversationType.Group:
            {
                if (sourceMessage.GroupId == 0)
                    return;

                var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                    _jumpTargetResolver.ResolveGroupTarget(
                        sourceMessage.GroupId,
                        ReplyTargetMatcher.GetReplyMessageIdCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageRandomCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageSeqCandidates(reply, sourceMessage.ConversationType),
                        reply));
                if (targetMessage is null)
                    return;

                var loadVersion = _messageLoadVersion.BeginNext();
                await LoadMessagesAroundAsync(SelectedGroup, targetMessage.MessageId, targetMessage.MessageSeq, loadVersion);
                break;
            }
            case AvaConversationType.Private:
            {
                if (sourceMessage.PrivateConversationId == 0)
                    return;

                var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                    _jumpTargetResolver.ResolvePrivateTarget(
                        sourceMessage.PrivateConversationId,
                        ReplyTargetMatcher.GetReplyMessageIdCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageRandomCandidates(reply),
                        ReplyTargetMatcher.GetReplyMessageSeqCandidates(reply, sourceMessage.ConversationType),
                        reply));
                if (targetMessage is null)
                    return;

                var loadVersion = _messageLoadVersion.BeginNext();
                await LoadMessagesAroundAsync(SelectedGroup, targetMessage.MessageId, targetMessage.MessageSeq, loadVersion);
                break;
            }
        }
    }

    private async Task JumpToIcalinguaMessageInConversationAsync(AvaQQGroup conversation, AvaReplyMessage reply)
    {
        var targetMessage = _jumpTargetResolver.ResolveIcalinguaReplyTarget(conversation, reply);
        if (targetMessage is null)
            return;

        await JumpToConversationMessageAsync(
            conversation,
            targetMessage.MessageId,
            targetMessage.MessageSeq,
            clearMessageFilter: false);
    }

    private async Task JumpToPCQQMessageInActiveConversationAsync(AvaQQMessage sourceMessage, AvaReplyMessage reply)
    {
        if (SelectedGroup is not { } selectedGroup)
        {
            return;
        }

        var targetMessage = _jumpTargetResolver.ResolvePCQQReplyTarget(
            selectedGroup,
            reply,
            sourceMessage.ConversationType);
        if (targetMessage is null)
            return;

        var loadVersion = _messageLoadVersion.BeginNext();
        await LoadMessagesAroundAsync(
            selectedGroup,
            targetMessage.MessageId,
            targetMessage.MessageSeq,
            loadVersion);
    }

    public async Task JumpToMessageAsync(uint groupId, long messageId, long messageSeq, string? groupName = null)
    {
        await JumpToMessageAsync(groupId, messageId, messageSeq, groupName, clearMessageFilter: false);
    }

    public async Task JumpToMessageAndClearFilterAsync(uint groupId, long messageId, long messageSeq, string? groupName = null)
    {
        await JumpToMessageAsync(groupId, messageId, messageSeq, groupName, clearMessageFilter: true);
    }

    public async Task JumpToPrivateMessageAsync(
        long conversationId,
        long messageId,
        long messageSeq,
        string? conversationName = null,
        uint peerUin = 0,
        string? peerUid = null)
    {
        await JumpToPrivateMessageAsync(
            conversationId,
            messageId,
            messageSeq,
            conversationName,
            peerUin,
            peerUid,
            clearMessageFilter: false);
    }

    public async Task JumpToPrivateMessageAndClearFilterAsync(
        long conversationId,
        long messageId,
        long messageSeq,
        string? conversationName = null,
        uint peerUin = 0,
        string? peerUid = null)
    {
        await JumpToPrivateMessageAsync(
            conversationId,
            messageId,
            messageSeq,
            conversationName,
            peerUin,
            peerUid,
            clearMessageFilter: true);
    }

    public async Task JumpToIcalinguaMessageAsync(long roomId, long messageId, long messageSeq, string? groupName = null)
    {
        await JumpToIcalinguaMessageAsync(roomId, messageId, messageSeq, groupName, clearMessageFilter: false);
    }

    public async Task JumpToIcalinguaMessageAndClearFilterAsync(long roomId, long messageId, long messageSeq, string? groupName = null)
    {
        await JumpToIcalinguaMessageAsync(roomId, messageId, messageSeq, groupName, clearMessageFilter: true);
    }

    public async Task JumpToPCQQMessageAsync(
        AvaConversationType conversationType,
        uint groupId,
        uint privateUin,
        string? tableName,
        long messageId,
        long messageSeq,
        string? conversationName,
        bool clearMessageFilter)
    {
        if (string.IsNullOrWhiteSpace(tableName) || messageId == 0 || messageSeq <= 0)
            return;

        AvaQQGroup conversation;
        if (conversationType == AvaConversationType.PCQQGroup)
        {
            if (groupId == 0)
                return;

            conversation = _conversationApplier.GetOrCreatePCQQGroup(groupId);
        }
        else if (conversationType == AvaConversationType.PCQQPrivate)
        {
            if (privateUin == 0)
                return;

            conversation = _conversationApplier.GetOrCreatePCQQPrivateConversation(privateUin);
        }
        else
        {
            return;
        }

        conversation.PCQQTableName = tableName;
        if (!string.IsNullOrWhiteSpace(conversationName) && string.IsNullOrWhiteSpace(conversation.GroupName))
            conversation.GroupName = conversationName;

        await JumpToConversationMessageAsync(conversation, messageId, messageSeq, clearMessageFilter);
    }

    public async Task JumpToAndroidMobileQQMessageAsync(
        AvaConversationType conversationType,
        string? peerUin,
        string? tableName,
        long messageId,
        long messageSeq,
        string? conversationName,
        bool clearMessageFilter)
    {
        if (string.IsNullOrWhiteSpace(peerUin) ||
            string.IsNullOrWhiteSpace(tableName) ||
            messageId == 0 ||
            messageSeq <= 0 ||
            conversationType is not (AvaConversationType.AndroidMobileQQGroup or AvaConversationType.AndroidMobileQQPrivate))
        {
            return;
        }

        var conversation = _conversationApplier.GetOrCreateAndroidMobileQQConversation(conversationType, peerUin);
        conversation.AndroidMobileQQTableName = tableName;
        conversation.AndroidMobileQQPeerUin = peerUin;
        if (!string.IsNullOrWhiteSpace(conversationName) && string.IsNullOrWhiteSpace(conversation.GroupName))
            conversation.GroupName = conversationName;

        await JumpToConversationMessageAsync(conversation, messageId, messageSeq, clearMessageFilter);
    }

    public async Task JumpToWeComMessageAsync(AvaGroupMessageSearchResult result, bool clearMessageFilter)
    {
        if (result.WeComRoomId == 0 || result.MessageId == 0 || !ConversationTypeClassifier.IsWeCom(result.ConversationType))
            return;

        var conversation = _conversationApplier.GetOrCreateWeComConversation(result.ConversationType, result.WeComRoomId);
        conversation.WeComConversationId ??= result.WeComConversationId;
        conversation.WeComAvatarUrl ??= result.WeComAvatarUrl;
        if (!string.IsNullOrWhiteSpace(result.GroupName) && string.IsNullOrWhiteSpace(conversation.GroupName))
            conversation.GroupName = result.GroupName;

        await JumpToConversationMessageAsync(conversation, result.MessageId, result.MessageSeq, clearMessageFilter);
    }

    private async Task JumpToIcalinguaMessageAsync(
        long roomId,
        long messageId,
        long messageSeq,
        string? groupName,
        bool clearMessageFilter)
    {
        if (roomId == 0 || messageId == 0 || messageSeq <= 0)
            return;

        var group = _conversationApplier.GetOrCreateIcalinguaConversation(roomId);
        if (!string.IsNullOrWhiteSpace(groupName) && string.IsNullOrWhiteSpace(group.GroupName))
            group.GroupName = groupName;

        await JumpToConversationMessageAsync(group, messageId, messageSeq, clearMessageFilter);
    }

    private async Task JumpToPrivateMessageAsync(
        long conversationId,
        long messageId,
        long messageSeq,
        string? conversationName,
        uint peerUin,
        string? peerUid,
        bool clearMessageFilter)
    {
        if (conversationId == 0 || messageId == 0 || messageSeq <= 0)
            return;

        if (_databaseAvailability.HasQQNtMessageDatabase)
        {
            var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                _jumpTargetResolver.ResolvePrivateTarget(conversationId, [messageId], [], [messageSeq]));
            if (targetMessage is null)
                return;

            messageId = targetMessage.MessageId;
            messageSeq = targetMessage.MessageSeq;
        }

        var group = _conversationApplier.GetOrCreatePrivateConversation(conversationId);
        if (!string.IsNullOrWhiteSpace(conversationName) && string.IsNullOrWhiteSpace(group.GroupName))
            group.GroupName = conversationName;

        if (peerUin != 0)
            group.PrivateUin = peerUin;

        if (!string.IsNullOrWhiteSpace(peerUid))
            group.PrivateUid = peerUid;

        await JumpToConversationMessageAsync(group, messageId, messageSeq, clearMessageFilter);
    }

    private async Task JumpToMessageAsync(
        uint groupId,
        long messageId,
        long messageSeq,
        string? groupName,
        bool clearMessageFilter)
    {
        if (groupId == 0)
            return;

        if (_databaseAvailability.HasQQNtMessageDatabase)
        {
            var targetMessage = await _messageDatabaseQueryRunner.RunAsync(() =>
                _jumpTargetResolver.ResolveGroupTarget(groupId, messageId, messageSeq));
            if (targetMessage is null)
                return;

            messageId = targetMessage.MessageId;
            messageSeq = targetMessage.MessageSeq;
        }

        var group = _conversationApplier.GetOrCreateGroup(groupId);
        if (!string.IsNullOrWhiteSpace(groupName) && string.IsNullOrWhiteSpace(group.GroupName))
        {
            group.GroupName = groupName;
        }

        await JumpToConversationMessageAsync(group, messageId, messageSeq, clearMessageFilter);
    }

    private async Task JumpToConversationMessageAsync(
        AvaQQGroup conversation,
        long messageId,
        long messageSeq,
        bool clearMessageFilter)
    {
        SelectSingleGroup(conversation);
        if (clearMessageFilter)
            ClearMessageFilter(conversation);

        var loadVersion = _messageLoadVersion.BeginNext();
        if (View is not null)
            await View.ScrollToGroupAsync(conversation);

        await LoadMessagesAroundAsync(conversation, messageId, messageSeq, loadVersion);

        // 目标消息被这个会话当前的筛选排除了 (加载到的消息里没有它): 清除筛选再定位一次, 并提示.
        // 以前搜索结果菜单里另有一项 "定位并清除筛选", 没设筛选时两项一样, 合并成这一个
        if (!clearMessageFilter &&
            _messageLoadVersion.IsCurrentVersion(loadVersion) &&
            !_messageFilterState.Get(conversation).IsEmpty &&
            !ContainsLoadedMessage(messageId, messageSeq))
        {
            ClearMessageFilter(conversation);
            var retryVersion = _messageLoadVersion.BeginNext();
            await LoadMessagesAroundAsync(conversation, messageId, messageSeq, retryVersion);
            if (_messageLoadVersion.IsCurrentVersion(retryVersion))
                View?.ShowMessageToast("这条消息被筛选条件排除了, 已清除筛选");
        }
    }

    private bool ContainsLoadedMessage(long messageId, long messageSeq)
    {
        foreach (var message in _messages)
        {
            if (messageId != 0 ? message.MessageId == messageId : message.MessageSeq == messageSeq)
                return true;
        }

        return false;
    }

    private void ClearMessageFilter(AvaQQGroup conversation)
    {
        _messageFilterState.Clear(conversation);
        if (SelectedGroup?.ConversationKey == conversation.ConversationKey)
            MessageFilter = MessageFilterCriteria.Empty;
    }

    private MessageRecord? LoadSearchResultTargetMessage(
        AvaQQGroup conversation,
        AvaGroupMessageSearchResult result)
    {
        if (conversation.ConversationType == AvaConversationType.Group)
        {
            return _databaseAvailability.HasQQNtMessageDatabase
                ? _jumpTargetResolver.ResolveGroupTarget(result.GroupId, result.MessageId, result.MessageSeq)
                : null;
        }

        if (conversation.ConversationType == AvaConversationType.Private)
        {
            return _databaseAvailability.HasQQNtMessageDatabase
                ? _jumpTargetResolver.ResolvePrivateTarget(
                    result.PrivateConversationId,
                    [result.MessageId],
                    [],
                    [result.MessageSeq])
                : null;
        }

        var query = new MessageTimelineQuery(new QQDatabaseServiceMessageDatabaseSource(_qqDatabaseService));
        return query.LoadMessageById(conversation, result.MessageSeq, result.MessageId, MessageFilterCriteria.Empty);
    }

    private static AvaQQGroup? CreateSearchResultConversation(AvaGroupMessageSearchResult result)
    {
        return result.ConversationType switch
        {
            AvaConversationType.Group when result.GroupId != 0 => new AvaQQGroup
            {
                ConversationType = AvaConversationType.Group,
                GroupId = result.GroupId,
                GroupName = result.GroupName,
            },
            AvaConversationType.Private when result.PrivateConversationId != 0 => new AvaQQGroup
            {
                ConversationType = AvaConversationType.Private,
                PrivateConversationId = result.PrivateConversationId,
                PrivateUin = result.PeerUin,
                PrivateUid = result.PeerUid,
                GroupName = result.GroupName,
            },
            AvaConversationType.PCQQGroup when result.GroupId != 0 && !string.IsNullOrWhiteSpace(result.PCQQTableName) => new AvaQQGroup
            {
                ConversationType = AvaConversationType.PCQQGroup,
                GroupId = result.GroupId,
                PCQQTableName = result.PCQQTableName,
                GroupName = result.GroupName,
            },
            AvaConversationType.PCQQPrivate when result.PeerUin != 0 && !string.IsNullOrWhiteSpace(result.PCQQTableName) => new AvaQQGroup
            {
                ConversationType = AvaConversationType.PCQQPrivate,
                PrivateUin = result.PeerUin,
                PCQQTableName = result.PCQQTableName,
                GroupName = result.GroupName,
            },
            AvaConversationType.AndroidMobileQQGroup or AvaConversationType.AndroidMobileQQPrivate
                when !string.IsNullOrWhiteSpace(result.AndroidMobileQQPeerUin) &&
                     !string.IsNullOrWhiteSpace(result.AndroidMobileQQTableName) => new AvaQQGroup
            {
                ConversationType = result.ConversationType,
                GroupId = result.GroupId,
                PrivateUin = result.PeerUin,
                AndroidMobileQQTableName = result.AndroidMobileQQTableName,
                AndroidMobileQQPeerUin = result.AndroidMobileQQPeerUin,
                GroupName = result.GroupName,
            },
            AvaConversationType.Icalingua when result.IcalinguaRoomId != 0 => new AvaQQGroup
            {
                ConversationType = AvaConversationType.Icalingua,
                IcalinguaRoomId = result.IcalinguaRoomId,
                GroupName = result.GroupName,
            },
            AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate when result.WeComRoomId != 0 => new AvaQQGroup
            {
                ConversationType = result.ConversationType,
                WeComRoomId = result.WeComRoomId,
                WeComConversationId = result.WeComConversationId,
                WeComAvatarUrl = result.WeComAvatarUrl,
                GroupName = result.GroupName,
            },
            _ => null,
        };
    }

    private static bool IsSearchResultTargetMessage(AvaQQMessage message, AvaGroupMessageSearchResult result)
    {
        return message.MessageId == result.MessageId ||
               message.MessageSeq == result.MessageSeq &&
               result.ConversationType switch
               {
                   // 企业微信的 MessageSeq 是秒级发送时间，同一秒可能有多条消息，只按行号匹配。
                   AvaConversationType.PCQQGroup or AvaConversationType.PCQQPrivate or AvaConversationType.WeComGroup or AvaConversationType.WeComPrivate =>
                       message.MessageId == result.MessageId,
                   _ => true,
               };
    }

    private bool IsActiveConversationKey(string? conversationKey)
    {
        return !string.IsNullOrWhiteSpace(conversationKey) &&
               string.Equals(_conversationList.ActiveConversationKey, conversationKey, StringComparison.Ordinal);
    }
}
