using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features.Running;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 「一次运行怎么跑」：引擎、轨迹、失败报告、结果提示、收尾。
/// </summary>
/// <remarks>
/// <para>
/// 运行的身份（注册表 / 准入 / 排队 / 停止）在 <see cref="RunCoordinator"/>；
/// 本类只管一次运行本身，**不再持有全局锁**，同一时刻可以有多个 <see cref="RunCore"/> 在各自的专用线程上跑。
/// </para>
/// <para>
/// 线程模型：每个运行一条后台线程（<see cref="RunCoordinator"/> 创建）；停止令牌、
/// 「按住不放」的登记、日志 run id 都按运行隔离（见 <c>docs/runtime.md</c>）。
/// </para>
/// </remarks>
internal static class AutomationRunner
{
    /// <summary>是否有自动化正在运行（钩子 / 宏热键读取；并发时 = 有任何一个在跑）。</summary>
    public static bool IsRunning => RunningActions.IsAny;

    /// <summary>是否有任何动作在跑（普通 + 常驻）。</summary>
    public static bool IsAnyRunning => RunningActions.IsAny || ResidentActions.IsAny;

    /// <summary>是否有常驻动作在跑（常驻停止热键读取）。</summary>
    public static bool IsAnyResident => ResidentActions.IsAny;

    private static int _idleTrimPending;
    private static long _lastIdleTrimTicks;

    /// <summary>
    /// 所有运行都结束之后，延迟一拍回收一次编译 / 运行留下的内存与工作集。
    /// </summary>
    /// <remarks>
    /// 常驻动作、界面 tick、值守重启都可能在收尾里立刻拉起下一次运行：到点再看一眼，有活就跳过；
    /// 两次回收至少隔 20 秒，别让「一秒一跑」的动作反复把页换出去又换回来。
    /// </remarks>
    private static void ScheduleIdleTrim()
    {
        if (Interlocked.Exchange(ref _idleTrimPending, 1) == 1) return;

        _ = System.Threading.Tasks.Task.Delay(2_000).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _idleTrimPending, 0);
            if (IsAnyRunning) return;

            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastIdleTrimTicks);
            if (now - last < 20_000) return;
            if (Interlocked.CompareExchange(ref _lastIdleTrimTicks, now, last) != last) return;

            try { LTools.Core.MemoryTrim.AfterWork(); }
            catch (Exception ex) { AppLog.Warn("Flow", $"运行结束后回收内存失败：{ex.Message}"); }
        });
    }

    /// <summary>
    /// 由 <see cref="ActionExecutor"/> 在**调用线程**（通常是 UI 线程）先调用：
    /// 清掉可能残留的 CapsLock 按下态，避免从 CapsLock 菜单启动后状态卡住。
    /// </summary>
    /// <remarks>
    /// 并发时**别清**：别的运行可能正靠它算「CapsLock 按住 → 算修饰键」，清掉会让面板手势错乱。
    /// CapsLock 物理上还按着时也**别清**：长按 CapsLock+键触发的动作一开跑就清逻辑态，后续自动重复
    /// 与同一次按住里的其它组合键会匹配不到 CapsLock 前缀，抬起也无法按状态机收尾。
    /// </remarks>
    public static void PrepareToRun()
    {
        if (RunningActions.Count > 0) return;
        if (AppState.CapsLockPhysicallyDown) return;

        AppState.CapsLockIsDown = false;
        AppState.CapsLockPressTime = 0;
        AppState.OtherKeyPressed = false;
    }

    /// <summary>
    /// 开跑前最多让位多久（原固定值）。
    /// </summary>
    private const int InputSettleLimitMs = 80;

    /// <summary>
    /// 开跑前让出最多 <see cref="InputSettleLimitMs"/> ms，直到「触发的那一下还开着」的界面收完。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这 80 ms 从 v2.4.0 的流程运行器（ee012bc 的 <c>ctx.Wait(80)</c>）就有，f14ab3c 原样搬进
    /// <c>AutomationRunner</c>；两处都没有注释、没有文档说明它在等什么。它实际要挡的只有
    /// 「注入的键鼠和用户正在收的手势抢同一拍」——面板 / 悬浮 / 贴图菜单还开着时先等它收起。
    /// 触发源本来就没开着（快捷键、托盘、接口、自动触发）时没有可等的东西，
    /// 固定等 80 ms 只是把每次运行的端到端时间抬高一整拍。
    /// </para>
    /// <para>
    /// 条件不成立立即开跑；成立时每 5 ms 看一次，最多等到上限；停止令牌随时优先（开跑瞬间按停止热键仍算数）。
    /// </para>
    /// </remarks>
    private static bool WaitInputSettled(ActionRunSession session) => WaitInputSettled(session.Cts.Token);

    /// <summary>同上，令牌化版本：自测直接喂令牌与面板快照。</summary>
    internal static bool WaitInputSettled(CancellationToken token)
    {
        if (!InputSettleNeeded()) return !token.IsCancellationRequested;

        long deadline = Environment.TickCount64 + InputSettleLimitMs;
        while (InputSettleNeeded())
        {
            long left = deadline - Environment.TickCount64;
            if (left <= 0) break;
            if (token.WaitHandle.WaitOne((int)Math.Min(left, 5))) return false;
        }

        return !token.IsCancellationRequested;
    }

    /// <summary>这次运行是不是从「还开着的面板 / 菜单」发起的（只读钩子侧快照，不碰 WPF）。</summary>
    private static bool InputSettleNeeded() =>
        HookMirror.Panel.Open
        || HookMirror.Panel.MenuRects.Length > 0
        || HookMirror.Float.MenuOpen
        || HookMirror.Pin.MenuOpen;

    /// <summary>
    /// 编辑器「试运行」/ MCP / 子动作：跑一份内存里的动作（**不必先保存**），轨迹与结果回调给调用方。
    /// </summary>
    /// <returns>false = 已有动作在运行（试运行不排队，见 docs/runtime.md）。</returns>
    /// <param name="noticeOverride">
    /// 结果提示策略：用户主动试跑（编辑器 / 设置里的子动作试运行 / 面板试运行）传
    /// <see cref="RunNoticeMode.always"/>；MCP / 子运行等不该弹桌面提示的传 <c>null</c>。
    /// </param>
    public static bool TryRunProgram(string name, ActionProgram program, string? startPath,
        Action<StepTrace>? trace, Action<ActionRunResult>? completed, string? resourceRoot = null,
        RunSource source = RunSource.Manual, Action<SlowStepInfo>? slowStep = null,
        IReadOnlyDictionary<string, Value>? initialVariables = null, string? stopBeforePath = null,
        bool allowReturn = false, IReadOnlyDictionary<string, StepPosition>? stepPositions = null,
        string? scriptEntry = null, RunNoticeMode? noticeOverride = null)
    {
        var job = new RunJob
        {
            Program = program,
            Name = name,
            StartPath = startPath,
            Trace = trace,
            Completed = completed,
            ResourceRoot = resourceRoot,
            StopBeforePath = stopBeforePath,
            Source = source,
            SlowStep = slowStep,
            InitialVariables = initialVariables,
            AllowReturn = allowReturn,
            StepPositions = stepPositions,
            Notify = false,
            NoticeOverride = noticeOverride,
            ScriptEntry = (scriptEntry ?? "").Trim(),
        };

        return RunCoordinator.SubmitTrial(job, out _);
    }

    /// <summary>停止全部运行（「停止当前动作」/ 退出类明确操作）：普通与常驻都停。</summary>
    public static void Stop() => StopCore(stopNormal: true, stopResident: true);

    /// <summary>只停普通运行 + 宏回放（普通停止热键，默认 CapsLock+F3）。</summary>
    public static void StopNormal() => StopCore(stopNormal: true, stopResident: false);

    /// <summary>只停常驻运行（常驻停止热键，默认 CapsLock+F4）。</summary>
    public static void StopResident() => StopCore(stopNormal: false, stopResident: true);

    private static void StopCore(bool stopNormal, bool stopResident)
    {
        AppLog.Info("Flow", stopResident && !stopNormal ? "收到停止常驻请求" : "收到停止请求");

        // 让用户看见「按了、正在等当前步骤返回」：不可取消的长调用（UIA / OCR / 大文件）
        // 只能等它自己收尾，光按停止没有任何视觉反馈会让人以为键没生效。
        // 常驻运行不进顶部指示器，停它时也别为它留下一条「正在停止」永远收不回去。
        if (stopNormal && RunningActions.IsAny)
        {
            try
            {
                RecordingIndicatorWindow.ShowAutomation(
                    $"正在停止 · 等待当前步骤返回 · {MacroSettings.PlaybackStopHotkeyDisplay}");
            }
            catch (Exception ex)
            {
                AppLog.Debug("Flow", $"更新运行指示器失败：{ex.Message}");
            }
        }

        var stoppingNames = new List<string>();
        if (stopNormal || stopResident)
        {
            foreach (ActionRunSession running in RunCoordinator.SnapshotAll())
            {
                if (running.Resident && !stopResident) continue;
                if (!running.Resident && !stopNormal) continue;
                stoppingNames.Add(running.Label);
            }
        }

        int stopped = 0;
        int queued = 0;
        if (stopNormal) stopped += RunCoordinator.CancelNormal(out queued);
        if (stopResident) stopped += RunCoordinator.CancelResident();

        // 宏回放跟普通停止键走；常驻停止键只在正在放的是常驻动作里的宏时才停它。
        bool stopMacro = MacroPlayer.IsPlaying
                         && (stopNormal || (stopResident && MacroPlayer.IsPlayingResident));
        if (stopMacro) MacroPlayer.Stop();

        // 主动停止的唯一聚合提示（按运行的「已停止」已在 NotifyFinished 删除，避免一次停止叠两张卡）。
        if (stopped > 0 || queued > 0 || stopMacro)
        {
            string? singleName = stopped == 1 && stoppingNames.Count == 1 ? stoppingNames[0] : null;
            ToastService.Show(RunNoticePolicy.StopSummary(stopped, singleName, queued, stopMacro),
                "已停止", 2000, ToastKind.info, key: "run:stopped");
        }
    }

    /// <summary>一次运行的实现（由 <see cref="RunCoordinator"/> 在自己的线程上调用）。</summary>
    internal static void RunCore(ActionRunSession session)
    {
        RunJob job = session.Job;
        bool resident = session.Resident;
        long started = Environment.TickCount64;
        int steps = 0;
        ActionRunResult? result = null;   // 运行历史要用（引擎之外抛异常时保持 null）
        string? fatal = null;
        bool reported = false;
        bool doneSent = false;            // 结果回调只发一次（试运行靠它收尾，漏发会让编辑器永远停在「运行中」）
        string? reportPath = null;

        void SendDone(ActionRunResult? r)
        {
            if (doneSent || r == null) return;
            doneSent = true;
            try { job.Completed?.Invoke(r); }
            catch (Exception ex) { AppLog.Warn("Flow", $"运行结果回调失败：{ex.Message}"); }
        }

        // 日志行首带 [run-xxxx]；并发时各是各的（AsyncLocal），单运行时别处线程的日志也能补上。
        // 这三个作用域放进 try 里建：初始化失败也要走到 finally 完成句柄，不能让线程悄悄死掉。
        IDisposable? logScope = null;
        IDisposable? ambient = null;
        IDisposable? exclusiveGate = null;

        // 轨迹始终收一份（编辑器试运行也会拿到同一份）：失败时写进失败报告。
        // 上限按运行算，并发 32 个最坏情况也有限。
        var traces = new List<StepTrace>(64);
        // 并行分支各自是子运行，会在自己的线程上把轨迹回调到父运行：列表与回调都要串行。
        var traceGate = new object();
        void OnTrace(StepTrace t)
        {
            lock (traceGate)
            {
                if (traces.Count < RunLimits.MaxTracesPerRun) traces.Add(t);
                try { job.Trace?.Invoke(t); }
                catch (Exception ex) { AppLog.Warn("Flow", $"轨迹回调失败：{ex.Message}"); }
            }
        }
        List<StepTrace> TraceSnapshot()
        {
            lock (traceGate) return traces.ToArray().ToList();
        }

        try
        {
            logScope = AppLog.BeginRun(session.RunId);
            ambient = ActionRunScope.Begin(new ActionRunScope.Scope
            {
                Token = session.Cts.Token,
                Hold = session.Hold,
                Label = session.Label,
            });

            // 试运行（编辑器 / MCP / 子动作）整段独占输入：用户动作的注入会等它结束，
            // 免得调试的键鼠和用户正在跑的动作交错。
            exclusiveGate = session.ExclusiveInput
                ? InputGate.EnterRunExclusive(session.Cts.Token)
                : null;

            // 参数框等到「真正要跑」才问：排队期间动作可能已经被改，排队也不该先弹框。
            if (job.NeedsAsk && job.InitialVariables == null)
            {
                // 参数框也是「等用户」：别在框后面挂一条「自动化中」。
                session.WaitingForUser = true;
                IReadOnlyDictionary<string, Value>? values;
                try { values = AskParameters(session); }
                finally
                {
                    session.WaitingForUser = false;
                    if (job.ShowInIndicator)
                    {
                        try { RecordingIndicatorWindow.ShowAutomation(); }
                        catch (Exception ex) { AppLog.Debug("Flow", $"更新运行指示器失败：{ex.Message}"); }
                    }
                }

                if (values == null)
                {
                    result = ActionRunResult.Success(new Dictionary<string, Value>(), 0,
                        TimeSpan.FromMilliseconds(Environment.TickCount64 - started), stopped: true,
                        stopReason: RunStopReason.user);
                    AppLog.Info("Flow", $"「{session.Label}」参数输入已取消");
                    return;   // finally 照常收尾
                }

                job = job with { InitialVariables = values, NeedsAsk = false };
            }

            AppLog.Info("Flow", $"开始执行「{session.Label}」· 光标 ({job.CursorX},{job.CursorY})");

            // 排查「为什么打到别处」：运行开始记一次前台程序（并发 / 用户中途切走时是唯一线索）。
            // 只读钩子侧缓存：MainModule 在卡死进程上可能阻塞几百毫秒，而这行只是日志。
            LTools.Native.ForegroundApp? foreground = ForegroundAppCache.Current;
            AppLog.Info("Flow", foreground != null
                ? $"前台：{foreground.ExeName} · {foreground.Title}"
                : "前台：未知");

            // CapsLock 组合只走钩子（RegisterHotKey 不支持），不会抢裸 F2/F3/F4；
            // 非 CapsLock 的自定义组合仍在运行期间注册系统热键兜底。
            if (resident) MacroHotkey.RegisterResidentStop();
            else MacroHotkey.RegisterPlaybackStop();
            if (!resident && job.ShowInIndicator) RecordingIndicatorWindow.ShowAutomation();
            if (!WaitInputSettled(session))
                throw new FlowAbortException("已停止", userCancelled: true);

            var options = new ActionRunOptions
            {
                Token = session.Cts.Token,
                RunId = session.RunId,
                ActionId = job.ActionId,
                AncestorActionIds = job.AncestorActionIds,
                AncestorRunIds = job.AncestorRunIds,
                IsTrial = session.ExclusiveInput,
                CursorX = job.CursorX,
                CursorY = job.CursorY,
                StartPath = job.StartPath,
                StepTrace = OnTrace,
                ResourceRoot = job.ResolveResourceRoot(),
                InitialVariables = job.InitialVariables,
                StopBeforePath = job.StopBeforePath,
                ScriptEntry = job.ScriptEntry,
                AllowReturn = job.AllowReturn,
                StepPositions = job.StepPositions,
                PathPrefix = job.PathPrefix,
                Budget = job.Budget,
                // 「截图」步骤只有从编辑器试运行时才收起 LTools 自己的窗口（编辑器正挡着要截的地方）；
                // 面板 / 快捷键 / 悬浮 / 触发发起的运行一律不动它们，用户可能正想把自己的窗口截进去。
                HideOwnWindows = job.Source is RunSource.Editor or RunSource.SubAction,
                Log = message => AppLog.Debug("Flow", message),
                // 提醒（输出没赋值、文件和内联都给）单独走 Warn：默认日志级别下 Debug 不落盘，等于没提醒。
                Warn = message => AppLog.Warn("Flow", message),
                // 常驻：不设时长 / 步数 / 循环轮次预算，慢步骤看门狗也关掉（跑一天不该报「卡住」）。
                Unlimited = resident,
                SlowStepWarn = resident ? TimeSpan.Zero : TimeSpan.FromSeconds(30),
                StepStarted = step =>
                {
                    steps = step;
                    session.Step = step;
                    if (!resident && job.ShowInIndicator && (step % 5) == 0)
                        RecordingIndicatorWindow.ShowAutomation();
                },
                OnSlowStep = resident ? null : info => ReportSlowStep(session, info, job.SlowStep, job.ShowInIndicator),
                OnUserWait = waiting =>
                {
                    session.WaitingForUser = waiting;
                    if (resident || !job.ShowInIndicator) return;
                    try { RecordingIndicatorWindow.ShowAutomation(); }
                    catch (Exception ex) { AppLog.Debug("Flow", $"更新运行指示器失败：{ex.Message}"); }
                },
            };

            result = new ActionEngine(StepRegistry.Default).Run(job.Program, options);

            // 先落报告再提示：失败 toast 点开的就是这份文件，别让人点了个还没写出来的路径。
            // 预算超限自动停止也写失败报告（它是失败性质，提示里的「查看日志」要能打开）。
            if (!result.Completed && (!result.Stopped || result.StopReason == RunStopReason.budget)
                && job.WriteFailureReport)
            {
                reportPath = FailureLog.Write(session.RunId, session.Label, result, TraceSnapshot());
                session.ReportPath = reportPath;
                reported = true;
            }

            if (job.Notify || job.NoticeOverride != null)
                NotifyFinished(session, result, job.NoticeOverride, reportPath);

            SendDone(result);

            if (result.Stopped && result.StopReason != RunStopReason.budget)
                AppLog.Info("Flow", $"已停止「{session.Label}」· 执行 {result.Steps} 步（含循环）");
            else if (!result.Completed)
                // 失败用 Error：级别选「仅错误」的用户也得能看到动作失败，别让它只出现在 Warn 里。
                AppLog.Error("Flow", $"中止「{session.Label}」：{result.Error} · 执行 {result.Steps} 步（含循环）");
            else
                AppLog.Info("Flow",
                    $"完成「{session.Label}」· 执行 {result.Steps} 步（含循环）· {Environment.TickCount64 - started} ms");
        }
        catch (FlowAbortException ex)
        {
            if (ex.UserCancelled)
                AppLog.Info("Flow", $"已停止「{session.Label}」· 执行 {steps} 步（含循环）");
            else
                AppLog.Error("Flow", $"中止「{session.Label}」：{ex.Message} · 执行 {steps} 步（含循环）");

            result ??= ActionRunResult.Failure(new Dictionary<string, Value>(), steps,
                TimeSpan.FromMilliseconds(Environment.TickCount64 - started),
                ex.Message, ex, stopped: ex.UserCancelled,
                stopReason: ex.UserCancelled
                    ? (session.Reason != RunStopReason.none ? session.Reason : RunStopReason.user)
                    : RunStopReason.failed);
        }
        catch (ActionAbortedException ex)
        {
            // 引擎外的初始化 / 输入闸在开跑前被停止：也是「停止」，不是失败。
            result ??= ActionRunResult.Failure(new Dictionary<string, Value>(), steps,
                TimeSpan.FromMilliseconds(Environment.TickCount64 - started),
                ex.Message, ex, stopped: true, kind: ActionErrorKind.aborted,
                stopReason: ex.Reason == RunStopReason.none ? RunStopReason.user : ex.Reason);
        }
        catch (Exception ex)
        {
            fatal = ex.Message;
            AppLog.Error("Flow", $"失败「{session.Label}」已执行 {steps} 步", ex);
            CrashLog.Write($"Flow[{session.Label}] 已执行{steps}步", ex);

            // 引擎之外抛的异常（启动失败、回调崩了）也留一份报告，内容只有错误与环境。
            result ??= ActionRunResult.Failure(new Dictionary<string, Value>(), steps,
                TimeSpan.FromMilliseconds(Environment.TickCount64 - started),
                ex.Message, ex, stopped: false, stopReason: RunStopReason.failed);

            if (!reported && job.WriteFailureReport)
            {
                reportPath = FailureLog.Write(session.RunId, session.Label, result, TraceSnapshot());
                session.ReportPath = reportPath;
            }

            if (job.Notify || job.NoticeOverride != null)
                ToastService.Show($"「{session.Label}」启动失败：{ex.Message}", "动作失败",
                    ToastService.LongMs, ToastKind.error, key: "run:" + session.RunId,
                    onClick: () => OpenFailureReport(reportPath), actionText: "查看日志");
        }
        finally
        {
            // 结果回调兜底：正常路径已经发过（doneSent），这里覆盖「参数取消 / 引擎之外抛异常」。
            SendDone(result);

            // 运行历史（P2-2）：每次运行结束记一行（时间 / 动作 / 来源 / 结果 / 耗时 / 失败位置）。
            // 子运行（run.start / 并行分支）不写：否则一次父动作会多出 N 行，统计口径被冲散。
            if (job.RecordHistory)
            {
                RunHistory.Record(session.RunId, session.Label, job.Source, result, TraceSnapshot(),
                    Environment.TickCount64 - started, steps, fatal);
            }

            // 跨步骤「按下 / 抬起」的兜底：只放**自己这一份**按着的键（并发时别放掉别人的）。
            try { session.Hold.ReleaseAll(); } catch { /* 收尾不能中断 */ }
            session.WaitingForUser = false;

            if (resident) MacroHotkey.UnregisterResidentStop();
            else MacroHotkey.UnregisterPlaybackStop();
            if (resident)
            {
                ResidentActions.Remove(session);
            }
            else
            {
                RunningActions.Remove(session);
            }

            // 先完成句柄 / 发事件，再 Drain：值守在事件里排重启，此时注册表已经空出槽位。
            RunStopReason reason = EffectiveStopReason(session, result);
            RunStatus status = result == null ? RunStatus.failed
                : result.Ok ? RunStatus.done
                : result.Stopped ? RunStatus.stopped
                : RunStatus.failed;

            session.Handle.Complete(status, reason, result);
            RunRegistry.MarkFinished(session.Handle);
            RunEvents.Raise(session.Handle);

            // 父运行被停止 / 失败：它拉起的子运行一起停；正常结束（含 flow.stop）让子运行继续。
            if (status is RunStatus.stopped or RunStatus.failed &&
                reason is RunStopReason.user or RunStopReason.parent or RunStopReason.budget
                    or RunStopReason.failed or RunStopReason.startFailed or RunStopReason.appExit
                    or RunStopReason.supervisor)
            {
                try { RunCoordinator.CancelFamily(session.RunId); }
                catch (Exception ex) { AppLog.Warn("Flow", $"停止子运行失败：{ex.Message}"); }
            }

            if (!resident) RunCoordinator.Drain();

            // 运行结束、没有其它活在跑：把这次编译 / 运行摸过的页交还系统。
            // 延迟一拍再判一次，值守 / 界面事件可能紧接着又拉起一次运行。
            ScheduleIdleTrim();

            // 指示器（B1 单行）：全空就收；还有别的顶层运行就显示最先开始的那个。子运行不进指示器。
            if (!resident && job.ShowInIndicator)
            {
                IReadOnlyList<ActionRunSession> remaining = RunningActions.SnapshotTopLevel();
                if (remaining.Count == 0) RecordingIndicatorWindow.HideAutomation();
                else RecordingIndicatorWindow.ShowAutomation();
            }

            try { exclusiveGate?.Dispose(); } catch { /* 收尾不能中断 */ }
            try { ambient?.Dispose(); } catch { /* 收尾不能中断 */ }
            try { logScope?.Dispose(); } catch { /* 收尾不能中断 */ }
            try { session.Cts.Dispose(); } catch { /* 收尾不能中断 */ }
        }
    }

    /// <summary>把「结果 + 会话上记录的停止原因」合成一个最终原因。</summary>
    private static RunStopReason EffectiveStopReason(ActionRunSession session, ActionRunResult? result)
    {
        if (result == null) return RunStopReason.failed;

        // 取消原因在运行层（用户 / 父运行 / 值守 / 退出）；单元里只知道「被取消」，会写成 user。
        // 被取消的运行以会话记下的原因为准，别把父停 / 值守 / 退出都记成用户停止。
        if (result.Stopped && session.Reason != RunStopReason.none) return session.Reason;

        if (result.StopReason != RunStopReason.none) return result.StopReason;
        if (result.Stopped) return RunStopReason.user;
        return result.Ok ? RunStopReason.none : RunStopReason.failed;
    }

    /// <summary>
    /// 运行前问一次参数（在**运行线程**上同步等 UI 线程；钩子线程绝不走这里）。
    /// 用户取消返回 null，由调用方当成「这次不跑」。
    /// </summary>
    /// <remarks>
    /// 并发时**同时只问一个**（同 <c>UiDialogHost</c> 的交互框队列）：两个参数框叠在一起，
    /// 用户分不清哪个属于哪个动作。后到的运行会一直等到前一个框关掉；按停止能把它从等待里叫醒。
    /// </remarks>
    private static IReadOnlyDictionary<string, Value>? AskParameters(ActionRunSession session)
    {
        if (!Ui.Available) return null;

        try
        {
            ParamGate.Wait(session.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        IReadOnlyDictionary<string, Value>? values = null;
        try
        {
            Ui.Run(() =>
            {
                bool suspended = HotkeyRegistry.Suspended;
                HotkeyRegistry.Suspended = true;
                try
                {
                    values = ActionParams.Ask(null, session.Job.ActionId, session.Job.Name + " · 参数",
                        ActionParams.InputsOf(session.Job.Program),
                        "填好点「运行」；这些值会记住，下次运行还是它们。");
                }
                finally
                {
                    HotkeyRegistry.Suspended = suspended;
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Flow", $"询问参数失败：{ex.Message}");
        }
        finally
        {
            ParamGate.Release();
        }

        return values;
    }

    /// <summary>参数框串行化（一次只问一个）。</summary>
    private static readonly SemaphoreSlim ParamGate = new(1, 1);

    /// <summary>
    /// 把运行结果变成提示：失败 / 预算自动停止始终可见（红色 / 橙条，长停留，可点开这次运行的报告）；
    /// 成功 / flow.stop 按设置（默认静默），用户主动停止与取消静默（聚合提示归 StopCore）。
    /// </summary>
    /// <param name="modeOverride">
    /// 非 null 时忽略用户设置（试运行传 <see cref="RunNoticeMode.always"/>）：试跑就是要立刻看到结果。
    /// </param>
    private static void NotifyFinished(ActionRunSession session, ActionRunResult result,
        RunNoticeMode? modeOverride, string? reportPath)
    {
        RunNoticeMode mode = RunNoticeMode.onFailure;
        try
        {
            var config = ConfigStore.LoadConfig();
            mode = config.RunNotice;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Flow", $"读取提示设置失败：{ex.Message}");
        }

        if (modeOverride is RunNoticeMode forced) mode = forced;

        RunResultNotice notice = RunNoticePolicy.Classify(result);
        if (!RunNoticePolicy.ShouldShow(notice, mode)) return;

        bool trial = modeOverride != null;
        string key = "run:" + session.RunId;
        string name = session.Label;

        if (notice == RunResultNotice.autoStopped)
        {
            ToastService.Show(result.Error ?? "已自动停止", $"动作已自动停止（{name}）",
                ToastService.LongMs, ToastKind.warning, key: key,
                onClick: () => OpenFailureReport(reportPath), actionText: "查看日志");
            return;
        }

        if (notice == RunResultNotice.failure)
        {
            // 标题已经带了步骤位置，正文里再重复一遍只会显得啰嗦。
            string body = result.Error ?? "执行失败";
            if (result.FailedStepLabel is { Length: > 0 } failedAt
                && body.StartsWith(failedAt, StringComparison.Ordinal))
                body = body[failedAt.Length..].TrimStart('：', ' ');

            // 失败性质（未找到 / 超时 / 前置条件）：正文里还没这么说时补一个短前缀，
            // 让人一眼分得清「没等到」和「参数写错」。
            if (result.ErrorKind is ActionErrorKind.notFound or ActionErrorKind.timeout
                or ActionErrorKind.precondition)
            {
                string kind = ActionErrors.Label(result.ErrorKind);
                if (!body.Contains(kind, StringComparison.Ordinal)) body = $"{kind} · {body}";
            }

            string title = result.FailedStepLabel is { Length: > 0 } label
                ? $"动作失败 · {StepLabel.Prose(label)}"
                : "动作失败";

            ToastService.Show(body, $"{title}（{name}）",
                ToastService.LongMs, ToastKind.error, key: key,
                onClick: () => OpenFailureReport(reportPath), actionText: "查看日志");
            return;
        }

        if (notice == RunResultNotice.success)
        {
            ToastService.Show(
                $"「{name}」· 执行 {result.Steps} 步（含循环）· {result.Elapsed.TotalMilliseconds:0} ms",
                trial ? "试运行完成" : "运行成功", 2500, ToastKind.success, key);
        }
    }

    /// <summary>
    /// 一步跑得太久（默认 30 秒）：写一条警告日志、把运行指示器改成「第 N 步已运行 X 秒」；
    /// 编辑器试运行把文案交给状态行。**不杀线程**，也不弹提示卡片（慢不等于要打断人）。
    /// </summary>
    private static void ReportSlowStep(ActionRunSession session, SlowStepInfo info,
        Action<SlowStepInfo>? forward, bool showInIndicator)
    {
        // 已经进入「等用户」了（计时器这一拍刚好晚到）：这不是慢，是人在操作。
        if (session.WaitingForUser) return;

        int seconds = Math.Max(1, (int)Math.Round(info.Elapsed.TotalSeconds));

        AppLog.Warn("Flow",
            $"「{session.Label}」{StepLabel.Prose(info.Label)}「{info.UnitName}」已运行 {seconds} 秒，仍在执行（没有可打断的等待点）");

        // 子运行（ShowInIndicator=false）只记日志：别把父运行 / 用户运行的指示器改成子运行视角。
        if (showInIndicator)
        {
            try
            {
                RecordingIndicatorWindow.ShowAutomation(
                    $"自动化中 · {StepLabel.Prose(info.Label)} 已运行 {seconds} 秒 · {MacroSettings.PlaybackStopHotkeyDisplay} 停止");
            }
            catch (Exception ex)
            {
                AppLog.Debug("Flow", $"更新运行指示器失败：{ex.Message}");
            }
        }

        try { forward?.Invoke(info); }
        catch (Exception ex) { AppLog.Debug("Flow", $"慢步骤回调失败：{ex.Message}"); }
    }

    /// <summary>
    /// 失败提示的「查看日志」按钮：优先打开**这次运行自己**的报告，没有就打开最新那份，
    /// 再没有就退回日志目录。
    /// </summary>
    internal static void OpenFailureReport(string? path)
    {
        try
        {
            string? report = !string.IsNullOrEmpty(path) && File.Exists(path)
                ? path
                : File.Exists(FailureLog.LatestPath) ? FailureLog.LatestPath : null;

            if (report != null)
            {
                Process.Start(new ProcessStartInfo { FileName = report, UseShellExecute = true });
                return;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Flow", $"打开失败报告失败：{ex.Message}");
        }

        OpenLogsFolder();
    }

    /// <summary>打开运行日志目录（失败报告不存在时的退路）。</summary>
    internal static void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Process.Start(new ProcessStartInfo
            {
                FileName = AppPaths.LogsDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Flow", $"打开日志目录失败：{ex.Message}");
        }
    }
}
