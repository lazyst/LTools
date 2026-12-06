using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.Storage;

/// <summary>
/// 动作库 / trash 的例行清理：删除动作留下的空壳目录、没人引用的素材、超过保留期的回收站。
/// </summary>
/// <remarks>
/// 启动时由 <c>ConfigStore.Initialize</c> 跑一次；长驻期间由宿主里的
/// <c>HousekeepingService</c> 每天最多跑一次（动作编辑器打开时顺延）。
/// </remarks>
internal static class Housekeeping
{
    /// <summary>上次成功跑完的时间戳文件名（<c>state/</c> 下）。</summary>
    public const string StampName = "housekeeping.txt";

    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>跑一遍。返回 false = 中途被 <paramref name="abort"/> 叫停，调用方别写时间戳。</summary>
    /// <param name="orphanMinAge">
    /// 小于这个年龄的图片不当孤儿：运行期刚生成的图可能还没被动作体引用，
    /// 编辑器 / AI 采纳刚放进去的图也可能还没落盘成 <c>action.json</c>。
    /// </param>
    public static bool Run(string anchorPath, IEnumerable<ActionDto> actions,
        TimeSpan orphanMinAge, Func<bool>? abort = null)
    {
        ActionStore.PruneTrash(anchorPath);
        if (abort?.Invoke() == true) return false;

        ActionStore.SweepEmptyActionDirs(anchorPath);
        if (abort?.Invoke() == true) return false;

        OrphanFiles.Collect(anchorPath, actions, orphanMinAge, abort);
        return abort?.Invoke() != true;
    }

    public static bool IsDue() => MaintenanceStamp.IsDue(StampName, Interval);

    public static void MarkRun() => MaintenanceStamp.Mark(StampName);
}
