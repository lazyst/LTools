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
        cases.Add(new("mcp", "只读执行：data.calc", ProbeCalculates));
        cases.Add(new("mcp", "只读执行：text.regex", ProbeRegex));
        cases.Add(new("mcp", "只读执行：file.read 临时文件", ProbeReadsFile));
        cases.Add(new("mcp", "只读执行：非白名单单元被拒", ProbeRejectsWriteUnit));
        cases.Add(new("mcp", "只读执行：inputs 里的变量模板报未定义", ProbeRejectsTemplate));
        cases.Add(new("mcp", "进程清单包含当前进程", ProcessListContainsSelf));
        cases.Add(new("mcp", "窗口清单每项字段完整", WindowListShape));
        cases.Add(new("mcp", "前台窗口：零句柄返回空", ForegroundZeroIsNull));
        cases.Add(new("mcp", "HTTP：非法 URL / 头不联网直接拒绝", HttpRejectsInvalid));
        cases.Add(new("mcp", "units_get 暴露 probeable", UnitsGetProbeable));
        cases.Add(new("mcp", "units_get 暴露 specialValues", UnitsGetSpecialValues));
        cases.Add(new("mcp", "索引 / 条件规格：可试跑与运算符", UnitsListProbeableAndCondition));
        cases.Add(new("mcp", "uia_tree：exe 没命中直接 not_found", UiaExeMissIsNotFound));
        cases.Add(new("mcp", "截图：窗口句柄为 0 报 invalid_window", ScreenshotWindowInvalid));
        cases.Add(new("mcp", "只读执行：file.list 的 limit=0 不变成 1", ProbeListLimitZero));
        cases.Add(new("mcp", "staging_run(wait)：终态与超时摘要", WaitSummary));
    }

    private static void AllowListIsSafe()
    {
        Check.True(AiProbe.Keys.Count > 20, "白名单不该空着");

        foreach (string key in AiProbe.Keys)
        {
            Check.True(StepRegistry.Default.TryGet(key, out IStepUnit unit), $"白名单里的 {key} 必须存在");
            if (!StepRegistry.Default.TryGet(key, out unit)) continue;

            Check.Equal(UnitKind.pure, unit.Spec.Kind, $"{key} 必须是 pure");
            Check.Equal(BodyKind.none, unit.Spec.Body, $"{key} 不能带子步骤");
            Check.False(unit.Spec.RequiresHuman, $"{key} 不能需要人操作");
        }

        foreach (string key in new[]
                 {
                     "app.runCommand", "app.process", "screen.capture", "text.encode", "text.send",
                     "window.operate", "state.set", "file.selection", "text.selection",
                     "text.clipboard", "clipboard.files", "image.transform", "file.zip", "web.download",
                 })
            Check.False(AiProbe.IsProbeable(key), $"{key} 有副作用，不能进只读白名单");
    }

    private static void ProbeCalculates()
    {
        Dictionary<string, object?> result = AiProbe.Run("data.calc", Args(
            ("operation", Text("add")), ("a", Number(2)), ("b", Number(3))), null, 5_000);

        var outputs = (Dictionary<string, object?>)result["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(outputs["number"]) - 5) < 0.0001, "2 + 3 = 5");
        Check.Equal("data.calc", (string?)result["unit"], "回执带回单元键");
    }

    private static void ProbeRegex()
    {
        Dictionary<string, object?> result = AiProbe.Run("text.regex", Args(
            ("text", Text("a1b22")), ("pattern", Text(@"\d+"))), null, 5_000);

        var outputs = (Dictionary<string, object?>)result["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(outputs["count"]) - 2) < 0.0001, "匹配到 2 段数字");
    }

    private static void ProbeReadsFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "ltools-probe-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(path, "hello 世界");
            Dictionary<string, object?> result = AiProbe.Run("file.read", Args(("path", Text(path))),
                null, 5_000);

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
            AiProbe.Run("app.runCommand", Args(("command", Text("echo hi"))), null, 1_000);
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
            AiProbe.Run("data.calc", Args(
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
        Check.Equal(true, AiToolHandlers.UnitsGet("data.calc")["probeable"], "data.calc 可以只读执行");
        Check.False(AiToolHandlers.UnitsGet("app.runCommand").ContainsKey("probeable"),
            "app.runCommand 不可以（不输出 probeable）");
    }

    private static void UnitsGetSpecialValues()
    {
        var inputs = (List<Dictionary<string, object?>>)AiToolHandlers.UnitsGet("browser.open", "full")["inputs"]!;
        var timeout = inputs.First(input => (string?)input["key"] == "timeoutMs");
        var specials = (List<Dictionary<string, object?>>)timeout["specialValues"]!;
        Check.True(specials.Any(v => (string?)v["value"] == "0" && (string?)v["label"] == "用默认值"),
            "浏览器超时给出「用默认值」");
        Check.True(specials.Any(v => (string?)v["value"] == "-1" && (string?)v["label"] == "一直等"),
            "浏览器超时给出「一直等」");

        var session = inputs.First(input => (string?)input["key"] == "session");
        var sessionSpecials = (List<Dictionary<string, object?>>)session["specialValues"]!;
        Check.True(sessionSpecials.Any(v => (string?)v["value"] == "" && (string?)v["label"] == "最近连接的浏览器"),
            "文本参数也能声明「留空」特殊值");
    }

    private static void UnitsListProbeableAndCondition()
    {
        Dictionary<string, object?> list = AiToolHandlers.UnitsList("file.read", null, null);
        var rows = (List<Dictionary<string, object?>>)list["units"]!;
        Check.True(rows.Any(row => (string?)row["key"] == "file.read" && true.Equals(row["probeable"])),
            "units_list 用 probeable 标出可试跑单元");

        Dictionary<string, object?> get = AiToolHandlers.UnitsGet("flow.if");
        var condition = (Dictionary<string, object?>)get["condition"]!;
        var ops = (string[])condition["ops"]!;
        var needsRight = (string[])condition["needsRight"]!;
        Check.True(ops.Contains("greater") && ops.Contains("isTrue"), "条件运算符清单完整");
        Check.True(needsRight.Contains("greater") && !needsRight.Contains("isTrue"),
            "needsRight 只列要右值的运算符");
    }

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

            Dictionary<string, object?> result = AiProbe.Run("file.list", Args(
                ("path", Text(dir)), ("limit", Number(0))), null, 5_000);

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

    private static Dictionary<string, Value> Args(params (string Key, Value Value)[] pairs)
    {
        var args = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, Value value) in pairs) args[key] = value;
        return args;
    }

    private static Value Text(string text) => Value.FromText(text);

    private static Value Number(double number) => Value.FromNumber(number);
}
