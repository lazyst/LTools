using System;

namespace LTools.Views.Controls;

/// <summary>超级面板窗口空白处右键命中的菜单类型。</summary>
internal enum PanelWindowMenuKind
{
    None,
    GlobalZone,
    ContextZone,
}

/// <summary>
/// 超级面板空白处右键的纯判定：带自己菜单的控件 / 交互控件不抢；只有上下两区的空白弹区菜单；
/// 标题栏 / 左栏空白没有面板命令可弹，返回 <see cref="PanelWindowMenuKind.None"/>（不弹空菜单）。
/// </summary>
internal static class PanelWindowMenuPolicy
{
    public static PanelWindowMenuKind Resolve(bool hasOwnMenu, bool interactive, bool inGlobalZone, bool inContextZone)
    {
        if (hasOwnMenu || interactive) return PanelWindowMenuKind.None;
        if (inGlobalZone) return PanelWindowMenuKind.GlobalZone;
        if (inContextZone) return PanelWindowMenuKind.ContextZone;
        return PanelWindowMenuKind.None;
    }
}
