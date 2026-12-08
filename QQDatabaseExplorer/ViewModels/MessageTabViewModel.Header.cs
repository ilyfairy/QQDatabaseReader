using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.ViewModels.MessageTab;
using CommunityToolkit.Mvvm.Input;

namespace QQDatabaseExplorer.ViewModels;

/// <summary>列表显示哪些会话</summary>
public enum ConversationKindFilter
{
    All,
    Group,
    Private,
}

/// <summary>会话列表标题和消息顶栏的状态</summary>
public partial class MessageTabViewModel
{
    [ObservableProperty]
    public partial ConversationKindFilter ConversationKind { get; set; }

    public bool IsAllConversationsShown => ConversationKind == ConversationKindFilter.All;

    public bool IsGroupConversationsShown => ConversationKind == ConversationKindFilter.Group;

    public bool IsPrivateConversationsShown => ConversationKind == ConversationKindFilter.Private;

    public string ConversationCountText => Groups.Count == 0 ? string.Empty : $"{Groups.Count} 个会话";

    /// <summary>还没打开任何内容: 消息面板提示打开数据库</summary>
    public bool ShowNoDatabaseState =>
        SelectedGroup is null &&
        Groups.Count == 0 &&
        string.IsNullOrWhiteSpace(GroupSearchText) &&
        ConversationKind == ConversationKindFilter.All;

    public bool ShowNoSelectionState => SelectedGroup is null && !ShowNoDatabaseState;

    /// <summary>可见的会话列表或打开的会话变化时由视图调用</summary>
    public void NotifyConversationListChanged()
    {
        OnPropertyChanged(nameof(ConversationCountText));
        OnPropertyChanged(nameof(ShowNoDatabaseState));
        OnPropertyChanged(nameof(ShowNoSelectionState));
    }

    [RelayCommand]
    private void ShowConversationKind(ConversationKindFilter kind)
    {
        ConversationKind = kind;
    }

    partial void OnConversationKindChanged(ConversationKindFilter value)
    {
        OnPropertyChanged(nameof(IsAllConversationsShown));
        OnPropertyChanged(nameof(IsGroupConversationsShown));
        OnPropertyChanged(nameof(IsPrivateConversationsShown));
        RefreshFilteredGroups();
    }
}
