using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 知识包入口：guide / skill_list / skill_load。返回的是**按需读**的路线，不是全量文档。
/// </summary>
internal static partial class AiToolHandlers
{
    /// <summary>任务路由（与 <c>index.md</c> 同一套说法；改这里同步改源文件）。</summary>
    private static readonly (string When, string? Skill, string Docs, string Units, string[] Cards, string? Slice)[] Routes =
    {
        ("新建动作 / 组合流程", "author-action", "rules → format（摘要）→ 单元单卡", "units_list → docs_get(\"units/<key>\")", Array.Empty<string>(), "rules"),
        ("改用户已有动作", "edit-action", "format §4", "actions_get(view=summary)", Array.Empty<string>(), "format"),
        ("文本 / 文字 / 表格 / 数据 / 文件 / JSON / 多分支", "script-action", "fields/script-api", "script.action", new[] { "script.action" }, "fields/script-api"),
        ("网页自动化", "browser", "fields/browser-locators", "browser.*", new[] { "browser.open", "browser.getText" }, "fields/browser-locators"),
        ("用户界面（表单 / 卡片 / 列表）", "ui-xaml", "fields/ui-xaml", "ui.xaml", new[] { "ui.xaml", "ui.toast" }, "fields/ui-xaml"),
        ("脚本（默认 C#；Python / PS / AHK 按依赖挑）", "scripts", "fields/script-api → format §6", "script.csharp → assembly / ahk", new[] { "script.csharp" }, "fields/script-api"),
        ("整个动作写成一段 C#（Main 参数 / 返回值 / 动作菜单）", "script-action", "fields/script-api", "script.action", new[] { "script.action" }, "fields/script-api"),
        ("速记 / 局域网共享 / 面板 / 暂存区 / 备份", null, "capabilities", "ltools.*", Array.Empty<string>(), "capabilities"),
        ("图片 / 二维码 / 截图处理", null, "单卡 units/<key>", "image.* / screen.*", new[] { "image.transform", "screen.capture" }, null),
        ("截图 / OCR / 识字 / 屏幕取字", "desktop-inspect", "fields/screen-region", "screen.capture / screen.ocr / screen.findText", new[] { "screen.capture", "screen.ocr" }, "fields/screen-region"),
        ("并行 / 后台运行 / 等另一个动作", "flows", "fields/conditions", "flow.parallel / run.start / run.wait", new[] { "flow.parallel" }, "fields/conditions"),
        ("窗口 / 控件 / 桌面 / 截图 / 取点 / 找图", "desktop-inspect", "单卡 units/<key>", "window.* / ui.uia / screen.*", new[] { "window.wait", "ui.uia" }, null),
        ("条件 / 循环 / 并行", null, "fields/conditions", "flow.if / flow.forEach / flow.parallel", new[] { "flow.if" }, "fields/conditions"),
        ("特殊值 / 键鼠录制数据", null, "fields/special-values / fields/macro-data", "—", Array.Empty<string>(), "fields/special-values"),
        ("失败性质 / 重试", null, "fields/failures", "retryOn / retry", Array.Empty<string>(), "fields/failures"),
    };

    /// <summary>形态判据简版：guide / create 回执共用，避免两套说法。</summary>
    internal const string ShapeHint =
        "默认 script.action：文本 / 数据 / 文件 / 网络 / 循环用代码实现；键鼠、窗口、截屏调单元。" +
        "仅当需逐步查看、单步重试、调整顺序、弹界面，或仅 1–2 个单元时用组合步骤。形态由模型判断，不询问。";

    public static Dictionary<string, object?> Guide(string? task, string? depth)
    {
        KnowledgePack.Ensure();
        string level = (depth ?? "normal").Trim().ToLowerInvariant();
        string text = (task ?? "").Trim();
        bool rich = level != "brief";
        var matched = text.Length == 0
            ? new List<(string When, string? Skill, string Docs, string Units, string[] Cards, string? Slice)>()
            : Routes.Where(route => RouteMatches(route, text)).ToList();
        bool exact = matched.Count > 0;
        bool skillRoute = matched.Any(route => !string.IsNullOrWhiteSpace(route.Skill));
        var picked = exact ? matched.Take(2).ToList() : Routes.ToList();

        var routes = new List<Dictionary<string, object?>>();
        // 路线只带 1 张卡（full 带 2 张）：第二张通常比它的摘要贵，缺的参数走单卡 / units_get。
        int cardBudget = level == "full" ? 2 : 1;
        foreach (var route in picked)
        {
            var row = new Dictionary<string, object?>
            {
                ["when"] = route.When,
                ["skill"] = route.Skill,
            };

            // 没命中具体任务时只给一张路由表：知道「有哪些技能」即可，细节等 agent 带上 task。
            if (exact)
            {
                row["docs"] = route.Docs;
                row["units"] = route.Units;
            }

            if (rich && exact && route.Cards.Length > 0 && cardBudget > 0)
            {
                var cards = route.Cards
                    .Take(cardBudget)
                    .Select(key => StepRegistry.Default.TryGet(key, out var unit)
                        ? KnowledgePack.CompactCard(unit.Spec)
                        : null)
                    .Where(card => card != null)
                    .Take(cardBudget)
                    .Select(card => (object?)card)
                    .ToList();
                if (cards.Count > 0)
                {
                    row["cards"] = cards;
                    cardBudget -= cards.Count;
                }
            }

            // 命中技能路由时技能正文负责细节；整条任务都没技能时才给前 16 行文档。
            if (rich && exact && !skillRoute && route.Slice is { } slice)
            {
                Dictionary<string, object?>? doc = DocSliceOf(slice);
                if (doc != null) row["docSlice"] = doc;
            }

            routes.Add(row);
        }

        var payload = new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["task"] = text.Length == 0 ? null : text,
            ["loop"] = "guide.route → units_list / docs_get(\"units/<key>\") / units_get → " +
                       "create(program|stepsText, check=true) →（按需 run）→ save(checkToken)",
            ["routes"] = routes,
            ["skills"] = SkillsFor(level, exact, matched),
            ["shapeHint"] = ShapeHint,
            ["next"] = new[] { "ltools_units_list", "ltools_docs_get", "ltools_staging_create", "ltools_staging_write" },
        };

        // 形态：数据变换 / 文本 / 表格默认给脚本骨架；要逐步看的流程仍走步骤。
        bool scriptRoute = exact && matched.Any(route =>
            route.Units.Contains("script.action", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(route.Skill, "script-action", StringComparison.Ordinal));
        payload["shape"] = !exact ? "either" : scriptRoute ? "script" : "steps";
        if (scriptRoute && rich)
        {
            payload["script"] = new Dictionary<string, object?>
            {
                ["unit"] = ActionShapes.ScriptUnitKey,
                ["create"] = "ltools_staging_create(title, shape=\"script\", source)",
            };
        }

        // 冷启动只给入口：整张能力地图按需读，别每次塞进回执。
        if (!exact && rich)
            payload["capabilities"] = "docs_get(\"capabilities\") 拿「用户想要 → 首选 → 不要」整表";

        if (level == "full")
        {
            payload["toolGroups"] = ToolGroups()
                .ToDictionary(pair => pair.Key, pair => ((string[])pair.Value!)
                    .Where(name => !McpServer.ResidentTools.Contains(name)).ToArray());
            payload["rules"] = new[]
            {
                "正式动作 / 子动作只读；只能写 staging；采纳由用户在面板点。",
                "一行一步写步骤：create(stepsText, check=true) 或 write(stepsText)；整份动作文本用 open(format=text)。",
                "create / write / patch / check 都回 revision；只有并发冲突才重读。",
                "check 通过即可交付；save 用 check 回的 checkToken（不给就自动 check）。",
                "真跑只在用户要求或静态无法判定（坐标 / 选择器 / 文案 / 视觉）时，用 staging_run(wait:true)；outputs 在回执里。",
                "键以 route.cards / units_get 为准；一个意图查一次。常驻只在用户明确要求。",
                "stateUnknown 先 staging_open；needs_human 留给用户；busy 不排队。",
            };
            payload["capabilityMap"] = KnowledgePack.CapabilityRows
                .Select(row => (object?)new Dictionary<string, object?>
                {
                    ["want"] = row.Want,
                    ["use"] = row.Use,
                    ["avoid"] = row.Avoid,
                }).ToList();
            payload["index"] = KnowledgePack.Read("index");
            if (scriptRoute)
            {
                payload["script"] = new Dictionary<string, object?>
                {
                    ["unit"] = ActionShapes.ScriptUnitKey,
                    ["create"] = "ltools_staging_create(title, shape=\"script\")",
                    ["write"] = "ltools_staging_write(draftId, source)",
                    ["template"] = ActionShapes.ScriptTemplate,
                };
            }
        }

        return payload;
    }

    private static bool RouteMatches((string When, string? Skill, string Docs, string Units, string[] Cards, string? Slice) route,
        string text) =>
        text.Length == 0 ||
        route.When.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        (route.Skill ?? "").Contains(text, StringComparison.OrdinalIgnoreCase) ||
        route.Docs.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        route.Units.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        RouteKeywords(route.When).Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>把路线标题按「/」、空白与标点切成可命中词；单字和 2 字母缩写（PS / UI）不算，避免全命中。</summary>
    private static IEnumerable<string> RouteKeywords(string when) =>
        when.Split(new[] { '/', ' ', '\t', '，', '、', '；', ';', '（', '）', '(', ')', '→' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(keyword => keyword.Length >= 2 &&
                              (keyword.Length >= 3 || keyword.Any(ch => ch > 0x7F)));

    private static List<object?> SkillsFor(string level, bool exact,
        List<(string When, string? Skill, string Docs, string Units, string[] Cards, string? Slice)> matched)
    {
        IEnumerable<(string Name, string Title)> skills = KnowledgePack.Skills().Select(skill => (skill.Name, skill.Title));
        if (level != "brief" && exact)
        {
            var names = matched.Select(route => route.Skill)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (names.Count > 0) skills = skills.Where(skill => names.Contains(skill.Name));
        }

        return skills
            .Select(skill => (object?)new Dictionary<string, object?>
            {
                ["name"] = skill.Name,
                ["title"] = skill.Title,
            })
            .ToList();
    }

    /// <summary>路线用的文档片段：前 16 行，带 name + offset + limit，模型可 docs_get 续读。</summary>
    private static Dictionary<string, object?>? DocSliceOf(string name)
    {
        try
        {
            string content = KnowledgePack.Read(name);
            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            int take = Math.Min(16, lines.Length);
            string slice = string.Join("\n", lines.Take(take));
            return new Dictionary<string, object?>
            {
                ["name"] = name,
                ["offset"] = 0,
                ["limit"] = take,
                ["hasMore"] = take < lines.Length,
                ["content"] = slice,
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>知识根只读检索：默认字面量，regex=true 按正则；返回相对路径 + 行号 + 文本。</summary>
    public static Dictionary<string, object?> KnowledgeGrep(string query, string? path, int limit, bool regex)
    {
        KnowledgePack.Ensure();
        string needle = (query ?? "").Trim();
        if (needle.Length == 0)
            throw new AiToolException("invalid_inputs", "query 不能为空。");
        limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);

        string root = Path.GetFullPath(KnowledgePack.Dir);
        string scope = root;
        if (!string.IsNullOrWhiteSpace(path))
        {
            string relative = path.Trim().Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            scope = Path.GetFullPath(Path.Combine(root, relative));
            if (!scope.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(scope, root, StringComparison.OrdinalIgnoreCase))
                throw new AiToolException("invalid_path", "path 只能指向知识包内部。");
        }

        if (!Directory.Exists(scope) && !File.Exists(scope))
            throw new AiToolException("not_found", $"知识包里没有：{path}");

        System.Text.RegularExpressions.Regex? pattern = null;
        if (regex)
        {
            try
            {
                pattern = new System.Text.RegularExpressions.Regex(needle,
                    System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                throw new AiToolException("invalid_inputs", "正则无效：" + ex.Message);
            }
        }

        var matches = new List<Dictionary<string, object?>>();
        bool hasMore = false;
        int files = 0;
        IEnumerable<string> candidates = File.Exists(scope)
            ? new[] { scope }
            : Directory.EnumerateFiles(scope, "*", SearchOption.AllDirectories);
        foreach (string file in candidates)
        {
            files++;
            string name = Path.GetRelativePath(root, file).Replace('\\', '/');
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { continue; }

            for (int i = 0; i < lines.Length; i++)
            {
                bool hit;
                try
                {
                    hit = pattern != null
                        ? pattern.IsMatch(lines[i])
                        : lines[i].Contains(needle, StringComparison.OrdinalIgnoreCase);
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
                {
                    continue;
                }

                if (!hit) continue;
                if (matches.Count >= limit)
                {
                    hasMore = true;
                    break;
                }

                string text = lines[i].Trim();
                if (text.Length > 300) text = text[..300] + "…";
                matches.Add(new Dictionary<string, object?>
                {
                    ["name"] = name,
                    ["line"] = i + 1,
                    ["text"] = text,
                });
            }

            if (hasMore) break;
        }

        return new Dictionary<string, object?>
        {
            ["query"] = needle,
            ["regex"] = regex,
            ["path"] = path,
            ["count"] = matches.Count,
            ["hasMore"] = hasMore,
            ["scannedFiles"] = files,
            ["matches"] = matches,
        };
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
