using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>脚本运行公寓：<c>thread</c> 输入的取值，也是宿主协议里的键。</summary>
internal enum ScriptApartment
{
    background,
    mta,
    sta,
    ui,
}

/// <summary>公寓键的解析 / 文案：布局只有这一处，编辑器、单元、宿主协议共用。</summary>
internal static class ScriptApartments
{
    public static readonly string[] Keys =
        { "background", "mta", "sta", "ui" };

    /// <summary>线程需要消息泵（Dispatcher）：<c>sta</c> 与 <c>ui</c>。</summary>
    public static bool IsSta(ScriptApartment apartment) =>
        apartment is ScriptApartment.sta or ScriptApartment.ui;

    public static bool TryParse(string? text, out ScriptApartment apartment)
    {
        switch ((text ?? "").Trim().ToLowerInvariant())
        {
            case "background":
                apartment = ScriptApartment.background;
                return true;
            case "mta":
                apartment = ScriptApartment.mta;
                return true;
            case "sta":
                apartment = ScriptApartment.sta;
                return true;
            case "ui":
                apartment = ScriptApartment.ui;
                return true;
            default:
                apartment = ScriptApartment.background;
                return false;
        }
    }

    public static ScriptApartment Parse(string? text) => TryParse(text, out ScriptApartment apartment)
        ? apartment
        : throw ActionErrors.Precondition(
            $"线程只能是 {string.Join(" / ", Keys)}，实际是「{text}」");
}

/// <summary>
/// 父进程与普通权限脚本宿主之间的单行 JSON 消息。
/// </summary>
/// <remarks>
/// 一个信封装所有类型：kind 决定读哪些字段。字段名故意用小写，JSON 里直接可读；
/// 传值统一走 <see cref="LTools.Core.Actions.Value"/> 的 JSON 表示（字符串 / 数字 / 布尔 / 数组 / 对象）。
/// </remarks>
internal sealed class ScriptMessage
{
    public string kind { get; set; } = "";

    // 握手
    public string? token { get; set; }

    public int? pid { get; set; }

    public bool? elevated { get; set; }

    /// <summary>协议名 / 版本：两个进程版本不一致时拒绝会话，避免旧宿主静默跑错公寓。</summary>
    public string? protocol { get; set; }

    public int? protocolVersion { get; set; }

    /// <summary>宿主程序集版本，只用于诊断。</summary>
    public string? version { get; set; }

    // run
    public string? code { get; set; }

    public List<string>? references { get; set; }

    public string? baseDir { get; set; }

    /// <summary>请求 = 期望公寓（background / mta / sta / ui）；结果 = 实际公寓（STA / MTA）。</summary>
    public string? apartment { get; set; }

    public int? timeoutMs { get; set; }

    public Dictionary<string, Value>? vars { get; set; }

    public string? dataRoot { get; set; }

    /// <summary>
    /// <c>files/</c> 的候选路径：可能还不存在（动作还没有 <c>files/</c>）。
    /// 宿主在脚本写 <c>lt.Files.ActionDataDir()</c> 时按需建出来；<c>lt.Files.ActionDir</c>
    /// 仍只在目录已存在时非空。
    /// </summary>
    public string? filesDir { get; set; }

    public string? runId { get; set; }

    // 状态请求 / 响应（requestId 用来配对）
    public int? requestId { get; set; }

    public string? key { get; set; }

    public Value? value { get; set; }

    public bool? found { get; set; }

    // 日志
    public string? level { get; set; }

    public string? message { get; set; }

    // 脚本结果
    /// <summary>宿主认为本实例仍可继续复用；false = 宿主发送结果后退出（失败 / 超时 / 状态无法清零）。</summary>
    public bool? reusable { get; set; }

    public Dictionary<string, Value>? finalVars { get; set; }

    public List<string>? printed { get; set; }

    public string? error { get; set; }

    /// <summary>失败性质键（notFound / timeout / precondition / unknown）；跨宿主保留。</summary>
    public string? errorKind { get; set; }

    public bool? timedOut { get; set; }

    public bool? cancelled { get; set; }

    // exec（script.dotnet 的普通权限子进程）
    public string? exe { get; set; }

    public List<string>? args { get; set; }

    public string? workDir { get; set; }

    public string? stdout { get; set; }

    public string? stderr { get; set; }

    public int? exitCode { get; set; }
}

/// <summary>JSON 行读写；两个进程链接同一份，字段口径不会漂。</summary>
internal static class ScriptProtocol
{
    /// <summary>协议名；改名 / 改字段含义时一起改 <see cref="Version"/>。</summary>
    public const string Name = "ltools-script";

    /// <summary>协议版本：<c>requestId</c> 配对多次 run / exec / cancel / result，宿主可在同一连接连续处理请求。</summary>
    public const int Version = 4;

    /// <summary>握手校验：协议名或版本对不上直接拒绝，不静默按旧语义跑。</summary>
    public static void ValidateHello(ScriptMessage hello)
    {
        if (string.Equals(hello.protocol, Name, StringComparison.Ordinal)
            && hello.protocolVersion == Version)
        {
            return;
        }

        string host = (hello.protocol ?? "未知") + " v" + (hello.protocolVersion?.ToString() ?? "?");
        throw ActionErrors.Precondition(
            $"脚本宿主协议不匹配（宿主 {host}，当前 {Name} v{Version}）："
            + "请重装 LTools，或重新构建 LTools.ScriptHost.exe");
    }

    public static void Write(StreamWriter writer, object gate, ScriptMessage message)
    {
        string line = JsonSerializer.Serialize(message, ScriptValues.Json);
        lock (gate)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }

    public static ScriptMessage? Read(StreamReader reader)
    {
        string? line = reader.ReadLine();
        if (line == null) return null;
        if (line.Length == 0) return new ScriptMessage { kind = "noop" };
        return JsonSerializer.Deserialize<ScriptMessage>(line, ScriptValues.Json);
    }
}
