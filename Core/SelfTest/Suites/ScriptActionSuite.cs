using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features.Script;

namespace LTools.Core.SelfTest;

/// <summary>
/// 脚本动作（<c>script.action</c>）：源码签名解析、参数同步、Main 调用与菜单入口。
/// </summary>
internal static class ScriptActionSuite
{
    private const string Source = """
        string Main(
            [ActionParameter("文本", Description = "要去空白的文本", MultiLine = true)] string text,
            [ActionParameter("模式", Options = "大写|upper\n小写|lower")] string mode = "upper")
        {
            string trimmed = text.Trim();
            return mode == "upper" ? trimmed.ToUpperInvariant() : trimmed.ToLowerInvariant();
        }

        [ActionMenu("工具/重置", Description = "清掉计数")]
        void Reset()
        {
            lt.Vars.SetText("touched", "reset");
        }
        """;

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("scriptAction", "签名：参数属性 / 默认值 / 选项 / 菜单方法", ParseSignature));
        cases.Add(new("scriptAction", "签名：不支持的类型 / 菜单带参数 / 缺 Main 都报出来", ParseErrors));
        cases.Add(new("scriptAction", "参数同步：按 Main 重建输入变量，local 保留", SyncParams));
        cases.Add(new("scriptAction", "参数同步：同名 local / 缺 direction 都按参数处理，不留重名", SyncSameNameVariables));
        cases.Add(new("scriptAction", "运行：同名空变量回落到签名默认值", RunSameNameEmptyVariable));
        cases.Add(new("scriptAction", "校验：同名变量给 warning（脚本文本无变量行，不给 fix）", ValidateSameNameVariable));
        cases.Add(new("scriptAction", "运行：参数来自变量、return 成为输出", RunMain));
        cases.Add(new("scriptAction", "运行：参数没同步时用签名默认值", RunUnsyncedDefaults));
        cases.Add(new("scriptAction", "运行：文件源码优先，菜单也从文件来", RunFromFile));
        cases.Add(new("scriptAction", "菜单树：按 / 建树，冲突的丢掉", BuildMenuTree));
        cases.Add(new("scriptAction", "运行：菜单入口只跑方法，不跑 Main", RunMenuEntry));
        cases.Add(new("scriptAction", "校验：参数不同步只提示，不拦运行", ValidateUnsynchronized));
        cases.Add(new("scriptAction", "校验：界面代码按源码推断 normal + ui", ValidateUiInference));
        cases.Add(new("scriptAction", "运行：RunStep 拒 ui.xaml，普通单元照常", RunStepRejectsUiXaml));
        cases.Add(new("scriptAction", "AI 草稿检查：编译不过的源码报出来", DraftCheckCompiles));
        cases.Add(new("scriptAction", "字号：默认 16 / 12–20 钳制 / 按阶梯步进", EditorFontLadder));
        cases.Add(new("scriptAction", "起始模板：签名可解析、lt 成员都写对", TemplateIsValid));
        cases.Add(new("scriptAction", "起始模板：首次写表头，之后只追加数据行", TemplateWritesMarkdownTable));
        cases.Add(new("scriptAction", "形态载体：不进步骤列表，C# 脚本仍在", ShapeCarrierIsNotAStep));
        cases.Add(new("scriptAction", "校验：多步里的脚本动作给 warning，单步 / C# 脚本不提示", MultiStepScriptActionWarns));
    }

    /// <summary>新建脚本动作的起始模板：能解析出 Main、调用的 lt 成员都真实存在。</summary>
    private static void TemplateIsValid()
    {
        ScriptSignature signature = ScriptSignature.Parse(ActionShapes.ScriptTemplate);
        Check.True(signature.Ok, "模板应解析通过：" + string.Join("；", signature.Errors));
        Check.Equal("Main", signature.Entry?.Name, "模板入口是 Main");
        Check.Equal(0, signature.Entry?.Params.Count ?? -1, "模板 Main 无参数");

        IReadOnlyList<LtIssue> issues = LtUsage.Check(ActionShapes.ScriptTemplate);
        Check.Equal(0, issues.Count,
            "模板里的 lt 成员都真实存在：" + string.Join("；", issues.Select(x => x.Message)));

        Check.Contains(ActionShapes.ScriptTemplate, "lt.Text.MarkdownCell(text)", "示例把文本转义成表格单元格");
        Check.Contains(ActionShapes.ScriptTemplate, "当前选区", "注释写清读的是当前选区");
        Check.Contains(ActionShapes.ScriptTemplate, "Ctrl+C", "注释写清模拟 Ctrl+C 读取选区");
        Check.Contains(ActionShapes.ScriptTemplate, "无选区返回空", "注释写清没有选区时返回空并提醒脚本窗口也能读");
        Check.Contains(ActionShapes.ScriptTemplate, "已记录", "写入成功后给可核对的提示");
        Check.Contains(ActionShapes.ScriptTemplate, "lt.Files.Exists(file)", "用文件是否存在判断是不是第一次写");
        Check.Contains(ActionShapes.ScriptTemplate, "| 时间 | 内容 |", "首次写 Markdown 表头");
        Check.Contains(ActionShapes.ScriptTemplate, "| --- | --- |", "首次写 Markdown 分隔行");
    }

    /// <summary>
    /// 起始模板真跑两遍：动作还没有 <c>files/</c> 时第一遍要落「表头 + 分隔行 + 一条数据」，
    /// 第二遍只追加数据行，表头始终只有一份（把选区换成固定文本，其余照模板原文跑）。
    /// </summary>
    private static void TemplateWritesMarkdownTable()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-selftest-template-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        string previous = ActionStore.Anchor;
        const string ActionId = "01j0templateselftest0000000";

        try
        {
            ActionStore.Anchor = anchor;

            string source = ActionShapes.ScriptTemplate
                .Replace("lt.Selection.GetText()", "\"自测文本\"");
            Check.False(source.Contains("lt.Selection.GetText()", StringComparison.Ordinal),
                "夹具把读取选区换成固定文本，其余照模板跑");

            var program = new ActionProgram { Id = ActionId, Name = "模板表格" };
            var step = new Step { Unit = ActionShapes.ScriptUnitKey };
            step.In["source"] = StepArg.FromText(source);
            program.Steps.Add(step);

            string file = Path.Combine(ActionStore.FilesDir(anchor, ActionId), "data", "records.md");
            Check.False(Directory.Exists(ActionStore.FilesDir(anchor, ActionId)), "开始前动作没有 files/");

            ActionRunResult first = new ActionEngine().Run(program, new ActionRunOptions());
            Check.True(first.Ok, "模板第一遍应成功：" + first.Error);

            string[] afterFirst = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
            Check.Equal(3, afterFirst.Length, "首次 = 表头 + 分隔行 + 一条数据");
            Check.Equal("| 时间 | 内容 |", afterFirst.Length > 0 ? afterFirst[0] : "", "第一行是表头");
            Check.Equal("| --- | --- |", afterFirst.Length > 1 ? afterFirst[1] : "", "第二行是分隔行");
            Check.True(afterFirst.Length > 2 && afterFirst[2].Contains("自测文本", StringComparison.Ordinal),
                "第三行是数据：" + (afterFirst.Length > 2 ? afterFirst[2] : ""));

            ActionRunResult second = new ActionEngine().Run(program, new ActionRunOptions());
            Check.True(second.Ok, "模板第二遍应成功：" + second.Error);

            string[] afterSecond = afterFirst.Length == 3 && File.Exists(file)
                ? File.ReadAllLines(file)
                : Array.Empty<string>();
            Check.Equal(4, afterSecond.Length, "第二次运行只追加一条数据");
            Check.Equal(1, afterSecond.Count(line => line == "| 时间 | 内容 |"), "表头只有一份");
            Check.Equal(1, afterSecond.Count(line => line == "| --- | --- |"), "分隔行只有一份");
            Check.Equal(2, afterSecond.Count(line => line.Contains("自测文本", StringComparison.Ordinal)),
                "数据行两条");
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void ParseSignature()
    {
        ScriptSignature signature = ScriptSignature.Parse(Source);
        Check.True(signature.Ok, "样张应解析通过：" + string.Join("；", signature.Errors));

        ScriptMethod main = signature.Entry ?? throw new ActionException("没有 Main");
        Check.Equal(2, main.Params.Count, "Main 两个参数");
        Check.Equal("text", main.Params[0].Name, "第一个参数名");
        Check.Equal("文本", main.Params[0].Label, "属性里的标题");
        Check.Equal("要去空白的文本", main.Params[0].Description, "属性里的说明");
        Check.Equal(ValueKind.text, main.Params[0].Kind, "string → text");
        Check.False(main.Params[0].Optional, "没有默认值 = 必填");
        Check.True(main.Params[0].MultiLine, "MultiLine 解析进签名");

        Check.True(main.Params[1].Optional, "有默认值 = 可选");
        Check.Equal("upper", main.Params[1].Default?.AsText(), "默认值");
        Check.Equal(2, main.Params[1].Options.Count, "Options 两行");
        Check.Equal(("大写", "upper"), main.Params[1].Options[0], "选项标题 / 值");
        Check.Equal("大写|upper\n小写|lower", main.Params[1].OptionsText, "选项原文保留给变量表");

        Check.Equal(1, signature.Menus.Count, "一个菜单方法");
        Check.Equal("工具/重置", signature.Menus[0].Title, "菜单标题");
        Check.Equal("Reset", signature.Menus[0].Method, "菜单方法名");
        Check.Equal("清掉计数", signature.Menus[0].Description, "菜单说明");

        string built = signature.Build(Source);
        Check.Contains(built, "return Main(", "追加的是调用 Main");
        Check.Contains(built, "lt.Vars.Text(\"text\")", "字符串参数按名字取值");
        Check.True(built.StartsWith(Source.TrimEnd(), StringComparison.Ordinal), "用户源码原样在前，行号不变");
    }

    private static void ParseErrors()
    {
        ScriptSignature bad = ScriptSignature.Parse("""
            string Main(StringBuilder text) => text.ToString();
            """);
        Check.False(bad.Ok, "不支持的参数类型要报错");
        Check.True(bad.Errors.Any(e => e.Contains("不支持", StringComparison.Ordinal)),
            "错误里说明类型不支持：" + string.Join("；", bad.Errors));

        ScriptSignature menuWithParam = ScriptSignature.Parse("""
            void Main() { }
            [ActionMenu("菜单")] void Go(string arg) { }
            """);
        Check.True(menuWithParam.Errors.Any(e => e.Contains("不能带参数", StringComparison.Ordinal)),
            "菜单方法带参数要报错");

        ScriptSignature noMain = ScriptSignature.Parse("void Helper() { }");
        Check.True(noMain.Errors.Any(e => e.Contains("没有 Main", StringComparison.Ordinal)),
            "缺 Main 要报错");

        ScriptSignature byRef = ScriptSignature.Parse("void Main(ref string text) { }");
        Check.True(byRef.Errors.Any(e => e.Contains("不能带 ref", StringComparison.Ordinal)),
            "ref / out 参数要报错");

        ScriptSignature duplicateMenu = ScriptSignature.Parse("""
            void Main() { }
            [ActionMenu("同名")] void A() { }
            [ActionMenu("同名")] void B() { }
            """);
        Check.True(duplicateMenu.Errors.Any(e => e.Contains("重复", StringComparison.Ordinal)),
            "同名菜单要报错（标题必须唯一）");

        ScriptSignature menuOnMain = ScriptSignature.Parse("""
            [ActionMenu("菜单")] void Main() { }
            """);
        Check.True(menuOnMain.Errors.Any(e => e.Contains("Main 不能标", StringComparison.Ordinal)),
            "Main 不能是菜单方法");

        ScriptSignature conflict = ScriptSignature.Parse("""
            void Main() { }
            [ActionMenu("工具")] void Tools() { }
            [ActionMenu("工具/重置")] void Reset() { }
            """);
        Check.True(conflict.Errors.Any(e => e.Contains("既是菜单项又是子菜单", StringComparison.Ordinal)),
            "同一路径不能既是菜单项又是父菜单");
    }

    private static void SyncParams()
    {
        var program = new ActionProgram { Id = "sync", Name = "同步" };
        program.Variables.Add(new VariableDef { Key = "local", Type = ValueKind.number });
        program.Variables.Add(new VariableDef { Key = "old", Type = ValueKind.text, Direction = VariableDirection.input });

        ScriptSignature signature = ScriptSignature.Parse(Source);
        IReadOnlyList<string> changes = ScriptParamsSync.Changes(program, signature);
        Check.True(changes.Count > 0, "不同步时应列出差异");

        Check.True(ScriptParamsSync.Apply(program, signature), "同步应返回「有改动」");
        Check.Equal(2, program.Variables.Count(v => v.Direction == VariableDirection.input), "输入变量按签名重建");
        Check.Equal("text", program.Variables[0].Key, "输入变量顺序跟签名");
        Check.Equal("文本", program.Variables[0].Label, "标题也同步");
        Check.Equal("upper", program.Variables[1].Default?.AsText(), "默认值同步");
        Check.Equal("大写|upper\n小写|lower", program.Variables[1].Options, "选项同步进变量表");
        Check.Equal("要去空白的文本", program.Variables[0].Description, "说明同步进变量表");
        Check.True(program.Variables[0].MultiLine, "多行同步进变量表");
        Check.True(program.Variables.Any(v => v.Key == "local"), "local 变量保留");
        Check.False(program.Variables.Any(v => v.Key == "old"), "源码里没有的输入变量被删掉");

        Check.Equal(0, ScriptParamsSync.Changes(program, signature).Count, "再同步一次没有差异");
        Check.False(ScriptParamsSync.Apply(program, signature), "无差异时不写");
    }

    /// <summary>
    /// MCP / AI 写的 <c>variables</c> 不带 <c>direction</c>（默认 local），与参数同名时也算同一个参数；
    /// 编辑器里已经同步过又冒出一条同名 local 时，同步要一并删掉，不能留两条同名的。
    /// </summary>
    private static void SyncSameNameVariables()
    {
        const string source = "string Main(string file = \"D:/x.md\") => file;";
        ScriptSignature signature = ScriptSignature.Parse(source);

        var program = new ActionProgram { Id = "same-name", Name = "同名变量" };
        program.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "note", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "old", Type = ValueKind.text, Direction = VariableDirection.input });

        Check.True(ScriptParamsSync.Changes(program, signature).Count > 0, "同名变量应算作需要同步");
        Check.True(ScriptParamsSync.Apply(program, signature), "同步应写回");

        Check.Equal(1, program.Variables.Count(v =>
            string.Equals(v.Key, "file", StringComparison.OrdinalIgnoreCase)), "file 只留一条");
        VariableDef file = program.Variables.Single(v =>
            string.Equals(v.Key, "file", StringComparison.OrdinalIgnoreCase));
        Check.Equal(VariableDirection.input, file.Direction, "按参数改成 input");
        Check.Equal("D:/x.md", file.Default?.AsText(), "默认值来自签名");
        Check.True(program.Variables.Any(v => v.Key == "note"), "其它 local 保留");
        Check.False(program.Variables.Any(v => v.Key == "old"), "源码里没有的旧参数删掉");
        Check.Equal(0, ScriptParamsSync.Changes(program, signature).Count, "再同步一次没有差异");
        Check.False(ScriptParamsSync.Apply(program, signature), "无差异时不写");

        // 已经同步过（file 是 input），又手写了一条同名 local：留下的那条会盖掉参数。
        var duplicated = new ActionProgram { Id = "duplicated", Name = "重复声明" };
        duplicated.Variables.Add(new VariableDef
        {
            Key = "file", Type = ValueKind.text, Default = Value.FromText("旧值"),
            Direction = VariableDirection.input,
        });
        duplicated.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });

        Check.True(ScriptParamsSync.Apply(duplicated, signature), "同名重复也应同步掉");
        Check.Equal(1, duplicated.Variables.Count(v =>
            string.Equals(v.Key, "file", StringComparison.OrdinalIgnoreCase)), "重复的同名变量只留参数那一条");
        Check.Equal(VariableDirection.input, duplicated.Variables[0].Direction, "留下的是输入参数");
        Check.Equal("D:/x.md", duplicated.Variables[0].Default?.AsText(), "默认值按签名重建");

        // 同步后运行：参数值直接来自签名默认值。
        var runnable = new ActionProgram { Id = "same-name-run", Name = "同步后运行" };
        runnable.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });
        runnable.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
        runnable.Steps.Add(Step.Of("script.action")
            .WithText("source", source)
            .WithText("permission", "inherit")
            .Output("value", "result"));
        Check.True(ScriptParamsSync.Apply(runnable, signature), "运行前先按签名同步");
        ActionRunResult run = new ActionEngine().Run(runnable, new ActionRunOptions());
        Check.True(run.Ok, "同步后应能运行：" + run.Error);
        Check.Equal("D:/x.md", run.Variables["result"].AsText(), "运行取到的是签名默认值");
    }

    /// <summary>
    /// 空串 local 与参数同名时不盖签名默认值；签名没有默认值时仍是空串，不抛。
    /// </summary>
    private static void RunSameNameEmptyVariable()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-script-params-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "note.md");
            File.WriteAllText(file, "参数绑定\n");
            string literal = file.Replace("\\", "\\\\");

            var program = new ActionProgram { Id = "empty-default", Name = "空串回落" };
            program.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });
            program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
            program.Steps.Add(Step.Of("script.action")
                .WithText("source", $"string Main(string file = \"{literal}\") => lt.Files.ReadText(file).Trim();")
                .WithText("permission", "inherit")
                .Output("value", "result"));

            ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions());
            Check.True(run.Ok, "同名空变量不该盖签名默认值：" + run.Error);
            Check.Equal("参数绑定", run.Variables["result"].AsText(), "取到签名默认值指向的文件");

            // 没有默认值：空串原样传进去，不回落、不抛。
            var required = new ActionProgram { Id = "empty-required", Name = "空串原样" };
            required.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });
            required.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
            required.Steps.Add(Step.Of("script.action")
                .WithText("source", "string Main(string file) => file;")
                .WithText("permission", "inherit")
                .Output("value", "result"));

            ActionRunResult noDefault = new ActionEngine().Run(required, new ActionRunOptions());
            Check.True(noDefault.Ok, "没有默认值时不该报错：" + noDefault.Error);
            Check.Equal("", noDefault.Variables["result"].AsText(), "没有默认值时仍是空串");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>重名在 check 里要说明「同名条目会盖掉 Main 参数」，fix 直接删掉那条变量。</summary>
    private static void ValidateSameNameVariable()
    {
        const string source = "string Main(string file = \"D:/x.md\") => file;";
        var program = new ActionProgram { Id = "warn", Name = "重名警告" };
        program.Variables.Add(new VariableDef { Key = "file", Type = ValueKind.text });
        program.Steps.Add(Step.Of("script.action").WithText("source", source));

        ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: true);
        ActionIssue? conflict = validation.Issues.FirstOrDefault(issue =>
            issue.Message.Contains("与 Main 参数同名", StringComparison.Ordinal));
        Check.True(conflict != null, "同名变量应给 warning");
        Check.Equal(IssueSeverity.warning, conflict?.Severity, "只是 warning，保存时同步会删掉");
        Check.Equal("/variables/0", conflict?.Path, "指针指向变量表里那条");

        string root = Path.Combine(Path.GetTempPath(),
            "ltools-script-same-name-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        string? id = null;
        try
        {
            using var doc = JsonDocument.Parse("""
                {"name":"重名","variables":[{"key":"file","type":"text"}],
                 "steps":[{"unit":"script.action","in":{"source":"string Main(string file = \"D:/x.md\") => file;"}}]}
                """);
            ActionProgram clash = JsonSerializer.Deserialize<ActionProgram>(doc.RootElement.GetRawText(),
                DraftStore.Json)!;
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate("重名警告", "params", null,
                text: ProgramText.Write(clash), check: true);
            id = (string)created["draftId"]!;
            var check = (Dictionary<string, object?>)created["check"]!;
            Check.True(check["ok"] is true, "重名只是 warning，check 仍应 ok");

            var issues = ((List<object?>)check["issues"]!).OfType<Dictionary<string, object?>>().ToList();
            Dictionary<string, object?>? row = issues.FirstOrDefault(item =>
                ((string?)item["message"])?.Contains("与 Main 参数同名", StringComparison.Ordinal) == true);
            Check.True(row != null && !row.ContainsKey("fix"),
                "脚本形态的文本里没有变量行，不该给无法落地的 fix");
            Check.Contains((string?)row?["hint"] ?? "", "删掉这条变量", "hint 说清怎么改");
        }
        finally
        {
            if (id != null)
            {
                try { DraftStore.Delete(id, force: true); } catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void RunMain()
    {
        var program = new ActionProgram { Id = "run", Name = "跑 Main" };
        program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
        program.Steps.Add(Step.Of("script.action")
            .WithText("source", Source)
            .WithText("permission", "inherit")
            .Output("value", "result"));

        ScriptSignature signature = ScriptSignature.Parse(Source);
        ScriptParamsSync.Apply(program, signature);

        ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions
        {
            InitialVariables = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["text"] = Value.FromText("  hi  "),
            },
        });

        Check.True(run.Ok, "脚本动作应运行成功：" + run.Error);
        Check.Equal("HI", run.Variables["result"].AsText(), "return 的值进输出");
    }

    private static void RunUnsyncedDefaults()
    {
        var program = new ActionProgram { Id = "defaults", Name = "默认值" };
        program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
        program.Steps.Add(Step.Of("script.action")
            .WithText("source", """
                string Main([ActionParameter("模式", Options = "大写|upper\n小写|lower")] string mode = "upper",
                            bool bang = true, int n = 2)
                    => (bang ? mode.ToUpperInvariant() : mode) + n;
                """)
            .WithText("permission", "inherit")
            .Output("value", "result"));

        // 故意不同步参数：变量表里没有 mode / bang / n，运行期要回到签名默认值。
        ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions());
        Check.True(run.Ok, "没同步参数也应能跑：" + run.Error);
        Check.Equal("UPPER2", run.Variables["result"].AsText(), "缺变量时用 Main 的默认值（字符串 / 布尔 / 数字）");
    }

    private static void RunFromFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-scriptaction-selftest",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "main.csx"), """
                string Main() => "file";

                [ActionMenu("文件菜单")]
                void Ping() { lt.Vars.SetText("result", "ping"); }
                """);

            var program = new ActionProgram { Id = "file", Name = "文件源码" };
            program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
            program.Steps.Add(Step.Of("script.action")
                .WithText("source", "string Main() => \"inline\";")
                .WithText("sourceFile", "main.csx")
                .WithText("permission", "inherit")
                .Output("value", "result"));

            IReadOnlyList<ScriptMenu> menus = ScriptMenus.Of(program, root);
            Check.Equal(1, menus.Count, "菜单从文件解析");
            Check.Equal("文件菜单", menus[0].Title, "菜单标题");

            ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions { ResourceRoot = root });
            Check.True(run.Ok, "文件源码应能运行：" + run.Error);
            Check.Equal("file", run.Variables["result"].AsText(), "文件优先于内联源码");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录清不掉不影响断言 */ }
        }
    }

    private static void BuildMenuTree()
    {
        IReadOnlyList<ScriptMenuNode> roots = ScriptMenus.BuildTree(new[]
        {
            new ScriptMenu("工具/重置", "", "", "Reset"),
            new ScriptMenu("工具/导出", "", "", "Export"),
            new ScriptMenu("关于", "", "", "About"),
            new ScriptMenu("工具/重置", "", "", "Duplicate"),
        });

        Check.Equal(2, roots.Count, "两个根（工具 / 关于）");
        Check.Equal("工具", roots[0].Title, "顺序跟源码");
        Check.False(roots[0].IsLeaf, "「工具」是父菜单");
        Check.Equal(2, roots[0].Children.Count, "两个子项");
        Check.Equal("重置", roots[0].Children[0].Title, "子项顺序");
        Check.Equal("Reset", roots[0].Children[0].Item?.Method, "重复的菜单项保留第一个");
        Check.True(roots[1].IsLeaf, "「关于」是菜单项");
    }

    private static void RunMenuEntry()
    {
        var program = new ActionProgram { Id = "menu", Name = "菜单入口" };
        program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "touched", Type = ValueKind.text });
        program.Steps.Add(Step.Of("script.action")
            .WithText("source", Source)
            .WithText("permission", "inherit")
            .Output("value", "result"));

        ScriptSignature signature = ScriptSignature.Parse(Source);
        ScriptParamsSync.Apply(program, signature);

        ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions
        {
            ScriptEntry = "Reset",
            InitialVariables = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["text"] = Value.FromText("hi"),
            },
        });

        Check.True(run.Ok, "菜单入口应运行成功：" + run.Error);
        Check.Equal("reset", run.Variables["touched"].AsText(), "跑的是菜单方法");
        Check.Equal("", run.Variables["result"].AsText(), "Main 没有跑（void 方法没有返回值）");

        ActionRunResult missing = new ActionEngine().Run(program, new ActionRunOptions
        {
            ScriptEntry = "NoSuchMenu",
        });
        Check.False(missing.Ok, "入口不存在应失败");
        Check.Equal(ActionErrorKind.precondition, missing.ErrorKind, "入口不存在按前置条件报");
    }

    /// <summary>字号阶梯：默认 16、范围 12–20、文件里奇怪的值按最近档归一。</summary>
    private static void EditorFontLadder()
    {
        Check.Equal(16d, ScriptEditorFont.Default, "默认字号 16");
        Check.Equal(16d, ScriptEditorFont.Normalize(0), "0 / 缺省回落默认 16");
        Check.Equal(12d, ScriptEditorFont.Normalize(-5), "负数钳到最小 12");
        Check.Equal(20d, ScriptEditorFont.Normalize(99), "超大钳到最大 20");
        Check.Equal(16d, ScriptEditorFont.Normalize(17), "不在阶梯上的值取最近档");
        Check.Equal(13d, ScriptEditorFont.Normalize(12.6), "12.6 取 13");
        Check.Equal(18d, ScriptEditorFont.Step(16, 1), "上一档 16 → 18");
        Check.Equal(16d, ScriptEditorFont.Step(18, -1), "下一档 18 → 16");
        Check.Equal(20d, ScriptEditorFont.Step(20, 1), "最大档不再加");
        Check.Equal(12d, ScriptEditorFont.Step(12, -1), "最小档不再减");
    }

    /// <summary>AI 草稿的 checkScripts 也要覆盖脚本动作：拼上入口调用后按 C# 编译。</summary>
    private static void DraftCheckCompiles()
    {
        var ok = new ActionProgram { Id = "ai-ok", Name = "检查通过" };
        ok.Steps.Add(Step.Of("script.action")
            .WithText("source", "string Main() => \"ok\";"));
        string draftId = DraftStore.NewId();
        Check.Equal(0, AiToolHandlers.ScriptIssues(ok, draftId).Count(),
            "合法源码不报语法错");

        var broken = new ActionProgram { Id = "ai-bad", Name = "检查失败" };
        broken.Steps.Add(Step.Of("script.action")
            .WithText("source", "string Main() { int x = ; return x; }"));
        Check.True(AiToolHandlers.ScriptIssues(broken, draftId)
                .Any(issue => issue.Message.Contains("脚本语法检查失败", StringComparison.Ordinal)),
            "Main 里的语法错误要进 staging_check");
    }

    private static void ValidateUnsynchronized()
    {
        var program = new ActionProgram { Id = "validate", Name = "校验" };
        program.Steps.Add(Step.Of("script.action")
            .WithText("source", Source)
            .WithText("permission", "inherit"));

        ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: true);
        Check.True(validation.Ok, "参数没同步不该拦运行：" + string.Join("；",
            validation.Issues.Where(i => i.Severity == IssueSeverity.error).Select(i => i.Message)));
        Check.True(validation.Issues.Any(i => i.Severity == IssueSeverity.warning
                                              && i.Message.Contains("不同步", StringComparison.Ordinal)),
            "应提示参数与源码不同步");

        ScriptSignature signature = ScriptSignature.Parse(Source);
        ScriptParamsSync.Apply(program, signature);
        ActionValidationResult synced = ActionValidator.Validate(program, null, null, draftCheck: true);
        Check.False(synced.Issues.Any(i => i.Message.Contains("不同步", StringComparison.Ordinal)),
            "同步后不再提示");
    }

    /// <summary>
    /// 没填 permission / thread 时按源码推断，跟运行期一致：以前按 inherit 兜底，
    /// 会把「写个窗口、没填参数」的脚本拦在 check 上，真跑却能跑。
    /// </summary>
    private static void ValidateUiInference()
    {
        const string Ui = "void Main() { var w = new System.Windows.Window(); w.ShowDialog(); }";

        var program = new ActionProgram { Id = "ui-infer", Name = "界面推断" };
        program.Steps.Add(Step.Of("script.action").WithText("source", Ui));

        ActionValidationResult inferred = ActionValidator.Validate(program, null, null, draftCheck: false);
        Check.True(inferred.Ok, "没填权限时按源码推断成 normal + ui，不该报错：" + string.Join("；",
            inferred.Issues.Where(i => i.Severity == IssueSeverity.error).Select(i => i.Message)));
        Check.False(inferred.Issues.Any(i => i.Key is "permission" or "thread"), "推断结果不带权限 / 线程提示");
        Check.Equal(("normal", "ui"), ScriptInference.Suggest(Ui), "与运行期推断同一套规则");

        program.Steps[0].WithText("permission", "inherit");
        ActionValidationResult inherit = ActionValidator.Validate(program, null, null, draftCheck: false);
        Check.True(inherit.Issues.Any(i => i.Severity == IssueSeverity.error && i.Key == "permission"),
            "显式 inherit + 界面代码仍要报错");

        program.Steps[0].WithText("permission", "normal").WithText("thread", "background");
        ActionValidationResult wrongThread = ActionValidator.Validate(program, null, null, draftCheck: false);
        Check.True(wrongThread.Issues.Any(i => i.Severity == IssueSeverity.warning && i.Key == "thread"),
            "normal + background 开窗口要提醒换成 ui");

        // 权限留给推断、线程写死：仍要按推断出的 normal 判界面线程合不合规。
        program.Steps[0].In.Remove("permission");
        program.Steps[0].WithText("thread", "sta");
        ActionValidationResult inferredThread = ActionValidator.Validate(program, null, null, draftCheck: false);
        Check.True(inferredThread.Issues.Any(i => i.Severity == IssueSeverity.warning && i.Key == "thread"),
            "权限留给推断、线程写死 sta 时仍要提醒换成 ui");
    }

    /// <summary>
    /// 脚本里 <c>lt.Actions.RunStep("ui.xaml")</c> 按 <c>precondition</c> 拒绝（`inherit` 有 `lt.Ui.Form`，
    /// 自绘窗口只能在 `normal+ui`，而那里 RunStep 本身不可用）；同一脚本里普通单元照常能调。
    /// check 期用同一句文案，带脚本行号。
    /// </summary>
    private static void RunStepRejectsUiXaml()
    {
        var program = new ActionProgram { Id = "runstep-uixaml", Name = "RunStep 拒 ui.xaml" };
        program.Variables.Add(new VariableDef { Key = "result", Type = ValueKind.text });
        program.Steps.Add(Step.Of("script.action")
            .WithText("source", """
                string Main()
                {
                    string bad = "";
                    try
                    {
                        lt.Actions.RunStep("ui.xaml", new { xaml = "<Window />", mode = "show" });
                    }
                    catch (ActionException ex)
                    {
                        bad = ex.Kind + "｜" + ex.Message;
                    }

                    var unit = lt.Actions.RunStep("data.calc", new { operation = "add", a = 1, b = 2 });
                    return bad + "｜" + unit["number"].AsText();
                }
                """)
            .WithText("permission", "inherit")
            .Output("value", "result"));

        ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions());
        Check.True(run.Ok, "同一次运行里普通单元仍应可用：" + run.Error);

        string result = run.Variables.TryGetValue("result", out Value? value) ? value?.AsText() ?? "" : "";
        Check.True(result.StartsWith("precondition｜", StringComparison.Ordinal),
            "ui.xaml 应按 precondition 失败：" + result);
        Check.True(result.Contains("lt.Ui.Form", StringComparison.Ordinal), "文案要指向 lt.Ui.Form：" + result);
        Check.True(result.Contains("normal+ui", StringComparison.Ordinal), "文案要指向 normal+ui：" + result);
        Check.True(result.EndsWith("｜3", StringComparison.Ordinal), "普通单元的输出应拿到：" + result);

        // check 期同一句文案：AI 写完不等真跑就知道这条路不通。
        List<ActionIssue> issues = AiToolHandlers.RunUnitIssues(
            "lt.Actions.RunStep(\"ui.xaml\", new { xaml = \"<Window />\" });", "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(issues.Any(issue => issue.Severity == IssueSeverity.error &&
                                       issue.Message.Contains("lt.Ui.Form", StringComparison.Ordinal) &&
                                       issue.Message.Contains("normal+ui", StringComparison.Ordinal)),
            "check 期应报 ui.xaml 不能调，并指向 lt.Ui.Form / normal+ui");
    }

    /// <summary>
    /// 形态载体不进步骤列表：<c>script.action</c> 只能从「新建脚本动作」进，
    /// 工具箱与「插入」菜单都按 <see cref="UnitSpec.ShapeCarrier"/> 排除它；其它单元不受影响。
    /// </summary>
    private static void ShapeCarrierIsNotAStep()
    {
        Check.True(StepRegistry.Default.Get(ActionShapes.ScriptUnitKey).Spec.ShapeCarrier,
            "script.action 应声明为形态载体");

        List<IStepUnit> stepUnits = StepRegistry.Default.StepUnits.ToList();
        Check.False(stepUnits.Any(unit => string.Equals(unit.Spec.Key, ActionShapes.ScriptUnitKey,
                StringComparison.OrdinalIgnoreCase)),
            "步骤列表里不该出现脚本动作");

        foreach (IStepUnit carrier in StepRegistry.Default.Units.Where(unit => unit.Spec.ShapeCarrier))
            Check.False(stepUnits.Contains(carrier), "形态载体不该出现在步骤列表：" + carrier.Spec.Key);

        Check.True(stepUnits.Any(unit => string.Equals(unit.Spec.Key, "script.csharp",
                StringComparison.OrdinalIgnoreCase)),
            "C# 脚本仍是可插步骤");
        Check.Equal(StepRegistry.Default.Units.Count(unit => !unit.Spec.ShapeCarrier), stepUnits.Count,
            "步骤列表 = 全部单元减去形态载体");
        Check.True(StepRegistry.Default.Units.Count > stepUnits.Count, "至少要有一个形态载体");
    }

    /// <summary>
    /// 多步动作里的 <c>script.action</c> 退化成普通脚本步骤：校验给一条 warning（不是 error），
    /// 单步脚本动作与同样多步的 <c>script.csharp</c> 都不提示。
    /// </summary>
    private static void MultiStepScriptActionWarns()
    {
        const string Body = "string Main() => \"ok\";";

        var single = new ActionProgram { Id = "single", Name = "单步脚本动作" };
        single.Steps.Add(Step.Of("script.action").WithText("source", Body));
        ActionValidationResult singleResult = ActionValidator.Validate(single, null, null, draftCheck: false);
        Check.False(singleResult.Issues.Any(issue => issue.Message.Contains("多步动作里", StringComparison.Ordinal)),
            "单步脚本动作不该提示形态失效");
        Check.Equal(0, singleResult.Issues.Count, "单步脚本动作本身没有别的问题");

        var multi = new ActionProgram { Id = "multi", Name = "两步" };
        multi.Steps.Add(Step.Of("script.action").WithText("source", Body));
        multi.Steps.Add(Step.Of("ui.toast").WithText("text", "完成"));
        ActionValidationResult multiResult = ActionValidator.Validate(multi, null, null, draftCheck: false);
        ActionIssue? warning = multiResult.Issues.FirstOrDefault(issue =>
            issue.Message.Contains("多步动作里", StringComparison.Ordinal));
        Check.True(warning != null, "两步动作里的脚本动作应给提示");
        Check.Equal(IssueSeverity.warning, warning?.Severity, "只是 warning，不是失败");
        Check.Equal("/steps/0", warning?.Path, "指针落在那个脚本步骤上");
        Check.Contains(warning?.Message ?? "", "script.csharp", "提示要指路 C# 脚本");
        Check.True(multiResult.Ok, "warning 不该让校验失败");

        var csharp = new ActionProgram { Id = "multi-csharp", Name = "两步 C# 脚本" };
        csharp.Steps.Add(Step.Of("script.csharp").WithText("code", "return 1;"));
        csharp.Steps.Add(Step.Of("ui.toast").WithText("text", "完成"));
        ActionValidationResult csharpResult = ActionValidator.Validate(csharp, null, null, draftCheck: false);
        Check.False(csharpResult.Issues.Any(issue => issue.Message.Contains("多步动作里", StringComparison.Ordinal)),
            "script.csharp 在多步里是正常步骤，不该提示");
        Check.True(csharpResult.Ok, "多步 C# 脚本应校验通过");
    }
}
