using System;
using System.Collections.Generic;
using LTools.Core;

namespace LTools.Features.Panel;

/// <summary>磁贴右键菜单「唤起方式」一段里的一项要做什么。</summary>
internal enum PanelEntryAction
{
    /// <summary>就地弹热键录入框（动作已预填；已有绑定就改那一条）。</summary>
    BindHotkey,

    /// <summary>就地弹触发规则对话框（目标动作 = 这个磁贴；不预填条件）。</summary>
    AutoTrigger,
}

/// <summary>一段里的一项：标题 + 悬停说明 + 点击后做什么。</summary>
internal sealed record PanelEntryItem(string Header, PanelEntryAction Action, string Hint);

/// <summary>
/// 磁贴右键菜单「热键 / 自动触发」一段的**纯数据计划**：菜单项与顺序都在这里；
/// <c>Views/SuperPanel.Menus</c> 只负责把它变成 <c>MenuItem</c>。
/// </summary>
/// <remarks>
/// <para>
/// 抽成纯数据是为了自测能直接断言「有哪些项、什么顺序」——自测约定不建窗口，
/// 建一个真实 <c>ContextMenu</c> 就破了这条约定。
/// </para>
/// <para>
/// 面板只提供「为这个动作建 / 改一条」：排序、启停、删除留在「设置 → 热键」「设置 → 自动触发」两页，
/// 所以这一段里**不该出现**这类项。文案只写「绑定热键」「自动触发」，不写「为此磁贴」：
/// 改的是动作的全局配置，与磁贴 / 场景无关。
/// </para>
/// </remarks>
internal static class PanelEntryMenu
{
    public const string BindHotkeyHeader = "绑定热键";
    public const string AutoTriggerHeader = "自动触发";

    /// <summary>这一段的两项（顺序即显示顺序）：两个就地操作。</summary>
    public static IReadOnlyList<PanelEntryItem> Items() => new[]
    {
        new PanelEntryItem(BindHotkeyHeader, PanelEntryAction.BindHotkey,
            "为这个动作绑一条全局热键（所有窗口都生效）；已有绑定就改那一条"),
        new PanelEntryItem(AutoTriggerHeader, PanelEntryAction.AutoTrigger,
            "为这个动作建一条全局触发规则（与场景 / 分组无关，可在「设置 → 自动触发」里排序与删除）"),
    };
}
