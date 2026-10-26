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

        var current = selected.FirstOrDefault();
        _items = new ObservableCollection<TagSelectionItem>
        {
            // 第一条是“不关联标签”，保证用户随时可以取消当前关联。
            new(null),
        };

        foreach (var tag in tags)
        {
            _items.Add(new TagSelectionItem(tag));
        }

        PreviewText.Text = entry.Preview;
        TagsList.ItemsSource = _items;
        TagsList.SelectedItem = current is null
            ? _items[0]
            : _items.FirstOrDefault(item => item.Tag?.Id == current.Id) ?? _items[0];

        if (tags.Count == 0)
        {
            NoTagsHint.Text = L.Get("Tag.AddToTagsEmpty");
            NoTagsHint.Visibility = Visibility.Visible;
        }

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var item in _items)
        {
            item.RefreshName();
        }

        if (_items.Count == 1)
        {
            NoTagsHint.Text = L.Get("Tag.AddToTagsEmpty");
        }
    }

    // 单选：返回当前选中项；选中“不关联标签”时返回空列表。
    public IReadOnlyList<ClipboardTag> SelectedTags =>
        TagsList.SelectedItem is TagSelectionItem { Tag: not null } item
            ? new[] { item.Tag }
            : Array.Empty<ClipboardTag>();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}