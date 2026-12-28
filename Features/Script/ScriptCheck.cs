using System;
using System.Collections.Generic;
using System.Text;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>语法检查的结果（不执行脚本、不产生副作用）。</summary>
internal readonly record struct ScriptCheckResult(bool Ok, string Message)
{
    public static ScriptCheckResult Pass => new(true, "语法没问题");

    public static ScriptCheckResult Fail(string message) => new(false, message);
}

/// <summary>
/// 脚本类动作单元的语法检查（编辑器里那枚「检查语法」按钮）。
/// </summary>
/// <remarks>
/// <para>
/// Python / PowerShell 走 <see cref="CommandRunner"/> 的捕获模式，代码经**标准输入**交给解释器——不落临时文件，
/// 也不执行用户代码：Python 只做 <c>ast.parse</c>，PowerShell 只做 <c>Parser::ParseInput</c>。
/// C# / 文件应用的检查在 <see cref="CodeCheck"/> 里分流到 Roslyn。
/// </para>
/// <para>
/// PowerShell 的检查脚本用 <c>-EncodedCommand</c>（base64）传：检查脚本里有 <c>;</c> <c>|</c> <c>[ref]</c>，
/// 直接拼进命令行要过 cmd 的引号规则，编码后是一个纯 base64 参数，怎么调都不会被拆开。
/// </para>
/// </remarks>
internal static class ScriptCheck
{
    private const int TimeoutMs = 30_000;

    /// <summary>Python：<c>ast.parse</c> 只解析不执行（import 都不会跑）。</summary>
    public static ScriptCheckResult Python(string code)
    {
        (string Exe, string Args) tool;
        try
        {
            tool = ScriptHost.ResolvePython(null, AppState.PythonInterpreter)
                ?? throw ActionErrors.Precondition(ScriptHost.PythonMissing);
        }
        catch (ActionException ex)
        {
            return ScriptCheckResult.Fail(ex.Message);
        }

        string exe = tool.Exe.Contains(' ') ? $"\"{tool.Exe}\"" : tool.Exe;
        var outcome = CommandRunner.Run(new CommandRequest
        {
            Command = $"{exe} -X utf8 -u -c \"import ast, sys; ast.parse(sys.stdin.read())\"",
            Terminal = "direct",
            Capture = true,
            Stdin = code,
            TimeoutMs = TimeoutMs,
            Label = "检查 Python 语法",
        }, null);

        return outcome.ExitCode == 0
            ? ScriptCheckResult.Pass
            : ScriptCheckResult.Fail(Tail(outcome.Stderr, "Python 没能解析这段代码"));
    }

    /// <summary>PowerShell：<c>Parser::ParseInput</c> 只解析不执行。</summary>
    public static ScriptCheckResult PowerShell(string code, string? version = null)
    {
        (string Exe, string Args) tool;
        try
        {
            tool = ScriptHost.ResolvePowerShell(version);
        }
        catch (ActionException ex)
        {
            return ScriptCheckResult.Fail(ex.Message);
        }

        const string script =
            "$c = [Console]::In.ReadToEnd();\n" +
            "$t = $null; $e = $null;\n" +
            "[void][System.Management.Automation.Language.Parser]::ParseInput($c, [ref]$t, [ref]$e);\n" +
            "if ($e) { foreach ($x in $e) { [Console]::Error.WriteLine($x.Message) }; exit 1 }\n";

        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string exe = tool.Exe.Contains(' ') ? $"\"{tool.Exe}\"" : tool.Exe;

        var outcome = CommandRunner.Run(new CommandRequest
        {
            Command = $"{exe} -NoProfile -NonInteractive -EncodedCommand {encoded}",
            Terminal = "direct",
            Capture = true,
            Stdin = code,
            TimeoutMs = TimeoutMs,
            Label = "检查 PowerShell 语法",
        }, null);

        return outcome.ExitCode == 0
            ? ScriptCheckResult.Pass
            : ScriptCheckResult.Fail(Tail(outcome.Stderr, "PowerShell 没能解析这段代码"));
    }

    /// <summary>解释器的报错通常在尾部（SyntaxError 的那一行），说明性太长的只留最后两行。</summary>
    private static string Tail(string? text, string fallback)
    {
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return fallback;

        string[] lines = trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length <= 2) return trimmed;

        return "…" + Environment.NewLine
            + lines[^2].TrimEnd('\r') + Environment.NewLine + lines[^1].TrimEnd('\r');
    }
}

/// <summary>「检查语法」按动作单元键挑哪种解析器。</summary>
internal enum CodeCheckKind
{
    none,
    ahk,
    csharp,
    csharpFile,
    assembly,
    python,
    powershell,
}

/// <summary>语法检查的附加材料：C# 的引用列表、资源根、是否 UI 线程（决定补 WPF 引用）与 PowerShell 版本。</summary>
internal readonly record struct CodeCheckOptions(
    string? References, string? BaseDirectory, bool UiThread = false, string? PowerShellVersion = null);

/// <summary>
/// 代码参数「检查语法」的分流：**按动作单元键**，别按「不是 C# 就当 AHK」兜底。
/// </summary>
/// <remarks>
/// 这层抽出来是为了能被自测直接断言：Python 动作单元曾被默认当成 AHK 解析，
/// 用户一贴代码就报语法错、而运行是好的。没有检查器的单元返回 <see cref="CodeCheckKind.none"/>，
/// 界面据此**隐藏**按钮，而不是编一句假提示。
/// </remarks>
internal static class CodeCheck
{
    public static CodeCheckKind KindOf(string? unitKey) => unitKey switch
    {
        "script.ahk" => CodeCheckKind.ahk,
        "script.csharp" => CodeCheckKind.csharp,
        "script.action" => CodeCheckKind.csharp,
        "script.dotnet" => CodeCheckKind.csharpFile,
        "script.assembly" => CodeCheckKind.assembly,
        "script.python" => CodeCheckKind.python,
        "script.powershell" => CodeCheckKind.powershell,
        _ => CodeCheckKind.none,
    };

    /// <summary>语法检查种类 → 编辑器高亮语言（无检查器 = 纯文本）。</summary>
    public static CodeLanguage LanguageOf(CodeCheckKind kind) => kind switch
    {
        CodeCheckKind.ahk => CodeLanguage.ahk,
        CodeCheckKind.csharp => CodeLanguage.csharp,
        CodeCheckKind.csharpFile => CodeLanguage.csharpFile,
        CodeCheckKind.assembly => CodeLanguage.csharp,
        CodeCheckKind.python => CodeLanguage.python,
        CodeCheckKind.powershell => CodeLanguage.powershell,
        _ => CodeLanguage.text,
    };

    /// <summary>按语言检查；AHK / C# 那两套结果类型不同，在这里收成一种。</summary>
    public static ScriptCheckResult Run(
        CodeCheckKind kind, string code, CodeCheckOptions options = default) => kind switch
    {
        CodeCheckKind.ahk => Wrap(AhkRunner.Check(code)),
        CodeCheckKind.csharp => Wrap(CSharpRunner.Check(
            code, ScriptCompiler.ParseReferences(options.References), options.BaseDirectory,
            options.UiThread, allowComRewrite: true)),
        CodeCheckKind.csharpFile => HasExternalFileAppReference(code)
            ? new ScriptCheckResult(true,
                "文件应用带 #:package / #:project / #:sdk：这些引用由 dotnet 解析，这里跳过 Roslyn 检查")
            : Wrap(CSharpRunner.Check(
                StripFileAppDirectives(code), FileAppReferences(options.References),
                options.BaseDirectory, allowComRewrite: false)),
        CodeCheckKind.assembly => Wrap(AssemblyCompiler.Check(
            code, ScriptCompiler.ParseReferences(options.References), options.BaseDirectory)),
        CodeCheckKind.python => ScriptCheck.Python(code),
        CodeCheckKind.powershell => ScriptCheck.PowerShell(code, options.PowerShellVersion),
        _ => ScriptCheckResult.Pass,
    };

    /// <summary>文件应用里的 <c>#:package</c> / <c>#:property</c> 由 dotnet 处理，Roslyn 不认识。</summary>
    private static string StripFileAppDirectives(string code) =>
        string.Join("\n", (code ?? "").Split('\n')
            .Select(line => line.TrimStart().StartsWith("#:", StringComparison.Ordinal) ? "" : line));

    /// <summary>
    /// 文件应用由 <c>dotnet run --file</c> 跑，是控制台程序：<c>Console</c> 合法，检查时补上它的引用，
    /// 免得把能跑的示例报成语法错。进程内脚本（csharp / action）没有控制台，不补这一条。
    /// </summary>
    private static IReadOnlyList<string> FileAppReferences(string? references)
    {
        var paths = ScriptCompiler.ParseReferences(references);
        if (ScriptCompiler.FindAssemblyPath("System.Console") is { } console) paths.Add(console);
        return paths;
    }

    /// <summary>
    /// 带包 / 项目 / 自定义 SDK 指令的文件应用：Roslyn 检查时没有这些引用，硬查只会误报
    /// 「找不到命名空间」，这类文件交给 dotnet 自己编译。
    /// </summary>
    private static bool HasExternalFileAppReference(string code) =>
        (code ?? "").Split('\n').Any(line =>
        {
            string text = line.TrimStart();
            return text.StartsWith("#:package", StringComparison.Ordinal)
                   || text.StartsWith("#:project", StringComparison.Ordinal)
                   || text.StartsWith("#:sdk", StringComparison.Ordinal);
        });

    private static ScriptCheckResult Wrap(AhkCheckResult result) =>
        new(result.Ok, result.Ok ? "语法没问题" : result.Message);

    private static ScriptCheckResult Wrap(CSharpCheckResult result) =>
        new(result.Ok, result.Ok ? "语法没问题" : result.Message);
}
