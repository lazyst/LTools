namespace LTools.Core.Ai;

/// <summary>
/// 知识入口：`guide`。返回**按任务算出来的**路线与要读的页，不复述知识正文（正文用 `knowledge` / `units` 按需读）。
/// </summary>
internal static partial class AiToolHandlers
{
    /// <summary>一条任务路线：任务族 → 任务手册 → 什么时候才读它 → 示例单元。</summary>
    private sealed record Route(string When, string Page, string ReadWhen, string Units);

    /// <summary>任务路由：11 个任务族。`Page` 是这一族唯一的手册；`ReadWhen` 不成立就不读。</summary>
    private static readonly Route[] Routes =
    {
        new("新建 / 组合", "skills/author", "超过 3 个单元，或含条件、循环、子动作",
            "units(query) → units(key)"),
        new("改已有动作 / 改动作", "skills/edit", "改结构，或要回归",
            "actions_get(view=summary)"),
        new("脚本 / 整段 C# / 自绘界面 / 带界面 / 文本 / 文字 / 表格 / JSON / 多分支", "skills/script",
            "有参数、返回值、菜单，或手册未列的 lt 成员", "script.action"),
        new("Python / PowerShell / AHK / dotnet / 文件", "skills/runtimes", "用解释器或文件脚本",
            "script.python / powershell / ahk / dotnet"),
        new("网页 / 浏览器", "skills/browser", "多步、登录态、定位器不稳", "browser.*"),
        new("界面 / ui.xaml", "skills/ui", "有事件、组件、预览", "ui.xaml"),
        new("桌面 / 窗口 / 控件 / 屏幕 / 截图 / 坐标", "skills/desktop", "坐标换算、UIA 策略、等待",
            "window.* / ui.uia / screen.*"),
        new("流程 / 条件 / 循环 / 并行 / 跨动作", "skills/flows", "并行、嵌套、跨动作",
            "flow.* / run.*"),
        new("数据 / 文本处理 / 列表 / 计算", "skills/data", "类型转换、JSON 嵌套、聚合超过两步",
            "text.* / data.*"),
        new("表单 / ui.form / 字段", "skills/forms", "多字段、分组、校验", "ui.form"),
        new("服务 / server.http / 路由", "skills/server", "路由带子动作", "server.http"),
    };

    public static Dictionary<string, object?> Guide(string? task, bool brief)
    {
        KnowledgePack.Ensure();
        string text = (task ?? "").Trim();
        var matched = text.Length == 0 ? new List<Route>() : Routes.Where(route => RouteMatches(route, text)).ToList();
        bool exact = matched.Count > 0;
        bool scriptRoute = exact && matched.Any(route => route.Page == "skills/script");

        var routes = matched.Take(2)
            .Select(route => new Dictionary<string, object?>
            {
                ["when"] = route.When,
                ["read"] = new Dictionary<string, object?>
                {
                    ["page"] = route.Page,
                    ["when"] = route.ReadWhen,
                },
                ["units"] = route.Units,
            })
            .ToList();

        // brief 与默认同形：常驻工具目录已移入 knowledge(name="tools")。
        _ = brief;

        // 不回显 task：模型自己知道任务，原样回显会随任务串长度顶破回执预算。
        return new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["shape"] = !exact ? "either" : scriptRoute ? "script" : "steps",
            ["routes"] = routes,
            ["ruleIds"] = RuleIds(),
            ["next"] = text.Length == 0
                ? Next("ltools_staging_create", "先给任务再建草稿；单元参数不确定才 units(key)")
                : exact
                    ? Next("ltools_staging_create",
                        "read.when 成立才读，是全部；否则直写；形态看 shape，用户指定按用户；不确定用 units(key)")
                    : Next("ltools_units", "路线未命中：检索一次；没有就说没有，不换同义词"),
        };
    }

    /// <summary>rules.md 的小节锚点：guide 只回这三个 id，正文按需 `knowledge(name="rules", section=…)` 读。</summary>
    private static List<string> RuleIds() =>
        KnowledgePack.SectionsOf(KnowledgePack.Read("rules")).Select(section => section.Id).ToList();

    private static bool RouteMatches(Route route, string text) =>
        text.Length == 0 ||
        // 「界面」「网页」这种两字泛词只认路线词，不按整串包含判：
        // 路线标题里的「带界面」不该让一句「界面」也命中脚本路线（默认仍是组合步骤）。
        (text.Length >= 3 && route.When.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
        route.Page.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        route.Units.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        RouteKeywords(route.When).Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>把路线标题按「/」、空白与标点切成可命中词；单字和 2 字母缩写（PS / UI）不算，避免全命中。</summary>
    private static IEnumerable<string> RouteKeywords(string when) =>
        when.Split(new[] { '/', ' ', '\t', '，', '、', '；', ';', '（', '）', '(', ')', '→' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(keyword => keyword.Length >= 2 &&
                              (keyword.Length >= 3 || keyword.Any(ch => ch > 0x7F)));
}
