using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.ScriptHost;

/// <summary>与父进程的 JSON 行连接：发送消息、接收控制指令、配对状态请求。</summary>
internal sealed class HostConnection : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly object _writeGate = new();
    private readonly Dictionary<int, TaskCompletionSource<ScriptMessage>> _pending = new();
    private readonly BlockingCollection<ScriptMessage> _control = new();
    private readonly object _requestGate = new();
    private readonly Thread _readerThread;
    private CancellationTokenSource? _activeRequest;
    private int _activeRequestId;
    private int _earlyCancelId;
    private int _nextRequest;

    public HostConnection(string pipeName)
    {
        _pipe = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _pipe.WaitForConnection();
        _reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(_pipe, new UTF8Encoding(false), 4096, leaveOpen: true);
        _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "ScriptHost reader" };
        _readerThread.Start();
    }

    public void Send(ScriptMessage message) => ScriptProtocol.Write(_writer, _writeGate, message);

    /// <summary>每轮 run / exec 独立的取消令牌；父进程的 cancel 只影响当前请求。</summary>
    public CancellationToken BeginRequest(int requestId)
    {
        var cts = new CancellationTokenSource();
        lock (_requestGate)
        {
            _activeRequest?.Dispose();
            _activeRequest = cts;
            _activeRequestId = requestId;
            if (_earlyCancelId != 0 && _earlyCancelId == requestId)
            {
                _earlyCancelId = 0;
                cts.Cancel();
            }
        }

        return cts.Token;
    }

    public void EndRequest()
    {
        lock (_requestGate)
        {
            _activeRequest?.Dispose();
            _activeRequest = null;
            _activeRequestId = 0;
        }
    }

    private void CancelRequest(int? requestId)
    {
        lock (_requestGate)
        {
            if (_activeRequest == null)
            {
                if (requestId is int early) _earlyCancelId = early;
                return;
            }

            if (requestId is int id && id != _activeRequestId) return;
            try { _activeRequest.Cancel(); }
            catch (ObjectDisposedException)
            {
                // 请求刚好结束。
            }
        }
    }

    /// <summary>空闲时按超时等待下一条控制消息；false = 超时 / 连接关闭，宿主退出。</summary>
    public bool TryTake(out ScriptMessage message, int timeoutMs) =>
        _control.TryTake(out message!, timeoutMs);

    /// <summary>向父进程要状态；脚本线程会在这里等，读线程负责收 <c>state.result</c>。</summary>
    public ScriptMessage RequestState(string kind, string key, Value? value)
    {
        int id = Interlocked.Increment(ref _nextRequest);
        var completion = new TaskCompletionSource<ScriptMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending[id] = completion;

        try
        {
            Send(new ScriptMessage { kind = kind, requestId = id, key = key, value = value });
            if (!completion.Task.Wait(TimeSpan.FromSeconds(15)))
                throw new ActionException("脚本宿主等待状态响应超时");
            ScriptMessage response = completion.Task.GetAwaiter().GetResult();
            if (!string.IsNullOrEmpty(response.error))
                throw new ActionException(response.error);
            return response;
        }
        catch (AggregateException ex)
        {
            // 连接断开时 TCS 带着可读错误；别把 AggregateException 的通用文案抛给脚本。
            throw new ActionException(ex.GetBaseException().Message, ex.GetBaseException());
        }
        finally
        {
            lock (_pending) _pending.Remove(id);
        }
    }

    private void ReadLoop()
    {
        try
        {
            while (true)
            {
                ScriptMessage? message = ScriptProtocol.Read(_reader);
                if (message == null) break;

                switch (message.kind)
                {
                    case "state.result":
                        if (message.requestId is int id)
                        {
                            TaskCompletionSource<ScriptMessage>? completion;
                            lock (_pending) _pending.TryGetValue(id, out completion);
                            completion?.TrySetResult(message);
                        }

                        break;

                    case "cancel":
                        CancelRequest(message.requestId);
                        break;

                    case "shutdown":
                        CancelRequest(null);
                        _control.Add(message);
                        break;

                    default:
                        _control.Add(message);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            // 父进程关掉管道 / 发了坏消息：脚本会在下一次检查 / 状态请求时报错。
        }
        finally
        {
            CancelRequest(null);
            _control.CompleteAdding();
            lock (_pending)
            {
                foreach (TaskCompletionSource<ScriptMessage> pending in _pending.Values)
                    pending.TrySetException(new ActionException("父进程连接已断开"));
                _pending.Clear();
            }
        }
    }

    public void Dispose()
    {
        lock (_requestGate)
        {
            try { _activeRequest?.Cancel(); } catch (ObjectDisposedException) { }
            _activeRequest?.Dispose();
            _activeRequest = null;
        }

        try { _pipe.Dispose(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _writer.Dispose(); } catch { }
    }
}
