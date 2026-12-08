using LTools.Features.UserUi;
using LTools.Features.Web;

namespace LTools.Core.Actions;

/// <summary>
/// 从步骤里提取「引用了哪个子动作」：<c>sub.run</c>、<c>tickAction</c>、<c>ui.xaml</c> 的
/// <c>sub:&lt;id&gt;</c>。只认字面量；变量拼出来的运行期才知道。
/// </summary>
internal static class SubActionRefs
{
    public static IEnumerable<(string Id, string Where)> Of(ActionProgram? program)
    {
        if (program == null) yield break;

        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps)
            foreach (var reference in OfStep(step, label))
                yield return reference;

        foreach (SubActionDef local in program.SubActions)
        {
            steps.Clear();
            ProgramWalker.CollectSteps(local.Steps, "/steps", $"子动作「{NameOf(local)}」", 1, steps);
            foreach (var (step, _, label, _) in steps)
                foreach (var reference in OfStep(step, label))
                    yield return reference;
        }
    }

    public static IEnumerable<(string Id, string Where)> Of(SubActionDef? def)
    {
        if (def == null) yield break;

        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps)
            foreach (var reference in OfStep(step, label))
                yield return reference;
    }

    public static IEnumerable<(string Id, string Where)> OfStep(Step step, string label)
    {
        if (step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase))
        {
            string? id = ProgramWalker.LiteralText(step, "subAction")?.Trim();
            if (!string.IsNullOrEmpty(id)) yield return (id, label);
        }

        string tick = (ProgramWalker.LiteralText(step, "tickAction") ?? "").Trim();
        if (tick.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
            tick = tick[4..].Trim();
        if (tick.Length > 0) yield return (tick, $"{label} · 定时子动作");

        if (step.Unit.Equals("ui.web", StringComparison.OrdinalIgnoreCase))
        {
            string html = (ProgramWalker.LiteralText(step, "ui") ?? "").Trim();
            if (html.Length == 0) yield break;

            foreach (string id in WebAppDefinition.SubReferences(html))
                yield return (id, $"{label} · Web 应用事件");
            yield break;
        }

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) yield break;
        string xaml = (ProgramWalker.LiteralText(step, "xaml") ?? "").Trim();
        if (xaml.Length == 0) yield break;

        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            string text = action.Trim();
            if (!text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) continue;
            string id = text[4..].Trim();
            if (id.Length > 0) yield return (id, $"{label} · XAML 事件");
        }
    }

    private static string NameOf(SubActionDef def) =>
        string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;
}
