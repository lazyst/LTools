using System.Diagnostics;
using System.IO;
using System.Text;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Script;

namespace LTools.ScriptHost;

/// <summary>脚本变量表：宿主侧就是一份普通字典，收 / 发都走 JSON。</summary>
internal sealed class DictionaryVariableStore : IScriptVariableStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Value> _values;

    public DictionaryVariableStore(IReadOnlyDictionary<string, Value>? values)
    {
        _values = values == null
            ? new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, Value>(values, StringComparer.OrdinalIgnoreCase);
    }

    public bool TryGet(string name, out Value value)
    {
        lock (_gate) return _values.TryGetValue((name ?? "").Trim(), out value!);
    }

    public void Set(string name, Value value)
    {
        lock (_gate) _values[(name ?? "").Trim()] = value;
    }

    /// <summary>快照；脚本超时后后台任务可能还在写，不能直接遍历同一份字典。</summary>
    public Dictionary<string, Value> Snapshot()
    {
        lock (_gate) return new Dictionary<string, Value>(_values, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>脚本在宿主里能用到的能力：状态 / 日志走管道，子动作明确不支持。</summary>
internal sealed class HostScriptServices : IScriptServices
{
    private readonly HostConnection _connection;
    private readonly string? _filesPath;

    public HostScriptServices(
        HostConnection connection, string dataRoot, string? filesDir, string tempDir)
    {
        _connection = connection;
        DataRoot = dataRoot;
        _filesPath = filesDir;
        TempDir = tempDir;
    }

    public string DataRoot { get; }

    /// <summary>父进程给的可能是候选路径：只有目录真的存在才当资源根（与进程内口径一致）。</summary>
    public string? FilesDir =>
        _filesPath != null && Directory.Exists(_filesPath) ? _filesPath : null;

    public string? FilesPath => _filesPath;

    /// <summary>脚本要写 <c>files/data</c> 时按需建出动作目录；建不出来返回 null（调用方退回临时目录）。</summary>
    public string? EnsureFilesDir()
    {
        if (FilesDir is { Length: > 0 } existing) return existing;
        if (string.IsNullOrEmpty(_filesPath)) return null;

        try
        {
            Directory.CreateDirectory(_filesPath);
            return _filesPath;
        }
        catch
        {
            return null;
        }
    }

    public string TempDir { get; }

    public bool TryGetState(string key, out Value value)
    {
        ScriptMessage response = _connection.RequestState("stateStore.get", key, null);
        value = response.value ?? Value.Empty;
        return response.found == true;
    }

    public void SetState(string key, Value value) =>
        _connection.RequestState("stateStore.set", key, value);

    public bool RemoveState(string key) =>
        _connection.RequestState("stateStore.remove", key, null).found == true;

    public void Log(string level, string message) =>
        _connection.Send(new ScriptMessage
        {
            kind = "log",
            level = level ?? "info",
            message = message ?? "",
        });

    public IReadOnlyDictionary<string, Value> Call(
        string subActionId, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition(
            "普通权限模式不支持 lt.Actions.CallSub：改成「继承 LTools」权限，或用动作步骤编排子动作");

    public IReadOnlyDictionary<string, Value> CallSub(
        string reference, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition(
            "普通权限模式不支持 lt.Actions.CallSub：改成「继承 LTools」权限，或用动作步骤编排子动作");

    public IReadOnlyDictionary<string, Value> RunUnit(
        string key, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition(
            "普通权限模式不支持 lt.Actions.RunStep：改成「继承 LTools」权限，或用动作步骤直接放单元");
}

/// <summary>宿主主循环：同一连接连续处理 run / exec；空闲超时或 shutdown 后退出。</summary>
internal sealed class HostRunner
{
    /// <summary>最后一次运行结束后空闲 45 秒无新请求，宿主自行退出并归还全部内存。</summary>
    public const int IdleTimeoutMs = 45_000;

    private readonly HostConnection _connection;
    private readonly string _token;

    public HostRunner(HostConnection connection, string token)
    {
        _connection = connection;
        _token = token;
    }

    public int Run()
    {
        _connection.Send(new ScriptMessage
        {
            kind = "hello",
            token = _token,
            pid = Environment.ProcessId,
            elevated = IsElevated(),
            protocol = ScriptProtocol.Name,
            protocolVersion = ScriptProtocol.Version,
            version = typeof(HostRunner).Assembly.GetName().Version?.ToString(),
        });

        while (true)
        {
            if (!_connection.TryTake(out ScriptMessage message, IdleTimeoutMs)) return 0;

            switch (message.kind)
            {
                case "run":
                    if (!RunScript(message)) return 0;
                    break;
                case "exec":
                    if (!RunProcess(message)) return 0;
                    break;
                case "shutdown":
                    return 0;
            }
        }
    }

    private bool RunScript(ScriptMessage message)
    {
        string runId = string.IsNullOrWhiteSpace(message.runId)
            ? Guid.NewGuid().ToString("N")
            : message.runId;
        string tempDir = Path.Combine(Path.GetTempPath(), "LTools", "script", runId);
        Directory.CreateDirectory(tempDir);

        int requestId = message.requestId ?? 0;
        CancellationToken token = _connection.BeginRequest(requestId);
        var store = new DictionaryVariableStore(message.vars);
        CSharpRunResult result;
        try
        {
            var services = new HostScriptServices(
                _connection,
                message.dataRoot ?? Path.GetTempPath(),
                message.filesDir,
                tempDir);

            result = ScriptExecutor.Execute(new ScriptExecution
            {
                Code = message.code ?? "",
                References = message.references ?? (IReadOnlyList<string>)Array.Empty<string>(),
                BaseDirectory = message.baseDir,
                Apartment = ScriptApartments.Parse(message.apartment),
                TimeoutMs = message.timeoutMs ?? 60_000,
                Variables = store,
                Services = services,
                Token = token,
            });
        }
        catch (Exception ex)
        {
            result = new CSharpRunResult
            {
                Error = ex.Message,
                Kind = ActionErrors.KindOf(ex),
                Reusable = false,
            };
        }
        finally
        {
            _connection.EndRequest();
            TryDelete(tempDir);
        }

        bool reusable = result.Error == null
                        && !result.TimedOut
                        && !result.Cancelled
                        && result.Reusable
                        && !HasWpfApplication();
        SendResult(result, store, requestId, reusable);
        if (!reusable) return false;

        CleanupAfterRun();
        return true;
    }

    private void SendResult(
        CSharpRunResult result, DictionaryVariableStore store, int requestId, bool reusable)
    {
        _connection.Send(new ScriptMessage
        {
            kind = "result",
            requestId = requestId,
            reusable = reusable,
            value = result.Value,
            finalVars = store.Snapshot(),
            printed = result.Printed.ToList(),
            error = result.Error,
            errorKind = ActionErrors.KeyOf(result.Kind),
            apartment = result.Apartment,
            timedOut = result.TimedOut,
            cancelled = result.Cancelled,
        });
    }

    /// <summary>
    /// 运行结束后的宿主内清理：STA 线程已关闭窗口并退出，静态字段已清零，临时目录已删除；
    /// 这里再做一次 GC×2 + 归还工作集页，避免任务管理器长期显示峰值。
    /// </summary>
    private static void CleanupAfterRun() => MemoryTrim.AfterWork();

    /// <summary>脚本创建过 WPF Application 后同进程不能再建第二个，这种实例不可复用。</summary>
    private static bool HasWpfApplication()
    {
        try
        {
            return System.Windows.Application.Current != null;
        }
        catch
        {
            return true;
        }
    }

    private bool RunProcess(ScriptMessage message)
    {
        string stdout = "";
        string stderr = "";
        int exitCode = -1;
        bool timedOut = false;
        bool cancelled = false;
        string? error = null;

        int requestId = message.requestId ?? 0;
        CancellationToken token = _connection.BeginRequest(requestId);
        try
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = message.exe ?? "",
                    WorkingDirectory = message.workDir ?? "",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                foreach (string arg in message.args ?? new List<string>()) start.ArgumentList.Add(arg);

                using var process = Process.Start(start)
                    ?? throw new ActionException($"启动失败：{start.FileName}");

                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();

                int timeoutMs = message.timeoutMs ?? 0;
                var clock = Stopwatch.StartNew();
                while (!process.WaitForExit(100))
                {
                    if (token.IsCancellationRequested)
                    {
                        cancelled = true;
                        Kill(process);
                        break;
                    }

                    if (timeoutMs > 0 && clock.ElapsedMilliseconds >= timeoutMs)
                    {
                        timedOut = true;
                        Kill(process);
                        break;
                    }
                }

                process.WaitForExit();
                stdout = Cap(stdoutTask.GetAwaiter().GetResult());
                stderr = Cap(stderrTask.GetAwaiter().GetResult());
                exitCode = process.ExitCode;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
        finally
        {
            _connection.EndRequest();
        }

        bool reusable = error == null && !timedOut && !cancelled;
        _connection.Send(new ScriptMessage
        {
            kind = "process-result",
            requestId = requestId,
            reusable = reusable,
            stdout = stdout,
            stderr = stderr,
            exitCode = exitCode,
            timedOut = timedOut,
            cancelled = cancelled,
            error = error,
        });
        return reusable;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 已经退出。
        }
    }

    private static string Cap(string text) =>
        text.Length <= 200_000 ? text : text[..200_000] + "\n…（输出过长，已截断）";

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 文件还占着：交给父进程的旧目录清理。
        }
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
