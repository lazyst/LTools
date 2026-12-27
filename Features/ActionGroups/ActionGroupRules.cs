using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.ActionGroups;

/// <summary>「追加去重」的计数：新增多少条、跳过多少条重复。</summary>
internal readonly record struct ActionGroupAppendCounts(int Added, int Skipped);

/// <summary>「添加到场景」的预览（不改任何列表）。</summary>
internal sealed record ActionGroupSceneAddPreview(
    string TargetGroupId,
    string TargetGroupName,
    bool WillCreateGroup,
    int Added,
    int Skipped,
    bool IsEmpty);

/// <summary>「添加到场景」的执行结果。</summary>
internal sealed record ActionGroupSceneAddResult(
    bool Applied,
    string TargetGroupId,
    string TargetGroupName,
    bool CreatedGroup,
    int Added,
    int Skipped,
    bool IsEmpty);

/// <summary>一个动作被删除时会连带清理的其它引用位置（纯数据，便于自测）。</summary>
internal sealed record ActionGroupDeleteRefs(
    IReadOnlyList<string> PanelPlaces,
    IReadOnlyList<string> OtherActionGroups,
    int HotkeyCount,
    int TriggerCount,
    int TrayCount,
    int FloatingCount)
{
    public static readonly ActionGroupDeleteRefs None = new(
        Array.Empty<string>(), Array.Empty<string>(), 0, 0, 0, 0);
}

/// <summary>删除动作组影响清单里的一项。</summary>
internal sealed record ActionGroupDeleteImpact(
    string ActionId,
    string Name,
    IReadOnlyList<string> PanelPlaces,
    IReadOnlyList<string> OtherActionGroups,
    int HotkeyCount,
    int TriggerCount,
    int TrayCount,
    int FloatingCount)
{
    public bool HasOtherReferences =>
        PanelPlaces.Count > 0 || OtherActionGroups.Count > 0 ||
        HotkeyCount > 0 || TriggerCount > 0 || TrayCount > 0 || FloatingCount > 0;

    /// <summary>一行「其它引用位置」描述：「未被其它位置引用」或分号拼接的清单。</summary>
    public string DescribeOtherReferences()
    {
        if (!HasOtherReferences) return "未被其它位置引用";
        var parts = new List<string>();
        if (PanelPlaces.Count > 0) parts.Add("面板：" + string.Join("、", PanelPlaces));
        if (OtherActionGroups.Count > 0) parts.Add("动作组：" + string.Join("、", OtherActionGroups));
        if (HotkeyCount > 0) parts.Add($"热键 {HotkeyCount} 条");
        if (TriggerCount > 0) parts.Add($"自动触发 {TriggerCount} 条");
        if (TrayCount > 0) parts.Add("托盘菜单");
        if (FloatingCount > 0) parts.Add("悬浮项");
        return string.Join("；", parts);
    }
}

/// <summary>删除动作组的完整影响清单。</summary>
internal sealed record ActionGroupDeletePlan(
    string GroupId,
    string GroupName,
    IReadOnlyList<ActionGroupDeleteImpact> Actions,
    int MissingCount)
{
    public int TotalToDelete => Actions.Count;
    public int TotalMemberCount => Actions.Count + MissingCount;
}

/// <summary>
/// 动作组的纯逻辑：规范化、名称规则、引用去重、复制、添加到场景 / 合并到场景分组、解散 / 删除规划。
/// 不读写磁盘、不碰 WPF；落盘与刷新由 <see cref="ActionGroupOps"/> 统一负责。
/// </summary>
internal static class ActionGroupRules
{
    public const int MaxNameLength = 60;
    public const int MaxDescriptionLength = 500;
    public const string DefaultName = "新建动作组";
    public const string Unnamed = "未命名动作组";

    /// <summary>落盘时间戳格式（同 manifest 的 CreatedAt 风格）。</summary>
    public static string NowStamp() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

    public static string NormalizeName(string? name) => (name ?? "").Trim();

    public static string NormalizeDescription(string? text) => (text ?? "").Trim();

    /// <summary>校验名称：非空、≤60 字、同文件内忽略大小写不重名。</summary>
    public static string? ValidateName(string? name, IEnumerable<ActionGroupDto>? groups, string? excludeId = null)
    {
        string value = NormalizeName(name);
        if (value.Length == 0) return "动作组名称不能为空。";
        if (value.Length > MaxNameLength) return $"动作组名称不能超过 {MaxNameLength} 个字。";
        if (groups != null)
        {
            foreach (ActionGroupDto group in groups)
            {
                if (group == null) continue;
                if (!string.IsNullOrEmpty(excludeId) &&
                    string.Equals(group.Id, excludeId, StringComparison.Ordinal)) continue;
                if (string.Equals(NormalizeName(group.Name), value, StringComparison.OrdinalIgnoreCase))
                    return "已有同名动作组。";
            }
        }
        return null;
    }

    public static string? ValidateDescription(string? description)
    {
        string value = NormalizeDescription(description);
        return value.Length > MaxDescriptionLength ? $"说明不能超过 {MaxDescriptionLength} 个字。" : null;
    }

    /// <summary>与现有动作组不重名的新名称（避开已占用名称；用于复制 / 默认名）。</summary>
    public static string UniqueName(string? desired, IEnumerable<string> taken)
    {
        string value = NormalizeName(desired);
        if (value.Length == 0) value = Unnamed;
        if (value.Length > MaxNameLength) value = value[..MaxNameLength];
        var used = new HashSet<string>(taken ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return CopyNaming.Unique(value, used);
    }

    /// <summary>载入 / 保存时规范化的名称去重：重名后者加「 2」「 3」后缀（保留原名更贴近用户输入）。</summary>
    public static string DedupeName(string? desired, ICollection<string> used)
    {
        string value = NormalizeName(desired);
        if (value.Length == 0) value = Unnamed;
        if (value.Length > MaxNameLength) value = value[..MaxNameLength];
        if (!used.Contains(value)) { used.Add(value); return value; }

        for (int n = 2; ; n++)
        {
            string suffix = " " + n;
            string head = value;
            int allow = MaxNameLength - suffix.Length;
            if (head.Length > allow) head = head[..allow];
            string candidate = head + suffix;
            if (!used.Contains(candidate)) { used.Add(candidate); return candidate; }
        }
    }

    /// <summary>有序去重：去掉空白项与重复 Id，保留首次出现的位置。</summary>
    public static List<string> DedupeIds(IEnumerable<string>? ids)
    {
        var result = new List<string>();
        if (ids == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in ids)
        {
            string id = (raw ?? "").Trim();
            if (id.Length == 0) continue;
            if (seen.Add(id)) result.Add(id);
        }
        return result;
    }

    /// <summary>补齐 Id / 名称 / 说明 / 成员去重 / 名称唯一（幂等；空组保留）。</summary>
    public static void Normalize(ActionGroupFile? file)
    {
        if (file == null) return;
        file.Groups ??= new List<ActionGroupDto>();
        var cleaned = new List<ActionGroupDto>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ActionGroupDto? raw in file.Groups)
        {
            if (raw == null) continue;
            ActionGroupDto group = raw;
            string id = (group.Id ?? "").Trim();
            if (id.Length == 0 || !usedIds.Add(id))
            {
                id = IdFactory.NewId(usedIds.Contains);
                usedIds.Add(id);
            }
            group.Id = id;
            group.Name = DedupeName(group.Name, usedNames);
            string desc = NormalizeDescription(group.Description);
            if (desc.Length > MaxDescriptionLength) desc = desc[..MaxDescriptionLength];
            group.Description = desc;
            group.ActionIds = DedupeIds(group.ActionIds);
            group.CreatedAt ??= "";
            group.UpdatedAt ??= "";
            cleaned.Add(group);
        }
        file.Groups = cleaned;
    }

    public static ActionGroupDto? FindById(ActionGroupFile? file, string? id) =>
        string.IsNullOrEmpty(id) || file == null
            ? null
            : file.Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));

    public static ActionGroupDto? FindByName(ActionGroupFile? file, string? name, string? excludeId = null)
    {
        string value = NormalizeName(name);
        if (value.Length == 0 || file == null) return null;
        return file.Groups.FirstOrDefault(g =>
            !string.Equals(g.Id, excludeId, StringComparison.Ordinal) &&
            string.Equals(NormalizeName(g.Name), value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>新建一个空动作组（名称由调用方校验或先用默认名 / <see cref="UniqueName"/>）。</summary>
    public static ActionGroupDto NewGroup(string? name, IEnumerable<ActionGroupDto>? existing, string? now = null)
    {
        var groups = existing?.ToList() ?? new List<ActionGroupDto>();
        var ids = new HashSet<string>(groups.Select(g => g.Id), StringComparer.Ordinal);
        string stamp = now ?? NowStamp();
        return new ActionGroupDto
        {
            Id = IdFactory.NewId(ids.Contains),
            Name = NormalizeName(name),
            Description = "",
            ActionIds = new List<string>(),
            CreatedAt = stamp,
            UpdatedAt = stamp,
        };
    }

    /// <summary>默认新组名：「新建动作组」「新建动作组 2」…（避开已占用名称）。</summary>
    public static string SuggestNewName(IEnumerable<ActionGroupDto>? existing)
    {
        var names = new List<string>((existing ?? Array.Empty<ActionGroupDto>()).Select(g => NormalizeName(g.Name)));
        if (!names.Contains(DefaultName, StringComparer.OrdinalIgnoreCase)) return DefaultName;
        for (int n = 2; ; n++)
        {
            string candidate = $"{DefaultName} {n}";
            if (!names.Contains(candidate, StringComparer.OrdinalIgnoreCase)) return candidate;
        }
    }

    /// <summary>复制一个动作组：新 Id / 名称加「副本」/ 同说明与成员顺序（仍共享动作本体）。</summary>
    public static ActionGroupDto CopyGroup(ActionGroupDto source, IEnumerable<ActionGroupDto>? existing, string? now = null)
    {
        var groups = existing?.ToList() ?? new List<ActionGroupDto>();
        var ids = new HashSet<string>(groups.Select(g => g.Id), StringComparer.Ordinal);
        string stamp = now ?? NowStamp();
        return new ActionGroupDto
        {
            Id = IdFactory.NewId(ids.Contains),
            Name = UniqueName(source.Name, groups.Select(g => NormalizeName(g.Name))),
            Description = NormalizeDescription(source.Description),
            ActionIds = DedupeIds(source.ActionIds),
            CreatedAt = stamp,
            UpdatedAt = stamp,
        };
    }

    /// <summary>把一个动作从所有动作组里摘掉（空组保留）。返回是否有改动。</summary>
    public static bool RemoveActionReferences(ActionGroupFile? file, string? actionId)
    {
        if (file == null || string.IsNullOrWhiteSpace(actionId)) return false;
        bool changed = false;
        foreach (ActionGroupDto group in file.Groups)
        {
            List<string> ids = group.ActionIds;
            for (int i = ids.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(ids[i], actionId, StringComparison.Ordinal)) continue;
                ids.RemoveAt(i);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>清掉动作组里指向不存在动作的悬空 Id（空组保留）。返回是否有改动。</summary>
    public static bool RemoveMissingActionReferences(ActionGroupFile? file, ISet<string> liveActionIds)
    {
        if (file == null || liveActionIds == null) return false;
        bool changed = false;
        foreach (ActionGroupDto group in file.Groups)
        {
            if (group.ActionIds.RemoveAll(id => !liveActionIds.Contains(id)) > 0) changed = true;
        }
        return changed;
    }

    /// <summary>列出引用了某动作的全部动作组。</summary>
    public static List<ActionGroupDto> FindGroupsForAction(ActionGroupFile? file, string? actionId) =>
        file == null || string.IsNullOrEmpty(actionId)
            ? new List<ActionGroupDto>()
            : file.Groups.Where(g => g.ActionIds.Contains(actionId, StringComparer.Ordinal)).ToList();

    /// <summary>动作组里引用的、当前仍在动作库里的动作 Id（按组内顺序）。</summary>
    public static List<string> LiveActionIds(ActionGroupDto group, IReadOnlyDictionary<string, string> liveActionNames) =>
        DedupeIds(group.ActionIds).Where(liveActionNames.ContainsKey).ToList();

    // ============ 追加去重 / 场景联动 ============

    public static ActionGroupAppendCounts CountAppendUnique(IReadOnlyList<string>? source, IReadOnlyList<string>? target)
    {
        var seen = new HashSet<string>(target ?? Array.Empty<string>(), StringComparer.Ordinal);
        int added = 0, skipped = 0;
        if (source != null)
        {
            foreach (string id in DedupeIds(source))
            {
                if (seen.Add(id)) added++;
                else skipped++;
            }
        }
        return new ActionGroupAppendCounts(added, skipped);
    }

    public static ActionGroupAppendCounts AppendUnique(IReadOnlyList<string>? source, List<string> target)
    {
        var seen = new HashSet<string>(target, StringComparer.Ordinal);
        int added = 0, skipped = 0;
        if (source != null)
        {
            foreach (string id in DedupeIds(source))
            {
                if (seen.Add(id)) { target.Add(id); added++; }
                else skipped++;
            }
        }
        return new ActionGroupAppendCounts(added, skipped);
    }

    /// <summary>面板分组的显示名（与 <see cref="Panel.PanelLibrary.DisplayGroupName"/> 同一口径）。</summary>
    private static string PanelGroupDisplayName(PanelGroupDto? group) =>
        group == null || string.IsNullOrWhiteSpace(group.Name) ? "开始" : group.Name;

    private static PanelGroupDto? FindSceneGroupByName(IReadOnlyList<PanelGroupDto> sceneGroups, string groupName)
    {
        string name = NormalizeName(groupName);
        return sceneGroups.FirstOrDefault(g =>
            string.Equals(PanelGroupDisplayName(g).Trim(), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>预览「添加到场景」：无同名分组 → 新建；有同名 → 并入末尾（去重）；空组 → IsEmpty。</summary>
    public static ActionGroupSceneAddPreview PreviewAddToScene(
        string groupName, IReadOnlyList<string>? sourceActionIds, IReadOnlyList<PanelGroupDto> sceneGroups)
    {
        string name = NormalizeName(groupName);
        List<string> ids = DedupeIds(sourceActionIds);
        if (ids.Count == 0)
            return new ActionGroupSceneAddPreview("", name, false, 0, 0, true);

        PanelGroupDto? existing = FindSceneGroupByName(sceneGroups, name);
        if (existing == null)
            return new ActionGroupSceneAddPreview("", name, true, ids.Count, 0, false);

        ActionGroupAppendCounts counts = CountAppendUnique(ids, existing.Actions);
        return new ActionGroupSceneAddPreview(existing.Id, PanelGroupDisplayName(existing),
            false, counts.Added, counts.Skipped, false);
    }

    /// <summary>
    /// 执行「添加到场景」：没有同名分组就在场景末尾新建同名分组，有同名分组就并入末尾（去重）。
    /// 保留动作组本身；返回是否真的改动（全重复 / 空组不写盘）。
    /// </summary>
    public static ActionGroupSceneAddResult ApplyAddToScene(
        string groupName, IReadOnlyList<string>? sourceActionIds,
        List<PanelGroupDto> sceneGroups, Func<string> newGroupId)
    {
        string name = NormalizeName(groupName);
        List<string> ids = DedupeIds(sourceActionIds);
        if (ids.Count == 0)
            return new ActionGroupSceneAddResult(false, "", name, false, 0, 0, true);

        PanelGroupDto? target = FindSceneGroupByName(sceneGroups, name);
        bool created = false;
        if (target == null)
        {
            target = new PanelGroupDto { Id = newGroupId(), Name = name, Actions = new List<string>() };
            sceneGroups.Add(target);
            created = true;
        }
        ActionGroupAppendCounts counts = AppendUnique(ids, target.Actions);
        return new ActionGroupSceneAddResult(created || counts.Added > 0, target.Id,
            PanelGroupDisplayName(target), created, counts.Added, counts.Skipped, false);
    }

    /// <summary>把动作组引用按顺序追加到目标面板分组末尾（去重）；目标分组 Id / 名称 / 原有顺序不变。</summary>
    public static ActionGroupAppendCounts MergeIntoPanelGroup(
        IReadOnlyList<string>? sourceActionIds, PanelGroupDto target)
    {
        target.Actions ??= new List<string>();
        return AppendUnique(sourceActionIds, target.Actions);
    }

    /// <summary>解散动作组：只删组本身。返回是否确实删掉。</summary>
    public static bool RemoveGroup(ActionGroupFile? file, string? groupId)
    {
        if (file == null || string.IsNullOrEmpty(groupId)) return false;
        return file.Groups.RemoveAll(g => string.Equals(g.Id, groupId, StringComparison.Ordinal)) > 0;
    }

    // ============ 删除影响规划 ============

    /// <summary>
    /// 生成删除动作组的影响清单：按组内顺序列出仍在动作库的动作及其它引用位置；已不存在的动作只计缺失数。
    /// <paramref name="refsOf"/> 由调用方读取面板 / 热键 / 触发 / 托盘 / 悬浮 / 其它动作组快照。
    /// </summary>
    public static ActionGroupDeletePlan BuildDeletePlan(
        ActionGroupDto group,
        IReadOnlyDictionary<string, string> liveActionNames,
        Func<string, ActionGroupDeleteRefs> refsOf)
    {
        var impacts = new List<ActionGroupDeleteImpact>();
        int missing = 0;
        foreach (string id in DedupeIds(group.ActionIds))
        {
            if (!liveActionNames.TryGetValue(id, out string? name))
            {
                missing++;
                continue;
            }
            ActionGroupDeleteRefs refs = refsOf(id) ?? ActionGroupDeleteRefs.None;
            impacts.Add(new ActionGroupDeleteImpact(
                id, name,
                refs.PanelPlaces ?? Array.Empty<string>(),
                refs.OtherActionGroups ?? Array.Empty<string>(),
                refs.HotkeyCount, refs.TriggerCount, refs.TrayCount, refs.FloatingCount));
        }
        return new ActionGroupDeletePlan(group.Id, NormalizeName(group.Name), impacts, missing);
    }
}
