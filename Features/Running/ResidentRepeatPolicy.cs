using System;
using LTools.Core.Actions;

namespace LTools.Features.Running;

/// <summary>再次运行策略分派的结果（纯数据，提示 / 提交由协调器在锁外执行）。</summary>
internal enum ResidentRepeatOutcome
{
    /// <summary>按原文案提示「已经在运行」并拒绝。</summary>
    Notify,

    /// <summary>只写日志，不提示。</summary>
    Ignore,

    /// <summary>运行动作 <see cref="ResidentRepeatDecision.ActionId"/>。</summary>
    Action,
}

/// <summary>
/// 一次常驻重复提交的分派决定。<see cref="Warning"/> 非空 = 策略没生效的原因（记 Warn 后按 Notify 回落）。
/// </summary>
internal readonly record struct ResidentRepeatDecision(
    ResidentRepeatOutcome Outcome,
    string ActionId = "",
    string? Warning = null);

/// <summary>
/// 再次运行策略的纯判定（<c>--selftest</c> 直接断言，协调器只执行）。
/// </summary>
/// <remarks>
/// 目标必须是存在、有动作体、非自身并且不是常驻的普通动作；任何一条不成立都回落为提示并带原因。
/// </remarks>
internal static class ResidentRepeatPolicy
{
    public static ResidentRepeatDecision Decide(
        ResidentRepeat mode, string? targetActionId, Func<string, ActionDto?> resolve, string selfActionId)
    {
        switch (mode)
        {
            case ResidentRepeat.notify:
                return new ResidentRepeatDecision(ResidentRepeatOutcome.Notify);

            case ResidentRepeat.ignore:
                return new ResidentRepeatDecision(ResidentRepeatOutcome.Ignore);

            case ResidentRepeat.action:
                break;

            default:
                return new ResidentRepeatDecision(ResidentRepeatOutcome.Notify,
                    Warning: $"不认识的再次运行策略：{mode}");
        }

        string targetId = (targetActionId ?? "").Trim();
        if (targetId.Length == 0)
            return Fallback("再次运行策略选了「运行指定动作」，但没有选择目标动作");

        if (string.Equals(targetId, (selfActionId ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            return Fallback("再次运行策略的目标不能是这个动作自己");

        ActionDto? target = resolve(targetId);
        if (target?.Program == null)
            return Fallback($"再次运行要打开的动作不存在：{targetId}");

        if (target.Program.Resident)
            return Fallback($"再次运行的目标必须是普通动作，「{target.Name}」是常驻动作");

        return new ResidentRepeatDecision(ResidentRepeatOutcome.Action, target.Id);
    }

    private static ResidentRepeatDecision Fallback(string warning) =>
        new(ResidentRepeatOutcome.Notify, Warning: warning);
}
