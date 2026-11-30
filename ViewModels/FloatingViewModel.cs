using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;

namespace ClipAssist.ViewModels;

/// <summary>
/// 浮窗专用的轻量视图模型：负责搜索、标签/收藏筛选和列表空状态。
/// 历史、标签和收藏都来自主窗口使用同一套服务，不复制第二份数据。
/// </summary>
public sealed class FloatingViewModel : ObservableObject, IDisposable
{
    private const int MaxVisibleTagFilters = 8;

    private readonly ClipboardHistory _history;
    private readonly TagService? _tagService;
    private readonly ClipboardService? _clipboardService;
    private readonly CollectionViewSource _viewSource;
    private readonly ObservableCollection<TagFilterItem> _tagFilters = [];
    private string _searchText = string.Empty;
    private ClipboardEntry? _selectedItem;
    private TagFilterItem? _selectedTagFilter;
    private bool _isFavoriteFilterSelected;
    private bool _isListEmpty;
    private string _emptyHintText = string.Empty;
    private int _visibleTagLimit = MaxVisibleTagFilters;
    private bool _isActive = true;
    private bool _disposed;

    // 外置大文本搜索要读文件，逐字输入时合并成一次过滤；没有外置记录时不使用，仍然立即过滤。
    private const int SearchDebounceMs = 150;
    private System.Windows.Threading.DispatcherTimer? _searchDebounce;

    public FloatingViewModel(
        ClipboardHistory history,
        TagService? tagService = null,
        ClipboardService? clipboardService = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _tagService = tagService;
        _clipboardService = clipboardService;

        // 独立的 CollectionView：与主窗口的筛选互不影响，但底层集合共享。
        _viewSource = new CollectionViewSource
        {
            Source = _history.DisplayEntries,
        };
        Items = _viewSource.View;
        Items.Filter = MatchesFilter;

        VisibleTagFilters = new ObservableCollection<TagFilterItem>();

        _history.Changed += OnHistoryChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        if (_tagService is not null)
        {
            _tagService.Changed += OnTagsChanged;
        }

        RebuildTagFilters();
        RefreshView();
    }

    /// <summary>经过浮窗自身搜索、标签和收藏条件过滤后的共享历史视图。</summary>
    public ICollectionView Items { get; }

    /// <summary>当前窗口宽度下实际展示的标签圆点；收藏入口单独放在它前面。</summary>
    public ObservableCollection<TagFilterItem> VisibleTagFilters { get; }

    public IReadOnlyList<ClipboardTag> Tags =>
        _tagService is null ? Array.Empty<ClipboardTag>() : _tagService.Tags.ToList();

    public TagFilterItem? SelectedTagFilter => _selectedTagFilter;

    public bool IsFavoriteFilterSelected => _isFavoriteFilterSelected;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value))
            {
                return;
            }

            // 隐藏当前选择，避免搜索后仍保留一条看不见的旧选择。
            SelectedItem = null;
            ScheduleSearchRefresh();
        }
    }

    public ClipboardEntry? SelectedItem
    {
        get => _selectedItem;
        set => SetProperty(ref _selectedItem, value);
    }

    public bool IsListEmpty
    {
        get => _isListEmpty;
        private set => SetProperty(ref _isListEmpty, value);
    }

    public string EmptyHintText
    {
        get => _emptyHintText;
        private set => SetProperty(ref _emptyHintText, value);
    }

    /// <summary>
    /// 按窗口可用宽度限制标签圆点数量。收藏入口始终显示，选中的标签优先保留；
    /// 超出宽度的标签只是不渲染，数据本身仍完整保留。
    /// </summary>
    public void SetVisibleTagLimit(int limit)
    {
        limit = Math.Clamp(limit, 1, MaxVisibleTagFilters);
        if (_visibleTagLimit == limit)
        {
            return;
        }

        _visibleTagLimit = limit;
        UpdateVisibleTagFilters();
    }

    /// <summary>点击标签圆点：选中该标签；再次点击当前标签则取消筛选。</summary>
    public void ToggleTagFilter(TagFilterItem? filter)
    {
        if (filter is null || filter.Kind != TagFilterKind.Custom || !_tagFilters.Contains(filter))
        {
            return;
        }

        var next = filter.IsSelected ? null : filter;
        if (next is not null)
        {
            _isFavoriteFilterSelected = false;
        }

        _selectedTagFilter = next;
        ApplyFilterChange();
    }

    /// <summary>点击收藏圆点：只按收藏状态筛选；再次点击取消。</summary>
    public void ToggleFavoriteFilter()
    {
        _isFavoriteFilterSelected = !_isFavoriteFilterSelected;
        if (_isFavoriteFilterSelected)
        {
            _selectedTagFilter = null;
        }

        ApplyFilterChange();
    }

    /// <summary>给记录设置唯一标签；替换原标签并立即走共享持久化。</summary>
    public bool SetEntryTag(ClipboardEntry entry, ClipboardTag tag)
    {
        if (_tagService is null ||
            !_history.Entries.Contains(entry) ||
            !_tagService.Tags.Contains(tag))
        {
            return false;
        }

        var selected = entry.Tags.SequenceEqual(new[] { tag });
        if (selected)
        {
            return true;
        }

        _tagService.SetEntryTags(entry, new[] { tag });
        return true;
    }

    /// <summary>取消记录当前标签关联；不删除标签定义和历史记录。</summary>
    public bool ClearEntryTag(ClipboardEntry entry)
    {
        if (_tagService is null || !_history.Entries.Contains(entry) || entry.Tags.Count == 0)
        {
            return false;
        }

        return _tagService.ClearEntryTags(new[] { entry }) > 0;
    }

    /// <summary>
    /// 浮窗列表双击复制。复用主窗口同一个 ClipboardService 入口，
    /// 自身写入会由服务抑制，不会产生重复历史。
    /// </summary>
    public bool CopyEntry(ClipboardEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.Text) || _clipboardService is null)
        {
            return false;
        }

        SelectedItem = entry;

        try
        {
            _clipboardService.CopyToClipboard(entry.Text);
            CopyFeedbackService.ShowSuccess(entry);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                L.Format("Main.CopyWriteFailed", ex.Message),
                "ClipAssist",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>与主窗口共用 ClipboardHistory 的收藏状态和持久化通知。</summary>
    public bool ToggleFavorite(ClipboardEntry entry)
    {
        if (!_history.Entries.Contains(entry))
        {
            return false;
        }

        return _history.SetFavorite(entry, !entry.IsFavorite);
    }

    /// <summary>
    /// 浮窗关闭或最小化后暂停过滤和空状态计算；再次显示时补一次。
    /// 共享历史仍由 ClipboardHistory 正常更新，不会暂停剪贴板捕获。
    /// </summary>
    public void SetActive(bool active)
    {
        if (_isActive == active)
        {
            return;
        }

        _isActive = active;
        if (!active)
        {
            return;
        }

        if (SelectedItem is not null && !_history.Entries.Contains(SelectedItem))
        {
            SelectedItem = null;
        }

        RefreshView();
    }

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
                if (!_disposed)
                {
                    RefreshView();
                }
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

    private bool MatchesFilter(object item)
    {
        if (item is not ClipboardEntry entry ||
            !ClipboardSearchMatcher.Matches(entry, _searchText))
        {
            return false;
        }

        if (_isFavoriteFilterSelected)
        {
            return entry.IsFavorite;
        }

        return _selectedTagFilter?.Tag is not { } tag || entry.Tags.Contains(tag);
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        if (SelectedItem is not null && !_history.Entries.Contains(SelectedItem))
        {
            SelectedItem = null;
        }

        RefreshView();
    }

    private void OnTagsChanged(object? sender, EventArgs e)
    {
        RebuildTagFilters();
        ApplyFilterChange();
    }

    private void RebuildTagFilters()
    {
        var selectedId = _selectedTagFilter?.Tag?.Id;

        _tagFilters.Clear();
        if (_tagService is not null)
        {
            foreach (var tag in _tagService.Tags)
            {
                _tagFilters.Add(TagFilterItem.CreateCustom(tag));
            }
        }

        _selectedTagFilter = selectedId is Guid id
            ? _tagFilters.FirstOrDefault(item => item.Tag?.Id == id)
            : null;

        if (_selectedTagFilter is null)
        {
            // 选中的标签已被删除时自动回到“全部”，不保留失效筛选。
            _isFavoriteFilterSelected = _isFavoriteFilterSelected && selectedId is null;
        }

        foreach (var item in _tagFilters)
        {
            item.SetSelected(ReferenceEquals(item, _selectedTagFilter));
        }

        UpdateVisibleTagFilters();
    }

    private void UpdateVisibleTagFilters()
    {
        // 始终按标签原有顺序显示，选中状态只改变高亮，不移动圆点位置。
        var ordered = _tagFilters
            .Take(_visibleTagLimit)
            .ToList();

        if (VisibleTagFilters.SequenceEqual(ordered))
        {
            return;
        }

        VisibleTagFilters.Clear();
        foreach (var item in ordered)
        {
            VisibleTagFilters.Add(item);
        }
    }

    private void ApplyFilterChange()
    {
        foreach (var item in _tagFilters)
        {
            item.SetSelected(ReferenceEquals(item, _selectedTagFilter));
        }

        OnPropertyChanged(nameof(SelectedTagFilter));
        OnPropertyChanged(nameof(IsFavoriteFilterSelected));
        UpdateVisibleTagFilters();
        SelectedItem = null;
        RefreshView();
    }

    /// <summary>
    /// 浮窗关闭后释放它专用的视图和事件订阅；下次打开重新创建，
    /// 避免一个已经关闭的浮窗长期持有第二个 CollectionView。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _searchDebounce?.Stop();
        _searchDebounce = null;
        _history.Changed -= OnHistoryChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        if (_tagService is not null)
        {
            _tagService.Changed -= OnTagsChanged;
        }

        Items.Filter = null;
        _viewSource.Source = null;
        _tagFilters.Clear();
        VisibleTagFilters.Clear();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isActive)
        {
            RefreshView();
        }
    }

    private void RefreshView()
    {
        if (!_isActive)
        {
            return;
        }

        Items.Refresh();

        var total = _history.Entries.Count;
        var hasVisible = Items.Cast<ClipboardEntry>().Any();
        IsListEmpty = !hasVisible;
        EmptyHintText = total == 0
            ? L.Get("Floating.EmptyAll")
            : !string.IsNullOrWhiteSpace(_searchText)
                ? L.Get("Floating.EmptySearch")
                : _isFavoriteFilterSelected
                    ? L.Get("Tag.EmptyFavorites")
                    : _selectedTagFilter is not null
                        ? L.Format("Tag.EmptyCustom", _selectedTagFilter.Name)
                        : L.Get("Floating.EmptySearch");
    }
}