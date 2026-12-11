using System.Reflection;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features.Script;
using LTools.Features.Units.Script;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>script.assembly</c>：声明、类库编译契约、命名 / 输出目录、sidecar 缓存、加载与资产审计。
/// 只写临时目录；不碰用户动作与真实 <c>resources/</c>。
/// </summary>
internal static class AssemblySuite
{
    private const string Code =
        "namespace Demo { public static class Api { public static int Add(int a, int b) => a + b; } }";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("assembly", "script.assembly 声明 / 单元输出", Declaration));
        cases.Add(new("assembly", "编译 / 缓存 / 同名覆盖", BuildCache));
        cases.Add(new("assembly", "类库契约与引用", Contract));
        cases.Add(new("assembly", "输出目录与命名限制", Paths));
        cases.Add(new("assembly", "生成 DLL 可加载并调用", Load));
        cases.Add(new("assembly", "语法检查走同一契约", CheckSyntax));
        cases.Add(new("assembly", "草稿资产允许 DLL", DraftAsset));
    }

    private static void Declaration()
    {
        IStepUnit unit = StepRegistry.Default.Get("script.assembly");
        Check.Equal("script.assembly", unit.Spec.Key, "单元键");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "code" && !i.Required), "code 与 codeFile 二选一");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "codeFile" && i.Editor == InputEditor.file), "有 codeFile 文件参数");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "references"), "有 references");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "assemblyName"), "有 assemblyName");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "outputPath"), "有 outputPath");
        Check.True(unit.Spec.Inputs.Any(i => i.Key == "timeoutMs"), "有 timeoutMs");
        Check.False(unit.Spec.Inputs.Any(i => i.Key == "permission"), "编译不执行，不设 permission");
        foreach (string key in new[] { "path", "name", "types", "cached", "ok", "error" })
            Check.True(unit.Spec.Outputs.Any(o => o.Key == key), $"输出 {key}");

        InTemp(root =>
        {
            VariableScope scope = RunUnit(root, Code);
            Check.True(File.Exists(TextOf(scope, "path")), "单元写出 DLL 路径");
            Check.Equal("True", BoolText(scope, "ok"), "单元成功");
            Check.False(BoolOf(scope, "cached"), "首次不命中缓存");
            Check.Contains(TextOf(scope, "types"), "Demo.Api", "单元输出公开类型");
        });
    }

    private static void BuildCache()
    {
        InTemp(root =>
        {
            AssemblyBuildResult first = Build(root, Code);
            Check.True(first.Path.EndsWith(
                    Path.Combine("generated", "assemblies", first.Name + ".dll"),
                    StringComparison.OrdinalIgnoreCase),
                "默认输出到 files/generated/assemblies：" + first.Path);
            Check.True(first.Name.StartsWith("LTools.Generated.selftest.", StringComparison.Ordinal),
                "默认名带动作 Id：" + first.Name);
            Check.True(first.Types.Contains("Demo.Api"), "types 含 Demo.Api");
            Check.False(first.Cached, "首次生成不命中缓存");

            AssemblyBuildResult second = Build(root, Code);
            Check.True(second.Cached, "同代码第二次命中 sidecar");
            Check.Equal(first.Path, second.Path, "命中时仍是同一个 DLL");
            Check.True(second.Types.SequenceEqual(first.Types), "命中时类型列表来自 sidecar");

            const string changed =
                "namespace Demo { public static class Api2 { public static int Add(int a, int b) => a + b; } }";
            AssemblyBuildResult rebuilt = Build(root, changed);
            Check.False(rebuilt.Cached, "代码变化后重新编译");
            Check.True(rebuilt.Types.Contains("Demo.Api2"), "新类型进 types");
            Check.False(rebuilt.Types.Contains("Demo.Api"), "旧类型不再列出");
        });
    }

    private static void Contract()
    {
        InTemp(root =>
        {
            ActionException topLevel = Check.Throws<ActionException>(
                () => Build(root, "return 1;"), "顶层语句必须被拒绝");
            Check.Equal(ActionErrorKind.precondition, topLevel.Kind, "顶层语句是前置条件");
            Check.Contains(topLevel.Message, "顶层语句", "顶层语句提示要可读");

            ActionException package = Check.Throws<ActionException>(
                () => Build(root, "#:package Newtonsoft.Json\nnamespace X { public class A {} }"),
                "#:package 必须被拒绝");
            Check.Contains(package.Message, "script.dotnet", "#:package 指向 script.dotnet");

            ActionException load = Check.Throws<ActionException>(
                () => Build(root, "#load \"other.cs\"\nnamespace X { public class A {} }"),
                "#load 必须被拒绝");
            Check.Contains(load.Message, "#load", "#load 提示要可读");

            ActionException missing = Check.Throws<ActionException>(
                () => Build(root, "#r \"missing.dll\"\nnamespace X { public class A {} }"),
                "缺失引用必须被拒绝");
            Check.Contains(missing.Message, "引用不存在", "缺失引用提示路径");

            ActionException broken = Check.Throws<ActionException>(
                () => Build(root, "namespace X { public class A { void M() { int x = ; } } }"),
                "语法错误应失败");
            Check.Contains(broken.Message, "第 1 行", "编译错误带用户行号");

            AssemblyBuildResult dep = Build(root, Code, "Dep.Lib");
            string reference = Path.Combine("generated", "assemblies", "Dep.Lib.dll")
                .Replace('\\', '/');
            AssemblyBuildResult used = Build(root,
                $"#r \"{reference}\"\nnamespace Use {{ public static class Api {{ public static object Make() => typeof(Demo.Api).Name; }} }}");
            Check.True(used.Types.Contains("Use.Api"), "#r 引用本地 DLL 能编译");
        });
    }

    private static void Paths()
    {
        InTemp(root =>
        {
            AssemblyBuildResult custom = AssemblyCompiler.Build(
                Code, Array.Empty<string>(), root, "Smoke.Lib", "custom", "selftest", "/steps/0",
                root, 30_000, default);
            Check.Equal(Path.Combine(root, "custom", "Smoke.Lib.dll"), custom.Path,
                "显式 assemblyName / outputPath");

            AssemblyBuildResult files = AssemblyCompiler.Build(
                Code, Array.Empty<string>(), root, "Smoke.Lib", "files/custom", "selftest",
                "/steps/0", root, 30_000, default);
            Check.Equal(Path.Combine(root, "custom", "Smoke.Lib.dll"), files.Path,
                "files/ 前缀落到动作 files");

            ActionException outside = Check.Throws<ActionException>(
                () => AssemblyCompiler.Build(
                    Code, Array.Empty<string>(), root, "Smoke.Lib",
                    Path.Combine(Path.GetTempPath(), "ltools-outside-" + Guid.NewGuid().ToString("N")),
                    "selftest", "/steps/0", root, 30_000, default),
                "外部绝对目录必须被拒绝");
            Check.Equal(ActionErrorKind.precondition, outside.Kind, "外部目录是前置条件");

            Check.Throws<ActionException>(
                () => AssemblyCompiler.Build(
                    Code, Array.Empty<string>(), root, "Smoke.Lib", "x.dll", "selftest",
                    "/steps/0", root, 30_000, default),
                "outputPath 不能是 DLL 文件");

            Check.Throws<ActionException>(
                () => AssemblyCompiler.Build(
                    Code, Array.Empty<string>(), root, "Bad/Name", "custom", "selftest",
                    "/steps/0", root, 30_000, default),
                "assemblyName 不能带路径分隔符");

            Check.Throws<ActionException>(
                () => AssemblyCompiler.Build(
                    Code, Array.Empty<string>(), root, "Smoke.Lib", "../escape", "selftest",
                    "/steps/0", root, 30_000, default),
                "outputPath 不能越界");
        });
    }

    private static void Load()
    {
        InTemp(root =>
        {
            const string code =
                "namespace Demo { public static class Api { public static int Add(int a, int b) => a + b; } }";
            AssemblyBuildResult result = AssemblyCompiler.Build(
                code, Array.Empty<string>(), root, "Smoke.Load", "custom", "loadtest",
                "/steps/9", root, 30_000, default);

            Assembly assembly = Assembly.LoadFrom(result.Path);
            MethodInfo? method = assembly.GetType("Demo.Api")?.GetMethod("Add");
            Check.True(method != null, "生成的 DLL 能取到 Demo.Api.Add");
            object? value = method?.Invoke(null, new object[] { 2, 3 });
            Check.Equal(5, value is int number ? number : -1, "生成的方法能调用");
        });
    }

    private static void CheckSyntax()
    {
        InTemp(root =>
        {
            Check.True(AssemblyCompiler.Check(Code, null, root).Ok, "合法类库检查通过");

            CSharpCheckResult topLevel = AssemblyCompiler.Check("return 1;", null, root);
            Check.False(topLevel.Ok, "顶层语句检查失败");
            Check.Contains(topLevel.Message, "顶层语句", "检查提示与编译一致");

            CSharpCheckResult broken = AssemblyCompiler.Check(
                "namespace X { public class A { void M() { int x = ; } } }", null, root);
            Check.False(broken.Ok, "语法错误检查失败");
            Check.Contains(broken.Message, "第 1 行", "检查带用户行号");

            Check.Equal(CodeCheckKind.assembly, CodeCheck.KindOf("script.assembly"),
                "编辑器检查分流到 assembly");
            Check.Equal(CodeLanguage.csharp, CodeCheck.LanguageOf(CodeCheckKind.assembly),
                "assembly 复用 C# 高亮");

            ScriptCheckResult editor = CodeCheck.Run(
                CodeCheckKind.assembly, Code, new CodeCheckOptions(null, root));
            Check.True(editor.Ok, "CodeCheck 走同一套编译契约：" + editor.Message);
        });
    }

    private static void DraftAsset()
    {
        DraftMeta? draft = null;
        try
        {
            draft = DraftStore.Create("selftest dll");
            string path = DraftStore.WriteFile(draft.Id, "generated/assemblies/selftest.dll",
                new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
            Check.True(File.Exists(path), "草稿允许写 .dll");
            Check.Equal(32L * 1024 * 1024, DraftStore.MaxAssemblyBytes, "DLL 单文件上限 32 MB");

            IReadOnlyList<ActionIssue> issues = DraftStore.ValidateAssets(draft.Id);
            Check.False(issues.Any(i => i.Severity == IssueSeverity.error),
                "DLL 不应被资产校验当成错误");
            Check.True(issues.Any(i => i.Severity == IssueSeverity.warning
                                   && i.Message.Contains("可执行", StringComparison.Ordinal)),
                "DLL 应标可执行提示");
        }
        finally
        {
            if (draft != null) DraftStore.Delete(draft.Id, force: true);
        }
    }

    private static AssemblyBuildResult Build(
        string root, string code, string assemblyName = "")
    {
        return AssemblyCompiler.Build(
            code, Array.Empty<string>(), root, assemblyName, "", "selftest", "/steps/0",
            root, 30_000, default);
    }

    private static VariableScope RunUnit(string root, string code)
    {
        var scope = new VariableScope();
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["path"] = "path",
            ["name"] = "name",
            ["types"] = "types",
            ["cached"] = "cached",
            ["ok"] = "ok",
            ["error"] = "error",
        };
        var state = new ActionRunState(
            new ActionRunOptions { ResourceRoot = root },
            new ActionProgram { Id = "unit-selftest" });
        var context = new StepContext(new ActionEngine(), state, scope,
            new Step { Unit = "script.assembly" }, outputs,
            (key, value) =>
            {
                if (outputs.TryGetValue(key, out string? name)) scope.Set(name, value);
            });

        new AssemblyScriptUnit().Execute(context,
            new StepArgs(new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = Value.FromText(code),
            }, new[] { "code" }));

        return scope;
    }

    private static string TextOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) ? value.AsText() : "";

    private static string BoolText(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) && value.AsBool() ? "True" : "False";

    private static bool BoolOf(VariableScope scope, string key) =>
        scope.TryGet(key, out Value value) && value.AsBool();

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-assembly-selftest",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            body(root);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch
            {
                // 生成物可能仍被加载 / 占用：交给临时目录清理。
            }
        }
    }
}
