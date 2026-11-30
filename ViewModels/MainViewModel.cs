using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;
using ClipAssist.Views;

namespace ClipAssist.ViewModels;

/// <summary>
/// 主窗口 ViewModel：只负责“展示与交互”，数据从 ClipboardHistory 来、
/// 剪贴板读写通过 ClipboardService 完成，自身不直接调用 Win32。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly ClipboardHistory _history;
    private readonly ClipboardService _clipboardService;
    private readonly TagService? _tagService;
    private readonly Func<string, string, string, bool> _confirmDelete;
    private readonly Func<Action<bool>?, Task<HistorySaveResult>> _saveHistory;
    private readonly ObservableCollection<ClipboardEntry> _selectedEntries = new();

    private string _searchText = string.Empty;
    private ClipboardEntry? _selectedItem;
    private TagFilterItem? _selectedTagFilter;
    private string _statusText = string.Empty;
    private string _emptyHintText = string.Empty;
    private bool _isListEmpty;
    private bool _isSelectionMode;
    private bool _deleteInProgress;
    private bool _bulkUpdateInProgress;
    private bool _isViewActive = true;

    // 过滤条件（搜索词/标签页）变化后需要让集合视图重新筛选一次；
    // 其它历史变更（新增、置顶、移动、删除）由 ObservableCollection 自行通知，
    // 无需对整个视图做 Reset。
    private bool _filterDirty = true;

    // 外置大文本搜索要读文件，逐字输入时合并成一次过滤；没有外置记录时不使用，仍然立即过滤。
    private const int SearchDebounceMs = 150;
    private System.Windows.Threading.DispatcherTimer? _searchDebounce;

    public MainViewModel(
        ClipboardHistory history,
        ClipboardService clipboardService,
        string? initialNotice = null,
        Func<string, string, bool>? confirmDelete = null,
        Func<Action<bool>?, Task<HistorySaveResult>>? saveHistory = null,
        TagService? tagService = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _tagService = tagService;
        _confirmDelete = confirmDelete is null
            ? ConfirmDeleteWithDialog
            : (title, message, _) => confirmDelete(title, message);
        _saveHistory = saveHistory ?? SaveHistoryInMemory;

        _history.Changed += OnHistoryChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        _selectedEntries.CollectionChanged += OnSelectedEntriesChanged;

        // 默认视图 + 过滤谓词：搜索和标签只影响显示，不修改历史数据。
        Items = CollectionViewSource.GetDefaultView(_history.DisplayEntries);
        TagFilters = new ObservableCollection<TagFilterItem>();
        RebuildTagFilters();
        Items.Filter = MatchesFilter;

        CopyCommand = new RelayCommand(CopySelected, () => SelectedItem is not null);
        ClearCommand = new RelayCommand(
            ClearAll,
            () => !_deleteInProgress && !_bulkUpdateInProgress && _history.Entries.Count > 0);
        DeleteEntryCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is ClipboardEntry entry)
                {
                    _ = DeleteEntryAsync(entry);
                }
            },
            parameter => parameter is ClipboardEntry && !_deleteInProgress && !_bulkUpdateInProgress);
        BatchDeleteCommand = new RelayCommand(
            () => _ = DeleteSelectedAsync(),
            () => !_deleteInProgress && !_bulkUpdateInProgress && IsSelectionMode && SelectedCount > 0);
        BatchUnpinCommand = new RelayCommand(
            () => _ = UnpinSelectedAsync(),
            () => CanBulkUpdate() && _selectedEntries.Any(entry => entry.IsPinned));
        BatchUnfavoriteCommand = new RelayCommand(
            () => _ = UnfavoriteSelectedAsync(),
            () => CanBulkUpdate() && _selectedEntries.Any(entry => entry.IsFavorite));
        BatchClearTagsCommand = new RelayCommand(
            () => _ = ClearSelectedTagsAsync(),
            () => CanBulkUpdate() && _tagService is not null &&
                  _selectedEntries.Any(entry => entry.Tags.Count > 0));
        BatchPinCommand = new RelayCommand(
            () => _ = PinSelectedAsync(),
            () => CanBulkUpdate() && _selectedEntries.Any(entry => !entry.IsPinned));
        BatchFavoriteCommand = new RelayCommand(
            () => _ = FavoriteSelectedAsync(),
            () => CanBulkUpdate() && _selectedEntries.Any(entry => !entry.IsFavorite));

        RefreshView();

        // 文件损坏、读取失败等启动提示，放在统计信息之后展示。
        if (!string.IsNullOrWhiteSpace(initialNotice))
        {
            StatusText = initialNotice;
        }
    }

    /// <summary>请求界面清空 ListBox 的多选集合（例如搜索条件改变或退出多选）。</summary>
    public event EventHandler? SelectionResetRequested;

    /// <summary>
    /// 主窗口隐藏到托盘时暂停列表刷新。历史数据仍由 ClipboardHistory 正常维护，
    /// 只是不再为不可见的列表重算过滤、排序和状态文本；重新显示时补一次。
    /// </summary>
    public void SetViewActive(bool active)
    {
        if (_isViewActive == active)
        {
            return;
        }

        _isViewActive = active;
        if (!active)
        {
            return;
        }

        // 隐藏期间可能有记录被新复制内容挤出上限，恢复时先清理失效选择。
        PruneSelection();
        RefreshView();
    }

    private static bool ConfirmDeleteWithDialog(string title, string message, string confirmText)
    {
        var owner = Application.Current?.Windows
            .Cast<Window>()
            .FirstOrDefault(window => window.IsActive)
            ?? Application.Current?.MainWindow;

        return ConfirmDialog.Show(owner, title, message, confirmText);
    }

    private static Task<HistorySaveResult> SaveHistoryInMemory(Action<bool>? afterSave)
    {
        // 单元测试/无持久化调用时的默认实现：内存删除视为成功。
        afterSave?.Invoke(true);
        return Task.FromResult(new HistorySaveResult(true, null));
    }

    /// <summary>在状态栏显示一条临时提示（保存失败、文件损坏等）。</summary>
    public void ShowNotice(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusText = message;
        }
    }

    /// <summary>经过搜索过滤后的视图，绑定给 ListBox。</summary>
    public ICollectionView Items { get; }

    /// <summary>标签栏：内置“全部”“收藏”，后面是自定义标签。</summary>
    public ObservableCollection<TagFilterItem> TagFilters { get; }

    public TagFilterItem? SelectedTagFilter => _selectedTagFilter;

    public IReadOnlyList<ClipboardTag> AvailableTags =>
        _tagService is null ? Array.Empty<ClipboardTag>() : _tagService.Tags.ToList();

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                // 搜索条件变化后旧选择可能被隐藏；无论单选还是多选都清空，
                // 防止多选里残留看不见的旧记录被批量删除。
                _filterDirty = true;
                ClearSelection();
                OnPropertyChanged(nameof(CanReorder));
                OnPropertyChanged(nameof(IsSearchActive));
                ScheduleSearchRefresh();
            }
        }
    }

    public ClipboardEntry? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsSelectionMode
    {
        get => _isSelectionMode;
        private set
        {
            if (!SetProperty(ref _isSelectionMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ListSelectionMode));
            OnPropertyChanged(nameof(SelectionModeButtonText));
            OnPropertyChanged(nameof(CanReorder));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>ListBox 的 SelectionMode；单条复制时仍保持单选。</summary>
    public SelectionMode ListSelectionMode =>
        IsSelectionMode ? SelectionMode.Multiple : SelectionMode.Single;

    /// <summary>
    /// 搜索过滤时 ListBox 的索引和真实集合不一致，直接禁用内部排序，
    /// 避免把过滤视图的索引当成原始集合索引。
    /// 多选模式下也禁用，防止拖动与批量选择互相干扰。
    /// </summary>
    public bool CanReorder => !IsSelectionMode && string.IsNullOrWhiteSpace(_searchText);

    public bool IsSearchActive => !string.IsNullOrWhiteSpace(_searchText);

    public bool IsTagFilterActive => _selectedTagFilter is { Kind: not TagFilterKind.All };

    /// <summary>切换标签过滤。只改变视图，不改动历史集合或原始排序。</summary>
    public void SelectTagFilter(TagFilterItem? filter)
    {
        if (filter is null || !TagFilters.Contains(filter))
        {
            return;
        }

        foreach (var item in TagFilters)
        {
            item.SetSelected(ReferenceEquals(item, filter));
        }

        _selectedTagFilter = filter;
        _filterDirty = true;
        ClearSelection();
        RefreshView();
    }

    public TagCreationResult CreateTag(string? name, string? iconKey, string? colorHex)
    {
        if (_tagService is null)
        {
            return new TagCreationResult(null, L.Get("Tag.ServiceMissing"));
        }

        var result = _tagService.Create(name, iconKey, colorHex);
        if (result.Tag is null)
        {
            return result;
        }

        RebuildTagFilters(result.Tag.Id);
        ClearSelection();
        RefreshView();
        StatusText = L.Format("Tag.CreateSuccess", result.Tag.Name);
        return result;
    }

    public TagCreationResult UpdateTag(
        ClipboardTag tag,
        string? name,
        string? iconKey,
        string? colorHex)
    {
        if (_tagService is null)
        {
            return new TagCreationResult(null, L.Get("Tag.ServiceMissing"));
        }

        var result = _tagService.Update(tag, name, iconKey, colorHex);
        if (result.Tag is null)
        {
            return result;
        }

        // 标签栏的名称/图标/颜色不是实时绑定，重建并保留当前选中项。
        RebuildTagFilters();
        RefreshView();
        StatusText = L.Format("Tag.UpdateSuccess", result.Tag.Name);
        return result;
    }

    public string? DeleteTag(ClipboardTag tag)
    {
        if (_tagService is null)
        {
            return L.Get("Tag.ServiceMissing");
        }

        var error = _tagService.Delete(tag);
        if (error is not null)
        {
            return error;
        }

        RebuildTagFilters();
        ClearSelection();
        RefreshView();
        StatusText = L.Format("Tag.DeleteSuccess", tag.Name);
        return null;
    }

    public void SetEntryTags(ClipboardEntry entry, IEnumerable<ClipboardTag> tags)
    {
        if (_tagService is null)
        {
            return;
        }

        _tagService.SetEntryTags(entry, tags);
        RefreshView();
        StatusText = L.Get("Tag.Updated");
    }

    private void RebuildTagFilters(Guid? selectTagId = null)
    {
        var previousKind = _selectedTagFilter?.Kind;
        var previousTagId = _selectedTagFilter?.Tag?.Id;

        TagFilters.Clear();
        var all = TagFilterItem.CreateAll();
        var favorites = TagFilterItem.CreateFavorites();
        TagFilters.Add(all);
        TagFilters.Add(favorites);

        if (_tagService is not null)
        {
            foreach (var tag in _tagService.Tags)
            {
                TagFilters.Add(TagFilterItem.CreateCustom(tag));
            }
        }

        TagFilterItem? target = selectTagId is Guid id
            ? TagFilters.FirstOrDefault(item => item.Tag?.Id == id)
            : null;

        target ??= previousKind switch
        {
            TagFilterKind.Favorites => favorites,
            TagFilterKind.Custom when previousTagId is Guid tagId =>
                TagFilters.FirstOrDefault(item => item.Tag?.Id == tagId),
            _ => all,
        };

        target ??= all;
        foreach (var item in TagFilters)
        {
            item.SetSelected(ReferenceEquals(item, target));
        }

        _selectedTagFilter = target;
        _filterDirty = true;
    }

    public string SelectionModeButtonText =>
        L.Get(IsSelectionMode ? "Main.ExitSelection" : "Main.ToggleSelection");

    /// <summary>
    /// 当前视图中的记录是否已全部选中。用于把“全选当前”和“取消全选”
    /// 合并成同一个按钮；搜索结果或标签过滤改变后，视图内容变化会重新计算。
    /// </summary>
    public bool AreAllVisibleSelected
    {
        get
        {
            if (!IsSelectionMode || _selectedEntries.Count == 0)
            {
                return false;
            }

            var anyVisible = false;
            foreach (var item in Items)
            {
                if (item is not ClipboardEntry entry)
                {
                    continue;
                }

                anyVisible = true;
                if (!_selectedEntries.Contains(entry))
                {
                    return false;
                }
            }

            return anyVisible;
        }
    }

    /// <summary>合并后的全选按钮文字：全选当前 / 取消全选。</summary>
    public string SelectAllButtonText =>
        L.Get(AreAllVisibleSelected ? "Main.ClearSelection" : "Main.SelectAll");

    public string SelectAllButtonTooltip =>
        L.Get(AreAllVisibleSelected ? "Main.ClearSelectionTooltip" : "Main.SelectAllTooltip");

    public int SelectedCount => _selectedEntries.Count;

    public bool HasSelection => SelectedCount > 0;

    public string SelectionCountText => L.Format("Main.SelectionCount", SelectedCount);

    /// <summary>当前过滤后的可见记录；不包含被搜索隐藏的记录。</summary>
    public IReadOnlyList<ClipboardEntry> VisibleEntries =>
        Items.Cast<ClipboardEntry>().ToList();

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string EmptyHintText
    {
        get => _emptyHintText;
        private set => SetProperty(ref _emptyHintText, value);
    }

    public bool IsListEmpty
    {
        get => _isListEmpty;
        private set => SetProperty(ref _isListEmpty, value);
    }

    public ICommand CopyCommand { get; }

    public ICommand ClearCommand { get; }

    public ICommand DeleteEntryCommand { get; }

    public ICommand BatchDeleteCommand { get; }

    public ICommand BatchUnpinCommand { get; }

    public ICommand BatchUnfavoriteCommand { get; }

    public ICommand BatchClearTagsCommand { get; }

    public ICommand BatchPinCommand { get; }

    public ICommand BatchFavoriteCommand { get; }

    private bool CanBulkUpdate() =>
        !_deleteInProgress && !_bulkUpdateInProgress && IsSelectionMode && SelectedCount > 0;

    /// <summary>
    /// 搜索词变化后的刷新入口。搜索词为空或历史里没有外置大文本时立即过滤（与以前完全一致）；
    /// 否则等输入停顿 150 ms 再过滤一次，避免逐字输入时反复流式读文件。
    /// </summary>
    private void ScheduleSearchRefresh()
    {
        if (string.IsNullOrWhiteSpace(_searchText) || !HasExternalEntries())
        {
            _searchDebounce?.Stop();
            RefreshView();
            return;
        }

        if (_searchDebounce is null)
        {
            _searchDebounce = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(SearchDebounceMs),
            };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce?.Stop();
                RefreshView();
            };
        }

        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private bool HasExternalEntries()
    {
        foreach (var entry in _history.Entries)
        {
            if (entry.IsExternal)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>列表过滤谓词：搜索与当前标签必须同时满足。</summary>
    private bool MatchesFilter(object item) =>
        item is ClipboardEntry entry && MatchesFilter(entry);

    private bool MatchesFilter(ClipboardEntry entry)
    {
        if (!ClipboardSearchMatcher.Matches(entry, _searchText))
        {
            return false;
        }

        return _selectedTagFilter?.Kind switch
        {
            TagFilterKind.Favorites => entry.IsFavorite,
            TagFilterKind.Custom => _selectedTagFilter.Tag is not null &&
                                    entry.Tags.Contains(_selectedTagFilter.Tag),
            _ => true,
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var filter in TagFilters)
        {
            filter.RefreshName();
        }

        OnPropertyChanged(nameof(SelectionModeButtonText));
        OnPropertyChanged(nameof(SelectionCountText));
        NotifySelectAllState();
        if (_isViewActive)
        {
            RefreshView();
        }
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        // 托盘状态下主窗口不可见，没必要为列表重算过滤、排序、状态文本或命令状态；
        // 重新显示时 SetViewActive(true) 会补一次 PruneSelection + RefreshView。
        if (!_isViewActive)
        {
            return;
        }

        // 新记录可能影响“清空”按钮是否可用；删除/恢复也可能让已选 ID 失效。
        PruneSelection();
        CommandManager.InvalidateRequerySuggested();
        RefreshView();
    }

    private void OnSelectedEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionCountText));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>由主窗口在 ListBox.SelectionChanged 后把选中项同步进来。</summary>
    public void UpdateSelectedEntries(IEnumerable<ClipboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        // 用集合做一次存在性判断：原先对每个选中项都调用 Entries.Contains，
        // 全选 500 条时是 O(n²) 的引用比较。
        var known = new HashSet<ClipboardEntry>(_history.Entries);
        var seen = new HashSet<ClipboardEntry>();
        var current = new List<ClipboardEntry>();
        foreach (var entry in entries)
        {
            if (known.Contains(entry) && seen.Add(entry))
            {
                current.Add(entry);
            }
        }

        if (_selectedEntries.SequenceEqual(current))
        {
            return;
        }

        _selectedEntries.Clear();
        foreach (var entry in current)
        {
            _selectedEntries.Add(entry);
        }

        NotifySelectAllState();
    }

    private void NotifySelectAllState()
    {
        OnPropertyChanged(nameof(AreAllVisibleSelected));
        OnPropertyChanged(nameof(SelectAllButtonText));
        OnPropertyChanged(nameof(SelectAllButtonTooltip));
    }

    public void ToggleSelectionMode() => SetSelectionMode(!IsSelectionMode);

    public void SetSelectionMode(bool enabled)
    {
        if (IsSelectionMode == enabled)
        {
            return;
        }

        if (!enabled)
        {
            // 在切回单选模式前清空原生 SelectedItems，否则 ListBox 会拒绝在单选模式中改多选集合。
            ClearSelection();
        }

        IsSelectionMode = enabled;
    }

    /// <summary>清空多选并通知主窗口清除 ListBox 的原生选中集合。</summary>
    public void ClearSelection()
    {
        if (_selectedEntries.Count > 0)
        {
            _selectedEntries.Clear();
        }

        if (SelectedItem is not null)
        {
            SelectedItem = null;
        }

        SelectionResetRequested?.Invoke(this, EventArgs.Empty);
        CommandManager.InvalidateRequerySuggested();
        NotifySelectAllState();
    }

    private void PruneSelection()
    {
        if (_selectedEntries.Count == 0)
        {
            return;
        }

        var known = new HashSet<ClipboardEntry>(_history.Entries);
        var stale = _selectedEntries
            .Where(entry => !known.Contains(entry))
            .ToList();

        foreach (var entry in stale)
        {
            _selectedEntries.Remove(entry);
        }
    }

    private void RefreshView()
    {
        if (!_isViewActive)
        {
            return;
        }

        // 过滤条件没有变化、且当前没有启用任何过滤时，视图内容与顺序完全由
        // 集合本身决定，ObservableCollection 的通知已经足够；此时再调用
        // Items.Refresh() 会让 ListView 整体 Reset 并重建容器，纯属浪费。
        var filterActive = IsTagFilterActive || IsSearchActive;
        if (_filterDirty || filterActive)
        {
            Items.Refresh();
            _filterDirty = false;
        }

        // 过滤后视图内容可能整体换掉，“全选当前”按钮的文字需要跟着变。
        NotifySelectAllState();

        // 一次遍历统计总数/置顶/收藏；可见数直接取已过滤视图，
        // 避免在每次历史变更时对 500 条记录重复执行三遍筛选。
        var total = 0;
        var pinned = 0;
        var favorite = 0;
        foreach (var entry in _history.Entries)
        {
            total++;
            if (entry.IsPinned)
            {
                pinned++;
            }

            if (entry.IsFavorite)
            {
                favorite++;
            }
        }

        var visible = filterActive ? Items.Cast<ClipboardEntry>().Count() : total;
        var tagFiltered = _selectedTagFilter is { Kind: not TagFilterKind.All };
        var filtered = !string.IsNullOrWhiteSpace(_searchText) || tagFiltered;

        IsListEmpty = visible == 0;
        EmptyHintText = total == 0
            ? L.Get("Main.EmptyAll")
            : !string.IsNullOrWhiteSpace(_searchText)
                ? L.Get("Main.EmptySearch")
                : _selectedTagFilter?.Kind switch
                {
                    TagFilterKind.Favorites => L.Get("Tag.EmptyFavorites"),
                    TagFilterKind.Custom => L.Format("Tag.EmptyCustom", _selectedTagFilter.Name),
                    _ => L.Get("Main.EmptySearch"),
                };

        if (total == 0)
        {
            StatusText = L.Get("Main.StatusEmpty");
            return;
        }

        StatusText = filtered
            ? L.Format(
                "Main.StatusFilteredDetail",
                visible,
                total,
                pinned,
                favorite,
                _history.MaxEntries)
            : L.Format(
                "Main.StatusDetail",
                total,
                pinned,
                favorite,
                _history.MaxEntries);
    }

    public async Task UnpinSelectedAsync()
    {
        if (!CanBulkUpdate())
        {
            return;
        }

        var targets = _selectedEntries.Where(entry => entry.IsPinned).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var beforeOrder = _history.Entries.ToList();
        var beforeState = targets.ToDictionary(entry => entry, entry => entry.IsPinned);
        var count = _history.ClearPinned(targets);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var pair in beforeState)
                {
                    pair.Key.IsPinned = pair.Value;
                }

                _history.ReplaceAll(beforeOrder);
            },
            "Main.UnpinnedMany");
    }

    public async Task UnfavoriteSelectedAsync()
    {
        if (!CanBulkUpdate())
        {
            return;
        }

        var targets = _selectedEntries.Where(entry => entry.IsFavorite).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var beforeOrder = _history.Entries.ToList();
        var beforeState = targets.ToDictionary(entry => entry, entry => entry.IsFavorite);
        var count = _history.ClearFavorites(targets);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var pair in beforeState)
                {
                    pair.Key.IsFavorite = pair.Value;
                }

                _history.ReplaceAll(beforeOrder);
            },
            "Main.UnfavoritedMany");
    }

    public async Task ClearSelectedTagsAsync()
    {
        if (!CanBulkUpdate() || _tagService is null)
        {
            return;
        }

        var targets = _selectedEntries.Where(entry => entry.Tags.Count > 0).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var beforeState = targets.ToDictionary(
            entry => entry,
            entry => entry.Tags.ToList());
        var count = _tagService.ClearEntryTags(targets);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var pair in beforeState)
                {
                    pair.Key.Tags.Clear();
                    foreach (var tag in pair.Value)
                    {
                        pair.Key.Tags.Add(tag);
                    }
                }

                _history.NotifyTagsChanged();
            },
            "Main.UntaggedMany");
    }

    public async Task PinSelectedAsync()
    {
        if (!CanBulkUpdate())
        {
            return;
        }

        var targets = _selectedEntries.Where(entry => !entry.IsPinned).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var beforeOrder = _history.Entries.ToList();
        var count = _history.PinEntries(targets);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var entry in targets)
                {
                    entry.IsPinned = false;
                }

                _history.ReplaceAll(beforeOrder);
            },
            "Main.PinnedMany");
    }

    public async Task FavoriteSelectedAsync()
    {
        if (!CanBulkUpdate())
        {
            return;
        }

        var targets = _selectedEntries.Where(entry => !entry.IsFavorite).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var count = _history.FavoriteEntries(targets);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var entry in targets)
                {
                    entry.IsFavorite = false;
                }
            },
            "Main.FavoritedMany");
    }

    /// <summary>
    /// 批量添加同一个标签。仍遵守“每条记录最多一个标签”，
    /// 复用 <see cref="TagService.AddEntryTag"/> 的单次通知与持久化流程。
    /// </summary>
    public async Task AddTagToSelectedAsync(ClipboardTag? tag)
    {
        if (tag is null || !CanBulkUpdate() || _tagService is null)
        {
            return;
        }

        var targets = _selectedEntries.ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var beforeState = targets.ToDictionary(
            entry => entry,
            entry => entry.Tags.ToList());
        var count = _tagService.AddEntryTag(targets, tag);
        if (count == 0)
        {
            return;
        }

        await CommitBulkAsync(
            count,
            () =>
            {
                foreach (var pair in beforeState)
                {
                    pair.Key.Tags.Clear();
                    foreach (var previous in pair.Value)
                    {
                        pair.Key.Tags.Add(previous);
                    }
                }

                _history.NotifyTagsChanged();
            },
            "Main.TaggedMany");
    }

    private async Task CommitBulkAsync(int count, Action rollback, string successKey)
    {
        _bulkUpdateInProgress = true;
        CommandManager.InvalidateRequerySuggested();

        var reverted = false;
        var committed = false;

        void RevertOnce()
        {
            if (reverted)
            {
                return;
            }

            reverted = true;
            rollback();
        }

        try
        {
            var saveResult = await _saveHistory(success =>
            {
                if (!success)
                {
                    RevertOnce();
                }
            });

            if (!saveResult.Success)
            {
                RevertOnce();
                StatusText = saveResult.Error ?? L.Get("Main.BulkSaveFailed");
                return;
            }

            committed = true;
            RefreshView();
            StatusText = L.Format(successKey, count);
            ClearSelectionIfFilteredOut();
        }
        catch (Exception ex)
        {
            RevertOnce();
            StatusText = committed
                ? L.Format("Main.BulkUiFailed", ex.Message)
                : L.Format("Main.BulkUpdateFailed", ex.Message);
        }
        finally
        {
            _bulkUpdateInProgress = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ClearSelectionIfFilteredOut()
    {
        if (_selectedEntries.Count == 0)
        {
            return;
        }

        var visible = VisibleEntries.ToHashSet();
        if (_selectedEntries.Any(entry => !visible.Contains(entry)))
        {
            ClearSelection();
        }
    }

    public async Task DeleteEntryAsync(ClipboardEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        await DeleteEntriesAsync(new[] { entry }, batch: false);
    }

    /// <summary>
    /// 行尾删除按钮使用：不弹确认对话框，直接删除并沿用同一套保存、失败恢复与状态提示。
    /// </summary>
    public Task DeleteEntryImmediatelyAsync(ClipboardEntry? entry)
    {
        return entry is null
            ? Task.CompletedTask
            : DeleteEntriesAsync(new[] { entry }, batch: false, skipConfirmation: true);
    }

    public async Task DeleteSelectedAsync()
    {
        var targets = _selectedEntries.ToList();
        if (targets.Count == 0)
        {
            return;
        }

        await DeleteEntriesAsync(targets, batch: true);
    }

    private async Task DeleteEntriesAsync(
        IReadOnlyList<ClipboardEntry> targets,
        bool batch,
        bool clearAll = false,
        bool skipConfirmation = false)
    {
        if (_deleteInProgress || _bulkUpdateInProgress || targets.Count == 0)
        {
            return;
        }

        var ids = targets
            .Select(entry => entry.Id)
            .Where(id => _history.Entries.Any(entry => entry.Id == id))
            .ToHashSet();

        if (ids.Count == 0)
        {
            StatusText = L.Get("Main.RecordMissing");
            return;
        }

        var count = ids.Count;

        if (!skipConfirmation)
        {
            string title;
            string message;
            string confirmText;

            if (clearAll)
            {
                title = L.Get("Main.ClearTitle");
                message = L.Get("Main.ClearDetail");
                confirmText = L.Get("Main.ConfirmClear");
            }
            else if (batch)
            {
                title = L.Get("Main.DeleteSelectedTitle");
                message = L.Format("Main.DeleteSelectedDetail", count);
                confirmText = L.Get("Main.ConfirmDeleteSelected");
            }
            else
            {
                title = L.Get("Main.DeleteOneTitle");
                message = L.Format("Main.DeleteOneDetail", PreviewForDialog(targets[0].Preview));
                confirmText = L.Get("Main.ConfirmDelete");
            }

            bool confirmed;

            try
            {
                confirmed = _confirmDelete(title, message, confirmText);
            }
            catch (Exception ex)
            {
                StatusText = L.Format("Main.DeleteConfirmFailed", ex.Message);
                return;
            }

            if (!confirmed)
            {
                return;
            }
        }

        _deleteInProgress = true;
        CommandManager.InvalidateRequerySuggested();

        var removed = _history.RemoveByIds(ids);
        if (removed.Count == 0)
        {
            _deleteInProgress = false;
            StatusText = L.Get("Main.RecordMissing");
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        var restored = false;
        var committed = false;

        try
        {
            var saveResult = await _saveHistory(success =>
            {
                if (success)
                {
                    return;
                }

                // 在保存锁释放前恢复，防止排队中的后台保存把失败状态写进文件。
                _history.Restore(removed);
                restored = true;
            });

            if (!saveResult.Success)
            {
                if (!restored)
                {
                    _history.Restore(removed);
                }

                StatusText = saveResult.Error ?? L.Get("Main.DeleteSaveFailed");
                return;
            }

            // 到这里文件已经写入成功，后续界面清理即使异常也不能回滚，
            // 否则会出现“界面有记录、文件已删除”的不一致。
            committed = true;

            if (batch || clearAll)
            {
                if (IsSelectionMode)
                {
                    SetSelectionMode(false);
                }
                else
                {
                    ClearSelection();
                }
            }
            else if (SelectedItem is not null &&
                     removed.Any(item => ReferenceEquals(item.Entry, SelectedItem)))
            {
                SelectedItem = null;
            }

            StatusText = clearAll
                ? L.Format("Main.ClearedDetail", count)
                : count == 1 ? L.Get("Main.DeletedOne") : L.Format("Main.DeletedMany", count);
        }
        catch (Exception ex)
        {
            if (!committed && !restored)
            {
                _history.Restore(removed);
            }

            StatusText = committed
                ? L.Format("Main.DeletedUiFailed", count, ex.Message)
                : L.Format("Main.DeleteFailed", ex.Message);
        }
        finally
        {
            _deleteInProgress = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private static string PreviewForDialog(string text)
    {
        var preview = text
            .Replace("\r\n", " ")
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Replace('\t', ' ');

        return preview.Length <= 100 ? preview : preview[..100] + "…";
    }

    /// <summary>
    /// 把一条记录移动到另一条记录之前/之后。只允许在同一置顶区域内移动；
    /// 目标区域不同时拒绝操作，置顶状态保持不变。
    /// </summary>
    public bool MoveEntry(ClipboardEntry? source, ClipboardEntry? target, bool after)
    {
        if (source is null || target is null || ReferenceEquals(source, target))
        {
            return false;
        }

        if (!CanReorder)
        {
            StatusText = IsSearchActive
                ? L.Get("Main.ReorderBlockedSearch")
                : L.Get("Main.ReorderBlockedMode");
            return false;
        }

        if (!_history.Entries.Contains(source) || !_history.Entries.Contains(target))
        {
            return false;
        }

        // 当前剪贴板记录固定在最上方，拖动它只会造成“看起来没动”的错觉。
        if (ReferenceEquals(source, _history.CurrentEntry) || ReferenceEquals(target, _history.CurrentEntry))
        {
            StatusText = L.Get("Main.ReorderBlockedCurrent");
            return false;
        }

        if (source.IsPinned != target.IsPinned)
        {
            StatusText = L.Get("Main.ReorderBlockedPinned");
            return false;
        }

        var targetIndex = _history.IndexOf(target);
        if (targetIndex < 0)
        {
            return false;
        }

        var moved = _history.MoveToSlot(source, after ? targetIndex + 1 : targetIndex);
        if (!moved)
        {
            StatusText = L.Get("Main.ReorderUnchanged");
            return false;
        }

        SelectedItem = source;
        StatusText = L.Get("Main.ReorderDone");
        return true;
    }

    /// <summary>无目标记录时移动到所属区域的开头或末尾。</summary>
    public bool MoveEntryToBoundary(ClipboardEntry? source, bool toEnd)
    {
        if (source is null || !CanReorder || !_history.Entries.Contains(source))
        {
            return false;
        }

        if (ReferenceEquals(source, _history.CurrentEntry))
        {
            StatusText = L.Get("Main.ReorderBlockedCurrent");
            return false;
        }

        var slot = source.IsPinned
            ? (toEnd ? _history.PinnedCount : 0)
            : (toEnd ? _history.Entries.Count : _history.PinnedCount);

        if (!_history.MoveToSlot(source, slot))
        {
            StatusText = L.Get("Main.ReorderUnchanged");
            return false;
        }

        SelectedItem = source;
        StatusText = L.Get("Main.ReorderDone");
        return true;
    }

    /// <summary>右键菜单：切换指定记录的置顶状态。</summary>
    public void TogglePinned(ClipboardEntry? entry)
    {
        if (entry is null || !_history.Entries.Contains(entry))
        {
            return;
        }

        var pinned = !entry.IsPinned;
        if (!_history.SetPinned(entry, pinned))
        {
            return;
        }

        SelectedItem = entry;
        StatusText = L.Get(pinned ? "Main.PinnedOn" : "Main.PinnedOff");
    }

    /// <summary>右键菜单：切换指定记录的收藏状态，不改变列表位置。</summary>
    public void ToggleFavorite(ClipboardEntry? entry)
    {
        if (entry is null || !_history.Entries.Contains(entry))
        {
            return;
        }

        var favorite = !entry.IsFavorite;
        if (!_history.SetFavorite(entry, favorite))
        {
            return;
        }

        SelectedItem = entry;
        StatusText = L.Get(favorite ? "Main.FavoriteOn" : "Main.FavoriteOff");
    }

    private void CopySelected() => CopyEntry(SelectedItem);

    /// <summary>
    /// 复制指定记录。工具栏“复制”按钮和列表双击共用这一个入口：
    /// 复制源永远是完整 Text，不使用列表展示用的 Preview。
    /// </summary>
    public void CopyEntry(ClipboardEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.Text))
        {
            StatusText = L.Get("Main.CopyNoText");
            return;
        }

        // 双击时也让选中状态跟上，按钮可用性和视觉选中保持一致。
        SelectedItem = entry;

        try
        {
            // 由 ClipboardService 负责“抑制自己写入造成的重复记录”。
            _clipboardService.CopyToClipboard(entry.Text);
            CopyFeedbackService.ShowSuccess(entry);
            StatusText = L.Get("Main.CopySuccess");
        }
        catch (Exception ex)
        {
            // 先给出明确失败提示，再弹出具体原因；绝不显示“已复制”。
            StatusText = L.Get("Main.CopyBusy");
            MessageBox.Show(
                L.Format("Main.CopyWriteFailed", ex.Message),
                "ClipAssist",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ClearAll()
    {
        if (_history.Entries.Count == 0)
        {
            return;
        }

        // 清空也走同一套“先确认、再删除、保存失败回滚”的事务，
        // 避免保存失败时界面显示已清空、重启后记录又出现。
        var targets = _history.Entries.ToList();
        _ = DeleteEntriesAsync(targets, batch: false, clearAll: true);
    }
}