using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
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

    public bool IsAlive => Volatile.Read(ref _closed) == 0 && _pipe.IsConnected;

    public static BrowserBridge Connect(BrowserHostInfo host, int timeoutMs)
    {
        var pipe = new NamedPipeClientStream(
            ".", host.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);

        try
        {
            pipe.Connect(Math.Clamp(timeoutMs, 300, 15_000));
        }
        catch (Exception ex)
        {
            pipe.Dispose();
            throw new BrowserException("precondition", "连不上浏览器桥：" + ex.Message, ex);
        }

        var bridge = new BrowserBridge(pipe, host);
        try
        {
            bridge.Call("auth", new JsonObject { ["token"] = host.Token }, timeoutMs,
                CancellationToken.None);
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

        long id = Interlocked.Increment(ref _nextId);
        JsonObject request = BrowserFrames.Request(id, method, parameters);
        var completion = new TaskCompletionSource<JsonNode?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        try
        {
            Write(request);
        }
        catch (Exception ex)
        {
            _pending.TryRemove(id, out _);
            throw new BrowserException("precondition", "浏览器桥写入失败：" + ex.Message, ex);
        }

        try
        {
            bool done = completion.Task.Wait(Math.Clamp(timeoutMs, 1, 600_000), token);
            if (!done)
                throw new BrowserException("timeout", $"浏览器操作超时（{timeoutMs}ms）");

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

    internal static string Text(JsonNode? node, string key) =>
        node?[key]?.GetValue<string>() ?? "";

    internal static double Number(JsonNode? node, string key) =>
        node?[key]?.GetValue<double>() ?? 0;

    private void Write(JsonNode node)
    {
        _writeGate.Wait();
        try
        {
            BrowserFrames.WriteAsync(_pipe, node, _cts.Token).GetAwaiter().GetResult();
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

                string? rawId = frame["id"]?.ToJsonString();
                if (rawId != null && long.TryParse(rawId, out long id)
                    && _pending.TryRemove(id, out TaskCompletionSource<JsonNode?>? completion))
                {
                    completion.TrySetResult(frame);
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
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;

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
