using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.Ai;

internal static partial class ConfigPatch
{
    // ============ triggers ============

    private static Dictionary<string, object?> PatchTriggers(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        TriggersFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();
        var warnings = new List<Dictionary<string, object?>>();

        try
        {
            TriggerStore.Modify(anchor, file =>
            {
                TriggersFile before = file.Clone();
                JsonNode view = View(before);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("triggers", ops);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => file.NewId());
                TriggersFile raw = Deserialize<TriggersFile>(view);

                List<ConfigIssue> issues = TriggerRules.Validate(raw);
                if (issues.Count > 0)
                    throw InvalidConfig("触发规则校验失败：" + issues[0].Message, issues);

                List<TriggerRule> rules = raw.Rules ?? new List<TriggerRule>();
                raw.Rules = rules;
                foreach (TriggerRule rule in rules)
                    TriggerRules.Normalize(rule);
                raw.Normalize();
                rules = raw.Rules ?? new List<TriggerRule>();
                StampEditTimes(before, raw);

                JsonNode finalView = View(raw);
                finalRevision = Revision(finalView);

                for (int i = 0; i < rules.Count; i++)
                {
                    TriggerRule rule = rules[i];
                    string path = "/rules/@" + rule.Id;
                    for (int j = 0; j < i; j++)
                    {
                        if (!TriggerRules.SameCondition(rule, rules[j])) continue;
                        warnings.Add(new Dictionary<string, object?>
                        {
                            ["code"] = "duplicate_rule",
                            ["path"] = path,
                            ["existingRuleId"] = rules[j].Id,
                            ["message"] = "与已有规则同动作、同触发方式、同事件与参数；保存后不会自动合并。",
                        });
                        break;
                    }
                }

                applied = result.Applied;
                assigned = result.Assigned;
                file.SchemaVersion = raw.SchemaVersion;
                file.Enabled = raw.Enabled;
                file.Rules = raw.Rules ?? new List<TriggerRule>();
                written = raw.Clone();
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        TriggersFile saved = written ?? throw new AiToolException("internal_error", "触发配置写入回调未执行");
        TriggerService.Reload(saved);
        ConfigStore.NotifyChanged();

        TriggersFile disk = ConfigBundle.ReadTriggersStrict(anchor);
        disk.Normalize();
        string diskRevision = Revision(View(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        var payload = new Dictionary<string, object?>
        {
            ["domain"] = domain,
            ["revision"] = finalRevision,
            ["applied"] = applied,
        };
        if (assigned.Count > 0) payload["assigned"] = assigned;
        if (warnings.Count > 0) payload["warnings"] = warnings;
        return payload;
    }

    private static void StampEditTimes(TriggersFile before, TriggersFile after)
    {
        var oldById = (before.Rules ?? new List<TriggerRule>())
            .Select((rule, index) => (rule, index))
            .GroupBy(item => item.rule.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        long now = DateTime.UtcNow.Ticks;

        for (int i = 0; i < after.Rules.Count; i++)
        {
            TriggerRule rule = after.Rules[i];
            bool stamp = !oldById.TryGetValue(rule.Id, out var old)
                         || old.index != i
                         || !SameRuleContent(old.rule, rule);
            if (stamp) rule.LastEditTimeUtc = now;
        }
    }

    private static bool SameRuleContent(TriggerRule left, TriggerRule right)
    {
        TriggerRule a = left.Clone();
        TriggerRule b = right.Clone();
        a.LastEditTimeUtc = null;
        b.LastEditTimeUtc = null;
        return string.Equals(ViewText(a), ViewText(b), StringComparison.Ordinal);
    }

    // ============ hotkeys ============

    private static Dictionary<string, object?> PatchHotkeys(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        HotkeyFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();
        var warnings = new List<Dictionary<string, object?>>();

        try
        {
            HotkeyStore.Modify(anchor, file =>
            {
                HotkeyFile before = file.Clone();
                JsonNode view = View(before);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("hotkeys", ops);
                RejectBuiltInPathWrites(ops);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => file.NewId());
                PreserveBuiltInFlags(view, before);
                HotkeyFile raw = Deserialize<HotkeyFile>(view);

                MacroFile macros = ConfigBundle.ReadMacrosStrict(anchor);
                List<ConfigIssue> issues = HotkeyRules.Validate(before, raw, macros.Macros ?? new MacroConfig());
                if (issues.Count > 0)
                {
                    string code = issues.Any(issue => issue.Code == "reserved_hotkey")
                        ? "reserved_hotkey"
                        : issues.Any(issue => issue.Code is "built_in_group" or "built_in_target")
                            ? "not_allowed"
                            : "invalid_config";
                    throw Rejected(code, "热键配置校验失败：" + issues[0].Message, issues);
                }

                raw.Normalize();
                JsonNode finalView = View(raw);
                finalRevision = Revision(finalView);
                foreach (HotkeyRuleWarning warning in HotkeyRules.Warnings(raw))
                {
                    var row = new Dictionary<string, object?>
                    {
                        ["code"] = warning.Code,
                        ["path"] = warning.Path,
                        ["message"] = warning.Message,
                    };
                    if (warning.With is { Count: > 0 } with) row["with"] = with;
                    warnings.Add(row);
                }

                applied = result.Applied;
                assigned = result.Assigned;
                file.SchemaVersion = raw.SchemaVersion;
                file.DefaultFilter = raw.DefaultFilter;
                file.DefaultScope = raw.DefaultScope;
                file.SeedVersion = raw.SeedVersion;
                file.CaptureSeedVersion = raw.CaptureSeedVersion;
                file.Groups = raw.Groups;
                written = raw.Clone();
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        HotkeyFile saved = written ?? throw new AiToolException("internal_error", "热键配置写入回调未执行");
        HotkeyRegistry.Load(saved);
        ConfigStore.NotifyChanged();

        HotkeyFile disk = ConfigBundle.ReadHotkeysStrict(anchor);
        disk.Normalize();
        string diskRevision = Revision(View(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        var payload = new Dictionary<string, object?>
        {
            ["domain"] = domain,
            ["revision"] = finalRevision,
            ["applied"] = applied,
        };
        if (assigned.Count > 0) payload["assigned"] = assigned;
        if (warnings.Count > 0) payload["warnings"] = warnings;
        return payload;
    }

    private static void RejectBuiltInPathWrites(IReadOnlyList<ConfigPatchOp> ops)
    {
        var issues = new List<ConfigIssue>();
        void CheckPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            foreach (string token in ParsePointer(path))
            {
                if (!string.Equals(token, "builtIn", StringComparison.OrdinalIgnoreCase)) continue;
                issues.Add(new ConfigIssue(path, "readonly_field", "builtIn 由程序维护，不能直接写入。"));
                break;
            }
        }

        foreach (ConfigPatchOp op in ops)
        {
            CheckPath(op.Path);
            if (op.Op == "move") CheckPath(op.From);
        }
        if (issues.Count > 0)
            throw InvalidConfig("内置组标记只读：" + issues[0].Message, issues);
    }

    private static void PreserveBuiltInFlags(JsonNode view, HotkeyFile before)
    {
        if (view is not JsonObject root || root["groups"] is not JsonArray groups) return;
        var oldBuiltIn = before.Groups
            .ToDictionary(group => group.Id, HotkeySeeding.IsBuiltInGroup, StringComparer.Ordinal);
        var issues = new List<ConfigIssue>();

        foreach (JsonNode? item in groups)
        {
            if (item is not JsonObject group) continue;
            string id = GetId(group) ?? "";
            bool existed = oldBuiltIn.TryGetValue(id, out bool expected);
            if (!existed) expected = false;

            string? builtInKey = group.Select(pair => pair.Key)
                .FirstOrDefault(key => string.Equals(key, "builtIn", StringComparison.OrdinalIgnoreCase));
            if (builtInKey == null)
            {
                // 整组替换省略系统标记：沿用磁盘上的值，避免改名后意外丢掉内置保护。
                group["builtIn"] = expected;
                continue;
            }

            bool actual = false;
            if (group[builtInKey] is JsonValue boolValue && boolValue.TryGetValue(out bool parsed))
                actual = parsed;
            else
            {
                issues.Add(new ConfigIssue("/groups/@" + id + "/builtIn", "invalid_value", "builtIn 必须是布尔值。"));
                continue;
            }

            if (actual != expected)
            {
                issues.Add(new ConfigIssue("/groups/@" + id + "/builtIn", "readonly_field",
                    expected ? "内置组的 builtIn 标记不能取消。" : "内置组标记由程序维护，不能写入。"));
            }
        }

        if (issues.Count > 0) throw InvalidConfig("内置组标记校验失败：" + issues[0].Message, issues);
    }
}
