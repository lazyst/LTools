using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Running;
using LTools.Features.Script;
using LTools.Native;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 草稿 ============

    public static Dictionary<string, object?> StagingCreate(string title, string? description,
        string? copyFromActionId, string? kind = null, string? copyFromSubActionId = null,
        string? shape = null, string? text = null, bool check = false, string? requestId = null)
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
                "shape=script 建的是空脚本草稿；要改已有脚本动作请先 copyFromActionId，再用 staging_write 写脚本体");

        if (!string.IsNullOrWhiteSpace(copyFromActionId) && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "copyFromActionId 与 copyFromSubActionId 只能给一个");
        if (subaction && !string.IsNullOrWhiteSpace(copyFromActionId))
            throw new AiToolException("invalid_inputs", "复制动作草稿请用 kind=action");
        if (!subaction && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "复制公共子动作请用 kind=subaction");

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
        if (text != null)
            (parsed, revision) = WriteDraftText(meta.Id, text, expectedRevision: null);

        bool copied = !string.IsNullOrWhiteSpace(copyFromActionId) || !string.IsNullOrWhiteSpace(copyFromSubActionId);
        string shapeName = (parsed != null ? ActionShapes.Of(parsed) : script ? ActionShape.script : ActionShape.steps)
            .ToString();
        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = meta.Id,
            ["title"] = meta.Title,
            ["kind"] = meta.Kind.ToString(),
            ["shape"] = shapeName,
            ["shapeWhy"] = ShapeWhyOf(shapeName, copied),
            ["revision"] = revision,
            ["name"] = parsed?.Name,
            ["steps"] = parsed?.Steps.Count,
            ["baseActionId"] = meta.BaseActionId,
            ["baseSubActionId"] = meta.BaseSubActionId,
            ["plannedSubActionId"] = meta.Kind == DraftKind.subaction ? DraftStore.SubActionIdOf(meta) : null,
        };

        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        // 会停下等人的步骤：写进草稿时就提示（空表不写；check=true 时嵌套回执里有同一份）。
        List<Dictionary<string, object?>> needsHuman = HumanSteps.Report(
            parsed ?? DraftStore.Read(meta.Id).Program, DraftStore.FilesDir(meta.Id));
        if (needsHuman.Count > 0) payload["needsHuman"] = needsHuman;
        bool checkedBlocked = false;
        if (check)
        {
            if (text == null && string.IsNullOrWhiteSpace(copyFromActionId) &&
                string.IsNullOrWhiteSpace(copyFromSubActionId) && !script)
                throw new AiToolException("invalid_inputs", "check=true 要先给 text 或复制来源");
            Dictionary<string, object?> nested = StagingCheck(meta.Id, detail: false);
            payload["check"] = nested;
            checkedBlocked = nested["blocking"] is int blocked && blocked > 0;
        }

        payload["next"] = !check
            ? text == null
                ? copied
                    ? Next("ltools_staging_read", "已复制来源内容：先 read，再只改要改的行，别整篇重写")
                    : Next("ltools_staging_write", "草稿是空的：先整份写入动作文本")
                : Next("ltools_staging_check", "已写入初稿，但还没校验：先 check")
            : checkedBlocked
                ? Next("ltools_staging_edit", "校验有 error：按 issues 的 line 与 fix 改，别整篇重写")
                : Next("ltools_staging_save", "校验已通过：可直接保存；不改内容不必再 check");

        // 同名未保存 / 同源草稿只提示、不阻止：一个动作应该只留一份，版本用 staging_save 冻结。
        bool copiedFromAction = !string.IsNullOrWhiteSpace(copyFromActionId);
        DraftMeta? sameSource = copiedFromAction && !string.IsNullOrWhiteSpace(meta.BaseActionId)
            ? DraftStore.List().FirstOrDefault(item =>
                !string.Equals(item.Id, meta.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.BaseActionId, meta.BaseActionId, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(item.PromotedActionId))
            : null;
        DraftMeta? sibling = sameSource ?? DraftStore.List().FirstOrDefault(item =>
            !string.Equals(item.Id, meta.Id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Origin, "mcp", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(item.SavedRevision)
            && string.Equals((item.Title ?? "").Trim(), (meta.Title ?? title).Trim(),
                StringComparison.OrdinalIgnoreCase));
        if (sibling != null)
        {
            payload["existingDraftId"] = sibling.Id;
            payload["next"] = Next(sameSource != null ? "ltools_staging_read" : "ltools_staging_write",
                sameSource != null
                    ? "同源草稿已存在（existingDraftId）：读它原地改，别再新建；刚建的这份未保存可 staging_delete 删"
                    : "同名未保存草稿已存在（existingDraftId）：改那一份，别再建新的；版本用 staging_save 冻结");
        }

        Remember("ltools_staging_create", null, requestId, payload);
        RuleAttachments.Attach(payload, "ltools_staging_create");
        return payload;
    }

    /// <summary>按行读草稿的可编辑文本：steps = 整份动作文本，script = 脚本体。</summary>
    public static Dictionary<string, object?> StagingRead(string draftId, int lineStart = 1, int lineCount = 0)
    {
        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法读成文本");
        if (lineStart < 1)
            throw new AiToolException("invalid_inputs", "lineStart 是 1 起算的行号");

        bool script = ActionShapes.IsScript(snapshot.Program);
        string text = script
            ? ScriptActionDocument.SourceOf(snapshot.Program, DraftStore.FilesDir(draftId))
            : ProgramText.Write(snapshot.Program);
        string[] lines = ProgramTextEdit.Normalize(text).TrimEnd('\n').Split('\n');
        int total = lines.Length;
        int from = Math.Min(lineStart, total);
        int count = lineCount <= 0 ? total - from + 1 : Math.Min(lineCount, total - from + 1);

        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = snapshot.Meta.Id,
            ["revision"] = snapshot.Revision,
            ["kind"] = snapshot.Meta.Kind.ToString(),
            ["shape"] = script ? ActionShape.script.ToString() : ActionShape.steps.ToString(),
            ["lineStart"] = from,
            ["lineCount"] = count,
            ["totalLines"] = total,
            ["text"] = string.Join("\n", lines.Skip(from - 1).Take(count)),
            ["files"] = snapshot.Files.Select(file => (object?)new Dictionary<string, object?>
            {
                ["name"] = file.Name,
                ["bytes"] = file.Bytes,
            }).ToList(),
        };
        if (from - 1 + count < total) payload["more"] = true;
        OmitEmpty(payload, "files");
        return payload;
    }

    public static Dictionary<string, object?> StagingWrite(string draftId, string text,
        string? expectedRevision = null, string? requestId = null)
    {
        if (Recall("ltools_staging_write", draftId, requestId) is { } replay) return replay;

        if (string.IsNullOrWhiteSpace(text))
            throw new AiToolException("invalid_inputs", "text 不能为空：整份动作文本至少要有 [action]");

        (ActionProgram parsed, string revision) = WriteDraftText(draftId, text, expectedRevision);
        var meta = DraftStore.Find(draftId);
        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["kind"] = meta?.Kind.ToString(),
            ["shape"] = ActionShapes.Of(parsed).ToString(),
            ["revision"] = revision,
            ["name"] = parsed.Name,
            ["steps"] = parsed.Steps.Count,
        };
        payload["next"] = Next("ltools_staging_check", "整份写好了，还没校验：先 check");
        // 会停下等人的步骤：写进草稿时就提示；空表不写。
        List<Dictionary<string, object?>> needsHuman = HumanSteps.Report(parsed, DraftStore.FilesDir(draftId));
        if (needsHuman.Count > 0) payload["needsHuman"] = needsHuman;
        RuleAttachments.Attach(payload, "ltools_staging_write");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_write", draftId, requestId, payload);
        return payload;
    }

    /// <summary>
    /// 把草稿的可编辑文本写进工作副本：steps 形态是整份动作文本，script 形态是脚本体。
    /// create / write / edit 共用；<paramref name="expectedRevision"/> 为 null 表示不校验。
    /// </summary>
    internal static (ActionProgram Parsed, string Revision) WriteDraftText(string draftId, string text,
        string? expectedRevision)
    {
        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program != null && ActionShapes.IsScript(snapshot.Program))
            return WriteScriptText(draftId, snapshot, text, expectedRevision);

        if (!ProgramText.TryParse(text, out ActionProgram program, out string? error))
            throw new AiToolException("invalid_inputs", "动作文本解析失败：" + error);
        return (program, DraftStore.WriteProgram(draftId, program, expectedRevision));
    }

    /// <summary>脚本体写进脚本步骤的 <c>source</c>，或它引用的 <c>sourceFile</c>（一步落盘）。</summary>
    private static (ActionProgram Parsed, string Revision) WriteScriptText(string draftId, DraftSnapshot snapshot,
        string source, string? expectedRevision)
    {
        ActionProgram script = snapshot.Program!.Clone();
        Step step = ActionShapes.ScriptStep(script) ?? new Step { Unit = ActionShapes.ScriptUnitKey };
        string referenced = SourceFileOf(step);
        string? writePath = referenced.Length > 0 ? DraftRelativeOf(draftId, referenced) : null;
        if (writePath == null)
        {
            step.In["source"] = StepArg.FromText(source);
            step.In.Remove("sourceFile");
        }

        // 权限 / 线程没填就按源码推断（界面代码 → normal + ui）；写死 inherit 会拦掉自绘窗口。
        if (!step.In.ContainsKey("timeoutMs")) step.In["timeoutMs"] = StepArg.FromNumber(60_000);
        script.Steps.Clear();
        script.Steps.Add(step);

        string revision;
        if (writePath != null)
        {
            // 文件参数优先（与运行时一致）：源码写进那个文件，引用留着，内联源码删掉。
            byte[] sourceBytes = new UTF8Encoding(false).GetBytes(source);
            try
            {
                revision = DraftStore.WriteProgramAndFile(draftId, script, writePath, sourceBytes, expectedRevision);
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
            revision = DraftStore.WriteProgram(draftId, script, expectedRevision);
        }

        return (script, revision);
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

    /// <summary>静态校验；默认只回下一步要用的数字与最多 5 条问题，<paramref name="detail"/> 追加全部细节。</summary>
    public static Dictionary<string, object?> StagingCheck(string draftId, bool detail = false)
    {
        var snapshot = DraftStore.Read(draftId);

        // 第一遍：按注册表生成的 JSON Schema 校验原始 program.json。类型 / 未知键 / 输出映射
        // 在反序列化之前就能给出指针。
        string programPath = DraftStore.ProgramPath(draftId);
        string? programJson = File.Exists(programPath) ? File.ReadAllText(programPath, Encoding.UTF8) : null;
        IReadOnlyList<SchemaIssue> schemaIssues = ActionSchema.ValidateJson(programJson);

        // 第二遍：语义校验（必填 / 可见性 / 枚举 / 变量 / 子动作 / 脚本语法）。
        ActionValidationResult validation;
        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            validation = SubActionDraftRunner.Check(snapshot);
        }
        else
        {
            validation = ActionValidator.Validate(snapshot.Program, snapshot.Revision,
                DraftStore.FilesDir(draftId), draftCheck: true);
        }

        List<ActionIssue> issues = validation.Issues.ToList();
        if (snapshot.Meta.Kind == DraftKind.action)
        {
            issues.AddRange(DraftStore.ValidateAssets(draftId));
            if (snapshot.Program != null)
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

        // 文本与行号：问题按行定位，修法是能直接喂给 staging_edit 的 edits。
        bool script = snapshot.Program != null && ActionShapes.IsScript(snapshot.Program);
        var stepLines = new Dictionary<string, int>(StringComparer.Ordinal);
        string text = snapshot.Program == null
            ? ""
            : script
                ? ScriptActionDocument.SourceOf(snapshot.Program, DraftStore.FilesDir(draftId))
                : ProgramText.Write(snapshot.Program, stepLines);
        var steps = new Dictionary<string, Step>(StringComparer.Ordinal);
        if (snapshot.Program != null)
        {
            var located = new List<(Step Step, string Path, string Label, int Depth)>();
            ProgramWalker.CollectSteps(snapshot.Program.Steps, "/steps", "", 1, located);
            foreach (var item in located) steps[item.Path] = item.Step;
        }

        bool ok = merged.Ok && snapshot.Program != null;
        var payload = CheckPayload(merged, ok, snapshot.Error,
            locate: issue => (IssueLine(issue, text, stepLines), IssueFixEdits(issue, text, stepLines, steps)));
        payload["shape"] = script ? ActionShape.script.ToString() : ActionShape.steps.ToString();
        (List<Dictionary<string, object?>> scriptErrors, List<string> contracts) = ScriptContract(snapshot);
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
        // 会停下等人的步骤：提示，不是错误；空表不写（干净 check 的字节不动）。
        List<Dictionary<string, object?>> needsHuman =
            HumanSteps.Report(snapshot.Program, DraftStore.FilesDir(draftId));
        if (needsHuman.Count > 0) payload["needsHuman"] = needsHuman;
        var unavailable = (List<string>)payload["checksUnavailable"]!;
        if (snapshot.Program == null) unavailable.Add("program");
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

        // 先写后补：把程序实际引用的单元压成规格卡，agent 不用再逐个 units(key)。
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
        ScriptCompiler.TrimAfterWork();
        payload["next"] = payload["ok"] is true && merged.Errors == 0
            ? Next("ltools_staging_save", "校验通过：可直接保存，不必再 check")
            : Next("ltools_staging_edit", "有 error：按 issues 的 line 与 fix.edits 最小改动，别整篇重写");
        RuleAttachments.Attach(payload, "ltools_staging_check");
        return detail ? payload : CompactCheck(payload);
    }

    /// <summary>默认的检查回执：只留下一步要用的数字与最多 5 条问题。</summary>
    private static Dictionary<string, object?> CompactCheck(Dictionary<string, object?> full)
    {
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = full["ok"],
            ["runnable"] = full["runnable"],
            ["blocking"] = full["blocking"],
            ["warning"] = full["warning"],
            ["revision"] = full["revision"],
            ["shape"] = full["shape"],
            ["issues"] = Take(full["issues"], 5),
            ["next"] = full["next"],
            ["rules"] = full["rules"],
        };
        if (Take(full["errors"], 5) is { Count: > 0 } errors) payload["errors"] = errors;
        if (full.TryGetValue("parseError", out object? parseError) && parseError != null)
            payload["parseError"] = parseError;
        if (full["contracts"] is List<string> { Count: > 0 } contracts) payload["contracts"] = contracts;
        if (full.TryGetValue("needsHuman", out object? humans) &&
            humans is List<Dictionary<string, object?>> { Count: > 0 } rows)
            payload["needsHuman"] = rows;
        // runtimeBehavior 是动作草稿的固定缺口，默认不占字节；脚本语法等真正未查项照常回。
        if (full["checksUnavailable"] is List<string> { Count: > 0 } unavailable &&
            !(unavailable.Count == 1 && string.Equals(unavailable[0], "runtimeBehavior", StringComparison.Ordinal)))
            payload["checksUnavailable"] = unavailable;
        OmitEmpty(payload, "issues");
        return payload;
    }

    /// <summary>问题所在的行：先按步骤路径取整行，再取脚本问题自带的源码行，最后按变量声明行取。</summary>
    private static int? IssueLine(ActionIssue issue, string text, IReadOnlyDictionary<string, int> stepLines)
    {
        string path = issue.Path ?? "";
        string best = "";
        foreach (string stepPath in stepLines.Keys)
            if (stepPath.Length > best.Length &&
                (string.Equals(path, stepPath, StringComparison.Ordinal) ||
                 path.StartsWith(stepPath + "/", StringComparison.Ordinal)))
                best = stepPath;
        if (best.Length > 0) return stepLines[best];

        // 脚本动作的源码不在步骤文本里，行号由检查器从源码位置带回。
        if (issue.Line is int line) return line;

        string key = (issue.Key ?? "").Trim();
        if (path.StartsWith("/variables", StringComparison.Ordinal) && key.Length > 0)
        {
            string[] lines = ProgramTextEdit.Normalize(text).Split('\n');
            for (int i = 0; i < lines.Length; i++)
                if (lines[i].TrimStart().StartsWith("var " + key + ":", StringComparison.Ordinal))
                    return i + 1;
        }

        return null;
    }

    /// <summary>
    /// 机械错误的文本修法：直接替换那一行，<c>fix.edits</c> 可以原样交给 <c>staging_edit</c>。
    /// 只在能定位到整行、且改法唯一时给；语义错误（需要人判断）不给 fix。
    /// </summary>
    private static Dictionary<string, object?>? IssueFixEdits(ActionIssue issue, string text,
        IReadOnlyDictionary<string, int> stepLines, IReadOnlyDictionary<string, Step> steps)
    {
        string path = issue.Path ?? "";
        string message = issue.Message ?? "";
        string key = (issue.Key ?? "").Trim();
        if (key.Length == 0)
        {
            int inAt = path.LastIndexOf("/in/", StringComparison.Ordinal);
            if (inAt > 0) key = path[(inAt + 4)..];
        }

        // 变量表里的条目：与脚本 Main 参数同名的那条删掉即可（参数由签名重建）。
        if (path.StartsWith("/variables/", StringComparison.Ordinal) && key.Length > 0)
        {
            int? at = IssueLine(issue, text, stepLines);
            if (at is > 0) return EditAt(text, at.Value, "");
            return null;
        }

        string stepPath = "";
        foreach (string candidate in stepLines.Keys)
            if (candidate.Length > stepPath.Length &&
                (string.Equals(path, candidate, StringComparison.Ordinal) ||
                 path.StartsWith(candidate + "/", StringComparison.Ordinal)))
                stepPath = candidate;
        if (stepPath.Length == 0 || !steps.TryGetValue(stepPath, out Step? step)) return null;

        Step fixedStep = step.Clone();
        bool changed = false;

        if (message.Contains("缺少动作单元键", StringComparison.Ordinal)) return null;
        if (message.Contains("未知的动作单元", StringComparison.Ordinal))
        {
            List<string> candidates = UnitCandidates(step.Unit);
            if (candidates.Count == 0) return null;
            fixedStep.Unit = candidates[0];
            changed = true;
        }
        else if (key.Length > 0 && path.Contains("/in/", StringComparison.Ordinal) &&
                 message.Contains("没有参数", StringComparison.Ordinal))
        {
            changed = fixedStep.In.Remove(key);
        }
        else if (key.Length > 0 && (message.Contains("缺少必填参数", StringComparison.Ordinal) ||
                                    message.Contains("还是空的", StringComparison.Ordinal)))
        {
            if (!StepRegistry.Default.TryGet(step.Unit, out IStepUnit unit)) return null;
            string? option = unit.Spec.Inputs
                .FirstOrDefault(input => string.Equals(input.Key, key, StringComparison.OrdinalIgnoreCase))
                ?.Options?.FirstOrDefault();
            if (option == null) return null;
            fixedStep.In[key] = StepArg.FromText(option);
            changed = true;
        }
        else if (key.Length > 0 &&
                 (message.Contains("不在可选范围里", StringComparison.Ordinal) ||
                  message.Contains("不在允许的选项里", StringComparison.Ordinal) ||
                  message.Contains("未知操作", StringComparison.Ordinal)))
        {
            string? option = null;
            if (StepRegistry.Default.TryGet(step.Unit, out IStepUnit unit))
                option = unit.Spec.Inputs
                    .FirstOrDefault(input => string.Equals(input.Key, key, StringComparison.OrdinalIgnoreCase))
                    ?.Options?.FirstOrDefault();
            option ??= OptionsOf(message).FirstOrDefault();
            if (option == null) return null;
            fixedStep.In[key] = StepArg.FromText(option);
            changed = true;
        }

        if (!changed) return null;

        // 只换这一行：子步骤清掉，写出来就是一步的头。
        fixedStep.Body.Clear();
        fixedStep.Then.Clear();
        fixedStep.Elif.Clear();
        fixedStep.Else.Clear();
        fixedStep.Branches.Clear();
        string[] textLines = ProgramTextEdit.Normalize(text).Split('\n');
        int line = stepLines[stepPath];
        if (line < 1 || line > textLines.Length) return null;
        string original = textLines[line - 1];
        int indent = original.Length - original.TrimStart(' ').Length;
        string replacement = new string(' ', indent) + StepText.Write(new[] { fixedStep }).TrimEnd('\n');
        return EditAt(text, line, replacement);
    }

    /// <summary>把「第 N 行整行换掉」做成一个 <c>edit</c>；<c>newText</c> 为空 = 删掉这一行。</summary>
    private static Dictionary<string, object?> EditAt(string text, int line, string newText)
    {
        string[] lines = ProgramTextEdit.Normalize(text).Split('\n');
        if (line < 1 || line > lines.Length)
            return new Dictionary<string, object?> { ["edits"] = new List<object?>() };
        return new Dictionary<string, object?>
        {
            ["edits"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["oldText"] = lines[line - 1].TrimEnd(),
                    ["newText"] = newText,
                    ["lineStart"] = line,
                },
            },
        };
    }

    private static List<object?> Take(object? items, int limit) =>
        items is IEnumerable<Dictionary<string, object?>> rows
            ? rows.Take(limit).Select(row => (object?)row).ToList()
            : new List<object?>();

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
        string? summary = null, string? requestId = null)
    {
        if (Recall("ltools_staging_save", draftId, requestId) is { } replay) return replay;

        // 保存版本必须是能过静态校验的那一版：保存总是先校验。
        Dictionary<string, object?> check = StagingCheck(draftId);
        int blocking = check["blocking"] is int count ? count : 0;
        if (check["ok"] is not true || blocking > 0)
        {
            string first = check["issues"] is List<object?> issues && issues.Count > 0
                ? Serialize(issues[0] ?? "")
                : "先 staging_check 看 errors / issues";
            throw new AiToolException("check_failed", $"保存前检查有 {blocking} 个 error：{first}");
        }

        var meta = DraftStore.Save(draftId, expectedRevision, summary);
        var payload = new Dictionary<string, object?>
        {
            ["savedRevision"] = meta.SavedRevision,
            ["editVersion"] = meta.EditVersion,
            ["check"] = new Dictionary<string, object?> { ["blocking"] = 0 },
        };
        payload["next"] = Next("ltools_staging_run", "保存只冻结这一版草稿，不等于采纳；要验证运行就真跑一次");
        RuleAttachments.Attach(payload, "ltools_staging_save");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_save", draftId, requestId, payload);
        return payload;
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

            // 只有 C# 系脚本有 lt.Actions.RunStep；把 .py / .ps1 / .ahk 当 C# 解析会把注释里的文字认成调用。
            if (kind is CodeCheckKind.csharp or CodeCheckKind.csharpFile or CodeCheckKind.assembly)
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
                new CodeCheckOptions(references, filesDir, uiThread, Literal(step, "version")));
            if (!result.Ok)
                yield return new ActionIssue(path, label, step.Unit, "code",
                    $"脚本语法检查失败：{result.Message}", IssueSeverity.error);
        }
    }

    /// <summary>
    /// 脚本里写死的 <c>lt.Actions.RunStep("键", new { … })</c>：未知键、拼错的参数名、控制流 / 子动作 /
    /// 脚本单元都在 check 期报 error（运行期才会炸的那几种），并带脚本行号。
    /// 键或参数是变量 / 动态构造时认不出目标，跳过，留给运行期。
    /// </summary>
    /// <remarks>
    /// 参数集合只从目标单元的 <see cref="UnitSpec.Inputs"/> 取，与 <see cref="ActionValidator"/> 同一份；
    /// 报错文案也共用 <see cref="ActionValidator.UnknownInputMessage"/>。
    /// </remarks>
    internal static IEnumerable<ActionIssue> RunUnitIssues(string code, string path, string label, string unitKey)
    {
        if (string.IsNullOrWhiteSpace(code)) return Array.Empty<ActionIssue>();

        SyntaxNode root = CSharpSyntaxTree.ParseText(code,
            new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script)).GetRoot();

        var issues = new List<ActionIssue>();
        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes()
                     .OfType<InvocationExpressionSyntax>())
        {
            if (!LtUsage.TryMember(invocation, out string domain, out string member)) continue;
            if (!string.Equals(domain, "Actions", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(member, "RunStep", StringComparison.Ordinal)) continue;

            if (!TryRunStepKey(invocation, out string key, out int line)) continue;
            if (key.Length == 0) continue;

            if (!StepRegistry.Default.TryGet(key, out IStepUnit target))
            {
                issues.Add(new ActionIssue(path, label, unitKey, "runUnit",
                    $"lt.Actions.RunStep(\"{key}\") 不是已注册的动作单元；先用 units(key) 查键，不要发明键。",
                    IssueSeverity.error, line));
                continue;
            }

            if (ActionEngine.RunStepRejection(key, target.Spec.Name) is { } blocked)
            {
                issues.Add(new ActionIssue(path, label, unitKey, "runUnit", blocked,
                    IssueSeverity.error, line));
                continue;
            }

            // 带 body 的单元运行期同样拒绝；这里只提醒，是否换写法由作者判断。
            if (target.Spec.Body != BodyKind.none)
            {
                issues.Add(new ActionIssue(path, label, unitKey, "runUnit",
                    $"「{target.Spec.Name}」带子步骤，不能在脚本里按单个单元调用",
                    IssueSeverity.warning, line));
                continue;
            }

            foreach (AnonymousObjectMemberDeclaratorSyntax input in RunStepInputs(invocation))
            {
                // 动态参数（子动作输入等）没有固定集合，逐项校验只会误报。
                if (target.Spec.DynamicInputs) break;

                string? name = AnonymousMemberName(input);
                if (name == null) continue;
                if (target.Spec.Inputs.Any(spec =>
                        string.Equals(spec.Key, name, StringComparison.OrdinalIgnoreCase))) continue;

                issues.Add(new ActionIssue(path, label, unitKey, "runUnit",
                    ActionValidator.UnknownInputMessage(target.Spec, name),
                    IssueSeverity.error, ScriptLine(input)));
            }
        }

        return issues;
    }

    /// <summary>取 <c>RunStep</c> 的第一个实参：只有字面量字符串才有键；变量 / 拼接返回 false。</summary>
    private static bool TryRunStepKey(InvocationExpressionSyntax invocation, out string key, out int line)
    {
        key = "";
        line = 0;
        ArgumentSyntax? argument = RunStepArgument(invocation, "key", position: 1);
        if (argument?.Expression is not LiteralExpressionSyntax literal ||
            !literal.IsKind(SyntaxKind.StringLiteralExpression))
            return false;

        key = literal.Token.ValueText.Trim();
        line = ScriptLine(literal);
        return true;
    }

    /// <summary>取 <c>RunStep</c> 的第二个实参：只有匿名对象字面量才逐项查；变量 / 字典跳过。</summary>
    private static IEnumerable<AnonymousObjectMemberDeclaratorSyntax> RunStepInputs(
        InvocationExpressionSyntax invocation) =>
        RunStepArgument(invocation, "args", position: 2)?.Expression is AnonymousObjectCreationExpressionSyntax args
            ? args.Initializers
            : Array.Empty<AnonymousObjectMemberDeclaratorSyntax>();

    /// <summary>按参数名或位置取实参：<c>RunStep(key: "x", args: new { … })</c> 也认。</summary>
    private static ArgumentSyntax? RunStepArgument(InvocationExpressionSyntax invocation, string name, int position)
    {
        ArgumentSyntax? positional = null;
        int index = 0;
        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            if (argument.NameColon != null)
            {
                if (string.Equals(argument.NameColon.Name.Identifier.Text, name, StringComparison.Ordinal))
                    return argument;
                continue;
            }

            index++;
            if (index == position) positional = argument;
        }

        return positional;
    }

    /// <summary>匿名对象成员的参数名：<c>new { 参数 = 值 }</c> 与 <c>new { 参数 }</c> 都认。</summary>
    private static string? AnonymousMemberName(AnonymousObjectMemberDeclaratorSyntax member) =>
        member.NameEquals?.Name.Identifier.Text ?? (member.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.Text,
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            _ => null,
        });

    /// <summary>源码行号（1 起）。</summary>
    private static int ScriptLine(SyntaxNode node) =>
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>
    /// 脚本动作的逐条诊断 + 契约页：<c>staging_check</c> 的 <c>errors[]</c> / <c>contracts[]</c>。
    /// 与编辑器「检查」共用同一套 <see cref="LtUsage"/> / <see cref="CSharpRunner"/>，不另造校验。
    /// </summary>
    private static (List<Dictionary<string, object?>> Errors, List<string> Contracts) ScriptContract(
        DraftSnapshot snapshot)
    {
        var errors = new List<Dictionary<string, object?>>();
        var contracts = new List<string>();
        if (snapshot.Program == null || !ActionShapes.IsScript(snapshot.Program))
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
        string? stopBeforePath, JsonElement? inputs, string? source = null, string? requestId = null,
        bool wait = false, int timeoutMs = 30000)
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

        string requestKey = (requestId ?? "").Trim();
        if (requestKey.Length > 0)
        {
            lock (RequestGate)
            {
                if (RequestRuns.TryGetValue(requestKey, out string? existing) &&
                    AiRuns.Find(existing) is { } prior)
                    return RunResult(prior, draftId, sourceRevision, startPath, stopBeforePath,
                        saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs);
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
            return RunResult(run, draftId, sourceRevision, startPath, stopBeforePath,
                saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs, kind: "subaction");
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
            if (steps[i].Step.Disabled || !HumanSteps.MayWaitForUser(steps[i].Step, resourceRoot)) continue;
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

        return RunResult(started, draftId, sourceRevision, startPath, stopBeforePath,
            saved ? "saved" : "workingCopy", requestKey, wait, timeoutMs);
    }

    /// <summary>起跑回执；<paramref name="wait"/> 时阻塞到终态或超时，附结果变量（轨迹按需）。</summary>
    private static Dictionary<string, object?> RunResult(AiRun run, string draftId, string? sourceRevision,
        string? startPath, string? stopBeforePath, string source,
        string requestKey, bool wait, int timeoutMs, string? kind = null)
    {
        Dictionary<string, object?> payload = RunStarted(run, draftId, sourceRevision,
            startPath, stopBeforePath, source, requestKey, kind);
        if (wait) AttachWait(payload, run, timeoutMs);
        if (run.Finished)
        {
            bool savedSource = string.Equals(source, "saved", StringComparison.OrdinalIgnoreCase);
            payload["next"] = run.State switch
            {
                "ok" when savedSource => Next("ltools_run_output", "跑的是保存版本：完整轨迹按需分页"),
                "ok" => Next("ltools_staging_save", "试运行已通过：保存这一版"),
                "stopped" => Next("ltools_run_output", "运行已停止：看轨迹决定是否继续"),
                _ => Next("ltools_staging_edit", "运行失败：按 error 与轨迹改那一步"),
            };
        }
        else if (!wait)
        {
            payload["note"] = "wait=false：只回了起跑快照，outputs / error / 轨迹都没取。";
        }

        return payload;
    }

    /// <summary>
    /// 没等到终态时的下一步：先看已完成到哪一步，再决定继续等还是停。
    /// 窗口 / 菜单类动作不会自己结束，停靠 <c>run_stop</c>，不靠杀宿主进程。
    /// </summary>
    private static Dictionary<string, object?> NextUnfinished() =>
        Next("ltools_run_output",
            "还没结束：用 ltools_run_output 看已完成步骤，用 ltools_run_stop 停下。" +
            "窗口类动作不会自己结束；不要用外部进程杀 LTools.ScriptHost。");

    /// <summary>
    /// 最多等 <paramref name="timeoutMs"/>（夹到 1–120000）；超时只报状态，不取消运行。
    /// 默认只回终态与 outputs；完整轨迹走 run_output 分页。
    /// </summary>
    internal static void AttachWait(Dictionary<string, object?> payload, AiRun run, int timeoutMs)
    {
        int budget = Math.Clamp(timeoutMs <= 0 ? 30000 : timeoutMs, 1, 120_000);
        long started = Environment.TickCount64;
        while (!run.Finished && Environment.TickCount64 - started < budget)
            Thread.Sleep(100);

        double waited = Environment.TickCount64 - started;
        Dictionary<string, Value> outputs = AiRuns.OutputsOf(run);
        int traceTotal = AiRuns.TraceCount(run.Id);
        payload["wait"] = true;
        payload["finished"] = run.Finished;
        payload["timedOut"] = !run.Finished;
        payload["state"] = run.State;
        payload["error"] = run.Error;
        payload["elapsedMs"] = Math.Round(run.Finished ? run.ElapsedMs : waited);
        payload["traceTotal"] = traceTotal;
        payload["outputs"] = outputs;
        OmitEmpty(payload, "outputs", "error");

        // 负证据：空结果不是「没查」，是「没有」。用一句人话说明，别让 agent 猜空对象。
        var facts = new List<string>();
        if (!run.Finished)
        {
            facts.Add("等待超时：运行还没结束，state 是当时的状态。");
            payload["next"] = NextUnfinished();
        }
        else if (string.IsNullOrWhiteSpace(run.Error))
        {
            facts.Add("运行已结束，没有 error。");
        }

        if (outputs.Count == 0) facts.Add("本动作没有声明输出变量。");
        if (traceTotal == 0) facts.Add("没有轨迹记录。");
        if (facts.Count > 0) payload["note"] = string.Join(" ", facts);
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
        string? startPath, string? stopBeforePath, string source,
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
        if (requestKey.Length > 0) payload["requestId"] = requestKey;
        if (!string.IsNullOrWhiteSpace(startPath)) payload["startPath"] = startPath.Trim();
        if (!string.IsNullOrWhiteSpace(stopBeforePath)) payload["stopBeforePath"] = stopBeforePath.Trim();
        if (kind != null) payload["kind"] = kind;
        payload["next"] = NextUnfinished();
        RuleAttachments.Attach(payload, "ltools_staging_run");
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

            OmitEmpty(payload, "error");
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
        payload["cursor"] = next;
        payload["hasMore"] = hasMore;
        payload["truncated"] = run.TracesTruncated;
        OmitEmpty(payload, "traces", "error");
        if (run.Traces.Count == 0) payload["note"] = "这次运行没有轨迹记录。";
        return payload;
    }

    public static Dictionary<string, object?> RunStop(string runId)
    {
        runId = (runId ?? "").Trim();
        if (runId.Length == 0)
            throw new AiToolException("invalid_inputs", "runId 不能为空。");

        AiRun? trial = AiRuns.Find(runId);
        if (trial != null)
        {
            bool stoppedTrial = AiRuns.Stop(runId);

            // 停是发信号，运行线程收尾要一会儿：等它落地，回执才说得清状态。
            if (stoppedTrial) AiRuns.WaitFinished(trial, 3000);

            var trialPayload = new Dictionary<string, object?>
            {
                ["kind"] = "trial",
                ["runId"] = trial.Id,
                ["stopped"] = stoppedTrial,
                ["finished"] = trial.Finished,
                ["state"] = trial.State,
                ["error"] = trial.Error,
            };
            OmitEmpty(trialPayload, "error");
            if (stoppedTrial && !trial.Finished)
                trialPayload["note"] = "停止已发出，运行还没退出：用 run_output 再看一眼。";
            return trialPayload;
        }

        if (RunRegistry.TryGet(runId, out RunHandle? handle) && handle != null)
        {
            bool stoppedAction = !handle.IsFinished && RunCoordinator.Cancel(runId, RunStopReason.user);
            if (stoppedAction) RunCoordinator.CancelFamily(runId);
            if (stoppedAction) handle.Wait(TimeSpan.FromMilliseconds(3000), CancellationToken.None);

            var actionPayload = new Dictionary<string, object?>
            {
                ["kind"] = "action",
                ["runId"] = runId,
                ["stopped"] = stoppedAction,
                ["finished"] = handle.IsFinished,
                ["state"] = StateOf(handle.Status),
                ["error"] = handle.Error,
            };
            OmitEmpty(actionPayload, "error");
            if (stoppedAction && !handle.IsFinished)
                actionPayload["note"] = "停止已发出，运行还没退出：用 ltools_run_get 再看一眼。";
            else if (!stoppedAction && handle.IsFinished)
                actionPayload["note"] = "运行已经结束。";
            return actionPayload;
        }

        throw new AiToolException("not_found", $"运行记录不存在：{runId}");
    }
}
