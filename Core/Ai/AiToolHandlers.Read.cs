using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Browser;
using LTools.Features.Script;
using LTools.Native;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 读 ============

    public static Dictionary<string, object?> Health()
    {
        var settings = AiSettings.Load();
        return new Dictionary<string, object?>
        {
            ["version"] = typeof(AiTools).Assembly.GetName().Version?.ToString(3) ?? "",
            ["enabled"] = settings.Enabled,
            ["running"] = McpServer.IsRunning,
            ["port"] = settings.Port,
            ["endpoint"] = $"http://127.0.0.1:{settings.Port}/mcp",
            ["tokenPresent"] = settings.Token.Length > 0,
            ["allowRealRun"] = settings.AllowRealRun,
            ["draftCount"] = DraftStore.List().Count,
            ["stagingRoot"] = DraftStore.Root,
            ["knowledgeDir"] = KnowledgePack.Dir,
            ["knowledgeVersion"] = KnowledgePack.VersionText,
            ["knowledge"] = KnowledgeInfo(),
            ["lastError"] = McpServer.LastError ?? settings.LastError,
            ["browser"] = BrowserInfo(),
            ["environment"] = EnvironmentInfo(),
            ["toolGroups"] = ToolGroups(),
            ["limits"] = new Dictionary<string, object?>
            {
                ["guideBytes"] = 2000,
                ["unitsListBytes"] = 3200,
                ["unitCardBytes"] = 1300,
                ["tagsBytes"] = 5000,
                ["skillBytes"] = 8192,
                ["unitCardChars"] = 200,
                ["unitsGetBytes"] = 6144,
            },
        };
    }

    /// <summary>
    /// 工具目录：`tools/list` 只挂 11 个常驻工具，其余按组列出名字。
    /// `guide` 与 `health` 共用这一份，agent 据此发现隐藏工具（不必再加一个 tool_search 工具）。
    /// </summary>
    internal static Dictionary<string, object?> ToolGroups() => new()
    {
        ["status"] = new[] { "ltools_health" },
        ["knowledge"] = new[] { "ltools_guide", "ltools_skill_list", "ltools_skill_load", "ltools_docs_get", "ltools_knowledge_grep", "ltools_units_list", "ltools_units_get" },
        ["library"] = new[] { "ltools_actions_list", "ltools_actions_get", "ltools_subactions_list", "ltools_subactions_get" },
        ["draft"] = new[] { "ltools_staging_list", "ltools_staging_create", "ltools_staging_open", "ltools_staging_write", "ltools_staging_patch", "ltools_staging_check", "ltools_staging_save", "ltools_staging_delete", "ltools_staging_history", "ltools_staging_restore", "ltools_staging_diff", "ltools_staging_export", "ltools_staging_adoption_preview", "ltools_staging_run", "ltools_run_output", "ltools_run_stop" },
        ["explore"] = new[] { "ltools_windows_list", "ltools_process_list", "ltools_uia_tree", "ltools_screenshot", "ltools_probe", "ltools_http", "ltools_apps_search", "ltools_browser_inspect", "ltools_browser_open", "ltools_browser_tabs", "ltools_ui_preview" },
    };

    /// <summary>知识包摘要（版本 / 生成时间 / 技能数 / 卡片数）。</summary>
    private static Dictionary<string, object?> KnowledgeInfo()
    {
        KnowledgePack.Ensure();
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        return new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["generatedAt"] = manifest?.GeneratedAt,
            ["unitCount"] = StepRegistry.Default.Units.Count,
            ["skillCount"] = KnowledgePack.SkillCatalog.Length,
            ["cardCount"] = KnowledgePack.Cards.Count,
            ["fileCount"] = manifest?.Files.Count,
            ["manifestOk"] = manifest != null,
        };
    }

    /// <summary>浏览器自动化状态：开关、默认浏览器、输入方式、白名单与已连接的会话。</summary>
    /// <remarks>
    /// agent 写 <c>browser.*</c> 之前先看这一节：没开开关、没连扩展、默认浏览器挑错、
    /// 站点不在白名单，都会在第一步就失败；先知道比瞎猜一轮便宜。
    /// </remarks>
    private static Dictionary<string, object?> BrowserInfo()
    {
        var browser = AppState.Browser;
        return new Dictionary<string, object?>
        {
            ["enabled"] = browser.Enabled,
            ["defaultBrowser"] = browser.DefaultBrowser,
            ["inputMode"] = browser.InputMode,
            ["allowedHosts"] = browser.AllowedHosts,
            ["defaultTimeoutMs"] = browser.DefaultTimeoutMs,
            ["openInBackground"] = browser.OpenInBackground,
            ["sessions"] = BrowserSessions.Hosts().Select(host => (object?)new Dictionary<string, object?>
            {
                ["session"] = host.Pipe,
                ["browser"] = host.Browser,
                ["profile"] = host.Profile,
                ["pid"] = host.Pid,
                ["hostVersion"] = host.HostVersion,
                ["extensionVersion"] = host.ExtensionVersion,
                ["started"] = host.Started,
            }).ToList(),
        };
    }

    /// <summary>
    /// 环境信息：屏幕 / DPI / 光标 / 常用目录。
    /// </summary>
    /// <remarks>
    /// 坐标类动作（「鼠标操作」「屏幕区域」「截图」「图片点击」）写偏最多人抱怨，而 agent 看不见用户的屏幕：
    /// 不告诉它「1920×1080 单屏、100% 缩放」它就只敢猜 <c>0.5, 0.5</c>。这里给的都是**物理像素**，
    /// 与截图 / 找图 / 鼠标注入同一套坐标系；DIP 由 <c>scale</c> 换算。
    /// </remarks>
    private static Dictionary<string, object?> EnvironmentInfo()
    {
        var screens = Screens.All();
        var payload = new Dictionary<string, object?>
        {
            ["os"] = RuntimeInformation.OSDescription,
            ["is64BitProcess"] = Environment.Is64BitProcess,
            ["elevated"] = IsElevated(),
            ["virtualScreen"] = new Dictionary<string, object?>
            {
                ["left"] = ScreenCapture.VirtualLeft,
                ["top"] = ScreenCapture.VirtualTop,
                ["width"] = ScreenCapture.VirtualWidth,
                ["height"] = ScreenCapture.VirtualHeight,
            },
            ["screens"] = screens.Select(screen => (object?)new Dictionary<string, object?>
            {
                ["left"] = screen.Left,
                ["top"] = screen.Top,
                ["width"] = screen.Width,
                ["height"] = screen.Height,
                ["dpi"] = screen.Dpi,
                ["scale"] = screen.Scale,
                ["primary"] = screen.Primary,
                ["workArea"] = new Dictionary<string, object?>
                {
                    ["left"] = screen.WorkLeft,
                    ["top"] = screen.WorkTop,
                    ["width"] = screen.WorkWidth,
                    ["height"] = screen.WorkHeight,
                },
            }).ToList(),
        };

        if (Win32.GetCursorPos(out var cursor))
            payload["cursor"] = new Dictionary<string, object?> { ["x"] = cursor.X, ["y"] = cursor.Y };

        // 前台窗口：agent 第一步就能拿到 title / exe / class / handle，不用先调 uia_tree 再回读。
        payload["foregroundWindow"] = AiUia.DescribeWindow(Win32.GetForegroundWindow());

        // 常用目录：agent 自己拼路径最容易写错（dev 落仓库根、发布落 exe 同级，还可能被便携目录挪走）。
        var anchor = string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)
            ? ConfigLocator.FindPath()
            : ConfigStore.ConfigPath;
        payload["directories"] = new Dictionary<string, object?>
        {
            ["dataRoot"] = AppPaths.DataRoot,
            ["actions"] = ActionStore.Root(anchor),
            ["staging"] = DraftStore.Root,
            ["resources"] = ImageLibrary.ResourcesDir,
            ["runtimeImages"] = ImageLibrary.RuntimeDir,
            ["notes"] = AppPaths.NotesDir,
            ["subactions"] = AppPaths.SubActionsDir,
            ["knowledge"] = KnowledgePack.Dir,
            ["logs"] = AppPaths.LogsDir,
        };

        try { payload["defaultOcrEngine"] = OcrEnginePreference.DefaultForNewProbe ?? "windows"; }
        catch (Exception ex) { AppLog.Warn("Ai", "读取默认 OCR 引擎失败：" + ex.Message); }

        // 本机运行时：写脚本前得知道有没有 python / uv / node（只查 PATH 上有没有，不启动进程——health 要快）。
        payload["runtimes"] = FindRuntimes();

        // Python 解析到哪个：脚本动作与「检查语法」都用它（设置里的默认优先于 PATH）。不跑进程，只报路径与来源。
        try
        {
            (string Exe, string Args)? python = ScriptHost.ResolvePython(null, AppState.PythonInterpreter);
            payload["python"] = python == null
                ? null
                : new Dictionary<string, object?>
                {
                    ["path"] = python.Value.Exe,
                    ["source"] = python.Value.Args.StartsWith("-3", StringComparison.Ordinal)
                        ? "py -3"
                        : ((AppState.PythonInterpreter ?? "").Trim().Length > 0 ? "settings" : "PATH"),
                };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Ai", "读取 Python 解释器失败：" + ex.Message);
        }

        return payload;
    }

    private static Dictionary<string, string?> FindRuntimes()
    {
        string[] names = ["python", "python3", "uv", "node", "pwsh", "powershell", "cmd", "git", "bash", "wsl", "ffmpeg"];
        string[] dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"'))
            .Where(d => d.Length > 1 && !d.StartsWith(@"\\", StringComparison.Ordinal))   // 跳过网络路径：health 要快
            .ToArray();

        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names) map[name] = FindOnPath(dirs, name);
        return map;
    }

    private static string? FindOnPath(string[] dirs, string name)
    {
        foreach (string dir in dirs)
        {
            foreach (string ext in new[] { ".exe", ".cmd", ".bat", "" })
            {
                try
                {
                    string candidate = Path.Combine(dir, name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* PATH 里的非法片段跳过 */ }
            }
        }

        return null;
    }

    /// <summary>进程是否提权（UIA 读提权窗口需要，普通权限会拿到空树）。</summary>
    private static bool IsElevated() => Elevation.IsElevated;

    public static Dictionary<string, object?> DocsGet(string? name, string[]? names = null,
        int offset = 0, int limit = 0, string? section = null)
    {
        var requested = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) requested.Add(name.Trim());
        if (names != null)
            requested.AddRange(names.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()));
        if (requested.Count == 0)
            throw new AiToolException("invalid_inputs",
                "缺少文档名：参数名是 name（单个）或 names（最多 5 个），不是 path。");
        if (requested.Count > 5)
            throw new AiToolException("invalid_inputs", "names 一次最多 5 份；更多请分次读。");
        if (!string.IsNullOrWhiteSpace(section) && requested.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            throw new AiToolException("invalid_inputs", "section 只用于单个 name；批量读请分次。");

        var docs = requested
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(item => DocSlice(item, offset, limit, section))
            .ToList();

        if (docs.Count == 1)
        {
            Dictionary<string, object?> single = docs[0];
            single["version"] = KnowledgePack.VersionText;
            return single;
        }

        return new Dictionary<string, object?>
        {
            ["version"] = KnowledgePack.VersionText,
            ["count"] = docs.Count,
            ["docs"] = docs,
        };
    }

    /// <summary>
    /// 读一份知识文件。三种形态：
    /// 只取一节（<paramref name="section"/>）；默认回页首 + 小节清单（带字数）；<c>api</c> / <c>format</c> /
    /// <c>format-full</c> / <c>units</c> / <c>units/…</c> 与不带小节的文件回整页。offset / limit 显式给定时按行切整页（0 基）。
    /// </summary>
    private static Dictionary<string, object?> DocSlice(string name, int offset, int limit, string? section)
    {
        string key = name.Trim().ToLowerInvariant();
        string content;
        try
        {
            content = KnowledgePack.Read(key);
        }
        catch (ArgumentException ex)
        {
            throw new AiToolException("unknown_doc",
                ex.Message + "；参数名是 name，不是 path。");
        }

        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        IReadOnlyList<KnowledgePack.KnowledgeSection> sections = KnowledgePack.SectionsOf(content);
        if (!string.IsNullOrWhiteSpace(section))
            return SectionResult(key, sections, section.Trim(), offset, limit);

        if (offset > 0 || limit > 0 || sections.Count == 0 || WholePage(key))
            return SliceResult(key, lines, offset, limit, null);

        return new Dictionary<string, object?>
        {
            ["name"] = key,
            ["kind"] = "outline",
            ["total"] = content.Replace("\r\n", "\n").Length,
            ["head"] = KnowledgePack.HeadOf(content),
            ["sections"] = sections.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["title"] = item.Title,
                ["chars"] = item.Chars,
            }).ToList(),
            ["hint"] = $"取一节：docs_get(\"{key}\", section=\"<id>\")。",
        };
    }

    /// <summary>整页返回的例外：快照格式、完整格式、单元目录与单卡；<c>api</c> 本身已是索引页。</summary>
    private static bool WholePage(string key) =>
        key is "format" or "format-full" or "units" or "api" ||
        key.StartsWith("units/", StringComparison.Ordinal);

    private static Dictionary<string, object?> SectionResult(string key,
        IReadOnlyList<KnowledgePack.KnowledgeSection> sections, string wanted, int offset, int limit)
    {
        string anchor = KnowledgePack.AnchorOf(wanted);
        KnowledgePack.KnowledgeSection? found = sections.FirstOrDefault(item =>
            string.Equals(item.Id, anchor, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Id, wanted, StringComparison.OrdinalIgnoreCase));
        if (found == null)
        {
            string available = sections.Count == 0
                ? "无（整页读，不要传 section）"
                : string.Join(" / ", sections.Select(item => item.Id));
            throw new AiToolException("unknown_section",
                $"未知小节：{key} 没有「{wanted}」。可用：{available}。");
        }

        Dictionary<string, object?> result = SliceResult(key, found.Content.Split('\n'), offset, limit, found);
        result["section"] = found.Id;
        result["title"] = found.Title;
        return result;
    }

    /// <summary>按行切片：offset 是 0 基行号，limit=0 = 从 offset 读到末尾。</summary>
    private static Dictionary<string, object?> SliceResult(string key, string[] lines, int offset, int limit,
        KnowledgePack.KnowledgeSection? section)
    {
        int total = lines.Length;
        if (offset < 0) offset = 0;
        if (offset > 0 && offset >= total)
            throw new AiToolException("precondition",
                $"offset={offset} 越界：{(section == null ? key : key + " 的 " + section.Id)} 只有 {total} 行" +
                $"（可用 0..{Math.Max(0, total - 1)}）。");

        int take = limit <= 0 ? total - offset : Math.Min(limit, total - offset);
        string slice = string.Join("\n", lines.Skip(offset).Take(take));
        bool more = offset + take < total;
        return new Dictionary<string, object?>
        {
            ["name"] = key,
            ["total"] = total,
            ["offset"] = offset,
            ["limit"] = limit <= 0 ? null : take,
            ["hasMore"] = more,
            ["nextOffset"] = more ? offset + take : null,
            ["content"] = slice,
        };
    }

    /// <summary>
    /// 动作单元索引。<c>in</c> / <c>out</c> 是这个单元的输入 / 输出**类型**（去重、排序，兼作数量；为空时不出现），
    /// <c>produces</c> / <c>consumes</c> 按类型反查（「谁会产数字」「谁能吃文本」）。
    /// 类型名与 <c>units_get</c> 的 <c>type</c> 字段同一套（<see cref="KnowledgePack.MachineName"/>），
    /// 类型不明写 <c>any</c>。
    /// </summary>
    /// <remarks>
    /// 反查是 <b>OR</b>：写 <c>produces: "number,list"</c> = 产数字**或**产列表。与 <paramref name="query"/> 是 AND。
    /// 这里刻意不返回参数级细节（名字 / 必填 / 默认值）——那是 <c>ltools_units_get</c> 的活，
    /// 索引只回答「去哪儿找」，回答得越多越像一份要全量读的目录。
    /// </remarks>
    public static Dictionary<string, object?> UnitsList(
        string? query, string? produces = null, string? consumes = null,
        int limit = 30, int offset = 0, bool brief = true, string? fields = null)
    {
        query = (query ?? "").Trim();
        HashSet<string> wantProduced = ParseTypes(produces);
        HashSet<string> wantConsumed = ParseTypes(consumes);
        int start = Math.Max(0, offset);

        var all = StepRegistry.Default.Units
            .Where(u => query.Length == 0
                        || u.Spec.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || KnowledgePack.AliasesOf(u.Spec.Key).Any(alias =>
                            alias.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || query.Contains(alias, StringComparison.OrdinalIgnoreCase)))
            .Select(u => new
            {
                Spec = u.Spec,
                In = Types(u.Spec.Inputs.Select(i => i.Type)),
                Out = Types(u.Spec.Outputs.Select(o => o.Type)),
            })
            .Where(u => wantProduced.Count == 0 || u.Out.Any(wantProduced.Contains))
            .Where(u => wantConsumed.Count == 0 || u.In.Any(wantConsumed.Contains))
            .OrderBy(u => UnitCategories.Rank(u.Spec.Category))
            .ThenBy(u => u.Spec.Category, StringComparer.Ordinal)
            .ThenBy(u => u.Spec.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int total = all.Count;
        int take = limit <= 0 ? total : Math.Min(limit, total);
        var page = all.Skip(start).Take(take)
            .Select(u =>
            {
                KnowledgePack.Cards.TryGetValue(u.Spec.Key, out KnowledgePack.UnitCard? card);
                // 默认只给「找键」要用的：键 / 一句摘要 / 输入输出类型。
                // 名称 / 分类 / 必填 / 说明留给 brief=false；参数细节去 units_get / 单卡。
                var row = new Dictionary<string, object?>
                {
                    ["key"] = u.Spec.Key,
                    ["summary"] = Trim(card?.Summary ?? u.Spec.Description, 40),
                };
                if (u.In.Count > 0) row["in"] = u.In;
                if (u.Out.Count > 0) row["out"] = u.Out;
                if (u.Spec.RequiresHuman) row["requiresHuman"] = true;
                if (AiProbe.IsProbeable(u.Spec.Key)) row["probeable"] = true;

                if (!brief)
                {
                    // 详细索引：名称 / 分类 / 必填 / kind / description / 关键参数 / 示例 / 别名。
                    row["name"] = u.Spec.Name;
                    row["category"] = u.Spec.Category;
                    row["required"] = u.Spec.Inputs.Where(input => input.Required).Select(input => input.Key).ToList();
                    row["kind"] = u.Spec.Kind.ToString();
                    row["description"] = u.Spec.Description;
                    row["hasExample"] = card?.Example != null;
                    row["keyParams"] = u.Spec.Inputs
                        .Where(input => input.Required)
                        .Concat(u.Spec.Inputs.Where(input => !input.Required))
                        .Take(3)
                        .Select(input => input.Key)
                        .ToList();
                    if (card is { Aliases.Count: > 0 }) row["aliases"] = card.Aliases;
                }

                return SelectFields(row, fields);
            })
            .ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = page.Count,
            ["total"] = total,
            ["limit"] = limit <= 0 ? null : take,
            ["offset"] = start,
            ["hasMore"] = start + page.Count < total,
            ["units"] = page,
        };
    }

    /// <summary>列表类工具的字段裁剪：`fields=a,b,c` 只留这些键（未知键忽略；空 = 全给）。</summary>
    internal static Dictionary<string, object?> SelectFields(Dictionary<string, object?> row, string? fields)
    {
        if (string.IsNullOrWhiteSpace(fields)) return row;
        var keep = new HashSet<string>(
            fields.Split(new[] { ',', ' ', '|', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);
        return row.Where(pair => keep.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private static string Trim(string? text, int max)
    {
        string value = (text ?? "").Trim().Replace('\n', ' ');
        return value.Length <= max ? value : value[..max] + "…";
    }

    /// <summary>把 <c>"number, list"</c> 解析成类型名集合（大小写不敏感，<c>,</c> / <c>|</c> / 空白都认）。</summary>
    private static HashSet<string> ParseTypes(string? text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return set;

        foreach (string part in text.Split(new[] { ',', '|', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            set.Add(part.Trim());
        return set;
    }

    /// <summary>一组声明类型 → 去重排序的类型名（类型不明按 <c>any</c>）。</summary>
    private static List<string> Types(IEnumerable<ValueKind?> kinds) =>
        kinds.Select(KnowledgePack.MachineName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>取一个单元；默认精简卡，<c>sections=full</c> 给完整旧字段。</summary>
    public static Dictionary<string, object?> UnitsGet(string key, string? sections = null) =>
        UnitsCard(key, sections);

    /// <summary>批量取精简卡（最多 20 个，去重后按请求顺序）。</summary>
    public static Dictionary<string, object?> UnitsGetBatch(string? key, string[]? keys, string? sections = null)
    {
        if (keys is not { Length: > 0 })
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new AiToolException("invalid_inputs", "给 key（单个）或 keys[]（≤20 个）。");
            return UnitsCard(key, sections);
        }

        if (keys.Length > 20)
            throw new AiToolException("invalid_inputs", "keys 一次最多 20 个；更多请分次取。");

        var units = new List<Dictionary<string, object?>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in keys)
        {
            string trimmed = (item ?? "").Trim();
            if (trimmed.Length == 0 || !seen.Add(trimmed)) continue;
            units.Add(UnitsCard(trimmed, sections));
        }

        return new Dictionary<string, object?>
        {
            ["count"] = units.Count,
            ["units"] = units,
        };
    }

    private static Dictionary<string, object?> UnitsCard(string key, string? sections)
    {
        (UnitSpec spec, KnowledgePack.UnitCard? card) = ResolveUnit(key);
        string mode = (sections ?? "").Trim().ToLowerInvariant();
        if (mode.Length == 0 || mode == "compact")
            return KnowledgePack.CompactCard(spec);

        var payload = FullCard(spec, card);
        if (mode == "full") return payload;

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "key", "name", "category", "kind", "summary", "required", "oneLine",
        };
        foreach (string section in sections!.Split(new[] { ',', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries))
            keep.Add(section.Trim());

        return payload
            .Where(pair => keep.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private static (UnitSpec Spec, KnowledgePack.UnitCard? Card) ResolveUnit(string key)
    {
        key = (key ?? "").Trim();
        if (!StepRegistry.Default.TryGet(key, out var unit))
        {
            string? alias = KnowledgePack.UnitOfAlias(key);
            if (alias != null && StepRegistry.Default.TryGet(alias, out var aliased)) unit = aliased;
            else
            {
                string extra = alias == null ? "" : $"（「{key}」是别名，对应 {alias}）";
                throw new AiToolException("unknown_unit", $"未知的动作单元：{key}{extra}（先用 ltools_units_list 查）");
            }
        }

        var spec = unit.Spec;
        KnowledgePack.Cards.TryGetValue(spec.Key, out KnowledgePack.UnitCard? card);
        return (spec, card);
    }

    /// <summary>`sections=full` 的完整规格：保留旧字段（含 hint / visibleWhen / optionParams / specialValues）。</summary>
    private static Dictionary<string, object?> FullCard(UnitSpec spec, KnowledgePack.UnitCard? card)
    {
        var payload = new Dictionary<string, object?>
        {
            ["key"] = spec.Key,
            ["name"] = spec.Name,
            ["category"] = spec.Category,
            ["kind"] = spec.Kind.ToString(),
            ["summary"] = card?.Summary ?? spec.Description,
            ["oneLine"] = KnowledgePack.OneLine(spec),
            ["required"] = spec.Inputs.Where(input => input.Required).Select(input => input.Key).ToList(),
            ["aliases"] = card is { Aliases.Count: > 0 } ? card.Aliases : null,
            ["body"] = spec.Body.ToString(),
            ["conditions"] = spec.Conditioned,
            ["condition"] = spec.Conditioned
                ? new Dictionary<string, object?>
                {
                    ["ops"] = FlowUnits.Compare.Ops,
                    ["needsRight"] = FlowUnits.Compare.BinaryOps,
                }
                : null,
            ["dynamicInputs"] = spec.DynamicInputs,
            ["requiresHuman"] = spec.RequiresHuman,
            ["failures"] = spec.Failures.Select(kind => ActionErrors.KeyOf(kind) ?? "aborted").ToList(),
            ["probeable"] = AiProbe.IsProbeable(spec.Key),
            ["description"] = spec.Description,
            ["inputs"] = spec.Inputs.Select(input => new Dictionary<string, object?>
            {
                ["key"] = input.Key,
                ["label"] = input.Label,
                ["type"] = input.Type?.ToString(),
                ["editor"] = input.Editor.ToString(),
                ["required"] = input.Required,
                ["default"] = input.Default,
                ["visibleWhen"] = input.VisibleWhen,
                ["options"] = input.Options,
                ["labels"] = input.Labels,
                ["raw"] = input.Raw,
                ["description"] = input.Description,
                ["hint"] = InputHint.Of(input),
                // 特殊值：0 / -1 / 留空这类会换语义的取值，界面下拉与这里同一份声明
                ["specialValues"] = input.SpecialValues is { Count: > 0 } specials
                    ? specials.Select(v => new Dictionary<string, object?>
                    {
                        ["label"] = v.Label,
                        ["value"] = v.Value,
                        ["description"] = v.Description,
                    }).ToList()
                    : null,
                // 选项参数：驱动键本身给出「选项 → 启用了哪些参数」，其余参数给出「我由哪些选项启用」。
                ["optionParams"] = input.OptionParams is { Count: > 0 }
                    ? input.OptionParams.ToDictionary(p => p.Key, p => (object?)p.Value.ToList())
                    : null,
                ["enabledWhen"] = OptionScope(input, spec),
            }).ToList(),
            ["outputs"] = spec.Outputs.Select(output => new Dictionary<string, object?>
            {
                ["key"] = output.Key,
                ["label"] = output.Label,
                ["type"] = output.Type?.ToString(),
                ["defaultVariable"] = OutputNaming.Suggest(spec.Key, output),
                ["description"] = output.Description,
            }).ToList(),
        };

        // 「调用子动作」的参数名来自用户的子动作库（参数名 = 输入变量名），
        // 动作单元声明里只有一个 subAction，不一起给出签名就只能瞎猜。
        if (string.Equals(spec.Key, "sub.run", StringComparison.OrdinalIgnoreCase))
            payload["subActions"] = SubActionStore.LoadAll().Select(Signature).ToList();

        if (card is not null)
        {
            if (card.Example is not null) payload["example"] = card.Example;
            if (card.Pitfalls.Count > 0) payload["pitfalls"] = card.Pitfalls;
            if (card.KnowledgeRefs.Count > 0) payload["knowledgeRefs"] = card.KnowledgeRefs;
        }

        return payload;
    }

    /// <summary>
    /// 这个参数由「哪个选项参数的哪些值」启用（<c>null</c> = 不受选项管，任何选项下都可见）。
    /// 与 <c>units_get</c> 的 <c>enabledWhen</c> 同源（<see cref="KnowledgePack.EnabledOptions"/>），别各算一遍。
    /// </summary>
    private static Dictionary<string, object?>? OptionScope(InputSpec input, UnitSpec spec)
    {
        var options = KnowledgePack.EnabledOptions(input, spec);
        if (options.Count == 0) return null;

        return new Dictionary<string, object?>
        {
            ["key"] = KnowledgePack.OptionDriver(spec)?.Key,
            ["in"] = options,
        };
    }

    /// <summary>
    /// 只读浏览器工具：不带定位器给页面大纲，带定位器给元素详情，带 fields 批量取字段。
    /// </summary>
    /// <remarks>
    /// 与真跑共用「允许 AI 真跑」开关：它会连上用户正在用的浏览器（读取页面），
    /// 不是纯本地计算。错误码沿用扩展的 <c>notfound</c> / <c>precondition</c> / <c>timeout</c>。
    /// </remarks>
    public static Dictionary<string, object?> BrowserInspect(string? session, string? locator,
        JsonElement? fields, int? tab, int limit)
    {
        JsonNode? fieldNode = null;
        if (fields is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new AiToolException("invalid_fields",
                    "fields 必须是 JSON 对象：{\"字段\":\"子元素选择器@属性\"}");
            fieldNode = JsonNode.Parse(element.GetRawText());
        }

        return BrowserCall(() => BrowserProbe.Inspect(session, locator, fieldNode, tab, limit));
    }

    /// <summary>直接打开 / 导航一个网页（探索用，不是动作步骤）。</summary>
    public static Dictionary<string, object?> BrowserOpen(string? session, string? url,
        bool newTab, bool waitLoad, int timeoutMs) =>
        BrowserCall(() => BrowserNavigation.Open(session, url, newTab, waitLoad, timeoutMs));

    /// <summary>直接列出 / 激活 / 关闭浏览器标签页（探索用）。</summary>
    public static Dictionary<string, object?> BrowserTabs(string? session, string? action, int? tab) =>
        BrowserCall(() => BrowserNavigation.Tabs(session, action, tab, 15_000));

    /// <summary>三个直连浏览器工具共用的「真跑开关 + 错误翻译」。</summary>
    private static Dictionary<string, object?> BrowserCall(Func<JsonNode?> body)
    {
        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」。");

        try
        {
            return JsonPayload(body());
        }
        catch (BrowserException ex)
        {
            throw new AiToolException(ex.Code, ex.Message);
        }
        catch (ActionException ex)
        {
            throw new AiToolException(ActionErrors.KeyOf(ex.Kind) ?? "precondition", ex.Message);
        }
    }

    private static Dictionary<string, object?> JsonPayload(JsonNode? node)
    {
        var payload = new Dictionary<string, object?>();
        if (node is JsonObject obj)
            foreach (KeyValuePair<string, JsonNode?> pair in obj) payload[pair.Key] = pair.Value;
        return payload;
    }

    private sealed record ActionRow(string Id, string Name, string Icon, int? StepCount, bool IsMacro,
        string? MacroData);

    public static Dictionary<string, object?> ActionsList(string? query, int limit, string? fields = null)
    {
        query = (query ?? "").Trim();
        limit = Math.Clamp(limit, 1, 500);

        // 只在 UI 线程上取快照（含那段 data 的字符串引用）；解析宏数据放到外面，别冻界面。
        var rows = AiUi.Run(() => ActionRegistry.All
            .Where(a => query.Length == 0
                        || a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || a.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Name, StringComparer.CurrentCulture)
            .Take(limit)
            .Select(a =>
            {
                Step? macro = MacroAction.StepOf(a.Program);
                return new ActionRow(a.Id, a.Name, a.Icon ?? "", a.Program?.Steps.Count, macro != null,
                    macro == null ? null : ProgramWalker.LiteralText(macro, MacroAction.DataKey));
            })
            .ToList());

        var actions = rows.Select(row =>
        {
            var item = new Dictionary<string, object?>
            {
                ["id"] = row.Id,
                ["name"] = row.Name,
                ["icon"] = row.Icon,
                ["type"] = row.IsMacro ? "macro" : "action",
                ["stepCount"] = row.StepCount,
            };

            if (row.IsMacro)
            {
                string? data = row.MacroData;
                int chars = data?.Length ?? 0;
                int? events = null;
                int? duration = null;

                // 超过 1 MB 的数据不解析：解析只为给个摘要，别让一次列表把大动作整份读一遍。
                if (chars > 0 && chars <= 1_000_000 && MacroData.Parse(data) is { } macro)
                {
                    events = macro.Events.Count;
                    duration = macro.DurationMs;
                }

                item["macro"] = new Dictionary<string, object?>
                {
                    ["events"] = events,
                    ["durationMs"] = duration,
                    ["dataChars"] = chars,
                };
            }

            return SelectFields(item, fields);
        }).ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = actions.Count,
            ["actions"] = actions,
        };
    }

    public static Dictionary<string, object?> ActionsGet(string id, string? view = null)
    {
        id = (id ?? "").Trim();
        var action = AiUi.Run(() => ActionRegistry.FindById(id))
            ?? throw new AiToolException("not_found", $"正式动作不存在：{id}");

        var program = AiUi.Run(() => action.Program?.Clone());
        string mode = (view ?? "full").Trim().ToLowerInvariant();

        if (mode == "summary")
        {
            var steps = new List<(Step Step, string Path, string Label, int Depth)>();
            if (program != null) ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);

            return new Dictionary<string, object?>
            {
                ["id"] = action.Id,
                ["name"] = action.Name,
                ["icon"] = action.Icon,
                ["type"] = MacroAction.IsMacro(action) ? "macro" : "action",
                ["description"] = program?.Description ?? "",
                ["stepCount"] = steps.Count,
                ["variables"] = program?.Variables.Select(v => (object?)new Dictionary<string, object?>
                {
                    ["key"] = v.Key,
                    ["type"] = v.Type.ToString(),
                    ["direction"] = v.Direction.ToString(),
                }).ToList() ?? new List<object?>(),
                ["steps"] = steps.Select((item, index) => (object?)new Dictionary<string, object?>
                {
                    ["index"] = index + 1,
                    ["path"] = item.Path,
                    ["unit"] = item.Step.Unit,
                    ["name"] = UnitName(item.Step.Unit),
                    ["summary"] = StepSummary(item.Step),
                    ["hasChildren"] = item.Step.Body.Count + item.Step.Then.Count + item.Step.Else.Count + item.Step.Elif.Count + item.Step.Branches.Count > 0,
                    ["disabled"] = item.Step.Disabled,
                }).ToList(),
            };
        }

        // 动作自己的目录与文件清单：agent 才知道这个动作带没带脚本 / 模板图（正式动作只读，别去写它）。
        string? filesDir = AiUi.Run(() => ActionStore.ResourceRootFor(action.Id));
        string? dir = string.IsNullOrEmpty(filesDir) ? null : Path.GetDirectoryName(filesDir);
        var files = new List<object>();
        if (!string.IsNullOrEmpty(filesDir) && Directory.Exists(filesDir))
        {
            foreach (string file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    files.Add(new Dictionary<string, object?>
                    {
                        ["name"] = Path.GetRelativePath(filesDir, file).Replace('\\', '/'),
                        ["bytes"] = new FileInfo(file).Length,
                    });
                }
                catch { /* 单个文件读不到时跳过 */ }
            }
        }

        return new Dictionary<string, object?>
        {
            ["id"] = action.Id,
            ["name"] = action.Name,
            ["icon"] = action.Icon,
            ["type"] = MacroAction.IsMacro(action) ? "macro" : "action",
            ["dir"] = dir,
            ["files"] = files,
            ["program"] = program,
        };
    }

    private static string UnitName(string key) =>
        StepRegistry.Default.TryGet(key, out IStepUnit unit) ? unit.Spec.Name : key;

    /// <summary>一行摘要：取前两个参数（字面量或 ${变量}），太长就截断。</summary>
    private static string StepSummary(Step step)
    {
        if (step.In.Count == 0) return step.Note ?? "";
        var parts = new List<string>();
        foreach (var pair in step.In.Take(2))
        {
            string value = pair.Value.Kind == StepArgKind.variable
                ? "${" + pair.Value.VariablePath + "}"
                : pair.Value.Literal.AsText();
            if (value.Length > 40) value = value[..40] + "…";
            parts.Add($"{pair.Key}={value}");
        }

        string text = string.Join(" ", parts);
        return step.Note is { Length: > 0 } note ? note + " · " + text : text;
    }

    public static Dictionary<string, object?> SubActionsList(string? query, int limit, string? fields = null)
    {
        query = (query ?? "").Trim();
        limit = Math.Clamp(limit, 1, 200);

        var rows = SubActionStore.LoadAll()
            .Where(d => query.Length == 0
                        || d.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || (d.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
                        || d.Variables.Any(v => (v.Key ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(limit)
            .Select(d =>
            {
                var row = Signature(d);
                row["icon"] = d.Icon;
                row["description"] = d.Description;
                row["stepCount"] = d.Steps.Count;
                return SelectFields(row, fields);
            })
            .ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = rows.Count,
            ["subActions"] = rows,
        };
    }

    public static Dictionary<string, object?> SubActionsGet(string id)
    {
        id = (id ?? "").Trim();
        var def = SubActionStore.Load(id)
            ?? throw new AiToolException("not_found", $"子动作不存在：{id}");

        return new Dictionary<string, object?>
        {
            ["id"] = def.Id,
            ["name"] = def.Name,
            ["icon"] = def.Icon,
            ["description"] = def.Description,
            ["revision"] = SubActionStore.Revision(def.Id),
            ["inputs"] = def.Variables
                .Where(v => v.Direction == VariableDirection.input)
                .Select(v => v.Key)
                .ToList(),
            ["outputs"] = def.Variables
                .Where(v => v.Direction == VariableDirection.output)
                .Select(v => v.Key)
                .ToList(),
            ["usedBy"] = SubActionStore.FindReferences(def.Id)
                .Select(r => new Dictionary<string, object?>
                {
                    ["kind"] = r.Kind.ToString(),
                    ["name"] = r.OwnerName,
                    ["where"] = r.Where,
                })
                .ToList(),
            ["files"] = SubActionStore.ListFiles(def.Id)
                .Select(f => new Dictionary<string, object?>
                {
                    ["name"] = f.Name,
                    ["bytes"] = f.Bytes,
                })
                .ToList(),
            ["program"] = def.Clone(),
        };
    }

}
