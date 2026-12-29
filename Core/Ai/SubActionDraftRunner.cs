using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Running;

namespace LTools.Core.Ai;

/// <summary>
/// 公共子动作草稿的校验与试跑。MCP 与暂存区共用，避免两套「怎么跑子动作」。
/// </summary>
internal static class SubActionDraftRunner
{
    /// <summary>静态校验：子动作规则 + 草稿素材 + 脚本语法。</summary>
    public static ActionValidationResult Check(DraftSnapshot snapshot)
    {
        if (snapshot.Program == null)
            return new ActionValidationResult
            {
                Revision = snapshot.Revision,
                Issues = new List<ActionIssue>
                {
                    new("", "", "", "", snapshot.Error ?? "草稿内容不完整", IssueSeverity.error),
                },
            };

        string id = DraftStore.SubActionIdOf(snapshot.Meta);
        var validation = SubActionDraft.Validate(snapshot.Program, id, snapshot.Revision,
            DraftStore.FilesDir(snapshot.Meta.Id));

        return new ActionValidationResult
        {
            Revision = validation.Revision,
            Issues = validation.Issues
                .Concat(DraftStore.ValidateAssets(snapshot.Meta.Id))
                .Concat(AiToolHandlers.ScriptIssues(snapshot.Program, snapshot.Meta.Id))
                .ToList(),
        };
    }

    /// <summary>从草稿构造试跑定义；输入按方向校验，路径只允许顶层步骤。</summary>
    public static (SubActionDef Def, ActionProgram Program, string? StartPath, string? StopBeforePath)
        Prepare(DraftSnapshot snapshot, IReadOnlyDictionary<string, Value>? inputs,
            string? startPath, string? stopBeforePath)
    {
        if (snapshot.Program == null)
            throw new ActionException(snapshot.Error ?? "草稿内容不完整，无法试运行");

        string id = DraftStore.SubActionIdOf(snapshot.Meta);
        SubActionDef def = SubActionDraft.ToDef(snapshot.Program, id);
        ValidateInputs(def, inputs);
        (string? start, string? stop) = ResolveRange(def.Steps, startPath, stopBeforePath);
        CheckHuman(def.Steps, start, stop, DraftStore.FilesDir(snapshot.Meta.Id));

        ActionProgram program = SubActionDraft.BuildTestProgram(def, inputs);
        return (def, program, start, stop);
    }

    /// <summary>构造并启动一次试跑；<c>null</c> = 已有自动化在运行。</summary>
    public static AiRun? Start(DraftSnapshot snapshot, IReadOnlyDictionary<string, Value>? inputs,
        string? startPath, string? stopBeforePath, bool notify, RunSource source, string? resourceRoot = null)
    {
        var check = Check(snapshot);
        if (!check.Ok)
        {
            string detail = string.Join("；", check.Issues
                .Where(i => i.Severity == IssueSeverity.error)
                .Take(5)
                .Select(i => i.Label + i.Message));
            throw new ActionException($"静态校验没通过，先修好再试运行：{detail}");
        }

        (SubActionDef def, ActionProgram program, string? start, string? stop) =
            Prepare(snapshot, inputs, startPath, stopBeforePath);

        string name = string.IsNullOrWhiteSpace(program.Name) ? "子动作草稿" : program.Name;
        return AiRuns.Start(snapshot.Meta.Id, name, program, start,
            resourceRoot ?? DraftStore.FilesDir(snapshot.Meta.Id), notify, source,
            initialVariables: null, stopBeforePath: stop,
            allowReturn: true, outputKeys: SubActionDraft.OutputKeys(def));
    }

    /// <summary>把界面上的「变量名 → 值」写进声明为 input 的变量；未知键与缺失的必填项都直接报错。</summary>
    public static void ValidateInputs(SubActionDef def, IReadOnlyDictionary<string, Value>? inputs)
    {
        if (inputs != null && inputs.Count > 0)
        {
            var declared = new HashSet<string>(
                SubActionDraft.InputKeys(def), StringComparer.OrdinalIgnoreCase);
            var unknown = inputs.Keys
                .Where(key => !declared.Contains(key))
                .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unknown.Count > 0)
                throw new ActionException("子动作没有这些输入：" + string.Join("、", unknown));
        }

        // 与 ActionEngine.RunSubAction 同一条必填口径：试跑也得拦下缺的必填输入。
        var missing = new List<string>();
        foreach (VariableDef variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.input) continue;
            string key = variable.Key?.Trim() ?? "";
            if (key.Length == 0) continue;

            Value? value = null;
            bool provided = inputs != null && inputs.TryGetValue(key, out value);
            if (SubActionParams.IsMissingAtRuntime(variable, provided, provided ? value : null))
                missing.Add(key);
        }

        if (missing.Count > 0)
        {
            string label = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;
            throw new ActionException($"子动作「{label}」缺少必填参数：{string.Join("、", missing)}");
        }
    }

    /// <summary>只接受顶层 <c>/steps/N</c>；嵌套路径会让前面的控制流被跳过，等于什么都没跑。</summary>
    public static (string? Start, string? Stop) ResolveRange(IReadOnlyList<Step> steps,
        string? startPath, string? stopBeforePath)
    {
        int start = ParseTopLevel(startPath, steps.Count, "起点");
        int end = ParseTopLevel(stopBeforePath, steps.Count, "停止点");

        if (end < start)
            throw new ActionException("停止点在起点之前，这一步没有可执行的内容");

        return (start == 0 ? null : $"/steps/{start}",
                end == steps.Count ? null : $"/steps/{end}");
    }

    private static int ParseTopLevel(string? path, int count, string what)
    {
        path = (path ?? "").Trim();
        if (path.Length == 0) return what == "起点" ? 0 : count;

        const string prefix = "/steps/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(path[prefix.Length..], out int index) ||
            index < 0 || index >= count)
            throw new ActionException($"{what}只支持顶层步骤路径（如 /steps/2）：{path}");

        return index;
    }

    private static void CheckHuman(IReadOnlyList<Step> steps, string? startPath, string? stopPath,
        string? resourceRoot)
    {
        int start = startPath == null ? 0 : ParseTopLevel(startPath, steps.Count, "起点");
        int end = stopPath == null ? steps.Count : ParseTopLevel(stopPath, steps.Count, "停止点");

        for (int i = start; i < end; i++)
        {
            foreach (Step step in steps[i].SelfAndDescendants())
            {
                if (step.Disabled || !HumanSteps.MayWaitForUser(step, resourceRoot)) continue;
                throw new ActionException(
                    $"这一步需要人操作（第 {i + 1} 步 · {step.Unit}），MCP 不能真跑；写完后让用户手动验证。");
            }
        }
    }
}
