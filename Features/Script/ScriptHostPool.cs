using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>
/// 普通权限脚本宿主的复用池：只给 <c>normal + ui</c> 的 C# 脚本使用。
/// </summary>
/// <remarks>
/// <para>
/// 每实例同一时间只跑一个脚本；忙时按需再起实例，最多 <see cref="DefaultMaxInstances"/> 个，
/// 超出排队等待。空闲实例保持连接，等宿主自己 45 秒无任务退出；父进程不预热。
/// </para>
/// <para>
/// 成功运行把实例放回池；脚本报错 / 编译失败 / 超时 / 取消 / 连接断开都丢弃并杀整棵进程树。
/// </para>
/// </remarks>
internal sealed class ScriptHostPool
{
    public const int DefaultMaxInstances = 2;

    public static ScriptHostPool Default { get; } = new();

    private readonly object _gate = new();
    private readonly List<ScriptHostClient> _idle = new();
    private readonly bool _deElevate;
    private readonly int _maxInstances;
    private int _live;

    public ScriptHostPool(bool deElevate = true, int maxInstances = DefaultMaxInstances)
    {
        _deElevate = deElevate;
        _maxInstances = Math.Max(1, maxInstances);
    }

    public CSharpRunResult Run(
        string code, IReadOnlyList<string> references, string? baseDirectory, string? filesDir,
        ScriptApartment apartment, int timeoutMs, VariableScope scope, IScriptServices services,
        CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            ScriptHostClient? client;
            try
            {
                client = Acquire(services, token, timeoutMs);
                if (client == null)
                {
                    return token.IsCancellationRequested
                        ? new CSharpRunResult { Cancelled = true, Reusable = false, Error = "已停止" }
                        : new CSharpRunResult
                        {
                            TimedOut = true,
                            Reusable = false,
                            Error = $"脚本执行超时（{timeoutMs} 毫秒，等待空闲脚本宿主）",
                        };
                }

                CSharpRunResult result;
                try
                {
                    result = client.RunScript(
                        code, references, baseDirectory, filesDir, apartment, timeoutMs, scope, token, services);
                }
                catch when (attempt == 0 && !token.IsCancellationRequested && !client.IsUsable)
                {
                    // 空闲宿主刚好到点退出：丢掉这条连接，换一个新实例重试一次。
                    Release(client, false, "空闲退出");
                    continue;
                }
                catch
                {
                    Release(client, false, "连接异常");
                    throw;
                }

                bool reusable = result.Error == null
                                && !result.TimedOut
                                && !result.Cancelled
                                && result.Reusable
                                && client.IsUsable;
                string reason = result.Cancelled ? "已停止"
                    : result.TimedOut ? "超时"
                    : result.Error != null ? "运行失败"
                    : !result.Reusable ? "状态无法清零"
                    : "连接断开";
                Release(client, reusable, reason);
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return new CSharpRunResult { Cancelled = true, Reusable = false, Error = "已停止" };
            }
        }
    }

    private ScriptHostClient? Acquire(
        IScriptServices services, CancellationToken token, int timeoutMs)
    {
        long deadline = timeoutMs > 0 ? Environment.TickCount64 + timeoutMs : long.MaxValue;

        while (true)
        {
            ScriptHostClient? existing = null;
            List<ScriptHostClient>? dead = null;
            bool startNew = false;
            bool timedOut = false;

            lock (_gate)
            {
                token.ThrowIfCancellationRequested();

                while (_idle.Count > 0)
                {
                    ScriptHostClient candidate = _idle[^1];
                    _idle.RemoveAt(_idle.Count - 1);
                    if (candidate.IsUsable)
                    {
                        existing = candidate;
                        break;
                    }

                    _live--;
                    (dead ??= new List<ScriptHostClient>()).Add(candidate);
                }

                if (existing == null)
                {
                    if (_live < _maxInstances)
                    {
                        _live++;
                        startNew = true;
                    }
                    else
                    {
                        long now = Environment.TickCount64;
                        if (now >= deadline)
                        {
                            timedOut = true;
                        }
                        else
                        {
                            int wait = 50;
                            if (deadline != long.MaxValue)
                                wait = (int)Math.Min(wait, Math.Max(1, deadline - now));
                            Monitor.Wait(_gate, wait);
                        }
                    }
                }
            }

            if (dead != null)
                foreach (ScriptHostClient stale in dead) DisposeQuietly(stale);

            if (timedOut) return null;

            if (existing != null)
            {
                AppLog.Info("Script",
                    $"复用普通权限脚本宿主 pid={existing.ProcessId}（第 {existing.RunCount + 1} 次运行）");
                return existing;
            }

            if (!startNew) continue;

            try
            {
                ScriptHostClient client = ScriptHostClient.Start(
                    Guid.NewGuid().ToString("N"), services, token, _deElevate);
                AppLog.Info("Script", $"启动普通权限脚本宿主 pid={client.ProcessId}");
                return client;
            }
            catch
            {
                lock (_gate)
                {
                    _live--;
                    Monitor.PulseAll(_gate);
                }

                throw;
            }
        }
    }

    private void Release(ScriptHostClient client, bool reusable, string reason)
    {
        if (reusable && client.IsUsable)
        {
            lock (_gate)
            {
                _idle.Add(client);
                Monitor.PulseAll(_gate);
            }

            return;
        }

        lock (_gate)
        {
            _live--;
            Monitor.PulseAll(_gate);
        }

        int pid = client.ProcessId;
        DisposeQuietly(client);
        AppLog.Info("Script", $"丢弃普通权限脚本宿主 pid={pid}（{reason}）");
    }

    /// <summary>停掉所有空闲实例（自测 / 冒烟收尾用；正常运行交给空闲超时与 Job Object）。</summary>
    public void Shutdown()
    {
        List<ScriptHostClient> clients;
        lock (_gate)
        {
            clients = new List<ScriptHostClient>(_idle);
            _idle.Clear();
            _live = Math.Max(0, _live - clients.Count);
            Monitor.PulseAll(_gate);
        }

        foreach (ScriptHostClient client in clients) DisposeQuietly(client);
    }

    private static void DisposeQuietly(ScriptHostClient client)
    {
        try { client.Dispose(); }
        catch
        {
            // 收尾失败不影响后续运行。
        }
    }
}
