using System;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 面板里的「粘贴」菜单项：按面板剪贴板当前的条目（引用 / 副本）直接粘进当前分组。
/// </summary>
/// <remarks>
/// <para>
/// 剪贴板（<see cref="ActionClipboard"/>）为空时**一项都不加**——菜单是每次现建的，
/// 不留灰掉的「粘贴」，否则每个分组菜单里都挂着一行永远点不动的项。
/// </para>
/// <para>
/// 「粘贴」是顶级项，不放进「复制」级联菜单；跨场景直接放引用 / 副本走动作菜单的
/// 「复制引用到 / 复制副本到」。
/// </para>
/// </remarks>
internal static class PanelPasteMenu
{
    /// <summary>
    /// 把「粘贴」追加到菜单末尾。
    /// </summary>
    /// <param name="menu">目标菜单（分组菜单 / 空白处菜单 / 磁贴菜单都可以）。</param>
    /// <param name="current">「粘贴」直接落进去的分组；null = 这一处没有可粘的分组，项置灰。</param>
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
                : "这里没有可粘的分组");
        menu.Items.Add(here);
        return true;
    }
}
