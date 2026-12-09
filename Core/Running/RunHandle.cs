using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core.Actions;

namespace LTools.Core.Running;

/// <summary>一次运行的对外状态（句柄 / 运行列表 / 接口共用）。</summary>
public enum RunStatus
{
    /// <summary>还在运行队列里。</summary>
    queued,

    /// <summary>已经开跑。</summary>
    running,

    /// <summary>正常结束。</summary>
    done,

    /// <summary>被停止（用户 / flow.stop / 预算 / 父运行）。</summary>
    stopped,

    /// <summary>失败。</summary>
    failed,

    /// <summary>还没开跑就被撤掉（队列被清 / 父运行停止）。</summary>
    cancelled,
}

/// <summary>
/// 一次运行的可等待句柄：<c>runId</c>、状态、结果摘要与完成信号。
/// </summary>
/// <remarks>
/// <para>
/// 只在提交时创建一次，<c>runId</c> 跟着它走到结束；排队 / 直接开跑 / 取消都改这一份状态，
/// 不另造第二份运行标识。
/// </para>
/// <para>
/// 结果摘要**不带 Variables**：句柄会被保留 10 分钟给接口 / <c>run.wait</c> 查，
/// 大对象留在这里会把内存拖住。需要变量的是 AI 的 <c>ltools_run_output</c>，它自己另存。
/// </para>
/// </remarks>
public sealed class RunHandle
{
    private int _status;
    private int _reason;
    private int _pins;

    internal RunHandle(string runId, string actionId, string label, string? parentRunId,
        IReadOnlyList<string>? ancestorActionIds, RunStatus status, RunSource source = RunSource.Manual,
        bool resident = false, IReadOnlyList<string>? outputKeys = null)
    {
        RunId = runId;
        ActionId = actionId;
        Label = label;
        ParentRunId = parentRunId;
        AncestorActionIds = ancestorActionIds ?? Array.Empty<string>();
        Source = source;
        Resident = resident;
        _outputKeys = outputKeys ?? Array.Empty<string>();
        StartedTick = Environment.TickCount64;
        _status = (int)status;
    }

    private readonly IReadOnlyList<string> _outputKeys;

    public string RunId { get; }

    public string ActionId { get; }

    /// <summary>这次运行是谁发起的（不动判定，只用于运行历史 / 值守识别）。</summary>
    public RunSource Source { get; }

    /// <summary>这次是不是常驻运行（试运行永远 false，哪怕动作声明了常驻）。</summary>
    public bool Resident { get; }

    /// <summary>显示名（同一动作的第 2 份带 <c>#2</c>）。开跑时才定稿。</summary>
    public string Label { get; private set; }

    /// <summary>父运行的 <c>runId</c>；顶层运行为 null。</summary>
    public string? ParentRunId { get; }

    /// <summary>从顶层到父运行的 ActionId 链；成环与深度校验用。</summary>
    public IReadOnlyList<string> AncestorActionIds { get; }

    public long StartedTick { get; }

    public long FinishedTick { get; private set; }

    public RunStatus Status => (RunStatus)Volatile.Read(ref _status);

    public RunStopReason StopReason => (RunStopReason)Volatile.Read(ref _reason);

    public bool Completed { get; private set; }

    public bool Stopped { get; private set; }

    public string? Error { get; private set; }

    public ActionErrorKind ErrorKind { get; private set; }

    public int Steps { get; private set; }

    public long ElapsedMs { get; private set; }

    /// <summary>
    /// 这次运行**声明为 output** 的变量最终值（<c>run.wait</c> 的 <c>outputs</c>）。
    /// 没声明输出时为空字典；只在完成时从结果里摘这些名字，别把整份变量表挂 10 分钟。
    /// 单个值超过 <see cref="MaxOutputChars"/> 时截断成文本并注明：句柄要留约 10 分钟，
    /// 一个几十 MB 的列表输出能把内存吃光，而调用方真正需要的通常只是开头。
    /// </summary>
    public IReadOnlyDictionary<string, Value> Outputs { get; private set; } =
        new Dictionary<string, Value>();

    /// <summary>单个输出值挂到句柄上的上限（字符，按 JSON 表示算）。</summary>
    private const int MaxOutputChars = 32 * 1024;

    /// <summary>完成信号：<see cref="Wait"/> 与 SSE / 值守只等它，不轮询。</summary>
    internal ManualResetEventSlim Done { get; } = new(false);

    public bool IsFinished =>
        Status is RunStatus.done or RunStatus.stopped or RunStatus.failed or RunStatus.cancelled;

    /// <summary>被 <c>run.wait</c> 钉住的结果不参与 TTL / 上限淘汰。</summary>
    public bool IsPinned => Volatile.Read(ref _pins) > 0;

    internal void SetLabel(string label) => Label = label;

    /// <summary>
    /// 超过 <see cref="MaxOutputChars"/> 的输出截成文本并说明：句柄要留约 10 分钟，
    /// 单个值撑爆内存不值得，调用方一般只看开头。
    /// </summary>
    private static Value Clip(Value value)
    {
        string json;
        try { json = JsonSerializer.Serialize(value); }
        catch { return value; }   // 序列化不了的类型原样留着，别为了限流把值弄丢

        if (json.Length <= MaxOutputChars) return value;

        string text = value.AsText();
        if (text.Length > MaxOutputChars) text = text[..MaxOutputChars];
        return Value.FromText(text + $"\n…（输出超过 {MaxOutputChars / 1024} KB，已截断）");
    }

    /// <summary>排队 → 开跑。</summary>
    internal void MarkRunning()
    {
        if (Status == RunStatus.running) return;
        Volatile.Write(ref _status, (int)RunStatus.running);
    }

    /// <summary>第一次结束生效；重复 Complete（例如线程启动失败后又走 finally）直接忽略。</summary>
    internal void Complete(RunStatus status, RunStopReason reason, ActionRunResult? result)
    {
        if (IsFinished) return;

        Completed = result?.Completed ?? false;
        Stopped = result?.Stopped ?? false;
        Error = result?.Error;
        ErrorKind = result?.ErrorKind ?? ActionErrorKind.unknown;
        Steps = result?.Steps ?? 0;
        ElapsedMs = result != null
            ? (long)result.Elapsed.TotalMilliseconds
            : Math.Max(0, Environment.TickCount64 - StartedTick);

        if (result?.Variables is { } variables && _outputKeys.Count > 0)
        {
            var outputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in _outputKeys)
                if (variables.TryGetValue(key, out Value? value) && value != null)
                    outputs[key] = Clip(value);
            Outputs = outputs;
        }
        else
        {
            Outputs = new Dictionary<string, Value>();
        }

        Volatile.Write(ref _reason, (int)reason);
        FinishedTick = Environment.TickCount64;
        Volatile.Write(ref _status, (int)status);

        try { Done.Set(); } catch { /* 已释放 */ }
    }

    /// <summary>
    /// 等它结束；返回 false = 超时或被 <paramref name="token"/> 叫醒（目标还没结束）。
    /// 等待者自己拥有唤醒事件，不直接拿 <see cref="CancellationToken"/> 的 WaitHandle，避免 CTS 释放竞态。
    /// </summary>
    public bool Wait(TimeSpan timeout, CancellationToken token)
    {
        if (Done.IsSet) return true;
        if (token.IsCancellationRequested) return false;

        using var wake = new ManualResetEventSlim(false);
        using var registration = token.Register(static state =>
        {
            try { ((ManualResetEventSlim)state!).Set(); } catch { /* 已释放 */ }
        }, wake);

        int index = WaitHandle.WaitAny(new[] { Done.WaitHandle, wake.WaitHandle }, timeout);
        return index == 0;
    }

    /// <summary>
    /// 异步等待（本地接口 <c>wait=true</c> 用）：不占调用线程，超时 / 取消都返回 false。
    /// </summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken token)
    {
        if (Done.IsSet) return Task.FromResult(true);
        if (token.IsCancellationRequested) return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(
            Done.WaitHandle,
            static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut),
            tcs, timeout, executeOnlyOnce: true);
        CancellationTokenRegistration cancel = token.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false), tcs);

        _ = tcs.Task.ContinueWith(_ =>
        {
            registration.Unregister(null);
            cancel.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        return tcs.Task;
    }

    /// <summary>给 <c>run.wait</c> 用：结果在等待期间不被淘汰。</summary>
    public IDisposable Pin()
    {
        Interlocked.Increment(ref _pins);
        return new PinScope(this);
    }

    private sealed class PinScope : IDisposable
    {
        private RunHandle? _handle;

        public PinScope(RunHandle handle) => _handle = handle;

        public void Dispose()
        {
            RunHandle? handle = Interlocked.Exchange(ref _handle, null);
            if (handle != null) Interlocked.Decrement(ref handle._pins);
        }
    }
}
