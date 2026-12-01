using System;
using LTools.Core;
using LTools.Core.Link;

namespace LTools.Features;

/// <summary>
/// 键鼠回放录制的唯一 UI 入口：动作编辑器与面板的录制按钮都走它。
/// </summary>
/// <remarks>
/// <para>
/// 执行器本地直接调 <see cref="MacroRecorder"/>；宿主经 <see cref="MacroBridge"/> 转给执行器
/// （录制要钩子）。事件也在这里归一，界面不需要知道自己在哪个进程。
/// </para>
/// <para>
/// 事件是**广播**：热键 / 托盘 / 面板菜单开始的录制同样会通知到已经打开的窗口，
/// 所以「录制一开始就把自己藏起来」这件事只写在这里，别各页自己去问状态。
/// </para>
/// </remarks>
internal static class MacroRecording
{
    /// <summary>录制开始（谁发起的都算）。</summary>
    public static event Action? Started;

    /// <summary>录制结束（没录到内容也算结束）。</summary>
    public static event Action? Stopped;

    /// <summary>
    /// 录完的数据（只对「编辑器里那一步」的录制发出）：按 <see cref="MacroRecordResult.Ticket"/>
    /// 认领，别把别人发起的录制填进自己这一步。
    /// </summary>
    public static event Action<MacroRecordResult>? Recorded;

    static MacroRecording()
    {
        if (AppRole.IsUiHost)
        {
            MacroBridge.Started += () => Started?.Invoke();
            MacroBridge.Stopped += () => Stopped?.Invoke();
            MacroBridge.Recorded += result => Recorded?.Invoke(result);
        }
        else
        {
            MacroRecorder.RecordingStarted += () => Started?.Invoke();
            MacroRecorder.RecordingStopped += () => Stopped?.Invoke();
            MacroRecorder.Recorded += result =>
            {
                // 热键 / 托盘那条（Action）归 App 建动作，编辑器不用管。
                if (result.Target == MacroRecordTarget.Step) Recorded?.Invoke(result);
            };
        }
    }

    public static bool IsRecording => AppRole.IsUiHost ? MacroBridge.IsRecording : MacroRecorder.IsRecording;

    /// <summary>
    /// 录制并填进编辑器里那一步。票号由调用方生成、原样带回；
    /// 录制被拒时返回 false（原因可能是空：执行器那边已经提示过）。
    /// </summary>
    public static bool StartForStep(string ticket, out string? error)
    {
        error = null;
        if (AppRole.IsUiHost) return MacroBridge.StartForStep(ticket, out error);

        MacroRecorder.StartForStep(ticket);
        // 具体原因 MacroRecorder 已经弹过托盘提示（功能关了 / 正在回放 / 有动作在跑）：
        // 返回 false + 空原因，调用方就别再弹第二张卡片。
        return MacroRecorder.IsRecording;
    }

    public static void Stop(bool force = false)
    {
        if (AppRole.IsUiHost) MacroBridge.Stop();
        else MacroRecorder.Stop(force);
    }
}
