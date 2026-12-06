using System;
using LTools.Core;
using LTools.Core.Storage;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 宿主里的动作库例行维护：动作空壳 / 孤儿图 / trash，每天最多一次。
/// </summary>
/// <remarks>
/// <c>actions/</c> 的物理写者与动作编辑器都在宿主，只有这里能看见「正在编辑」，
/// 所以运行期的每日一轮放在宿主。启动时仍由执行器的 <see cref="ConfigStore.Initialize"/> 先跑一次
/// （那次会顺手写时间戳，宿主这一轮从 24 小时后开始）。
/// </remarks>
internal static class HousekeepingService
{
    /// <summary>运行期只把「至少一天没动过」的图当孤儿。</summary>
    private static readonly TimeSpan OrphanMinAge = TimeSpan.FromDays(1);

    private static readonly object Gate = new();
    private static string? _anchor;
    private static System.Threading.Timer? _timer;

    /// <summary>宿主就绪后调用：1 分钟后检查一次，之后每小时检查是否到期。</summary>
    public static void Start(string? anchorPath)
    {
        if (!AppRole.IsUiHost || string.IsNullOrEmpty(anchorPath)) return;
        _anchor = anchorPath;
        _timer ??= new System.Threading.Timer(
            _ => RunIfDue(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));
    }

    /// <summary>提醒检查一次（后台跑，不阻塞调用方）。</summary>
    public static void RunIfDue() => _ = Task.Run(Run);

    private static void Run()
    {
        if (_anchor == null || !Monitor.TryEnter(Gate)) return;

        try
        {
            if (!Housekeeping.IsDue()) return;

            // 编辑中的动作还没落盘；新动作目录也还没有 action.json。这时扫会把现场搬走。
            if (ActionEditorWindow.AnyOpen) return;

            bool completed = Housekeeping.Run(_anchor, ActionRegistry.All, OrphanMinAge,
                () => ActionEditorWindow.AnyOpen);
            // 中途被编辑器打断就不记时间戳，下一小时再来。
            if (completed) Housekeeping.MarkRun();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Housekeeping", ex);
        }
        finally
        {
            Monitor.Exit(Gate);
        }
    }
}
