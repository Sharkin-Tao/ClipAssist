using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipAssist.Services;

/// <summary>
/// 尽力把 Windows 11 的标题栏切到深色。DWM 属性不支持或调用失败时静默忽略，
/// 窗口内容主题仍然正常，不影响应用启动。
/// </summary>
public static class WindowThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    private static readonly ConditionalWeakTable<Window, object> ThemedCaptions = new();

    /// <summary>
    /// 让指定窗口在深色/浅色切换时使用应用自己的标题栏颜色，
    /// 而不是 Windows 默认的强调色标题栏。仅标签对话框使用。
    /// </summary>
    public static void MarkThemedCaption(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ThemedCaptions.GetValue(window, _ => new object());
    }

    public static void Apply(Window window, bool dark)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var value = dark ? 1 : 0;

        // Windows 11 使用属性 20；更早的 Windows 10 使用 19。
        // 这里只做 best-effort，不把未验证的系统称为已支持。
        var immersiveApplied = TrySet(handle, DwmwaUseImmersiveDarkMode, value)
            || TrySet(handle, DwmwaUseImmersiveDarkModeBefore20H1, value);

        if (immersiveApplied && ThemedCaptions.TryGetValue(window, out _))
        {
            ApplyCaptionColors(handle);
        }
    }

    private static void ApplyCaptionColors(IntPtr handle)
    {
        // 复用应用当前主题资源，深浅主题切换时会再次调用 Apply。
        if (Application.Current?.TryFindResource("WindowBackgroundBrush") is not SolidColorBrush background ||
            Application.Current.TryFindResource("TextPrimaryBrush") is not SolidColorBrush text ||
            Application.Current.TryFindResource("DividerBrush") is not SolidColorBrush border)
        {
            return;
        }

        TrySetColor(handle, DwmwaCaptionColor, background.Color);
        TrySetColor(handle, DwmwaTextColor, text.Color);
        TrySetColor(handle, DwmwaBorderColor, border.Color);
    }

    private static bool TrySet(IntPtr handle, int attribute, int value)
    {
        try
        {
            return DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or EntryPointNotFoundException
            or ExternalException)
        {
            return false;
        }
    }

    private static bool TrySetColor(IntPtr handle, int attribute, Color color)
    {
        // DWM 的 COLORREF 是 0x00BBGGRR，不是 WPF 的 0xAARRGGBB。
        var value = color.R | (color.G << 8) | (color.B << 16);
        return TrySet(handle, attribute, value);
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int valueSize);
}