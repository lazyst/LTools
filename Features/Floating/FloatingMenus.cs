using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features.Builtin;
using LTools.Features.Panel;
using LTools.Views;
using LTools.Views.Controls;

namespace LTools.Features.Floating;

/// <summary>悬浮项的右键菜单（运行 / 编辑 / 锁定 / 大小 / 方向 / 透明度 / 拆分 / 关闭）。</summary>
/// <remarks>
/// <para>
/// 菜单只在右键那一刻现建（<see cref="FloatWindow"/> 每次右键都调用 <see cref="Build"/>），
/// 所以勾选状态永远和当前状态一致，不需要额外的刷新逻辑。
/// </para>
/// <para>
/// **带子菜单的项必须能点开**：WPF 的 <see cref="MenuItem"/> 默认只在悬停时展开子菜单，
/// 点一下没有任何反应——用户会以为「菜单点不动」。所以所有父项都走 <see cref="MenuFx.Submenu"/>，
/// 挂上 <c>Click → IsSubmenuOpen = true</c>。
/// </para>
/// </remarks>
internal static class FloatingMenus
{
    private static readonly double[] Sizes = { 36, 44, 52, 64 };
    private static readonly double[] Opacities = { 1.0, 0.8, 0.6 };

    public static ContextMenu Build(FloatingItemDto item)
    {
        var menu = new ContextMenu();
        bool group = item.Members.Count > 1;

        if (group)
        {
            Add(menu, $"悬浮分组「{(string.IsNullOrWhiteSpace(item.Name) ? "未命名" : item.Name)}」· {item.Members.Count} 个动作", null, "float");
            var run = MenuBuild.Submenu(menu, "运行", "play");
            foreach (var member in item.Members)
                AddItem(run, BindingRef.Describe(member.ActionId), () => Run(member.ActionId), "combo");
        }
        else
        {
            string name = BindingRef.Describe(item.Members[0].ActionId);
            Add(menu, $"运行「{name}」", () => Run(item.Members[0].ActionId), "play");
            AppendScriptMenu(menu, item.Members[0].ActionId);
        }

        // 内置功能不是动作：只给「参数…」，不给「编辑动作」
        var actionMembers = item.Members
            .Where(m => !BindingRef.IsFeature(m.ActionId))
            .ToList();
        if (actionMembers.Count > 0)
        {
            var edit = MenuBuild.Submenu(menu, "编辑动作…", "edit");
            foreach (var member in actionMembers)
                AddItem(edit, BindingRef.Name(member.ActionId), () => EditAction(member.ActionId), "edit");
        }

        var paramMembers = item.Members
            .Where(m => FeatureCatalog.Find(FeatureRef.IdOf(m.ActionId)) is { HasParams: true })
            .ToList();
        if (paramMembers.Count > 0)
        {
            var param = MenuBuild.Submenu(menu, "功能参数…", "settings");
            foreach (var member in paramMembers)
            {
                string id = member.ActionId;
                AddItem(param, BindingRef.Describe(id), () => EditFeatureParams(item, id), "settings");
            }
        }

        menu.Items.Add(new Separator());

        var locked = MenuBuild.CheckItem("锁定位置", item.PositionLocked,
            tooltip: "锁定后拖不动，避免误触", icon: "pin");
        locked.Click += (_, _) =>
        {
            item.PositionLocked = !item.PositionLocked;
            AppLog.Info("Floating", $"锁定位置 = {item.PositionLocked}（{item.Id}）");
        };
        menu.Items.Add(locked);

        var size = MenuBuild.Submenu(menu, "按钮大小", "window");
        foreach (double value in Sizes)
        {
            double v = value;
            var mi = AddItem(size, $"{v:0} px", () => SetSize(item, v));
            mi.IsCheckable = true;
            mi.IsChecked = Math.Abs(item.Size - v) < 0.5;
        }

        var opacity = MenuBuild.Submenu(menu, "不透明度", "star");
        foreach (double value in Opacities)
        {
            double v = value;
            var mi = AddItem(opacity, $"{v * 100:0}%", () => SetOpacity(item, v));
            mi.IsCheckable = true;
            mi.IsChecked = Math.Abs(item.Opacity - v) < 0.02;
        }

        if (group)
        {
            // 方向只对分组有意义（单个按钮横竖一样）
            var direction = MenuBuild.Submenu(menu, "方向", "move");
            var horizontal = AddItem(direction, "横向一排", () => SetVertical(item, false));
            horizontal.IsCheckable = true;
            horizontal.IsChecked = !item.Vertical;
            var vertical = AddItem(direction, "竖向一列", () => SetVertical(item, true));
            vertical.IsCheckable = true;
            vertical.IsChecked = item.Vertical;
        }

        menu.Items.Add(new Separator());

        if (group)
        {
            // 「该动作」= 子菜单里挑一个；「全部」= 一次全拆成独立项
            var one = MenuBuild.Submenu(menu, "拆分为独立悬浮（该动作）", "float");
            foreach (var member in item.Members)
            {
                string id = member.ActionId;
                string name = BindingRef.Name(id);
                AddItem(one, name, () => SplitOne(item, id, name), "float");
            }

            Add(menu, "拆分为独立悬浮（全部）", () => SplitAll(item), "float");
            Add(menu, "关闭此分组", () => FloatingManager.Close(item.Id), "close");
        }
        else
        {
            Add(menu, "关闭悬浮", () => FloatingManager.Close(item.Id), "close");
        }

        Add(menu, "关闭全部悬浮", FloatingManager.CloseAll, "close");
        return menu;
    }

    private static void Add(ContextMenu menu, string header, Action? onClick, string? icon = null,
        bool danger = false)
    {
        var mi = MenuBuild.Item(header, onClick, icon, danger, enabled: onClick != null);
        menu.Items.Add(mi);
    }

    private static MenuItem AddItem(ItemsControl parent, string header, Action onClick, string? icon = null)
    {
        var mi = MenuBuild.Item(header, onClick, icon);
        parent.Items.Add(mi);
        return mi;
    }

    private static void Run(string actionId)
    {
        if (!BindingRef.Exists(actionId))
        {
            ToastService.Show("动作 / 功能不存在：" + actionId);
            FloatingManager.RefreshAll();
            return;
        }
        AppLog.Info("Floating", $"菜单运行：{BindingRef.Describe(actionId)}");
        ActionExecutor.RunRef(actionId, 0, 0, RunSource.Floating);
    }

    /// <summary>脚本动作的 <c>[ActionMenu]</c> 方法：标题里的 <c>/</c> 生成子菜单，点击只跑那个方法。</summary>
    private static void AppendScriptMenu(ContextMenu menu, string actionId)
    {
        IReadOnlyList<ScriptMenu> items = ScriptMenus.Of(ActionRegistry.FindById(actionId));
        if (items.Count == 0) return;

        foreach (ScriptMenuNode node in ScriptMenus.BuildTree(items))
            menu.Items.Add(BuildScriptItem(node, actionId));
        menu.Items.Add(new Separator());
    }

    private static MenuItem BuildScriptItem(ScriptMenuNode node, string actionId)
    {
        var item = new MenuItem
        {
            Header = node.Title,
            ToolTip = string.IsNullOrWhiteSpace(node.Item?.Description) ? null : node.Item.Description,
        };
        MenuIcons.Apply(item, node.Item?.Icon);

        foreach (ScriptMenuNode child in node.Children)
            item.Items.Add(BuildScriptItem(child, actionId));

        if (node.Item != null)
        {
            string method = node.Item.Method;
            item.Click += (_, _) => RunEntry(actionId, method);
        }
        else if (item.Items.Count > 0)
        {
            item.Click += (_, _) => item.IsSubmenuOpen = true;
        }

        return item;
    }

    private static void RunEntry(string actionId, string method)
    {
        if (!BindingRef.Exists(actionId))
        {
            ToastService.Show("动作 / 功能不存在：" + actionId);
            FloatingManager.RefreshAll();
            return;
        }
        AppLog.Info("Floating", $"菜单运行：{BindingRef.Describe(actionId)} · {method}");
        ActionExecutor.RunRef(actionId, 0, 0, RunSource.Floating, method);
    }

    private static void EditAction(string actionId)
    {
        PanelActionOps.Edit(null, actionId, FloatingManager.RefreshAll);
    }

    /// <summary>改悬浮按钮上这一处引用的参数（同一个功能可以在别处用别的参数）。</summary>
    private static void EditFeatureParams(FloatingItemDto item, string reference)
    {
        string? updated = FeatureParamsDialog.Show(null, reference);
        if (string.IsNullOrEmpty(updated) || updated == reference) return;

        foreach (var member in item.Members)
        {
            if (member.ActionId == reference) member.ActionId = updated;
        }
        FloatingLibrary.NotifyChanged();
        FloatingManager.RefreshItem(item.Id);
    }

    private static void SetSize(FloatingItemDto item, double size)
    {
        item.Size = Math.Clamp(size, 28, 96);
        FloatingManager.RefreshItem(item.Id);
    }

    private static void SetOpacity(FloatingItemDto item, double opacity)
    {
        item.Opacity = Math.Clamp(opacity, 0.3, 1);
        FloatingManager.RefreshItem(item.Id);
    }

    private static void SetVertical(FloatingItemDto item, bool vertical)
    {
        if (item.Vertical == vertical) return;
        item.Vertical = vertical;
        FloatingManager.RefreshItem(item.Id);
    }

    /// <summary>拆出指定动作（分组只剩一个成员时自动退化成单个悬浮项）。</summary>
    private static void SplitOne(FloatingItemDto item, string actionId, string name)
    {
        var single = FloatingLibrary.SplitMember(item.Id, actionId);
        if (single == null) return;

        FloatingManager.RefreshItem(item.Id);
        FloatingManager.RefreshItem(single.Id);
    }

    /// <summary>整组拆成独立悬浮项（成员按分组方向依次排开）。</summary>
    private static void SplitAll(FloatingItemDto item)
    {
        var singles = FloatingLibrary.Split(item.Id);
        if (singles.Count == 0) return;

        FloatingManager.Close(item.Id);
        foreach (var single in singles) FloatingManager.RefreshItem(single.Id);
    }
}
