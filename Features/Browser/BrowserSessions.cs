using System.Collections.Concurrent;
using LTools.Core;

namespace LTools.Features.Browser;

/// <summary>
/// 当前进程里的浏览器会话表。
/// </summary>
/// <remarks>
/// 动作单元留空 <c>session</c> 时用最近一次连接的会话；没有就按默认浏览器自动挑一个还活着的
/// BrowserHost。会话按管道名区分，浏览器重启 / 换 profile 不会串。
/// </remarks>
internal static class BrowserSessions
{
    /// <summary>冒烟（tests/BrowserSmoke）用临时数据根时覆盖发现文件目录。</summary>
    internal static string? HostsDirOverride;

    private static readonly ConcurrentDictionary<string, BrowserBridge> Open =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object Gate = new();
    private static BrowserBridge? _current;

    public static IReadOnlyList<BrowserHostInfo> Hosts() =>
        BrowserHostRegistry.Scan(HostsDirOverride);

    public static BrowserBridge Attach(BrowserHostInfo host, int timeoutMs)
    {
        lock (Gate)
        {
            PruneDeadLocked();
            if (Open.TryGetValue(host.Pipe, out BrowserBridge? existing))
            {
                if (existing.IsAlive)
                {
                    _current = existing;
                    return existing;
                }

                Open.TryRemove(host.Pipe, out _);
                existing.Dispose();
            }

            BrowserBridge bridge = BrowserBridge.Connect(host, timeoutMs);
            Open[host.Pipe] = bridge;
            _current = bridge;
            return bridge;
        }
    }

    /// <summary>清掉已经断开的 bridge：Host 重启后管道名会变，旧条目否则会一直留着。</summary>
    private static void PruneDeadLocked()
    {
        foreach (string key in Open.Keys)
        {
            if (Open.TryGetValue(key, out BrowserBridge? bridge) && !bridge.IsAlive)
            {
                Open.TryRemove(key, out _);
                bridge.Dispose();
            }
        }
    }

    public static BrowserBridge Require(string? session, int timeoutMs)
    {
        if (!string.IsNullOrWhiteSpace(session))
        {
            string key = session.Trim();
            if (Open.TryGetValue(key, out BrowserBridge? named) && named.IsAlive)
            {
                _current = named;
                return named;
            }

            BrowserHostInfo? found = Hosts().FirstOrDefault(host =>
                string.Equals(host.Pipe, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host.Browser, key, StringComparison.OrdinalIgnoreCase) ||
                host.Pid.ToString() == key);

            if (found != null) return Attach(found, timeoutMs);
            throw new BrowserException("precondition", "找不到浏览器会话：" + key);
        }

        BrowserBridge? current = _current;
        if (current != null && current.IsAlive) return current;

        lock (Gate) PruneDeadLocked();
        BrowserHostInfo? host = BrowserHostRegistry.Pick(AppState.Browser.DefaultBrowser, HostsDirOverride);
        if (host == null)
        {
            throw new BrowserException("precondition",
                "没有已连接的浏览器：请先安装 LTools 浏览器扩展，并在浏览器里启用它。");
        }

        return Attach(host, timeoutMs);
    }

    /// <summary>断开一个会话；<paramref name="session"/> 为空时断开当前会话。</summary>
    /// <remarks><c>session</c> 可以是管道名、浏览器名或 pid（与 <see cref="Require"/> 的解析一致）。</remarks>
    public static bool Detach(string? session)
    {
        lock (Gate)
        {
            BrowserBridge? target = null;
            if (!string.IsNullOrWhiteSpace(session))
            {
                string key = session.Trim();
                if (Open.TryGetValue(key, out target))
                {
                    Open.TryRemove(key, out _);
                }
                else
                {
                    foreach (KeyValuePair<string, BrowserBridge> pair in Open)
                    {
                        BrowserHostInfo host = pair.Value.Host;
                        if (string.Equals(host.Browser, key, StringComparison.OrdinalIgnoreCase) ||
                            host.Pid.ToString() == key)
                        {
                            target = pair.Value;
                            Open.TryRemove(pair.Key, out _);
                            break;
                        }
                    }
                }

                if (target == null) return false;
            }
            else
            {
                target = _current;
                if (target == null) return false;
                Open.TryRemove(target.SessionId, out _);
            }

            if (ReferenceEquals(_current, target)) _current = null;
            target.Dispose();
            return true;
        }
    }

    public static void CloseAll()
    {
        lock (Gate)
        {
            foreach (string key in Open.Keys)
            {
                if (Open.TryRemove(key, out BrowserBridge? bridge)) bridge.Dispose();
            }

            _current = null;
        }
    }
}
