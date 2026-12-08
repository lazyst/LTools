using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 需要人操作的步骤：MCP 真跑会一直等下去，所以 <c>ltools_staging_run</c> 开跑前拦住。
/// </summary>
/// <remarks>
/// 大部分是「整步都等人」；<c>ui.xaml</c> / <c>screen.capture</c> / <c>ui.textWindow</c> 只有某个模式才等，
/// 所以这里按 <c>mode</c>（以及 <c>ui.textWindow</c> 的 <c>wait</c>）字面量判。
/// 变量里拼出来的模式判不了，按默认（会等）处理。
/// </remarks>
internal static class HumanSteps
{
    public static bool IsHuman(Step step) => step.Unit switch
    {
        "browser.pick" or "file.select" or "ui.input" or "ui.confirm"
            or "ui.select" or "screen.pickPoint" => true,
        "ui.textWindow" => TextWindowIsHuman(step),
        "ui.xaml" => Mode(step) is null or "wait",
        "ui.web" => Mode(step) is null or "serve",
        "screen.capture" => Mode(step) is null or "interactive",
        _ => false,
    };

    private static bool TextWindowIsHuman(Step step)
    {
        // 不写 mode = 默认 show（默认不等）；wait 是变量时按会等保守处理。
        if (!step.In.TryGetValue("mode", out StepArg? arg)) return Flag(step, "wait") ?? true;
        // 变量里拼的 mode 判不了：按会等处理。
        if (arg is not { Kind: StepArgKind.literal }) return true;

        return arg.Literal.AsText().Trim().ToLowerInvariant() switch
        {
            "close" => false,
            "read" => true,
            "show" => Flag(step, "wait") ?? true,
            _ => true,
        };
    }

    private static string? Mode(Step step) =>
        step.In.TryGetValue("mode", out StepArg? arg) && arg is { Kind: StepArgKind.literal }
            ? arg.Literal.AsText().Trim().ToLowerInvariant()
            : null;

    private static bool? Flag(Step step, string key)
    {
        // 缺省 = false（ui.textWindow 的 wait 默认不勾）；变量里拼的判不了。
        if (!step.In.TryGetValue(key, out StepArg? arg)) return false;
        return arg is { Kind: StepArgKind.literal } ? arg.Literal.AsBool() : null;
    }
}
