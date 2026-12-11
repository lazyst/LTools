using LTools.Core.Scripting;

namespace LTools.Core.Actions;

/// <summary>
/// 把脚本动作 <c>Main</c> 的参数同步进动作的变量表（**代码是唯一真相**）。
/// </summary>
/// <remarks>
/// <para>
/// 输入变量是按源码重建的：参数增删改都跟着代码走，顺序也按签名；与参数同名的 local / output 丢弃，
/// 其余 local / output 原样保留。因此脚本动作的变量表在编辑器里只读——想加参数就改 <c>Main</c>，
/// 想加中间变量就用 <c>script.action</c> 之外的步骤（或在代码里用局部变量）。
/// </para>
/// <para>
/// 同步不是运行的前提：<c>script.action</c> 运行期按参数名从变量表取值、缺了或为空串时就用签名默认值，
/// 所以 MCP / AI 写的草稿没同步也能跑（只是参数框不会问）。同步的意义是让参数框、磁贴摘要、
/// 校验器都看到同一份声明。
/// </para>
/// </remarks>
internal static class ScriptParamsSync
{
    /// <summary>同步后的差异（给人看的短句）；空 = 已经一致。</summary>
    public static IReadOnlyList<string> Changes(ActionProgram program, ScriptSignature signature)
    {
        if (program == null || signature.Entry is not { } entry) return Array.Empty<string>();

        var changes = new List<string>();
        IReadOnlyList<ScriptParam> parameters = entry.Params;
        var parameterNames = new HashSet<string>(parameters.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

        // 按名字认参数，不看 direction：MCP / AI 写的变量不带 direction，按默认 local 落在同名条目上。
        var named = new Dictionary<string, VariableDef>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (VariableDef variable in program.Variables)
        {
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0) continue;
            if (!named.TryAdd(key, variable)) duplicates.Add(key);
        }

        foreach (ScriptParam param in parameters)
        {
            if (!named.TryGetValue(param.Name, out VariableDef? variable))
            {
                changes.Add($"新增参数「{LabelOf(param)}」");
                continue;
            }

            if (variable.Direction != VariableDirection.input)
                changes.Add($"变量「{param.Name}」与参数同名，按签名改成输入参数");
            if (variable.Type != param.Kind)
                changes.Add($"参数「{LabelOf(param)}」类型 {variable.Type} → {param.Kind}");
            if (!SameDefault(variable.Default, param))
                changes.Add($"参数「{LabelOf(param)}」默认值变了");
            if (!string.Equals(variable.Label, LabelOf(param), StringComparison.Ordinal))
                changes.Add($"参数「{LabelOf(param)}」的标题变了");
            if (!string.Equals(variable.Description, param.Description, StringComparison.Ordinal))
                changes.Add($"参数「{LabelOf(param)}」的说明变了");
            if (!string.Equals(variable.Options, param.OptionsText, StringComparison.Ordinal))
                changes.Add($"参数「{LabelOf(param)}」的选项变了");
            if (variable.MultiLine != param.MultiLine)
                changes.Add($"参数「{LabelOf(param)}」的「多行」变了");
        }

        foreach (var pair in named)
            if (!parameterNames.Contains(pair.Key) && pair.Value.Direction == VariableDirection.input)
                changes.Add($"删除参数「{pair.Key}」（源码里已经没有）");

        foreach (string key in duplicates)
            if (parameterNames.Contains(key))
                changes.Add($"删除与参数「{key}」同名的重复变量");

        return changes;
    }

    /// <summary>
    /// 与 <c>Main</c> 参数同名的 local / output 条目（重建后的那一条输入参数不算）。
    /// 这些条目运行时会盖掉参数值，保存时由 <see cref="Apply"/> 删掉。
    /// </summary>
    public static IReadOnlyList<(int Index, VariableDef Variable)> Conflicts(
        ActionProgram program, ScriptSignature signature)
    {
        if (program == null || signature.Entry is not { } entry) return Array.Empty<(int, VariableDef)>();

        var parameterNames = new HashSet<string>(
            entry.Params.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<(int Index, VariableDef Variable)>();
        for (int index = 0; index < program.Variables.Count; index++)
        {
            VariableDef variable = program.Variables[index];
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0 || !parameterNames.Contains(key)) continue;
            // 第一条 direction=input 就是参数本身；其余同名条目都与参数冲突。
            if (variable.Direction == VariableDirection.input && seen.Add(key)) continue;
            conflicts.Add((index, variable));
        }

        return conflicts;
    }

    /// <summary>按源码重建输入变量。返回是否有改动。</summary>
    public static bool Apply(ActionProgram program, ScriptSignature signature)
    {
        if (program == null || signature.Entry is not { } entry) return false;

        IReadOnlyList<string> changes = Changes(program, signature);
        if (changes.Count == 0) return false;

        var parameterNames = new HashSet<string>(
            entry.Params.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

        // 与参数同名的 local / output 一并丢掉：留着就是一条会盖掉参数的重复变量。
        // 源码里没有的旧 input 也丢掉（下面按签名重建）。
        var rest = program.Variables
            .Where(v => !parameterNames.Contains((v.Key ?? "").Trim()))
            .Where(v => v.Direction != VariableDirection.input)
            .ToList();

        program.Variables.Clear();
        foreach (ScriptParam param in entry.Params)
        {
            program.Variables.Add(new VariableDef
            {
                Key = param.Name,
                Type = param.Kind,
                Default = param.Default,
                Label = LabelOf(param),
                Description = param.Description,
                Options = param.OptionsText,
                MultiLine = param.MultiLine,
                Direction = VariableDirection.input,
            });
        }

        program.Variables.AddRange(rest);
        return true;
    }

    /// <summary>参数的显示名：属性里的标题优先，否则用参数名。</summary>
    public static string LabelOf(ScriptParam param) =>
        string.IsNullOrWhiteSpace(param.Label) ? param.Name : param.Label.Trim();

    private static bool SameDefault(Value? current, ScriptParam param)
    {
        if (current == null) return param.Default == null;
        if (param.Default == null) return false;
        return current.Kind == param.Default.Kind
               && string.Equals(current.AsText(), param.Default.AsText(), StringComparison.Ordinal);
    }
}
