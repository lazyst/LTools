using LTools.Features.UserUi;

namespace LTools.Core.Actions;

/// <summary>
/// 从步骤里提取「引用了哪个子动作」：<c>sub.run</c>、<c>tickAction</c>、<c>ui.xaml</c> 的
/// <c>sub:&lt;id&gt;</c>。只认字面量；变量拼出来的运行期才知道。
/// </summary>
/// <remarks>
/// <c>ui.xaml</c> 的内容可能在 <c>xamlFile</c> 指的文件里（相对资源根）。调用方能给资源根时就把文件读出来一起扫，
/// 否则「删子动作 / 导出依赖 / 改名」会漏掉文件里的引用——大界面正是最容易放文件里的一类。
/// </remarks>
internal static class SubActionRefs
{
    public static IEnumerable<(string Id, string Where)> Of(ActionProgram? program, string? resourceRoot = null)
    {
        if (program == null) yield break;

        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps)
            foreach (var reference in OfStep(step, program, label, resourceRoot))
                yield return reference;

        foreach (SubActionDef local in program.SubActions)
        {
            steps.Clear();
            ProgramWalker.CollectSteps(local.Steps, "/steps", $"子动作「{NameOf(local)}」", 1, steps);
            foreach (var (step, _, label, _) in steps)
                foreach (var reference in OfStep(step, program, label, resourceRoot))
                    yield return reference;
        }
    }

    public static IEnumerable<(string Id, string Where)> Of(SubActionDef? def, string? resourceRoot = null)
    {
        if (def == null) yield break;

        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps)
            foreach (var reference in OfStep(step, null, label, resourceRoot))
                yield return reference;
    }

    /// <summary>
    /// 一步里的引用。<paramref name="program"/> 非空时把动作内的名字解析成 id：
    /// 引用索引 / 删除提醒 / 改 id 都按真实子动作算，不把名字当成另一个子动作。
    /// </summary>
    public static IEnumerable<(string Id, string Where)> OfStep(Step step, ActionProgram? program, string label,
        string? resourceRoot = null)
    {
        if (step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase))
        {
            string? id = ProgramWalker.LiteralText(step, "subAction")?.Trim();
            if (!string.IsNullOrEmpty(id)) yield return (id, label);
        }

        string tick = (ProgramWalker.LiteralText(step, "tickAction") ?? "").Trim();
        if (tick.Length > 0)
        {
            string id = Resolve(program, tick);
            if (id.Length > 0) yield return (id, $"{label} · 定时子动作");
        }

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) yield break;

        string xaml = (ProgramWalker.LiteralText(step, "xaml") ?? "").Trim();
        foreach (var reference in FromXaml(xaml, program, label))
            yield return reference;

        // 界面放在文件里：与运行期同一个 UnitFile 解析，读不到就跳过（缺失由校验器报，这里不重复）。
        string? file = ProgramWalker.LiteralText(step, "xamlFile")?.Trim();
        if (string.IsNullOrEmpty(file) || file.Contains("${", StringComparison.Ordinal)) yield break;

        string? fromFile = UnitFile.TryRead(file, resourceRoot);
        if (fromFile == null) yield break;

        foreach (var reference in FromXaml(fromFile, program, label))
            yield return reference;
    }

    private static IEnumerable<(string Id, string Where)> FromXaml(string xaml, ActionProgram? program, string label)
    {
        if (string.IsNullOrWhiteSpace(xaml)) yield break;

        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            string text = action.Trim();
            if (!text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) continue;

            string id = Resolve(program, text);
            if (id.Length > 0) yield return (id, $"{label} · XAML 事件");
        }
    }

    /// <summary>引用文本 → 动作内子动作的 id；名字 / 歧义 / 找不到时原样返回。</summary>
    private static string Resolve(ActionProgram? program, string reference)
    {
        string key = SubActionRefResolver.Normalize(reference);
        LocalSubActionMatch local = SubActionRefResolver.ResolveLocal(program, key);
        return local.Def?.Id is { Length: > 0 } id ? id : key;
    }

    private static string NameOf(SubActionDef def) =>
        string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;
}
