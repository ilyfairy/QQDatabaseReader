using System.Collections.Generic;
using System.Linq;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;

namespace QQDatabaseExplorer.ViewModels.MessageTab;

internal sealed class MessageFilterOptionProvider
{
    private readonly IReadOnlyList<IMessageFilterOptionSource> _sources;

    public MessageFilterOptionProvider(QQDatabaseService databaseService)
    {
        _sources =
        [
            new PCQQMessageFilterOptionSource(databaseService),
            new AndroidMobileQQMessageFilterOptionSource(databaseService),
            new IcalinguaMessageFilterOptionSource(databaseService),
            new WeComMessageFilterOptionSource(databaseService),
            new NtMessageFilterOptionSource(databaseService),
        ];
    }

    /// <summary>
    /// 给筛选面板读取会话的每日消息数和候选发送人. 直接执行查询,
    /// 所以要在数据库查询门内调用
    /// </summary>
    public MessageFilterOptions LoadOptions(
        AvaQQGroup conversation,
        IReadOnlyList<MessageSenderFilterOption> fallbackSenderCandidates)
    {
        var senderCandidates = TryLoadSenderOptions(conversation);
        return new MessageFilterOptions(
            LoadDateOptions(conversation),
            senderCandidates is { Count: > 0 } ? senderCandidates : fallbackSenderCandidates);
    }

    public IReadOnlyList<MessageDateFilterOption> LoadDateOptions(AvaQQGroup conversation)
    {
        return _sources.FirstOrDefault(source => source.CanLoadDateOptions(conversation))
            ?.LoadDateOptions(conversation) ?? [];
    }

    public IReadOnlyList<MessageSenderFilterOption>? TryLoadSenderOptions(AvaQQGroup conversation)
    {
        return _sources.FirstOrDefault(source => source.CanLoadSenderOptions(conversation))
            ?.TryLoadSenderOptions(conversation);
    }
}
