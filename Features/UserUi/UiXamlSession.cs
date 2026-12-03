using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.UserUi;

/// <summary>
/// 一扇用户窗口的执行器侧会话：有界、带优先级的串行 worker。
/// </summary>
/// <remarks>
/// <para>
/// 窗口事件可能在任意线程上到（链路读线程），子动作却必须串行、而且不能和步骤线程
/// 同时碰作用域——所以事件只入队，由这里的 worker 一条一条执行。
/// </para>
/// <para>
/// 队列不是 FIFO：<b>点击 / 拖入 / 关闭</b>进优先队列，每个都执行；
/// <b>输入 / 滑块 / 选中 / 滚轮</b>是「状态型」事件，同一控件同一动作只留最新一条（合并）；
/// <b>tick</b> 只留一拍，而且只在没有别的活时跑——慢 tick 不该把用户点击挤到后面。
/// 优先队列有上限，溢出先丢最旧的那条（合并槽本身最多一条 / 控件，不会涨）。
/// </para>
/// <para>
/// <c>show</c> 模式的会话在动作跑完之前只收不发：事件先排队，等
/// <see cref="ActionRunState.Finished"/> 放行后才执行，绝不和步骤线程同时碰同一份运行状态。
/// </para>
/// </remarks>
internal sealed class UiXamlSession
{
    /// <summary>优先队列上限。溢出丢最旧的；合并槽与 tick 槽各自最多一条，不参与。</summary>
    internal const int MaxUrgent = 256;

    private static readonly ConcurrentDictionary<string, UiXamlSession> All =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ActionEngine _engine;
    private readonly ActionRunState _state;
    private readonly string _sessionId;
    private readonly string _key;
    private readonly string _tickAction;
    private readonly bool _waitForFinish;
    private readonly Dictionary<string, Value> _values;
    private readonly object _gate = new();

    private readonly object _queueGate = new();
    private readonly Queue<UiWindowEvent> _urgent = new();
    private readonly Dictionary<string, UiWindowEvent> _coalesced = new(StringComparer.OrdinalIgnoreCase);
    private UiWindowEvent? _tick;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Thread _worker;

    private int _stopping;
    private int _executing;
    private int _dropped;
    private int _executed;
    private string _lastKind = "";
    private string _lastError = "";
    private long _lastErrorAt;

    public UiXamlSession(StepContext context, string sessionId, string key,
        IReadOnlyDictionary<string, Value> initial, string tickAction, bool waitForFinish = false)
    {
        _engine = context.Engine;
        _state = context.State;
        _sessionId = sessionId;
        _key = key ?? "";
        _tickAction = tickAction ?? "";
        _waitForFinish = waitForFinish;
        _values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Value> pair in initial)
            _values[pair.Key] = pair.Value;

        _worker = new Thread(Loop)
        {
            IsBackground = true,
            Name = "ui.xaml-" + (sessionId.Length > 8 ? sessionId[..8] : sessionId),
        };

        All[sessionId] = this;
        _worker.Start();
    }

    public string SessionId => _sessionId;

    public string Key => _key;

    /// <summary>自测用：已经执行过的事件数。</summary>
    internal int Executed => Volatile.Read(ref _executed);

    /// <summary>自测用：因为优先队列满了被丢掉的事件数。</summary>
    internal int Dropped => Volatile.Read(ref _dropped);

    /// <summary>自测用：最后一条执行完的事件种类（验证 tick 让路）。</summary>
    internal string LastKind => Volatile.Read(ref _lastKind);

    /// <summary>自测用：还没开始执行的事件数（优先 + 合并 + tick）。</summary>
    internal int Pending
    {
        get
        {
            lock (_queueGate) return PendingLocked;
        }
    }

    private int PendingLocked => _urgent.Count + _coalesced.Count + (_tick == null ? 0 : 1);

    public static UiXamlSession? Find(string sessionId) =>
        All.TryGetValue(sessionId ?? "", out UiXamlSession? session) ? session : null;

    /// <summary>链路断开：宿主没了，窗口也就没了。丢掉排队事件，只等正在执行的那条。</summary>
    internal static void StopAll()
    {
        foreach (UiXamlSession session in All.Values.ToList())
        {
            UiXamlSession target = session;
            _ = System.Threading.Tasks.Task.Run(target.Stop);
        }
    }

    public void Enqueue(UiWindowEvent windowEvent)
    {
        if (windowEvent == null || Volatile.Read(ref _stopping) != 0) return;

        lock (_queueGate)
        {
            if (Volatile.Read(ref _stopping) != 0) return;

            if (string.Equals(windowEvent.Kind, "tick", StringComparison.OrdinalIgnoreCase))
            {
                // 定时事件只留最新一拍：这一拍没跑完，下一拍直接替换，不排队补跑。
                _tick = windowEvent;
            }
            else if (IsCoalescable(windowEvent.Kind))
            {
                // 输入 / 滑块 / 选中 / 滚轮：同一控件同一动作只留最新值，中间的没人要。
                _coalesced[CoalesceKey(windowEvent)] = windowEvent;
            }
            else
            {
                if (_urgent.Count >= MaxUrgent)
                {
                    _urgent.Dequeue();
                    Interlocked.Increment(ref _dropped);
                }

                _urgent.Enqueue(windowEvent);
            }
        }

        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* 计数溢出：已经有很多唤醒信号了，不差这一个 */ }
    }

    /// <summary>停止会话：不再收事件，丢掉还没开始跑的，只等正在执行的那条（最多 3 秒）。</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;

        All.TryRemove(_sessionId, out _);

        lock (_queueGate)
        {
            _urgent.Clear();
            _coalesced.Clear();
            _tick = null;
        }

        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* 同上 */ }

        if (_worker.IsAlive && !ReferenceEquals(Thread.CurrentThread, _worker))
        {
            try { _worker.Join(3_000); } catch { /* 退出中 */ }
        }
    }

    /// <summary>自测用：等队列跑空（<c>show</c> 模式下动作没结束时会等到超时）。</summary>
    internal bool Drain(int timeoutMs = 5_000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            lock (_queueGate)
                if (_executing == 0 && PendingLocked == 0) return true;
            Thread.Sleep(5);
        }

        return false;
    }

    private void Loop()
    {
        while (true)
        {
            try { _signal.Wait(); }
            catch (ObjectDisposedException) { return; }

            if (Volatile.Read(ref _stopping) != 0) return;

            UiWindowEvent? windowEvent;
            lock (_queueGate)
            {
                windowEvent = TakeNextLocked();
                if (windowEvent != null) _executing = 1;
            }

            if (windowEvent == null) continue;

            try
            {
                Handle(windowEvent);
                Interlocked.Increment(ref _executed);
                Volatile.Write(ref _lastKind, windowEvent.Kind);
            }
            catch (OperationCanceledException) { Stop(); return; }
            catch (ActionAbortedException) { Stop(); return; }
            catch (Exception ex)
            {
                AppLog.Warn("Ui", $"窗口事件「{windowEvent.Kind}」执行失败：{ex.Message}");
                ReportFailure(windowEvent, ex);
            }
            finally
            {
                lock (_queueGate) _executing = 0;
            }
        }
    }

    /// <summary>
    /// 按优先级取一条：优先队列 → 合并槽 → tick（tick 只在没别的活时跑）。
    /// 调用方必须持有 <see cref="_queueGate"/>，并负责把 <see cref="_executing"/> 置位。
    /// </summary>
    private UiWindowEvent? TakeNextLocked()
    {
        if (_urgent.Count > 0) return _urgent.Dequeue();

        if (_coalesced.Count > 0)
        {
            string key = _coalesced.Keys.First();
            UiWindowEvent next = _coalesced[key];
            _coalesced.Remove(key);
            return next;
        }

        if (_tick != null)
        {
            UiWindowEvent next = _tick;
            _tick = null;
            return next;
        }

        return null;
    }

    private static bool IsCoalescable(string kind) => kind.ToLowerInvariant() switch
    {
        "textchanged" or "valuechanged" or "selectionchanged" or "mousewheel" => true,
        _ => false,
    };

    private static string CoalesceKey(UiWindowEvent windowEvent) =>
        windowEvent.Kind + "|" + (windowEvent.Control ?? "") + "|" + (windowEvent.Action ?? "");

    /// <summary>把失败送到宿主（定时事件每下都炸时不刷屏：同一条 3 秒内只报一次）。</summary>
    private void ReportFailure(UiWindowEvent windowEvent, Exception ex)
    {
        string message = $"「{windowEvent.Kind}」事件执行失败：{ex.Message}";
        long now = Environment.TickCount64;

        if (string.Equals(message, _lastError, StringComparison.Ordinal) && now - _lastErrorAt < 3_000)
            return;

        _lastError = message;
        _lastErrorAt = now;
        UiXamlBridge.ReportError(_sessionId, message);
    }

    private void Handle(UiWindowEvent windowEvent)
    {
        string action = (windowEvent.Action ?? "").Trim();

        if (windowEvent.Kind == "tick")
        {
            string slug = action.Length > 0 ? action : _tickAction;
            if (slug.Length > 0) RunSub(slug, windowEvent);
            return;
        }

        if (action.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            UiXamlBridge.CloseSession(_sessionId, "action");
            return;
        }

        if (action.StartsWith("close:", StringComparison.OrdinalIgnoreCase))
        {
            string key = action[6..].Trim();
            if (key.Length == 0) UiXamlBridge.CloseSession(_sessionId, "action");
            else UiXamlBridge.CloseKey(key, "action");
            return;
        }

        if (action.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
        {
            RunSub(action[4..], windowEvent);
            return;
        }

        if (action.StartsWith("set:", StringComparison.OrdinalIgnoreCase))
        {
            Set(action[4..]);
            return;
        }
    }

    private void RunSub(string slug, UiWindowEvent windowEvent)
    {
        slug = (slug ?? "").Trim();
        if (slug.Length == 0) return;

        // show 模式：动作还没跑完时事件只排队。队列里已经取出来的这一条也先等着，
        // 避免事件子动作和步骤线程同时碰 SubActionDepth / 慢步骤 / 取消状态。
        if (_waitForFinish && !_state.Finished
            && !_state.WaitFinished(() => Volatile.Read(ref _stopping) != 0))
            return;

        SubActionDef? def = _engine.ResolveSubAction(_state, slug);
        if (def == null)
        {
            AppLog.Warn("Ui", $"窗口事件找不到子动作：{slug}");
            return;
        }

        // 宿主侧窗口才是用户改值的源头（拖框、输入框、选中项）：事件带的整份状态先并回来，
        // 否则子动作读到的永远是会话里的旧值（裁剪总拿到 0,0,1,1 就是这个原因）。
        if (windowEvent.State is { Count: > 0 } eventState)
        {
            lock (_gate)
                foreach (KeyValuePair<string, Value> pair in eventState)
                    _values[pair.Key] = pair.Value;
        }

        // 事件子动作的「同名变量」全部从窗口状态带入（输入只读、输出合并回去）；
        // 这样在事件里改一个键就不用再编一对「图片 / 图片新」。
        var declared = new HashSet<string>(
            def.Variables
                .Select(v => (v.Key ?? "").Trim())
                .Where(k => k.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var args = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Value> snapshot = Snapshot();
        foreach (string key in declared)
            if (snapshot.TryGetValue(key, out Value? value))
                args[key] = value;

        foreach (KeyValuePair<string, Value> pair in Injected(windowEvent))
            if (declared.Contains(pair.Key)) args[pair.Key] = pair.Value;

        Dictionary<string, Value> outputs = _engine.RunSubActionWithInputs(_state, slug, args);

        // 没有输出就没有状态变化：别回发整份状态（键盘事件这类高频事件不值得每下都走一遍链路）。
        if (outputs.Count == 0) return;

        lock (_gate)
            foreach (KeyValuePair<string, Value> pair in outputs)
                _values[pair.Key] = pair.Value;

        UiXamlBridge.Patch(_sessionId, Snapshot());
    }

    private void Set(string expression)
    {
        expression ??= "";
        int equals = expression.IndexOf('=');
        string key = equals < 0 ? expression.Trim() : expression[..equals].Trim();
        string raw = equals < 0 ? "" : expression[(equals + 1)..];
        if (key.Length == 0) return;

        lock (_gate) _values[key] = UiValueMap.InferText(raw);
        UiXamlBridge.Patch(_sessionId, Snapshot());
    }

    internal Dictionary<string, Value> Snapshot()
    {
        lock (_gate) return new Dictionary<string, Value>(_values, StringComparer.OrdinalIgnoreCase);
    }

    internal static Dictionary<string, Value> Injected(UiWindowEvent windowEvent) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["uiControl"] = Value.FromText(windowEvent.Control ?? ""),
            ["uiKind"] = Value.FromText(windowEvent.Kind ?? ""),
            ["uiValue"] = windowEvent.Value ?? Value.Empty,
            ["uiIndex"] = Value.FromNumber(windowEvent.Index),
            ["uiFiles"] = Value.FromList(
                (windowEvent.Files ?? new List<string>()).Select(Value.FromText)),
            ["uiKey"] = Value.FromText(windowEvent.Key ?? ""),
        };
}
