using System.Collections.ObjectModel;
using System.Windows;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;
using ClipAssist.ViewModels;

namespace ClipAssist.Views;

public partial class EntryTagsWindow : Window
{
    private readonly ObservableCollection<TagSelectionItem> _items;

    public EntryTagsWindow(
        ClipboardEntry entry,
        IReadOnlyList<ClipboardTag> tags,
        IReadOnlyList<ClipboardTag> selected)
    {
        InitializeComponent();

        // 与设置窗口一致：创建 HWND 后补深色标题栏，避免深色主题下顶部仍是系统浅色。
        SourceInitialized += (_, _) =>
        {
            WindowThemeHelper.MarkThemedCaption(this);
            if (Application.Current is App app)
            {
                app.ApplyWindowChrome(this);
            }
        };

        var selectedIds = selected.Select(tag => tag.Id).ToHashSet();
        _items = new ObservableCollection<TagSelectionItem>(
            tags.Select(tag => new TagSelectionItem(tag, selectedIds.Contains(tag.Id))));

        PreviewText.Text = entry.Preview;
        TagsList.ItemsSource = _items;

        if (tags.Count == 0)
        {
            NoTagsHint.Text = L.Get("Tag.AddToTagsEmpty");
            NoTagsHint.Visibility = Visibility.Visible;
            ApplyButton.IsEnabled = false;
        }

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_items.Count == 0)
        {
            NoTagsHint.Text = L.Get("Tag.AddToTagsEmpty");
        }
    }

    public IReadOnlyList<ClipboardTag> SelectedTags =>
        _items.Where(item => item.IsChecked).Select(item => item.Tag).ToList();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}