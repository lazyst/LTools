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
/// 用 <c>--label &lt;名字&gt;</c> 区分轮次（默认「当前」）；首轮建议 <c>--label "P0 基线"</c>。
/// 工具能力按 <c>tools/list</c> 的参数探测：老服务走 create → write → check，新服务走
/// create(program, check=true) → save(checkToken)，同一份 harness 能测前后两版。
/// </para>
/// </remarks>
internal static class Program
{
    private sealed record GoldenTask(string Name, string Keyword, string Program,
        bool Script = false, bool ColdStart = false);

    private sealed record CallRow(string Scope, string Tool, int RequestChars, int ReceiptChars);

    private sealed record TaskRow(string Name, int Calls, long RequestChars, long ReceiptChars,
        long InputChars, int? Checks, int? RunOutputs, bool Runnable, int Blocking, string Detail);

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

    private static McpClient _client = null!;
    private static string _scope = "setup";
    private static int _toolsChars;

    private static bool _createTakesProgram;
    private static bool _createTakesCheck;
    private static bool _writeTakesText;
    private static bool _openTakesFormat;
    private static bool _checkTakesSections;
    private static bool _saveTakesRequestId;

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
                DetectCapabilities(tools);

                Console.WriteLine($"已连接：{tools.Count} 个工具，tools/list {_toolsChars} 字符 ≈{toolTokens} token" +
                                  $"（{charsPerToken:0.00} 字符/token，allowRealRun={allowRealRun}）");
                Console.WriteLine($"能力：create(program={_createTakesProgram}, check={_createTakesCheck}) " +
                                  $"write(stepsText={_writeTakesText}) open(format={_openTakesFormat}) " +
                                  $"check(sections={_checkTakesSections})");

                var taskRows = new List<TaskRow>();
                bool allRunnable = true;
                foreach (GoldenTask task in Tasks(full))
                {
                    int start = Calls.Count;
                    _scope = task.Name;
                    (bool runnable, int blocking, string detail) = task.ColdStart
                        ? await RunColdStartTask(task)
                        : task.Script
                            ? await RunScriptTask(task)
                            : task.Program.Length == 0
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
                                  $"（tools≤2200t，guide≤2000，units≤3200，干净 check≤700，错误 check≤1500，StepText≤800）");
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
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });

        if (_createTakesProgram && _createTakesCheck)
        {
            // 新路径：建草稿 + 写初稿 + 首次 check（1 次调用）。
            using JsonDocument program = JsonDocument.Parse(task.Program);
            JsonElement created = await Call("ltools_staging_create", new()
            {
                ["title"] = "Golden · " + task.Name,
                ["description"] = "golden task",
                ["program"] = program.RootElement,
                ["check"] = true,
                ["requestId"] = "golden-create-" + Guid.NewGuid().ToString("N")[..8],
            });
            string id = created.GetProperty("draftId").GetString()!;
            Created.Add(id);
            JsonElement check = created.GetProperty("check");
            bool runnable = Runnable(check);
            int blocking = Blocking(check);
            string detail = runnable ? "create(program, check) 首次通过" : FirstIssues(check);

            // 保存：checkToken 直接复用，不重复 check（快乐路径 3 次调用）。
            await Save(id, Revision(created), check, "golden task");
            return (runnable, blocking, detail);
        }

        JsonElement legacy = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden task",
        });
        string legacyId = legacy.GetProperty("draftId").GetString()!;
        Created.Add(legacyId);
        string revision = legacy.GetProperty("revision").GetString()!;

        using JsonDocument legacyProgram = JsonDocument.Parse(task.Program);
        JsonElement written = await Call("ltools_staging_write", new()
        {
            ["draftId"] = legacyId,
            ["program"] = legacyProgram.RootElement,
            ["expectedRevision"] = revision,
        });

        JsonElement legacyCheck = await Call("ltools_staging_check",
            new() { ["draftId"] = legacyId, ["checkScripts"] = false });
        bool legacyRunnable = Runnable(legacyCheck);
        int legacyBlocking = Blocking(legacyCheck);
        string legacyDetail = legacyRunnable ? "首次通过" : FirstIssues(legacyCheck);
        await Save(legacyId, Revision(legacyCheck) ?? Revision(written) ?? revision, legacyCheck, "golden task");
        return (legacyRunnable, legacyBlocking, legacyDetail);
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunScriptTask(GoldenTask task)
    {
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });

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

        if (_createTakesProgram && _createTakesCheck)
        {
            JsonElement created = await Call("ltools_staging_create", new()
            {
                ["title"] = "Golden · " + task.Name,
                ["description"] = "golden script task",
                ["shape"] = "script",
                ["source"] = source,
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
                ? "create(shape=script, source, check) → contracts"
                : FirstIssues(scriptCheck);
            await Save(id, Revision(created), scriptCheck, "golden script task");
            return (scriptRunnable && scriptContract, scriptBlocking, scriptDetail);
        }

        JsonElement legacy = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden script task",
            ["shape"] = "script",
        });
        string legacyId = legacy.GetProperty("draftId").GetString()!;
        Created.Add(legacyId);

        JsonElement written = await Call("ltools_staging_write", new()
        {
            ["draftId"] = legacyId,
            ["source"] = source,
        });
        JsonElement check = await Call("ltools_staging_check",
            new() { ["draftId"] = legacyId, ["checkScripts"] = true });
        bool runnable = Runnable(check) &&
                        string.Equals(legacy.GetProperty("shape").GetString(), "script", StringComparison.Ordinal);
        bool contract = HasContract(check, "api/selection");
        int blocking = Blocking(check);
        string detail = runnable && contract
            ? "create(shape) → write(source) → check"
            : FirstIssues(check);
        await Save(legacyId, Revision(check) ?? Revision(written) ?? legacy.GetProperty("revision").GetString()!,
            check, "golden script task");
        return (runnable && contract, blocking, detail);
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunEditTask(GoldenTask task)
    {
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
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
        string revision = created.GetProperty("revision").GetString()!;

        JsonElement patched = await Call("ltools_staging_patch", new()
        {
            ["draftId"] = id,
            ["expectedRevision"] = revision,
            ["patch"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["op"] = "set",
                    ["path"] = "/description",
                    ["value"] = "golden edit",
                },
            },
        });
        string patchedRevision = patched.GetProperty("revision").GetString()!;
        bool patchToken = patched.TryGetProperty("checkToken", out JsonElement patchTokenValue) &&
                          patchTokenValue.ValueKind == JsonValueKind.String;
        bool patchClean = patched.TryGetProperty("blocking", out JsonElement patchBlocking) &&
                          patchBlocking.TryGetInt32(out int patchErrors) && patchErrors == 0;

        var checkArgs = new Dictionary<string, object?> { ["draftId"] = id, ["checkScripts"] = false };
        if (_checkTakesSections) checkArgs["sections"] = "sourceDiff";
        JsonElement check = await Call("ltools_staging_check", checkArgs);
        bool runnable = Runnable(check);
        int blocking = Blocking(check);

        // 新 check 默认不带 sourceDiff（按需）；老 check 一直带。
        bool diffOk = check.TryGetProperty("sourceDiff", out JsonElement sourceDiff) &&
                      sourceDiff.ValueKind == JsonValueKind.Object &&
                      sourceDiff.TryGetProperty("diff", out JsonElement diff) &&
                      diff.TryGetProperty("changes", out JsonElement changes) &&
                      changes.ValueKind == JsonValueKind.Array && changes.GetArrayLength() > 0;
        string detail = runnable && diffOk
            ? $"复制 {actionId} 后只改 description，sourceDiff 可用（patch blocking=0 / token={patchToken}/{patchClean}）"
            : FirstIssues(check);
        await Save(id, Revision(check) ?? patchedRevision, check, "golden edit task");
        return (runnable && diffOk, blocking, detail);
    }

    /// <summary>
    /// 第 14 条：guide 未命中的冷启动。guide 只给「either」，agent 用 units 的索引与规格卡
    /// 找到 image.qrcodeGen，再写一份能过的草稿。
    /// </summary>
    private static async Task<(bool Runnable, int Blocking, string Detail)> RunColdStartTask(GoldenTask task)
    {
        JsonElement guide = await Call("ltools_guide", new() { ["task"] = task.Keyword, ["brief"] = true });
        string shape = guide.TryGetProperty("shape", out JsonElement s) ? s.GetString() ?? "" : "";
        bool missed = shape == "either";

        JsonElement list = await Call("ltools_units", new() { ["query"] = "二维码", ["limit"] = 10 });
        bool found = HasUnit(list, "image.qrcodeGen");
        JsonElement spec = found
            ? await Call("ltools_units", new() { ["key"] = "image.qrcodeGen" })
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

        using JsonDocument program = JsonDocument.Parse(task.Program);
        if (_createTakesProgram && _createTakesCheck)
        {
            JsonElement created = await Call("ltools_staging_create", new()
            {
                ["title"] = "Golden · " + task.Name,
                ["description"] = "golden cold start task",
                ["program"] = program.RootElement,
                ["check"] = true,
                ["requestId"] = "golden-cold-" + Guid.NewGuid().ToString("N")[..8],
            });
            string id = created.GetProperty("draftId").GetString()!;
            Created.Add(id);
            JsonElement coldCheck = created.GetProperty("check");
            bool coldRunnable = Runnable(coldCheck);
            int coldBlocking = Blocking(coldCheck);
            string coldDetail = missed && found && hasInputs && coldRunnable
                ? "guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过"
                : FirstIssues(coldCheck);
            await Save(id, Revision(created), coldCheck, "golden cold start task");
            return (missed && found && hasInputs && coldRunnable, coldBlocking, coldDetail);
        }

        JsonElement legacy = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden cold start task",
        });
        string legacyId = legacy.GetProperty("draftId").GetString()!;
        Created.Add(legacyId);
        string revision = legacy.GetProperty("revision").GetString()!;
        JsonElement written = await Call("ltools_staging_write", new()
        {
            ["draftId"] = legacyId,
            ["program"] = program.RootElement,
            ["expectedRevision"] = revision,
        });
        JsonElement check = await Call("ltools_staging_check",
            new() { ["draftId"] = legacyId, ["checkScripts"] = false });
        bool ok = Runnable(check);
        string legacyDetail = missed && found && hasInputs && ok
            ? "guide 未命中 → units 发现 image.qrcodeGen → 首次通过"
            : FirstIssues(check);
        await Save(legacyId, Revision(check) ?? Revision(written) ?? revision, check, "golden cold start task");
        return (missed && found && hasInputs && ok, Blocking(check), legacyDetail);
    }

    private static async Task Save(string draftId, string? revision, JsonElement check, string? summary)
    {
        var args = new Dictionary<string, object?> { ["draftId"] = draftId };
        if (!string.IsNullOrWhiteSpace(revision)) args["expectedRevision"] = revision;
        if (summary != null) args["summary"] = summary;
        if (check.ValueKind == JsonValueKind.Object &&
            check.TryGetProperty("checkToken", out JsonElement token) &&
            token.ValueKind == JsonValueKind.String)
            args["checkToken"] = token.GetString();
        if (_saveTakesRequestId) args["requestId"] = "golden-save-" + draftId;
        await Call("ltools_staging_save", args);
    }

    // ============ 探针 ============

    private static async Task<List<ProbeRow>> RunProbes()
    {
        var rows = new List<ProbeRow>();

        foreach ((string name, string? task, bool brief) in new[]
                 {
                     ("guide 默认", (string?)null, false),
                     ("guide brief", "文本", true),
                     ("guide 任务", "文本", false),
                 })
        {
            var args = new Dictionary<string, object?>();
            if (task != null) args["task"] = task;
            if (brief) args["brief"] = true;
            await Call("ltools_guide", args);
            long chars = ReceiptChars();
            rows.Add(new ProbeRow(name, $"回执 {chars} 字符（预算 2000）", chars, chars <= 2000));
        }

        foreach ((string task, string expected) in new[]
                 {
                     ("等窗口出现", "steps"),
                     ("把剪贴板文字转大写", "script"),
                 })
        {
            JsonElement guide = await Call("ltools_guide", new()
            {
                ["task"] = task,
                ["brief"] = true,
            });
            string shape = guide.TryGetProperty("shape", out JsonElement shapeValue)
                ? shapeValue.GetString() ?? "?"
                : "?";
            rows.Add(new ProbeRow($"shape · {task}", $"shape={shape}（期望 {expected}）", ReceiptChars(), shape == expected));
        }

        JsonElement units = await Call("ltools_units", new());
        long unitChars = ReceiptChars();
        rows.Add(new ProbeRow("units 索引",
            $"{unitChars} 字符；units={(units.TryGetProperty("units", out JsonElement list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0)}",
            unitChars, unitChars <= 3200));

        (string checkId, string checkRevision) = await ProbeDraft("干净 / 错误 check");
        try
        {
            using var clean = JsonDocument.Parse("""
                {"name":"检查体积","variables":[{"key":"raw","type":"text","default":""}],
                 "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                          {"unit":"ui.toast","in":{"text":"${raw}"}}]}
                """);
            JsonElement cleanWrite = await Call("ltools_staging_write", new()
            {
                ["draftId"] = checkId,
                ["program"] = clean.RootElement,
                ["expectedRevision"] = checkRevision,
            });
            checkRevision = Revision(cleanWrite) ?? checkRevision;
            JsonElement cleanCheck = await Call("ltools_staging_check",
                new() { ["draftId"] = checkId, ["checkScripts"] = false }, allowError: true);
            long cleanChars = ReceiptChars();
            rows.Add(new ProbeRow("干净 check", $"{cleanChars} 字符（ok={Runnable(cleanCheck)}）", cleanChars,
                cleanChars <= 700));

            using var bad = JsonDocument.Parse("""
                {"name":"坏单元","steps":[{"unit":"no.such.unit","in":{"x":1}}]}
                """);
            JsonElement badWrite = await Call("ltools_staging_write", new()
            {
                ["draftId"] = checkId,
                ["program"] = bad.RootElement,
                ["expectedRevision"] = checkRevision,
            });
            checkRevision = Revision(badWrite) ?? checkRevision;
            JsonElement badCheck = await Call("ltools_staging_check",
                new() { ["draftId"] = checkId, ["checkScripts"] = false }, allowError: true);
            long badChars = ReceiptChars();
            int blocking = Blocking(badCheck);
            rows.Add(new ProbeRow("错误 check", $"{badChars} 字符，blocking={blocking}", badChars,
                badChars <= 1500));
        }
        finally
        {
            await Delete(checkId);
        }

        if (_writeTakesText && _openTakesFormat)
        {
            (string textId, string textRevision) = await ProbeDraft("StepText 往返");
            try
            {
                const string steps = "text.clipboard operation=\"read\" -> text=raw\ntext.process operation=\"trim\" text=${raw} -> text=clean";
                using var vars = JsonDocument.Parse("""
                    [{"key":"raw","type":"text","default":""},{"key":"clean","type":"text","default":""}]
                    """);
                JsonElement written = await Call("ltools_staging_write", new()
                {
                    ["draftId"] = textId,
                    ["stepsText"] = steps,
                    ["variables"] = vars.RootElement,
                    ["expectedRevision"] = textRevision,
                });
                textRevision = Revision(written) ?? textRevision;

                JsonElement opened = await Call("ltools_staging_open", new()
                {
                    ["draftId"] = textId,
                    ["format"] = "text",
                });
                string canonical = TextOf(opened);
                long chars = canonical.Length;
                rows.Add(new ProbeRow("StepText 2 步", $"{chars} 字符（含注释与变量声明）", chars, chars <= 800));

                // 写回同一份文本 → 再读 → 一字不差。
                JsonElement rewritten = await Call("ltools_staging_write", new()
                {
                    ["draftId"] = textId,
                    ["stepsText"] = canonical,
                    ["expectedRevision"] = textRevision,
                });
                textRevision = Revision(rewritten) ?? textRevision;
                JsonElement reopened = await Call("ltools_staging_open", new()
                {
                    ["draftId"] = textId,
                    ["format"] = "text",
                });
                bool same = TextOf(reopened) == canonical;
                rows.Add(new ProbeRow("StepText 写回", same ? "一字不差" : "回读与写入不一致", canonical.Length, same));
            }
            finally
            {
                await Delete(textId);
            }
        }
        else
        {
            rows.Add(new ProbeRow("StepText 2 步", "本轮服务未提供 stepsText / format=text（P2 前）", 0, true));
        }

        return rows;
    }

    private static async Task<(bool Ok, string Detail, List<string> Rows)> RunActionLibraryRoundTrip()
    {
        if (!(_writeTakesText && _openTakesFormat))
            return (true, "P2 前：跳过真实动作库文本往返", new List<string>());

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

                JsonElement first = await Call("ltools_staging_open", new() { ["draftId"] = id, ["format"] = "text" });
                string t1 = TextOf(first);
                JsonElement written = await Call("ltools_staging_write", new()
                {
                    ["draftId"] = id,
                    ["stepsText"] = t1,
                    ["expectedRevision"] = Revision(created),
                });
                string revision = Revision(written) ?? "";
                JsonElement second = await Call("ltools_staging_open", new() { ["draftId"] = id, ["format"] = "text" });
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
            using var program = JsonDocument.Parse("""
                {"name":"Golden 真跑冒烟","variables":[{"key":"x","type":"number","default":0},{"key":"y","type":"number","default":0}],
                 "steps":[{"unit":"flow.set","in":{"name":"x","value":1}},
                          {"unit":"data.calc","in":{"operation":"add","a":1,"b":2},"out":{"number":"y"}}]}
                """);
            JsonElement written = await Call("ltools_staging_write", new()
            {
                ["draftId"] = id,
                ["program"] = program.RootElement,
                ["expectedRevision"] = revision,
            });
            revision = Revision(written) ?? revision;

            JsonElement run = await Call("ltools_staging_run", new()
            {
                ["draftId"] = id,
                ["expectedRevision"] = revision,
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
            bool requireOutputs = _createTakesCheck;   // P1 前顶层 outputs 为空，不当作失败。

            bool tracesInline = run.TryGetProperty("traces", out JsonElement traces) &&
                                traces.ValueKind == JsonValueKind.Array && traces.GetArrayLength() >= 2;
            // wait=true 已经拿到终态：轨迹总数够就不再额外 run_output（P4-4）。
            int traceCount = tracesInline ? traces.GetArrayLength() : traceTotal;

            bool ok = finished && !timedOut && state == "ok" && traceTotal >= 2 && traceCount >= 2 &&
                      (outputs || !requireOutputs);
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

        return new TaskRow(name, rows.Count, request, receipt, input,
            rows.Count(row => row.Tool == "ltools_staging_check"),
            rows.Count(row => row.Tool == "ltools_run_output"),
            runnable, blocking, detail);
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

    private static void DetectCapabilities(IEnumerable<McpClientTool> tools)
    {
        var list = tools.ToList();
        McpClientTool? Tool(string name) => list.FirstOrDefault(tool => tool.Name == name);
        static bool Has(McpClientTool? tool, string property)
        {
            if (tool == null || tool.JsonSchema.ValueKind != JsonValueKind.Object) return false;
            return tool.JsonSchema.TryGetProperty("properties", out JsonElement properties) &&
                   properties.ValueKind == JsonValueKind.Object &&
                   properties.TryGetProperty(property, out _);
        }

        _createTakesProgram = Has(Tool("ltools_staging_create"), "program");
        _createTakesCheck = Has(Tool("ltools_staging_create"), "check");
        _writeTakesText = Has(Tool("ltools_staging_write"), "stepsText");
        // staging_open 不常驻（guide.more 按名列出），tools/list 看不到它的参数；同版本一起提供 P2。
        _openTakesFormat = _writeTakesText;
        _checkTakesSections = Has(Tool("ltools_staging_check"), "sections");
        _saveTakesRequestId = Has(Tool("ltools_staging_save"), "requestId");
    }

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

    private static bool HasUnit(JsonElement list, string key) =>
        list.ValueKind == JsonValueKind.Object &&
        list.TryGetProperty("units", out JsonElement units) && units.ValueKind == JsonValueKind.Array &&
        units.EnumerateArray().Any(item =>
            item.TryGetProperty("key", out JsonElement itemKey) && itemKey.GetString() == key);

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
        bool ok = run.ToolTokens <= 2200;
        parts.Add($"tools {run.ToolTokens}t/2200");

        ProbeRow? clean = run.Probes.FirstOrDefault(probe => probe.Name == "干净 check");
        ProbeRow? bad = run.Probes.FirstOrDefault(probe => probe.Name == "错误 check");
        ProbeRow? stepText = run.Probes.FirstOrDefault(probe => probe.Name == "StepText 2 步");
        foreach (ProbeRow guide in run.Probes.Where(probe => probe.Name.StartsWith("guide", StringComparison.Ordinal)))
        {
            ok &= guide.Chars <= 2000;
            parts.Add($"{guide.Name} {guide.Chars}/2000");
        }

        ProbeRow? units = run.Probes.FirstOrDefault(probe => probe.Name == "units 索引");
        if (units != null)
        {
            ok &= units.Chars <= 3200;
            parts.Add($"units {units.Chars}/3200");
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
            {"name":"等记事本并提示","variables":[{"key":"found","type":"bool","default":false},{"key":"done","type":"bool","default":false}],
             "steps":[{"unit":"window.wait","in":{"condition":"appear","title":"记事本","timeoutMs":5000},"out":{"found":"found","done":"done"}},
                      {"unit":"ui.toast","in":{"text":"等到了：${done}","durationMs":3000}}]}
            """);

        // 引擎覆盖样例（剪贴板 + 文本单元），非形态推荐。
        yield return new("剪贴板去空格写回", "文本", """
            {"name":"剪贴板去空格写回","variables":[{"key":"raw","type":"text","default":""},{"key":"clean","type":"text","default":""}],
             "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                      {"unit":"text.process","in":{"operation":"trim","text":{"var":"raw"}},"out":{"text":"clean"}},
                      {"unit":"text.clipboard","in":{"operation":"write","text":{"var":"clean"}}}]}
            """);

        yield return new("截前台窗口并识字", "屏幕", """
            {"name":"截前台窗口识字","variables":[{"key":"shot","type":"text","default":""},{"key":"words","type":"text","default":""}],
             "steps":[{"unit":"screen.capture","in":{"mode":"foreground"},"out":{"file":"shot"}},
                      {"unit":"screen.ocr","in":{"image":{"var":"shot"}},"out":{"text":"words"}},
                      {"unit":"ui.toast","in":{"text":{"var":"words"},"durationMs":6000}}]}
            """);

        yield return new("打开网页读标题", "网页", """
            {"name":"打开网页读标题","variables":[{"key":"session","type":"text","default":""},{"key":"heading","type":"text","default":""}],
             "steps":[{"unit":"browser.open","in":{"url":"https://example.com","newTab":true},"out":{"session":"session"}},
                      {"unit":"browser.getText","in":{"session":{"var":"session"},"locator":"css=h1","timeoutMs":10000},"out":{"text":"heading"}},
                      {"unit":"ui.toast","in":{"text":{"var":"heading"}}}]}
            """);

        yield return new("抓网页列表前 5 条", "网页", """
            {"name":"抓网页列表前5条","variables":[{"key":"session","type":"text","default":""},{"key":"rows","type":"list","default":[]},{"key":"rowCount","type":"number","default":0}],
             "steps":[{"unit":"browser.open","in":{"url":"https://example.com/list","newTab":true},"out":{"session":"session"}},
                      {"unit":"browser.wait","in":{"session":{"var":"session"},"condition":"visible","locator":"css=table tbody tr","timeoutMs":10000}},
                      {"unit":"browser.extractList","in":{"session":{"var":"session"},"itemLocator":"css=table tbody tr","fields":"{\"标题\":\".title\",\"链接\":\"a@href\"}","limit":5},"out":{"items":"rows","count":"rowCount"}},
                      {"unit":"ui.textWindow","in":{"mode":"show","title":"抓取结果","text":{"var":"rows"},"monospace":true}}]}
            """);

        // 引擎覆盖样例（JSON + 提示），非形态推荐。
        yield return new("解析 JSON 取字段", "数据", """
            {"name":"解析JSON取用户名","variables":[{"key":"name","type":"text","default":""},{"key":"found","type":"bool","default":false}],
             "steps":[{"unit":"data.json","in":{"text":"{\"user\":{\"name\":\"demo\"}}","path":"user.name"},"out":{"value":"name","found":"found"}},
                      {"unit":"ui.toast","in":{"text":{"var":"name"}}}]}
            """);

        // 引擎覆盖样例（正则 + 求和），非形态推荐。
        yield return new("剪贴板百分比求和", "文本", """
            {"name":"剪贴板百分比求和","variables":[{"key":"raw","type":"text","default":""},{"key":"nums","type":"list","default":[]},{"key":"total","type":"number","default":0}],
             "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                      {"unit":"text.regex","in":{"text":{"var":"raw"},"pattern":"(-?\\d+(?:\\.\\d+)?)\\s*%","group":1},"out":{"list":"nums"}},
                      {"unit":"data.list","in":{"operation":"sum","list":{"var":"nums"}},"out":{"number":"total"}},
                      {"unit":"text.clipboard","in":{"operation":"write","text":"合计 ${total}%"}}]}
            """);

        yield return new("选中文件运行命令", "脚本", """
            {"name":"选中文件运行命令","variables":[{"key":"path","type":"text","default":""},{"key":"found","type":"bool","default":false},{"key":"stdout","type":"text","default":""},{"key":"ok","type":"bool","default":false}],
             "steps":[{"unit":"file.selection","out":{"first":"path","found":"found"}},
                      {"unit":"flow.if","when":{"rows":[{"left":{"var":"found"},"op":"isFalse"}]},"then":[{"unit":"flow.stop"}]},
                      {"unit":"app.runCommand","in":{"command":"python --version","capture":true},"out":{"stdout":"stdout","ok":"ok"}},
                      {"unit":"flow.if","when":{"rows":[{"left":{"var":"ok"},"op":"isFalse"}]},"then":[{"unit":"ui.toast","in":{"text":"脚本失败"}}]},
                      {"unit":"ui.toast","in":{"text":{"var":"stdout"}}}]}
            """);

        yield return new("激活窗口并按控件名点击", "桌面", """
            {"name":"激活窗口并点确定","steps":[
              {"unit":"window.operate","in":{"operation":"activate","title":"记事本"}},
              {"unit":"ui.uia","in":{"name":"确定","action":"click","timeoutMs":8000}}]}
            """);

        yield return new("用 ui.xaml 显示信息卡", "界面", """
            {"name":"显示信息卡","variables":[{"key":"title","type":"text","default":"示例"}],
             "steps":[{"unit":"ui.xaml","in":{"xaml":"<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Title=\"示例\" Width=\"360\" Height=\"200\"><StackPanel Margin=\"16\"><TextBlock Text=\"{Binding title}\" /></StackPanel></Window>","data":{"title":"title"},"mode":"show"}}]}
            """);

        // 引擎覆盖样例（列表 + 结果窗口），非形态推荐。
        yield return new("列表去重排序显示", "数据", """
            {"name":"列表去重排序显示","variables":[{"key":"raw","type":"list","default":["b","a","b"]},{"key":"unique","type":"list","default":[]},{"key":"sorted","type":"list","default":[]}],
             "steps":[{"unit":"data.list","in":{"operation":"unique","list":{"var":"raw"}},"out":{"list":"unique"}},
                      {"unit":"data.list","in":{"operation":"sort","list":{"var":"unique"}},"out":{"list":"sorted"}},
                      {"unit":"ui.textWindow","in":{"mode":"show","title":"结果","text":{"var":"sorted"},"monospace":true}}]}
            """);

        // 第 12 条：复制一个正式动作 → 只改 description → check / diff（不碰正式库）。
        yield return new("复制正式动作并最小改动", "改动作", "");

        // 第 13 条：脚本动作 create(shape=script) → write(source) → check。
        yield return new("脚本动作写选区记录", "文本 / 表格 / 数据", "", Script: true);

        // 第 14 条：无路线命中的冷启动（关键词刻意不落在任何路线词上）。
        yield return new("未知单元冷启动（二维码生成）", "冷启动未知单元", """
            {"name":"生成二维码并提示","variables":[{"key":"file","type":"text","default":""}],
             "steps":[{"unit":"image.qrcodeGen","in":{"text":"https://example.com","size":240},"out":{"file":"file"}},
                      {"unit":"ui.toast","in":{"text":"二维码已生成：${file}","durationMs":3000}}]}
            """, ColdStart: true);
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
            markdown.AppendLine("由 `tests/AiGolden` 生成：`dotnet run -- --label \"P0 基线\"`。多轮结果按 label 保留。");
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
                markdown.AppendLine("| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |");
                markdown.AppendLine("|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|");
                int index = 0;
                foreach (TaskRow task in item.Tasks)
                {
                    index++;
                    markdown.AppendLine($"| {index} | {task.Name} | {task.Calls} | {task.RequestChars} | " +
                                        $"{task.ReceiptChars} | {task.InputChars} | " +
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
            markdown.AppendLine("## 验收数字");
            markdown.AppendLine();
            markdown.AppendLine("| 项 | 目标 | " + baseline.Label + " | " + latest.Label + " | 结果 |");
            markdown.AppendLine("|----|------|---------:|---------:|:----:|");

            void Row(string name, string target, string before, string after, bool? ok)
            {
                string status = ok == null ? "—" : ok.Value ? "✅" : "❌";
                markdown.AppendLine($"| {name} | {target} | {before} | {after} | {status} |");
            }

            Row("tools/list token", "≤2200", baseline.ToolTokens.ToString(), latest.ToolTokens.ToString(),
                latest.ToolTokens <= 2200);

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
            Row("2 步 StepText 字符", "≤800", Text(baseline)?.Chars.ToString() ?? "—",
                Text(latest)?.Chars.ToString() ?? "—", Text(latest) is { Chars: > 0 and <= 800 });

            long beforeInput = baseline.Tasks.Sum(task => task.InputChars);
            long afterInput = latest.Tasks.Sum(task => task.InputChars);
            decimal drop = beforeInput == 0 ? 0 : 100m - afterInput * 100m / beforeInput;
            Row("每任务总输入", "≤基线 -25%", beforeInput.ToString(),
                $"{afterInput}（-{drop:0.0}%）", drop >= 25);
            Row("每任务回执字符", "下降", baseline.Tasks.Sum(task => task.ReceiptChars).ToString(),
                latest.Tasks.Sum(task => task.ReceiptChars).ToString(),
                latest.Tasks.Sum(task => task.ReceiptChars) < baseline.Tasks.Sum(task => task.ReceiptChars));
            Row("任务全绿", "14/14",
                $"{baseline.Tasks.Count(task => task.Runnable)}/{baseline.Tasks.Count}",
                $"{latest.Tasks.Count(task => task.Runnable)}/{latest.Tasks.Count}",
                latest.Tasks.All(task => task.Runnable) && latest.Tasks.Count >= 14);
            markdown.AppendLine();
        }

        private static string Escape(string text) =>
            text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
    }
}
