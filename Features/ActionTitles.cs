using LTools.Core.Actions;

namespace LTools.Features;

/// <summary>按 Id 或标题找正式动作（<c>run.start</c> 的标题寻址）。</summary>
/// <remarks>
/// 标题只在**没有同 Id** 时兜底，且必须唯一：同名动作有两个时直接报错，不替用户猜。
/// </remarks>
internal static class ActionTitles
{
    public static ActionDto? Resolve(string? reference)
    {
        string text = (reference ?? "").Trim();
        if (text.Length == 0) return null;

        ActionDto? byId = ActionRegistry.FindById(text);
        if (byId != null) return byId;

        List<ActionDto> byName = ActionRegistry.All
            .Where(action => string.Equals((action.Name ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byName.Count == 1) return byName[0];
        if (byName.Count > 1)
            throw ActionErrors.Precondition(
                $"动作标题「{text}」不唯一（{byName.Count} 个同名动作）；请改用动作 Id");

        return null;
    }

    /// <summary>显示名：找到时用正式名称，找不到保留原始输入。</summary>
    public static string Describe(string reference) =>
        Resolve(reference)?.Name ?? (reference ?? "").Trim();
}
