using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 运行 Python 代码（<c>script.python</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 代码走标准输入交给 <c>python -X utf8 -u -</c>：不落临时 .py，报错行号就是用户写的那一行，
/// 也没有需要清理的残留文件。UTF-8 模式让中文源码与输出都不依赖系统代码页。
/// </para>
/// <para>
/// 变量交换靠 <see cref="ScriptVars"/>：<c>LTOOLS_VARS_IN</c> 读全部变量（JSON，类型保留），
/// <c>LTOOLS_VARS_OUT</c> 写回（不写就什么都不变），与「AutoHotkey 脚本」的 <c>LT_Set</c> 同义。
/// </para>
/// <para>
/// 没有随包 Python：解释器按 指定 → <c>python.exe</c> → <c>py -3</c> 探测，都没有时给一句人话的报错。
/// </para>
/// </remarks>
public sealed class PythonScriptUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "script.python",
        Name = "Python 脚本",
        Category = "脚本",
        Icon = "script",
        Description = "运行 Python 代码；变量经环境变量 LTOOLS_VARS_IN / LTOOLS_VARS_OUT 的 JSON 交换。需要本机 CPython（interpreter 参数 / python.exe / py -3 探测），没装会按 precondition 失败",
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Required: true, Raw: true,
                Description: "Python 代码，原样执行（不解析 ${变量}）；"
                    + "读变量读 LTOOLS_VARS_IN 指向的 JSON，写回写到 LTOOLS_VARS_OUT"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "脚本的运行目录；留空 = LTools 目录"),
            new InputSpec("interpreter", "解释器", ValueKind.text, InputEditor.file,
                Advanced: true,
                Description: "留空 = 自动找 python.exe，其次 py -3；venv / conda 就指向它的 python.exe"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(ScriptHost.DefaultTimeoutMs), Advanced: true,
                Description: "0 / -1 = 不限制（按停止热键结束）；其余夹到 1–600000 毫秒",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = ScriptOutputs.Declare(),
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = args.Text("code");
        if (string.IsNullOrWhiteSpace(code)) throw new ActionException("脚本内容为空");

        int timeoutMs = Timeouts.Script(args, ScriptHost.DefaultTimeoutMs);

        ScriptRunResult result = ScriptHost.Run(ScriptLanguage.python, code,
            args.Text("interpreter"), args.Text("workdir"), timeoutMs,
            ctx.Scope, ProbeContext.Of(ctx));

        ScriptHost.Publish(ctx, result);
    }
}
