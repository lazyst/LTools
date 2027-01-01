using System;
using System.Windows;
using System.Windows.Controls;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 右键菜单项的统一构造器：标题 / 点击 / 图标 / 危险样式 / 禁用 / 快捷键 / 提示文案只写一份。
/// </summary>
/// <remarks>
/// 危险项一律显式传 <c>danger: true</c>，别再按 Header 是否以「删除」开头去猜；
/// 子菜单父项统一走 <see cref="MenuFx"/>（点一下展开 + 260ms 悬停 + 预测锥），这里只补图标。
/// 输入框的编辑菜单（<see cref="EditContextMenu"/>）也用这一份。
/// </remarks>
internal static class MenuBuild
{
    /// <summary>建一个菜单项但先不挂到容器（调用方按条件自己决定加不加）。</summary>
    public static MenuItem Item(string header, Action? click = null, string? icon = null, bool danger = false,
        bool enabled = true, string? gesture = null, string? tooltip = null)
    {
        var mi = new MenuItem
        {
            Header = header,
            IsEnabled = enabled,
        };
        if (!string.IsNullOrEmpty(gesture)) mi.InputGestureText = gesture;
        if (tooltip != null) mi.ToolTip = tooltip;
        if (!string.IsNullOrWhiteSpace(icon)) MenuIcons.Apply(mi, icon);
        if (danger) MarkDanger(mi);
        if (click != null) mi.Click += (_, _) => click();
        return mi;
    }

    /// <summary>建一个菜单项并追加到容器末尾。</summary>
    public static MenuItem Add(ItemsControl menu, string header, Action? click = null, string? icon = null,
        bool danger = false, bool enabled = true, string? gesture = null, string? tooltip = null)
    {
        MenuItem mi = Item(header, click, icon, danger, enabled, gesture, tooltip);
        menu.Items.Add(mi);
        return mi;
    }

    /// <summary>建一个可勾选菜单项（不挂容器）。未勾选留空、已勾选显示 ✓；勾选态优先于图标。</summary>
    public static MenuItem CheckItem(string header, bool isChecked, Action? click = null, string? icon = null,
        bool enabled = true, string? gesture = null, string? tooltip = null)
    {
        MenuItem mi = Item(header, click, icon, danger: false, enabled: enabled, gesture: gesture, tooltip: tooltip);
        mi.IsCheckable = true;
        mi.IsChecked = isChecked;
        return mi;
    }

    /// <summary>建一个可勾选菜单项并追加到容器末尾。</summary>
    public static MenuItem AddCheck(ItemsControl menu, string header, bool isChecked, Action? click = null,
        string? icon = null, bool enabled = true, string? gesture = null, string? tooltip = null)
    {
        MenuItem mi = CheckItem(header, isChecked, click, icon, enabled, gesture, tooltip);
        menu.Items.Add(mi);
        return mi;
    }

    /// <summary>建一个带子菜单的父项并追加到容器末尾（点击立即展开 + 悬停 260ms + 预测锥）。</summary>
    public static MenuItem Submenu(ItemsControl menu, string header, string? icon = null, string? tooltip = null)
    {
        MenuItem mi = MenuFx.Submenu(menu, header);
        if (!string.IsNullOrWhiteSpace(icon)) MenuIcons.Apply(mi, icon);
        if (tooltip != null) mi.ToolTip = tooltip;
        return mi;
    }

    /// <summary>建一个带子菜单的父项但先不挂容器（调用方可能因空菜单把它抽掉）。</summary>
    public static MenuItem CreateSubmenu(string header, string? icon = null, string? tooltip = null)
    {
        MenuItem mi = MenuFx.Create(header);
        if (!string.IsNullOrWhiteSpace(icon)) MenuIcons.Apply(mi, icon);
        if (tooltip != null) mi.ToolTip = tooltip;
        return mi;
    }

    /// <summary>建一个可点击的子菜单父项并追加到容器末尾（悬停/点箭头展开，点头部触发 <paramref name="activate"/>）。</summary>
    public static MenuItem ActionableSubmenu(ItemsControl menu, string header, string? icon, string? tooltip,
        Action activate)
    {
        MenuItem mi = CreateActionableSubmenu(header, icon, tooltip, activate);
        menu.Items.Add(mi);
        return mi;
    }

    /// <summary>建一个可点击的子菜单父项但先不挂容器（调用方可能按条件再挂）。</summary>
    public static MenuItem CreateActionableSubmenu(string header, string? icon, string? tooltip, Action activate)
    {
        MenuItem mi = MenuFx.CreateActionable(header, activate);
        if (!string.IsNullOrWhiteSpace(icon)) MenuIcons.Apply(mi, icon);
        if (tooltip != null) mi.ToolTip = tooltip;
        return mi;
    }

    public static Separator Separator(ItemsControl menu)
    {
        var sep = new Separator();
        menu.Items.Add(sep);
        return sep;
    }

    /// <summary>给现成菜单项套危险样式（红字，底仍是普通 hover）。</summary>
    public static void MarkDanger(MenuItem item)
    {
        if (Application.Current?.TryFindResource("MenuItemDanger") is Style style)
        {
            item.Style = style;
            return;
        }
        item.SetResourceReference(FrameworkElement.StyleProperty, "MenuItemDanger");
    }
}
