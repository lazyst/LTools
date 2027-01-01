namespace LTools.Core.Ai;

/// <summary>
/// 知识入口：`guide`。返回**按任务算出来的**路线与要读的页，不复述知识正文（正文用 `knowledge` / `units` 按需读）。
/// </summary>
internal static partial class AiToolHandlers
{
    /// <summary>一条任务路线：任务族 → 任务手册 → 什么时候才读它 → 示例单元。</summary>
    private sealed record Route(string When, string Page, string ReadWhen, string Units);

    /// <summary>任务路由：12 个任务族。`Page` 是这一族唯一的手册；`ReadWhen` 不成立就不读。</summary>
    private static readonly Route[] Routes =
    {
        new("新建 / 组合", "skills/author", "超过 3 个单元，或含条件、循环、子动作",
            "units(query) → units(key)"),
        new("改已有动作 / 改动作", "skills/edit", "改已有动作 / 改草稿",
            "staging_list(origin=all) / actions_get(view=summary)"),
        new("脚本 / 整段 C# / 自绘界面 / 带界面 / 文本 / 文字 / 表格 / JSON / 多分支", "skills/script",
            "有参数、返回值、菜单，或手册未列的 lt 成员", "script.action"),
        new("Python / PowerShell / AHK / dotnet / 文件", "skills/runtimes", "用解释器或文件脚本",
            "script.python / powershell / ahk / dotnet"),
        new("网页 / 浏览器", "skills/browser", "多步、登录态、定位器不稳", "browser / status / open"),
        new("界面 / ui.xaml", "skills/ui", "有事件、组件、预览", "ui.xaml"),
        new("桌面 / 窗口 / 控件 / 屏幕 / 截图 / 坐标", "skills/desktop", "坐标换算、UIA 策略、等待",
            "window / app / system / screen.*"),
        new("流程 / 条件 / 循环 / 并行 / 跨动作", "skills/flows", "并行、嵌套、跨动作",
            "flow.* / run.*"),
        new("数据 / 文本处理 / 列表 / 计算", "skills/data", "类型转换、JSON 嵌套、聚合超过两步",
            "text.* / data.*"),
        new("表单 / ui.form / 字段", "skills/forms", "多字段、分组、校验", "ui.form"),
        new("服务 / server.http / 路由", "skills/server", "路由带子动作", "server.http"),
        new("配置 / 改设置 / 自动触发 / 热键 / 面板 / 宏 / AI 接入 / 采纳 / 删除草稿 / 常驻动作 / 常驻运行", "skills/config",
            "改设置 / 改自动触发 / 改热键绑定 / 改面板 / 改宏 / 改 AI 接入 / 采纳或删除草稿 / 设置常驻运行",
            "ltools_config_get / ltools_config_patch / ltools_staging_adopt"),
    };

    public static Dictionary<string, object?> Guide(string? task, bool brief)
    {
        KnowledgePack.Ensure();
        string text = (task ?? "").Trim();
        var matched = text.Length == 0 ? new List<Route>() : Routes.Where(route => RouteMatches(route, text)).ToList();
        bool exact = matched.Count > 0;
        bool edit = matched.Any(route => route.Page == "skills/edit");
        bool config = matched.Any(route => route.Page == "skills/config");
        string shape = RecommendShape(text, matched);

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

        // brief 与默认同形：回执不带工具目录，工具名单只在 tools/list。
        _ = brief;

        // 不回显 task：模型自己知道任务，原样回显会随任务串长度顶破回执预算。
        return new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["shape"] = shape,
            ["shapeWhy"] = ShapeWhyOf(shape),
            ["routes"] = routes,
            ["ruleIds"] = RuleIds(),
            ["next"] = text.Length == 0
                ? Next("ltools_guide", "先给任务再建草稿；默认脚本动作，单元参数不确定才 units(key)")
                : exact
                    ? config
                        ? Next("ltools_config_get",
                            "配置读写前先读 skills/config 与当前快照：config_get(domain) 拿 revision，再按 issues[].path 用 config_patch 改；八域见 config_get")
                        : edit
                            ? Next("ltools_staging_list",
                                "改已有动作：先读 skills/edit，staging_list(origin=all) 查同源草稿（baseActionId）；有就 read/edit 原地改，没有才 create(copyFromActionId)")
                            : Next("ltools_staging_create",
                                "read.when 成立才读，是全部；否则直写；形态按 shape 与 shapeWhy（默认脚本），见 rules#shape；不问用户；不确定用 units(key)")
                    : Next("ltools_units", "路线未命中：检索一次；没有就说没有，不换同义词"),
        };
    }

    /// <summary>
    /// 形态判定：显式指定 / 明确转换最优先；改已有与派生动作保持原形态；其余新建默认脚本，
    /// 组合线索或界面路线才用组合。
    /// </summary>
    private static string RecommendShape(string text, List<Route> matched)
    {
        if (text.Length == 0) return "script";
        bool toSteps = ContainsAny(text, ToStepsCues);
        bool toScript = ContainsAny(text, ToScriptCues);
        if (toSteps && !toScript) return "steps";
        if (toScript && !toSteps) return "script";

        bool edit = matched.Any(route => route.Page == "skills/edit") || ContainsAny(text, EditCues);
        bool explicitSteps = ContainsAny(text, ExplicitStepsCues);
        bool explicitScript = ContainsAny(text, ExplicitScriptCues);
        if (edit)
        {
            if (explicitSteps && !explicitScript) return "steps";
            if (explicitScript && !explicitSteps) return "script";
            return "either";
        }

        bool script = explicitScript || ContainsAny(text, ScriptCues);
        bool steps = explicitSteps || ContainsAny(text, ComboCues);
        if (steps && !script) return "steps";
        if (script && !steps) return "script";
        if (steps) return "steps";
        if (matched.Any(route => route.Page is "skills/ui" or "skills/forms"))
            return "steps";
        return "script";
    }

    /// <summary>明确转换目标（动词 + 形态）；优先于改已有的保持原形态。</summary>
    private static readonly string[] ToStepsCues =
    {
        "改成组合", "改为组合", "转成组合", "转为组合", "转换成组合", "转换为组合", "改写成组合", "改写为组合",
    };

    private static readonly string[] ToScriptCues =
    {
        "改成脚本", "改为脚本", "转成脚本", "转为脚本", "转换成脚本", "转换为脚本", "改写成脚本", "改写为脚本",
    };

    /// <summary>显式点名的形态；改已有动作里点名转换时按点名，否则保持原形态。</summary>
    private static readonly string[] ExplicitStepsCues = { "组合动作", "组合步骤" };

    private static readonly string[] ExplicitScriptCues = { "脚本动作", "整段 C#", "C#", "CSharp" };

    private static readonly string[] ScriptCues =
        { "脚本动作", "脚本", "整段 C#", "C#", "CSharp" };

    private static readonly string[] ComboCues =
        { "组合动作", "组合步骤", "逐步", "单步", "调整顺序", "拖顺序", "拖拽顺序", "弹界面", "弹窗", "ui.xaml", "ui.textWindow" };

    private static readonly string[] EditCues =
        { "改已有", "改动作", "修改已有", "编辑已有", "复制已有", "微调已有" };

    private static bool ContainsAny(string text, string[] cues) =>
        cues.Any(cue => text.Contains(cue, StringComparison.OrdinalIgnoreCase));

    /// <summary>回执里的形态选择理由（短句；完整判据只在 <c>rules#shape</c>）。</summary>
    internal static string ShapeWhyOf(string shape) => shape switch
    {
        "script" => "默认脚本：文本数据用代码",
        "steps" => "组合：需单步或界面",
        _ => "保持原形态",
    };

    /// <summary>新建 / 解析出的形态理由：复制已有保持原形态，其余按最终 shape。</summary>
    internal static string ShapeWhyOf(string shape, bool copied) =>
        copied ? ShapeWhyOf("either") : ShapeWhyOf(shape);

    /// <summary>rules.md 的小节锚点：guide 只给 id 列表，正文按需 `knowledge(name="rules", section=…)` 读。</summary>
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
