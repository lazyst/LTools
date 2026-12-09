using LTools.Core.Scripting;

namespace LTools.Core.Actions;

/// <summary>
/// 把脚本动作 <c>Main</c> 的参数同步进动作的变量表（**代码是唯一真相**）。
/// </summary>
/// <remarks>
/// <para>
/// 输入变量是按源码重建的：参数增删改都跟着代码走，顺序也按签名；非输入变量（local / output）原样保留。
/// 因此脚本动作的变量表在编辑器里只读——想加参数就改 <c>Main</c>，想加中间变量就用 <c>script.action</c>
/// 之外的步骤（或在代码里用局部变量）。
/// </para>
/// <para>
/// 同步不是运行的前提：<c>script.action</c> 运行期按参数名从变量表取值、缺了就用签名默认值，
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
        var existing = new Dictionary<string, VariableDef>(StringComparer.OrdinalIgnoreCase);
        foreach (VariableDef variable in program.Variables)
            if (variable.Direction == VariableDirection.input)
                existing.TryAdd(variable.Key, variable);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptParam param in entry.Params)
        {
            wanted.Add(param.Name);
            if (!existing.TryGetValue(param.Name, out VariableDef? variable))
            {
                changes.Add($"新增参数「{LabelOf(param)}」");
                continue;
            }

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

        foreach (var pair in existing)
            if (!wanted.Contains(pair.Key))
                changes.Add($"删除参数「{pair.Key}」（源码里已经没有）");

        return changes;
    }

    /// <summary>按源码重建输入变量。返回是否有改动。</summary>
    public static bool Apply(ActionProgram program, ScriptSignature signature)
    {
        IReadOnlyList<string> changes = Changes(program, signature);
        if (changes.Count == 0) return false;

        IReadOnlyList<ScriptParam> parameters = signature.EntryParams();
        var rest = program.Variables.Where(v => v.Direction != VariableDirection.input).ToList();

        program.Variables.Clear();
        foreach (ScriptParam param in parameters)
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
