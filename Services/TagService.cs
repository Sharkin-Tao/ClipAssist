using System.Collections.ObjectModel;
using ClipAssist.Localization;
using ClipAssist.Models;

namespace ClipAssist.Services;

public sealed record TagCreationResult(ClipboardTag? Tag, string? Error);

/// <summary>
/// 自定义标签的创建、删除、记录关联与一致性校验。
/// 标签定义由 TagStorage 保存，记录关联由 HistoryPersistence 随历史一起保存。
/// </summary>
public sealed class TagService
{
    public const int MaxNameLength = 20;

    private static readonly string[] ReservedNames = ["全部", "收藏", "All", "Favorites"];
    private readonly TagStorage _storage;
    private readonly ClipboardHistory _history;
    private readonly ObservableCollection<ClipboardTag> _tags = [];

    public TagService(TagStorage storage, ClipboardHistory history)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        Tags = new ReadOnlyObservableCollection<ClipboardTag>(_tags);
    }

    public ReadOnlyObservableCollection<ClipboardTag> Tags { get; }

    /// <summary>标签定义新增、修改或删除后触发；用于主窗口和浮窗同步标签入口。</summary>
    public event EventHandler? Changed;

    public string? Load()
    {
        var result = _storage.Load();
        var messages = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.Warning))
        {
            messages.Add(result.Warning);
        }

        var seenIds = new HashSet<Guid>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;

        foreach (var stored in result.Tags)
        {
            var name = stored.Name?.Trim() ?? string.Empty;
            if (stored.Id == Guid.Empty ||
                !seenIds.Add(stored.Id) ||
                !seenNames.Add(name) ||
                ValidateName(name, Array.Empty<string>()) is not null)
            {
                skipped++;
                continue;
            }

            _tags.Add(new ClipboardTag
            {
                Id = stored.Id,
                Name = name,
                IconKey = TagIcons.NormalizeKey(stored.IconKey),
                ColorHex = TagPalette.Normalize(stored.ColorHex),
                CreatedAt = stored.CreatedAt == default ? DateTime.Now : stored.CreatedAt,
            });
        }

        if (skipped > 0)
        {
            messages.Add(L.Format("Tag.InvalidSkipped", skipped));
        }

        return messages.Count == 0 ? null : string.Join(" ", messages);
    }

    public ClipboardTag? Find(Guid id)
    {
        foreach (var tag in _tags)
        {
            if (tag.Id == id)
            {
                return tag;
            }
        }

        return null;
    }

    public TagCreationResult Create(string? name, string? iconKey, string? colorHex)
    {
        var error = ValidateName(name, _tags.Select(tag => tag.Name));
        if (error is not null)
        {
            return new TagCreationResult(null, error);
        }

        var tag = new ClipboardTag
        {
            Id = Guid.NewGuid(),
            Name = name!.Trim(),
            IconKey = TagIcons.NormalizeKey(iconKey),
            ColorHex = TagPalette.Normalize(colorHex),
            CreatedAt = DateTime.Now,
        };

        if (!_storage.TrySave(ToStored(_tags.Append(tag)), out var saveError))
        {
            return new TagCreationResult(null, L.Format("Tag.SaveFailed", saveError));
        }

        _tags.Add(tag);
        Changed?.Invoke(this, EventArgs.Empty);
        return new TagCreationResult(tag, null);
    }

    /// <summary>
    /// 修改标签名称、图标或颜色。标签 Id 不变，因此历史关联不会丢失。
    /// 先保存新的定义，写入成功后再修改内存对象，避免保存失败留下半更新状态。
    /// </summary>
    public TagCreationResult Update(
        ClipboardTag tag,
        string? name,
        string? iconKey,
        string? colorHex)
    {
        if (tag is null || !_tags.Contains(tag))
        {
            return new TagCreationResult(null, L.Get("Tag.NotFound"));
        }

        var error = ValidateName(
            name,
            _tags.Where(item => item != tag).Select(item => item.Name));
        if (error is not null)
        {
            return new TagCreationResult(null, error);
        }

        var normalizedName = name!.Trim();
        var normalizedIcon = TagIcons.NormalizeKey(iconKey);
        var normalizedColor = TagPalette.Normalize(colorHex);

        if (tag.Name == normalizedName &&
            tag.IconKey == normalizedIcon &&
            tag.ColorHex == normalizedColor)
        {
            return new TagCreationResult(tag, null);
        }

        var next = _tags
            .Select(item => item == tag
                ? new StoredTag(
                    tag.Id,
                    normalizedName,
                    normalizedIcon,
                    normalizedColor,
                    tag.CreatedAt)
                : new StoredTag(
                    item.Id,
                    item.Name,
                    item.IconKey,
                    item.ColorHex,
                    item.CreatedAt))
            .ToList();

        if (!_storage.TrySave(next, out var saveError))
        {
            return new TagCreationResult(null, L.Format("Tag.SaveFailed", saveError));
        }

        tag.Name = normalizedName;
        tag.IconKey = normalizedIcon;
        tag.ColorHex = normalizedColor;
        _history.NotifyTagsChanged();
        Changed?.Invoke(this, EventArgs.Empty);
        return new TagCreationResult(tag, null);
    }

    public string? Delete(ClipboardTag tag)
    {
        if (tag is null || !_tags.Contains(tag))
        {
            return L.Get("Tag.NotFound");
        }

        var next = _tags.Where(item => item != tag).ToList();
        if (!_storage.TrySave(ToStored(next), out var saveError))
        {
            return L.Format("Tag.SaveFailed", saveError);
        }

        _tags.Remove(tag);

        var changed = false;
        foreach (var entry in _history.Entries)
        {
            while (entry.Tags.Remove(tag))
            {
                changed = true;
            }
        }

        if (changed)
        {
            _history.NotifyTagsChanged();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public void SetEntryTags(ClipboardEntry entry, IEnumerable<ClipboardTag> selected)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(selected);

        // 业务层强制单标签：即使调用方传入多个，也只保留标签栏顺序中的第一个。
        var wanted = selected
            .Where(_tags.Contains)
            .Distinct()
            .OrderBy(tag => _tags.IndexOf(tag))
            .Take(1)
            .ToList();

        if (entry.Tags.SequenceEqual(wanted))
        {
            return;
        }

        entry.Tags.Clear();
        foreach (var tag in wanted)
        {
            entry.Tags.Add(tag);
        }

        _history.NotifyTagsChanged();
    }

    /// <summary>
    /// 批量解除记录与自定义标签的关联，只清关联，不删除标签定义和历史记录。
    /// 所有记录修改完成后只触发一次持久化通知。
    /// </summary>
    public int ClearEntryTags(IEnumerable<ClipboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var count = 0;
        foreach (var entry in entries.Distinct())
        {
            if (!_history.Entries.Contains(entry) || entry.Tags.Count == 0)
            {
                continue;
            }

            entry.Tags.Clear();
            count++;
        }

        if (count > 0)
        {
            _history.NotifyTagsChanged();
        }

        return count;
    }

    /// <summary>
    /// 批量为记录关联同一个标签（仍遵守“每条记录最多一个标签”的规则），
    /// 所有记录修改完成后只触发一次持久化通知。
    /// </summary>
    public int AddEntryTag(IEnumerable<ClipboardEntry> entries, ClipboardTag tag)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(tag);

        if (!_tags.Contains(tag))
        {
            return 0;
        }

        var count = 0;
        foreach (var entry in entries.Distinct())
        {
            if (!_history.Entries.Contains(entry) ||
                (entry.Tags.Count == 1 && entry.Tags[0] == tag))
            {
                continue;
            }

            entry.Tags.Clear();
            entry.Tags.Add(tag);
            count++;
        }

        if (count > 0)
        {
            _history.NotifyTagsChanged();
        }

        return count;
    }

    /// <summary>删除标签定义或迁移旧数据后，清掉指向不存在标签的关联。</summary>
    public void RemoveInvalidAssociations()
    {
        var changed = false;
        foreach (var entry in _history.Entries)
        {
            var valid = entry.Tags
                .Where(_tags.Contains)
                .Distinct()
                .OrderBy(tag => _tags.IndexOf(tag))
                .Take(1)
                .ToList();

            if (entry.Tags.SequenceEqual(valid))
            {
                continue;
            }

            entry.Tags.Clear();
            foreach (var tag in valid)
            {
                entry.Tags.Add(tag);
            }

            changed = true;
        }

        if (changed)
        {
            _history.NotifyTagsChanged();
        }
    }

    public static string? ValidateName(string? name, IEnumerable<string> existingNames)
    {
        var normalized = name?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            return L.Get("Tag.NameRequired");
        }

        if (normalized.Length > MaxNameLength)
        {
            return L.Format("Tag.NameTooLong", MaxNameLength);
        }

        foreach (var reserved in ReservedNames)
        {
            if (string.Equals(normalized, reserved, StringComparison.OrdinalIgnoreCase))
            {
                return L.Get("Tag.NameReserved");
            }
        }

        foreach (var existing in existingNames)
        {
            if (string.Equals(normalized, existing?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return L.Get("Tag.NameDuplicate");
            }
        }

        return null;
    }

    private static IReadOnlyList<StoredTag> ToStored(IEnumerable<ClipboardTag> tags) =>
        tags.Select(tag => new StoredTag(
                tag.Id,
                tag.Name,
                tag.IconKey,
                tag.ColorHex,
                tag.CreatedAt))
            .ToList();
}