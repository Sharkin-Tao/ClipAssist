using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;

namespace ClipAssist.ViewModels;

/// <summary>“添加到标签”窗口中的单选行；Tag 为 null 表示不关联标签。</summary>
public sealed class TagSelectionItem : ObservableObject
{
    public TagSelectionItem(ClipboardTag? tag)
    {
        Tag = tag;
    }

    public ClipboardTag? Tag { get; }

    public bool IsNone => Tag is null;

    public string Name => Tag?.Name ?? L.Get("Tag.NoTag");

    public string IconGlyph => Tag?.IconGlyph ?? "\uE711";

    public System.Windows.Media.Brush ColorBrush =>
        Tag?.ColorBrush ?? System.Windows.Media.Brushes.Transparent;

    public void RefreshName() => OnPropertyChanged(nameof(Name));
}