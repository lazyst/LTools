using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Ai;

namespace LTools.Core.SelfTest;

/// <summary>
/// 从动作单元注册表生成的 JSON Schema：单元 / 参数 / 输出键都在里面；
/// <c>staging_check</c> 先按它校验原始 JSON，并用 RFC 6901 指针报位置。
/// </summary>
internal static class SchemaSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("schema", "从注册表生成：单元 / 参数 / 输出键都在 schema 里", GeneratedFromRegistry));
        cases.Add(new("schema", "按 schema 校验：未知单元 / 参数 / 输出 / 形状都报 JSON Pointer", Pointers));
        cases.Add(new("schema", "staging_check 先按 schema 校验并合并指针", StagingCheckUsesSchema));
        cases.Add(new("schema", "样张不会被 schema 误报", SampleHasNoSchemaErrors));
    }

    private static void GeneratedFromRegistry()
    {
        JsonObject schema = ActionSchema.Build();
        var defs = (JsonObject)schema["$defs"]!;
        var step = (JsonObject)defs["step"]!;
        var cases = (JsonArray)step["allOf"]!;

        Check.Equal(StepRegistry.Default.Units.Count, cases.Count, "每个注册单元一条 unit 规则");

        JsonObject unitCase = cases
            .Select(node => (JsonObject)node!)
            .First(node => Text(node["if"]?["properties"]?["unit"]?["const"]) == "app.processList");
        var then = (JsonObject)unitCase["then"]!;
        var properties = (JsonObject)then["properties"]!;
        var inKeys = (JsonObject)properties["in"]!["properties"]!;
        var outKeys = (JsonObject)properties["out"]!["properties"]!;

        Check.True(inKeys.ContainsKey("filter"), "app.processList 的 filter 参数在 schema 里");
        Check.True(inKeys.ContainsKey("sort"), "app.processList 的 sort 参数在 schema 里");
        Check.True(outKeys.ContainsKey("list"), "app.processList 的 list 输出在 schema 里");

        JsonObject runWait = cases
            .Select(node => (JsonObject)node!)
            .First(node => Text(node["if"]?["properties"]?["unit"]?["const"]) == "run.wait");
        var runOut = (JsonObject)runWait["then"]!["properties"]!["out"]!["properties"]!;
        Check.True(runOut.ContainsKey("outputs"), "run.wait 的 outputs 在 schema 里");

        string json = schema.ToJsonString();
        Check.Contains(json, "ui.xaml", "schema 用注册表里的单元键");
        Check.Contains(json, "script.csharp", "schema 用注册表里的单元键");
        Check.True(json.Contains("codeFile", StringComparison.Ordinal), "script.csharp 的 codeFile 在 schema 里");
        Check.True(json.Contains("xamlFile", StringComparison.Ordinal), "ui.xaml 的 xamlFile 在 schema 里");
        var parallelOut = (JsonObject)defs["parallelBranch"]!["properties"]!["out"]!;
        Check.Contains(parallelOut["description"]?.GetValue<string>() ?? "", "父变量",
            "并行分支 out 描述写明父变量 = 分支变量");

        // 动作级默认步骤选项也在 schema 顶层，步骤的四个选项允许 null（= 跟随动作）。
        JsonObject rootProperties = (JsonObject)schema["properties"]!;
        Check.True(rootProperties.ContainsKey("stepDefaults"), "schema 顶层有 stepDefaults");
        Check.True(rootProperties.ContainsKey("onRepeat"), "schema 顶层有 onRepeat");
        Check.Contains(rootProperties["onRepeat"]!.ToJsonString(), "notify", "onRepeat schema 含 notify");
        Check.Contains(rootProperties["onRepeat"]!.ToJsonString(), "action", "onRepeat schema 含 action");
        Check.True(rootProperties.ContainsKey("onRepeatAction"), "schema 顶层有 onRepeatAction");
        Check.True(rootProperties.ContainsKey("allowMultipleInstances"), "schema 顶层有 allowMultipleInstances");
        Check.Equal("boolean", rootProperties["allowMultipleInstances"]?["type"]?.GetValue<string>(),
            "allowMultipleInstances schema 类型是 boolean");
        IReadOnlyList<SchemaIssue> allowOk = ActionSchema.ValidateJson(
            """{ "name": "好", "allowMultipleInstances": true, "steps": [] }""");
        Check.False(allowOk.Any(), "合法的 allowMultipleInstances 不该有 schema 问题："
            + string.Join(" / ", allowOk.Select(i => i.Pointer + " " + i.Message)));
        IReadOnlyList<SchemaIssue> allowBad = ActionSchema.ValidateJson(
            """{ "name": "坏", "allowMultipleInstances": "yes", "steps": [] }""");
        Check.True(allowBad.Any(i => i.Pointer == "/allowMultipleInstances" && i.Severity == IssueSeverity.error),
            "allowMultipleInstances 非布尔报 schema error："
            + string.Join(" / ", allowBad.Select(i => i.Pointer + " " + i.Message)));
        IReadOnlyList<SchemaIssue> repeatBad = ActionSchema.ValidateJson(
            """{ "name": "坏", "onRepeat": "bogus", "steps": [] }""");
        Check.True(repeatBad.Any(i => i.Pointer == "/onRepeat" && i.Severity == IssueSeverity.error),
            "非法 onRepeat 报 schema error：" + string.Join(" / ", repeatBad.Select(i => i.Pointer + " " + i.Message)));
        IReadOnlyList<SchemaIssue> repeatOk = ActionSchema.ValidateJson(
            """{ "name": "好", "resident": true, "onRepeat": "action", "onRepeatAction": "a2", "steps": [] }""");
        Check.False(repeatOk.Any(i => i.Severity == IssueSeverity.error),
            "合法 onRepeat / onRepeatAction 不该报 schema error：" + string.Join(" / ", repeatOk.Select(i => i.Message)));
        var stepProperties = (JsonObject)step["properties"]!;
        foreach (string key in new[] { "onFail", "delayMs", "retry", "retryDelayMs" })
        {
            Check.True(stepProperties.ContainsKey(key), "步骤字段 " + key + " 在 schema 里");
            string typeText = stepProperties[key]!["type"]?.ToJsonString() ?? "";
            Check.Contains(typeText, "null", "步骤字段 " + key + " 允许 null（跟随动作）");
        }

        IReadOnlyList<SchemaIssue> draft = ActionSchema.ValidateJson(
            """{ "name": "默认", "stepDefaults": { "onFail": "continue", "delayMs": 10, "retry": 2, "retryDelayMs": 200 }, "steps": [ { "unit": "flow.set", "in": { "name": "v", "value": "1" } } ] }""");
        Check.False(draft.Any(i => i.Severity == IssueSeverity.error),
            "带动作级默认的 JSON 不该有 schema error：" + string.Join(" / ", draft.Select(i => i.Message)));
    }

    private static void Pointers()
    {
        const string json = """
            {
              "name": "指针",
              "steps": [
                { "unit": "no.such.unit" },
                { "unit": "flow.set", "in": { "nope": 1 }, "out": { "bogus": "v" } },
                { "unit": "ui.xaml", "xamlFile": "a.xaml", "out": { "closed": "ok" } }
              ]
            }
            """;

        IReadOnlyList<SchemaIssue> issues = ActionSchema.ValidateJson(json);
        Check.True(issues.Any(i => i.Pointer == "/steps/0/unit"), "未知单元报在 /steps/0/unit");
        Check.True(issues.Any(i => i.Pointer == "/steps/1/in/nope"), "未知参数报在 /steps/1/in/nope");
        Check.True(issues.Any(i => i.Pointer == "/steps/1/out/bogus"), "未知输出报在 /steps/1/out/bogus");
        // 未知参数 / 输出只按 warning：是拼错还是被选项收起，由 ActionValidator 定性；
        // schema 若报 error，会把语义上能跑的草稿判成不可运行。
        Check.Equal(IssueSeverity.warning,
            issues.First(i => i.Pointer == "/steps/1/in/nope").Severity, "未知参数是 warning");
        Check.Equal(IssueSeverity.warning,
            issues.First(i => i.Pointer == "/steps/1/out/bogus").Severity, "未知输出是 warning");
        Check.Equal(IssueSeverity.error,
            issues.First(i => i.Pointer == "/steps/0/unit").Severity, "未知单元仍是 error");
        Check.False(issues.Any(i => i.Pointer.StartsWith("/steps/2", StringComparison.Ordinal)),
            "合法步骤不该报 issue");

        // 参数键大小写不敏感（运行时 Step.In 是 OrdinalIgnoreCase）：别让 schema 把能跑的写法报成拼错。
        IReadOnlyList<SchemaIssue> tolerant = ActionSchema.ValidateJson(
            """{ "name": "大小写", "steps": [ { "unit": "app.process", "in": { "Operation": "count", "Name": "x" } } ] }""");
        Check.False(tolerant.Any(i => i.Pointer.StartsWith("/steps/0/in", StringComparison.Ordinal)),
            "参数键大小写不敏感：" + string.Join(" / ", tolerant.Select(i => i.Message)));

        IReadOnlyList<SchemaIssue> shape = ActionSchema.ValidateJson(
            """{ "name": "形状", "steps": { "0": { "unit": "flow.set" } } }""");
        Check.True(shape.Any(i => i.Pointer == "/steps" && i.Message.Contains("类型", StringComparison.Ordinal)),
            "steps 不是数组时报在 /steps");
    }

    private static void StagingCheckUsesSchema()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-schema-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        DraftMeta? meta = null;
        try
        {
            meta = DraftStore.Create("schema 校验");
            File.WriteAllText(DraftStore.ProgramPath(meta.Id), """
                {
                  "name": "schema 校验",
                  "steps": [
                    { "unit": "no.such.unit" },
                    { "unit": "flow.set", "in": { "nope": 1 }, "out": { "bogus": "v" } }
                  ]
                }
                """);

            var payload = AiToolHandlers.StagingCheck(meta.Id, detail: true);
            Check.Equal(false, (bool)payload["ok"]!, "有 error 时 ok=false");

            var schema = (Dictionary<string, object?>)payload["schema"]!;
            var schemaIssues = (List<object?>)schema["issues"]!;
            Check.True(schemaIssues.Any(row => (string?)((Dictionary<string, object?>)row!)["pointer"] == "/steps/0/unit"),
                "staging_check 的 schema 段带 JSON Pointer");
            Check.True(schemaIssues.Any(row => (string?)((Dictionary<string, object?>)row!)["pointer"] == "/steps/1/in/nope"),
                "staging_check 的 schema 段带参数指针");

            var merged = ((System.Collections.IEnumerable)payload["issues"]!)
                .OfType<Dictionary<string, object?>>().ToList();
            Check.True(merged.Any(row => (string?)row["path"] == "/steps/0"),
                "合并后的 issues 里有未知单元（同一处不重复报两遍）");
            Check.True(merged.Any(row => (string?)row["path"] == "/steps/1/in/nope"),
                "合并后的 issues 里有未知参数");

            // 反序列化都会失败的形状：schema 仍然先给出指针。
            File.WriteAllText(DraftStore.ProgramPath(meta.Id),
                """{ "name": "坏形状", "steps": { "0": { "unit": "flow.set" } } }""");
            var broken = AiToolHandlers.StagingCheck(meta.Id, detail: true);
            Check.True(broken["parseError"] != null, "坏形状仍带 parseError");
            var brokenSchema = (Dictionary<string, object?>)broken["schema"]!;
            var brokenIssues = (List<object?>)brokenSchema["issues"]!;
            Check.True(brokenIssues.Any(row => (string?)((Dictionary<string, object?>)row!)["pointer"] == "/steps"),
                "解析失败时也先报 /steps 的指针");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>真实样张（含动作内子动作与 ui.xaml）不该被结构 schema 判成非法。</summary>
    private static void SampleHasNoSchemaErrors()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到 docs/samples/图片打印助手/action.json，跳过 schema 样张校验");
            return;
        }

        IReadOnlyList<SchemaIssue> issues = ActionSchema.ValidateJson(File.ReadAllText(file));
        List<SchemaIssue> errors = issues.Where(issue => issue.Severity == IssueSeverity.error).ToList();
        Check.True(errors.Count == 0, "样张 schema 误报：" + string.Join("；",
            errors.Select(issue => $"{issue.Pointer} {issue.Message}")));
    }

    private static string? FindSample()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "docs", "samples", "图片打印助手", "action.json");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        return null;
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : "";
}
