using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 运行 PowerShell 代码（<c>script.powershell</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 代码走标准输入交给 <c>pwsh -NoProfile -NonInteractive -Command -</c>：不落临时 .ps1，
/// 也就没有「ps1 必须带 BOM 才认中文」这类编码坑；<c>-NoProfile</c> 让结果不受用户配置干扰。
/// 解释器优先 pwsh 7，没有就用系统自带的 5.1——所以这个单元不需要用户装任何东西。
/// </para>
/// <para>
/// 变量交换与「Python 脚本」完全一样（<see cref="ScriptVars"/>）：<c>LTOOLS_VARS_IN</c> 读、
/// <c>LTOOLS_VARS_OUT</c> 写回，与「AutoHotkey 脚本」的 <c>LT_Set</c> 同义。
/// </para>
/// </remarks>
public sealed class PowerShellScriptUnit : IStepUnit, IValidatingUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "script.powershell",
        Name = "PowerShell 脚本",
        Category = "脚本",
        Icon = "script",
        Description = "运行 PowerShell 代码（默认自动优先 pwsh 7，其次系统自带 5.1；可固定版本；无需另装）；变量经 LTOOLS_VARS_IN / LTOOLS_VARS_OUT 交换",
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "PowerShell 代码，原样执行（不解析 ${变量}）；"
                    + "读变量读 LTOOLS_VARS_IN 指向的 JSON，写回写到 LTOOLS_VARS_OUT。与「代码文件」都给时以文件为准"),
            new InputSpec("codeFile", "代码文件", ValueKind.text, InputEditor.file,
                Description: "相对动作 files/（资源根）的 .ps1 文件；文件缺失即报前置条件错误。与「代码」至少填一个，两者都给时文件优先"),
            new InputSpec("version", "PowerShell 版本", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText(ScriptHost.PowerShellAuto),
                Options: ScriptHost.PowerShellVersionOptions,
                Labels: ScriptHost.PowerShellVersionLabels,
                Description: "自动 = 优先 PowerShell 7（pwsh），其次系统自带 5.1；5.1 适合依赖 .NET Framework / "
                    + "WindowsPowerShell 模块的脚本，7 才有新语法与跨平台模块。选了具体版本但本机缺失会报前置条件错误（装对应版本或改回自动）"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "脚本的运行目录；留空 = LTools 目录"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(ScriptHost.DefaultTimeoutMs), Advanced: true,
                Description: "0 / -1 = 不限制（按停止热键结束）；其余夹到 1–600000 毫秒",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = ScriptOutputs.Declare(),
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        ScriptSource.Code(ctx, "code", "codeFile", "代码", "代码文件",
            "脚本内容为空：填「代码」或「代码文件」其中一个");

        // 显式选了版本但本机缺失：校验阶段就说清（默认 / 没写版本保持旧行为，运行期才解析）。
        if (!ctx.Step.In.TryGetValue("version", out StepArg? arg) || arg.Kind != StepArgKind.literal)
            return;
        string version = arg.Literal.AsText();
        if (version.Contains("${", StringComparison.Ordinal)) return;
        try
        {
            ScriptHost.ResolvePowerShell(version);
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.precondition)
        {
            ctx.Error("version", ex.Message);
        }
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = ScriptSource.Read(ctx, args, "code", "codeFile", "PowerShell 脚本", "代码", "代码文件",
            "脚本内容为空：填「代码」或「代码文件」其中一个");

        int timeoutMs = Timeouts.Script(args, ScriptHost.DefaultTimeoutMs);

        ScriptRunResult result = ScriptHost.Run(ScriptLanguage.powershell, code,
            null, args.Text("workdir"), timeoutMs, ctx.Scope, ProbeContext.Of(ctx),
            args.Text("version"));

        ScriptHost.Publish(ctx, result);
    }
}
