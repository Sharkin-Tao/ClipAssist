using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;
using ClipAssist.Models;
using ClipAssist.Services;
using ClipAssist.ViewModels;

namespace ClipAssist;

/// <summary>
/// 独立的精简浮窗：始终置顶，只负责搜索和浏览共享的剪贴板历史。
/// 不复制、删除、清空历史，也不创建第二份数据。
/// </summary>
public partial class FloatingWindow : Window
{
    /// <summary>请求打开或唤起原有的完整主窗口，由 App 统一处理窗口生命周期。</summary>
    public event EventHandler? ExpandRequested;

    private const int WmSysCommand = 0x0112;
    private const int ScMinimize = 0xF020;

    private Point _dragStartPoint;
    private ClipboardEntry? _dragEntry;
    private ListBoxItem? _dragSourceItem;
    private HwndSource? _windowSource;
    private bool _handlingMinimize;

    public FloatingWindow()
    {
        InitializeComponent();
        ListReorderAnimator.Attach(HistoryList);
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        SourceInitialized += OnSourceInitialized;
        StateChanged += OnStateChanged;
        IsVisibleChanged += OnVisibilityChanged;
        Closed += OnClosed;
    }

    /// <summary>
    /// 显示、恢复并激活浮窗，然后把焦点放到搜索框。
    /// 从主窗口再次点击浮窗按钮时也调用这里，避免重复创建窗口。
    /// </summary>
    public void ShowAndFocus()
    {
        if (!IsVisible)
        {
            // 首次显示前先按当前鼠标位置定位；拿不到鼠标/显示器信息时退回居中。
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (!WindowPlacementService.TryPositionNearCursor(this))
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // 每次唤出都重新读取鼠标位置；已显示的窗口复用同一实例，只更新位置。
        WindowPlacementService.TryPositionNearCursor(this);

        // 跨不同 DPI 的显示器时，WPF 可能在 WM_DPICHANGED 后按建议矩形调整一次；
        // 等这一轮布局完成后再定位一次，确保最终位置仍以鼠标为准。
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (IsVisible)
                {
                    WindowPlacementService.TryPositionNearCursor(this);
                }
            }));

        // 临时取消置顶再激活，随后恢复置顶；用于把已有浮窗可靠地切到前台。
        Topmost = false;
        Activate();
        Topmost = true;

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(FocusSearchBox));
    }

    private void OnHistoryListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ResetDragState();

        if (e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (ItemsControl.ContainerFromElement(HistoryList, source) is not ListBoxItem item ||
            item.DataContext is not ClipboardEntry entry)
        {
            return;
        }

        // 删除按钮按下时不要进入拖动候选，否则按住按钮移动会误触发拖放。
        if (IsFromButton(source))
        {
            return;
        }

        // 只记录候选，不在这里启动拖动；普通点击仍由 ListBox 完成选择。
        _dragStartPoint = e.GetPosition(HistoryList);
        _dragEntry = entry;
        _dragSourceItem = item;
    }

    private void OnHistoryListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragEntry is null || _dragSourceItem is null)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ResetDragState();
            return;
        }

        var current = e.GetPosition(HistoryList);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        // 先把候选状态取出并清空，避免 DoDragDrop 返回后再次进入拖动。
        var entry = _dragEntry;
        var source = _dragSourceItem;
        ResetDragState();

        if (string.IsNullOrEmpty(entry.Text))
        {
            return;
        }

        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, entry.Text);

        // 使用标准 OLE 拖放。拖动期间不要改变浮窗的置顶状态或 z-order：
        // 源窗口保持可见、激活和置顶，由 Windows 负责目标窗口的命中和效果协商。
        // 只传递当前记录的完整 Text，不写入系统剪贴板。
        try
        {
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            // 目标应用拒绝或 OLE 拖放失败时保持应用可用，原有功能不受影响。
        }

        e.Handled = true;
    }

    private void OnHistoryListPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ResetDragState();
    }

    /// <summary>
    /// 双击浮窗历史项直接复制。拖动复制需要移动超过系统阈值，
    /// 与原地双击互不干扰；单击选中仍由 ListBox 默认行为处理。
    /// </summary>
    private void OnHistoryListMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (ItemsControl.ContainerFromElement(HistoryList, source) is not ListBoxItem { DataContext: ClipboardEntry entry })
        {
            return;
        }

        // 删除按钮上的连点不能触发双击复制。
        if (IsFromButton(source))
        {
            e.Handled = true;
            return;
        }

        if (DataContext is FloatingViewModel viewModel && viewModel.CopyEntry(entry))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 行尾删除按钮：交给共享的删除流程，点击不冒泡到列表项。
    /// </summary>
    private void OnDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (sender is FrameworkElement { Tag: ClipboardEntry entry } &&
            DataContext is FloatingViewModel viewModel)
        {
            viewModel.DeleteEntry(entry);
        }
    }

    /// <summary>判断事件源是否位于按钮内部，用于屏蔽双击复制与拖动候选。</summary>
    private static bool IsFromButton(object? source)
    {
        var current = source as DependencyObject;

        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase)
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

    private void ResetDragState()
    {
        _dragEntry = null;
        _dragSourceItem = null;
    }

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        ExpandRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 拖动自定义标题栏或标题栏中的拖动条移动浮窗。
    /// 关闭按钮位于独立列，不经过这里，因此不会拦截关闭点击。
    /// </summary>
    private void OnTitleBarDragAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标按键已在拖动开始前释放时 DragMove 会抛出，不影响窗口。
        }

        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateVisibleTagSlots();
        FocusSearchBox();
    }

    /// <summary>
    /// 浮窗没有任务栏按钮。直接最小化时 Windows 会把一个很小的窗口标题条
    /// 留在屏幕左下角，形成可见残留。因此浮窗的“最小化”按设计改为隐藏，
    /// 由原来的快捷键、托盘或主窗口入口通过 ShowAndFocus 再次显示。
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _windowSource = PresentationSource.FromVisual(this) as HwndSource;
        _windowSource?.AddHook(OnWindowMessage);

        // 浮窗是 WindowStyle=None 的自绘边框，默认是直角；
        // 交给 DWM 裁剪成与主窗口一致的圆角，避免自绘圆角的黑边和锯齿。
        WindowCornerHelper.ApplyRoundedCorners(this);
    }

    private IntPtr OnWindowMessage(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmSysCommand &&
            (wParam.ToInt32() & 0xFFF0) == ScMinimize)
        {
            handled = true;
            Hide();
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 兜底处理通过代码或辅助功能接口触发的最小化，避免绕过标题栏命令时
    /// 仍留下左下角残留。先恢复正常状态再隐藏，保证下次 Show 时尺寸和位置正常。
    /// </summary>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (_handlingMinimize || WindowState != WindowState.Minimized)
        {
            return;
        }

        _handlingMinimize = true;
        try
        {
            WindowState = WindowState.Normal;
            Hide();
        }
        finally
        {
            _handlingMinimize = false;
        }
    }

    private void OnVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (DataContext is FloatingViewModel viewModel)
        {
            viewModel.SetActive(IsVisible);
            if (IsVisible)
            {
                UpdateVisibleTagSlots();
            }
        }
    }

    private void OnTagFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TagFilterItem filter } &&
            DataContext is FloatingViewModel viewModel)
        {
            viewModel.ToggleTagFilter(filter);
        }
    }

    private void OnFavoriteFilterClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FloatingViewModel viewModel)
        {
            viewModel.ToggleFavoriteFilter();
        }
    }

    /// <summary>
    /// 动态生成浮窗历史记录的右键标签菜单。只列标签名称和颜色圆点，
    /// 避免复用主窗口的完整标签对话框；收藏仍由原有收藏机制处理。
    /// </summary>
    private void OnHistoryListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = FloatingHistoryContextMenu;
        if (menu is null || DataContext is not FloatingViewModel viewModel)
        {
            e.Handled = true;
            return;
        }

        var entry = FindHistoryEntryAtPoint();
        if (entry is null)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();

        var clearItem = new MenuItem
        {
            Header = L.Get("Tag.NoTag"),
            IsEnabled = entry.Tags.Count > 0,
        };
        AutomationProperties.SetName(clearItem, L.Get("Tag.NoTag"));
        clearItem.Click += (_, _) => viewModel.ClearEntryTag(entry);
        menu.Items.Add(clearItem);

        if (viewModel.Tags.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        foreach (var tag in viewModel.Tags)
        {
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = tag.ColorBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };

            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
            };
            header.Children.Add(dot);
            header.Children.Add(new TextBlock
            {
                Text = tag.Name,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var tagItem = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = entry.Tags.Any(item => item.Id == tag.Id),
            };
            AutomationProperties.SetName(tagItem, tag.Name);
            tagItem.Click += (_, _) => viewModel.SetEntryTag(entry, tag);
            menu.Items.Add(tagItem);
        }
    }

    private ClipboardEntry? FindHistoryEntryAtPoint()
    {
        // 右键的 OriginalSource 可能是 TextBlock 内部的 Run（不是 Visual），
        // 不能直接用 VisualTreeHelper 向上遍历；改用列表项的实际矩形命中。
        var point = Mouse.GetPosition(HistoryList);
        if (point.X < 0 || point.Y < 0 ||
            point.X > HistoryList.ActualWidth || point.Y > HistoryList.ActualHeight)
        {
            return null;
        }

        for (var index = 0; index < HistoryList.Items.Count; index++)
        {
            if (HistoryList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item ||
                item.DataContext is not ClipboardEntry entry)
            {
                continue;
            }

            var topLeft = item.TranslatePoint(new Point(0, 0), HistoryList);
            if (new Rect(topLeft, item.RenderSize).Contains(point))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// 根据标题栏宽度计算左侧能容纳多少个 18px 标签圆点。
    /// 收藏入口保留在搜索条，标签只占标题栏左侧；中央拖动条和右侧关闭按钮优先保留。
    /// </summary>
    private void UpdateVisibleTagSlots()
    {
        if (DataContext is not FloatingViewModel viewModel)
        {
            return;
        }

        var width = ActualWidth > 0 ? ActualWidth : Width;
        const double leftMargin = 8;
        const double dragHandleHalf = 12;
        const double gapBeforeDragHandle = 10;
        var available = width / 2 - dragHandleHalf - gapBeforeDragHandle - leftMargin;
        var slots = Math.Clamp((int)(available / 20), 1, 8);
        viewModel.SetVisibleTagLimit(slots);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            UpdateVisibleTagSlots();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is FloatingViewModel viewModel)
        {
            viewModel.SetActive(false);
        }

        _windowSource?.RemoveHook(OnWindowMessage);
        _windowSource = null;
    }

    private void FocusSearchBox()
    {
        if (!SearchBox.IsVisible)
        {
            return;
        }

        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }
}