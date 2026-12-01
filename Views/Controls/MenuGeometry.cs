using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using LTools.Features;
using LTools.Native;

namespace LTools.Views.Controls;

/// <summary>
/// 右键菜单的「点外关闭」要的两样东西：菜单的物理屏幕矩形，和「这一下到底给了菜单没有」。
/// </summary>
/// <remarks>
/// <para>
/// 面板 / 悬浮窗 / 贴图都不抢焦点，它们的菜单 popup **拿不到「窗口之外」的鼠标捕获**，
/// WPF 自己那套「点外部关闭」在这些窗口上永远不触发 —— 只能把状态发布给全局鼠标钩子，
/// 由钩子按坐标判（见 <c>Hooks/MouseHook.cs</c> 与 <see cref="HookMirror"/>）。
/// </para>
/// <para>
/// **子菜单是另一个 popup 窗口**：只查根菜单的话，点子项会被当成「点了菜单外面」，
/// 钩子先把菜单关掉，这一下点击就丢了（表现是「子菜单里的项点了没反应」）。
/// 所以这里的每个方法都把已展开的子菜单一起算进来。
/// </para>
/// <para>
/// **矩形不是真相**：菜单可能被别的窗口压住（最大化窗口、别的置顶窗口），那一下点击其实给了
/// 盖在上面的那扇窗，矩形却还说「在菜单里」——菜单就再也关不掉（用户报过：点 OpenChamber 关不掉
/// 贴图菜单）。能碰到 WPF 的一侧（宿主 / 本进程 UI 线程）用 <see cref="HoldsPoint"/>：先看矩形，
/// 再问 <c>WindowFromPoint</c> 点下面最上层的窗口是不是菜单自己。
/// </para>
/// <para>
/// 只能在 **UI 线程**调用（碰 WPF 对象）；钩子线程只读发布出去的不可变数组。
/// </para>
/// </remarks>
internal static class MenuGeometry
{
    /// <summary>
    /// 这一下点击是不是**真的**给了菜单：点在菜单窗口里，而且菜单就压在这个点上。
    /// </summary>
    /// <remarks>
    /// 菜单被别的窗口盖住时返回 false（这一下给了盖在上面的窗口，菜单该关）；
    /// 拿不到点下面的窗口时退回矩形判断——宁可判「在菜单里」也别把菜单误关掉。
    /// </remarks>
    public static bool HoldsPoint(ContextMenu? menu, int screenX, int screenY)
    {
        var popups = Popups(menu);
        if (popups.Count == 0) return false;

        IntPtr under = IntPtr.Zero;
        try { under = Win32.WindowFromPoint(new Win32.Point { X = screenX, Y = screenY }); }
        catch (Exception) { /* 拿不到就问矩形 */ }

        foreach (var popup in popups)
        {
            if (!popup.Rect.Contains(screenX, screenY)) continue;
            if (under == IntPtr.Zero || SameWindow(under, popup.Hwnd)) return true;
        }

        return false;
    }

    /// <summary>菜单（含已展开子菜单）的物理屏幕矩形；菜单没开就是空数组。</summary>
    public static HookMirror.Rect[] Rects(ContextMenu? menu)
    {
        var list = Popups(menu);
        var rects = new HookMirror.Rect[list.Count];
        for (int i = 0; i < list.Count; i++) rects[i] = list[i].Rect;
        return rects;
    }

    /// <summary>菜单里的所有项（含子菜单里的项，深度优先）。</summary>
    public static IEnumerable<MenuItem> Descendants(ItemCollection items)
    {
        foreach (var entry in items)
        {
            if (entry is not MenuItem item) continue;
            yield return item;
            foreach (var child in Descendants(item.Items)) yield return child;
        }
    }

    /// <summary>菜单开着的每个 popup 窗口：根菜单一个，每个已展开的子菜单各一个。</summary>
    private static List<(IntPtr Hwnd, HookMirror.Rect Rect)> Popups(ContextMenu? menu)
    {
        var list = new List<(IntPtr, HookMirror.Rect)>(2);
        if (menu == null || !menu.IsOpen) return list;

        try
        {
            if (PopupOf(menu) is { } root) list.Add(root);

            foreach (var item in Descendants(menu.Items))
            {
                if (!item.IsSubmenuOpen) continue;
                if (item.Template?.FindName("PART_Popup", item) is Popup { Child: Visual child }
                    && PopupOf(child) is { } sub)
                {
                    list.Add(sub);
                }
            }
        }
        catch (Exception)
        {
            // 拿不到就跳过，别让整份判定失败（宁可少判一个，也别把菜单钉在屏幕上）
        }

        return list;
    }

    /// <summary>视觉对象所在 popup 窗口的句柄与屏幕矩形；还没上屏就是 null。</summary>
    private static (IntPtr Hwnd, HookMirror.Rect Rect)? PopupOf(Visual visual)
    {
        if (PresentationSource.FromVisual(visual) is not HwndSource source
            || source.Handle == IntPtr.Zero)
        {
            return null;
        }

        if (!Win32.GetWindowRect(source.Handle, out Win32.Rect rect)) return null;
        return (source.Handle, new HookMirror.Rect(rect.Left, rect.Top, rect.Right, rect.Bottom));
    }

    /// <summary>两个句柄是不是同一扇窗（WPF 的 popup 只有一层 HWND，容错按根祖先比）。</summary>
    private static bool SameWindow(IntPtr a, IntPtr b)
    {
        if (a == b) return true;
        try { return Win32.GetAncestor(a, Win32.GaRoot) == b || Win32.GetAncestor(b, Win32.GaRoot) == a; }
        catch (Exception) { return false; }
    }
}
