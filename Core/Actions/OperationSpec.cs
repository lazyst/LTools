namespace LTools.Core.Actions;

/// <summary>
/// 模块动作单元里的一个操作（<c>operation</c> 的一个取值）。
/// </summary>
/// <remarks>
/// <para>
/// 一个功能模块只注册一个 <see cref="IStepUnit"/>，模块内的操作全部放在唯一的
/// <c>operation</c> 枚举参数里；每个操作自己的可见参数、输出集合、Kind、人工判定、
/// 失败性质、只读 probe 资格、关键词与说明都在这张表里声明。
/// </para>
/// <para>
/// 这是**唯一来源**：<see cref="UnitSpec"/> 会从它派生 <c>operation</c> 的
/// <see cref="InputSpec"/>（Options / Labels / OptionParams / Default），调用方不要再手写一份。
/// </para>
/// </remarks>
/// <param name="Key">操作键（英文小驼峰，存入步骤的 <c>operation</c> 参数）。</param>
/// <param name="Label">操作中文名（必填，界面 / 摘要 / 卡片都用它）。</param>
/// <param name="Inputs">该操作专属的可见参数键（对应旧 OptionParams 的选项值列表；公共参数不用列，始终可见）。</param>
/// <param name="Outputs">该操作会写出的输出键（必须是单元 <see cref="UnitSpec.Outputs"/> 的子集）。</param>
/// <param name="Kind">该操作的种类：<see cref="UnitKind.pure"/> 可内联取值，action 是普通步骤。</param>
/// <param name="RequiresHuman">该操作是否整步停下来等人。</param>
/// <param name="Failures">该操作可能抛出的失败性质（至少含 unknown / precondition）。</param>
/// <param name="Probeable">该操作是否允许被 MCP 只读 probe 直接执行（必须 pure、不等人、无子步骤）。</param>
/// <param name="Keywords">搜索 / AI 检索关键词（至少一项）。</param>
/// <param name="Description">操作级说明（知识包摘要用）。</param>
/// <param name="Example">可选的示例 JSON（ActionProgram 文本，操作卡片用）。</param>
/// <param name="HumanWhen">
/// 条件型人工操作：参数键 → 触发等人等待的字面量值（全部规则满足才等人；缺省值取参数 Default；
/// 变量值判不了时按会等处理）。常用如截图 <c>mode</c> 为 <c>interactive</c> 时等待框选。
/// </param>
public sealed record OperationSpec(
    string Key,
    string Label,
    IReadOnlyList<string> Inputs,
    IReadOnlyList<string> Outputs,
    UnitKind Kind,
    bool RequiresHuman,
    IReadOnlyList<ActionErrorKind> Failures,
    bool Probeable,
    IReadOnlyList<string> Keywords,
    string Description,
    string? Example = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? HumanWhen = null)
{
    /// <summary>按大小写不敏感比较两个操作键。</summary>
    public bool Is(string? key) => string.Equals(Key, key, StringComparison.OrdinalIgnoreCase);
}
