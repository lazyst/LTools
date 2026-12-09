namespace LTools.Core.Actions;

/// <summary>
/// 可选：动作单元自己的静态校验。只需要在「有专属规则」的单元上实现；
/// 没实现的单元完全走 <see cref="UnitSpec"/> 的通用规则，不受影响。
/// </summary>
/// <remarks>
/// 规则跟着单元走：新增一个带专属约束的单元时不需要再改 <see cref="ActionValidator"/> 的中央分支。
/// 接口刻意做成 <c>internal</c>：校验上下文里有 <see cref="ActionIssue"/> 等内部类型，不是插件面。
/// </remarks>
internal interface IValidatingUnit
{
    void ValidateStep(StepValidationContext ctx);
}

/// <summary>一次单步校验的上下文。</summary>
internal sealed class StepValidationContext
{
    public required ActionProgram Program { get; init; }

    public required Step Step { get; init; }

    public required UnitSpec Spec { get; init; }

    public required string Path { get; init; }

    public required string Label { get; init; }

    /// <summary>当前是否在子动作里（<c>flow.return</c> 合法）。</summary>
    public bool AllowReturn { get; init; }

    public required List<ActionIssue> Issues { get; init; }

    public Func<string, SubActionDef?>? ResolveSubAction { get; init; }

    /// <summary>这次校验的资源根（草稿 / 动作的 <c>files/</c>）；检查文件类参数用。</summary>
    public string? ResourceRoot { get; init; }

    /// <summary>这次校验的是暂存区里的草稿：草稿子动作（未采纳）也算数。</summary>
    public bool AllowDraftSubActions { get; init; }

    public void Error(string key, string message) =>
        Issues.Add(new ActionIssue(key.Length == 0 ? Path : $"{Path}/in/{key}", Label, Step.Unit, key,
            message, IssueSeverity.error));

    public void Warning(string key, string message) =>
        Issues.Add(new ActionIssue(key.Length == 0 ? Path : $"{Path}/in/{key}", Label, Step.Unit, key,
            message, IssueSeverity.warning));
}
