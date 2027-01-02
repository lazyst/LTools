using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;

namespace LTools.Core.SelfTest;

/// <summary>
/// MCP 只读执行（<c>ltools_probe</c>）、窗口 / 进程清单与 HTTP 试探的自检。
/// </summary>
/// <remarks>
/// 只测纯逻辑与声明，不碰真实窗口 / 网络：CI 上没有前台窗口、也不该发请求。
/// 白名单完整性是这里最重要的一条——以后有人给单元加副作用，不能让 probe 顺手放行。
/// </remarks>
internal static class McpSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("mcp", "只读白名单：单元存在 / pure / 无 body / 非 human", AllowListIsSafe));
        cases.Add(new("mcp", "只读执行：data#add", ProbeCalculates));
        cases.Add(new("mcp", "只读执行：text#regex", ProbeRegex));
        cases.Add(new("mcp", "只读执行：file 的 read 操作读临时文件", ProbeReadsFile));
        cases.Add(new("mcp", "只读执行：非白名单单元被拒", ProbeRejectsWriteUnit));
        cases.Add(new("mcp", "只读执行：inputs 里的变量模板报未定义", ProbeRejectsTemplate));
        cases.Add(new("mcp", "进程清单包含当前进程", ProcessListContainsSelf));
        cases.Add(new("mcp", "窗口清单每项字段完整", WindowListShape));
        cases.Add(new("mcp", "前台窗口：零句柄返回空", ForegroundZeroIsNull));
        cases.Add(new("mcp", "HTTP：非法 URL / 头不联网直接拒绝", HttpRejectsInvalid));
        cases.Add(new("mcp", "units(key) 暴露 probeable", UnitsGetProbeable));
        cases.Add(new("mcp", "units(key) 暴露默认值与选项", UnitsCardDetails));
        cases.Add(new("mcp", "索引 / 条件规格：可试跑与运算符", UnitsListProbeableAndCondition));
        cases.Add(new("mcp", "uia_tree：exe 没命中直接 not_found", UiaExeMissIsNotFound));
        cases.Add(new("mcp", "截图：窗口句柄为 0 报 invalid_window", ScreenshotWindowInvalid));
        cases.Add(new("mcp", "只读执行：file 的 list 操作 limit=0 不变成 1", ProbeListLimitZero));
        cases.Add(new("mcp", "staging_run(wait)：终态与超时摘要", WaitSummary));
        cases.Add(new("mcp", "回执快照：next 单一形状 / rules 挂载 / 空结果负证据", ReceiptSnapshot));
    }

    private static void AllowListIsSafe()
    {
        Check.Equal(0, AiProbe.Keys.Count, "旧式单元白名单已清空（全部改为操作级 Probeable）");
        Check.True(AiProbe.DeclaredProbeables().Count() > 5, "操作级 probe 白名单不该空着");

        foreach (string key in AiProbe.Keys)
        {
            Check.True(StepRegistry.Default.TryGet(key, out IStepUnit unit), $"白名单里的 {key} 必须存在");
            if (!StepRegistry.Default.TryGet(key, out unit)) continue;

            Check.False(unit.Spec.DeclaresOperations, $"{key} 若已声明 Operations，应改用操作级 Probeable");
            Check.Equal(UnitKind.pure, unit.Spec.Kind, $"{key} 必须是 pure");
            Check.Equal(BodyKind.none, unit.Spec.Body, $"{key} 不能带子步骤");
            Check.False(unit.Spec.RequiresHuman, $"{key} 不能需要人操作");
        }

        // 模块单元：只信任操作级 Probeable，且每个声明都必须安全。
        int declaredProbes = 0;
        foreach (var (spec, operation) in AiProbe.DeclaredProbeables())
        {
            declaredProbes++;
            Check.Equal(UnitKind.pure, operation.Kind, $"{spec.Key}#{operation.Key} 必须 pure");
            Check.False(operation.RequiresHuman, $"{spec.Key}#{operation.Key} 不能需要人操作");
            Check.Equal(BodyKind.none, spec.Body, $"{spec.Key}#{operation.Key} 不能带子步骤");
            Check.True(AiProbe.IsProbeable(spec.Key, operation.Key), $"{spec.Key}#{operation.Key} 精确查询应为可 probe");
        }
        Check.True(declaredProbes > 0, "至少应有一个声明了操作级 Probeable 的操作");

        Check.False(AiProbe.IsProbeable("screen", "capture"), "screen#capture 有副作用，不能进只读白名单");
        Check.False(AiProbe.IsProbeable("image", "crop"), "image#crop 有副作用，不能进只读白名单");
        Check.True(AiProbe.IsProbeable("screen", "findImage"), "screen#findImage 只读可 probe");
        Check.True(AiProbe.IsProbeable("image", "qrcodeRead"), "image#qrcodeRead 只读可 probe");
        Check.True(AiProbe.IsProbeable("image", "info"), "image#info 只读可 probe");

        foreach ((string unit, string op) in new[]
                 {
                     ("app", "runCommand"), ("app", "kill"), ("app", "launch"), ("app", "log"),
                     ("window", "activate"), ("window", "style"), ("window", "uia"),
                     ("window", "wait"), ("system", "playSound"),
                 })
            Check.False(AiProbe.IsProbeable(unit, op), $"{unit}#{op} 有副作用，不能进只读白名单");

        Check.True(AiProbe.IsProbeable("app", "list"), "app#list 可以只读 probe");
        Check.True(AiProbe.IsProbeable("window", "find"), "window#find 可以只读 probe");
        Check.True(AiProbe.IsProbeable("window", "list"), "window#list 可以只读 probe");
        Check.True(AiProbe.IsProbeable("window", "foreground"), "window#foreground 可以只读 probe");
        Check.True(AiProbe.IsProbeable("system", "registryRead"), "system#registryRead 可以只读 probe");

        Check.False(AiProbe.IsProbeable("file", "selection"), "file 的 selection 操作有副作用，不能 probe");
        Check.False(AiProbe.IsProbeable("file", "zip"), "file 的 zip 操作有副作用，不能 probe");
        Check.True(AiProbe.IsProbeable("file", "read"), "file 的 read 操作可以 probe");
        Check.False(AiProbe.IsProbeable("data", "nosuch"), "模块单元未知操作不能进只读白名单");
        Check.False(AiProbe.IsProbeable("state", "set"), "state#set 有副作用，不能 probe");
        Check.False(AiProbe.IsProbeable("web", "download"), "web#download 有副作用，不能 probe");
        Check.False(AiProbe.IsProbeable("web", "request"), "web#request 发网络，不能 probe");
        Check.False(AiProbe.IsProbeable("text", "unbase64"), "text#unbase64 可写文件，不能 probe");
        Check.True(AiProbe.IsProbeable("data", "add"), "data#add 可以 probe");
        Check.False(AiProbe.IsProbeable("mouse", "click"), "mouse#click 非只读模块操作不能进只读白名单");
        Check.False(AiProbe.IsProbeable("keyboard", "tap"), "keyboard#tap 会注入，不能 probe");
        Check.True(AiProbe.IsProbeable("keyboard", "keyState"), "keyboard#keyState 只读可 probe");
        Check.True(AiProbe.IsProbeable("mouse", "cursor"), "mouse#cursor 只读可 probe");
        foreach (string exception in new[]
                 {
                     "input.sendText", "input.readSelection", "input.clickImage", "input.clickText",
                 })
            Check.False(AiProbe.IsProbeable(exception), $"{exception} 例外单元不在只读白名单，不能 probe");
        Check.False(AiProbe.IsProbeable("clipboard", "readText"), "clipboard#readText 不能 probe");
        Check.False(AiProbe.IsProbeable("clipboard", "waitChange"), "clipboard#waitChange 等待类不能 probe");
    }

    private static void ProbeCalculates()
    {
        Dictionary<string, object?> result = AiProbe.Run("data", Args(
            ("operation", Text("add")), ("a", Number(2)), ("b", Number(3))), null, 5_000);

        var outputs = (Dictionary<string, object?>)result["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(outputs["number"]) - 5) < 0.0001, "2 + 3 = 5");
        Check.Equal("data", (string?)result["unit"], "回执带回单元键");
    }

    private static void ProbeRegex()
    {
        Dictionary<string, object?> result = AiProbe.Run("text", Args(
            ("operation", Text("regex")), ("text", Text("a1b22")), ("pattern", Text(@"\d+"))), null, 5_000);

        var outputs = (Dictionary<string, object?>)result["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(outputs["count"]) - 2) < 0.0001, "匹配到 2 段数字");
    }

    private static void ProbeReadsFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "ltools-probe-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(path, "hello 世界");
            Dictionary<string, object?> result = AiProbe.Run("file",
                Args(("operation", Text("read")), ("path", Text(path))), null, 5_000);

            var outputs = (Dictionary<string, object?>)result["outputs"]!;
            Check.Equal("hello 世界", (string?)outputs["text"], "读到临时文件内容");
        }
        finally
        {
            try { File.Delete(path); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static void ProbeRejectsWriteUnit()
    {
        bool threw = false;
        try
        {
            AiProbe.Run("app", Args(("operation", Text("runCommand")), ("command", Text("echo hi"))), null, 1_000);
        }
        catch (AiToolException ex)
        {
            threw = true;
            Check.Equal("not_probeable", ex.Code, "非只读单元的错误码");
        }

        Check.True(threw, "非白名单单元必须被拦住");
    }

    private static void ProbeRejectsTemplate()
    {
        bool threw = false;
        try
        {
            AiProbe.Run("data", Args(
                ("operation", Text("add")), ("a", Text("${x}")), ("b", Number(1))), null, 2_000);
        }
        catch (AiToolException ex)
        {
            threw = true;
            Check.Contains(ex.Message, "变量", "空作用域下的 ${x} 应按未定义变量报错");
        }

        Check.True(threw, "inputs 里的 ${x} 不能被悄悄替换");
    }

    private static void ProcessListContainsSelf()
    {
        Dictionary<string, object?> result = AiToolHandlers.ProcessList("LTools", 100);
        var rows = (List<Dictionary<string, object?>>)result["processes"]!;

        Check.True(rows.Any(row => Convert.ToInt32(row["pid"]) == Environment.ProcessId),
            "进程清单应包含当前进程");
    }

    private static void WindowListShape()
    {
        Dictionary<string, object?> result = AiToolHandlers.WindowsList(null, false, 20);
        var rows = (List<Dictionary<string, object?>>)result["windows"]!;

        foreach (Dictionary<string, object?> row in rows)
        {
            Check.True(Convert.ToInt64(row["handle"]) > 0, "窗口句柄应为正数");
            Check.True(row["exe"] is string, "窗口应带进程名");
            Check.True(row["class"] is string, "窗口应带类名");
            Check.True(row["bounds"] is Dictionary<string, object?>, "窗口应带矩形");
        }
    }

    private static void ForegroundZeroIsNull() =>
        Check.True(AiUia.DescribeWindow(IntPtr.Zero) == null, "零句柄不描述窗口");

    private static void HttpRejectsInvalid()
    {
        bool badUrl = false;
        try { AiToolHandlers.Http("ftp://example.com", null, null, null, null, 0, 0, 0); }
        catch (AiToolException ex)
        {
            badUrl = true;
            Check.Equal("invalid_url", ex.Code, "只允许 http / https");
        }

        Check.True(badUrl, "非法地址不该发请求");

        using JsonDocument document = JsonDocument.Parse("{\"Bad Header\":\"x\"}");
        bool badHeader = false;
        try
        {
            AiToolHandlers.Http("https://example.com", "get", document.RootElement, null, null, 0, 0, 0);
        }
        catch (AiToolException ex)
        {
            badHeader = true;
            Check.Equal("invalid_headers", ex.Code, "请求头名字不合法");
        }

        Check.True(badHeader, "非法请求头不该发请求");
    }

    private static void UnitsGetProbeable()
    {
        Check.Equal(true, CardOf("data")["probeable"], "data 可以只读执行");
        Check.False(CardOf("app", "runCommand").ContainsKey("probeable"),
            "app#runCommand 不可以（不输出 probeable）");
        Check.True(true.Equals(CardOf("app")["probeable"]),
            "app 单元卡标 probeable=true（存在可 probe 操作）");
    }

    private static void UnitsCardDetails()
    {
        var inputs = InputsOf(CardOf("browser", "open"));
        var newTab = inputs.First(input => (string?)input["key"] == "newTab");
        Check.True(newTab.ContainsKey("default"), "浏览器打开网页的 newTab 给出非天然默认值");
        Check.True(inputs.Any(input => (string?)input["key"] == "timeoutMs"), "浏览器打开网页带共享超时输入");

        var operation = InputsOf(CardOf("data")).First(input => (string?)input["key"] == "operation");
        Check.True(operation["options"] is IEnumerable<string> options && options.Any(),
            "枚举参数带 options");
    }

    private static void UnitsListProbeableAndCondition()
    {
        Dictionary<string, object?> list = AiToolHandlers.Units("file", null, null, null, null, 30);
        var rows = (List<Dictionary<string, object?>>)list["units"]!;
        Check.True(rows.Any(row => (string?)row["key"] == "file" && true.Equals(row["probeable"])),
            "units 索引用 probeable 标出可试跑单元");

        Dictionary<string, object?> get = CardOf("flow.if");
        var condition = (Dictionary<string, object?>)get["condition"]!;
        var ops = (string[])condition["ops"]!;
        var needsRight = (string[])condition["needsRight"]!;
        Check.True(ops.Contains("greater") && ops.Contains("isTrue") && ops.Contains("isFalse")
                   && ops.Contains("notEquals") && ops.Contains("notContains")
                   && ops.Contains("isNotEmpty"), "条件运算符清单完整");
        Check.Equal(15, ops.Length, "条件运算符共 15 项");
        Check.False(ops.Contains("found") || ops.Contains("notFound")
                    || ops.Contains("active") || ops.Contains("notActive"),
            "条件运算符不列已取消单设的 found / active 类键");
        Check.True(needsRight.Contains("greater") && needsRight.Contains("notEquals")
                   && needsRight.Contains("notContains") && !needsRight.Contains("isTrue")
                   && !needsRight.Contains("isFalse") && !needsRight.Contains("isNotEmpty"),
            "needsRight 只列要右值的运算符");
        Check.Equal(11, needsRight.Length, "needsRight 只列 11 个二元比较");
    }

    private static Dictionary<string, object?> CardOf(string key, string? operation = null) =>
        ((IEnumerable<Dictionary<string, object?>>)AiToolHandlers.Units(
            null, key, null, null, null, 30, operation)["units"]!)
        .First();

    private static List<Dictionary<string, object?>> InputsOf(Dictionary<string, object?> card) =>
        (List<Dictionary<string, object?>>)card["inputs"]!;

    private static void UiaExeMissIsNotFound()
    {
        bool threw = false;
        try
        {
            AiUia.Snapshot(null, "ltools-no-such-exe-" + Guid.NewGuid().ToString("N")[..6],
                null, 0, 1, 10);
        }
        catch (AiToolException ex)
        {
            threw = true;
            Check.Equal("not_found", ex.Code, "exe 没命中不该退回前台");
        }

        Check.True(threw, "按不存在的进程找窗口应失败");
    }

    private static void ScreenshotWindowInvalid()
    {
        bool threw = false;
        try { AiScreen.Capture("window", null, 0); }
        catch (AiToolException ex)
        {
            threw = true;
            Check.Equal("invalid_window", ex.Code, "零句柄的窗口截图错误码");
        }

        Check.True(threw, "零句柄不该截到别的东西");
    }

    private static void ProbeListLimitZero()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-probe-list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(dir, $"f{i}.txt"), "x");

            Dictionary<string, object?> result = AiProbe.Run("file", Args(
                ("operation", Text("list")), ("path", Text(dir)), ("limit", Number(0))), null, 5_000);

            var outputs = (Dictionary<string, object?>)result["outputs"]!;
            Check.True(Math.Abs(Convert.ToDouble(outputs["count"]) - 3) < 0.0001,
                "limit=0 应按默认 200，不是 1");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    /// <summary>wait=true 的摘要：已结束时 finished/state/elapsedMs；未结束时 timedOut 且不取消运行。</summary>
    private static void WaitSummary()
    {
        var done = new AiRun
        {
            Id = "run_wait_done",
            DraftId = "d",
            Name = "n",
            Finished = true,
            State = "ok",
            ElapsedMs = 12,
        };
        var donePayload = new Dictionary<string, object?>();
        AiToolHandlers.AttachWait(donePayload, done, 1000);
        Check.Equal(true, donePayload["finished"], "已结束应 finished=true");
        Check.Equal(false, donePayload["timedOut"], "已结束不应 timedOut");
        Check.Equal("ok", donePayload["state"], "state 应是终态");
        Check.Equal(12d, donePayload["elapsedMs"], "elapsedMs 用运行耗时");

        var live = new AiRun { Id = "run_wait_live", DraftId = "d", Name = "n" };
        var livePayload = new Dictionary<string, object?>();
        AiToolHandlers.AttachWait(livePayload, live, 1);
        Check.Equal(true, livePayload["timedOut"], "没结束时超时应 timedOut=true");
        Check.Equal("running", livePayload["state"], "超时只回当前状态，不取消运行");
    }

    /// <summary>
    /// 回执快照：锁住 P3 的形状——没有 <c>pipeline</c>；<c>next</c> 只有 tool / why；
    /// <c>rules</c> 一条且 id 来自 rules.md；空输出 / 空轨迹用 note 说清；读结果省掉空列表。
    /// </summary>
    private static void ReceiptSnapshot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-receipt-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        try
        {
            void AssertNext(JsonElement receipt, string wantTool)
            {
                Check.False(receipt.TryGetProperty("pipeline", out _), "回执不应再有 pipeline");
                Check.True(receipt.TryGetProperty("next", out JsonElement next) &&
                           next.ValueKind == JsonValueKind.Object, "next 应是对象");
                var names = next.EnumerateObject().Select(property => property.Name).ToList();
                Check.Equal("tool,why", string.Join(",", names), "next 只有 tool / why");
                Check.Equal(wantTool, next.GetProperty("tool").GetString(), $"next.tool 应为 {wantTool}");
                Check.True(next.GetProperty("why").GetString()?.Length > 0, "next.why 应有说明");
            }

            void AssertRules(JsonElement receipt, string wantId)
            {
                Check.True(receipt.TryGetProperty("rules", out JsonElement rules) &&
                           rules.ValueKind == JsonValueKind.Array && rules.GetArrayLength() == 1,
                    $"回执应挂 1 条规则（{wantId}）");
                JsonElement rule = receipt.GetProperty("rules")[0];
                Check.Equal(wantId, rule.GetProperty("id").GetString(), $"规则 id 应为 {wantId}");
                string text = rule.GetProperty("text").GetString() ?? "";
                Check.True(text.Length > 0 && text.Length <= RuleAttachments.RuleChars,
                    $"规则正文应在 1–{RuleAttachments.RuleChars} 字符之间（{text.Length}）");
            }

            JsonElement Parse(string json)
            {
                using JsonDocument document = JsonDocument.Parse(json);
                return document.RootElement.Clone();
            }

            string create = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("回执快照", "snapshot", null));
            JsonElement createRoot = Parse(create);
            string id = createRoot.GetProperty("draftId").GetString()!;
            created.Add(id);
            AssertNext(createRoot, "ltools_staging_write");
            AssertRules(createRoot, "shape");

            // 读结果省略自然默认值：没有素材就不回 files。
            stage = "read";
            string read = AiToolHandlers.Call("ltools_staging_read", id,
                () => AiToolHandlers.StagingRead(id));
            Check.False(Parse(read).TryGetProperty("files", out _), "read 没有素材时不应回 files: []");

            // 挂载表的页与小节必须真实存在；run 的 stateUnknown 分支改挂 boundary 第 3 句。
            stage = "rules";
            foreach (RuleAttachments.Mount mount in RuleAttachments.All)
            {
                List<string> sectionIds = KnowledgePack.SectionsOf(KnowledgePack.Read(mount.Page))
                    .Select(section => section.Id).ToList();
                Check.True(sectionIds.Contains(mount.Section),
                    $"挂载「{mount.Id}」应在 {mount.Page} 里有「{mount.Section}」小节");
                Check.True(mount.Id.Length > 0, "挂载应有回执 id");
            }

            List<Dictionary<string, object?>> unknown = RuleAttachments.Slice("ltools_staging_run", stateUnknown: true);
            Check.Equal(1, unknown.Count, "stateUnknown 只挂一条");
            Check.Equal("stateUnknown", (string?)unknown[0]["id"], "stateUnknown 分支的 id");
            string unknownText = (string)unknown[0]["text"]!;
            Check.Contains(unknownText, "stateUnknown", "分支正文要讲 stateUnknown");
            Check.Contains(unknownText, "不重试", "分支正文要讲不重试");
            Check.False(RuleAttachments.Slice("ltools_staging_run", stateUnknown: false)[0]["id"] is "stateUnknown",
                "常规 run 回执不挂 stateUnknown");
            Check.Contains((string)AiToolHandlers.Knowledge("rules", null, "boundary", false)["content"]!,
                "staging_adopt", "rules 小节可按 id 直接读");
            Check.Contains((string)AiToolHandlers.Knowledge("rules", null, "boundary", false)["content"]!,
                "config_*", "rules#boundary 说明设置域写入边界");
            string guide = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("文本", false));
            Check.False(guide.Contains("\"rules\"", StringComparison.Ordinal), "guide 只回 ruleIds，不挂规则正文");

            stage = "write";
            const string text = """
                [action] name="回执快照"
                [steps]
                ui.toast text="x"
                """;
            string write = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, text, createRoot.GetProperty("revision").GetString()));
            JsonElement writeRoot = Parse(write);
            AssertNext(writeRoot, "ltools_staging_check");
            AssertRules(writeRoot, "params");

            // 干净 check：没有 error 时不回空 issues；next 是 save；挂 stop。
            stage = "cleanCheck";
            string clean = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id));
            JsonElement cleanRoot = Parse(clean);
            AssertNext(cleanRoot, "ltools_staging_save");
            AssertRules(cleanRoot, "fix");
            Check.False(cleanRoot.TryGetProperty("issues", out _), "干净 check 不应回空 issues");
            Check.True(clean.Length <= 700, $"干净 check 超过 700 字符（{clean.Length}）");

            // 错误 check：issues 带行号与 fix.edits；next 回到 edit。
            stage = "badCheck";
            const string bad = """
                [action] name="回执快照"
                [steps]
                ui.tost
                """;
            string badWrite = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, bad, cleanRoot.GetProperty("revision").GetString()));
            Check.Contains(badWrite, "revision", "坏文本写入仍要回 revision");
            string broken = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id));
            JsonElement brokenRoot = Parse(broken);
            AssertNext(brokenRoot, "ltools_staging_edit");
            AssertRules(brokenRoot, "fix");
            Check.True(brokenRoot.GetProperty("issues").GetArrayLength() > 0, "错误 check 应带 issues");
            Check.True(broken.Length <= 1500, $"错误 check 超过 1,500 字符（{broken.Length}）");

            // 失败的 edit：整批不落盘，但 next / rules 与成功回执同一形状。
            stage = "editFailed";
            JsonElement noMatch = JsonSerializer.SerializeToElement(new[]
            {
                new Dictionary<string, object?> { ["oldText"] = "不存在的行", ["newText"] = "x" },
            });
            string failed = AiToolHandlers.Call("ltools_staging_edit", id,
                () => AiToolHandlers.StagingEdit(id, noMatch,
                    brokenRoot.GetProperty("revision").GetString()));
            JsonElement failedRoot = Parse(failed);
            Check.False(failedRoot.GetProperty("ok").GetBoolean(), "找不到 oldText 应失败");
            AssertNext(failedRoot, "ltools_staging_edit");
            AssertRules(failedRoot, "minimal");

            // 空运行：没有 outputs / error / 轨迹时用 note 说清，不留空对象。
            stage = "emptyRun";
            var run = new AiRun
            {
                Id = "run_receipt_empty",
                DraftId = id,
                Name = "空",
                Steps = 1,
                Finished = true,
                State = "ok",
            };
            var payload = new Dictionary<string, object?>();
            AiToolHandlers.AttachWait(payload, run, 1000);
            payload["ok"] = true;
            JsonElement runRoot = Parse(AiToolHandlers.RenderReceipt(payload));
            Check.False(runRoot.TryGetProperty("outputs", out _), "空 outputs 应省略，不写空对象");
            Check.False(runRoot.TryGetProperty("error", out _), "没有 error 时不应回 null");
            string note = runRoot.GetProperty("note").GetString() ?? "";
            Check.Contains(note, "没有声明输出", "空输出要有负证据句");
            Check.Contains(note, "没有 error", "没有错误要说出来");
            Check.Contains(note, "没有轨迹", "没有日志要说出来");

            stage = "runStarted";
            var running = new AiRun { Id = "run_receipt_live", DraftId = id, Name = "跑" };
            Dictionary<string, object?> started = AiToolHandlers.RunStarted(running, id, "rev",
                null, null, "workingCopy", "");
            started["ok"] = true;
            JsonElement startedRoot = Parse(AiToolHandlers.RenderReceipt(started));
            AssertNext(startedRoot, "ltools_run_output");
            AssertRules(startedRoot, "run");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"回执快照用例在「{stage}」失败：{ex.Message}", ex);
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    private static Dictionary<string, Value> Args(params (string Key, Value Value)[] pairs)
    {
        var args = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, Value value) in pairs) args[key] = value;
        return args;
    }

    private static Value Text(string text) => Value.FromText(text);

    private static Value Number(double number) => Value.FromNumber(number);
}
