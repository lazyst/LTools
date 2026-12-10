using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AiGolden;

/// <summary>
/// 12 条 golden task 的真实 MCP 客户端执行器：走 HTTP MCP（不是直接调 handler），
/// 逐条记录工具调用数、首次 check 是否 runnable、阻塞数与失败归因。
/// </summary>
internal static class Program
{
    private sealed record GoldenTask(string Name, string Keyword, string Query, string Program,
        string[] ExpectedUnits, bool Script = false);

    private static int _calls;
    private static readonly List<string> _created = new();
    private static McpClient _client = null!;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        string? config = FindConfig();
        if (config == null)
        {
            Console.WriteLine("找不到 ai/mcp.json：请从仓库根或 tests/AiGolden 运行，并先启动 LTools。");
            return 2;
        }

        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(config));
        int port = settings.RootElement.GetProperty("port").GetInt32();
        string token = settings.RootElement.GetProperty("token").GetString() ?? "";
        bool allowRealRun = settings.RootElement.TryGetProperty("allowRealRun", out JsonElement allow) && allow.GetBoolean();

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
                string toolJson = JsonSerializer.Serialize(tools.Select(tool => new
                {
                    name = tool.Name,
                    description = tool.Description,
                    schema = tool.JsonSchema.ToString(),
                }));
                int toolTokens = toolJson.Length / 4;
                bool toolsOk = tools.Count <= 12 && toolTokens <= 5000;
                Console.WriteLine($"已连接：{tools.Count} 个工具，tools/list ≈{toolTokens} token（上限 12 / 5000）（allowRealRun={allowRealRun}）");

                var rows = new List<string>();
                bool allRunnable = true;
                foreach (GoldenTask task in Tasks())
                {
                    _calls = 0;
                    (bool runnable, int blocking, string detail) = task.Script
                        ? await RunScriptTask(task)
                        : await RunTask(task);
                    allRunnable &= runnable;
                    rows.Add($"| {rows.Count + 1} | {task.Name} | {_calls} | {(runnable ? "✅" : "❌")} | {blocking} | {detail} |");
                    Console.WriteLine($"[{(runnable ? "PASS" : "FAIL")}] {task.Name} · {_calls} 次工具 · blocking={blocking} {detail}");
                }

                (bool runOk, string runDetail) = await RunSmoke(allowRealRun);
                Console.WriteLine($"[{(runOk ? "PASS" : "INFO")}] 真跑 / 轨迹视图 · {runDetail}");

                // 收尾：把这一轮建过的草稿再删一遍（每个用例的 finally 已删过，这里兜底并报实数）。
                foreach (string id in _created.Distinct(StringComparer.Ordinal))
                {
                    try { await Call("ltools_staging_delete", new() { ["draftId"] = id }); }
                    catch { /* 已经删掉的会报找不到，忽略 */ }
                }

                int leaked = 0;
                try
                {
                    JsonElement list = await Call("ltools_staging_list", new());
                    var alive = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonElement draft in list.GetProperty("drafts").EnumerateArray())
                        alive.Add(draft.GetProperty("id").GetString() ?? "");
                    leaked = _created.Distinct(StringComparer.Ordinal).Count(alive.Contains);
                }
                catch { /* 列表失败不影响结果 */ }

                int made = _created.Distinct(StringComparer.Ordinal).Count();
                Console.WriteLine($"清理：{made - leaked}/{made} 个测试草稿已删除" + (leaked > 0 ? $"，仍剩 {leaked} 个" : ""));

                string output = Path.Combine(AppContext.BaseDirectory, "golden-results.md");
                var markdown = new StringBuilder();
                markdown.AppendLine("# Golden task 执行结果（真实 MCP 客户端）");
                markdown.AppendLine();
                markdown.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                markdown.AppendLine($"- 工具数：{tools.Count} · allowRealRun：{allowRealRun}");
                markdown.AppendLine();
                markdown.AppendLine("| # | 任务 | 工具调用 | 首次 check | blocking | 说明 |");
                markdown.AppendLine("|---|------|---------:|:----------:|---------:|------|");
                foreach (string row in rows) markdown.AppendLine(row);
                markdown.AppendLine();
                markdown.AppendLine("- 真跑 / 轨迹视图：" + runDetail);
                File.WriteAllText(output, markdown.ToString(), new UTF8Encoding(false));
                Console.WriteLine("结果：" + output);

                Console.WriteLine($"汇总：tasks={allRunnable} run={runOk} tools={toolsOk}（{tools.Count} 个 / {toolTokens} token）");
                return allRunnable && runOk && toolsOk ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("连接 MCP 失败：" + ex.Message);
            Console.WriteLine("先启动 LTools，并在 设置 → 连接 → AI 助手 启用本机 MCP 服务。");
            return 2;
        }
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunTask(GoldenTask task)
    {
        if (task.Program.Length == 0) return await RunEditTask(task);

        // guide(normal) 直接带路线精简卡，省掉逐个 units_get。
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["depth"] = "normal" });

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden task",
        });
        string id = created.GetProperty("draftId").GetString()!;
        _created.Add(id);
        string revision = created.GetProperty("revision").GetString()!;

        try
        {
            using JsonDocument program = JsonDocument.Parse(task.Program);
            await Call("ltools_staging_write", new()
            {
                ["draftId"] = id,
                ["program"] = program.RootElement,
                ["expectedRevision"] = revision,
            });

            JsonElement check = await Call("ltools_staging_check", new() { ["draftId"] = id, ["checkScripts"] = false });
            bool runnable = check.GetProperty("ok").GetBoolean() && check.GetProperty("runnable").GetBoolean();
            int blocking = check.GetProperty("blocking").GetInt32();
            string detail = runnable ? "首次通过" : FirstIssues(check);
            return (runnable, blocking, detail);
        }
        finally
        {
            try { await Call("ltools_staging_delete", new() { ["draftId"] = id }); }
            catch { /* 清理失败不影响结果 */ }
        }
    }

    /// <summary>
    /// 第 13 条：脚本动作只走 create(shape=script) → write(source) → check。
    /// 目标 ≤6 次工具调用、0 blocking，check 回 shape=script 与 contracts[]。
    /// </summary>
    private static async Task<(bool Runnable, int Blocking, string Detail)> RunScriptTask(GoldenTask task)
    {
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["depth"] = "brief" });

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · " + task.Name,
            ["description"] = "golden script task",
            ["shape"] = "script",
        });
        string id = created.GetProperty("draftId").GetString()!;
        _created.Add(id);
        string shape = created.GetProperty("shape").GetString()!;

        try
        {
            const string source = """
                string Main()
                {
                    var text = lt.Selection.GetText();
                    if (string.IsNullOrWhiteSpace(text)) return "";
                    var file = System.IO.Path.Combine(lt.Files.ActionDataDir(), "golden.md");
                    lt.Files.AppendLines(file, new[] { lt.Text.MarkdownRow(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), text) });
                    return text;
                }
                """;

            await Call("ltools_staging_write", new()
            {
                ["draftId"] = id,
                ["source"] = source,
            });

            JsonElement check = await Call("ltools_staging_check", new() { ["draftId"] = id, ["checkScripts"] = true });
            bool runnable = check.GetProperty("ok").GetBoolean() && check.GetProperty("runnable").GetBoolean();
            int blocking = check.GetProperty("blocking").GetInt32();
            bool contract = check.TryGetProperty("contracts", out JsonElement contracts) &&
                            contracts.ValueKind == JsonValueKind.Array &&
                            contracts.EnumerateArray().Any(item => item.GetString() == "api/selection");

            string detail = runnable && shape == "script" && contract
                ? "create(shape) → write(source) → check"
                : FirstIssues(check);
            return (runnable && shape == "script" && contract, blocking, detail);
        }
        finally
        {
            try { await Call("ltools_staging_delete", new() { ["draftId"] = id }); }
            catch { /* 清理失败不影响结果 */ }
        }
    }

    private static async Task<(bool Runnable, int Blocking, string Detail)> RunEditTask(GoldenTask task)
    {
        await Call("ltools_guide", new() { ["task"] = task.Keyword, ["depth"] = "normal" });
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
        _created.Add(id);
        string revision = created.GetProperty("revision").GetString()!;

        try
        {
            await Call("ltools_staging_patch", new()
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

            JsonElement check = await Call("ltools_staging_check", new() { ["draftId"] = id, ["checkScripts"] = false });
            bool runnable = check.GetProperty("ok").GetBoolean() && check.GetProperty("runnable").GetBoolean();
            int blocking = check.GetProperty("blocking").GetInt32();

            // check 已回源差异（sourceDiff），不再单独调 staging_diff。
            bool diffOk = check.TryGetProperty("sourceDiff", out JsonElement sourceDiff) &&
                          sourceDiff.ValueKind == JsonValueKind.Object &&
                          sourceDiff.TryGetProperty("diff", out JsonElement diff) &&
                          diff.TryGetProperty("changes", out JsonElement changes) &&
                          changes.ValueKind == JsonValueKind.Array && changes.GetArrayLength() > 0;
            string detail = runnable && diffOk
                ? $"复制 {actionId} 后只改 description，sourceDiff 可用"
                : FirstIssues(check);

            return (runnable && diffOk, blocking, detail);
        }
        finally
        {
            try { await Call("ltools_staging_delete", new() { ["draftId"] = id }); }
            catch { /* 清理失败不影响结果 */ }
        }
    }

    private static async Task<(bool Ok, string Detail)> RunSmoke(bool allowRealRun)
    {
        if (!allowRealRun) return (true, "AllowRealRun=false：未真跑（护栏由 tests/AiSmoke 覆盖）");

        JsonElement created = await Call("ltools_staging_create", new()
        {
            ["title"] = "Golden · 真跑冒烟",
            ["description"] = "run / run_output 视图",
        });
        string id = created.GetProperty("draftId").GetString()!;
        _created.Add(id);
        string revision = created.GetProperty("revision").GetString()!;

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
            string writtenRevision = written.GetProperty("revision").GetString()!;

            JsonElement run = await Call("ltools_staging_run", new()
            {
                ["draftId"] = id,
                ["expectedRevision"] = writtenRevision,
                ["requestId"] = "golden-run-" + id,
                ["wait"] = true,
                ["timeoutMs"] = 30000,
            });
            string runId = run.GetProperty("runId").GetString()!;
            bool finished = run.TryGetProperty("finished", out JsonElement done) && done.GetBoolean();
            bool timedOut = run.TryGetProperty("timedOut", out JsonElement timeout) && timeout.GetBoolean();
            string state = run.TryGetProperty("state", out JsonElement stateElement) ? stateElement.GetString() ?? "" : "";
            int traceTotal = run.TryGetProperty("traceTotal", out JsonElement total) ? total.GetInt32() : 0;
            int traceCount = run.TryGetProperty("traces", out JsonElement traces) && traces.ValueKind == JsonValueKind.Array
                ? traces.GetArrayLength()
                : 0;

            bool ok = finished && !timedOut && state == "ok" && traceTotal >= 2 && traceCount >= 2;
            return (ok, $"wait=true runId={runId} state={state} traces={traceCount}/{traceTotal} finished={finished}");
        }
        catch (Exception ex)
        {
            return (false, "真跑失败：" + ex.Message);
        }
        finally
        {
            try { await Call("ltools_staging_delete", new() { ["draftId"] = id }); }
            catch { /* 清理失败不影响结果 */ }
        }
    }

    private static string FirstIssues(JsonElement check)
    {
        if (!check.TryGetProperty("issues", out JsonElement issues) || issues.ValueKind != JsonValueKind.Array)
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

    private static async Task<JsonElement> Call(string tool, Dictionary<string, object?> arguments)
    {
        _calls++;
        CallToolResult result = await _client.CallToolAsync(tool, arguments);
        string text = string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement.Clone();
        if (root.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.False)
        {
            string code = root.TryGetProperty("code", out JsonElement c) ? c.GetString() ?? "" : "";
            throw new InvalidOperationException($"{tool} 失败：{code}");
        }

        return root;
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

    private static IEnumerable<GoldenTask> Tasks()
    {
        yield return new("等窗口出现并提示", "等窗口", "window.wait", """
            {"name":"等记事本并提示","variables":[{"key":"found","type":"bool","default":false},{"key":"done","type":"bool","default":false}],
             "steps":[{"unit":"window.wait","in":{"condition":"appear","title":"记事本","timeoutMs":5000},"out":{"found":"found","done":"done"}},
                      {"unit":"ui.toast","in":{"text":"等到了：${done}","durationMs":3000}}]}
            """, new[] { "window.wait", "ui.toast" });

        yield return new("剪贴板去空格写回", "文本", "text.process", """
            {"name":"剪贴板去空格写回","variables":[{"key":"raw","type":"text","default":""},{"key":"clean","type":"text","default":""}],
             "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                      {"unit":"text.process","in":{"operation":"trim","text":{"var":"raw"}},"out":{"text":"clean"}},
                      {"unit":"text.clipboard","in":{"operation":"write","text":{"var":"clean"}}}]}
            """, new[] { "text.clipboard", "text.process" });

        yield return new("截前台窗口并识字", "屏幕", "screen.ocr", """
            {"name":"截前台窗口识字","variables":[{"key":"shot","type":"text","default":""},{"key":"words","type":"text","default":""}],
             "steps":[{"unit":"screen.capture","in":{"mode":"foreground"},"out":{"file":"shot"}},
                      {"unit":"screen.ocr","in":{"image":{"var":"shot"}},"out":{"text":"words"}},
                      {"unit":"ui.toast","in":{"text":{"var":"words"},"durationMs":6000}}]}
            """, new[] { "screen.capture", "screen.ocr" });

        yield return new("打开网页读标题", "网页", "browser.getText", """
            {"name":"打开网页读标题","variables":[{"key":"session","type":"text","default":""},{"key":"heading","type":"text","default":""}],
             "steps":[{"unit":"browser.open","in":{"url":"https://example.com","newTab":true},"out":{"session":"session"}},
                      {"unit":"browser.getText","in":{"session":{"var":"session"},"locator":"css=h1","timeoutMs":10000},"out":{"text":"heading"}},
                      {"unit":"ui.toast","in":{"text":{"var":"heading"}}}]}
            """, new[] { "browser.open", "browser.getText" });

        yield return new("抓网页列表前 5 条", "网页", "browser.extractList", """
            {"name":"抓网页列表前5条","variables":[{"key":"session","type":"text","default":""},{"key":"rows","type":"list","default":[]},{"key":"rowCount","type":"number","default":0}],
             "steps":[{"unit":"browser.open","in":{"url":"https://example.com/list","newTab":true},"out":{"session":"session"}},
                      {"unit":"browser.wait","in":{"session":{"var":"session"},"condition":"visible","locator":"css=table tbody tr","timeoutMs":10000}},
                      {"unit":"browser.extractList","in":{"session":{"var":"session"},"itemLocator":"css=table tbody tr","fields":"{\"标题\":\".title\",\"链接\":\"a@href\"}","limit":5},"out":{"items":"rows","count":"rowCount"}},
                      {"unit":"ui.textWindow","in":{"mode":"show","title":"抓取结果","text":{"var":"rows"},"monospace":true}}]}
            """, new[] { "browser.extractList", "browser.wait" });

        yield return new("解析 JSON 取字段", "数据", "data.json", """
            {"name":"解析JSON取用户名","variables":[{"key":"name","type":"text","default":""},{"key":"found","type":"bool","default":false}],
             "steps":[{"unit":"data.json","in":{"text":"{\"user\":{\"name\":\"demo\"}}","path":"user.name"},"out":{"value":"name","found":"found"}},
                      {"unit":"ui.toast","in":{"text":{"var":"name"}}}]}
            """, new[] { "data.json", "ui.toast" });

        yield return new("剪贴板百分比求和", "文本", "data.list", """
            {"name":"剪贴板百分比求和","variables":[{"key":"raw","type":"text","default":""},{"key":"nums","type":"list","default":[]},{"key":"total","type":"number","default":0}],
             "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                      {"unit":"text.regex","in":{"text":{"var":"raw"},"pattern":"(-?\\d+(?:\\.\\d+)?)\\s*%","group":1},"out":{"list":"nums"}},
                      {"unit":"data.list","in":{"operation":"sum","list":{"var":"nums"}},"out":{"number":"total"}},
                      {"unit":"text.clipboard","in":{"operation":"write","text":"合计 ${total}%"}}]}
            """, new[] { "text.regex", "data.list" });

        yield return new("选中文件运行命令", "脚本", "app.runCommand", """
            {"name":"选中文件运行命令","variables":[{"key":"path","type":"text","default":""},{"key":"found","type":"bool","default":false},{"key":"stdout","type":"text","default":""},{"key":"ok","type":"bool","default":false}],
             "steps":[{"unit":"file.selection","out":{"first":"path","found":"found"}},
                      {"unit":"flow.if","when":{"rows":[{"left":{"var":"found"},"op":"isFalse"}]},"then":[{"unit":"flow.stop"}]},
                      {"unit":"app.runCommand","in":{"command":"python --version","capture":true},"out":{"stdout":"stdout","ok":"ok"}},
                      {"unit":"flow.if","when":{"rows":[{"left":{"var":"ok"},"op":"isFalse"}]},"then":[{"unit":"ui.toast","in":{"text":"脚本失败"}}]},
                      {"unit":"ui.toast","in":{"text":{"var":"stdout"}}}]}
            """, new[] { "file.selection", "app.runCommand" });

        yield return new("激活窗口并按控件名点击", "桌面", "ui.uia", """
            {"name":"激活窗口并点确定","steps":[
              {"unit":"window.operate","in":{"operation":"activate","title":"记事本"}},
              {"unit":"ui.uia","in":{"name":"确定","action":"click","timeoutMs":8000}}]}
            """, new[] { "window.operate", "ui.uia" });

        yield return new("用 ui.xaml 显示信息卡", "界面", "ui.xaml", """
            {"name":"显示信息卡","variables":[{"key":"title","type":"text","default":"示例"}],
             "steps":[{"unit":"ui.xaml","in":{"xaml":"<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Title=\"示例\" Width=\"360\" Height=\"200\"><StackPanel Margin=\"16\"><TextBlock Text=\"{Binding title}\" /></StackPanel></Window>","data":{"title":"title"},"mode":"show"}}]}
            """, new[] { "ui.xaml", "ui.toast" });

        yield return new("列表去重排序显示", "数据", "data.list", """
            {"name":"列表去重排序显示","variables":[{"key":"raw","type":"list","default":["b","a","b"]},{"key":"unique","type":"list","default":[]},{"key":"sorted","type":"list","default":[]}],
             "steps":[{"unit":"data.list","in":{"operation":"unique","list":{"var":"raw"}},"out":{"list":"unique"}},
                      {"unit":"data.list","in":{"operation":"sort","list":{"var":"unique"}},"out":{"list":"sorted"}},
                      {"unit":"ui.textWindow","in":{"mode":"show","title":"结果","text":{"var":"sorted"},"monospace":true}}]}
            """, new[] { "data.list", "ui.textWindow" });

        // 第 12 条：复制一个正式动作 → 只改 description → check / diff（不碰正式库）。
        yield return new("复制正式动作并最小改动", "改动作", "staging_patch", "", new[] { "staging_patch", "actions_get" });

        // 第 13 条：脚本动作 create(shape=script) → write(source) → check（≤6 次调用、0 blocking）。
        yield return new("脚本动作写选区记录", "文本 / 表格 / 数据", "script.action", "", new[] { "script.action" }, Script: true);
    }
}
