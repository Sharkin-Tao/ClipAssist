namespace ClipAssist.Models;

/// <summary>
/// 关机/重启时的历史清理选项。
/// 默认关闭，升级后不会在用户未同意的情况下删除历史。
/// </summary>
public sealed class ShutdownCleanupSettings
{
    public bool Enabled { get; set; }
}