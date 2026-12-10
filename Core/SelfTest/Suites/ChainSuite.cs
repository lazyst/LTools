using System.IO.Compression;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Script;

namespace LTools.Core.SelfTest;

/// <summary>
/// 跨动作单元的组合：上一步的产物直接交给下一步用。
/// </summary>
/// <remarks>
/// <para>
/// 其它自测按单元边界拆，这里专门跑完整的 <see cref="ActionProgram"/>，覆盖：
/// <c>script.assembly → script.csharp</c> 的「生成 DLL → 下一步加载并调用」、
/// <c>script.python → flow.set</c> 的「脚本写变量 → 下一行读变量」，
/// 以及草稿 / 导出这两条会搬动 <c>files/</c> 的资产链路。
/// </para>
/// <para>
/// 需要真进程 / 真 COM 的组合放在 <c>tests/ScriptSmoke</c> 与 <c>tests/StashAdoptSmoke</c>，
/// 这里只跑纯逻辑能覆盖的部分。
/// </para>
/// </remarks>
internal static class ChainSuite
{
    private const string AssemblyCode =
        "namespace ChainDemo { public static class Api { public static int Add(int a, int b) => a + b; } }";

    /// <summary>code 里用 <c>lt.Vars.Text</c> 取上一步写进作用域的 DLL 路径。</summary>
    private const string LoadCode = """
        var asm = System.Reflection.Assembly.LoadFrom(lt.Vars.Text("dll"));
        var method = asm.GetType("ChainDemo.Api").GetMethod("Add");
        return (int)method.Invoke(null, new object[] { 2, 3 });
        """;

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("chain", "动作链：script.assembly → script.csharp 加载 DLL", AssemblyToCSharp));
        cases.Add(new("chain", "动作链：script.python 写变量 → flow.set 读", PythonToFlow));
        cases.Add(new("chain", "草稿：带生成 DLL 的程序过 staging_check", DraftWithDll));
        cases.Add(new("chain", ".ltact 导出：files/ 里的生成 DLL 一起打包", ExportDll));
        cases.Add(new("chain", ".ltact 导入：换新 Id / 名字并带走 files/", ImportRoundTrip));
    }

    /// <summary>两个步骤走完整引擎：第一步生成 DLL 并把 path 写进 <c>dll</c>，第二步加载并调用。</summary>
    private static void AssemblyToCSharp()
    {
        InTemp(root =>
        {
            var program = new ActionProgram { Id = "chain-assembly" };

            var build = new Step { Unit = "script.assembly" };
            build.In["code"] = StepArg.FromText(AssemblyCode);
            build.In["assemblyName"] = StepArg.FromText("LTools.Selftest.Chain");
            build.Out["path"] = "dll";

            var call = new Step { Unit = "script.csharp" };
            call.In["permission"] = StepArg.FromText("inherit");
            call.In["timeoutMs"] = StepArg.FromText("30000");
            call.In["code"] = StepArg.FromText(LoadCode);
            call.Out["value"] = "sum";

            program.Steps.Add(build);
            program.Steps.Add(call);

            ActionRunResult result = new ActionEngine().Run(program,
                new ActionRunOptions { ResourceRoot = root });

            Check.True(result.Ok, "assembly → csharp 链成功：" + result.Error);
            Check.Equal("5", TextOf(result, "sum"), "下一步加载 DLL 并调用方法");
            Check.True(File.Exists(TextOf(result, "dll")), "DLL 路径已交给下一步");
        });
    }

    /// <summary>Python 步骤通过 helper 写 <c>answer</c>，下一行 <c>flow.set</c> 用 <c>${answer}</c> 读回来。</summary>
    private static void PythonToFlow()
    {
        if (ScriptHost.ResolvePython() == null)
        {
            Check.Note("跳过 Python 链：这台机器没有 Python");
            return;
        }

        InTemp(root =>
        {
            const string code = """
                from ltools import vars as v
                v.set("answer", 40 + 2)
                v.flush()
                """;

            var program = new ActionProgram { Id = "chain-python" };

            var python = new Step { Unit = "script.python" };
            python.In["code"] = StepArg.FromText(code);
            python.In["timeoutMs"] = StepArg.FromText("60000");

            var copy = new Step { Unit = "flow.set" };
            copy.In["name"] = StepArg.FromText("copied");
            copy.In["value"] = StepArg.FromVar("answer");

            program.Steps.Add(python);
            program.Steps.Add(copy);

            ActionRunResult result = new ActionEngine().Run(program,
                new ActionRunOptions { ResourceRoot = root });

            Check.True(result.Ok, "python → flow.set 链成功：" + result.Error);
            Check.Equal("42", TextOf(result, "copied"), "下一行读到 Python 写的变量");
        });
    }

    /// <summary>
    /// 草稿里既有 <c>script.assembly</c> 步骤，也有它生成的 DLL 资产：
    /// <c>staging_check</c> 要能同时通过动作校验、脚本检查和资产审计。
    /// </summary>
    private static void DraftWithDll()
    {
        DraftMeta? draft = null;
        try
        {
            draft = DraftStore.Create("chain dll");
            string files = DraftStore.FilesDir(draft.Id);

            AssemblyBuildResult built = AssemblyCompiler.Build(
                AssemblyCode, Array.Empty<string>(), files, "LTools.Selftest.DraftDll",
                "", draft.Id, "/steps/0", files, 30_000, default);
            Check.True(File.Exists(built.Path), "DLL 写进草稿 files/");

            var program = new ActionProgram { Id = draft.Id, Name = "带 DLL 的草稿" };
            program.Variables.Add(new VariableDef { Key = "dll", Direction = VariableDirection.local });

            var build = new Step { Unit = "script.assembly" };
            build.In["code"] = StepArg.FromText(AssemblyCode);
            build.In["assemblyName"] = StepArg.FromText("LTools.Selftest.DraftDll");
            build.Out["path"] = "dll";

            var call = new Step { Unit = "script.csharp" };
            call.In["permission"] = StepArg.FromText("inherit");
            call.In["code"] = StepArg.FromText(LoadCode);
            call.Out["value"] = "sum";

            program.Steps.Add(build);
            program.Steps.Add(call);
            DraftStore.WriteProgram(draft.Id, program);

            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(draft.Id);
            Check.True(check.TryGetValue("ok", out object? ok) && ok is true,
                "staging_check 通过：" + string.Join("；", ErrorsOf(check)));

            IReadOnlyList<ActionIssue> assets = DraftStore.ValidateAssets(draft.Id);
            Check.False(assets.Any(i => i.Severity == IssueSeverity.error), "草稿里的 DLL 不是资产错误");
            Check.True(assets.Any(i => i.Severity == IssueSeverity.warning
                                   && i.Message.Contains("可执行", StringComparison.Ordinal)),
                "草稿资产会标「可执行」提示");
        }
        finally
        {
            if (draft != null) DraftStore.Delete(draft.Id, force: true);
        }
    }

    /// <summary>导出单动作（<c>.ltact</c>）：<c>files/</c> 里的生成 DLL 必须原样进包。</summary>
    private static void ExportDll()
    {
        InTemp(root =>
        {
            string anchor = Path.Combine(root, "configs", "LTools.json");
            const string id = "01j0chainselftestdll";
            var dto = new ActionDto { Id = id, Name = "带 DLL 的动作", Icon = "app" };
            ActionRegistry.Register(dto);

            try
            {
                ActionStore.SaveAll(anchor, new[] { dto });
                string files = ActionStore.FilesDir(anchor, id);
                Directory.CreateDirectory(Path.Combine(files, "generated", "assemblies"));
                File.WriteAllBytes(Path.Combine(files, "generated", "assemblies", "chain.dll"),
                    new byte[] { 0x4D, 0x5A, 1, 2, 3 });

                string dest = Path.Combine(root, "chain.ltact");
                BackupService.ExportActionAt(anchor, id, dest);
                Check.True(File.Exists(dest), "导出文件写出来了");

                using ZipArchive zip = ZipFile.OpenRead(dest);
                Check.True(zip.GetEntry("action.json") != null, "导出包含 action.json");
                Check.True(zip.GetEntry("files/generated/assemblies/chain.dll") != null,
                    "导出包含生成 DLL");

                ZipArchiveEntry? manifest = zip.GetEntry("manifest.json");
                Check.True(manifest != null, "导出包含 manifest.json");
                if (manifest != null)
                {
                    using var reader = new StreamReader(manifest.Open());
                    string text = reader.ReadToEnd();
                    Check.Contains(text, "ltools-action", "清单格式是单动作");
                }
            }
            finally
            {
                ActionRegistry.Remove(id);
            }
        });
    }

    /// <summary>导出 → 预检 → 换新 Id / 名字导入：files/ 必须跟着走，临时目录要清掉。</summary>
    private static void ImportRoundTrip()
    {
        InTemp(root =>
        {
            string anchor = Path.Combine(root, "configs", "LTools.json");
            const string sourceId = "01j0chainexportaction1";
            var program = new ActionProgram { Id = sourceId, Name = "原动作" };
            var dto = new ActionDto { Id = sourceId, Name = "原动作", Icon = "app", Program = program };
            ActionRegistry.Register(dto);

            try
            {
                ActionStore.SaveAll(anchor, new[] { dto });
                string files = ActionStore.FilesDir(anchor, sourceId);
                Directory.CreateDirectory(Path.Combine(files, "generated", "assemblies"));
                File.WriteAllBytes(Path.Combine(files, "generated", "assemblies", "chain.dll"),
                    new byte[] { 0x4D, 0x5A, 4, 5, 6 });

                string dest = Path.Combine(root, "chain-import.ltact");
                BackupService.ExportActionAt(anchor, sourceId, dest);

                BackupService.ActionImportPreview preview = BackupService.InspectAction(dest);
                try
                {
                    Check.Equal("原动作", preview.Name, "预检读到动作名");
                    Check.Equal(1, preview.FileCount, "预检数到素材");
                    Check.Equal(1, preview.ExecutableCount, "预检认出可执行文件");

                    const string importedId = "01j0chainimported000001";
                    ActionDto imported = BackupService.ImportActionAt(
                        anchor, preview, importedId, "导入的动作");
                    Check.Equal(importedId, imported.Id, "导入换新 Id");
                    Check.Equal("导入的动作", imported.Name, "导入用指定名");
                    Check.Equal(importedId, imported.Program?.Id ?? "", "动作体 Id 跟着换");
                    Check.True(File.Exists(Path.Combine(
                            ActionStore.FilesDir(anchor, importedId),
                            "generated", "assemblies", "chain.dll")),
                        "DLL 跟着导入");
                }
                finally
                {
                    BackupService.CleanupAction(preview);
                }

                Check.False(Directory.Exists(preview.StagingDir), "预检临时目录清掉了");

                string bad = Path.Combine(root, "bad.ltact");
                using (ZipArchive zip = ZipFile.Open(bad, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry entry = zip.CreateEntry("manifest.json");
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write("{\"format\":\"other\"}");
                }
                Check.Throws<InvalidDataException>(
                    () => BackupService.InspectAction(bad), "不是动作包的 zip 要拒绝");
            }
            finally
            {
                ActionRegistry.Remove(sourceId);
            }
        });
    }

    private static string TextOf(ActionRunResult result, string key) =>
        result.Variables.TryGetValue(key, out Value? value) && value != null ? value.AsText() : "";

    private static IEnumerable<string> ErrorsOf(Dictionary<string, object?> payload)
    {
        if (!payload.TryGetValue("issues", out object? raw) || raw is not IEnumerable<object> issues)
            yield break;

        foreach (object issue in issues)
        {
            if (issue is not Dictionary<string, object?> map) continue;
            if (!map.TryGetValue("severity", out object? severity)
                || !string.Equals(severity?.ToString(), "error", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return map.TryGetValue("message", out object? message) ? message?.ToString() ?? "" : "";
        }
    }

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-chain-selftest",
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
                // 生成的 DLL 可能仍被加载：交给临时目录清理。
            }
        }
    }
}
