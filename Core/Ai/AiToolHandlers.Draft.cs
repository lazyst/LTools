using System.Text;
using System.Text.Json;
using LTools.Core.Actions;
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
        string? copyFromActionId, string? kind = null, string? copyFromSubActionId = null)
    {
        bool subaction = string.Equals((kind ?? "").Trim(), "subaction", StringComparison.OrdinalIgnoreCase);
        if (!subaction && !string.IsNullOrWhiteSpace(kind) &&
            !string.Equals(kind.Trim(), "action", StringComparison.OrdinalIgnoreCase))
            throw new AiToolException("invalid_kind", "kind 只能是 action 或 subaction");

        if (!string.IsNullOrWhiteSpace(copyFromActionId) && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "copyFromActionId 与 copyFromSubActionId 只能给一个");
        if (subaction && !string.IsNullOrWhiteSpace(copyFromActionId))
            throw new AiToolException("invalid_inputs", "复制动作草稿请用 kind=action");
        if (!subaction && !string.IsNullOrWhiteSpace(copyFromSubActionId))
            throw new AiToolException("invalid_inputs", "复制公共子动作请用 kind=subaction");

        var meta = AiUi.Run(() => subaction
            ? DraftStore.CreateSubAction(title, description, copyFromSubActionId, origin: "mcp")
            : DraftStore.Create(title, description, copyFromActionId, origin: "mcp"));

        return new Dictionary<string, object?>
        {
            ["draftId"] = meta.Id,
            ["title"] = meta.Title,
            ["kind"] = meta.Kind.ToString(),
            ["revision"] = DraftStore.ComputeRevision(meta.Id),
            ["directory"] = Path.GetFullPath(DraftStore.DirectoryOf(meta.Id)),
            ["editFile"] = DraftStore.ProgramPath(meta.Id),
            ["filesDir"] = Path.GetFullPath(DraftStore.FilesDir(meta.Id)),
            ["baseActionId"] = meta.BaseActionId,
            ["baseSubActionId"] = meta.BaseSubActionId,
            ["plannedSubActionId"] = meta.Kind == DraftKind.subaction ? DraftStore.SubActionIdOf(meta) : null,
        };
    }

    public static Dictionary<string, object?> StagingOpen(string draftId)
    {
        var snapshot = DraftStore.Read(draftId);
        bool subaction = snapshot.Meta.Kind == DraftKind.subaction;
        SubActionDef? def = subaction && snapshot.Program != null
            ? SubActionDraft.ToDef(snapshot.Program, DraftStore.SubActionIdOf(snapshot.Meta))
            : null;

        return new Dictionary<string, object?>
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
    }

    public static Dictionary<string, object?> StagingWrite(string draftId, JsonElement program, string? expectedRevision)
    {
        ActionProgram parsed = ParseProgram(program);
        string revision = DraftStore.WriteProgram(draftId, parsed, expectedRevision);
        var meta = DraftStore.Find(draftId);
        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["kind"] = meta?.Kind.ToString(),
            ["revision"] = revision,
            ["name"] = parsed.Name,
            ["steps"] = parsed.Steps.Count,
        };
    }

    public static Dictionary<string, object?> StagingCheck(string draftId, bool checkScripts = true)
    {
        var snapshot = DraftStore.Read(draftId);
        ActionValidationResult merged;
        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            merged = SubActionDraftRunner.Check(snapshot, checkScripts);
        }
        else
        {
            var validation = ActionValidator.Validate(snapshot.Program, snapshot.Revision,
                DraftStore.FilesDir(draftId), draftCheck: true);
            var issues = validation.Issues.Concat(DraftStore.ValidateAssets(draftId));
            if (checkScripts && snapshot.Program != null)
                issues = issues.Concat(ScriptIssues(snapshot.Program, draftId));

            merged = new ActionValidationResult
            {
                Revision = validation.Revision,
                Issues = issues.ToList(),
            };
        }

        var payload = CheckPayload(merged, merged.Ok && snapshot.Program != null, snapshot.Error);
        payload["kind"] = snapshot.Meta.Kind.ToString();
        if (snapshot.Meta.Kind == DraftKind.subaction && snapshot.Program != null)
        {
            SubActionDef def = SubActionDraft.ToDef(snapshot.Program, DraftStore.SubActionIdOf(snapshot.Meta));
            payload["inputs"] = SubActionDraft.InputKeys(def);
            payload["outputs"] = SubActionDraft.OutputKeys(def);
        }
        return payload;
    }

    public static Dictionary<string, object?> StagingSave(string draftId, string expectedRevision, string? summary)
    {
        var meta = DraftStore.Save(draftId, expectedRevision, summary);
        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["savedRevision"] = meta.SavedRevision,
            ["editVersion"] = meta.EditVersion,
            ["status"] = meta.Status.ToString(),
        };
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
            CodeCheckKind kind = CodeCheck.KindOf(step.Unit);
            if (kind == CodeCheckKind.none) continue;

            string code = Literal(step, "code");
            if (string.IsNullOrWhiteSpace(code) && step.In.TryGetValue("file", out StepArg? fileArg)
                && fileArg is { Kind: StepArgKind.literal })
            {
                string file = fileArg.Literal.AsText().Trim();
                if (file.Length > 0)
                {
                    string relative = file.Replace('\\', '/');
                    if (relative.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
                        relative = relative[6..];
                    string full = Path.IsPathRooted(file)
                        ? file
                        : Path.Combine(filesDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(full))
                    {
                        try { code = File.ReadAllText(full, Encoding.UTF8); }
                        catch { /* 读不到交给下面的空代码跳过；文件问题由资产/图片检查报 */ }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(code)) continue;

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

    private static string Literal(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg) && arg is { Kind: StepArgKind.literal }
            ? arg.Literal.AsText()
            : "";

    private static bool HasRunUnits(ActionProgram program) =>
        program.Steps.SelectMany(step => step.SelfAndDescendants())
            .Any(step => step.Unit is "run.start" or "run.wait" or "run.stop");

    public static Dictionary<string, object?> StagingRun(string draftId, string? startPath,
        string? stopBeforePath, string? expectedRevision, JsonElement? inputs)
    {
        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → AI 接入 打开「允许 AI 真跑」。");

        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法试运行");

        if (!string.IsNullOrWhiteSpace(expectedRevision) && snapshot.Revision != null &&
            !string.Equals(expectedRevision.Trim(), snapshot.Revision, StringComparison.OrdinalIgnoreCase))
            throw new DraftConflictException("草稿内容已被改动（期望的 revision 与当前不一致），先重新读取");

        // 试运行整段独占输入：run.start 拉起的子运行会等父运行持有的输入闸，父子互锁。
        // 与 AllowRealRun 无关，一律拒绝；草稿可以保存，让用户手动跑。
        if (HasRunUnits(snapshot.Program))
            throw new AiToolException("run_in_trial_disabled",
                "草稿里有「启动动作 / 等待运行 / 停止运行」：试运行不能拉起或等待其它运行。先保存，再由用户手动运行。");

        if (snapshot.Meta.Kind == DraftKind.subaction)
            return StagingRunSubAction(snapshot, startPath, stopBeforePath, inputs);

        var validation = ActionValidator.Validate(snapshot.Program, snapshot.Revision, DraftStore.FilesDir(draftId),
            draftCheck: true);
        var assetIssues = DraftStore.ValidateAssets(draftId);
        var allIssues = validation.Issues
            .Concat(assetIssues)
            .Concat(ScriptIssues(snapshot.Program, draftId))
            .ToList();
        if (allIssues.Any(i => i.Severity == IssueSeverity.error))
        {
            var errors = allIssues.Where(i => i.Severity == IssueSeverity.error).Take(5).ToList();
            string detail = string.Join("；", errors.Select(i => $"{i.Label}{i.Message}"));
            throw new AiToolException("check_failed", $"静态校验有 {errors.Count} 个 error，先修好再试运行：{detail}");
        }

        // 分步真跑：校验起点 / 停止点真的存在，别让一次笔误变成「整份跑完」。
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(snapshot.Program.Steps, "/steps", "", 1, steps);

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

        string name = string.IsNullOrWhiteSpace(snapshot.Program.Name)
            ? snapshot.Meta.Title ?? "AI 草稿"
            : snapshot.Program.Name;

        // 草稿里的图写在 files/x.png：把草稿目录当资源根，试运行就不用写绝对路径。
        var run = AiRuns.Start(draftId, name, snapshot.Program.Clone(), start,
            DraftStore.FilesDir(draftId), notify: false,
            source: RunSource.Mcp, initialVariables: ParseInputs(inputs),
            stopBeforePath: stop);

        if (run == null)
            throw new AiToolException("busy", "已有自动化正在运行，等它结束再试（不排队，避免两套键鼠注入打架）");

        return new Dictionary<string, object?>
        {
            ["runId"] = run.Id,
            ["draftId"] = draftId,
            ["state"] = run.State,
            ["revision"] = snapshot.Revision,
            ["startPath"] = start,
            ["stopBeforePath"] = stop,
        };
    }

    private static Dictionary<string, object?> StagingRunSubAction(DraftSnapshot snapshot,
        string? startPath, string? stopBeforePath, JsonElement? inputs)
    {
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法试运行");

        string id = DraftStore.SubActionIdOf(snapshot.Meta);
        SubActionDef def = SubActionDraft.ToDef(snapshot.Program, id);
        IReadOnlyDictionary<string, Value>? parsedInputs = ParseInputs(inputs);

        try { SubActionDraftRunner.ValidateInputs(def, parsedInputs); }
        catch (ActionException ex) { throw new AiToolException("invalid_inputs", ex.Message); }

        string? start, stop;
        try { (start, stop) = SubActionDraftRunner.ResolveRange(def.Steps, startPath, stopBeforePath); }
        catch (ActionException ex) { throw new AiToolException("invalid_path", ex.Message); }

        var check = SubActionDraftRunner.Check(snapshot);
        if (!check.Ok)
        {
            var errors = check.Issues.Where(i => i.Severity == IssueSeverity.error).Take(5).ToList();
            string detail = string.Join("；", errors.Select(i => $"{i.Label}{i.Message}"));
            throw new AiToolException("check_failed", $"静态校验有 {errors.Count} 个 error，先修好再试运行：{detail}");
        }

        AiRun? run;
        try
        {
            run = SubActionDraftRunner.Start(snapshot, parsedInputs, start, stop,
                notify: false, source: RunSource.Mcp);
        }
        catch (ActionException ex) when (ex.Message.Contains("需要人操作", StringComparison.Ordinal))
        {
            throw new AiToolException("needs_human", ex.Message);
        }
        catch (ActionException ex)
        {
            throw new AiToolException("check_failed", ex.Message);
        }

        if (run == null)
            throw new AiToolException("busy", "已有自动化正在运行，等它结束再试（不排队，避免两套键鼠注入打架）");

        return new Dictionary<string, object?>
        {
            ["runId"] = run.Id,
            ["draftId"] = snapshot.Meta.Id,
            ["kind"] = snapshot.Meta.Kind.ToString(),
            ["state"] = run.State,
            ["revision"] = snapshot.Revision,
            ["startPath"] = start,
            ["stopBeforePath"] = stop,
            ["outputs"] = AiRuns.OutputsOf(run),
        };
    }

    public static Dictionary<string, object?> RunOutput(string runId, int cursor, int limit)
    {
        var (run, items, next, hasMore) = AiRuns.Read(runId, cursor, limit);
        if (run == null) throw new AiToolException("not_found", $"试运行记录不存在：{runId}");

        return new Dictionary<string, object?>
        {
            ["runId"] = run.Id,
            ["draftId"] = run.DraftId,
            ["name"] = run.Name,
            ["state"] = run.State,
            ["finished"] = run.Finished,
            ["steps"] = run.Steps,
            ["elapsedMs"] = Math.Round(run.ElapsedMs),
            ["error"] = run.Error,
            ["outputs"] = AiRuns.OutputsOf(run),
            ["traces"] = items.Select(item => new Dictionary<string, object?>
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
            }).ToList(),
            ["next"] = next,
            ["hasMore"] = hasMore,
            ["truncated"] = run.TracesTruncated,
        };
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
