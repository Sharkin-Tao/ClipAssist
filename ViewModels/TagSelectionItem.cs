using ClipAssist.Infrastructure;
using ClipAssist.Models;

namespace ClipAssist.ViewModels;

/// <summary>“添加到标签”窗口里的一个可勾选标签。</summary>
public sealed class TagSelectionItem : ObservableObject
{
    private bool _isChecked;

    public TagSelectionItem(ClipboardTag tag, bool isChecked)
    {
        Tag = tag;
        _isChecked = isChecked;
    }

    public ClipboardTag Tag { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public string Name => Tag.Name;

    public string IconGlyph => Tag.IconGlyph;

    public System.Windows.Media.Brush ColorBrush => Tag.ColorBrush;
}