using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>面板场景标签直接落点的判定结果（是否源场景 no-op，以及落到目标场景第一组）。</summary>
internal readonly record struct SceneLabelDropResult(bool IsSourceScene, PanelGroupDto? TargetGroup)
{
    public bool HasTarget => TargetGroup != null;
}

/// <summary>
/// 磁贴拖动松手时指针是否正落在场景标签 / 场景行上（OnTarget=true 时即使分组为 null 也按取消 / no-op，
/// 不再落到旧占位槽位）。
/// </summary>
internal readonly record struct SceneDropTargetResult(bool OnTarget, PanelGroupDto? Group)
{
    public static readonly SceneDropTargetResult None = new(false, null);

    public static SceneDropTargetResult To(PanelGroupDto? group) => new(true, group);
}

/// <summary>
/// 超级面板跨区域拖磁贴的纯逻辑：场景标签落点解析、自动滚动容器选择。
/// 不碰可视树，<c>--selftest</c> 直接断言。
/// </summary>
internal static class PanelDragTargets
{
    public const string CommonKey = "common";

    /// <summary>
    /// 指针落在某个场景标签上时的落点：
    /// 同区源场景标签（含上下文「通用」）no-op；同区其它标签 / 另一区任意标签（含激活标签、通用）落到该场景第一组；
    /// 找不到场景 / 场景停用 / 场景没有分组时无目标。
    /// </summary>
    public static SceneLabelDropResult ResolveSceneLabelDrop(
        bool sourceGlobal,
        string? sourceSceneKey,
        bool tabGlobal,
        string? tabKey,
        IReadOnlyList<PanelSceneDto> globalScenes,
        IReadOnlyList<PanelSceneDto> contextScenes,
        IReadOnlyList<PanelGroupDto> commonGroups)
    {
        if (string.IsNullOrEmpty(tabKey)) return default;

        string sourceKey = sourceSceneKey ?? (sourceGlobal ? "" : CommonKey);
        if (tabGlobal == sourceGlobal && string.Equals(tabKey, sourceKey, StringComparison.Ordinal))
            return new SceneLabelDropResult(true, null);

        if (tabGlobal)
        {
            string key = tabKey;
            PanelSceneDto? scene = globalScenes.FirstOrDefault(s => string.Equals(s.Id, key, StringComparison.Ordinal));
            return new SceneLabelDropResult(false, scene?.Groups?.FirstOrDefault());
        }

        if (string.Equals(tabKey, CommonKey, StringComparison.Ordinal))
            return new SceneLabelDropResult(false, commonGroups.FirstOrDefault());

        PanelSceneDto? context = contextScenes.FirstOrDefault(s =>
            s.Enabled && string.Equals(s.Id, tabKey, StringComparison.Ordinal));
        return new SceneLabelDropResult(false, context?.Groups?.FirstOrDefault());
    }

    /// <summary>
    /// 拖拽中的滚动容器选择：指针在容器内部优先选它；否则在上下 <see cref="DragScrollMath.EdgeZone"/> 边缘区里取纵向最近的一个。
    /// 横向不在容器范围内返回 -1。
    /// </summary>
    public static int PickAutoScrollHost(Point pointer, IReadOnlyList<Rect> hosts, double edgeZone = DragScrollMath.EdgeZone)
    {
        if (hosts == null || hosts.Count == 0) return -1;

        for (int i = 0; i < hosts.Count; i++)
        {
            Rect rect = hosts[i];
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            if (rect.Contains(pointer)) return i;
        }

        int best = -1;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < hosts.Count; i++)
        {
            Rect rect = hosts[i];
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            if (pointer.X < rect.Left || pointer.X > rect.Right) continue;
            if (pointer.Y < rect.Top - edgeZone || pointer.Y > rect.Bottom + edgeZone) continue;

            double distance = pointer.Y < rect.Top
                ? rect.Top - pointer.Y
                : pointer.Y > rect.Bottom
                    ? pointer.Y - rect.Bottom
                    : 0;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }
        return best;
    }
}
