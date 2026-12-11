using System.Text;
using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 「窄改脚本文件化」的回归：四个脚本单元的 <c>codeFile</c>、AI <c>source</c> 写进 <c>sourceFile</c>、
/// 复制为文本时把文件内容内联。
/// </summary>
internal static class ScriptFileSuite
{
    private const string Group = "scriptFile";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new(Group, "codeFile：四个脚本单元的声明与校验", CodeFileSpecs));
        cases.Add(new(Group, "AI source：写进 sourceFile / 越界拒绝", SourceWritesFile));
        cases.Add(new(Group, "复制为文本：文件内容内联且可读回", CopyInlinesFiles));
    }

    /// <summary>Python / PowerShell / AHK / 程序集：codeFile 参数、缺失即 error、文件优先。</summary>
    private static void CodeFileSpecs()
    {
        (string Unit, string File, string Code)[] units =
        {
            ("script.python", "run.py", "print('ok')\n"),
            ("script.powershell", "run.ps1", "Write-Output 'ok'\n"),
            ("script.ahk", "run.ahk", "LT_Print(\"ok\")\n"),
            ("script.assembly", "run.cs", "namespace Smoke { public static class Api { } }\n"),
        };

        string root = TempDir("codefile");
        try
        {
            foreach ((string unitKey, string fileName, string code) in units)
            {
                UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
                InputSpec text = spec.Inputs.Single(input => input.Key == "code");
                Check.False(text.Required, $"{unitKey} 的「代码」不再单独必填（可与文件二选一）");

                InputSpec file = spec.Inputs.Single(input => input.Key == "codeFile");
                Check.Equal(InputEditor.file, file.Editor, $"{unitKey} 的代码文件是文件选择器");
                Check.False(file.Raw, $"{unitKey} 的代码文件路径要解析 ${{变量}}");

                var missing = Wrap(Step.Of(unitKey).WithText("codeFile", "missing-" + fileName));
                ActionValidationResult missingCheck = ActionValidator.Validate(missing, null, root, draftCheck: true);
                Check.True(missingCheck.Issues.Any(issue => issue.Severity == IssueSeverity.error
                                                            && issue.Key == "codeFile"
                                                            && issue.Message.Contains("不存在", StringComparison.Ordinal)),
                    $"{unitKey} 的代码文件缺失应报 error");

                File.WriteAllText(Path.Combine(root, fileName), code, new UTF8Encoding(false));

                var fromFile = Wrap(Step.Of(unitKey).WithText("codeFile", fileName));
                ActionValidationResult fileCheck = ActionValidator.Validate(fromFile, null, root, draftCheck: true);
                Check.False(fileCheck.Issues.Any(issue => issue.Severity == IssueSeverity.error),
                    $"{unitKey} 只给存在的代码文件应通过：" + Describe(fileCheck));

                var both = Wrap(Step.Of(unitKey)
                    .WithText("code", code)
                    .WithText("codeFile", fileName));
                ActionValidationResult bothCheck = ActionValidator.Validate(both, null, root, draftCheck: true);
                Check.True(bothCheck.Issues.Any(issue => issue.Severity == IssueSeverity.warning
                                                         && issue.Key == "codeFile"
                                                         && issue.Message.Contains("以文件为准", StringComparison.Ordinal)),
                    $"{unitKey} 两者都给应提示文件优先");

                var empty = Wrap(Step.Of(unitKey));
                ActionValidationResult emptyCheck = ActionValidator.Validate(empty, null, root, draftCheck: true);
                Check.True(emptyCheck.Issues.Any(issue => issue.Severity == IssueSeverity.error
                                                          && issue.Key == "code"
                                                          && issue.Message.Contains("其中一个", StringComparison.Ordinal)),
                    $"{unitKey} 两者都空应报 error");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    /// <summary>
    /// AI 写 <c>source</c>：草稿步骤本来用 <c>sourceFile</c> 时写进那个文件、保留引用、删掉内联源码；
    /// 越界路径按 <c>invalid_inputs</c> 拒绝。
    /// </summary>
    private static void SourceWritesFile()
    {
        string root = TempDir("sourcefile");
        string? draftId = null;
        using var staging = DraftStore.UseDirectoryForTests(root);
        try
        {
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate(
                "文件脚本", null, null, null, null, "script");
            draftId = (string?)created["draftId"];
            Check.True(!string.IsNullOrEmpty(draftId), "应建出脚本草稿");
            if (string.IsNullOrEmpty(draftId)) return;

            DraftStore.WriteFile(draftId, "main.csx",
                Encoding.UTF8.GetBytes("string Main() => \"old\";"));
            string revision = DraftStore.ComputeRevision(draftId)!;

            using var program = ProgramJson("main.csx");
            Dictionary<string, object?> seeded = AiToolHandlers.StagingWrite(draftId, program.RootElement, revision);
            revision = (string)seeded["revision"]!;

            const string source = "string Main() => \"new\";";
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(draftId, null, revision, source);
            Check.Equal("main.csx", written["sourceFile"] as string, "回执应带写入的 sourceFile");

            string afterRevision = (string)written["revision"]!;
            Check.NotEqual(revision, afterRevision, "写文件后 revision 应变");

            Step step = DraftStore.Read(draftId).Program!.Steps.Single();
            Check.Equal("main.csx", step.In.TryGetValue("sourceFile", out StepArg? file) ? file.Literal.AsText() : "",
                "sourceFile 引用要保留");
            Check.False(step.In.ContainsKey("source"), "内联 source 应删掉（文件优先）");
            Check.Equal(source, Encoding.UTF8.GetString(DraftStore.ReadFile(draftId, "main.csx")),
                "源码应写进那个文件");

            // files/ 的内容确实算进 revision：直接改文件，重算必须变。
            string before = DraftStore.ComputeRevision(draftId)!;
            File.WriteAllText(DraftStore.ResolveDraftFile(draftId, "main.csx", mustExist: true),
                "string Main() => \"tampered\";", new UTF8Encoding(false));
            Check.NotEqual(before, DraftStore.ComputeRevision(draftId), "files/ 内容变化要反映到 revision");
            Check.Equal(afterRevision, before, "写完后回执 revision 与重算一致");

            foreach (string escaped in new[] { "../escape.csx", "C:\\temp\\escape.csx", "/abs/escape.csx" })
            {
                using var bad = ProgramJson(escaped);
                string badRevision = (string)AiToolHandlers.StagingWrite(draftId, bad.RootElement, null)["revision"]!;
                AiToolException error = Check.Throws<AiToolException>(
                    () => AiToolHandlers.StagingWrite(draftId, null, badRevision, source),
                    $"越界路径应被拒：{escaped}");
                Check.Equal("invalid_inputs", error?.Code, "越界路径的错误码");
                Check.True(error != null && error.Message.Contains("files/", StringComparison.Ordinal),
                    "错误里要说清必须在草稿 files/ 内：" + error?.Message);
            }

            // 指向 files/ 之外的目录联接 / 符号链接：能建就断言，建不出来（权限）就只记提示。
            string link = Path.Combine(DraftStore.FilesDir(draftId), "linked.csx");
            string outside = Path.Combine(root, "outside.csx");
            File.WriteAllText(outside, "string Main() => \"outside\";");
            bool linked;
            try
            {
                File.CreateSymbolicLink(link, outside);
                linked = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                linked = false;
                Check.Note("跳过符号链接逃逸断言（当前环境建不了符号链接）：" + ex.Message);
            }

            if (linked)
            {
                using var escape = ProgramJson("linked.csx");
                string escapeRevision = (string)AiToolHandlers.StagingWrite(draftId, escape.RootElement, null)["revision"]!;
                Check.Throws<AiToolException>(
                    () => AiToolHandlers.StagingWrite(draftId, null, escapeRevision, source),
                    "指向 files/ 之外的链接应被拒");
            }
        }
        finally
        {
            if (draftId != null) DraftStore.Delete(draftId, force: true);
            Delete(root);
        }
    }

    /// <summary>复制为文本：引用文件的源码内联进那一行、文件参数去掉，且能读回。</summary>
    private static void CopyInlinesFiles()
    {
        string root = TempDir("steptext-inline");
        try
        {
            const string source = "string Main() => \"文件\";\n// 第二行\n";
            File.WriteAllText(Path.Combine(root, "main.csx"), source, new UTF8Encoding(false));

            var step = Step.Of("script.action")
                .WithText("sourceFile", "main.csx")
                .WithText("permission", "inherit");
            string text = StepText.Write(new[] { step },
                (unit, path) => unit == "script.action" && path == "main.csx"
                    ? File.ReadAllText(Path.Combine(root, "main.csx"))
                    : null,
                out int inlined);

            Check.Equal(1, inlined, "应内联一个文件");
            Check.Contains(text, "文件", "文本里要有文件内容");
            Check.NotContains(text, "sourceFile", "文本里不该再引用文件");
            Check.False(step.In.Count != 2, "写文本不能改动作（参数仍是原来的两个）");

            Check.True(StepText.TryParse(text, out List<Step> back, out string? error),
                "内联后的文本应能读回：" + error);
            if (back.Count == 1)
            {
                Check.Equal(source,
                    back[0].In.TryGetValue("source", out StepArg? inline) ? inline.Literal.AsText() : "",
                    "读回的源码应与文件内容一致（换行转义往返）");
                Check.False(back[0].In.ContainsKey("sourceFile"), "读回的是内联源码，不再带文件");
            }

            // 读不到就保留原路径，不阻断复制。
            string kept = StepText.Write(new[] { step }, (_, _) => null);
            Check.Contains(kept, "sourceFile=\"main.csx\"", "读不到文件时保留原路径");

            // ui.xaml 的 xamlFile 也走同一张表。
            var xaml = Step.Of("ui.xaml").WithText("xamlFile", "window.xaml");
            string xamlText = StepText.Write(new[] { xaml }, (_, path) => path == "window.xaml" ? "<Window />" : null);
            Check.Contains(xamlText, "<Window />", "XAML 文件内容应内联");
            Check.NotContains(xamlText, "xamlFile", "XAML 文件参数应去掉");
        }
        finally
        {
            Delete(root);
        }
    }

    private static ActionProgram Wrap(Step step)
    {
        var program = new ActionProgram { Name = "脚本文件化" };
        program.Steps.Add(step);
        return program;
    }

    /// <summary>一个只有脚本步骤的 program JSON（路径按真实字符串序列化，别手拼转义）。</summary>
    private static JsonDocument ProgramJson(string sourceFile) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            name = "脚本文件化",
            steps = new[]
            {
                new
                {
                    unit = "script.action",
                    @in = new Dictionary<string, object>
                    {
                        ["sourceFile"] = sourceFile,
                        ["permission"] = "inherit",
                        ["thread"] = "background",
                    },
                },
            },
        }));

    private static string Describe(ActionValidationResult result) =>
        string.Join(" / ", result.Issues.Select(issue => issue.Severity + ":" + issue.Key + ":" + issue.Message));

    private static string TempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-" + prefix + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Delete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 临时目录清不掉不影响断言 */ }
    }
}
