using System;
using System.Collections.Generic;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 面板磁贴右键菜单的「复制」级联菜单：原子复制（放剪贴板）+ 直接复制到目标分组 + 复制名称 / Id。
/// </summary>
/// <remarks>
/// <para>
/// 「粘贴」不放进这个级联，由 <see cref="PanelPasteMenu"/> 作为顶级项单独显示。
/// 「复制引用到 / 复制副本到」在点击目标分组时立即完成，不再需要先复制；目标层级与分组移动 / 合并共用
/// <see cref="PanelGroupTargets.Areas"/>，按「区域 › 场景 · 分组」列出。
/// </para>
/// <para>
/// 「复制名称 / 复制 Id」仍是写系统文本剪贴板；动作与内置功能共用同一份菜单构造。
/// </para>
/// </remarks>
internal static class PanelCopyMenu
{
    public const string CopyMenuHeader = "复制";
    public const string CopyReferenceHeader = "复制引用";
    public const string CopyCopyHeader = "复制为副本";
    public const string CopyReferenceToHeader = "复制引用到";
    public const string CopyCopyToHeader = "复制副本到";
    public const string CopyNameHeader = "复制名称";
    public const string CopyIdHeader = "复制 Id";

    /// <summary>
    /// 给动作磁贴追加「复制」级联菜单：复制引用 / 复制为副本 / 复制引用到 / 复制副本到 / 复制名称 / 复制 Id。
    /// 直接复制回调由调用方负责在菜单收起后执行。
    /// </summary>
    public static MenuItem AppendAction(ItemsControl menu, string actionId, string? actionName, bool canCopy,
        Action<PanelGroupDto> copyReferenceTo, Action<PanelGroupDto>? copyCopyTo)
    {
        MenuItem root = MenuBuild.CreateSubmenu(CopyMenuHeader, "copy");
        root.Items.Add(MenuBuild.Item(CopyReferenceHeader, () => PanelActionOps.CopyReference(actionId), icon: "copy"));
        if (canCopy)
            root.Items.Add(MenuBuild.Item(CopyCopyHeader, () => PanelActionOps.CopyCopy(actionId), icon: "copy"));

        var direct = new List<MenuItem>();
        MenuItem? referenceTo = BuildTargets(CopyReferenceToHeader, copyReferenceTo);
        if (referenceTo != null) direct.Add(referenceTo);
        if (canCopy && copyCopyTo != null)
        {
            MenuItem? copyTo = BuildTargets(CopyCopyToHeader, copyCopyTo);
            if (copyTo != null) direct.Add(copyTo);
        }
        if (direct.Count > 0)
        {
            root.Items.Add(new Separator());
            foreach (MenuItem item in direct) root.Items.Add(item);
        }

        root.Items.Add(new Separator());
        root.Items.Add(MenuBuild.Item(CopyNameHeader,
            () => ClipboardCopy.Text(actionName ?? actionId, "PanelCopyMenu.CopyName"), icon: "copy"));
        root.Items.Add(MenuBuild.Item(CopyIdHeader,
            () => ClipboardCopy.Text(actionId, "PanelCopyMenu.CopyId"), icon: "copy"));
        menu.Items.Add(root);
        return root;
    }

    /// <summary>给内置功能磁贴追加「复制」级联菜单：复制引用 / 复制引用到（内置功能没有副本）。</summary>
    public static MenuItem AppendFeature(ItemsControl menu, string reference, Action<PanelGroupDto> copyReferenceTo)
    {
        MenuItem root = MenuBuild.CreateSubmenu(CopyMenuHeader, "copy");
        root.Items.Add(MenuBuild.Item(CopyReferenceHeader, () => PanelActionOps.CopyReference(reference), icon: "copy"));
        MenuItem? referenceTo = BuildTargets(CopyReferenceToHeader, copyReferenceTo);
        if (referenceTo != null)
        {
            root.Items.Add(new Separator());
            root.Items.Add(referenceTo);
        }
        menu.Items.Add(root);
        return root;
    }

    /// <summary>目标分组子菜单：区域标题（禁用）下面列「场景 · 分组」，点一下即复制到该分组。</summary>
    private static MenuItem? BuildTargets(string header, Action<PanelGroupDto> copyTo)
    {
        var root = MenuBuild.CreateSubmenu(header, "copy");
        foreach (PanelAreaTargets area in PanelGroupTargets.Areas())
        {
            var targets = new List<PanelGroupTarget>();
            foreach (PanelSceneTarget scene in area.Scenes)
                foreach (PanelGroupDto group in scene.Groups)
                    targets.Add(new PanelGroupTarget(scene, group));
            if (targets.Count == 0) continue;

            string areaIcon = area.Key switch
            {
                "global" => "globe",
                "context" => "window",
                _ => "folder",
            };
            var heading = MenuBuild.Item(area.Title, enabled: false, icon: areaIcon);
            heading.Tag = "TargetSection";
            root.Items.Add(heading);

            foreach (PanelGroupTarget target in targets)
            {
                PanelGroupDto destination = target.Group;
                string groupName = PanelLibrary.DisplayGroupName(destination);
                string label = $"{target.Scene.PathName} · {groupName}";
                root.Items.Add(MenuBuild.Item(label, () => copyTo(destination), icon: "folder",
                    tooltip: $"{area.Title} · {target.Scene.PathName} · {groupName}"));
            }
        }

        return root.Items.Count > 0 ? root : null;
    }
}
