using System.Text.RegularExpressions;

namespace LTools.Core.Actions;

/// <summary>
/// 按 id 映射改写步骤里的子动作引用：<c>sub.run</c> / <c>tickAction</c> / <c>ui.xaml</c> 的
/// <c>sub:&lt;id&gt;</c>。只改字面量；变量拼出来的运行期才知道。
/// </summary>
/// <remarks>
/// <c>ui.xaml</c> 的内容可能在 <c>xamlFile</c> 指的文件里：给了资源根就一起改写，
/// 否则「改了子动作 id、界面文件里还写着旧 id」会在运行期才炸。
/// </remarks>
internal static class SubActionRefRewriter
{
    /// <summary>改写一个动作体（含动作内子动作）。<paramref name="skipIds"/> 里的 id 是本地子动作，不参与全局映射。</summary>
    public static int Apply(ActionProgram program, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds = null, string? resourceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(map);
        if (map.Count == 0) return 0;

        int changed = 0;
        foreach (Step step in ProgramWalker.AllSteps(program))
            changed += Rewrite(step, map, skipIds, resourceRoot);
        return changed;
    }

    /// <summary>改写一个子动作定义里的步骤。</summary>
    public static int Apply(SubActionDef def, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds = null, string? resourceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(map);
        if (map.Count == 0) return 0;

        int changed = 0;
        foreach (Step step in ProgramWalker.AllSteps(def))
            changed += Rewrite(step, map, skipIds, resourceRoot);
        return changed;
    }

    private static int Rewrite(Step step, IReadOnlyDictionary<string, string> map, ISet<string>? skipIds,
        string? resourceRoot)
    {
        int changed = 0;
        if (RewriteLiteral(step, "subAction", map, skipIds)) changed++;
        if (RewriteLiteral(step, "tickAction", map, skipIds)) changed++;

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) return changed;

        if (step.In.TryGetValue("xaml", out StepArg? arg) && arg.Kind == StepArgKind.literal)
        {
            string text = arg.Literal.AsText();
            string replaced = RewriteText(text, map, skipIds, out int hits);
            if (hits > 0)
            {
                step.In["xaml"] = StepArg.FromText(replaced);
                changed += hits;
            }
        }

        // 界面放在文件里：运行期读的是文件，改写必须落到文件上。
        // 内联空着、只给 xamlFile 是最常见的写法，别让上面的内联分支把它跳过。
        string? file = ProgramWalker.LiteralText(step, "xamlFile")?.Trim();
        if (string.IsNullOrEmpty(file) || file.Contains("${", StringComparison.Ordinal)) return changed;

        int fileHits = 0;
        if (UnitFile.TryRewrite(file, resourceRoot,
                source => RewriteText(source, map, skipIds, out fileHits)))
            changed += fileHits;

        return changed;
    }

    /// <summary>按 id 映射改一段文本；<paramref name="hits"/> 是改了几处。</summary>
    private static string RewriteText(string text, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds, out int hits)
    {
        string result = text;
        int count = 0;
        foreach (var pair in map)
        {
            if (string.Equals(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase)) continue;
            if (skipIds != null && skipIds.Contains(pair.Key)) continue;

            var pattern = new Regex($@"sub:{Regex.Escape(pair.Key)}(?![A-Za-z0-9_\-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            count += pattern.Matches(result).Count;
            result = pattern.Replace(result, _ => "sub:" + pair.Value);
        }

        hits = count;
        return result;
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
