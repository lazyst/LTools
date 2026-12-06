using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>
/// 值守：常驻运行结束后要不要自动重启。只对 <see cref="ActionProgram.Resident"/> 生效。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RestartMode
{
    /// <summary>永不自动重启（默认）。</summary>
    off,

    /// <summary>失败 / 预算耗尽 / 启动失败后重启。</summary>
    onFailure,

    /// <summary>除用户停止 / 父运行停止 / 值守停止 / 应用退出外都重启（含成功）。</summary>
    always,
}
