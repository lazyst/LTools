using System.Diagnostics;
using System.IO;
using System.Text;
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
        ScriptMessage response = _connection.RequestState("state.get", key, null);
        value = response.value ?? Value.Empty;
        return response.found == true;
    }

    public void SetState(string key, Value value) =>
        _connection.RequestState("state.set", key, value);

    public bool RemoveState(string key) =>
        _connection.RequestState("state.remove", key, null).found == true;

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

/// <summary>宿主主循环：一次会话跑一个脚本或一个命令，然后退出。</summary>
internal sealed class HostRunner
{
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

        while (_connection.TryTake(out ScriptMessage message))
        {
            switch (message.kind)
            {
                case "run":
                    RunScript(message);
                    return 0;
                case "exec":
                    RunProcess(message);
                    return 0;
                case "shutdown":
                    return 0;
            }
        }

        return 0;
    }

    private void RunScript(ScriptMessage message)
    {
        string runId = string.IsNullOrWhiteSpace(message.runId)
            ? Guid.NewGuid().ToString("N")
            : message.runId;
        string tempDir = Path.Combine(Path.GetTempPath(), "LTools", "script", runId);
        Directory.CreateDirectory(tempDir);

        var store = new DictionaryVariableStore(message.vars);
        try
        {
            var services = new HostScriptServices(
                _connection,
                message.dataRoot ?? Path.GetTempPath(),
                message.filesDir,
                tempDir);

            CSharpRunResult result = ScriptExecutor.Execute(new ScriptExecution
            {
                Code = message.code ?? "",
                References = message.references ?? (IReadOnlyList<string>)Array.Empty<string>(),
                BaseDirectory = message.baseDir,
                Apartment = ScriptApartments.Parse(message.apartment),
                TimeoutMs = message.timeoutMs ?? 60_000,
                Variables = store,
                Services = services,
                Token = _connection.Cancelled,
            });

            SendResult(result, store);
        }
        catch (Exception ex)
        {
            _connection.Send(new ScriptMessage
            {
                kind = "result",
                error = ex.Message,
                errorKind = ActionErrors.KeyOf(ActionErrors.KindOf(ex)),
                finalVars = store.Snapshot(),
                printed = new List<string>(),
            });
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    private void SendResult(CSharpRunResult result, DictionaryVariableStore store)
    {
        _connection.Send(new ScriptMessage
        {
            kind = "result",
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

    private void RunProcess(ScriptMessage message)
    {
        string stdout = "";
        string stderr = "";
        int exitCode = -1;
        bool timedOut = false;
        bool cancelled = false;
        string? error = null;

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
                if (_connection.Cancelled.IsCancellationRequested)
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

        _connection.Send(new ScriptMessage
        {
            kind = "process-result",
            stdout = stdout,
            stderr = stderr,
            exitCode = exitCode,
            timedOut = timedOut,
            cancelled = cancelled,
            error = error,
        });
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
