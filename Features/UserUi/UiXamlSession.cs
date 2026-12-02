using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.UserUi;

/// <summary>
/// 一扇用户窗口的执行器侧会话：事件队列 + 一个串行 worker。
/// </summary>
/// <remarks>
/// <para>
/// 窗口事件可能在任意线程上到（链路读线程），子动作却必须串行、而且不能和步骤线程
/// 同时碰作用域——所以事件只入队，由这里的 worker 一条一条执行。窗口关闭时
/// 步骤线程先等队列清空再读最终状态，见 <see cref="Stop"/>。
/// </para>
/// <para>
/// 子动作的参数只认它声明为 <c>input</c> 的键：状态里同名的值自动传进去，
/// 另外注入 <c>uiControl</c> / <c>uiKind</c> / <c>uiValue</c> / <c>uiIndex</c> / <c>uiFiles</c>
/// （子动作声明了才收得到）。<c>output</c> 变量的值合并回窗口状态。
/// </para>
/// </remarks>
internal sealed class UiXamlSession
{
    private static readonly ConcurrentDictionary<string, UiXamlSession> All =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ActionEngine _engine;
    private readonly ActionRunState _state;
    private readonly string _sessionId;
    private readonly string _key;
    private readonly string _tickAction;
    private readonly Dictionary<string, Value> _values;
    private readonly object _gate = new();
    private readonly BlockingCollection<UiWindowEvent> _queue = new();
    private readonly Thread _worker;
    private int _stopping;
    private string _lastError = "";
    private long _lastErrorAt;

    public UiXamlSession(StepContext context, string sessionId, string key,
        IReadOnlyDictionary<string, Value> initial, string tickAction)
    {
        _engine = context.Engine;
        _state = context.State;
        _sessionId = sessionId;
        _key = key ?? "";
        _tickAction = tickAction ?? "";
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

    public static UiXamlSession? Find(string sessionId) =>
        All.TryGetValue(sessionId ?? "", out UiXamlSession? session) ? session : null;

    public void Enqueue(UiWindowEvent windowEvent)
    {
        if (Volatile.Read(ref _stopping) != 0) return;

        try { _queue.Add(windowEvent); }
        catch (InvalidOperationException) { /* 队列已经收尾 */ }
    }

    /// <summary>停止会话：不再收事件，等 worker 把已经排队的跑完（最多 3 秒）。</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;

        All.TryRemove(_sessionId, out _);
        try { _queue.CompleteAdding(); } catch { /* 已收尾 */ }

        if (_worker.IsAlive && !ReferenceEquals(Thread.CurrentThread, _worker))
        {
            try { _worker.Join(3_000); } catch { /* 退出中 */ }
        }
    }

    private void Loop()
    {
        // Stop() 只 CompleteAdding：已经入队的事件要跑完（最后一条也可能是用户操作），
        // 队列空了 GetConsumingEnumerable 自己结束。
        foreach (UiWindowEvent windowEvent in _queue.GetConsumingEnumerable())
        {
            try { Handle(windowEvent); }
            catch (OperationCanceledException) { return; }
            catch (ActionAbortedException) { return; }
            catch (Exception ex)
            {
                AppLog.Warn("Ui", $"窗口事件「{windowEvent.Kind}」执行失败：{ex.Message}");
                ReportFailure(windowEvent, ex);
            }
        }
    }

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
