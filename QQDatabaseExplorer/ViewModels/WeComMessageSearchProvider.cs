using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;
using WeComDatabase.Core;
using WeComDatabase.Core.Models;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>在所有已打开的企业微信账号中搜索；游标的 ConversationIndex 是账号序号。</summary>
internal sealed class WeComMessageSearchProvider(IReadOnlyList<WeComMessageReader> databases) : IConversationMessageSearchProvider
{
    private const int SearchPageSize = 100;
    private const int MaxScanRowsPerPage = 5000;

    public SearchDatabaseKind Kind => SearchDatabaseKind.WeCom;

    public SearchPage SearchDiscovery(string query, ConversationSearchFilter filter, SearchCursor? cursor, CancellationToken cancellationToken)
    {
        // 群号 / QQ 号筛选对企业微信会话不适用，按筛选条件不返回企业微信结果。
        if (filter.GroupOrPeerId is not null || filter.PrivatePeerUid is not null)
            return new SearchPage([], false, null);
        return Search(query, null, cursor, cancellationToken);
    }

    public SearchPage SearchConversation(string query, AvaGroupMessageSearchGroup conversation, SearchCursor? cursor, CancellationToken cancellationToken)
    {
        return Search(query, conversation.WeComRoomId, cursor, cancellationToken);
    }

    private SearchPage Search(string query, long? roomId, SearchCursor? cursor, CancellationToken cancellationToken)
    {
        var results = new List<AvaGroupMessageSearchResult>(SearchPageSize);
        var databaseIndex = cursor?.ConversationIndex ?? 0;
        var messageCursor = cursor?.WeComCursor;
        while (results.Count < SearchPageSize && databaseIndex < databases.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var database = databases[databaseIndex];
            if (roomId is { } room && database.GetConversation(room) is null)
            {
                databaseIndex++;
                continue;
            }

            WeComSearchPage page;
            try
            {
                page = database.SearchMessages(query, roomId is { } id ? [id] : null, SearchPageSize - results.Count, messageCursor, MaxScanRowsPerPage, cancellationToken);
            }
            catch (ObjectDisposedException)
            {
                // 搜索期间账号被移除，跳过这个账号。
                databaseIndex++;
                messageCursor = null;
                continue;
            }
            results.AddRange(page.Messages.Select(message => CreateResult(database, message)).OfType<AvaGroupMessageSearchResult>());
            if (page.NextCursor is { } next)
                return new SearchPage(results, true, new SearchCursor(WeComCursor: next, ConversationIndex: databaseIndex));

            databaseIndex++;
            messageCursor = null;
        }

        var hasMore = databaseIndex < databases.Count;
        return new SearchPage(results, hasMore, hasMore ? new SearchCursor(ConversationIndex: databaseIndex) : null);
    }

    private static AvaGroupMessageSearchResult? CreateResult(WeComMessageReader database, WeComMessage message)
    {
        if (database.GetConversation(message.RoomId) is not { } conversation)
            return null;
        return new AvaGroupMessageSearchResult
        {
            ConversationType = conversation.IsGroup ? AvaConversationType.WeComGroup : AvaConversationType.WeComPrivate,
            MessageId = message.RowId,
            MessageSeq = message.SendTime,
            MessageTime = MessageConversationTime.ClampUnixTime(message.SendTime),
            WeComRoomId = conversation.RoomId,
            WeComConversationId = conversation.ConversationId,
            WeComAvatarUrl = conversation.AvatarUrl,
            WeComSenderAvatarUrl = message.SenderAvatarUrl,
            GroupName = conversation.DisplayName,
            SenderId = database.SenderKey(message.SenderId),
            SenderName = message.SenderName,
            SenderUid = message.SenderId.ToString(),
            PreviewText = SearchResultPreviewText.Normalize(message.PreviewText),
        };
    }
}
