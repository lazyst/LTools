using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features.Builtin;

namespace LTools.Features;

/// <summary>事件参数行用哪种输入控件（编辑器动态生成参数行）。</summary>
internal enum TriggerParamMode
{
    Text, Bool, WindowTitle, WindowClass, Process, Folder, FileFilter, Events, Formats,
}

/// <summary>事件参数的一行规格；键 / 标签 / 默认值 / 提示同时给编辑器与校验器用。</summary>
internal sealed record TriggerParamSpec(
    string Key, string Label, bool IsBool, string Default, string Hint,
    TriggerParamMode Mode = TriggerParamMode.Text);

/// <summary>
/// 自动触发规则的共享校验与事件参数表：编辑器对话框与 MCP <c>config_patch</c> 共用这一份，
/// 不在两处各写一套字段规则。
/// </summary>
internal static class TriggerRules
{
    /// <summary>三个事件类型的参数表单。新增事件类型只改这张表，不动 XAML。</summary>
    internal static readonly Dictionary<string, TriggerParamSpec[]> EventParams = new(StringComparer.OrdinalIgnoreCase)
    {
        ["window.foreground"] = new[]
        {
            new TriggerParamSpec("title", "窗口标题", false, "", "包含 / regex: 前缀；分号多值", TriggerParamMode.WindowTitle),
            new TriggerParamSpec("process", "进程名", false, "", "如 chrome.exe", TriggerParamMode.Process),
            new TriggerParamSpec("class", "窗口类名", false, "", "精确 / 通配", TriggerParamMode.WindowClass),
            new TriggerParamSpec("prevTitle", "上一个窗口标题", false, "", "用于「从 A 切到 B」；上个真实应用（跳过桌面 / 任务栏 / LTools 自己）", TriggerParamMode.WindowTitle),
            new TriggerParamSpec("prevProcess", "上一个进程名", false, "", "进程真的换了才触发；如 explorer.exe", TriggerParamMode.Process),
            new TriggerParamSpec("excludeOwn", "排除自己的窗口", true, "true", "LTools 自己的窗口不触发（也不污染「上一个进程」）"),
        },
        ["clipboard.change"] = new[]
        {
            new TriggerParamSpec("text", "文本内容", false, "", "包含 / regex: 前缀；非文本格式不参与"),
            new TriggerParamSpec("formats", "格式", false, "", "全不选 = 全部格式", TriggerParamMode.Formats),
            new TriggerParamSpec("ignoreOwnWrites", "忽略自己写入", true, "true", "LTools 写剪贴板不触发"),
        },
        ["file.change"] = new[]
        {
            new TriggerParamSpec("path", "监听目录", false, "", "必填；点「浏览」选目录", TriggerParamMode.Folder),
            new TriggerParamSpec("filter", "文件名筛选", false, "*.*", "从下拉选常用筛选，也可手填", TriggerParamMode.FileFilter),
            new TriggerParamSpec("events", "事件类型", false, "created;changed", "勾选要监听的变化", TriggerParamMode.Events),
            new TriggerParamSpec("includeSubdirectories", "包含子目录", true, "false", ""),
            new TriggerParamSpec("pathMatch", "路径匹配", false, "", "包含 / regex: 前缀"),
        },
    };

    internal static readonly Dictionary<string, string> EventVars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["window.foreground"] = "可用变量：triggerWindowTitle / triggerWindowProcess / triggerWindowClass / triggerWindowHandle / triggerPrevWindowTitle / triggerPrevWindowProcess",
        ["clipboard.change"] = "可用变量：triggerClipboardText / triggerClipboardFormats",
        ["file.change"] = "可用变量：triggerFilePath / triggerFileName / triggerFileChange / triggerFileOldPath",
    };

    /// <summary>校验整份触发文件；返回字段级问题（空 = 通过）。</summary>
    internal static List<ConfigIssue> Validate(TriggersFile file)
    {
        var issues = new List<ConfigIssue>();
        var rules = file.Rules ?? new List<TriggerRule>();
        for (int i = 0; i < rules.Count; i++)
        {
            TriggerRule? rule = rules[i];
            if (rule == null)
            {
                issues.Add(new ConfigIssue("/rules/" + i, "invalid_value", "规则不能为 null。"));
                continue;
            }
            string path = string.IsNullOrWhiteSpace(rule.Id) ? "/rules/" + i : "/rules/@" + rule.Id;
            issues.AddRange(ValidateRule(rule, path));
        }

        return issues;
    }

    /// <summary>校验一条规则（编辑器候选与文件内规则共用）。<paramref name="path"/> = 规则对象路径。</summary>
    internal static List<ConfigIssue> ValidateRule(TriggerRule rule, string path = "/rule")
    {
        var issues = new List<ConfigIssue>();
        string actionRef = (rule.ActionRef ?? "").Trim();
        if (actionRef.Length == 0 || !BindingRef.Exists(actionRef))
            issues.Add(new ConfigIssue(Field(path, "actionRef"), "action_missing", "请选择一个存在的动作或功能。"));

        if (!Enum.IsDefined(rule.Kind))
        {
            issues.Add(new ConfigIssue(Field(path, "kind"), "kind_invalid", "触发方式只能是 timer / startup / event。"));
            return issues;
        }

        if (rule.Kind != TriggerKind.startup
            && ActionRegistry.FindById(actionRef)?.Program?.Resident == true)
        {
            issues.Add(new ConfigIssue(Field(path, "kind"), "resident_kind",
                "这个动作是「常驻运行」，只能由「启动后」触发；事件 / 定时请手动启动或换成普通动作。"));
        }

        switch (rule.Kind)
        {
            case TriggerKind.timer:
                ValidateTimer(rule, path, issues);
                break;
            case TriggerKind.startup:
                if (rule.DelaySeconds < 0)
                    issues.Add(new ConfigIssue(Field(path, "delaySeconds"), "invalid_value",
                        "延迟请填 0 或正整数秒数。"));
                break;
            case TriggerKind.@event:
                ValidateEvent(rule, path, issues);
                break;
        }

        if (rule.DelayMs < 0)
            issues.Add(new ConfigIssue(Field(path, "delayMs"), "invalid_value", "高级参数请填 0 或正整数（毫秒）。"));
        if (rule.DebounceMs < 0)
            issues.Add(new ConfigIssue(Field(path, "debounceMs"), "invalid_value", "高级参数请填 0 或正整数（毫秒）。"));
        if (rule.ThrottleMs < 0)
            issues.Add(new ConfigIssue(Field(path, "throttleMs"), "invalid_value", "高级参数请填 0 或正整数（毫秒）。"));
        return issues;
    }

    private static void ValidateTimer(TriggerRule rule, string path, List<ConfigIssue> issues)
    {
        bool cron = !string.IsNullOrWhiteSpace(rule.Cron);
        bool daily = !string.IsNullOrWhiteSpace(rule.DailyAt);
        bool interval = rule.IntervalMs.HasValue;
        int count = (cron ? 1 : 0) + (daily ? 1 : 0) + (interval ? 1 : 0);

        if (rule.IntervalMs is <= 0)
            issues.Add(new ConfigIssue(Field(path, "intervalMs"), "invalid_value", "间隔必须大于 0 毫秒。"));
        if (count > 1)
        {
            string field = cron ? "cron" : interval ? "intervalMs" : "dailyAt";
            issues.Add(new ConfigIssue(Field(path, field), "timer_exclusive",
                "Cron 与间隔 / 每天时刻三选一：只能填一个。"));
        }
        else if (count == 0)
        {
            issues.Add(new ConfigIssue(Field(path, "kind"), "timer_required",
                "定时规则至少要填「间隔毫秒」「每天时刻」或「Cron 表达式」之一。"));
        }

        if (cron && !CronSchedule.TryParse(rule.Cron!.Trim(), out string cronError))
            issues.Add(new ConfigIssue(Field(path, "cron"), "cron_invalid", "Cron 表达式无效：" + cronError));

        if (daily && !TryDaily(rule.DailyAt!.Trim(), out _, out _))
            issues.Add(new ConfigIssue(Field(path, "dailyAt"), "daily_invalid",
                "每天时刻请填 HH:mm（如 09:00），小时 0–23、分钟 0–59。"));
    }

    private static void ValidateEvent(TriggerRule rule, string path, List<ConfigIssue> issues)
    {
        string eventType = (rule.EventType ?? "").Trim();
        string? canonical = EventParams.Keys.FirstOrDefault(key =>
            string.Equals(key, eventType, StringComparison.OrdinalIgnoreCase));
        if (canonical == null)
        {
            issues.Add(new ConfigIssue(Field(path, "eventType"), "event_type_invalid",
                "事件类型只能是 window.foreground / clipboard.change / file.change。"));
            return;
        }

        Dictionary<string, TriggerParamSpec> specs = EventParams[canonical]
            .ToDictionary(spec => spec.Key, StringComparer.OrdinalIgnoreCase);
        if (rule.Params != null)
        {
            foreach ((string key, string? value) in rule.Params)
            {
                string keyPath = Field(path, "params/" + EscapePointer(key));
                if (!specs.ContainsKey(key))
                {
                    issues.Add(new ConfigIssue(keyPath, "param_unknown",
                        $"事件 {canonical} 没有参数「{key}」（可用：{string.Join(" / ", specs.Keys)}）。"));
                    continue;
                }
                if (value == null)
                    issues.Add(new ConfigIssue(keyPath, "invalid_value", "事件参数值必须是字符串。"));
            }
        }

        if (string.Equals(canonical, "file.change", StringComparison.OrdinalIgnoreCase))
        {
            bool hasPath = rule.Params != null && rule.Params.Any(pair =>
                string.Equals(pair.Key, "path", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Value));
            if (!hasPath)
                issues.Add(new ConfigIssue(Field(path, "params/path"), "path_required",
                    "文件系统变化规则必须填「监听目录」。"));
        }
    }

    /// <summary>
    /// 按触发类型收拢字段：非本类型不参与的字段清成默认值（与编辑器确定时一致），
    /// 事件参数键收拢到规范小写并去掉空值。
    /// </summary>
    internal static void Normalize(TriggerRule rule)
    {
        rule.Note = (rule.Note ?? "").Trim();
        rule.ActionRef = (rule.ActionRef ?? "").Trim();
        if (rule.Cron != null) rule.Cron = rule.Cron.Trim();
        if (rule.DailyAt != null) rule.DailyAt = rule.DailyAt.Trim();
        if (rule.Cron?.Length == 0) rule.Cron = null;
        if (rule.DailyAt?.Length == 0) rule.DailyAt = null;

        switch (rule.Kind)
        {
            case TriggerKind.timer:
                rule.DelaySeconds = 0;
                rule.OnlyFirstStartToday = false;
                rule.OnlyOnAutoStart = false;
                rule.EventType = null;
                rule.Params = null;
                rule.ActionParam = null;
                rule.SkipFurther = false;
                break;
            case TriggerKind.startup:
                rule.IntervalMs = null;
                rule.DailyAt = null;
                rule.Cron = null;
                rule.EventType = null;
                rule.Params = null;
                rule.ActionParam = null;
                rule.SkipFurther = false;
                break;
            case TriggerKind.@event:
                rule.IntervalMs = null;
                rule.DailyAt = null;
                rule.Cron = null;
                rule.DelaySeconds = 0;
                rule.OnlyFirstStartToday = false;
                rule.OnlyOnAutoStart = false;
                string eventType = (rule.EventType ?? "").Trim();
                string canonical = EventParams.Keys.FirstOrDefault(key =>
                    string.Equals(key, eventType, StringComparison.OrdinalIgnoreCase)) ?? eventType.ToLowerInvariant();
                rule.EventType = canonical;
                rule.Params = NormalizeParams(rule.Params, canonical);
                rule.ActionParam = string.IsNullOrWhiteSpace(rule.ActionParam) ? null : rule.ActionParam.Trim();
                break;
        }

        rule.Scope?.Normalize();
        if (rule.Scope is { IsEmpty: true }) rule.Scope = null;
    }

    private static Dictionary<string, string>? NormalizeParams(Dictionary<string, string>? source, string eventType)
    {
        if (source == null || source.Count == 0) return null;
        Dictionary<string, TriggerParamSpec> specs = EventParams.TryGetValue(eventType, out TriggerParamSpec[]? rows)
            ? rows.ToDictionary(spec => spec.Key, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, TriggerParamSpec>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string? value) in source)
        {
            string text = (value ?? "").Trim();
            if (text.Length == 0) continue;
            string canonical = specs.TryGetValue(key, out TriggerParamSpec? spec) ? spec.Key : key.ToLowerInvariant();
            result[canonical] = text;
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>同条件判重口径：同动作 + 同触发方式 + 同事件 + 同参数（参数键忽略大小写、值去空白）。</summary>
    internal static bool SameCondition(TriggerRule a, TriggerRule b)
    {
        if (a.Kind != b.Kind) return false;
        if (!string.Equals(a.ActionRef, b.ActionRef, StringComparison.Ordinal)) return false;
        if (!string.Equals(a.EventType ?? "", b.EventType ?? "", StringComparison.OrdinalIgnoreCase)) return false;

        var left = a.Params ?? new Dictionary<string, string>();
        var right = b.Params ?? new Dictionary<string, string>();
        if (left.Count != right.Count) return false;

        foreach ((string key, string value) in left)
        {
            bool found = false;
            string? other = null;
            foreach ((string rightKey, string rightValue) in right)
            {
                if (!string.Equals(rightKey, key, StringComparison.OrdinalIgnoreCase)) continue;
                found = true;
                other = rightValue;
                break;
            }
            if (!found) return false;
            if (!string.Equals((value ?? "").Trim(), (other ?? "").Trim(), StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    /// <summary>解析 <c>HH:mm</c>（与 TriggerScheduler.TryDaily 同规则）。</summary>
    internal static bool TryDaily(string text, out int hh, out int mm)
    {
        hh = mm = 0;
        string[] parts = text.Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hh)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out mm))
            return false;
        return hh is >= 0 and <= 23 && mm is >= 0 and <= 59;
    }

    private static string Field(string path, string field) => path + "/" + field;

    private static string EscapePointer(string token) => token.Replace("~", "~0").Replace("/", "~1");
}
