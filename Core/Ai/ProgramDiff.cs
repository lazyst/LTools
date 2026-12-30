using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 草稿程序的结构差异：staging_diff 与 check 的来源差异共用一份，
/// 只比 program 的语义（步骤 / 参数 / 变量），不解析文件内容。
/// </summary>
internal static class ProgramDiff
{
    private static readonly HashSet<string> ProgramKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "name", "icon", "description", "resident", "allowMultipleInstances", "restart", "restartBackoffMs",
        "onRepeat", "onRepeatAction", "stepDefaults", "variables", "steps", "subActions",
    };

    private static readonly HashSet<string> StepKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "unit", "in", "out", "when", "body", "then", "elif", "else", "branches",
        "note", "disabled", "onFail", "delayMs", "retry", "retryDelayMs", "retryOn",
    };

    /// <summary>两个程序的结构差异（added / removed / changed / changes）。</summary>
    public static Dictionary<string, object?> Describe(ActionProgram? from, ActionProgram? to)
    {
        var changes = new List<object>();
        int added = 0, removed = 0, changed = 0;

        if (!string.Equals(from?.Name ?? "", to?.Name ?? "", StringComparison.Ordinal))
            changes.Add(Change("/name", "名称", "set", $"{from?.Name ?? ""} → {to?.Name ?? ""}"));
        if (!string.Equals(from?.Description ?? "", to?.Description ?? "", StringComparison.Ordinal))
            changes.Add(Change("/description", "说明", "set", "已更新"));
        if ((from?.AllowMultipleInstances ?? false) != (to?.AllowMultipleInstances ?? false))
            changes.Add(Change("/allowMultipleInstances", "运行实例", "set",
                $"允许动作并发多实例 {(from?.AllowMultipleInstances ?? false)} → {to?.AllowMultipleInstances ?? false}"));

        CompareStepDefaults(from?.StepDefaults, to?.StepDefaults, changes);
        CompareVariables(from, to, changes);

        CompareSteps(from?.Steps, to?.Steps, "/steps", changes, ref added, ref removed, ref changed);

        return new Dictionary<string, object?>
        {
            ["from"] = from?.Name ?? "",
            ["to"] = to?.Name ?? "",
            ["fromSteps"] = Count(from),
            ["toSteps"] = Count(to),
            ["added"] = added,
            ["removed"] = removed,
            ["changed"] = changed,
            ["changes"] = changes.Take(80).ToList(),
            ["truncated"] = changes.Count > 80,
        };
    }

    private static void CompareStepDefaults(ActionStepDefaults? before, ActionStepDefaults? after,
        List<object> changes)
    {
        if (before == null || after == null) return;
        if (before.OnFail != after.OnFail)
            changes.Add(Change("/stepDefaults/onFail", "步骤默认选项", "set",
                $"失败时 {before.OnFail} → {after.OnFail}"));
        if (before.DelayMs != after.DelayMs)
            changes.Add(Change("/stepDefaults/delayMs", "步骤默认选项", "set",
                $"执行后等待 {before.DelayMs} → {after.DelayMs} 毫秒"));
        if (before.Retry != after.Retry)
            changes.Add(Change("/stepDefaults/retry", "步骤默认选项", "set",
                $"失败时重试 {before.Retry} → {after.Retry} 次"));
        if (before.RetryDelayMs != after.RetryDelayMs)
            changes.Add(Change("/stepDefaults/retryDelayMs", "步骤默认选项", "set",
                $"重试间隔 {before.RetryDelayMs} → {after.RetryDelayMs} 毫秒"));
    }

    private static void CompareVariables(ActionProgram? from, ActionProgram? to, List<object> changes)
    {
        var before = (from?.Variables ?? new List<VariableDef>())
            .ToDictionary(v => v.Key, StringComparer.OrdinalIgnoreCase);
        var after = (to?.Variables ?? new List<VariableDef>())
            .ToDictionary(v => v.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var pair in after)
        {
            if (!before.ContainsKey(pair.Key))
            {
                changes.Add(Change("/variables", "变量", "add", pair.Key));
                continue;
            }

            VariableDef old = before[pair.Key];
            if (old.Type != pair.Value.Type)
                changes.Add(Change("/variables/" + pair.Key, "变量", "set", $"{pair.Key}: {old.Type} → {pair.Value.Type}"));
        }

        foreach (string key in before.Keys.Where(key => !after.ContainsKey(key)))
            changes.Add(Change("/variables", "变量", "remove", key));
    }

    private static void CompareSteps(IReadOnlyList<Step>? from, IReadOnlyList<Step>? to,
        string path, List<object> changes, ref int added, ref int removed, ref int changed)
    {
        from ??= Array.Empty<Step>();
        to ??= Array.Empty<Step>();

        int max = Math.Max(from.Count, to.Count);
        for (int i = 0; i < max; i++)
        {
            string itemPath = $"{path}/{i}";
            if (i >= from.Count)
            {
                Step step = to[i];
                added++;
                changes.Add(Change(itemPath, "步骤", "add", $"{step.Unit} {NameOf(step)}"));
                continue;
            }

            if (i >= to.Count)
            {
                Step step = from[i];
                removed++;
                changes.Add(Change(itemPath, "步骤", "remove", $"{step.Unit} {NameOf(step)}"));
                continue;
            }

            Step before = from[i], after = to[i];
            string beforeKey = $"{before.Unit}|{before.In.Count}|{before.Out.Count}|{before.Note}|{before.Disabled}|{before.OnFail}|{before.DelayMs}|{before.Retry}|{before.RetryDelayMs}|{before.RetryOn}";
            string afterKey = $"{after.Unit}|{after.In.Count}|{after.Out.Count}|{after.Note}|{after.Disabled}|{after.OnFail}|{after.DelayMs}|{after.Retry}|{after.RetryDelayMs}|{after.RetryOn}";

            if (!string.Equals(beforeKey, afterKey, StringComparison.Ordinal))
            {
                changed++;
                changes.Add(Change(itemPath, "步骤", "set", $"{before.Unit} → {after.Unit}"));
            }

            CompareArgs(before, after, itemPath, changes);
            CompareSteps(before.Then, after.Then, itemPath + "/then", changes, ref added, ref removed, ref changed);
            CompareSteps(before.Else, after.Else, itemPath + "/else", changes, ref added, ref removed, ref changed);
            CompareSteps(before.Body, after.Body, itemPath + "/body", changes, ref added, ref removed, ref changed);

            int elif = Math.Max(before.Elif.Count, after.Elif.Count);
            for (int b = 0; b < elif; b++)
            {
                IReadOnlyList<Step>? left = b < before.Elif.Count ? before.Elif[b].Steps : null;
                IReadOnlyList<Step>? right = b < after.Elif.Count ? after.Elif[b].Steps : null;
                CompareSteps(left, right, $"{itemPath}/elif{b + 1}", changes, ref added, ref removed, ref changed);
            }

            int branches = Math.Max(before.Branches.Count, after.Branches.Count);
            for (int b = 0; b < branches; b++)
            {
                IReadOnlyList<Step>? left = b < before.Branches.Count ? before.Branches[b].Steps : null;
                IReadOnlyList<Step>? right = b < after.Branches.Count ? after.Branches[b].Steps : null;
                CompareSteps(left, right, $"{itemPath}/branches/{b}", changes, ref added, ref removed, ref changed);
            }
        }
    }

    private static void CompareArgs(Step before, Step after, string path, List<object> changes)
    {
        foreach (var pair in after.In)
        {
            if (!before.In.TryGetValue(pair.Key, out StepArg? old))
            {
                changes.Add(Change($"{path}/in/{pair.Key}", "参数", "add", pair.Key));
                continue;
            }

            if (!SameArg(old, pair.Value))
                changes.Add(Change($"{path}/in/{pair.Key}", "参数", "set", $"{pair.Key}: {Show(old)} → {Show(pair.Value)}"));
        }

        foreach (string key in before.In.Keys.Where(key => !after.In.ContainsKey(key)))
            changes.Add(Change($"{path}/in/{key}", "参数", "remove", key));

        foreach (var pair in after.Out)
        {
            if (!before.Out.TryGetValue(pair.Key, out string? old))
                changes.Add(Change($"{path}/out/{pair.Key}", "输出", "add", $"{pair.Key} → {pair.Value}"));
            else if (!string.Equals(old, pair.Value, StringComparison.Ordinal))
                changes.Add(Change($"{path}/out/{pair.Key}", "输出", "set", $"{pair.Key}: {old} → {pair.Value}"));
        }

        foreach (string key in before.Out.Keys.Where(key => !after.Out.ContainsKey(key)))
            changes.Add(Change($"{path}/out/{key}", "输出", "remove", key));
    }

    private static bool SameArg(StepArg left, StepArg right) =>
        string.Equals(JsonSerializer.Serialize(left, DraftStore.Json),
            JsonSerializer.Serialize(right, DraftStore.Json), StringComparison.Ordinal);

    private static string Show(StepArg arg) => arg.Kind == StepArgKind.variable
        ? "${" + arg.VariablePath + "}"
        : arg.Literal.AsText();

    private static Dictionary<string, object?> Change(string path, string kind, string change, string detail) => new()
    {
        ["path"] = path,
        ["kind"] = kind,
        ["change"] = change,
        ["detail"] = detail,
    };

    private static string NameOf(Step step) =>
        StepRegistry.Default.TryGet(step.Unit, out IStepUnit unit) ? unit.Spec.Name : step.Unit;

    private static int Count(ActionProgram? program) =>
        program == null ? 0 : program.Steps.SelectMany(step => step.SelfAndDescendants()).Count();

    /// <summary>未知键（会被反序列化静默丢掉）：顶层 + 每个步骤。返回人话路径。</summary>
    public static List<string> UnknownKeys(JsonElement root)
    {
        var warnings = new List<string>();
        JsonElement program = root;
        if (root.ValueKind == JsonValueKind.String)
        {
            string text = root.GetString() ?? "";
            try
            {
                using var doc = JsonDocument.Parse(text);
                WalkUnknown(doc.RootElement, "/", warnings);
                return warnings;
            }
            catch (JsonException)
            {
                return warnings;
            }
        }

        WalkUnknown(program, "/", warnings);
        return warnings;
    }

    private static void WalkUnknown(JsonElement element, string path, List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Object) return;

        bool isProgram = path == "/";
        bool isStep = element.TryGetProperty("unit", out _);
        var allowed = isProgram ? ProgramKeys : isStep ? StepKeys : null;
        if (allowed != null)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!allowed.Contains(property.Name))
                    warnings.Add($"{path.TrimEnd('/')} 未知键「{property.Name}」（会被忽略）");
            }
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            string childPath = path == "/" ? "/" + property.Name : path + "/" + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object)
                WalkUnknown(property.Value, childPath, warnings);
            else if (property.Value.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                        WalkUnknown(item, $"{childPath}/{index}", warnings);
                    index++;
                }
            }
        }
    }
}
