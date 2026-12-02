using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Core.Link;

/// <summary>
/// 用户界面动作（<c>ui.xaml</c>）的方法名（**执行器 ↔ 宿主**）。
/// </summary>
/// <remarks>
/// 窗口在宿主（asInvoker）里渲染，事件逻辑在提权执行器里跑；这条链路负责
/// 「开窗 / 事件 / 状态回写 / 关闭」。见 <c>docs/actions.md</c> 与 <c>docs/architecture.md</c>。
/// </remarks>
internal static class UiXamlMethods
{
    /// <summary>执行器 → 宿主：开一扇 XAML 窗口；<c>wait</c> 模式下等到关闭才答复。</summary>
    public const string Open = "ui.window.open";

    /// <summary>宿主 → 执行器：窗口里发生了一件事（点击 / 选择 / 文本变化 / 定时）。</summary>
    public const string Event = "ui.window.event";

    /// <summary>宿主 → 执行器：窗口关了（<c>show</c> 模式靠它清理会话）。</summary>
    public const string Closed = "ui.window.closed";

    /// <summary>执行器 → 宿主：按会话 / 键关闭窗口。</summary>
    public const string Close = "ui.window.close";

    /// <summary>执行器 → 宿主：把新状态写回窗口（子动作改了变量）。</summary>
    public const string Patch = "ui.window.patch";

    /// <summary>执行器 → 宿主：窗口事件里的子动作失败了（宿主提示用户，别静默）。</summary>
    public const string Error = "ui.window.error";
}

/// <summary>
/// 开窗请求。<see cref="State"/> 是「窗口键 → 值」的初始状态；
/// <see cref="Mode"/> 取值 <c>wait</c> / <c>show</c>；<c>wait</c> 在窗口关闭后答复。
/// </summary>
internal sealed record UiWindowOpenRequest(
    string SessionId,
    string Key,
    string Xaml,
    Dictionary<string, Value> State,
    string Mode = "wait",
    int TickMs = 0,
    string TickAction = "");

/// <summary>开窗 / 关窗的答复；<see cref="State"/> 只在窗口关闭时带回来。</summary>
internal sealed record UiWindowReply(string Reason, Dictionary<string, Value>? State);

/// <summary>
/// 窗口事件。<see cref="Action"/> 是元素上声明的 DSL（<c>close</c> / <c>sub:slug</c> /
/// <c>set:key=value</c>）；<see cref="State"/> 是事件发生时的整份状态；
/// <see cref="Key"/> 只给键盘事件，形如 <c>Ctrl+V</c>。
/// </summary>
internal sealed record UiWindowEvent(
    string SessionId,
    string Kind,
    string? Control,
    string? Action,
    Value? Value,
    int Index = -1,
    List<string>? Files = null,
    Dictionary<string, Value>? State = null,
    string? Key = null);

/// <summary>状态回写：子动作输出 / <c>set:</c> 之后的新状态。</summary>
internal sealed record UiWindowPatch(string SessionId, Dictionary<string, Value> State);

/// <summary>窗口事件失败：宿主据此提示用户（不静默丢事件）。</summary>
internal sealed record UiWindowError(string SessionId, string Message);

/// <summary>关窗请求：按 <see cref="SessionId"/> 或按 <see cref="Key"/> 找窗口（都空 = 关全部）。</summary>
internal sealed record UiWindowCloseRequest(
    string SessionId = "",
    string Key = "",
    string Reason = "",
    Dictionary<string, Value>? State = null);

/// <summary>窗口已关闭（宿主 → 执行器）。</summary>
internal sealed record UiWindowClosedEvent(string SessionId, string Key, string Reason);
