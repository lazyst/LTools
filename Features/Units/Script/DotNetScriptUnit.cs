using System.Text;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 运行 .NET 10 的「文件应用」（<c>script.dotnet</c>）：<c>dotnet run --file app.cs</c>，
/// 支持 <c>#:package</c> / <c>#:property</c> / WPF / 任意 SDK 能力。
/// </summary>
/// <remarks>
/// 这是前台子进程，不是服务：跑完就结束，取消会杀进程树。需要常驻服务仍然走 Feature。
/// 「普通权限」模式下命令由 <c>LTools.ScriptHost.exe</c> 以 Explorer 令牌启动。
/// </remarks>
public sealed class DotNetScriptUnit : IStepUnit
{
    private const int DefaultTimeoutMs = 300_000;

    private static readonly string[] Permissions = { "inherit", "normal" };

    private static readonly Dictionary<string, string> PermissionLabels = new(StringComparer.Ordinal)
    {
        ["inherit"] = "继承 LTools（管理员）",
        ["normal"] = "普通权限（独立进程）",
    };

    private const long SdkProbeCacheMs = 60_000;

    private static readonly object SdkGate = new();
    private static readonly Dictionary<string, (long At, string? Error)> SdkProbes =
        new(StringComparer.OrdinalIgnoreCase);

    public UnitSpec Spec { get; } = new()
    {
        Key = "script.dotnet",
        Name = "C# 文件应用",
        Category = "脚本",
        Icon = "script",
        Description = "用 .NET SDK 运行 C# 文件应用（dotnet run --file app.cs）：支持 NuGet、WPF 与任意 .NET API",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "完整的 file-based app 源码；支持 #:property / #:package / #:project。与「文件」二选一"),
            new InputSpec("file", "文件", ValueKind.text, InputEditor.file,
                Advanced: true,
                Description: "直接运行已有的 .cs 文件；填了就不写临时文件，代码参数被忽略"),
            new InputSpec("arguments", "命令行参数", ValueKind.text,
                Description: "传给应用的参数，按命令行解析（支持引号）；应用里用 args 读取"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "应用的工作目录；留空 = 临时目录（内联代码）或 .cs 文件所在目录"),
            new InputSpec("permission", "权限", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("inherit"), Options: Permissions, Labels: PermissionLabels,
                Description: "普通权限会把 dotnet 放到独立进程里跑，适合不受信任的代码"),
            new InputSpec("dotnet", "dotnet 路径", ValueKind.text, InputEditor.file,
                Advanced: true,
                Description: "留空 = 从 PATH / Program Files 找；需要固定某套 SDK 时再填"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(DefaultTimeoutMs),
                Description: "默认 5 分钟；0 / -1 = 不限制；超时会杀整棵进程树",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("stdout", "标准输出", ValueKind.text, "output",
                Description: "应用写到标准输出的内容"),
            new OutputSpec("stderr", "错误输出", ValueKind.text,
                Description: "应用写到标准错误的内容；正常运行时为空"),
            new OutputSpec("exit", "退出码", ValueKind.number,
                Description: "进程退出码，0 表示成功；非 0 会让这一步失败"),
            new OutputSpec("ok", "成功", ValueKind.@bool,
                Description: "进程是否以 0 退出（超时 / 取消也算否）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（stdout / stderr / exit），一般不需要"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = args.Has("code") ? args.Text("code") : "";
        string file = args.Has("file") ? args.Text("file").Trim() : "";
        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(file))
            throw new ActionException("「代码」和「文件」至少填一个");

        string permission = args.Has("permission")
            ? args.Text("permission").Trim().ToLowerInvariant()
            : "inherit";
        if (permission is not ("inherit" or "normal"))
            throw ActionErrors.Precondition($"权限只能是 inherit / normal，实际是「{permission}」");

        string dotnet = args.Has("dotnet") && !string.IsNullOrWhiteSpace(args.Text("dotnet"))
            ? Environment.ExpandEnvironmentVariables(args.Text("dotnet").Trim().Trim('"'))
            : FindDotNet()
              ?? throw ActionErrors.Precondition(
                  "找不到 dotnet.exe：安装 .NET 10 SDK（https://dot.net），或在「dotnet 路径」里指定");

        string? sdkError = CachedSdkError(dotnet);
        if (sdkError != null) throw ActionErrors.Precondition(sdkError);

        int timeoutMs = args.Has("timeoutMs")
            ? Timeouts.Normalize(args.Number("timeoutMs"))
            : DefaultTimeoutMs;
        if (timeoutMs < 0) timeoutMs = 0;

        string? actionDir = string.IsNullOrEmpty(ctx.ResourceRoot)
            ? null
            : Path.GetDirectoryName(ctx.ResourceRoot);

        string? workdir = args.Has("workdir") && !string.IsNullOrWhiteSpace(args.Text("workdir"))
            ? AppPaths.ResolveWorkdir(args.Text("workdir"), actionDir)
            : null;

        string tempDir = "";
        string source = file;
        try
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                tempDir = Path.Combine(Path.GetTempPath(), "LTools", "dotnet", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                source = Path.Combine(tempDir, "app.cs");
                File.WriteAllText(source, code, new UTF8Encoding(false));
            }
            else
            {
                source = Environment.ExpandEnvironmentVariables(source);
                if (!Path.IsPathRooted(source)) source = Path.Combine(actionDir ?? AppPaths.DefaultWorkdir(), source);
                source = Path.GetFullPath(source);
                if (!File.Exists(source))
                    throw ActionErrors.Precondition($"找不到 .cs 文件：{source}");
            }

            workdir ??= tempDir.Length > 0 ? tempDir : Path.GetDirectoryName(source) ?? AppPaths.DefaultWorkdir();

            var argv = new List<string> { "run", "--file", source };
            List<string> extra = SplitArguments(args.Has("arguments") ? args.Text("arguments") : "");
            if (extra.Count > 0)
            {
                argv.Add("--");
                argv.AddRange(extra);
            }

            ProcessRunResult result = permission == "normal"
                ? RunNormal(ctx, dotnet, argv, workdir, timeoutMs)
                : RunInherit(ctx, dotnet, argv, workdir, timeoutMs);

            Publish(ctx, result);
        }
        finally
        {
            if (tempDir.Length > 0)
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // dotnet 的 obj 还占着文件：留给系统临时目录清理。
                }
            }
        }
    }

    private static ProcessRunResult RunInherit(
        StepContext ctx, string dotnet, IReadOnlyList<string> argv, string workdir, int timeoutMs)
    {
        string command = string.Join(" ", new[] { dotnet }.Concat(argv).Select(QuoteForCmd));
        CommandOutcome outcome = CommandRunner.Run(new CommandRequest
        {
            Command = command,
            Terminal = "direct",
            Workdir = workdir,
            Capture = true,
            TimeoutMs = timeoutMs,
            Label = "C# 文件应用",
        }, ProbeContext.Of(ctx));

        return new ProcessRunResult
        {
            Stdout = outcome.Stdout,
            Stderr = outcome.Stderr,
            ExitCode = outcome.ExitCode,
        };
    }

    private static ProcessRunResult RunNormal(
        StepContext ctx, string dotnet, IReadOnlyList<string> argv, string workdir, int timeoutMs)
    {
        var services = new EngineScriptServices(ctx, "");
        using ScriptHostClient client = ScriptHostClient.Start(
            Guid.NewGuid().ToString("N"), services, ctx.Token);
        return client.RunProcess(dotnet, argv, workdir, timeoutMs, ctx.Token);
    }

    private static void Publish(StepContext ctx, ProcessRunResult result)
    {
        bool ok = result.Error == null && result.ExitCode == 0 && !result.TimedOut && !result.Cancelled;

        ctx.SetOutput("stdout", Value.FromText(result.Stdout));
        ctx.SetOutput("stderr", Value.FromText(result.Stderr));
        ctx.SetOutput("exit", Value.FromNumber(result.ExitCode));
        ctx.SetOutput("ok", Value.FromBool(ok));
        ctx.SetOutput("value", Value.Object(
            ("stdout", Value.FromText(result.Stdout)),
            ("stderr", Value.FromText(result.Stderr)),
            ("exit", Value.FromNumber(result.ExitCode)),
            ("ok", Value.FromBool(ok))));

        if (result.Cancelled) throw new ActionAbortedException("已停止", userCancelled: true);
        if (result.TimedOut)
            throw ActionErrors.Timeout(result.Error ?? "C# 文件应用执行超时");
        if (result.Error != null) throw new ActionException(result.Error);
        if (result.ExitCode != 0)
            throw new ActionException(ScriptHost.FailureText(
                new ScriptRunResult(new CommandOutcome
                {
                    Stdout = result.Stdout,
                    Stderr = result.Stderr,
                    ExitCode = result.ExitCode,
                }, 0)));
    }

    private static string? FindDotNet()
    {
        string? onPath = ScriptHost.FindOnPath("dotnet.exe");
        if (onPath != null) return onPath;

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string candidate = Path.Combine(programFiles, "dotnet", "dotnet.exe");
        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>
    /// 探测结果短时缓存：默认路径不必每次运行都跑一遍 <c>dotnet --list-sdks</c>，
    /// 但探测失败（超时 / 环境刚变）也不能被永久记住，过一分钟重试。
    /// </summary>
    private static string? CachedSdkError(string dotnet)
    {
        long now = Environment.TickCount64;
        lock (SdkGate)
        {
            if (SdkProbes.TryGetValue(dotnet, out (long At, string? Error) cached)
                && now - cached.At < SdkProbeCacheMs)
                return cached.Error;
        }

        string? error = ProbeSdk(dotnet);
        lock (SdkGate) SdkProbes[dotnet] = (Environment.TickCount64, error);
        return error;
    }

    /// <summary>只接受带 10.x SDK 的安装：net10.0 的文件应用需要对应 SDK。</summary>
    private static string? ProbeSdk(string? dotnet)
    {
        dotnet ??= FindDotNet();
        if (dotnet == null) return "找不到 dotnet.exe：安装 .NET 10 SDK";

        try
        {
            CommandOutcome outcome = CommandRunner.Run(new CommandRequest
            {
                Command = $"{QuoteForCmd(dotnet)} --list-sdks",
                Terminal = "direct",
                Capture = true,
                TimeoutMs = 15_000,
                Label = "检测 .NET SDK",
            }, null);

            if (outcome.ExitCode != 0)
                return $"dotnet --list-sdks 失败（退出码 {outcome.ExitCode}）：{(outcome.Stderr ?? "").Trim()}";

            bool has10 = (outcome.Stdout ?? "").Split('\n')
                .Any(line => line.TrimStart().StartsWith("10.", StringComparison.Ordinal));
            return has10
                ? null
                : "需要 .NET 10 SDK（当前只找到旧版 SDK）：https://dot.net";
        }
        catch (Exception ex)
        {
            return $"检测 .NET SDK 失败：{ex.Message}";
        }
    }

    private static string QuoteForCmd(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    /// <summary>按命令行规则拆参数：双引号包住的一段算一个，连续空白分隔。</summary>
    internal static List<string> SplitArguments(string? text)
    {
        var result = new List<string>();
        string raw = text ?? "";
        var current = new StringBuilder();
        bool quoted = false;
        bool started = false;

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '"')
            {
                quoted = !quoted;
                started = true;   // 空引号 "" 也是一个参数
                continue;
            }

            if (!quoted && char.IsWhiteSpace(c))
            {
                if (started)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    started = false;
                }

                continue;
            }

            current.Append(c);
            started = true;
        }

        if (started) result.Add(current.ToString());
        return result;
    }
}
