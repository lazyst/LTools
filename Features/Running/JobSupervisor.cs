using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;

namespace LTools.Features.Running;

/// <summary>
/// 值守：常驻运行结束后按退避自动重启。
/// </summary>
/// <remarks>
/// <para>
/// 不改运行内核，只订阅 <see cref="RunEvents.Changed"/>：结束事件里**不**直接 <c>StartNow</c>，
/// 而是记一条待重启、交给 250ms 定时器在别的线程上提交（避免在完成回调链里重入准入）。
/// </para>
/// <para>
/// 只对 <c>resident = true</c> 且 <c>restart != off</c> 的动作生效；用户停止 / 父运行停止 /
/// 值守停止 / 应用退出永不重启。退避从 <see cref="JobRestartPolicy"/> 一处来，稳定运行 60 秒清零。
/// </para>
/// </remarks>
internal static class JobSupervisor
{
    private static readonly object Gate = new();

    /// <summary>当前值守的动作 → 重启次数 / 最近结束原因（运行列表与托盘展示用）。</summary>
    private static readonly Dictionary<string, JobStateEntry> Entries = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, PendingRestart> Pending = new(StringComparer.Ordinal);

    /// <summary>每个动作最后一次「用户停止」的时刻：结束事件比它早的，不再排重启。</summary>
    private static readonly Dictionary<string, long> Stopped = new(StringComparer.Ordinal);
    private static long _stoppedAllTick;

    private static Timer? _timer;
    private static bool _started;
    private static bool _stopped;

    private sealed record PendingRestart(string ActionId, int NextAttempts, long DueTick);

    /// <summary>订阅运行事件并清空上一轮（进程内）的值守表；重复调用无副作用。</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            _stopped = false;
            Entries.Clear();
            Pending.Clear();
            Stopped.Clear();
            _stoppedAllTick = 0;
        }

        RunEvents.Changed += OnChanged;
    }

    /// <summary>退出流程调用：取消定时器、忽略后续运行事件（幂等）。</summary>
    public static void Stop()
    {
        RunEvents.Changed -= OnChanged;

        List<JobStateEntry> snapshot;
        lock (Gate)
        {
            if (!_started) return;
            _started = false;
            _stopped = true;
            Pending.Clear();
            _timer?.Dispose();
            _timer = null;

            // 退出时还在跑的常驻：记下是「应用退出」，下个进程只展示不恢复。
            foreach (JobStateEntry entry in Entries.Values)
            {
                if (ResidentActions.IsRunning(entry.ActionId))
                    entry.LastExitReason = RunStopReason.appExit.ToString();
            }

            snapshot = Entries.Values.Select(e => e.Clone()).ToList();
        }

        // 从没用过值守就别凭空创建一份空状态；用过（哪怕刚清空）就落一次最终内容。
        if (snapshot.Count > 0 || File.Exists(JobStateStore.FilePath))
            JobStateStore.SaveNow(snapshot);
    }

    /// <summary>用户停止某个动作：连它还在退避里的那次重启也一起取消。</summary>
    public static void Cancel(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return;

        bool changed;
        List<JobStateEntry> snapshot;
        lock (Gate)
        {
            if (!_started) return;
            // 记下停止时刻：已经结束但事件还没处理的那一份，Schedule 时按这个时间点压掉。
            Stopped[actionId] = Environment.TickCount64;
            changed = Entries.Remove(actionId) | Pending.Remove(actionId);
            StopTimerIfIdleLocked();
            snapshot = changed ? Entries.Values.Select(e => e.Clone()).ToList() : new List<JobStateEntry>();
        }

        if (changed) JobStateStore.Save(snapshot);
    }

    /// <summary>停止热键 / 全部停止：取消所有还在退避里的重启（正在跑的靠停止运行本身收尾）。</summary>
    public static void CancelPending()
    {
        bool changed;
        List<JobStateEntry> snapshot;
        lock (Gate)
        {
            if (!_started) return;
            // 全部停止：停止时刻之前已经结束的运行都不再排重启（避免「刚停完又起来」）。
            _stoppedAllTick = Environment.TickCount64;
            changed = Pending.Count > 0;
            Pending.Clear();
            _timer?.Dispose();
            _timer = null;

            // 正在跑的条目留着，等它的结束事件（reason=user）再删；没有运行的就直接清掉。
            foreach (string actionId in Entries.Keys.ToList())
            {
                if (ResidentActions.IsRunning(actionId)) continue;
                Entries.Remove(actionId);
                changed = true;
            }

            snapshot = Entries.Values.Select(e => e.Clone()).ToList();
        }

        if (changed) JobStateStore.Save(snapshot);
    }

    /// <summary>运行列表：这个动作当前的值守重启次数（没有值守返回 0）。</summary>
    public static int Attempts(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return 0;
        lock (Gate)
            return Entries.TryGetValue(actionId, out JobStateEntry? entry) ? entry.Attempts : 0;
    }

    /// <summary>运行列表 / 托盘：这个动作现在是否由值守托管（重启过、或正在跑且开了重启）。</summary>
    public static bool IsSupervised(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return false;
        lock (Gate) return Entries.ContainsKey(actionId);
    }

    /// <summary>运行列表：是否有常驻正在退避里等重启（没有实例，但还能取消）。</summary>
    public static bool HasPending
    {
        get { lock (Gate) return Pending.Count > 0; }
    }

    /// <summary>托盘提示：值守中 · 第 N 次 / 值守中 N 个；没有就返回空串。</summary>
    public static string TraySuffix()
    {
        List<JobStateEntry> entries;
        lock (Gate) entries = Entries.Values.OrderBy(e => e.ActionId, StringComparer.Ordinal).ToList();

        if (entries.Count == 0) return "";
        return entries.Count == 1
            ? $"值守中 · 第 {entries[0].Attempts + 1} 次"
            : $"值守中 {entries.Count} 个";
    }

    private static void OnChanged(RunSnapshot snapshot)
    {
        if (_stopped || string.IsNullOrWhiteSpace(snapshot.ActionId)) return;

        ActionDto? action = ActionRegistry.FindById(snapshot.ActionId);
        if (action?.Program is not { Resident: true } program || program.Restart == RestartMode.off)
        {
            Remove(snapshot.ActionId);
            return;
        }

        // 试运行 / 子运行永远不是常驻（即使动作声明了常驻），不能触发值守，也不清掉已有的值守状态。
        if (!snapshot.Resident) return;

        if (snapshot.Status == RunStatus.running)
        {
            TrackStart(snapshot);
            return;
        }

        if (!snapshot.IsFinished) return;

        if (!JobRestartPolicy.ShouldRestart(program.Restart, snapshot.StopReason))
        {
            Remove(snapshot.ActionId);
            return;
        }

        Schedule(snapshot, program);
    }

    private static void TrackStart(RunSnapshot snapshot)
    {
        List<JobStateEntry>? snapshotEntries = null;
        lock (Gate)
        {
            if (_stopped) return;

            if (snapshot.Source == RunSource.Supervisor)
            {
                if (Entries.TryGetValue(snapshot.ActionId, out JobStateEntry? entry))
                {
                    entry.LastStartTick = snapshot.StartedTick;
                    snapshotEntries = Entries.Values.Select(e => e.Clone()).ToList();
                }
            }
            else
            {
                // 用户 / 触发 / 接口手动拉起：重启次数从 0 重新算（之前值守的旧记录不继承）。
                Entries[snapshot.ActionId] = new JobStateEntry
                {
                    ActionId = snapshot.ActionId,
                    Attempts = 0,
                    LastExitReason = "",
                    LastStartTick = snapshot.StartedTick,
                };
                snapshotEntries = Entries.Values.Select(e => e.Clone()).ToList();
            }
        }

        if (snapshotEntries != null) JobStateStore.Save(snapshotEntries);
    }

    private static void Schedule(RunSnapshot snapshot, ActionProgram program)
    {
        List<JobStateEntry>? snapshotEntries;
        int delay;
        bool suppressed = false;
        lock (Gate)
        {
            if (_stopped) return;

            // 用户停止（单条 / 全部）发生在这次结束之前：这份运行不再排重启。
            // Schedule 和 Cancel 在不同线程上，必须用「停止时刻 vs 结束时刻」比，不能只看表里还有没有记录。
            long stoppedAt = Math.Max(_stoppedAllTick,
                Stopped.TryGetValue(snapshot.ActionId, out long stopTick) ? stopTick : 0);
            if (snapshot.FinishedTick <= stoppedAt)
            {
                Entries.Remove(snapshot.ActionId);
                Pending.Remove(snapshot.ActionId);
                StopTimerIfIdleLocked();
                snapshotEntries = Entries.Values.Select(e => e.Clone()).ToList();
                suppressed = true;
                delay = 0;
            }
            else
            {
                Entries.TryGetValue(snapshot.ActionId, out JobStateEntry? entry);
                int attempts = JobRestartPolicy.NormalizeAttempts(entry?.Attempts ?? 0, snapshot.ElapsedMs);
                delay = JobRestartPolicy.NextDelayMs(attempts, program.RestartBackoffMs, snapshot.ElapsedMs);

                entry = entry ?? new JobStateEntry { ActionId = snapshot.ActionId };
                entry.Attempts = attempts;
                entry.LastExitReason = snapshot.StopReason.ToString();
                entry.LastStartTick = snapshot.StartedTick;
                Entries[snapshot.ActionId] = entry;

                Pending[snapshot.ActionId] = new PendingRestart(snapshot.ActionId, attempts + 1,
                    Environment.TickCount64 + delay);
                EnsureTimerLocked();
                snapshotEntries = Entries.Values.Select(e => e.Clone()).ToList();
            }
        }

        if (suppressed)
        {
            JobStateStore.Save(snapshotEntries);
            return;
        }

        AppLog.Info("Job", $"「{snapshot.Label}」结束（{snapshot.StopReason}），{delay} 毫秒后重启");
        JobStateStore.Save(snapshotEntries);
    }

    private static void EnsureTimerLocked()
    {
        if (_timer != null || _stopped) return;
        _timer = new Timer(static _ => Tick(), null, 250, 250);
    }

    private static void Tick()
    {
        if (_stopped) return;

        var due = new List<PendingRestart>();
        lock (Gate)
        {
            if (_stopped) return;

            long now = Environment.TickCount64;
            foreach (var pair in Pending.ToList())
            {
                if (pair.Value.DueTick > now) continue;
                due.Add(pair.Value);
                Pending.Remove(pair.Key);
            }

            StopTimerIfIdleLocked();
        }

        foreach (PendingRestart restart in due) TryStart(restart);
    }

    private static void TryStart(PendingRestart restart)
    {
        ActionDto? action = ActionRegistry.FindById(restart.ActionId);
        if (action?.Program is not { Resident: true } program || program.Restart == RestartMode.off)
        {
            Remove(restart.ActionId);
            return;
        }

        // 已经有一份在跑（用户刚手动拉起 / 上一次提交还没收尾）：让它的结束事件接管，别叠一份。
        if (ResidentActions.IsRunning(restart.ActionId)) return;

        lock (Gate)
        {
            if (_stopped || !_started) return;
            // 用户停止（单条 / 全部）已经把这条值守记录删掉：这次到期重启作废。
            if (!Entries.ContainsKey(restart.ActionId)) return;
        }

        var job = new RunJob
        {
            Program = action.Program,
            Name = action.Name,
            ActionId = action.Id,
            Source = RunSource.Supervisor,
            Resident = true,
            AllowResident = true,
            Notify = false,
            NeedsAsk = false,
            ShowInIndicator = false,
            InitialVariables = ActionParamMemory.For(action.Id),
        };

        var (submission, handle) = RunCoordinator.SubmitCore(job);
        if (submission == RunSubmission.Started && handle != null)
        {
            // 退出 / Stop() / 用户停止恰好发生在提交过程中：立即把刚起来的这一份停掉。
            // 用户停止会删掉值守记录；提交期间 TrackStart 不会给 Supervisor 重建记录，所以这里能识别。
            bool stopped;
            lock (Gate) stopped = _stopped || !_started || !Entries.ContainsKey(restart.ActionId);
            if (stopped)
            {
                RunCoordinator.Cancel(handle.RunId, RunStopReason.supervisor);
                return;
            }

            int attempts = Math.Max(1, restart.NextAttempts);
            List<JobStateEntry> snapshot;
            lock (Gate)
            {
                if (Entries.TryGetValue(restart.ActionId, out JobStateEntry? entry))
                {
                    entry.Attempts = attempts;
                    entry.LastStartTick = Environment.TickCount64;
                }
                snapshot = Entries.Values.Select(e => e.Clone()).ToList();
            }

            AppLog.Info("Job", $"值守重启「{action.Name}」第 {attempts + 1} 次");
            JobStateStore.Save(snapshot);
            return;
        }

        if (ResidentActions.IsRunning(restart.ActionId)) return;

        // 启动失败 / 线程没起来：按基础退避再排一次，别丢下这个动作。
        Reschedule(restart, program.RestartBackoffMs);
    }

    private static void Reschedule(PendingRestart restart, int backoffMs)
    {
        lock (Gate)
        {
            if (_stopped || Pending.ContainsKey(restart.ActionId)) return;

            int delay = JobRestartPolicy.NormalizeBackoff(backoffMs);
            Pending[restart.ActionId] = restart with { DueTick = Environment.TickCount64 + delay };
            EnsureTimerLocked();
        }
    }

    private static void Remove(string actionId)
    {
        bool changed;
        List<JobStateEntry> snapshot;
        lock (Gate)
        {
            if (!_started) return;
            changed = Entries.Remove(actionId) | Pending.Remove(actionId);
            StopTimerIfIdleLocked();
            snapshot = Entries.Values.Select(e => e.Clone()).ToList();
        }

        if (changed) JobStateStore.Save(snapshot);
    }

    private static void StopTimerIfIdleLocked()
    {
        if (Pending.Count > 0) return;
        _timer?.Dispose();
        _timer = null;
    }
}
