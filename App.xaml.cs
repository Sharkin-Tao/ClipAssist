using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;
using ClipAssist.ViewModels;
using ClipAssist.Views;

namespace ClipAssist;

/// <summary>
/// 应用入口：单实例、托盘、全局快捷键、剪贴板服务、持久化的装配与生命周期管理。
/// 任何资源的释放都集中在 OnExit，保证退出后不残留快捷键、监听或托盘图标。
/// </summary>
public partial class App : Application
{
    private ClipboardService? _clipboardService;
    private ClipboardHistory? _history;
    private TagService? _tagService;
    private HistoryPersistence? _persistence;
    private HotkeyManager? _hotkeyManager;
    private TrayService? _tray;
    private bool _trayIconHidden;
    private SingleInstanceGuard? _singleInstance;
    private CrossModeGuard? _crossModeGuard;
    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private FloatingWindow? _floatingWindow;
    private FloatingViewModel? _floatingViewModel;
    private Size? _floatingSize;
    private SettingsService? _settingsService;
    private SettingsWindow? _settingsWindow;
    private ThemeService? _themeService;
    private SystemThemeWatcher? _themeWatcher;
    private DataLocationResolution? _dataLocation;
    private StorageMigrationService? _storageMigrationService;
    private StartupService? _startupService;

    private bool _isExiting;
    private bool _shutdownCleanupAttempted;
    private bool _isStartupLaunch;
    private bool _showRequestedBeforeWindowReady;
    private bool _storageRelocationSucceeded;
    private bool _startupCompleted;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Start with the system language so every startup diagnostic can be
        // localized. A saved preference replaces it as soon as settings load.
        var systemLanguage = LanguagePreferenceExtensions.FromSystemCulture();
        LocalizationService.Instance.SetLanguage(systemLanguage);

        _isStartupLaunch = e.Args.Any(argument =>
            string.Equals(
                argument,
                StartupService.StartupArgument,
                StringComparison.OrdinalIgnoreCase));
        

        // ① 单实例与跨模式冲突：同模式第二次启动只唤醒已有窗口；
        //    另一模式已在运行时明确提示并退出，避免快捷键和托盘冲突。
        var identity = AppIdentity.Current;
        _singleInstance = new SingleInstanceGuard(identity.InstanceName);
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SignalShow();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        try
        {
            _crossModeGuard = new CrossModeGuard();
        }
        catch (Exception ex)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show(
                L.Format("App.CrossModeCheckFailed", ex.Message),
                "ClipAssist",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        if (!_crossModeGuard.IsFirstInstance)
        {
            _crossModeGuard.Dispose();
            _crossModeGuard = null;
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show(
                L.Get("App.OtherVersionRunning"),
                "ClipAssist",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        _singleInstance.ShowRequested += OnExternalShowRequested;

        // ② 设置、数据与界面（沿用 M2/M3 的结构，不在这里重复实现业务逻辑）。
        var location = new DataLocationResolver(AppPaths.GetDataLocationFilePath()).Resolve();
        _dataLocation = location;
        _storageMigrationService = new StorageMigrationService(
            new DataLocationPointer(AppPaths.GetDataLocationFilePath()));

        var settingsPath = Path.Combine(location.Directory, AppPaths.SettingsFileName);

        // Peek at the saved language before loading so migration/validation
        // warnings are generated in the language the user chose last time.
        if (TryReadSavedLanguage(settingsPath, out var savedLanguage))
        {
            LocalizationService.Instance.SetLanguage(savedLanguage);
        }

        _settingsService = new SettingsService(new SettingsStore(settingsPath));
        var settingsResult = _settingsService.Load();
        string? languageNotice = null;

        // Apply the saved theme before any window is created. The first-run
        // language picker is a window too, so it must not flash light in dark mode.
        _themeService = new ThemeService();
        var savedTheme = ThemePreferenceExtensions.TryParse(
            _settingsService.Current.Theme?.Mode,
            out var parsedTheme)
            ? parsedTheme
            : ThemePreference.System;
        _themeService.Initialize(savedTheme);

        _themeWatcher = new SystemThemeWatcher();
        _themeWatcher.Changed += (_, _) => _themeService?.RefreshSystemTheme();

        if (LanguagePreferenceExtensions.TryParse(
                _settingsService.Current.Language?.Mode,
                out var storedLanguage))
        {
            LocalizationService.Instance.SetLanguage(storedLanguage);
        }
        else if (!_isStartupLaunch)
        {
            // First run: ask before the main window exists. Closing the dialog
            // keeps the system language and never blocks startup.
            var picker = new LanguageSelectionWindow(systemLanguage);
            if (picker.ShowDialog() == true)
            {
                LocalizationService.Instance.SetLanguage(picker.SelectedLanguage);
                var save = _settingsService.SaveLanguage(picker.SelectedLanguage);
                if (!save.Success)
                {
                    languageNotice = L.Format("App.LanguageSaveFailed", save.Error);
                }
            }
            else
            {
                LocalizationService.Instance.SetLanguage(systemLanguage);
            }
        }
        else
        {
            LocalizationService.Instance.SetLanguage(systemLanguage);
        }

        // 主题已在加载设置后、创建任何窗口前应用，避免启动时先闪一下浅色窗口。

        var storage = new ClipboardStorage(location.Directory);
        var history = new ClipboardHistory();
        _history = history;
        var tagStorage = new TagStorage(location.Directory);
        var tagService = new TagService(tagStorage, history);
        _tagService = tagService;
        var tagWarning = tagService.Load();
        var persistence = new HistoryPersistence(storage, history, tagService.Find);
        var loadWarning = persistence.Load();
        tagService.RemoveInvalidAssociations();

        _clipboardService = new ClipboardService(history);
        _persistence = persistence;
        SessionEnding += OnSessionEnding;

        var startupNotice = JoinNotices(
            loadWarning,
            settingsResult.Warning,
            languageNotice,
            tagWarning);
        var dataDirectoryNotice = CreateDataDirectoryNotice(location);
        if (dataDirectoryNotice is not null)
        {
            startupNotice = JoinNotices(startupNotice, dataDirectoryNotice);
        }
        var viewModel = new MainViewModel(
            history,
            _clipboardService,
            startupNotice,
            saveHistory: persistence.SaveCurrentAsync,
            tagService: tagService);
        _viewModel = viewModel;

        // 启动时让列表顶部与系统剪贴板保持一致：已在历史里的只标记，
        // 不在历史里的补一条；剪贴板不是文本时保持无当前记录。
        _clipboardService.InitializeCurrentFromClipboard();
        persistence.Notice += (_, message) => viewModel.ShowNotice(message);

        // 开机登录时由 Run 项带 --startup 启动：只创建后台服务和托盘图标，
        // 不创建主窗口，也不把焦点交给搜索框。主窗口在用户第一次打开时
        // 才由 CreateMainWindow 按需创建。
        // 用户手动启动时仍立即创建并显示主窗口。
        if (!_isStartupLaunch)
        {
            var window = CreateMainWindow();
            window.Show();
            _themeService.ApplyWindowChrome(window);
        }

        // ③ 托盘与快捷键。
        // 托盘初始化失败不能拖垮主程序；窗口仍可用，并保留 Ctrl+Q 作为退出路径。
        TrayService? tray = null;
        try
        {
            tray = new TrayService(IconPath);
            tray.ShowRequested += (_, _) => ShowMainWindow();
            tray.FloatingRequested += (_, _) => OpenFloatingWindow();
            tray.ExitRequested += (_, _) => ExitApplication();
            tray.SettingsRequested += (_, _) => OpenSettingsWindow();
            _tray = tray;
        }
        catch (Exception ex)
        {
            tray?.Dispose();
            _tray = null;
            viewModel.ShowNotice(L.Format("App.TrayInitFailed", ex.Message));
        }

        if (_tray?.Warning is { } trayWarning)
        {
            viewModel.ShowNotice(trayWarning);
        }

        var hotkeyService = new HotkeyService();
        _hotkeyManager = new HotkeyManager(hotkeyService, _settingsService);
        // 全局快捷键切换紧凑浮窗：显示时再按一次隐藏，不改变主窗口的显示状态。
        _hotkeyManager.Pressed += (_, _) => ToggleFloatingWindow();

        HotkeyInitializeResult hotkeyResult;
        try
        {
            hotkeyResult = _hotkeyManager.Initialize();
        }
        catch (Exception ex)
        {
            hotkeyResult = new HotkeyInitializeResult(
                null,
                L.Format("App.HotkeyInitFailed", ex.Message));
        }

        UpdateHotkeyPresentation();

        // 托盘图标是否隐藏必须等快捷键初始化完成后再应用：没有快捷键时隐藏图标
        // 会让用户失去重新打开程序的入口。
        ApplySavedTrayVisibility(viewModel, hotkeyResult);

        if (hotkeyResult.Warning is not null)
        {
            viewModel.ShowNotice(JoinNotices(hotkeyResult.Warning, dataDirectoryNotice) ?? string.Empty);
            _tray?.ShowBalloon(L.Get("App.HotkeyBalloonTitle"), hotkeyResult.Warning);
        }
        else if (hotkeyResult.EffectiveGesture is not null)
        {
            viewModel.ShowNotice(JoinNotices(
                L.Format("App.HotkeyActive", hotkeyResult.EffectiveGesture.Value.DisplayText),
                dataDirectoryNotice) ?? string.Empty);
        }

        if (dataDirectoryNotice is not null)
        {
            _tray?.ShowBalloon(L.Get("App.DataBalloonTitle"), dataDirectoryNotice);
        }

        if (_showRequestedBeforeWindowReady)
        {
            _showRequestedBeforeWindowReady = false;
            ShowMainWindow();
        }

        _startupCompleted = true;
    }

    /// <summary>
    /// 按需创建主窗口并接回窗口事件。静默启动时不会创建窗口；
    /// 用户第一次打开主窗口时才执行到这里。
    /// </summary>
    private MainWindow CreateMainWindow()
    {
        var viewModel = _viewModel
            ?? throw new InvalidOperationException("Main view model is not initialized.");

        var window = new MainWindow
        {
            DataContext = viewModel,
        };

        // 恢复上次普通状态下的位置；没有有效记录时保持 XAML 里的居中。
        var placement = WindowPlacementService.Sanitize(
            _settingsService?.Current.Window,
            window.MinWidth,
            window.MinHeight,
            WindowPlacementService.VirtualScreen,
            WindowPlacementService.PrimaryWorkArea);

        WindowPlacementService.Apply(window, placement);

        window.Closing += OnMainWindowClosing;
        window.ExitRequested += (_, _) => ExitApplication();
        window.SettingsRequested += (_, _) => OpenSettingsWindow();
        window.FloatingModeRequested += (_, _) => OpenFloatingWindow();

        _window = window;
        MainWindow = window;
        return window;
    }

    /// <summary>
    /// 全局快捷键切换浮窗：已显示时隐藏，隐藏/未创建时显示。
    /// 不销毁窗口，避免重复创建、丢失尺寸和搜索状态。
    /// </summary>
    private void ToggleFloatingWindow()
    {
        if (_floatingWindow is { IsVisible: true } visible)
        {
            visible.Hide();
            return;
        }

        OpenFloatingWindow();
    }

    /// <summary>
    /// 打开或激活浮窗。同一时间只保留一个浮窗实例；关闭后引用清空，可再次创建。
    /// </summary>
    private void OpenFloatingWindow()
    {
        if (_history is null)
        {
            return;
        }

        // 浮窗通常只在按快捷键/托盘入口时使用；延迟创建可避免从不打开浮窗的
        // 托盘常驻场景提前分配第二个 CollectionView 及其事件订阅。
        _floatingViewModel ??= new FloatingViewModel(
            _history,
            _tagService,
            _clipboardService,
            // 浮窗删除复用主视图模型的删除与持久化流程，不另写一份。
            entry => _viewModel?.DeleteEntryImmediatelyAsync(entry) ?? Task.CompletedTask);

        if (_floatingWindow is { IsLoaded: true } existing)
        {
            // 隐藏或最小化时复用同一个实例，不创建重复浮窗。
            existing.ShowAndFocus();
            return;
        }

        var floating = new FloatingWindow
        {
            DataContext = _floatingViewModel,
        };

        // 紧凑尺寸是首次打开的默认值；同一运行期间保留用户手动调整后的尺寸。
        if (_floatingSize is { Width: > 0, Height: > 0 } size)
        {
            floating.Width = Math.Max(floating.MinWidth, size.Width);
            floating.Height = Math.Max(floating.MinHeight, size.Height);
        }

        floating.ExpandRequested += (_, _) => ShowMainWindow();

        floating.Closing += (_, _) =>
        {
            var bounds = floating.WindowState == WindowState.Normal
                ? new Rect(floating.Left, floating.Top, floating.ActualWidth, floating.ActualHeight)
                : floating.RestoreBounds;

            if (double.IsFinite(bounds.Width) &&
                double.IsFinite(bounds.Height) &&
                bounds.Width >= floating.MinWidth &&
                bounds.Height >= floating.MinHeight)
            {
                _floatingSize = new Size(bounds.Width, bounds.Height);
            }
        };

        floating.Closed += (_, _) =>
        {
            if (ReferenceEquals(_floatingWindow, floating))
            {
                _floatingWindow = null;
            }

            // 关闭后不再保留仅供该浮窗使用的第二份视图/事件订阅；
            // 下次打开时 OpenFloatingWindow 会重新创建。
            _floatingViewModel?.Dispose();
            _floatingViewModel = null;
        };

        _floatingWindow = floating;
        floating.ShowAndFocus();
        _themeService?.ApplyWindowChrome(floating);
    }

    /// <summary>打开设置窗口。设置窗口只负责录入，注册/保存由 HotkeyManager 完成。</summary>
    private void OpenSettingsWindow()
    {
        if (_hotkeyManager is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        // 主窗口可能尚未创建（静默启动），或已隐藏到托盘；设置窗口需要一个可用 Owner。
        if (_window is null || !_window.IsVisible)
        {
            ShowMainWindow();
        }

        var ownerWindow = _window;
        if (ownerWindow is null)
        {
            return;
        }

        var dataDirectory = _dataLocation?.Directory ?? AppPaths.GetDataDirectory();
        _startupService ??= new StartupService(null, AppIdentity.Current.StartupValueName);
        var storageCanChange =
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                AppPaths.DataDirectoryEnvironmentVariable)) &&
            _settingsService?.CanPersist == true;

        var dialog = new SettingsWindow(
            _hotkeyManager.SavedGesture,
            _hotkeyManager.EffectiveGesture,
            _hotkeyManager.StatusMessage,
            _settingsService?.Current.Focus?.SelectSearchTextOnActivate ?? true,
            _themeService?.SelectedMode ?? ThemePreference.System,
            dataDirectory,
            storageCanChange,
            _startupService,
            ApplyStorageFromSettingsWindow,
            ApplyHotkeyFromSettingsWindow,
            ApplyThemeFromSettingsWindow,
            LocalizationService.Instance.CurrentLanguage,
            ApplyLanguageFromSettingsWindow,
            _settingsService?.Current.ShutdownCleanup?.Enabled ?? false,
            ApplyShutdownCleanupFromSettingsWindow,
            _settingsService?.Current.Tray?.HideIcon ?? false,
            ApplyTrayIconFromSettingsWindow)
        {
            Owner = ownerWindow,
        };

        dialog.SourceInitialized += (_, _) => _themeService?.ApplyWindowChrome(dialog);

        _settingsWindow = dialog;
        var storageChanged = false;

        try
        {
            dialog.ShowDialog();
            storageChanged = dialog.StorageChanged;
        }
        finally
        {
            _settingsWindow = null;
        }

        if (storageChanged)
        {
            RestartAfterStorageChange();
        }
    }

    private SettingsSaveResult ApplyShutdownCleanupFromSettingsWindow(bool enabled)
    {
        if (_settingsService is null)
        {
            return new SettingsSaveResult(false, L.Get("Settings.Warning.ReadOnly"));
        }

        return _settingsService.SaveShutdownCleanup(enabled);
    }

    private HotkeyApplyResult ApplyHotkeyFromSettingsWindow(
        HotkeyGesture gesture,
        bool selectSearchTextOnActivate)
    {
        if (_hotkeyManager is null)
        {
            return new HotkeyApplyResult(false, L.Get("App.HotkeyServiceUnavailable"), null);
        }

        var previous = _hotkeyManager.SavedGesture;
        var result = _hotkeyManager.Apply(gesture, selectSearchTextOnActivate);

        if (result.Success && result.EffectiveGesture is not null)
        {
            UpdateHotkeyPresentation();
            _viewModel?.ShowNotice(
                previous == result.EffectiveGesture
                    ? L.Get("App.FocusSaved")
                    : L.Format("App.HotkeyUpdated", result.EffectiveGesture.Value.DisplayText));
        }

        return result;
    }

    internal void ApplyWindowChrome(Window window)
    {
        _themeService?.ApplyWindowChrome(window);
    }

    /// <summary>
    /// 设置窗口选择语言：先写盘，成功后再切换，避免保存失败时界面与配置不一致。
    /// </summary>
    private LanguageApplyResult ApplyLanguageFromSettingsWindow(LanguagePreference language)
    {
        if (_settingsService is null)
        {
            return new LanguageApplyResult(false, L.Get("App.SettingsReadOnly"));
        }

        if (language == LocalizationService.Instance.CurrentLanguage)
        {
            return new LanguageApplyResult(true, null);
        }

        var save = _settingsService.SaveLanguage(language);
        if (!save.Success)
        {
            return new LanguageApplyResult(false, save.Error);
        }

        LocalizationService.Instance.SetLanguage(language);
        _tray?.ApplyLanguage();
        UpdateHotkeyPresentation();
        return new LanguageApplyResult(true, null);
    }

    /// <summary>
    /// 设置窗口选择主题。先切资源、再只写主题字段；写盘失败恢复原主题。
    /// 这里不调用 HotkeyManager，因此不会提交设置窗口里尚未保存的快捷键或焦点改动。
    /// </summary>
    private ThemeApplyResult ApplyThemeFromSettingsWindow(ThemePreference mode)
    {
        if (_themeService is null || _settingsService is null)
        {
            return new ThemeApplyResult(false, L.Get("App.ThemeServiceUnavailable"));
        }

        var previous = _themeService.SelectedMode;

        try
        {
            _themeService.Apply(mode);
            var save = _settingsService.SaveTheme(mode);
            if (save.Success)
            {
                return new ThemeApplyResult(true, null);
            }

            _themeService.Apply(previous);
            return new ThemeApplyResult(false, save.Error ?? L.Get("App.ThemeSaveFailed"));
        }
        catch (Exception ex)
        {
            _themeService.Apply(previous);
            return new ThemeApplyResult(false, L.Format("App.ThemeSwitchFailed", ex.Message));
        }
    }

    /// <summary>
    /// 冻结剪贴板/历史写入，完成复制、校验和指针写入。
    /// 成功后保持冻结，待设置窗口关闭后重启；失败则恢复监听，旧目录继续使用。
    /// </summary>
    private async Task<StorageMigrationResult> ApplyStorageFromSettingsWindow(string targetDirectory)
    {
        if (_dataLocation is null ||
            _settingsService is null ||
            _clipboardService is null ||
            _persistence is null ||
            _storageMigrationService is null)
        {
            return new StorageMigrationResult(false, L.Get("App.StorageUnavailable"), null);
        }

        if (_storageRelocationSucceeded)
        {
            return new StorageMigrationResult(false, L.Get("App.StorageAlreadyMigrated"), null);
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                AppPaths.DataDirectoryEnvironmentVariable)))
        {
            return new StorageMigrationResult(
                false,
                L.Get("App.StorageEnvFixed"),
                null);
        }

        if (!_settingsService.CanPersist)
        {
            return new StorageMigrationResult(
                false,
                L.Get("App.StorageReadOnly"),
                null);
        }

        var clipboard = _clipboardService;
        var persistence = _persistence;

        try
        {
            await clipboard.SuspendCaptureAsync();
            await persistence.FlushForMigrationAsync();

            if (_window is not null)
            {
                var placement = WindowPlacementService.Capture(_window);
                if (placement is not null)
                {
                    var save = _settingsService.SaveWindowPlacement(placement);
                    if (!save.Success)
                    {
                        ResumeStorageServices(clipboard, persistence);
                        return new StorageMigrationResult(
                            false,
                            L.Format("App.StoragePlacementFailed", save.Error),
                            null);
                    }
                }
            }

            var result = _storageMigrationService.Migrate(_dataLocation.Directory, targetDirectory);
            if (!result.Success)
            {
                ResumeStorageServices(clipboard, persistence);
                return result;
            }

            // 从这里开始不再恢复监听/保存，避免指针切换后继续写旧目录。
            _storageRelocationSucceeded = true;
            return result;
        }
        catch (Exception ex)
        {
            ResumeStorageServices(clipboard, persistence);
            return new StorageMigrationResult(
                false,
                L.Format("App.StorageMigrationFailed", ex.Message),
                null);
        }
    }

    private static void ResumeStorageServices(
        ClipboardService clipboard,
        HistoryPersistence persistence)
    {
        try
        {
            persistence.ResumeAfterFailedMigration();
        }
        catch (Exception)
        {
        }

        try
        {
            clipboard.ResumeCapture();
        }
        catch (Exception)
        {
        }
    }

    private void RestartAfterStorageChange()
    {
        _isExiting = true;
        Shutdown();
    }

    private void UpdateHotkeyPresentation()
    {
        var gesture = _hotkeyManager?.EffectiveGesture;

        _tray?.SetTooltip(gesture is null
            ? L.Get("App.TrayTooltipNoHotkey")
            : L.Format("App.TrayTooltipHotkey", gesture.Value.DisplayText));
    }

    /// <summary>
    /// 启动时恢复“隐藏托盘图标”的已保存状态。只有在全局快捷键已经生效时才隐藏，
    /// 否则保留图标并提示，避免程序启动后没有任何可见入口。
    /// </summary>
    private void ApplySavedTrayVisibility(MainViewModel viewModel, HotkeyInitializeResult hotkeyResult)
    {
        if (_tray is null || _settingsService?.Current.Tray?.HideIcon != true)
        {
            return;
        }

        if (hotkeyResult.EffectiveGesture is null)
        {
            viewModel.ShowNotice(L.Get("App.TrayKeptVisible"));
            return;
        }

        try
        {
            _tray.SetIconVisible(false);
            _trayIconHidden = true;
        }
        catch (Exception ex)
        {
            viewModel.ShowNotice(L.Format("Settings.Tray.Failed", ex.Message));
        }
    }

    /// <summary>
    /// 设置窗口切换托盘图标。先验证“隐藏后仍有入口”，再切换图标，最后写盘；
    /// 写盘失败时把图标恢复到切换前的状态，保持界面、运行状态和配置文件一致。
    /// </summary>
    private SettingsSaveResult ApplyTrayIconFromSettingsWindow(bool hidden)
    {
        if (_settingsService is null)
        {
            return new SettingsSaveResult(false, L.Get("Settings.Warning.ReadOnly"));
        }

        if (_tray is null)
        {
            return new SettingsSaveResult(false, L.Get("Settings.Tray.Unavailable"));
        }

        // 没有可用的全局快捷键时不允许隐藏：否则关闭主窗口后用户无法唤回。
        if (hidden && _hotkeyManager?.EffectiveGesture is null)
        {
            return new SettingsSaveResult(false, L.Get("Settings.Tray.NeedHotkey"));
        }

        var wasHidden = _trayIconHidden;

        try
        {
            _tray.SetIconVisible(!hidden);
            _trayIconHidden = hidden;
        }
        catch (Exception ex)
        {
            _trayIconHidden = wasHidden;
            return new SettingsSaveResult(false, L.Format("Settings.Tray.Failed", ex.Message));
        }

        var save = _settingsService.SaveTrayIconHidden(hidden);
        if (!save.Success)
        {
            try
            {
                _tray.SetIconVisible(!wasHidden);
                _trayIconHidden = wasHidden;
            }
            catch (Exception)
            {
                // 回滚图标失败时以保存结果为准，下一次启动会重新应用配置文件。
            }

            return save;
        }

        _viewModel?.ShowNotice(hidden
            ? FormatTrayHiddenNotice()
            : L.Get("Settings.HideTrayIcon.Restored"));
        return save;
    }

    private string FormatTrayHiddenNotice()
    {
        var gesture = _hotkeyManager?.EffectiveGesture?.DisplayText;
        return string.IsNullOrEmpty(gesture)
            ? L.Get("App.TrayHiddenNoticeNoHotkey")
            : L.Format("App.TrayHiddenNotice", gesture);
    }

    /// <summary>第二个实例请求显示窗口（后台线程 → UI 线程）。</summary>
    private void OnExternalShowRequested(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // 启动流程尚未完成时，主窗口还不存在，先记录下来，启动末尾再显示。
            if (_window is null && !_startupCompleted)
            {
                _showRequestedBeforeWindowReady = true;
                return;
            }

            ShowMainWindow();
        }));
    }

    private void ShowMainWindow()
    {
        // 设置窗口是模态的，此时不要再把焦点抢到主窗口搜索框。
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var selectSearchText = _settingsService?.Current.Focus?.SelectSearchTextOnActivate ?? true;

        // 静默启动时窗口还没有创建；用户第一次打开时按需创建。
        if (_window is null)
        {
            CreateMainWindow();
        }

        if (_window is null)
        {
            return;
        }

        _window.ShowAndActivate(selectSearchText);
        // 静默启动时窗口尚未创建 HWND，首次由托盘打开时再补标题栏主题。
        _themeService?.ApplyWindowChrome(_window);
    }

    /// <summary>关闭窗口 = 隐藏到托盘；只有托盘“退出程序”才会真正结束。</summary>
    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        // 托盘不可用时不能把唯一窗口隐藏，否则用户没有重新打开或退出的入口。
        if (_tray is null)
        {
            _isExiting = true;
            e.Cancel = false;
            Shutdown();
            return;
        }

        SaveWindowPlacement();

        // 隐藏前交还键盘焦点，避免隐藏窗口继续持有输入焦点；
        // 下次 ShowAndActivate 会把焦点重新放回搜索框。
        System.Windows.Input.Keyboard.ClearFocus();

        e.Cancel = true;
        _window?.Hide();

        // 图标已隐藏时没有气泡tip可显示，提示改由设置窗口和重新启动保证。
        if (_trayIconHidden)
        {
            return;
        }

        var gesture = _hotkeyManager?.EffectiveGesture?.DisplayText;
        var hint = string.IsNullOrEmpty(gesture)
            ? L.Get("App.BackgroundHintNoHotkey")
            : L.Format("App.BackgroundHintHotkey", gesture);

        _tray?.ShowBackgroundHintOnce(hint);
    }

    private void ExitApplication()
    {
        SaveWindowPlacement();
        _isExiting = true;
        Shutdown();
    }

    /// <summary>
    /// 保存窗口当前的位置与大小。
    /// 只在“关闭到托盘”和“真正退出”时调用，不在拖动/缩放过程中反复写盘。
    /// SettingsService 会跳过与上次保存相同的位置，避免关闭 + 退出重复写。
    /// </summary>
    private void SaveWindowPlacement()
    {
        if (_settingsService is null || _window is null)
        {
            return;
        }

        // 设置文件来自更高版本或不可读时，启动提示已经说明，退出时不再反复弹提示。
        if (!_settingsService.CanPersist)
        {
            return;
        }

        var placement = WindowPlacementService.Capture(_window);
        if (placement is null)
        {
            // 窗口尚未显示或数值无效时宁可不写，避免覆盖上一次的有效记录。
            return;
        }

        var result = _settingsService.SaveWindowPlacement(placement);

        if (!result.Success && _window.IsVisible)
        {
            _viewModel?.ShowNotice(result.Error ?? L.Get("App.SavePlacementFailed"));
        }
    }

    private static bool TryReadSavedLanguage(string settingsPath, out LanguagePreference language)
    {
        language = LanguagePreference.ChineseSimplified;

        try
        {
            if (!File.Exists(settingsPath))
            {
                return false;
            }

            using var document = JsonDocument.Parse(
                File.ReadAllText(settingsPath),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });

            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("language", out var languageNode) ||
                languageNode.ValueKind != JsonValueKind.Object ||
                !languageNode.TryGetProperty("mode", out var modeNode) ||
                modeNode.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            return LanguagePreferenceExtensions.TryParse(modeNode.GetString(), out language);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static string? CreateDataDirectoryNotice(DataLocationResolution location)
    {
        var fallbackNotice = location.Source == DataLocationSource.Fallback
            ? L.Format("App.DataFallback", location.Directory)
            : null;

        return JoinNotices(fallbackNotice, location.Warning);
    }

    private static string? JoinNotices(params string?[] messages)
    {
        var parts = messages
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .ToArray();

        return parts.Length == 0 ? null : string.Join(" ", parts);
    }

    private static string IconPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "ClipAssist.ico");

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        // 普通退出、关闭主窗口、注销都不在这里清理；只响应系统关机/重启。
        if (e.ReasonSessionEnding != ReasonSessionEnding.Shutdown)
        {
            return;
        }

        if (_shutdownCleanupAttempted)
        {
            return;
        }

        _shutdownCleanupAttempted = true;

        if (_settingsService?.Current.ShutdownCleanup?.Enabled != true ||
            _history is null ||
            _persistence is null)
        {
            return;
        }

        IReadOnlyList<RemovedHistoryEntry> removed = Array.Empty<RemovedHistoryEntry>();

        try
        {
            var ids = _history.Entries
                .Where(entry => !entry.IsFavorite && entry.Tags.Count == 0)
                .Select(entry => entry.Id)
                .ToArray();

            if (ids.Length == 0)
            {
                return;
            }

            removed = _history.RemoveByIds(ids);
            if (removed.Count == 0)
            {
                return;
            }

            var save = _persistence.SaveForShutdown();
            if (save.Success)
            {
                return;
            }
        }
        catch (Exception)
        {
            // 关机阶段不能弹窗或抛出异常；下面尽量恢复内存并再写一次原数据。
        }

        try
        {
            if (removed.Count > 0)
            {
                _history.Restore(removed);
                _persistence.SaveForShutdown();
            }
        }
        catch (Exception)
        {
            // 原文件在保存失败时通常仍是完整的；这里不再阻塞系统关机。
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SessionEnding -= OnSessionEnding;

        // 迁移成功后不再保存旧目录；否则退出时仍可能把最后状态写回旧位置。
        if (!_storageRelocationSucceeded)
        {
            SaveWindowPlacement();
        }

        // 释放顺序：主题监听 → 快捷键 → 托盘 → 窗口事件 → 剪贴板监听 → 保存 → 单实例/跨模式守卫。
        _themeWatcher?.Dispose();
        _themeWatcher = null;

        _hotkeyManager?.Dispose();
        _hotkeyManager = null;

        _tray?.Dispose();
        _tray = null;

        if (_floatingWindow is not null)
        {
            if (_floatingWindow.IsLoaded)
            {
                _floatingWindow.Close();
            }

            _floatingWindow = null;
        }

        if (_window is not null)
        {
            _window.Closing -= OnMainWindowClosing;
            _window = null;
        }

        _clipboardService?.Dispose();
        _clipboardService = null;

        if (!_storageRelocationSucceeded)
        {
            _persistence?.SaveNow();
        }

        _persistence?.Dispose();
        _persistence = null;

        _crossModeGuard?.Dispose();
        _crossModeGuard = null;

        _singleInstance?.Dispose();
        _singleInstance = null;

        // 单实例互斥量释放后再启动新进程，避免新进程被当成第二个实例直接退出。
        if (_storageRelocationSucceeded)
        {
            TryStartNewInstance();
        }

        base.OnExit(e);
    }

    private static void TryStartNewInstance()
    {
        try
        {
            var executable = Path.Combine(AppContext.BaseDirectory, "ClipAssist.exe");
            if (!File.Exists(executable))
            {
                executable = Environment.ProcessPath ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // 新进程启动失败时旧数据仍在，用户可手动启动；此处无法再安全显示 UI。
        }
    }
}