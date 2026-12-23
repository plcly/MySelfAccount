using System.Collections.ObjectModel;
using AvaSlefAccount.Models;
using AvaSlefAccount.Services;
using AvaSlefAccount.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaSlefAccount.ViewModels;

public partial class PwdDisplayViewModel : ViewModelBase
{
    public const string AllCategoriesName = "全部";

    private readonly AccountService _service;
    private readonly SyncService _syncService;
    private readonly CategoryFilterItem _allCategory;
    private List<Account> _allAccounts = new();
    private CategoryFilterItem? _selectedCategoryItem;
    private bool _normalizingCategory;

    public PwdDisplayViewModel()
        : this(AccountService.Instance, new SyncService())
    {
    }

    public PwdDisplayViewModel(AccountService accountService, SyncService syncService)
    {
        _service = accountService;
        _syncService = syncService;
        _allCategory = new CategoryFilterItem(AllCategoriesName, "全部账户", 0);
        CategoryFilters.Add(_allCategory);
        _selectedCategoryItem = _allCategory;
        CurrentAccount = new Account();
        Refresh();
    }

    public ObservableCollection<CategoryFilterItem> CategoryFilters { get; } = new();

    public CategoryFilterItem? SelectedCategoryItem
    {
        get => _selectedCategoryItem;
        set
        {
            var normalized = value is not null && CategoryFilters.Contains(value)
                ? value
                : _allCategory;
            if (ReferenceEquals(_selectedCategoryItem, normalized))
            {
                return;
            }

            _selectedCategoryItem = normalized;
            OnPropertyChanged();
            if (!_normalizingCategory)
            {
                ApplyFilters();
            }
        }
    }

    [ObservableProperty]
    private string _searchStr = string.Empty;

    [ObservableProperty]
    private ObservableCollection<Account> _accountList = new();

    [ObservableProperty]
    private Account _currentAccount = new();

    [ObservableProperty]
    private bool _isEditPanelVisible;

    [ObservableProperty]
    private bool _isItemSelected;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _noticeMessage = string.Empty;

    [ObservableProperty]
    private bool _isValueVisible;

    [ObservableProperty]
    private string _valueToggleText = "显示 Value";

    [ObservableProperty]
    private string _editPanelTitle = "新建账户";

    [ObservableProperty]
    private string _editPanelActionText = "创建账户";

    [ObservableProperty]
    private string _headerTitle = "所有账户";

    [ObservableProperty]
    private string _summaryText = "尚无账户 · 使用本地加密存储";

    [ObservableProperty]
    private string _visibleCountText = "0 个账户";

    [ObservableProperty]
    private string _emptyTitle = "还没有账户";

    [ObservableProperty]
    private string _emptyDescription = "点击“新建账户”，保存第一条本地加密记录。";

    [ObservableProperty]
    private bool _showEmptyCreateButton = true;

    // ---- Sync panel state ----

    [ObservableProperty]
    private bool _isSyncPanelVisible;

    [ObservableProperty]
    private string _syncBaseUrl = SyncDefaults.DefaultApiBaseUrl;

    [ObservableProperty]
    private string _syncToken = string.Empty;

    [ObservableProperty]
    private bool _isSyncing;

    [ObservableProperty]
    private string _syncErrorMessage = string.Empty;

    [ObservableProperty]
    private string _syncSuccessMessage = string.Empty;

    [ObservableProperty]
    private bool _hasSyncLinks;

    public bool CanEditSyncConfig => !IsSyncing;

    public string SyncActionText => IsSyncing ? "正在同步…" : "立即同步";

    partial void OnIsSyncingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditSyncConfig));
        OnPropertyChanged(nameof(SyncActionText));
    }

    partial void OnIsValueVisibleChanged(bool value)
    {
        ValueToggleText = value ? "隐藏 Value" : "显示 Value";
    }

    partial void OnSearchStrChanged(string value)
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        ApplyFilters();
    }

    [RelayCommand]
    private void Search()
    {
        SearchAc();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchStr = string.Empty;
        SearchAc();
    }

    [RelayCommand]
    private void ToggleValueVisibility()
    {
        NoticeMessage = string.Empty;
        IsValueVisible = !IsValueVisible;
    }

    [RelayCommand]
    private void CreateFirstAccount()
    {
        OpenEditPanel(null);
    }

    [RelayCommand]
    private void Lock(MainViewModel? mainVM)
    {
        if (mainVM is null)
        {
            return;
        }

        _service.Dispose();
        mainVM.NavigateVM(nameof(LoginViewModel));
    }

    [RelayCommand]
    private async Task Save()
    {
        if (CurrentAccount is null)
        {
            return;
        }

        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        if (!ValidateAccount(CurrentAccount))
        {
            ErrorMessage = "请填写类型、名称、Key 和 Value。";
            return;
        }

        var isEdit = CurrentAccount.Id > 0;
        try
        {
            var result = await _service.AddOrUpdateAccountAsync(CurrentAccount);
            if (result)
            {
                IsEditPanelVisible = false;
                CurrentAccount = new Account();
                SearchAc();
                NoticeMessage = isEdit ? "账户已更新" : "账户已创建";
            }
            else
            {
                ErrorMessage = "保存失败，请重试。";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"保存失败：{ex.Message}";
        }
    }

    public void OpenEditPanel(Account? account)
    {
        // The sync modal and the edit modal must never be visible together.
        IsSyncPanelVisible = false;
        SyncErrorMessage = string.Empty;
        SyncSuccessMessage = string.Empty;
        SyncToken = string.Empty;
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        var isEdit = account is not null && account.Id > 0;
        EditPanelTitle = isEdit ? "编辑账户" : "新建账户";
        EditPanelActionText = isEdit ? "保存修改" : "创建账户";
        CurrentAccount = account is null
            ? new Account()
            : new Account
            {
                Id = account.Id,
                AccountCategory = account.AccountCategory,
                AccountName = account.AccountName,
                AccountKey = account.AccountKey,
                AccountValue = account.AccountValue
            };
        IsEditPanelVisible = true;
    }

    public void CloseEditPanel()
    {
        IsEditPanelVisible = false;
        CurrentAccount = new Account();
        ErrorMessage = string.Empty;
    }

    // ---- Sync panel ----

    [RelayCommand]
    private void OpenSyncPanel()
    {
        SyncErrorMessage = string.Empty;
        SyncSuccessMessage = string.Empty;
        if (IsSyncing)
        {
            // A sync is already in flight (the panel was closed programmatically); just show its progress.
            IsSyncPanelVisible = true;
            return;
        }

        // Close the edit modal first so the two overlays can never overlap.
        IsEditPanelVisible = false;
        CurrentAccount = new Account();
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        try
        {
            var state = _syncService.LoadState();
            SyncBaseUrl = string.IsNullOrWhiteSpace(state.ApiBaseUrl)
                ? SyncDefaults.DefaultApiBaseUrl
                : state.ApiBaseUrl;
            SyncToken = state.SyncToken ?? string.Empty;
            HasSyncLinks = state.Links.Count > 0;
        }
        catch (Exception ex)
        {
            SyncBaseUrl = SyncDefaults.DefaultApiBaseUrl;
            SyncToken = string.Empty;
            HasSyncLinks = false;
            SyncErrorMessage = $"读取同步配置失败：{ex.Message}";
        }

        IsSyncPanelVisible = true;
    }

    [RelayCommand]
    private void CloseSyncPanel()
    {
        if (IsSyncing)
        {
            return;
        }

        IsSyncPanelVisible = false;
        SyncErrorMessage = string.Empty;
        SyncSuccessMessage = string.Empty;
        SyncToken = string.Empty;
    }

    private bool TryBuildSyncConfig(out SyncConfig config)
    {
        if (!SyncService.TryCreateConfig(SyncBaseUrl, SyncToken, out config, out var error))
        {
            SyncErrorMessage = error;
            SyncSuccessMessage = string.Empty;
            return false;
        }

        return true;
    }

    [RelayCommand]
    private void SaveSyncConfig()
    {
        if (IsSyncing)
        {
            return;
        }

        SyncErrorMessage = string.Empty;
        SyncSuccessMessage = string.Empty;
        if (!TryBuildSyncConfig(out var config))
        {
            return;
        }

        try
        {
            var saved = _syncService.SaveConfig(config);
            SyncBaseUrl = saved.ApiBaseUrl;
            SyncToken = saved.SyncToken;
            HasSyncLinks = _syncService.LoadState().Links.Count > 0;
            SyncSuccessMessage = "配置已保存。点击“立即同步”即可与 SelfAccountAPI 同步账户。";
        }
        catch (Exception ex)
        {
            SyncErrorMessage = $"保存配置失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SyncNow()
    {
        if (IsSyncing)
        {
            return;
        }

        SyncErrorMessage = string.Empty;
        SyncSuccessMessage = string.Empty;
        if (!TryBuildSyncConfig(out var config))
        {
            return;
        }

        try
        {
            // Persist the configuration first so it survives a failed or offline sync attempt.
            var saved = _syncService.SaveConfig(config);
            SyncBaseUrl = saved.ApiBaseUrl;
            SyncToken = saved.SyncToken;
        }
        catch (Exception ex)
        {
            SyncErrorMessage = $"保存配置失败：{ex.Message}";
            return;
        }

        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        IsSyncing = true;
        try
        {
            var result = await _syncService.SyncAsync();
            ApplySyncResult(result);
        }
        catch (Exception ex)
        {
            SyncErrorMessage = $"同步失败：{ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void ApplySyncResult(SyncResult result)
    {
        // Any run may have applied some remote records and persisted state, so refresh in either case.
        // ReloadAccounts keeps the current category selection and search text (ApplyFilters reuses both).
        ReloadAccounts();
        try
        {
            HasSyncLinks = _syncService.LoadState().Links.Count > 0;
        }
        catch (Exception)
        {
            // Keep the previous value if the state file became unreadable.
        }

        if (result.success)
        {
            SyncSuccessMessage = result.message;
            SyncErrorMessage = string.Empty;
        }
        else
        {
            SyncErrorMessage = result.message;
            SyncSuccessMessage = string.Empty;
        }
    }

    public void ResetSyncLink()
    {
        if (IsSyncing)
        {
            return;
        }

        try
        {
            _syncService.ResetVaultLink();
            HasSyncLinks = _syncService.LoadState().Links.Count > 0;
            IsSyncPanelVisible = true;
            SyncErrorMessage = string.Empty;
            SyncSuccessMessage = "已重置同步关联：本地账户未删除，下次同步会重新建立记录映射。";
        }
        catch (Exception ex)
        {
            SyncErrorMessage = $"重置同步关联失败：{ex.Message}";
        }
    }

    public void SelectionChanged(Account? account)
    {
        IsItemSelected = account is not null;
    }

    public void SearchAc()
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        ReloadAccounts();
    }

    public void Refresh()
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        ReloadAccounts();
    }

    private void ReloadAccounts()
    {
        try
        {
            _allAccounts = _service.GetAllAccounts().ToList();
            RebuildCategories();
            ApplyFilters();
            IsItemSelected = false;
        }
        catch (Exception ex)
        {
            _allAccounts = new List<Account>();
            RebuildCategories();
            ApplyFilters();
            ErrorMessage = $"读取账户失败：{ex.Message}";
        }
    }

    private void RebuildCategories()
    {
        var counts = _allAccounts
            .GroupBy(a => a.AccountCategory ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        _allCategory.Count = _allAccounts.Count;
        for (var i = CategoryFilters.Count - 1; i >= 1; i--)
        {
            if (!counts.ContainsKey(CategoryFilters[i].Name))
            {
                CategoryFilters.RemoveAt(i);
            }
        }

        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = CategoryFilters
                .Skip(1)
                .FirstOrDefault(x => string.Equals(x.Name, pair.Key, StringComparison.Ordinal));
            if (item is null)
            {
                CategoryFilters.Add(new CategoryFilterItem(pair.Key, pair.Key, pair.Value));
            }
            else
            {
                item.Count = pair.Value;
            }
        }

        if (_selectedCategoryItem is null || !CategoryFilters.Contains(_selectedCategoryItem))
        {
            _normalizingCategory = true;
            try
            {
                _selectedCategoryItem = _allCategory;
                OnPropertyChanged(nameof(SelectedCategoryItem));
            }
            finally
            {
                _normalizingCategory = false;
            }
        }
    }

    private void ApplyFilters()
    {
        IEnumerable<Account> query = _allAccounts;
        var selectedName = _selectedCategoryItem?.Name ?? AllCategoriesName;
        if (!string.Equals(selectedName, AllCategoriesName, StringComparison.Ordinal))
        {
            query = query.Where(a =>
                string.Equals(a.AccountCategory, selectedName, StringComparison.Ordinal));
        }

        var search = SearchStr?.Trim() ?? string.Empty;
        if (search.Length > 0)
        {
            query = query.Where(a =>
                a.AccountName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || a.AccountKey.Contains(search, StringComparison.OrdinalIgnoreCase)
                || a.AccountValue.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var visible = query.ToList();
        ResetAccountList(visible);

        HeaderTitle = string.Equals(selectedName, AllCategoriesName, StringComparison.Ordinal)
            ? "所有账户"
            : selectedName;
        var total = _allAccounts.Count;
        SummaryText = total == 0
            ? "尚无账户 · 使用本地加密存储"
            : string.Equals(selectedName, AllCategoriesName, StringComparison.Ordinal)
                ? $"共 {total} 个账户 · 本地加密存储"
                : $"{selectedName} · 共 {total} 个账户";
        VisibleCountText = search.Length > 0
            ? $"找到 {visible.Count} 个"
            : $"{visible.Count} 个账户";

        if (total == 0)
        {
            EmptyTitle = "还没有账户";
            EmptyDescription = "点击“新建账户”，保存第一条本地加密记录。";
            ShowEmptyCreateButton = true;
        }
        else if (visible.Count == 0)
        {
            EmptyTitle = "没有找到匹配的账户";
            EmptyDescription = "换个关键词，或清空搜索/切换分类后再试。";
            ShowEmptyCreateButton = false;
        }
    }

    public async Task SaveInlineAccountAsync(Account account)
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        if (!ValidateAccount(account))
        {
            Refresh();
            ErrorMessage = "请填写类型、名称、Key 和 Value。";
            return;
        }

        try
        {
            await _service.AddOrUpdateAccountAsync(account);
            Refresh();
            NoticeMessage = "Value 已更新";
        }
        catch (Exception ex)
        {
            var message = $"保存失败：{ex.Message}";
            Refresh();
            ErrorMessage = message;
        }
    }

    private static bool ValidateAccount(Account account)
    {
        return !string.IsNullOrWhiteSpace(account.AccountCategory)
            && !string.IsNullOrWhiteSpace(account.AccountName)
            && !string.IsNullOrWhiteSpace(account.AccountKey)
            && !string.IsNullOrWhiteSpace(account.AccountValue);
    }

    private void ResetAccountList(IEnumerable<Account> list)
    {
        var updated = new ObservableCollection<Account>();
        foreach (var account in list)
        {
            updated.Add(account);
        }

        AccountList = updated;
    }
}
