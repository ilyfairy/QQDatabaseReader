using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObservableCollections;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;
using QQDatabaseReader;
using QQDatabaseReader.Database;

namespace QQDatabaseExplorer.ViewModels;

public partial class GroupMessageSearchViewModel : ViewModelBase
{
    private readonly QQDatabaseService _qqDatabaseService;
    private readonly ConversationSearchFilterParser _searchFilterParser;
    private readonly ConversationMessageSearchProviderFactory _searchProviderFactory;
    private readonly ConversationMessageSearchWorkflow _searchWorkflow;
    private readonly ConversationSearchResultNavigator _resultNavigator;
    private readonly MessageTabViewModel _messageTabViewModel;
    private readonly ObservableList<AvaGroupMessageSearchGroup> _groups = new();
    private readonly ObservableList<AvaGroupMessageSearchResult> _results = new();
    private readonly ConversationMessageSearchResultStore _resultStore;
    private readonly ConversationMessageSearchSession _searchSession = new();
    private readonly ConversationMessageSearchVersionTracker _versionTracker = new();
    private CancellationTokenSource? _searchCancellation;
    private bool _suppressSelectedGroupRefresh;
    private int _lastVisibleResultCount;
    private string? _visibleGroupKey;

    public NotifyCollectionChangedSynchronizedViewList<AvaGroupMessageSearchGroup> Groups { get; }
    public NotifyCollectionChangedSynchronizedViewList<AvaGroupMessageSearchResult> Results { get; }

    [ObservableProperty]
    public partial string QueryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GroupFilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingMore { get; set; }

    public bool CanSearch => !IsSearching && !IsLoadingMore;

    public bool ShowInlineSearchProgress => IsSearching && _results.Count > 0;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "打开消息数据库后可以搜索聊天记录";

    /// <summary>StatusText 表示失败 (用 error 色显示)</summary>
    [ObservableProperty]
    public partial bool IsStatusError { get; set; }

    /// <summary>群号 / QQ 号过滤条件无法解析</summary>
    [ObservableProperty]
    public partial string FilterErrorText { get; set; } = string.Empty;

    /// <summary>页面上所显示结果的搜索词 (QueryText 随搜索框的输入变化)</summary>
    [ObservableProperty]
    public partial string ActiveQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasSearchDatabase { get; set; }

    [ObservableProperty]
    public partial AvaGroupMessageSearchGroup? SelectedGroup { get; set; }

    // ----- 给视图用的页面状态 -----

    public bool HasActiveQuery => !string.IsNullOrEmpty(ActiveQuery);

    public string HeaderTitle => HasActiveQuery ? $"“{ActiveQuery}” 的搜索结果" : "搜索";

    // 空状态自带提示文字, 所以这时不再重复显示标题行
    public bool ShowStatusLine => HasSearchDatabase && (HasActiveQuery || IsStatusError) && !IsSearchSettledWithoutResults;

    public bool HasFilterError => FilterErrorText.Length > 0;

    /// <summary>
    /// 过滤框的辅助文字: 没有错误时是 null 而不是空字符串. 空字符串也会让输入框预留辅助文字那一行,
    /// 固定 40 高的搜索框里输入区被挤没, 连提示文字都看不见
    /// </summary>
    public string? FilterSupportingText => HasFilterError ? FilterErrorText : null;

    public bool HasGroupFilter => !string.IsNullOrEmpty(GroupFilterText);

    // 只看搜索框自己: 只在过滤框里输入时上面的搜索框不显示清除按钮. 点它仍会连过滤一起清掉
    public bool CanClear => HasActiveQuery || !string.IsNullOrEmpty(QueryText);

    /// <summary>过滤框的补全建议, 按群名, 昵称或号码匹配已打开的会话</summary>
    public System.Collections.ObjectModel.ObservableCollection<SearchFilterSuggestion> FilterSuggestions { get; } = [];

    public bool HasFilterSuggestions => FilterSuggestions.Count > 0;

    // 选中建议时写入过滤框, 这次文字变化不再刷新建议
    private bool _applyingFilterSuggestion;

    // 选中建议后不再弹出建议 (填入的号码会匹配到它自己, 焦点回到过滤框时又弹出来), 直到用户再改过滤框
    private bool _filterSuggestionsSuppressed;

    public string IdleHintText => _searchProviderFactory.HasQqNtFtsDatabase
        ? "在左上角的搜索框输入关键词, 按回车搜索\n支持中文, 拼音, 首字母和链接"
        : "在左上角的搜索框输入关键词, 按回车搜索";

    public bool ShowNoDatabaseState => !HasSearchDatabase;

    public bool ShowIdleState => HasSearchDatabase && !HasActiveQuery && !IsSearching;

    public bool ShowResultsLoading => HasSearchDatabase && (IsSearching || IsLoadingMore) && _results.Count == 0;

    public bool ShowNoResultsState => IsSearchSettledWithoutResults && !IsStatusError;

    public string NoResultsHintText => CanLoadMore
        ? "这一段记录里没有找到, 可以继续查找更早的记录"
        : HasGroupFilter
            ? "换个关键词试试, 或者去掉群号 / QQ 号过滤"
            : "换个关键词试试";

    public bool ShowErrorState => IsSearchSettledWithoutResults && IsStatusError;

    public bool ShowNoSelectionState => HasSearchDatabase && !IsSearching && _groups.Count > 0 && SelectedGroup is null;

    public bool ShowLoadMorePill => IsLoadingMore && _results.Count > 0;

    private bool IsSearchSettledWithoutResults =>
        HasSearchDatabase && HasActiveQuery && !IsSearching && !IsLoadingMore && _groups.Count == 0;

    private static readonly string[] ViewStateProperties =
    [
        nameof(HasActiveQuery),
        nameof(HeaderTitle),
        nameof(ShowStatusLine),
        nameof(CanClear),
        nameof(ShowNoDatabaseState),
        nameof(ShowIdleState),
        nameof(ShowResultsLoading),
        nameof(ShowNoResultsState),
        nameof(NoResultsHintText),
        nameof(ShowErrorState),
        nameof(ShowNoSelectionState),
        nameof(ShowLoadMorePill),
        nameof(ShowInlineSearchProgress),
        nameof(CanLoadMore),
    ];

    public GroupMessageSearchViewModel(
        QQDatabaseService qqDatabaseService,
        MessageTabViewModel messageTabViewModel,
        MainViewModel mainViewModel)
    {
        _messageTabViewModel = messageTabViewModel;
        _resultNavigator = new ConversationSearchResultNavigator(messageTabViewModel, mainViewModel);
        _resultStore = new ConversationMessageSearchResultStore(_groups);
        Groups = _groups.ToNotifyCollectionChanged();
        Results = _results.ToNotifyCollectionChanged();
        Groups.CollectionChanged += (_, _) => NotifyViewStateChanged();
        Results.CollectionChanged += (_, _) => NotifyViewStateChanged();
        _qqDatabaseService = qqDatabaseService;
        var composition = ConversationMessageSearchCompositionFactory.Create(
            qqDatabaseService,
            _groups,
            _resultStore,
            _searchSession,
            messageTabViewModel.ResolveProfileDisplayNameForSearch);
        _searchFilterParser = composition.FilterParser;
        _searchProviderFactory = composition.ProviderFactory;
        _searchWorkflow = composition.Workflow;
        _qqDatabaseService.DatabaseAdded += OnDatabaseAdded;
        _qqDatabaseService.DatabaseRemoved += OnDatabaseRemoved;
        RefreshDatabaseState();
    }

    public async Task OpenResultInMessageTabAsync(AvaGroupMessageSearchResult result)
    {
        await _resultNavigator.OpenAsync(result, clearMessageFilter: false);
    }

    public Task<MessageCopyPayload> CreateSearchResultCopyPayloadAsync(AvaGroupMessageSearchResult result)
    {
        return _messageTabViewModel.CreateSearchResultCopyPayloadAsync(result);
    }

    [RelayCommand]
    private async Task ClearGroupFilter()
    {
        GroupFilterText = string.Empty;
        if (HasActiveQuery)
            await Search();
    }

    [RelayCommand]
    private Task LoadMore()
    {
        return LoadMoreResultsAsync();
    }

    private void NotifyViewStateChanged()
    {
        foreach (var propertyName in ViewStateProperties)
            OnPropertyChanged(propertyName);
    }

    private void SetStatus(string text, bool isError = false)
    {
        StatusText = text;
        IsStatusError = isError;
    }

    partial void OnIsSearchingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSearch));
        NotifyViewStateChanged();
    }

    partial void OnActiveQueryChanged(string value)
    {
        NotifyViewStateChanged();
    }

    partial void OnIsStatusErrorChanged(bool value)
    {
        NotifyViewStateChanged();
    }

    partial void OnHasSearchDatabaseChanged(bool value)
    {
        OnPropertyChanged(nameof(IdleHintText));
        NotifyViewStateChanged();
    }

    partial void OnQueryTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanClear));
    }

    partial void OnGroupFilterTextChanged(string value)
    {
        FilterErrorText = string.Empty;
        OnPropertyChanged(nameof(HasGroupFilter));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(NoResultsHintText));
        if (!_applyingFilterSuggestion)
        {
            _filterSuggestionsSuppressed = false;
            UpdateFilterSuggestions();
        }
    }

    /// <summary>按过滤框当前的文字重新列出建议</summary>
    public void UpdateFilterSuggestions()
    {
        if (_filterSuggestionsSuppressed)
        {
            DismissFilterSuggestions();
            return;
        }

        var suggestions = SearchFilterSuggestionBuilder.Build(_messageTabViewModel.AllConversations, GroupFilterText);
        FilterSuggestions.Clear();
        foreach (var suggestion in suggestions)
            FilterSuggestions.Add(suggestion);
        OnPropertyChanged(nameof(HasFilterSuggestions));
    }

    public void DismissFilterSuggestions()
    {
        if (FilterSuggestions.Count == 0)
            return;

        FilterSuggestions.Clear();
        OnPropertyChanged(nameof(HasFilterSuggestions));
    }

    /// <summary>上下键在建议间移动; 第一次按下键选中第一条, 在两端循环</summary>
    public void MoveFilterSuggestionHighlight(int delta)
    {
        if (FilterSuggestions.Count == 0)
            return;

        var current = -1;
        for (var i = 0; i < FilterSuggestions.Count; i++)
        {
            if (FilterSuggestions[i].IsHighlighted)
                current = i;
        }

        var next = current < 0
            ? (delta > 0 ? 0 : FilterSuggestions.Count - 1)
            : (current + delta + FilterSuggestions.Count) % FilterSuggestions.Count;
        for (var i = 0; i < FilterSuggestions.Count; i++)
            FilterSuggestions[i].IsHighlighted = i == next;
    }

    public SearchFilterSuggestion? HighlightedFilterSuggestion =>
        FilterSuggestions.FirstOrDefault(static suggestion => suggestion.IsHighlighted);

    /// <summary>把建议的号码填进过滤框; 已经搜索过时按新过滤重新搜索</summary>
    public async Task ApplyFilterSuggestionAsync(SearchFilterSuggestion suggestion)
    {
        _applyingFilterSuggestion = true;
        _filterSuggestionsSuppressed = true;
        try
        {
            GroupFilterText = suggestion.Number;
        }
        finally
        {
            _applyingFilterSuggestion = false;
        }

        DismissFilterSuggestions();
        if (HasActiveQuery)
            await Search();
    }

    partial void OnFilterErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasFilterError));
        OnPropertyChanged(nameof(FilterSupportingText));
    }

    partial void OnSelectedGroupChanged(AvaGroupMessageSearchGroup? oldValue, AvaGroupMessageSearchGroup? newValue)
    {
        if (oldValue is not null)
            oldValue.IsActive = false;
        if (newValue is not null)
            newValue.IsActive = true;
    }

    partial void OnSelectedGroupChanged(AvaGroupMessageSearchGroup? value)
    {
        NotifyViewStateChanged();
        if (!_suppressSelectedGroupRefresh)
            _ = RefreshVisibleResultsAsync(
                value,
                _versionTracker.BeginVisibleResultsRefresh(),
                _searchCancellation?.Token ?? CancellationToken.None);
    }

    partial void OnIsLoadingMoreChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSearch));
        NotifyViewStateChanged();
    }

    private void OnDatabaseAdded(IQQDatabase database)
    {
        if (_searchProviderFactory.ShouldRefreshFor(database))
            RefreshDatabaseState();
    }

    private void OnDatabaseRemoved(IQQDatabase database)
    {
        if (!_searchProviderFactory.ShouldRefreshFor(database))
            return;

        _versionTracker.CancelSearch();
        ResetSearchSessionState(clearInputs: false);
        RefreshDatabaseState();
    }

    private void RefreshDatabaseState()
    {
        HasSearchDatabase = _searchProviderFactory.HasSearchDatabase;
        OnPropertyChanged(nameof(IdleHintText));
        if (!HasSearchDatabase)
        {
            _versionTracker.CancelSearch();
            ResetSearchSessionState(clearInputs: false);
            SetNoSearchDatabaseStatus();
        }
        else if (_results.Count == 0)
        {
            SetStatus(_searchProviderFactory.ReadyStatusText);
        }
    }

    [RelayCommand]
    public async Task Search()
    {
        if (!CanSearch)
            return;

        if (!_searchProviderFactory.HasSearchDatabase)
        {
            RefreshDatabaseState();
            return;
        }

        if (string.IsNullOrWhiteSpace(QueryText))
        {
            SetStatus("请输入要搜索的内容", isError: true);
            return;
        }

        if (!_searchFilterParser.TryParse(GroupFilterText, out var conversationFilter, out var filterErrorMessage))
        {
            FilterErrorText = filterErrorMessage ?? "只能填写群号, QQ 号或 Icalingua roomId";
            return;
        }

        FilterErrorText = string.Empty;

        var searchVersion = _versionTracker.BeginSearch();
        var cancellationToken = BeginSearchCancellation();
        try
        {
            IsSearching = true;
            SetStatus("正在搜索...");
            ResetSearchResultState();
            var query = QueryText.Trim();
            ActiveQuery = query;
            var searchResult = await _searchWorkflow.SearchAsync(
                query,
                conversationFilter,
                SelectedGroup,
                () => _versionTracker.IsCurrentSearch(searchVersion),
                cancellationToken);

            if (searchResult is null || !_versionTracker.IsCurrentSearch(searchVersion))
                return;

            await SetSelectedGroupAndRefreshAsync(searchResult.SelectedGroup);
            if (!_versionTracker.IsCurrentSearch(searchVersion))
                return;

            UpdateStatusText();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (_versionTracker.IsCurrentSearch(searchVersion))
                SetStatus($"搜索失败: {ex.Message}", isError: true);
        }
        finally
        {
            if (_versionTracker.IsCurrentSearch(searchVersion))
                IsSearching = false;
        }
    }

    public bool CanLoadMore =>
        HasSearchDatabase &&
        !IsSearching &&
        !IsLoadingMore &&
        _searchSession.HasQuery &&
        (SelectedGroup is { } selectedGroup && _resultStore.HasConversationCursor(selectedGroup)
            ? _resultStore.HasMoreConversationResults(selectedGroup)
            : _resultStore.HasMoreDiscoveryResults);

    public async Task LoadMoreResultsAsync()
    {
        if (!CanLoadMore)
            return;

        if (!_searchWorkflow.IsLoadMoreAvailable)
            return;

        var searchVersion = _versionTracker.CurrentSearchVersion;
        var cancellationToken = _searchCancellation?.Token ?? CancellationToken.None;
        try
        {
            IsLoadingMore = true;
            var selectedGroup = await _searchWorkflow.LoadMoreAsync(
                SelectedGroup,
                () => _versionTracker.IsCurrentSearch(searchVersion),
                cancellationToken);

            if (!_versionTracker.IsCurrentSearch(searchVersion))
                return;

            if (selectedGroup is not null && !ReferenceEquals(SelectedGroup, selectedGroup))
                SelectedGroup = selectedGroup;

            await RefreshVisibleResultsAsync(
                SelectedGroup,
                _versionTracker.BeginVisibleResultsRefresh(),
                cancellationToken);
            if (!_versionTracker.IsCurrentSearch(searchVersion))
                return;

            UpdateStatusText();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (_versionTracker.IsCurrentSearch(searchVersion))
                SetStatus($"加载更多失败: {ex.Message}", isError: true);
        }
        finally
        {
            if (_versionTracker.IsCurrentSearch(searchVersion))
                IsLoadingMore = false;
        }
    }

    [RelayCommand]
    public void Clear()
    {
        _versionTracker.CancelSearch();
        ResetSearchSessionState(clearInputs: true);
        RefreshDatabaseState();
    }

    private void ResetSearchSessionState(bool clearInputs)
    {
        CancelActiveSearch();
        IsSearching = false;
        IsLoadingMore = false;
        if (clearInputs)
        {
            QueryText = string.Empty;
            GroupFilterText = string.Empty;
        }

        ResetSearchResultState();
        _searchSession.Reset();
        ActiveQuery = string.Empty;
    }

    private void ResetSearchResultState()
    {
        _resultStore.Clear();
        ClearVisibleResults();
        _lastVisibleResultCount = 0;
        SelectedGroup = null;
        _versionTracker.BeginVisibleResultsRefresh();
    }

    private void SetNoSearchDatabaseStatus()
    {
        SetStatus(ConversationMessageSearchStatusFormatter.CreateNoSearchDatabaseStatus());
    }

    private async Task RefreshVisibleResultsAsync(
        AvaGroupMessageSearchGroup? selectedGroup,
        int version,
        CancellationToken cancellationToken = default)
    {
        if (selectedGroup is null)
        {
            ClearVisibleResults();
            return;
        }

        var selectedGroupKey = ConversationMessageSearchResultStore.GetGroupKey(selectedGroup);
        if (!string.Equals(_visibleGroupKey, selectedGroupKey, StringComparison.Ordinal))
            ClearVisibleResults(selectedGroupKey);

        if (_searchWorkflow.ShouldLoadConversationPage(selectedGroup, _searchSession.DatabaseKind))
        {
            ConversationSearchPageLoadResult pageLoadResult;
            try
            {
                IsLoadingMore = true;
                pageLoadResult = await _searchWorkflow.LoadConversationPageAsync(
                    selectedGroup,
                    _searchSession.Query,
                    _searchSession.DatabaseKind,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (_versionTracker.IsCurrentVisibleResultsRefresh(version, SelectedGroup, selectedGroup))
                    SetStatus($"加载会话搜索结果失败: {ex.Message}", isError: true);

                return;
            }
            finally
            {
                if (_versionTracker.IsCurrentVisibleResultsRefresh(version, SelectedGroup, selectedGroup))
                    IsLoadingMore = false;
            }

            if (!_versionTracker.IsCurrentVisibleResultsRefresh(version, SelectedGroup, selectedGroup))
                return;

            _resultStore.AppendGroupPage(pageLoadResult.GroupKey, pageLoadResult.Page);
            UpdateStatusText();
        }

        IReadOnlyList<AvaGroupMessageSearchResult> enrichedResults;
        try
        {
            enrichedResults = await _searchWorkflow.GetEnrichedVisibleResultsAsync(
                selectedGroup,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!_versionTracker.IsCurrentVisibleResultsRefresh(version, SelectedGroup, selectedGroup))
            return;

        ApplyVisibleResults(enrichedResults);
        _lastVisibleResultCount = _results.Count;
    }

    private void UpdateStatusText()
    {
        SetStatus(ConversationMessageSearchStatusFormatter.CreateSearchSummary(
            _resultStore.DiscoveryResultCount,
            _searchSession.TotalMatchCount,
            _groups.Count,
            _searchSession.IsDiscoveringResults,
            _resultStore.HasMoreDiscoveryResults,
            _resultStore.IsDiscoveryResultLimitReached ||
                SelectedGroup is { } selectedGroup &&
                _resultStore.HasReachedConversationResultLimit(selectedGroup),
            _searchSession.DatabaseKind));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(NoResultsHintText));
    }

    private async Task SetSelectedGroupAndRefreshAsync(AvaGroupMessageSearchGroup? selectedGroup)
    {
        if (!ReferenceEquals(SelectedGroup, selectedGroup))
        {
            _suppressSelectedGroupRefresh = true;
            try
            {
                SelectedGroup = selectedGroup;
            }
            finally
            {
                _suppressSelectedGroupRefresh = false;
            }
        }

        await RefreshVisibleResultsAsync(
            SelectedGroup,
            _versionTracker.BeginVisibleResultsRefresh(),
            _searchCancellation?.Token ?? CancellationToken.None);
    }

    private CancellationToken BeginSearchCancellation()
    {
        CancelActiveSearch();
        _searchCancellation = new CancellationTokenSource();
        return _searchCancellation.Token;
    }

    private void CancelActiveSearch()
    {
        var cancellation = _searchCancellation;
        _searchCancellation = null;
        if (cancellation is null)
            return;

        cancellation.Cancel();
        cancellation.Dispose();
    }

    private void ClearVisibleResults(string? visibleGroupKey = null)
    {
        _results.Clear();
        _lastVisibleResultCount = 0;
        _visibleGroupKey = visibleGroupKey;
    }

    private void ApplyVisibleResults(IReadOnlyList<AvaGroupMessageSearchResult> results)
    {
        if (_results.Count <= results.Count && HasSameResultPrefix(results))
        {
            for (var index = 0; index < _results.Count; index++)
            {
                if (!HasSameResultDisplay(_results[index], results[index]))
                    _results[index] = results[index];
            }

            _results.AddRange(results.Skip(_results.Count));
            return;
        }

        _results.Clear();
        _results.AddRange(results);
    }

    private bool HasSameResultPrefix(IReadOnlyList<AvaGroupMessageSearchResult> results)
    {
        for (var index = 0; index < _results.Count; index++)
        {
            if (!IsSameResult(_results[index], results[index]))
                return false;
        }

        return true;
    }

    private static bool IsSameResult(AvaGroupMessageSearchResult left, AvaGroupMessageSearchResult right)
    {
        return left.ConversationType == right.ConversationType &&
            left.GroupId == right.GroupId &&
            left.PrivateConversationId == right.PrivateConversationId &&
            left.IcalinguaRoomId == right.IcalinguaRoomId &&
            left.WeComRoomId == right.WeComRoomId &&
            left.PeerUin == right.PeerUin &&
            left.MessageId == right.MessageId &&
            left.MessageSeq == right.MessageSeq;
    }

    private static bool HasSameResultDisplay(AvaGroupMessageSearchResult left, AvaGroupMessageSearchResult right)
    {
        return left.SenderId == right.SenderId &&
            string.Equals(left.SenderName, right.SenderName, StringComparison.Ordinal) &&
            string.Equals(left.SenderUid, right.SenderUid, StringComparison.Ordinal) &&
            string.Equals(left.GroupName, right.GroupName, StringComparison.Ordinal) &&
            string.Equals(left.PeerUid, right.PeerUid, StringComparison.Ordinal) &&
            string.Equals(left.PreviewText, right.PreviewText, StringComparison.Ordinal);
    }

}
