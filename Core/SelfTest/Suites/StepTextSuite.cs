using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>步骤文本（DSL）：写出 → 读回 → 再写出一致；错误给行号。</summary>
internal static class StepTextSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("steptext", "完整往返", RoundTrip));
        cases.Add(new("steptext", "批 1 新单元往返", NewUnitsRoundTrip));
        cases.Add(new("steptext", "批 2 参数往返", ParamUnitsRoundTrip));
        cases.Add(new("steptext", "批 2 新单元往返", BatchTwoUnitsRoundTrip));
        cases.Add(new("steptext", "批 3 新单元往返", BatchThreeUnitsRoundTrip));
        cases.Add(new("steptext", "进度窗：省略可选参数与显式给值", ProgressUnitRoundTrip));
        cases.Add(new("steptext", "否则如果往返与顺序", ElifRoundTrip));
        cases.Add(new("steptext", "步骤组往返与缩进归属", GroupRoundTrip));
        cases.Add(new("steptext", "并行分支 out 往返（父变量=分支变量）", ParallelBranchRoundTrip));
        cases.Add(new("steptext", "多行条件与 and / or", ConditionsRoundTrip));
        cases.Add(new("steptext", "缩进错误报行号", IndentError));
        cases.Add(new("steptext", "孤立的否则", OrphanElse));
        cases.Add(new("steptext", "注释与空行忽略", CommentsIgnored));
        cases.Add(new("steptext", "注释步骤往返（含多行 / 井号）", CommentStepRoundTrip));
        cases.Add(new("steptext", "未知单元原样保留", UnknownUnit));
        cases.Add(new("steptext", "值里的井号不切注释", HashInsideValue));
        cases.Add(new("steptext", "重试属性往返与错误", RetryAttribute));
        cases.Add(new("steptext", "真实动作库逐份往返", RealActionLibrary));
        cases.Add(new("steptext", "程序文本：变量 / 子动作往返", ProgramTextRoundTrip));
        cases.Add(new("steptext", "程序文本：错误给行号", ProgramTextErrors));
        cases.Add(new("steptext", "程序文本：真实动作库逐份往返", ProgramTextRealLibrary));
    }

    private static void RoundTrip()
    {
        List<Step> steps = Fixture();
        string text = StepText.Write(steps);

        Check.Contains(text, "@note=", "备注应写成属性");
        Check.Contains(text, "@onFail=continue", "失败策略应写成属性");
        Check.Contains(text, "@delay=50", "步骤延迟应写成属性");
        Check.Contains(text, "@retry=2", "重试次数应写成属性");
        Check.Contains(text, "@retryDelay=800", "重试间隔应写成属性");
        Check.Contains(text, "@disabled", "跳过应写成属性");
        Check.Contains(text, "\n  ", "子步骤应缩进");
        Check.Contains(text, "left=\"a\" op=\"equals\" right=\"b\"", "条件写在步骤同一行");

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "读回再写出应与原文一字不差");
        Check.Equal(4, back.Count, "顶层步骤数");
        Check.Equal(1, back[0].Then.Count, "满足时分支");
        Check.Equal(1, back[0].Else.Count, "否则分支");
        Check.Equal(1, back[0].When.Rows.Count, "条件行读回");
        Check.Equal(ConditionMatch.all, back[0].When.Match, "单个条件默认全部满足");
        Check.Equal("b", back[0].When.Rows[0].Right?.Literal.AsText(), "条件右值原样返回");
        Check.Equal("带 \"引号\" 与\n换行", back[1].Note, "备注里的引号与换行应原样返回");
        Check.Equal(StepArgKind.variable, back[3].In["value"].Kind, "变量引用应保留");
        Check.Equal("v", back[3].In["value"].VariablePath, "变量名应原样返回");
    }

    /// <summary>批 1 的六个新单元都要能被步骤文本写出再读回（键 / 参数 / 输出映射一字不差）。</summary>
    private static void NewUnitsRoundTrip()
    {
        static Step S(string unit, params (string Key, StepArg Value)[] inputs)
        {
            Step step = Step.Of(unit);
            foreach (var (key, value) in inputs) step.In[key] = value;
            return step;
        }

        var steps = new List<Step>
        {
            S("screen", ("operation", StepArg.FromText("captureWindow")),
                ("title", StepArg.FromText("记事本")), ("target", StepArg.FromText(@"C:\temp\shot.png")),
                ("delayMs", StepArg.FromNumber(120))),
            S("screen", ("operation", StepArg.FromText("info")), ("index", StepArg.FromNumber(1))),
            S("window", ("operation", StepArg.FromText("style")),
                ("title", StepArg.FromText("记事本")), ("topmost", StepArg.FromText("on"))),
            S("text", ("operation", StepArg.FromText("initials")), ("text", StepArg.FromText("计算器"))),
            S("data", ("operation", StepArg.FromText("dict")), ("text", StepArg.FromText("a=1\nb=2"))),
            S("system", ("operation", StepArg.FromText("playSound")), ("sound", StepArg.FromText("beep"))),
        };
        steps[0].Out["path"] = "shot";
        steps[2].Out["topmost"] = "pinned";
        steps[3].Out["initials"] = "short";
        steps[4].Out["value"] = "object";

        string text = StepText.Write(steps);
        foreach (string key in new[] { "captureWindow", "info", "window", "text", "data", "system" })
            Check.Contains(text, key, "步骤文本应写出 " + key);

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "新单元读回再写出应一字不差");
        Check.Equal(6, back.Count, "六个新单元都读回");
        Check.Equal("C:\\temp\\shot.png", back[0].In["target"].Literal.AsText(), "路径原样");
        Check.Equal("a=1\nb=2", back[4].In["text"].Literal.AsText(), "data#dict 的多行文本原样");
        Check.Equal("object", back[4].Out["value"], "输出映射原样");
    }

    /// <summary>
    /// 批 2 补充的参数都要能被步骤文本表达：省略新参数（默认行为）与显式给值两种都往返一致。
    /// </summary>
    private static void ParamUnitsRoundTrip()
    {
        var steps = new List<Step>
        {
            // text#regex：省略「替换为」= 只提取
            Step.Of("text").WithText("operation", "regex").WithText("text", "a1b22").WithText("pattern", @"\d+"),
            // text#regex：显式替换 + 忽略大小写
            Step.Of("text").WithText("operation", "regex").WithText("text", "A1").WithText("pattern", @"(\d)")
                .WithText("replace", "[$1]").With("ignoreCase", StepArg.FromBool(true)),
            // text：统计（省略两个替换开关）
            Step.Of("text").WithText("operation", "stats").WithText("text", "a\n\nb"),
            // text：替换 + 两个开关都开
            Step.Of("text").WithText("operation", "replace").WithText("text", "Cat cat")
                .WithText("find", "cat").WithText("replace", "dog")
                .With("ignoreCase", StepArg.FromBool(true)).With("wholeWord", StepArg.FromBool(true)),
            // data：省略 operation = 默认 now
            Step.Of("data").WithText("format", "yyyy"),
            // data：解析
            Step.Of("data").WithText("operation", "parse").WithText("text", "2026-12-13 10:00:00"),
            // data：求差（带时区格式）
            Step.Of("data").WithText("operation", "diff")
                .WithText("format", "yyyy-MM-dd HH:mm:ss zzz")
                .WithText("from", "2026-12-13 10:00:00 +08:00")
                .WithText("to", "2026-12-13 11:00:00 +08:00"),
            // data：分组（省略分组字段 = 按整项文本）
            Step.Of("data").WithText("operation", "group"),
            // data：分块
            Step.Of("data").WithText("operation", "chunk").With("size", StepArg.FromNumber(2)),
            // clipboard.historyRestore：还原第 1 条
            Step.Of("clipboard").WithText("operation", "historyRestore")
                .With("index", StepArg.FromNumber(1)),
            // web#request：省略 Cookie
            Step.Of("web").WithText("operation", "request").WithText("url", "https://example.com"),
            // web#request：显式 Cookie
            Step.Of("web").WithText("operation", "request").WithText("url", "https://example.com")
                .WithText("cookies", "a=1; b=2"),
            // file 的 list 操作：省略排序参数（默认按名称升序）
            Step.Of("file").WithText("operation", "list").WithText("path", @"C:\temp"),
            // file 的 list 操作：按大小降序
            Step.Of("file").WithText("operation", "list").WithText("path", @"C:\temp")
                .WithText("sort", "size").With("descending", StepArg.FromBool(true)),
        };
        steps[0].Out["result"] = "replaced";
        steps[5].Out["year"] = "year";
        steps[6].Out["diffMs"] = "gap";
        steps[7].Out["keys"] = "keys";
        steps[8].Out["lists"] = "groups";

        string text = StepText.Write(steps);
        foreach (string key in new[] { "text", "data",
                     "clipboard", "web", "file" })
            Check.Contains(text, key, "步骤文本应写出 " + key);

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "批 2 参数读回再写出应一字不差");
        Check.Equal(steps.Count, back.Count, "每一步都读回");

        // 省略新参数的步骤里不该凭空多出参数。
        Check.False(back[0].In.ContainsKey("replace"), "text#regex 省略「替换为」时不写它");
        Check.False(back[2].In.ContainsKey("ignoreCase"), "text 替换没给开关时不写它");
        Check.False(back[4].In.ContainsKey("operation"), "data 省略 operation 时不写它");
        Check.False(back[7].In.ContainsKey("key"), "data 省略分组字段时不写它");
        Check.False(back[10].In.ContainsKey("cookies"), "web#request 省略 Cookie 时不写它");
        Check.False(back[12].In.ContainsKey("sort"), "file#list 省略排序时不写它");

        // 显式给的值原样读回。
        Check.Equal("[$1]", back[1].In["replace"].Literal.AsText(), "替换文本原样");
        Check.True(back[1].In["ignoreCase"].Literal.AsBool(), "ignoreCase 读回 true");
        Check.True(back[3].In["wholeWord"].Literal.AsBool(), "wholeWord 读回 true");
        Check.Equal("2026-12-13 10:00:00 +08:00", back[6].In["from"].Literal.AsText(), "求差的开始时间原样");
        Check.Equal(2d, back[8].In["size"].Literal.AsNumber(), "分块大小读回");
        Check.Equal(1d, back[9].In["index"].Literal.AsNumber(), "历史序号读回");
        Check.Equal("a=1; b=2", back[11].In["cookies"].Literal.AsText(), "Cookie 串原样");
        Check.Equal("size", back[13].In["sort"].Literal.AsText(), "排序字段读回");
        Check.True(back[13].In["descending"].Literal.AsBool(), "降序读回 true");
        Check.Equal("replaced", back[0].Out["result"], "新输出映射原样");
        Check.Equal("year", back[5].Out["year"], "data#parse 的年输出映射原样");
    }

    /// <summary>
    /// 批 2 的四个新单元都要能在步骤文本里写出再读回：省略可选参数时不写出，显式给了的原样读回。
    /// </summary>
    private static void BatchTwoUnitsRoundTrip()
    {
        var steps = new List<Step>
        {
            // file 的 info 操作：只给路径（workdir 省略）
            Step.Of("file").WithText("operation", "info").WithText("path", @"C:\temp\a.txt"),
            // file 的 search 操作：只给目录与内容，其余走默认
            Step.Of("file").WithText("operation", "search").WithText("path", @"C:\temp").WithText("pattern", "needle"),
            // file 的 search 操作：通配 / 忽略大小写 / 截断 / 递归都显式给
            Step.Of("file").WithText("operation", "search").WithText("path", @"C:\temp").WithText("pattern", "Needle")
                .WithText("glob", "*.cs;*.txt").With("ignoreCase", StepArg.FromBool(true))
                .With("maxResults", StepArg.FromNumber(5)).With("recursive", StepArg.FromBool(false)),
            // screen#findColor：只给颜色（区域省略 = 主屏）
            Step.Of("screen").WithText("operation", "findColor").WithText("color", "#FF00FF"),
            // screen#findColor：容差 / 区域 / 步长全部显式给
            Step.Of("screen").WithText("operation", "findColor").WithText("color", "FF8800")
                .With("tolerance", StepArg.FromNumber(8))
                .With("x", StepArg.FromNumber(10)).With("y", StepArg.FromNumber(20))
                .With("width", StepArg.FromNumber(64)).With("height", StepArg.FromNumber(32))
                .With("step", StepArg.FromNumber(4)),
            // data#colorConvert：只给颜色
            Step.Of("data").WithText("operation", "colorConvert").WithText("color", "rgb(255,136,0)"),
        };
        steps[0].Out["modified"] = "mtime";
        steps[1].Out["count"] = "hits";
        steps[4].Out["count"] = "sampleCount";

        string text = StepText.Write(steps);
        foreach (string key in new[] { "file", "findColor", "data" })
            Check.Contains(text, key, "步骤文本应写出 " + key);

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "四个新单元读回再写出应一字不差");
        Check.Equal(steps.Count, back.Count, "六步都读回");
        Check.Equal("info", back[0].In["operation"].Literal.AsText(), "file 的 info 操作原样读回");
        Check.Equal("search", back[1].In["operation"].Literal.AsText(), "file 的 search 操作原样读回");

        Check.False(back[0].In.ContainsKey("workdir"), "file 的 info 操作省略工作目录时不写它");
        Check.False(back[1].In.ContainsKey("glob"), "file 的 search 操作省略通配时不写它");
        Check.False(back[1].In.ContainsKey("ignoreCase"), "file 的 search 操作省略忽略大小写时不写它");
        Check.False(back[3].In.ContainsKey("x"), "screen#findColor 省略区域时不写它");
        Check.False(back[3].In.ContainsKey("step"), "screen#findColor 省略步长时不写它");

        Check.Equal("*.cs;*.txt", back[2].In["glob"].Literal.AsText(), "通配原样");
        Check.True(back[2].In["ignoreCase"].Literal.AsBool(), "ignoreCase 读回 true");
        Check.Equal(5d, back[2].In["maxResults"].Literal.AsNumber(), "maxResults 读回");
        Check.False(back[2].In["recursive"].Literal.AsBool(), "recursive 读回 false");
        Check.Equal(8d, back[4].In["tolerance"].Literal.AsNumber(), "容差读回");
        Check.Equal(64d, back[4].In["width"].Literal.AsNumber(), "区域宽读回");
        Check.Equal(4d, back[4].In["step"].Literal.AsNumber(), "采样步长读回");
        Check.Equal("rgb(255,136,0)", back[5].In["color"].Literal.AsText(), "rgb() 写法原样");
        Check.Equal("mtime", back[0].Out["modified"], "新输出映射原样");
    }

    /// <summary>
    /// 批 3 的四个新单元都要能在步骤文本里写出再读回：省略可选参数时不写出，显式给了的原样读回。
    /// </summary>
    private static void BatchThreeUnitsRoundTrip()
    {
        var steps = new List<Step>
        {
            // system#registryRead：只给根键 / 路径（值名留空 = 默认值，位数跟随进程）。
            Step.Of("system").WithText("hive", "HKLM")
                .WithText("path", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"),
            // system#registryRead：值名 + 32 位视图都显式给。
            Step.Of("system").WithText("hive", "HKCU").WithText("path", @"Software\LTools")
                .WithText("name", "Path").WithText("view", "32"),
            // screen#pickColor：没有输入参数，只有输出（取到色 / 取消）。
            Step.Of("screen").WithText("operation", "pickColor"),
            Step.Of("screen").WithText("operation", "pickColor"),
            // ltools.pins#pin：只给图片（落点与缩放都留空）。
            Step.Of("ltools.pins").WithText("operation", "pin").WithText("path", "files/shot.png"),
            // ltools.pins#pin：落点与缩放都显式给。
            Step.Of("ltools.pins").WithText("operation", "pin").WithText("path", "shot.png")
                .With("x", StepArg.FromNumber(120)).With("y", StepArg.FromNumber(80))
                .With("scale", StepArg.FromNumber(1.5)),
            // input#keyState：只给按键（必填），两次分别是字母与修饰键。
            Step.Of("input").WithText("operation", "keyState").WithText("key", "a"),
            Step.Of("input").WithText("operation", "keyState").WithText("key", "ctrl"),
        };
        steps[2].Out["found"] = "picked";
        steps[3].Out["found"] = "picked";
        steps[4].Out["shown"] = "pinned";
        steps[5].Out["shown"] = "pinned";
        steps[6].Out["down"] = "aDown";
        steps[7].Out["down"] = "ctrlDown";

        string text = StepText.Write(steps);
        foreach (string key in new[]
                 {
                     "system", "pickColor", "ltools.pins", "input",
                 })
            Check.Contains(text, key, "步骤文本应写出 " + key);

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "批 3 新单元读回再写出应一字不差");
        Check.Equal(steps.Count, back.Count, "八步都读回");

        Check.False(back[0].In.ContainsKey("name"), "system#registryRead 省略值名时不写它");
        Check.False(back[0].In.ContainsKey("view"), "system#registryRead 省略位数时不写它");
        Check.Equal("Path", back[1].In["name"].Literal.AsText(), "值名原样");
        Check.Equal("32", back[1].In["view"].Literal.AsText(), "位数原样");
        Check.Equal("files/shot.png", back[4].In["path"].Literal.AsText(), "图片路径原样");
        Check.Equal(1.5, back[5].In["scale"].Literal.AsNumber(), "贴图缩放读回");
        Check.Equal("ctrl", back[7].In["key"].Literal.AsText(), "修饰键名原样");
        Check.Equal("pinned", back[5].Out["shown"], "新输出映射原样");
    }

    /// <summary>进度窗：省略可选参数时不写出来；显式给的 mode / value / text / title / key 原样读回。</summary>
    private static void ProgressUnitRoundTrip()
    {
        var steps = new List<Step>
        {
            // 省略全部可选参数：只有单元键。
            Step.Of("ui.progress"),
            // 显式值：更新 / 百分比 / 说明 / 标题 / 复用键。
            Step.Of("ui.progress").WithText("mode", "update").With("value", StepArg.FromNumber(42))
                .WithText("text", "正在处理").WithText("title", "导出").WithText("key", "main"),
            // 关闭窗口：mode=close + key。
            Step.Of("ui.progress").WithText("mode", "close").WithText("key", "main"),
        };
        steps[0].Out["shown"] = "visible";
        steps[1].Out["shown"] = "visible";

        string text = StepText.Write(steps);
        Check.Contains(text, "ui.progress", "步骤文本应写出 ui.progress");
        Check.False(text.Split('\n')[0].Contains("mode=", StringComparison.Ordinal),
            "省略 mode 时不写它");

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "进度窗读回再写出应一字不差");
        Check.Equal(3, back.Count, "三步都读回");
        Check.False(back[0].In.ContainsKey("mode"), "省略 mode 时不凭空写出来");
        Check.False(back[0].In.ContainsKey("value"), "省略 value 时不凭空写出来");
        Check.Equal("update", back[1].In["mode"].Literal.AsText(), "mode 原样");
        Check.Equal(42d, back[1].In["value"].Literal.AsNumber(), "value 原样");
        Check.Equal("正在处理", back[1].In["text"].Literal.AsText(), "text 原样");
        Check.Equal("导出", back[1].In["title"].Literal.AsText(), "title 原样");
        Check.Equal("main", back[1].In["key"].Literal.AsText(), "key 原样");
        Check.Equal("close", back[2].In["mode"].Literal.AsText(), "close 原样");
        Check.Equal("visible", back[0].Out["shown"], "输出映射原样");
    }

    private static void ElifRoundTrip()
    {
        string text = string.Join('\n',
            "flow.if left=${a} op=equals right=1",
            "  flow.set name=flag value=A",
            "elif left=${a} op=equals right=2",
            "  flow.set name=flag value=B",
            "else",
            "  flow.set name=flag value=C");

        Check.True(StepText.TryParse(text, out List<Step> steps, out string? error),
            "否则如果应能解析：" + error);
        Check.Equal(1, steps.Count, "解析出一个如果");
        Check.Equal(1, steps[0].Then.Count, "满足时 1 步");
        Check.Equal(1, steps[0].Elif.Count, "一条否则如果");
        Check.Equal(1, steps[0].Elif[0].Steps.Count, "否则如果 1 步");
        Check.Equal(1, steps[0].Else.Count, "否则 1 步");
        Check.Equal("2", steps[0].Elif[0].When.Rows[0].Right?.Literal.AsText(), "否则如果的条件跟着那一支");
        Check.Equal(ConditionMatch.all, steps[0].When.Match, "没写连接词 = 全部满足");

        string written = StepText.Write(steps);
        Check.Contains(written, "elif left=${a}", "写出来带 elif 头");
        Check.True(StepText.TryParse(written, out List<Step> twice, out string? againError),
            "写出来的还能读回来：" + againError);
        Check.Equal(written, StepText.Write(twice), "写 → 读 → 写 应稳定");

        // 顺序：else 之后不能再有 elif
        bool late = StepText.TryParse(string.Join('\n',
            "flow.if left=${a} op=equals right=1",
            "  flow.set name=flag value=A",
            "else",
            "  flow.set name=flag value=E",
            "elif left=${a} op=equals right=2"), out _, out string? lateError);
        Check.False(late, "else 后面的 elif 应报错");
        Check.Contains(lateError, "elif");
        // 只有循环体的单元不能带否则如果
        bool loop = StepText.TryParse(string.Join('\n',
            "flow.repeat count=2",
            "  flow.set name=flag value=A",
            "elif left=${a} op=equals right=2"), out _, out string? loopError);
        Check.False(loop, "循环单元后面的 elif 应报错");
        Check.Contains(loopError, "否则如果");

        // 嵌套：一支「否则如果」里再放一个带「否则如果」的「如果」
        string nested = string.Join('\n',
            "flow.if left=${a} op=equals right=1",
            "  flow.set name=flag value=A",
            "elif left=${a} op=equals right=2",
            "  flow.if left=${b} op=equals right=1",
            "    flow.set name=flag value=B1",
            "  elif left=${b} op=equals right=2",
            "    flow.set name=flag value=B2",
            "  else",
            "    flow.set name=flag value=B3");
        Check.True(StepText.TryParse(nested, out List<Step> inner, out string? nestedError),
            "嵌套的否则如果应能解析：" + nestedError);
        Step? innerIf = inner.Count == 1 && inner[0].Elif.Count == 1
            ? inner[0].Elif[0].Steps.FirstOrDefault() : null;
        Check.Equal("flow.if", innerIf?.Unit ?? "", "里层是一个「如果」");
        Check.Equal(1, innerIf?.Elif.Count ?? -1, "里层的否则如果挂在里层「如果」上（不是外层）");
        Check.True(StepText.TryParse(StepText.Write(inner), out List<Step> twiceInner, out string? againError2),
            "嵌套的写出来还能读回来：" + againError2);
        Check.Equal(StepText.Write(inner), StepText.Write(twiceInner), "嵌套写 → 读 → 写 应稳定");
    }

    /// <summary>多行条件：and / or 连同条件行、取反、以及和普通参数共存。</summary>
    /// <summary>步骤组：写出 → 解析 → 写出一致；非法 else / elif / branch 与缩进错误都指出来。</summary>
    private static void GroupRoundTrip()
    {
        Step group = Step.Of("flow.group").WithText("title", "准备 ${不是变量}");
        var innerIf = Step.Of("flow.if");
        innerIf.When.Rows.Add(ConditionRow.Of(StepArg.FromText("a"), "equals", StepArg.FromText("b")));
        innerIf.Then.Add(Step.Of("ui.toast").WithText("text", "命中"));
        group.Body.Add(Step.Of("ui.toast").WithText("text", "开始"));
        group.Body.Add(innerIf);
        group.Body.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(10)));

        string text = StepText.Write(new[] { group });
        Check.Contains(text, "flow.group title=\"准备 ${不是变量}\"", "组名是普通文本原样写出");
        Check.Contains(text, "\n  ui.toast", "分组子步骤缩进两格");
        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "步骤组应能读回：" + error);
        Check.Equal(text, StepText.Write(back), "步骤组写 → 读 → 写一致");
        Check.Equal(1, back.Count, "解析出一个顶层步骤组");
        Check.Equal("flow.group", back[0].Unit, "单元键保留");
        Check.Equal("准备 ${不是变量}", back[0].In["title"].Literal.AsText(), "组名原样保留");
        Check.Equal(3, back[0].Body.Count, "三条子步骤都在分组体里");
        Check.Equal("flow.if", back[0].Body[1].Unit, "组内嵌套如果保留");
        Check.Equal(1, back[0].Body[1].Then.Count, "嵌套如果的子步骤不串到组里");

        // 步骤组不是如果 / 并行：这些头行不能挂在步骤组上。
        Check.False(StepText.TryParse("flow.group title=\"x\"\nelse", out _, out string? elseError),
            "步骤组后面不能写 else");
        Check.Contains(elseError, "否则", "else 错误说明");
        Check.False(StepText.TryParse("flow.group\nelif left=${a} op=equals right=1", out _, out string? elifError),
            "步骤组后面不能写 elif");
        Check.Contains(elifError, "否则如果", "elif 错误说明");
        Check.False(StepText.TryParse("flow.group\nbranch A", out _, out string? branchError),
            "步骤组下面不能写 branch");
        Check.Contains(branchError, "并行分支", "branch 错误说明");

        // 无子步骤的普通单元不接受缩进；只有如果 / 循环 / 步骤组能带子步骤。
        Check.False(StepText.TryParse("flow.delay ms=10\n  flow.group", out _, out string? indentError),
            "给普通步骤缩进子步骤仍应失败");
        Check.Contains(indentError, "不能带子步骤", "缩进错误说明");

        // 嵌套步骤组也能解析，缩进只按层级归属。
        Check.True(StepText.TryParse(
                "flow.group\n  flow.delay ms=10\n  flow.group title=\"内层\"\n    ui.toast text=\"x\"",
                out List<Step> nested, out string? nestedError), "嵌套步骤组应能解析：" + nestedError);
        Check.Equal(2, nested[0].Body.Count, "外层两条子步骤");
        Check.Equal("flow.group", nested[0].Body[1].Unit, "第二条是内层步骤组");
        Check.Equal(1, nested[0].Body[1].Body.Count, "内层一条子步骤");

        // 空步骤组：只有头行，没有子步骤，写 → 读 → 写一致。
        Check.True(StepText.TryParse("flow.group", out List<Step> emptyGroup, out string? emptyError),
            "空步骤组应能解析：" + emptyError);
        Check.Equal(0, emptyGroup[0].Body.Count, "空步骤组没有子步骤");
        string emptyText = StepText.Write(emptyGroup);
        Check.True(StepText.TryParse(emptyText, out List<Step> emptyAgain, out string? emptyAgainError),
            "空步骤组写出后应能读回：" + emptyAgainError);
        Check.Equal(emptyText, StepText.Write(emptyAgain), "空步骤组写 → 读 → 写一致");

        // 旧步骤组文本保持逐字不变；异步开关按普通布尔参数往返。
        var oldPlain = new[] { Step.Of("flow.group").WithText("title", "准备") };
        Check.Equal("flow.group title=\"准备\"   # 步骤组\n", StepText.Write(oldPlain),
            "旧步骤组写出的文本逐字不变");
        Check.True(StepText.TryParse("flow.group title=\"后台\" async=true\n  flow.delay ms=1",
                out List<Step> asyncSteps, out string? asyncError), "异步步骤组应能解析：" + asyncError);
        Check.True(ProgramWalker.LiteralBool(asyncSteps[0], "async") == true, "async=true 读成字面量 true");
        string asyncText = StepText.Write(asyncSteps);
        Check.Contains(asyncText, "flow.group title=\"后台\" async=true", "async 写在组名后");
        Check.True(StepText.TryParse(asyncText, out List<Step> asyncBack, out string? asyncBackError),
            "异步步骤组写 → 读：" + asyncBackError);
        Check.Equal(asyncText, StepText.Write(asyncBack), "异步步骤组写 → 读 → 写一致");
        Check.True(StepText.TryParse("flow.group async=false", out List<Step> falseSteps, out string? falseError),
            "async=false 应能解析：" + falseError);
        Check.True(ProgramWalker.LiteralBool(falseSteps[0], "async") == false, "async=false 读成字面量 false");
        Check.Equal("flow.group async=false   # 步骤组\n", StepText.Write(falseSteps),
            "显式 false 原样保留");

        // 嵌套异步组保持缩进与往返一致。
        Check.True(StepText.TryParse(
                "flow.group title=\"外\" async=true\n  flow.group title=\"内\" async=true\n    flow.delay ms=1",
                out List<Step> nestedAsync, out string? nestedAsyncError),
            "嵌套异步步骤组应能解析：" + nestedAsyncError);
        Check.Equal(1, nestedAsync[0].Body.Count, "外层一条子步骤");
        Check.True(ProgramWalker.LiteralBool(nestedAsync[0], "async") == true
                   && ProgramWalker.LiteralBool(nestedAsync[0].Body[0], "async") == true,
            "内外两层都读成 async=true");
        string nestedAsyncText = StepText.Write(nestedAsync);
        Check.Contains(nestedAsyncText, "  flow.group title=\"内\" async=true", "嵌套内层缩进两格");
        Check.True(StepText.TryParse(nestedAsyncText, out List<Step> nestedAsyncBack, out string? nestedBackError),
            "嵌套异步组写 → 读：" + nestedBackError);
        Check.Equal(nestedAsyncText, StepText.Write(nestedAsyncBack), "嵌套异步组写 → 读 → 写一致");
    }

    /// <summary>并行分支 out：写成 out.父变量=分支变量，读回按新方向，旧箭头 / 多等号拒绝。</summary>
    private static void ParallelBranchRoundTrip()
    {
        Step parallel = Step.Of("flow.parallel").WithText("wait", "all");
        var branch = new ParallelBranch { Name = "登录" };
        branch.Steps.Add(Step.Of("flow.set").WithText("name", "token").WithText("value", "abc"));
        branch.Out["savedToken"] = "token";
        parallel.Branches.Add(branch);

        string text = StepText.Write(new[] { parallel });
        Check.Contains(text, "branch \"登录\" out.savedToken=token", "分支 out 写成 out.父变量=分支变量");
        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "分支 out 应能读回：" + error);
        Check.Equal("token", back[0].Branches[0].Out["savedToken"], "读回方向是父变量 = 分支变量");
        Check.Equal(text, StepText.Write(back), "并行分支 out 写 → 读 → 写一致");

        Check.False(StepText.TryParse("flow.parallel\n  branch A out.x=y=z", out _, out string? multiError),
            "分支 out 多写等号应报错");
        Check.Contains(multiError, "out.父变量=分支变量", "多等号错误说明新方向");
        Check.False(StepText.TryParse("flow.parallel\n  branch A out.x->y", out _, out string? arrowError),
            "分支 out 用旧箭头应报错");
        Check.Contains(arrowError, "out.父变量=分支变量", "旧箭头错误说明只认新写法");
    }

    private static void ConditionsRoundTrip()
    {
        string text = string.Join('\n',
            "flow.if left=${count} op=greaterOrEqual right=1 and left=${count} op=lessOrEqual right=10",
            "  flow.set name=flag value=in",
            "elif left=${mode} op=equals right=retry or left=${count} op=greater right=99",
            "  flow.set name=flag value=retry",
            "else",
            "  flow.set name=flag value=out");

        Check.True(StepText.TryParse(text, out List<Step> steps, out string? error),
            "多行条件应能解析：" + error);
        Check.Equal(2, steps[0].When.Rows.Count, "if 有两行条件");
        Check.Equal(ConditionMatch.all, steps[0].When.Match, "and = 全部满足");
        Check.Equal(2, steps[0].Elif[0].When.Rows.Count, "否则如果也有两行条件");
        Check.Equal(ConditionMatch.any, steps[0].Elif[0].When.Match, "or = 任一满足");
        Check.Equal("lessOrEqual", steps[0].When.Rows[1].Op, "第二行的比较方式");

        string written = StepText.Write(steps);
        Check.Contains(written, " and ", "写出用 and 连接");
        Check.Contains(written, " or ", "写出用 or 连接");
        Check.True(StepText.TryParse(written, out List<Step> twice, out string? again),
            "写出来的还能读回来：" + again);
        Check.Equal(written, StepText.Write(twice), "写 → 读 → 写 应稳定");

        // 混用 and / or 直接报错，提示拆成嵌套
        bool mixed = StepText.TryParse(
            "flow.if left=${a} op=equals right=1 and left=${b} op=equals right=2 or left=${c} op=equals right=3",
            out _, out string? mixedError);
        Check.False(mixed, "and / or 混用应报错");
        Check.Contains(mixedError, "嵌套");

        // 取反跟着那一行；显式否定（isFalse / isNotEmpty / notEquals / notContains）按 op 往返
        Check.True(StepText.TryParse("flow.if left=${a} op=equals right=1 negate=true",
                out List<Step> negated, out string? negateError),
            "取反应能解析：" + negateError);
        Check.True(negated[0].When.Rows.Count == 1 && negated[0].When.Rows[0].Negate, "negate 落在这一行");
        Check.True(StepText.TryParse("flow.if left=${ok} op=isTrue negate=true",
                out List<Step> negatedTrue, out string? negatedTrueError),
            "isTrue + 取反应能解析：" + negatedTrueError);
        Check.Equal("isTrue", negatedTrue[0].When.Rows[0].Op, "取反不改变比较方式键");
        Check.True(negatedTrue[0].When.Rows[0].Negate, "isTrue 那一行带取反");
        Check.Contains(StepText.Write(negatedTrue), "op=\"isTrue\" negate=true", "写出保留 isTrue + negate");
        Check.True(StepText.TryParse("flow.if left=${ok} op=isFalse",
                out List<Step> explicitFalse, out string? explicitFalseError),
            "显式 isFalse 应能解析：" + explicitFalseError);
        Check.Equal("isFalse", explicitFalse[0].When.Rows[0].Op, "显式为假保留 op 键");
        Check.False(explicitFalse[0].When.Rows[0].Negate, "显式为假不带取反");
        string falseWritten = StepText.Write(explicitFalse);
        Check.Contains(falseWritten, "op=\"isFalse\"", "写出显式 isFalse");
        Check.True(StepText.TryParse(falseWritten, out List<Step> falseBack, out string? falseBackError),
            "显式 isFalse 写 → 读稳定：" + falseBackError);
        Check.Equal(falseWritten, StepText.Write(falseBack), "isFalse 往返稳定");
        Check.True(StepText.TryParse(
                "flow.if left=${a} op=notEquals right=1 and left=${b} op=notContains right=x and left=${c} op=isNotEmpty",
                out List<Step> explicitNegatives, out string? explicitNegativesError),
            "显式否定组合应能解析：" + explicitNegativesError);
        Check.Equal("notEquals", explicitNegatives[0].When.Rows[0].Op, "notEquals 往返");
        Check.Equal("notContains", explicitNegatives[0].When.Rows[1].Op, "notContains 往返");
        Check.Equal("isNotEmpty", explicitNegatives[0].When.Rows[2].Op, "isNotEmpty 往返");

        // 条件循环：普通参数与条件可以共存（参数进 in，条件进 when）
        Check.True(StepText.TryParse("flow.while intervalMs=100 left=${n} op=less right=4",
                out List<Step> loops, out string? loopError),
            "条件循环的写法：普通参数与条件共存：" + loopError);
        Check.Equal(1, loops[0].When.Rows.Count, "条件进 when");
        Check.True(loops[0].When.Rows[0].Right != null, "右值跟着条件");
        Check.True(loops[0].In.ContainsKey("intervalMs"), "普通参数照旧进 in");
    }

    private static void IndentError()
    {
        bool ok = StepText.TryParse(
            "flow.set name=\"v\" value=\"1\"\n  flow.set name=\"v\" value=\"2\"\n",
            out _, out string? error);

        Check.False(ok, "没有子步骤的单元下面出现缩进行应报错");
        Check.Contains(error, "第 2 行");
    }

    private static void OrphanElse()
    {
        bool ok = StepText.TryParse("else\n", out _, out string? error);

        Check.False(ok, "孤立的否则应报错");
        Check.Contains(error, "第 1 行");
    }

    private static void CommentsIgnored()
    {
        const string text = "# 这一行是注释\n\nflow.set name=\"v\" value=\"1\"   # 行尾注释\n";
        bool ok = StepText.TryParse(text, out List<Step> steps, out string? error);

        Check.True(ok, "注释与空行应被忽略：" + error);
        Check.Equal(1, steps.Count, "只应有一步");
        Check.Equal("1", steps[0].In["value"].Literal.AsText(), "行尾注释不该进入值");
    }

    private static void CommentStepRoundTrip()
    {
        const string body = "第一行说明\n# 这里的井号只是正文";
        Step comment = Step.Of("flow.comment").WithText("text", body);
        string text = StepText.Write(new[] { comment });

        Check.True(StepText.TryParse(text, out List<Step> steps, out string? error),
            "注释步骤应能读回：" + error);
        Check.Equal("flow.comment", steps[0].Unit, "单元键保留");
        Check.Equal(body, steps[0].In["text"].Literal.AsText(), "多行正文与井号原样往返");
    }

    private static void UnknownUnit()
    {
        const string text = "my.custom a=1\n";
        Check.True(StepText.TryParse(text, out List<Step> steps, out string? error), "未知单元应能读：" + error);
        Check.Equal("my.custom", steps[0].Unit, "未知单元名保留");
        Check.Equal("my.custom a=1\n", StepText.Write(steps), "未知单元应原样写出");
    }

    private static void HashInsideValue()
    {
        const string text = "flow.set name=\"v\" value=\"a#b\"\n";
        Check.True(StepText.TryParse(text, out List<Step> steps, out string? error), "应能读：" + error);
        Check.Equal("a#b", steps[0].In["value"].Literal.AsText(), "引号里的 # 是值的一部分");
    }

    /// <summary>
    /// 本机有动作库就逐份往返（CI 里 <c>actions/</c> 为空，自动跳过）。
    /// 这是「真实数据」那条断言：语法改坏了这里最先红。
    /// </summary>
    private static void RealActionLibrary()
    {
        string dir = Path.Combine(AppPaths.DataRoot, "actions");
        if (!Directory.Exists(dir))
        {
            Check.Note("动作库为空，跳过真实动作往返（CI 里没有 actions/ 是正常的）");
            return;
        }

        int checkedActions = 0;
        int emptyActions = 0;
        foreach (string actionDir in Directory.GetDirectories(dir))
        {
            string file = Path.Combine(actionDir, "action.json");
            if (!File.Exists(file)) continue;

            ActionDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(File.ReadAllText(file), ConfigBundle.Options);
            }
            catch (Exception ex)
            {
                Check.Note($"跳过坏动作文件 {Path.GetFileName(actionDir)}：{ex.Message}");
                continue;
            }

            if (dto?.Program == null) continue;

            // 新建了还没加步骤的动作是合法状态（编辑器里刚建完）：空步骤写出来是空文本，
            // 而 TryParse 会拒空文本（粘贴空文本本来就该什么都不发生），这里跳过、单独计数。
            if (dto.Program.Steps.Count == 0)
            {
                emptyActions++;
                continue;
            }

            string text = StepText.Write(dto.Program.Steps);
            if (!StepText.TryParse(text, out List<Step> back, out string? error))
            {
                Check.Fail("真实动作往返解析失败", $"{Path.GetFileName(actionDir)}：{error}");
                continue;
            }

            Check.Equal(text, StepText.Write(back), "真实动作往返：" + Path.GetFileName(actionDir));
            checkedActions++;
        }

        Check.Note($"真实动作库往返 {checkedActions} 份" +
            (emptyActions > 0 ? $"（另有 {emptyActions} 份空动作跳过）" : ""));
    }

    /// <summary>程序文本外壳：变量（含方向 / 默认值 / 属性）+ 子动作 + 嵌套步骤，写 → 读 → 写一字不差。</summary>
    private static void ProgramTextRoundTrip()
    {
        Check.True(StepText.TryParse(string.Join('\n',
            "flow.if left=${向} op=\"greater\" right=1",
            "  ui.toast text=\"大\"",
            "else",
            "  ui.toast text=\"小\""), out List<Step> steps, out string? stepError), "步骤夹具：" + stepError);

        var program = new ActionProgram
        {
            Name = "程序文本",
            Description = "说明 | 带竖线",
            Icon = "icon.png",
            Resident = true,
            AllowMultipleInstances = true,
            Restart = RestartMode.onFailure,
            RestartBackoffMs = 2500,
            OnRepeat = ResidentRepeat.action,
            OnRepeatAction = "target-1",
        };
        program.Variables.Add(new VariableDef
        {
            Key = "raw", Type = ValueKind.text, Default = Value.FromText(""),
        });
        program.Variables.Add(new VariableDef
        {
            Key = "向", Type = ValueKind.number, Default = Value.FromNumber(2),
            Label = "方向", Description = "选一个", Options = "上|1\n下|2", MultiLine = true,
        });
        program.Variables.Add(new VariableDef
        {
            Key = "结果", Type = ValueKind.list, Default = Value.FromList(),
            Direction = VariableDirection.output,
        });
        program.Variables.Add(new VariableDef { Key = "无默认", Type = ValueKind.@bool });
        program.Steps.AddRange(steps);

        var sub = new SubActionDef
        {
            Id = "print", Name = "打印", Icon = "print.png", Description = "打印一段",
        };
        sub.Variables.Add(new VariableDef
        {
            Key = "文本", Type = ValueKind.text, Default = Value.FromText(""), Direction = VariableDirection.input,
        });
        sub.Steps.Add(new Step { Unit = "ui.toast" }.WithText("text", "打印：${文本}"));
        sub.Steps.Add(new Step { Unit = "flow.delay" }.With("ms", StepArg.FromNumber(10)));
        program.SubActions.Add(sub);

        string text = ProgramText.Write(program);
        Check.Contains(text, "[action] name=\"程序文本\"", "动作头应带名字");
        Check.Contains(text, "resident=true allowMultipleInstances=true", "动作头写允许并发多实例（仅 true 写）");
        Check.Contains(text, "onRepeat=action onRepeatAction=\"target-1\"", "动作头写非默认再次运行策略与目标");
        Check.Contains(text, "[variables]", "应有变量节");
        Check.Contains(text, "var 向: number = 2", "变量应写类型与默认值");
        Check.Contains(text, "@direction=output", "输出方向应写出来");
        Check.Contains(text, "@multiLine", "多行属性应写出来");
        Check.Contains(text, "[sub print] name=\"打印\"", "子动作头应写出来");
        Check.Contains(text, "ui.toast text=\"打印：${文本}\"", "子动作步骤应一行一步");

        Check.True(ProgramText.TryParse(text, out ActionProgram back, out string? error), "应能读回：" + error);
        Check.Equal(text, ProgramText.Write(back), "读回再写出应与原文一字不差");
        Check.Equal("程序文本", back.Name, "名称");
        Check.Equal("说明 | 带竖线", back.Description, "说明里的竖线");
        Check.Equal("icon.png", back.Icon, "图标");
        Check.True(back.Resident, "常驻");
        Check.True(back.AllowMultipleInstances, "允许并发多实例");
        Check.Equal(RestartMode.onFailure, back.Restart, "值守");
        Check.Equal(2500, back.RestartBackoffMs, "退避");
        Check.Equal(ResidentRepeat.action, back.OnRepeat, "再次运行策略");
        Check.Equal("target-1", back.OnRepeatAction, "再次运行目标动作");
        Check.Equal(4, back.Variables.Count, "变量数");
        Check.Equal(VariableDirection.output, back.Variables[2].Direction, "变量方向");
        Check.Equal("上|1\n下|2", back.Variables[1].Options, "选项原样");
        Check.True(back.Variables[1].MultiLine, "多行原样");
        Check.True(back.Variables[3].Default == null, "没写默认值应保持 null");
        Check.Equal(1, back.Steps.Count, "顶层一步（如果）");
        Check.Equal(1, back.Steps[0].Else.Count, "否则分支");
        Check.Equal(1, back.SubActions.Count, "子动作数");
        Check.Equal("print", back.SubActions[0].Id, "子动作 id");
        Check.Equal(2, back.SubActions[0].Steps.Count, "子动作步骤数");
        Check.Equal(VariableDirection.input, back.SubActions[0].Variables[0].Direction, "子动作变量方向");
        Check.Equal(2, back.Variables[1].Default?.AsNumber() ?? 0, "数字默认值");
    }

    private static void ProgramTextErrors()
    {
        Check.False(ProgramText.TryParse("no header\ninput operation=\"sendText\" text=\"x\"",
            out _, out string? missing),
            "没有节头应报错");
        Check.Contains(missing, "第 1 行", "错误带行号");

        Check.False(ProgramText.TryParse("[action] name=\"x\"\n[bogus]\n", out _, out string? header),
            "未知节头应报错");
        Check.Contains(header, "bogus");

        Check.False(ProgramText.TryParse("[action] name=\"x\"\n[variables]\nvar a: nope = 1\n", out _, out string? type),
            "未知类型应报错");
        Check.Contains(type, "第 3 行", "变量错误行号");

        Check.False(ProgramText.TryParse("[action] name=\"x\"\n[variables]\nvar a: text = nope\n", out _, out string? value),
            "默认值不是 JSON 应报错");
        Check.Contains(value, "默认值", "默认值错误说明");

        Check.False(ProgramText.TryParse("[action] name=\"x\"\n[steps]\ninput operation=\"sendText\" text=\"a\n",
            out _, out string? step),
            "步骤错误应带行号");
        Check.Contains(step, "第 3 行", "步骤错误行号按整份文本算");

        Check.False(ProgramText.TryParse("[action] name=\"x\" onRepeat=maybe\n[steps]\n",
            out _, out string? repeatError), "非法 onRepeat 应报错");
        Check.Contains(repeatError, "onRepeat");
        Check.False(ProgramText.TryParse("[action] name=\"x\" onRepeat=1\n[steps]\n",
            out _, out string? repeatNumber), "onRepeat 数字写法不认");
        Check.Contains(repeatNumber, "onRepeat");
        Check.False(ProgramText.Write(new ActionProgram { Name = "默认" }).Contains("onRepeat", StringComparison.Ordinal),
            "默认策略不写 onRepeat");
        Check.False(ProgramText.Write(new ActionProgram { Name = "默认" }).Contains("allowMultipleInstances", StringComparison.Ordinal),
            "默认不写 allowMultipleInstances");
        Check.True(ProgramText.TryParse("[action] name=\"旧文本\"\n[steps]\n", out ActionProgram oldText, out string? oldError),
            "旧文本无该字段应可读回：" + oldError);
        Check.False(oldText.AllowMultipleInstances, "旧文本缺 allowMultipleInstances = false");
        Check.True(ProgramText.TryParse("[action] name=\"v\" allowMultipleInstances=true\n[steps]\n",
            out ActionProgram allowText, out string? allowError), "allowMultipleInstances=true 应可读回：" + allowError);
        Check.True(allowText.AllowMultipleInstances, "allowMultipleInstances 读回 true");
        Check.Contains(ProgramText.Write(allowText), "allowMultipleInstances=true", "allowMultipleInstances 写回一致");

        Check.True(ProgramText.TryParse("[action] name=\"y\" onRepeat=ignore onRepeatAction=\"t\"\n[steps]\n",
            out ActionProgram repeatBack, out string? repeatOk), "onRepeat / onRepeatAction 应能读回：" + repeatOk);
        Check.Equal(ResidentRepeat.ignore, repeatBack.OnRepeat, "onRepeat 读回");
        Check.Equal("t", repeatBack.OnRepeatAction, "onRepeatAction 读回");
        Check.Contains(ProgramText.Write(repeatBack), "onRepeat=ignore onRepeatAction=\"t\"", "onRepeat 写回一致");
    }

    /// <summary>真实动作库：整份动作（变量 + 子动作 + 步骤）也要逐份往返。CI 里没有 actions/ 时跳过。</summary>
    private static void ProgramTextRealLibrary()
    {
        string dir = Path.Combine(AppPaths.DataRoot, "actions");
        if (!Directory.Exists(dir))
        {
            Check.Note("动作库为空，跳过整份动作文本往返（CI 里没有 actions/ 是正常的）");
            return;
        }

        int checkedActions = 0;
        int emptyActions = 0;
        foreach (string actionDir in Directory.GetDirectories(dir))
        {
            string file = Path.Combine(actionDir, "action.json");
            if (!File.Exists(file)) continue;

            ActionDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(File.ReadAllText(file), ConfigBundle.Options);
            }
            catch (Exception ex)
            {
                Check.Note($"跳过坏动作文件 {Path.GetFileName(actionDir)}：{ex.Message}");
                continue;
            }

            if (dto?.Program == null) continue;
            if (dto.Program.Steps.Count == 0)
            {
                emptyActions++;
                continue;
            }

            string text = ProgramText.Write(dto.Program);
            if (!ProgramText.TryParse(text, out ActionProgram back, out string? error))
            {
                Check.Fail("整份动作文本往返解析失败", $"{Path.GetFileName(actionDir)}：{error}");
                continue;
            }

            Check.Equal(text, ProgramText.Write(back), "整份动作文本往返：" + Path.GetFileName(actionDir));
            Check.Equal(dto.Program.Variables.Count, back.Variables.Count,
                "变量数：" + Path.GetFileName(actionDir));
            Check.Equal(dto.Program.SubActions.Count, back.SubActions.Count,
                "子动作数：" + Path.GetFileName(actionDir));
            checkedActions++;
        }

        Check.Note($"整份动作文本往返 {checkedActions} 份" +
                   (emptyActions > 0 ? $"（另有 {emptyActions} 份空动作跳过）" : ""));
    }

    private static void RetryAttribute()
    {
        Check.True(StepText.TryParse("test.mark @retry=3 @retryDelay=200\n",
            out List<Step> steps, out string? error), "应能读：" + error);
        Check.Equal(3, steps[0].Retry, "重试次数");
        Check.Equal(200, steps[0].RetryDelayMs, "重试间隔");
        Check.Equal("test.mark @retry=3 @retryDelay=200\n", StepText.Write(steps), "写回应与原文一致");

        Check.False(StepText.TryParse("test.mark @retry=abc\n", out _, out string? bad),
            "重试次数写成非整数应报错");
        Check.Contains(bad, "@retry");

        Check.True(StepText.TryParse("test.mark\n", out List<Step> plain, out _), "应能读");
        Check.False(StepText.Write(plain).Contains("@retry"), "没设重试时不写重试属性");

        // 重试条件（P5）：认键、规范成固定顺序，写出来也是规范形状。
        Check.True(StepText.TryParse("test.mark @retry=3 @retryOn=timeout,notFound\n",
            out List<Step> only, out string? onlyError), "应能读重试条件" + onlyError);
        Check.Equal("notFound,timeout", only[0].RetryOn, "存盘形状按固定顺序");
        Check.Contains(StepText.Write(only), "@retryOn=notFound,timeout", "写出来也是规范形状");

        Check.False(StepText.TryParse("test.mark @retryOn=notfound2\n", out _, out string? badOn),
            "认不出的重试条件应报错");
        Check.Contains(badOn, "@retryOn");

        // 显式覆盖即使等于旧默认值也要写出来，用来区分「跟随动作」与「显式设成默认」。
        Step explicitDefault = Step.Of("test.mark");
        explicitDefault.OnFail = FailMode.stop;
        explicitDefault.DelayMs = 0;
        explicitDefault.Retry = 0;
        explicitDefault.RetryDelayMs = Step.DefaultRetryDelayMs;
        string explicitText = StepText.Write(new List<Step> { explicitDefault });
        Check.Contains(explicitText, "@onFail=stop", "显式失败策略写出来");
        Check.Contains(explicitText, "@delay=0", "显式等待写出来");
        Check.Contains(explicitText, "@retry=0", "显式重试次数写出来");
        Check.Contains(explicitText, "@retryDelay=500", "显式重试间隔写出来");
        Check.True(StepText.TryParse(explicitText, out List<Step> explicitBack, out string? explicitError),
            "显式默认值应能读回：" + explicitError);
        Check.Equal(FailMode.stop, explicitBack[0].OnFail, "显式失败策略读回");
        Check.Equal(0, explicitBack[0].DelayMs, "显式等待读回");
        Check.Equal(0, explicitBack[0].Retry, "显式重试读回");
        Check.Equal(500, explicitBack[0].RetryDelayMs, "显式重试间隔读回");

        // 跟随动作的步骤没有任何属性，读回仍是 null（跟随）。
        Check.True(StepText.TryParse("test.mark\n", out List<Step> followBack, out _), "跟随步骤应能读");
        Check.True(followBack[0].OnFail == null && followBack[0].DelayMs == null
                   && followBack[0].Retry == null && followBack[0].RetryDelayMs == null,
            "省略属性 = 跟随动作");

        CheckActionDefaultsText();
    }

    private static void CheckActionDefaultsText()
    {
        var program = new ActionProgram { Name = "动作级默认文本" };
        program.StepDefaults.OnFail = FailMode.@continue;
        program.StepDefaults.DelayMs = 120;
        program.StepDefaults.Retry = 2;
        program.StepDefaults.RetryDelayMs = 700;
        program.Steps.Add(Step.Of("test.mark"));

        string text = ProgramText.Write(program);
        Check.Contains(text,
            "stepDefaults={\"onFail\":\"continue\",\"delayMs\":120,\"retry\":2,\"retryDelayMs\":700}",
            "动作头写出非默认动作级默认");
        Check.True(ProgramText.TryParse(text, out ActionProgram back, out string? error),
            "动作级默认文本应能读回：" + error);
        Check.Equal(FailMode.@continue, back.StepDefaults.OnFail, "文本读回动作级失败策略");
        Check.Equal(120, back.StepDefaults.DelayMs, "文本读回动作级等待");
        Check.Equal(2, back.StepDefaults.Retry, "文本读回动作级重试次数");
        Check.Equal(700, back.StepDefaults.RetryDelayMs, "文本读回动作级重试间隔");
        Check.Equal(text, ProgramText.Write(back), "动作级默认文本往返一致");
        Check.True(back.Steps[0].OnFail == null && back.Steps[0].DelayMs == null
                   && back.Steps[0].Retry == null && back.Steps[0].RetryDelayMs == null,
            "文本里省略步骤属性仍是跟随动作");

        var plain = new ActionProgram { Name = "纯默认" };
        plain.Steps.Add(Step.Of("test.mark"));
        Check.False(ProgramText.Write(plain).Contains("stepDefaults", StringComparison.Ordinal),
            "全默认不写 stepDefaults");

        Check.False(ProgramText.TryParse("[action] name=\"坏\" stepDefaults={\"nope\":1}\n[steps]\n",
            out _, out string? badField), "不认识的 stepDefaults 字段应报错");
        Check.Contains(badField, "stepDefaults");
        Check.False(ProgramText.TryParse("[action] name=\"坏\" stepDefaults={\"onFail\":\"maybe\"}\n[steps]\n",
            out _, out string? badMode), "非法失败策略应报错");
        Check.Contains(badMode, "onFail");
    }

    // ============ 工具 ============
    private static List<Step> Fixture()
    {
        Step branch = Step.Of("flow.if");
        branch.When.Rows.Add(ConditionRow.Of(StepArg.FromText("a"), "equals", StepArg.FromText("b")));
        branch.Then.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        branch.Else.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "2"));

        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        loop.Body.Add(Step.Of("input")
            .WithText("operation", "click")
            .With("x", StepArg.FromNumber(10))
            .With("y", StepArg.FromNumber(20)));
        loop.Body.Add(Step.Of("test.echo").WithText("text", "多行\n文本"));
        loop.Note = "带 \"引号\" 与\n换行";
        loop.OnFail = FailMode.@continue;
        loop.DelayMs = 50;
        loop.Retry = 2;
        loop.RetryDelayMs = 800;
        loop.Disabled = true;

        Step withVariable = Step.Of("flow.set")
            .WithText("name", "w")
            .With("value", StepArg.FromVar("v"));

        return new List<Step>
        {
            branch, loop, Step.Of("flow.delay").With("ms", StepArg.FromNumber(100)), withVariable,
        };
    }
}
