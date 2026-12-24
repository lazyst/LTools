using System;
using System.Collections.Generic;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 分组菜单的「移动到场景 ▸ / 合并到分组 ▸ / 合并到场景 ▸」：超级面板与设置·面板管理共用这一份。
/// </summary>
/// <remarks>
/// 三个子菜单都跨区域枚举目标（全局场景 / 上下文场景 / 通用），按区域放分组标题；
/// 子菜单沿用主题里的 <c>MaxHeight=520</c> 滚动，长列表不会伸出屏幕。目标排除源自身
/// （同一场景列表 / 同一个分组），数据层仍会再做一次 no-op 校验。
/// </remarks>
internal static class PanelGroupMoveMenu
{
    public const string MoveToSceneHeader = "移动到场景";
    public const string MergeIntoGroupHeader = "合并到分组";
    public const string MergeIntoSceneHeader = "合并到场景";

    /// <summary>
    /// 把三项分组转移入口追加到 <paramref name="menu"/>；一个可用目标都没有时整项抽掉，返回是否加过。
    /// 回调由调用方负责延后到菜单关闭之后（超级面板 <c>InvokeAfterMenuClosed</c> / 设置页 <c>Dispatcher.InvokeAsync</c>）。
    /// </summary>
    public static bool Append(ItemsControl menu, PanelGroupDto source, List<PanelGroupDto> sourceGroups,
        Action<PanelSceneTarget> moveToScene,
        Action<PanelGroupTarget> mergeIntoGroup,
        Action<PanelSceneTarget> mergeIntoScene)
    {
        IReadOnlyList<PanelAreaTargets> areas = PanelGroupTargets.Areas();
        bool any = false;

        MenuItem? moveRoot = BuildSceneSubmenu(areas, sourceGroups, MoveToSceneHeader, "move",
            "把整个分组移到目标场景 / 通用的末尾（保留分组 Id、名称与动作顺序）", moveToScene);
        if (moveRoot != null)
        {
            menu.Items.Add(moveRoot);
            any = true;
        }

        MenuItem? mergeGroupRoot = BuildMergeGroupSubmenu(areas, source, MergeIntoGroupHeader, "merge",
            "把源分组的动作按顺序并入目标分组末尾（重复引用跳过），源分组将被移除", mergeIntoGroup);
        if (mergeGroupRoot != null)
        {
            menu.Items.Add(mergeGroupRoot);
            any = true;
        }

        MenuItem? mergeSceneRoot = BuildSceneSubmenu(areas, sourceGroups, MergeIntoSceneHeader, "merge",
            "把源分组的动作按顺序并入目标场景第一个分组末尾（重复引用跳过），源分组将被移除", mergeIntoScene);
        if (mergeSceneRoot != null)
        {
            menu.Items.Add(mergeSceneRoot);
            any = true;
        }

        return any;
    }

    private static MenuItem? BuildSceneSubmenu(IReadOnlyList<PanelAreaTargets> areas,
        List<PanelGroupDto> sourceGroups, string header, string icon, string tooltip,
        Action<PanelSceneTarget> invoke)
    {
        MenuItem root = MenuBuild.CreateSubmenu(header, icon, tooltip);
        foreach (PanelAreaTargets area in areas)
        {
            var targets = new List<PanelSceneTarget>();
            foreach (PanelSceneTarget target in area.Scenes)
            {
                if (ReferenceEquals(target.Groups, sourceGroups)) continue;
                targets.Add(target);
            }
            if (targets.Count == 0) continue;

            AddSectionHeading(root, area);
            foreach (PanelSceneTarget target in targets)
            {
                PanelSceneTarget captured = target;
                string label = target.PathName;
                MenuItem item = MenuBuild.Item(label, () => invoke(captured), icon: "folder",
                    tooltip: $"{area.Title} · {target.PathName}");
                root.Items.Add(item);
            }
        }
        return root.Items.Count > 0 ? root : null;
    }

    private static MenuItem? BuildMergeGroupSubmenu(IReadOnlyList<PanelAreaTargets> areas,
        PanelGroupDto source, string header, string icon, string tooltip,
        Action<PanelGroupTarget> invoke)
    {
        MenuItem root = MenuBuild.CreateSubmenu(header, icon, tooltip);
        foreach (PanelAreaTargets area in areas)
        {
            var targets = new List<PanelGroupTarget>();
            foreach (PanelSceneTarget scene in area.Scenes)
            {
                foreach (PanelGroupDto group in scene.Groups)
                {
                    if (ReferenceEquals(group, source)) continue;
                    targets.Add(new PanelGroupTarget(scene, group));
                }
            }
            if (targets.Count == 0) continue;

            AddSectionHeading(root, area);
            foreach (PanelGroupTarget target in targets)
            {
                PanelGroupTarget captured = target;
                string groupName = PanelLibrary.DisplayGroupName(target.Group);
                string label = $"{target.Scene.PathName} · {groupName}";
                MenuItem item = MenuBuild.Item(label, () => invoke(captured), icon: "folder",
                    tooltip: $"{area.Title} · {target.Scene.PathName} · {groupName}");
                root.Items.Add(item);
            }
        }
        return root.Items.Count > 0 ? root : null;
    }

    private static void AddSectionHeading(ItemsControl root, PanelAreaTargets area)
    {
        string icon = area.Key switch
        {
            "global" => "globe",
            "context" => "window",
            _ => "folder",
        };
        MenuItem heading = MenuBuild.Item(area.Title, enabled: false, icon: icon);
        heading.Tag = "TargetSection";
        root.Items.Add(heading);
    }
}
