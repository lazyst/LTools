using System.Threading;
using LTools.Core.Running;

namespace LTools.Core.Actions;

/// <summary>运行状态：取消、步数 / 时间预算、错误记录。</summary>
internal sealed class ActionRunState
{
    private readonly ActionRunOptions _options;
    private readonly object _clockGate = new();
    private DateTime _deadline;
    private long _pausedAt;
    private int _pauseDepth;
    private int _steps;
    private int _iterations;
    private int _finished;
    private readonly ManualResetEventSlim _finishedSignal = new(false);

    /// <summary>本次运行已经发过的「只报一次」诊断；键由调用方定（子动作名 + 变量名）。</summary>
    private readonly HashSet<string> _loggedOnce = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _asyncGroupGate = new();
    private readonly List<PendingAsyncGroup> _asyncGroups = new();

    /// <summary>登记一个异步步骤组子运行；归本次运行所有，子动作共享同一份。</summary>
    public void RegisterAsyncGroup(PendingAsyncGroup group)
    {
        lock (_asyncGroupGate) _asyncGroups.Add(group);
    }

    /// <summary>本次运行发起的异步组快照（按启动顺序）。</summary>
    public IReadOnlyList<PendingAsyncGroup> AsyncGroups()
    {
        lock (_asyncGroupGate) return _asyncGroups.ToArray();
    }

    /// <summary>第一个已经结束但状态不是 done 的异步组；没有返回 null。</summary>
    public PendingAsyncGroup? FindFailedAsyncGroup()
    {
        lock (_asyncGroupGate)
        {
            foreach (PendingAsyncGroup group in _asyncGroups)
                if (group.Failed) return group;
            return null;
        }
    }

    /// <summary>
    /// 取消还没结束的异步组子运行（可留下指定的那一项）。收尾失败、停止、预算耗尽、退出都走这里；
    /// 取消本身出错不影响已经决定的结果。
    /// </summary>
    public void CancelAsyncGroups(RunStopReason reason, PendingAsyncGroup? except = null)
    {
        PendingAsyncGroup[] snapshot;
        lock (_asyncGroupGate) snapshot = _asyncGroups.ToArray();
        foreach (PendingAsyncGroup group in snapshot)
        {
            if (ReferenceEquals(group, except) || group.IsFinished) continue;
            try { group.Cancel(reason); }
            catch { /* 取消失败不改变已经决定的结果 */ }
        }
    }

    private readonly IReadOnlyDictionary<string, StepPosition> _positions;

    private readonly int _maxSteps;
    private readonly int _maxIterations;
    private readonly TimeSpan _maxDuration;
    private readonly bool _budgetUnlimited;

    public ActionRunState(ActionRunOptions options, ActionProgram program)
    {
        _options = options;
        Program = program;
        _positions = options.StepPositions ?? StepLocator.Positions(program.Steps);

        RunBudget? budget = options.Budget;
        _budgetUnlimited = budget?.Unlimited == true;
        _maxSteps = budget == null ? options.MaxSteps : budget.RemainingSteps;
        _maxIterations = budget == null ? options.MaxLoopIterations : budget.RemainingIterations;
        _maxDuration = budget == null ? options.MaxDuration : budget.RemainingDuration;
        _deadline = DateTime.UtcNow + _maxDuration;
    }

    /// <summary>本次运行的动作（子动作解析用）。</summary>
    public ActionProgram Program { get; }

    /// <summary>步骤路径 → 位置（并行分支的子运行直接沿用父运行这份，保证标签一致）。</summary>
    public IReadOnlyDictionary<string, StepPosition> Positions => _positions;

    /// <summary>按路径查这一步的位置（轨迹 / 日志里的 <c>#5 · 满足时 › 第 1 个</c>）。</summary>
    public bool TryGetPosition(string path, out StepPosition position) =>
        _positions.TryGetValue(path, out position!);

    public ActionRunOptions Options => _options;

    /// <summary>当前子动作调用深度。</summary>
    public int SubActionDepth { get; set; }

    /// <summary>
    /// 本次运行只提醒一次的运行期告警（同一个子动作反复调用不刷屏）。走 <see cref="ActionRunOptions.Warn"/>，
    /// 没接就退回诊断日志；两样都没有时什么也不做。
    /// </summary>
    internal void WarnOnce(string key, string message)
    {
        Action<string>? report = _options.Warn ?? _options.Log;
        if (report == null) return;

        lock (_loggedOnce)
        {
            if (!_loggedOnce.Add(key ?? message)) return;
        }

        try { report(message); }
        catch { /* 日志回调自己出错不影响动作 */ }
    }

    public CancellationToken Token => _options.Token;

    /// <summary>
    /// 动作主体已经跑完（成功 / 失败 / 停止都算）。<c>show</c> 模式的 <c>ui.xaml</c> 窗口靠它放行事件：
    /// 动作还在跑时事件只排队，避免事件子动作和步骤线程同时碰同一份运行状态。
    /// </summary>
    internal bool Finished => Volatile.Read(ref _finished) != 0;

    /// <summary>动作执行收尾：放行等待中的窗口事件，并让之后的子动作不再受单次运行时长限制。</summary>
    internal void MarkFinished()
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _finishedSignal.Set();
    }

    /// <summary>等动作结束；<paramref name="stopped"/> 返回 true（窗口关闭 / 停止）时提前返回 false。</summary>
    internal bool WaitFinished(Func<bool> stopped)
    {
        while (Volatile.Read(ref _finished) == 0)
        {
            if (stopped()) return false;
            _finishedSignal.Wait(20);
        }

        return !stopped();
    }

    public int CursorX => _options.CursorX;

    public int CursorY => _options.CursorY;

    public int MaxLoopIterations =>
        _options.Unlimited || _budgetUnlimited ? int.MaxValue : _maxIterations;

    public int StepCount => _steps;

    /// <summary>
    /// 此刻还剩多少预算（并行分支开跑时抄给子运行）。常驻 / 预算不限时返回
    /// <see cref="RunBudget.Unlimited"/>。
    /// </summary>
    public RunBudget RemainingBudget()
    {
        if (_options.Unlimited || _budgetUnlimited) return new RunBudget { Unlimited = true };

        TimeSpan left;
        lock (_clockGate) left = _deadline - DateTime.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;

        return new RunBudget
        {
            RemainingDuration = left,
            RemainingSteps = Math.Max(0, _maxSteps - _steps),
            RemainingIterations = Math.Max(0, MaxLoopIterations - _iterations),
        };
    }

    /// <summary>正在等用户操作（<c>ui.xaml</c> 窗口 / 参数框）：这段时间不属于动作的执行时间。</summary>
    public bool IsWaitingForUser
    {
        get { lock (_clockGate) return _pauseDepth > 0; }
    }

    /// <summary>
    /// 进入「等用户」阶段：暂停运行时长与慢步骤计时，并通知运行侧（<see cref="ActionRunOptions.OnUserWait"/>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 单次运行有 30 分钟上限；用户把窗口开着去泡茶不该算进动作自己的时长，也不该被报成「慢步骤」。
    /// 暂停期间 <see cref="EnterStep"/> / <see cref="EnterIteration"/> 不判超时；
    /// 恢复时把暂停时长补回截止时间，并把每个慢步骤帧的起点往后挪同样的时长。
    /// </para>
    /// <para>返回的作用域可以嵌套（<c>using</c> 释放）；只有最外层切换才回调。</para>
    /// </remarks>
    public IDisposable WaitForUser()
    {
        bool entered;
        lock (_clockGate)
        {
            entered = _pauseDepth++ == 0;
            if (entered) _pausedAt = Environment.TickCount64;
        }

        if (entered)
        {
            // 记下「此刻已经存在的帧」：恢复时只把这些帧的起点后移，等待期间才开始的事件子动作不挪。
            lock (_slowLock) _pauseFrameLimit = _frameSeq;
            NotifyUserWait(true);
        }

        return new UserWaitScope(this);
    }

    private void EndUserWait()
    {
        long paused = 0;
        long frameLimit = 0;
        bool exited;
        lock (_clockGate)
        {
            if (_pauseDepth == 0) return;
            if (--_pauseDepth > 0) return;

            exited = true;
            if (_pausedAt != 0)
            {
                frameLimit = _pauseFrameLimit;
                paused = Environment.TickCount64 - _pausedAt;
                _pausedAt = 0;
                if (paused > 0) _deadline = _deadline.AddMilliseconds(paused);
            }
        }

        if (paused > 0)
        {
            lock (_slowLock)
            {
                for (int i = 0; i < _slowFrames.Count; i++)
                    if (_slowFrames[i].Seq <= frameLimit)
                        _slowFrames[i] = _slowFrames[i] with { Started = _slowFrames[i].Started + paused };
            }
        }

        if (exited) NotifyUserWait(false);
    }

    private void NotifyUserWait(bool waiting)
    {
        try { _options.OnUserWait?.Invoke(waiting); }
        catch { /* 提示失败不该影响运行 */ }
    }

    private sealed class UserWaitScope : IDisposable
    {
        private ActionRunState? _owner;

        public UserWaitScope(ActionRunState owner) => _owner = owner;

        public void Dispose()
        {
            ActionRunState? owner = _owner;
            _owner = null;
            owner?.EndUserWait();
        }
    }

    /// <summary>是否已经超过单次运行上限（常驻运行 / 暂停期间 / 动作已跑完的事件窗口永远返回 false）。</summary>
    private bool DeadlineExpired()
    {
        if (_options.Unlimited || _budgetUnlimited || Finished) return false;
        lock (_clockGate)
        {
            if (_pauseDepth > 0) return false;
            return DateTime.UtcNow > _deadline;
        }
    }

    public string LastError { get; private set; } = "";

    /// <summary>最近一次被「失败继续」吞掉的错误：位置、动作单元名、性质（<c>flow.lastErrorStep</c> 用）。</summary>
    public string LastErrorLabel { get; private set; } = "";

    public string LastErrorUnit { get; private set; } = "";

    public ActionErrorKind LastErrorKind { get; private set; } = ActionErrorKind.unknown;

    /// <summary>最近一次失败所在的步骤位置（<c>#3 · 否则 › 第 1 个</c>），由 <see cref="ActionEngine"/> 写入。</summary>
    public string? FailedStepLabel { get; set; }

    /// <summary>「从选中行开始」：还没走到起点时返回 true（跳过这一步）。只认第一个命中的路径。</summary>
    public bool ShouldSkip(string path)
    {
        string? start = _options.StartPath;
        if (Started || string.IsNullOrEmpty(start)) return false;
        if (!string.Equals(path, start, StringComparison.Ordinal)) return true;
        Started = true;
        return false;
    }

    /// <summary>到了 <see cref="ActionRunOptions.StopBeforePath"/> 就正常收尾（分步真跑用）。</summary>
    public bool ShouldStopBefore(string path)
    {
        string? stop = _options.StopBeforePath;
        if (string.IsNullOrEmpty(stop) || !string.Equals(path, stop, StringComparison.Ordinal)) return false;
        StopBeforeHit = true;
        return true;
    }

    /// <summary>是否已经越过 <see cref="ActionRunOptions.StartPath"/>。</summary>
    public bool Started { get; private set; }

    /// <summary>是否命中了 <see cref="ActionRunOptions.StopBeforePath"/>。</summary>
    public bool StopBeforeHit { get; private set; }

    // ============ 慢步骤看门狗 ============

    private readonly object _slowLock = new();
    private readonly List<StepFrame> _slowFrames = new();
    private readonly HashSet<string> _slowReported = new(StringComparer.Ordinal);
    private long _frameSeq;
    private long _pauseFrameLimit;

    private readonly record struct StepFrame(string Path, string Label, string UnitKey, string UnitName,
        long Started, long Seq);

    /// <summary>
    /// 进入一步（用于慢步骤看门狗）；嵌套调用（子动作）只报最里面那一步。
    /// 没开看门狗时不做任何记录。
    /// </summary>
    public void PushStep(string path, string label, IStepUnit unit)
    {
        if (_options.Unlimited || _budgetUnlimited) return;
        if (_options.OnSlowStep == null || _options.SlowStepWarn <= TimeSpan.Zero) return;

        lock (_slowLock)
            _slowFrames.Add(new StepFrame(path, label, unit.Spec.Key, unit.Spec.Name,
                Environment.TickCount64, ++_frameSeq));
    }

    /// <summary>离开一步。</summary>
    public void PopStep()
    {
        lock (_slowLock)
        {
            if (_slowFrames.Count > 0) _slowFrames.RemoveAt(_slowFrames.Count - 1);
        }
    }

    /// <summary>起一个 1 秒计时器查「这一步是不是太久了」；没开看门狗时返回 null。</summary>
    public IDisposable? StartSlowWatch()
    {
        if (_options.Unlimited || _budgetUnlimited) return null;
        if (_options.OnSlowStep == null || _options.SlowStepWarn <= TimeSpan.Zero) return null;

        // 心跳 1 秒：阈值默认 30 秒，所以发现延迟最多 1 秒左右，不会因为「每 32 步才看一次钟」而漏掉。
        return new Timer(_ => CheckSlowStep(), null, dueTime: 1000, period: 1000);
    }

    private void CheckSlowStep()
    {
        // 等用户的时候不算慢：帧起点在恢复时统一后移，别在这里报「卡住了」。
        if (IsWaitingForUser) return;
        if (Interlocked.CompareExchange(ref _watchdogPause, 0, 0) > 0) return;

        SlowStepInfo info;
        lock (_slowLock)
        {
            if (_slowFrames.Count == 0) return;

            StepFrame frame = _slowFrames[^1];
            TimeSpan elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - frame.Started);
            if (elapsed < _options.SlowStepWarn) return;

            // 同一路径（循环里的同一行）每次运行只报一次，别 30 秒后每秒刷一条。
            if (!_slowReported.Add(frame.Path)) return;

            info = new SlowStepInfo(frame.Path, frame.Label, frame.UnitKey, frame.UnitName, elapsed);
        }

        try { _options.OnSlowStep?.Invoke(info); }
        catch { /* 提示失败不该毁掉动作 */ }
    }

    public void EnterStep()
    {
        if (Token.IsCancellationRequested)
            throw new ActionAbortedException("已停止", userCancelled: true);

        _steps++;
        if (!_options.Unlimited && !_budgetUnlimited && _steps > _maxSteps)
            throw new ActionAbortedException($"执行步数超过上限（{_maxSteps} 步），已自动停止",
                stopReason: RunStopReason.budget);

        // 每 32 步检查一次时钟，避免热循环里频繁取时间。
        if ((_steps & 31) == 0 && DeadlineExpired())
            throw new ActionAbortedException(
                $"执行时间超过上限（{_maxDuration.TotalMinutes:0} 分钟），已自动停止",
                stopReason: RunStopReason.budget);

        _options.StepStarted?.Invoke(_steps);
    }

    /// <summary>进入循环的一轮：只做取消与时间检查，不计步骤数。</summary>
    public void EnterIteration()
    {
        if (Token.IsCancellationRequested)
            throw new ActionAbortedException("已停止", userCancelled: true);

        if ((++_iterations & 31) == 0 && DeadlineExpired())
            throw new ActionAbortedException(
                $"执行时间超过上限（{_maxDuration.TotalMinutes:0} 分钟），已自动停止",
                stopReason: RunStopReason.budget);
    }

    /// <summary>
    /// 立即检查一次预算与取消（<c>run.wait</c> 这种整段等待的单元用；比 EnterStep 的每 32 步一次更及时）。
    /// </summary>
    public void CheckBudget()
    {
        if (Token.IsCancellationRequested)
            throw new ActionAbortedException("已停止", userCancelled: true);

        if (_options.Unlimited || _budgetUnlimited) return;

        if (_steps > _maxSteps)
            throw new ActionAbortedException($"执行步数超过上限（{_maxSteps} 步），已自动停止",
                stopReason: RunStopReason.budget);

        if (DeadlineExpired())
            throw new ActionAbortedException(
                $"执行时间超过上限（{_maxDuration.TotalMinutes:0} 分钟），已自动停止",
                stopReason: RunStopReason.budget);
    }

    /// <summary>
    /// 临时不报慢步骤（等着另一个运行结束不算「卡住」）；**不暂停运行时长预算**。
    /// </summary>
    public IDisposable PauseSlowWatch()
    {
        Interlocked.Increment(ref _watchdogPause);
        return new WatchPauseScope(this);
    }

    private int _watchdogPause;

    private sealed class WatchPauseScope : IDisposable
    {
        private ActionRunState? _owner;

        public WatchPauseScope(ActionRunState owner) => _owner = owner;

        public void Dispose()
        {
            ActionRunState? owner = Interlocked.Exchange(ref _owner, null);
            if (owner != null) Interlocked.Decrement(ref owner._watchdogPause);
        }
    }

    public bool Wait(int milliseconds)
    {
        if (milliseconds <= 0) return !Token.IsCancellationRequested;
        return !Token.WaitHandle.WaitOne(milliseconds);
    }

    public void RecordError(IStepUnit unit, Exception ex, string label = "")
    {
        LastError = ex.Message;
        LastErrorLabel = label;
        LastErrorUnit = unit.Spec.Name;
        LastErrorKind = ActionErrors.KindOf(ex);
        _options.Log?.Invoke($"「{unit.Spec.Name}」失败但继续：{ex.Message}");
    }
}
