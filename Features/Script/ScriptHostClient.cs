using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Script;

/// <summary>普通权限子进程的执行结果（script.dotnet 用）。</summary>
internal sealed class ProcessRunResult
{
    public string Stdout { get; init; } = "";

    public string Stderr { get; init; } = "";

    public int ExitCode { get; init; }

    public bool TimedOut { get; init; }

    public bool Cancelled { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// 一次普通权限脚本宿主的会话：命名管道 + 令牌 + Job Object。
/// </summary>
/// <remarks>
/// <para>
/// 宿主是 asInvoker，经 <see cref="ShellToken"/> 以 Explorer 令牌启动；父进程是管理员，
/// 所以脚本看到的不是提权令牌。连接使用 <see cref="PipeOptions.CurrentUserOnly"/>，
/// 再加一次随机 token 握手。
/// </para>
/// <para>
/// 复用的会话按 <c>requestId</c> 配对多次 run / exec 与结果；超时 / 取消先发 <c>cancel</c>，
/// 等 2 秒；不退就杀整棵进程树，并标记该会话不可复用。宿主进程同时挂在 Job Object 上，
/// LTools 自己退出时也不会留下孤儿脚本。
/// </para>
/// </remarks>
internal sealed class ScriptHostClient : IDisposable
{
    private const int HelloTimeoutMs = 30_000;
    private const int KillGraceMs = 2_000;

    private sealed class PendingRequest
    {
        public required int Id { get; init; }

        public required string ExpectedKind { get; init; }

        public required IScriptServices? Services { get; init; }

        public TaskCompletionSource<ScriptMessage> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly object _writeGate = new();
    private readonly object _requestGate = new();
    private readonly CancellationTokenSource _session = new();
    private readonly TaskCompletionSource<ScriptMessage> _hello =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Process? _process;
    private readonly JobObject? _job;
    private readonly IScriptServices? _defaultServices;
    private PendingRequest? _pending;
    private int _nextRequest;
    private int _runCount;
    private bool _broken;
    private bool _disposed;

    private ScriptHostClient(
        NamedPipeClientStream pipe, Process? process, JobObject? job, IScriptServices? services)
    {
        _pipe = pipe;
        _process = process;
        _job = job;
        _defaultServices = services;
        _reader = new StreamReader(pipe, new System.Text.UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false), 4096, leaveOpen: true);
    }

    public int ProcessId
    {
        get
        {
            try { return _process?.Id ?? 0; }
            catch { return 0; }
        }
    }

    /// <summary>通过本会话发出的 run / exec 次数（诊断 / 复用日志用）。</summary>
    public int RunCount => Volatile.Read(ref _runCount);

    /// <summary>会话仍可发下一条请求：未关闭、未断开、宿主进程仍在。</summary>
    public bool IsUsable
    {
        get
        {
            lock (_requestGate)
                if (_disposed || _broken) return false;
            try
            {
                return _process == null || !_process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    private void BeginReading() => _ = Task.Run(ReadLoop);

    public static ScriptHostClient Start(
        string token, IScriptServices? services, CancellationToken cancellation, bool deElevate = true)
    {
        // 启动前就按了停止：不要再拉起一个宿主进程。
        if (cancellation.IsCancellationRequested)
            throw new ActionAbortedException("已停止", userCancelled: true);

        string hostPath = ResolveHostPath();
        if (!File.Exists(hostPath))
            throw ActionErrors.Precondition(
                $"找不到普通权限脚本宿主：{hostPath}（它必须和 LTools.exe 同目录）");
        string hostDir = Path.GetDirectoryName(hostPath) ?? AppPaths.AppDirectory;

        string pipeName = "LToolsScript." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeClientStream(
            ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        Process? process;
        JobObject? job = null;
        if (deElevate)
        {
            string arguments =
                $"--pipe {ShellToken.Quote(pipeName)} --token {ShellToken.Quote(token)} "
                + $"--parent {Environment.ProcessId}";

            if (!ShellToken.Start(hostPath, arguments, hostDir, out ShellProcess started))
            {
                pipe.Dispose();
                throw ActionErrors.Precondition(
                    "无法以普通权限启动脚本宿主：找不到非提权的 Explorer，或被系统策略拦下");
            }

            job = JobObject.TryCreateAndAssign(started.ProcessHandle);
            ShellToken.Close(started);

            try
            {
                process = Process.GetProcessById(started.Pid);
            }
            catch (ArgumentException)
            {
                process = null;
            }
        }
        else
        {
            // 自测 / 冒烟用：直接启动，继承当前令牌，只验证协议本身。
            var start = new ProcessStartInfo(hostPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = hostDir,
            };
            start.ArgumentList.Add("--pipe");
            start.ArgumentList.Add(pipeName);
            start.ArgumentList.Add("--token");
            start.ArgumentList.Add(token);
            start.ArgumentList.Add("--parent");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            process = Process.Start(start);
            if (process == null)
            {
                pipe.Dispose();
                throw ActionErrors.Precondition("启动脚本宿主失败");
            }

            try
            {
                job = JobObject.TryCreateAndAssign(process.Handle);
            }
            catch
            {
                // 拿不到句柄就算了，后面仍有 Kill 兜底。
            }
        }

        var client = new ScriptHostClient(pipe, process, job, services);
        try
        {
            try
            {
                // 用异步版本：启动阶段按停止不用等满 30 秒。
                pipe.ConnectAsync(HelloTimeoutMs, cancellation).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                string detail = client.ProcessDetail();
                client.Dispose();
                throw ActionErrors.Precondition("脚本宿主没有在 30 秒内连上来" + detail);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                client.Dispose();
                throw new ActionAbortedException("已停止", userCancelled: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // 管道没建起来（宿主启动失败 / 本地安全策略拦下）：给一句可读的前置条件错误。
                string detail = client.ProcessDetail();
                client.Dispose();
                throw ActionErrors.Precondition($"连接脚本宿主失败：{ex.Message}{detail}");
            }

            client.BeginReading();
            ScriptMessage hello = client.WaitHello(token, cancellation);
            if (hello.elevated == true)
            {
                AppLog.Warn("Script", "脚本宿主报告自己是提权令牌：普通权限模式没有生效");
            }

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public CSharpRunResult RunScript(
        string code, IReadOnlyList<string> references, string? baseDirectory, string? filesDir,
        ScriptApartment apartment, int timeoutMs, VariableScope scope, CancellationToken token,
        IScriptServices? services = null)
    {
        Dictionary<string, Value> initial = scope.Flatten();
        string runId = Guid.NewGuid().ToString("N");
        PendingRequest pending = BeginPending("result", services);
        Interlocked.Increment(ref _runCount);

        try
        {
            Send(new ScriptMessage
            {
                kind = "run",
                requestId = pending.Id,
                code = code,
                references = references.ToList(),
                baseDir = baseDirectory,
                filesDir = filesDir,
                apartment = apartment.ToString(),
                timeoutMs = timeoutMs,
                vars = initial,
                dataRoot = AppPaths.DataRoot,
                runId = runId,
            });

            ScriptMessage? message = Wait(pending, timeoutMs, token);
            if (message == null)
            {
                return token.IsCancellationRequested
                    ? new CSharpRunResult { Cancelled = true, Error = "已停止" }
                    : TimedOut(timeoutMs);
            }

            IReadOnlyList<VariableChange> changes = ApplyVariables(scope, initial, message.finalVars);
            return new CSharpRunResult
            {
                Value = message.value ?? Value.Empty,
                Printed = message.printed ?? (IReadOnlyList<string>)Array.Empty<string>(),
                Error = message.error,
                Kind = ActionErrors.ParseKey(message.errorKind),
                Apartment = message.apartment ?? "",
                TimedOut = message.timedOut == true,
                Cancelled = message.cancelled == true,
                Reusable = message.reusable != false,
                VariableChanges = changes,
            };
        }
        finally
        {
            FinishPending(pending);
        }
    }

    public ProcessRunResult RunProcess(
        string exe, IReadOnlyList<string> args, string? workDirectory, int timeoutMs,
        CancellationToken token)
    {
        PendingRequest pending = BeginPending("process-result", null);
        Interlocked.Increment(ref _runCount);
        try
        {
            Send(new ScriptMessage
            {
                kind = "exec",
                requestId = pending.Id,
                exe = exe,
                args = args.ToList(),
                workDir = workDirectory,
                timeoutMs = timeoutMs,
            });

            ScriptMessage? message = Wait(pending, timeoutMs, token);
            if (message == null)
            {
                return token.IsCancellationRequested
                    ? new ProcessRunResult { Cancelled = true, Error = "已停止" }
                    : new ProcessRunResult
                    {
                        TimedOut = true,
                        Error = $"命令执行超时（{timeoutMs} 毫秒）",
                    };
            }

            if (message.reusable == false) MarkBroken();
            return new ProcessRunResult
            {
                Stdout = message.stdout ?? "",
                Stderr = message.stderr ?? "",
                ExitCode = message.exitCode ?? -1,
                TimedOut = message.timedOut == true,
                Cancelled = message.cancelled == true,
                Error = message.error,
            };
        }
        finally
        {
            FinishPending(pending);
        }
    }

    private PendingRequest BeginPending(string expectedKind, IScriptServices? services)
    {
        lock (_requestGate)
        {
            if (_disposed || _broken)
                throw ActionErrors.Precondition("脚本宿主连接已断开");
            if (_pending != null)
                throw ActionErrors.Precondition("脚本宿主同一时间只能处理一个请求");
            var pending = new PendingRequest
            {
                Id = Interlocked.Increment(ref _nextRequest),
                ExpectedKind = expectedKind,
                Services = services ?? _defaultServices,
            };
            _pending = pending;
            return pending;
        }
    }

    private void FinishPending(PendingRequest pending)
    {
        lock (_requestGate)
        {
            if (ReferenceEquals(_pending, pending)) _pending = null;
        }
    }

    private PendingRequest? CurrentPending()
    {
        lock (_requestGate) return _pending;
    }

    private IScriptServices? CurrentServices() => CurrentPending()?.Services ?? _defaultServices;

    private static string ResolveHostPath()
    {
        string? assemblyDir = Path.GetDirectoryName(typeof(CSharpRunner).Assembly.Location);
        foreach (string? dir in new[] { AppPaths.AppDirectory, assemblyDir, AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string candidate = Path.Combine(dir, "LTools.ScriptHost.exe");
            if (File.Exists(candidate)) return candidate;
        }

        return Path.Combine(AppPaths.AppDirectory, "LTools.ScriptHost.exe");
    }

    private static IReadOnlyList<VariableChange> ApplyVariables(
        VariableScope scope, IReadOnlyDictionary<string, Value> initial,
        IReadOnlyDictionary<string, Value>? final)
    {
        if (final == null) return Array.Empty<VariableChange>();
        var changes = new List<VariableChange>();
        foreach (KeyValuePair<string, Value> pair in final)
        {
            initial.TryGetValue(pair.Key, out Value? before);
            if (before != null && ScriptValues.ValueEquals(before, pair.Value)) continue;
            changes.Add(new VariableChange(pair.Key, before ?? Value.Empty, pair.Value));
            scope.Set(pair.Key, pair.Value);
        }

        return changes;
    }

    private string ProcessDetail()
    {
        string detail = "";
        try
        {
            if (_process != null && _process.HasExited)
                detail = $"（宿主已退出，代码 {_process.ExitCode}）";
        }
        catch
        {
            // 进程对象拿不到状态：不加细节。
        }

        try
        {
            string log = Path.Combine(Path.GetTempPath(), "LTools", "script-host-error.log");
            var info = new FileInfo(log);
            if (info.Exists && (DateTime.UtcNow - info.LastWriteTimeUtc).TotalMinutes < 2)
            {
                string first = File.ReadAllText(log).Split('\n').FirstOrDefault()?.Trim() ?? "";
                if (first.Length > 0) detail += "；宿主错误：" + first;
            }
        }
        catch
        {
            // 日志读不出来就算了。
        }

        return detail;
    }

    private ScriptMessage WaitHello(string token, CancellationToken cancellation)
    {
        ScriptMessage hello;
        try
        {
            if (!_hello.Task.Wait(HelloTimeoutMs, cancellation))
                throw ActionErrors.Precondition("脚本宿主握手超时");
            hello = _hello.Task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (AggregateException ex)
        {
            throw ActionErrors.Precondition($"脚本宿主握手失败：{ex.GetBaseException().Message}");
        }

        if (!string.Equals(hello.token, token, StringComparison.Ordinal))
        {
            throw ActionErrors.Precondition("脚本宿主交上来的令牌对不上，已拒绝这次会话");
        }

        ScriptProtocol.ValidateHello(hello);
        return hello;
    }

    private ScriptMessage? Wait(PendingRequest pending, int timeoutMs, CancellationToken token)
    {
        int wait = timeoutMs > 0 ? timeoutMs + 5_000 : Timeout.Infinite;
        try
        {
            if (!pending.Result.Task.Wait(wait, token))
            {
                Abort(pending.Id);
                return null;
            }

            return pending.Result.Task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            Abort(pending.Id);
            return null;
        }
        catch (AggregateException ex)
        {
            MarkBroken();
            throw ActionErrors.Precondition($"脚本宿主失败：{ex.GetBaseException().Message}");
        }
    }

    private CSharpRunResult TimedOut(int timeoutMs)
    {
        return new CSharpRunResult
        {
            TimedOut = true,
            Reusable = false,
            Error = $"脚本执行超时（{timeoutMs} 毫秒），已结束普通权限宿主",
        };
    }

    /// <summary>先发 cancel 等最多 2 秒；无论是否退出都杀整棵进程树并丢弃本会话。</summary>
    private void Abort(int requestId)
    {
        Send(new ScriptMessage { kind = "cancel", requestId = requestId });
        long deadline = Environment.TickCount64 + KillGraceMs;
        while (Environment.TickCount64 < deadline)
        {
            PendingRequest? pending = CurrentPending();
            if (pending == null || pending.Result.Task.IsCompleted) break;
            Thread.Sleep(50);
        }

        KillHost();
        MarkBroken();
    }

    private void MarkBroken()
    {
        lock (_requestGate) _broken = true;
    }

    private void KillHost()
    {
        try
        {
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 已经退出 / 没有权限（Job Object 关闭时会再兜一次）。
        }
    }

    private void Send(ScriptMessage message)
    {
        try
        {
            ScriptProtocol.Write(_writer, _writeGate, message);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            MarkBroken();
            PendingRequest? pending = CurrentPending();
            pending?.Result.TrySetException(new ActionException($"脚本宿主连接已断开：{ex.Message}"));
        }
    }

    private void ReadLoop()
    {
        try
        {
            while (!_session.IsCancellationRequested)
            {
                ScriptMessage? message;
                try
                {
                    message = ScriptProtocol.Read(_reader);
                }
                catch (System.Text.Json.JsonException ex)
                {
                    AppLog.Warn("Script", $"脚本宿主发来的消息不是合法 JSON：{ex.Message}");
                    break;
                }

                if (message == null) break;

                try
                {
                    Handle(message);
                }
                catch (Exception ex)
                {
                    // 单条消息处理失败不能把整条会话带走：等待方要收到明确的失败，而不是干等到超时。
                    AppLog.Warn("Script", $"处理脚本宿主消息失败（{message.kind}）：{ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // 管道关闭：下面统一给等待方一个明确的失败。
        }
        finally
        {
            MarkBroken();
            _hello.TrySetException(new ActionException("脚本宿主没有发握手就退出了"));
            PendingRequest? pending = CurrentPending();
            pending?.Result.TrySetException(new ActionException("脚本宿主意外退出"));
        }
    }

    private void Handle(ScriptMessage message)
    {
        switch (message.kind)
        {
            case "hello":
                _hello.TrySetResult(message);
                break;

            case "log":
                CurrentServices()?.Log(message.level ?? "info", message.message ?? "");
                break;

            case "stateStore.get":
                AnswerState(message, () =>
                {
                    Value stateValue = Value.Empty;
                    IScriptServices? services = CurrentServices();
                    bool found = services != null && services.TryGetState(message.key ?? "", out stateValue);
                    return (found, stateValue);
                });
                break;

            case "stateStore.set":
                // 写失败也要回 state.result（带 error），否则脚本会一直等到它的 15 秒超时。
                AnswerState(message, () =>
                {
                    CurrentServices()?.SetState(message.key ?? "", message.value ?? Value.Empty);
                    return (true, Value.Empty);
                });
                break;

            case "stateStore.remove":
                AnswerState(message, () =>
                {
                    IScriptServices? services = CurrentServices();
                    return (services?.RemoveState(message.key ?? "") == true, Value.Empty);
                });
                break;

            case "result":
            case "process-result":
            {
                PendingRequest? pending = CurrentPending();
                if (pending != null && pending.Id == message.requestId
                    && string.Equals(pending.ExpectedKind, message.kind, StringComparison.Ordinal))
                    pending.Result.TrySetResult(message);
                else
                    AppLog.Warn("Script",
                        $"脚本宿主结果无法配对（kind={message.kind} requestId={message.requestId}）");
                break;
            }
        }
    }

    private void AnswerState(ScriptMessage request, Func<(bool Found, Value Value)> answer)
    {
        try
        {
            (bool found, Value value) = answer();
            Send(new ScriptMessage
            {
                kind = "state.result",
                requestId = request.requestId,
                found = found,
                value = value,
            });
        }
        catch (Exception ex)
        {
            Send(new ScriptMessage
            {
                kind = "state.result",
                requestId = request.requestId,
                found = false,
                error = ex.Message,
            });
        }
    }

    public void Dispose()
    {
        PendingRequest? pending;
        lock (_requestGate)
        {
            if (_disposed) return;
            _disposed = true;
            _broken = true;
            pending = _pending;
        }

        Send(new ScriptMessage { kind = "shutdown" });
        _session.Cancel();
        pending?.Result.TrySetException(new ActionException("脚本宿主已关闭"));
        KillHost();
        _job?.Dispose();

        try { _pipe.Dispose(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _writer.Dispose(); } catch { }
        _process?.Dispose();
        _session.Dispose();
    }
}
