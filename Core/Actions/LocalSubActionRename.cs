using System.Text.RegularExpressions;

namespace LTools.Core.Actions;

/// <summary>
/// 改一个动作内子动作的 slug 或名字，并同步引用它的地方（<c>sub.run</c> / <c>tickAction</c> /
/// <c>ui.xaml</c> 里的 <c>sub:旧id</c> / <c>sub:旧名字</c>，含 <c>xamlFile</c> 指的文件）。
/// </summary>
/// <remarks>
/// 本地子动作的 id 是动作内 slug；用户改 id 时引用必须一起改，否则运行期只会报「找不到子动作」。
/// 只改**字面量**：变量引用的 id 是运行期才知道的值，不能猜。
/// </remarks>
internal static class LocalSubActionRename
{
    /// <summary>返回改了多少处引用（不含 id 本身）。</summary>
    public static int Apply(ActionProgram program, string oldId, string newId, string? resourceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(program);

        oldId = (oldId ?? "").Trim();
        newId = (newId ?? "").Trim();
        if (oldId.Length == 0 || newId.Length == 0) return 0;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [oldId] = newId,
        };
        return SubActionRefRewriter.Apply(program, map, resourceRoot: resourceRoot);
    }

    /// <summary>
    /// 改一个动作内子动作的**名字**：只改按名字引用它的 <c>ui.xaml</c> 事件（<c>sub:旧名</c>）
    /// 与 <c>tickAction</c>；按 id 引用的地方不动（id 没变）。界面在 <c>xamlFile</c> 里时改文件。
    /// </summary>
    public static int ApplyName(ActionProgram program, SubActionDef def, string oldName, string newName,
        string? resourceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(def);

        oldName = (oldName ?? "").Trim();
        newName = (newName ?? "").Trim();
        if (oldName.Length == 0 || newName.Length == 0) return 0;
        if (string.Equals(oldName, newName, StringComparison.Ordinal)) return 0;

        // 旧名字现在解析到的必须是这个子动作（id 优先规则由 ResolveLocal 保证）。
        LocalSubActionMatch match = SubActionRefResolver.ResolveLocal(program, oldName);
        if (!match.ByName || !ReferenceEquals(match.Def, def)) return 0;

        int changed = 0;
        Regex pattern = new($@"sub:{Regex.Escape(oldName)}(?![A-Za-z0-9_\-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        foreach (Step step in ProgramWalker.AllSteps(program))
        {
            if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) continue;

            if (step.In.TryGetValue("tickAction", out StepArg? tick) && tick.Kind == StepArgKind.literal)
            {
                string text = tick.Literal.AsText().Trim();
                if (SubActionRefResolver.Normalize(text).Length > 0
                    && string.Equals(SubActionRefResolver.Normalize(text), oldName, StringComparison.OrdinalIgnoreCase))
                {
                    step.In["tickAction"] = StepArg.FromText(newName);
                    changed++;
                }
            }

            if (step.In.TryGetValue("xaml", out StepArg? xaml) && xaml.Kind == StepArgKind.literal)
            {
                string source = xaml.Literal.AsText();
                string replaced = pattern.Replace(source, _ => "sub:" + newName);
                if (!string.Equals(source, replaced, StringComparison.Ordinal))
                {
                    step.In["xaml"] = StepArg.FromText(replaced);
                    changed += pattern.Matches(source).Count;
                }
            }

            // 界面在文件里：改名同样要落到文件上，否则按名字的引用会指向旧名字。
            string file = ProgramWalker.LiteralText(step, "xamlFile")?.Trim() ?? "";
            if (file.Length == 0 || file.Contains("${", StringComparison.Ordinal)) continue;

            int hits = 0;
            if (UnitFile.TryRewrite(file, resourceRoot, source =>
                {
                    hits = pattern.Matches(source).Count;
                    return pattern.Replace(source, _ => "sub:" + newName);
                }))
                changed += hits;
        }

        return changed;
    }
}
