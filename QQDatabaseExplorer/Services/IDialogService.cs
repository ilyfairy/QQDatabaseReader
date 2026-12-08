using System.Collections.Generic;
using System.Threading.Tasks;
using QQDatabaseExplorer.Models;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.Services;

public interface IDialogService
{
    Task ShowMessageBox(string message, string? title = null, ViewModelToken? ownerToken = null);

    /// <summary>确认框, 点了确认按钮返回 true</summary>
    Task<bool> ShowConfirm(string title, string message, string confirmText, ViewModelToken? ownerToken = null);

    /// <summary>在主窗口底部显示一条会自动消失的简短消息</summary>
    void ShowSnackbar(string message);

    /// <summary>打开全窗口图片查看器</summary>
    void ShowImage(string path);

    /// <summary>在对话框里显示合并转发的聊天记录; 嵌套的合并转发在同一个对话框里打开</summary>
    Task ShowForwardedMessages(ForwardedMessageCard card, IReadOnlyList<AvaQQMessage> messages);

    /// <summary>在对话框里浏览一个会话的图片, 表情, 视频和文件</summary>
    Task ShowChatResources(ViewModels.ChatResourceBrowserViewModel viewModel);

    Task ShowOpenDatabaseDialog(
        string? databaseFilePath = null,
        DatabasePlatformType? platformType = null,
        ViewModelToken? ownerToken = null);

    Task<DatabaseConfig?> ShowEditDatabaseDialog(
        DatabaseConfig initialConfig,
        ViewModelToken? ownerToken = null);

    Task ShowExportDatabaseDialog(IQQDatabase database, ViewModelToken? ownerToken = null);

    Task ShowChatExportDialog(AvaQQGroup conversation, ViewModelToken? ownerToken = null);

    Task ShowChatExportDialog(IReadOnlyList<AvaQQGroup> conversations, ViewModelToken? ownerToken = null);

    Task<string> ShowQQDebuggerWindow(ViewModelToken? ownerToken = null);

    void ShowPCQQKeyDumpWindow(ViewModelToken? ownerToken = null);

    void Close(ViewModelToken ownerToken);
}
