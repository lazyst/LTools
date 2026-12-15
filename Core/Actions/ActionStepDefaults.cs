using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>
/// 动作级默认步骤选项：步骤没有显式覆盖时，按这里的值执行。
/// 默认值保持旧行为（失败时停止、执行后不等待、不重试、重试间隔 500 毫秒）。
/// </summary>
public sealed class ActionStepDefaults
{
    [JsonPropertyName("onFail")]
    public FailMode OnFail { get; set; } = FailMode.stop;

    /// <summary>步骤执行完默认等待的毫秒数。</summary>
    [JsonPropertyName("delayMs")]
    public int DelayMs { get; set; }

    /// <summary>失败后默认最多再试几次。</summary>
    [JsonPropertyName("retry")]
    public int Retry { get; set; }

    /// <summary>两次重试之间默认等待的毫秒数。</summary>
    [JsonPropertyName("retryDelayMs")]
    public int RetryDelayMs { get; set; } = Step.DefaultRetryDelayMs;

    public ActionStepDefaults Clone() => new()
    {
        OnFail = OnFail,
        DelayMs = DelayMs,
        Retry = Retry,
        RetryDelayMs = RetryDelayMs,
    };
}

/// <summary>解析后的步骤有效选项（显式覆盖优先，否则跟随动作级默认）。</summary>
public readonly record struct ResolvedStepOptions(FailMode OnFail, int DelayMs, int Retry, int RetryDelayMs);

/// <summary>步骤选项解析的唯一入口：引擎、编辑器展示、校验器都走这里。</summary>
public static class StepOptions
{
    public static ResolvedStepOptions Resolve(Step step, ActionStepDefaults? defaults = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new ResolvedStepOptions(
            step.OnFail ?? defaults?.OnFail ?? FailMode.stop,
            step.DelayMs ?? defaults?.DelayMs ?? 0,
            step.Retry ?? defaults?.Retry ?? 0,
            step.RetryDelayMs ?? defaults?.RetryDelayMs ?? Step.DefaultRetryDelayMs);
    }
}
