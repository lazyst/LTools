using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 运行 AutoHotkey v2 脚本（<c>script.ahk</c>）。运行时随包分发，不要求用户预先安装 AHK。
/// </summary>
/// <remarks>
/// <para>
/// 脚本通过前言提供的三个函数与流程交互（见 <see cref="AhkRunner"/>）：
/// <c>LT_Var(name, default)</c> 读运行变量、<c>LT_Set(name, value)</c> 写回运行变量、
/// <c>LT_Print(text)</c> 往标准输出写一行。脚本里其余部分就是普通 AHK v2 代码。
/// </para>
/// <para>
/// 失败语义与其它步骤一致：抛 <see cref="ActionException"/>，消息里带用户代码的行号，
/// 由引擎加上「第 N 行「AutoHotkey 脚本」失败：」前缀，走同一条提示 / 轨迹链。
/// AHK 自己的错误弹窗已由前言的 <c>OnError</c> 抑制。
/// </para>
/// </remarks>
public sealed class AhkScriptUnit : IStepUnit, IValidatingUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "script.ahk",
        Name = "AutoHotkey 脚本",
        Category = "脚本",
        Icon = "script",
        Description = "运行 AutoHotkey v2 代码；LT_Var 读变量、LT_Set 写回变量、LT_Print 写到标准输出。零依赖：内置 runtime\\autohotkey，不需要本机安装 AutoHotkey",
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "AutoHotkey v2 代码，原样执行。与「代码文件」都给时以文件为准"),
            new InputSpec("codeFile", "代码文件", ValueKind.text, InputEditor.file,
                Description: "相对动作 files/（资源根）的 .ahk 文件；文件缺失即报前置条件错误。与「代码」至少填一个，两者都给时文件优先"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(60_000), Advanced: true,
                Description: "0 / -1 = 不限制（按停止热键结束）；其余夹到 1–600000 毫秒",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("stdout", "标准输出", ValueKind.text, "output",
                Description: "脚本用 LT_Print 输出的内容（每行一条）"),
            new OutputSpec("stderr", "错误输出", ValueKind.text,
                Description: "AutoHotkey 自己写到 stderr 的内容；脚本正常运行时为空"),
            new OutputSpec("exit", "退出码", ValueKind.number,
                Description: "脚本进程的退出码，0 表示成功"),
            new OutputSpec("ok", "成功", ValueKind.@bool,
                Description: "脚本是否正常结束（无语法错误 / 运行时错误 / 超时）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（含以上各项与 LT_Set 写回的变量），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx) =>
        ScriptSource.Code(ctx, "code", "codeFile", "代码", "代码文件",
            "脚本内容为空：填「代码」或「代码文件」其中一个");

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = ScriptSource.Read(ctx, args, "code", "codeFile", "AutoHotkey 脚本", "代码", "代码文件",
            "脚本内容为空：填「代码」或「代码文件」其中一个");

        int timeoutMs = Timeouts.Script(args, 60_000);

        var variables = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in ctx.Scope.Flatten())
            variables[pair.Key] = pair.Value;

        AhkRunResult result = AhkRunner.Run(
            code, variables, timeoutMs, args.Text("workdir"), ctx);

        // LT_Set 的语义就是「写运行变量」：与「设置变量」动作单元一样直接落到当前作用域，
        // 后续步骤用 ${名字} 就能取到；失败时也写，方便看脚本跑到哪一步。
        foreach (var pair in result.Variables)
            ctx.Scope.Set(pair.Key, Value.FromText(pair.Value));

        ctx.SetOutput("stdout", Value.FromText(result.Stdout));
        ctx.SetOutput("stderr", Value.FromText(result.Stderr));
        ctx.SetOutput("exit", Value.FromNumber(result.ExitCode));
        ctx.SetOutput("ok", Value.FromBool(result.Error == null));
        ctx.SetOutput("value", BuildValue(result));

        if (result.Error != null)
            throw result.TimedOut
                ? ActionErrors.Timeout(result.Error)
                : new ActionException(result.Error);
    }

    /// <summary>整步结果对象：命令结果的那套成员 + LT_Set 写回的变量。</summary>
    private static Value BuildValue(AhkRunResult result)
    {
        var members = new List<(string Key, Value Value)>
        {
            ("text", Value.FromText(result.Stdout)),
            ("stdout", Value.FromText(result.Stdout)),
            ("out", Value.FromText(result.Stdout)),
            ("stderr", Value.FromText(result.Stderr)),
            ("err", Value.FromText(result.Stderr)),
            ("exit", Value.FromNumber(result.ExitCode)),
            ("code", Value.FromNumber(result.ExitCode)),
            ("number", Value.FromNumber(result.ExitCode)),
            ("ok", Value.FromBool(result.Error == null)),
            ("found", Value.FromBool(result.Error == null)),
        };

        var seen = new HashSet<string>(members.Select(m => m.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var pair in result.Variables)
        {
            if (!seen.Add(pair.Key)) continue;
            members.Add((pair.Key, Value.FromText(pair.Value)));
        }

        return Value.Object(members.ToArray());
    }
}
