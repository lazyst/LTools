namespace LTools.Core.Ai;

/// <summary>
/// 知识入口：`guide`。返回**按任务算出来的**路线与下一步，不复述知识正文（正文用 `knowledge` / `units` 按需读）。
/// </summary>
internal static partial class AiToolHandlers
{
    /// <summary>任务路由（与 <c>index.md</c> 的路由表同一套说法；改这里同步改源文件）。</summary>
    private static readonly (string When, string? Skill, string Units)[] Routes =
    {
        ("新建动作 / 组合流程", "author-action", "units(query / produces) → units(key)"),
        ("改用户已有动作", "edit-action", "actions_get(view=summary)"),
        ("文本 / 文字 / 表格 / 数据 / 文件 / JSON / 多分支", "script-action", "script.action"),
        ("网页自动化", "browser", "browser.*"),
        ("用户界面（表单 / 卡片 / 列表）", "ui-xaml", "ui.xaml"),
        ("脚本（默认 C#；Python / PS / AHK 按依赖挑）", "scripts", "script.csharp → assembly / ahk"),
        ("整个动作写成一段 C#（Main 参数 / 返回值 / 动作菜单）", "script-action", "script.action"),
        ("速记 / 局域网共享 / 面板 / 暂存区 / 备份", null, "ltools.*"),
        ("图片 / 二维码 / 截图处理", null, "image.* / screen.*"),
        ("截图 / OCR / 识字 / 屏幕取字", "desktop-inspect", "screen.capture / screen.ocr / screen.findText"),
        ("并行 / 后台运行 / 等另一个动作", "flows", "flow.parallel / run.start / run.wait"),
        ("窗口 / 控件 / 桌面 / 截图 / 取点 / 找图", "desktop-inspect", "window.* / ui.uia / screen.*"),
        ("条件 / 循环 / 并行", null, "flow.if / flow.forEach / flow.parallel"),
        ("特殊值 / 键鼠录制数据", null, "—"),
        ("失败性质 / 重试", null, "retryOn / retry"),
    };

    public static Dictionary<string, object?> Guide(string? task, bool brief)
    {
        KnowledgePack.Ensure();
        string text = (task ?? "").Trim();
        var matched = text.Length == 0 ? new List<(string When, string? Skill, string Units)>()
            : Routes.Where(route => RouteMatches(route, text)).ToList();
        bool exact = matched.Count > 0;
        bool scriptRoute = exact && matched.Any(route =>
            route.Units.Contains("script.action", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(route.Skill, "script-action", StringComparison.Ordinal));

        var routes = matched.Take(2)
            .Select(route => new Dictionary<string, object?>
            {
                ["when"] = route.When,
                ["skill"] = route.Skill,
                ["units"] = route.Units,
            })
            .ToList();

        var payload = new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["task"] = text.Length == 0 ? null : text,
            ["shape"] = !exact ? "either" : scriptRoute ? "script" : "steps",
            ["routes"] = routes,
            ["ruleIds"] = RuleIds(),
        };

        // brief 只回路线与规则 id；默认再给隐藏工具名录（常驻工具已在 tools/list，不重复列）。
        if (!brief) payload["more"] = MoreTools();

        return payload;
    }

    /// <summary>rules.md 的小节锚点：guide 只回 id，正文按需 `knowledge(name="rules", section=…)` 读。</summary>
    private static List<string> RuleIds() =>
        KnowledgePack.SectionsOf(KnowledgePack.Read("rules")).Select(section => section.Id).ToList();

    /// <summary>
    /// `guide.more`：非常驻工具，按「读正式库 / 草稿维护 / 探索」三组只列名字与一句用途。
    /// 与 <see cref="McpServer.ResidentTools"/> 不重叠；自测守卫两者合计等于全量工具面。
    /// </summary>
    private static readonly (string Name, string Use, string[] Tools)[] HiddenToolGroups =
    {
        ("library", "读正式动作与子动作",
            new[] { "ltools_actions_list", "ltools_actions_get", "ltools_subactions_list", "ltools_subactions_get" }),
        ("draft", "维护草稿、看历史、试运行",
            new[]
            {
                "ltools_staging_list", "ltools_staging_delete", "ltools_staging_history",
                "ltools_staging_restore", "ltools_staging_diff", "ltools_staging_export",
                "ltools_staging_adoption_preview", "ltools_run_output", "ltools_run_stop",
            }),
        ("explore", "看环境，探查本机窗口、网页与界面",
            new[]
            {
                "ltools_health", "ltools_windows_list", "ltools_process_list", "ltools_uia_tree",
                "ltools_screenshot", "ltools_probe", "ltools_http", "ltools_apps_search",
                "ltools_browser_inspect", "ltools_browser_open", "ltools_browser_tabs",
                "ltools_ui_preview",
            }),
    };

    private static Dictionary<string, object?> MoreTools()
    {
        var groups = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string name, string use, string[] tools) in HiddenToolGroups)
            groups[name] = new Dictionary<string, object?> { ["use"] = use, ["tools"] = tools };
        return groups;
    }

    private static bool RouteMatches((string When, string? Skill, string Units) route, string text) =>
        text.Length == 0 ||
        route.When.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        (route.Skill ?? "").Contains(text, StringComparison.OrdinalIgnoreCase) ||
        route.Units.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        RouteKeywords(route.When).Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>把路线标题按「/」、空白与标点切成可命中词；单字和 2 字母缩写（PS / UI）不算，避免全命中。</summary>
    private static IEnumerable<string> RouteKeywords(string when) =>
        when.Split(new[] { '/', ' ', '\t', '，', '、', '；', ';', '（', '）', '(', ')', '→' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(keyword => keyword.Length >= 2 &&
                              (keyword.Length >= 3 || keyword.Any(ch => ch > 0x7F)));
}
