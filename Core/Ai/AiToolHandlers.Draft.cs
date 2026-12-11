using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Script;
using LTools.Native;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 草稿 ============

    public static Dictionary<string, object?> StagingCreate(string title, string? description,
        string? copyFromActionId, string? kind = null, string? copyFromSubActionId = null,
        string? shape = null, JsonElement? program = null, string? source = null, string? stepsText = null,
        JsonElement? variables = null, bool check = false, string? requestId = null)
    {
        if (Recall("ltools_staging_create", null, requestId) is { } replay) return replay;

        bool subaction = string.Equals((kind ?? "").Trim(), "subaction", StringComparison.OrdinalIgnoreCase);
        if (!subaction && !string.IsNullOrWhiteSpace(kind) &&
            !string.Equals(kind.Trim(), "action", StringComparison.OrdinalIgnoreCase))
            throw new AiToolException("invalid_kind", "kind 只能是 action 或 subaction");

        bool script = string.Equals((shape ?? "").Trim(), "script", StringComparison.OrdinalIgnoreCase);
        if (!script && !string.IsNullOrWhiteSpace(shape) &&
            !string.Equals(shape.Trim(), "steps", StringComparison.OrdinalIgnoreCase))
            throw new AiToolException("invalid_shape", "shape 只能是 script 或 steps");
        if (script && subaction)
            throw new AiToolException("invalid_inputs", "公共子动作没有脚本形态：脚本动作是 kind=action 的一种");
        if (script && !string.IsNullOrWhiteSpace(copyFromActionId))
            throw new AiToolException("invalid_inputs",
                "shape=script 建的是空脚本草稿；要改已有脚本动作请先 copyFromActionId 再 staging_write(source)");

        if (!string.IsNullOrWhiteSpace(copyFromActionId) && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "copyFromActionId 与 copyFromSubActionId 只能给一个");
        if (subaction && !string.IsNullOrWhiteSpace(copyFromActionId))
            throw new AiToolException("invalid_inputs", "复制动作草稿请用 kind=action");
        if (!subaction && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "复制公共子动作请用 kind=subaction");

        int inputs = (program != null ? 1 : 0) + (source != null ? 1 : 0) + (stepsText != null ? 1 : 0);
        if (inputs > 1)
            throw new AiToolException("invalid_inputs", "program / source / stepsText 只能给一个");
        if (variables != null && stepsText == null)
            throw new AiToolException("invalid_inputs", "variables 只和 stepsText 一起用（program 里直接写变量）");

        // 新建普通动作草稿只碰文件，不必回 UI 线程；复制正式动作要读 ActionRegistry（WPF 名单），才走 AiUi。
        var meta = !subaction && string.IsNullOrWhiteSpace(copyFromActionId)
            ? DraftStore.Create(title, description, null, origin: "mcp")
            : AiUi.Run(() => subaction
                ? DraftStore.CreateSubAction(title, description, copyFromSubActionId, origin: "mcp")
                : DraftStore.Create(title, description, copyFromActionId, origin: "mcp"));

        if (script)
        {
            ActionProgram template = ScriptActionDocument.NewProgram(meta.Title ?? title);
            template.Id = "";
            DraftStore.WriteProgram(meta.Id, template);
        }

        ActionProgram? parsed = null;
        string revision = DraftStore.ComputeRevision(meta.Id) ?? "";
        string? sourceFile = null;
        if (inputs > 0)
        {
            (parsed, revision, _, sourceFile) = WriteDraftContent(meta.Id, program, source, stepsText, variables,
                expectedRevision: null);
        }

        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = meta.Id,
            ["title"] = meta.Title,
            ["kind"] = meta.Kind.ToString(),
            ["shape"] = (parsed != null ? ActionShapes.Of(parsed) : script ? ActionShape.script : ActionShape.steps)
                .ToString(),
            ["revision"] = revision,
            ["name"] = parsed?.Name,
            ["steps"] = parsed?.Steps.Count,
            ["baseActionId"] = meta.BaseActionId,
            ["baseSubActionId"] = meta.BaseSubActionId,
            ["plannedSubActionId"] = meta.Kind == DraftKind.subaction ? DraftStore.SubActionIdOf(meta) : null,
        };

        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        if (sourceFile != null) payload["sourceFile"] = sourceFile;
        bool checkedBlocked = false;
        if (check)
        {
            if (parsed == null && inputs == 0)
                throw new AiToolException("invalid_inputs", "check=true 要先给 program / source / stepsText");
            Dictionary<string, object?> nested = CompactCheck(StagingCheckFull(meta.Id, checkScripts: true), pipeline: false);
            payload["check"] = nested;
            checkedBlocked = nested["blocking"] is int blocked && blocked > 0;
        }

        payload["pipeline"] = !check
            ? inputs == 0 ? Pipeline("draft", "write") : Pipeline("written", "check")
            : checkedBlocked ? Pipeline("written", "patch") : Pipeline("checked", "save", "check");
        payload["hint"] = ShapeHint;

        Remember("ltools_staging_create", null, requestId, payload);
        return payload;
    }

    public static Dictionary<string, object?> StagingOpen(string draftId, string? sections = null,
        string? format = null)
    {
        var snapshot = DraftStore.Read(draftId);
        bool subaction = snapshot.Meta.Kind == DraftKind.subaction;

        string mode = (format ?? "json").Trim().ToLowerInvariant();
        if (mode is not ("json" or "text"))
            throw new AiToolException("invalid_inputs", "format 只能是 json 或 text");
        if (mode == "text")
        {
            if (snapshot.Program == null)
                throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法读成文本");
            return new Dictionary<string, object?>
            {
                ["draftId"] = snapshot.Meta.Id,
                ["revision"] = snapshot.Revision,
                ["kind"] = snapshot.Meta.Kind.ToString(),
                ["format"] = "text",
                ["text"] = ProgramText.Write(snapshot.Program),
            };
        }

        SubActionDef? def = subaction && snapshot.Program != null
            ? SubActionDraft.ToDef(snapshot.Program, DraftStore.SubActionIdOf(snapshot.Meta))
            : null;

        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = snapshot.Meta.Id,
            ["title"] = snapshot.Meta.Title,
            ["kind"] = snapshot.Meta.Kind.ToString(),
            ["status"] = snapshot.Meta.Status.ToString(),
            ["revision"] = snapshot.Revision,
            ["savedRevision"] = snapshot.Meta.SavedRevision,
            ["editVersion"] = snapshot.Meta.EditVersion,
            ["directory"] = snapshot.Directory,
            ["programPath"] = DraftStore.ProgramPath(snapshot.Meta.Id),
            ["filesDir"] = Path.GetFullPath(DraftStore.FilesDir(snapshot.Meta.Id)),
            ["resourceRoot"] = Path.GetFullPath(DraftStore.FilesDir(snapshot.Meta.Id)),
            ["baseActionId"] = snapshot.Meta.BaseActionId,
            ["baseSubActionId"] = snapshot.Meta.BaseSubActionId,
            ["plannedSubActionId"] = subaction ? DraftStore.SubActionIdOf(snapshot.Meta) : null,
            ["promotedActionId"] = snapshot.Meta.PromotedActionId,
            ["promotedSubActionId"] = snapshot.Meta.PromotedSubActionId,
            ["inputs"] = def == null ? null : SubActionDraft.InputKeys(def),
            ["outputs"] = def == null ? null : SubActionDraft.OutputKeys(def),
            ["summary"] = snapshot.Meta.Summary,
            ["files"] = snapshot.Files.Select(f => new Dictionary<string, object?>
            {
                ["name"] = f.Name,
                ["bytes"] = f.Bytes,
            }).ToList(),
            ["program"] = snapshot.Program,
            ["error"] = snapshot.Error,
        };

        if (!string.IsNullOrWhiteSpace(sections) && snapshot.Program != null)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string section in sections.Split(new[] { ',', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries))
                keep.Add(section.Trim());

            if (keep.Count > 0)
                payload["program"] = SliceProgram(snapshot.Program, keep);
        }

        return payload;
    }

    /// <summary>按 sections 只留程序的几块（steps / variables / files / name / description …）。</summary>
    private static System.Text.Json.Nodes.JsonNode SliceProgram(ActionProgram program, HashSet<string> keep)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            JsonSerializer.Serialize(program, DraftStore.Json))!.AsObject();
        var sliced = new System.Text.Json.Nodes.JsonObject();
        foreach (var pair in node)
            if (keep.Contains(pair.Key)) sliced[pair.Key] = pair.Value?.DeepClone();
        return sliced;
    }

    public static Dictionary<string, object?> StagingWrite(string draftId, JsonElement? program,
        string? expectedRevision, string? source = null, string? stepsText = null, JsonElement? variables = null,
        bool diff = false, string? requestId = null)
    {
        if (Recall("ltools_staging_write", draftId, requestId) is { } replay) return replay;

        int inputs = (program != null ? 1 : 0) + (source != null ? 1 : 0) + (stepsText != null ? 1 : 0);
        if (inputs > 1)
            throw new AiToolException("invalid_inputs", "program / source / stepsText 只能给一个");
        if (inputs == 0)
            throw new AiToolException("invalid_inputs", "staging_write 需要 program / source / stepsText");
        if (variables != null && stepsText == null)
            throw new AiToolException("invalid_inputs", "variables 只和 stepsText 一起用（program 里直接写变量）");

        ActionProgram? before = null;
        try { before = DraftStore.Read(draftId).Program; }
        catch (ActionException) { /* 草稿不存在交给 WriteProgram 报 */ }

        (ActionProgram parsed, string revision, List<string> warnings, string? sourceFile) = WriteDraftContent(
            draftId, program, source, stepsText, variables, expectedRevision);
        var meta = DraftStore.Find(draftId);
        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["kind"] = meta?.Kind.ToString(),
            ["shape"] = ActionShapes.Of(parsed).ToString(),
            ["revision"] = revision,
            ["name"] = parsed.Name,
            ["steps"] = parsed.Steps.Count,
            ["warnings"] = warnings,
        };
        if (sourceFile != null) payload["sourceFile"] = sourceFile;
        if (diff) payload["diff"] = ProgramDiff.Describe(before, parsed);
        payload["pipeline"] = Pipeline("written", "check");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_write", draftId, requestId, payload);
        return payload;
    }

    /// <summary>
    /// 把 program / source / stepsText 之一写进草稿工作副本，返回解析后的程序、revision、未知键与
    /// 写入的源码文件（<c>source</c> 写进 <c>sourceFile</c> 时是相对 <c>files/</c> 的路径）。
    /// create / write 共用；<paramref name="expectedRevision"/> 为 null 表示不校验。
    /// </summary>
    private static (ActionProgram Parsed, string Revision, List<string> Warnings, string? SourceFile)
        WriteDraftContent(string draftId, JsonElement? program, string? source, string? stepsText,
            JsonElement? variables, string? expectedRevision)
    {
        var snapshot = DraftStore.Read(draftId);
        ActionProgram parsed;
        var warnings = new List<string>();
        string? sourceFile = null;
        string? writePath = null;
        byte[]? sourceBytes = null;

        if (source != null)
        {
            ActionProgram script = snapshot.Program?.Clone() ?? new ActionProgram();
            if (script.Steps.Count > 0 && !ActionShapes.IsScript(script))
                throw new AiToolException("invalid_inputs",
                    "这份草稿不是脚本动作（有多个步骤）：脚本源码只能写进 shape=script 的草稿。" +
                    "要改成脚本动作，请新建 shape=script 草稿，或传完整 program JSON。");

            Step step = ActionShapes.ScriptStep(script) ?? new Step { Unit = ActionShapes.ScriptUnitKey };
            string referenced = SourceFileOf(step);
            if (referenced.Length > 0)
            {
                // 文件参数优先（与运行时一致）：源码写进那个文件，引用留着，内联源码删掉。
                sourceFile = referenced;
                writePath = DraftRelativeOf(draftId, referenced);
                sourceBytes = new UTF8Encoding(false).GetBytes(source);
            }
            else
            {
                step.In["source"] = StepArg.FromText(source);
                step.In.Remove("sourceFile");
            }

            if (!step.In.ContainsKey("permission")) step.In["permission"] = StepArg.FromText("inherit");
            if (!step.In.ContainsKey("thread")) step.In["thread"] = StepArg.FromText("background");
            if (!step.In.ContainsKey("timeoutMs")) step.In["timeoutMs"] = StepArg.FromNumber(60_000);
            script.Steps.Clear();
            script.Steps.Add(step);
            parsed = script;
        }
        else if (stepsText != null)
        {
            parsed = StepsTextProgram(snapshot, stepsText, variables);
        }
        else
        {
            parsed = ParseProgram(program!.Value);
            warnings = ProgramDiff.UnknownKeys(program.Value);
        }

        string revision;
        if (writePath != null && sourceBytes != null)
        {
            try
            {
                revision = DraftStore.WriteProgramAndFile(draftId, parsed, writePath, sourceBytes, expectedRevision);
            }
            catch (ActionException ex)
            {
                // 路径越界 / 文件类型 / 大小：都属于输入问题。写文件在写 program 之前，
                // 失败时 program.json 没动过，草稿仍是上一版。
                throw new AiToolException("invalid_inputs", "sourceFile 写不进草稿 files/：" + ex.Message);
            }
        }
        else
        {
            revision = DraftStore.WriteProgram(draftId, parsed, expectedRevision);
        }

        return (parsed, revision, warnings, sourceFile);
    }

    /// <summary>
    /// 脚本步骤里 <c>sourceFile</c> 的字面量路径；空 = 没有（内联），变量 / <c>${…}</c> = 写不进去。
    /// </summary>
    private static string SourceFileOf(Step step)
    {
        if (!step.In.TryGetValue("sourceFile", out StepArg? arg) || arg.IsEmpty) return "";
        if (arg.Kind != StepArgKind.literal)
            throw new AiToolException("invalid_inputs",
                "脚本步骤的 sourceFile 是变量：AI 写不进运行期才定的路径。请把 sourceFile 改成字面量相对路径" +
                "（相对草稿 files/），或删掉它用内联源码。");

        string file = arg.Literal.AsText().Trim();
        if (file.Length == 0) return "";
        if (file.Contains("${", StringComparison.Ordinal))
            throw new AiToolException("invalid_inputs",
                $"脚本步骤的 sourceFile 含变量（{file}）：AI 写不进运行期才定的路径。" +
                "请改成字面量相对路径（相对草稿 files/），或删掉它用内联源码。");
        return file;
    }

    /// <summary>
    /// <c>sourceFile</c> → 草稿 <c>files/</c> 下的相对路径：认 <c>files/</c> 前缀，越界 / 绝对路径直接拒。
    /// </summary>
    private static string DraftRelativeOf(string draftId, string raw)
    {
        string relative = raw.Replace('\\', '/').Trim();
        while (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
        if (relative.StartsWith("files/", StringComparison.OrdinalIgnoreCase)) relative = relative[6..];

        try
        {
            DraftStore.ResolveDraftFile(draftId, relative, mustExist: false);
        }
        catch (ActionException ex)
        {
            throw new AiToolException("invalid_inputs",
                $"sourceFile 必须是草稿 files/ 内的相对路径（不能是绝对路径 / 盘符 / .. / 链接逃逸）：" +
                $"{raw}（{ex.Message}）");
        }

        return relative;
    }

    /// <summary>
    /// <c>stepsText</c>：整份动作外壳（<see cref="ProgramText"/>）或只写 steps（<see cref="StepText"/>）。
    /// 只写 steps 时保留草稿现有变量；<paramref name="variables"/> 给了就整份换掉。
    /// </summary>
    private static ActionProgram StepsTextProgram(DraftSnapshot snapshot, string text, JsonElement? variables)
    {
        if (ProgramText.LooksLikeProgram(text))
        {
            if (variables != null)
                throw new AiToolException("invalid_inputs", "整份动作文本已含变量声明，不要再给 variables");
            if (!ProgramText.TryParse(text, out ActionProgram program, out string? error))
                throw new AiToolException("invalid_inputs", "stepsText 解析失败：" + error);
            return program;
        }

        if (!StepText.TryParse(text, out List<Step> steps, out string? stepsError))
            throw new AiToolException("invalid_inputs", "stepsText 解析失败：" + stepsError);

        ActionProgram baseProgram = snapshot.Program?.Clone() ?? new ActionProgram
        {
            Name = snapshot.Meta.Title ?? "",
        };
        baseProgram.Steps.Clear();
        baseProgram.Steps.AddRange(steps);
        if (variables != null)
        {
            baseProgram.Variables.Clear();
            baseProgram.Variables.AddRange(ParseVariables(variables.Value));
        }

        return baseProgram;
    }

    public static Dictionary<string, object?> StagingCheck(string draftId, bool checkScripts = true,
        string? sections = null)
    {
        Dictionary<string, object?> full = StagingCheckFull(draftId, checkScripts);
        return IsFullRequest(sections) ? full : CompactCheck(full, ParseCheckSections(sections));
    }

    /// <summary>完整的检查回执（旧形状）；对 agent 默认回 <see cref="CompactCheck"/>。</summary>
    private static Dictionary<string, object?> StagingCheckFull(string draftId, bool checkScripts)
    {
        var snapshot = DraftStore.Read(draftId);

        // 第一遍：按注册表生成的 JSON Schema 校验原始 program.json。类型 / 未知键 / 输出映射
        // 在反序列化之前就能给出 RFC 6901 指针。
        string programPath = DraftStore.ProgramPath(draftId);
        string? programJson = File.Exists(programPath) ? File.ReadAllText(programPath, Encoding.UTF8) : null;
        IReadOnlyList<SchemaIssue> schemaIssues = ActionSchema.ValidateJson(programJson);
        JsonNode? programNode = ParseProgramNode(programJson);

        // 第二遍：语义校验（必填 / 可见性 / 枚举 / 变量 / 子动作 / 脚本语法）。
        ActionValidationResult validation;
        List<ActionIssue> issues;
        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            validation = SubActionDraftRunner.Check(snapshot, checkScripts);
            issues = validation.Issues.ToList();
        }
        else
        {
            validation = ActionValidator.Validate(snapshot.Program, snapshot.Revision,
                DraftStore.FilesDir(draftId), draftCheck: true);
            issues = validation.Issues.Concat(DraftStore.ValidateAssets(draftId)).ToList();
            if (checkScripts && snapshot.Program != null)
                issues.AddRange(ScriptIssues(snapshot.Program, draftId));
        }

        // 合并：与 ActionValidator 同一处的问题不重复报；schema 的问题排在最前。
        var added = new List<ActionIssue>();
        foreach (SchemaIssue schemaIssue in schemaIssues)
        {
            // 「unit 不在枚举里」在 ActionValidator 里报在步骤路径上（key 为空），这里按同一处对齐。
            string path = schemaIssue.Pointer.EndsWith("/unit", StringComparison.Ordinal)
                ? schemaIssue.Pointer[..^5]
                : schemaIssue.Pointer;
            bool duplicate = issues.Any(issue =>
                string.Equals(issue.Path, path, StringComparison.Ordinal)
                && (issue.Key.Length == 0 || schemaIssue.Key.Length == 0
                    || string.Equals(issue.Key, schemaIssue.Key, StringComparison.OrdinalIgnoreCase)));
            if (duplicate) continue;

            added.Add(new ActionIssue(schemaIssue.Pointer, "schema", "", schemaIssue.Key,
                "schema：" + schemaIssue.Message, schemaIssue.Severity));
        }

        issues.InsertRange(0, added);

        var merged = new ActionValidationResult
        {
            Revision = validation.Revision,
            Issues = issues,
        };

        var payload = CheckPayload(merged, merged.Ok && snapshot.Program != null, snapshot.Error, programNode);
        payload["shape"] = ActionShapes.Of(snapshot.Program).ToString();
        (List<Dictionary<string, object?>> scriptErrors, List<string> contracts) =
            ScriptContract(snapshot, checkScripts);
        payload["errors"] = scriptErrors;
        payload["contracts"] = contracts;
        payload["ok"] = payload["ok"] is true &&
                        scriptErrors.All(error => error.TryGetValue("blocking", out object? blocking) && blocking is false);
        payload["schema"] = new Dictionary<string, object?>
        {
            ["checked"] = true,
            ["added"] = added.Count,
            ["issues"] = schemaIssues.Select(issue => (object?)new Dictionary<string, object?>
            {
                ["pointer"] = issue.Pointer,
                ["message"] = issue.Message,
                ["severity"] = issue.Severity.ToString(),
            }).ToList(),
        };
        payload["kind"] = snapshot.Meta.Kind.ToString();
        var unavailable = (List<string>)payload["checksUnavailable"]!;
        if (snapshot.Program == null) unavailable.Add("program");
        if (!checkScripts) unavailable.Add("scriptSyntax");
        if (snapshot.Meta.Kind == DraftKind.action)
        {
            // 静态校验不执行系统对话框 / 文件 IO —— 这些只有真跑能证明。
            unavailable.Add("runtimeBehavior");
        }

        if (snapshot.Meta.Kind == DraftKind.subaction && snapshot.Program != null)
        {
            SubActionDef def = SubActionDraft.ToDef(snapshot.Program, DraftStore.SubActionIdOf(snapshot.Meta));
            payload["inputs"] = SubActionDraft.InputKeys(def);
            payload["outputs"] = SubActionDraft.OutputKeys(def);
        }

        // 先写后补：把程序实际引用的单元压成精简卡，agent 不用再逐个 units_get。
        (List<Dictionary<string, object?>> specs, string specHash) = UsedSpecs(snapshot.Program);
        payload["usedSpecs"] = specs;
        payload["specHash"] = specHash;
        (ActionProgram? source, string sourceLabel) = SourceProgram(snapshot);
        payload["sourceDiff"] = source == null || snapshot.Program == null
            ? null
            : new Dictionary<string, object?>
            {
                ["against"] = sourceLabel,
                ["diff"] = ProgramDiff.Describe(source, snapshot.Program),
            };

        // 检查是「一次编译一批脚本」：收尾回收 + 交还工作集，回执返回时内存已经落回去。
        if (checkScripts) ScriptCompiler.TrimAfterWork();
        payload["checkToken"] = CheckTokenOf(snapshot.Revision);
        payload["pipeline"] = payload["ok"] is true && merged.Errors == 0
            ? Pipeline("checked", "save")
            : Pipeline("written", "patch");
        return payload;
    }

    /// <summary>回执里的 fix 用它按指针取真实值；解析失败就不给 fix，不影响检查本身。</summary>
    private static JsonNode? ParseProgramNode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// 默认的检查回执：只留下一步要用的数字与最多 5 条问题；<c>usedSpecs / schema / sourceDiff</c>
    /// 用 <c>sections</c> 按需追加。checkToken 绑当前 revision，save 用它证明「这一版检过」。
    /// </summary>
    private static Dictionary<string, object?> CompactCheck(Dictionary<string, object?> full,
        HashSet<string>? extra = null, bool pipeline = true)
    {
        bool allIssues = extra != null && extra.Contains("issues");
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = full["ok"],
            ["runnable"] = full["runnable"],
            ["blocking"] = full["blocking"],
            ["warning"] = full["warning"],
            ["revision"] = full["revision"],
            ["shape"] = full["shape"],
            ["checkToken"] = full["checkToken"],
            ["errors"] = Take(full["errors"], allIssues ? int.MaxValue : 5),
            ["issues"] = Take(full["issues"], allIssues ? int.MaxValue : 5),
        };
        if (pipeline && full.TryGetValue("pipeline", out object? pipelinePayload)) payload["pipeline"] = pipelinePayload;

        if (full.TryGetValue("parseError", out object? parseError) && parseError != null)
            payload["parseError"] = parseError;
        if (full["contracts"] is List<string> { Count: > 0 } contracts) payload["contracts"] = contracts;
        // runtimeBehavior 是动作草稿的固定缺口，默认不占字节；脚本语法等真正未查项照常回。
        if (full["checksUnavailable"] is List<string> { Count: > 0 } unavailable &&
            !(unavailable.Count == 1 && string.Equals(unavailable[0], "runtimeBehavior", StringComparison.Ordinal)))
            payload["checksUnavailable"] = unavailable;

        if (extra == null) return payload;
        if (extra.Contains("specs"))
        {
            payload["usedSpecs"] = full["usedSpecs"];
            payload["specHash"] = full["specHash"];
        }

        if (extra.Contains("schema")) payload["schema"] = full["schema"];
        if (extra.Contains("sourceDiff")) payload["sourceDiff"] = full["sourceDiff"];
        if (extra.Contains("checks")) payload["checksUnavailable"] = full["checksUnavailable"];
        if (extra.Contains("inputs"))
        {
            if (full.TryGetValue("inputs", out object? inputs)) payload["inputs"] = inputs;
            if (full.TryGetValue("outputs", out object? outputs)) payload["outputs"] = outputs;
        }

        return payload;
    }

    private static List<object?> Take(object? items, int limit) =>
        items is IEnumerable<Dictionary<string, object?>> rows
            ? rows.Take(limit).Select(row => (object?)row).ToList()
            : new List<object?>();

    /// <summary><c>sections=full|all</c> 回旧形状；其余是「core + 这些块」。</summary>
    private static bool IsFullRequest(string? sections)
    {
        if (string.IsNullOrWhiteSpace(sections)) return false;
        return sections.Split(new[] { ',', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Trim().Equals("full", StringComparison.OrdinalIgnoreCase)
                          || token.Trim().Equals("all", StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string>? ParseCheckSections(string? sections)
    {
        if (string.IsNullOrWhiteSpace(sections)) return null;
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in sections.Split(new[] { ',', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries))
            keep.Add(token.Trim());
        keep.Remove("full");
        keep.Remove("all");
        keep.Remove("compact");
        return keep.Count == 0 ? null : keep;
    }

    /// <summary>checkToken：绑定 revision；save 用它确认「这一版刚刚检过」。</summary>
    internal static string CheckTokenOf(string? revision)
    {
        if (string.IsNullOrWhiteSpace(revision)) return "";
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(revision));
        return "ck_" + Convert.ToHexString(hash)[..10].ToLowerInvariant();
    }

    /// <summary>程序里实际引用的单元（含 then / elif / else / body / branches 与动作内子动作）。</summary>
    private static (List<Dictionary<string, object?>> Specs, string Hash) UsedSpecs(ActionProgram? program)
    {
        var order = new List<string>();
        var used = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (program != null)
        {
            var steps = new List<Step>(program.Steps.SelectMany(step => step.SelfAndDescendants()));
            foreach (SubActionDef sub in program.SubActions)
                steps.AddRange(sub.Steps.SelectMany(step => step.SelfAndDescendants()));

            foreach (Step step in steps)
            {
                if (string.IsNullOrWhiteSpace(step.Unit)) continue;
                if (!used.TryGetValue(step.Unit, out HashSet<string>? inputs))
                {
                    inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    used[step.Unit] = inputs;
                    order.Add(step.Unit);
                }

                foreach (string key in step.In.Keys) inputs.Add(key);
            }
        }

        var specs = new List<Dictionary<string, object?>>();
        var canonical = new System.Text.StringBuilder();
        foreach (string key in order)
        {
            if (!StepRegistry.Default.TryGet(key, out var unit)) continue;
            HashSet<string> inputs = used[key];
            specs.Add(KnowledgePack.CompactCard(unit.Spec, inputs));
            canonical.Append(key).Append(':')
                .Append(string.Join(",", inputs.OrderBy(item => item, StringComparer.OrdinalIgnoreCase)))
                .Append(';');
        }

        string hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())))
            .ToLowerInvariant()[..12];
        return (specs, hash);
    }

    public static Dictionary<string, object?> StagingSave(string draftId, string expectedRevision,
        string? summary, string? checkToken = null, string? requestId = null)
    {
        if (Recall("ltools_staging_save", draftId, requestId) is { } replay) return replay;

        string? current = DraftStore.ComputeRevision(draftId);
        bool tokenChecked = false;
        if (!string.IsNullOrWhiteSpace(checkToken))
        {
            if (!string.Equals(checkToken.Trim(), CheckTokenOf(current), StringComparison.OrdinalIgnoreCase))
                throw new DraftConflictException(
                    "checkToken 与当前内容不一致：内容改过或还没检查，先重新 staging_check（或 create(check=true)）");
            tokenChecked = true;
        }
        else
        {
            // 没给 token 就自动检一次：保存版本必须是能过静态校验的那一版。
            Dictionary<string, object?> check = StagingCheck(draftId, checkScripts: true);
            int blocking = check["blocking"] is int count ? count : 0;
            if (check["ok"] is not true || blocking > 0)
            {
                string first = check["issues"] is List<object?> issues && issues.Count > 0
                    ? Serialize(issues[0] ?? "")
                    : "先 staging_check 看 errors / issues";
                throw new AiToolException("check_failed", $"保存前检查有 {blocking} 个 error：{first}");
            }
        }

        var meta = DraftStore.Save(draftId, expectedRevision, summary);
        // 回执只留读者要用的两项：版本号与保存后的 revision；draftId 与固定的 saved 状态由调用方已知。
        var payload = new Dictionary<string, object?>
        {
            ["savedRevision"] = meta.SavedRevision,
            ["editVersion"] = meta.EditVersion,
        };
        if (!tokenChecked) payload["checked"] = "auto";
        payload["pipeline"] = Pipeline("saved", "run");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_save", draftId, requestId, payload);
        return payload;
    }

    public static Dictionary<string, object?> StagingDelete(string draftId)
    {
        var meta = DraftStore.Find(draftId) ?? throw new AiToolException("not_found", $"草稿不存在：{draftId}");
        DraftStore.Delete(draftId);
        return new Dictionary<string, object?> { ["deleted"] = true, ["draftId"] = draftId };
    }

    /// <summary>试运行输入变量：JSON 对象「变量名 → 值」；不传 = 用声明里的默认值。</summary>
    private static IReadOnlyDictionary<string, Value>? ParseInputs(JsonElement? inputs)
    {
        if (inputs == null) return null;
        if (inputs is not { ValueKind: JsonValueKind.Object } obj)
            throw new AiToolException("invalid_inputs", "inputs 必须是 JSON 对象：{\"变量名\": 值}");

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in obj.EnumerateObject())
            values[property.Name] = JsonToValue(property.Value);
        return values;
    }

    /// <summary>
    /// 脚本类步骤的语法检查（不执行脚本）。字面量代码 / 草稿 files/ 里的脚本文件才查；
    /// 变量里拼出来的代码查不了，直接跳过。检查器缺失或解释器不存在按 error 报——运行时同样会失败。
    /// </summary>
    internal static IEnumerable<ActionIssue> ScriptIssues(ActionProgram program, string draftId)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (SubActionDef sub in program.SubActions)
            ProgramWalker.CollectSteps(sub.Steps, $"/subActions/{sub.Id}", sub.Name ?? "", 1, steps);

        string filesDir = DraftStore.FilesDir(draftId);
        foreach ((Step step, string path, string label, _) in steps)
        {
            if (step.Unit.Equals("script.action", StringComparison.OrdinalIgnoreCase))
            {
                foreach (ActionIssue issue in CheckScriptAction(step, path, label, filesDir))
                    yield return issue;
                continue;
            }

            CodeCheckKind kind = CodeCheck.KindOf(step.Unit);
            if (kind == CodeCheckKind.none) continue;

            string code = Literal(step, "code");
            if (string.IsNullOrWhiteSpace(code))
            {
                // 文件参数：script.dotnet 的 file、其余脚本单元的 codeFile（与运行时同一条优先序）。
                string file = Literal(step, "file").Trim();
                if (file.Length == 0) file = Literal(step, "codeFile").Trim();
                if (file.Length > 0 && !file.Contains("${", StringComparison.Ordinal))
                    code = ReadCodeFile(file, filesDir) ?? "";
            }

            if (string.IsNullOrWhiteSpace(code)) continue;

            foreach (ActionIssue issue in RunUnitIssues(code, path, label, step.Unit))
                yield return issue;

            // 引用里的 ${…} 运行期才求值，检查时拿不到真实路径：这些行不参与检查（与编辑器一致）。
            string? references = Literal(step, "references");
            if (!string.IsNullOrWhiteSpace(references))
                references = string.Join("\n", references
                    .Split('\n')
                    .Where(line => !line.Contains("${", StringComparison.Ordinal)));

            bool uiThread = string.Equals(Literal(step, "thread"), "ui", StringComparison.OrdinalIgnoreCase);
            ScriptCheckResult result = CodeCheck.Run(kind, code,
                new CodeCheckOptions(references, filesDir, uiThread));
            if (!result.Ok)
                yield return new ActionIssue(path, label, step.Unit, "code",
                    $"脚本语法检查失败：{result.Message}", IssueSeverity.error);
        }
    }

    /// <summary>
    /// 脚本里写死的 <c>lt.Actions.RunStep("键")</c>：未知键报 error（运行期才炸的那种），
    /// 控制流 / 子动作 / 脚本单元或带 body 的单元报 warning（RunStep 跑不了它们）。
    /// 变量拼出来的键仍靠运行期，这里只认字面量。
    /// </summary>
    internal static IEnumerable<ActionIssue> RunUnitIssues(string code, string path, string label, string unitKey)
    {
        if (code.Length == 0) return Array.Empty<ActionIssue>();
        var issues = new List<ActionIssue>();
        foreach (Match match in Regex.Matches(code,
                     "(?<callee>lt\\s*\\.\\s*Actions\\s*\\.\\s*RunStep)\\s*\\(\\s*" +
                     "(?:@\"(?<dq>[^\"]+)\"|\"(?<dq>[^\"]+)\"|'(?<sq>[^']+)')",
                     RegexOptions.CultureInvariant))
        {
            string callee = Regex.Replace(match.Groups["callee"].Value, "\\s+", "");
            string key = (match.Groups["dq"].Success ? match.Groups["dq"].Value : match.Groups["sq"].Value).Trim();
            if (key.Length == 0) continue;

            if (!StepRegistry.Default.TryGet(key, out var target))
            {
                issues.Add(new ActionIssue(path, label, unitKey, "runUnit",
                    $"脚本里的 {callee}(\"{key}\") 不是已注册的动作单元；先用 units_list / units_get 查键，不要发明键。",
                    IssueSeverity.error));
                continue;
            }

            bool control = key.StartsWith("flow.", StringComparison.OrdinalIgnoreCase) ||
                           key.StartsWith("sub.", StringComparison.OrdinalIgnoreCase) ||
                           key.StartsWith("script.", StringComparison.OrdinalIgnoreCase);
            if (control || target.Spec.Body != BodyKind.none)
            {
                issues.Add(new ActionIssue(path, label, unitKey, "runUnit",
                    $"{callee}(\"{key}\") 不能在脚本里跑：控制流 / 子动作 / 脚本单元或带 body 的单元要写成步骤，或用 lt.Actions.CallSub 调子动作。",
                    IssueSeverity.warning));
            }
        }

        return issues;
    }

    /// <summary>
    /// 脚本动作的逐条诊断 + 契约页：<c>staging_check</c> 的 <c>errors[]</c> / <c>contracts[]</c>。
    /// 与编辑器「检查」共用同一套 <see cref="LtUsage"/> / <see cref="CSharpRunner"/>，不另造校验。
    /// </summary>
    private static (List<Dictionary<string, object?>> Errors, List<string> Contracts) ScriptContract(
        DraftSnapshot snapshot, bool checkScripts)
    {
        var errors = new List<Dictionary<string, object?>>();
        var contracts = new List<string>();
        if (!checkScripts || snapshot.Program == null || !ActionShapes.IsScript(snapshot.Program))
            return (errors, contracts);

        Step? step = ActionShapes.ScriptStep(snapshot.Program);
        if (step == null) return (errors, contracts);

        string source = ScriptActionDocument.SourceOf(snapshot.Program, DraftStore.FilesDir(snapshot.Meta.Id));
        if (string.IsNullOrWhiteSpace(source)) return (errors, contracts);

        contracts.AddRange(LtUsage.ContractsOf(source));

        ScriptSignature signature = ScriptSignature.Parse(source);
        foreach (string error in signature.Errors)
            errors.Add(new Dictionary<string, object?>
            {
                ["line"] = 1,
                ["column"] = 1,
                ["blocking"] = true,
                ["message"] = error,
            });

        // 退役全局（ctx. / vars.）由下面的 CSharpRunner.Check 一起报，这里只查 lt 成员。
        foreach (LtIssue issue in LtUsage.CheckApi(source))
            errors.Add(new Dictionary<string, object?>
            {
                ["line"] = issue.Line,
                ["column"] = issue.Column,
                ["blocking"] = issue.Blocking,
                ["message"] = issue.Message,
            });

        if (signature.Ok)
        {
            string code = signature.Build(source, ProgramWalker.LiteralText(step, "entry"));
            IReadOnlyList<string> references = ScriptCompiler.ParseReferences(
                ProgramWalker.LiteralText(step, "references"));
            CSharpCheckResult result = CSharpRunner.Check(code, references,
                DraftStore.FilesDir(snapshot.Meta.Id));
            foreach (CSharpDiagnostic diagnostic in result.Diagnostics)
                errors.Add(new Dictionary<string, object?>
                {
                    ["line"] = diagnostic.Line,
                    ["column"] = diagnostic.Column,
                    ["blocking"] = diagnostic.Blocking,
                    ["message"] = diagnostic.Message,
                });
        }

        return (errors, contracts);
    }

    /// <summary>
    /// 脚本动作：解析签名 → 在源码末尾拼上入口调用 → 走与 <c>script.csharp</c> 同一套 Roslyn 检查。
    /// </summary>
    /// <remarks>
    /// 签名 / 入口 / 菜单方法的错误由动作单元校验器报（定位到 <c>source</c>），这里只补
    /// 「签名没问题、但编译不过」的那一类，避免同一条错误出现两次。
    /// </remarks>
    private static IEnumerable<ActionIssue> CheckScriptAction(Step step, string path, string label,
        string filesDir)
    {
        string source = Literal(step, "source");
        string file = Literal(step, "sourceFile").Trim();
        if (file.Length > 0 && !file.Contains("${", StringComparison.Ordinal))
            source = ReadCodeFile(file, filesDir) ?? source;

        if (string.IsNullOrWhiteSpace(source)) yield break;

        foreach (ActionIssue issue in RunUnitIssues(source, path, label, step.Unit))
            yield return issue;

        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok) yield break;

        string entry = Literal(step, "entry").Trim();
        string? code = null;
        string? entryError = null;
        try
        {
            code = signature.Build(source, entry);
        }
        catch (ActionException ex)
        {
            entryError = ex.Message;
        }

        if (entryError != null)
        {
            yield return new ActionIssue(path, label, step.Unit, "entry", entryError, IssueSeverity.error);
            yield break;
        }

        string? references = Literal(step, "references");
        if (!string.IsNullOrWhiteSpace(references))
            references = string.Join("\n", references
                .Split('\n')
                .Where(line => !line.Contains("${", StringComparison.Ordinal)));

        bool uiThread = string.Equals(Literal(step, "thread"), "ui", StringComparison.OrdinalIgnoreCase);
        ScriptCheckResult result = CodeCheck.Run(CodeCheckKind.csharp, code ?? "",
            new CodeCheckOptions(references, filesDir, uiThread));
        if (!result.Ok)
            yield return new ActionIssue(path, label, step.Unit, "source",
                $"脚本语法检查失败：{result.Message}", IssueSeverity.error);
    }

    /// <summary>草稿 <c>files/</c> 里的代码文件；相对路径、<c>files/</c> 前缀与绝对路径都认。</summary>
    private static string? ReadCodeFile(string file, string filesDir)
    {
        string relative = file.Replace('\\', '/');
        if (relative.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
            relative = relative[6..];
        string full = Path.IsPathRooted(file)
            ? file
            : Path.Combine(filesDir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full)) return null;

        try { return File.ReadAllText(full, Encoding.UTF8); }
        catch { return null; }
    }

    private static string Literal(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg) && arg is { Kind: StepArgKind.literal }
            ? arg.Literal.AsText()
            : "";

    private static bool HasRunUnits(ActionProgram program) =>
        program.Steps.SelectMany(step => step.SelfAndDescendants())
            .Any(step => step.Unit is "run.start" or "run.wait" or "run.stop");

    /// <summary>requestId → runId（进程内幂等；重启后失效，属于可接受的 v1 边界）。</summary>
    private static readonly Dictionary<string, string> RequestRuns = new(StringComparer.Ordinal);
    private static readonly object RequestGate = new();

    public static Dictionary<string, object?> StagingRun(string draftId, string? startPath,
        string? stopBeforePath, string? expectedRevision, JsonElement? inputs,
        string? source = null, string? requestId = null, bool wait = false, int timeoutMs = 30000,
        bool traces = false)
    {
        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」。");

        var snapshot = DraftStore.Read(draftId);
        string mode = (source ?? "workingCopy").Trim().ToLowerInvariant();
        if (mode is not ("workingcopy" or "saved"))
            throw new AiToolException("invalid_inputs", "source 只能是 workingCopy 或 saved");

        bool saved = mode == "saved";
        ActionProgram? program = snapshot.Program;
        string? sourceRevision = snapshot.Revision;
        string resourceRoot = DraftStore.FilesDir(draftId);
        if (saved)
        {
            var savedSnapshot = ReadSavedProgram(snapshot)
                ?? throw new AiToolException("not_found",
                    "这个草稿还没有保存版本：先 staging_save，或用 source=workingCopy");
            program = savedSnapshot.Program;
            sourceRevision = savedSnapshot.Revision;
            resourceRoot = savedSnapshot.FilesDir;
        }

        if (program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法试运行");

        string? expect = string.IsNullOrWhiteSpace(expectedRevision) ? null : expectedRevision.Trim();
        if (expect != null && sourceRevision != null &&
            !string.Equals(expect, sourceRevision, StringComparison.OrdinalIgnoreCase))
            throw new DraftConflictException(
                $"草稿内容与期望的 revision 不一致（当前 {sourceRevision[..12]}），先重新读取");

        string requestKey = (requestId ?? "").Trim();
        if (requestKey.Length > 0)
        {
            lock (RequestGate)
            {
                if (RequestRuns.TryGetValue(requestKey, out string? existing) &&
                    AiRuns.Find(existing) is { } prior)
                    return RunResult(prior, draftId, sourceRevision, expect, startPath, stopBeforePath,
                        saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs, traces);
            }
        }

        // 试运行整段独占输入：run.start 拉起的子运行会等父运行持有的输入闸，父子互锁。
        // 与 AllowRealRun 无关，一律拒绝；草稿可以保存，让用户手动跑。
        if (HasRunUnits(program))
            throw new AiToolException("run_in_trial_disabled",
                "草稿里有「启动动作 / 等待运行 / 停止运行」：试运行不能拉起或等待其它运行。先保存，再由用户手动运行。");

        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            var run = StartSubAction(program, snapshot, sourceRevision, resourceRoot,
                startPath, stopBeforePath, inputs);
            return RunResult(run, draftId, sourceRevision, expect, startPath, stopBeforePath,
                saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs, traces, kind: "subaction");
        }

        var validation = ActionValidator.Validate(program, sourceRevision, resourceRoot, draftCheck: true);
        var assetIssues = saved ? Array.Empty<ActionIssue>() : DraftStore.ValidateAssets(draftId);
        var allIssues = validation.Issues
            .Concat(assetIssues)
            .Concat(ScriptIssues(program, draftId))
            .ToList();
        if (allIssues.Any(i => i.Severity == IssueSeverity.error))
        {
            var errors = allIssues.Where(i => i.Severity == IssueSeverity.error).Take(5).ToList();
            string detail = string.Join("；", errors.Select(i => $"{i.Label}{i.Message}"));
            throw new AiToolException("check_failed", $"静态校验有 {errors.Count} 个 error，先修好再试运行：{detail}");
        }

        // 分步真跑：校验起点 / 停止点真的存在，别让一次笔误变成「整份跑完」。
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);

        int startIndex = 0;
        string? start = string.IsNullOrWhiteSpace(startPath) ? null : startPath.Trim();
        if (start != null)
        {
            startIndex = steps.FindIndex(s => string.Equals(s.Path, start, StringComparison.Ordinal));
            if (startIndex < 0) throw new AiToolException("invalid_path", "找不到起点步骤：" + start);
        }

        int endIndex = steps.Count;
        string? stop = string.IsNullOrWhiteSpace(stopBeforePath) ? null : stopBeforePath.Trim();
        if (stop != null)
        {
            endIndex = steps.FindIndex(s => string.Equals(s.Path, stop, StringComparison.Ordinal));
            if (endIndex < 0) throw new AiToolException("invalid_path", "找不到停止点步骤：" + stop);
        }

        if (endIndex < startIndex)
            throw new AiToolException("invalid_path", "停止点在起点之前，这一步没有可执行的内容");

        for (int i = startIndex; i < endIndex; i++)
        {
            if (steps[i].Step.Disabled || !HumanSteps.IsHuman(steps[i].Step)) continue;
            throw new AiToolException("needs_human",
                $"这一步需要人操作（{steps[i].Label} · {steps[i].Step.Unit}），MCP 不能真跑；写完后让用户手动验证。");
        }

        string name = string.IsNullOrWhiteSpace(program.Name)
            ? snapshot.Meta.Title ?? "AI 草稿"
            : program.Name;

        // 草稿里的图写在 files/x.png：把草稿目录当资源根，试运行就不用写绝对路径。
        var started = AiRuns.Start(draftId, name, program.Clone(), start, resourceRoot,
            notify: false, source: RunSource.Mcp, initialVariables: ParseInputs(inputs),
            stopBeforePath: stop, outputKeys: program.Variables.Select(variable => variable.Key).ToList());

        if (started == null)
            throw new AiToolException("busy", "已有自动化正在运行，等它结束再试（不排队，避免两套键鼠注入打架）");

        return RunResult(started, draftId, sourceRevision, expect, startPath, stopBeforePath,
            saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs, traces);
    }

    /// <summary>起跑回执；<paramref name="wait"/> 时阻塞到终态或超时，附结果变量（轨迹按需）。</summary>
    private static Dictionary<string, object?> RunResult(AiRun run, string draftId, string? sourceRevision,
        string? expectedRevision, string? startPath, string? stopBeforePath, string source,
        string requestKey, bool wait, int timeoutMs, bool traces = false, string? kind = null)
    {
        Dictionary<string, object?> payload = RunStarted(run, draftId, sourceRevision, expectedRevision,
            startPath, stopBeforePath, source, requestKey, kind);
        if (wait) AttachWait(payload, run, timeoutMs, traces);
        if (run.Finished)
        {
            bool savedSource = string.Equals(source, "saved", StringComparison.OrdinalIgnoreCase);
            payload["pipeline"] = savedSource
                ? Pipeline("saved", "run_output")
                : Pipeline("checked", "save");
        }
        return payload;
    }

    /// <summary>
    /// 最多等 <paramref name="timeoutMs"/>（夹到 1–120000）；超时只报状态，不取消运行。
    /// 默认只回终态与 outputs；<paramref name="traces"/> 才附前 20 条轨迹（完整轨迹走 run_output 分页）。
    /// </summary>
    internal static void AttachWait(Dictionary<string, object?> payload, AiRun run, int timeoutMs,
        bool traces = false)
    {
        int budget = Math.Clamp(timeoutMs <= 0 ? 30000 : timeoutMs, 1, 120_000);
        long started = Environment.TickCount64;
        while (!run.Finished && Environment.TickCount64 - started < budget)
            Thread.Sleep(100);

        double waited = Environment.TickCount64 - started;
        payload["wait"] = true;
        payload["finished"] = run.Finished;
        payload["timedOut"] = !run.Finished;
        payload["state"] = run.State;
        payload["error"] = run.Error;
        payload["elapsedMs"] = Math.Round(run.Finished ? run.ElapsedMs : waited);
        payload["traceTotal"] = AiRuns.TraceCount(run.Id);
        payload["outputs"] = AiRuns.OutputsOf(run);
        if (!traces) return;

        var (_, items, _, hasMore) = AiRuns.Read(run.Id, 0, 20);
        payload["traces"] = items.Select(item => (object?)new Dictionary<string, object?>
        {
            ["seq"] = item.Seq,
            ["path"] = item.Trace.Path,
            ["label"] = item.Trace.Label,
            ["status"] = item.Trace.Status.ToString(),
            ["elapsedMs"] = item.Trace.ElapsedMs,
            ["error"] = item.Trace.Error,
        }).ToList();
        payload["hasMoreTraces"] = hasMore;
    }

    /// <summary>草稿的来源正式动作 / 子动作（只读）；没有来源时 Program=null。</summary>
    private static (ActionProgram? Program, string Label) SourceProgram(DraftSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.Meta.BaseActionId))
        {
            var action = AiUi.Run(() => ActionRegistry.FindById(snapshot.Meta.BaseActionId));
            return (AiUi.Run(() => action?.Program?.Clone()), "source:" + snapshot.Meta.BaseActionId);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Meta.BaseSubActionId))
        {
            SubActionDef? def = SubActionStore.Load(snapshot.Meta.BaseSubActionId);
            return (def == null ? null : ToProgram(def), "source:" + snapshot.Meta.BaseSubActionId);
        }

        return (null, "source");
    }

    /// <summary>读最近一次保存版本的 program（含它自己的 files 目录）。</summary>
    private static (ActionProgram Program, string Revision, string FilesDir)? ReadSavedProgram(DraftSnapshot snapshot)
    {
        DraftMeta meta = snapshot.Meta;
        if (string.IsNullOrWhiteSpace(meta.SavedSnapshot) || string.IsNullOrWhiteSpace(meta.SavedRevision))
            return null;

        string dir = Path.Combine(DraftStore.HistoryDir(meta.Id), meta.SavedSnapshot);
        string programPath = Path.Combine(dir, "program.json");
        if (!File.Exists(programPath)) return null;

        try
        {
            ActionProgram? program = JsonSerializer.Deserialize<ActionProgram>(
                File.ReadAllText(programPath, Encoding.UTF8), DraftStore.Json);
            if (program == null) return null;
            string files = Path.Combine(dir, "files");
            if (!Directory.Exists(files)) files = DraftStore.FilesDir(meta.Id);
            return (program, meta.SavedRevision, files);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static Dictionary<string, object?> RunStarted(AiRun run, string draftId, string? sourceRevision,
        string? expectedRevision, string? startPath, string? stopBeforePath, string source,
        string requestKey, string? kind = null)
    {
        if (requestKey.Length > 0)
        {
            lock (RequestGate) RequestRuns[requestKey] = run.Id;
        }

        var payload = new Dictionary<string, object?>
        {
            ["runId"] = run.Id,
            ["draftId"] = draftId,
            ["state"] = run.State,
            ["source"] = source,
            ["sourceRevision"] = sourceRevision,
            ["snapshot"] = new Dictionary<string, object?>
            {
                ["name"] = run.Name,
                ["revision"] = sourceRevision,
                ["startedAt"] = run.StartedAt.ToString("o"),
                ["steps"] = run.Steps,
            },
        };
        // 回执只回声调用方真正给过的参数；空值不占样板字节。
        if (!string.IsNullOrWhiteSpace(expectedRevision)) payload["expectedRevision"] = expectedRevision;
        if (requestKey.Length > 0) payload["requestId"] = requestKey;
        if (!string.IsNullOrWhiteSpace(startPath)) payload["startPath"] = startPath.Trim();
        if (!string.IsNullOrWhiteSpace(stopBeforePath)) payload["stopBeforePath"] = stopBeforePath.Trim();
        if (kind != null) payload["kind"] = kind;
        payload["pipeline"] = run.Finished ? Pipeline("saved", "run_output") : Pipeline("running", "run_output");
        return payload;
    }

    private static AiRun StartSubAction(ActionProgram program, DraftSnapshot snapshot, string? revision,
        string resourceRoot, string? startPath, string? stopBeforePath, JsonElement? inputs)
    {
        string id = DraftStore.SubActionIdOf(snapshot.Meta);
        SubActionDef def = SubActionDraft.ToDef(program, id);
        IReadOnlyDictionary<string, Value>? parsedInputs = ParseInputs(inputs);

        try { SubActionDraftRunner.ValidateInputs(def, parsedInputs); }
        catch (ActionException ex) { throw new AiToolException("invalid_inputs", ex.Message); }

        string? start, stop;
        try { (start, stop) = SubActionDraftRunner.ResolveRange(def.Steps, startPath, stopBeforePath); }
        catch (ActionException ex) { throw new AiToolException("invalid_path", ex.Message); }

        var savedSnapshot = new DraftSnapshot
        {
            Meta = snapshot.Meta,
            Program = program,
            Revision = revision,
            Directory = snapshot.Directory,
            Files = snapshot.Files,
        };

        var check = SubActionDraftRunner.Check(savedSnapshot);
        if (!check.Ok)
        {
            var errors = check.Issues.Where(i => i.Severity == IssueSeverity.error).Take(5).ToList();
            string detail = string.Join("；", errors.Select(i => $"{i.Label}{i.Message}"));
            throw new AiToolException("check_failed", $"静态校验有 {errors.Count} 个 error，先修好再试运行：{detail}");
        }

        AiRun? run;
        try
        {
            // 资源根要跟着 source 走：SubActionDraftRunner 内部用工作副本 files，这里只在 workingCopy 时一致。
            run = SubActionDraftRunner.Start(savedSnapshot, parsedInputs, start, stop,
                notify: false, source: RunSource.Mcp, resourceRoot: resourceRoot);
        }
        catch (ActionException ex) when (ex.Message.Contains("需要人操作", StringComparison.Ordinal))
        {
            throw new AiToolException("needs_human", ex.Message);
        }
        catch (ActionException ex)
        {
            throw new AiToolException("check_failed", ex.Message);
        }

        return run ?? throw new AiToolException("busy", "已有自动化正在运行，等它结束再试（不排队，避免两套键鼠注入打架）");
    }

    public static Dictionary<string, object?> RunOutput(string runId, int cursor, int limit, string? view = null)
    {
        var (run, items, next, hasMore) = AiRuns.Read(runId, cursor, limit);
        if (run == null) throw new AiToolException("not_found", $"试运行记录不存在：{runId}");

        string mode = (view ?? "traces").Trim().ToLowerInvariant();
        if (mode is not ("traces" or "overview" or "events"))
            throw new AiToolException("invalid_inputs", "view 只能是 traces / overview / events（结果变量在 staging_run 的 outputs）");

        var payload = new Dictionary<string, object?>
        {
            ["runId"] = run.Id,
            ["state"] = run.State,
            ["finished"] = run.Finished,
            ["error"] = run.Error,
            ["view"] = mode,
        };

        if (mode is "overview" or "events")
        {
            var all = new List<(int Seq, StepTrace Trace)>();
            int at = 0;
            while (true)
            {
                var page = AiRuns.Read(runId, at, 500);
                all.AddRange(page.Items);
                if (!page.HasMore) break;
                at = page.Next;
            }

            if (mode == "overview")
            {
                payload["traceCount"] = all.Count;
                payload["truncated"] = run.TracesTruncated;
                payload["startedAt"] = run.StartedAt.ToString("o");
            }
            else
            {
                payload["events"] = all
                    .Select(item => (object?)new Dictionary<string, object?>
                    {
                        ["seq"] = item.Seq,
                        ["path"] = item.Trace.Path,
                        ["status"] = item.Trace.Status.ToString(),
                        ["elapsedMs"] = item.Trace.ElapsedMs,
                        ["error"] = item.Trace.Error,
                    }).ToList();
                payload["truncated"] = run.TracesTruncated;
            }

            return payload;
        }

        payload["traces"] = items.Select(item => new Dictionary<string, object?>
        {
            ["seq"] = item.Seq,
            ["path"] = item.Trace.Path,
            ["label"] = item.Trace.Label,
            ["depth"] = item.Trace.Depth,
            ["unit"] = item.Trace.UnitKey,
            ["unitName"] = item.Trace.UnitName,
            ["status"] = item.Trace.Status.ToString(),
            ["elapsedMs"] = item.Trace.ElapsedMs,
            ["error"] = item.Trace.Error,
            ["inputs"] = item.Trace.Inputs,
            ["outputs"] = item.Trace.Outputs,
        }).ToList();
        payload["next"] = next;
        payload["hasMore"] = hasMore;
        payload["truncated"] = run.TracesTruncated;
        return payload;
    }

    public static Dictionary<string, object?> RunStop(string runId)
    {
        bool stopped = AiRuns.Stop(runId);
        var run = AiRuns.Find(runId) ?? throw new AiToolException("not_found", $"试运行记录不存在：{runId}");
        return new Dictionary<string, object?>
        {
            ["stopped"] = stopped,
            ["state"] = run.State,
        };
    }
}
