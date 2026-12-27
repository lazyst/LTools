namespace LTools.Core;

/// <summary>设置页的一个叶（左栏里能点到的一页）：显示名、导航 tag，以及分组内用的子页键。</summary>
internal sealed record SettingsNavPage(string Tag, string Label, string SubPage);

/// <summary>
/// 设置页的一个分组：可折叠分组（两项以上，左栏是「父项 + 二级下拉」）或单项分组
/// （直接是一级页，没有下拉）。<see cref="Key"/> 对可折叠分组就是父项 tag。
/// </summary>
internal sealed record SettingsNavGroup(string Key, string Label, IReadOnlyList<SettingsNavPage> Pages)
{
    /// <summary>两项以上才做二级下拉；单项分组直接以页面自己的 tag 当一级项。</summary>
    public bool IsGroup => Pages.Count > 1;

    public SettingsNavPage DefaultPage => Pages[0];
}

/// <summary>
/// 设置页左栏分组与页面归属的**唯一一张表**：导航表的四张 switch、设置搜索的页面名、
/// 自测守卫都从这里读。新增 / 搬动一个设置项只改这张表与 <c>ConfigHelper.xaml</c> 的左栏。
/// </summary>
/// <remarks>
/// <para>
/// 分组顺序 = 左栏顺序；组内页面顺序 = 重要性顺序（不按字母序）。
/// 页面 tag 是持久化在 <c>ui.json</c> 的 <c>LastNavPage</c> 里的导航键，**改名时别动它**；
/// 显示名可以随便改。可折叠分组里页面的 tag 不强制等于「父项 tag-子页键」（如「连接 · 浏览器连接」
/// 仍用旧的 <c>browser</c>），所以每页都显式写 tag。
/// </para>
/// <para>
/// 单项分组（文字识别 / 自动触发 / 备份与恢复 / 回收站 / 关于）也登记在这里，
/// 守卫断言才能做到「每个设置项恰好归属一个分组、没有孤项」。
/// </para>
/// </remarks>
internal static class SettingsNav
{
    public const string FamilyCommon = "common";
    public const string FamilyAction = "action";
    public const string FamilyReplay = "replay";
    public const string FamilyHotkeys = "hotkeys";
    public const string FamilyCapture = "capture";
    public const string FamilySuperPanel = "superpanel";
    public const string FamilyLink = "link";
    public const string FamilyLogs = "logs";

    /// <summary>单项页「自动触发」的导航 tag。</summary>
    public const string TriggersTag = "triggers";

    public static IReadOnlyList<SettingsNavGroup> Groups { get; } = new[]
    {
        // 通用：工具开关 / 托盘菜单 / 终端路径 / 快速搜索/打开。点击父项先落到「常规」。
        Group(FamilyCommon, "通用",
            Page("general", "常规", "general"),
            Page("tray", "托盘菜单", "tray"),
            Page("terminals", "终端路径", "terminals"),
            Page("quicksearch", "快速搜索/打开", "quicksearch")),
        Group(FamilyAction, "动作",
            Page("actions", "动作管理", "actions"),
            Page("actiongroups", "动作组", "actiongroups"),
            Page("subactions", "子动作库", "subactions"),
            Page("stash", "暂存区", "stash")),
        Group(FamilyReplay, "录制与回放",
            Page("guides", "操作指南", "guides"),
            Page("macros", "键鼠回放", "macros")),
        Group(FamilyHotkeys, "热键",
            Page("hotkeys-groups", "预设组", "groups"),
            Page("hotkeys-macro", "录制与停止热键", "macro"),
            Page("hotkeys-capture", "截图热键", "capture")),
        Group(FamilyCapture, "截图 Pro",
            Page("capture-general", "常规", "general"),
            Page("capture-behavior", "截图行为", "behavior"),
            Page("capture-drawing", "绘制行为", "drawing"),
            Page("capture-overlay", "界面与参考线", "overlay"),
            Page("capture-pin", "贴图窗口", "pin"),
            Page("capture-record", "录屏", "record"),
            Page("capture-history", "采集历史", "history"),
            Page("capture-output", "截图输出", "output")),
        Single("ocr", "文字识别"),
        Single(TriggersTag, "自动触发"),
        Group(FamilySuperPanel, "面板管理",
            Page("superpanel-general", "常规", "general"),
            Page("superpanel-scenes", "场景", "scenes"),
            Page("superpanel-blocked", "禁止弹出", "blocked")),
        Group(FamilyLogs, "运行日志",
            Page("logs-settings", "设置", "settings"),
            Page("logs-recent", "最近日志", "recent"),
            Page("logs-history", "运行历史", "history")),
        Group(FamilyLink, "连接",
            Page("link-mcp", "AI 助手", "mcp"),
            Page("link-api", "本地接口", "api"),
            Page("link-audit", "审计", "audit"),
            Page("link-translation", "翻译配置", "translation"),
            Page("browser", "浏览器连接", "browser")),
        Single("backup", "备份与恢复"),
        Single("trash", "回收站"),
        Single("about", "关于"),
    };

    private static SettingsNavGroup Group(string key, string label, params SettingsNavPage[] pages) =>
        new(key, label, pages);

    private static SettingsNavGroup Single(string tag, string label) =>
        new(tag, label, new[] { Page(tag, label, "") });

    private static SettingsNavPage Page(string tag, string label, string subPage) =>
        new(tag, label, subPage);

    /// <summary>可折叠分组（左栏有二级下拉）。</summary>
    public static IEnumerable<SettingsNavGroup> Families => Groups.Where(g => g.IsGroup);

    /// <summary>所有设置页，按左栏顺序。</summary>
    public static IEnumerable<SettingsNavPage> Pages => Groups.SelectMany(g => g.Pages);

    /// <summary>按导航 tag 找页面（含父项 tag 之外的所有叶）。</summary>
    public static SettingsNavPage? PageOf(string? tag) =>
        string.IsNullOrEmpty(tag) ? null : Pages.FirstOrDefault(p => p.Tag == tag);

    /// <summary>页面 tag 所属的分组（单项分组也返回）。</summary>
    public static SettingsNavGroup? GroupOfPage(string? tag) =>
        string.IsNullOrEmpty(tag) ? null : Groups.FirstOrDefault(g => g.Pages.Any(p => p.Tag == tag));

    /// <summary>
    /// 导航 tag 所属的二级分组键（父项 tag 与组内页面都算）；单项分组返回 <c>null</c>，
    /// 这样它们仍是一级页。
    /// </summary>
    public static string? FamilyOf(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        SettingsNavGroup? group = Groups.FirstOrDefault(g => g.IsGroup
            && (g.Key == tag || g.Pages.Any(p => p.Tag == tag)));
        return group?.Key;
    }

    /// <summary>这个 tag 是不是二级分组的父项。</summary>
    public static bool IsGroupTag(string? tag) =>
        !string.IsNullOrEmpty(tag) && Groups.Any(g => g.IsGroup && g.Key == tag);

    /// <summary>父项点进来先落到的子页键。</summary>
    public static string? DefaultSubPage(string family) =>
        Groups.FirstOrDefault(g => g.IsGroup && g.Key == family)?.DefaultPage.SubPage;

    /// <summary>分组键 + 子页键 → 导航 tag。</summary>
    public static string? TagOf(string family, string page) =>
        Groups.FirstOrDefault(g => g.IsGroup && g.Key == family)
            ?.Pages.FirstOrDefault(p => p.SubPage == page)?.Tag;

    /// <summary>导航 tag → 分组内子页键（单项页返回空串）。</summary>
    public static string SubPageOf(string? tag) => PageOf(tag)?.SubPage ?? "";

    /// <summary>设置搜索里显示的页面名：组内页带父项前缀（「热键 · 预设组」），一级页就是自己。</summary>
    public static string TitleOf(string? tag)
    {
        SettingsNavPage? page = PageOf(tag);
        if (page == null) return tag ?? "";
        SettingsNavGroup? group = GroupOfPage(tag);
        return group is { IsGroup: true } ? group.Label + " · " + page.Label : page.Label;
    }

    /// <summary>
    /// 守卫：每个设置项恰好归属一个分组、没有孤项、没有重复归属。
    /// 返回错误清单（空 = 通过）；<c>--selftest --filter settings</c> 直接断言它为空。
    /// </summary>
    public static IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (SettingsNavGroup group in Groups)
        {
            if (string.IsNullOrWhiteSpace(group.Key)) errors.Add("分组键为空：" + group.Label);
            else if (!seenGroups.Add(group.Key)) errors.Add("分组键重复：" + group.Key);
            if (string.IsNullOrWhiteSpace(group.Label)) errors.Add("分组标题为空：" + group.Key);
            if (group.Pages.Count == 0) errors.Add("分组没有页面：" + group.Key);
            if (group.IsGroup == false && group.Pages.Count != 1)
                errors.Add("单项分组只能有一页：" + group.Key);

            foreach (SettingsNavPage page in group.Pages)
            {
                if (string.IsNullOrWhiteSpace(page.Tag)) errors.Add("页面 tag 为空：" + group.Key);
                if (string.IsNullOrWhiteSpace(page.Label)) errors.Add("页面标题为空：" + page.Tag);
                if (group.IsGroup && page.SubPage.Length == 0)
                    errors.Add("分组内的页面没有子页键：" + page.Tag);
                if (!group.IsGroup && page.SubPage.Length != 0)
                    errors.Add("单项分组不该有子页键：" + page.Tag);
                if (group.IsGroup && page.Tag == group.Key)
                    errors.Add("页面 tag 与其分组父项 tag 相同：" + page.Tag);
            }

            if (group.IsGroup)
            {
                foreach (string sub in group.Pages.Select(p => p.SubPage))
                    if (sub.Length > 0 && group.Pages.Count(p => p.SubPage == sub) > 1)
                        errors.Add("分组内子页键重复：" + group.Key + "/" + sub);
            }
        }

        // 每页在所有分组里只能出现一次：同一 tag 写两遍 = 重复归属。
        foreach (var byTag in Pages.GroupBy(p => p.Tag, StringComparer.Ordinal))
        {
            if (byTag.Count() > 1) errors.Add("页面 tag 重复归属：" + byTag.Key);
        }

        // 分组父项 tag 不能与任何页面 tag 撞车（否则 NormalizeSavedNav 分不清父项与叶）。
        foreach (SettingsNavGroup group in Families)
        {
            if (Pages.Any(p => p.Tag == group.Key))
                errors.Add("分组父项 tag 与页面 tag 撞车：" + group.Key);
        }

        return errors;
    }
}
