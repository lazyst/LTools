using LTools.Core.Actions;

namespace LTools.Core.Running;

/// <summary>
/// 值守重启的纯规则：要不要重启、下次等多久、稳定运行多久算「恢复正常」。
/// 只做判定，不碰定时器 / 运行表（那部分在 <c>Features/Running/JobSupervisor</c>）。
/// </summary>
internal static class JobRestartPolicy
{
    /// <summary>退避下限（毫秒）。</summary>
    public const int MinBackoffMs = 500;

    /// <summary>退避上限（毫秒）。</summary>
    public const int MaxBackoffMs = 60_000;

    /// <summary>退避默认值（毫秒）。</summary>
    public const int DefaultBackoffMs = 1000;

    /// <summary>连续运行超过这么久，重启次数清零（按「稳定运行」重新从 1 秒退避开始）。</summary>
    public const long StableResetMs = 60_000;

    /// <summary>这种结束原因要不要自动重启。</summary>
    public static bool ShouldRestart(RestartMode mode, RunStopReason reason) => mode switch
    {
        RestartMode.off => false,
        RestartMode.onFailure => reason is RunStopReason.failed
            or RunStopReason.budget or RunStopReason.startFailed,
        RestartMode.always => reason is not (RunStopReason.user or RunStopReason.parent
            or RunStopReason.supervisor or RunStopReason.appExit),
        _ => false,
    };

    /// <summary>把配置里的退避夹到 500–60000；0 / 负数按默认 1000。</summary>
    public static int NormalizeBackoff(int milliseconds) =>
        Math.Clamp(milliseconds <= 0 ? DefaultBackoffMs : milliseconds, MinBackoffMs, MaxBackoffMs);

    /// <summary>
    /// 下一次重启前等多久：<paramref name="attempts"/> = 已经重启过的次数，
    /// 基础退避 × 2^attempts，封顶 60 秒。<paramref name="lastRunMs"/> ≥ 60 秒视为已稳定，次数清零。
    /// </summary>
    public static int NextDelayMs(int attempts, int backoffMs, long lastRunMs)
    {
        int level = lastRunMs >= StableResetMs ? 0 : Math.Clamp(attempts, 0, 6);
        long delay = (long)NormalizeBackoff(backoffMs) << level;
        return (int)Math.Min(delay, MaxBackoffMs);
    }

    /// <summary>重启次数在稳定运行后归零，返回下一次重启用到的「已有次数」。</summary>
    public static int NormalizeAttempts(int attempts, long lastRunMs) =>
        lastRunMs >= StableResetMs ? 0 : Math.Max(0, attempts);
}
