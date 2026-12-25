namespace LTools.Core.Running;

/// <summary>准入的结果。</summary>
internal enum AdmissionOutcome
{
    /// <summary>立刻开一份新的运行。</summary>
    Start,

    /// <summary>进运行队列，等前一个结束。</summary>
    Queued,

    /// <summary>队列里已经有一条同样的动作（别越按越多）。</summary>
    RefuseQueued,

    /// <summary>没有位置：档位不允许 / 队列满了。</summary>
    RefuseFull,
}

/// <summary>
/// 一次提交「开跑 / 排队 / 拒」的**唯一判定**（纯函数，<c>--selftest</c> 直接断言）。
/// </summary>
/// <remarks>
/// <para>顺序就是优先级：试运行与自动触发不排队 → 空闲直开 → 并发档未满直开（同一动作也算）
/// → 队列里已有同名就拒 → 队列未满就排 → 否则拒。</para>
/// <para>**不看是不是同一个动作**：同一动作允许并发多份（见 <c>docs/runtime.md</c>）。
/// 「队列里同名只留一条」只约束还在排队的那一条。</para>
/// </remarks>
internal static class RunAdmission
{
    public static AdmissionOutcome Decide(
        ActionRunConfig config, int runningCount, int queuedCount,
        bool sameActionQueued, RunSource source)
    {
        ActionRunConfig cfg = config.Normalized();

        // 子运行（run.start / 并行分支）：只在并发档且还有槽位时开跑，**永不排队**。
        // 父运行可能正卡在 run.wait 等它，排队就要等父运行结束才 Drain —— 父子互等。
        // 常驻父不占普通表，所以这条必须放在 runningCount == 0 之前。
        if (source == RunSource.Child)
        {
            return cfg.AllowsConcurrency && runningCount < cfg.EffectiveMaxConcurrent
                ? AdmissionOutcome.Start
                : AdmissionOutcome.RefuseFull;
        }

        // 调试态（编辑器 / 子动作试运行）忙时直接拒：不挤掉用户正在跑的动作，也不排队。
        // MCP 正式动作执行（ltools_actions_run）走普通准入与队列；它的试运行走 SubmitTrial，不经这里。
        if (source is RunSource.Editor or RunSource.SubAction)
            return runningCount > 0 ? AdmissionOutcome.RefuseFull : AdmissionOutcome.Start;

        // 自动触发不排队：后台联动连环触发只会更难排查（见 docs/triggers.md）。
        if (source == RunSource.Trigger && runningCount > 0)
            return AdmissionOutcome.RefuseFull;

        if (runningCount == 0) return AdmissionOutcome.Start;

        if (cfg.AllowsConcurrency && runningCount < cfg.EffectiveMaxConcurrent)
            return AdmissionOutcome.Start;

        if (cfg.EffectiveMaxQueued > 0 && sameActionQueued) return AdmissionOutcome.RefuseQueued;

        if (cfg.EffectiveMaxQueued > 0 && queuedCount < cfg.EffectiveMaxQueued)
            return AdmissionOutcome.Queued;

        return AdmissionOutcome.RefuseFull;
    }
}
