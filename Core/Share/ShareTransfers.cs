using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Core.Share;

/// <summary>传输任务类型：对方发到主机 / 主机共享内容被浏览器下载 / 主机本机另存为。</summary>
internal enum ShareTransferKind
{
    Receive,
    Send,
    SaveAs,
}

/// <summary>传输任务状态。</summary>
internal enum ShareTransferState
{
    Active,
    Cancelling,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>一次传输任务的只读快照（界面刷新与测试用）。</summary>
internal sealed class ShareTransferSnapshot
{
    public string Id { get; init; } = "";
    public ShareTransferKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string PeerName { get; init; } = "";
    public long TotalBytes { get; init; }
    public long DoneBytes { get; init; }
    public ShareTransferState State { get; init; }
    public string Error { get; init; } = "";
    public DateTime StartedAt { get; init; }
    public double SpeedBytesPerSec { get; init; }
    public long? EtaSeconds { get; init; }
    public int Percent { get; init; }
}

/// <summary>传输进度的纯逻辑：百分比、速度、剩余时间与格式化。</summary>
internal static class ShareTransferMath
{
    public static int Percent(long done, long total)
    {
        if (total <= 0 || done <= 0) return 0;
        if (done >= total) return 100;
        return (int)Math.Min(100, Math.Floor(done * 100.0 / total));
    }

    public static string FormatPercent(long done, long total) =>
        total > 0 ? Percent(done, total) + "%" : "—";

    public static string FormatSpeed(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 0) return "0 B/s";
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024:0.0} KB/s";
        if (bytesPerSec < 1024L * 1024 * 1024) return $"{bytesPerSec / (1024 * 1024):0.0} MB/s";
        return $"{bytesPerSec / (1024L * 1024 * 1024):0.00} GB/s";
    }

    public static long? EstimateRemainingSeconds(long done, long total, double bytesPerSec)
    {
        if (total <= 0 || done < 0) return null;
        if (done >= total) return 0;
        if (done <= 0 || bytesPerSec <= 0 || double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec))
            return null;
        return Math.Max(1, (long)Math.Ceiling((total - done) / bytesPerSec));
    }

    public static string FormatEta(long? seconds)
    {
        if (seconds == null) return "计算中";
        long s = seconds.Value;
        if (s <= 0) return "即将完成";
        if (s < 60) return $"{s} 秒";
        if (s < 3600) return $"{s / 60} 分 {s % 60} 秒";
        return $"{s / 3600} 小时 {s % 3600 / 60} 分";
    }
}

/// <summary>
/// 滑动窗口速度计（约 3 秒窗口）。样本由调用方给时间（秒），测试可完全确定地驱动。
/// 开始阶段（样本跨度不足 0.25 秒）返回 0，界面据此显示「计算中」而不是假 ETA。
/// </summary>
internal sealed class ShareSpeedMeter
{
    private const double WindowSeconds = 3.0;
    private const double MinSpanSeconds = 0.25;
    private readonly List<(double Time, long Bytes)> _samples = new();

    public void Reset(long doneBytes, double nowSeconds)
    {
        _samples.Clear();
        _samples.Add((nowSeconds, doneBytes));
    }

    public void Record(long doneBytes, double nowSeconds)
    {
        if (_samples.Count == 0)
        {
            _samples.Add((nowSeconds, doneBytes));
            return;
        }

        (double Time, long Bytes) last = _samples[^1];
        if (nowSeconds < last.Time) return;
        if (doneBytes == last.Bytes && nowSeconds - last.Time < 0.5) return;

        _samples.Add((nowSeconds, doneBytes));
        Prune(nowSeconds);
    }

    public double SpeedAt(double nowSeconds)
    {
        if (_samples.Count < 2) return 0;
        Prune(nowSeconds);
        if (_samples.Count < 2) return 0;

        (double Time, long Bytes) first = _samples[0];
        (double Time, long Bytes) last = _samples[^1];
        double span = last.Time - first.Time;
        long delta = last.Bytes - first.Bytes;
        if (span < MinSpanSeconds || delta <= 0) return 0;
        return delta / span;
    }

    private void Prune(double nowSeconds)
    {
        double cutoff = nowSeconds - WindowSeconds;
        while (_samples.Count > 2 && _samples[1].Time <= cutoff) _samples.RemoveAt(0);
    }
}

/// <summary>
/// 单次传输的操作句柄（由 <see cref="ShareTransferBoard"/> 创建）：进度上报与终态登记。
/// 句柄绑定创建时的任务代际；任务被取消、移除或被同一 uploadId 的新任务替换后，后续调用均为空操作。
/// </summary>
internal sealed class ShareTransferHandle
{
    private readonly ShareTransferBoard _board;
    private readonly ShareTransferBoard.Entry _owner;

    internal ShareTransferHandle(ShareTransferBoard board, string id, string uploadId, ShareTransferBoard.Entry owner, CancellationToken token)
    {
        _board = board;
        _owner = owner;
        Id = id;
        UploadId = uploadId;
        Token = token;
    }

    public string Id { get; }

    /// <summary>仅接收任务有：对应接收协议的 uploadId。</summary>
    public string UploadId { get; }

    public CancellationToken Token { get; }

    public bool IsCancelling => _board.IsCancelling(_owner);

    public void Report(long doneBytes) => _board.Report(_owner, doneBytes);

    /// <summary>完成；<paramref name="finalName"/> 用于接收改名后的最终文件名。</summary>
    public bool Complete(string? finalName = null) =>
        _board.Finish(_owner, ShareTransferState.Completed, finalName, "");

    /// <summary>完成，但把「移动目标文件」这一步放在任务表锁内执行，避免与取消竞争。</summary>
    public bool CompleteWith(Action commit, string? finalName = null) =>
        _board.CompleteWith(_owner, commit, finalName);

    public bool Fail(string? error) => _board.Finish(_owner, ShareTransferState.Failed, null, error ?? "失败");

    public bool Cancelled(string? error = null) =>
        _board.Finish(_owner, ShareTransferState.Cancelled, null, error ?? "");

    /// <summary>连接端断开 / 主动中止：安静移除任务，不发完成或失败提示。</summary>
    public void AbortByPeer() => _board.Remove(_owner);
}

/// <summary>
/// 进程内（UiHost）传输任务表：线程安全；任务不持久化。
/// 进度通知节流到约 200ms 一次；状态变化立即通知。
/// </summary>
internal sealed class ShareTransferBoard
{
    private const int ProgressNotifyMs = 200;
    private const int CancelGraceMs = 1200;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _tasks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _cancelledReceives = new(StringComparer.Ordinal);
    private long _seq;
    private long _lastChangedTicks = long.MinValue;
    private int _pendingNotify;

    /// <summary>进度 / 状态变化（可能来自任意线程；进度最多约每 200ms 一次）。</summary>
    public event Action? Changed;

    /// <summary>任务进入终态（Completed / Failed / Cancelled）时触发。</summary>
    public event Action<ShareTransferSnapshot>? Finished;

    internal sealed class Entry
    {
        public string Id = "";
        public string UploadId = "";
        public ShareTransferKind Kind;
        public string Name = "";
        public string PeerName = "";
        public string Destination = "";
        public long TotalBytes;
        public long DoneBytes;
        public ShareTransferState State = ShareTransferState.Active;
        public string Error = "";
        public DateTime StartedAtUtc;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly ShareSpeedMeter Meter = new();
        public CancellationTokenSource Cts = new();
    }

    public IReadOnlyList<ShareTransferSnapshot> Snapshot()
    {
        lock (_gate)
        {
            return _tasks.Values
                .OrderBy(e => e.StartedAtUtc)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => ToSnapshotLocked(e)).ToList();
        }
    }

    public bool IsReceiveCancelled(string uploadId)
    {
        lock (_gate) return _cancelledReceives.Contains(uploadId);
    }

    /// <summary>
    /// 正在接收中的 uploadId（任务表里仍有 Active / Cancelling 的 Receive 任务）：
    /// 不允许清除其未完成文件，避免与在途请求竞争。
    /// </summary>
    public bool IsReceiveActive(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State is ShareTransferState.Active or ShareTransferState.Cancelling;
        }
    }

    public void ClearReceiveCancelled()
    {
        lock (_gate) _cancelledReceives.Clear();
    }

    public ShareTransferHandle StartReceive(string uploadId, string name, string peerName, long totalBytes, long doneBytes)
    {
        string id = "rx:" + uploadId;
        CancellationTokenSource? oldCts = null;
        Entry entry;
        lock (_gate)
        {
            _cancelledReceives.Remove(uploadId);
            if (_tasks.Remove(id, out Entry? old))
            {
                oldCts = old.Cts;
            }

            entry = new Entry
            {
                Id = id,
                UploadId = uploadId,
                Kind = ShareTransferKind.Receive,
                Name = name,
                PeerName = peerName,
                TotalBytes = Math.Max(0, totalBytes),
                DoneBytes = Math.Max(0, doneBytes),
                State = ShareTransferState.Active,
                StartedAtUtc = DateTime.UtcNow,
            };
            entry.Meter.Reset(entry.DoneBytes, 0);
            _tasks[id] = entry;
        }

        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { /* 旧的已结束 */ }
            oldCts.Dispose();
        }

        Notify(force: true);
        return new ShareTransferHandle(this, entry.Id, uploadId, entry, entry.Cts.Token);
    }

    public ShareTransferHandle? FindReceiveHandle(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                ? new ShareTransferHandle(this, id, uploadId, entry, entry.Cts.Token)
                : null;
        }
    }

    public ShareTransferHandle StartSend(string name, string peerName, long totalBytes)
    {
        Entry entry = AddNew(ShareTransferKind.Send, name, peerName, "", Math.Max(0, totalBytes));
        Notify(force: true);
        return new ShareTransferHandle(this, entry.Id, "", entry, entry.Cts.Token);
    }

    /// <summary>
    /// 启动另存为任务；同一目标路径已有进行中的另存为任务时返回 null。
    /// </summary>
    public ShareTransferHandle? TryStartSaveAs(string name, string destinationPath, long totalBytes)
    {
        string dest = NormalizeDestination(destinationPath);
        Entry entry;
        lock (_gate)
        {
            if (_tasks.Values.Any(e => e.Kind == ShareTransferKind.SaveAs
                                       && e.State is ShareTransferState.Active or ShareTransferState.Cancelling
                                       && string.Equals(e.Destination, dest, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            entry = new Entry
            {
                Id = "tx:" + (++_seq),
                Kind = ShareTransferKind.SaveAs,
                Name = name,
                PeerName = "",
                Destination = dest,
                TotalBytes = Math.Max(0, totalBytes),
                StartedAtUtc = DateTime.UtcNow,
            };
            entry.Meter.Reset(0, 0);
            _tasks[entry.Id] = entry;
        }

        Notify(force: true);
        return new ShareTransferHandle(this, entry.Id, "", entry, entry.Cts.Token);
    }

    /// <summary>句柄调用：只更新自己所属的那一代任务；被替换或移除后为空操作。</summary>
    internal void Report(Entry entry, long doneBytes)
    {
        bool changed = false;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry) || entry.State != ShareTransferState.Active) return;
            long clamped = Math.Max(0, doneBytes);
            if (entry.TotalBytes > 0 && clamped > entry.TotalBytes) clamped = entry.TotalBytes;
            if (clamped != entry.DoneBytes)
            {
                entry.DoneBytes = clamped;
                entry.Meter.Record(clamped, entry.Clock.Elapsed.TotalSeconds);
                changed = true;
            }
        }

        if (changed) Notify(force: false);
    }

    /// <summary>请求取消：状态先变为「正在取消」，取消令牌触发；操作侧收尾时转为「已取消」。</summary>
    public bool Cancel(string id)
    {
        Entry? entry;
        CancellationTokenSource? cts = null;
        bool receive = false;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(id, out entry) || entry.State != ShareTransferState.Active) return false;
            entry.State = ShareTransferState.Cancelling;
            cts = entry.Cts;
            receive = entry.Kind == ShareTransferKind.Receive;
            if (receive && entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
        }

        Notify(force: true);
        try { cts!.Cancel(); } catch { /* 操作可能已结束 */ }

        Entry target = entry;
        // 没有在途请求时（例如分片间隙点取消）由兜底定时器收尾；只收尾发起取消的那一代。
        _ = Task.Delay(CancelGraceMs).ContinueWith(_ =>
        {
            ShareTransferSnapshot? snapshot = null;
            lock (_gate)
            {
                if (IsCurrentLocked(target) && target.State == ShareTransferState.Cancelling)
                {
                    _tasks.Remove(target.Id);
                    target.State = ShareTransferState.Cancelled;
                    snapshot = ToSnapshotLocked(target);
                }
            }
            if (snapshot != null)
            {
                Notify(force: true);
                FireFinished(snapshot);
            }
        }, TaskScheduler.Default);

        return true;
    }

    /// <summary>停止服务 / 重启：取消并清空所有网络任务；本机另存为任务不受影响。</summary>
    public void CancelAllNetwork()
    {
        var removed = new List<Entry>();
        lock (_gate)
        {
            List<Entry> network = _tasks.Values
                .Where(e => e.Kind != ShareTransferKind.SaveAs)
                .ToList();
            foreach (Entry entry in network)
            {
                _tasks.Remove(entry.Id);
                if (entry.Kind == ShareTransferKind.Receive && entry.UploadId.Length > 0)
                    _cancelledReceives.Add(entry.UploadId);
                removed.Add(entry);
            }
        }

        foreach (Entry entry in removed)
        {
            try { entry.Cts.Cancel(); } catch { /* 已结束 */ }
        }

        bool any = removed.Count > 0;
        if (any) Notify(force: true);
        foreach (Entry entry in removed)
        {
            ShareTransferSnapshot snap = SnapshotOf(entry, ShareTransferState.Cancelled);
            entry.Cts.Dispose();
            FireFinished(snap);
        }
    }

    internal bool IsCancelling(Entry entry)
    {
        lock (_gate)
        {
            return IsCurrentLocked(entry) && entry.State == ShareTransferState.Cancelling;
        }
    }

    /// <summary>任务表里该 id 当前仍是这一代（同一对象引用）才有效。</summary>
    private bool IsCurrentLocked(Entry entry) =>
        _tasks.TryGetValue(entry.Id, out Entry? current) && ReferenceEquals(current, entry);

    internal bool Finish(Entry entry, ShareTransferState state, string? finalName, string? error)
    {
        ShareTransferSnapshot snapshot;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry)) return false;
            _tasks.Remove(entry.Id);
            if (!string.IsNullOrEmpty(finalName)) entry.Name = finalName!;
            entry.Error = error ?? "";
            entry.State = state;
            snapshot = ToSnapshotLocked(entry);
            cts = entry.Cts;
        }

        cts.Dispose();
        Notify(force: true);
        FireFinished(snapshot);
        return true;
    }

    internal bool CompleteWith(Entry entry, Action commit, string? finalName)
    {
        ShareTransferSnapshot snapshot;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry)) return false;
            if (entry.State != ShareTransferState.Active)
            {
                // 已进入取消：不执行提交。
                if (entry.State == ShareTransferState.Cancelling)
                {
                    _tasks.Remove(entry.Id);
                    entry.State = ShareTransferState.Cancelled;
                    entry.Cts.Dispose();
                    snapshot = ToSnapshotLocked(entry);
                    goto notifyCancelled;
                }
                return false;
            }

            commit();
            _tasks.Remove(entry.Id);
            if (!string.IsNullOrEmpty(finalName)) entry.Name = finalName!;
            entry.State = ShareTransferState.Completed;
            snapshot = ToSnapshotLocked(entry);
            entry.Cts.Dispose();
        }

        Notify(force: true);
        FireFinished(snapshot);
        return true;

    notifyCancelled:
        Notify(force: true);
        FireFinished(snapshot);
        return false;
    }

    internal void Remove(Entry entry)
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (IsCurrentLocked(entry) && _tasks.Remove(entry.Id))
                cts = entry.Cts;
        }

        if (cts != null)
        {
            cts.Dispose();
            Notify(force: true);
        }
    }

    private Entry AddNew(ShareTransferKind kind, string name, string peerName, string destination, long totalBytes)
    {
        lock (_gate)
        {
            var entry = new Entry
            {
                Id = "tx:" + (++_seq),
                Kind = kind,
                Name = name,
                PeerName = peerName,
                Destination = destination,
                TotalBytes = totalBytes,
                StartedAtUtc = DateTime.UtcNow,
            };
            entry.Meter.Reset(0, 0);
            _tasks[entry.Id] = entry;
            return entry;
        }
    }

    private ShareTransferSnapshot ToSnapshotLocked(Entry entry)
    {
        double now = entry.Clock.Elapsed.TotalSeconds;
        double speed = entry.State == ShareTransferState.Active ? entry.Meter.SpeedAt(now) : 0;
        long? eta = entry.State == ShareTransferState.Active
            ? ShareTransferMath.EstimateRemainingSeconds(entry.DoneBytes, entry.TotalBytes, speed)
            : 0;
        return new ShareTransferSnapshot
        {
            Id = entry.Id,
            Kind = entry.Kind,
            Name = entry.Name,
            PeerName = entry.PeerName,
            TotalBytes = entry.TotalBytes,
            DoneBytes = entry.DoneBytes,
            State = entry.State,
            Error = entry.Error,
            StartedAt = entry.StartedAtUtc,
            SpeedBytesPerSec = speed,
            EtaSeconds = eta,
            Percent = ShareTransferMath.Percent(entry.DoneBytes, entry.TotalBytes),
        };
    }

    private static ShareTransferSnapshot SnapshotOf(Entry entry, ShareTransferState state) => new()
    {
        Id = entry.Id,
        Kind = entry.Kind,
        Name = entry.Name,
        PeerName = entry.PeerName,
        TotalBytes = entry.TotalBytes,
        DoneBytes = entry.DoneBytes,
        State = state,
        Error = entry.Error,
        StartedAt = entry.StartedAtUtc,
        SpeedBytesPerSec = 0,
        EtaSeconds = 0,
        Percent = ShareTransferMath.Percent(entry.DoneBytes, entry.TotalBytes),
    };

    private void Notify(bool force)
    {
        if (force)
        {
            Interlocked.Exchange(ref _lastChangedTicks, Environment.TickCount64);
            FireChanged();
            return;
        }

        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastChangedTicks);
        if (now - last >= ProgressNotifyMs)
        {
            Interlocked.Exchange(ref _lastChangedTicks, now);
            FireChanged();
            return;
        }

        if (Interlocked.Exchange(ref _pendingNotify, 1) != 0) return;
        int delay = (int)Math.Max(1, ProgressNotifyMs - (now - last));
        _ = Task.Delay(delay).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _pendingNotify, 0);
            Interlocked.Exchange(ref _lastChangedTicks, Environment.TickCount64);
            FireChanged();
        }, TaskScheduler.Default);
    }

    private void FireChanged()
    {
        try { Changed?.Invoke(); } catch { /* 界面刷新失败不影响传输 */ }
    }

    private void FireFinished(ShareTransferSnapshot snapshot)
    {
        try { Finished?.Invoke(snapshot); } catch { /* 提示失败不影响传输 */ }
    }

    private static string NormalizeDestination(string destinationPath)
    {
        try { return Path.GetFullPath(destinationPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return destinationPath; }
    }
}

/// <summary>默认传输任务表（UiHost 进程内单例；测试可另建 <see cref="ShareTransferBoard"/> 实例）。</summary>
internal static class ShareTransfers
{
    public static ShareTransferBoard Default { get; } = new();
}
