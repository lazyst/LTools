using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.UserUi;

/// <summary>
/// 宿主侧的用户 XAML 窗口管理：开窗、收事件、关窗、把状态回写。
/// </summary>
/// <remarks>
/// 执行器发 <c>ui.window.open</c> 请求；<c>wait</c> 模式下这条请求一直挂到窗口关闭，
/// 期间窗口里的事件走**单向通知** <c>ui.window.event</c> 回执行器，执行器再把新状态
/// 用 <c>ui.window.patch</c> 推回来。窗口都非模态，停止热键 / 关闭请求随时能收掉。
/// </remarks>
internal static class UiXamlHost
{
    private static readonly ConcurrentDictionary<string, UiXamlHostWindow> BySession =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, UiXamlHostWindow> ByKey =
        new(StringComparer.OrdinalIgnoreCase);

    private static LinkServer? _link;

    /// <summary>宿主启动链路服务端后挂上（与其它 Bridge 同一处）。</summary>
    public static void Attach(LinkServer server) => _link = server;

    /// <summary>处理 <c>ui.window.*</c> 请求；不是这些方法返回 null。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request) => request.Method switch
    {
        UiXamlMethods.Open => OpenAsync(request),
        UiXamlMethods.Close => Task.FromResult(Close(request)),
        _ => null,
    };

    /// <summary>执行器 → 宿主的单向通知（<c>ui.window.patch</c> / <c>ui.window.error</c>）。</summary>
    public static void OnEvent(LinkMessage message)
    {
        switch (message.Method)
        {
            case UiXamlMethods.Patch:
            {
                UiWindowPatch? patch = message.Read<UiWindowPatch>();
                if (patch == null || patch.SessionId.Length == 0) return;
                if (!BySession.TryGetValue(patch.SessionId, out UiXamlHostWindow? window)) return;

                Ui.Post(() => window.Apply(patch.State ?? new Dictionary<string, Value>()));
                return;
            }

            case UiXamlMethods.Error:
            {
                // 事件子动作失败：用户点了按钮却什么都没发生，只写日志等于静默丢事件。
                UiWindowError? error = message.Read<UiWindowError>();
                if (error == null || error.Message.Length == 0) return;

                Ui.Post(() => ToastService.Show(error.Message, "窗口事件失败",
                    ToastService.LongMs, ToastKind.error));
                return;
            }
        }
    }

    /// <summary>宿主 UI 线程上发一条窗口事件给执行器。</summary>
    internal static void Publish(UiWindowEvent windowEvent)
    {
        Published?.Invoke(windowEvent);
        _ = _link?.NotifyAsync(UiXamlMethods.Event, windowEvent);
    }

    /// <summary>自测用：窗口事件在发出去之前先在这里过一眼（正式运行没有订阅者）。</summary>
    internal static event Action<UiWindowEvent>? Published;

    /// <summary>窗口关闭后调：摘掉登记并通知执行器（<c>show</c> 模式靠它清理）。</summary>
    internal static void Forget(UiXamlHostWindow window, string reason)
    {
        BySession.TryRemove(window.SessionId, out _);

        if (window.Key.Length > 0
            && ByKey.TryGetValue(window.Key, out UiXamlHostWindow? current)
            && ReferenceEquals(current, window))
        {
            ByKey.TryRemove(window.Key, out _);
        }

        _ = _link?.NotifyAsync(UiXamlMethods.Closed,
            new UiWindowClosedEvent(window.SessionId, window.Key, reason));
    }

    /// <summary>关掉全部用户窗口（执行器断开 / 宿主退出）。</summary>
    public static void CloseAll(string reason)
    {
        foreach (UiXamlHostWindow window in BySession.Values.ToList())
        {
            UiXamlHostWindow target = window;
            Ui.Post(() => target.Close(reason));
        }
    }

    private static async Task<LinkMessage> OpenAsync(LinkMessage request)
    {
        UiWindowOpenRequest? req = request.Read<UiWindowOpenRequest>();
        if (req == null || req.SessionId.Length == 0)
            return LinkMessage.Response(request, error: "缺少会话 id");

        if (string.IsNullOrWhiteSpace(req.Xaml))
            return LinkMessage.Response(request, error: "XAML 是空的");

        string mode = (req.Mode ?? "wait").Trim().ToLowerInvariant();
        var started = new TaskCompletionSource<UiXamlHostWindow>(TaskCreationOptions.RunContinuationsAsynchronously);

        Ui.Post(() =>
        {
            try
            {
                Window? window = UiXamlLoader.Load(req.Xaml, out string? error);
                if (window == null)
                {
                    started.TrySetException(new InvalidOperationException(error ?? "XAML 加载失败"));
                    return;
                }

                string key = (req.Key ?? "").Trim();
                if (key.Length > 0 && ByKey.TryGetValue(key, out UiXamlHostWindow? previous)
                    && !string.Equals(previous.SessionId, req.SessionId, StringComparison.OrdinalIgnoreCase))
                {
                    previous.Close("replaced", null);
                }

                var entry = new UiXamlHostWindow(window, req);
                BySession[req.SessionId] = entry;
                if (key.Length > 0) ByKey[key] = entry;

                Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;

                entry.Show(owner);
                started.TrySetResult(entry);
            }
            catch (Exception ex)
            {
                started.TrySetException(ex);
            }
        });

        UiXamlHostWindow hostWindow;
        try
        {
            hostWindow = await started.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return LinkMessage.Response(request, error: ex.Message);
        }

        if (mode == "show")
        {
            bool shown = await hostWindow.Shown.ConfigureAwait(false);
            if (!shown)
            {
                (string reason, _) = await hostWindow.ClosedSignal.ConfigureAwait(false);
                return LinkMessage.Response(request, error: reason);
            }

            return LinkMessage.Response(request, new UiWindowReply("shown", null));
        }

        (string closeReason, Dictionary<string, Value> state) =
            await hostWindow.ClosedSignal.ConfigureAwait(false);
        return LinkMessage.Response(request, new UiWindowReply(closeReason, state));
    }

    private static LinkMessage Close(LinkMessage request)
    {
        UiWindowCloseRequest? req = request.Read<UiWindowCloseRequest>();
        if (req == null) return LinkMessage.Response(request);

        UiXamlHostWindow? target = null;
        if (!string.IsNullOrWhiteSpace(req.SessionId))
            BySession.TryGetValue(req.SessionId, out target);
        else if (!string.IsNullOrWhiteSpace(req.Key))
            ByKey.TryGetValue(req.Key, out target);

        if (target == null)
        {
            // 空 id + 空 key = 全关（停止 / 宿主退出兜底）。
            if (string.IsNullOrWhiteSpace(req.SessionId) && string.IsNullOrWhiteSpace(req.Key))
            {
                foreach (UiXamlHostWindow window in BySession.Values.ToList())
                {
                    UiXamlHostWindow each = window;
                    Ui.Post(() => each.Close(req.Reason));
                }
            }

            return LinkMessage.Response(request);
        }

        UiXamlHostWindow closing = target;
        string reason = string.IsNullOrWhiteSpace(req.Reason) ? "closed" : req.Reason;
        Dictionary<string, Value>? state = req.State;
        Ui.Post(() => closing.Close(reason, state));
        return LinkMessage.Response(request);
    }
}
