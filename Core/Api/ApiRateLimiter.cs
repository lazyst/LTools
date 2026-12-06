namespace LTools.Core.Api;

/// <summary>
/// 本地接口的固定窗口限流：一个来源一个窗口，窗口内超过限额就拒。
/// </summary>
/// <remarks>
/// <para>
/// 只挡「拿脚本猛刷 / 拿字典猜令牌」这种，不追求精确；时间由调用方传进来，自测才好造边界。
/// </para>
/// <para>
/// 键是来源地址（本接口只收环回，实际上只有 <c>127.0.0.1</c> / <c>::1</c>）。
/// 表按窗口过一遍就清，长期开着也不会越攒越大。
/// </para>
/// </remarks>
internal sealed class ApiRateLimiter
{
    private sealed class Window
    {
        public long Start;
        public int Count;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly int _limit;
    private readonly long _windowMs;
    private long _acquisitions;

    public ApiRateLimiter(int limit, long windowMs)
    {
        _limit = Math.Max(1, limit);
        _windowMs = Math.Max(1, windowMs);
    }

    public int Limit => _limit;

    public long WindowMs => _windowMs;

    /// <summary>记一次请求；返回 false = 这一窗口已超额。</summary>
    public bool TryAcquire(string key, long nowMs)
    {
        lock (_gate)
        {
            if (!_windows.TryGetValue(key, out Window? window) || nowMs - window.Start >= _windowMs)
            {
                _windows[key] = new Window { Start = nowMs, Count = 1 };
                if (++_acquisitions % 1024 == 0) Sweep(nowMs);
                return true;
            }

            if (window.Count >= _limit) return false;

            window.Count++;
            return true;
        }
    }

    /// <summary>还剩多久到下一窗口（给 <c>Retry-After</c> 用），至少 1 秒。</summary>
    public int RetryAfterSeconds(string key, long nowMs)
    {
        lock (_gate)
        {
            if (!_windows.TryGetValue(key, out Window? window)) return 1;
            long left = _windowMs - (nowMs - window.Start);
            return (int)Math.Clamp((left + 999) / 1000, 1, 60);
        }
    }

    private void Sweep(long nowMs)
    {
        List<string>? stale = null;
        foreach (var pair in _windows)
        {
            if (nowMs - pair.Value.Start >= _windowMs) (stale ??= new List<string>()).Add(pair.Key);
        }

        if (stale == null) return;
        foreach (string key in stale) _windows.Remove(key);
    }
}
