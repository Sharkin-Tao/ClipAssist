using System.Windows;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;

namespace ClipAssist.Views;

public partial class TagEditWindow : Window
{
    private readonly HashSet<string> _existingNames;
    private readonly Func<string, string, string, TagCreationResult>? _createTag;
    private readonly ClipboardTag? _editingTag;
    private bool _createFailed;

    public TagEditWindow(
        IEnumerable<string> existingNames,
        Func<string, string, string, TagCreationResult>? createTag = null)
        : this(existingNames, createTag, null)
    {
    }

    public TagEditWindow(
        IEnumerable<string> existingNames,
        Func<string, string, string, TagCreationResult>? createTag,
        ClipboardTag? editingTag)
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

        _existingNames = new HashSet<string>(
            existingNames.Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
        _createTag = createTag;
        _editingTag = editingTag;

        IconList.ItemsSource = TagIcons.All;

        var colors = TagPalette.All.ToList();
        if (editingTag is not null &&
            !colors.Any(option =>
                string.Equals(option.Hex, editingTag.ColorHex, StringComparison.OrdinalIgnoreCase)))
        {
            // 旧版本保存的自定义颜色不在新色板中时，保留为“当前颜色”，
            // 用户不主动改色就继续使用原值。
            colors.Insert(0, new TagColorOption(
                "custom",
                L.Get("Tag.CurrentColor"),
                editingTag.ColorHex));
        }

        ColorList.ItemsSource = colors;
        IconList.SelectedItem = TagIcons.All.FirstOrDefault(option =>
            string.Equals(option.Key, editingTag?.IconKey ?? TagIcons.DefaultKey,
                StringComparison.OrdinalIgnoreCase))
            ?? TagIcons.All[0];
        ColorList.SelectedItem = colors.FirstOrDefault(option =>
            string.Equals(option.Hex, editingTag?.ColorHex ?? TagPalette.DefaultHex,
                StringComparison.OrdinalIgnoreCase))
            ?? colors[0];

        if (editingTag is not null)
        {
            NameBox.Text = editingTag.Name;
        }

        UpdateModeText();
        UpdateState();

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            if (editingTag is null)
            {
                NameBox.SelectAll();
            }
            else
            {
                NameBox.CaretIndex = NameBox.Text.Length;
            }
        };

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateModeText();
        if (_createFailed)
        {
            ErrorText.Text = L.Get(_editingTag is null ? "Tag.CreateFailed" : "Tag.EditSaveFailed");
        }
        else
        {
            UpdateState();
        }
    }

    private void UpdateModeText()
    {
        var editing = _editingTag is not null;
        Title = L.Get(editing ? "Tag.EditTitle" : "Tag.CreateTitle");
        HeaderText.Text = Title;
        SubtitleText.Text = L.Get(editing ? "Tag.EditSubtitle" : "Tag.CreateSubtitle");
        CreateButton.Content = L.Get(editing ? "Tag.Save" : "Tag.Create");
    }

    public string TagName => NameBox.Text.Trim();

    public string SelectedIconKey =>
        (IconList.SelectedItem as TagIconOption)?.Key ?? TagIcons.DefaultKey;

    public string SelectedColorHex =>
        (ColorList.SelectedItem as TagColorOption)?.Hex ?? TagPalette.DefaultHex;

    public ClipboardTag? SavedTag { get; private set; }

    public ClipboardTag? CreatedTag => SavedTag;

    private void OnNameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _createFailed = false;
        NameHint.Visibility = string.IsNullOrWhiteSpace(NameBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateState();
    }

    private void OnIconChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // 选择图标不需要额外校验；保留事件以让预览选择立即生效。
    }

    private void OnColorChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // 颜色只保存稳定十六进制值，选择后无需额外校验。
    }

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (TagService.ValidateName(NameBox.Text, _existingNames) is not null)
        {
            UpdateState();
            return;
        }

        if (_createTag is null)
        {
            DialogResult = true;
            return;
        }

        var result = _createTag(TagName, SelectedIconKey, SelectedColorHex);
        if (result.Tag is null)
        {
            // 保存失败时保持窗口打开，保留用户已经填写的名称、图标和颜色。
            _createFailed = true;
            ErrorText.Text = result.Error
                ?? L.Get(_editingTag is null ? "Tag.CreateFailed" : "Tag.EditSaveFailed");
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        SavedTag = result.Tag;
        _createFailed = false;
        DialogResult = true;
    }

    private void UpdateState()
    {
        var error = TagService.ValidateName(NameBox.Text, _existingNames);
        CreateButton.IsEnabled = error is null;

        var showError = !string.IsNullOrWhiteSpace(NameBox.Text) && error is not null;
        ErrorText.Text = error ?? string.Empty;
        ErrorText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
    }
}