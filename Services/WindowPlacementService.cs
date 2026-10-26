using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClipAssist.Models;

namespace ClipAssist.Services;

/// <summary>
/// 窗口位置/大小的校验与恢复。
///
/// 保存的是普通状态下的外框（DIP），不保存最大化状态：
/// 最大化或最小化时取 RestoreBounds，下次启动仍以普通窗口打开。
///
/// 恢复时的安全策略：
/// 1. 数值必须是有限数，否则视为无效（居中）；
/// 2. 尺寸不小于窗口最小尺寸，不大于当前虚拟桌面；
/// 3. 与虚拟桌面交集不足 80×40 视为“看不见”（如显示器被拔掉），改为居中；
/// 4. 其余情况把窗口整体收回虚拟桌面内，避免标题栏或大部分内容留在屏幕外。
/// </summary>
public static class WindowPlacementService
{
    public const double DefaultWidth = 720;
    public const double DefaultHeight = 520;
    public const double MinVisibleWidth = 80;
    public const double MinVisibleHeight = 40;

    /// <summary>当前虚拟桌面（所有显示器合起来）的 DIP 边界。</summary>
    public static Rect VirtualScreen => new(
        SystemParameters.VirtualScreenLeft,
        SystemParameters.VirtualScreenTop,
        SystemParameters.VirtualScreenWidth,
        SystemParameters.VirtualScreenHeight);

    /// <summary>主显示器工作区（扣除任务栏）的 DIP 边界。</summary>
    public static Rect PrimaryWorkArea => SystemParameters.WorkArea;

    /// <summary>
    /// 读取窗口当前应保存的位置。
    /// 窗口还没真正显示或数值不可用时返回 null，避免把无效数据写进设置。
    /// </summary>
    public static WindowPlacement? Capture(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var bounds = window.RestoreBounds;

        if (!IsUsable(bounds))
        {
            // RestoreBounds 在窗口尚未显示时可能是空矩形；退回当前属性值。
            var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
            var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

            if (!double.IsFinite(window.Left) || !double.IsFinite(window.Top) ||
                !double.IsFinite(width) || !double.IsFinite(height))
            {
                return null;
            }

            bounds = new Rect(window.Left, window.Top, width, height);
        }

        if (!IsUsable(bounds))
        {
            return null;
        }

        return new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = Math.Max(window.MinWidth, bounds.Width),
            Height = Math.Max(window.MinHeight, bounds.Height),
        };
    }

    /// <summary>
    /// 校验保存过的位置。返回 null 表示没有可用位置，调用方应让窗口居中。
    /// 传入的矩形用 DIP；virtualScreen 是整个虚拟桌面，workArea 是主显示器工作区。
    /// </summary>
    public static WindowPlacement? Sanitize(
        WindowPlacement? saved,
        double minWidth,
        double minHeight,
        Rect virtualScreen,
        Rect workArea)
    {
        if (saved is null)
        {
            return null;
        }

        if (!double.IsFinite(saved.Left) || !double.IsFinite(saved.Top) ||
            !double.IsFinite(saved.Width) || !double.IsFinite(saved.Height))
        {
            return null;
        }

        var maxWidth = Math.Max(minWidth, virtualScreen.Width);
        var maxHeight = Math.Max(minHeight, virtualScreen.Height);

        var width = Clamp(saved.Width, minWidth, maxWidth);
        var height = Clamp(saved.Height, minHeight, maxHeight);

        var left = saved.Left;
        var top = saved.Top;

        var visible = Rect.Intersect(new Rect(left, top, width, height), virtualScreen);

        if (visible.IsEmpty || visible.Width < MinVisibleWidth || visible.Height < MinVisibleHeight)
        {
            // 完全或几乎不可见：回到主显示器工作区中央。
            var centerArea = workArea.Width > 0 && workArea.Height > 0
                ? workArea
                : virtualScreen;

            left = centerArea.Left + ((centerArea.Width - width) / 2);
            top = centerArea.Top + ((centerArea.Height - height) / 2);
        }

        // 最终保证整个窗口都在虚拟桌面内（部分越界也直接收回）。
        left = Math.Clamp(
            left,
            virtualScreen.Left,
            Math.Max(virtualScreen.Left, virtualScreen.Right - width));

        top = Math.Clamp(
            top,
            virtualScreen.Top,
            Math.Max(virtualScreen.Top, virtualScreen.Bottom - height));

        return new WindowPlacement
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height,
        };
    }

    /// <summary>把校验后的位置应用到窗口；null 表示让窗口居中。</summary>
    public static void Apply(Window window, WindowPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (placement is null)
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.WindowState = WindowState.Normal;
        window.Width = placement.Width;
        window.Height = placement.Height;
        window.Left = placement.Left;
        window.Top = placement.Top;
    }

    /// <summary>
    /// 把窗口放到鼠标指针附近：优先右下，空间不足时改到左侧或上方，
    /// 最后按鼠标所在显示器的工作区（物理像素）夹紧。
    ///
    /// 这里直接使用 Win32 物理坐标，避免跨不同缩放比例的显示器时，
    /// WPF 的 DIP 虚拟坐标与系统屏幕坐标产生偏移。窗口尺寸仍按 DIP 计算，
    /// 再乘目标显示器的 DPI 得到物理尺寸；不主动改变窗口大小。
    /// </summary>
    public static bool TryPositionNearCursor(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!TryGetCursorMonitor(out var cursor, out var work, out var dpi))
        {
            return false;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            try
            {
                hwnd = new WindowInteropHelper(window).EnsureHandle();
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var scale = dpi / 96.0;
        var widthDip = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var heightDip = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

        if (!double.IsFinite(widthDip) || !double.IsFinite(heightDip) ||
            widthDip <= 0 || heightDip <= 0)
        {
            return false;
        }

        var targetWidth = Math.Max(1, (int)Math.Ceiling(widthDip * scale));
        var targetHeight = Math.Max(1, (int)Math.Ceiling(heightDip * scale));

        // 窗口刚跨到不同 DPI 的显示器时，WPF 可能还没来得及按新 DPI 调整
        // 物理尺寸。取两者较大值参与边界计算，保证不会因为尺寸变化越界。
        var currentWidth = targetWidth;
        var currentHeight = targetHeight;
        if (GetWindowRect(hwnd, out var currentBounds))
        {
            currentWidth = Math.Max(currentWidth, currentBounds.Right - currentBounds.Left);
            currentHeight = Math.Max(currentHeight, currentBounds.Bottom - currentBounds.Top);
        }

        var gap = Math.Max(1, (int)Math.Round(16 * scale));

        var left = cursor.X + gap;
        var top = cursor.Y + gap;

        if (left + currentWidth > work.Right)
        {
            left = cursor.X - gap - currentWidth;
        }

        if (top + currentHeight > work.Bottom)
        {
            top = cursor.Y - gap - currentHeight;
        }

        left = Math.Clamp(
            left,
            work.Left,
            Math.Max(work.Left, work.Right - currentWidth));
        top = Math.Clamp(
            top,
            work.Top,
            Math.Max(work.Top, work.Bottom - currentHeight));

        // 只移动，不改变尺寸、z-order 或激活状态；置顶和焦点仍由窗口自己管理。
        return SetWindowPos(
            hwnd,
            IntPtr.Zero,
            left,
            top,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    public static bool IsUsable(Rect rect) =>
        !rect.IsEmpty
        && double.IsFinite(rect.Left)
        && double.IsFinite(rect.Top)
        && double.IsFinite(rect.Width)
        && double.IsFinite(rect.Height)
        && rect.Width >= 1
        && rect.Height >= 1;

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private static bool TryGetCursorMonitor(
        out NativePoint cursor,
        out NativeRect work,
        out uint dpi)
    {
        cursor = default;
        work = default;
        dpi = 96;

        if (!GetCursorPos(out cursor))
        {
            return false;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>(),
        };

        if (!GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        work = info.Work;

        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 &&
                dpiX > 0)
            {
                dpi = dpiX;
            }
        }
        catch (DllNotFoundException)
        {
            // 旧系统没有 Shcore.dll 时退回 96 DPI，窗口仍会按工作区夹紧。
        }
        catch (EntryPointNotFoundException)
        {
        }

        return work.Right > work.Left && work.Bottom > work.Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        IntPtr monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);

    private static double Clamp(double value, double min, double max)
    {
        if (max < min)
        {
            max = min;
        }

        return Math.Clamp(value, min, max);
    }
}