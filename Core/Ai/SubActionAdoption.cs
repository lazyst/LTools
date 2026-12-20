using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>子动作草稿采纳结果。</summary>
internal sealed record SubActionAdoptionResult(string SubActionId, bool Created);

/// <summary>
/// 子动作草稿 → 正式公共子动作。面板暂存区点「采纳」与 MCP <c>ltools_staging_adopt</c> 共用同一份语义。
/// </summary>
internal static class SubActionAdoption
{
    /// <summary>
    /// 覆盖来源的前置判定：无来源 / 来源已不存在 / 来源哈希变了返回原因，可以覆盖返回 null。
    /// 覆盖采纳与 MCP <c>staging_adopt(mode=replace)</c> 共用同一份比较。
    /// </summary>
    internal static string? ReplaceBlockedReason(DraftMeta meta)
    {
        string sourceId = (meta.BaseSubActionId ?? "").Trim();
        if (sourceId.Length == 0)
            return "这个草稿不是从已有子动作复制的，只能采纳为新子动作";

        string? current = SubActionStore.Revision(sourceId);
        if (current == null)
            return $"来源子动作已不存在（{sourceId}），请另存为新子动作";
        if (string.IsNullOrWhiteSpace(meta.BaseSourceHash) ||
            !string.Equals(current, meta.BaseSourceHash, StringComparison.OrdinalIgnoreCase))
            return "来源子动作在你复制之后已被修改，覆盖会丢掉那些改动；请另存为新子动作";
        return null;
    }

    /// <summary>
    /// <paramref name="mode"/> = <c>new</c>（新子动作 / 另存为）或 <c>replace</c>（覆盖来源）。
    /// 覆盖前用来源哈希做 CAS；新建时复制草稿 <c>files/</c>。
    /// </summary>
    public static SubActionAdoptionResult Adopt(string draftId, string mode)
    {
        draftId = (draftId ?? "").Trim();
        var meta = DraftStore.Find(draftId) ?? throw new ActionException($"草稿不存在：{draftId}");
        if (meta.Kind != DraftKind.subaction)
            throw new ActionException("这不是公共子动作草稿，不能采纳为子动作");

        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new ActionException(snapshot.Error ?? "草稿内容不完整，无法采纳");

        var check = SubActionDraftRunner.Check(snapshot);
        if (!check.Ok)
        {
            string detail = string.Join("；", check.Issues
                .Where(i => i.Severity == IssueSeverity.error)
                .Take(5)
                .Select(i => i.Label + i.Message));
            throw new ActionException($"静态校验没通过，先修好再采纳：{detail}");
        }

        bool replace = mode.Equals("replace", StringComparison.OrdinalIgnoreCase);
        string sourceId = (meta.BaseSubActionId ?? "").Trim();
        string targetId;
        bool created;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (replace)
        {
            string? blocked = ReplaceBlockedReason(meta);
            if (blocked != null) throw new ActionException(blocked);

            targetId = sourceId;
            created = false;
        }
        else
        {
            targetId = sourceId.Length == 0 ? meta.Id : SubActionStore.NewId();
            if (sourceId.Length == 0 && SubActionStore.Exists(targetId))
                targetId = SubActionStore.NewId();
            created = true;

            // 复制来源的子动作里可能有自调用：新 id 必须把这些引用一起改过来。
            if (sourceId.Length > 0 && !string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase))
                map[sourceId] = targetId;
        }

        SubActionDef def = SubActionDraft.ToDef(snapshot.Program, targetId);
        string draftFiles = DraftStore.FilesDir(draftId);
        if (map.Count > 0) SubActionRefRewriter.Apply(def, map, resourceRoot: draftFiles);

        var finalCheck = ActionValidator.ValidateSubAction(def, snapshot.Revision,
            draftFiles, draftCheck: true);
        if (!finalCheck.Ok)
        {
            string detail = string.Join("；", finalCheck.Issues
                .Where(i => i.Severity == IssueSeverity.error)
                .Take(5)
                .Select(i => i.Label + i.Message));
            throw new ActionException($"采纳前校验失败：{detail}");
        }

        SubActionStore.Save(def, createNew: created, sourceFilesDir: draftFiles);

        string? savedHash = SubActionStore.Revision(targetId);
        try
        {
            DraftStore.MarkSubActionAdopted(draftId, targetId, savedHash);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Ai", $"子动作草稿 {draftId} 已采纳为 {targetId}，但记录状态失败：{ex.Message}");
        }

        AppLog.Info("Ai", $"采纳子动作草稿 {draftId} → {targetId}（{(created ? "新建" : "覆盖")}）");
        return new SubActionAdoptionResult(targetId, created);
    }
}
