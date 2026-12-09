using System.IO;
using System.Reflection;
using System.Security.Principal;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features.Units.Script;

namespace ScriptSmoke;

/// <summary>
/// C# 脚本增强的端到端冒烟：真的起普通权限宿主、真的开 WPF 窗口、真的跑 dotnet 文件应用。
/// </summary>
internal static class Program
{
    private static int _failed;

    private static readonly string ResourceRoot = Path.Combine(
        Path.GetTempPath(), "ltools-script-smoke", Guid.NewGuid().ToString("N"));

    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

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
        Run("inherit：ctx.RunUnit 调动作单元", UnitCall);
        Run("script.assembly：编译并加载", Assembly);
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
                + " vars.SetText(\"who\", \"host\");"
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
                "var r = ctx.RunUnit(\"data.calc\", new { operation = \"add\", a = 2, b = 3 });"
                + " vars.SetNumber(\"value\", r[\"number\"].AsNumber());"
                + " return r[\"text\"].AsText();")));

        Check(TextOf(scope, "value") == "5", "ctx.RunUnit 输出回写：" + TextOf(scope, "value"));
        Check(BoolOf(scope, "ok"), "ctx.RunUnit 脚本成功");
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
            "var asm = System.Reflection.Assembly.LoadFrom(vars.Text(\"dll\"));"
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
