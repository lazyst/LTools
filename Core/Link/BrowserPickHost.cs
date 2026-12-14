using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Features.Browser;
using LTools.Features.Running;
using LTools.Features.Units.Browser;

namespace LTools.Core.Link;

/// <summary>
/// 网页元素拾取的**执行器侧**：浏览器会话与桥都只在这里，编辑器（宿主）经链路发起。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="BrowserPickBridge"/> 配对：<c>browser.pick.start</c> 立刻答复「开始了」，
/// 真正的拾取在后台跑，结束（成功 / 取消 / 超时 / 浏览器断开）后用
/// <c>browser.pick.event</c> 把结果推回宿主，宿主按 token 认领。
/// </para>
/// <para>
/// 一次只允许一个拾取；正在跑动作时直接拒绝——动作也在抢同一个标签页，先停再拾取。
/// 不走试运行：拾取不占运行互斥，也不写运行记录。
/// </para>
/// </remarks>
internal static class BrowserPickHost
{
    private static readonly object Gate = new();
    private static CancellationTokenSource? _cts;
    private static string? _token;

    /// <summary>自测 / 冒烟用：替代 <see cref="BrowserSessions.Require"/>（正式运行时为 null）。</summary>
    internal static Func<string?, int, BrowserBridge>? SessionResolver;

    /// <summary>自测 / 冒烟用：直接观察结果事件（正式运行时为 null，结果走链路推回宿主）。</summary>
    internal static Action<BrowserPickEvent>? EventObserver;

    /// <summary>这两条方法名归这里处理（同步入口与异步链路共用一张名单）。</summary>
    public static bool IsCommand(string method) =>
        method is BrowserPickMethods.Start or BrowserPickMethods.Cancel;

    /// <summary>处理一条拾取命令；不是这些方法时返回 null（调用方回「未知命令」）。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkChannel channel, LinkMessage request)
    {
        if (!IsCommand(request.Method)) return null;
        return Task.FromResult(Handle(request));
    }

    /// <summary>同步执行一条拾取命令（自测 / 冒烟直接调它，不必起管道）。</summary>
    public static LinkMessage Handle(LinkMessage request) => request.Method switch
    {
        BrowserPickMethods.Start => Start(request),
        BrowserPickMethods.Cancel => Cancel(request),
        _ => LinkMessage.Response(request, error: "未知的网页拾取命令：" + request.Method),
    };

    private static LinkMessage Start(LinkMessage request)
    {
        BrowserPickStartRequest? req = request.Read<BrowserPickStartRequest>();
        if (req == null || string.IsNullOrWhiteSpace(req.Token))
            return LinkMessage.Response(request, new BrowserPickStartReply(false, "拾取请求缺参数"));

        if (RunHost.IsRunning || RunCoordinator.Snapshot().Count > 0)
            return LinkMessage.Response(request, new BrowserPickStartReply(false, "先停止正在运行的动作再拾取"));

        var cts = new CancellationTokenSource();
        lock (Gate)
        {
            if (_cts != null)
                return LinkMessage.Response(request, new BrowserPickStartReply(false, "已有拾取在进行"));

            _cts = cts;
            _token = req.Token;
        }

        _ = Task.Run(() => RunAsync(req, cts));
        return LinkMessage.Response(request, new BrowserPickStartReply(true));
    }

    private static LinkMessage Cancel(LinkMessage request)
    {
        BrowserPickCancelRequest? req = request.Read<BrowserPickCancelRequest>();
        CancellationTokenSource? cts;
        lock (Gate)
        {
            cts = req != null && string.Equals(_token, req.Token, StringComparison.Ordinal)
                ? _cts
                : null;
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { /* 刚好收尾 */ }
        }

        return LinkMessage.Response(request);
    }

    private static async Task RunAsync(BrowserPickStartRequest req, CancellationTokenSource cts)
    {
        BrowserPickEvent evt;
        try
        {
            int timeout = req.TimeoutMs <= 0 ? 0 : req.TimeoutMs;
            Func<string?, int, BrowserBridge> resolver = SessionResolver ?? BrowserSessions.Require;
            BrowserBridge bridge = await Task.Run(
                () => resolver(req.Session, 5000), cts.Token).ConfigureAwait(false);
            bridge.RunScope = "";
            if (!BrowserUnitHelpers.SupportsElementV17(bridge.Host.ExtensionVersion))
            {
                throw new BrowserException("precondition",
                    BrowserUnitHelpers.ElementExtensionMessage(bridge.Host.ExtensionVersion, "拾取网页元素"));
            }

            var parameters = new JsonObject
            {
                ["timeoutMs"] = timeout,
                ["source"] = req.Source ?? "",
            };

            int waitMs = timeout <= 0 ? 600_000 : timeout + 5_000;
            JsonNode? node = await Task.Run(
                () => bridge.Call("element.pick", parameters, waitMs, cts.Token),
                cts.Token).ConfigureAwait(false);

            List<BrowserPickCandidateDto>? candidates = null;
            if (node?["candidates"] is JsonArray array)
            {
                candidates = new List<BrowserPickCandidateDto>();
                foreach (JsonNode? item in array)
                {
                    if (item is JsonObject candidate)
                    {
                        candidates.Add(new BrowserPickCandidateDto(
                            Text(candidate, "kind"), Text(candidate, "locator"),
                            (int)Number(candidate, "matches")));
                    }
                }
            }

            evt = new BrowserPickEvent(req.Token, true, Result: new BrowserPickResultDto(
                Text(node, "locator"), Text(node, "css"), Text(node, "tag"),
                Text(node, "text"), Text(node, "id"), Text(node, "className"),
                (int)Number(node, "matches"), candidates));
        }
        catch (ActionAbortedException)
        {
            evt = new BrowserPickEvent(req.Token, false, "已取消拾取", "cancel");
        }
        catch (OperationCanceledException)
        {
            evt = new BrowserPickEvent(req.Token, false, "已取消拾取", "cancel");
        }
        catch (BrowserException ex)
        {
            evt = new BrowserPickEvent(req.Token, false, ex.Message, ex.Code);
        }
        catch (Exception ex)
        {
            evt = new BrowserPickEvent(req.Token, false, "拾取失败：" + ex.Message, "error");
        }

        Reset(req.Token);

        try
        {
            if (EventObserver is { } observer) observer(evt);
            else await LinkWorker.NotifyAsync(BrowserPickMethods.EventResult, evt).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Browser", $"推送拾取结果失败：{ex.Message}");
        }
        finally
        {
            cts.Dispose();
        }
    }

    private static void Reset(string token)
    {
        lock (Gate)
        {
            if (!string.Equals(_token, token, StringComparison.Ordinal)) return;
            _cts = null;
            _token = null;
        }
    }

    private static string Text(JsonNode? node, string key) =>
        node?[key] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : "";

    private static double Number(JsonNode? node, string key) =>
        node?[key] is JsonValue value && value.TryGetValue<double>(out double number) ? number : 0;
}
