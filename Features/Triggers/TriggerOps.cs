using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;

namespace LTools.Features;

/// <summary>面板入口追加一条触发规则的结果。</summary>
/// <param name="Duplicate">已有同样条件的规则，这次没有追加。</param>
/// <param name="MasterEnabled">总开关开着没有（关着 = 存了也不跑）。</param>
/// <param name="Error">失败原因；<c>null</c> = 已写盘（或被判重跳过）。</param>
internal sealed record TriggerAddResult(bool Duplicate, bool MasterEnabled, string? Error)
{
    public bool Written => Error == null && !Duplicate;
}

/// <summary>删除某个动作全部自动触发规则的结果。</summary>
/// <param name="Removed">实际删掉的规则条数。</param>
/// <param name="Error">失败原因；<c>null</c> = 正常。</param>
internal sealed record TriggerDeleteResult(int Removed, string? Error);

/// <summary>
/// 自动触发的读 / 写入口（面板磁贴右键「自动触发」用；设置页保存仍整份写，见 <c>TriggersView.Save</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 面板只追加一条规则，目标就是这块磁贴的动作；一个动作允许多条规则，条件完全相同的才不重复建。
/// 排序、启停、删除都在「设置 → 自动触发」页。
/// </para>
/// <para>
/// 写盘走 <see cref="TriggerStore.Modify"/>（读磁盘 → 只 append 这一条 → 只写 <c>triggers.json</c>），
/// 不整份覆盖：那是设置页的写法，它有 <see cref="TriggerWriteGuard"/> 兜住并发的来源比对。
/// 写完 <see cref="TriggerService.Reload"/> 立即生效、重算排程。
/// </para>
/// </remarks>
internal static class TriggerOps
{
    /// <summary>面板入口只建这个窗口事件：它自带「进程 / 标题 / 类名」这类可填的条件。</summary>
    public const string WindowEventType = "window.foreground";

    /// <summary>窗口事件里算「条件」的键；布尔开关（<c>excludeOwn</c>）不算条件。</summary>
    private static readonly string[] WindowConditionKeys =
        { "title", "process", "class", "prevTitle", "prevProcess" };

    /// <summary>这个动作已有的规则（按优先级顺序，返回克隆，改它不影响运行期表）。</summary>
    public static IReadOnlyList<TriggerRule> RulesOf(string actionRef) =>
        TriggerRegistry.File.Rules
            .Where(r => string.Equals(r.ActionRef, actionRef, StringComparison.Ordinal))
            .Select(r => r.Clone())
            .ToList();

    /// <summary>一个动作当前有多少条自动触发规则（对话框据此决定删除按钮显隐）。</summary>
    public static int CountForAction(string actionRef, TriggersFile? file = null)
    {
        if (string.IsNullOrWhiteSpace(actionRef)) return 0;
        return (file ?? TriggerRegistry.File).Rules.Count(r =>
            string.Equals(r.ActionRef, actionRef, StringComparison.Ordinal));
    }

    /// <summary>
    /// 删除一个动作的全部自动触发规则（动作本体不碰）。
    /// 唯一删除入口：界面对话框与自测都走这里，写盘后立即刷新运行期规则表并广播配置变更。
    /// </summary>
    public static TriggerDeleteResult DeleteForAction(string path, string actionRef)
    {
        if (string.IsNullOrWhiteSpace(actionRef)) return new TriggerDeleteResult(0, null);

        TriggersFile? written = null;
        int removed = 0;
        try
        {
            TriggerStore.Modify(path, file =>
            {
                removed = file.Rules.RemoveAll(r =>
                    string.Equals(r.ActionRef, actionRef, StringComparison.Ordinal));
                if (removed == 0) return;

                file.Normalize();
                written = file;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Triggers", "删除动作的自动触发规则失败：" + ex.Message);
            return new TriggerDeleteResult(0, ex.Message);
        }

        if (written != null)
        {
            TriggerService.Reload(written);   // 立即生效 + 重算排程
            ConfigStore.NotifyChanged();      // 已打开的触发页 / 设置页同步刷新
        }
        return new TriggerDeleteResult(removed, null);
    }

    /// <summary>
    /// 面板入口的硬门槛：至少一条**窗口条件**。返回拒绝原因（<c>null</c> = 可保存）。
    /// </summary>
    /// <remarks>
    /// 条件太宽等于「每次切窗口都跑一遍」：<c>window.foreground</c> 的 <c>Params</c> 为空时
    /// <c>EventMatcher</c> 全命中。其它触发方式（定时 / 启动后 / 剪贴板 / 文件）没有窗口条件可填，
    /// 面板不提供，交给设置页。
    /// </remarks>
    public static string? WindowConditionError(TriggerRule rule)
    {
        if (rule.Kind != TriggerKind.@event
            || !string.Equals(rule.EventType, WindowEventType, StringComparison.OrdinalIgnoreCase))
            return "面板只建「事件 · 窗口切换」规则：请在对话框里选触发方式「事件」、事件类型「窗口切换」。"
                + "定时 / 启动后 / 剪贴板 / 文件请到「设置 → 自动触发」建。";

        bool any = WindowConditionKeys.Any(key =>
            rule.Params != null
            && rule.Params.TryGetValue(key, out string? value)
            && !string.IsNullOrWhiteSpace(value));
        return any ? null : "至少要填一条窗口条件（进程 / 标题 / 类名），否则每次切窗口都会运行。";
    }

    /// <summary>
    /// 追加一条规则（唯一写入口）。<paramref name="path"/> = 配置锚点（自测传临时目录）。
    /// </summary>
    public static TriggerAddResult Add(string path, TriggerRule rule)
    {
        TriggersFile? written = null;
        bool duplicate = false;
        bool masterEnabled = false;

        try
        {
            TriggerStore.Modify(path, file =>
            {
                masterEnabled = file.Enabled;
                if (HasSameCondition(file, rule))
                {
                    duplicate = true;
                    return;
                }

                var copy = rule.Clone();
                copy.Id = file.NewId();
                file.Rules.Add(copy);
                file.Normalize();
                written = file;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Triggers", "保存 configs/triggers.json 失败：" + ex.Message);
            return new TriggerAddResult(false, false, ex.Message);
        }

        if (written != null) TriggerService.Reload(written);   // 立即生效 + 重算排程
        return new TriggerAddResult(duplicate, masterEnabled, null);
    }

    /// <summary>已有「同一动作 + 同一触发方式 + 同一事件 + 同一组参数」的规则。</summary>
    private static bool HasSameCondition(TriggersFile file, TriggerRule rule) =>
        file.Rules.Any(existing => TriggerRules.SameCondition(existing, rule));
}
