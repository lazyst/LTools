using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 需要人操作的步骤：MCP 真跑会一直等下去，所以 <c>ltools_staging_run</c> 开跑前拦住。
/// </summary>
/// <remarks>
/// <para>
/// 判定只有一处：模块单元看操作的 <see cref="OperationSpec.RequiresHuman"/> 与
/// <see cref="OperationSpec.HumanWhen"/>（条件型按参数声明判，不再按单元键特判）；
/// 旧式单元回落 <see cref="UnitSpec.RequiresHuman"/>、条件型（<c>mode</c> / <c>wait</c>）
/// 与没写声明但默认一直等人的 <c>input.waitKey</c>。变量拼出来的操作 / 模式判不了，
/// 按「可能等人」处理。
/// </para>
/// <para>
/// 脚本里的调用由 <see cref="ScriptHumanSteps"/> 翻成伪步骤后走同一套判定，见 <see cref="MayWaitForUser"/>。
/// 判定只是提示：动作照常可存，MCP 真跑前拦下并回 <c>needs_human</c>。
/// </para>
/// </remarks>
internal static class HumanSteps
{
    /// <summary>整步会停下等人：只看单元 / 操作声明与条件参数，不读脚本源码（引擎按这条暂停预算）。</summary>
    public static bool IsHuman(Step step) => IsHuman(step, StepRegistry.Default);

    /// <summary>同 <see cref="IsHuman(Step)"/>，但可指定注册表（自测用）。</summary>
    internal static bool IsHuman(Step step, StepRegistry registry)
    {
        if (!registry.TryGet(step.Unit, out IStepUnit unit)) return false;
        UnitSpec spec = unit.Spec;

        if (spec.DeclaresOperations)
        {
            spec.ResolveOperation(step.In, out _, out OperationSpec? operation, out bool known);
            if (operation != null && known)
                return operation.RequiresHuman || HumanWhenMatches(spec, step, operation);
            // 操作是变量 / 未知值：只要模块里存在会等人的操作，就按保守口径处理。
            return spec.Operations.Any(item =>
                item.RequiresHuman || item.HumanWhen is { Count: > 0 });
        }

        return spec.RequiresHuman || Undeclared(spec.Key) || Conditional(step);
    }

    /// <summary>AI 判定：整步等人，或脚本源码里调了会等人的单元（写进草稿时就要提示）。</summary>
    public static bool MayWaitForUser(Step step, string? resourceRoot) =>
        IsHuman(step) || ScriptHumanSteps.IsHuman(step, resourceRoot);

    /// <summary>操作级条件型人工：参数值命中设定值即等人（变量 / 判不了按会等；缺省取参数 Default）。</summary>
    private static bool HumanWhenMatches(UnitSpec spec, Step step, OperationSpec operation)
    {
        if (operation.HumanWhen is not { Count: > 0 } rules) return false;

        foreach (var rule in rules)
        {
            string actual;
            if (step.In.TryGetValue(rule.Key, out StepArg? arg))
            {
                if (arg.Kind != StepArgKind.literal) return true;
                actual = arg.Literal.AsText().Trim();
            }
            else
            {
                InputSpec? input = spec.Inputs.FirstOrDefault(item =>
                    string.Equals(item.Key, rule.Key, StringComparison.OrdinalIgnoreCase));
                actual = input?.Default?.AsText().Trim() ?? "";
            }

            if (!rule.Value.Any(value => string.Equals(value, actual, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        return true;
    }

    /// <summary>整段动作里会等人的步骤：路径 / 标签与校验回执一致；禁用的步骤跳过。</summary>
    /// <param name="resourceRoot">草稿或动作的 <c>files/</c>；脚本 <c>sourceFile</c> 按它解析。</param>
    public static List<Dictionary<string, object?>> Report(ActionProgram? program, string? resourceRoot)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (program == null) return rows;

        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (var (step, path, label, _) in steps)
        {
            if (step.Disabled || !MayWaitForUser(step, resourceRoot)) continue;
            rows.Add(new Dictionary<string, object?>
            {
                ["path"] = path,
                ["label"] = label,
                ["unit"] = step.Unit,
            });
        }

        return rows;
    }

    /// <summary>旧式单元没写声明、但一定等人的情况（模块单元不走这里）。</summary>
    /// <remarks>
    /// <c>input.waitKey</c> 等的是用户按键，默认 <c>timeoutMs = 0</c> 一直等；它不是窗口，没有 mode / wait 可判，
    /// 所以按整步处理。改成声明会连带索引 / 卡片 / 探针白名单，超出「判定」这一层的范围。
    /// </remarks>
    private static bool Undeclared(string unit) => unit switch
    {
        "input.waitKey" => true,
        _ => false,
    };

    /// <summary>条件型：整步不等人，只有某个模式才等。依据是单元实现里的分支。</summary>
    private static bool Conditional(Step step) => step.Unit switch
    {
        "ui.textWindow" => TextWindow(step),
        // ui.xaml：只有 wait（默认）等关窗；show / close 立即返回（UserXamlUnit.Execute）。
        "ui.xaml" => Mode(step) is not ("show" or "close"),
        // screen.capture：interactive（默认，空串也算）等用户框选；其余模式直接取图（CaptureScreenUnit）。
        "screen.capture" => Mode(step) switch
        {
            "foreground" or "screen" or "rect" => false,
            _ => true,
        },
        _ => false,
    };

    /// <summary>
    /// ui.textWindow：read 等用户点确定；show 只有勾了 wait 才等；close 不等（TextWindowUnit.Execute）。
    /// 模式是变量时按会等处理；不写模式 = 默认 show，等不等看 wait。
    /// </summary>
    private static bool TextWindow(Step step)
    {
        if (!step.In.TryGetValue("mode", out StepArg? arg)) return Flag(step, "wait") ?? true;
        if (arg.Kind != StepArgKind.literal) return true;

        return arg.Literal.AsText().Trim().ToLowerInvariant() switch
        {
            "close" => false,
            "read" => true,
            "show" or "" => Flag(step, "wait") ?? true,
            _ => true,
        };
    }

    /// <summary>mode 的字面量（小写）；没写或不是字面量时返回 null（判不了）。</summary>
    private static string? Mode(Step step) =>
        step.In.TryGetValue("mode", out StepArg? arg) && arg.Kind == StepArgKind.literal
            ? arg.Literal.AsText().Trim().ToLowerInvariant()
            : null;

    /// <summary>布尔参数：缺省 = false（wait 默认不勾）；变量里拼的返回 null。</summary>
    private static bool? Flag(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg)
            ? arg.Kind == StepArgKind.literal ? arg.Literal.AsBool() : null
            : false;
}
