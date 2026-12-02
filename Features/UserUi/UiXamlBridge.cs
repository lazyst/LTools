using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.UserUi;

/// <summary>
/// 用户 XAML 的**执行器侧**：发开窗请求、把宿主事件分给会话、回写状态。
/// </summary>
/// <remarks>
/// 与 <see cref="UiBridge"/> 同一套方向（界面归宿主），但这里不是一问一答：
/// <c>wait</c> 的开窗请求会一直挂着，窗口里的事件用单向通知进来，由会话里的 worker
/// 串行跑子动作。宿主没连上时**明确失败**——没有宿主就没有窗口，不能假装成功。
/// </remarks>
internal static class UiXamlBridge
{
    private const int ShowTimeoutMs = 15_000;

    // 「一直等」也给链路一个上限：真正的关闭由用户 / 停止热键决定。
    private const int WaitTimeoutMs = 12 * 60 * 60 * 1000;

    /// <summary>阻塞等待一次开窗；<c>wait</c> 模式关闭后才返回。</summary>
    public static UiWindowReply? Open(UiWindowOpenRequest request, string mode, CancellationToken token)
    {
        if (!LinkWorker.IsConnected)
            throw new ActionException("界面宿主（UiHost.exe）没连上，ui.xaml 需要宿主正在运行");

        int timeout = string.Equals(mode, "show", StringComparison.OrdinalIgnoreCase)
            ? ShowTimeoutMs
            : WaitTimeoutMs;

        try
        {
            LinkMessage reply = LinkWorker.RequestAsync(UiXamlMethods.Open, request, timeout, token)
                .GetAwaiter().GetResult();

            if (!reply.Ok)
            {
                CloseSession(request.SessionId, "open-failed");
                throw new ActionException(reply.Error ?? "打开界面失败");
            }

            return reply.Read<UiWindowReply>();
        }
        catch (OperationCanceledException)
        {
            CloseSession(request.SessionId, "stopped");
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (ActionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            CloseSession(request.SessionId, "error");
            throw new ActionException("界面宿主不可用：" + ex.Message, ex);
        }
    }

    /// <summary>按会话关窗（不等答复；窗口不在就是 no-op）。</summary>
    public static void CloseSession(string sessionId, string reason = "closed",
        IReadOnlyDictionary<string, Value>? state = null) =>
        Close(new UiWindowCloseRequest(sessionId, "", reason, ToDictionary(state)));

    /// <summary>按窗口键关窗。</summary>
    public static void CloseKey(string key, string reason = "closed") =>
        Close(new UiWindowCloseRequest("", key, reason));

    private static void Close(UiWindowCloseRequest request)
    {
        if (!LinkWorker.IsConnected) return;

        // 用请求而不是通知：宿主那边要按会话 / 键找窗口，走统一的分发入口；
        // 关窗本身很快，3 秒只是防止对端消失时留下一个永远不结束的任务。
        _ = LinkWorker.RequestAsync(UiXamlMethods.Close, request, 3_000)
            .ContinueWith(static task => _ = task.Exception,
                TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>把子动作输出 / <c>set:</c> 的新状态写回窗口。</summary>
    public static void Patch(string sessionId, IReadOnlyDictionary<string, Value> state)
    {
        if (!LinkWorker.IsConnected) return;
        _ = LinkWorker.NotifyAsync(UiXamlMethods.Patch, new UiWindowPatch(sessionId, ToDictionary(state)));
    }

    /// <summary>事件子动作失败：让宿主提示用户，不要只留在日志里。</summary>
    public static void ReportError(string sessionId, string message)
    {
        if (!LinkWorker.IsConnected) return;
        _ = LinkWorker.NotifyAsync(UiXamlMethods.Error, new UiWindowError(sessionId, message));
    }

    /// <summary>宿主发来的窗口事件（在链路读线程上，只入队，不执行）。</summary>
    public static void HandleHostEvent(LinkMessage message)
    {
        UiWindowEvent? windowEvent = message.Read<UiWindowEvent>();
        if (windowEvent == null) return;
        UiXamlSession.Find(windowEvent.SessionId)?.Enqueue(windowEvent);
    }

    /// <summary>宿主发来的「窗口关了」：清理会话（<c>show</c> 模式靠它）。</summary>
    public static void HandleHostClosed(LinkMessage message)
    {
        UiWindowClosedEvent? closed = message.Read<UiWindowClosedEvent>();
        if (closed == null) return;
        UiXamlSession.Find(closed.SessionId)?.Stop();
    }

    private static Dictionary<string, Value> ToDictionary(IReadOnlyDictionary<string, Value>? source)
    {
        var copy = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        if (source != null)
            foreach (KeyValuePair<string, Value> pair in source)
                copy[pair.Key] = pair.Value;
        return copy;
    }
}
