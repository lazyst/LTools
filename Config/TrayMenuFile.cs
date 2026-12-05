using System.Collections.Generic;

namespace LTools.Config;

/// <summary>托盘菜单条目的种类（<c>configs/ui.json</c> 的 <c>TrayMenu</c> 用它区分引用落点）。</summary>
public static class TrayMenuKinds
{
    /// <summary>内置功能引用（<c>ltools.*</c> / <c>common.*</c>，可带 <c>#参数</c>）。</summary>
    public const string Feature = "feature";

    /// <summary>动作库里的动作 Id。</summary>
    public const string Action = "action";

    /// <summary>托盘专用命令（截图子菜单 / 运行中 / 关闭悬浮 / 暂停触发 / 超级面板开关）。</summary>
    public const string Command = "command";

    /// <summary>分隔线。</summary>
    public const string Separator = "separator";
}

/// <summary><c>configs/ui.json</c> 的 <c>TrayMenu</c>：托盘右键菜单的条目与顺序。</summary>
/// <remarks>
/// <para>
/// 这是**界面状态**，不是行为配置：丢了最多回到默认菜单，不影响功能。编辑器在设置页
/// 「托盘菜单」，物理写者仍是宿主；执行器收到 <c>config.changed</c> 后重建菜单。
/// </para>
/// <para>
/// <c>null</c> = 全新安装 / 从没改过，按 <c>TrayMenuCatalog.Defaults</c>；<c>Items</c> 为空列表
/// 是合法的（只剩固定的「退出 LTools」）。
/// </para>
/// </remarks>
public sealed class TrayMenuFile
{
    public List<TrayMenuItemFile> Items { get; set; } = new();
}

/// <summary>托盘菜单的一项：<see cref="Kind"/> 决定 <see cref="Ref"/> 怎么解释。</summary>
public sealed class TrayMenuItemFile
{
    public string Kind { get; set; } = TrayMenuKinds.Feature;

    /// <summary>内置功能引用 / 动作 Id / 托盘命令键；分隔线忽略。</summary>
    public string Ref { get; set; } = "";
}
