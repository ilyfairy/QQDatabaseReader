using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>
/// 企业微信运行时消息库一直在变化：消息页显示期间定时读取新的写入，更新会话列表，
/// 正在查看最新消息时把新消息追加到末尾，不打断用户往上翻看的位置。
/// </summary>
public partial class MessageTabViewModel
{
    private static readonly TimeSpan WeComRefreshInterval = TimeSpan.FromSeconds(5);
    private DispatcherTimer? _weComRefreshTimer;
    private Task? _weComRefresh;

    /// <summary>消息页显示或隐藏时调用；显示时立即刷新一次。</summary>
    internal void SetWeComAutoRefresh(bool active)
    {
        if (!active)
        {
            _weComRefreshTimer?.Stop();
            return;
        }

        _weComRefreshTimer ??= CreateWeComRefreshTimer();
        _weComRefreshTimer.Start();
        _ = RefreshWeComAsync(appendToSelected: true);
    }

    private DispatcherTimer CreateWeComRefreshTimer()
    {
        var timer = new DispatcherTimer { Interval = WeComRefreshInterval };
        timer.Tick += (_, _) => _ = RefreshWeComAsync(appendToSelected: true);
        return timer;
    }

    /// <summary>读取所有企业微信账号的新写入并更新会话列表；同一时间只刷新一次。</summary>
    private Task RefreshWeComAsync(bool appendToSelected)
    {
        if (_qqDatabaseService.WeComMessageDatabases.Count == 0)
            return Task.CompletedTask;
        return _weComRefresh is { IsCompleted: false } running ? running : _weComRefresh = RefreshWeComCoreAsync(appendToSelected);
    }

    private async Task RefreshWeComCoreAsync(bool appendToSelected)
    {
        var databases = _qqDatabaseService.WeComMessageDatabases;
        try
        {
            string? failure = null;
            // 逐个账号刷新：一个账号出错 (例如正被移除) 不影响其它账号，出错账号的变化留到下次刷新。
            var changes = await _messageDatabaseQueryRunner.RunAsync(() => databases.Select(database =>
            {
                IReadOnlySet<long> rooms = new HashSet<long>();
                try
                {
                    rooms = database.Refresh();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception error)
                {
                    failure ??= error.Message;
                }
                return (Database: database, Rooms: rooms);
            }).Where(static change => change.Rooms.Count > 0).ToArray());
            if (failure is not null)
                View?.ShowMessageToast($"刷新企业微信消息失败: {failure}");
            var selected = SelectedGroup;
            var selectedChanged = false;
            foreach (var (database, rooms) in changes)
            {
                // 刷新期间账号被移除时不再更新它的会话。
                if (!_qqDatabaseService.WeComMessageDatabases.Contains(database))
                    continue;
                _conversationApplier.ApplyWeComConversations(
                    database.GetConversations().Where(conversation => rooms.Contains(conversation.RoomId)),
                    rooms.Where(room => database.GetConversation(room) is null).ToArray());
                selectedChanged |= selected is not null && ConversationTypeClassifier.IsWeCom(selected) && rooms.Contains(selected.WeComRoomId);
            }
            if (changes.Length > 0)
                RefreshFilteredGroups();
            if (appendToSelected && selectedChanged && ReferenceEquals(selected, SelectedGroup))
                await AppendNewWeComMessagesAsync(selected!);
        }
        catch (Exception error)
        {
            View?.ShowMessageToast($"刷新企业微信消息失败: {error.Message}");
        }
    }

    /// <summary>当前显示的是最新消息时，把新消息接在末尾；用户正在看较早的消息时不改动消息区。</summary>
    private async Task AppendNewWeComMessagesAsync(AvaQQGroup conversation)
    {
        if (HasNewerMessages || IsLoadingInitialMessages || IsLoadingNext)
            return;
        if (_messages.Count == 0)
        {
            // 正在刷新中，不能再等待刷新。
            await LoadInitialMessagesAsync(conversation, _messageLoadVersion.BeginNext(), refreshWeCom: false);
            return;
        }
        _messageWindowState.MarkNewerAvailable();
        await LoadNextMessagesAsync();
    }
}
