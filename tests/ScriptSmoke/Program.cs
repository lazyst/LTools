using System.IO;
using System.Reflection;
using System.Security.Principal;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Features.Script;
using LTools.Features.Units.Script;
using LTools.Views;

namespace ScriptSmoke;

/// <summary>
/// C# 脚本增强的端到端冒烟：真的起普通权限宿主、真的开 WPF 窗口、真的跑 dotnet 文件应用。
/// </summary>
internal static class Program
{
    private static int _failed;

    private static readonly string ResourceRoot = Path.Combine(
        Path.GetTempPath(), "ltools-script-smoke", Guid.NewGuid().ToString("N"));

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        if (args.Length > 0 && string.Equals(args[0], "window", StringComparison.OrdinalIgnoreCase))
        {
            Run("脚本动作窗口：打开 / 检查 / 保存", ScriptWindow);
            Console.WriteLine(_failed == 0 ? "全部通过" : $"{_failed} 项失败");
            return _failed == 0 ? 0 : 1;
        }

        if (IsElevated())
        {
            Run("普通权限：令牌 / 变量", NormalHost);
            Run("普通权限 + UI：WPF 窗口", NormalUiWindow);
            Run("普通权限：MTA / STA 公寓", NormalApartments);
        }
        else
        {
            Console.WriteLine("SKIP 普通权限宿主（当前冒烟进程不是管理员，de-elevation 不可用）");
        }

        Run("script.action：继承权限（参数默认值）", ScriptActionInherit);
        if (IsElevated()) Run("script.action：普通权限（[ActionParameter] 能编译）", ScriptActionNormal);
        Run("script.dotnet：继承权限", DotNetInherit);
        Run("script.dotnet：列表参数 / 源码路径", DotNetListArguments);
        Run("inherit：lt.Actions.RunStep 调动作单元", UnitCall);
        Run("script.assembly：编译并加载", Assembly);
        Run("codeFile：Python 脚本读文件", PythonCodeFile);
        Run("codeFile：PowerShell 脚本读文件", PowerShellCodeFile);
        Run("codeFile：AutoHotkey 脚本读文件", AhkCodeFile);
        Run("codeFile：C# 程序集读文件", AssemblyCodeFile);
        Run("script.assembly：动作没有 files/ 时按需建出", AssemblyCreatesActionFiles);
        Run("动作链：assembly → csharp 加载 DLL", ChainAssemblyToCSharp);
        Run("动作链：assembly → dotnet 文件应用", ChainAssemblyToDotNet);
        Run("COM：附着已运行的 Word / Excel", ComAttach);
        if (IsElevated()) Run("script.dotnet：普通权限", DotNetNormal);
        else Console.WriteLine("SKIP script.dotnet：普通权限（当前冒烟进程不是管理员，de-elevation 不可用）");

        Console.WriteLine(_failed == 0 ? "全部通过" : $"{_failed} 项失败");
        return _failed == 0 ? 0 : 1;
    }

    private static void NormalHost()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "normal"),
            ("code",
                "var id = System.Security.Principal.WindowsIdentity.GetCurrent();"
                + " lt.Vars.SetText(\"who\", \"host\");"
                + " return new System.Security.Principal.WindowsPrincipal(id)"
                + "   .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);")));

        Check(TextOf(scope, "mode") == "normal", "mode=normal");
        Check(TextOf(scope, "who") == "host", "变量从宿主写回");
        Check(TextOf(scope, "value") == "false", "普通权限宿主不是管理员");
    }

    private static void NormalUiWindow()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "normal"),
            ("thread", "ui"),
            ("timeoutMs", "30000"),
            ("code",
                "var w = new System.Windows.Window { Width = 160, Height = 100, Title = \"script smoke\" };"
                + " w.Show();"
                + " w.Dispatcher.BeginInvoke(new System.Action(() => w.Close()),"
                + "   System.Windows.Threading.DispatcherPriority.Background);"
                + " return w.Dispatcher.CheckAccess() ? \"ui-ok\" : \"wrong-thread\";")));

        Check(TextOf(scope, "mode") == "ui", "mode=ui");
        Check(TextOf(scope, "value") == "ui-ok", "窗口在 UI 线程创建");
        Check(TextOf(scope, "apartment") == "STA", "ui 输出 STA");
        Check(BoolOf(scope, "ok"), "UI 脚本成功");
    }

    /// <summary>脚本动作继承权限：源码里的 [ActionParameter] + 默认值，一条调用尾巴。</summary>
    private static void ScriptActionInherit()
    {
        var scope = new VariableScope();
        new ScriptActionUnit().Execute(Context(scope), Args(
            ("permission", "inherit"),
            ("source",
                "string Main([ActionParameter(\"文本\")] string text = \"hi\", bool upper = true)"
                + " => upper ? text.ToUpperInvariant() : text;")));

        Check(TextOf(scope, "value") == "HI", "继承权限的脚本动作返回：" + TextOf(scope, "value"));
    }

    /// <summary>普通权限宿主也要能编译 [ActionParameter]：属性类型随宿主程序集一起提供。</summary>
    private static void ScriptActionNormal()
    {
        var scope = new VariableScope();
        new ScriptActionUnit().Execute(Context(scope), Args(
            ("permission", "normal"),
            ("timeoutMs", "30000"),
            ("source",
                "string Main([ActionParameter(\"文本\", MultiLine = true)] string text = \"hi\")"
                + " => text.ToUpperInvariant();")));

        Check(TextOf(scope, "value") == "HI", "普通权限的脚本动作返回：" + TextOf(scope, "value"));
        Check(TextOf(scope, "mode") == "normal", "普通权限模式");
    }
    private static void NormalApartments()
    {
        var mtaScope = new VariableScope();
        new CSharpScriptUnit().Execute(Context(mtaScope), Args(
            ("permission", "normal"),
            ("thread", "mta"),
            ("code", "return System.Threading.Thread.CurrentThread.GetApartmentState().ToString();")));
        Check(TextOf(mtaScope, "value") == "MTA", "mta 实际公寓：" + TextOf(mtaScope, "value"));
        Check(TextOf(mtaScope, "apartment") == "MTA", "mta 输出公寓");

        var staScope = new VariableScope();
        new CSharpScriptUnit().Execute(Context(staScope), Args(
            ("permission", "normal"),
            ("thread", "sta"),
            ("timeoutMs", "30000"),
            ("code",
                "var w = new System.Windows.Window { Width = 160, Height = 100, Title = \"sta smoke\" };"
                + " w.Show();"
                + " w.Dispatcher.BeginInvoke(new System.Action(() => w.Close()),"
                + "   System.Windows.Threading.DispatcherPriority.Background);"
                + " return System.Threading.Thread.CurrentThread.GetApartmentState().ToString()"
                + "   + \"/\" + (w.Dispatcher.CheckAccess() ? \"ui-ok\" : \"wrong-thread\");")));
        Check(TextOf(staScope, "value") == "STA/ui-ok", "sta 窗口：" + TextOf(staScope, "value"));
        Check(TextOf(staScope, "apartment") == "STA", "sta 输出公寓");
        Check(BoolOf(staScope, "ok"), "sta 脚本成功");
    }

    private static void DotNetInherit()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new DotNetScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("timeoutMs", "120000"),
            ("arguments", "world"),
            ("code", "Console.WriteLine(\"dotnet-ok \" + (args.Length > 0 ? args[0] : \"\"));")));

        Check(TextOf(scope, "stdout").Contains("dotnet-ok world", StringComparison.Ordinal),
            "inherit：dotnet 输出");
        Check(BoolOf(scope, "ok"), "inherit：退出码 0");
    }

    private static void DotNetNormal()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new DotNetScriptUnit().Execute(ctx, Args(
            ("permission", "normal"),
            ("timeoutMs", "120000"),
            ("arguments", "host"),
            ("code", "Console.WriteLine(\"dotnet-ok \" + (args.Length > 0 ? args[0] : \"\"));")));

        Check(TextOf(scope, "stdout").Contains("dotnet-ok host", StringComparison.Ordinal),
            "normal：dotnet 输出");
        Check(BoolOf(scope, "ok"), "normal：退出码 0");
    }

    private static void DotNetListArguments()
    {
        const string expected = "--name|hello world||quote\"x|反斜杠\\路径|中文";
        Value list = Value.FromList(new[]
        {
            Value.FromText("--name"),
            Value.FromText("hello world"),
            Value.FromText(""),
            Value.FromText("quote\"x"),
            Value.FromText("反斜杠\\路径"),
            Value.FromText("中文"),
        });

        RunListCase("inherit", list, expected);
        if (IsElevated()) RunListCase("normal", list, expected);
        else Console.WriteLine("SKIP script.dotnet 列表参数：普通权限（当前不是管理员）");
    }

    private static void RunListCase(string permission, Value list, string expected)
    {
        var scope = new VariableScope();
        new DotNetScriptUnit().Execute(Context(scope), ArgsValues(
            ("permission", Value.FromText(permission)),
            ("timeoutMs", Value.FromText("120000")),
            ("arguments", list),
            ("code", Value.FromText("Console.WriteLine(string.Join(\"|\", args));"))));

        Check(TextOf(scope, "stdout") == expected,
            $"{permission}：列表参数原样传入，实际「{TextOf(scope, "stdout")}」");
        Check(TextOf(scope, "sourcePath") == "", $"{permission}：成功不输出已删除源码");
        Check(TextOf(scope, "error") == "", $"{permission}：成功 error 为空");

        var badScope = new VariableScope();
        bool failed = false;
        try
        {
            new DotNetScriptUnit().Execute(Context(badScope), ArgsValues(
                ("permission", Value.FromText(permission)),
                ("timeoutMs", Value.FromText("120000")),
                ("code", Value.FromText("throw new System.Exception(\"boom\");"))));
        }
        catch (ActionException)
        {
            failed = true;
        }

        Check(failed, $"{permission}：失败要抛出");
        string source = TextOf(badScope, "sourcePath");
        Check(File.Exists(source), $"{permission}：失败保留源码");
        Check(TextOf(badScope, "error").Contains("boom", StringComparison.Ordinal),
            $"{permission}：失败 error 带消息");

        try
        {
            string? dir = Path.GetDirectoryName(source);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch
        {
            // dotnet 还占着 obj：留给系统临时目录清理。
        }
    }

    private static void UnitCall()
    {
        var scope = new VariableScope();
        StepContext ctx = Context(scope);
        new CSharpScriptUnit().Execute(ctx, Args(
            ("permission", "inherit"),
            ("timeoutMs", "30000"),
            ("code",
                "var r = lt.Actions.RunStep(\"data.calc\", new { operation = \"add\", a = 2, b = 3 });"
                + " lt.Vars.SetNumber(\"value\", r[\"number\"].AsNumber());"
                + " return r[\"text\"].AsText();")));

        Check(TextOf(scope, "value") == "5", "lt.Actions.RunStep 输出回写：" + TextOf(scope, "value"));
        Check(BoolOf(scope, "ok"), "lt.Actions.RunStep 脚本成功");
    }

    private static void Assembly()
    {
        var scope = new VariableScope();
        new AssemblyScriptUnit().Execute(Context(scope), Args(
            ("assemblyName", "LTools.Smoke.Assembly"),
            ("outputPath", "generated/smoke"),
            ("code",
                "namespace Smoke { public static class Api {"
                + " public static int Add(int a, int b) => a + b; } }")));

        string path = TextOf(scope, "path");
        Check(File.Exists(path), "DLL 已生成：" + path);
        Check(TextOf(scope, "name") == "LTools.Smoke.Assembly", "程序集名");
        Check(TextOf(scope, "types") == "Smoke.Api", "types：" + TextOf(scope, "types"));
        Check(!BoolOf(scope, "cached"), "首次生成不是缓存");

        var assembly = System.Reflection.Assembly.LoadFrom(path);
        object? value = assembly.GetType("Smoke.Api")?.GetMethod("Add")
            ?.Invoke(null, new object[] { 2, 3 });
        Check(value is 5, "生成的 DLL 能加载并调用");

        var again = new VariableScope();
        new AssemblyScriptUnit().Execute(Context(again), Args(
            ("assemblyName", "LTools.Smoke.Assembly"),
            ("outputPath", "generated/smoke"),
            ("code",
                "namespace Smoke { public static class Api {"
                + " public static int Add(int a, int b) => a + b; } }")));
        Check(BoolOf(again, "cached"), "第二次命中缓存");
    }

    /// <summary>文件版 Python 脚本：源码从 files/ 里的 .py 读，仍走 stdin 那条路。</summary>
    private static void PythonCodeFile()
    {
        string name = WriteScriptFile("run-python.py", "print('py-file-ok')\n");
        var scope = new VariableScope();
        new PythonScriptUnit().Execute(Context(scope),
            Args(("codeFile", name), ("workdir", ""), ("interpreter", ""), ("timeoutMs", "30000")));
        Check(TextOf(scope, "stdout").Contains("py-file-ok", StringComparison.Ordinal),
            "文件版 Python 脚本输出：" + TextOf(scope, "stdout"));
        Check(BoolOf(scope, "ok"), "文件版 Python 脚本成功");
    }

    /// <summary>文件版 PowerShell 脚本。</summary>
    private static void PowerShellCodeFile()
    {
        string name = WriteScriptFile("run-powershell.ps1", "Write-Output 'ps-file-ok'\n");
        var scope = new VariableScope();
        new PowerShellScriptUnit().Execute(Context(scope),
            Args(("codeFile", name), ("workdir", ""), ("timeoutMs", "30000")));
        Check(TextOf(scope, "stdout").Contains("ps-file-ok", StringComparison.Ordinal),
            "文件版 PowerShell 脚本输出：" + TextOf(scope, "stdout"));
        Check(BoolOf(scope, "ok"), "文件版 PowerShell 脚本成功");
    }

    /// <summary>文件版 AutoHotkey 脚本。</summary>
    private static void AhkCodeFile()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, @"runtime\autohotkey\AutoHotkey64.exe")))
        {
            Console.WriteLine("SKIP codeFile：AutoHotkey（没有 runtime\\autohotkey，先跑 tools\\fetch-autohotkey.ps1）");
            return;
        }

        string name = WriteScriptFile("run-ahk.ahk", "LT_Print(\"ahk-file-ok\")\n");
        var scope = new VariableScope();
        new AhkScriptUnit().Execute(Context(scope),
            Args(("codeFile", name), ("workdir", ""), ("timeoutMs", "30000")));
        Check(TextOf(scope, "stdout").Contains("ahk-file-ok", StringComparison.Ordinal),
            "文件版 AHK 脚本输出：" + TextOf(scope, "stdout"));
        Check(BoolOf(scope, "ok"), "文件版 AHK 脚本成功");
    }

    /// <summary>文件版 C# 程序集：代码从 .cs 读，编译产物照旧落 files/。</summary>
    private static void AssemblyCodeFile()
    {
        string name = WriteScriptFile("run-assembly.cs",
            "namespace FileSmoke { public static class Api { public static int Two() => 2; } }\n");
        var scope = new VariableScope();
        new AssemblyScriptUnit().Execute(Context(scope), Args(
            ("codeFile", name),
            ("assemblyName", "LTools.Smoke.FileAssembly"),
            ("outputPath", "generated/file")));
        Check(TextOf(scope, "types").Contains("FileSmoke.Api", StringComparison.Ordinal),
            "文件版程序集类型：" + TextOf(scope, "types"));
        Check(BoolOf(scope, "ok"), "文件版程序集成功：" + TextOf(scope, "error"));
        Check(File.Exists(TextOf(scope, "path")), "文件版程序集生成 DLL：" + TextOf(scope, "path"));
    }

    private static string WriteScriptFile(string name, string code)
    {
        Directory.CreateDirectory(ResourceRoot);
        File.WriteAllText(Path.Combine(ResourceRoot, name), code, new System.Text.UTF8Encoding(false));
        return name;
    }

    /// <summary>
    /// 动作还没有 <c>files/</c> 时，<c>script.assembly</c> 要按需建出来并把 DLL 放进去，
    /// 不能落到 <c>cache/assemblies</c>（否则导出 / 备份动作会漏掉产物）。
    /// </summary>
    private static void AssemblyCreatesActionFiles()
    {
        const string id = "01j0scriptsmokeassembly";
        string root = Path.Combine(Path.GetTempPath(), "ltools-script-smoke",
            Guid.NewGuid().ToString("N"));
        string anchor = Path.Combine(root, "LTools.json");
        string previous = ActionStore.Anchor;

        try
        {
            ActionStore.Anchor = anchor;

            var program = new ActionProgram { Id = id, Name = "按需建 files" };
            var build = new Step { Unit = "script.assembly" };
            build.In["assemblyName"] = StepArg.FromText("LTools.Smoke.EnsureFiles");
            build.In["code"] = StepArg.FromText(
                "namespace EnsureSmoke { public static class Api { public static int One() => 1; } }");
            build.Out["path"] = "dll";
            program.Steps.Add(build);

            ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions());
            Check(result.Ok, "动作没有 files/ 也能编译：" + result.Error);

            string dll = TextOf(result, "dll");
            string files = ActionStore.FilesDir(anchor, id);
            Check(dll.StartsWith(files + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "DLL 落到动作 files/：" + dll);
            Check(File.Exists(dll), "DLL 已生成");
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>两步动作链：第一步生成 DLL，第二步从变量拿路径加载并调用。</summary>
    private static void ChainAssemblyToCSharp()
    {
        var program = new ActionProgram { Id = "smoke-chain-csharp" };

        var build = new Step { Unit = "script.assembly" };
        build.In["assemblyName"] = StepArg.FromText("LTools.Smoke.ChainCSharp");
        build.In["outputPath"] = StepArg.FromText("generated/chain-csharp");
        build.In["code"] = StepArg.FromText(
            "namespace ChainSmoke { public static class Api {"
            + " public static int Add(int a, int b) => a + b; } }");
        build.Out["path"] = "dll";

        var call = new Step { Unit = "script.csharp" };
        call.In["permission"] = StepArg.FromText("inherit");
        call.In["timeoutMs"] = StepArg.FromText("30000");
        call.In["code"] = StepArg.FromText(
            "var asm = System.Reflection.Assembly.LoadFrom(lt.Vars.Text(\"dll\"));"
            + " var method = asm.GetType(\"ChainSmoke.Api\").GetMethod(\"Add\");"
            + " return (int)method.Invoke(null, new object[] { 2, 3 });");
        call.Out["value"] = "sum";

        program.Steps.Add(build);
        program.Steps.Add(call);

        ActionRunResult result = RunChain(program);
        Check(result.Ok, "assembly → csharp 链成功：" + result.Error);
        Check(TextOf(result, "sum") == "5", "下一步加载并调用：sum=" + TextOf(result, "sum"));
    }

    /// <summary>两步动作链：DLL 路径作为列表参数交给 dotnet 文件应用，由它加载并调用。</summary>
    private static void ChainAssemblyToDotNet()
    {
        var program = new ActionProgram { Id = "smoke-chain-dotnet" };

        var build = new Step { Unit = "script.assembly" };
        build.In["assemblyName"] = StepArg.FromText("LTools.Smoke.ChainDotNet");
        build.In["outputPath"] = StepArg.FromText("generated/chain-dotnet");
        build.In["code"] = StepArg.FromText(
            "namespace ChainSmoke { public static class Api {"
            + " public static int Add(int a, int b) => a + b; } }");
        build.Out["path"] = "dll";

        var run = new Step { Unit = "script.dotnet" };
        run.In["permission"] = StepArg.FromText("inherit");
        run.In["timeoutMs"] = StepArg.FromText("180000");
        run.In["arguments"] = StepArg.FromVar("dll");
        run.In["code"] = StepArg.FromText(
            "var asm = System.Reflection.Assembly.LoadFrom(args[0]);"
            + " var method = asm.GetType(\"ChainSmoke.Api\").GetMethod(\"Add\");"
            + " Console.WriteLine(((int)method.Invoke(null, new object[] { 2, 3 })).ToString());");
        run.Out["stdout"] = "out";

        program.Steps.Add(build);
        program.Steps.Add(run);

        ActionRunResult result = RunChain(program);
        Check(result.Ok, "assembly → dotnet 链成功：" + result.Error);
        string output = TextOf(result, "out");
        string last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault()?.Trim() ?? "";
        Check(last == "5", "文件应用加载并调用：末行=" + last);
    }

    /// <summary>
    /// 真 COM 附着：本机装了 Word / Excel 才跑。先起一个隐藏实例（它会注册进 ROT），
    /// 再用脚本里的 <c>Marshal.GetActiveObject</c> 附着并读版本；没装按「跳过」处理。
    /// </summary>
    private static void ComAttach()
    {
        string? progId = new[] { "Word.Application", "Excel.Application" }
            .FirstOrDefault(id => Type.GetTypeFromProgID(id) != null);
        if (progId == null)
        {
            Console.WriteLine("SKIP COM：本机没装 Word / Excel");
            return;
        }

        object app;
        try
        {
            app = Activator.CreateInstance(Type.GetTypeFromProgID(progId)!)
                  ?? throw new InvalidOperationException("COM 激活返回空");
        }
        catch (Exception ex)
        {
            Console.WriteLine("SKIP COM：" + progId + " 起不来：" + ex.Message);
            return;
        }

        try
        {
            try { app.GetType().InvokeMember("Visible", BindingFlags.SetProperty, null, app, new object[] { false }); }
            catch { /* 有的版本不允许隐藏，不影响附着 */ }

            var scope = new VariableScope();
            new CSharpScriptUnit().Execute(Context(scope), Args(
                ("permission", "inherit"),
                ("timeoutMs", "30000"),
                ("code", "dynamic active = Marshal.GetActiveObject(\"" + progId + "\"); return active.Version;")));

            Check(BoolOf(scope, "ok"), "COM 附着脚本成功：" + TextOf(scope, "value"));
            Check(!string.IsNullOrWhiteSpace(TextOf(scope, "value")), "取到 " + progId + " 版本");
        }
        finally
        {
            try { app.GetType().InvokeMember("Quit", BindingFlags.InvokeMethod, null, app, null); }
            catch { /* 关不掉交给系统 */ }
            if (app is IDisposable disposable) disposable.Dispose();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private static ActionRunResult RunChain(ActionProgram program) =>
        new ActionEngine().Run(program, new ActionRunOptions { ResourceRoot = ResourceRoot });

    private static string TextOf(ActionRunResult result, string key) =>
        result.Variables.TryGetValue(key, out Value? value) && value != null ? value.AsText() : "";

    private static StepContext Context(VariableScope scope)
    {
        var program = new ActionProgram { Id = "script-smoke" };
        var state = new ActionRunState(
            new ActionRunOptions { ResourceRoot = ResourceRoot }, program);
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["value"] = "value",
            ["stdout"] = "stdout",
            ["stderr"] = "stderr",
            ["exit"] = "exit",
            ["ok"] = "ok",
            ["mode"] = "mode",
            ["apartment"] = "apartment",
            ["path"] = "path",
            ["name"] = "name",
            ["types"] = "types",
            ["cached"] = "cached",
            ["error"] = "error",
            ["sourcePath"] = "sourcePath",
        };
        return new StepContext(new ActionEngine(), state, scope, new Step { Unit = "smoke" },
            outputs, (key, value) =>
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

    private static StepArgs ArgsValues(params (string Key, Value Value)[] pairs)
    {
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, Value value) in pairs) values[key] = value;
        return new StepArgs(values, values.Keys);
    }

    private static string TextOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) ? value.AsText() : "";

    private static bool BoolOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) && value.AsBool();

    /// <summary>
    /// 脚本动作窗口：真开窗 → 起始模板可检查 → 改标题保存。
    /// 走独立 STA 线程（冒烟进程本身是 MTA），关闭后退出应用。
    /// </summary>
    private static void ScriptWindow()
    {
        Exception? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml"),
                });

                var dto = new ActionDto { Id = "smoke-script-window", Name = "冒烟脚本" };
                ActionProgram program = ScriptActionDocument.NewProgram("冒烟脚本");
                dto.Program = program;
                var window = new ScriptActionWindow(dto, program, ResourceRoot);
                window.Show();

                string source = ScriptActionDocument.SourceOf(program, ResourceRoot);
                Check(source.Contains("lt.Selection.GetText", StringComparison.Ordinal), "起始模板应读取选区");

                // 检查按钮：合法模板不应有 error（问题页为空）。
                var check = (System.Windows.Controls.Button)window.FindName("CheckButton")!;
                check.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var problems = (System.Windows.Controls.ListView)window.FindName("ProblemsList")!;
                Check(problems.Items.Count == 0, "合法模板检查后问题页应为空（实际 " + problems.Items.Count + "）");

                // 写错 lt 成员：检查要带 line/column，双击问题行跳到那一行。
                var editor = (LTools.Views.Controls.SyntaxEditor)window.FindName("Editor")!;
                string saved = editor.Text;
                editor.Text = """
                    string Main()
                    {
                        return lt.Seleciton.GetText();
                    }
                    """;
                check.RaiseEvent(new System.Windows.RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(problems.Items.Count > 0, "未知 lt 成员应报问题");
                if (problems.Items.Count > 0)
                {
                    var issue = (LTools.Features.Script.CSharpDiagnostic)problems.Items[0]!;
                    Check(issue.Line == 3 && issue.Column > 0, "问题应带行列（实际 " + issue.Line + ":" + issue.Column + "）");
                    problems.SelectedItem = issue;
                    var jump = typeof(ScriptActionWindow).GetMethod("Problems_DoubleClick",
                        BindingFlags.Instance | BindingFlags.NonPublic)!;
                    jump.Invoke(window, new object?[] { window, null });
                    int line = (editor.Text ?? "")[..Math.Clamp(editor.CaretIndex, 0, (editor.Text ?? "").Length)]
                        .Count(c => c == '\n') + 1;
                    Check(line == issue.Line, "双击问题应跳到第 " + issue.Line + " 行（实际 " + line + "）");
                }

                editor.Text = saved;
                check.RaiseEvent(new System.Windows.RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(problems.Items.Count == 0, "改回模板后问题应清零");

                var title = (System.Windows.Controls.TextBox)window.FindName("TitleBox")!;
                title.Text = "冒烟脚本（已改）";
                var save = (System.Windows.Controls.Button)window.FindName("SaveButton")!;
                save.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                Check(window.Result != null, "保存应带回 Result");
                Check(window.Result?.Name == "冒烟脚本（已改）", "标题应写回动作");
                Check(window.Result?.Program != null &&
                      ActionShapes.IsScript(window.Result.Program), "保存后仍是脚本动作");

                window.Close();

                // 面板右键「新建脚本动作」的完整链路：AddNewScript → 窗口 → 检查 → 运行 → 保存 → 进分组。
                RunPanelFlow();

                app.Shutdown();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });

        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }

    /// <summary>
    /// 面板新建脚本动作的完整链路：<c>PanelActionOps.AddNewScript</c> → 脚本窗口 → 检查 → 运行 → 保存 → 进分组。
    /// 用临时配置根（不碰用户数据），跑完删除动作与临时目录。
    /// </summary>
    private static void RunPanelFlow()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-script-panel", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ActionDto? saved = null;

        try
        {
            ConfigStore.Initialize(Path.Combine(root, "LTools.json"));
            PanelGroupDto group = PanelLibrary.NewGroup("冒烟分组");
            PanelLibrary.Current.Context.Common.Add(group);

            PanelActionOps.AddNewScript(null, group, dto => saved = dto);

            ScriptActionWindow? window = System.Windows.Application.Current.Windows
                .OfType<ScriptActionWindow>().LastOrDefault();
            Check(window != null, "AddNewScript 应打开脚本窗口");
            if (window == null) return;

            ((System.Windows.Controls.TextBox)window.FindName("TitleBox")!).Text = "冒烟面板脚本";
            var editor = (LTools.Views.Controls.SyntaxEditor)window.FindName("Editor")!;
            editor.Text = """
                string Main()
                {
                    var r = lt.Actions.RunStep("data.calc", new { operation = "add", a = 2, b = 3 });
                    return r["text"].AsText();
                }
                """;

            var check = (System.Windows.Controls.Button)window.FindName("CheckButton")!;
            check.RaiseEvent(new System.Windows.RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var problems = (System.Windows.Controls.ListView)window.FindName("ProblemsList")!;
            Check(problems.Items.Count == 0, "面板链路检查：0 诊断（实际 " + problems.Items.Count + "）");

            var run = (System.Windows.Controls.Button)window.FindName("RunButton")!;
            run.RaiseEvent(new System.Windows.RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            var status = (System.Windows.Controls.TextBlock)window.FindName("StatusText")!;
            var output = (System.Windows.Controls.TextBox)window.FindName("OutputBox")!;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(100),
            };
            timer.Tick += (_, _) =>
            {
                if (status.Text.StartsWith("运行完成", StringComparison.Ordinal) ||
                    status.Text.StartsWith("运行失败", StringComparison.Ordinal) ||
                    stopwatch.Elapsed > TimeSpan.FromSeconds(25))
                {
                    timer.Stop();
                    frame.Continue = false;
                }
            };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);

            Check(status.Text.StartsWith("运行完成", StringComparison.Ordinal),
                "面板链路运行完成：" + status.Text);
            Check(output.Text.Contains("返回值：5", StringComparison.Ordinal),
                "面板链路运行结果 5：" + output.Text.Replace(Environment.NewLine, " | "));

            var save = (System.Windows.Controls.Button)window.FindName("SaveButton")!;
            save.RaiseEvent(new System.Windows.RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            Check(saved != null, "AddNewScript 回调带回动作");
            Check(saved != null && group.Actions.Contains(saved.Id), "保存后磁贴进分组");
            Check(saved != null && ActionRegistry.FindById(saved.Id) != null, "保存后动作进动作库");
            Check(saved?.Program != null && ActionShapes.IsScript(saved.Program), "保存后仍是脚本动作");
        }
        finally
        {
            if (saved != null)
            {
                try { ActionWrites.Delete(saved.Id, out _); }
                catch { /* 测试清理失败不影响结论 */ }
            }

            try { Directory.Delete(root, recursive: true); }
            catch { /* 临时目录可能还被 WPF 文件句柄占用，留给系统清理 */ }
        }
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            Console.WriteLine("ok   " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + "：" + ex);
        }
    }

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failed++;
        Console.WriteLine("  · " + what);
    }

    private static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
