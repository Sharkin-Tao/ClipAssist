using System.Collections.ObjectModel;
using ClipAssist.Models;

namespace ClipAssist.Services;

/// <summary>
/// 删除记录时保留原始位置，保存失败后可以原位恢复。
/// </summary>
public sealed record RemovedHistoryEntry(int Index, ClipboardEntry Entry);

/// <summary>
/// 剪贴板历史的数据管理者，只负责“存哪些、怎么排序、怎么去重、怎么裁剪”，
/// 不碰剪贴板 API，也不碰界面。这样以后做持久化时只需要替换这一层的数据来源。
/// </summary>
public sealed class ClipboardHistory
{
    /// <summary>默认上限：最多保留 500 条，超出时删除最旧的记录。</summary>
    public const int DefaultMaxEntries = 500;

    private readonly ObservableCollection<ClipboardEntry> _entries = new();
    private ClipboardEntry? _latestEntry;

    public ClipboardHistory(int maxEntries = DefaultMaxEntries)
    {
        MaxEntries = Math.Max(1, maxEntries);
        Entries = new ReadOnlyObservableCollection<ClipboardEntry>(_entries);
    }

    /// <summary>只读视图，界面绑定它，外部无法直接增删。</summary>
    public ReadOnlyObservableCollection<ClipboardEntry> Entries { get; }

    public int MaxEntries { get; }

    /// <summary>集合内容发生变化时触发，供 ViewModel 刷新统计信息。</summary>
    public event EventHandler? Changed;

    /// <summary>当前置顶记录数。置顶记录始终占据集合最前面的连续区间。</summary>
    public int PinnedCount => _entries.Count(entry => entry.IsPinned);

    /// <summary>
    /// 当前对应剪贴板内容的那条记录。只用于界面高亮，重启后为 null，
    /// 因此不写盘，也不会改变任何业务字段或排序。
    /// </summary>
    public ClipboardEntry? LatestEntry => _latestEntry;

    /// <summary>
    /// 把“最新复制”标记移动到指定记录，先清掉上一条，保证最多一条高亮。
    /// 只发单条属性通知，不触发 Changed，避免多一次列表刷新与磁盘写入。
    /// </summary>
    public void MarkLatest(ClipboardEntry? entry)
    {
        if (ReferenceEquals(_latestEntry, entry))
        {
            return;
        }

        var previous = _latestEntry;
        _latestEntry = entry;

        if (previous is not null)
        {
            previous.IsLatest = false;
        }

        if (entry is not null)
        {
            entry.IsLatest = true;
        }
    }

    /// <summary>
    /// 按完整文本定位最新复制的记录。程序自己写回剪贴板时不会经过采集，
    /// 用这个入口让“复制历史项”也能正确转移高亮。
    /// </summary>
    public bool MarkLatestByText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var entry = _entries.FirstOrDefault(
            item => string.Equals(item.Text, text, StringComparison.Ordinal));

        if (entry is null)
        {
            return false;
        }

        MarkLatest(entry);
        return true;
    }

    /// <summary>返回记录在底层集合中的真实索引；不存在时返回 -1。</summary>
    public int IndexOf(ClipboardEntry entry) => _entries.IndexOf(entry);

    /// <summary>
    /// 加入一段文本：已存在则更新时间并移到所属区域顶部，不存在则新建。
    /// 新记录默认是普通记录，不会插到置顶记录前面。
    /// 空白文本会被忽略并返回 null。
    /// </summary>
    public ClipboardEntry? AddOrPromote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var existing = _entries.FirstOrDefault(
            entry => string.Equals(entry.Text, text, StringComparison.Ordinal));

        if (existing is not null)
        {
            _entries.Remove(existing);
            existing.UpdatedAt = DateTime.Now;

            // 置顶状态只能由右键菜单修改；重复复制只把记录提到所属区域顶部。
            var targetIndex = existing.IsPinned ? 0 : PinnedCount;
            _entries.Insert(targetIndex, existing);

            MarkLatest(existing);
            Changed?.Invoke(this, EventArgs.Empty);
            return existing;
        }

        var now = DateTime.Now;
        var created = new ClipboardEntry
        {
            Text = text,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // 普通记录必须排在所有置顶记录之后。
        _entries.Insert(PinnedCount, created);
        TrimToLimit();

        MarkLatest(created);
        Changed?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public void Clear()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _entries.Clear();
        MarkLatest(null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 用加载到的记录整体替换内容（启动时调用）。
    /// 保留重复文本：它们可能拥有不同的 ID、时间和状态，不能用文本代替 ID。
    /// 空白记录会被过滤，超过上限时只保留前面的记录。
    /// </summary>
    public void ReplaceAll(IEnumerable<ClipboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _entries.Clear();

        // 启动加载时没有“本次会话复制过”的记录，清掉可能残留的视觉标记。
        MarkLatest(null);

        // 先按文件中的顺序截断，再稳定分组：置顶记录在前，普通记录在后。
        // OrderByDescending 是稳定排序，两组内部都保留原有相对顺序。
        var accepted = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Text))
            .Take(MaxEntries)
            .OrderByDescending(entry => entry.IsPinned);

        foreach (var entry in accepted)
        {
            _entries.Add(entry);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 修改置顶状态。置顶时插入置顶区首位；取消置顶时插入普通区首位。
    /// 不创建副本、不修改文本和时间，状态只能通过这个方法变更。
    /// </summary>
    public bool SetPinned(ClipboardEntry entry, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!_entries.Contains(entry) || entry.IsPinned == pinned)
        {
            return false;
        }

        entry.IsPinned = pinned;
        _entries.Remove(entry);
        _entries.Insert(pinned ? 0 : PinnedCount, entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 修改收藏状态。收藏不改变列表位置，也不会影响置顶状态。
    /// </summary>
    public bool SetFavorite(ClipboardEntry entry, bool favorite)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!_entries.Contains(entry) || entry.IsFavorite == favorite)
        {
            return false;
        }

        entry.IsFavorite = favorite;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 批量取消置顶。只处理当前仍在历史中的置顶记录，状态修改后统一移动
    /// 到普通区顶部并只触发一次 Changed，避免逐条刷新列表。
    /// </summary>
    public int ClearPinned(IEnumerable<ClipboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var targetSet = entries
            .Where(entry => entry.IsPinned && _entries.Contains(entry))
            .ToHashSet();

        if (targetSet.Count == 0)
        {
            return 0;
        }

        var moved = _entries.Where(targetSet.Contains).ToList();
        foreach (var entry in moved)
        {
            entry.IsPinned = false;
        }

        foreach (var entry in moved)
        {
            _entries.Remove(entry);
        }

        var insertAt = PinnedCount;
        foreach (var entry in moved)
        {
            _entries.Insert(insertAt++, entry);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return moved.Count;
    }

    /// <summary>
    /// 批量取消收藏。收藏状态不参与排序，因此只修改状态并触发一次 Changed。
    /// </summary>
    public int ClearFavorites(IEnumerable<ClipboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var count = 0;
        foreach (var entry in entries.Distinct())
        {
            if (!_entries.Contains(entry) || !entry.IsFavorite)
            {
                continue;
            }

            entry.IsFavorite = false;
            count++;
        }

        if (count > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return count;
    }

    /// <summary>
    /// 把记录移动到目标插入位置（0 表示放到区域最前，Count 表示放到最后）。
    /// 位置会被限制在记录所属的置顶/普通区域内，因此拖动不会改变置顶状态。
    /// </summary>
    public bool MoveToSlot(ClipboardEntry entry, int slot)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var fromIndex = _entries.IndexOf(entry);
        if (fromIndex < 0)
        {
            return false;
        }

        var pinnedCount = PinnedCount;
        var minSlot = entry.IsPinned ? 0 : pinnedCount;
        var maxSlot = entry.IsPinned ? pinnedCount : _entries.Count;
        slot = Math.Clamp(slot, minSlot, maxSlot);

        // 目标 slot 是“插入到该下标之前”；从前往后移动时，移除源项会让后面的下标前移一位。
        if (fromIndex < slot)
        {
            slot--;
        }

        if (slot == fromIndex)
        {
            return false;
        }

        _entries.Move(fromIndex, slot);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 按稳定 ID 删除记录，返回被删除记录及其原始索引。
    /// 不按文本匹配，因此重复文本中的其他记录不会被误删。
    /// </summary>
    public IReadOnlyList<RemovedHistoryEntry> RemoveByIds(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
        {
            return Array.Empty<RemovedHistoryEntry>();
        }

        var removed = new List<RemovedHistoryEntry>();

        // 从后往前删除，前面的索引在删除过程中保持有效。
        for (var index = _entries.Count - 1; index >= 0; index--)
        {
            var entry = _entries[index];
            if (!idSet.Contains(entry.Id))
            {
                continue;
            }

            removed.Add(new RemovedHistoryEntry(index, entry));
            _entries.RemoveAt(index);
        }

        if (removed.Count == 0)
        {
            return Array.Empty<RemovedHistoryEntry>();
        }

        if (_latestEntry is not null && removed.Any(item => ReferenceEquals(item.Entry, _latestEntry)))
        {
            MarkLatest(null);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return removed.OrderBy(item => item.Index).ToList();
    }

    /// <summary>保存失败时按原索引把记录放回，内容、时间和对象状态保持不变。</summary>
    public void Restore(IReadOnlyList<RemovedHistoryEntry> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (removed.Count == 0)
        {
            return;
        }

        foreach (var item in removed.OrderBy(entry => entry.Index))
        {
            var index = Math.Clamp(item.Index, 0, _entries.Count);
            _entries.Insert(index, item.Entry);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>标签关联发生变化时触发防抖保存；不改变记录顺序和内容。</summary>
    public void NotifyTagsChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>超出上限时从尾部（最旧）开始删除。</summary>
    private void TrimToLimit()
    {
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }

        // 最新记录被裁掉后不应留下悬空的高亮标记。
        if (_latestEntry is not null && !_entries.Contains(_latestEntry))
        {
            MarkLatest(null);
        }
    }
}