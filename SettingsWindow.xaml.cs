using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;
using Microsoft.Win32;

namespace ClipAssist;

/// <summary>
/// 设置窗口：开机启动 + 快捷键录入 + 呼出焦点行为 + 主题选择。
/// 快捷键的“注册 + 保存 + 回滚”由 App 注入的回调交给 HotkeyManager；
/// 主题和开机启动项都即时生效，不会提交尚未点“保存”的快捷键/焦点改动。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly Func<HotkeyGesture, bool, HotkeyApplyResult> _apply;
    private readonly Func<ThemePreference, ThemeApplyResult> _applyTheme;
    private readonly Func<LanguagePreference, LanguageApplyResult> _applyLanguage;
    private readonly Func<bool, SettingsSaveResult> _applyShutdownCleanup;
    private readonly Func<bool, SettingsSaveResult> _applyTrayIcon;
    private readonly Func<string, Task<StorageMigrationResult>> _applyStorage;
    private readonly StartupService _startupService;
    private readonly HotkeyGesture _saved;
    private readonly HotkeyGesture? _effective;
    private HotkeyGesture _pending;
    private ThemePreference _appliedTheme;
    private LanguagePreference _appliedLanguage;
    private string _currentDataDirectory;
    private readonly bool _storageChangeAllowed;
    private StartupStatus _startupStatus;
    private bool _recording;
    private bool _busy;
    private bool _storageBusy;
    private bool _initializingTheme;
    private bool _initializingLanguage;
    private bool _initializingStartup;
    private bool _initializingShutdownCleanup;
    private bool _initializingTrayIcon;
    private bool _startupBusy;

    public bool StorageChanged { get; private set; }

    public SettingsWindow(
        HotkeyGesture saved,
        HotkeyGesture? effective,
        string? statusMessage,
        bool selectSearchTextOnActivate,
        ThemePreference currentTheme,
        string dataDirectory,
        bool storageChangeAllowed,
        StartupService startupService,
        Func<string, Task<StorageMigrationResult>> applyStorage,
        Func<HotkeyGesture, bool, HotkeyApplyResult> apply,
        Func<ThemePreference, ThemeApplyResult> applyTheme,
        LanguagePreference currentLanguage,
        Func<LanguagePreference, LanguageApplyResult> applyLanguage,
        bool shutdownCleanupEnabled,
        Func<bool, SettingsSaveResult> applyShutdownCleanup,
        bool hideTrayIcon,
        Func<bool, SettingsSaveResult> applyTrayIcon)
    {
        InitializeComponent();

        _saved = saved;
        _effective = effective;
        _pending = saved;
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _applyTheme = applyTheme ?? throw new ArgumentNullException(nameof(applyTheme));
        _applyLanguage = applyLanguage ?? throw new ArgumentNullException(nameof(applyLanguage));
        _applyShutdownCleanup = applyShutdownCleanup
            ?? throw new ArgumentNullException(nameof(applyShutdownCleanup));
        _applyTrayIcon = applyTrayIcon
            ?? throw new ArgumentNullException(nameof(applyTrayIcon));
        _applyStorage = applyStorage ?? throw new ArgumentNullException(nameof(applyStorage));
        _startupService = startupService ?? throw new ArgumentNullException(nameof(startupService));
        _appliedTheme = currentTheme;
        _appliedLanguage = currentLanguage;
        _currentDataDirectory = dataDirectory;
        _storageChangeAllowed = storageChangeAllowed;
        _startupStatus = _startupService.GetStatus();

        ManualGestureBox.Text = saved.DisplayText;
        SelectSearchTextCheckBox.IsChecked = selectSearchTextOnActivate;
        _initializingShutdownCleanup = true;
        ShutdownCleanupCheckBox.IsChecked = shutdownCleanupEnabled;
        _initializingShutdownCleanup = false;

        _initializingTrayIcon = true;
        HideTrayIconCheckBox.IsChecked = hideTrayIcon;
        _initializingTrayIcon = false;

        StoragePathBox.Text = dataDirectory;
        StoragePathBox.ToolTip = dataDirectory;
        StorageChangeButton.IsEnabled = storageChangeAllowed;
        StorageHintText.Text = L.Get(storageChangeAllowed
            ? "Settings.Data.HintCopy"
            : "Settings.Data.LockedHint");

        _initializingLanguage = true;
        LanguageSelector.ItemsSource = new[]
        {
            new LanguageOption(LanguagePreference.ChineseSimplified),
            new LanguageOption(LanguagePreference.English),
        };
        LanguageSelector.SelectedItem = LanguageSelector.Items
            .OfType<LanguageOption>()
            .FirstOrDefault(option => option.Language == currentLanguage);
        _initializingLanguage = false;

        _initializingTheme = true;
        ThemeSelector.ItemsSource = new[]
        {
            new ThemeOption(ThemePreference.Light),
            new ThemeOption(ThemePreference.Dark),
            new ThemeOption(ThemePreference.System),
        };
        ThemeSelector.SelectedItem = ThemeSelector.Items
            .OfType<ThemeOption>()
            .FirstOrDefault(option => option.Mode == currentTheme);
        _initializingTheme = false;

        UpdateHeader(statusMessage);
        UpdateCaptureDisplay();
        UpdateStartupPresentation();

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>同步复选框和启动项说明；IsChecked 只由真实注册表状态驱动。</summary>
    private void UpdateStartupPresentation()
    {
        _initializingStartup = true;
        StartupCheckBox.IsChecked = _startupStatus.IsEnabled;
        _initializingStartup = false;

        StartupStatusText.Text = _startupStatus.Message ?? string.Empty;
        StartupStatusText.ToolTip = StartupStatusText.Text;
        StartupStatusText.Visibility = string.IsNullOrWhiteSpace(_startupStatus.Message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnLanguageSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializingLanguage || _busy || _storageBusy ||
            LanguageSelector.SelectedItem is not LanguageOption option)
        {
            return;
        }

        if (option.Language == _appliedLanguage)
        {
            return;
        }

        var previous = _appliedLanguage;
        _appliedLanguage = option.Language;
        var result = _applyLanguage(option.Language);

        if (!result.Success)
        {
            _appliedLanguage = previous;
            _initializingLanguage = true;
            LanguageSelector.SelectedItem = LanguageSelector.Items
                .OfType<LanguageOption>()
                .FirstOrDefault(item => item.Language == previous);
            _initializingLanguage = false;

            SetError(L.Format("Settings.Language.SaveFailed", result.Error ?? string.Empty));
            return;
        }

        ClearError();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _appliedLanguage = LocalizationService.Instance.CurrentLanguage;

        _initializingLanguage = true;
        LanguageSelector.ItemsSource = new[]
        {
            new LanguageOption(LanguagePreference.ChineseSimplified),
            new LanguageOption(LanguagePreference.English),
        };
        LanguageSelector.SelectedItem = LanguageSelector.Items
            .OfType<LanguageOption>()
            .FirstOrDefault(option => option.Language == _appliedLanguage);
        _initializingLanguage = false;

        _initializingTheme = true;
        RenewThemeOptions();
        _initializingTheme = false;

        _startupStatus = _startupService.GetStatus();
        StorageHintText.Text = L.Get(_storageChangeAllowed
            ? "Settings.Data.HintCopy"
            : "Settings.Data.LockedHint");
        UpdateHeader(null);
        RefreshHotkeyStatus();
        UpdateCaptureDisplay();
        UpdateStartupPresentation();
    }

    private void RefreshHotkeyStatus()
    {
        if (_effective is null)
        {
            StatusText.Text = string.Empty;
            StatusText.Visibility = Visibility.Collapsed;
            return;
        }

        StatusText.Text = _effective.Value == _saved
            ? L.Format("Hotkey.StatusActive", _effective.Value.DisplayText)
            : L.Format("Hotkey.StatusFallback", _saved.DisplayText, _effective.Value.DisplayText);
        StatusText.Visibility = Visibility.Visible;
    }

    private void RenewThemeOptions()
    {
        ThemeSelector.ItemsSource = new[]
        {
            new ThemeOption(ThemePreference.Light),
            new ThemeOption(ThemePreference.Dark),
            new ThemeOption(ThemePreference.System),
        };
        ThemeSelector.SelectedItem = ThemeSelector.Items
            .OfType<ThemeOption>()
            .FirstOrDefault(option => option.Mode == _appliedTheme);
    }

    private void OnShutdownCleanupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingShutdownCleanup || _busy || _storageBusy)
        {
            return;
        }

        var requested = ShutdownCleanupCheckBox.IsChecked == true;
        SettingsSaveResult result;

        try
        {
            result = _applyShutdownCleanup(requested);
        }
        catch (Exception ex)
        {
            result = new SettingsSaveResult(
                false,
                L.Format("Settings.ShutdownCleanup.SaveFailed", ex.Message));
        }

        if (!result.Success)
        {
            _initializingShutdownCleanup = true;
            ShutdownCleanupCheckBox.IsChecked = !requested;
            _initializingShutdownCleanup = false;
            SetError(result.Error ?? L.Get("Settings.Warning.ReadOnly"));
            return;
        }

        ClearError();
    }

    private void OnHideTrayIconChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingTrayIcon || _busy || _storageBusy)
        {
            return;
        }

        var requested = HideTrayIconCheckBox.IsChecked == true;
        SettingsSaveResult result;

        try
        {
            result = _applyTrayIcon(requested);
        }
        catch (Exception ex)
        {
            result = new SettingsSaveResult(
                false,
                L.Format("Settings.HideTrayIcon.SaveFailed", ex.Message));
        }

        if (!result.Success)
        {
            _initializingTrayIcon = true;
            HideTrayIconCheckBox.IsChecked = !requested;
            _initializingTrayIcon = false;
            SetError(result.Error ?? L.Get("Settings.Warning.ReadOnly"));
            return;
        }

        ClearError();
    }

    private void OnStartupOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingStartup || _busy || _storageBusy || _startupBusy)
        {
            return;
        }

        var requestedEnabled = StartupCheckBox.IsChecked == true;
        if (requestedEnabled == _startupStatus.IsEnabled)
        {
            return;
        }

        _startupBusy = true;
        StartupCheckBox.IsEnabled = false;
        ClearError();

        try
        {
            var result = requestedEnabled
                ? _startupService.Enable()
                : _startupService.Disable();

            _startupStatus = result.Status;

            if (!result.Success)
            {
                SetError(result.Error ?? L.Get("Settings.Startup.Failed"));
            }
        }
        catch (Exception ex)
        {
            _startupStatus = _startupService.GetStatus();
            SetError(L.Format("Settings.Startup.FailedDetail", ex.Message));
        }
        finally
        {
            _startupBusy = false;
            UpdateStartupPresentation();
            StartupCheckBox.IsEnabled = !_busy && !_storageBusy;
        }
    }

    private void UpdateHeader(string? statusMessage)
    {
        EffectiveText.Text = _effective is null
            ? L.Get("Settings.Hotkey.NotRegisteredDetail")
            : L.Format("Settings.Hotkey.Effective", _effective.Value.DisplayText);

        if (_effective is not null && _effective.Value != _saved)
        {
            SavedText.Text = L.Format("Settings.Hotkey.SavedDetail", _saved.DisplayText);
            SavedText.Visibility = Visibility.Visible;
        }
        else
        {
            SavedText.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            StatusText.Text = statusMessage;
            StatusText.Visibility = Visibility.Visible;
        }
    }

    private void OnCaptureClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _storageBusy)
        {
            return;
        }

        if (_recording)
        {
            CancelRecording();
            return;
        }

        _recording = true;
        ClearError();
        UpdateCaptureDisplay();
        CaptureButton.Focus();
    }

    private void OnManualKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ApplyManualInput();
        }
    }

    private void OnApplyManualClick(object sender, RoutedEventArgs e) => ApplyManualInput();

    private void ApplyManualInput()
    {
        if (_busy || _storageBusy)
        {
            return;
        }

        var text = ManualGestureBox.Text.Trim();

        if (text.Length == 0)
        {
            SetError(L.Get("Settings.Hotkey.ManualMissing"));
            return;
        }

        if (!HotkeyGesture.TryParse(text, out var gesture, out var error))
        {
            SetError(error ?? L.Get("Settings.Hotkey.InvalidDetail"));
            return;
        }

        _recording = false;
        _pending = gesture;
        ManualGestureBox.Text = gesture.DisplayText;
        ClearError();
        UpdateCaptureDisplay();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording || _busy || _storageBusy)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            e.Handled = true;
            CancelRecording();
            return;
        }

        if (key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed)
        {
            e.Handled = true;
            return;
        }

        if (HotkeyGesture.IsModifierKey(key))
        {
            e.Handled = true;
            CaptureText.Text = HotkeyGesture.FormatModifiers(Keyboard.Modifiers);
            return;
        }

        if (!HotkeyGesture.TryCreate(Keyboard.Modifiers, key, out var gesture, out var error))
        {
            e.Handled = true;
            SetError(error ?? L.Get("Settings.Hotkey.CaptureBusy"));
            CaptureText.Text = L.Get("Settings.Hotkey.RecordingPrompt");
            return;
        }

        e.Handled = true;
        _pending = gesture;
        _recording = false;
        ManualGestureBox.Text = gesture.DisplayText;
        ClearError();
        UpdateCaptureDisplay();
    }

    private void OnRestoreDefaultClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _storageBusy)
        {
            return;
        }

        _recording = false;
        _pending = HotkeyGesture.Default;
        ManualGestureBox.Text = HotkeyGesture.Default.DisplayText;
        SelectSearchTextCheckBox.IsChecked = true;
        ClearError();
        UpdateCaptureDisplay();
    }

    private void OnThemeSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializingTheme || _busy || _storageBusy || ThemeSelector.SelectedItem is not ThemeOption option)
        {
            return;
        }

        if (option.Mode == _appliedTheme)
        {
            return;
        }

        var previous = _appliedTheme;
        var result = _applyTheme(option.Mode);

        if (!result.Success)
        {
            _initializingTheme = true;
            ThemeSelector.SelectedItem = ThemeSelector.Items
                .OfType<ThemeOption>()
                .FirstOrDefault(item => item.Mode == previous);
            _initializingTheme = false;

            SetError(result.Error ?? L.Get("Settings.Theme.Failed"));
            return;
        }

        _appliedTheme = option.Mode;
    }

    private async void OnStorageClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _storageBusy || !_storageChangeAllowed)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = L.Get("Settings.Data.PickerTitle"),
            Multiselect = false,
        };

        if (Directory.Exists(_currentDataDirectory))
        {
            dialog.InitialDirectory = _currentDataDirectory;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        var target = dialog.FolderName;
        if (SameDirectory(target, _currentDataDirectory))
        {
            SetError(L.Get("Settings.Data.SameDirectory"));
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            L.Format("Settings.Data.ConfirmMessage", target),
            L.Get("Settings.Data.MigrateTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        _storageBusy = true;
        SetButtonsEnabled(false);
        ClearError();

        try
        {
            var result = await _applyStorage(target);
            if (!result.Success)
            {
                SetError(result.Error ?? L.Get("Settings.Data.MigrationFailed"));
                return;
            }

            StorageChanged = true;
            _currentDataDirectory = target;
            StoragePathBox.Text = target;
            StoragePathBox.ToolTip = target;
            StorageHintText.Text = L.Get("Settings.Data.MigrationDoneHint");

            MessageBox.Show(
                this,
                L.Get("Settings.Data.MigrationDoneMessage"),
                L.Get("Settings.Data.MigrateDoneTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            CloseWithResult(true);
        }
        catch (Exception ex)
        {
            SetError(L.Format("Settings.Data.MigrationFailedDetail", ex.Message));
        }
        finally
        {
            if (!StorageChanged)
            {
                _storageBusy = false;
                SetButtonsEnabled(true);
            }
        }
    }

    private static bool SameDirectory(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _storageBusy)
        {
            return;
        }

        if (_recording)
        {
            SetError(L.Get("Settings.Hotkey.RecordingPending"));
            return;
        }

        // 手动输入框里如果还有未点“应用”的内容，保存时一并校验，
        // 避免用户以为它生效了、实际却保存了旧组合。
        var manualText = ManualGestureBox.Text.Trim();
        if (manualText.Length > 0)
        {
            if (!HotkeyGesture.TryParse(manualText, out var manualGesture, out var manualError))
            {
                SetError(L.Format("Settings.Hotkey.ManualInvalid", manualError));
                return;
            }

            _pending = manualGesture;
        }

        _busy = true;
        SetButtonsEnabled(false);

        HotkeyApplyResult result;
        try
        {
            result = _apply(_pending, SelectSearchTextCheckBox.IsChecked == true);
        }
        catch (Exception ex)
        {
            result = new HotkeyApplyResult(
                false,
                L.Format("Settings.Hotkey.SaveFailed", ex.Message),
                _effective);
        }

        if (!result.Success)
        {
            _busy = false;
            SetButtonsEnabled(true);
            SetError(result.Error ?? L.Get("Settings.Hotkey.RegisterFailed"));
            return;
        }

        CloseWithResult(true);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _storageBusy)
        {
            return;
        }

        CloseWithResult(false);
    }

    private void CancelRecording()
    {
        _recording = false;
        ClearError();
        UpdateCaptureDisplay();
    }

    private void UpdateCaptureDisplay()
    {
        CaptureText.Text = _recording
            ? L.Get("Settings.Hotkey.RecordingPrompt")
            : _pending.DisplayText;
    }

    private void SetError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void SetButtonsEnabled(bool enabled)
    {
        CaptureButton.IsEnabled = enabled;
        ManualGestureBox.IsEnabled = enabled;
        ApplyManualButton.IsEnabled = enabled;
        RestoreDefaultButton.IsEnabled = enabled;
        SelectSearchTextCheckBox.IsEnabled = enabled;
        ShutdownCleanupCheckBox.IsEnabled = enabled;
        HideTrayIconCheckBox.IsEnabled = enabled;
        StartupCheckBox.IsEnabled = enabled && !_startupBusy;
        ThemeSelector.IsEnabled = enabled;
        StorageChangeButton.IsEnabled = enabled && _storageChangeAllowed;
        SaveButton.IsEnabled = enabled;
        CancelButton.IsEnabled = enabled;
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 迁移期间禁止关闭窗口，否则回调还在运行而 App 已经离开 ShowDialog。
        if (_storageBusy && !StorageChanged)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    private void CloseWithResult(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // 非 ShowDialog 调用时没有 DialogResult，直接关闭即可。
            Close();
        }
    }

    private sealed record ThemeOption(ThemePreference Mode)
    {
        public override string ToString() => Mode.ToDisplayName();
    }

    private sealed record LanguageOption(LanguagePreference Language)
    {
        public override string ToString() => Language.ToDisplayName();
    }
}