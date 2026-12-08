using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.UserUi;

/// <summary>
/// 一扇用户窗口的执行器侧会话：把窗口事件转成通用界面事件，交给 <see cref="UiEventSession"/>。
/// </summary>
/// <remarks>
/// <para>
/// 队列 / 合并 / 子动作执行 / 状态这一套与 <c>ui.web</c> 共用（见 <see cref="UiEventSession"/>），
/// 这里只剩「窗口特有的那点事」：会话表（按 <see cref="SessionId"/> 找窗口）、
/// 以及把状态回写 / 报错 / 关闭转成 <c>ui.window.*</c> 链路命令。
/// </para>
/// <para>
/// 窗口在宿主（<c>UiHost.exe</c>）渲染，事件逻辑在提权执行器里跑；窗口事件可能在链路读线程上到，
/// 所以只入队，由 worker 串行执行。
/// </para>
/// </remarks>
internal sealed class UiXamlSession
{
    /// <summary>优先队列上限，与通用会话一致。</summary>
    internal const int MaxUrgent = UiEventSession.MaxUrgent;

    private static readonly ConcurrentDictionary<string, UiXamlSession> All =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly UiEventSession _core;
    private readonly string _sessionId;
    private readonly string _key;

    public UiXamlSession(StepContext context, string sessionId, string key,
        IReadOnlyDictionary<string, Value> initial, string tickAction, bool waitForFinish = false)
    {
        _sessionId = sessionId;
        _key = key ?? "";

        _core = new UiEventSession(context.Engine, context.State,
            "ui.xaml-" + (sessionId.Length > 8 ? sessionId[..8] : sessionId),
            initial, tickAction, waitForFinish, new BridgeHost(sessionId));

        All[sessionId] = this;
    }

    public string SessionId => _sessionId;

    public string Key => _key;

    /// <summary>自测用：已经执行过的事件数。</summary>
    internal int Executed => _core.Executed;

    /// <summary>自测用：因为优先队列满了被丢掉的事件数。</summary>
    internal int Dropped => _core.Dropped;

    /// <summary>自测用：最后一条执行完的事件种类（验证 tick 让路）。</summary>
    internal string LastKind => _core.LastKind;

    /// <summary>自测用：还没开始执行的事件数（优先 + 合并 + tick）。</summary>
    internal int Pending => _core.Pending;

    public static UiXamlSession? Find(string sessionId) =>
        All.TryGetValue(sessionId ?? "", out UiXamlSession? session) ? session : null;

    /// <summary>链路断开：宿主没了，窗口也就没了。丢掉排队事件，只等正在执行的那条。</summary>
    internal static void StopAll()
    {
        foreach (UiXamlSession session in All.Values.ToList())
        {
            UiXamlSession target = session;
            _ = Task.Run(target.Stop);
        }
    }

    public void Enqueue(UiWindowEvent windowEvent)
    {
        if (windowEvent == null) return;
        _core.Enqueue(ToEvent(windowEvent));
    }

    /// <summary>停止会话：不再收事件，丢掉还没开始跑的，只等正在执行的那条（最多 3 秒）。</summary>
    public void Stop()
    {
        All.TryRemove(_sessionId, out _);
        _core.Stop();
    }

    /// <summary>自测用：等队列跑空（<c>show</c> 模式下动作没结束时会等到超时）。</summary>
    internal bool Drain(int timeoutMs = 5_000) => _core.Drain(timeoutMs);

    internal Dictionary<string, Value> Snapshot() => _core.Snapshot();

    internal static Dictionary<string, Value> Injected(UiWindowEvent windowEvent) =>
        UiEventSession.Injected(ToEvent(windowEvent));

    private static UiEvent ToEvent(UiWindowEvent windowEvent) =>
        new(windowEvent.Kind, windowEvent.Control, windowEvent.Action, windowEvent.Value,
            windowEvent.Index, windowEvent.Files, windowEvent.State, windowEvent.Key);

    /// <summary>把通用会话的回调转成窗口链路命令。</summary>
    private sealed class BridgeHost : IUiEventHost
    {
        private readonly string _sessionId;

        public BridgeHost(string sessionId) => _sessionId = sessionId;

        public void Patch(IReadOnlyDictionary<string, Value> state) =>
            UiXamlBridge.Patch(_sessionId,
                new Dictionary<string, Value>(state, StringComparer.OrdinalIgnoreCase));

        public void ReportError(string message) => UiXamlBridge.ReportError(_sessionId, message);

        public void CloseSelf(string reason) => UiXamlBridge.CloseSession(_sessionId, reason);

        public void CloseKey(string key, string reason) => UiXamlBridge.CloseKey(key, reason);
    }
}
