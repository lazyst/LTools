using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 面板里的「粘贴 / 粘贴到」菜单项：超级面板与设置 → 场景页共用这一份。
/// </summary>
/// <remarks>
/// <para>
/// 剪贴板（<see cref="ActionClipboard"/>）为空时**一项都不加**——菜单是每次现建的，
/// 不留灰掉的「粘贴」，否则每个分组菜单里都挂着一行永远点不动的项。
/// </para>
/// <para>
/// 「粘贴到」是两级菜单（<b>区域 › 场景 › 分组</b>，上下文子场景再嵌一层），
/// 跨场景粘贴不用先切过去；两边都走 <see cref="MenuBuild.Submenu"/>（内部仍是
/// <see cref="MenuFx"/> 的预测锥），与其它菜单同一套手感。
/// </para>
/// </remarks>
internal static class PanelPasteMenu
{
    /// <summary>
    /// 把「粘贴」与「粘贴到」追加到菜单末尾。
    /// </summary>
    /// <param name="menu">目标菜单（分组菜单 / 空白处菜单 / 磁贴菜单都可以）。</param>
    /// <param name="current">「粘贴」直接落进去的分组；null = 这一处没有「当前分组」，第一项置灰。</param>
    /// <param name="paste">真正去粘的回调：参数是目标分组与插入位置（-1 = 末尾）。</param>
    /// <param name="index">插到目标分组的第几颗前面（磁贴菜单传「这一颗之后」）；-1 = 末尾。</param>
    /// <returns>是否加过菜单项（剪贴板为空返回 false）。</returns>
    public static bool Append(ItemsControl menu, PanelGroupDto? current, Action<PanelGroupDto, int> paste,
        int index = -1)
    {
        if (!ActionClipboard.Has) return false;
        var entry = ActionClipboard.Entry!;

        var here = MenuBuild.Item(entry.PasteLabel, current != null ? () => paste(current, index) : null,
            icon: "paste",
            enabled: current != null,
            tooltip: current != null
                ? $"粘到「{current.Name}」"
                : "这里没有可粘的分组，用下面的「粘贴到」选一个");
        menu.Items.Add(here);

        var root = MenuBuild.Submenu(menu, "粘贴到", "move");
        // 目标层级复用 PanelGroupTargets（与分组「移动 / 合并」菜单同一份遍历顺序）。
        IReadOnlyList<PanelAreaTargets> areas = PanelGroupTargets.Areas();
        foreach (PanelAreaTargets area in areas)
        {
            if (area.Key == "global")
                AddArea(root, "全局", area.Scenes, paste);
            else if (area.Key == "context")
                AddArea(root, "上下文", area.Scenes, paste);
            else if (area.Scenes.Count > 0 && area.Scenes[0].Groups.Count > 0)
            {
                var common = MenuBuild.Submenu(root, "上下文 · 通用", "folder");
                foreach (var group in area.Scenes[0].Groups) AddGroup(common, group, "通用", paste);
            }
        }

        // 一个分组都没有（全新配置、场景被清空）：别留一个点开是空的「粘贴到」
        if (root.Items.Count == 0) menu.Items.Remove(root);
        return true;
    }

    /// <summary>一个区域（全局 / 上下文）的分支；没有可粘的场景时整支抽掉。</summary>
    private static void AddArea(ItemsControl parent, string header, IReadOnlyList<PanelSceneTarget> scenes,
        Action<PanelGroupDto, int> paste)
    {
        var area = MenuBuild.Submenu(parent, header, "folder");
        foreach (PanelSceneTarget scene in scenes.Where(s => s.Depth == 0))
            AddScene(area, scene, scenes, paste);
        if (area.Items.Count == 0) parent.Items.Remove(area);
    }

    /// <summary>一个场景的分支：自己的分组 + 它的窗口子场景（照面板设置页的场景树）。</summary>
    private static void AddScene(ItemsControl parent, PanelSceneTarget target, IReadOnlyList<PanelSceneTarget> all,
        Action<PanelGroupDto, int> paste)
    {
        List<PanelSceneTarget> children = all
            .Where(s => s.Depth > target.Depth && s.Scene?.ParentId == target.Scene?.Id)
            .ToList();
        if (target.Groups.Count == 0 && children.Count == 0) return;

        var node = MenuBuild.Submenu(parent, target.SceneName, "folder");
        foreach (var group in target.Groups) AddGroup(node, group, target.SceneName, paste);
        foreach (var child in children) AddScene(node, child, all, paste);
    }

    private static void AddGroup(ItemsControl parent, PanelGroupDto group, string sceneName,
        Action<PanelGroupDto, int> paste)
    {
        var item = MenuBuild.Item(string.IsNullOrWhiteSpace(group.Name) ? "开始" : group.Name,
            () => paste(group, -1), icon: "folder", tooltip: $"{sceneName} · {group.Name}");
        parent.Items.Add(item);
    }
}
