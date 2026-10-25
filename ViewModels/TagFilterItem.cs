using System.Windows.Media;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;

namespace ClipAssist.ViewModels;

public enum TagFilterKind
{
    All,
    Favorites,
    Custom,
}

/// <summary>标签栏中的一项：内置“全部”“收藏”，或一个自定义标签。</summary>
public sealed class TagFilterItem : ObservableObject
{
    private bool _isSelected;

    private TagFilterItem(TagFilterKind kind, ClipboardTag? tag)
    {
        Kind = kind;
        Tag = tag;
    }

    public TagFilterKind Kind { get; }

    public ClipboardTag? Tag { get; }

    public bool IsCustom => Kind == TagFilterKind.Custom;

    public string Name => Kind switch
    {
        TagFilterKind.All => L.Get("Tag.All"),
        TagFilterKind.Favorites => L.Get("Tag.Favorites"),
        _ => Tag?.Name ?? string.Empty,
    };

    public string IconGlyph => Kind switch
    {
        TagFilterKind.All => "\uE8FD",
        TagFilterKind.Favorites => "\uE734",
        _ => Tag?.IconGlyph ?? "\uE8EC",
    };

    public Brush? ColorBrush => Tag?.ColorBrush;

    public string AutomationId => Kind switch
    {
        TagFilterKind.All => "TagFilterAll",
        TagFilterKind.Favorites => "TagFilterFavorites",
        _ => "TagFilter_" + (Tag?.Id.ToString("N") ?? "custom"),
    };

    public bool IsSelected
    {
        get => _isSelected;
        private set => SetProperty(ref _isSelected, value);
    }

    public static TagFilterItem CreateAll() => new(TagFilterKind.All, null);

    public static TagFilterItem CreateFavorites() => new(TagFilterKind.Favorites, null);

    public static TagFilterItem CreateCustom(ClipboardTag tag) => new(TagFilterKind.Custom, tag);

    internal void SetSelected(bool selected) => IsSelected = selected;

    internal void RefreshName() => OnPropertyChanged(nameof(Name));
}