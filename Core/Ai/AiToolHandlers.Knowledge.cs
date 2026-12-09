using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 知识包入口：guide / skill_list / skill_load。返回的是**按需读**的路线，不是全量文档。
/// </summary>
internal static partial class AiToolHandlers
{
    /// <summary>任务路由（与 <c>index.md</c> 同一套说法；改这里同步改源文件）。</summary>
    private static readonly (string When, string? Skill, string Docs, string Units)[] Routes =
    {
        ("新建动作 / 组合流程", "author-action", "rules → format → 单元卡片", "按能力地图挑"),
        ("改用户已有动作", "edit-action", "format §4", "actions_get(view=summary)"),
        ("网页自动化", "browser", "fields/browser-locators", "browser.*"),
        ("用户界面（表单 / 卡片 / 列表）", "ui-xaml", "fields/ui-xaml", "ui.xaml"),
        ("脚本（默认 C#；Python / PS / AHK 按依赖挑）", "scripts", "format §6", "script.csharp → assembly / ahk"),
        ("整个动作写成一段 C#（Main 参数 / 返回值 / 动作菜单）", "script-action", "fields/script-api", "script.action"),
        ("速记 / 局域网共享 / 面板 / 暂存区 / 备份", null, "index 能力地图", "ltools.*"),
        ("图片 / 二维码 / 截图处理", null, "单元卡片", "image.* / screen.*"),
        ("并行 / 后台运行 / 等另一个动作", "flows", "fields/conditions", "flow.parallel / run.start / run.wait"),
        ("窗口 / 控件 / 截图 / 取点 / 找图", "desktop-inspect", "单元卡片", "window.* / ui.uia / screen.*"),
        ("条件 / 循环 / 并行", null, "fields/conditions", "flow.if / flow.forEach / flow.parallel"),
        ("特殊值 / 键鼠录制数据", null, "fields/special-values / fields/macro-data", "—"),
        ("失败性质 / 重试", null, "fields/failures", "retryOn / retry"),
    };

    /// <summary>能力地图：用户想要 → 首选 → 不要（与 <c>index.md</c> 同一份，这里只留摘要）。</summary>
    private static readonly (string Want, string Use, string Avoid)[] CapabilityMap =
    {
        ("等窗口出现 / 消失", "window.wait", "flow.delay 猜时间"),
        ("等剪贴板结果", "input.waitClipboard", "循环读剪贴板 + delay"),
        ("找屏幕上的字 / 图", "screen.findText / screen.findImage", "像素循环 / 脚本 OCR"),
        ("点网页元素", "browser.* + 定位器", "input.mouse 猜坐标"),
        ("点桌面控件", "ui.uia（Name / AutomationId）", "纯坐标点击"),
        ("并行 / 另起运行", "flow.parallel / run.start / run.wait", "delay 猜时间"),
        ("LTools 自身", "ltools.note* / share* / panel* / stash* / backupNow", "模拟点界面 / 自己写文件"),
        ("表单 / 本机接口", "ui.form / server.http（loopback + 口令）", "多个 ui.input / 脚本裸开端口"),
        ("启动程序 / 读文件", "app.launch / 草稿 files/ + __files", "拼命令行 / 绝对路径"),
        ("裁剪 / 缩放 / 拼图 / 打印", "image.transform / image.crop / image.compose / image.print", "脚本手写图像库"),
        ("查进程 / 关窗口 / 发窗口消息", "app.process / app.processList / window.message", "模拟点任务管理器"),
    };

    public static Dictionary<string, object?> Guide(string? task, string? depth)
    {
        KnowledgePack.Ensure();
        string level = (depth ?? "normal").Trim().ToLowerInvariant();
        string text = (task ?? "").Trim();

        var routes = Routes
            .Where(route => text.Length == 0 ||
                            route.When.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                            (route.Skill ?? "").Contains(text, StringComparison.OrdinalIgnoreCase) ||
                            route.Docs.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(route => new Dictionary<string, object?>
            {
                ["when"] = route.When,
                ["skill"] = route.Skill,
                ["docs"] = route.Docs,
                ["units"] = route.Units,
            })
            .ToList();

        // 任务没命中路由时仍给完整表：agent 能自己挑，不要求它换同义词再问一次。
        if (routes.Count == 0)
            routes = Routes.Select(route => new Dictionary<string, object?>
            {
                ["when"] = route.When,
                ["skill"] = route.Skill,
                ["docs"] = route.Docs,
                ["units"] = route.Units,
            }).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["task"] = text.Length == 0 ? null : text,
            ["loop"] = "units → create/open → patch → check → run → save",
            ["routes"] = routes,
            ["skills"] = KnowledgePack.Skills()
                .Select(skill => (object?)new Dictionary<string, object?>
                {
                    ["name"] = skill.Name,
                    ["title"] = skill.Title,
                }).ToList(),
            ["next"] = new[] { "ltools_units_list", "ltools_staging_create" },
        };

        if (level != "brief")
        {
            payload["capabilityMap"] = CapabilityMap
                .Select(row => (object?)new Dictionary<string, object?>
                {
                    ["want"] = row.Want,
                    ["use"] = row.Use,
                    ["avoid"] = row.Avoid,
                }).ToList();
            payload["rules"] = new[]
            {
                "正式动作 / 子动作只读；只能写 staging；采纳由用户在面板点。",
                "写前 staging_open 拿 revision；冲突先重读，不盲重试。",
                "check 只证明结构与语法；runnable=true 才能跑，真跑要 AllowRealRun。",
                "键以 units_list / units_get 为准；一个意图查一次。",
                "写脚本默认 script.csharp（零依赖）；Python / dotnet 要本机环境，先 ltools_health 确认。",
                "整段逻辑写 script.action；零散步骤用普通动作 + script.csharp；要一直活着才 resident（用户明确要求）。",
                "stateUnknown 先 staging_open；needs_human 留给用户；busy 不排队。",
            };
        }

        if (level == "full")
            payload["index"] = KnowledgePack.Read("index");

        return payload;
    }

    public static Dictionary<string, object?> SkillList()
    {
        KnowledgePack.Ensure();
        var skills = KnowledgePack.Skills().Select(skill => (object?)new Dictionary<string, object?>
        {
            ["name"] = skill.Name,
            ["title"] = skill.Title,
            ["when"] = skill.When,
            ["bytes"] = skill.Bytes,
        }).ToList();

        return new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["count"] = skills.Count,
            ["skills"] = skills,
        };
    }

    public static Dictionary<string, object?> SkillLoad(string name)
    {
        KnowledgePack.Ensure();
        string key = (name ?? "").Trim().ToLowerInvariant();
        try
        {
            string content = KnowledgePack.Skill(key);
            string title = KnowledgePack.SkillCatalog
                .First(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)).Title;
            return new Dictionary<string, object?>
            {
                ["name"] = key,
                ["title"] = title,
                ["version"] = KnowledgePack.VersionText,
                ["content"] = content,
            };
        }
        catch (ArgumentException)
        {
            throw new AiToolException("unknown_skill",
                $"未知的技能：{name}（可用 {string.Join(" / ", KnowledgePack.SkillCatalog.Select(item => item.Name))}）");
        }
    }
}
