using System;
using System.Collections.Generic;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.ActionGroups;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 动作组相关子菜单的唯一构造器：管理页、超级面板与设置·面板管理共用同一份文案与顺序。
/// 无动作组 / 无可用目标时整项不挂进菜单。
/// </summary>
internal static class ActionGroupTargetMenu
{
    public const string AddToSceneHeader = "添加动作组到场景";
    public const string AddToCommonHeader = "添加动作组到通用";
    public const string PickForGroupHeader = "从动作组添加";
    public const string MergeIntoGroupHeader = "合并到场景分组";
    public const string AddToSceneTooltip = "把动作组里的动作按顺序加到目标场景：没有同名分组就新建，已有同名分组就并入末尾（重复引用跳过）";
    public const string PickForGroupTooltip = "把动作组里的动作按顺序追加到本分组末尾（重复引用跳过，动作组保持不变）";
    public const string MergeIntoGroupTooltip = "把动作组里的动作按顺序追加到目标分组末尾（重复引用跳过，动作组保持不变）";

    private static string Label(ActionGroupDto group) =>
        $"{ActionGroupRules.NormalizeName(group.Name)}（{ActionGroupRules.DedupeIds(group.ActionIds).Count}）";

    private static List<ActionGroupDto> LoadGroups()
    {
        try { return ActionGroupOps.Load().Groups; }
        catch { return new List<ActionGroupDto>(); }
    }

    public static bool AppendAddToScene(ItemsControl menu, string header, Action<string> invoke)
    {
        List<ActionGroupDto> groups = LoadGroups();
        if (groups.Count == 0) return false;
        MenuItem root = MenuBuild.CreateSubmenu(header, "folder", AddToSceneTooltip);
        foreach (ActionGroupDto group in groups)
        {
            string id = group.Id;
            root.Items.Add(MenuBuild.Item(Label(group), () => invoke(id)));
        }
        if (root.Items.Count == 0) return false;
        menu.Items.Add(root);
        return true;
    }

    public static bool AppendPickForThisGroup(ItemsControl menu, Action<string> invoke)
    {
        List<ActionGroupDto> groups = LoadGroups();
        if (groups.Count == 0) return false;
        MenuItem root = MenuBuild.CreateSubmenu(PickForGroupHeader, "folder", PickForGroupTooltip);
        foreach (ActionGroupDto group in groups)
        {
            string id = group.Id;
            root.Items.Add(MenuBuild.Item(Label(group), () => invoke(id)));
        }
        if (root.Items.Count == 0) return false;
        menu.Items.Add(root);
        return true;
    }

    public static bool AppendMergeIntoPanelGroups(ItemsControl menu, Action<string> invoke)
    {
        MenuItem root = MenuBuild.CreateSubmenu(MergeIntoGroupHeader, "merge", MergeIntoGroupTooltip);
        foreach (PanelAreaTargets area in PanelGroupTargets.Areas())
        {
            var targets = new List<PanelGroupTarget>();
            foreach (PanelSceneTarget scene in area.Scenes)
                foreach (PanelGroupDto group in scene.Groups)
                    targets.Add(new PanelGroupTarget(scene, group));
            if (targets.Count == 0) continue;
            AddSectionHeading(root, area);
            foreach (PanelGroupTarget target in targets)
            {
                string targetId = target.Group.Id;
                string groupName = PanelLibrary.DisplayGroupName(target.Group);
                string label = $"{target.Scene.PathName} · {groupName}";
                root.Items.Add(MenuBuild.Item(label, () => invoke(targetId), icon: "folder",
                    tooltip: $"{area.Title} · {target.Scene.PathName} · {groupName}"));
            }
        }
        if (root.Items.Count == 0) return false;
        menu.Items.Add(root);
        return true;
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
