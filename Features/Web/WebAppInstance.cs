using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using LTools.Core.Actions;
using LTools.Core.Web;
using LTools.Features.Running;
using LTools.Features.UserUi;

namespace LTools.Features.Web;

/// <summary>
/// 一个正在运行的 Web 应用：页面定义、登录会话、事件执行核心、SSE 订阅者。
/// </summary>
/// <remarks>
/// <para>
/// 由 <see cref="WebAppHost"/> 托管，生命周期跟着 <c>ui.web</c> 的 <c>serve</c> 步骤：
/// 注册时建实例，关闭 / 停止 / 被同 key 替换时注销并唤醒等待的步骤。
/// </para>
/// <para>
/// 数据作用域两种：<c>session</c>（默认）每个浏览器会话一个 <see cref="UiEventSession"/>，
/// 各有一份状态；<c>shared</c> 全应用一个核心，所有会话读写同一份，状态变化广播给所有订阅者。
/// 两种都走同一条串行队列，不会并发改同一份状态。
/// </para>
/// </remarks>
internal sealed class WebAppInstance
{
    /// <summary>单会话排队上限；超过就让页面稍后再点（429），不无声丢弃。</summary>
    public const int MaxPending = 64;

    private readonly WebSessionStore _sessions = new();
    private readonly Dictionary<string, WebAppSession> _wrappers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Value> _initial;
    private readonly object _gate = new();

    private readonly Dictionary<string, Value> _shared;
    private readonly UiEventSession? _sharedCore;

    private readonly ConcurrentDictionary<Guid, (string Session, Channel<string> Channel)> _subs =
        new();

    private readonly TaskCompletionSource<string> _closed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly HashSet<string> _runs = new(StringComparer.Ordinal);
    private WebAppSession? _apiSession;

    private int _closedFlag;

    public WebAppInstance(string key, string name, WebAppDefinition definition, WebAppAccess access,
        bool shared, IReadOnlyDictionary<string, Value> initial, ActionEngine engine, ActionRunState state)
    {
        Key = key;
        Name = name;
        Definition = definition;
        Access = access;
        Shared = shared;
        Engine = engine;
        State = state;
        StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        _initial = new Dictionary<string, Value>(initial, StringComparer.OrdinalIgnoreCase);
        _shared = new Dictionary<string, Value>(initial, StringComparer.OrdinalIgnoreCase);

        if (shared)
        {
            _sharedCore = new UiEventSession(engine, state, "web-" + key,
                _initial, "", waitForFinish: false, new SharedHost(this));
        }
    }

    public string Key { get; }

    public string Name { get; }

    public WebAppDefinition Definition { get; }

    public WebAppAccess Access { get; }

    public bool Shared { get; }

    public ActionEngine Engine { get; }

    public ActionRunState State { get; }

    public long StartedAt { get; }

    public string Url => $"{WebAppHost.Scheme}://127.0.0.1:{WebAppHost.RunningPort}/app/{Key}/";

    /// <summary>局域网地址（没开时为空）；二维码优先画这个。</summary>
    public IReadOnlyList<string> LanUrls => WebAppHost.LanUrls(this);

    public bool IsClosed => Volatile.Read(ref _closedFlag) != 0;

    public string? LastError { get; private set; }

    public int SessionCount => _sessions.CountFor(Key);

    public int SubscriberCount => _subs.Count;

    /// <summary>本应用用 <c>action:</c> 拉起、还没被清掉的运行数。</summary>
    public int RunCount
    {
        get { lock (_gate) return _runs.Count; }
    }

    /// <summary>记下本应用启动的运行；关闭应用时按它级联停止。</summary>
    public void TrackRun(string? runId)
    {
        if (string.IsNullOrEmpty(runId)) return;
        lock (_gate) _runs.Add(runId);
    }

    /// <summary>runId 是不是本应用拉起的（不允许用别的应用的 runId 查 / 停）。</summary>
    public bool OwnsRun(string? runId)
    {
        if (string.IsNullOrEmpty(runId)) return false;
        lock (_gate) return _runs.Contains(runId);
    }

    /// <summary>
    /// 程序调用（应用令牌）用的服务会话：没有 Cookie，但要走同一套事件队列与数据作用域。
    /// 每个应用只有一个，直到应用关闭。
    /// </summary>
    public WebAppSession? ApiSession()
    {
        lock (_gate)
        {
            if (IsClosed) return null;
            if (_apiSession != null) return _apiSession;
        }

        WebAppSession? session = Login(null, WebRole.Operator);
        lock (_gate) return _apiSession ??= session;
    }

    /// <summary>关掉时完成（值是原因）；<c>serve</c> 步骤等它。</summary>
    public Task<string> Closed => _closed.Task;

    /// <summary>等应用关闭；停止热键会让 token 取消，这里直接抛出去。</summary>
    public void WaitClosed(CancellationToken token) => _closed.Task.Wait(token);

    /// <summary>登录成功后建会话；应用已关闭返回 null。</summary>
    public WebAppSession? Login(string? user, WebRole role)
    {
        if (IsClosed) return null;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WebSession record = _sessions.Create(Key, user, role, now, _initial);

        WebAppSession session;
        lock (_gate)
        {
            if (IsClosed) return null;

            if (Shared)
            {
                session = new WebAppSession(this, record, core: null);
            }
            else
            {
                var core = new UiEventSession(Engine, State, "web-" + Key + "-" + record.Id[..8],
                    _initial, "", waitForFinish: false, new SessionHost(this, record.Id));
                session = new WebAppSession(this, record, core);
            }

            _wrappers[record.Id] = session;
        }

        Touch();
        return session;
    }

    /// <summary>按 Cookie 里的会话 Id 取会话；过期 / 已关应用都返回 null。</summary>
    public WebAppSession? FindSession(string? id)
    {
        if (IsClosed || string.IsNullOrWhiteSpace(id)) return null;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WebSession? record = _sessions.Get(id, now);
        if (record == null) return null;

        lock (_gate)
        {
            if (_wrappers.TryGetValue(record.Id, out WebAppSession? wrapper)) return wrapper;
        }

        return null;
    }

    public void Logout(WebAppSession session)
    {
        lock (_gate)
        {
            _wrappers.Remove(session.Record.Id);
            session.Core?.Stop();
        }

        _sessions.Remove(session.Record.Id);
    }

    /// <summary>清掉这个应用的全部会话（重置密码 / 令牌后让旧页面重新登录）。</summary>
    public int DropSessions()
    {
        List<string> ids;
        lock (_gate)
        {
            ids = _wrappers.Keys.ToList();
            foreach (WebAppSession session in _wrappers.Values) session.Core?.Stop();
            _wrappers.Clear();
            _apiSession = null;
        }

        return _sessions.Clear(Key);
    }

    /// <summary>清掉某个用户的全部会话（禁用 / 删号 / 重置密码后立刻生效）。</summary>
    public int DropUser(string user)
    {
        lock (_gate)
        {
            List<string> ids = _wrappers
                .Where(pair => string.Equals(pair.Value.Record.User, user, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .ToList();

            foreach (string id in ids)
            {
                if (_wrappers.Remove(id, out WebAppSession? session)) session.Core?.Stop();
            }

            return _sessions.RemoveForUser(Key, user);
        }
    }

    /// <summary>当前会话的数据快照。</summary>
    public Dictionary<string, Value> DataOf(WebAppSession session)
    {
        if (!Shared) return new Dictionary<string, Value>(session.Record.Data, StringComparer.OrdinalIgnoreCase);

        lock (_gate) return new Dictionary<string, Value>(_shared, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>投一条事件；排队太满返回 false（调用方回 429）。</summary>
    public bool TryEnqueue(WebAppSession session, UiEvent uiEvent)
    {
        if (IsClosed) return false;

        UiEventSession? core = Shared ? _sharedCore : session.Core;
        if (core == null) return false;
        if (core.Pending >= MaxPending) return false;

        core.Enqueue(uiEvent);
        return true;
    }

    /// <summary>共享作用域关闭时的结果快照（<c>ui.web</c> 的 <c>result</c> 输出）。</summary>
    public Dictionary<string, Value> SharedSnapshot()
    {
        lock (_gate) return new Dictionary<string, Value>(_shared, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>关应用：停事件队列、清会话、通知所有页面，并唤醒等待中的 <c>serve</c> 步骤。</summary>
    public bool Close(string reason)
    {
        if (Interlocked.Exchange(ref _closedFlag, 1) != 0) return false;

        List<WebAppSession> sessions;
        lock (_gate)
        {
            sessions = _wrappers.Values.ToList();
            _wrappers.Clear();
        }

        foreach (WebAppSession session in sessions) session.Core?.Stop();
        _sharedCore?.Stop();
        _sessions.Clear(Key);
        _apiSession = null;

        // 页面拉起的动作跟着应用一起停：应用都没了，别再留着它的运行。
        List<string> runs;
        lock (_gate)
        {
            runs = _runs.ToList();
            _runs.Clear();
        }

        foreach (string runId in runs)
        {
            WebActionRunner.Stop(runId);
            RunCoordinator.CancelFamily(runId);
        }

        Broadcast(null, "closed", JsonSerializer.Serialize(new { reason = reason ?? "" }, WebAppHost.Json));

        foreach ((string _, Channel<string> channel) in _subs.Values)
        {
            try { channel.Writer.TryComplete(); } catch { /* 已释放 */ }
        }

        _subs.Clear();
        _closed.TrySetResult(reason ?? "");
        return true;
    }

    public Guid Subscribe(string sessionId, Channel<string> channel)
    {
        var id = Guid.NewGuid();
        _subs[id] = (sessionId, channel);
        return id;
    }

    public void Unsubscribe(Guid id) => _subs.TryRemove(id, out _);

    /// <summary>状态 / 错误 / 关闭的推送；<paramref name="onlySession"/> 为 null = 广播所有会话。</summary>
    public void Broadcast(string? onlySession, string name, string data)
    {
        string frame = $"event: {name}\ndata: {data}\n\n";

        foreach (KeyValuePair<Guid, (string Session, Channel<string> Channel)> pair in _subs)
        {
            if (onlySession != null && !string.Equals(pair.Value.Session, onlySession, StringComparison.Ordinal))
                continue;

            pair.Value.Channel.Writer.TryWrite(frame);
        }
    }

    /// <summary>会话状态变了：写回会话数据并推给这个会话的标签页。</summary>
    internal void OnPatch(string sessionId, IReadOnlyDictionary<string, Value> state)
    {
        Dictionary<string, Value> snapshot;
        lock (_gate)
        {
            if (Shared)
            {
                _shared.Clear();
                foreach (KeyValuePair<string, Value> pair in state) _shared[pair.Key] = pair.Value;
                snapshot = new Dictionary<string, Value>(_shared, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                if (!_wrappers.TryGetValue(sessionId, out WebAppSession? session)) return;
                session.Record.Data.Clear();
                foreach (KeyValuePair<string, Value> pair in state) session.Record.Data[pair.Key] = pair.Value;
                snapshot = new Dictionary<string, Value>(session.Record.Data, StringComparer.OrdinalIgnoreCase);
            }
        }

        Broadcast(Shared ? null : sessionId, "data",
            JsonSerializer.Serialize(snapshot, WebAppHost.Json));
    }

    /// <summary>事件里的子动作失败了：记一条，推给页面，别静默。</summary>
    internal void OnError(string sessionId, string message)
    {
        LastError = message;
        WebAudit.Default.Append(new WebAuditEntry(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Key, null, "event", "failed", 0, null, message));

        Broadcast(Shared ? null : sessionId, "error",
            JsonSerializer.Serialize(new { message }, WebAppHost.Json));
    }

    private void Touch()
    {
        // 只在登录时更新一次「最后见到」；高频事件不写盘。
        Access.LastSeenAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    /// <summary>session 作用域的宿主回调。</summary>
    private sealed class SessionHost : IUiEventHost
    {
        private readonly WebAppInstance _app;
        private readonly string _sessionId;

        public SessionHost(WebAppInstance app, string sessionId)
        {
            _app = app;
            _sessionId = sessionId;
        }

        public void Patch(IReadOnlyDictionary<string, Value> state) => _app.OnPatch(_sessionId, state);

        public void ReportError(string message) => _app.OnError(_sessionId, message);

        public void CloseSelf(string reason) => _app.Close(reason);

        public void CloseKey(string key, string reason) => WebAppHost.Close(key, reason);
    }

    /// <summary>shared 作用域的宿主回调：状态是全应用一份。</summary>
    private sealed class SharedHost : IUiEventHost
    {
        private readonly WebAppInstance _app;

        public SharedHost(WebAppInstance app) => _app = app;

        public void Patch(IReadOnlyDictionary<string, Value> state) => _app.OnPatch("", state);

        public void ReportError(string message) => _app.OnError("", message);

        public void CloseSelf(string reason) => _app.Close(reason);

        public void CloseKey(string key, string reason) => WebAppHost.Close(key, reason);
    }
}

/// <summary>一个浏览器会话在应用里的视图：登录记录 + 它自己的事件核心（shared 作用域没有核心）。</summary>
internal sealed class WebAppSession
{
    public WebAppSession(WebAppInstance app, WebSession record, UiEventSession? core)
    {
        App = app;
        Record = record;
        Core = core;
    }

    public WebAppInstance App { get; }

    public WebSession Record { get; }

    /// <summary>session 作用域的事件核心；shared 作用域为 null（走应用级的那个）。</summary>
    public UiEventSession? Core { get; }
}
