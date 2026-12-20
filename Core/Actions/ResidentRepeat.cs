using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>
/// 再次运行策略：常驻动作已经在跑时，又有人提交同一个动作，这次提交怎么办。
/// 只对 <see cref="ActionProgram.Resident"/> 生效（见 <c>docs/runtime.md</c> §2.1）。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ResidentRepeat
{
    /// <summary>提示已经在运行并拒绝（默认，原文案与 toast key 不变）。</summary>
    notify,

    /// <summary>静默忽略这次提交：只写日志，不提示、不启动新运行。</summary>
    ignore,

    /// <summary>改为运行 <see cref="ActionProgram.OnRepeatAction"/> 指向的普通动作。</summary>
    action,
}
