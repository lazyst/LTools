namespace LTools.Core.Link;

/// <summary>
/// 键鼠回放的方法名（**宿主 → 执行器**）：录制要钩子，只能在提权进程里做。
/// </summary>
/// <remarks>
/// <para>
/// 录制数据不再落文件：执行器把整段数据经 <see cref="EventRecorded"/> 送回宿主，
/// 由发起录制的那一个编辑器填进它正在编辑的那一步（<see cref="MacroRecordTarget.Step"/>）。
/// </para>
/// <para>
/// 热键 / 托盘发起的录制（<see cref="MacroRecordTarget.Action"/>）不走链路：执行器自己把数据挂成
/// 新动作，宿主靠 <c>actions.changed</c> 看到它。所以这里只剩录制 / 停止两条命令。
/// </para>
/// <para>
/// **通知不带 token**：录制是进程内唯一的，事件本身就是「现在是什么状态」，
/// 任何开着的窗口都该跟着让开。数据那条例外——它带 <see cref="MacroRecordedEvent.Ticket"/>，
/// 只有发起录制的编辑器会认领。
/// </para>
/// </remarks>
internal static class MacroMethods
{
    /// <summary>开始录制；<see cref="MacroRecordRequest.Target"/> = <c>step</c> = 录完把数据送回宿主。</summary>
    public const string Record = "macro.record";

    /// <summary>结束录制（关编辑器时兜底：录制中窗口本该是藏起来的）。</summary>
    public const string Stop = "macro.stop";

    /// <summary>录制开始了（不管是谁发起的：按钮 / 热键 / 面板菜单都算）。</summary>
    public const string EventStarted = "macro.started";

    /// <summary>录制结束（成功与否都在这里，宿主据此把藏起来的窗口显示回来）。</summary>
    public const string EventStopped = "macro.stopped";

    /// <summary>录完了：整段数据 + 票号（只认领 <c>step</c> 目标）。</summary>
    public const string EventRecorded = "macro.recorded";
}

/// <summary>
/// 开始录制的请求。<see cref="Target"/>：<c>action</c> = 执行器自己挂成新动作（热键 / 托盘），
/// <c>step</c> = 录完把数据送回宿主，由编辑器填进那一步。
/// </summary>
internal sealed record MacroRecordRequest(string Target = "action", string? Ticket = null);

/// <summary>录制是否真的开始了；没开始（功能关了 / 正在回放 / 有动作在跑）给原因。</summary>
internal sealed record MacroRecordReply(bool Started, string? Error);

/// <summary>录完了：整段数据（紧凑文本，见 <c>MacroData</c>）+ 发起时的票号。</summary>
internal sealed record MacroRecordedEvent(string Data, string? Ticket);
