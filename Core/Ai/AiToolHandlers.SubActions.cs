using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Native;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 子动作（只读 + 校验） ============

    /// <summary>
    /// 只校验不落盘：AI 写完先跑一遍，拿到和编辑器「校验」同一套问题清单。
    /// </summary>
    public static Dictionary<string, object?> SubActionsCheck(JsonElement program)
    {
        var def = ParseSubAction(program);
        var result = ActionValidator.ValidateSubAction(def, SubActionStore.Revision(def.Id));
        return CheckPayload(result, result.Ok, parseError: null);
    }

    /// <summary>
    /// 子动作的签名（id / 名称 / 输入 / 输出）。给 <c>sub.run</c> 的动作单元规格一起返回，
    /// agent 才知道该传哪些参数名——这些名字不在动作单元声明里，是每个子动作自己的变量。
    /// </summary>
    private static Dictionary<string, object?> Signature(SubActionDef def) => new()
    {
        ["id"] = def.Id,
        ["name"] = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name,
        ["inputs"] = def.Variables
            .Where(v => v.Direction == VariableDirection.input)
            .Select(v => new Dictionary<string, object?>
            {
                ["key"] = v.Key,
                ["type"] = v.Type.ToString(),
                ["required"] = IsEmptyValue(v.Seed()),
                ["default"] = v.Seed(),
                ["description"] = v.Label,
            })
            .ToList(),
        ["outputs"] = def.Variables
            .Where(v => v.Direction == VariableDirection.output)
            .Select(v => new Dictionary<string, object?>
            {
                ["key"] = v.Key,
                ["type"] = v.Type.ToString(),
                ["description"] = v.Label,
            })
            .ToList(),
    };

    private static bool IsEmptyValue(Value value) => value.Kind switch
    {
        ValueKind.text => value.AsText().Length == 0,
        ValueKind.list => value.Items.Count == 0,
        ValueKind.@object => value.Members.Count == 0,
        _ => false,
    };

    public static Dictionary<string, object?> StagingList()
    {
        var drafts = DraftStore.List().Select(meta => new Dictionary<string, object?>
        {
            ["id"] = meta.Id,
            ["title"] = meta.Title,
            ["status"] = meta.Status.ToString(),
            ["origin"] = meta.Origin,
            ["createdAt"] = meta.CreatedAt,
            ["updatedAt"] = meta.UpdatedAt,
            ["savedRevision"] = meta.SavedRevision,
            ["editVersion"] = meta.EditVersion,
            ["baseActionId"] = meta.BaseActionId,
            ["promotedActionId"] = meta.PromotedActionId,
            ["summary"] = meta.Summary,
        }).ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = drafts.Count,
            ["drafts"] = drafts,
        };
    }

}
