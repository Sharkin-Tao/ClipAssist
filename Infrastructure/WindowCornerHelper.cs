using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ClipAssist.Infrastructure;

/// <summary>
/// 为无边框窗口启用系统圆角。
/// 使用 Windows 11 的 DWM 圆角偏好：圆角由桌面合成器裁剪，半径、抗锯齿
/// 与主窗口（系统标准边框窗口）完全一致，不存在自绘圆角常见的黑边、
/// 透明溢出或锯齿。
/// Windows 10 及更早系统没有该属性，此时保持直角——与主窗口在这些系统上
/// 的直角外观一致，不做效果不可控的区域裁剪。
/// </summary>
internal static class WindowCornerHelper
{
    /// <summary>DWMWA_WINDOW_CORNER_PREFERENCE（Windows 11 Build 22000+）。</summary>
    private const int DwmwaWindowCornerPreference = 33;

    /// <summary>DWMWCP_ROUND：使用系统默认圆角半径，与主窗口相同。</summary>
    private const int DwmcpRound = 2;

    /// <summary>
    /// 尝试让窗口使用系统圆角。在不支持的系统上静默保持原样。
    /// </summary>
    public static void ApplyRoundedCorners(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            TrySetDwmRoundCorners(handle);
        }
    }

    private static bool TrySetDwmRoundCorners(IntPtr handle)
    {
        var preference = DwmcpRound;

        try
        {
            return DwmSetWindowAttribute(
                handle,
                DwmwaWindowCornerPreference,
                ref preference,
                sizeof(int)) == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);
}