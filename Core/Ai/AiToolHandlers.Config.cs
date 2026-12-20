using System.Collections.Generic;
using System.Text.Json;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现：配置域读写（<c>settings / ui / hotkeys / panel / floating / macros / triggers / ai</c>）。
/// 统一回执 / 错误包装由 <see cref="AiToolHandlers.Call"/> 处理；域适配器见 <see cref="ConfigPatch"/>。
/// </summary>
internal static partial class AiToolHandlers
{
    public static Dictionary<string, object?> ConfigGet(string domain, string? path) =>
        LTools.Core.Ai.ConfigPatch.Get(domain, path);

    public static Dictionary<string, object?> ConfigPatch(string domain, JsonElement ops,
        string? expectedRevision, string? requestId)
    {
        string key = (domain ?? "").Trim().ToLowerInvariant();
        string id = (requestId ?? "").Trim();
        string? effectiveId = id.Length == 0 ? null : id;
        if (Recall("ltools_config_patch", key, effectiveId) is { } replay) return replay;

        Dictionary<string, object?> payload =
            LTools.Core.Ai.ConfigPatch.Patch(key, ops, expectedRevision);
        if (effectiveId != null) payload["requestId"] = effectiveId;
        RuleAttachments.Attach(payload, "ltools_config_patch");
        OmitEmpty(payload, "assigned", "warnings");
        Remember("ltools_config_patch", key, effectiveId, payload);
        return payload;
    }
}
