using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Core.Running;

/// <summary>一次运行结束时该给哪种提示（由 <see cref="ActionRunResult"/> 与 <see cref="RunNoticeMode"/> 决定）。</summary>
internal enum RunResultNotice
{
    /// <summary>不弹（用户主动停止、父级联停、退出 / 值守清理）。</summary>
    none,

    /// <summary>成功 / 正常提前收尾（flow.stop、分步停止点），只在 <see cref="RunNoticeMode.always"/> 时弹。</summary>
    success,

    /// <summary>步骤失败 / 启动失败，始终弹 error。</summary>
    failure,

    /// <summary>步数 / 时长 / 循环轮次预算耗尽自动停止，始终弹 warning（带原因与查看日志）。</summary>
    autoStopped,
}

/// <summary>
/// 动作运行提示的纯判定：停止原因分流、停止聚合文案、试运行结果提示策略。
/// 不碰窗口与配置，<c>--selftest</c> 直接断言这一份口径。
/// </summary>
internal static class RunNoticePolicy
{
    /// <summary>按结果归类；<c>flow.stop</c> 算正常收尾，预算耗尽算自动停止，其余停止静默。</summary>
    public static RunResultNotice Classify(ActionRunResult result)
    {
        if (result.Completed && (result.Ok || result.StopReason == RunStopReason.flowStop))
            return RunResultNotice.success;

        if (result.Stopped)
            return result.StopReason == RunStopReason.budget
                ? RunResultNotice.autoStopped
                : RunResultNotice.none;

        return RunResultNotice.failure;
    }

    /// <summary>这类结果在给定设置下要不要弹提示：失败 / 自动停止始终弹，成功只在「成功也提示」时弹。</summary>
    public static bool ShouldShow(RunResultNotice kind, RunNoticeMode mode) => kind switch
    {
        RunResultNotice.none => false,
        RunResultNotice.success => mode == RunNoticeMode.always,
        _ => true,
    };

    /// <summary>
    /// StopCore 的唯一聚合提示正文：标题固定「已停止」，正文不再重复「已停止」三个字。
    /// 不传 <paramref name="singleName"/> 时只说数量；只清队列 / 只停宏回放各有自己的说法。
    /// </summary>
    public static string StopSummary(int stopped, string? singleName, int queued, bool stopMacro)
    {
        var parts = new List<string>(2);
        if (stopped > 0)
        {
            parts.Add(stopped == 1 && !string.IsNullOrWhiteSpace(singleName)
                ? $"已停止「{singleName}」"
                : $"已停止 {stopped} 个动作");
        }

        if (queued > 0)
            parts.Add(parts.Count > 0 ? $"清空队列 {queued} 项" : $"已清空队列 {queued} 项");

        if (parts.Count > 0) return string.Join(" · ", parts);
        return stopMacro ? "键鼠回放已停止" : "";
    }

    /// <summary>试运行的结果提示策略：面板 / 编辑器试跑始终提示，MCP 等不弹出者不提示。</summary>
    public static RunNoticeMode? TrialNotice(bool notify) => notify ? RunNoticeMode.always : null;
}
