using System.Security.Cryptography;
using LTools.Core.Actions;

namespace LTools.Core.Web;

/// <summary>一个浏览器会话：谁登录的、什么角色、自己的那份数据。</summary>
/// <remarks>
/// <para>
/// Cookie 里只放 <see cref="Id"/>（随机 32 字节），不放用户名、不放密码、不放应用令牌；
/// 服务端按 Id 查这张表。CSRF 令牌也是每会话一份，页面壳把它交给 runtime，POST 事件必须带回来。
/// </para>
/// <para>
/// <see cref="Data"/> 的类型与 ui.xaml 的状态一致（<c>Dictionary&lt;string, Value&gt;</c>，键大小写不敏感），
/// 这样事件执行和绑定渲染可以共用同一套代码。
/// </para>
/// </remarks>
internal sealed class WebSession
{
    public required string Id { get; init; }

    public required string App { get; init; }

    /// <summary>登录用户名；无密码 / 匿名会话是 null（审计里写 anonymous）。</summary>
    public string? User { get; init; }

    public required WebRole Role { get; init; }

    public required string Csrf { get; init; }

    public long CreatedAt { get; init; }

    public long LastSeenAt { get; set; }

    public Dictionary<string, Value> Data { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>这个会话能不能调事件；viewer 只能看。</summary>
    public bool CanRun => Role == WebRole.Operator;
}

/// <summary>
/// 浏览器会话表：每个应用最多 <see cref="MaxPerApp"/> 个，空闲 <see cref="IdleMs"/> 过期。
/// </summary>
/// <remarks>
/// <para>
/// 有界是硬要求：不设上限的话，一个循环刷 <c>/login</c> 的脚本就能把执行器内存吃光。
/// 满了先清过期，再挤掉最久没动过的那个（单人多标签页很常见，直接拒绝反而更像故障）。
/// </para>
/// <para>
/// 时间由调用方传入，自测才好造边界；内部只加锁，不碰网络、不碰动作。
/// </para>
/// </remarks>
internal sealed class WebSessionStore
{
    public const int MaxPerApp = 64;

    /// <summary>空闲 12 小时过期；浏览器关掉、第二天再来就重新登录。</summary>
    public const long IdleMs = 12 * 60 * 60 * 1000L;

    private readonly object _gate = new();
    private readonly Dictionary<string, WebSession> _sessions = new(StringComparer.Ordinal);
    private readonly int _maxPerApp;
    private readonly long _idleMs;

    public WebSessionStore(int maxPerApp = MaxPerApp, long idleMs = IdleMs)
    {
        _maxPerApp = Math.Max(1, maxPerApp);
        _idleMs = Math.Max(1, idleMs);
    }

    public int Count
    {
        get { lock (_gate) return _sessions.Count; }
    }

    public int CountFor(string app)
    {
        lock (_gate) return _sessions.Values.Count(s => string.Equals(s.App, app, StringComparison.Ordinal));
    }

    /// <summary>建会话；同一个应用满了就挤掉最久没动过的那个。</summary>
    public WebSession Create(string app, string? user, WebRole role, long nowMs,
        Dictionary<string, Value>? initial = null)
    {
        var session = new WebSession
        {
            Id = NewId(),
            App = app,
            User = user,
            Role = role,
            Csrf = NewCsrf(),
            CreatedAt = nowMs,
            LastSeenAt = nowMs,
        };

        if (initial != null)
        {
            foreach (KeyValuePair<string, Value> pair in initial) session.Data[pair.Key] = pair.Value;
        }

        lock (_gate)
        {
            PurgeLocked(nowMs);

            List<WebSession> sameApp = _sessions.Values
                .Where(s => string.Equals(s.App, app, StringComparison.Ordinal))
                .ToList();

            if (sameApp.Count >= _maxPerApp)
            {
                WebSession oldest = sameApp.OrderBy(s => s.LastSeenAt).First();
                _sessions.Remove(oldest.Id);
            }

            _sessions[session.Id] = session;
        }

        return session;
    }

    /// <summary>按 Cookie 里的 Id 取会话；过期就当没有（顺手删掉），取到就刷新最后活动时间。</summary>
    public WebSession? Get(string? id, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out WebSession? session)) return null;

            if (nowMs - session.LastSeenAt > _idleMs)
            {
                _sessions.Remove(id);
                return null;
            }

            session.LastSeenAt = nowMs;
            return session;
        }
    }

    public bool Remove(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate) return _sessions.Remove(id);
    }

    /// <summary>清掉某个用户的全部会话：禁用 / 删号 / 重置密码后立刻生效。</summary>
    public int RemoveForUser(string app, string user)
    {
        lock (_gate)
        {
            List<string> ids = _sessions.Values
                .Where(s => string.Equals(s.App, app, StringComparison.Ordinal)
                            && string.Equals(s.User, user, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Id)
                .ToList();

            foreach (string id in ids) _sessions.Remove(id);
            return ids.Count;
        }
    }

    /// <summary>清掉一个应用的全部会话（应用关闭 / 重跑替换）。</summary>
    public int Clear(string app)
    {
        lock (_gate)
        {
            List<string> ids = _sessions.Values
                .Where(s => string.Equals(s.App, app, StringComparison.Ordinal))
                .Select(s => s.Id)
                .ToList();

            foreach (string id in ids) _sessions.Remove(id);
            return ids.Count;
        }
    }

    /// <summary>清掉所有过期会话；返回清掉几个。</summary>
    public int Purge(long nowMs)
    {
        lock (_gate) return PurgeLocked(nowMs);
    }

    /// <summary>某个应用当前的会话快照（管理器列表用）。</summary>
    public IReadOnlyList<WebSession> List(string app)
    {
        lock (_gate)
        {
            return _sessions.Values
                .Where(s => string.Equals(s.App, app, StringComparison.Ordinal))
                .OrderBy(s => s.CreatedAt)
                .ToList();
        }
    }

    private int PurgeLocked(long nowMs)
    {
        List<string> stale = _sessions.Values
            .Where(s => nowMs - s.LastSeenAt > _idleMs)
            .Select(s => s.Id)
            .ToList();

        foreach (string id in stale) _sessions.Remove(id);
        return stale.Count;
    }

    private static string NewId() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static string NewCsrf() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
