using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaterialSymbols;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;

namespace QQDatabaseExplorer.ViewModels;

public partial class DatabaseTabViewModel : ViewModelBase
{
    private readonly QQDatabaseService _qqDatabaseService;
    private readonly IDialogService _dialogService;
    private readonly DatabaseConfigApplicationService _databaseConfigApplicationService;

    public ViewModelToken ViewModelToken { get; } = new();

    public ObservableCollection<LoadedDatabaseGroup> DatabaseGroups => _qqDatabaseService.DatabaseGroups;

    /// <summary>页面上的数据库组卡片, 服务重建分组时跟着重建</summary>
    public ObservableCollection<DatabaseSourceGroup> SourceGroups { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasSources { get; private set; }

    public bool IsEmpty => !HasSources;

    [ObservableProperty]
    public partial string SourcesSummary { get; private set; } = string.Empty;

    public DatabaseTabViewModel(
        QQDatabaseService qqDatabaseService,
        IDialogService dialogService,
        DatabaseConfigApplicationService databaseConfigApplicationService)
    {
        _qqDatabaseService = qqDatabaseService;
        _dialogService = dialogService;
        _databaseConfigApplicationService = databaseConfigApplicationService;

        _qqDatabaseService.DatabaseGroupsChanged += OnDatabaseGroupsChanged;
        RebuildSourceGroups();
    }

    private void OnDatabaseGroupsChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
            RebuildSourceGroups();
        else
            Dispatcher.UIThread.Post(RebuildSourceGroups);
    }

    private void RebuildSourceGroups()
    {
        SourceGroups.Clear();
        foreach (var group in DatabaseGroups)
            SourceGroups.Add(new DatabaseSourceGroup(group, ResolveAccount(group)));

        HasSources = SourceGroups.Count > 0;
        var fileCount = SourceGroups.Sum(static group => group.Files.Count);
        SourcesSummary = HasSources ? $"{SourceGroups.Count} 组 · {fileCount} 个文件或目录" : string.Empty;
    }

    /// <summary>这组数据库所属的 QQ 号 (配置里填的或打开时识别出的), 不知道时为 null</summary>
    private string? ResolveAccount(LoadedDatabaseGroup group)
    {
        static string? Uin(uint value) => value == 0 ? null : value.ToString();
        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        return group.PlatformType switch
        {
            DatabasePlatformType.QQNT => Uin(_qqDatabaseService.NtSelf.Uin) ?? Text(group.Config?.QQNT?.SelfUin),
            DatabasePlatformType.AndroidQQNT => Uin(_qqDatabaseService.NtSelf.Uin) ?? Text(group.Config?.AndroidQQNT?.SelfUin),
            DatabasePlatformType.PCQQ => Uin(_qqDatabaseService.PCQQSelfUin) ?? Text(group.Config?.PCQQ?.SelfUin),
            DatabasePlatformType.AndroidMobileQQ => Text(group.Config?.AndroidMobileQQ?.SelfUin) ??
                                                    Text(_qqDatabaseService.AndroidMobileQQMessageDatabase?.SelfUin),
            DatabasePlatformType.Icalingua => ResolveIcalinguaAccount(),
            _ => null,
        };
    }

    private string? ResolveIcalinguaAccount()
    {
        var accounts = _qqDatabaseService.IcalinguaMessageDatabases?.Databases
            .Select(static entry => entry.SelfUin)
            .Where(static uin => uin != 0)
            .Distinct()
            .ToArray();
        return accounts is { Length: 1 } ? accounts[0].ToString() : null;
    }

    /// <summary>确认后关闭所有打开的数据库和媒体目录</summary>
    public async Task CloseAllDatabasesAsync()
    {
        if (!HasSources)
            return;

        if (await _dialogService.ShowConfirm("关闭全部数据库?", "所有打开的数据库和媒体目录都会关闭", "全部关闭", ViewModelToken))
            _qqDatabaseService.ClearDatabases();
    }

    [RelayCommand]
    public async Task EditDatabaseGroup(LoadedDatabaseGroup group)
    {
        var config = _qqDatabaseService.CreateConfigForGroup(group);
        if (config is null)
            return;

        var updatedConfig = await _dialogService.ShowEditDatabaseDialog(config, ViewModelToken);
        if (updatedConfig is null)
            return;

        try
        {
            await _databaseConfigApplicationService.ApplyAsync(updatedConfig);
            // 企业微信可以同时打开多个账号, 换成另一个 message.db 时原来的账号不会被自动替换
            _qqDatabaseService.RemoveReplacedWeComDatabase(group, updatedConfig);
        }
        catch (System.Exception ex)
        {
            await _dialogService.ShowMessageBox($"打开 {updatedConfig.Type} 数据库失败:\n{ex.Message}", "错误", ViewModelToken);
        }
    }

    [RelayCommand]
    public void RemoveDatabaseGroup(LoadedDatabaseGroup group)
    {
        _qqDatabaseService.RemoveDatabaseGroup(group);
    }

    [RelayCommand]
    public void RemoveDatabase(LoadedDatabaseItem item)
    {
        _qqDatabaseService.RemoveDatabaseItem(item);
    }

    [RelayCommand]
    public async Task ExportDatabase(LoadedDatabaseItem item)
    {
        if (item.CanExport && item.Database is { } database)
            await _dialogService.ShowExportDatabaseDialog(database, ViewModelToken);
    }
}

/// <summary>数据源页上的一组已打开的数据库</summary>
public sealed class DatabaseSourceGroup
{
    public DatabaseSourceGroup(LoadedDatabaseGroup group, string? account)
    {
        Group = group;
        var platform = DatabasePlatformOption.Get(group.PlatformType);
        Icon = platform.Icon;
        // 企业微信的组名已经带上账号名
        Title = group.PlatformType == DatabasePlatformType.WeCom ? group.Name : platform.Name;
        // 标题行占分段卡片的第 0 段, 文件从第 1 段起
        SegmentCount = group.Items.Count + 1;
        Files = group.Items.Select((item, index) => new DatabaseSourceFile(item, index + 1, SegmentCount)).ToArray();
        IsDamaged = Files.Any(static file => file.IsDamaged);
        Summary = account is null
            ? $"{Files.Count} 个文件或目录"
            : $"{Files.Count} 个文件或目录 · QQ {account}";
    }

    public LoadedDatabaseGroup Group { get; }

    public string Title { get; }

    public string Summary { get; }

    public MaterialSymbolCodepoint Icon { get; }

    public bool IsDamaged { get; }

    public IReadOnlyList<DatabaseSourceFile> Files { get; }

    /// <summary>分段卡片的总段数 (标题行加文件行)</summary>
    public int SegmentCount { get; }
}

/// <summary>组里的一个文件或目录</summary>
public sealed class DatabaseSourceFile
{
    private const string DamagedSuffix = " (已损坏, 部分可读)";

    public DatabaseSourceFile(LoadedDatabaseItem item, int segmentIndex, int segmentCount)
    {
        Item = item;
        SegmentIndex = segmentIndex;
        SegmentCount = segmentCount;
        Name = item.Name.EndsWith(DamagedSuffix) ? item.Name[..^DamagedSuffix.Length] : item.Name;
        FilePath = item.FilePath;
        IsDamaged = item.Database?.RawDatabase.OpenedInRecoveryMode == true;
        IsDirectory = item.Kind is LoadedDatabaseItemKind.NtDataPath
            or LoadedDatabaseItemKind.MobileQQPath
            or LoadedDatabaseItemKind.AndroidQQNtChatPicPath
            or LoadedDatabaseItemKind.PCQQDataPath
            or LoadedDatabaseItemKind.AndroidMobileQQRootPath
            or LoadedDatabaseItemKind.AndroidMobileQQMobileQQPath
            or LoadedDatabaseItemKind.AndroidMobileQQChatPicPath
            or LoadedDatabaseItemKind.IcalinguaDataPath
            or LoadedDatabaseItemKind.WeComAccountPath;
        (Role, Icon) = item.Kind switch
        {
            LoadedDatabaseItemKind.NtMessageDb or
                LoadedDatabaseItemKind.PCQQMessageDb or
                LoadedDatabaseItemKind.AndroidMobileQQMessageDb or
                LoadedDatabaseItemKind.IcalinguaMessageDb or
                LoadedDatabaseItemKind.WeComMessageDb => ("消息", MaterialSymbolCodepoint.Forum),
            LoadedDatabaseItemKind.AndroidMobileQQSlowTableDb => ("历史消息", MaterialSymbolCodepoint.Forum),
            LoadedDatabaseItemKind.GroupInfoDb => ("群资料", MaterialSymbolCodepoint.Groups),
            LoadedDatabaseItemKind.PCQQInfoDb => ("群号和群名", MaterialSymbolCodepoint.Groups),
            LoadedDatabaseItemKind.ProfileInfoDb => ("好友资料", MaterialSymbolCodepoint.Person),
            LoadedDatabaseItemKind.GroupMessageFtsDb => ("群消息搜索", MaterialSymbolCodepoint.ManageSearch),
            LoadedDatabaseItemKind.BuddyMessageFtsDb => ("私聊消息搜索", MaterialSymbolCodepoint.ManageSearch),
            LoadedDatabaseItemKind.NtDataPath => ("图片和表情", MaterialSymbolCodepoint.PhotoLibrary),
            LoadedDatabaseItemKind.AndroidQQNtChatPicPath or
                LoadedDatabaseItemKind.AndroidMobileQQChatPicPath => ("图片", MaterialSymbolCodepoint.PhotoLibrary),
            LoadedDatabaseItemKind.MobileQQPath or
                LoadedDatabaseItemKind.PCQQDataPath or
                LoadedDatabaseItemKind.AndroidMobileQQMobileQQPath or
                LoadedDatabaseItemKind.IcalinguaDataPath => ("媒体文件", MaterialSymbolCodepoint.Folder),
            LoadedDatabaseItemKind.AndroidMobileQQRootPath => ("数据库和密钥", MaterialSymbolCodepoint.Folder),
            LoadedDatabaseItemKind.WeComAccountPath => ("头像和附件", MaterialSymbolCodepoint.Folder),
            _ => (string.Empty, IsDirectory ? MaterialSymbolCodepoint.Folder : MaterialSymbolCodepoint.Database),
        };
    }

    public LoadedDatabaseItem Item { get; }

    /// <summary>在所属分段卡片里的位置, 决定首尾行的大圆角</summary>
    public int SegmentIndex { get; }

    public int SegmentCount { get; }

    public string Name { get; }

    /// <summary>文件的用途, 显示在名称旁边</summary>
    public string Role { get; }

    public string FilePath { get; }

    public MaterialSymbolCodepoint Icon { get; }

    public bool IsDirectory { get; }

    public bool IsDamaged { get; }

    /// <summary>Icalingua 数据库本来就没加密, 不提供导出</summary>
    public bool CanExport => Item.CanExport && Item.Kind != LoadedDatabaseItemKind.IcalinguaMessageDb;

    /// <summary>目录和附属文件 (Info.db) 只能随整组移除</summary>
    public bool CanRemove => Item.Database is not null;
}
