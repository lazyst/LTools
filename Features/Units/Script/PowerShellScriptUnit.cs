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
public sealed class PowerShellScriptUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "script.powershell",
        Name = "PowerShell 脚本",
        Category = "脚本",
        Icon = "script",
        Description = "运行 PowerShell 代码（优先 pwsh 7，其次系统自带 5.1）；变量经 LTOOLS_VARS_IN / LTOOLS_VARS_OUT 交换",
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Required: true, Raw: true,
                Description: "PowerShell 代码，原样执行（不解析 ${变量}）；"
                    + "读变量读 LTOOLS_VARS_IN 指向的 JSON，写回写到 LTOOLS_VARS_OUT"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "脚本的运行目录；留空 = LTools 目录"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(ScriptHost.DefaultTimeoutMs), Advanced: true,
                Description: "0 = 不限（按停止热键结束）；最多 1 小时",
                SpecialValues: SpecialValueList.Of(("不限制", "0", "按停止热键结束"))),
        },
        Outputs = ScriptOutputs.Declare(),
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = args.Text("code");
        if (string.IsNullOrWhiteSpace(code)) throw new ActionException("脚本内容为空");

        int timeoutMs = args.Has("timeoutMs")
            ? (int)Math.Clamp(Math.Round(args.Number("timeoutMs")), 0, ScriptHost.MaxTimeoutMs)
            : ScriptHost.DefaultTimeoutMs;

        ScriptRunResult result = ScriptHost.Run(ScriptLanguage.powershell, code,
            null, args.Text("workdir"), timeoutMs, ctx.Scope, ProbeContext.Of(ctx));

        ScriptHost.Publish(ctx, result);
    }
}
