using System;
using System.Text.RegularExpressions;

namespace LTools.Core.Actions;

/// <summary>
/// 改一个动作内子动作的 slug，并同步引用它的地方（<c>sub.run</c> / <c>tickAction</c> /
/// <c>ui.xaml</c> 里的 <c>sub:旧id</c>）。
/// </summary>
/// <remarks>
/// 本地子动作的 id 是动作内 slug；用户改 id 时引用必须一起改，否则运行期只会报「找不到子动作」。
/// 只改**字面量**：变量引用的 id 是运行期才知道的值，不能猜。
/// </remarks>
internal static class LocalSubActionRename
{
    /// <summary>返回改了多少处引用（不含 id 本身）。</summary>
    public static int Apply(ActionProgram program, string oldId, string newId)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));

        oldId = (oldId ?? "").Trim();
        newId = (newId ?? "").Trim();
        if (oldId.Length == 0 || newId.Length == 0) return 0;

        int changed = 0;
        foreach (Step step in ProgramWalker.AllSteps(program))
        {
            if (Rewrite(step, "subAction", oldId, newId)) changed++;
            if (Rewrite(step, "tickAction", oldId, newId)) changed++;

            if (!string.Equals(step.Unit, "ui.xaml", StringComparison.OrdinalIgnoreCase)) continue;
            if (!step.In.TryGetValue("xaml", out StepArg? arg)) continue;
            if (arg.Kind != StepArgKind.literal) continue;

            string text = arg.Literal.AsText();
            string replaced = Regex.Replace(text, $@"sub:{Regex.Escape(oldId)}\b", "sub:" + newId,
                RegexOptions.IgnoreCase);
            if (!string.Equals(text, replaced, StringComparison.Ordinal))
            {
                step.In["xaml"] = StepArg.FromText(replaced);
                changed++;
            }
        }

        return changed;
    }

    private static bool Rewrite(Step step, string key, string oldId, string newId)
    {
        if (!step.In.TryGetValue(key, out StepArg? arg)) return false;
        if (arg.Kind != StepArgKind.literal) return false;

        string text = arg.Literal.AsText().Trim();
        if (text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        if (!string.Equals(text, oldId, StringComparison.OrdinalIgnoreCase)) return false;

        step.In[key] = StepArg.FromText(newId);
        return true;
    }
}
