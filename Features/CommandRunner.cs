using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features;

/// <summary>一次命令执行的请求。</summary>
internal sealed class CommandRequest
{
    public string Command { get; init; } = "";

    /// <summary>
    /// 参数数组：<see cref="Command"/> 为空时第一项是可执行文件，其余按原样传给子进程。
    /// 不拼 cmd 字符串，空格 / 引号 / 空串都不会被二次解析。只支持 direct。
    /// </summary>
    public IReadOnlyList<string>? Args { get; init; }

    /// <summary>direct / pwsh7 / pwsh5 / cmd / gitbash / wslbash / wt。</summary>
    public string Terminal { get; init; } = "direct";

    public bool KeepWindow { get; init; }

    public string Workdir { get; init; } = "";

    /// <summary>
    /// 动作自己的目录（<c>actions/&lt;id&gt;</c> / <c>staging/&lt;id&gt;</c>）：相对 <see cref="Workdir"/> 先按它解析，
    /// 所以 <c>files</c> 在草稿与正式动作里是同一个目录。为空 = 只按 LTools 目录解析。
    /// </summary>
    public string? ActionDir { get; init; }

    /// <summary>相对 <see cref="Workdir"/> 按哪解析（用户可选的「解析基准」）。</summary>
    public WorkdirBase Basis { get; init; } = WorkdirBase.auto;

    /// <summary>
    /// 交给命令的标准输入（原样、UTF-8）。脚本单元把代码正文从这里喂给
    /// <c>python -X utf8 -u -</c> / <c>pwsh -Command -</c>，所以不必先建文件。只在捕获模式生效。
    /// </summary>
    public string? Stdin { get; init; }

    /// <summary>额外注入给子进程的环境变量（脚本的变量交换路径就靠它）。只在捕获模式生效。</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }

    /// <summary>
    /// 耐心上限（毫秒）：<c>&lt;= 0</c> = 没额外上限（有流程上下文时只认停止热键）。
    /// 关闭上下文时仍然受 <see cref="MaxCaptureMs"/> 兜底。
    /// </summary>
    public int TimeoutMs { get; init; }

    /// <summary>日志 / 报错里显示的名字。</summary>
    public string Label { get; init; } = "";

    /// <summary>true = 后台捕获输出（不打开终端）；false = 按终端路由打开。</summary>
    public bool Capture { get; init; }
}

/// <summary>一次命令执行的结果（只有 <see cref="Captured"/> 为真时输出才有效）。</summary>
internal sealed class CommandOutcome
{
    public bool Captured { get; init; }

    public string Stdout { get; init; } = "";

    public string Stderr { get; init; } = "";

    public int ExitCode { get; init; }
}

/// <summary>
/// 运行命令的共用实现：终端路由（复用 <see cref="TerminalLauncher"/>）或后台捕获输出。
/// 旧 <see cref="ActionExecutor"/> 与新的「运行命令」动作单元共用。
/// </summary>
internal static class CommandRunner
{
    /// <summary>单条输出最多保留的字符数（防止命令刷屏把内存吃满）。</summary>
    public const int MaxCapturedChars = 200_000;

    /// <summary>没有流程上下文时，捕获型命令的最长等待时间。</summary>
    public const int MaxCaptureMs = 10 * 60 * 1000;

    /// <summary>标准输入的上限：够贴一整个脚本，又不至于把大文件塞进配置。</summary>
    public const int MaxStdinChars = 1_000_000;

    private static readonly Encoding? OemEncoding = CreateOemEncoding();

    public static CommandOutcome Run(CommandRequest request, RunContext? ctx)
    {
        string cmd = (request.Command ?? "").Trim();
        IReadOnlyList<string>? argv = request.Args is { Count: > 0 } ? request.Args : null;
        if (cmd.Length == 0 && argv == null)
            throw new InvalidOperationException($"缺少要执行的命令: {request.Label}");

        if (argv != null && request.Terminal is not ("direct" or ""))
            throw new ActionException("参数数组只支持「直接运行」；走终端时请用 Command 文本");

        // 一处解析：捕获与终端两条路都用同一个工作目录（基准由「解析基准」参数决定）。
        string wd = AppPaths.ResolveWorkdir(request.Workdir, request.ActionDir, request.Basis);

        // 填了工作目录却不存在：直接报错。落在默认目录里跑只会得到「脚本找不到自己的文件」这种难查的失败。
        string rawWorkdir = (request.Workdir ?? "").Trim();
        if (rawWorkdir.Length > 0 && !Directory.Exists(wd))
            throw new ActionException($"工作目录不存在：{rawWorkdir}");

        if (request.Capture)
            return Capture(request, cmd, wd, ctx);

        if (argv != null)
        {
            StartArgs(argv, wd);
            return new CommandOutcome { Captured = false };
        }

        string terminal = request.Terminal ?? "direct";

        // direct / 空 terminal：走 ShellExecute（TerminalLauncher 的 direct 分支为 no-op）
        if (terminal == "direct" || terminal.Length == 0)
        {
            if (request.KeepWindow)
                AppLog.Info("Action", $"「{request.Label}」终端为「直接运行」，没有窗口可保持，已忽略「保持窗口」");
            ProcessLauncher.RunDirect(cmd, wd);
            return new CommandOutcome { Captured = false };
        }

        var r = TerminalLauncher.TryBuildLaunch(terminal, request.KeepWindow, cmd, wd);
        if (!r.Ok)
        {
            if (r.Error == null) return new CommandOutcome { Captured = false }; // 空命令仅开 shell 无 exe
            TrayService.Notify(r.Error);
            throw new InvalidOperationException(r.Error);
        }

        Process.Start(ProcessLauncher.Build(r.Exe!, r.Args, wd));
        return new CommandOutcome { Captured = false };
    }

    // —— 捕获模式 ——

    private static CommandOutcome Capture(CommandRequest request, string cmd, string wd, RunContext? ctx)
    {
        if (request.KeepWindow)
            AppLog.Info("Action", $"「{request.Label}」填了输出变量，改为后台捕获执行（不显示窗口），已忽略「保持窗口」");

        string? stdin = request.Stdin;
        if (stdin != null && stdin.Length > MaxStdinChars)
            throw ActionErrors.Precondition(
                $"要喂给命令的正文太长（{stdin.Length} 字符，上限 {MaxStdinChars / 1000} 千字符）：{request.Label}");

        var psi = BuildCapturePsi(request, cmd, wd);
        if (request.Env != null)
        {
            foreach (var pair in request.Env)
            {
                if (string.IsNullOrEmpty(pair.Key)) continue;
                psi.Environment[pair.Key] = pair.Value;
            }
        }

        if (stdin != null)
        {
            psi.RedirectStandardInput = true;
            // 管道里我们写的是 UTF-8：python - / pwsh -Command - 都按 UTF-8 读重定向的 stdin。
            psi.StandardInputEncoding = new UTF8Encoding(false);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动命令: {request.Label}");

        // 先异步把两条流读空，避免子进程写满管道缓冲区后卡住。
        // 读原始字节、自己解码（见 DecodeOutput）：管道里到底是 UTF-8 还是 GBK 不能靠终端类型猜。
        Task<byte[]> stdoutTask = ReadBytesAsync(process.StandardOutput.BaseStream);
        Task<byte[]> stderrTask = ReadBytesAsync(process.StandardError.BaseStream);

        // 再把正文喂给标准输入并关掉（关闭 = EOF，解释器这才知道程序写完了）。
        // 必须在两条读任务起好之后写：先写后读的话，输出多的命令会两边互等。
        if (stdin != null)
        {
            try
            {
                process.StandardInput.Write(stdin);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // 子进程提前退出（参数错 / 解释器不存在）：半截 stdin 写不进去很正常，
                // 真正的原因在 stderr 里，交给后面统一报错。
            }
        }

        // 耐心上限：调用方给的更紧就用它；没有流程上下文时还得有 10 分钟兜底。
        int limitMs = request.TimeoutMs > 0
            ? Math.Min(request.TimeoutMs, MaxCaptureMs)
            : (ctx == null ? MaxCaptureMs : 0);

        long started = Environment.TickCount64;
        while (!process.HasExited)
        {
            if (ctx != null)
            {
                if (!ctx.Wait(100))
                {
                    TryKill(process);
                    throw new FlowAbortException("已停止", userCancelled: true);
                }
            }
            else
            {
                Thread.Sleep(100);
            }

            if (limitMs > 0 && Environment.TickCount64 - started > limitMs)
            {
                TryKill(process);
                throw ActionErrors.Timeout(
                    $"运行超过 {Math.Max(1, limitMs / 1000)} 秒，已中止: {request.Label}");
            }
        }

        string stdout = Cap(DecodeOutput(stdoutTask.GetAwaiter().GetResult()));
        string stderr = Cap(DecodeOutput(stderrTask.GetAwaiter().GetResult()));

        return new CommandOutcome
        {
            Captured = true,
            Stdout = stdout.TrimEnd('\r', '\n'),
            Stderr = stderr.TrimEnd('\r', '\n'),
            ExitCode = process.ExitCode,
        };
    }

    /// <summary>
    /// 按所选终端构造捕获用的启动信息：不使用 keepWindow / Windows Terminal 包装，
    /// 直接跑 shell 的「执行一条命令」形式，才能从管道拿到输出。
    /// </summary>
    private static ProcessStartInfo BuildCapturePsi(CommandRequest request, string cmd, string wd)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (request.Args is { Count: > 0 } argv)
        {
            psi.FileName = argv[0];
            for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
            if (!string.IsNullOrEmpty(wd)) psi.WorkingDirectory = wd;
            return psi;
        }

        string terminal = request.Terminal ?? "direct";

        if (terminal is "pwsh7" or "pwsh5" or "gitbash" or "wslbash")
        {
            string? shell = TerminalLauncher.Resolve(terminal);
            if (!string.IsNullOrEmpty(shell) && File.Exists(shell))
            {
                psi.FileName = shell;
                switch (terminal)
                {
                    case "pwsh7":
                    case "pwsh5":
                        psi.ArgumentList.Add("-NoProfile");
                        psi.ArgumentList.Add("-NonInteractive");
                        psi.ArgumentList.Add(terminal == "pwsh7" ? "-c" : "-Command");
                        psi.ArgumentList.Add(cmd);
                        break;
                    case "gitbash":
                        psi.ArgumentList.Add("-c");
                        psi.ArgumentList.Add(cmd);
                        break;
                    case "wslbash":
                        psi.ArgumentList.Add("bash");
                        psi.ArgumentList.Add("-lc");
                        psi.ArgumentList.Add(cmd);
                        break;
                }

                if (!string.IsNullOrEmpty(wd))
                    psi.WorkingDirectory = wd;
                return psi;
            }

            AppLog.Warn("Action",
                $"未找到 {TerminalLauncher.DisplayLabel(terminal)}，捕获执行改用 cmd.exe：{request.Label}");
        }

        // direct / cmd / wt（wt 只是终端宿主，捕获时不需要它）
        psi.FileName = "cmd.exe";
        psi.Arguments = "/d /s /c \"" + cmd + "\"";
        if (!string.IsNullOrEmpty(wd))
            psi.WorkingDirectory = wd;
        return psi;
    }

    private static void StartArgs(IReadOnlyList<string> argv, string wd)
    {
        ProcessStartInfo psi = ProcessLauncher.Build(argv[0], null, wd);
        for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
        Process.Start(psi);
    }

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* 已退出 / 无权限 */ }
    }

    private static string Cap(string text) => text.Length <= MaxCapturedChars
        ? text
        : text[..MaxCapturedChars] + "\n…（输出过长，已截断）";

    /// <summary>
    /// 管道输出解码：**UTF-8 优先**（python / node / pwsh7 / git bash / wsl 都是 UTF-8），
    /// 解不通再按控制台 **OEM** 解（中文 Windows 上传统命令行程序是 GBK）。
    /// 按终端类型猜编码这一步可以省掉：ASCII 两种都成立。
    /// </summary>
    /// <remarks>
    /// GBK 的两字节序列**常常也刚好是合法 UTF-8**（「中文」的 GBK 是 D6 D0 CE C4，
    /// 按 UTF-8 会解成希伯来字母 + 希腊字母），所以两边都解得通时比一下「谁更像中文」：
    /// UTF-8 一个汉字都没有、OEM 有，就用 OEM。这条只影响「本身不是 UTF-8」的输出。
    /// </remarks>
    internal static string DecodeOutput(byte[] bytes)
    {
        if (bytes.Length == 0) return "";

        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        int count = bytes.Length - start;

        string? utf8 = TryDecode(Utf8Strict, bytes, start, count);
        string? oem = OemEncoding == null ? null : TryDecode(OemEncoding, bytes, start, count);

        if (utf8 == null) return oem ?? Encoding.Default.GetString(bytes, start, count);
        if (oem == null) return utf8;
        return CountCjk(utf8) == 0 && CountCjk(oem) > 0 ? oem : utf8;
    }

    private static readonly Encoding Utf8Strict =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string? TryDecode(Encoding encoding, byte[] bytes, int start, int count)
    {
        try { return encoding.GetString(bytes, start, count); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>汉字 / 全角标点的个数（只用来判「这段更像中文还是更像乱码」）。</summary>
    private static int CountCjk(string text)
    {
        int n = 0;
        foreach (char c in text)
        {
            if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) ||
                (c >= 0x3000 && c <= 0x303F) || (c >= 0xFF00 && c <= 0xFFEF))
                n++;
        }
        return n;
    }

    private static async Task<byte[]> ReadBytesAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static Encoding? CreateOemEncoding()
    {
        try
        {
            // .NET 默认不带 OEM 代码页；注册一次即可按系统 OEM 编码解码 cmd 的输出（中文不乱码）。
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return null;   // 拿不到就退回运行时默认编码
        }
    }
}
