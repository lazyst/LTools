using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features.Builtin;

namespace LTools.Features;

/// <summary>一条同键冲突：哪个预设组里的哪条绑定。</summary>
internal sealed record HotkeyConflict(HotkeyGroup Group, HotkeyBinding Binding);

/// <summary>移动绑定到别的预设组的结果。</summary>
/// <param name="Count">实际挪过去的条数（0 = 没挪：组不对 / 内置组 / 传进来的 Id 都不在原组）。</param>
/// <param name="Error">失败原因；<c>null</c> = 正常。</param>
internal sealed record HotkeyMoveResult(int Count, string? Error);

/// <summary>面板入口保存一条绑定的结果。</summary>
/// <param name="GroupName">落进的预设组名（失败时为空）。</param>
/// <param name="GroupEnabled">该组启用着没有（停用的组写进去也不生效）。</param>
/// <param name="Error">失败原因；<c>null</c> = 已写盘。</param>
internal sealed record HotkeySaveResult(string GroupName, bool GroupEnabled, string? Error);

/// <summary>删除某个动作全部热键绑定的结果。</summary>
/// <param name="Removed">实际删掉的绑定条数。</param>
/// <param name="Error">失败原因；<c>null</c> = 正常。</param>
internal sealed record HotkeyDeleteResult(int Removed, string? Error);

/// <summary>
/// 热键绑定的读 / 写入口（面板磁贴右键「绑定热键」用；设置页保存仍整份写，见 <c>HotkeysView.Save</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 面板只做「为这个动作建 / 改一条」：动作已有绑定就改那一条（条数不增），否则新建一条落进
/// 「我的热键」组（组不存在就建）。组选择、排序、启停、删除都在「设置 → 热键」页。
/// </para>
/// <para>
/// 写盘走 <see cref="HotkeyStore.Modify"/>（读磁盘 → 只改这一条 → 只写 <c>hotkeys.json</c>），
/// 不整份覆盖别人的改动；写完 <see cref="HotkeyRegistry.Load"/>，钩子下一按就是新配置。
/// </para>
/// </remarks>
internal static class HotkeyOps
{
    /// <summary>面板入口新建绑定固定落这个组；组不存在就建（与热键页「＋ 新建」同名）。</summary>
    public const string DefaultGroupName = "我的热键";

    /// <summary>一个动作当前有多少条热键绑定（跨所有预设组；对话框据此决定删除按钮显隐）。</summary>
    public static int CountForAction(string actionId, HotkeyFile? file = null)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return 0;
        return (file ?? HotkeyRegistry.File).Groups.Sum(g => g.Bindings.Count(b =>
            string.Equals(b.ActionId, actionId, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 删除一个动作的全部热键绑定（跨所有预设组；组本身保留，动作本体不碰）。
    /// 唯一删除入口：界面对话框与自测都走这里，写盘后立即刷新运行期热键表并广播配置变更。
    /// </summary>
    public static HotkeyDeleteResult DeleteForAction(string path, string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return new HotkeyDeleteResult(0, null);

        HotkeyFile? written = null;
        int removed = 0;
        try
        {
            HotkeyStore.Modify(path, file =>
            {
                foreach (var group in file.Groups)
                {
                    int before = group.Bindings.Count;
                    group.Bindings.RemoveAll(b =>
                        string.Equals(b.ActionId, actionId, StringComparison.Ordinal));
                    removed += before - group.Bindings.Count;
                }
                if (removed == 0) return;

                file.Normalize();
                written = file;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkeys", "删除动作的热键绑定失败：" + ex.Message);
            return new HotkeyDeleteResult(0, ex.Message);
        }

        if (written != null)
        {
            HotkeyRegistry.Load(written);   // 钩子立即按新绑定表匹配
            ConfigStore.NotifyChanged();    // 已打开的热键页 / 面板同步刷新
        }
        return new HotkeyDeleteResult(removed, null);
    }

    /// <summary>
    /// 该动作已有的第一条绑定（按组顺序 → 组内顺序取第一条）；没有返回 null。
    /// 面板入口据此决定「改这一条」还是「新建一条」。
    /// </summary>
    public static (HotkeyGroup Group, HotkeyBinding Binding)? Find(string actionId, HotkeyFile? file = null)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return null;

        foreach (var group in (file ?? HotkeyRegistry.File).Groups)
        {
            var binding = group.Bindings.FirstOrDefault(b =>
                string.Equals(b.ActionId, actionId, StringComparison.Ordinal));
            if (binding != null) return (group, binding);
        }
        return null;
    }

    /// <summary>
    /// 同一条组合键在「已启用的组」里被谁用着（口径与热键页标红一致：只算已启用组里的重复组合键）。
    /// </summary>
    /// <param name="chord">canonical 写法的组合键。</param>
    /// <param name="excludeBindingId">要排除的绑定 Id（改自己那一条时不算自己）。</param>
    public static IReadOnlyList<HotkeyConflict> Conflicts(string chord, string? excludeBindingId,
        HotkeyFile? file = null)
    {
        var result = new List<HotkeyConflict>();
        string key = HotkeyChord.Normalize(chord);
        if (key.Length == 0) return result;

        foreach (var group in (file ?? HotkeyRegistry.File).Groups)
        {
            if (!group.Enabled) continue;
            foreach (var binding in group.Bindings)
            {
                if (!binding.Enabled) continue;
                if (binding.Chord.Length == 0) continue;
                if (!string.Equals(HotkeyChord.Normalize(binding.Chord), key, StringComparison.Ordinal)) continue;
                if (excludeBindingId is { Length: > 0 }
                    && string.Equals(binding.Id, excludeBindingId, StringComparison.Ordinal)) continue;
                result.Add(new HotkeyConflict(group, binding));
            }
        }
        return result;
    }

    /// <summary>
    /// 保存前的冲突确认文案；<c>null</c> = 没有冲突，直接保存。
    /// 确认后两条并存：不替换、不删旧绑定（替换等于悄悄删掉另一个动作的绑定）。
    /// </summary>
    public static string? ConflictConfirmText(string chord, string? excludeBindingId, HotkeyFile? file = null)
    {
        var conflicts = Conflicts(chord, excludeBindingId, file);
        if (conflicts.Count == 0) return null;

        var first = conflicts[0];
        string text = $"{HotkeyChord.Format(chord)} 已被「{BindingRef.Describe(first.Binding.ActionId)}」占用"
            + $"（组：{first.Group.Name}），仍然保存？";
        if (conflicts.Count > 1) text += $"另有 {conflicts.Count - 1} 条绑定用的是同一个组合键。";
        return text + "\n\n" + ConflictTail;
    }

    /// <summary>两条并存的口径：同一句同时用于「新增绑定」与「移到别的组」两处确认。</summary>
    private const string ConflictTail =
        "保存后两条并存：生效范围重叠时只有排在前面的那条会触发；"
        + "不替换、也不删掉原来那条。要替换请到「设置 → 热键」改绑。";

    /// <summary>
    /// 移到目标组前的同键确认（口径与 <see cref="ConflictConfirmText"/> 一致：只算目标组里**启用着**的同键条目）：
    /// <c>null</c> = 没有冲突，直接移。确认后两条并存，不替换目标组里那条。
    /// </summary>
    public static string? MoveConflictText(HotkeyGroup target, IReadOnlyList<HotkeyBinding> moving)
    {
        var lines = new List<string>();
        foreach (var binding in moving)
        {
            string chord = HotkeyChord.Normalize(binding.Chord);
            if (chord.Length == 0) continue;

            var clash = target.Bindings.FirstOrDefault(b =>
                b.Enabled
                && !string.Equals(b.Id, binding.Id, StringComparison.Ordinal)
                && string.Equals(HotkeyChord.Normalize(b.Chord), chord, StringComparison.Ordinal));
            if (clash == null) continue;

            lines.Add($"{HotkeyChord.Format(chord)} 已被「{BindingRef.Describe(clash.ActionId)}」占用"
                + $"（组：{target.Name}），仍然保存？");
        }

        return lines.Count == 0 ? null : string.Join("\n", lines) + "\n\n" + ConflictTail;
    }

    /// <summary>
    /// 绑定能移到哪些组：当前组不在内（已经在里面），内置组不在内（内容由播种维护，不接收用户条目）。
    /// 列表每次从传进来的那份配置现算，组增删后菜单跟着变。
    /// </summary>
    public static IReadOnlyList<HotkeyGroup> MoveTargets(HotkeyFile file, string? currentGroupId) =>
        file.Groups
            .Where(g => !string.Equals(g.Id, currentGroupId, StringComparison.Ordinal))
            .Where(g => !HotkeySeeding.IsBuiltInGroup(g))
            .ToList();

    /// <summary>
    /// 把几条绑定从一组挪到另一组（唯一写入口）：只改归属，<c>Chord</c> / 动作 / 生效范围 / 备注 / Id 原样。
    /// </summary>
    /// <param name="path">配置锚点（自测传临时目录）。</param>
    /// <param name="fromGroupId">原组。</param>
    /// <param name="toGroupId">目标组（内置组 / 同一个组一律不动）。</param>
    /// <param name="bindingIds">要挪的绑定 Id（不在原组里的跳过）。</param>
    public static HotkeyMoveResult Move(string path, string fromGroupId, string toGroupId,
        IReadOnlyList<string> bindingIds)
    {
        HotkeyFile? written = null;
        int moved = 0;

        try
        {
            HotkeyStore.Modify(path, file =>
            {
                var from = file.Groups.FirstOrDefault(g =>
                    string.Equals(g.Id, fromGroupId, StringComparison.Ordinal));
                var to = file.Groups.FirstOrDefault(g =>
                    string.Equals(g.Id, toGroupId, StringComparison.Ordinal));
                if (from == null || to == null || ReferenceEquals(from, to)) return;
                if (HotkeySeeding.IsBuiltInGroup(to)) return;   // 内置组不接收用户条目

                foreach (string id in bindingIds)
                {
                    int index = from.Bindings.FindIndex(b =>
                        string.Equals(b.Id, id, StringComparison.Ordinal));
                    if (index < 0) continue;

                    var binding = from.Bindings[index];
                    from.Bindings.RemoveAt(index);
                    to.Bindings.Add(binding);   // 同一个对象：除归属外一个字都不改
                    moved++;
                }

                if (moved == 0) return;

                file.Normalize();
                written = file;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkeys", "移动热键到别的预设组失败：" + ex.Message);
            return new HotkeyMoveResult(0, ex.Message);
        }

        if (written != null) HotkeyRegistry.Load(written);   // 钩子立即按新组顺序匹配
        return new HotkeyMoveResult(moved, null);
    }

    /// <summary>面板入口保存一条绑定（唯一写入口）。</summary>
    /// <param name="path">配置锚点（自测传临时目录）。</param>
    /// <param name="draft">录入框的结果（<see cref="HotkeyBinding.Id"/> 非空 = 改这一条）。</param>
    /// <param name="groupId">改的那条所在的组；新建传 null = 落「我的热键」。</param>

    /// <summary>
    /// 保存前的冲突确认（面板入口）：没有冲突直接写；有冲突必须用户确认过才写。
    /// 取消时调用方立即返回，一个字都不写盘。
    /// </summary>
    /// <param name="warning"><see cref="ConflictConfirmText"/> 的结果（null = 没有冲突）。</param>
    /// <param name="confirm">弹确认框问一次（返回 true = 仍然保存）。</param>
    public static bool AllowSave(string? warning, Func<string, bool> confirm) =>
        warning == null || confirm(warning);

    /// <summary>面板入口保存一条绑定（唯一写入口）。</summary>
    /// <param name="path">配置锚点（自测传临时目录）。</param>
    /// <param name="draft">录入框的结果（<see cref="HotkeyBinding.Id"/> 非空 = 改这一条）。</param>
    /// <param name="groupId">改的那条所在的组；新建传 null = 落「我的热键」。</param>
    public static HotkeySaveResult Save(string path, HotkeyBinding draft, string? groupId)
    {
        HotkeyFile? written = null;
        string groupName = "";
        bool groupEnabled = true;

        try
        {
            HotkeyStore.Modify(path, file =>
            {
                var group = ResolveGroup(file, groupId);
                groupName = group.Name;
                groupEnabled = group.Enabled;

                var copy = draft.Clone();
                if (string.IsNullOrWhiteSpace(copy.Id)) copy.Id = file.NewId();

                int index = group.Bindings.FindIndex(b => string.Equals(b.Id, copy.Id, StringComparison.Ordinal));
                if (index >= 0) group.Bindings[index] = copy;
                else group.Bindings.Add(copy);

                file.Normalize();
                written = file;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkeys", "保存 configs/hotkeys.json 失败：" + ex.Message);
            return new HotkeySaveResult("", true, ex.Message);
        }

        if (written != null) HotkeyRegistry.Load(written);   // 钩子立即生效（不必重启）
        return new HotkeySaveResult(groupName, groupEnabled, null);
    }

    /// <summary>要改的那条所在的组；没有就按组名找「我的热键」，再没有就建一个。</summary>
    private static HotkeyGroup ResolveGroup(HotkeyFile file, string? groupId)
    {
        if (groupId is { Length: > 0 })
        {
            var existing = file.Groups.FirstOrDefault(g =>
                string.Equals(g.Id, groupId, StringComparison.Ordinal));
            if (existing != null) return existing;
        }

        var byName = file.Groups.FirstOrDefault(g =>
            !g.BuiltIn && string.Equals((g.Name ?? "").Trim(), DefaultGroupName, StringComparison.Ordinal));
        if (byName != null) return byName;

        var group = new HotkeyGroup { Id = file.NewId(), Name = DefaultGroupName, Enabled = true };
        file.Groups.Add(group);
        return group;
    }
}
