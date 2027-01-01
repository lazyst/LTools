using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AiGolden;

/// <summary>
/// Golden task 的真实 MCP 客户端执行器：走 HTTP MCP（不是直接调 handler）。
/// </summary>
/// <remarks>
/// <para>
/// 每条任务记录：工具调用数（模型步数）、每次请求 / 回执字符、任务总字符、上下文输入估算与按工具拆解；
/// 另外测 tools/list、guide、units、干净 / 错误 check、真实 run、StepText 往返与真实动作库往返。
/// 结果写进 <c>golden-results.md</c> 与 <c>golden-results.json</c>（按 label 保留多轮，便于前后对比）。
/// </para>
/// <para>
/// 用 <c>--label &lt;名字&gt;</c> 区分轮次（默认「当前」）；基线用 <c>--label "P5 最终"</c>。
/// 写作面只有一种内容参数：任务夹具是整份动作文本（脚本任务是脚本体），
/// 快乐路径 create(text, check=true) → save。
/// </para>
/// </remarks>
internal static class Program
{
    private sealed record GoldenTask(string Name, string Keyword, string Text,
        bool Script = false, bool ColdStart = false, bool Window = false);

    private sealed record CallRow(string Scope, string Tool, int RequestChars, int ReceiptChars);

    private sealed record TaskRow(string Name, int Calls, int KnowledgeCalls, long RequestChars, long ReceiptChars,
        long InputChars, long KnowledgeChars, int? Checks, int? RunOutputs, bool Runnable, int Blocking, string Detail);

    private sealed record ProbeRow(string Name, string Detail, long Chars, bool Ok);

    private sealed record ToolRow(string Tool, long Calls, long RequestChars, long ReceiptChars);

    private sealed class RunReport
    {
        public string Label { get; init; } = "";
        public string Time { get; init; } = "";
        public int ToolCount { get; init; }
        public int ToolChars { get; init; }
        public int ToolTokens { get; init; }
        public bool AllowRealRun { get; init; }
        public List<string> Tools { get; init; } = new();
        public List<TaskRow> Tasks { get; init; } = new();
        public List<ProbeRow> Probes { get; init; } = new();
        public List<ToolRow> ToolBreakdown { get; init; } = new();
        public bool RunOk { get; init; }
        public string RunDetail { get; init; } = "";
        public bool RoundTripOk { get; init; }
        public string RoundTripDetail { get; init; } = "";
        public List<string> RoundTripRows { get; init; } = new();
        public int Leaked { get; init; }
    }

    private static readonly List<CallRow> Calls = new();
    private static readonly List<string> Created = new();
    private static readonly Dictionary<string, (string Shape, string Why)> GuideShapes = new(StringComparer.Ordinal);

    private static void RememberGuide(string taskName, JsonElement guide)
    {
        string shape = guide.TryGetProperty("shape", out JsonElement s) ? s.GetString() ?? "" : "";
        string why = guide.TryGetProperty("shapeWhy", out JsonElement w) ? w.GetString() ?? "" : "";
        GuideShapes[taskName] = (shape, why);
    }

    private static McpClient _client = null!;
    private static string _scope = "setup";
    private static int _toolsChars;


    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string label = Option(args, "--label") ?? "当前";
        bool full = args.Contains("--full", StringComparer.OrdinalIgnoreCase);

        string? config = FindConfig();
        if (config == null)
        {
            Console.WriteLine("找不到 ai/mcp.json：请从仓库根或 tests/AiGolden 运行，并先启动 LTools。");
            return 2;
        }

        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(config));
        int port = settings.RootElement.GetProperty("port").GetInt32();
        string token = settings.RootElement.GetProperty("token").GetString() ?? "";
        bool allowRealRun = settings.RootElement.TryGetProperty("allowRealRun", out JsonElement allow) &&
                            allow.GetBoolean();

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://127.0.0.1:{port}/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
            ConnectionTimeout = TimeSpan.FromSeconds(10),
        });

        try
        {
            await using (_client = await McpClient.CreateAsync(transport))
            {
                var tools = await _client.ListToolsAsync();
                if (args.Contains("--dump-schema", StringComparer.OrdinalIgnoreCase))
                {
                    foreach (McpClientTool tool in tools)
                        Console.WriteLine($"{tool.Name} ({tool.JsonSchema.ToString().Length}) {tool.JsonSchema}");
                    return 0;
                }
                string toolJson = JsonSerializer.Serialize(tools.Select(tool => new
                {
                    name = tool.Name,
                    description = tool.Description,
                    schema = tool.JsonSchema.ToString(),
                }));
                _toolsChars = toolJson.Length;
                int toolTokens = EstimateTokens(toolJson);
                double charsPerToken = toolTokens == 0 ? 0 : (double)_toolsChars / toolTokens;

                Console.WriteLine($"已连接：{tools.Count} 个工具，tools/list {_toolsChars} 字符 ≈{toolTokens} token" +
                                  $"（{charsPerToken:0.00} 字符/token，allowRealRun={allowRealRun}）");

                var taskRows = new List<TaskRow>();
                bool allRunnable = true;
                foreach (GoldenTask task in Tasks(full))
                {
                    int start = Calls.Count;
                    _scope = task.Name;
                    (bool runnable, int blocking, string detail) = task.ColdStart
                        ? await RunColdStartTask(task)
                        : task.Window
                            ? await RunWindowScriptTask(task, allowRealRun)
                            : task.Script
                                ? await RunScriptTask(task)
                                : task.Text.Length == 0
                                    ? await RunEditTask(task)
                                    : await RunTask(task);
                    allRunnable &= runnable;
                    TaskRow row = Aggregate(task.Name, start, runnable, blocking, detail);
                    taskRows.Add(row);
                    Console.WriteLine($"[{(runnable ? "PASS" : "FAIL")}] {task.Name} · {row.Calls} 次工具 · " +
                                      $"收 {row.ReceiptChars} / 发 {row.RequestChars} / 输入估算 {row.InputChars}" +
                                      $" · blocking={blocking} {detail}");
                }

                (bool runOk, string runDetail) = await RunSmoke(allowRealRun);
                Console.WriteLine($"[{(runOk ? "PASS" : "INFO")}] 真跑 / 轨迹视图 · {runDetail}");

                _scope = "probes";
                List<ProbeRow> probes = await RunProbes();
                (bool roundTripOk, string roundTripDetail, List<string> roundTripRows) =
                    await RunActionLibraryRoundTrip();

                // 收尾：把这一轮建过的草稿再删一遍（每个用例的 finally 已删过，这里兜底并报实数）。
                foreach (string id in Created.Distinct(StringComparer.Ordinal).ToList())
                {
                    try { await Call("ltools_staging_delete", new() { ["draftId"] = id }, allowError: true); }
                    catch { /* 已经删掉的会报找不到，忽略 */ }
                }

                int leaked = 0;
                try
                {
                    JsonElement list = await Call("ltools_staging_list", new(), allowError: true);
                    var alive = new HashSet<string>(StringComparer.Ordinal);
                    if (list.TryGetProperty("drafts", out JsonElement drafts) && drafts.ValueKind == JsonValueKind.Array)
                        foreach (JsonElement draft in drafts.EnumerateArray())
                            alive.Add(draft.GetProperty("id").GetString() ?? "");
                    leaked = Created.Distinct(StringComparer.Ordinal).Count(alive.Contains);
                }
                catch { /* 列表失败不影响结果 */ }

                int made = Created.Distinct(StringComparer.Ordinal).Count();
                Console.WriteLine($"清理：{made - leaked}/{made} 个测试草稿已删除" + (leaked > 0 ? $"，仍剩 {leaked} 个" : ""));

                var run = new RunReport
                {
                    Label = label,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ToolCount = tools.Count,
                    ToolChars = _toolsChars,
                    ToolTokens = toolTokens,
                    AllowRealRun = allowRealRun,
                    Tools = tools.Select(tool => tool.Name).ToList(),
                    Tasks = taskRows,
                    Probes = probes,
                    ToolBreakdown = Breakdown(),
                    RunOk = runOk,
                    RunDetail = runDetail,
                    RoundTripOk = roundTripOk,
                    RoundTripDetail = roundTripDetail,
                    RoundTripRows = roundTripRows,
                    Leaked = leaked,
                };

                string root = FindRepoRoot() ?? AppContext.BaseDirectory;
                string markdownPath = Path.Combine(root, "tests", "AiGolden", "golden-results.md");
                string jsonPath = Path.Combine(root, "tests", "AiGolden", "golden-results.json");
                ReportStore.Save(jsonPath, run, markdownPath);
                Console.WriteLine("结果：" + markdownPath);

                bool budgets = Budgets(run, out string budgetDetail);
                Console.WriteLine("预算：" + budgetDetail);
                bool budgetsOk = label.Contains("基线", StringComparison.Ordinal) || budgets;
                Console.WriteLine($"汇总：tasks={allRunnable} run={runOk} roundtrip={roundTripOk} " +
                                  $"tools={tools.Count}/{toolTokens}t 预算={(budgets ? "OK" : "超")} " +
                                  $"（tools≤13000t，guide≤500/600，knowledge≤700/600，units≤3600，干净 check≤700，错误 check≤1500，配置/采纳探针≤2200，StepText≤800）");
                return allRunnable && runOk && roundTripOk && budgetsOk ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("连接 MCP 失败：" + ex.Message);
            Console.WriteLine("先启动 LTools，并在 设置 → 连接 → AI 助手 启用本机 MCP 服务。");
            return 2;
        }
    }

    // ============ 任务 ============

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunTask(GoldenTask task)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        RememberGuide(task.Name, guide);

        // 建草稿 + 写初稿 + 首次 check（1 次调用）。
        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden task",
            ["text"] = task.Text,
            ["check"] = true,
            ["requestId"] = "golden-create-" + Guid.NewGuid().ToString("N")[..8],
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);
        JsonElement check = created.GetProperty("check");
        bool runnable = Runnable(check);
        int blocking = Blocking(check);
        string detail = runnable ? "create(text, check) 首次通过" : FirstIssues(check);

        // 保存：保存总是先校验（快乐路径 3 次调用）。
        await Save(id, Revision(created), "golden task");
        return (runnable, blocking, detail);
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunScriptTask(GoldenTask task)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        RememberGuide(task.Name, guide);

        const string source = """
            string Main()
            {
                var text = lt.Selection.GetText();
                if (string.IsNullOrWhiteSpace(text)) return "";
                var file = System.IO.Path.Combine(lt.Files.ActionDataDir(), "golden.md");
                var row = lt.Text.MarkdownRow(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), lt.Text.MarkdownCell(text));
                var lines = lt.Files.Exists(file) ? new[] { row } : new[] { "| 时间 | 内容 |", "| --- | --- |", row };
                lt.Files.AppendLines(file, lines);
                return text;
            }
            """;

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden script task",
            ["shape"] = "script",
            ["text"] = source,
            ["check"] = true,
            ["requestId"] = "golden-script-" + Guid.NewGuid().ToString("N")[..8],
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);
        JsonElement scriptCheck = created.GetProperty("check");
        bool scriptRunnable = Runnable(scriptCheck) &&
                              string.Equals(created.GetProperty("shape").GetString(), "script",
                                  StringComparison.Ordinal);
        bool scriptContract = HasContract(scriptCheck, "api/selection");
        int scriptBlocking = Blocking(scriptCheck);
        string scriptDetail = scriptRunnable && scriptContract
            ? "create(shape=script, text, check) → contracts"
            : FirstIssues(scriptCheck);
        await Save(id, Revision(created), "golden script task");
        return (scriptRunnable && scriptContract, scriptBlocking, scriptDetail);
    }

    /// <summary>
    /// 第 15 条：做一个带界面的小工具 = 整段脚本自绘 WPF 窗口。guide 要判成 script 形态并给
    /// <c>skills/script</c>；<c>create(shape=script)</c> 的 check 要过（权限 / 线程按源码推断成
    /// `normal + ui`）；允许真跑时窗口由脚本自己开、自己关，run 回 <c>state=ok</c>。
    /// </summary>
    private static async Task<(bool Runnable, int Blocking, string Detail)> RunWindowScriptTask(
        GoldenTask task, bool allowRealRun)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        RememberGuide(task.Name, guide);
        string shape = guide.TryGetProperty("shape", out JsonElement shapeElement)
            ? shapeElement.GetString() ?? ""
            : "";
        bool scriptRoute = guide.TryGetProperty("routes", out JsonElement routes) &&
                           routes.ValueKind == JsonValueKind.Array &&
                           routes.EnumerateArray().Any(route =>
                               route.TryGetProperty("read", out JsonElement read) &&
                               read.TryGetProperty("page", out JsonElement page) &&
                               page.GetString() == "skills/script");

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden window script task",
            ["shape"] = "script",
            ["text"] = task.Text,
            ["check"] = true,
            ["requestId"] = "golden-window-" + Guid.NewGuid().ToString("N")[..8],
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);
        JsonElement check = created.GetProperty("check");
        bool runnable = Runnable(check);
        int blocking = Blocking(check);
        string detail = $"guide={shape}／{(scriptRoute ? "skills/script" : "无脚本路线")}；" +
                        $"create(shape=script, check)：{(runnable ? "首次通过" : FirstIssues(check))}";

        if (allowRealRun)
        {
            JsonElement run = await Call("ltools_staging_run", new()
            {
                ["draftId"] = id,
                ["requestId"] = "golden-window-run-" + id,
                ["wait"] = true,
                ["timeoutMs"] = 90000,
            });
            bool finished = run.TryGetProperty("finished", out JsonElement done) && done.GetBoolean();
            bool timedOut = run.TryGetProperty("timedOut", out JsonElement timeout) && timeout.GetBoolean();
            string state = run.TryGetProperty("state", out JsonElement stateElement)
                ? stateElement.GetString() ?? ""
                : "";
            int traceTotal = run.TryGetProperty("traceTotal", out JsonElement total) ? total.GetInt32() : 0;
            string error = run.TryGetProperty("error", out JsonElement errorElement)
                ? errorElement.GetString() ?? ""
                : "";
            bool ran = finished && !timedOut && state == "ok" && traceTotal >= 1;
            detail += $"；真跑 state={state} traces={traceTotal} finished={finished} timedOut={timedOut}" +
                      (error.Length > 0 ? " error=" + error : "");
            runnable &= ran;
        }
        else
        {
            detail += "；AllowRealRun=false：未真跑";
        }

        await Save(id, Revision(created), "golden window script task");
        return (runnable && shape == "script" && scriptRoute, blocking, detail);
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunEditTask(GoldenTask task)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        RememberGuide(task.Name, guide);
        JsonElement list = await Call("ltools_actions_list", new() { ["limit"] = 50 });
        JsonElement? source = null;
        if (list.TryGetProperty("actions", out JsonElement actions) && actions.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement action in actions.EnumerateArray())
            {
                if (action.TryGetProperty("type", out JsonElement type) && type.GetString() == "action")
                {
                    source = action;
                    break;
                }
            }
        }

        if (source == null) return (false, 1, "动作库没有可复制的组合动作");

        string actionId = source.Value.GetProperty("id").GetString()!;
        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden edit task",
            ["copyFromActionId"] = actionId,
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);

        // 先读，再只改 [action] 行里的 description。
        JsonElement read = await Call("ltools_staging_read", new() { ["draftId"] = id });
        string text = TextOf(read);
        string header = text.Split('\n').First(line => line.StartsWith("[action]", StringComparison.Ordinal));
        string headerEdit = header.Contains("description=", StringComparison.Ordinal)
            ? header[..header.IndexOf(" description=", StringComparison.Ordinal)] + " description=\"golden edit\""
            : header + " description=\"golden edit\"";
        JsonElement edited = await Call("ltools_staging_edit", new()
        {
            ["draftId"] = id,
            ["expectedRevision"] = read.GetProperty("revision").GetString(),
            ["edits"] = new[]
            {
                new Dictionary<string, object> { ["oldText"] = header, ["newText"] = headerEdit },
            },
        });
        string editedRevision = edited.GetProperty("revision").GetString()!;
        bool applied = edited.TryGetProperty("applied", out JsonElement appliedRows) &&
                       appliedRows.ValueKind == JsonValueKind.Array && appliedRows.GetArrayLength() == 1;

        JsonElement check = await Call("ltools_staging_check", new() { ["draftId"] = id, ["detail"] = true });
        bool runnable = Runnable(check);
        int blocking = Blocking(check);

        bool diffOk = check.TryGetProperty("sourceDiff", out JsonElement sourceDiff) &&
                      sourceDiff.ValueKind == JsonValueKind.Object &&
                      sourceDiff.TryGetProperty("diff", out JsonElement diff) &&
                      diff.TryGetProperty("changes", out JsonElement changes) &&
                      changes.ValueKind == JsonValueKind.Array && changes.GetArrayLength() > 0;
        string detail = runnable && applied && diffOk
            ? $"复制 {actionId} 后只改 description，sourceDiff 可用"
            : FirstIssues(check);
        await Save(id, Revision(check) ?? editedRevision, "golden edit task");
        return (runnable && applied && diffOk, blocking, detail);
    }

    /// <summary>
    /// 第 14 条：guide 未命中的冷启动。guide 给默认脚本形态与理由，agent 用 units 的索引与规格卡
    /// 找到 image#qrcodeGen，再写一份能过的草稿。
    /// </summary>
    private static async Task<(bool Runnable, int Blocking, string Detail)> RunColdStartTask(GoldenTask task)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        RememberGuide(task.Name, guide);
        string shape = guide.TryGetProperty("shape", out JsonElement s) ? s.GetString() ?? "" : "";
        bool missed = shape == "script";

        JsonElement list = await Call("ltools_units", new() { ["query"] = "二维码", ["limit"] = 10 });
        bool found = HasOperation(list, "image", "qrcodeGen");
        JsonElement spec = found
            ? await Call("ltools_units", new() { ["key"] = "image", ["operation"] = "qrcodeGen" })
            : default;
        bool hasInputs = found &&
                         spec.TryGetProperty("units", out JsonElement cards) &&
                         cards.ValueKind == JsonValueKind.Array &&
                         cards.EnumerateArray().Any(card =>
                             card.TryGetProperty("inputs", out JsonElement inputs) &&
                             inputs.ValueKind == JsonValueKind.Array &&
                             inputs.EnumerateArray().Any(item =>
                                 item.TryGetProperty("key", out JsonElement key) &&
                                 string.Equals(key.GetString(), "text", StringComparison.Ordinal)));

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden cold start task",
            ["text"] = task.Text,
            ["check"] = true,
            ["requestId"] = "golden-cold-" + Guid.NewGuid().ToString("N")[..8],
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);
        JsonElement coldCheck = created.GetProperty("check");
        bool coldRunnable = Runnable(coldCheck);
        int coldBlocking = Blocking(coldCheck);
        string coldDetail = missed && found && hasInputs && coldRunnable
            ? "guide 未命中（默认脚本）→ units 发现 image#qrcodeGen → create(check) 通过"
            : FirstIssues(coldCheck);
        await Save(id, Revision(created), "golden cold start task");
        return (missed && found && hasInputs && coldRunnable, coldBlocking, coldDetail);
    }

    private static async Task Save(string draftId, string? revision, string? summary)
    {
        var args = new Dictionary<string, object?> { ["draftId"] = draftId };
        if (!string.IsNullOrWhiteSpace(revision)) args["expectedRevision"] = revision;
        if (summary != null) args["summary"] = summary;
        await Call("ltools_staging_save", args);
    }

    // ============ 探针 ============

    private static async Task<List<ProbeRow>> RunProbes()
    {
        var rows = new List<ProbeRow>();

        foreach ((string name, string? task, int budget) in new[]
                 {
                     ("guide 默认", (string?)null, 500),
                     ("guide 任务", "文本", 600),
                 })
        {
            var args = new Dictionary<string, object?>();
            if (task != null) args["task"] = task;
            await Call("ltools_guide", args);
            long chars = ReceiptChars();
            rows.Add(new ProbeRow(name, $"回执 {chars} 字符（预算 {budget}）", chars, chars <= budget));
        }

        JsonElement outline = await Call("ltools_knowledge", new() { ["name"] = "api/window" });
        long outlineChars = ReceiptChars();
        rows.Add(new ProbeRow("knowledge 大纲",
            $"{outlineChars} 字符；sections={(outline.TryGetProperty("sections", out JsonElement sections) && sections.ValueKind == JsonValueKind.Array ? sections.GetArrayLength() : 0)}",
            outlineChars, outlineChars <= 700));

        JsonElement section = await Call("ltools_knowledge", new() { ["name"] = "api/window", ["section"] = "find" });
        long sectionChars = ReceiptChars();
        rows.Add(new ProbeRow("knowledge 单节",
            $"{sectionChars} 字符；section={(section.TryGetProperty("section", out JsonElement sectionId) ? sectionId.GetString() : "?")}",
            sectionChars, sectionChars <= 600));

        JsonElement units = await Call("ltools_units", new());
        long unitChars = ReceiptChars();
        rows.Add(new ProbeRow("units 索引",
            $"{unitChars} 字符；units={(units.TryGetProperty("units", out JsonElement list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0)}",
            unitChars, unitChars <= 3600));

        (string checkId, string checkRevision) = await ProbeDraft("干净 / 错误 check");
        try
        {
            const string cleanText = """
                [action] name="检查体积"
                [variables]
                var raw: text = ""
                [steps]
                clipboard operation="readText" -> text=raw
                ui.toast text=${raw}
                """;
            JsonElement cleanWrite = await Call("ltools_staging_write", new()
            {
                ["draftId"] = checkId,
                ["text"] = cleanText,
                ["expectedRevision"] = checkRevision,
            });
            checkRevision = Revision(cleanWrite) ?? checkRevision;
            JsonElement cleanCheck = await Call("ltools_staging_check",
                new() { ["draftId"] = checkId }, allowError: true);
            long cleanChars = ReceiptChars();
            rows.Add(new ProbeRow("干净 check", $"{cleanChars} 字符（ok={Runnable(cleanCheck)}）", cleanChars,
                cleanChars <= 700));

            const string badText = """
                [action] name="坏单元"
                [steps]
                no.such.unit x=1
                """;
            JsonElement badWrite = await Call("ltools_staging_write", new()
            {
                ["draftId"] = checkId,
                ["text"] = badText,
                ["expectedRevision"] = checkRevision,
            });
            checkRevision = Revision(badWrite) ?? checkRevision;
            JsonElement badCheck = await Call("ltools_staging_check",
                new() { ["draftId"] = checkId }, allowError: true);
            long badChars = ReceiptChars();
            int blocking = Blocking(badCheck);
            rows.Add(new ProbeRow("错误 check", $"{badChars} 字符，blocking={blocking}", badChars,
                badChars <= 1500));
        }
        finally
        {
            await Delete(checkId);
        }

        (string textId, string textRevision) = await ProbeDraft("StepText 往返");
        try
        {
            const string steps = """
                [action] name="两步文本"
                [variables]
                var raw: text = ""
                var clean: text = ""
                [steps]
                clipboard operation="readText" -> text=raw
                text operation="trim" text=${raw} -> text=clean
                """;
            JsonElement written = await Call("ltools_staging_write", new()
            {
                ["draftId"] = textId,
                ["text"] = steps,
                ["expectedRevision"] = textRevision,
            });
            textRevision = Revision(written) ?? textRevision;

            JsonElement opened = await Call("ltools_staging_read", new() { ["draftId"] = textId });
            string canonical = TextOf(opened);
            long chars = canonical.Length;
            rows.Add(new ProbeRow("StepText 2 步", $"{chars} 字符（含注释与变量声明）", chars, chars <= 800));

            // 写回同一份文本 → 再读 → 一字不差。
            JsonElement rewritten = await Call("ltools_staging_write", new()
            {
                ["draftId"] = textId,
                ["text"] = canonical,
                ["expectedRevision"] = textRevision,
            });
            textRevision = Revision(rewritten) ?? textRevision;
            JsonElement reopened = await Call("ltools_staging_read", new() { ["draftId"] = textId });
            bool same = TextOf(reopened) == canonical;
            rows.Add(new ProbeRow("StepText 写回", same ? "一字不差" : "回读与写入不一致", canonical.Length, same));
        }
        finally
        {
            await Delete(textId);
        }

        // 形态探针：首读 guide 的 shape / shapeWhy 与实际 create(shape, text, check) 一致。
        (string scriptTask, string scriptText) = ("把一段文本里的数字提取出来求和", """
            string Main()
            {
                return "ok";
            }
            """);
        JsonElement scriptGuide = await Call("ltools_guide", new() { ["task"] = scriptTask });
        long scriptGuideChars = ReceiptChars();
        string scriptShape = scriptGuide.TryGetProperty("shape", out JsonElement scriptShapeEl) ? scriptShapeEl.GetString() ?? "" : "";
        string scriptWhy = scriptGuide.TryGetProperty("shapeWhy", out JsonElement scriptWhyEl) ? scriptWhyEl.GetString() ?? "" : "";
        JsonElement scriptCreated = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · 形态探针默认脚本",
            ["shape"] = "script",
            ["text"] = scriptText,
            ["check"] = true,
        });
        long scriptCreateChars = ReceiptChars();
        string scriptId = scriptCreated.GetProperty("draftId").GetString() ?? "";
        if (scriptId.Length > 0) Created.Add(scriptId);
        try
        {
            string createdShape = scriptCreated.TryGetProperty("shape", out JsonElement cs) ? cs.GetString() ?? "" : "";
            string createdWhy = scriptCreated.TryGetProperty("shapeWhy", out JsonElement cw) ? cw.GetString() ?? "" : "";
            bool runnable = scriptCreated.TryGetProperty("check", out JsonElement check) && Runnable(check);
            bool ok = scriptShape == "script" && scriptWhy.Contains("默认脚本", StringComparison.Ordinal) &&
                      createdShape == "script" && createdWhy.Contains("默认脚本", StringComparison.Ordinal) && runnable;
            rows.Add(new ProbeRow("形态探针·默认脚本",
                $"guide shape={scriptShape} why={scriptWhy}（{scriptGuideChars} 字符）；create shape={createdShape} " +
                $"why={createdWhy}（{scriptCreateChars} 字符）runnable={runnable}",
                scriptGuideChars + scriptCreateChars, ok));
        }
        finally
        {
            await Delete(scriptId);
        }

        (string stepsTask, string stepsText) = ("做一个逐步查看每一步、可单步重试的流程", """
            [action] name="形态探针组合"
            [steps]
            ui.toast text="ok"
            """);
        JsonElement stepsGuide = await Call("ltools_guide", new() { ["task"] = stepsTask });
        long stepsGuideChars = ReceiptChars();
        string stepsShape = stepsGuide.TryGetProperty("shape", out JsonElement stepsShapeEl) ? stepsShapeEl.GetString() ?? "" : "";
        string stepsWhy = stepsGuide.TryGetProperty("shapeWhy", out JsonElement stepsWhyEl) ? stepsWhyEl.GetString() ?? "" : "";
        JsonElement stepsCreated = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · 形态探针组合",
            ["shape"] = "steps",
            ["text"] = stepsText,
            ["check"] = true,
        });
        long stepsCreateChars = ReceiptChars();
        string stepsId = stepsCreated.GetProperty("draftId").GetString() ?? "";
        if (stepsId.Length > 0) Created.Add(stepsId);
        try
        {
            string createdShape = stepsCreated.TryGetProperty("shape", out JsonElement cs) ? cs.GetString() ?? "" : "";
            string createdWhy = stepsCreated.TryGetProperty("shapeWhy", out JsonElement cw) ? cw.GetString() ?? "" : "";
            bool runnable = stepsCreated.TryGetProperty("check", out JsonElement check) && Runnable(check);
            bool ok = stepsShape == "steps" && stepsWhy.Contains("组合", StringComparison.Ordinal) &&
                      createdShape == "steps" && createdWhy.Contains("组合", StringComparison.Ordinal) && runnable;
            rows.Add(new ProbeRow("形态探针·组合步骤",
                $"guide shape={stepsShape} why={stepsWhy}（{stepsGuideChars} 字符）；create shape={createdShape} " +
                $"why={createdWhy}（{stepsCreateChars} 字符）runnable={runnable}",
                stepsGuideChars + stepsCreateChars, ok));
        }
        finally
        {
            await Delete(stepsId);
        }

        rows.Add(await RunConfigAdoptProbe());
        rows.Add(await RunStagedReuseProbe());

        return rows;
    }

    /// <summary>
    /// 配置 / 采纳探针：guide 命中配置路线 → config_get(panel, /superPanel) 读 revision →
    /// config_patch 缺路径回 not_found 且零落盘（revision 不变）→ 临时草稿未保存 adopt 回
    /// draft_not_saved 并清理。全程只读 / 无副作用。
    /// </summary>
    private static async Task<ProbeRow> RunConfigAdoptProbe()
    {
        int start = Calls.Count;
        string? id = null;
        try
        {
            JsonElement guide = await Call("ltools_guide", new() { ["task"] = "改设置并采纳草稿", ["brief"] = true });
            bool routeConfig = guide.TryGetProperty("routes", out JsonElement routes) &&
                               routes.ValueKind == JsonValueKind.Array &&
                               routes.EnumerateArray().Any(route =>
                                   route.TryGetProperty("read", out JsonElement read) &&
                                   read.TryGetProperty("page", out JsonElement page) &&
                                   page.GetString() == "skills/config");
            string nextTool = guide.TryGetProperty("next", out JsonElement next) &&
                              next.TryGetProperty("tool", out JsonElement nextToolEl)
                ? nextToolEl.GetString() ?? ""
                : "";
            bool guideOk = routeConfig && nextTool == "ltools_config_get";

            JsonElement got = await Call("ltools_config_get", new()
            {
                ["domain"] = "panel",
                ["path"] = "/superPanel",
            });
            string revision = got.TryGetProperty("revision", out JsonElement revEl) ? revEl.GetString() ?? "" : "";
            bool getOk = revision.Length == 64 && got.TryGetProperty("value", out _);

            JsonElement bad = await Call("ltools_config_patch", new()
            {
                ["domain"] = "panel",
                ["ops"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["op"] = "replace",
                        ["path"] = "/superPanel/noSuchField",
                        ["value"] = 1,
                    },
                },
                ["requestId"] = "golden-config-probe-" + Guid.NewGuid().ToString("N")[..8],
            }, allowError: true);
            string code = bad.TryGetProperty("code", out JsonElement codeEl) ? codeEl.GetString() ?? "" : "";
            bool badOk = bad.TryGetProperty("ok", out JsonElement badOkEl) &&
                         badOkEl.ValueKind == JsonValueKind.False && code == "not_found";

            JsonElement after = await Call("ltools_config_get", new()
            {
                ["domain"] = "panel",
                ["path"] = "/superPanel",
            });
            string afterRevision = after.TryGetProperty("revision", out JsonElement afterRev)
                ? afterRev.GetString() ?? ""
                : "";
            bool zeroSideEffect = afterRevision == revision;

            JsonElement created = await Call("ltools_staging_create", new()
            {
                ["title"] = "Golden · 配置采纳探针",
                ["description"] = "golden config/adopt probe",
                ["text"] = """
                    [action] name="Golden 配置采纳探针"
                    [steps]
                    ui.toast text="probe"
                    """,
            });
            id = created.TryGetProperty("draftId", out JsonElement draftId) ? draftId.GetString() : null;
            if (id != null) Created.Add(id);
            JsonElement adopt = await Call("ltools_staging_adopt",
                new() { ["draftId"] = id ?? "" }, allowError: true);
            string adoptCode = adopt.TryGetProperty("code", out JsonElement adoptCodeEl)
                ? adoptCodeEl.GetString() ?? ""
                : "";
            bool adoptOk = adopt.TryGetProperty("ok", out JsonElement adoptOkEl) &&
                           adoptOkEl.ValueKind == JsonValueKind.False && adoptCode == "draft_not_saved";

            long chars = Calls.Skip(start).Sum(row => (long)row.ReceiptChars);
            string detail = $"guide→{(guideOk ? "skills/config·config_get" : "未命中或 next 不对")}；" +
                            $"config_get panel/superPanel rev={revision.Length}位；" +
                            $"config_patch 缺路径 code={code} 零落盘={zeroSideEffect}；" +
                            $"未保存 adopt code={adoptCode}（{chars} 字符）";
            return new ProbeRow("配置 / 采纳探针", detail, chars,
                guideOk && getOk && badOk && zeroSideEffect && adoptOk);
        }
        catch (Exception ex)
        {
            return new ProbeRow("配置 / 采纳探针", "失败：" + ex.Message, 0, false);
        }
        finally
        {
            if (id != null) await Delete(id);
        }
    }

    /// <summary>
    /// 流程探针：改已有动作先查暂存区——guide 指 staging_list，同源草稿带 baseActionId 命中后
    /// read → edit 原地改，同源草稿数不变（不重复新建）。
    /// </summary>
    private static async Task<ProbeRow> RunStagedReuseProbe()
    {
        int start = Calls.Count;
        string? id = null;
        try
        {
            JsonElement guide = await Call("ltools_guide", new() { ["task"] = "改动作", ["brief"] = true });
            string shape = guide.TryGetProperty("shape", out JsonElement shapeElement) ? shapeElement.GetString() ?? "" : "";
            bool nextList = guide.TryGetProperty("next", out JsonElement next) &&
                            next.TryGetProperty("tool", out JsonElement nextTool) &&
                            nextTool.GetString() == "ltools_staging_list";
            bool routeEdit = guide.TryGetProperty("routes", out JsonElement routes) &&
                             routes.ValueKind == JsonValueKind.Array && routes.GetArrayLength() > 0 &&
                             routes[0].TryGetProperty("read", out JsonElement guideRead) &&
                             guideRead.TryGetProperty("page", out JsonElement page) &&
                             page.GetString() == "skills/edit";

            JsonElement actions = await Call("ltools_actions_list", new() { ["limit"] = 50 });
            string actionId = "";
            if (actions.TryGetProperty("actions", out JsonElement actionRows) && actionRows.ValueKind == JsonValueKind.Array)
                foreach (JsonElement action in actionRows.EnumerateArray())
                    if (action.TryGetProperty("type", out JsonElement type) && type.GetString() == "action" &&
                        action.TryGetProperty("id", out JsonElement actionItem))
                    {
                        actionId = actionItem.GetString() ?? "";
                        break;
                    }

            if (actionId.Length == 0)
                return new ProbeRow("改动作复用同源草稿", "动作库没有可复制的正式动作", 0, false);

            JsonElement created = await Call("ltools_staging_create", new()
            {
                ["title"] = "Golden · 复用同源草稿探针",
                ["description"] = "golden reuse probe",
                ["copyFromActionId"] = actionId,
            });
            id = created.GetProperty("draftId").GetString();
            if (id != null) Created.Add(id);
            string createdNext = created.TryGetProperty("next", out JsonElement createdNextEl) &&
                                 createdNextEl.TryGetProperty("tool", out JsonElement createdNextTool)
                ? createdNextTool.GetString() ?? ""
                : "";
            bool copiedNextRead = createdNext == "ltools_staging_read";

            JsonElement firstList = await Call("ltools_staging_list", new() { ["origin"] = "all" });
            int before = CountSameSource(firstList, actionId);
            bool found = HasSameSourceRow(firstList, id ?? "", actionId);

            JsonElement read = await Call("ltools_staging_read", new() { ["draftId"] = id! });
            string text = TextOf(read);
            string header = text.Split('\n').First(line => line.StartsWith("[action]", StringComparison.Ordinal));
            string headerEdit = header.Contains("description=", StringComparison.Ordinal)
                ? header[..header.IndexOf(" description=", StringComparison.Ordinal)] + " description=\"golden reuse\""
                : header + " description=\"golden reuse\"";
            JsonElement edited = await Call("ltools_staging_edit", new()
            {
                ["draftId"] = id!,
                ["expectedRevision"] = read.GetProperty("revision").GetString(),
                ["edits"] = new[]
                {
                    new Dictionary<string, object> { ["oldText"] = header, ["newText"] = headerEdit },
                },
            });
            bool applied = edited.TryGetProperty("applied", out JsonElement appliedRows) &&
                           appliedRows.ValueKind == JsonValueKind.Array && appliedRows.GetArrayLength() == 1;
            bool changed = (edited.GetProperty("revision").GetString() ?? "") !=
                           (read.GetProperty("revision").GetString() ?? "");

            JsonElement secondList = await Call("ltools_staging_list", new() { ["origin"] = "all" });
            int after = CountSameSource(secondList, actionId);
            bool sameCount = before == after;
            bool sameId = HasSameSourceRow(secondList, id ?? "", actionId);
            bool ok = shape == "either" && nextList && routeEdit && copiedNextRead && found &&
                      applied && changed && sameCount && sameId;
            long chars = Calls.Skip(start).Sum(row => (long)row.ReceiptChars);
            string detail = $"guide shape={shape} next=staging_list；copy next={createdNext}；staging_list baseActionId 命中；原地 edit 后同源草稿数 {before}→{after}（未新建）";
            return new ProbeRow("改动作复用同源草稿", detail, chars, ok);
        }
        catch (Exception ex)
        {
            return new ProbeRow("改动作复用同源草稿", "失败：" + ex.Message, 0, false);
        }
        finally
        {
            if (id != null) await Delete(id);
        }
    }

    private static int CountSameSource(JsonElement list, string actionId)
    {
        if (!list.TryGetProperty("drafts", out JsonElement drafts) || drafts.ValueKind != JsonValueKind.Array)
            return -1;
        int count = 0;
        foreach (JsonElement draft in drafts.EnumerateArray())
            if (draft.TryGetProperty("baseActionId", out JsonElement baseId) &&
                baseId.GetString() == actionId)
                count++;
        return count;
    }

    private static bool HasSameSourceRow(JsonElement list, string draftId, string actionId)
    {
        if (!list.TryGetProperty("drafts", out JsonElement drafts) || drafts.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement draft in drafts.EnumerateArray())
            if (draft.TryGetProperty("id", out JsonElement id) && id.GetString() == draftId &&
                draft.TryGetProperty("baseActionId", out JsonElement baseId) &&
                baseId.GetString() == actionId)
                return true;
        return false;
    }

    private static async Task<(bool Ok, string Detail, List<string> Rows)> RunActionLibraryRoundTrip()
    {
        JsonElement list = await Call("ltools_actions_list", new() { ["limit"] = 50 });
        var ids = new List<string>();
        if (list.TryGetProperty("actions", out JsonElement actions) && actions.ValueKind == JsonValueKind.Array)
            foreach (JsonElement action in actions.EnumerateArray())
                if (action.TryGetProperty("type", out JsonElement type) && type.GetString() == "action" &&
                    action.TryGetProperty("id", out JsonElement id))
                    ids.Add(id.GetString() ?? "");

        var rows = new List<string>();
        bool ok = true;
        foreach (string actionId in ids.Where(id => id.Length > 0).Take(5))
        {
            string? id = null;
            try
            {
                JsonElement created = await Call("ltools_staging_create", new()
                {
                    ["title"] = "Golden · 文本往返 " + actionId,
                    ["copyFromActionId"] = actionId,
                });
                id = created.GetProperty("draftId").GetString();
                if (id != null) Created.Add(id);

                JsonElement first = await Call("ltools_staging_read", new() { ["draftId"] = id });
                string t1 = TextOf(first);
                JsonElement written = await Call("ltools_staging_write", new()
                {
                    ["draftId"] = id,
                    ["text"] = t1,
                    ["expectedRevision"] = first.GetProperty("revision").GetString(),
                });
                string revision = Revision(written) ?? "";
                JsonElement second = await Call("ltools_staging_read", new() { ["draftId"] = id });
                string t2 = TextOf(second);
                bool same = t1 == t2;
                ok &= same;
                rows.Add($"| {actionId} | {revision.Length} | {t1.Length} | {(same ? "✅" : "❌")} |");
            }
            catch (Exception ex)
            {
                ok = false;
                rows.Add($"| {actionId} | - | - | ❌ {ex.Message.Replace("|", "\\|")} |");
            }
            finally
            {
                if (id != null) await Delete(id);
            }
        }

        return (ok, ok ? $"真实动作库 {rows.Count} 份逐份往返一致" : "真实动作库往返有差异", rows);
    }

    private static async Task<(bool Ok, string Detail)> RunSmoke(bool allowRealRun)
    {
        if (!allowRealRun) return (true, "AllowRealRun=false：未真跑（护栏由 tests/AiSmoke 覆盖）");

        (string id, string revision) = await ProbeDraft("真跑冒烟");
        try
        {
            const string smokeText = """
                [action] name="Golden 真跑冒烟"
                [variables]
                var x: number = 0
                var y: number = 0
                [steps]
                flow.set name="x" value=1
                data operation="add" a=1 b=2 -> number=y
                """;
            JsonElement written = await Call("ltools_staging_write", new()
            {
                ["draftId"] = id,
                ["text"] = smokeText,
                ["expectedRevision"] = revision,
            });
            revision = Revision(written) ?? revision;

            JsonElement run = await Call("ltools_staging_run", new()
            {
                ["draftId"] = id,
                ["requestId"] = "golden-run-" + id,
                ["wait"] = true,
                ["timeoutMs"] = 30000,
            });
            string runId = run.GetProperty("runId").GetString()!;
            bool finished = run.TryGetProperty("finished", out JsonElement done) && done.GetBoolean();
            bool timedOut = run.TryGetProperty("timedOut", out JsonElement timeout) && timeout.GetBoolean();
            string state = run.TryGetProperty("state", out JsonElement stateElement) ? stateElement.GetString() ?? "" : "";
            int traceTotal = run.TryGetProperty("traceTotal", out JsonElement total) ? total.GetInt32() : 0;
            bool outputs = run.TryGetProperty("outputs", out JsonElement output) &&
                           output.ValueKind == JsonValueKind.Object &&
                           output.TryGetProperty("y", out JsonElement y) &&
                           y.ToString() == "3";
            // wait=true 已经拿到终态：轨迹总数够就不再额外 run_output（P4-4）。
            int traceCount = traceTotal;

            bool ok = finished && !timedOut && state == "ok" && traceTotal >= 2 && traceCount >= 2 && outputs;
            return (ok, $"wait=true runId={runId} state={state} traces={traceCount}/{traceTotal} " +
                        $"outputs=y:{(outputs ? "3" : "空")} finished={finished}");
        }
        catch (Exception ex)
        {
            return (false, "真跑失败：" + ex.Message);
        }
        finally
        {
            await Delete(id);
        }
    }

    private static async Task<(string Id, string Revision)> ProbeDraft(string title)
    {
        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + title,
            ["description"] = "golden probe",
        });
        string id = created.GetProperty("draftId").GetString()!;
        Created.Add(id);
        return (id, created.GetProperty("revision").GetString()!);
    }

    private static async Task Delete(string? id)
    {
        if (id == null) return;
        try { await Call("ltools_staging_delete", new() { ["draftId"] = id }, allowError: true); }
        catch { /* 已删 / 找不到 */ }
        Created.Remove(id);
    }

    // ============ 测量 ============

    private static TaskRow Aggregate(string name, int start, bool runnable, int blocking, string detail)
    {
        var rows = Calls.Skip(start).ToList();
        long request = rows.Sum(row => (long)row.RequestChars);
        long receipt = rows.Sum(row => (long)row.ReceiptChars);
        long input = 0;
        long context = 0;
        foreach (CallRow row in rows)
        {
            input += _toolsChars + context + row.RequestChars;
            context += row.RequestChars + row.ReceiptChars;
        }

        string guideMeta = GuideShapes.TryGetValue(name, out (string Shape, string Why) guide)
            ? $"；guide shape={guide.Shape} shapeWhy={guide.Why}"
            : "";
        string tools = string.Join(" → ", rows.Select(row => row.Tool));
        return new TaskRow(name, rows.Count,
            rows.Count(row => row.Tool == "ltools_knowledge"), request, receipt, input,
            rows.Where(row => row.Tool is "ltools_guide" or "ltools_units" or "ltools_knowledge")
                .Sum(row => (long)row.ReceiptChars),
            rows.Count(row => row.Tool == "ltools_staging_check"),
            rows.Count(row => row.Tool == "ltools_run_output"),
            runnable, blocking,
            $"{detail}{guideMeta}；工具序列：{tools}");
    }

    private static long ReceiptChars() =>
        Calls.LastOrDefault(row => string.Equals(row.Scope, _scope, StringComparison.Ordinal))?.ReceiptChars ?? 0;

    private static async Task<JsonElement> Call(string tool, Dictionary<string, object?> arguments,
        bool allowError = false)
    {
        string request = JsonSerializer.Serialize(arguments);
        CallToolResult result = await _client.CallToolAsync(tool, arguments);
        string text = string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

        JsonElement root;
        using (JsonDocument document = JsonDocument.Parse(text))
            root = document.RootElement.Clone();

        Calls.Add(new CallRow(_scope, tool, request.Length, text.Length));
        if (!allowError && root.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.False)
        {
            string code = root.TryGetProperty("code", out JsonElement c) ? c.GetString() ?? "" : "";
            throw new InvalidOperationException($"{tool} 失败：{code}");
        }

        return root;
    }

    private static List<ToolRow> Breakdown() =>
        Calls.GroupBy(row => row.Tool, StringComparer.Ordinal)
            .Select(group => new ToolRow(group.Key, group.Count(), group.Sum(row => (long)row.RequestChars),
                group.Sum(row => (long)row.ReceiptChars)))
            .OrderByDescending(row => row.ReceiptChars)
            .ToList();

    /// <summary>按字节形态估 token：CJK 一字 ≈1 token，其它 ≈4 字符 1 token（与 2,892 基线同一口径）。</summary>
    private static int EstimateTokens(string text)
    {
        int cjk = 0;
        int other = 0;
        foreach (char c in text)
        {
            if (c is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF')
                cjk++;
            else if (!char.IsWhiteSpace(c))
                other++;
        }

        return cjk + (other + 3) / 4;
    }

    private static bool Runnable(JsonElement check) =>
        check.ValueKind == JsonValueKind.Object &&
        check.TryGetProperty("runnable", out JsonElement runnable) && runnable.ValueKind == JsonValueKind.True;

    private static int Blocking(JsonElement check) =>
        check.ValueKind == JsonValueKind.Object &&
        check.TryGetProperty("blocking", out JsonElement blocking) && blocking.TryGetInt32(out int value)
            ? value
            : -1;

    private static bool HasContract(JsonElement check, string name) =>
        check.ValueKind == JsonValueKind.Object &&
        check.TryGetProperty("contracts", out JsonElement contracts) &&
        contracts.ValueKind == JsonValueKind.Array &&
        contracts.EnumerateArray().Any(item => item.GetString() == name);

    private static string? Revision(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty("revision", out JsonElement revision) && revision.ValueKind == JsonValueKind.String
            ? revision.GetString()
            : null;

    private static string TextOf(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("text", out JsonElement text)
            ? text.GetString() ?? ""
            : "";

    private static bool HasOperation(JsonElement list, string key, string operation) =>
        list.ValueKind == JsonValueKind.Object &&
        list.TryGetProperty("units", out JsonElement units) && units.ValueKind == JsonValueKind.Array &&
        units.EnumerateArray().Any(item =>
            item.TryGetProperty("key", out JsonElement itemKey) && itemKey.GetString() == key &&
            item.TryGetProperty("operations", out JsonElement operations) &&
            operations.ValueKind == JsonValueKind.Array &&
            operations.EnumerateArray().Any(op => op.GetString() == operation));

    private static string FirstIssues(JsonElement check)
    {
        if (check.ValueKind != JsonValueKind.Object ||
            !check.TryGetProperty("issues", out JsonElement issues) || issues.ValueKind != JsonValueKind.Array)
            return "无 issue 详情";
        var parts = new List<string>();
        foreach (JsonElement issue in issues.EnumerateArray().Take(3))
        {
            string path = issue.TryGetProperty("path", out JsonElement p) ? p.GetString() ?? "" : "";
            string message = issue.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "" : "";
            parts.Add($"{path} {message}".Trim());
        }

        return parts.Count == 0 ? "无 issue 详情" : string.Join("；", parts);
    }

    private static bool Budgets(RunReport run, out string detail)
    {
        var parts = new List<string>();
        bool ok = run.ToolTokens <= 13000;
        parts.Add($"tools {run.ToolTokens}t/13000");

        ProbeRow? clean = run.Probes.FirstOrDefault(probe => probe.Name == "干净 check");
        ProbeRow? bad = run.Probes.FirstOrDefault(probe => probe.Name == "错误 check");
        ProbeRow? stepText = run.Probes.FirstOrDefault(probe => probe.Name == "StepText 2 步");
        foreach (ProbeRow guide in run.Probes.Where(probe => probe.Name.StartsWith("guide", StringComparison.Ordinal)))
        {
            long budget = guide.Name == "guide 任务" ? 600 : 500;
            ok &= guide.Chars <= budget;
            parts.Add($"{guide.Name} {guide.Chars}/{budget}");
        }

        foreach (ProbeRow knowledge in run.Probes.Where(probe => probe.Name.StartsWith("knowledge", StringComparison.Ordinal)))
        {
            long budget = knowledge.Name == "knowledge 单节" ? 600 : 700;
            ok &= knowledge.Chars <= budget;
            parts.Add($"{knowledge.Name} {knowledge.Chars}/{budget}");
        }

        ProbeRow? units = run.Probes.FirstOrDefault(probe => probe.Name == "units 索引");
        if (units != null)
        {
            ok &= units.Chars <= 3600;
            parts.Add($"units {units.Chars}/3600");
        }

        if (clean != null)
        {
            ok &= clean.Chars <= 700;
            parts.Add($"干净 check {clean.Chars}/700");
        }

        if (bad != null)
        {
            ok &= bad.Chars <= 1500;
            parts.Add($"错误 check {bad.Chars}/1500");
        }

        ProbeRow? configProbe = run.Probes.FirstOrDefault(probe => probe.Name == "配置 / 采纳探针");
        if (configProbe != null)
        {
            ok &= configProbe is { Ok: true, Chars: <= 2200 };
            parts.Add($"配置/采纳探针 {configProbe.Chars}/2200");
        }

        if (stepText is { Chars: > 0 })
        {
            ok &= stepText.Chars <= 800;
            parts.Add($"StepText {stepText.Chars}/800");
        }

        detail = string.Join("，", parts);
        return ok;
    }

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static string? FindConfig()
    {
        var roots = new List<string?> { AppContext.BaseDirectory, Environment.CurrentDirectory };
        foreach (string? root in roots)
        {
            string? dir = root;
            for (int i = 0; i < 10 && dir != null; i++)
            {
                string candidate = Path.Combine(dir, "ai", "mcp.json");
                if (File.Exists(candidate)) return candidate;
                dir = Path.GetDirectoryName(dir);
            }
        }

        return null;
    }

    private static string? FindRepoRoot()
    {
        foreach (string? root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            string? dir = root;
            for (int i = 0; i < 10 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir, "LTools.csproj"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }

        return null;
    }

    private static IEnumerable<GoldenTask> Tasks(bool full)
    {
        _ = full;
        foreach (GoldenTask task in CoreTasks()) yield return task;
    }

    private static IEnumerable<GoldenTask> CoreTasks()
    {
        yield return new("等窗口出现并提示", "等窗口", """
            [action] name="等记事本并提示"
            [variables]
            var found: bool = false
            var done: bool = false
            [steps]
            window operation="wait" condition="appear" title="记事本" timeoutMs=5000 -> found=found done=done
            ui.toast text="等到了：${done}" durationMs=3000
            """);

        // 引擎覆盖样例（剪贴板 + 文本单元），非形态推荐。
        yield return new("剪贴板去空格写回", "文本", """
            [action] name="剪贴板去空格写回"
            [variables]
            var raw: text = ""
            var clean: text = ""
            [steps]
            clipboard operation="readText" -> text=raw
            text operation="trim" text=${raw} -> text=clean
            clipboard operation="writeText" text=${clean}
            """);

        yield return new("截前台窗口并识字", "屏幕", """
            [action] name="截前台窗口识字"
            [variables]
            var shot: text = ""
            var words: text = ""
            [steps]
            screen operation="capture" mode="foreground" -> file=shot
            screen operation="ocr" image=${shot} -> text=words
            ui.toast text=${words} durationMs=6000
            """);

        yield return new("打开网页读标题", "网页", """
            [action] name="打开网页读标题"
            [variables]
            var session: text = ""
            var heading: text = ""
            [steps]
            browser operation="open" url="https://example.com" newTab=true -> session=session
            browser operation="getText" session=${session} locator="css=h1" timeoutMs=10000 -> text=heading
            ui.toast text=${heading}
            """);

        yield return new("抓网页列表前 5 条", "网页", """
            [action] name="抓网页列表前5条"
            [variables]
            var session: text = ""
            var rows: list = []
            var rowCount: number = 0
            [steps]
            browser operation="open" url="https://example.com/list" newTab=true -> session=session
            browser operation="wait" session=${session} condition="visible" locator="css=table tbody tr" timeoutMs=10000
            browser operation="extractList" session=${session} itemLocator="css=table tbody tr" fields="{\"标题\":\".title\",\"链接\":\"a@href\"}" limit=5 -> items=rows count=rowCount
            ui.textWindow mode="show" title="抓取结果" text=${rows} monospace=true
            """);

        // 引擎覆盖样例（JSON + 提示），非形态推荐。
        yield return new("解析 JSON 取字段", "数据", """
            [action] name="解析JSON取用户名"
            [variables]
            var name: text = ""
            var found: bool = false
            [steps]
            data operation="json" text="{\"user\":{\"name\":\"demo\"}}" path="user.name" -> value=name found=found
            ui.toast text=${name}
            """);

        // 引擎覆盖样例（正则 + 求和），非形态推荐。
        yield return new("剪贴板百分比求和", "文本", """
            [action] name="剪贴板百分比求和"
            [variables]
            var raw: text = ""
            var nums: list = []
            var total: number = 0
            [steps]
            clipboard operation="readText" -> text=raw
            text operation="regex" text=${raw} pattern="(-?\\d+(?:\\.\\d+)?)\\s*%" group=1 -> list=nums
            data operation="sum" list=${nums} -> number=total
            clipboard operation="writeText" text="合计 ${total}%"
            """);

        yield return new("选中文件运行命令", "脚本", """
            [action] name="选中文件运行命令"
            [variables]
            var path: text = ""
            var found: bool = false
            var stdout: text = ""
            var ok: bool = false
            [steps]
            file operation="selection" -> first=path found=found
            flow.if left=${found} op="isFalse"
              flow.stop
            app operation="runCommand" command="python --version" capture=true -> stdout=stdout ok=ok
            flow.if left=${ok} op="isFalse"
              ui.toast text="脚本失败"
            ui.toast text=${stdout}
            """);

        yield return new("激活窗口并按控件名点击", "桌面", """
            [action] name="激活窗口并点确定"
            [steps]
            window operation="activate" title="记事本"
            window operation="uia" name="确定" action="click" timeoutMs=8000
            """);

        yield return new("用 ui.xaml 显示信息卡", "界面", """
            [action] name="显示信息卡"
            [variables]
            var title: text = "示例"
            [steps]
            ui.xaml xaml="<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Title=\"示例\" Width=\"360\" Height=\"200\"><StackPanel Margin=\"16\"><TextBlock Text=\"{Binding title}\" /></StackPanel></Window>" data={"title":"title"} mode="show"
            """);

        // 引擎覆盖样例（列表 + 结果窗口），非形态推荐。
        yield return new("列表去重排序显示", "数据", """
            [action] name="列表去重排序显示"
            [variables]
            var raw: list = ["b","a","b"]
            var unique: list = []
            var sorted: list = []
            [steps]
            data operation="unique" list=${raw} -> list=unique
            data operation="sort" list=${unique} -> list=sorted
            ui.textWindow mode="show" title="结果" text=${sorted} monospace=true
            """);

        // 第 12 条：复制一个正式动作 → 只改 description → check / sourceDiff（不碰正式库）。
        yield return new("复制正式动作并最小改动", "改动作", "");

        // 第 13 条：脚本动作 create(shape=script, text=脚本体) → check。
        yield return new("脚本动作写选区记录", "文本 / 表格 / 数据", "", Script: true);

        // 第 14 条：无路线命中的冷启动（关键词刻意不落在任何路线词上）。
        yield return new("未知单元冷启动（二维码生成）", "冷启动未知单元", """
            [action] name="生成二维码并提示"
            [variables]
            var file: text = ""
            [steps]
            image operation="qrcodeGen" text="https://example.com" size=240 -> file=file
            ui.toast text="二维码已生成：${file}" durationMs=3000
            """, ColdStart: true);

        // 第 15 条：整段脚本自绘 WPF 窗口（normal + ui 由源码推断），窗口自己关掉才算跑通。
        yield return new("带界面的小工具（自绘窗口）", "做个带界面的小工具，脚本实现", """
            string Main()
            {
                var window = new System.Windows.Window
                {
                    Title = "Golden 界面小工具",
                    Width = 360,
                    Height = 200,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                };
                var panel = new System.Windows.Controls.StackPanel
                {
                    Margin = new System.Windows.Thickness(16),
                };
                panel.Children.Add(new System.Windows.Controls.TextBlock { Text = "自绘窗口已打开" });
                window.Content = panel;

                // 自测里关得掉：窗口起来 800 毫秒后自己关，脚本随 Main 返回结束。
                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(800),
                };
                timer.Tick += (_, _) => { timer.Stop(); window.Close(); };
                window.Loaded += (_, _) => timer.Start();
                window.ShowDialog();
                return "窗口已关闭";
            }
            """, Window: true);
    }

    // ============ 结果（JSON + Markdown） ============

    private static class ReportStore
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static void Save(string jsonPath, RunReport run, string markdownPath)
        {
            var runs = new List<RunReport>();
            if (File.Exists(jsonPath))
            {
                try
                {
                    runs = JsonSerializer.Deserialize<List<RunReport>>(File.ReadAllText(jsonPath), Json)
                           ?? new List<RunReport>();
                }
                catch (JsonException)
                {
                    runs = new List<RunReport>();
                }
            }

            runs.RemoveAll(existing => string.Equals(existing.Label, run.Label, StringComparison.Ordinal));
            runs.Add(run);
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(runs, Json), new UTF8Encoding(false));

            var markdown = new StringBuilder();
            markdown.AppendLine("# Golden task 执行结果（真实 MCP 客户端）");
            markdown.AppendLine();
            markdown.AppendLine("由 `tests/AiGolden` 生成：`dotnet run -- --label \"<本轮>\"`。多轮结果按 label 保留。");
            markdown.AppendLine();

            RunReport? baseline = runs.FirstOrDefault(item => item.Label.Contains("基线", StringComparison.Ordinal))
                                  ?? runs.FirstOrDefault();
            RunReport latest = runs[^1];
            Acceptance(markdown, baseline ?? latest, latest);

            foreach (RunReport item in runs)
            {
                markdown.AppendLine($"## 运行：{item.Label}");
                markdown.AppendLine();
                markdown.AppendLine($"- 时间：{item.Time}");
                markdown.AppendLine($"- 工具：{item.ToolCount} 个 · tools/list {item.ToolChars} 字符 ≈{item.ToolTokens} token · allowRealRun：{item.AllowRealRun}");
                markdown.AppendLine($"- 真跑 / 轨迹：{(item.RunOk ? "✅" : "❌")} {Escape(item.RunDetail)}");
                markdown.AppendLine($"- 真实动作库文本往返：{(item.RoundTripOk ? "✅" : "❌")} {Escape(item.RoundTripDetail)}");
                markdown.AppendLine();
                markdown.AppendLine("| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |");
                markdown.AppendLine("|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|");
                int index = 0;
                foreach (TaskRow task in item.Tasks)
                {
                    index++;
                    markdown.AppendLine($"| {index} | {task.Name} | {task.Calls} | {task.RequestChars} | " +
                                        $"{task.ReceiptChars} | {task.KnowledgeChars} | {task.InputChars} | " +
                                        $"{task.Checks?.ToString() ?? "—"} | {task.RunOutputs?.ToString() ?? "—"} | " +
                                        $"{(task.Runnable ? "✅" : "❌")} | {task.Blocking} | {Escape(task.Detail)} |");
                }

                string checksTotal = item.Tasks.Any(task => task.Checks.HasValue)
                    ? item.Tasks.Sum(task => task.Checks ?? 0).ToString()
                    : "—";
                string runOutputTotal = item.Tasks.Any(task => task.RunOutputs.HasValue)
                    ? item.Tasks.Sum(task => task.RunOutputs ?? 0).ToString()
                    : "—";
                markdown.AppendLine($"| | 合计 | {item.Tasks.Sum(task => task.Calls)} | " +
                                    $"{item.Tasks.Sum(task => task.RequestChars)} | " +
                                    $"{item.Tasks.Sum(task => task.ReceiptChars)} | " +
                                    $"{item.Tasks.Sum(task => task.KnowledgeChars)} | " +
                                    $"{item.Tasks.Sum(task => task.InputChars)} | " +
                                    $"{checksTotal} | {runOutputTotal} | | | |");
                markdown.AppendLine();
                markdown.AppendLine($"- 任务内 check {checksTotal} 次、run_output {runOutputTotal} 次" +
                                    "（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。");
                markdown.AppendLine();
                markdown.AppendLine("| 指标 | 值 |");
                markdown.AppendLine("|------|----|");
                foreach (ProbeRow probe in item.Probes)
                    markdown.AppendLine($"| {probe.Name} | {(probe.Ok ? "✅" : "❌")} {Escape(probe.Detail)}（{probe.Chars} 字符） |");
                if (item.RoundTripRows.Count > 0)
                {
                    markdown.AppendLine();
                    markdown.AppendLine("| 真实动作 | revision 长度 | 文本字符 | 往返一致 |");
                    markdown.AppendLine("|----------|-------------:|---------:|:--------:|");
                    foreach (string row in item.RoundTripRows) markdown.AppendLine(row);
                }

                markdown.AppendLine();
                markdown.AppendLine("### 按工具拆解");
                markdown.AppendLine();
                markdown.AppendLine("| 工具 | 调用 | 请求字符 | 回执字符 |");
                markdown.AppendLine("|------|-----:|---------:|---------:|");
                foreach (ToolRow tool in item.ToolBreakdown)
                    markdown.AppendLine($"| {tool.Tool} | {tool.Calls} | {tool.RequestChars} | {tool.ReceiptChars} |");
                markdown.AppendLine();
            }

            File.WriteAllText(markdownPath, markdown.ToString().TrimEnd() + "\n", new UTF8Encoding(false));
        }

        private static void Acceptance(StringBuilder markdown, RunReport baseline, RunReport latest)
        {
            // 只留一轮时没有基线可比：单列展示，差值行不写。
            bool single = ReferenceEquals(baseline, latest);
            markdown.AppendLine("## 验收数字");
            markdown.AppendLine();
            markdown.AppendLine(single
                ? $"| 项 | 目标 | {latest.Label} | 结果 |"
                : $"| 项 | 目标 | {baseline.Label} | {latest.Label} | 结果 |");
            markdown.AppendLine(single ? "|----|------|---------:|:----:|" : "|----|------|---------:|---------:|:----:|");

            void Row(string name, string target, string before, string after, bool? ok)
            {
                string status = ok == null ? "—" : ok.Value ? "✅" : "❌";
                markdown.AppendLine(single
                    ? $"| {name} | {target} | {after} | {status} |"
                    : $"| {name} | {target} | {before} | {after} | {status} |");
            }

            Row("tools/list token", "≤13000", baseline.ToolTokens.ToString(), latest.ToolTokens.ToString(),
                latest.ToolTokens <= 13000);

            TaskRow? BaseTask(string name) => baseline.Tasks.FirstOrDefault(task => task.Name == name);
            TaskRow? LatestTask(string name) => latest.Tasks.FirstOrDefault(task => task.Name == name);

            TaskRow? happyBefore = BaseTask("剪贴板去空格写回");
            TaskRow? happyAfter = LatestTask("剪贴板去空格写回");
            Row("快乐路径调用", "3（含 run 4）",
                happyBefore == null ? "—" : happyBefore.Calls.ToString(),
                happyAfter == null ? "—" : happyAfter.Calls.ToString(),
                happyAfter is { Calls: <= 3 });

            ProbeRow? Clean(RunReport run) => run.Probes.FirstOrDefault(probe => probe.Name == "干净 check");
            ProbeRow? Bad(RunReport run) => run.Probes.FirstOrDefault(probe => probe.Name == "错误 check");
            ProbeRow? Text(RunReport run) => run.Probes.FirstOrDefault(probe => probe.Name == "StepText 2 步");
            Row("干净 check 字符", "≤700", Clean(baseline)?.Chars.ToString() ?? "—",
                Clean(latest)?.Chars.ToString() ?? "—", Clean(latest) is { Chars: <= 700 });
            Row("错误 check 字符", "≤1500", Bad(baseline)?.Chars.ToString() ?? "—",
                Bad(latest)?.Chars.ToString() ?? "—", Bad(latest) is { Chars: <= 1500 });
            ProbeRow? ConfigProbe(RunReport run) =>
                run.Probes.FirstOrDefault(probe => probe.Name == "配置 / 采纳探针");
            Row("配置 / 采纳探针字符", "≤2200", ConfigProbe(baseline)?.Chars.ToString() ?? "—",
                ConfigProbe(latest)?.Chars.ToString() ?? "—",
                ConfigProbe(latest) is { Ok: true, Chars: <= 2200 });
            Row("2 步 StepText 字符", "≤800", Text(baseline)?.Chars.ToString() ?? "—",
                Text(latest)?.Chars.ToString() ?? "—", Text(latest) is { Chars: > 0 and <= 800 });

            // 新增任务只影响自己：跨轮比较只算两轮共有的任务，否则加一条任务就把总量顶上去。
            var shared = new HashSet<string>(
                latest.Tasks.Select(task => task.Name).Where(name => baseline.Tasks.Any(task => task.Name == name)),
                StringComparer.Ordinal);
            long Sum(RunReport run, Func<TaskRow, long> value) =>
                run.Tasks.Where(task => shared.Contains(task.Name)).Sum(value);

            long beforeInput = Sum(baseline, task => task.InputChars);
            long afterInput = Sum(latest, task => task.InputChars);

            // 不含工具面：每次调用都扣掉 tools/list 字符。工具面只在首次请求里整份下发，之后是缓存命中，
            // 但计量时被加进了每次调用；横比必须剔除，否则 tools/list token 会被乘成「质量回退」。
            long beforeNet = Sum(baseline, task => task.InputChars - baseline.ToolChars * task.Calls);
            long afterNet = Sum(latest, task => task.InputChars - latest.ToolChars * task.Calls);
            if (single)
            {
                Row("每任务总输入（含工具面）", "信息", "", afterInput.ToString(), null);
                Row("每任务总输入（不含工具面）", "信息", "", afterNet.ToString(), null);
            }
            else
            {
                decimal netDrop = beforeNet == 0 ? 0 : 100m - afterNet * 100m / beforeNet;
                string netDelta = netDrop >= 0 ? $"-{netDrop:0.0}%" : $"+{-netDrop:0.0}%";
                Row("每任务总输入（含工具面）", "信息", beforeInput.ToString(), afterInput.ToString(), null);
                Row("每任务总输入（不含工具面）", "信息（旧阈值 -25%）", beforeNet.ToString(),
                    $"{afterNet}（{netDelta}）", null);
                Row("每任务回执字符", "下降", Sum(baseline, task => task.ReceiptChars).ToString(),
                    Sum(latest, task => task.ReceiptChars).ToString(),
                    Sum(latest, task => task.ReceiptChars) < Sum(baseline, task => task.ReceiptChars));
            }
            Row("任务全绿", "全部",
                $"{baseline.Tasks.Count(task => task.Runnable)}/{baseline.Tasks.Count}",
                $"{latest.Tasks.Count(task => task.Runnable)}/{latest.Tasks.Count}",
                latest.Tasks.All(task => task.Runnable) && latest.Tasks.Count >= 14);

            // 第 13 条是脚本形态：guide.read.when 不成立，默认一轮不读任何手册。
            TaskRow? script = LatestTask("脚本动作写选区记录");
            Row("第 13 条脚本路径", "不读手册", "—",
                $"{script?.KnowledgeCalls ?? -1} 次 knowledge", script is { KnowledgeCalls: 0 });

            // 知识读取门禁按 15 条任务全量求和（不套跨轮 shared：新增任务也要计入预算）。
            long knowledgeBefore = baseline.Tasks.Sum(task => task.KnowledgeChars);
            long knowledgeTotal = latest.Tasks.Sum(task => task.KnowledgeChars);
            long maxTaskKnowledge = latest.Tasks.Count == 0 ? 0 : latest.Tasks.Max(task => task.KnowledgeChars);
            Row("单任务知识读取最大", "≤4,000", single ? "—" : baseline.Tasks.Max(task => task.KnowledgeChars).ToString(),
                maxTaskKnowledge.ToString(), maxTaskKnowledge <= 4000);
            Row("知识读取合计", "≤7,600（形态优化）",
                single ? "—" : knowledgeBefore.ToString(),
                knowledgeTotal.ToString(),
                knowledgeTotal <= 7600);
            markdown.AppendLine();
            markdown.AppendLine("- 每任务总输入：含工具面 = 每次调用都带 `tools/list`（信息）；不含工具面 = 每次调用扣除工具面后" +
                                $"按同口径对比（信息）。工具面自 P0 全暴露后单次 {latest.ToolChars} 字符，不剔除会被乘进每次调用，误读成「质量回退」；" +
                                "旧 -25% 是混合口径的 P0 前目标，剔除后两轮内容持平。");
            markdown.AppendLine();
        }

        private static string Escape(string text) =>
            text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
    }
}
