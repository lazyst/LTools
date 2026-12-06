namespace LTools.Core.Actions;

/// <summary>
/// 父运行交给子运行的一份**剩余预算快照**（并行分支用）。
/// </summary>
/// <remarks>
/// <para>
/// 不是共享可变计数：分支开跑时把父运行此刻还剩多久 / 多少步 / 多少轮抄一份，
/// 此后各算各的。父运行继续跑时预算不会因为分支还在跑而停止计时——父超时仍然会停整个运行族。
/// </para>
/// <para>
/// <see cref="Unlimited"/> = 常驻父运行：分支也不设时长 / 步数 / 轮次上限，慢步骤看门狗也一起关，
/// 只能靠停止热键结束。它只关预算，不等于「常驻运行」——分支的
/// <see cref="ActionRunOptions.Unlimited"/> 仍是 false（宏回放据此区分常驻），分支也不占常驻登记表。
/// </para>
/// </remarks>
public sealed record RunBudget
{
    /// <summary>不限时长 / 步数 / 轮次（常驻父运行）。</summary>
    public bool Unlimited { get; init; }

    /// <summary>还剩多少时长（<see cref="Unlimited"/> 时不看它）。</summary>
    public TimeSpan RemainingDuration { get; init; }

    /// <summary>还能执行多少步（<see cref="Unlimited"/> 时不看它）。</summary>
    public int RemainingSteps { get; init; }

    /// <summary>还能跑多少轮循环（<see cref="Unlimited"/> 时不看它）。</summary>
    public int RemainingIterations { get; init; }
}
