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
        };
    }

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

        // 常用目录：agent 自己拼路径最容易写错（dev 落仓库根、发布落 app/ 的上级数据根，还可能被便携目录挪走）。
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

    /// <summary>知识入口：<c>name</c> 读页 / 大纲 / 单节，<c>query</c> 检索；两者二选一。</summary>
    public static Dictionary<string, object?> Knowledge(string? name, string? query, string? section, bool regex)
    {
        KnowledgePack.Ensure();
        bool named = !string.IsNullOrWhiteSpace(name);
        if (named == !string.IsNullOrWhiteSpace(query))
            throw new AiToolException("invalid_inputs",
                "name（读页：rules / api / skills/名 / fields/名）与 query（检索）二选一。");
        if (!named)
        {
            if (!string.IsNullOrWhiteSpace(section))
                throw new AiToolException("invalid_inputs", "section 只配 name（读页时切小节），检索不切节。");
            return Search(query!, regex);
        }

        return Page(name!, section);
    }

    /// <summary>
    /// 读一页知识：给 <paramref name="section"/> 只回那一节；任务手册、<c>api</c> 与没有 <c>##</c> 的页回整页，
    /// 其余先回小节清单（带字数）让模型按节读。
    /// </summary>
    private static Dictionary<string, object?> Page(string name, string? section)
    {
        string key = name.Trim().ToLowerInvariant();
        string content;
        try
        {
            content = KnowledgePack.Read(key);
        }
        catch (ArgumentException ex)
        {
            throw new AiToolException("unknown_doc", ex.Message);
        }

        IReadOnlyList<KnowledgePack.KnowledgeSection> sections = KnowledgePack.SectionsOf(content);
        if (!string.IsNullOrWhiteSpace(section))
        {
            string wanted = section.Trim();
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

            return new Dictionary<string, object?>
            {
                ["kind"] = "page",
                ["name"] = key,
                ["section"] = found.Id,
                ["title"] = found.Title,
                ["content"] = found.Content,
            };
        }

        if (sections.Count == 0 || WholePage(key))
        {
            return new Dictionary<string, object?>
            {
                ["kind"] = "page",
                ["name"] = key,
                ["content"] = content,
            };
        }

        return new Dictionary<string, object?>
        {
            ["kind"] = "outline",
            ["name"] = key,
            ["sections"] = sections.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["title"] = item.Title,
                ["chars"] = item.Chars,
            }).ToList(),
            ["hint"] = $"取一节：knowledge(name=\"{key}\", section=\"<id>\")。",
        };
    }

    /// <summary>整页返回的页：任务手册（<c>skills/*</c>）与 API 索引本身是索引页。</summary>
    private static bool WholePage(string key) =>
        key == "api" || key.StartsWith("skills/", StringComparison.Ordinal);

    /// <summary>
    /// 知识根只读检索：默认按词检索（空白 / <c>|</c> / 逗号 / <c>、</c> 切词，任一命中即入选，
    /// 命中词多的排前面）；<paramref name="regex"/>=true 时整串按正则。回相对路径 + 行号 + 文本。
    /// </summary>
    private static Dictionary<string, object?> Search(string query, bool regex)
    {
        const int limit = 12;
        string needle = query.Trim();
        if (needle.Length == 0)
            throw new AiToolException("invalid_inputs", "query 不能为空。");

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

        List<string> tokens = regex ? new List<string>() : QueryTokens(needle);
        string root = Path.GetFullPath(KnowledgePack.Dir);
        var hits = new List<(int Tokens, string Name, int Line, string Text)>();
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(root, file).Replace('\\', '/');
            // 只查知识正文与卡片：.manifest.json / .version 是元数据，命中的是哈希噪音。
            if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && name != "units/cards.json") continue;

            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { continue; }

            for (int i = 0; i < lines.Length; i++)
            {
                int matched;
                try
                {
                    matched = pattern != null
                        ? pattern.IsMatch(lines[i]) ? 1 : 0
                        : tokens.Count(token => lines[i].Contains(token, StringComparison.OrdinalIgnoreCase));
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
                {
                    continue;
                }

                if (matched == 0) continue;
                string text = lines[i].Trim();
                if (text.Length > 300) text = text[..300] + "…";
                hits.Add((matched, name, i + 1, text));
            }
        }

        int total = hits.Count;
        var matches = hits
            .OrderByDescending(hit => hit.Tokens)
            .ThenBy(hit => KnowledgeRank(hit.Name))
            .ThenBy(hit => hit.Name, StringComparer.Ordinal)
            .ThenBy(hit => hit.Line)
            .Take(limit)
            .Select(hit => new Dictionary<string, object?>
            {
                ["name"] = hit.Name,
                ["line"] = hit.Line,
                ["text"] = hit.Text,
            })
            .ToList();

        return new Dictionary<string, object?>
        {
            ["kind"] = "search",
            ["count"] = matches.Count,
            ["total"] = total,
            ["hasMore"] = total > matches.Count,
            ["matches"] = matches,
        };
    }

    /// <summary>检索词：空白 / <c>|</c> / 半角与全角逗号 / <c>、</c> / 分号切词；去重保序。</summary>
    private static List<string> QueryTokens(string query) =>
        query.Split([' ', '\t', '\r', '\n', '|', ',', '，', '、', ';'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>知识页的类别序：任务手册先于字段 / 规则 / API / 卡片，同分时先给任务手册。</summary>
    private static int KnowledgeRank(string name) =>
        name.StartsWith("skills/", StringComparison.Ordinal) ? 0
        : name == "rules.md" ? 1
        : name.StartsWith("fields/", StringComparison.Ordinal) ? 2
        : name == "api.md" || name.StartsWith("api/", StringComparison.Ordinal) ? 3
        : 4;

    /// <summary>
    /// 动作单元：<c>query</c> / <c>produces</c> / <c>consumes</c> 查索引（默认 30 条），
    /// <c>key</c> / <c>keys</c>（≤20）取规格卡；两组二选一。
    /// </summary>
    /// <remarks>
    /// <c>query</c> 按词切分（空白 / <c>|</c> / 逗号 / <c>、</c>），任一命中即入选，命中词多的排前面。
    /// 索引行的 <c>in</c> / <c>out</c> 是**类型**（去重、排序，兼作数量），不是参数表；参数细节在规格卡。
    /// 反查是 <b>OR</b>：<c>produces: "number,list"</c> = 产数字**或**产列表。与 <paramref name="query"/> 是 AND。
    /// </remarks>
    public static Dictionary<string, object?> Units(string? query, string? key, string[]? keys,
        string? produces, string? consumes, int limit, string? operation = null)
    {
        bool card = !string.IsNullOrWhiteSpace(key) || keys is { Length: > 0 } ||
                    !string.IsNullOrWhiteSpace(operation);
        bool index = !string.IsNullOrWhiteSpace(query) ||
                     !string.IsNullOrWhiteSpace(produces) || !string.IsNullOrWhiteSpace(consumes);
        if (card && index)
            throw new AiToolException("invalid_inputs",
                "查索引用 query / produces / consumes；取规格卡用 key / keys（可配 operation）；两组二选一。");

        return card ? UnitCards(key, keys, operation) : UnitIndex(query, produces, consumes, limit);
    }

    private static Dictionary<string, object?> UnitIndex(string? query, string? produces, string? consumes,
        int limit)
    {
        List<string> tokens = QueryTokens((query ?? "").Trim());
        HashSet<string> wantProduced = ParseTypes(produces);
        HashSet<string> wantConsumed = ParseTypes(consumes);

        var all = StepRegistry.Default.Units
            .Select(unit => new
            {
                Spec = unit.Spec,
                Hits = tokens.Count(token => UnitMatches(unit.Spec, token)),
            })
            .Where(unit => tokens.Count == 0 || unit.Hits > 0)
            .Select(unit => new
            {
                unit.Spec,
                unit.Hits,
                In = Types(unit.Spec.Inputs.Select(i => i.Type)),
                Out = Types(unit.Spec.Outputs.Select(o => o.Type)),
            })
            .Where(u => wantProduced.Count == 0 || u.Out.Any(wantProduced.Contains))
            .Where(u => wantConsumed.Count == 0 || u.In.Any(wantConsumed.Contains))
            .OrderByDescending(u => u.Hits)
            .ThenBy(u => UnitCategories.Rank(u.Spec.Category))
            .ThenBy(u => u.Spec.Category, StringComparer.Ordinal)
            .ThenBy(u => u.Spec.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int total = all.Count;
        int take = limit <= 0 ? total : Math.Min(limit, total);
        // 无检索条件的默认浏览页（30 条）可能一次带出多个模块行；模块操作清单只在
        // 有 query / produces / consumes 的定向检索里给，避免整页超出 3,600 字符预算。
        bool includeOperations = tokens.Count > 0 || wantProduced.Count > 0 || wantConsumed.Count > 0;
        var page = all.Take(take)
            .Select(u =>
            {
                KnowledgePack.Cards.TryGetValue(u.Spec.Key, out KnowledgePack.UnitCard? card);
                // 索引只回「找键」要用的：键 / 一句摘要 / 输入输出类型；参数细节去规格卡。
                var row = new Dictionary<string, object?>
                {
                    ["key"] = u.Spec.Key,
                    ["summary"] = Trim(card?.Summary ?? u.Spec.Description, 40),
                };
                if (u.In.Count > 0) row["in"] = u.In;
                if (u.Out.Count > 0) row["out"] = u.Out;
                if (u.Spec.AnyRequiresHuman) row["requiresHuman"] = true;
                if (AiProbe.IsProbeable(u.Spec.Key)) row["probeable"] = true;
                if (u.Spec.DeclaresOperations)
                {
                    row["defaultOperation"] = u.Spec.DefaultOperation;
                    if (includeOperations)
                        row["operations"] = u.Spec.Operations.Select(operation => operation.Key).ToList();
                }
                return row;
            })
            .ToList();

        return new Dictionary<string, object?>
        {
            ["categories"] = CategoryLine(),
            ["count"] = page.Count,
            ["total"] = total,
            ["hasMore"] = page.Count < total,
            ["units"] = page,
        };
    }

    /// <summary>索引顶部的一行分类计数（替代已删除的目录页；不逐行加分类，免得超 3,600）。</summary>
    private static string CategoryLine() =>
        string.Join(" · ", StepRegistry.Default.Units
            .GroupBy(unit => unit.Spec.Category)
            .OrderBy(group => UnitCategories.Rank(group.Key))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key} {group.Count()}"));

    /// <summary>一个检索词是否命中单元：键 / 名称 / 分类 / 说明 / 别名 / 操作（键 / 中文名 / 说明 / 关键词）。</summary>
    private static bool UnitMatches(UnitSpec spec, string token) =>
        spec.Key.Contains(token, StringComparison.OrdinalIgnoreCase)
        || spec.Name.Contains(token, StringComparison.OrdinalIgnoreCase)
        || spec.Category.Contains(token, StringComparison.OrdinalIgnoreCase)
        || spec.Description.Contains(token, StringComparison.OrdinalIgnoreCase)
        || KnowledgePack.AliasesOf(spec.Key).Any(alias =>
            alias.Contains(token, StringComparison.OrdinalIgnoreCase))
        || spec.Operations.Any(operation =>
            operation.Key.Contains(token, StringComparison.OrdinalIgnoreCase)
            || operation.Label.Contains(token, StringComparison.OrdinalIgnoreCase)
            || operation.Description.Contains(token, StringComparison.OrdinalIgnoreCase)
            || operation.Keywords.Any(keyword => keyword.Contains(token, StringComparison.OrdinalIgnoreCase)));

    private static Dictionary<string, object?> UnitCards(string? key, string[]? keys, string? operation)
    {
        var requested = new List<string>();
        if (!string.IsNullOrWhiteSpace(key)) requested.Add(key.Trim());
        if (keys != null)
            requested.AddRange(keys.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()));
        if (requested.Count == 0)
            throw new AiToolException("invalid_inputs", "给 key（单个）、keys[]（≤20 个）或 key + operation。");
        if (requested.Count > 20)
            throw new AiToolException("invalid_inputs", "keys 一次最多 20 个；更多请分次取。");
        if (!string.IsNullOrWhiteSpace(operation) && requested.Count != 1)
            throw new AiToolException("invalid_inputs", "operation 只能配合单个 key（或 key 写 unit#operation）。");

        var units = new List<Dictionary<string, object?>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool single = requested.Count == 1 && !string.IsNullOrWhiteSpace(operation);
        foreach (string item in requested)
        {
            string unitKey = item;
            string? operationKey = single ? operation!.Trim() : null;
            int hash = item.IndexOf('#');
            if (hash >= 0)
            {
                unitKey = item[..hash].Trim();
                string inline = item[(hash + 1)..].Trim();
                if (inline.Length > 0) operationKey = inline;
            }

            string seenKey = UnitCatalogTokenKey(unitKey, operationKey);
            if (!seen.Add(seenKey)) continue;

            (UnitSpec spec, _) = ResolveUnit(unitKey);
            if (operationKey != null)
            {
                if (!spec.DeclaresOperations)
                    throw new AiToolException("invalid_inputs",
                        $"「{spec.Key}」没有声明 Operations（操作表），不能按 operation 取卡");
                OperationSpec op = spec.Operation(operationKey)
                    ?? throw new AiToolException("unknown_operation",
                        $"未知操作：{spec.Key} {operationKey}（可选：{string.Join(" / ", spec.Operations.Select(o => o.Key))}）");
                units.Add(KnowledgePack.CompactOperationCard(spec, op));
            }
            else
            {
                units.Add(KnowledgePack.CompactCard(spec));
            }
        }

        return new Dictionary<string, object?>
        {
            ["count"] = units.Count,
            ["units"] = units,
        };
    }

    private static string UnitCatalogTokenKey(string unitKey, string? operationKey) =>
        string.IsNullOrWhiteSpace(operationKey) ? unitKey : $"{unitKey}#{operationKey}";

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
                throw new AiToolException("unknown_unit", $"未知的动作单元：{key}{extra}（先用 ltools_units 查）");
            }
        }

        var spec = unit.Spec;
        KnowledgePack.Cards.TryGetValue(spec.Key, out KnowledgePack.UnitCard? card);
        return (spec, card);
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

    /// <summary>压成一行再截断（索引行的摘要）。</summary>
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
                ["steps"] = steps.Select((item, index) =>
                    (object?)$"{index + 1}. {item.Step.Unit} {UnitName(item.Step.Unit)} · {StepSummary(item.Step)}"
                        .TrimEnd()).ToList(),
            };
        }

        if (mode != "full")
            throw new AiToolException("invalid_inputs", "view 只能是 full 或 summary");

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
            ["text"] = program == null ? null : ProgramText.Write(program),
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
