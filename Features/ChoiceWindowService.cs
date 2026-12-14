using System.Windows;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 选择类窗口共同的只读面（选择器 / 多选）：轮询时只读「关没关」。
/// </summary>
internal interface IChoiceDialog
{
    /// <summary>窗口是否已经关掉（动作单元轮询它决定何时继续）。</summary>
    bool IsClosed { get; }
}

/// <summary>
/// 「确认框 / 选择器 / 多选」的打开与等待：任意线程可调（内部投递到 UI 线程），流程在后台线程轮询结果。
/// </summary>
/// <remarks>
/// 不用 <c>ShowDialog</c>：模态对话框会把 UI 线程卡在它自己的消息循环里，停止热键就中止不了流程。
/// 这里窗口照常 Show，动作单元用 <see cref="Wait"/> 轮询，超时 / 停止都能把窗口关掉。
/// </remarks>
internal static class ChoiceWindowService
{
    /// <summary>
    /// 「问用户一个选择」的唯一入口：界面归宿主，转过去弹；没连上就本地弹、本地轮询。
    /// 返回 <c>(是否作答, 下标, 文字)</c>，没作答时下标 <c>-1</c>、文字空。
    /// </summary>
    public static (bool Accepted, int Index, string Value) Ask(StepContext ctx, string title, string message,
        IReadOnlyList<string> options, IReadOnlyList<string> buttons, bool selectMode, int timeoutMs)
    {
        UiChoiceReply? remote = UiBridge.TryChoice(title, message, options, buttons, selectMode,
            timeoutMs, ctx.Token);
        if (remote != null)
            return remote.Accepted ? (true, remote.Index, remote.Value ?? "") : (false, -1, "");

        ChoiceWindow window = Open(title, message, options, buttons, selectMode);
        return Wait(ctx, window, timeoutMs);
    }

    /// <summary>
    /// 「问用户勾几项」的唯一入口：与 <see cref="Ask"/> 同一条路（宿主弹窗，连不上本地弹）。
    /// 返回 <c>(是否确认, 下标列表, 文字列表)</c>，两项同序；没确认时为空。
    /// </summary>
    public static (bool Accepted, IReadOnlyList<int> Indexes, IReadOnlyList<string> Values) AskMany(
        StepContext ctx, string title, string message, IReadOnlyList<string> options,
        IReadOnlyList<string> prechecked, int timeoutMs)
    {
        UiChoiceManyReply? remote = UiBridge.TryChoiceMany(title, message, options, prechecked,
            timeoutMs, ctx.Token);
        if (remote != null)
            return remote.Accepted
                ? (true, remote.Indexes ?? new List<int>(), remote.Values ?? new List<string>())
                : (false, Array.Empty<int>(), Array.Empty<string>());

        MultiSelectWindow window = OpenMany(title, message, options, prechecked);
        return WaitMany(ctx, window, timeoutMs);
    }

    /// <summary>打开一个确认框（<paramref name="selectMode"/> = false）或选择器（true）。</summary>
    public static ChoiceWindow Open(string title, string message,
        IReadOnlyList<string> options, IReadOnlyList<string> buttons, bool selectMode)
    {
        var app = Application.Current
            ?? throw new ActionException("界面未初始化，无法弹出对话框");

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Open(title, message, options, buttons, selectMode));

        var window = new ChoiceWindow(title, message, options, buttons, selectMode);

        // 窗口归宿主，宿主平时不在前台：第一次弹框时前台锁会把 Activate() 压回去，
        // 框就开在别的程序后面（用户以为「按了没反应」）。统一走 WindowFront。
        window.Show();
        WindowFront.Bring(window);
        window.Focus();
        return window;
    }

    /// <summary>打开多选窗（每行一个复选框 + 全选 / 清空）。</summary>
    public static MultiSelectWindow OpenMany(string title, string message,
        IReadOnlyList<string> options, IReadOnlyList<string> prechecked)
    {
        var app = Application.Current
            ?? throw new ActionException("界面未初始化，无法弹出对话框");

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => OpenMany(title, message, options, prechecked));

        var window = new MultiSelectWindow(title, message, options, prechecked);

        // 与选择器同一条：窗口归宿主，第一次弹框要真的在最前，不然用户不知道流程在等他。
        window.Show();
        WindowFront.Bring(window);
        window.Focus();
        return window;
    }

    /// <summary>
    /// 等用户作答：返回 <c>(是否作答, 下标, 文本)</c>。超时关窗并返回 false；停止热键关窗并抛中止。
    /// </summary>
    public static (bool Accepted, int Index, string Value) Wait(StepContext ctx, ChoiceWindow window, int timeoutMs) =>
        WaitFor(ctx, window, timeoutMs, (false, -1, ""),
            () => (window.Accepted, window.Index, window.Value));

    /// <summary>等用户勾选：返回 <c>(是否确认, 下标列表, 文字列表)</c>，口径与 <see cref="Wait"/> 相同。</summary>
    public static (bool Accepted, IReadOnlyList<int> Indexes, IReadOnlyList<string> Values) WaitMany(
        StepContext ctx, MultiSelectWindow window, int timeoutMs) =>
        WaitFor(ctx, window, timeoutMs,
            (false, (IReadOnlyList<int>)Array.Empty<int>(), (IReadOnlyList<string>)Array.Empty<string>()),
            () => (window.Accepted, (IReadOnlyList<int>)window.Indexes, (IReadOnlyList<string>)window.Values));

    /// <summary>轮询关窗；超时关窗返回 <paramref name="timedOut"/>；停止热键关窗并抛中止。</summary>
    private static T WaitFor<T>(StepContext ctx, IChoiceDialog dialog, int timeoutMs, T timedOut, Func<T> result)
    {
        var app = Application.Current
            ?? throw new ActionException("界面未初始化");

        var window = (Window)dialog;
        DateTime? deadline = timeoutMs > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMs) : null;

        while (true)
        {
            var state = app.Dispatcher.Invoke(() => (dialog.IsClosed, Result: result()));

            if (state.IsClosed) return state.Result;

            if (deadline.HasValue && DateTime.UtcNow >= deadline.Value)
            {
                Close(window);
                return timedOut;
            }

            if (!ctx.Wait(50))
            {
                Close(window);
                throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
    }

    /// <summary>关掉窗口（已经关了就什么都不做）。</summary>
    public static void Close(Window? window)
    {
        if (window == null) return;

        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => Close(window));
            return;
        }

        if (window is not IChoiceDialog { IsClosed: true }) window.Close();
    }
}
