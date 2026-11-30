using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClipAssist.Models;
using ClipAssist.ViewModels;
using ClipAssist.Views;
using ClipAssist.Localization;
using ClipAssist.Infrastructure;

namespace ClipAssist;

/// <summary>
/// 主窗口。业务逻辑都在 MainViewModel 中，这里只处理“窗口怎么显示”这一件事。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// 请求真正退出程序（由 Ctrl+Q 触发）。
    /// 关闭按钮仍然只是隐藏到托盘，两者含义不同。
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>请求打开设置窗口（主窗口只负责发信号，不直接写配置）。</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>请求打开或激活精简浮窗（窗口生命周期由 App 管理）。</summary>
    public event EventHandler? FloatingModeRequested;

    private bool _pendingSearchFocus;
    private bool _selectSearchTextOnFocus = true;
    private bool _syncingSelection;
    private MainViewModel? _viewModel;

    private const string HistoryDragDataFormat = "ClipAssist.HistoryEntry";

    private Point _dragStartPoint;
    private ClipboardEntry? _dragCandidate;
    private Border? _dragHandle;
    private ListBoxItem? _draggedItem;
    private ClipboardEntry? _dropTarget;
    private bool _dropAfter;
    private bool _dropToEnd;
    private bool _isInternalDrag;

    private ClipboardEntry? _contextEntry;
    private bool _historyViewDetached;
    private double _historyScrollOffset;
    private bool _brandShowingAbout;
    private int _brandAnimationVersion;
    private static readonly TimeSpan BrandTransitionDuration = TimeSpan.FromMilliseconds(160);
    private const string GitHubProjectUrl = "https://github.com/Sharkin-Tao/ClipAssist";

    public MainWindow()
    {
        InitializeComponent();
        ListReorderAnimator.Attach(HistoryList);
        PreviewKeyDown += OnPreviewKeyDown;
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnWindowVisibilityChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.SelectionResetRequested -= OnSelectionResetRequested;
        }

        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.SelectionResetRequested += OnSelectionResetRequested;
            _viewModel.SetViewActive(IsVisible);
        }
    }

    private void OnSelectionResetRequested(object? sender, EventArgs e)
    {
        ClearListSelection();
    }

    private void OnWindowVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            RestoreHistoryView();
            _viewModel?.SetViewActive(true);
            return;
        }

        _viewModel?.SetViewActive(false);
        ReleaseHistoryViewWhenHidden();
    }

    /// <summary>
    /// 隐藏到托盘后释放历史列表项的可视化树。窗口本身、数据、搜索条件和命令都保留，
    /// 再次显示时重新绑定同一个视图；这样不必销毁并重建主窗口。
    /// </summary>
    private void ReleaseHistoryViewWhenHidden()
    {
        if (_historyViewDetached || !IsLoaded)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (IsVisible || !IsLoaded || _historyViewDetached)
                {
                    return;
                }

                if (FindVisualChild<ScrollViewer>(HistoryList) is { } scrollViewer)
                {
                    _historyScrollOffset = scrollViewer.VerticalOffset;
                }

                ResetDragState();
                HistoryContextMenu.IsOpen = false;
                _viewModel?.ClearSelection();

                _historyViewDetached = true;
                HistoryList.ItemsSource = null;
                HistoryList.UpdateLayout();
            }));
    }

    private void RestoreHistoryView()
    {
        if (!_historyViewDetached)
        {
            return;
        }

        _historyViewDetached = false;
        HistoryList.SetBinding(
            ItemsControl.ItemsSourceProperty,
            new Binding(nameof(MainViewModel.Items)) { Mode = BindingMode.OneWay });

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (!IsVisible || _historyViewDetached)
                {
                    return;
                }

                FindVisualChild<ScrollViewer>(HistoryList)?.ScrollToVerticalOffset(_historyScrollOffset);
            }));
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T result)
            {
                return result;
            }

            if (FindVisualChild<T>(child) is T nested)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>
    /// 双击历史记录：复制被双击的那一条。
    /// 只处理左键；单击选中仍交给 ListBox 默认行为，不在这里处理。
    /// 用 sender 的 DataContext 而不是 SelectedItem，避免快速连续双击时
    /// 选中项尚未同步而复制到上一条。
    /// </summary>
    private void OnHistoryItemMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        // 删除按钮上的连点不应被识别为“双击复制”。
        if (IsFromButton(e.OriginalSource))
        {
            e.Handled = true;
            return;
        }

        if (DataContext is MainViewModel { IsSelectionMode: true })
        {
            // 多选状态下的双击容易误触复制；选择由单击/勾选框负责。
            return;
        }

        if (sender is not ListBoxItem { DataContext: ClipboardEntry entry })
        {
            return;
        }

        if (DataContext is MainViewModel viewModel)
        {
            // 一次双击只走一个入口；标记已处理，避免同一次手势再触发其他双击逻辑。
            viewModel.CopyEntry(entry);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 行尾删除按钮位于卡片最右侧、只在悬停时出现；点击后立即删除该条记录。
    /// 事件在这里终止，避免冒泡到列表项触发选择或双击复制。
    /// </summary>
    private void OnDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (sender is FrameworkElement { Tag: ClipboardEntry entry } &&
            DataContext is MainViewModel viewModel)
        {
            _ = viewModel.DeleteEntryImmediatelyAsync(entry);
        }
    }

    /// <summary>判断事件源是否位于按钮内部（删除按钮、勾选框等），用于屏蔽双击复制。</summary>
    private static bool IsFromButton(object? source)
    {
        var current = source as DependencyObject;

        while (current is not null)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            if (current is not Visual and not System.Windows.Media.Media3D.Visual3D)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    /// <summary>
    /// 多选框位于卡片最右侧，双击它只应切换选中状态，不能被列表项当成“双击复制”。
    /// </summary>
    private void OnSelectionCheckBoxDoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    /// <summary>
    /// 只有左侧六点手柄会启动内部排序；正文点击/双击仍交给原有逻辑。
    /// 搜索过滤或多选模式下不允许排序，直接给出状态提示。
    /// </summary>
    private void OnHistoryDragHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            sender is not Border { DataContext: ClipboardEntry entry } handle)
        {
            return;
        }

        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        if (!viewModel.CanReorder)
        {
            viewModel.ShowNotice(viewModel.IsSearchActive
                ? L.Get("Main.ReorderBlockedSearch")
                : L.Get("Main.ReorderBlockedMulti"));
            e.Handled = true;
            return;
        }

        _dragStartPoint = e.GetPosition(HistoryList);
        _dragCandidate = entry;
        _dragHandle = handle;
        _draggedItem = HistoryList.ItemContainerGenerator.ContainerFromItem(entry) as ListBoxItem;
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void OnHistoryDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || _dragHandle is null || _isInternalDrag ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(HistoryList);
        var movedEnough =
            Math.Abs(position.X - _dragStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(position.Y - _dragStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;

        if (!movedEnough)
        {
            return;
        }

        var entry = _dragCandidate;
        var handle = _dragHandle;
        var draggedItem = _draggedItem;

        // DoDragDrop 会进入自己的消息循环；先释放鼠标捕获，避免拖动结束后状态残留。
        handle.ReleaseMouseCapture();
        _dragCandidate = null;
        _dragHandle = null;
        _isInternalDrag = true;

        if (draggedItem is not null)
        {
            draggedItem.Opacity = 0.55;
        }

        var data = new DataObject(HistoryDragDataFormat, entry);

        try
        {
            DragDrop.DoDragDrop(handle, data, DragDropEffects.Move);
        }
        catch (InvalidOperationException ex)
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.ShowNotice(L.Format("Main.DragFailed", ex.Message));
            }
        }
        finally
        {
            ResetDragState();
        }

        e.Handled = true;
    }

    private void OnHistoryDragHandleMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isInternalDrag)
        {
            return;
        }

        if (_dragHandle is not null && _dragHandle.IsMouseCaptured)
        {
            _dragHandle.ReleaseMouseCapture();
        }

        _dragCandidate = null;
        _dragHandle = null;
        _draggedItem = null;
        e.Handled = true;
    }

    private void OnHistoryListDragOver(object sender, DragEventArgs e)
    {
        if (!_isInternalDrag || !e.Data.GetDataPresent(HistoryDragDataFormat))
        {
            return;
        }

        if (e.Data.GetData(HistoryDragDataFormat) is not ClipboardEntry source)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var container = FindHistoryContainer(e.OriginalSource as DependencyObject);
        if (container?.DataContext is ClipboardEntry target)
        {
            if (ReferenceEquals(source, target) || source.IsPinned != target.IsPinned)
            {
                // 同一记录或跨置顶/普通区分界线时不允许放置。
                _dropTarget = null;
                HideDropIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            _dropTarget = target;
            _dropAfter = e.GetPosition(container).Y > container.ActualHeight / 2;
            _dropToEnd = false;
            ShowDropIndicator(container);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        // 列表末尾的空白区域：只允许移到所属区域的开头/末尾。
        _dropTarget = null;
        _dropToEnd = e.GetPosition(HistoryList).Y >= HistoryList.ActualHeight / 2;
        ShowBoundaryDropIndicator();
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnHistoryListDragLeave(object sender, DragEventArgs e)
    {
        if (!_isInternalDrag)
        {
            return;
        }

        var position = e.GetPosition(HistoryList);
        if (position.X < 0 || position.Y < 0 ||
            position.X > HistoryList.ActualWidth || position.Y > HistoryList.ActualHeight)
        {
            HideDropIndicator();
        }
    }

    private void OnHistoryListDrop(object sender, DragEventArgs e)
    {
        if (!_isInternalDrag || !e.Data.GetDataPresent(HistoryDragDataFormat))
        {
            return;
        }

        var moved = false;

        if (DataContext is MainViewModel viewModel &&
            e.Data.GetData(HistoryDragDataFormat) is ClipboardEntry source)
        {
            moved = _dropTarget is null
                ? viewModel.MoveEntryToBoundary(source, _dropToEnd)
                : viewModel.MoveEntry(source, _dropTarget, _dropAfter);
        }

        e.Effects = moved ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        ResetDragState();
    }

    private void ResetDragState()
    {
        if (_draggedItem is not null)
        {
            _draggedItem.Opacity = 1;
        }

        if (_dragHandle is not null && _dragHandle.IsMouseCaptured)
        {
            _dragHandle.ReleaseMouseCapture();
        }

        _dragCandidate = null;
        _dragHandle = null;
        _draggedItem = null;
        _dropTarget = null;
        _dropAfter = false;
        _dropToEnd = false;
        _isInternalDrag = false;
        HideDropIndicator();
    }

    private void ShowDropIndicator(ListBoxItem container)
    {
        if (DropIndicator.Parent is not UIElement parent)
        {
            return;
        }

        var y = container.TranslatePoint(
            new Point(0, _dropAfter ? container.ActualHeight : 0),
            parent).Y;

        DropIndicator.Margin = new Thickness(4, Math.Max(0, y - 1), 4, 0);
        DropIndicator.Visibility = Visibility.Visible;
    }

    private void ShowBoundaryDropIndicator()
    {
        if (DropIndicator.Parent is not UIElement parent)
        {
            return;
        }

        var y = HistoryList.TranslatePoint(
            new Point(0, _dropToEnd ? HistoryList.ActualHeight : 0),
            parent).Y;

        DropIndicator.Margin = new Thickness(4, Math.Max(0, y - 1), 4, 0);
        DropIndicator.Visibility = Visibility.Visible;
    }

    private void HideDropIndicator()
    {
        DropIndicator.Visibility = Visibility.Collapsed;
    }

    private ListBoxItem? FindHistoryContainer(DependencyObject? source)
    {
        if (source is null)
        {
            return null;
        }

        if (ItemsControl.ContainerFromElement(HistoryList, source) is ListBoxItem container &&
            container.DataContext is ClipboardEntry)
        {
            return container;
        }

        // 文本内容的 OriginalSource 可能是 Run 等 ContentElement，此时退回逻辑树向上找。
        var current = source;
        while (current is not null && !ReferenceEquals(current, HistoryList))
        {
            if (current is ListBoxItem { DataContext: ClipboardEntry })
            {
                return (ListBoxItem)current;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private ClipboardEntry? FindHistoryEntry(DependencyObject? source)
        => FindHistoryContainer(source)?.DataContext as ClipboardEntry;

    /// <summary>
    /// 右键菜单只针对鼠标实际命中的记录；菜单文案根据该记录当前状态动态切换。
    /// 不使用 SelectedItem，避免右键与选中项不同步时操作到别的记录。
    /// </summary>
    private void OnHistoryListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _contextEntry = FindHistoryEntry(e.OriginalSource as DependencyObject);

        if (_contextEntry is null)
        {
            e.Handled = true;
            return;
        }

        PinMenuItem.Header = _contextEntry.IsPinned ? L.Get("Main.Unpin") : L.Get("Main.Pin");
        FavoriteMenuItem.Header = _contextEntry.IsFavorite ? L.Get("Main.Unfavorite") : L.Get("Main.Favorite");
        HistoryContextMenu.DataContext = _contextEntry;
    }

    private void OnTogglePinnedMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.TogglePinned(_contextEntry);
        }
    }

    private void OnToggleFavoriteMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.ToggleFavorite(_contextEntry);
        }
    }

    private void OnCopyMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && _contextEntry is not null)
        {
            viewModel.CopyEntry(_contextEntry);
        }
    }

    private void OnDeleteMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && _contextEntry is not null)
        {
            viewModel.DeleteEntryCommand.Execute(_contextEntry);
        }
    }

    private void OnTagFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TagFilterItem item }
            && DataContext is MainViewModel viewModel)
        {
            viewModel.SelectTagFilter(item);
        }
    }

    private void OnAddTagClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var dialog = new TagEditWindow(
            viewModel.AvailableTags.Select(tag => tag.Name),
            viewModel.CreateTag)
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true || dialog.CreatedTag is null)
        {
            return;
        }

        var filter = viewModel.TagFilters.FirstOrDefault(item => item.Tag == dialog.CreatedTag);
        if (filter is not null)
        {
            viewModel.SelectTagFilter(filter);
        }
    }

    private void OnTagFilterContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TagFilterItem item } || !item.IsCustom)
        {
            e.Handled = true;
        }
    }

    private void OnEditTagMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: TagFilterItem item }
            || item.Tag is not ClipboardTag tag
            || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var dialog = new TagEditWindow(
            viewModel.AvailableTags
                .Where(candidate => candidate.Id != tag.Id)
                .Select(candidate => candidate.Name),
            (name, iconKey, colorHex) => viewModel.UpdateTag(tag, name, iconKey, colorHex),
            tag)
        {
            Owner = this
        };

        dialog.ShowDialog();
    }

    private void OnDeleteTagMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: TagFilterItem item }
            || item.Tag is null
            || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        if (!ConfirmDialog.Show(
                this,
                L.Get("Tag.DeleteTitle"),
                L.Format("Tag.DeleteMessage", item.Name),
                L.Get("Tag.DeleteConfirm")))
        {
            return;
        }

        var error = viewModel.DeleteTag(item.Tag);
        if (error is not null)
        {
            MessageBox.Show(
                this,
                error,
                L.Get("Tag.DeleteFailedTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnAddToTagsMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || _contextEntry is null)
        {
            return;
        }

        if (viewModel.AvailableTags.Count == 0)
        {
            MessageBox.Show(
                this,
                L.Get("Tag.AddToTagsEmpty"),
                L.Get("Tag.AddToTagsTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new EntryTagsWindow(
            _contextEntry,
            viewModel.AvailableTags.ToList(),
            _contextEntry.Tags.ToList())
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            viewModel.SetEntryTags(_contextEntry, dialog.SelectedTags);
        }
    }

    private void OnHistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        viewModel.UpdateSelectedEntries(HistoryList.SelectedItems.OfType<ClipboardEntry>());
    }

    private void OnToggleSelectionModeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        viewModel.ToggleSelectionMode();

        if (viewModel.IsSelectionMode)
        {
            viewModel.UpdateSelectedEntries(HistoryList.SelectedItems.OfType<ClipboardEntry>());
        }
        else
        {
            ClearListSelection();
        }
    }

    private void OnSelectAllVisibleClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || !viewModel.IsSelectionMode)
        {
            return;
        }

        // 同一个按钮承担“全选当前”和“取消全选”两种动作：
        // 当前视图已经全选时再点一次就是取消。
        if (viewModel.AreAllVisibleSelected)
        {
            ClearListSelection();
            viewModel.ClearSelection();
            return;
        }

        // 绑定刚切换时 ListBox 可能还没进入 Multiple；此时不能改 SelectedItems。
        if (HistoryList.SelectionMode != SelectionMode.Multiple)
        {
            return;
        }

        var wasSyncing = _syncingSelection;
        _syncingSelection = true;

        try
        {
            // ListBox.SelectAll 在当前视图（已过滤）上一次性完成选择；
            // 原先逐条 Add 在 500 条时是 O(n²) 的容器/选中集合操作。
            HistoryList.SelectAll();
        }
        finally
        {
            _syncingSelection = wasSyncing;
        }

        viewModel.UpdateSelectedEntries(HistoryList.SelectedItems.OfType<ClipboardEntry>());
    }

    private void OnBatchClearClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        OpenBatchMenu(button);
        e.Handled = true;
    }

    private void OnBatchAddClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        OpenBatchMenu(button);
        e.Handled = true;
    }

    private static void OpenBatchMenu(Button button)
    {
        if (button.ContextMenu is not { } menu)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // 标签子菜单在菜单打开时重建：WPF 的 MenuItem 只有在已有子项时才会
    // 显示子菜单箭头并响应展开，因此不能等 SubmenuOpened 再填。
    private void OnBatchAddMenuOpened(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var menuItem = BatchAddTagMenu;
        menuItem.Items.Clear();

        var tags = viewModel.AvailableTags;
        if (tags.Count == 0)
        {
            menuItem.Items.Add(new MenuItem
            {
                Header = L.Get("Tag.AddToTagsEmpty"),
                IsEnabled = false,
            });
            return;
        }

        foreach (var tag in tags)
        {
            var item = new MenuItem
            {
                Header = tag.Name,
                Tag = tag,
            };

            AutomationProperties.SetAutomationId(item, "BatchTagOption");
            AutomationProperties.SetName(item, tag.Name);
            item.Click += OnBatchAddTagClick;
            menuItem.Items.Add(item);
        }
    }

    private async void OnBatchAddTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: ClipboardTag tag } && DataContext is MainViewModel viewModel)
        {
            await viewModel.AddTagToSelectedAsync(tag);
        }
    }

    private void ClearListSelection()
    {
        var wasSyncing = _syncingSelection;
        _syncingSelection = true;

        try
        {
            if (HistoryList.SelectionMode == SelectionMode.Multiple)
            {
                HistoryList.SelectedItems.Clear();
            }
            else
            {
                // 单选模式不能修改 SelectedItems；清空 SelectedItem 即可。
                HistoryList.SelectedItem = null;
            }
        }
        finally
        {
            _syncingSelection = wasSyncing;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnFloatingModeClick(object sender, RoutedEventArgs e)
    {
        FloatingModeRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 品牌区是一个纯视图交互：点击切换 Logo/名称与开发者信息，不参与业务状态。
    /// 两个面板占用同一块布局，切换只改变透明度和可见性，因此不会推动搜索栏和历史列表。
    /// </summary>
    private void OnBrandAreaClick(object sender, MouseButtonEventArgs e)
    {
        // GitHub 按钮自己处理点击；这里再兜底一次，避免链接点击冒泡后误切换品牌状态。
        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _brandShowingAbout = !_brandShowingAbout;
        AnimateBrandState(_brandShowingAbout);
        e.Handled = true;
    }

    private void OnGitHubLinkClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = GitHubProjectUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // 系统没有可用浏览器时静默失败，不打断剪贴板主流程，也不弹出额外窗口。
        }
    }

    private void AnimateBrandState(bool showAbout)
    {
        var version = ++_brandAnimationVersion;
        AnimateBrandPanel(BrandDefaultPanel, !showAbout, version);
        AnimateBrandPanel(BrandAboutPanel, showAbout, version);
    }

    private void AnimateBrandPanel(FrameworkElement panel, bool visible, int version)
    {
        // 目标面板需要先进入可视树才能播放入场动画；非目标面板在动画结束后折叠。
        if (visible)
        {
            panel.Visibility = Visibility.Visible;
        }

        // 先切换命中测试，保证动画过程中只有目标状态可以被点击。
        panel.IsHitTestVisible = visible;

        var animation = new DoubleAnimation
        {
            From = panel.Opacity,
            To = visible ? 1 : 0,
            Duration = BrandTransitionDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd,
        };

        animation.Completed += (_, _) =>
        {
            // 快速连续点击时旧动画可能稍后才结束；只让最后一次动画复位属性。
            if (version != _brandAnimationVersion)
            {
                return;
            }

            panel.BeginAnimation(OpacityProperty, null);
            panel.Opacity = visible ? 1 : 0;
            panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        };

        panel.BeginAnimation(OpacityProperty, animation);
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }

            source = source is Visual
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    /// <summary>
    /// 从托盘、浮窗的展开按钮或第二实例恢复窗口：显示、取消最小化、抢到前台，并把焦点放进搜索框，
    /// 让用户不用再点一下就能直接输入。
    ///
    /// 焦点不在 Show()/Activate() 之后立刻设置：窗口可能还没完成显示或激活，
    /// 这时 TextBox.Focus() 会失败。这里先登记“待聚焦”，由 Activated 或
    /// Dispatcher(Input) 在窗口真正可用后执行；启动时不会调用本方法。
    /// </summary>
    public void ShowAndActivate(bool selectSearchTextOnActivate)
    {
        _pendingSearchFocus = true;
        _selectSearchTextOnFocus = selectSearchTextOnActivate;

        // 托盘期间可能已释放列表项；先恢复绑定和视图，再显示窗口，避免空白一帧。
        RestoreHistoryView();
        _viewModel?.SetViewActive(true);

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();

        // 先置顶再取消：用于绕过 Windows 对后台程序抢前台的限制。
        Topmost = true;
        Topmost = false;

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                if (_pendingSearchFocus && IsVisible && IsActive)
                {
                    ApplySearchFocus();
                }
            }));
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (_pendingSearchFocus && IsLoaded)
        {
            ApplySearchFocus();
        }
    }

    /// <summary>
    /// 真正把键盘焦点交给搜索框。只改变焦点/选区，不改 SearchBox.Text，
    /// 因此不会触发布局过滤或破坏当前搜索状态。
    /// </summary>
    private void ApplySearchFocus()
    {
        if (!_pendingSearchFocus || !IsLoaded || !IsVisible)
        {
            return;
        }

        SearchBox.Focus();
        Keyboard.Focus(SearchBox);

        if (!SearchBox.IsKeyboardFocused)
        {
            // 窗口还没真正拿到前台时不要硬抢；保留待聚焦状态，等 Activated 再试。
            return;
        }

        _pendingSearchFocus = false;

        if (_selectSearchTextOnFocus)
        {
            SearchBox.SelectAll();
        }
        else
        {
            SearchBox.Select(SearchBox.Text.Length, 0);
        }
    }
}