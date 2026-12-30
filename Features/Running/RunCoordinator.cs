using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;

namespace LTools.Features.Running;

/// <summary>
/// 运行的唯一入口：准入 → 开专用线程 / 排队 / 拒绝；出队；停止。见 <c>docs/runtime.md</c>。
/// </summary>
/// <remarks>
/// <para>
/// 钩子 / 面板 / 悬浮 / 托盘 / 自动触发全部只调 <see cref="SubmitAction"/>；「能不能开」的判定
/// 只在 <see cref="RunAdmission"/>，本类不重复判。
/// </para>
/// <para>
/// 每个运行一条**专用线程**（不是线程池）：引擎是同步阻塞的，32 条 <c>Task.Run</c> 会把线程池
/// 的阻塞线程占满，配置写入 / 别的 <c>Task.Run</c> 会跟着变慢。
/// </para>
/// <para>
/// 句柄（<see cref="RunHandle"/>）在提交时就建好：排队、开跑、取消改的都是同一份，不另生成 runId。
/// 子运行（<c>run.start</c> / 并行分支）只在「并发」档且有空位时开跑，**永不排队**。
/// </para>
/// </remarks>
internal static class RunCoordinator
{
    /// <summary>真实动作的提交（内置功能不走这里）。</summary>
    public static RunSubmission SubmitAction(ActionDto action, int cursorX, int cursorY,
        IReadOnlyDictionary<string, Value>? initialVariables, RunSource source,
        bool allowResident = false, string? scriptEntry = null)
    {
        if (action?.Program == null)
        {
            string name = action?.Name ?? "动作";
            AppLog.Error("Flow", $"动作「{name}」没有动作体");
            ToastService.Show($"「{name}」没有动作体，无法运行", "动作失败",
                ToastService.LongMs, ToastKind.error, key: "run:noBody",
                onClick: AutomationRunner.OpenLogsFolder, actionText: "查看日志");
            return RunSubmission.Rejected;
        }

        var job = new RunJob
        {
            Program = action.Program,
            Name = action.Name,
            ActionId = action.Id,
            InitialVariables = initialVariables,
            Source = source,
            Resident = action.Program.Resident,
            AllowResident = allowResident,
            Notify = true,
            CursorX = cursorX,
            CursorY = cursorY,
            // 菜单方法（[ActionMenu]）本来就不该问参数：与 Main 的参数表单无关。
            NeedsAsk = string.IsNullOrWhiteSpace(scriptEntry)
                       && initialVariables == null && ActionParams.InputsOf(action.Program).Count > 0,
            ScriptEntry = (scriptEntry ?? "").Trim(),
        };

        return SubmitCore(job).Submission;
    }

    /// <summary>试运行（编辑器 / MCP / 子动作）：忙时直接拒，不排队，整段独占输入。</summary>
    public static bool SubmitTrial(RunJob job, out string? error)
    {
        error = null;

        lock (StartGate)
        {
            if (RunningActions.Count > 0 || ResidentActions.IsAny)
            {
                error = ResidentActions.IsAny && RunningActions.Count == 0
                    ? "已有常驻动作正在运行，先停掉再试运行"
                    : "已有动作正在运行，先等它结束或按停止";
                return false;
            }

            return StartNow(job, null, exclusiveInput: true).Submission == RunSubmission.Started;
        }
    }

    /// <summary>准入后的分流：开跑 / 排队 / 拒绝（提示都在这里发）。</summary>
    /// <remarks>
    /// 「判定 + 登记」在同一把锁里：钩子连按 / 面板双击可能两个线程同时进来，
    /// 分开做的话两个都会看到「还没满」一起冲过上限（32 个的上限就成了 33）。
    /// 锁里只做计数判定与登记，开线程 / 弹提示都在外面。
    /// </remarks>
    public static RunSubmission Submit(RunJob job) => SubmitCore(job).Submission;

    /// <summary>提交并拿到句柄（<c>run.start</c> / 接口用；被拒时句柄为 null）。</summary>
    internal static (RunSubmission Submission, RunHandle? Handle) SubmitCore(RunJob job)
    {
        if (job.Resident)
            return SubmitResident(job);

        AdmissionOutcome outcome;
        int queuePosition = 0;
        bool added = false;
        RunHandle? queuedHandle = null;

        lock (StartGate)
        {
            ActionRunConfig cfg = AppState.ActionRun;
            bool sameActionRunning = !string.IsNullOrEmpty(job.ActionId)
                && RunningActions.SnapshotTopLevel()
                    .Any(session => string.Equals(session.ActionId, job.ActionId, StringComparison.Ordinal));
            outcome = RunAdmission.Decide(
                cfg, RunningActions.Count, RunQueue.Count, RunQueue.Contains(job.ActionId), job.Source,
                sameActionRunning, !job.Resident && job.Program.AllowMultipleInstances);

            if (outcome == AdmissionOutcome.Start)
            {
                // 子运行的深度 / 数量上限：真正要开跑时才占名额，被准入拒绝的不浪费额度。
                if (job.Source == RunSource.Child && !TryReserveChildSlot(job))
                    return (RunSubmission.Rejected, null);
                return StartNow(job, null, exclusiveInput: false);
            }

            // 子运行永不被排队：准入已经拦成 RefuseFull，这里只是兜底。
            if (job.Source == RunSource.Child)
                outcome = AdmissionOutcome.RefuseFull;

            if (outcome == AdmissionOutcome.Queued)
            {
                queuePosition = RunQueue.Count + 1;
                queuedHandle = NewHandle(job, RunStatus.queued);
                RunRegistry.Register(queuedHandle);
                added = RunQueue.TryEnqueue(new RunRequest(job, queuedHandle));
                if (!added)
                {
                    CompleteQueued(queuedHandle, RunStopReason.cancelled, "已经在队列里");
                    queuedHandle = null;
                }
            }
        }

        if (queuedHandle != null) RunEvents.Raise(queuedHandle);

        switch (outcome)
        {
            case AdmissionOutcome.Queued:
            {
                if (!added) return (RunSubmission.AlreadyQueued, null);

                if (ShouldNotifyBusy(job))
                    ToastService.Show($"「{job.Name}」已排队（第 {queuePosition} 个）", "动作排队",
                        ToastService.DefaultDurationMs, ToastKind.info, key: "run:busy",
                        onClick: AutomationRunner.Stop, actionText: "停止运行");
                return (RunSubmission.Queued, queuedHandle);
            }

            case AdmissionOutcome.RefuseQueued:
                if (ShouldNotifyBusy(job))
                    ToastService.Show($"「{job.Name}」已经在队列里了", "动作排队",
                        ToastService.DefaultDurationMs, ToastKind.info, key: "run:busy");
                return (RunSubmission.AlreadyQueued, null);

            case AdmissionOutcome.SingleInstance:
                AppLog.Info("Flow",
                    $"单实例拒绝：动作「{job.Name}」({job.ActionId}) 来源 {job.Source} 已经在运行或等待运行");
                if (ShouldNotifyBusy(job))
                    ToastService.Show(
                        $"「{job.Name}」是单实例动作，已经在运行或等待运行；需要同时运行多份，请在动作编辑器「运行」页勾选「允许动作并发多实例」",
                        "动作被拒绝", ToastService.DefaultDurationMs, ToastKind.info, key: "run:singleInstance",
                        onClick: AutomationRunner.Stop, actionText: "停止运行");
                return (RunSubmission.SingleInstance, null);

            default:
                if (ShouldNotifyBusy(job))
                    ToastService.Show(
                        $"「{job.Name}」正在运行，等它结束或按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止",
                        "动作被拒绝", ToastService.DefaultDurationMs, ToastKind.warning, key: "run:busy",
                        onClick: AutomationRunner.Stop, actionText: "停止运行");
                return (RunSubmission.Rejected, null);
        }
    }

    /// <summary>准入与登记的锁（见 <see cref="SubmitCore"/>；<see cref="Drain"/> 里重入是同一线程）。</summary>
    private static readonly object StartGate = new();

    private static long _lastBusyNotifyTick;

    /// <summary>
    /// 「被拒 / 已排队」的提示节流：**只压快捷键**（按住连发会一秒刷几十条），
    /// 面板 / 悬浮点一下是人主动操作，照常提示。见 <c>docs/runtime.md</c>。
    /// </summary>
    private static bool ShouldNotifyBusy(RunJob job)
    {
        // 接口 / 子运行 / 值守 / MCP / 自动触发是「程序调用」，被拒时由调用方读返回值 / 抛 precondition，不弹桌面提示。
        if (job.Source is RunSource.Api or RunSource.Child or RunSource.Supervisor or RunSource.Mcp
            or RunSource.Trigger) return false;
        if (job.Source != RunSource.Hotkey) return true;

        long now = Environment.TickCount64;
        if (!RunHookPolicy.ShouldNotifyBusy(Interlocked.Read(ref _lastBusyNotifyTick), now)) return false;
        Interlocked.Exchange(ref _lastBusyNotifyTick, now);
        return true;
    }

    /// <summary>
    /// 常驻运行：不经过准入、不排队，同一个动作只允许一份。事件 / 定时触发不能拉起常驻
    ///（避免用户停了又被事件拉起来，或同一动作叠出多份常驻）。
    /// 已经在跑时按动作级「再次运行策略」（<c>program.onRepeat</c>）在<b>锁外</b>分派：
    /// notify = 提示并拒绝（原行为）；ignore = 只记日志；action = 运行指定的普通动作。
    /// 「启动后」与值守（<c>AllowResident</c>）永远静默跳过，不看策略。
    /// </summary>
    private static (RunSubmission Submission, RunHandle? Handle) SubmitResident(RunJob job)
    {
        ResidentRepeat repeat;
        string repeatAction;
        lock (StartGate)
        {
            if (!ResidentActions.IsRunning(job.ActionId))
            {
                if (job.Source == RunSource.Trigger && !job.AllowResident)
                {
                    AppLog.Warn("Flow", $"常驻动作「{job.Name}」只能由「启动后」触发拉起（事件 / 定时已拒绝）");
                    return (RunSubmission.Rejected, null);
                }

                return StartNow(job, null, exclusiveInput: false);
            }

            if (job.AllowResident)
            {
                // 「启动后」规则 / 值守重启：用户可能已经手动拉起来了，静默跳过，别在开机时弹「已在运行」。
                AppLog.Info("Flow", $"启动后规则：常驻「{job.Name}」已经在运行，跳过");
                return (RunSubmission.Rejected, null);
            }

            repeat = job.Program.OnRepeat;
            repeatAction = job.Program.OnRepeatAction ?? "";
        }

        // 锁外执行副作用：弹提示 / 提交目标动作都不占 StartGate（目标动作自己会再拿锁）。
        DispatchResidentRepeat(job, repeat, repeatAction);
        return (RunSubmission.Rejected, null);
    }

    /// <summary>常驻重复提交的分派（调用前已确认没有持锁）。</summary>
    private static void DispatchResidentRepeat(RunJob job, ResidentRepeat repeat, string repeatAction)
    {
        ResidentRepeatDecision decision =
            ResidentRepeatPolicy.Decide(repeat, repeatAction, ActionRegistry.FindById, job.ActionId);

        switch (decision.Outcome)
        {
            case ResidentRepeatOutcome.Ignore:
                AppLog.Debug("Flow", $"常驻「{job.Name}」已经在运行（再次运行策略：静默忽略）");
                return;

            case ResidentRepeatOutcome.Action:
            {
                ActionDto? target = ActionRegistry.FindById(decision.ActionId);
                if (target?.Program == null || target.Program.Resident
                    || string.Equals(target.Id, job.ActionId, StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.Warn("Flow", $"常驻「{job.Name}」的再次运行目标已失效：{decision.ActionId}");
                    NotifyResidentRunning(job.Name);
                    return;
                }

                AppLog.Info("Flow", $"常驻「{job.Name}」已经在运行：按再次运行策略运行「{target.Name}」");
                ActionExecutor.Run(target, job.CursorX, job.CursorY, null, RunSource.Repeat);
                return;
            }

            default:
                if (!string.IsNullOrEmpty(decision.Warning))
                    AppLog.Warn("Flow", $"常驻「{job.Name}」的再次运行策略未生效：{decision.Warning}");
                NotifyResidentRunning(job.Name);
                return;
        }
    }

    /// <summary>常驻已在运行的默认提示（原文案与 toast key 保持不变）。</summary>
    private static void NotifyResidentRunning(string name) =>
        ToastService.Show($"「{name}」是常驻动作，已经在运行", "动作被拒绝",
            ToastService.DefaultDurationMs, ToastKind.info, key: "run:resident");

    /// <summary>开一份新运行（准入已经判过；<paramref name="handle"/> 为空时新建，排队句柄直接复用）。</summary>
    private static (RunSubmission Submission, RunHandle? Handle) StartNow(RunJob job, RunHandle? handle, bool exclusiveInput)
    {
        // 试运行永远不是常驻：整段独占输入 + 安全预算，不能借 resident 逃掉。
        bool resident = job.Resident && !exclusiveInput;

        // 排队句柄可能已被「停止」撤销（正常情况下 StartGate 已挡住，这里是最后一道防线）。
        if (handle != null && handle.IsFinished) return (RunSubmission.Rejected, null);

        // 没有别的运行，这次是「新的一轮」，运行期截图照旧整体清空。
        // 子运行 / 值守重启**不清**：父运行可能刚把截图路径交给它。
        // 排队句柄在排队期间也登记在 RunRegistry 里，所以这里只看真正在跑的会话。
        if (RunningActions.Count == 0 && ResidentActions.Count == 0 &&
            job.Source is not (RunSource.Child or RunSource.Supervisor))
        {
            ImageLibrary.ClearCaptures();
            ImageLibrary.PruneRuntime();
        }

        handle ??= NewHandle(job, RunStatus.running, resident);
        // 子运行复用父动作的 ActionId，不能和真正的第 2 份共用副本号（否则运行列表出现「… #3」）。
        int copyIndex = resident || job.Source == RunSource.Child ? 1 : RunningActions.NextCopyIndex(job.ActionId);
        handle.SetLabel(copyIndex > 1 ? $"{job.Name} #{copyIndex}" : job.Name);
        handle.MarkRunning();
        RunRegistry.Register(handle);

        var session = new ActionRunSession(job, handle, copyIndex, exclusiveInput, resident);

        bool added = resident ? ResidentActions.TryAdd(session) : RunningActions.TryAdd(session);
        if (!added)
        {
            ToastService.Show($"「{job.Name}」没能启动（运行标识冲突）", "动作失败",
                ToastService.LongMs, ToastKind.error, key: "run:" + job.Name);
            CompleteHandle(handle, RunStatus.failed, RunStopReason.startFailed, null);
            return (RunSubmission.Rejected, null);
        }

        var thread = new Thread(() => AutomationRunner.RunCore(session))
        {
            IsBackground = true,
            Name = handle.RunId,
        };
        session.Thread = thread;

        try
        {
            thread.Start();
        }
        catch (Exception ex)
        {
            if (resident) ResidentActions.Remove(session);
            else RunningActions.Remove(session);
            AppLog.Error("Flow", $"启动「{job.Name}」失败", ex);
            ToastService.Show($"「{job.Name}」没能启动：{ex.Message}", "动作失败",
                ToastService.LongMs, ToastKind.error, key: "run:" + job.Name);
            CompleteHandle(handle, RunStatus.failed, RunStopReason.startFailed,
                ActionRunResult.Failure(new Dictionary<string, Value>(), 0, TimeSpan.Zero,
                    ex.Message, ex, stopped: false, stopReason: RunStopReason.startFailed));
            return (RunSubmission.Rejected, null);
        }

        RunEvents.Raise(handle);
        return (RunSubmission.Started, handle);
    }

    /// <summary>子运行的深度 / 同时存活 / 累计上限（在 StartGate 内调用）。</summary>
    private static bool TryReserveChildSlot(RunJob job)
    {
        if (job.AncestorActionIds.Count > RunLimits.MaxRunDepth) return false;

        int live = RunningActions.Snapshot()
            .Count(x => string.Equals(x.Job.ParentRunId, job.ParentRunId, StringComparison.Ordinal));
        if (live >= RunLimits.MaxChildRunsPerParent) return false;

        if (string.IsNullOrEmpty(job.ParentRunId)) return false;

        ActionRunSession? parent = null;
        if (!RunningActions.TryGet(job.ParentRunId, out parent) &&
            !ResidentActions.TryGet(job.ParentRunId, out parent))
        {
            return false;
        }

        return parent != null && parent.TryAddChild();
    }

    private static RunHandle NewHandle(RunJob job, RunStatus status, bool? resident = null)
    {
        string runId = "run-" + IdFactory.ShortId(3);
        return new RunHandle(runId, job.ActionId, job.Name, job.ParentRunId,
            job.AncestorActionIds, status, job.Source, resident ?? job.Resident,
            DeclaredOutputs(job.Program));
    }

    /// <summary>动作变量表里声明为 <c>output</c> 的键；<c>run.wait</c> 只带回这些。</summary>
    private static IReadOnlyList<string> DeclaredOutputs(ActionProgram program) =>
        program.Variables
            .Where(v => v.Direction == VariableDirection.output)
            .Select(v => (v.Key ?? "").Trim())
            .Where(key => key.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>运行结束（或空出槽位）后取下一个排队项；由 <c>RunCore</c> 的 finally 调。</summary>
    public static void Drain()
    {
        // 准入、出队、开跑必须在同一把锁里：否则两个运行同时结束会各自出队、各自开一份，
        // 越过 EffectiveMaxConcurrent；也会和「全部停止」抢同一个排队项，出现停了又开跑。
        lock (StartGate)
        {
            while (true)
            {
                ActionRunConfig cfg = AppState.ActionRun;
                if (!cfg.AllowsQueue)
                {
                    int cleared = CompleteQueued(RunQueue.Clear(), RunStopReason.cancelled, "队列已清空");
                    if (cleared > 0) AppLog.Info("Flow", $"已清空运行队列（{cleared} 项）");
                    return;
                }

                if (RunningActions.Count >= cfg.EffectiveMaxConcurrent) return;

                RunRequest? request = RunQueue.TryDequeue();
                if (request == null) return;

                // 排队期间动作可能被改 / 被删：出队时重读动作体，但**保留**请求里的变量与父运行。
                ActionDto? action = ActionRegistry.FindById(request.ActionId);
                if (action?.Program == null)
                {
                    CompleteQueued(request.Handle, RunStopReason.cancelled, "动作已被删除");
                    ToastService.Show($"「{request.DisplayName}」已被删除，跳过", "动作排队",
                        ToastService.DefaultDurationMs, ToastKind.warning, key: "run:busy");
                    continue;
                }

                RunJob job = request.Job with
                {
                    Program = action.Program,
                    Name = action.Name,
                    ActionId = action.Id,
                };

                if (StartNow(job, request.Handle, exclusiveInput: false).Submission == RunSubmission.Started)
                    return;

                // 轮到它时档位 / 上限又变了：别再往下排，避免半截队列。
                int dropped = CompleteQueued(RunQueue.Clear(), RunStopReason.cancelled, "队列已清空");
                if (dropped > 0) AppLog.Info("Flow", $"已清空运行队列（{dropped} 项）");
                return;
            }
        }
    }

    /// <summary>停某一个（指示器 / 运行列表里的 ✕）。</summary>
    public static bool Cancel(string runId) => Cancel(runId, RunStopReason.user);

    public static bool Cancel(string runId, RunStopReason reason)
    {
        if (string.IsNullOrEmpty(runId)) return false;

        string? actionId = null;
        bool cancelled;
        // 与 Drain / Submit 共用一把锁：排队项要么还在队列里（这里撤掉），
        // 要么已经被出队开跑（这里能查到会话），不会漏成「404 但稍后照跑」。
        lock (StartGate)
        {
            cancelled = RunningActions.Cancel(runId, reason) || ResidentActions.Cancel(runId, reason);
            if (!cancelled)
            {
                RunRequest? queued = RunQueue.RemoveRun(runId);
                if (queued == null) return false;
                actionId = queued.ActionId;
                CompleteQueued(queued.Handle, reason, "排队中的运行已撤销");
                cancelled = true;
            }
        }

        // 用户停掉的常驻不该被值守再拉起来（接口停止 / run.stop 同样算用户停止）。
        if (cancelled && reason == RunStopReason.user)
        {
            if (actionId == null && RunRegistry.TryGet(runId, out RunHandle? handle))
                actionId = handle?.ActionId;
            if (!string.IsNullOrEmpty(actionId)) JobSupervisor.Cancel(actionId);
        }
        return cancelled;
    }

    /// <summary>
    /// 停掉试运行（编辑器「停止」/ 关窗、MCP 试跑、跨进程试运行）。
    /// **不碰用户动作**：试运行整段独占输入，调试时点「停止」不该把用户正在跑的动作也停掉。
    /// </summary>
    public static int CancelTrials()
    {
        int cancelled = 0;
        foreach (ActionRunSession session in RunningActions.Snapshot())
        {
            if (!session.ExclusiveInput) continue;
            if (RunningActions.Cancel(session.RunId, RunStopReason.user)) cancelled++;
        }
        return cancelled;
    }

    /// <summary>只停普通运行 + 清队列（普通停止热键）。</summary>
    public static int CancelNormal(out int queued)
    {
        int cancelled;
        lock (StartGate)
        {
            cancelled = RunningActions.CancelAll(RunStopReason.user);
            queued = CompleteQueued(RunQueue.Clear(), RunStopReason.cancelled, "用户停止，队列已清空");
        }
        if (queued > 0)
            AppLog.Info("Flow", $"已清空运行队列（{queued} 项）");
        return cancelled;
    }

    /// <summary>只停常驻运行（常驻停止热键）；不碰普通运行与队列。</summary>
    public static int CancelResident()
    {
        int cancelled = ResidentActions.CancelAll(RunStopReason.user);
        // 还在退避里等重启的没有「运行」可停，也要一起取消。
        JobSupervisor.CancelPending();
        return cancelled;
    }

    /// <summary>停全部（普通 + 常驻）+ 清队列（「全部停止」/ 退出）。返回停掉的运行数。</summary>
    public static int CancelAll() => CancelAll(RunStopReason.user);

    public static int CancelAll(RunStopReason reason) => CancelAll(reason, out _);

    /// <summary>停全部（普通 + 常驻）+ 清队列，并给出清掉的队列条数（提示要报两个数）。</summary>
    public static int CancelAll(out int queued) => CancelAll(RunStopReason.user, out queued);

    public static int CancelAll(RunStopReason reason, out int queued)
    {
        // 用户停止 / 退出：值守还在退避里的重启也一起取消，别停完又自己起来。
        JobSupervisor.CancelPending();

        int cancelled;
        lock (StartGate)
        {
            cancelled = RunningActions.CancelAll(reason) + ResidentActions.CancelAll(reason);
            queued = CompleteQueued(RunQueue.Clear(), RunStopReason.cancelled, "全部停止，队列已清空");
        }
        if (queued > 0)
            AppLog.Info("Flow", $"已清空运行队列（{queued} 项）");
        return cancelled;
    }

    /// <summary>当前普通运行快照（指示器 / 自测）。常驻不进顶部指示器。</summary>
    public static IReadOnlyList<ActionRunSession> Snapshot() => RunningActions.Snapshot();

    /// <summary>运行列表用：普通 + 常驻。</summary>
    public static IReadOnlyList<ActionRunSession> SnapshotAll() =>
        RunningActions.Snapshot()
            .Concat(ResidentActions.Snapshot())
            .OrderBy(session => session.StartedTick)
            .ToArray();

    /// <summary>按 runId 停一个（运行列表的每行「停止」）：普通 / 常驻都查。</summary>
    public static bool CancelRun(string runId) => Cancel(runId, RunStopReason.user);

    /// <summary>
    /// 停掉某个动作当前所有运行（面板磁贴右键「停止运行」）：普通 + 常驻都停，
    /// 并撤掉它在队列里还排着的那一条——否则停完还会自己再跑起来。返回请求停掉的运行数。
    /// </summary>
    public static int CancelAction(string actionId)
    {
        if (string.IsNullOrEmpty(actionId)) return 0;

        int cancelled = 0;
        int queued;
        lock (StartGate)
        {
            foreach (ActionRunSession session in RunningActions.Snapshot())
            {
                if (!string.Equals(session.ActionId, actionId, StringComparison.Ordinal)) continue;
                if (RunningActions.Cancel(session.RunId, RunStopReason.user)) cancelled++;
            }
            foreach (ActionRunSession session in ResidentActions.Snapshot())
            {
                if (!string.Equals(session.ActionId, actionId, StringComparison.Ordinal)) continue;
                if (ResidentActions.Cancel(session.RunId, RunStopReason.user)) cancelled++;
            }

            queued = CompleteQueued(RunQueue.RemoveAction(actionId),
                RunStopReason.cancelled, "动作停止，队列已撤销");
        }
        if (queued > 0)
            AppLog.Info("Flow", $"已撤掉「{actionId}」的 {queued} 条排队运行");

        // 用户从面板磁贴停这个动作：值守也别再把它拉起来。
        JobSupervisor.Cancel(actionId);
        return cancelled;
    }

    /// <summary>父运行停止 / 失败时级联停掉它拉起的全部子运行（含排队项）。</summary>
    public static int CancelFamily(string parentRunId)
    {
        if (string.IsNullOrEmpty(parentRunId)) return 0;

        int cancelled = 0;
        int queued;
        lock (StartGate)
        {
            foreach (ActionRunSession session in SnapshotAll())
            {
                // 祖辈要按 runId 比：AncestorActionIds 存的是动作 Id，比 runId 永远不命中，
                // 孙运行（父已正常结束）就会漏停。
                bool descendant = string.Equals(session.Job.ParentRunId, parentRunId, StringComparison.Ordinal)
                                  || session.Job.AncestorRunIds.Contains(parentRunId, StringComparer.Ordinal);
                if (!descendant) continue;
                if (Cancel(session.RunId, RunStopReason.parent)) cancelled++;
            }

            queued = CompleteQueued(RunQueue.RemoveParent(parentRunId),
                RunStopReason.cancelled, "父运行停止，排队已撤销");
        }
        return cancelled + queued;
    }

    /// <summary>
    /// 退出时用：停全部 + 把每个运行 / 兜底里还按着的键放掉（不等线程——后台线程不挡退出）。
    /// </summary>
    public static void CancelAllAndRelease()
    {
        CancelAll(RunStopReason.appExit);
        foreach (ActionRunSession session in SnapshotAll())
        {
            try { session.Hold.ReleaseAll(); } catch { /* 进程要退了 */ }
        }
        InputHoldState.ReleaseAmbient();
    }

    /// <summary>完成一个还没开跑的句柄（撤队列 / 动作被删 / 标识冲突）。返回条数。</summary>
    private static int CompleteQueued(RunHandle handle, RunStopReason reason, string error) =>
        CompleteQueued(new[] { handle }, reason, error);

    private static int CompleteQueued(IReadOnlyList<RunRequest> requests, RunStopReason reason, string error)
    {
        foreach (RunRequest request in requests)
            CompleteQueued(request.Handle, reason, error);
        return requests.Count;
    }

    private static int CompleteQueued(IEnumerable<RunHandle> handles, RunStopReason reason, string error)
    {
        int count = 0;
        foreach (RunHandle handle in handles)
        {
            if (handle.IsFinished) continue;
            handle.Complete(RunStatus.cancelled, reason,
                ActionRunResult.Failure(new Dictionary<string, Value>(), 0,
                    TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - handle.StartedTick)),
                    error, null, stopped: false, stopReason: reason));
            RunRegistry.MarkFinished(handle);
            RunEvents.Raise(handle);
            count++;
        }
        return count;
    }

    private static void CompleteHandle(RunHandle handle, RunStatus status, RunStopReason reason,
        ActionRunResult? result)
    {
        handle.Complete(status, reason, result);
        RunRegistry.MarkFinished(handle);
        RunEvents.Raise(handle);
    }
}
