using System.Windows.Threading;
using ClipAssist.Models;

namespace ClipAssist.Services;

/// <summary>
/// 双击复制成功后的轻量反馈：把记录标记为“刚刚复制成功”，
/// 约 800ms 后自动清除。只操作每条记录的视觉状态，不写盘、不改排序。
/// </summary>
public static class CopyFeedbackService
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(800);

    // 同一条记录连续复制时重启计时器，避免前一次的计时把新反馈提前关掉。
    private static readonly Dictionary<ClipboardEntry, DispatcherTimer> Timers = new();

    public static void ShowSuccess(ClipboardEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        if (Timers.Remove(entry, out var running))
        {
            running.Stop();
        }

        entry.CopySucceeded = true;

        var timer = new DispatcherTimer { Interval = Duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            entry.CopySucceeded = false;

            if (Timers.TryGetValue(entry, out var current) && ReferenceEquals(current, timer))
            {
                Timers.Remove(entry);
            }
        };

        Timers[entry] = timer;
        timer.Start();
    }

    /// <summary>测试与窗口关闭时清理所有未到期的计时器。</summary>
    public static void Reset()
    {
        foreach (var timer in Timers.Values)
        {
            timer.Stop();
        }

        Timers.Clear();
    }
}