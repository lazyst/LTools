using System;
using System.Collections.Generic;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>脚本单元支持的语言。</summary>
internal enum ScriptLanguage
{
    python,
    powershell,
}

/// <summary>一次脚本运行的结果。</summary>
internal readonly record struct ScriptRunResult(CommandOutcome Outcome, int VariablesWritten);

/// <summary>
/// 「Python 脚本」与「PowerShell 脚本」共用的那一层：解释器探测、代码走标准输入、变量交换。
/// </summary>
/// <remarks>
/// <para>
/// 两个动作单元都只是薄壳：各自的 <c>UnitSpec</c> + 一次 <see cref="Run"/> 调用。
/// 进程管理（捕获输出 / 杀进程树 / 停止热键 / UTF-8→OEM 解码）全部复用 <see cref="CommandRunner"/>，
/// 别在这里再写一套。
/// </para>
/// <para>
/// 代码走**标准输入**（<c>python -X utf8 -u -</c> / <c>pwsh -Command -</c>）：不落临时 .py / .ps1，
/// 报错里的行号就是用户写的那一行，也没有要清理的残留文件。
/// </para>
/// </remarks>
internal static class ScriptHost
{
    /// <summary>与「AutoHotkey 脚本」一致：默认一分钟，上限一小时。</summary>
    public const int DefaultTimeoutMs = 60_000;

    public const int MaxTimeoutMs = 3_600_000;

    /// <summary>在 PATH 里找可执行文件（返回完整路径；找不到返回 null）。</summary>
    public static string? FindOnPath(string exe, string? path = null)
    {
        string raw = path ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // PATH 里混进非法路径（空串 / 引号不配对）就跳过这一项。
            }
        }

        return null;
    }

    /// <summary>
    /// Python 的解释器与固定参数：显式指定的 exe → PATH 里的 <c>python.exe</c> → Windows 的 <c>py -3</c>；
    /// 都没有返回 null（由调用方给一句人话的报错）。
    /// </summary>
    public static (string Exe, string Args)? ResolvePython(string? interpreter = null)
    {
        if (!string.IsNullOrWhiteSpace(interpreter))
        {
            string exe = Environment.ExpandEnvironmentVariables(interpreter.Trim().Trim('"'));
            if (!File.Exists(exe))
                throw ActionErrors.Precondition($"「解释器」指向的文件不存在：{exe}");
            return (exe, "-X utf8 -u -");
        }

        string? python = FindOnPath("python.exe");
        if (python != null) return (python, "-X utf8 -u -");

        // Windows 的 py 启动器：真正的 python 3 要靠 `-3`（裸 py 可能落到 python 2 或报「找不到」）。
        string? launcher = FindOnPath("py.exe")
            ?? Path.Combine(Environment.SystemDirectory, "py.exe");
        if (!string.IsNullOrEmpty(launcher) && File.Exists(launcher))
            return (launcher, "-3 -X utf8 -u -");

        return null;
    }

    /// <summary>PowerShell：优先 pwsh 7，其次系统自带的 5.1（Windows 一定有）。</summary>
    public static (string Exe, string Args) ResolvePowerShell()
    {
        string? pwsh = FindOnPath("pwsh.exe");
        if (pwsh != null) return (pwsh, "-NoProfile -NonInteractive -Command -");

        string legacy = Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(legacy)) return (legacy, "-NoProfile -NonInteractive -Command -");

        string? viaPath = FindOnPath("powershell.exe");
        if (viaPath != null) return (viaPath, "-NoProfile -NonInteractive -Command -");

        throw ActionErrors.Precondition("找不到 PowerShell：系统自带的 powershell.exe 也不在，这台机器的安装可能被裁掉了");
    }

    /// <summary>
    /// 跑一段脚本：变量先落到 <c>in.json</c> 交给脚本，跑完把 <c>out.json</c> 读回作用域。
    /// 变量写回**在抛错之前**（与 AutoHotkey 脚本一致）：脚本跑到一半失败也能看它算到哪儿。
    /// </summary>
    public static ScriptRunResult Run(ScriptLanguage language, string code, string? interpreter,
        string? workdir, int timeoutMs, VariableScope scope, RunContext? ctx)
    {
        (string Exe, string Args) tool = language switch
        {
            ScriptLanguage.python => ResolvePython(interpreter) ?? throw ActionErrors.Precondition(
                "找不到 Python：装一个（python.org 或 winget install Python.Python.3），"
                + "或在「解释器」里指向 python.exe（venv / conda 里的也行）"),
            _ => ResolvePowerShell(),
        };

        Dictionary<string, string> env = ScriptVars.Prepare(scope.Flatten(), out string? varsDir);
        string outPath = env[ScriptVars.OutEnv];
        try
        {
            // 路径含空格才加引号：cmd /s /c 的引号规则对「本来就该原样」的路径更友好。
            string exe = tool.Exe.Contains(' ') ? $"\"{tool.Exe}\"" : tool.Exe;

            var outcome = CommandRunner.Run(new CommandRequest
            {
                Command = $"{exe} {tool.Args}",
                Terminal = "direct",
                Workdir = AppPaths.ResolveWorkdir(workdir),
                Capture = true,
                Stdin = code,
                Env = env,
                TimeoutMs = Math.Clamp(timeoutMs, 0, MaxTimeoutMs),
                Label = language == ScriptLanguage.python ? "Python 脚本" : "PowerShell 脚本",
            }, ctx);

            int written = ScriptVars.Collect(outPath, scope, out string? error);
            if (error != null)
                AppLog.Warn("Action", $"脚本写回的变量读不出来（{outPath}）：{error}");
            else if (written > 0)
                AppLog.Info("Action", $"脚本写回了 {written} 个变量");

            return new ScriptRunResult(outcome, written);
        }
        finally
        {
            // 变量里可能有密码这类东西：in.json / out.json 不留在盘上。
            ScriptVars.Cleanup(varsDir);
        }
    }

    /// <summary>失败时给一条能读的消息：退出码 + stderr 的最后几行（traceback 的重点在尾部）。</summary>
    public static string FailureText(ScriptRunResult result)
    {
        string stderr = (result.Outcome.Stderr ?? "").Trim();
        if (stderr.Length > MaxErrorChars)
            stderr = "…" + stderr[^MaxErrorChars..];

        return stderr.Length == 0
            ? $"脚本退出码 {result.Outcome.ExitCode}"
            : $"脚本退出码 {result.Outcome.ExitCode}：{Environment.NewLine}{stderr}";
    }

    /// <summary>
    /// 把结果写成这一步的输出；退出码非 0 就抛错（与「AutoHotkey 脚本」同一套语义：
    /// 脚本自己失败了，这一步就失败，要放行就把它设成「失败继续」）。
    /// 变量已经在 <see cref="Run"/> 里写回作用域了，所以失败前跑出来的结果也看得到。
    /// </summary>
    public static void Publish(StepContext ctx, ScriptRunResult result)
    {
        CommandOutcome outcome = result.Outcome;
        bool ok = outcome.ExitCode == 0;

        ctx.SetOutput("stdout", Value.FromText(outcome.Stdout));
        ctx.SetOutput("stderr", Value.FromText(outcome.Stderr));
        ctx.SetOutput("exit", Value.FromNumber(outcome.ExitCode));
        ctx.SetOutput("ok", Value.FromBool(ok));
        ctx.SetOutput("value", Value.Object(new[]
        {
            ("text", Value.FromText(outcome.Stdout)),
            ("stdout", Value.FromText(outcome.Stdout)),
            ("out", Value.FromText(outcome.Stdout)),
            ("stderr", Value.FromText(outcome.Stderr)),
            ("err", Value.FromText(outcome.Stderr)),
            ("exit", Value.FromNumber(outcome.ExitCode)),
            ("code", Value.FromNumber(outcome.ExitCode)),
            ("ok", Value.FromBool(ok)),
            ("vars", Value.FromNumber(result.VariablesWritten)),
        }));

        if (!ok) throw new ActionException(FailureText(result));
    }

    private const int MaxErrorChars = 2000;
}

/// <summary>脚本单元共用的输出声明（Python / PowerShell 与 AutoHotkey 的口径一致）。</summary>
internal static class ScriptOutputs
{
    public static OutputSpec[] Declare() => new[]
    {
        new OutputSpec("stdout", "标准输出", ValueKind.text, "output",
            Description: "脚本写到标准输出的内容"),
        new OutputSpec("stderr", "错误输出", ValueKind.text,
            Description: "脚本写到标准错误的内容；脚本正常运行时为空"),
        new OutputSpec("exit", "退出码", ValueKind.number,
            Description: "脚本进程的退出码，0 表示成功；非 0 会让这一步失败"),
        new OutputSpec("ok", "成功", ValueKind.@bool,
            Description: "脚本是否正常结束（退出码为 0；语法错误 / 运行时错误 / 超时都是否）"),
        new OutputSpec("value", "完整结果", ValueKind.@object,
            Description: "整步结果（文本 / 输出 / 退出码 / 写回的变量个数），一般不需要，除非要整体传给子动作"),
    };
}
