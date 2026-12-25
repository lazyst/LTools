using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>一组条件怎么合起来：全部满足（且）/ 任一满足（或）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConditionMatch
{
    /// <summary>全部满足（默认，等价于「且」）。</summary>
    all,

    /// <summary>任一满足（等价于「或」）。</summary>
    any,
}

/// <summary>
/// 一行比较：左值 + 比较方式 + 右值 + 取反。
/// </summary>
/// <remarks>
/// 「如果」「否则如果」「条件循环」共用这一个形状，比较语义仍只有
/// <see cref="FlowUnits.Compare.Test"/> 一处；条件和步骤参数无关（不在 <c>in</c> 里）。
/// 一元判断（为空 / 不为空 / 为真 / 为假）不用 <see cref="Right"/>；否定也可用显式比较方式，取反仍保留。
/// </remarks>
public sealed class ConditionRow
{
    [JsonPropertyName("left")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StepArg? Left { get; set; }

    /// <summary>比较方式（<see cref="FlowUnits.Compare.Ops"/> 里的英文键）。</summary>
    [JsonPropertyName("op")]
    public string Op { get; set; } = "";

    [JsonPropertyName("right")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StepArg? Right { get; set; }

    /// <summary>把这一行的比较结果取反。</summary>
    [JsonPropertyName("negate")]
    public bool Negate { get; set; }

    public static ConditionRow Of(StepArg? left, string op, StepArg? right = null, bool negate = false) =>
        new() { Left = left, Op = op, Right = right, Negate = negate };

    public ConditionRow Clone() => new()
    {
        Left = Left?.Clone(),
        Op = Op,
        Right = Right?.Clone(),
        Negate = Negate,
    };

    /// <summary>
    /// 空行：左值、右值都没填，比较方式也还是默认的「等于」。
    /// 编辑器里刚点「＋」加的那一行就是这样，保存时丢掉，别让它变成一条永远成立的条件。
    /// </summary>
    public bool IsBlank =>
        (Left == null || Left.IsEmpty)
        && (Right == null || Right.IsEmpty)
        && (Op.Trim().Length == 0 || Op.Trim().Equals("equals", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 一组条件：若干行 + 组合方式。<c>flow.if</c> / <c>flow.while</c> 的 <see cref="Step.When"/>、
/// <see cref="Branch.When"/> 都是它。
/// </summary>
/// <remarks>
/// 条件组不做嵌套：<c>A 且 (B 或 C)</c> 用嵌套的「如果」表达——「如果」本身已经能嵌套，
/// 再在条件里开第二个嵌套入口只会让编辑器和步骤文本多一层缩进。
/// </remarks>
public sealed class ConditionSet
{
    [JsonPropertyName("match")]
    public ConditionMatch Match { get; set; }

    [JsonPropertyName("rows")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<ConditionRow> Rows { get; } = new();

    public bool IsEmpty => Rows.Count == 0;

    public ConditionSet Clone()
    {
        var clone = new ConditionSet { Match = Match };
        foreach (ConditionRow row in Rows) clone.Rows.Add(row.Clone());
        return clone;
    }

    /// <summary>复制一份（目标已存在时用，比如把对话框里的条件写回原步骤）。</summary>
    public void CopyFrom(ConditionSet source)
    {
        Match = source.Match;
        Rows.Clear();
        foreach (ConditionRow row in source.Rows) Rows.Add(row.Clone());
    }
}

/// <summary>
/// 条件行的四行参数声明：编辑器（左值 / 比较方式 / 右值 / 取反）与知识包共用。
/// </summary>
/// <remarks>
/// 条件<b>不是</b>步骤参数（不在 <c>in</c> 里），所以不在 <see cref="UnitSpec.Inputs"/> 里声明；
/// 但「该填什么」的说明仍然只有这一份，别在编辑器里另写一套文案。
/// </remarks>
internal static class ConditionSpecs
{
    public static readonly InputSpec Left = new("left", "左值", Editor: InputEditor.condition, Required: true,
        Description: "要判断的值；判断变量请用右边的「▾ 来源」选变量，或写 ${变量名}。直接写一段文本会被当成文本比较");

    public static readonly InputSpec Op = new("op", "比较方式", ValueKind.text, InputEditor.enumList, Required: true,
        Default: Value.FromText("equals"), Options: FlowUnits.Compare.Ops,
        Description: "一元判断（为空 / 不为空 / 为真 / 为假）不用右值；否定也可用显式比较方式或勾「取反」");

    public static readonly InputSpec Right = new("right", "右值", Editor: InputEditor.condition,
        Description: "和左值比较的值；同样可以用「▾ 来源」选变量 / 取值结果");

    public static readonly InputSpec Negate = new("negate", "对结果取反", ValueKind.@bool, InputEditor.boolean,
        Default: Value.FromBool(false),
        Description: "勾上就把这一行比较的结论反过来");
}
