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
            ["lastError"] = McpServer.LastError ?? settings.LastError,
            ["browser"] = BrowserInfo(),
            ["environment"] = EnvironmentInfo(),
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

    public static Dictionary<string, object?> DocsGet(string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (name.Length == 0) name = "format";
        return new Dictionary<string, object?>
        {
            ["name"] = name,
            ["version"] = KnowledgePack.VersionText,
            ["content"] = KnowledgePack.Read(name),
        };
    }

    /// <summary>
    /// 动作单元索引。<c>in</c> / <c>out</c> 是这个单元的输入 / 输出**类型**（去重、排序，兼作数量），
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
        string? query, string? produces = null, string? consumes = null)
    {
        query = (query ?? "").Trim();
        HashSet<string> wantProduced = ParseTypes(produces);
        HashSet<string> wantConsumed = ParseTypes(consumes);

        var units = StepRegistry.Default.Units
            .Where(u => query.Length == 0
                        || u.Spec.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || u.Spec.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(u => new
            {
                Spec = u.Spec,
                In = Types(u.Spec.Inputs.Select(i => i.Type)),
                Out = Types(u.Spec.Outputs.Select(o => o.Type)),
            })
            .Where(u => wantProduced.Count == 0 || u.Out.Any(wantProduced.Contains))
            .Where(u => wantConsumed.Count == 0 || u.In.Any(wantConsumed.Contains))
            .OrderBy(u => u.Spec.Category, StringComparer.Ordinal)
            .ThenBy(u => u.Spec.Key, StringComparer.OrdinalIgnoreCase)
            .Select(u => new Dictionary<string, object?>
            {
                ["key"] = u.Spec.Key,
                ["name"] = u.Spec.Name,
                ["category"] = u.Spec.Category,
                ["kind"] = u.Spec.Kind.ToString(),
                ["requiresHuman"] = u.Spec.RequiresHuman,
                ["probeable"] = AiProbe.IsProbeable(u.Spec.Key) ? true : null,
                ["description"] = u.Spec.Description,
                ["in"] = u.In,
                ["out"] = u.Out,
            })
            .ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = units.Count,
            ["units"] = units,
        };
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

    public static Dictionary<string, object?> UnitsGet(string key)
    {
        key = (key ?? "").Trim();
        if (!StepRegistry.Default.TryGet(key, out var unit))
            throw new AiToolException("unknown_unit", $"未知的动作单元：{key}（先用 ltools_units_list 查）");

        var spec = unit.Spec;
        var payload = new Dictionary<string, object?>
        {
            ["key"] = spec.Key,
            ["name"] = spec.Name,
            ["category"] = spec.Category,
            ["kind"] = spec.Kind.ToString(),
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
                // 以前这里一个字段都没有，agent 只能猜「单击要不要写 dx」。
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
                "真跑没有启用：先在 设置 → AI 接入 打开「允许 AI 真跑」。");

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

    public static Dictionary<string, object?> ActionsList(string? query, int limit)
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

            return item;
        }).ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = actions.Count,
            ["actions"] = actions,
        };
    }

    public static Dictionary<string, object?> ActionsGet(string id)
    {
        id = (id ?? "").Trim();
        var action = AiUi.Run(() => ActionRegistry.FindById(id))
            ?? throw new AiToolException("not_found", $"正式动作不存在：{id}");

        var program = AiUi.Run(() => action.Program?.Clone());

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

    public static Dictionary<string, object?> SubActionsList(string? query, int limit)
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
                return row;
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
