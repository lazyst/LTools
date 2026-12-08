using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Browser;

/// <summary>
/// LTools 侧的浏览器桥客户端：连 BrowserHost 的命名管道，发命令、等响应。
/// </summary>
/// <remarks>
/// 一个 Bridge 对应一个 BrowserHost（一个浏览器实例）。命令按 <c>id</c> 配对，
/// 读线程只负责完成等待中的请求；M1 不消费事件（后续等待页面变化再用）。
/// </remarks>
internal sealed class BrowserBridge : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _reader;

    private long _nextId;
    private int _closed;
    private int _disposed;

    private BrowserBridge(NamedPipeClientStream pipe, BrowserHostInfo host)
    {
        _pipe = pipe;
        Host = host;
        _reader = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "browser-bridge-" + host.Pid,
        };
        _reader.Start();
    }

    public BrowserHostInfo Host { get; }

    /// <summary>会话 id：用管道名，重启 / 换浏览器后不会串。</summary>
    public string SessionId => Host.Pipe;

    /// <summary>
    /// 本条命令属于哪一次运行（子动作取根运行 id）。扩展据此决定「留空的 tab」用不用
    /// 上一次打开 / 切换的标签：只用同一次运行里的，避免串到上一次运行的页面。
    /// 空串 = 不分组（MCP 探索 / 冒烟这类直接调用）。
    /// </summary>
    public string RunScope { get; set; } = "";

    /// <summary>显式目标标签页（单元参数 <c>tab</c>）；空 = 让扩展按运行记住的标签 / 活动标签解析。</summary>
    public string Tab { get; set; } = "";

    public bool IsAlive
    {
        get
        {
            if (Volatile.Read(ref _closed) != 0 || Volatile.Read(ref _disposed) != 0) return false;
            try { return _pipe.IsConnected; }
            catch { return false; }
        }
    }

    public static BrowserBridge Connect(BrowserHostInfo host, int timeoutMs)
    {
        var pipe = new NamedPipeClientStream(
            ".", host.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);

        // -1 / 0 是步骤参数里的「一直等」，连接本身必须给一个有界上限；真正的无限等待由单元循环。
        int connectMs = timeoutMs <= 0 ? 5_000 : Math.Clamp(timeoutMs, 300, 15_000);
        try
        {
            pipe.Connect(connectMs);
        }
        catch (Exception ex)
        {
            pipe.Dispose();
            throw new BrowserException("precondition", "连不上浏览器桥：" + ex.Message, ex);
        }

        var bridge = new BrowserBridge(pipe, host);
        try
        {
            bridge.Call("auth", new JsonObject { ["token"] = host.Token },
                Math.Max(connectMs, 5_000), CancellationToken.None);
        }
        catch
        {
            bridge.Dispose();
            throw;
        }

        return bridge;
    }

    /// <summary>同步调用（动作单元在步骤线程上执行）。超时 / 取消 / 错误都转成明确异常。</summary>
    public JsonNode? Call(string method, JsonObject? parameters, int timeoutMs, CancellationToken token)
    {
        if (!IsAlive) throw new BrowserException("precondition", "浏览器桥已断开");

        // 站点白名单 / 输入方式每条命令都带：扩展的 service worker 被回收后不会丢设置。
        if (method is not ("auth" or "cancel"))
        {
            parameters ??= new JsonObject();
            parameters["allowedHosts"] = AppState.Browser.AllowedHosts;
            parameters["inputMode"] = AppState.Browser.InputMode;
            parameters["runScope"] = RunScope;
            // 单元声明的 tab 是默认值；显式传了 tab 的调用（直连 / 冒烟）不被盖掉。
            if (Tab.Length > 0 && !parameters.ContainsKey("tab"))
                parameters["tab"] = int.TryParse(Tab, out int tabId) ? tabId : Tab;
        }

        int waitMs = timeoutMs <= 0 ? 600_000 : Math.Clamp(timeoutMs, 1, 600_000);
        long id = Interlocked.Increment(ref _nextId);
        JsonObject request = BrowserFrames.Request(id, method, parameters);
        var completion = new TaskCompletionSource<JsonNode?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        try
        {
            Write(request, token, waitMs);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            Dispose();   // 写了一半的帧会污染管道，不能继续复用。
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (Exception ex)
        {
            _pending.TryRemove(id, out _);
            Dispose();
            throw new BrowserException("precondition", "浏览器桥写入失败：" + ex.Message, ex);
        }

        try
        {
            bool done;
            try
            {
                done = completion.Task.Wait(waitMs, token);
            }
            catch (OperationCanceledException)
            {
                TryCancel(id);
                throw;
            }

            if (!done)
            {
                TryCancel(id);
                throw new BrowserException("timeout", $"浏览器操作超时（{waitMs}ms）");
            }

            JsonNode? reply = completion.Task.Result;
            if (reply == null) throw new BrowserException("precondition", "浏览器桥没有返回结果");

            if (reply["ok"]?.GetValue<bool>() != true)
            {
                string code = reply["error"]?["code"]?.GetValue<string>() ?? "error";
                string message = reply["error"]?["message"]?.GetValue<string>() ?? "浏览器操作失败";
                throw new BrowserException(code, message);
            }

            return reply["result"];
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (AggregateException ex) when (ex.InnerException is BrowserException browser)
        {
            throw browser;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>尽力通知扩展停掉还在跑的命令（目前用于取消元素拾取）；失败不影响超时 / 停止。</summary>
    private void TryCancel(long commandId)
    {
        if (!IsAlive) return;
        try
        {
            long cancelId = Interlocked.Increment(ref _nextId);
            Write(BrowserFrames.Request(cancelId, "cancel",
                new JsonObject { ["id"] = commandId }), CancellationToken.None, 1_000);
        }
        catch
        {
            // 桥断 / 写阻塞：扩展终会自己超时。
        }
    }

    internal static string Text(JsonNode? node, string key) =>
        node?[key]?.GetValue<string>() ?? "";

    internal static double Number(JsonNode? node, string key) =>
        node?[key]?.GetValue<double>() ?? 0;

    private void Write(JsonNode node, CancellationToken token, int timeoutMs)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _cts.Token);
        timeout.CancelAfter(Math.Max(1_000, timeoutMs));
        CancellationToken effective = timeout.Token;
        _writeGate.Wait(effective);
        try
        {
            BrowserFrames.WriteAsync(_pipe, node, effective).GetAwaiter().GetResult();
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void ReadLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                JsonNode? frame = BrowserFrames.ReadAsync(_pipe, _cts.Token)
                    .GetAwaiter().GetResult();
                if (frame == null) break;

                try
                {
                    string? rawId = frame["id"]?.ToJsonString();
                    if (rawId != null && long.TryParse(rawId, out long id)
                        && _pending.TryRemove(id, out TaskCompletionSource<JsonNode?>? completion))
                    {
                        completion.TrySetResult(frame);
                    }
                }
                catch
                {
                    // 畸形帧（id 不是数字等）只丢这一帧，别把整个会话拆掉。
                }
            }
        }
        catch
        {
            // 断开 / 取消：下面统一收尾。
        }

        Volatile.Write(ref _closed, 1);
        foreach (KeyValuePair<long, TaskCompletionSource<JsonNode?>> pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out TaskCompletionSource<JsonNode?>? completion))
                completion.TrySetException(new BrowserException("precondition", "浏览器桥已断开"));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        Volatile.Write(ref _closed, 1);
        try { _cts.Cancel(); } catch { /* 已释放 */ }
        try { _pipe.Dispose(); } catch { /* 已断开 */ }

        foreach (KeyValuePair<long, TaskCompletionSource<JsonNode?>> pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out TaskCompletionSource<JsonNode?>? completion))
                completion.TrySetException(new BrowserException("precondition", "浏览器桥已关闭"));
        }

        _cts.Dispose();
        _writeGate.Dispose();
    }
}
