namespace ClipAssist.Models;

/// <summary>
/// 系统托盘图标偏好。默认显示图标，保持与旧版本一致的行为。
/// </summary>
public sealed class TraySettings
{
    /// <summary>隐藏通知区域中的 ClipAssist 图标。</summary>
    public bool HideIcon { get; set; }
}