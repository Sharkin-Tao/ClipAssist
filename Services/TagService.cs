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

        return null;
    }

    public void SetEntryTags(ClipboardEntry entry, IEnumerable<ClipboardTag> selected)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(selected);

        var wanted = selected
            .Where(_tags.Contains)
            .Distinct()
            .OrderBy(tag => _tags.IndexOf(tag))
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