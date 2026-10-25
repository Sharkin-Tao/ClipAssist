using System.Windows;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;

namespace ClipAssist.Views;

public partial class TagEditWindow : Window
{
    private readonly HashSet<string> _existingNames;
    private readonly Func<string, string, string, TagCreationResult>? _createTag;
    private bool _createFailed;

    public TagEditWindow(
        IEnumerable<string> existingNames,
        Func<string, string, string, TagCreationResult>? createTag = null)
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

        IconList.ItemsSource = TagIcons.All;
        ColorList.ItemsSource = TagPalette.All;
        IconList.SelectedIndex = 0;
        ColorList.SelectedIndex = 0;

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };

        UpdateState();

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_createFailed)
        {
            ErrorText.Text = L.Get("Tag.CreateFailed");
        }
        else
        {
            UpdateState();
        }
    }

    public string TagName => NameBox.Text.Trim();

    public string SelectedIconKey =>
        (IconList.SelectedItem as TagIconOption)?.Key ?? TagIcons.DefaultKey;

    public string SelectedColorHex =>
        (ColorList.SelectedItem as TagColorOption)?.Hex ?? TagPalette.DefaultHex;

    public ClipboardTag? CreatedTag { get; private set; }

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
            ErrorText.Text = result.Error ?? L.Get("Tag.CreateFailed");
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        CreatedTag = result.Tag;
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