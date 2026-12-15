using System;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Core.Link;

/// <summary>
/// 网页元素拾取的**宿主侧**：编辑器只发命令，浏览器会话在执行器。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Result"/> 在链路读线程上触发（不是 UI 线程），订阅方自己投递 Dispatcher。
/// 结果按 token 过滤：上一轮迟到的结果不会清掉新一轮的「拾取中」状态。
/// </para>
/// <para>
/// 主程序断开时正在等的那次拾取不会再有回音：<see cref="Lost"/> 让等待窗口收起来并说明原因。
/// </para>
/// </remarks>
internal static class BrowserPickBridge
{
    /// <summary>开始拾取的答复只要「有没有真的开始」，给宽一点无所谓。</summary>
    private const int StartTimeoutMs = 5_000;

    /// <summary>切浏览器要等会话解析（最多 5 秒）再调扩展，给足余量但不拖住界面。</summary>
    private const int FocusTimeoutMs = 12_000;

    private static LinkServer? _link;
    private static string? _token;
    private static int _busy;

    /// <summary>一次拾取的结果（成功 / 取消 / 超时 / 失败）。在链路读线程上触发。</summary>
    public static event Action<BrowserPickEvent>? Result;

    /// <summary>主程序断开，正在等的那次拾取已经不可能有结果。</summary>
    public static event Action? Lost;

    /// <summary>宿主启动链路服务端后挂上（与其它 Bridge 同一处）。</summary>
    public static void Attach(LinkServer server)
    {
        _link = server;
        server.ClientChanged += connected =>
        {
            if (connected) return;
            string? token = Volatile.Read(ref _token);
            if (token != null) Clear(token);
            Lost?.Invoke();
        };
    }

    /// <summary>主程序连上了。</summary>
    public static bool IsConnected => _link is { IsConnected: true };

    /// <summary>已经有一次拾取在等结果。</summary>
    public static bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>开始拾取；失败时返回可显示的原因（没连上 / 已有拾取 / 正在跑动作）。</summary>
    public static async Task<(bool Ok, string? Error)> StartAsync(
        string token, string? session, int timeoutMs, string source)
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected) return (false, "界面宿主没连上主程序");

        Volatile.Write(ref _token, token);
        Volatile.Write(ref _busy, 1);

        try
        {
            LinkMessage reply = await link.RequestAsync(
                BrowserPickMethods.Start,
                new BrowserPickStartRequest(token, session, timeoutMs, source),
                StartTimeoutMs).ConfigureAwait(false);

            BrowserPickStartReply? result = reply.Read<BrowserPickStartReply>();
            if (!reply.Ok || result is not { Started: true })
            {
                Clear(token);
                return (false, result?.Error ?? reply.Error ?? "没能开始拾取");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            Clear(token);
            return (false, ex.Message);
        }
    }

    /// <summary>取消拾取；执行器会转发 <c>element.cancel</c>，让页面里的覆盖层立刻收尾。</summary>
    public static void Cancel(string token)
    {
        string? current = Volatile.Read(ref _token);
        if (!string.Equals(current, token, StringComparison.Ordinal)) return;

        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            Clear(token);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await link.RequestAsync(BrowserPickMethods.Cancel,
                    new BrowserPickCancelRequest(token), 3_000).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Browser", "取消网页拾取失败：" + ex.Message);
            }
        });
    }

    /// <summary>
    /// 请求执行器把这次拾取的浏览器标签页 / 窗口切到前台。失败只记日志并返回 false，
    /// 不抛异常、不阻塞（调用方 fire-and-forget），拾取退回手动切换。
    /// </summary>
    public static async Task<bool> FocusAsync(string token)
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            AppLog.Warn("Browser", "自动跳转：切到浏览器失败，界面宿主没连上主程序");
            return false;
        }

        try
        {
            LinkMessage reply = await link.RequestAsync(
                BrowserPickMethods.Focus,
                new BrowserPickFocusRequest(token),
                FocusTimeoutMs).ConfigureAwait(false);
            BrowserPickFocusReply? result = reply.Read<BrowserPickFocusReply>();
            if (reply.Ok && result is { Focused: true })
            {
                AppLog.Info("Browser", "自动跳转：已切到浏览器");
                return true;
            }

            AppLog.Warn("Browser", "自动跳转：切到浏览器失败：" + (result?.Error ?? reply.Error ?? "未知原因"));
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Browser", "自动跳转：切到浏览器失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>执行器发来的拾取结果；不是这条方法时什么都不做。</summary>
    public static void OnEvent(LinkMessage message)
    {
        if (message.Method != BrowserPickMethods.EventResult) return;
        if (message.Read<BrowserPickEvent>() is not { } evt) return;
        if (!string.Equals(Volatile.Read(ref _token), evt.Token, StringComparison.Ordinal)) return;

        Clear(evt.Token);
        Result?.Invoke(evt);
    }

    private static void Clear(string token)
    {
        if (!string.Equals(Volatile.Read(ref _token), token, StringComparison.Ordinal)) return;
        Volatile.Write(ref _token, null);
        Volatile.Write(ref _busy, 0);
    }
}
