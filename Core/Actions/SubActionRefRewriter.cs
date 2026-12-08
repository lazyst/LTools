using System.Text.RegularExpressions;
using LTools.Features.Web;

namespace LTools.Core.Actions;

/// <summary>
/// 按 id 映射改写步骤里的子动作引用：<c>sub.run</c> / <c>tickAction</c> / <c>ui.xaml</c> 的
/// <c>sub:&lt;id&gt;</c>。只改字面量；变量拼出来的运行期才知道。
/// </summary>
internal static class SubActionRefRewriter
{
    /// <summary>改写一个动作体（含动作内子动作）。<paramref name="skipIds"/> 里的 id 是本地子动作，不参与全局映射。</summary>
    public static int Apply(ActionProgram program, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(map);
        if (map.Count == 0) return 0;

        int changed = 0;
        foreach (Step step in ProgramWalker.AllSteps(program))
            changed += Rewrite(step, map, skipIds);
        return changed;
    }

    /// <summary>改写一个子动作定义里的步骤。</summary>
    public static int Apply(SubActionDef def, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(map);
        if (map.Count == 0) return 0;

        int changed = 0;
        foreach (Step step in ProgramWalker.AllSteps(def))
            changed += Rewrite(step, map, skipIds);
        return changed;
    }

    private static int Rewrite(Step step, IReadOnlyDictionary<string, string> map, ISet<string>? skipIds)
    {
        int changed = 0;
        if (RewriteLiteral(step, "subAction", map, skipIds)) changed++;
        if (RewriteLiteral(step, "tickAction", map, skipIds)) changed++;

        if (step.Unit.Equals("ui.web", StringComparison.OrdinalIgnoreCase))
        {
            if (!step.In.TryGetValue("ui", out StepArg? webArg) || webArg.Kind != StepArgKind.literal) return changed;

            string html = webArg.Literal.AsText();
            string rewritten = WebAppDefinition.RewriteSubReferences(html, map, skipIds, out int hits);
            if (hits == 0) return changed;

            step.In["ui"] = StepArg.FromText(rewritten);
            return changed + hits;
        }

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) return changed;
        if (!step.In.TryGetValue("xaml", out StepArg? arg) || arg.Kind != StepArgKind.literal) return changed;

        string text = arg.Literal.AsText();
        string replaced = text;
        foreach (var pair in map)
        {
            if (string.Equals(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase)) continue;
            if (skipIds != null && skipIds.Contains(pair.Key)) continue;
            replaced = Regex.Replace(replaced,
                $@"sub:{Regex.Escape(pair.Key)}(?![A-Za-z0-9_\-])",
                "sub:" + pair.Value, RegexOptions.IgnoreCase);
        }

        if (string.Equals(text, replaced, StringComparison.Ordinal)) return changed;
        step.In["xaml"] = StepArg.FromText(replaced);
        return changed + 1;
    }

    private static bool RewriteLiteral(Step step, string key, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds)
    {
        if (!step.In.TryGetValue(key, out StepArg? arg) || arg.Kind != StepArgKind.literal) return false;

        string text = arg.Literal.AsText().Trim();
        if (text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();

        if (skipIds != null && skipIds.Contains(text)) return false;
        if (!map.TryGetValue(text, out string? target) ||
            string.Equals(text, target, StringComparison.OrdinalIgnoreCase)) return false;

        step.In[key] = StepArg.FromText(target);
        return true;
    }
}
