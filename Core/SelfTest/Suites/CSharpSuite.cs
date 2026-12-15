using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using LTools.Core.Actions;
using LTools.Features.Script;
using LTools.Features.Units.Script;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// C# 脚本层（<c>script.csharp</c> / <c>script.dotnet</c>）：声明、语法检查、返回值类型保真、变量读写、
/// 编译错误行号、停止点、普通权限宿主协议。只跑进程内编译 / 求值与短命宿主进程，
/// 不创建窗口、不碰键鼠 / 网络 / 用户配置。
/// </summary>
internal static class CSharpSuite
{
    private const string UnitKey = "script.csharp";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("csharp", "script.csharp 声明完整", Declaration));
        cases.Add(new("csharp", "语法检查：合法 / 非法 / 不执行脚本", CheckSyntax));
        cases.Add(new("csharp", "COM：GetActiveObject 重写 / notFound / dynamic", ComHelpers));
        cases.Add(new("csharp", "错误性质跨执行保留", ErrorKind));
        cases.Add(new("csharp", "引用：Http / WPF / #r / 缺失 / NuGet", References));
        cases.Add(new("csharp", "codeFile：相对资源根 / 文件优先 / 两者都空", CodeFile));
        cases.Add(new("csharp", "内存编译缓存命中", CompileCache));
        cases.Add(new("csharp", "编译缓存按资源根区分与 #load 失效", CacheScope));
        cases.Add(new("csharp", "检查结果缓存：同一段源码不重复编译", CheckResultCache));
        cases.Add(new("csharp", "内存：连续检查 40 段脚本只占常量级", CheckMany));
        cases.Add(new("csharp", "lt.Actions.CallSub 输入对象不因索引器报错", CallInputs));
        cases.Add(new("csharp", "lt.Actions.CallSub 里的停止信号向上传播", CallStop));
        cases.Add(new("csharp", "lt.Vars.Print 并发写不丢行", PrintThreadSafe));
        cases.Add(new("csharp", "启动阶段取消按已停止处理", HostStartCancel));
        cases.Add(new("csharp", "返回值与类型保真", ReturnValues));
        cases.Add(new("csharp", "await 与 Task 返回值", AsyncValues));
        cases.Add(new("csharp", "变量读写按类型保真", Variables));
        cases.Add(new("csharp", "lt：状态 / 日志 / 临时目录 / 子动作边界", Context));
        cases.Add(new("csharp", "独立 STA / MTA 线程", UiThread));
        cases.Add(new("csharp", "公寓键与宿主协议校验", Apartments));
        cases.Add(new("csharp", "普通权限宿主：变量 / 状态 / STA / 硬超时", Host));
        cases.Add(new("csharp", "普通权限宿主复用：同 PID / 静态隔离 / 失败丢弃", HostReuse));
        cases.Add(new("csharp", "动作单元三种运行方式", UnitModes));
        cases.Add(new("csharp", "lt.Actions.CallSub 调当前动作的子动作", SubActionCall));
        cases.Add(new("csharp", "lt.Actions.RunStep 调动作单元", UnitCall));
        cases.Add(new("csharp", "lt.Actions.RunStep：null / 空串 / 省略三态", RunStepNullInputs));
        cases.Add(new("csharp", "script.dotnet 参数拆分", DotNetArguments));
        cases.Add(new("csharp", "script.dotnet 失败输出源码与错误", DotNetOutputs));
        cases.Add(new("csharp", "script.dotnet 语法检查跳过 #: 指令", DotNetCheck));
        cases.Add(new("csharp", "长文本框格式化与语言映射", Formatting));
        cases.Add(new("csharp", "语法高亮定义可加载", HighlightDefinitions));
        cases.Add(new("csharp", "编译错误带用户行号", CompileErrors));
        cases.Add(new("csharp", "停止点响应取消", StopPoint));
        cases.Add(new("csharp", "编译耗时提示（不验收）", Timing));
        cases.Add(new("csharp", "script.* 超时三值口径一致", ScriptTimeouts));
        cases.Add(new("csharp", "默认 using 与引用规则表", DefaultImportsAndRules));
        cases.Add(new("csharp", "lt 扩面：Log / Fail / Cache / Stop / Files", ContextExtensions));
        cases.Add(new("csharp", "线程 / 权限按源码推断", Inference));
        cases.Add(new("csharp", "docs/script.md 的 lt 入口与实现一致", Documented));
    }

    private static CSharpRunResult Run(string code, CancellationToken token = default) =>
        CSharpRunner.Run(code, new VariableScope(), 0, token);

    private static void ScriptTimeouts()
    {
        Check.Equal(-1, Timeouts.Normalize(-1), "-1 = 一直等");
        Check.Equal(0, Timeouts.Normalize(0), "0 = 只做一次 / 不限制");
        Check.Equal(Timeouts.MaxMs, Timeouts.Normalize(9_999_999), "超上限夹到统一上限");

        foreach (string key in new[]
                 {
                     "script.csharp", "script.assembly", "script.dotnet",
                     "script.python", "script.powershell", "script.ahk",
                 })
        {
            InputSpec? timeout = StepRegistry.Default.Get(key).Spec.Inputs
                .FirstOrDefault(input => input.Key == "timeoutMs");
            Check.True(timeout != null, $"{key} 应声明 timeoutMs");
            if (timeout == null) continue;

            Check.True(timeout.Description?.Contains("0 / -1", StringComparison.Ordinal) == true,
                $"{key} 的超时说明应同时写 0 / -1");
            Check.True(timeout.SpecialValues?.Any(v => v.Value == "-1") == true,
                $"{key} 应有「不限制（-1）」特殊值");
            Check.True(timeout.SpecialValues?.Any(v => v.Value == "0") == true,
                $"{key} 应有「不限制（0）」特殊值");
        }
    }

    private static void ContextExtensions()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);

        bool failed = false;
        try
        {
            new CSharpScriptUnit().Execute(ctx, Args(
                ("permission", "inherit"),
                ("code", "lt.Fail(\"notFound\", \"找不到\");")));
        }
        catch (ActionException ex)
        {
            failed = true;
            Check.Equal(ActionErrorKind.notFound, ex.Kind, "lt.Fail 应保留失败性质");
        }

        Check.True(failed, "lt.Fail 应抛出失败");

        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("code", "lt.Vars.SetNumber(\"n\", 41); lt.Cache.Set(\"a\", 7); " +
                     "string sum = lt.Data.Calc(\"add\", 1, 2); " +
                     "lt.Log.Info(\"lt test\"); " +
                     "lt.Vars.SetFlag(\"dir\", System.IO.Directory.Exists(lt.Files.TempDir) " +
                     "  && lt.Files.ActionDir.Length >= 0 && lt.Files.DataRoot.Length > 0); " +
                     "int cached = (int)lt.Cache.Get(\"a\"); " +
                     "lt.Cache.Remove(\"a\"); lt.Cache.Clear(); " +
                     "return cached + (int)lt.Vars.Number(\"n\") + int.Parse(sum);")));

        Check.True(BoolOf(scope, "ok"), "扩展 lt 调用应成功");
        Check.Equal("51", TextOf(scope, "value"), "Cache + Vars.Number + lt.Data.Calc 组合");
        Check.True(BoolOf(scope, "dir"), "lt.Files 的临时 / 动作 / 数据目录都能读");
    }

    private static void Documented()
    {
        string? file = FindRepoFile(System.IO.Path.Combine("docs", "script.md"));
        if (file == null)
        {
            Check.Note("没有找到 docs/script.md，跳过文档一致性校验");
            return;
        }

        string docs = System.IO.File.ReadAllText(file);
        foreach (string member in new[]
                 {
                     "lt.Vars.Get", "lt.Vars.SetText", "lt.Vars.Print", "lt.Vars.CheckStop",
                     "lt.Log.Info", "lt.Fail", "lt.Stop.Token", "lt.Stop.Check",
                     "lt.Cache", "lt.Files.ActionDir", "lt.Files.TempDir", "lt.Files.DataRoot",
                     "lt.Data.Calc", "lt.Data.Json", "lt.Data.JsonEncode", "lt.Data.Time",
                     "lt.Text.Encode", "lt.Files.Hash",
                     "lt.Actions.CallSub", "lt.Actions.RunStep",
                 })
            Check.True(docs.Contains(member, StringComparison.Ordinal),
                $"docs/script.md 缺少 {member}");
    }

    /// <summary>从输出目录往上找仓库文件（开发 / CI 检出有仓库；发布包里没有就跳过）。</summary>
    private static string? FindRepoFile(string relative)
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = System.IO.Path.Combine(dir, relative);
            if (System.IO.File.Exists(candidate)) return candidate;
            dir = System.IO.Path.GetDirectoryName(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        }

        return null;
    }

    private static void Inference()
    {
        Check.Equal(("normal", "ui"), ScriptInference.Suggest("var w = new System.Windows.Window();"),
            "WPF → 普通权限 + UI");
        Check.Equal(("normal", "ui"), ScriptInference.Suggest("var f = new System.Windows.Forms.Form();"),
            "WinForms → 普通权限 + UI");
        Check.Equal(("normal", "sta"), ScriptInference.Suggest(
                "dynamic excel = Marshal.GetActiveObject(\"Excel.Application\");"),
            "COM → 普通权限 + STA");
        Check.Equal(("inherit", "background"), ScriptInference.Suggest("Console.WriteLine(1);"),
            "普通脚本 → 继承 + 后台");
        Check.True(ScriptInference.AwaitCrossesContext(
                "await Task.Delay(1); lt.Actions.CallSub(\"x\");"), "await + lt.Actions.CallSub 应被识别");
        Check.False(ScriptInference.AwaitCrossesContext("lt.Actions.CallSub(\"x\");"), "没有 await 不提醒");

        // 校验与运行期同一套推断：没填 ≠ inherit，否则能跑的窗口脚本会被 check 拦下。
        var ui = new ActionProgram { Name = "界面脚本" };
        ui.Steps.Add(Step.Of(UnitKey).WithText("code", "var w = new System.Windows.Window();"));
        ActionValidationResult inferred = ActionValidator.Validate(ui, null, null, draftCheck: false);
        Check.True(inferred.Ok, "没填权限 / 线程时按源码推断成 normal + ui，不该拦：" + string.Join("；",
            inferred.Issues.Where(i => i.Severity == IssueSeverity.error).Select(i => i.Message)));
        Check.False(inferred.Issues.Any(i => i.Key is "permission" or "thread"),
            "推断出来的组合不该带权限 / 线程提示");

        var inherit = new ActionProgram { Name = "写死继承" };
        inherit.Steps.Add(Step.Of(UnitKey)
            .WithText("code", "var w = new System.Windows.Window();")
            .WithText("permission", "inherit"));
        Check.True(ActionValidator.Validate(inherit, null, null, draftCheck: false)
                .Issues.Any(i => i.Severity == IssueSeverity.error && i.Key == "permission"),
            "显式 inherit + 界面代码仍要报错");

        var wrongThread = new ActionProgram { Name = "线程写错" };
        wrongThread.Steps.Add(Step.Of(UnitKey)
            .WithText("code", "var w = new System.Windows.Window();")
            .WithText("permission", "normal")
            .WithText("thread", "background"));
        Check.True(ActionValidator.Validate(wrongThread, null, null, draftCheck: false)
                .Issues.Any(i => i.Severity == IssueSeverity.warning && i.Key == "thread"),
            "normal + background 开窗口要提醒换成 ui");
    }

    private static void DefaultImportsAndRules()
    {
        var imports = ScriptCompiler.DefaultImports.ToHashSet(StringComparer.Ordinal);
        foreach (string expected in new[]
                 {
                     "System", "System.Collections", "System.Collections.Generic",
                     "System.Collections.Concurrent", "System.Linq", "System.IO",
                     "System.Reflection", "System.Net", "System.Text", "System.Text.Json",
                     "System.Threading", "System.Threading.Tasks",
                 })
            Check.True(imports.Contains(expected), $"默认 using 缺少 {expected}");

        foreach (var rule in ScriptCompiler.ReferenceRules)
        {
            ScriptCompileOptions options = ScriptCompiler.ForCode(rule.Needle, null, null, uiThread: false);
            var names = options.References
                .Select(Path.GetFileNameWithoutExtension)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string assembly in rule.Assemblies)
                Check.True(names.Contains(assembly),
                    $"代码里出现「{rule.Needle}」时应补 {assembly}（实际 {string.Join(", ", names)}）");
        }
    }

    private static void Declaration()
    {
        UnitSpec spec = StepRegistry.Default.Get(UnitKey).Spec;
        Check.Equal(UnitKey, spec.Key, "动作单元键");
        Check.Equal("脚本", spec.Category, "分类沿用现有「脚本」");
        Check.False(spec.RequiresHuman, "脚本不等人（不需要人操作）");
        Check.Equal(UnitKind.action, spec.Kind, "普通步骤（有副作用）");

        InputSpec code = spec.Inputs.Single(i => i.Key == "code");
        Check.True(code.Raw, "代码参数 Raw: true");
        Check.Equal(InputEditor.code, code.Editor, "代码编辑器形态");
        Check.False(code.Required, "代码不再单独必填（可与「代码文件」二选一）");
        InputSpec codeFile = spec.Inputs.Single(i => i.Key == "codeFile");
        Check.Equal(InputEditor.file, codeFile.Editor, "代码文件是文件选择器");
        Check.False(codeFile.Raw, "代码文件路径要解析 ${变量}");

        InputSpec timeout = spec.Inputs.Single(i => i.Key == "timeoutMs");
        Check.False(timeout.Advanced, "timeoutMs 必须是可见参数");

        InputSpec permission = spec.Inputs.Single(i => i.Key == "permission");
        Check.Equal("inherit", permission.Default?.AsText(), "默认继承权限");
        Check.True(permission.Options?.Contains("normal") == true, "有普通权限选项");

        InputSpec thread = spec.Inputs.Single(i => i.Key == "thread");
        Check.Equal("background", thread.Default?.AsText(), "默认后台线程");
        Check.True(spec.Inputs.Single(i => i.Key == "references").Advanced, "引用收进高级参数");

        Check.True(spec.Outputs.Any(o => o.Key == "value"), "声明 value 输出");
        Check.True(spec.Outputs.Any(o => o.Key == "stdout"), "声明 stdout 输出");
        spec.Validate();
    }

    private static void CheckSyntax()
    {
        Check.True(CSharpRunner.Check("1 + 1").Ok, "合法表达式语法没问题");
        // 语法合法但会在运行时抛——Check 只编译、不执行，所以仍应通过。
        Check.True(CSharpRunner.Check("throw new System.Exception(\"x\");").Ok,
            "语法检查不执行脚本");
        CSharpCheckResult bad = CSharpRunner.Check("int x = ");
        Check.False(bad.Ok, "缺右值应报错");
        Check.Contains(bad.Message, "第", "语法错误应带行号");
    }

    private static void ComHelpers()
    {
        // ProgID 最多一个点：用合法但没注册的名字，才能落进「找不到组件」分支。
        const string code =
            "var app = Marshal.GetActiveObject(\"LTools.SelftestComProbe\"); return app;";

        CSharpCheckResult rewritten = CSharpRunner.Check(code);
        Check.True(rewritten.Ok, "script.csharp 应重写 Marshal.GetActiveObject：" + rewritten.Message);

        CSharpCheckResult raw = CSharpRunner.Check(code, allowComRewrite: false);
        Check.False(raw.Ok, "关闭重写后不应编译出 Marshal.GetActiveObject");

        ScriptCheckResult fileApp = CodeCheck.Run(CodeCheckKind.csharpFile, code);
        Check.False(fileApp.Ok, "script.dotnet 的检查不能接受 Marshal.GetActiveObject");

        CSharpCheckResult dynamicCheck = CSharpRunner.Check(
            "dynamic app = Marshal.GetActiveObject(\"X\"); return app;");
        Check.True(dynamicCheck.Ok, "dynamic 需要 Microsoft.CSharp：" + dynamicCheck.Message);

        CSharpRunResult missing = Run(code);
        Check.Equal(ActionErrorKind.notFound, missing.Kind, "未注册 / 未运行的 ProgID 应为 notFound");
        Check.Contains(missing.Error ?? "", "COM", "错误文本应说明 COM 目标问题");

        Check.Equal(ActionErrorKind.notFound, ComInterop.KindOfHResult(ComInterop.MkEUnavailable),
            "已注册但没在运行 → notFound");

        CSharpRunResult empty = Run("var app = Marshal.GetActiveObject(\"\"); return app;");
        Check.Equal(ActionErrorKind.precondition, empty.Kind, "空 ProgID 应为 precondition");

        // 真 COM 附着的冒烟在 tests/ScriptSmoke；这里守住 P/Invoke 的导出名
        //（写错时只有「目标正在运行」的那一刻才会现形，以前漏过）。
        MethodInfo? native = typeof(ComInterop).GetMethod(
            "GetActiveObjectNative", BindingFlags.NonPublic | BindingFlags.Static);
        var import = native?.GetCustomAttribute<DllImportAttribute>();
        Check.True(import != null, "找得到 GetActiveObjectNative 的 DllImport");
        Check.Equal("GetActiveObject", import?.EntryPoint ?? "", "P/Invoke 必须用 oleaut32!GetActiveObject 导出名");
        Check.Equal("oleaut32.dll", import?.Value ?? "", "P/Invoke 指向 oleaut32.dll");
    }

    private static void ErrorKind()
    {
        CSharpRunResult precondition = Run(
            "throw new ActionException(\"pre\", ActionErrorKind.precondition);");
        Check.Equal(ActionErrorKind.precondition, precondition.Kind, "ActionException 性质保留");

        CSharpRunResult notFound = Run("throw ActionErrors.NotFound(\"missing\");");
        Check.Equal(ActionErrorKind.notFound, notFound.Kind, "ActionErrors.NotFound 性质保留");
    }

    private static void ReturnValues()
    {
        Check.Equal(2d, Run("1 + 1").Value.AsNumber(), "数字返回值保真");
        Check.Equal("hi", Run("\"hi\"").Value.AsText(), "文本返回值保真");
        Check.Equal(ValueKind.list, Run("new[] { 1, 2, 3 }").Value.Kind, "数组 → 列表");
        Check.Equal(3, Run("new[] { 1, 2, 3 }").Value.Items.Count, "列表项数");
        Check.Equal(ValueKind.@bool, Run("true").Value.Kind, "布尔返回值保真");
        Check.True(double.IsNaN(Run("return double.NaN;").Value.AsNumber()),
            "NaN 结果不炸（宿主回传要能写 JSON）");
        string nanJson = System.Text.Json.JsonSerializer.Serialize(
            Value.FromNumber(double.NaN), ScriptValues.Json);
        Check.Contains(nanJson, "NaN", "NaN 值能写成 JSON 而不是抛异常");
    }

    private static void Variables()
    {
        CSharpRunResult text = Run(
            "lt.Vars.SetText(\"a\", \"hi\"); return lt.Vars.Text(\"a\");");
        Check.Equal("hi", text.Value.AsText(), "lt.Vars.SetText / lt.Vars.Text");
        Check.Equal(3.5d,
            Run("lt.Vars.SetNumber(\"n\", 3.5); return lt.Vars.Number(\"n\");").Value.AsNumber(),
            "lt.Vars.SetNumber / lt.Vars.Number");

        CSharpRunResult list = Run(
            "lt.Vars.Set(\"x\", Value.FromList(new[] { Value.FromText(\"a\"), Value.FromText(\"b\") })); return lt.Vars.Get(\"x\");");
        Check.Equal(ValueKind.list, list.Value.Kind, "lt.Vars.Set 写回的列表不压成文本");
        Check.Equal(2, list.Value.Items.Count, "列表项数保真");
    }

    private static void References()
    {
        CSharpRunResult http = Run(
            "var client = new System.Net.Http.HttpClient(); return client.GetType().Name;");
        Check.Equal("HttpClient", http.Value.AsText(), "按需补 System.Net.Http");

        CSharpCheckResult wpf = CSharpRunner.Check(
            "using System.Windows; return typeof(Window).Name;", uiThread: true);
        Check.True(wpf.Ok, "WPF 引用应能编译：" + wpf.Message);

        string xml = typeof(System.Xml.Linq.XElement).Assembly.Location.Replace('\\', '/');
        CSharpRunResult reference = Run(
            $"#r \"{xml}\"\nreturn new System.Xml.Linq.XElement(\"a\").Name.LocalName;");
        Check.Equal("a", reference.Value.AsText(), "#r 应加载本地 DLL");

        CSharpCheckResult missing = CSharpRunner.Check("#r \"Z:/nope/missing.dll\"\nreturn 1;");
        Check.Contains(missing.Message, "引用不存在", "缺失引用要报路径");

        CSharpCheckResult nuget = CSharpRunner.Check("#r \"nuget:Newtonsoft.Json\"\nreturn 1;");
        Check.Contains(nuget.Message, "NuGet", "进程内 NuGet 要明确拒绝");

        // 本机页面（简单 web 应用）：出现 HttpListener 就补 System.Net.HttpListener，别让用户手写 #r。
        CSharpCheckResult listener = CSharpRunner.Check(
            "var server = new System.Net.HttpListener(); return server.IsListening;");
        Check.True(listener.Ok, "HttpListener 引用应自动补上：" + listener.Message);

        // 进程：using 与直接 new 都不用手写 #r；#r 也可以写框架程序集的简单名。
        CSharpCheckResult process = CSharpRunner.Check(
            "using System.Diagnostics; return Process.GetCurrentProcess().Id > 0;");
        Check.True(process.Ok, "System.Diagnostics 应自动引用：" + process.Message);

        CSharpCheckResult processNew = CSharpRunner.Check(
            "var info = new ProcessStartInfo(\"cmd\"); var p = new Process(); return info.FileName.Length + (p == null ? 0 : 1);");
        Check.True(processNew.Ok, "new Process / ProcessStartInfo 不写 using 也应编译：" + processNew.Message);

        CSharpCheckResult simpleRef = CSharpRunner.Check(
            "#r \"System.Diagnostics.Process\"\nreturn typeof(System.Diagnostics.Process).Name;");
        Check.True(simpleRef.Ok, "#r 应接受框架程序集简单名：" + simpleRef.Message);

        CSharpCheckResult lineAfterRef = CSharpRunner.Check(
            "#r \"System.Diagnostics.Process\"\nint a = ;");
        Check.Contains(lineAfterRef.Message, "第 2 行", "#r 抹掉后行号不能漂");

        CSharpCheckResult missingSimple = CSharpRunner.Check(
            "#r \"No.Such.Framework.Assembly\"\nreturn 1;");
        Check.False(missingSimple.Ok, "不存在的框架程序集名应报错");
        Check.Contains(missingSimple.Message, "框架程序集名", "提示可以写框架程序集名");
        Check.Contains(missingSimple.Message, "dll 的路径", "提示也可以写 dll 路径");
    }

    private static void CodeFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-codefile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "run.csx"),
                "lt.Vars.SetText(\"fromFile\", \"文件\"); return \"file\";");

            var program = new ActionProgram { Name = "代码文件" };
            program.Variables.Add(new VariableDef { Key = "value", Type = ValueKind.text });
            program.Variables.Add(new VariableDef { Key = "ok", Type = ValueKind.@bool });
            program.Variables.Add(new VariableDef { Key = "fromFile", Type = ValueKind.text });
            program.Steps.Add(Step.Of("script.csharp")
                .WithText("codeFile", "run.csx")
                .WithText("code", "return \"inline\";")
                .WithText("permission", "inherit")
                .Output("value", "value").Output("ok", "ok"));

            var logs = new List<string>();
            var warnings = new List<string>();
            ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions
            {
                ResourceRoot = root,
                Log = logs.Add,
                Warn = warnings.Add,
            });

            Check.True(run.Ok, "codeFile 应能运行：" + run.Error);
            Check.Equal("file", run.Variables["value"].AsText(), "同时给代码与文件时文件优先");
            Check.Equal("文件", run.Variables["fromFile"].AsText(), "跑的是文件里的代码");
            Check.True(warnings.Any(line => line.Contains("按文件运行", StringComparison.Ordinal)),
                "两者都给时走 Warn 提醒：" + string.Join(" / ", warnings));
            Check.False(logs.Any(line => line.Contains("按文件运行", StringComparison.Ordinal)),
                "提醒不该混进诊断日志");

            // 「files/run.csx」与裸「run.csx」都认（和图片素材一个约定）；否则 AI 照图片习惯写就报不存在。
            var prefixed = new ActionProgram { Name = "带 files/ 前缀" };
            prefixed.Variables.Add(new VariableDef { Key = "value", Type = ValueKind.text });
            prefixed.Steps.Add(Step.Of("script.csharp")
                .WithText("codeFile", "files/run.csx")
                .WithText("permission", "inherit")
                .Output("value", "value"));
            ActionRunResult prefixedRun = new ActionEngine().Run(prefixed,
                new ActionRunOptions { ResourceRoot = root });
            Check.True(prefixedRun.Ok, "files/ 前缀也能解析：" + prefixedRun.Error);
            Check.Equal("file", prefixedRun.Variables["value"].AsText(), "跑的是资源根下的同一个文件");

            var validation = ActionValidator.Validate(program, null, root, draftCheck: true);
            Check.True(validation.Issues.Any(i => i.Severity == IssueSeverity.warning
                                                   && i.Key == "codeFile"
                                                   && i.Message.Contains("代码文件", StringComparison.Ordinal)),
                "校验应提示文件优先");

            var empty = new ActionProgram { Name = "两个都空" };
            empty.Steps.Add(Step.Of("script.csharp").WithText("permission", "inherit"));
            ActionValidationResult emptyCheck = ActionValidator.Validate(empty, null, root, draftCheck: true);
            Check.True(emptyCheck.Issues.Any(i => i.Severity == IssueSeverity.error
                                                  && i.Message.Contains("脚本内容为空", StringComparison.Ordinal)),
                "内联与文件都空时校验报错");

            var missing = new ActionProgram { Name = "文件缺失" };
            missing.Variables.Add(new VariableDef { Key = "ok", Type = ValueKind.@bool });
            missing.Steps.Add(Step.Of("script.csharp")
                .WithText("codeFile", "missing.csx")
                .WithText("permission", "inherit")
                .Output("ok", "ok"));
            ActionRunResult missingRun = new ActionEngine().Run(missing,
                new ActionRunOptions { ResourceRoot = root });
            Check.False(missingRun.Ok, "代码文件缺失应失败");
            Check.Equal(ActionErrorKind.precondition, missingRun.ErrorKind, "缺失文件按前置条件失败");
            Check.Contains(missingRun.Error ?? "", "不存在", "错误里说清文件不存在");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件还被占就留给系统 */ }
        }
    }

    /// <summary>
    /// 检查结果按源码缓存：草稿检查会把同一段源码查两遍（validator + 脚本语法），
    /// 第二遍不该再让 Roslyn 编一次——一段脚本的编译产物是几十 MB 的 gen2 垃圾。
    /// </summary>
    private static void CheckResultCache()
    {
        ScriptCompiler.ResetCacheForTests();
        ScriptCompileOptions ok = ScriptCompiler.ForCode("return 42;", null, null, uiThread: false);

        Check.True(ScriptCompiler.Check(ok).Ok, "合法源码检查通过");
        Check.Equal(1, ScriptCompiler.CompileCount, "第一次检查编译一次");

        Check.True(ScriptCompiler.Check(ok).Ok, "第二次同样通过");
        Check.Equal(1, ScriptCompiler.CompileCount, "同一段源码第二次不再编译");

        ScriptCompileOptions broken = ScriptCompiler.ForCode("int x = ;", null, null, uiThread: false);
        Check.False(ScriptCompiler.Check(broken).Ok, "坏源码报错");
        Check.Equal(2, ScriptCompiler.CompileCount, "不同源码要重新编译");
    }

    private static void CheckMany()
    {
        ScriptCompiler.ResetCacheForTests();
        for (int i = 0; i < 40; i++)
        {
            ScriptCompileOptions options = ScriptCompiler.ForCode(
                $"return {i} + 1;", null, null, uiThread: false);
            Check.True(ScriptCompiler.Check(options).Ok, $"第 {i} 段检查通过");
        }

        Check.Equal(40, ScriptCompiler.CompileCount, "40 段各编译一次");

        long live = GC.GetTotalMemory(true);
        Check.True(live < 200 * 1024 * 1024,
            $"检查完 40 段后托管活对象应很小，实际 {live / 1048576} MB");
        long ws = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
        Check.True(ws < 900L * 1024 * 1024,
            $"检查完 40 段后工作集应受控，实际 {ws / 1048576} MB");
    }

    private static void CompileCache()
    {
        ScriptCompiler.ResetCacheForTests();
        Run("return 11;");
        Run("return 11;");
        Check.Equal(1, ScriptCompiler.CompileCount, "同一段代码第二次运行不应再编译");
    }

    private static void CacheScope()
    {
        // 不同动作的 files/ 里可能有同名 DLL；只按代码 + 相对路径作键会把脚本编译到别的目录上。
        ScriptCompiler.ResetCacheForTests();
        string rootA = TempDir("cache-a");
        string rootB = TempDir("cache-b");
        try
        {
            string dll = typeof(Console).Assembly.Location;
            File.Copy(dll, Path.Combine(rootA, "lib.dll"));
            File.Copy(dll, Path.Combine(rootB, "lib.dll"));

            const string code = "#r \"lib.dll\"\nreturn 1;";
            Check.Equal(1d, RunIn(code, rootA).Value.AsNumber(), "资源根 A 内解析 #r");
            Check.Equal(1d, RunIn(code, rootB).Value.AsNumber(), "资源根 B 内解析 #r");
            Check.Equal(2, ScriptCompiler.CompileCount, "不同资源根不能共用编译缓存");
        }
        finally
        {
            TryDelete(rootA);
            TryDelete(rootB);
        }

        // #load 的文件内容不在缓存键里：改了被加载文件必须重新编译，不能拿旧代码。
        ScriptCompiler.ResetCacheForTests();
        string root = TempDir("load");
        try
        {
            string part = Path.Combine(root, "part.csx");
            File.WriteAllText(part, "var v = 1;");
            const string code = "#load \"part.csx\"\nreturn v;";
            Check.Equal(1d, RunIn(code, root).Value.AsNumber(), "#load 初值");
            File.WriteAllText(part, "var v = 2;");
            Check.Equal(2d, RunIn(code, root).Value.AsNumber(), "#load 文件改动后不能命中旧缓存");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void CallInputs()
    {
        bool ok = true;
        try
        {
            // List 有索引器 Item；以前会被当普通属性读，抛 TargetParameterCountException。
            ScriptValues.ToValueMap(new List<int> { 1, 2 });
            ScriptValues.ToValueMap(new { who = "x" });
        }
        catch (Exception)
        {
            ok = false;
        }

        Check.True(ok, "lt.Actions.CallSub 的输入对象不能因为索引器抛异常");
        Check.Equal("x", ScriptValues.ToValueMap(new { who = "x" })["who"].AsText(),
            "匿名对象成员照常转换");
    }

    private static void CallStop()
    {
        var program = new ActionProgram { Id = "selftest" };
        var sub = new SubActionDef { Id = "stop", Name = "stop" };
        sub.Steps.Add(new Step { Unit = "flow.stop" });
        program.SubActions.Add(sub);

        bool stopped = false;
        try
        {
            new CSharpScriptUnit().Execute(Context(new VariableScope(), program), Args(
                ("permission", "inherit"),
                ("code", "lt.Actions.CallSub(\"stop\", null); return 1;")));
        }
        catch (StopSignal)
        {
            stopped = true;
        }
        catch (Exception ex)
        {
            Check.Fail("lt.Actions.CallSub 停止信号", ex.ToString());
        }

        Check.True(stopped, "子动作里的 flow.stop 不能被当成脚本失败");
    }

    private static void PrintThreadSafe()
    {
        var host = new CSharpHost(new ScopeVariableStore(new VariableScope()), default);
        Parallel.For(0, 500, i => host.Print(i.ToString()));
        Check.Equal(500, host.Printed.Count, "并发 Print 不丢行");
    }

    private static void HostStartCancel()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        bool aborted = false;
        try
        {
            using ScriptHostClient client = ScriptHostClient.Start(
                Guid.NewGuid().ToString("N"), null, cts.Token, deElevate: false);
        }
        catch (ActionAbortedException)
        {
            aborted = true;
        }
        catch (Exception ex)
        {
            Check.Fail("启动阶段取消", ex.ToString());
        }

        Check.True(aborted, "启动前按停止要按「已停止」处理，不能拉起宿主也不能记成失败");
    }

    private static CSharpRunResult RunIn(string code, string baseDir) =>
        CSharpRunner.Run(code, new VariableScope(), 0, default, null, baseDir);

    private static string TempDir(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-selftest-script",
            name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 自测临时目录：删不掉就留着。
        }
    }

    private static void AsyncValues()
    {
        CSharpRunResult awaited = Run("return await System.Threading.Tasks.Task.FromResult(7);");
        Check.Equal(7d, awaited.Value.AsNumber(), "top-level await 返回值");

        CSharpRunResult task = Run("return System.Threading.Tasks.Task.FromResult(8);");
        Check.Equal(8d, task.Value.AsNumber(), "返回 Task<T> 时宿主等待并取值");
    }

    private static void Context()
    {
        var scope = new VariableScope();
        var services = new MemoryScriptServices(Path.GetTempPath());
        CSharpRunResult result = CSharpRunner.RunCore(new ScriptExecution
        {
            Code = "lt.State.Set(\"k\", \"v\"); lt.Vars.SetText(\"a\", \"b\");"
                   + " lt.Log.Info(\"lt test\");"
                   + " return lt.State.Get(\"k\").AsText() + \"/\" + lt.Vars.Text(\"a\")"
                   + " + \"/\" + (System.IO.Directory.Exists(lt.Files.TempDir) ? \"dir\" : \"nodir\");",
            Variables = new ScopeVariableStore(scope),
            Services = services,
            TimeoutMs = 10_000,
        });
        Check.Equal("v/b/dir", result.Value.AsText(), "lt 状态 / 变量 / 临时目录");

        CSharpRunResult call = CSharpRunner.RunCore(new ScriptExecution
        {
            Code = "return lt.Actions.CallSub(\"nope\", new { x = 1 }).Count;",
            Variables = new ScopeVariableStore(new VariableScope()),
            Services = services,
            TimeoutMs = 10_000,
        });
        Check.Contains(call.Error ?? "", "没有动作引擎", "没有引擎时 lt.Actions.CallSub 要明确拒绝");
    }

    private static void UiThread()
    {
        ScriptThreadResult<bool> sta = ScriptThread.Run(
            () => Task.FromResult(
                Thread.CurrentThread.GetApartmentState() == ApartmentState.STA),
            5_000, default);
        Check.False(sta.TimedOut, "STA 线程不应超时");
        Check.False(sta.Cancelled, "STA 线程不应被取消");
        Check.True(sta.Value, "脚本线程必须是 STA");

        ScriptThreadResult<bool> mta = ScriptThread.RunMta(
            () => Task.FromResult(
                Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA),
            5_000, default);
        Check.False(mta.TimedOut, "MTA 线程不应超时");
        Check.False(mta.Cancelled, "MTA 线程不应被取消");
        Check.True(mta.Value, "MTA 执行器必须在 MTA 线程上跑");
    }

    private static void Apartments()
    {
        Check.Equal(ScriptApartment.sta, ScriptApartments.Parse("sta"), "sta 键解析");
        Check.Equal(ScriptApartment.mta, ScriptApartments.Parse(" MTA "), "大小写 / 空白容忍");

        bool unknown = false;
        try
        {
            ScriptApartments.Parse("worker");
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
        {
            unknown = true;
        }

        Check.True(unknown, "未知公寓要报 precondition");

        ScriptProtocol.ValidateHello(new ScriptMessage
        {
            protocol = ScriptProtocol.Name,
            protocolVersion = ScriptProtocol.Version,
        });

        bool mismatch = false;
        try
        {
            ScriptProtocol.ValidateHello(new ScriptMessage
            {
                protocol = ScriptProtocol.Name,
                protocolVersion = ScriptProtocol.Version + 1,
            });
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
        {
            mismatch = true;
        }

        Check.True(mismatch, "协议版本不匹配要报 precondition，不能静默跑");

        CSharpRunResult background = Run("return 1;");
        Check.True(background.Apartment is "MTA" or "STA" or "Unknown",
            "background 要报告实际公寓：" + background.Apartment);
    }

    private static void Host()
    {
        try
        {
            HostCore();
        }
        catch (Exception ex)
        {
            throw new Exception("宿主用例失败：" + ex);
        }
    }

    private static void HostCore()
    {
        string token = Guid.NewGuid().ToString("N");
        var scope = new VariableScope();
        scope.Set("input", Value.FromText("x"));
        var services = new MemoryScriptServices(Path.GetTempPath());

        using (var client = ScriptHostClient.Start(token, services, default, deElevate: false))
        {
            CSharpRunResult result = client.RunScript(
                "lt.Vars.SetText(\"output\", lt.Vars.Text(\"input\") + \"!\");"
                + " lt.State.Set(\"s\", \"1\");"
                + " return lt.Vars.Text(\"output\");",
                Array.Empty<string>(), null, null, ScriptApartment.background, 15_000, scope, default);
            Check.Equal("x!", result.Value.AsText(), "宿主变量往返");
            Check.True(scope.TryGet("output", out Value output), "变量应写回作用域");
            Check.Equal("x!", output.AsText(), "写回的变量值");
            Check.True(result.Error == null, "宿主执行不应失败：" + result.Error);
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult result = client.RunScript(
                "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();",
                Array.Empty<string>(), null, null, ScriptApartment.ui, 15_000,
                new VariableScope(), default);
            Check.Equal("STA", result.Value.AsText(), "宿主 UI 线程必须是 STA");
            Check.Equal("STA", result.Apartment, "UI 结果要报告实际公寓");
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult mta = client.RunScript(
                "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();",
                Array.Empty<string>(), null, null, ScriptApartment.mta, 15_000,
                new VariableScope(), default);
            Check.Equal("MTA", mta.Value.AsText(), "mta 线程必须是 MTA");
            Check.Equal("MTA", mta.Apartment, "mta 结果要报告实际公寓");
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult sta = client.RunScript(
                "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();",
                Array.Empty<string>(), null, null, ScriptApartment.sta, 15_000,
                new VariableScope(), default);
            Check.Equal("STA", sta.Value.AsText(), "sta 线程必须是 STA");
            Check.Equal("STA", sta.Apartment, "sta 结果要报告实际公寓");
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult result = client.RunScript(
                "throw ActionErrors.NotFound(\"missing\");", Array.Empty<string>(), null, null,
                ScriptApartment.background, 15_000, new VariableScope(), default);
            Check.Equal(ActionErrorKind.notFound, result.Kind, "宿主协议应保留错误性质");
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult com = client.RunScript(
                "var app = Marshal.GetActiveObject(\"LTools.SelftestComProbe\"); return app;",
                Array.Empty<string>(), null, null, ScriptApartment.background, 15_000,
                new VariableScope(), default);
            Check.Equal(ActionErrorKind.notFound, com.Kind,
                "宿主也要重写 Marshal.GetActiveObject 并保留性质：" + com.Error);
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult result = client.RunScript(
                "return lt.Actions.CallSub(\"x\", null).Count;", Array.Empty<string>(), null, null,
                ScriptApartment.background, 10_000, new VariableScope(), default);
            Check.Contains(result.Error ?? "", "不支持 lt.Actions.CallSub", "普通权限模式要拒绝 lt.Actions.CallSub");
        }

        using (var client = ScriptHostClient.Start(
                   Guid.NewGuid().ToString("N"), services, default, deElevate: false))
        {
            CSharpRunResult result = client.RunScript(
                "while (true) { }", Array.Empty<string>(), null, null,
                ScriptApartment.background, 1_000, new VariableScope(), default);
            Check.True(result.TimedOut, "普通权限模式超时必须硬杀");
        }
    }

    private static void HostReuse()
    {
        var pool = new ScriptHostPool(deElevate: false, maxInstances: 2);
        try
        {
            const string counter =
                "class ReuseCounter { public static int N; public static event System.Action? E; }"
                + " return Environment.ProcessId + \":\" + (++ReuseCounter.N);";
            var services = new MemoryScriptServices(Path.GetTempPath());

            CSharpRunResult first = pool.Run(
                counter, Array.Empty<string>(), null, null, ScriptApartment.ui, 15_000,
                new VariableScope(), services, default);
            CSharpRunResult second = pool.Run(
                counter, Array.Empty<string>(), null, null, ScriptApartment.ui, 15_000,
                new VariableScope(), services, default);

            string firstText = first.Value.AsText();
            string secondText = second.Value.AsText();
            Check.True(first.Error == null && second.Error == null,
                $"宿主复用两次都应成功：{first.Error} / {second.Error}");
            Check.Equal(2, firstText.Split(':').Length, "脚本应返回 pid:计数");
            Check.Equal(firstText.Split(':')[0], secondText.Split(':')[0], "两次运行应复用同一宿主 PID");
            Check.Equal("1", firstText.Split(':').Last(), "首次静态计数器从 0 开始");
            Check.Equal("1", secondText.Split(':').Last(), "再次运行静态计数器仍从 0 开始");

            CSharpRunResult failed = pool.Run(
                "throw ActionErrors.NotFound(\"missing\");", Array.Empty<string>(), null, null,
                ScriptApartment.ui, 15_000, new VariableScope(), services, default);
            Check.Equal(ActionErrorKind.notFound, failed.Kind, "脚本抛错保留失败性质");
            CSharpRunResult afterError = pool.Run(
                "return 7;", Array.Empty<string>(), null, null, ScriptApartment.ui, 15_000,
                new VariableScope(), services, default);
            Check.Equal(7d, afterError.Value.AsNumber(), "抛错后下一个脚本仍正常");

            CSharpRunResult timedOut = pool.Run(
                "while (true) { }", Array.Empty<string>(), null, null, ScriptApartment.ui, 500,
                new VariableScope(), services, default);
            Check.True(timedOut.TimedOut, "复用池超时必须硬杀");
            CSharpRunResult afterTimeout = pool.Run(
                "return 8;", Array.Empty<string>(), null, null, ScriptApartment.ui, 15_000,
                new VariableScope(), services, default);
            Check.Equal(8d, afterTimeout.Value.AsNumber(), "超时丢弃后下一个脚本仍正常");
        }
        finally
        {
            pool.Shutdown();
        }
    }

    private static void UnitModes()
    {
        var unit = new CSharpScriptUnit();

        var inheritScope = new VariableScope();
        StepContext inherit = Context(inheritScope);
        unit.Execute(inherit, Args(
            ("code", "lt.Vars.SetText(\"a\", \"1\"); return 1;"),
            ("permission", "inherit")));
        Check.Equal("inherit", TextOf(inheritScope, "mode"), "inherit 模式");
        Check.Equal("1", TextOf(inheritScope, "a"), "inherit 写变量");
        Check.True(BoolOf(inheritScope, "ok"), "inherit 成功");

        // CI 的 runner 会话没有普通权限 Explorer，normal / ui 模式起不来脚本宿主。
        // 这是环境不满足，不是代码失败：跳过这两段，别让 build 门禁一直红着。
        if (!ShellToken.HasShellToken())
        {
            Console.WriteLine("  · 跳过 normal / ui 模式：当前会话没有普通权限 Explorer");
            return;
        }

        var normalScope = new VariableScope();
        StepContext normal = Context(normalScope);
        unit.Execute(normal, Args(
            ("code", "lt.Vars.SetText(\"b\", \"2\"); return 3;"),
            ("permission", "normal")));
        Check.Equal("normal", TextOf(normalScope, "mode"), "normal 模式");
        Check.Equal("2", TextOf(normalScope, "b"), "normal 写变量");
        Check.Equal(3d, normalScope.TryGet("value", out Value value) ? value.AsNumber() : -1,
            "normal 返回值");
        Check.True(BoolOf(normalScope, "ok"), "normal 成功");

        var uiScope = new VariableScope();
        StepContext ui = Context(uiScope);
        unit.Execute(ui, Args(
            ("code", "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();"),
            ("permission", "normal"),
            ("thread", "ui")));
        Check.Equal("STA", TextOf(uiScope, "value"), "normal + ui 是 STA");
        Check.Equal("ui", TextOf(uiScope, "mode"), "ui 模式");
        Check.Equal("STA", TextOf(uiScope, "apartment"), "ui 要输出实际公寓");

        var mtaScope = new VariableScope();
        StepContext mta = Context(mtaScope);
        unit.Execute(mta, Args(
            ("code", "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();"),
            ("permission", "normal"),
            ("thread", "mta")));
        Check.Equal("MTA", TextOf(mtaScope, "value"), "normal + mta 是 MTA");
        Check.Equal("MTA", TextOf(mtaScope, "apartment"), "mta 要输出实际公寓");
        Check.Equal("normal", TextOf(mtaScope, "mode"), "mta 仍记 normal 模式");

        var staScope = new VariableScope();
        StepContext sta = Context(staScope);
        unit.Execute(sta, Args(
            ("code", "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();"),
            ("permission", "normal"),
            ("thread", "sta")));
        Check.Equal("STA", TextOf(staScope, "value"), "normal + sta 是 STA");
        Check.Equal("STA", TextOf(staScope, "apartment"), "sta 要输出实际公寓");

        var badScope = new VariableScope();
        StepContext bad = Context(badScope);
        bool rejected = false;
        try
        {
            unit.Execute(bad, Args(
                ("code", "return 1;"),
                ("permission", "inherit"),
                ("thread", "ui")));
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
        {
            rejected = true;
        }

        Check.True(rejected, "inherit + ui 必须被拒绝");

        foreach (string apartment in new[] { "mta", "sta" })
        {
            bool inheritRejected = false;
            try
            {
                unit.Execute(Context(new VariableScope()), Args(
                    ("code", "return 1;"),
                    ("permission", "inherit"),
                    ("thread", apartment)));
            }
            catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
            {
                inheritRejected = true;
            }

            Check.True(inheritRejected, $"inherit + {apartment} 必须被拒绝，不能静默按 background 跑");
        }
    }

    private static void DotNetArguments()
    {
        List<string> args = DotNetScriptUnit.SplitArguments("--name \"hello world\" plain");
        Check.Equal(3, args.Count, "参数个数");
        Check.Equal("--name", args[0], "第一个参数");
        Check.Equal("hello world", args[1], "引号里的空格保留");
        Check.Equal("plain", args[2], "普通参数");
        Check.Equal(0, DotNetScriptUnit.SplitArguments("   ").Count, "空白 = 无参数");

        List<string> empty = DotNetScriptUnit.SplitArguments("\"\" a");
        Check.Equal(2, empty.Count, "空引号参数保留");
        Check.Equal("", empty[0], "空引号参数是空串");

        var listValues = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["arguments"] = Value.FromList(new[]
            {
                Value.FromText("--name"),
                Value.FromText("hello world"),
                Value.FromText(""),
                Value.FromText("quote\"x"),
                Value.FromText("反斜杠\\路径"),
                Value.FromText("中文"),
            }),
        };
        var listArgs = new StepArgs(listValues, new[] { "arguments" });
        List<string> list = DotNetScriptUnit.ArgumentsOf(listArgs);
        Check.Equal(6, list.Count, "列表参数每项一个");
        Check.Equal("hello world", list[1], "列表里的空格不被拆");
        Check.Equal("", list[2], "列表里的空串保留");
        Check.Equal("quote\"x", list[3], "列表里的引号原样");
        Check.Equal("反斜杠\\路径", list[4], "列表里的反斜杠原样");

        var textValues = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["arguments"] = Value.FromText("--name \"hello world\""),
        };
        List<string> text = DotNetScriptUnit.ArgumentsOf(
            new StepArgs(textValues, new[] { "arguments" }));
        Check.Equal(2, text.Count, "文本仍按命令行拆");
        Check.Equal(0, DotNetScriptUnit.ArgumentsOf(Args()).Count, "没填就是无参数");
    }

    private static void DotNetOutputs()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        bool threw = false;
        try
        {
            new DotNetScriptUnit().Execute(ctx, Args(
                ("code", "Console.WriteLine(\"x\");"),
                ("dotnet", "Z:/nope/dotnet.exe")));
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
        {
            threw = true;
        }

        Check.True(threw, "dotnet 不存在要报 precondition");
        Check.Contains(TextOf(scope, "error"), "dotnet", "失败先写 error 输出");
        Check.Equal("", TextOf(scope, "sourcePath"), "没创建源码时不输出失效路径");
    }

    private static void Formatting()
    {
        Check.True(CodeFormatting.TryFormat(CodeLanguage.csharp,
            "if(true){lt.Vars.Print(\"x\");}", out string cs, out string error), "C# 格式化成功：" + error);
        Check.Contains(cs, "if (true)", "C# 关键字与括号之间补空格");
        Check.Contains(cs, "\n    lt.Vars.Print", "C# 块内缩进");

        string fileApp = "#:property TargetFramework=net10.0-windows\nif(true){return 1;}";
        Check.True(CodeFormatting.TryFormat(CodeLanguage.csharpFile, fileApp, out string file, out error),
            "文件应用格式化成功：" + error);
        Check.True(file.StartsWith("#:property", StringComparison.Ordinal), "文件应用指令留在开头");

        Check.True(CodeFormatting.TryFormat(CodeLanguage.json,
            "{\"a\":1,\"b\":[2,3]}", out string json, out error), "JSON 格式化成功：" + error);
        Check.Contains(json, "\"a\": 1", "JSON 冒号后补空格");
        Check.Contains(json, "\n", "JSON 多行输出");

        Check.True(CodeFormatting.TryFormat(CodeLanguage.xaml,
            "<Window><Grid/></Window>", out string xml, out error), "XML 格式化成功：" + error);
        Check.Contains(xml, "\n    <Grid", "XML 子节点缩进");

        Check.False(CodeFormatting.TryFormat(CodeLanguage.json, "{bad", out _, out string bad),
            "坏 JSON 拒绝格式化");
        Check.Contains(bad, "JSON", "坏 JSON 给出说明");

        Check.False(CodeLanguages.CanFormat(CodeLanguage.python), "Python 不显示格式化按钮");
        Check.True(CodeLanguages.CanFormat(CodeLanguage.csharpFile), "C# 文件应用有格式化");
        Check.Equal(CodeLanguage.python, CodeCheck.LanguageOf(CodeCheckKind.python), "Python 语言映射");
        Check.Equal(CodeLanguage.csharpFile, CodeCheck.LanguageOf(CodeCheckKind.csharpFile),
            "文件应用语言映射");
    }

    private static void HighlightDefinitions()
    {
        var host = new System.Windows.Controls.Border();
        CodeLanguage[] languages =
        {
            CodeLanguage.markdown, CodeLanguage.csharp, CodeLanguage.csharpFile, CodeLanguage.ahk,
            CodeLanguage.python, CodeLanguage.powershell, CodeLanguage.xaml, CodeLanguage.json,
            CodeLanguage.html,
        };

        foreach (CodeLanguage language in languages)
        {
            var definition = CodeHighlighting.Create(host, language);
            Check.True(definition != null, $"{language} 有高亮定义");
            Check.True(definition!.MainRuleSet.Rules.Count + definition.MainRuleSet.Spans.Count > 0,
                $"{language} 高亮规则不为空");

            var document = new TextDocument("// c\n\"text\" 123\n/* x */ <a b=\"c\"/>");
            var highlighter = new DocumentHighlighter(document, definition);
            for (int line = 1; line <= document.LineCount; line++) highlighter.HighlightLine(line);
        }

        Check.True(CodeHighlighting.Create(host, CodeLanguage.text) == null, "纯文本不着色");
    }

    private static void DotNetCheck()
    {
        Check.Equal(CodeCheckKind.csharpFile, CodeCheck.KindOf("script.dotnet"),
            "script.dotnet 走文件应用检查");
        ScriptCheckResult result = CodeCheck.Run(
            CodeCheckKind.csharpFile,
            "#:property TargetFramework=net10.0-windows\n#:package Foo@1.2.3\nreturn 1;");
        Check.True(result.Ok, "#: 指令不应让 Roslyn 语法检查失败：" + result.Message);

        // 真正用到包里的类型时 Roslyn 没有那份引用，不能硬报「找不到命名空间」。
        ScriptCheckResult packaged = CodeCheck.Run(
            CodeCheckKind.csharpFile,
            "#:package Newtonsoft.Json@13.0.3\nusing Newtonsoft.Json;\nreturn JsonConvert.SerializeObject(1);");
        Check.True(packaged.Ok, "带 #:package 的文件应用不应被 Roslyn 误报：" + packaged.Message);
        Check.Contains(packaged.Message, "#:package", "说明为什么跳过检查");
    }

    private static void SubActionCall()
    {
        var program = new ActionProgram { Id = "selftest" };
        var sub = new SubActionDef { Id = "echo", Name = "echo" };
        sub.Variables.Add(new VariableDef { Key = "who", Direction = VariableDirection.input });
        sub.Variables.Add(new VariableDef { Key = "text", Direction = VariableDirection.output });
        var set = new Step { Unit = "flow.set" };
        set.In["name"] = StepArg.FromText("text");
        set.In["value"] = StepArg.FromText("hi ${who}");
        sub.Steps.Add(set);
        program.SubActions.Add(sub);

        var scope = new VariableScope();
        StepContext ctx = Context(scope, program);
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("code", "return lt.Actions.CallSub(\"echo\", new { who = \"LTools\" })[\"text\"].AsText();")));

        Check.Equal("hi LTools", TextOf(scope, "value"), "lt.Actions.CallSub 子动作输出");
        Check.True(BoolOf(scope, "ok"), "lt.Actions.CallSub 成功");
    }

    private static void UnitCall()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("code", "var r = lt.Actions.RunStep(\"data.number\", new { operation = \"ceil\", value = \"5.2\" }); " +
                     "return r[\"number\"].AsNumber();")));

        Check.Equal("6", TextOf(scope, "value"), "lt.Actions.RunStep 返回输出");
        Check.True(BoolOf(scope, "ok"), "lt.Actions.RunStep 成功");
        Check.True(!scope.TryGet("number", out _), "单元输出不污染调用方变量");

        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("code", "try { lt.Actions.RunStep(\"flow.set\", new { name = \"x\", value = \"y\" }); return \"没有拦住\"; }" +
                     " catch (Exception ex) { return ex.Message; }")));
        Check.Contains(TextOf(scope, "value"), "不能调用", "flow.* 被拒绝");

        bool threw = false;
        try
        {
            new CSharpScriptUnit().Execute(ctx, Args(
                ("permission", "inherit"),
                ("code", "var r = lt.Actions.RunStep(\"no.such.unit\"); return \"没有拦住\";")));
        }
        catch (ActionException)
        {
            threw = true;
        }

        Check.True(threw, "未知单元应让脚本失败");
    }

    private static void RunStepNullInputs()
    {
        var unit = new FakeUnit("test.defaulted", "默认值测试",
            inputs: new[] { new InputSpec("who", "谁", Default: Value.FromText("world")) },
            outputs: new[] { new OutputSpec("text", "文本", ValueKind.text) },
            run: (step, args) => step.SetOutput("text", Value.FromText(args.Text("who"))));

        var scope = new VariableScope();
        StepContext ctx = Context(scope, registry: TestRegistry.Create(unit));
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("code", """
                string a = lt.Actions.RunStep("test.defaulted", new { who = (string?)null })["text"].AsText();
                string b = lt.Actions.RunStep("test.defaulted", new { who = "" })["text"].AsText();
                string c = lt.Actions.RunStep("test.defaulted")["text"].AsText();
                return a + "|" + b + "|" + c;
                """)));

        Check.Equal("world||world", TextOf(scope, "value"),
            "null 与省略走单元默认值，空串仍是一次显式赋值");
        Check.True(BoolOf(scope, "ok"), "lt.Actions.RunStep 三态调用应成功");
    }

    private static StepContext Context(VariableScope scope, ActionProgram? program = null,
        StepRegistry? registry = null)
    {
        program ??= new ActionProgram { Id = "selftest" };
        var state = new ActionRunState(new ActionRunOptions(), program);
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mode"] = "mode",
            ["apartment"] = "apartment",
            ["ok"] = "ok",
            ["value"] = "value",
            ["text"] = "text",
            ["stdout"] = "stdout",
            ["stderr"] = "stderr",
            ["exit"] = "exit",
            ["error"] = "error",
            ["sourcePath"] = "sourcePath",
        };
        return new StepContext(new ActionEngine(registry), state, scope,
            new Step { Unit = "script.csharp" }, outputs,
            (key, value) =>
            {
                if (outputs.TryGetValue(key, out string? name)) scope.Set(name, value);
            });
    }

    private static StepArgs Args(params (string Key, string Value)[] pairs)
    {
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in pairs) values[key] = Value.FromText(value);
        return new StepArgs(values, values.Keys);
    }

    private static string TextOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) ? value.AsText() : "";

    private static bool BoolOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) && value.AsBool();

    private static void CompileErrors()
    {
        CSharpRunResult result = Run("int a = 1;\nint b = ;");
        Check.False(result.Error == null, "编译错误应返回失败");
        Check.Contains(result.Error, "第 2 行", "编译错误带用户代码行号");
    }

    private static void StopPoint()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CSharpRunResult result = Run("lt.Vars.CheckStop(); return 1;", cts.Token);
        Check.True(result.Cancelled, "lt.Vars.CheckStop 应把停止转成中止而不是失败");
    }

    private static void Timing()
    {
        ScriptCompiler.ResetCacheForTests();
        var watch = Stopwatch.StartNew();
        Run("return 42;");
        long cold = watch.ElapsedMilliseconds;
        watch.Restart();
        Run("return 42;");
        long warm = watch.ElapsedMilliseconds;
        watch.Restart();
        for (int i = 0; i < 100; i++) Run("return 42;");
        long hundred = watch.ElapsedMilliseconds;
        Check.Note($"C# 编译：冷 {cold} ms / 进程内缓存后 {warm} ms / 100 次 {hundred} ms");
    }
}
