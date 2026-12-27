using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Features.ActionGroups;

/// <summary>「添加到场景」的业务结果（<see cref="ActionGroupOps.AddToScene"/>）。</summary>
internal sealed record ActionGroupAddToSceneOutcome(
    bool Ok,
    string? Error,
    string GroupName,
    string SceneLabel,
    ActionGroupSceneAddResult Result);

/// <summary>「合并到场景分组」的业务结果（<see cref="ActionGroupOps.MergeIntoPanelGroup"/>）。</summary>
internal sealed record ActionGroupMergeIntoGroupOutcome(
    bool Ok,
    string? Error,
    string GroupName,
    string SceneLabel,
    string TargetGroupName,
    bool SourceEmpty,
    ActionGroupAppendCounts Counts);

/// <summary>删除动作组的执行结果（部分失败也按实际反馈）。</summary>
internal sealed record ActionGroupDeleteOutcome(
    bool GroupRemoved,
    string GroupName,
    int Deleted,
    int MissingSkipped,
    IReadOnlyList<(string Name, string Error)> Failures,
    string? Error);

/// <summary>
/// 动作组的写操作与场景联动：动作组配置读写只经 <see cref="ActionGroupStore"/>（ConfigIO 锁内严格读 → 改 → 写），
/// 动作库删除只经 <see cref="ActionWrites.Delete"/>（宿主转给执行器）。无变化不写盘、不通知。
/// </summary>
internal static class ActionGroupOps
{
    private static string Anchor(string? path) =>
        string.IsNullOrWhiteSpace(path) ? ConfigStore.Anchor : path;

    public static ActionGroupFile Load(string? path = null) => ActionGroupStore.Read(Anchor(path));

    private static void Notify(bool changed)
    {
        if (changed) ConfigStore.NotifyChanged();
    }

    // ============ 基础增删改 ============

    public static string? Create(string? name, out ActionGroupDto? created, string? path = null)
    {
        created = null;
        string? error = null;
        bool changed = false;
        ActionGroupDto? added = null;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                error = ActionGroupRules.ValidateName(name, file.Groups);
                if (error != null) return;
                added = ActionGroupRules.NewGroup(name, file.Groups);
                file.Groups.Add(added);
                changed = true;
            });
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        created = added;
        Notify(changed);
        return error;
    }

    public static string? Rename(string id, string? name, string? path = null)
    {
        string? error = null;
        bool changed = false;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null) { error = "动作组已经不在了，刷新后再试"; return; }
                error = ActionGroupRules.ValidateName(name, file.Groups, id);
                if (error != null) return;
                string value = ActionGroupRules.NormalizeName(name);
                if (string.Equals(group.Name, value, StringComparison.Ordinal)) return;
                group.Name = value;
                group.UpdatedAt = ActionGroupRules.NowStamp();
                changed = true;
            });
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        Notify(changed);
        return error;
    }

    public static string? SetDescription(string id, string? description, out bool changed, string? path = null)
    {
        changed = false;
        string? error = null;
        bool didChange = false;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null) { error = "动作组已经不在了，刷新后再试"; return; }
                error = ActionGroupRules.ValidateDescription(description);
                if (error != null) return;
                string value = ActionGroupRules.NormalizeDescription(description);
                if (string.Equals(group.Description, value, StringComparison.Ordinal)) return;
                group.Description = value;
                group.UpdatedAt = ActionGroupRules.NowStamp();
                didChange = true;
            });
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        changed = didChange;
        Notify(changed);
        return error;
    }

    /// <summary>把一批动作 Id 追加到组末尾（组内去重）。返回实际新增 / 跳过重复数量；无新增不写盘。</summary>
    public static ActionGroupAppendCounts AddActions(string id, IEnumerable<string>? actionIds, string? path = null)
    {
        var counts = new ActionGroupAppendCounts(0, 0);
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null) return;
                List<string> incoming = ActionGroupRules.DedupeIds(actionIds);
                counts = ActionGroupRules.AppendUnique(incoming, group.ActionIds);
                if (counts.Added > 0)
                    group.UpdatedAt = ActionGroupRules.NowStamp();
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ActionGroups", "追加动作组成员失败：" + ex.Message);
            return new ActionGroupAppendCounts(0, 0);
        }
        Notify(counts.Added > 0);
        return counts;
    }

    /// <summary>从动作组移除若干引用（动作本体保留）。返回实际移除数量；无变化不写盘。</summary>
    public static int RemoveActions(string id, IEnumerable<string>? actionIds, string? path = null)
    {
        int removed = 0;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null) return;
                var set = new HashSet<string>(ActionGroupRules.DedupeIds(actionIds), StringComparer.Ordinal);
                removed = group.ActionIds.RemoveAll(set.Contains);
                if (removed > 0) group.UpdatedAt = ActionGroupRules.NowStamp();
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ActionGroups", "移除动作组成员失败：" + ex.Message);
            return 0;
        }
        Notify(removed > 0);
        return removed;
    }

    /// <summary>组内成员拖动排序（<paramref name="toIndex"/> 是移除源项后的最终下标）。</summary>
    public static bool MoveMember(string id, int fromIndex, int toIndex, string? path = null)
    {
        bool changed = false;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null || fromIndex < 0 || fromIndex >= group.ActionIds.Count) return;
                int insert = Math.Clamp(toIndex, 0, group.ActionIds.Count - 1);
                if (insert == fromIndex) return;
                string moved = group.ActionIds[fromIndex];
                group.ActionIds.RemoveAt(fromIndex);
                group.ActionIds.Insert(insert, moved);
                group.UpdatedAt = ActionGroupRules.NowStamp();
                changed = true;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ActionGroups", "调整动作组成员顺序失败：" + ex.Message);
            return false;
        }
        Notify(changed);
        return changed;
    }

    /// <summary>动作组之间拖动排序（<paramref name="toIndex"/> 是移除源项后的最终下标）。</summary>
    public static bool MoveGroup(int fromIndex, int toIndex, string? path = null)
    {
        bool changed = false;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                if (fromIndex < 0 || fromIndex >= file.Groups.Count) return;
                int insert = Math.Clamp(toIndex, 0, file.Groups.Count - 1);
                if (insert == fromIndex) return;
                ActionGroupDto moved = file.Groups[fromIndex];
                file.Groups.RemoveAt(fromIndex);
                file.Groups.Insert(insert, moved);
                changed = true;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ActionGroups", "调整动作组顺序失败：" + ex.Message);
            return false;
        }
        Notify(changed);
        return changed;
    }

    /// <summary>复制动作组：新 Id、名称加「副本」、同说明与成员顺序。</summary>
    public static ActionGroupDto? Copy(string id, out string? error, string? path = null)
    {
        ActionGroupDto? copy = null;
        error = null;
        bool changed = false;
        string? copyError = null;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? source = ActionGroupRules.FindById(file, id);
                if (source == null) { copyError = "动作组已经不在了，刷新后再试"; return; }
                copy = ActionGroupRules.CopyGroup(source, file.Groups);
                file.Groups.Add(copy);
                changed = true;
            });
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
        error = copyError;
        Notify(changed);
        return copy;
    }

    /// <summary>解散动作组：只删组本身，动作与其它引用都不动。</summary>
    public static bool Dissolve(string id, out string groupName, out int actionCount, out string? error,
        string? path = null)
    {
        groupName = "";
        actionCount = 0;
        error = null;
        bool removed = false;
        string removedName = "";
        int removedCount = 0;
        string? dissolveError = null;
        try
        {
            ActionGroupStore.Modify(Anchor(path), file =>
            {
                ActionGroupDto? group = ActionGroupRules.FindById(file, id);
                if (group == null) { dissolveError = "动作组已经不在了，刷新后再试"; return; }
                removedName = ActionGroupRules.NormalizeName(group.Name);
                removedCount = ActionGroupRules.DedupeIds(group.ActionIds).Count;
                removed = ActionGroupRules.RemoveGroup(file, id);
            });
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        groupName = removedName;
        actionCount = removedCount;
        error = dissolveError;
        Notify(removed);
        return removed;
    }

    // ============ 删除动作组（影响清单） ============

    public static ActionGroupDeletePlan? BuildDeletePlan(string id, out string? error, string? path = null)
    {
        error = null;
        string anchor = Anchor(path);
        ActionGroupFile file;
        try
        {
            file = ActionGroupStore.Read(anchor);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }

        ActionGroupDto? group = ActionGroupRules.FindById(file, id);
        if (group == null)
        {
            error = "动作组已经不在了，刷新后再试";
            return null;
        }

        var liveNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ActionDto action in ActionRegistry.All)
        {
            if (string.IsNullOrWhiteSpace(action.Id)) continue;
            liveNames[action.Id] = string.IsNullOrWhiteSpace(action.Name) ? action.Id : action.Name;
        }

        TrayMenuFile? tray = null;
        try { tray = UiStore.Read(anchor).TrayMenu; }
        catch { /* 托盘菜单读不到只按 0 条计 */ }

        ActionGroupDeleteRefs RefsOf(string actionId)
        {
            var panelPlaces = PanelLibrary.FindReferences(actionId)
                .Select(r => $"{r.Area} · {r.SceneName} · {r.GroupName}")
                .ToList();
            var otherGroups = file.Groups
                .Where(g => !string.Equals(g.Id, group.Id, StringComparison.Ordinal)
                            && g.ActionIds.Contains(actionId, StringComparer.Ordinal))
                .Select(g => ActionGroupRules.NormalizeName(g.Name))
                .Where(n => n.Length > 0)
                .ToList();
            int hotkeys = HotkeyRegistry.File.Groups.Sum(g =>
                g.Bindings.Count(b => string.Equals(b.ActionId, actionId, StringComparison.Ordinal)));
            int triggers = TriggerRegistry.File.Rules.Count(r =>
                string.Equals(r.ActionRef, actionId, StringComparison.Ordinal));
            int trayCount = tray?.Items?.Count(i =>
                string.Equals(i.Kind, TrayMenuKinds.Action, StringComparison.Ordinal) &&
                string.Equals(i.Ref, actionId, StringComparison.Ordinal)) ?? 0;
            int floating = FloatingLibrary.Items.Count(i =>
                i.Members.Any(m => string.Equals(m.ActionId, actionId, StringComparison.Ordinal)));
            return new ActionGroupDeleteRefs(panelPlaces, otherGroups, hotkeys, triggers, trayCount, floating);
        }

        return ActionGroupRules.BuildDeletePlan(group, liveNames, RefsOf);
    }

    /// <summary>
    /// 删除动作组并删除组内动作：先移除组本身（单次原子写），再逐个走 <see cref="ActionWrites.Delete"/>
    /// （移回收站 + 清掉面板 / 热键 / 触发 / 托盘 / 悬浮 / 其它动作组里的引用）。
    /// </summary>
    public static ActionGroupDeleteOutcome DeleteGroupAndActions(string id, string? path = null)
    {
        ActionGroupDeletePlan? plan = BuildDeletePlan(id, out string? planError, path);
        if (plan == null)
            return new ActionGroupDeleteOutcome(false, "", 0, 0, Array.Empty<(string, string)>(), planError);

        try
        {
            ActionGroupStore.Modify(Anchor(path), file => ActionGroupRules.RemoveGroup(file, id));
        }
        catch (Exception ex)
        {
            return new ActionGroupDeleteOutcome(false, plan.GroupName, 0, 0,
                Array.Empty<(string, string)>(), ex.Message);
        }

        var failures = new List<(string Name, string Error)>();
        int deleted = 0;
        foreach (ActionGroupDeleteImpact impact in plan.Actions)
        {
            if (ActionWrites.Delete(impact.ActionId, out string? deleteError))
            {
                deleted++;
            }
            else
            {
                failures.Add((impact.Name, deleteError ?? "删除失败"));
            }
        }
        ConfigStore.NotifyChanged();
        return new ActionGroupDeleteOutcome(true, plan.GroupName, deleted, plan.MissingCount,
            failures, null);
    }

    // ============ 引用查询（删除动作确认 / 动作管理引用位置共用） ============

    /// <summary>动作被哪些动作组引用（用于动作删除确认文案）。</summary>
    public static List<string> GroupNamesForAction(string actionId, string? path = null)
    {
        try
        {
            return ActionGroupRules.FindGroupsForAction(Load(path), actionId)
                .Select(g => ActionGroupRules.NormalizeName(g.Name))
                .Where(n => n.Length > 0)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>动作删除确认里的动作组一行：「未加入」或「组A、组B」。</summary>
    public static string DescribeGroupsForAction(string actionId, string? path = null)
    {
        List<string> names = GroupNamesForAction(actionId, path);
        return names.Count == 0 ? "未加入" : string.Join("、", names);
    }

    // ============ 场景联动（快照引用） ============

    /// <summary>场景目标在菜单 / 对话框里的稳定键：区域键 + 场景键（通用区为 <c>common:common</c>）。</summary>
    public static string SceneTargetKey(PanelSceneTarget target) => target.Key + ":" + target.SceneKey;

    public static PanelSceneTarget? FindSceneTarget(string? key) =>
        string.IsNullOrEmpty(key)
            ? null
            : PanelGroupTargets.Scenes().FirstOrDefault(t => SceneTargetKey(t) == key);

    /// <summary>把动作组引用按顺序加到目标场景（无同名新建 / 有同名并入末尾去重；空组 / 全重复不写盘）。</summary>
    public static ActionGroupAddToSceneOutcome AddToScene(string groupId, string targetSceneKey, string? path = null)
    {
        ActionGroupDto? group = ActionGroupRules.FindById(Load(path), groupId);
        if (group == null)
            return new ActionGroupAddToSceneOutcome(false, "动作组已经不在了，刷新后再试", "", "", null!);

        PanelSceneTarget? target = FindSceneTarget(targetSceneKey);
        if (target == null)
            return new ActionGroupAddToSceneOutcome(false, "目标场景已经不在了，刷新后再试",
                ActionGroupRules.NormalizeName(group.Name), "", null!);

        string groupName = ActionGroupRules.NormalizeName(group.Name);
        string sceneLabel = target.PathName;
        ActionGroupSceneAddResult result = ActionGroupRules.ApplyAddToScene(
            groupName, group.ActionIds, target.Groups, PanelLibrary.NewGroupId);
        if (result.Applied)
        {
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();
        }
        return new ActionGroupAddToSceneOutcome(true, null, groupName, sceneLabel, result);
    }

    /// <summary>把动作组引用并入已存在的面板分组末尾（追加去重；保留目标分组，动作组不变）。</summary>
    public static ActionGroupMergeIntoGroupOutcome MergeIntoPanelGroup(
        string groupId, string targetGroupId, string? path = null)
    {
        ActionGroupDto? group = ActionGroupRules.FindById(Load(path), groupId);
        if (group == null)
            return new ActionGroupMergeIntoGroupOutcome(false, "动作组已经不在了，刷新后再试",
                "", "", "", false, new ActionGroupAppendCounts(0, 0));

        PanelGroupDto? target = PanelLibrary.FindGroup(targetGroupId)
                                 ?? PanelLibrary.Current.Context.Common.FirstOrDefault(g => g.Id == targetGroupId);
        if (target == null)
            return new ActionGroupMergeIntoGroupOutcome(false, "目标分组已经不在了，刷新后再试",
                ActionGroupRules.NormalizeName(group.Name), "", "", false, new ActionGroupAppendCounts(0, 0));

        PanelSceneTarget? located = PanelGroupTargets.LocateGroup(target);
        string sceneLabel = located?.PathName ?? PanelGroupTargets.CommonTitle;
        string groupName = ActionGroupRules.NormalizeName(group.Name);
        string targetName = PanelLibrary.DisplayGroupName(target);
        List<string> ids = ActionGroupRules.DedupeIds(group.ActionIds);
        bool empty = ids.Count == 0;
        ActionGroupAppendCounts counts = empty
            ? new ActionGroupAppendCounts(0, 0)
            : ActionGroupRules.MergeIntoPanelGroup(ids, target);

        if (counts.Added > 0)
        {
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();
        }
        return new ActionGroupMergeIntoGroupOutcome(true, null, groupName, sceneLabel, targetName, empty, counts);
    }
}
