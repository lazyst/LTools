using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Script;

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

    public string? version { get; set; }

    // run
    public string? code { get; set; }

    public List<string>? references { get; set; }

    public string? baseDir { get; set; }

    public bool? ui { get; set; }

    public int? timeoutMs { get; set; }

    public Dictionary<string, Value>? vars { get; set; }

    public string? dataRoot { get; set; }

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
