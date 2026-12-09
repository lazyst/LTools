using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.UserUi;

/// <summary>
/// 一条界面事件：<see cref="Kind"/> 决定合并策略，<see cref="Action"/> 是元素上声明的 DSL。
/// </summary>
/// <remarks>
/// 与宿主无关：<c>ui.xaml</c> 把窗口事件转成它，事件怎么排队 / 合并 / 调子动作 / 回写状态都在这一份里。
/// </remarks>
/// <param name="Kind">事件种类（<c>click</c> / <c>textChanged</c> / <c>tick</c> / <c>change</c> …）。</param>
/// <param name="Control">控件 / 元素名；合并键用。</param>
/// <param name="Action">DSL：<c>close</c> / <c>close:key</c> / <c>sub:…</c> / <c>set:键=值</c>。</param>
/// <param name="Value">事件带的值（输入框内容、选中值）。</param>
/// <param name="Index">列表下标；没有就是 -1。</param>
/// <param name="Files">拖入 / 上传的文件路径。</param>
/// <param name="State">事件发生时的整份状态（宿主才是用户改值的源头）。</param>
/// <param name="Key">键盘事件，形如 <c>Ctrl+V</c>。</param>
/// <param name="Done">
/// 需要「等这一条执行完」的调用方挂在这里（Web 事件要同步回结果）；不挂就是纯通知。
/// 成功完成 null，失败完成异常，会话停止 / 队列溢出完成 <see cref="OperationCanceledException"/>。
/// </param>
internal sealed record UiEvent(
    string Kind,
    string? Control,
    string? Action,
    Value? Value = null,
    int Index = -1,
    List<string>? Files = null,
    Dictionary<string, Value>? State = null,
    string? Key = null,
    TaskCompletionSource<Exception?>? Done = null);

/// <summary>
/// 事件会话的宿主：状态怎么回写、错误怎么提示、应用怎么关。
/// </summary>
/// <remarks>
/// 核心（<see cref="UiEventSession"/>）只管排队和执行，不认窗口：<c>ui.xaml</c> 走链路回宿主窗口。
/// </remarks>
internal interface IUiEventHost
{
    /// <summary>状态变了：子动作输出 / <c>set:</c> 之后回写整份状态。</summary>
    void Patch(IReadOnlyDictionary<string, Value> state);

    /// <summary>事件里的子动作失败了（宿主提示用户，别静默丢）。</summary>
    void ReportError(string message);

    /// <summary>事件要求关掉自己这个界面。</summary>
    void CloseSelf(string reason);

    /// <summary>事件要求按 key 关掉另一个界面。</summary>
    void CloseKey(string key, string reason);
}

/// <summary>
/// 一个界面会话的执行器侧核心：有界、带优先级的串行 worker + 一份界面状态。
/// </summary>
/// <remarks>
/// <para>
/// 事件可能在任意线程上到（链路读线程、Kestrel 请求线程），子动作却必须串行、而且不能和步骤线程
/// 同时碰作用域——所以事件只入队，由这里的 worker 一条一条执行。
/// </para>
/// <para>
/// 队列不是 FIFO：<b>点击 / 拖入 / 关闭</b>进优先队列，每个都执行；
/// <b>输入 / 滑块 / 选中 / 滚轮 / 表单变化</b>是「状态型」事件，同一控件同一动作只留最新一条（合并）；
/// <b>tick</b> 只留一拍，而且只在没有别的活时跑——慢 tick 不该把用户点击挤到后面。
/// 优先队列有上限，溢出先丢最旧的那条（合并槽本身最多一条 / 控件，不会涨）。
/// </para>
/// <para>
/// <c>show</c> / <c>serve</c> 这类「动作先结束、界面还在」的会话，在动作跑完之前只收不发：
/// 事件先排队，等 <see cref="ActionRunState.Finished"/> 放行后才执行，绝不和步骤线程同时碰同一份运行状态；
/// 放行之后事件跑在会话自己的运行状态上（动作那次运行的令牌已经释放）。
/// </para>
/// </remarks>
internal sealed class UiEventSession
{
    /// <summary>优先队列上限。溢出丢最旧的；合并槽与 tick 槽各自最多一条，不参与。</summary>
    internal const int MaxUrgent = 256;

    private readonly ActionEngine _engine;
    private readonly ActionRunState _state;
    private readonly IUiEventHost _host;
    private readonly string _tickAction;
    private readonly bool _waitForFinish;
    private readonly Dictionary<string, Value> _values;
    private readonly object _gate = new();

    /// <summary>
    /// 动作跑完之后，事件子动作用会话自己的取消令牌：那次运行的令牌在收尾时已经 Dispose，
    /// 顺着它跑只会得到 <c>CancellationTokenSource has been disposed</c>。
    /// </summary>
    /// <remarks>
    /// <c>show</c> 模式的窗口可能在动作结束后还开几小时（定时刷新、按钮点击），
    /// 令牌必须归会话管，不能借动作那次运行的。
    /// </remarks>
    private readonly CancellationTokenSource _events = new();
    private ActionRunState? _eventState;

    private readonly object _queueGate = new();
    private readonly Queue<UiEvent> _urgent = new();
    private readonly Dictionary<string, UiEvent> _coalesced = new(StringComparer.OrdinalIgnoreCase);
    private UiEvent? _tick;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Thread _worker;

    private int _stopping;
    private int _executing;
    private int _dropped;
    private int _executed;
    private string _lastKind = "";
    private string _lastError = "";
    private long _lastErrorAt;

    public UiEventSession(ActionEngine engine, ActionRunState state, string threadName,
        IReadOnlyDictionary<string, Value> initial, string tickAction, bool waitForFinish,
        IUiEventHost host)
    {
        _engine = engine;
        _state = state;
        _host = host;
        _tickAction = tickAction ?? "";
        _waitForFinish = waitForFinish;
        _values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Value> pair in initial)
            _values[pair.Key] = pair.Value;

        _worker = new Thread(Loop)
        {
            IsBackground = true,
            Name = string.IsNullOrWhiteSpace(threadName) ? "ui-event" : threadName,
        };

        _worker.Start();
    }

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

    public void Enqueue(UiEvent uiEvent)
    {
        if (uiEvent == null || Volatile.Read(ref _stopping) != 0) return;

        lock (_queueGate)
        {
            if (Volatile.Read(ref _stopping) != 0) return;

            if (string.Equals(uiEvent.Kind, "tick", StringComparison.OrdinalIgnoreCase))
            {
                // 定时事件只留最新一拍：这一拍没跑完，下一拍直接替换，不排队补跑。
                _tick = uiEvent;
            }
            else if (IsCoalescable(uiEvent.Kind))
            {
                // 输入 / 滑块 / 选中 / 滚轮 / 表单变化：同一控件同一动作只留最新值，中间的没人要。
                _coalesced[CoalesceKey(uiEvent)] = uiEvent;
            }
            else
            {
                if (_urgent.Count >= MaxUrgent)
                {
                    UiEvent dropped = _urgent.Dequeue();
                    Interlocked.Increment(ref _dropped);
                    // 被挤掉的那条如果有人在等结果，必须当场结束，否则那个请求会一直挂着。
                    dropped.Done?.TrySetException(new OperationCanceledException("事件太多，被更新的请求挤掉了"));
                }

                _urgent.Enqueue(uiEvent);
            }
        }

        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* 计数溢出：已经有很多唤醒信号了，不差这一个 */ }
    }

    /// <summary>停止会话：不再收事件，丢掉还没开始跑的，只等正在执行的那条（最多 3 秒）。</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;

        lock (_queueGate)
        {
            while (_urgent.Count > 0)
                _urgent.Dequeue().Done?.TrySetException(new OperationCanceledException("界面会话已停止"));

            foreach (UiEvent pending in _coalesced.Values)
                pending.Done?.TrySetException(new OperationCanceledException("界面会话已停止"));

            _coalesced.Clear();
            _tick?.Done?.TrySetException(new OperationCanceledException("界面会话已停止"));
            _tick = null;
        }

        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* 同上 */ }

        // 正在跑的那条事件跟着会话一起停：它用的可能是会话自己的令牌（动作已结束的情况）。
        // 不 Dispose：worker 可能还停在这次取消里，等它自然退出更安全。
        try { _events.Cancel(); }
        catch (ObjectDisposedException) { }

        if (_worker.IsAlive && !ReferenceEquals(Thread.CurrentThread, _worker))
        {
            try { _worker.Join(3_000); } catch { /* 退出中 */ }
        }
    }

    /// <summary>自测用：等队列跑空（<c>show</c> / <c>serve</c> 模式下动作没结束时会等到超时）。</summary>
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

    /// <summary>整份状态快照（宿主回写 / 关窗结果）。</summary>
    internal Dictionary<string, Value> Snapshot()
    {
        lock (_gate) return new Dictionary<string, Value>(_values, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>事件注入变量：子动作里能用 <c>uiValue</c> / <c>uiKey</c> 这些，不必自己从状态里翻。</summary>
    internal static Dictionary<string, Value> Injected(UiEvent uiEvent) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["uiControl"] = Value.FromText(uiEvent.Control ?? ""),
            ["uiKind"] = Value.FromText(uiEvent.Kind ?? ""),
            ["uiValue"] = uiEvent.Value ?? Value.Empty,
            ["uiIndex"] = Value.FromNumber(uiEvent.Index),
            ["uiFiles"] = Value.FromList(
                (uiEvent.Files ?? new List<string>()).Select(Value.FromText)),
            ["uiKey"] = Value.FromText(uiEvent.Key ?? ""),
        };

    private void Loop()
    {
        while (true)
        {
            try { _signal.Wait(); }
            catch (ObjectDisposedException) { return; }

            if (Volatile.Read(ref _stopping) != 0) return;

            UiEvent? uiEvent;
            lock (_queueGate)
            {
                uiEvent = TakeNextLocked();
                if (uiEvent != null) _executing = 1;
            }

            if (uiEvent == null) continue;

            try
            {
                Handle(uiEvent);
                Interlocked.Increment(ref _executed);
                Volatile.Write(ref _lastKind, uiEvent.Kind);
                uiEvent.Done?.TrySetResult(null);
            }
            catch (OperationCanceledException ex)
            {
                uiEvent.Done?.TrySetException(ex);
                Stop();
                return;
            }
            catch (ActionAbortedException ex)
            {
                uiEvent.Done?.TrySetException(ex);
                Stop();
                return;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Ui", $"界面事件「{uiEvent.Kind}」执行失败：{ex.Message}");
                ReportFailure(uiEvent, ex);
                uiEvent.Done?.TrySetResult(ex);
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
    private UiEvent? TakeNextLocked()
    {
        if (_urgent.Count > 0) return _urgent.Dequeue();

        if (_coalesced.Count > 0)
        {
            string key = _coalesced.Keys.First();
            UiEvent next = _coalesced[key];
            _coalesced.Remove(key);
            return next;
        }

        if (_tick != null)
        {
            UiEvent next = _tick;
            _tick = null;
            return next;
        }

        return null;
    }

    private static bool IsCoalescable(string kind) => kind.ToLowerInvariant() switch
    {
        "textchanged" or "valuechanged" or "selectionchanged" or "mousewheel" or "change" => true,
        _ => false,
    };

    private static string CoalesceKey(UiEvent uiEvent) =>
        uiEvent.Kind + "|" + (uiEvent.Control ?? "") + "|" + (uiEvent.Action ?? "");

    /// <summary>把失败送到宿主（定时事件每下都炸时不刷屏：同一条 3 秒内只报一次）。</summary>
    private void ReportFailure(UiEvent uiEvent, Exception ex)
    {
        string message = $"「{uiEvent.Kind}」事件执行失败：{ex.Message}";
        long now = Environment.TickCount64;

        if (string.Equals(message, _lastError, StringComparison.Ordinal) && now - _lastErrorAt < 3_000)
            return;

        _lastError = message;
        _lastErrorAt = now;
        _host.ReportError(message);
    }

    private void Handle(UiEvent uiEvent)
    {
        string action = (uiEvent.Action ?? "").Trim();

        if (uiEvent.Kind == "tick")
        {
            string slug = action.Length > 0 ? action : _tickAction;
            if (slug.Length > 0) RunSub(slug, uiEvent);
            return;
        }

        if (action.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            _host.CloseSelf("action");
            return;
        }

        if (action.StartsWith("close:", StringComparison.OrdinalIgnoreCase))
        {
            string key = action[6..].Trim();
            if (key.Length == 0) _host.CloseSelf("action");
            else _host.CloseKey(key, "action");
            return;
        }

        if (action.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
        {
            RunSub(action[4..], uiEvent);
            return;
        }

        if (action.StartsWith("set:", StringComparison.OrdinalIgnoreCase))
        {
            Set(action[4..]);
            return;
        }
    }

    /// <summary>
    /// 事件子动作跑在哪份运行状态上：动作还在跑就用它（轨迹 / 预算 / 停止跟着动作走）；
    /// 动作已经结束就换成会话自己的那份——令牌归会话，动作收尾不会把它带走。
    /// </summary>
    private ActionRunState StateForEvent()
    {
        if (!_state.Finished) return _state;

        return _eventState ??= new ActionRunState(new ActionRunOptions
        {
            Token = _events.Token,
            CursorX = _state.CursorX,
            CursorY = _state.CursorY,
            RunId = _state.Options.RunId,
            ActionId = _state.Options.ActionId,
            AncestorActionIds = _state.Options.AncestorActionIds,
            AncestorRunIds = _state.Options.AncestorRunIds,
            IsTrial = _state.Options.IsTrial,
            Log = _state.Options.Log,
            // 窗口开着的时候 tick 几秒一条：界面事件不该把动作那次运行的步数 / 时长预算耗光。
            Budget = new RunBudget { Unlimited = true },
        }, _state.Program);
    }

    private void RunSub(string slug, UiEvent uiEvent)
    {
        slug = (slug ?? "").Trim();
        if (slug.Length == 0) return;

        // 动作还没跑完时事件只排队。队列里已经取出来的这一条也先等着，
        // 避免事件子动作和步骤线程同时碰 SubActionDepth / 慢步骤 / 取消状态。
        if (_waitForFinish && !_state.Finished
            && !_state.WaitFinished(() => Volatile.Read(ref _stopping) != 0))
            return;

        // 动作已经结束就换会话自己的运行状态：那次运行的令牌已经 Dispose，
        // 再拿它跑子动作只会报「CancellationTokenSource has been disposed」。
        ActionRunState runState = StateForEvent();

        // 动作内 id 与名字都认（id 优先）；重名直接失败，不猜。
        SubActionDef? def;
        try
        {
            def = _engine.ResolveSubActionRef(runState, slug);
        }
        catch (ActionException ex)
        {
            AppLog.Warn("Ui", $"界面事件子动作解析失败：{ex.Message}");
            _host.ReportError(ex.Message);
            return;
        }

        if (def == null)
        {
            AppLog.Warn("Ui", $"界面事件找不到子动作：{slug}");
            return;
        }

        // 宿主侧界面才是用户改值的源头（拖框、输入框、选中项）：事件带的整份状态先并回来，
        // 否则子动作读到的永远是会话里的旧值（裁剪总拿到 0,0,1,1 就是这个原因）。
        if (uiEvent.State is { Count: > 0 } eventState)
        {
            lock (_gate)
                foreach (KeyValuePair<string, Value> pair in eventState)
                    _values[pair.Key] = pair.Value;
        }

        // 事件子动作的「同名变量」全部从界面状态带入（输入只读、输出合并回去）；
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

        foreach (KeyValuePair<string, Value> pair in Injected(uiEvent))
            if (declared.Contains(pair.Key)) args[pair.Key] = pair.Value;

        Dictionary<string, Value> outputs = _engine.RunSubActionWithInputs(runState, def.Id, args);

        // 没有输出就没有状态变化：别回发整份状态（键盘事件这类高频事件不值得每下都走一遍链路）。
        if (outputs.Count == 0) return;

        lock (_gate)
            foreach (KeyValuePair<string, Value> pair in outputs)
                _values[pair.Key] = pair.Value;

        _host.Patch(Snapshot());
    }

    private void Set(string expression)
    {
        expression ??= "";
        int equals = expression.IndexOf('=');
        string key = equals < 0 ? expression.Trim() : expression[..equals].Trim();
        string raw = equals < 0 ? "" : expression[(equals + 1)..];
        if (key.Length == 0) return;

        lock (_gate) _values[key] = UiValueMap.InferText(raw);
        _host.Patch(Snapshot());
    }
}
