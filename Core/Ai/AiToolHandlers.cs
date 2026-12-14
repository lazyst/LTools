using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Native;
using ModelContextProtocol.Protocol;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        // MCP 回执只给模型读：紧凑 JSON 比缩进省 30–40% 字符，同一个内容不需要给人看。
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(), new ValueJsonConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>统一的工具调用入口：执行、写审计、把异常翻译成 JSON 回执。</summary>
    public static string Call(string tool, string? draftId, Func<Dictionary<string, object?>> body)
    {
        long started = Environment.TickCount64;
        try
        {
            var payload = body();
            // 工具自己的回执可能已经带了有意义的 ok（check 的「有没有 error」），别用「调用成功」把它盖掉。
            payload.TryAdd("ok", true);
            AiAudit.Write(tool, draftId, "ok", Environment.TickCount64 - started);
            return Serialize(payload);
        }
        catch (Exception ex)
        {
            var (code, message) = Describe(ex, tool);
            AiAudit.Write(tool, draftId, code, Environment.TickCount64 - started);
            return Error(tool, code, message);
        }
    }

    /// <summary>异常 → 回执里的 <c>error</c> 码 + 人话。所有工具（含带图片的回执）共用这一份。</summary>
    private static (string Code, string Message) Describe(Exception ex, string tool) => ex switch
    {
        AiToolException e => (e.Code, e.Message),
        DraftConflictException e => ("version_conflict", e.Message),
        ActionException e => ("invalid_action", e.Message),
        FileNotFoundException e => ("not_found", e.Message),
        ArgumentException e => ("invalid_inputs", e.Message),
        _ => Logged(ex, tool),
    };

    private static (string Code, string Message) Logged(Exception ex, string tool)
    {
        AppLog.Error("Ai", $"工具 {tool} 失败", ex);
        return ("internal_error", ex.Message);
    }

    /// <summary>写工具：连接中断后可能已经部分生效，回执带 <c>stateUnknown</c> 让 agent 先重读。</summary>
    private static readonly HashSet<string> WriteTools = new(StringComparer.Ordinal)
    {
        "ltools_staging_create", "ltools_staging_read", "ltools_staging_write", "ltools_staging_edit", "ltools_staging_save",
        "ltools_staging_delete", "ltools_staging_restore", "ltools_staging_run", "ltools_run_stop",
    };

    /// <summary>错误码 → 下一步（hint / 该读的页 / 能不能重试）。</summary>
    private static (string Hint, string[] Docs, bool Retryable) Advice(string code) => code switch
    {
        "version_conflict" => ("草稿内容已被改动：先 staging_read 重读 revision，再决定是否重写。",
            new[] { "rules", "skills/edit" }, true),
        "unknown_unit" => ("键不在注册表：用 units 查（先试别名），别发明键。",
            new[] { "skills/author" }, true),
        "not_found" => ("按名字没找到：确认目标存在；不要换同义词反复试。",
            new[] { "skills/desktop" }, true),
        "real_run_disabled" => ("用户在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」后才能执行；别反复重试。",
            new[] { "rules", "skills/author" }, false),
        "run_in_trial_disabled" => ("草稿含启动 / 等待 / 停止运行：保存后让用户手动运行。",
            new[] { "skills/author" }, false),
        "needs_human" => ("这一步要人操作：把它留给用户，或改成可自动化的输入。",
            new[] { "skills/desktop" }, false),
        "busy" => ("已有自动化在跑：等结束或 run_stop，不排队。", new[] { "rules" }, true),
        "check_failed" => ("先 staging_check 修 error（看 issues.path 与每条的 hint）。",
            new[] { "skills/author", "rules" }, true),
        "invalid_program" => ("动作文本形状不对：先 staging_read 重读当前文本。",
            new[] { "skills/author" }, true),
        "invalid_inputs" => ("参数形状不对：按工具说明给（如 inputs 是 JSON 对象）。",
            new[] { "skills/author" }, false),
        "invalid_path" => ("步骤路径不存在：先 staging_read 看步骤行与 staging_check 的 path。",
            new[] { "skills/author" }, true),
        "internal_error" => ("内部错误：先 staging_read 看当前 revision 与内容，再决定是否重试。",
            new[] { "rules" }, false),
        "timeout" => ("超时：确认目标存在；等待类超时看 done / found，不要当异常。",
            new[] { "rules" }, true),
        "precondition" => ("前置条件不满足：按 hint 检查环境 / 参数。", new[] { "rules" }, true),
        "not_allowed" => ("这条只能让用户在面板暂存区操作；agent 不删用户建的 / 已保存 / 已采纳的草稿。",
            new[] { "skills/author" }, false),
        _ => ("先按 docs 读对应文档；仍不确定就把 code / message 告诉用户。", new[] { "rules" }, true),
    };

    private static string Error(string tool, string code, string message)
    {
        var (hint, docs, retryable) = Advice(code);
        bool stateUnknown = code == "internal_error" && WriteTools.Contains(tool);
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["code"] = code,
            ["message"] = message,
            ["hint"] = hint,
            ["docs"] = docs,
            ["retryable"] = retryable,
            ["stateUnknown"] = stateUnknown,
        };
        // 只有带分支的工具（staging_run）在 stateUnknown 时改挂那一条：先 check 读回，不重试。
        if (stateUnknown && RuleAttachments.HasBranch(tool))
            RuleAttachments.Attach(payload, tool, stateUnknown: true);
        return Serialize(payload);
    }
}
