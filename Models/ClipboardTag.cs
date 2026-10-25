using System.ComponentModel;
using System.Windows.Media;

namespace ClipAssist.Models;

public sealed class ClipboardTag : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _iconKey = TagIcons.DefaultKey;
    private string _colorHex = TagPalette.DefaultHex;
    private Brush _colorBrush = TagPalette.CreateBrush(TagPalette.DefaultHex);

    public Guid Id { get; init; }

    public string Name
    {
        get => _name;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (_name == normalized)
            {
                return;
            }

            _name = normalized;
            OnPropertyChanged(nameof(Name));
        }
    }

    public string IconKey
    {
        get => _iconKey;
        set
        {
            var normalized = TagIcons.NormalizeKey(value);
            if (_iconKey == normalized)
            {
                return;
            }

            _iconKey = normalized;
            OnPropertyChanged(nameof(IconKey));
            OnPropertyChanged(nameof(IconGlyph));
        }
    }

    public string ColorHex
    {
        get => _colorHex;
        set
        {
            var normalized = TagPalette.Normalize(value);
            if (_colorHex == normalized && _colorBrush is not null)
            {
                return;
            }

            _colorHex = normalized;
            _colorBrush = TagPalette.CreateBrush(normalized);
            OnPropertyChanged(nameof(ColorHex));
            OnPropertyChanged(nameof(ColorBrush));
        }
    }

    public Brush ColorBrush => _colorBrush;

    public string IconGlyph => TagIcons.GetGlyph(_iconKey);

    public DateTime CreatedAt { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}