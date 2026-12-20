using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features.Builtin;

namespace LTools.Features;

/// <summary>一条非阻断热键提示（普通同键冲突 / 单键）；写盘成功但回执要提示。</summary>
internal sealed record HotkeyRuleWarning(string Code, string Path, string Message, IReadOnlyList<string>? With = null);

/// <summary>
/// 热键域纯校验：组合键解析、引用存在、作用范围、内置组保护、保留热键硬冲突与普通冲突提示。
/// </summary>
internal static class HotkeyRules
{
    /// <summary>
    /// 校验最终热键文件（<paramref name="before"/> 用于识别删内置组 / 移入内置组与受保护标记）。
    /// 返回字段级问题；代码为 <c>reserved_hotkey</c> / <c>built_in_group</c> / <c>built_in_target</c> /
    /// <c>chord_invalid</c> / <c>action_missing</c> 等，由适配器映射为对应顶层错误码。
    /// </summary>
    internal static List<ConfigIssue> Validate(HotkeyFile before, HotkeyFile after, MacroConfig macros)
    {
        var issues = new List<ConfigIssue>();
        if (!Enum.IsDefined(after.DefaultScope))
            issues.Add(new ConfigIssue("/defaultScope", "invalid_value", "defaultScope 只能是 inherit / all / whitelist / blacklist。"));

        if (after.Groups == null)
        {
            issues.Add(new ConfigIssue("/groups", "required", "groups 必须是数组。"));
            return issues;
        }
        if (after.DefaultFilter == null)
            issues.Add(new ConfigIssue("/defaultFilter", "required", "defaultFilter 必须是对象。"));

        List<(string Field, string Chord)> reserved = EffectiveReserved(macros);
        var beforeGroups = (before.Groups ?? new List<HotkeyGroup>()).ToList();
        var afterGroups = after.Groups;

        for (int gi = 0; gi < afterGroups.Count; gi++)
        {
            HotkeyGroup? group = afterGroups[gi];
            if (group == null)
            {
                issues.Add(new ConfigIssue("/groups/" + gi, "invalid_value", "热键组不能为 null。"));
                continue;
            }
            string groupPath = string.IsNullOrWhiteSpace(group.Id) ? "/groups/" + gi : "/groups/@" + group.Id;
            if (!Enum.IsDefined(group.Scope))
                issues.Add(new ConfigIssue(groupPath + "/scope", "invalid_value", "scope 只能是 inherit / all / whitelist / blacklist。"));
            if (group.Bindings == null)
            {
                issues.Add(new ConfigIssue(groupPath + "/bindings", "required", "bindings 必须是数组。"));
                continue;
            }

            for (int bi = 0; bi < group.Bindings.Count; bi++)
            {
                HotkeyBinding? binding = group.Bindings[bi];
                if (binding == null)
                {
                    issues.Add(new ConfigIssue(groupPath + "/bindings/" + bi, "invalid_value", "热键绑定不能为 null。"));
                    continue;
                }
                string bindingPath = string.IsNullOrWhiteSpace(binding.Id)
                    ? groupPath + "/bindings/-"
                    : groupPath + "/bindings/@" + binding.Id;
                if (!Enum.IsDefined(binding.Scope))
                    issues.Add(new ConfigIssue(bindingPath + "/scope", "invalid_value", "scope 只能是 inherit / all / whitelist / blacklist。"));

                string chordText = binding.Chord ?? "";
                if (!string.IsNullOrWhiteSpace(chordText)
                    && !HotkeyChord.TryParse(chordText, out _, out string chordError))
                {
                    issues.Add(new ConfigIssue(bindingPath + "/chord", "chord_invalid", "快捷键无效：" + chordError));
                }

                string actionId = (binding.ActionId ?? "").Trim();
                if (actionId.Length == 0 || !BindingRef.Exists(actionId))
                    issues.Add(new ConfigIssue(bindingPath + "/actionId", "action_missing", "动作或功能不存在：" + actionId));

                if (!group.Enabled || !binding.Enabled || string.IsNullOrWhiteSpace(chordText)) continue;
                if (!HotkeyChord.TryParse(chordText, out HotkeyChord chord, out _)) continue;
                string canonical = chord.ToText();
                foreach ((string field, string reservedChord) in reserved)
                {
                    if (!string.Equals(canonical, reservedChord, StringComparison.Ordinal)) continue;
                    issues.Add(new ConfigIssue(bindingPath + "/chord", "reserved_hotkey",
                        $"快捷键 {chord.Display()} 与宏的 {field} 冲突：先改开一边再写。"));
                }
            }
        }

        // 内置组不可删（判定只有 HotkeySeeding.IsBuiltInGroup 一处）。
        foreach (HotkeyGroup oldGroup in beforeGroups.Where(HotkeySeeding.IsBuiltInGroup))
        {
            if (!afterGroups.Any(group => string.Equals(group.Id, oldGroup.Id, StringComparison.Ordinal)))
            {
                issues.Add(new ConfigIssue("/groups/@" + oldGroup.Id, "built_in_group",
                    $"内置预设组「{oldGroup.Name}」不可删除，只能停用 / 改名 / 改绑。"));
                continue;
            }

            HotkeyGroup? newGroup = afterGroups.FirstOrDefault(group =>
                string.Equals(group.Id, oldGroup.Id, StringComparison.Ordinal));
            if (newGroup?.Bindings == null) continue;
            var oldLocal = oldGroup.Bindings.Select(binding => binding.Id).ToHashSet(StringComparer.Ordinal);
            var otherOld = beforeGroups
                .Where(group => !string.Equals(group.Id, oldGroup.Id, StringComparison.Ordinal))
                .SelectMany(group => group.Bindings)
                .Select(binding => binding.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (HotkeyBinding binding in newGroup.Bindings)
            {
                if (oldLocal.Contains(binding.Id) || !otherOld.Contains(binding.Id)) continue;
                issues.Add(new ConfigIssue($"/groups/@{oldGroup.Id}/bindings/@{binding.Id}", "built_in_target",
                    "不能把绑定移入内置预设组；内置组内只能新增或改绑原有条目。"));
            }
        }

        return issues;
    }

    /// <summary>
    /// 宏热键一侧的对称校验（P2 写 <c>macros.json</c> 时复用）：三个保留热键不得与已启用绑定同键。
    /// </summary>
    internal static List<ConfigIssue> ValidateMacroHotkeys(MacroConfig macros, HotkeyFile hotkeys)
    {
        var issues = new List<ConfigIssue>();
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (HotkeyGroup? group in hotkeys.Groups ?? new List<HotkeyGroup>())
        {
            if (group == null || !group.Enabled) continue;
            foreach (HotkeyBinding? binding in group.Bindings ?? new List<HotkeyBinding>())
            {
                if (binding == null || !binding.Enabled || string.IsNullOrWhiteSpace(binding.Chord)) continue;
                string chord = HotkeyChord.Normalize(binding.Chord);
                if (chord.Length > 0 && !active.ContainsKey(chord))
                    active[chord] = $"/groups/@{group.Id}/bindings/@{binding.Id}/chord";
            }
        }

        foreach ((string field, string chord) in EffectiveReserved(macros))
        {
            if (active.TryGetValue(chord, out string? path))
                issues.Add(new ConfigIssue("/macros/" + field, "reserved_hotkey",
                    $"热键 {HotkeyChord.Format(chord)} 已被快捷键绑定占用（{path}）：先改开一边再写。"));
        }

        return issues;
    }

    /// <summary>非阻断提示：启用组内启用绑定同键、以及单键风险。</summary>
    internal static List<HotkeyRuleWarning> Warnings(HotkeyFile file)
    {
        var warnings = new List<HotkeyRuleWarning>();
        var active = new List<(HotkeyGroup Group, HotkeyBinding Binding, string Path, HotkeyChord Chord, string Canonical)>();

        foreach (HotkeyGroup? group in file.Groups ?? new List<HotkeyGroup>())
        {
            if (group == null || !group.Enabled) continue;
            foreach (HotkeyBinding? binding in group.Bindings ?? new List<HotkeyBinding>())
            {
                if (binding == null || !binding.Enabled || string.IsNullOrWhiteSpace(binding.Chord)) continue;
                if (!HotkeyChord.TryParse(binding.Chord, out HotkeyChord chord, out _)) continue;
                string path = $"/groups/@{group.Id}/bindings/@{binding.Id}";
                active.Add((group, binding, path, chord, chord.ToText()));
                if (chord.IsBare)
                    warnings.Add(new HotkeyRuleWarning("bare_key", path + "/chord",
                        $"单键 {chord.Display()} 会在所有程序里吞掉这个键；确认需要再保留。"));
            }
        }

        foreach (var byChord in active.GroupBy(item => item.Canonical, StringComparer.Ordinal))
        {
            var list = byChord.ToList();
            if (list.Count < 2) continue;
            foreach (var item in list)
            {
                var others = list
                    .Where(other => !ReferenceEquals(other.Binding, item.Binding))
                    .Select(other => other.Binding.Id)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                warnings.Add(new HotkeyRuleWarning("hotkey_conflict", item.Path,
                    $"{item.Chord.Display()} 在启用组里出现多次；范围重叠时只触发排在前面的那条，保存后并存。",
                    others));
            }
        }

        return warnings;
    }

    /// <summary>宏的三个有效保留热键（空 / 非法串按运行期回退默认值），canonical 小写。</summary>
    internal static List<(string Field, string Chord)> EffectiveReserved(MacroConfig? macros)
    {
        MacroConfig m = macros ?? new MacroConfig();
        return new List<(string, string)>
        {
            ("recordHotkey", Effective(m.RecordHotkey, MacroSettings.DefaultRecordHotkey)),
            ("playbackStopHotkey", Effective(m.PlaybackStopHotkey, MacroSettings.DefaultPlaybackStopHotkey)),
            ("residentStopHotkey", Effective(m.ResidentStopHotkey, MacroSettings.DefaultResidentStopHotkey)),
        };
    }

    private static string Effective(string? value, string fallback)
    {
        string text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return HotkeyChord.TryParse(text, out HotkeyChord chord, out _)
            ? chord.ToText()
            : HotkeyChord.Normalize(fallback);
    }
}
