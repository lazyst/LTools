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
            AiAudit.Write(tool, AuditTarget(draftId, OutputIdOf(payload)), "ok",
                Environment.TickCount64 - started);
            return Serialize(payload);
        }
        catch (Exception ex)
        {
            var (code, message) = Describe(ex, tool);
            AiToolException? known = ex as AiToolException;
            AiAudit.Write(tool, AuditTarget(draftId, OutputIdOf(known?.Extra)), code,
                Environment.TickCount64 - started);
            return Error(tool, code, message, known?.Issues, known?.Path, known?.Extra);
        }
    }

    /// <summary>审计目标：草稿 Id，采纳 / 删除等带产物时记成 <c>draftId&gt;actionId</c>（不含空格，解析列不变）。</summary>
    private static string? AuditTarget(string? draftId, string? outputId)
    {
        string draft = (draftId ?? "").Trim();
        string output = (outputId ?? "").Trim();
        if (output.Length == 0) return draft;
        return draft.Length == 0 ? output : $"{draft}>{output}";
    }

    private static string? OutputIdOf(IEnumerable<KeyValuePair<string, object?>>? fields)
    {
        if (fields == null) return null;
        foreach ((string key, object? value) in fields)
            if (key is "actionId" or "subActionId" && value is string id && id.Length > 0)
                return id;
        return null;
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
        "ltools_staging_adopt", "ltools_staging_delete", "ltools_staging_restore", "ltools_staging_run", "ltools_run_stop",
        "ltools_actions_run", "ltools_config_patch",
    };

    /// <summary>错误码 → 下一步（hint / 该读的页 / 能不能重试）。</summary>
    private static (string Hint, string[] Docs, bool Retryable) Advice(string code) => code switch
    {
        "version_conflict" => ("草稿或配置已被改动：先 staging_read / config_get 重读 revision，再决定是否重写。",
            new[] { "rules", "skills/edit", "skills/config" }, true),
        "unknown_unit" => ("键不在注册表：用 units 查（先试别名），别发明键。",
            new[] { "skills/author" }, true),
        "not_found" => ("按路径 / 名字没找到：先 config_get 或列表核对目标存在，别换同义词反复试。",
            new[] { "skills/desktop", "skills/config" }, true),
        "invalid_config" => ("按 issues[].path 修正对应字段后重试；不用整份重写。",
            new[] { "skills/config" }, true),
        "config_invalid" => ("原配置文件无法解析，本次没有写入；让用户修复后再试。",
            new[] { "skills/config" }, false),
        "reserved_hotkey" => ("保留热键（录制 / 停止 / 常驻停止）与启用绑定冲突：先改开一边再写，别覆盖。",
            new[] { "skills/config" }, false),
        "secret_masked" => ("密钥字段读出来是掩码：给真实新值，或省略该字段保留原值，别把掩码写回去。",
            new[] { "skills/config" }, false),
        "real_run_disabled" => ("用户在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」后才能执行；别反复重试。",
            new[] { "rules", "skills/author" }, false),
        "run_in_trial_disabled" => ("草稿含启动 / 等待 / 停止运行：保存后让用户手动运行。",
            new[] { "skills/author" }, false),
        "needs_human" => ("这一步要人操作：把它留给用户，或改成可自动化的输入。",
            new[] { "skills/desktop" }, false),
        "busy" => ("当前没有可用运行槽位、同一动作已在队列，或同动作默认单实例已在运行（在动作编辑器「运行」页勾选「允许动作并发多实例」后按全局档位并发 / 排队）：等结束或 run_stop。", new[] { "rules" }, true),
        "resident_action" => ("常驻动作不能由 MCP 启动：请用户从面板 / 托盘手动运行。", new[] { "rules" }, false),
        "check_failed" => ("先 staging_check 修 error（看 issues.path 与每条的 hint）。",
            new[] { "skills/author", "rules" }, true),
        "invalid_program" => ("动作文本形状不对：先 staging_read 重读当前文本。",
            new[] { "skills/author" }, true),
        "invalid_inputs" => ("参数形状不对：按工具说明给（如 inputs 是 JSON 对象）。",
            new[] { "skills/author" }, false),
        "invalid_path" => ("步骤路径不存在：先 staging_read 看步骤行与 staging_check 的 path。",
            new[] { "skills/author" }, true),
        "internal_error" => ("内部错误：先 staging_read / config_get 看当前 revision 与内容，再决定是否重试。",
            new[] { "rules", "skills/config" }, false),
        "timeout" => ("超时：确认目标存在；等待类超时看 done / found，不要当异常。",
            new[] { "rules" }, true),
        "precondition" => ("前置条件不满足：按 hint 检查环境 / 参数。", new[] { "rules" }, true),
        "not_allowed" => ("目标被业务规则拒绝：看 issues[].message 先改关联项（如内置组 / 保留键 / 最后分组）。",
            new[] { "skills/config" }, false),
        "referenced_draft" => ("子动作草稿还被其他草稿引用（referencing[]）：先改 / 删引用方草稿再删它。",
            new[] { "skills/config" }, false),
        "draft_not_saved" => ("采纳前必须先保存：当前内容还没 staging_save 或保存后又改过，先 ltools_staging_save 再 ltools_staging_adopt。",
            new[] { "skills/config" }, false),
        "adopt_blocked" => ("采纳前静态校验有 error：按 issues[].path / message 用 staging_edit 改好，再 save 后采纳。",
            new[] { "skills/config", "skills/edit" }, true),
        "pending_subaction_adopt" => ("动作草稿引用了还没采纳的子动作草稿：先对该子动作草稿 staging_adopt(mode=new)，再采纳动作。",
            new[] { "skills/config" }, false),
        "source_changed" => ("mode=replace 的来源已被改 / 已删除 / 没有来源哈希：改用 mode=new 另存为新动作，或让用户处理。",
            new[] { "skills/config" }, false),
        _ => ("先按 docs 读对应文档；仍不确定就把 code / message 告诉用户。", new[] { "rules" }, true),
    };

    private static string Error(string tool, string code, string message,
        IReadOnlyList<LTools.Config.ConfigIssue>? issues = null, string? path = null,
        IReadOnlyDictionary<string, object?>? extra = null)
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
        if (issues is { Count: > 0 }) payload["issues"] = LTools.Core.Ai.ConfigPatch.IssueRows(issues);
        if (!string.IsNullOrWhiteSpace(path)) payload["path"] = path;
        if (extra != null)
            foreach ((string key, object? value) in extra) payload[key] = value;
        // 只有带分支的工具（staging_run）在 stateUnknown 时改挂那一条：先 check 读回，不重试。
        if (stateUnknown && RuleAttachments.HasBranch(tool))
            RuleAttachments.Attach(payload, tool, stateUnknown: true);
        return Serialize(payload);
    }
}
