using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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

/// <summary>设置页「检测」找到的一条 Python：解释器路径 + 版本（跑不起来是空串）+ 来源（PATH / py 启动器 / 安装目录）。</summary>
internal sealed record PythonCandidate(string Path, string Version, string Source);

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

    /// <summary>Python 探测不到的报错文案（单元与「检查语法」共用，别写两份）。</summary>
    public const string PythonMissing =
        "找不到 Python：装一个（python.org 或 winget install Python.Python.3），"
        + "或在「解释器」里指向 python.exe（venv / conda 里的也行）";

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
    /// Python 的解释器与固定参数。优先级：步骤的「解释器」→ 设置里的默认解释器
    /// （<paramref name="globalDefault"/>，空 = 自动）→ PATH 里的 <c>python.exe</c> → Windows 的 <c>py -3</c>；
    /// 都没有返回 null（由调用方给一句人话的报错）。
    /// </summary>
    /// <remarks>
    /// 设置里那条**不在了只记警告并退回自动**：路径失效不该让所有 Python 动作一起报废。
    /// 每一级的 exe 都存在性检查（步骤填错要当场报，不能悄悄换成别的解释器去跑）。
    /// </remarks>
    public static (string Exe, string Args)? ResolvePython(string? interpreter = null,
        string? globalDefault = null)
    {
        if (!string.IsNullOrWhiteSpace(interpreter))
        {
            string exe = Environment.ExpandEnvironmentVariables(interpreter.Trim().Trim('"'));
            if (!File.Exists(exe))
                throw ActionErrors.Precondition($"「解释器」指向的文件不存在：{exe}");
            return (exe, "-X utf8 -u -");
        }

        if (!string.IsNullOrWhiteSpace(globalDefault))
        {
            string exe = Environment.ExpandEnvironmentVariables(globalDefault.Trim().Trim('"'));
            if (File.Exists(exe)) return (exe, "-X utf8 -u -");
            AppLog.Warn("Action", $"设置里的 Python 解释器不在了，先按自动找：{exe}");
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

    /// <summary>这台机器上能用的 Python（设置页「检测」用）：路径 + 版本 + 来源，按出现顺序去重。</summary>
    /// <remarks>
    /// 三个来源：PATH 上的 <c>python.exe</c> / <c>python3.exe</c>、<c>py -0p</c>（启动器登记的安装）、
    /// 两个常见安装目录。版本靠真的跑一次 <c>python -c "print(sys.version…)"</c> ——
    /// Store 的别名 stub 会跑不起来，那就标成空白（界面显示「无法运行」）。
    /// </remarks>
    public static List<PythonCandidate> DetectPython()
    {
        var found = new List<(string Path, string Source)>();

        void Add(string? path, string source)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.GetFullPath(path.Trim().Trim('"')); }
            catch { return; }
            if (!File.Exists(full)) return;
            if (found.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase))) return;
            found.Add((full, source));
        }

        Add(FindOnPath("python.exe"), "PATH");
        Add(FindOnPath("python3.exe"), "PATH");

        string? launcher = FindOnPath("py.exe") ?? Path.Combine(Environment.SystemDirectory, "py.exe");
        if (File.Exists(launcher))
        {
            try
            {
                var outcome = CommandRunner.Run(new CommandRequest
                {
                    Command = $"\"{launcher}\" -0p",
                    Terminal = "direct",
                    Capture = true,
                    TimeoutMs = 10_000,
                    Label = "检测 Python",
                }, null);
                foreach (string path in ParsePyList(outcome.Stdout)) Add(path, "py 启动器");
            }
            catch
            {
                // 探测失败只说明这条来源没结果，其它来源照常。
            }
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string root in new[]
                 {
                     Path.Combine(local, "Programs", "Python"),
                     Path.Combine(programFiles, "Python"),
                 })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root))
                    Add(Path.Combine(dir, "python.exe"), "安装目录");
            }
            catch
            {
                // 目录没权限 / 读不了就跳过。
            }
        }

        return found
            .Select(f => new PythonCandidate(f.Path, ProbeVersion(f.Path), f.Source))
            .ToList();
    }

    /// <summary>
    /// 解析 <c>py -0p</c> 的输出：每行形如 <c> -V:3.14 *        C:\…\python.exe</c>。
    /// 只认「盘符开头、到 .exe 结束」这一段——版本标记与星号都不参与，安装路径带空格也不怕。
    /// </summary>
    public static List<string> ParsePyList(string? output)
    {
        var list = new List<string>();
        foreach (string line in (output ?? "").Split('\n'))
        {
            Match match = PyPathPattern.Match(line);
            if (match.Success) list.Add(match.Value.Trim());
        }

        return list;
    }

    /// <summary>跑一次解释器拿版本号；跑不起来返回空串（Store 别名 stub 就是这样）。</summary>
    public static string ProbeVersion(string exe)
    {
        try
        {
            string quoted = exe.Contains(' ') ? $"\"{exe}\"" : exe;
            var outcome = CommandRunner.Run(new CommandRequest
            {
                Command = $"{quoted} -X utf8 -c \"import sys;print(sys.version.split()[0])\"",
                Terminal = "direct",
                Capture = true,
                TimeoutMs = 10_000,
                Label = "检测 Python 版本",
            }, null);

            return outcome.ExitCode == 0 ? outcome.Stdout.Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static readonly Regex PyPathPattern =
        new(@"[A-Za-z]:\\[^\r\n]*?\.exe", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>PowerShell 版本选项：与「终端路径」的键一致（<c>auto</c> / <c>pwsh7</c> / <c>pwsh5</c>）。</summary>
    public static readonly IReadOnlyList<string> PowerShellVersionOptions = new[] { "auto", "pwsh7", "pwsh5" };

    /// <summary>PowerShell 版本选项的界面文案（脚本单元参数标签，不跟着终端页的短标签走）。</summary>
    public static readonly IReadOnlyDictionary<string, string> PowerShellVersionLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["auto"] = "自动（优先 PowerShell 7，其次 5.1）",
            ["pwsh7"] = "PowerShell 7（pwsh）",
            ["pwsh5"] = "Windows PowerShell 5.1（powershell.exe）",
        };

    public const string PowerShellAuto = "auto";
    public const string PowerShell7 = "pwsh7";
    public const string PowerShell51 = "pwsh5";

    public const string PowerShellMissing =
        "找不到 PowerShell：系统自带的 powershell.exe 也不在，这台机器的安装可能被裁掉了；"
        + "装一个 PowerShell 7，或确认 Windows PowerShell 5.1 完整后重试";

    public const string PowerShell7Missing =
        "找不到 PowerShell 7（pwsh.exe）：请安装 PowerShell 7 后重试，或把「PowerShell 版本」改回「自动」";

    public const string PowerShell51Missing =
        "找不到 Windows PowerShell 5.1（powershell.exe）：请确认系统自带的 Windows PowerShell 完整，"
        + "或把「PowerShell 版本」改回「自动」";

    /// <summary>版本探测与「终端路径」共用 <see cref="TerminalLauncher.Resolve"/>（PATH + 常见安装目录 + 配置覆盖）。</summary>
    private static Func<string, string?> _powerShellLocator = TerminalLauncher.Resolve;

    /// <summary>自测里替换 PowerShell 路径探测，不依赖本机装了哪个版本；用完 <see cref="IDisposable.Dispose"/> 还原。</summary>
    internal static IDisposable UsePowerShellLocatorForTests(Func<string, string?> locate)
    {
        Func<string, string?> previous = _powerShellLocator;
        _powerShellLocator = locate;
        return new RestoreScope(() => _powerShellLocator = previous);
    }

    private sealed class RestoreScope : IDisposable
    {
        private readonly Action _undo;
        public RestoreScope(Action undo) => _undo = undo;
        public void Dispose() => _undo();
    }

    /// <summary>把版本参数规范成 <c>auto</c> / <c>pwsh7</c> / <c>pwsh5</c>；空 = 自动，未知值按前置条件报错。</summary>
    public static string NormalizePowerShellVersion(string? raw)
    {
        string value = (raw ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0 || value == PowerShellAuto) return PowerShellAuto;
        if (value is PowerShell7 or PowerShell51) return value;
        throw ActionErrors.Precondition(
            $"不支持的 PowerShell 版本「{(raw ?? "").Trim()}」：可选自动（{PowerShellAuto}）/ "
            + $"PowerShell 7（{PowerShell7}）/ Windows PowerShell 5.1（{PowerShell51}）");
    }

    /// <summary>
    /// PowerShell：自动优先 pwsh 7，其次系统自带的 5.1；指定版本缺失按前置条件报错（不静默换另一个版本）。
    /// 路径探测与「终端路径」共用一份（<see cref="TerminalLauncher.Resolve"/>）。
    /// </summary>
    public static (string Exe, string Args) ResolvePowerShell(string? version = null,
        Func<string, string?>? locate = null)
    {
        string choice = NormalizePowerShellVersion(version);
        locate ??= _powerShellLocator;
        const string args = "-NoProfile -NonInteractive -Command -";

        if (choice is PowerShellAuto or PowerShell7)
        {
            string? pwsh7 = locate(PowerShell7);
            if (!string.IsNullOrWhiteSpace(pwsh7)) return (pwsh7, args);
            if (choice == PowerShell7) throw ActionErrors.Precondition(PowerShell7Missing);
        }

        if (choice is PowerShellAuto or PowerShell51)
        {
            string? pwsh5 = locate(PowerShell51);
            if (!string.IsNullOrWhiteSpace(pwsh5)) return (pwsh5, args);
            if (choice == PowerShell51) throw ActionErrors.Precondition(PowerShell51Missing);
        }

        throw ActionErrors.Precondition(PowerShellMissing);
    }

    /// <summary>
    /// 跑一段脚本：变量先落到 <c>in.json</c> 交给脚本，跑完把 <c>out.json</c> 读回作用域。
    /// 变量写回**在抛错之前**（与 AutoHotkey 脚本一致）：脚本跑到一半失败也能看它算到哪儿。
    /// </summary>
    public static ScriptRunResult Run(ScriptLanguage language, string code, string? interpreter,
        string? workdir, int timeoutMs, VariableScope scope, RunContext? ctx,
        string? powershellVersion = null)
    {
        (string Exe, string Args) tool = language switch
        {
            ScriptLanguage.python => ResolvePython(interpreter, AppState.PythonInterpreter)
                ?? throw ActionErrors.Precondition(PythonMissing),
            _ => ResolvePowerShell(powershellVersion),
        };

        Dictionary<string, string> env = ScriptVars.Prepare(scope.Flatten(), out string? varsDir);
        string outPath = env[ScriptVars.OutEnv];
        try
        {
            if (language == ScriptLanguage.python) PythonHelper.ApplyEnvironment(env);

            // 走参数数组：解释器路径带空格、启动器参数（py -3）都不经过 cmd 的引号规则。
            var argv = new List<string> { tool.Exe };
            argv.AddRange(tool.Args.Split(' ', StringSplitOptions.RemoveEmptyEntries));

            CommandOutcome outcome;
            try
            {
                outcome = CommandRunner.Run(new CommandRequest
                {
                    Args = argv,
                    Terminal = "direct",
                    Workdir = AppPaths.ResolveWorkdir(workdir),
                    Capture = true,
                    Stdin = code,
                    Env = env,
                    TimeoutMs = Math.Clamp(timeoutMs, 0, MaxTimeoutMs),
                    Label = language == ScriptLanguage.python ? "Python 脚本" : "PowerShell 脚本",
                }, ctx);
            }
            catch
            {
                // 超时 / 取消 / 解释器被杀：脚本可能已经 flush 过，先把 out.json 收回来再抛。
                CollectVars(outPath, scope);
                throw;
            }

            int written = CollectVars(outPath, scope);
            return new ScriptRunResult(outcome, written);
        }
        finally
        {
            // 变量里可能有密码这类东西：in.json / out.json 不留在盘上。
            ScriptVars.Cleanup(varsDir);
        }
    }

    private static int CollectVars(string outPath, VariableScope scope)
    {
        int written = ScriptVars.Collect(outPath, scope, out string? error);
        if (error != null)
            AppLog.Warn("Action", $"脚本写回的变量读不出来（{outPath}）：{error}");
        else if (written > 0)
            AppLog.Info("Action", $"脚本写回了 {written} 个变量");

        return written;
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
