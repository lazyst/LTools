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
/// 一个分组在窗口坐标系里的落点几何（已裁到所在滚动视口）：
/// <see cref="Grid"/> 为磁贴网格矩形（空分组没有高度时为空矩形）、<see cref="Block"/> 为分组块（标题 + 网格）、
/// <see cref="Zone"/> 为该区滚动容器视口（落在视口空白处时按纵向最近的 <see cref="Block"/> 归组）。
/// </summary>
internal readonly record struct PanelDropCandidate(Rect Grid, Rect Block, Rect Zone);

/// <summary>
/// 超级面板跨区域拖磁贴的纯逻辑：场景标签落点解析、自动滚动容器选择、分组落点命中。
/// 不碰可视树，<c>--selftest</c> 直接断言。
/// </summary>
internal static class PanelDragTargets
{
    public const string CommonKey = "common";

    /// <summary>
    /// 指针落在哪个分组网格上：
    /// 1) 先认磁贴网格（含空分组插入占位后扩出的网格）；
    /// 2) 再认分组块（标题 / 上下内边距，空分组点标题即可命中）；
    /// 3) 最后在所属区滚动视口内按纵向最近的 <see cref="PanelDropCandidate.Block"/> 归属
    ///    （少磁贴 / 空分组下方的大片空白也能落到该区最后一个分组）。
    /// 不在任何区视口（标签条 / 分隔条 / 面板外）返回 -1。
    /// </summary>
    public static int PickDropGroup(Point pointer, IReadOnlyList<PanelDropCandidate> candidates)
    {
        if (candidates == null || candidates.Count == 0) return -1;

        for (int i = 0; i < candidates.Count; i++)
            if (!candidates[i].Grid.IsEmpty && candidates[i].Grid.Contains(pointer)) return i;

        for (int i = 0; i < candidates.Count; i++)
            if (!candidates[i].Block.IsEmpty && candidates[i].Block.Contains(pointer)) return i;

        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            PanelDropCandidate candidate = candidates[i];
            if (candidate.Zone.IsEmpty || !candidate.Zone.Contains(pointer)) continue;
            if (candidate.Block.IsEmpty) continue;

            double distance = pointer.Y < candidate.Block.Top
                ? candidate.Block.Top - pointer.Y
                : pointer.Y > candidate.Block.Bottom
                    ? pointer.Y - candidate.Block.Bottom
                    : 0;
            if (distance < bestDist)
            {
                bestDist = distance;
                best = i;
            }
        }
        return best;
    }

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
