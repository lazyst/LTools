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
    /// <summary>首页已取消/失败，但残留文件删除失败，保留记录等待「删除残留文件」重试。</summary>
    Residual,
    /// <summary>正在重试删除残留文件。</summary>
    Cleaning,
    /// <summary>发送方取消 / 断连 / 超时 / 失败后保留的接收行：显示最后进度，可续传或由主机「清理已传分片」。</summary>
    Interrupted,
}

/// <summary>取消来源（界面据此区分主机取消 / 发送方取消 / 断线 / 超时）。</summary>
internal enum ShareTransferCancelReason
{
    None,
    Host,
    Peer,
    Disconnected,
    Timeout,
}

/// <summary>接收任务清理临时文件的结果（删除失败不吞掉，交给界面保留残留记录）。</summary>
internal sealed class ShareFileCleanupResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";

    public static ShareFileCleanupResult Success => new() { Ok = true };
    public static ShareFileCleanupResult Failed(string error) => new() { Ok = false, Error = error };
}

/// <summary>发送方显式取消接收任务的结果。</summary>
internal enum SharePeerCancelResult
{
    Accepted,
    NotFound,
    Stale,
    Residual,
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
    public string SessionId { get; init; } = "";
    public ShareTransferCancelReason CancelReason { get; init; }
    /// <summary>从磁盘 .partial 扫描出的无主/孤儿残留分片（重启或崩溃后仍可列出与清理）。</summary>
    public bool DiskResidual { get; init; }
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

/// <summary>一次接收任务的在途请求租约；释放后由任务表决定清理/终态。</summary>
internal sealed class ShareTransferRequestLease : IDisposable
{
    private readonly ShareTransferBoard _board;
    private readonly ShareTransferBoard.Entry _entry;
    private int _disposed;

    internal ShareTransferRequestLease(ShareTransferBoard board, ShareTransferBoard.Entry entry)
    {
        _board = board;
        _entry = entry;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _board.EndRequest(_entry);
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

    public string SessionId => _owner.SessionId;

    public CancellationToken Token { get; }

    public bool IsCancelling => _board.IsCancelling(_owner);

    public ShareTransferCancelReason CancelReason => _board.GetCancelReason(_owner);

    public void Report(long doneBytes) => _board.Report(_owner, doneBytes);

    /// <summary>进入一次接收请求（append / finish）；任务已取消或已被替换时返回 null。</summary>
    public ShareTransferRequestLease? TryBeginRequest() =>
        _board.TryBeginRequest(_owner) ? new ShareTransferRequestLease(_board, _owner) : null;

    /// <summary>发送方显式取消 / 断线 / 超时：保留 .part，结束当前请求后保留「待续传」行与最后进度。</summary>
    public void MarkPeerStopped(ShareTransferCancelReason reason, long? doneBytes = null) =>
        _board.MarkPeerStopped(_owner, reason, doneBytes);

    /// <summary>接收落盘写入失败等：保留已接收分片与行，等待续传或主机清理。</summary>
    public bool KeepInterrupted(string? error, long? doneBytes = null) =>
        _board.KeepInterrupted(_owner, error, doneBytes);

    /// <summary>失败但不需要清理（例如可续传的磁盘写入错误）。</summary>
    public bool Fail(string? error) => _board.Finish(_owner, ShareTransferState.Failed, null, error ?? "失败");

    /// <summary>数据无效/失败且必须删除临时文件；删除失败进入残留记录。</summary>
    public void FailWithCleanup(string error)
    {
        ShareFileCleanupResult result = _board.RunCleanupDelegate(_owner);
        if (result.Ok) _board.Finish(_owner, ShareTransferState.Failed, null, error);
        else _board.RetainResidual(_owner, error, result.Error);
    }

    /// <summary>完成；<paramref name="finalName"/> 用于接收改名后的最终文件名。</summary>
    public bool Complete(string? finalName = null) =>
        _board.Finish(_owner, ShareTransferState.Completed, finalName, "");

    /// <summary>完成，但把「移动目标文件」这一步放在任务表锁内执行，避免与取消竞争。</summary>
    public bool CompleteWith(Action commit, string? finalName = null) =>
        _board.CompleteWith(_owner, commit, finalName);

    /// <summary>完成并原子提交接收文件，返回值是最终落盘文件名（重名冲突时自动带序号）。</summary>
    public bool CompleteWithResult(Func<string> commit) =>
        _board.CompleteWithResult(_owner, commit);

    public bool Cancelled(string? error = null) =>
        _board.Finish(_owner, ShareTransferState.Cancelled, null, error ?? "");

    /// <summary>连接端断开 / 主动中止（下载任务安静清理用；接收任务改用 MarkPeerStopped）。</summary>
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
    private readonly Dictionary<string, int> _requestCounts = new(StringComparer.Ordinal);
    private long _seq;
    private long _lastChangedTicks = long.MinValue;
    private int _pendingNotify;

    /// <summary>进度 / 状态变化（可能来自任意线程；进度最多约每 200ms 一次）。</summary>
    public event Action? Changed;

    /// <summary>任务进入终态 / 残留待删除状态时触发。</summary>
    public event Action<ShareTransferSnapshot>? Finished;

    internal sealed class Entry
    {
        public string Id = "";
        public string UploadId = "";
        public string SessionId = "";
        public string OwnerClientId = "";
        public ShareTransferKind Kind;
        public string Name = "";
        public string PeerName = "";
        public string Destination = "";
        public long TotalBytes;
        public long DoneBytes;
        public ShareTransferState State = ShareTransferState.Active;
        public ShareTransferCancelReason CancelReason;
        public string Error = "";
        public DateTime StartedAtUtc;
        public DateTime LastActivityUtc;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly ShareSpeedMeter Meter = new();
        public CancellationTokenSource Cts = new();
        public int ActiveRequests;
        public bool CleanupRunning;
        public bool CleanupFromInterrupted;
        public bool DiskResidual;
        public Func<ShareFileCleanupResult>? Cleanup;
        public readonly TaskCompletionSource<bool> Settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
    /// 正在接收中的 uploadId（任务表里仍有 Active / Cancelling / Cleaning 的 Receive 任务）：
    /// 不允许清除其未完成文件，避免与在途请求竞争。
    /// </summary>
    public bool IsReceiveActive(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State is ShareTransferState.Active
                       or ShareTransferState.Cancelling
                       or ShareTransferState.Cleaning;
        }
    }

    public bool IsReceiveResidual(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State == ShareTransferState.Residual;
        }
    }

    public bool IsReceiveCleaning(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State == ShareTransferState.Cleaning;
        }
    }

    /// <summary>残留下载或正在清理残留：同 uploadId 不得重新 init / 续写。</summary>
    public bool IsReceiveResidualOrCleaning(string uploadId) =>
        IsReceiveResidual(uploadId) || IsReceiveCleaning(uploadId);

    /// <summary>发送方取消 / 断连 / 超时 / 失败后保留的待续传行（不活跃，可续传或清理分片）。</summary>
    public bool IsReceiveInterrupted(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State == ShareTransferState.Interrupted;
        }
    }

    public bool TryGetReceiveState(string uploadId, out ShareTransferState state, out ShareTransferCancelReason reason)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            if (_tasks.TryGetValue(id, out Entry? entry) && entry.Kind == ShareTransferKind.Receive)
            {
                state = entry.State;
                reason = entry.CancelReason;
                return true;
            }
        }
        state = default;
        reason = default;
        return false;
    }

    public bool IsReceiveCancelling(string uploadId)
    {
        string id = "rx:" + uploadId;
        lock (_gate)
        {
            return _tasks.TryGetValue(id, out Entry? entry)
                   && entry.Kind == ShareTransferKind.Receive
                   && entry.State is ShareTransferState.Cancelling or ShareTransferState.Cleaning;
        }
    }

    public bool HasActiveRequests(string uploadId)
    {
        lock (_gate) return _requestCounts.TryGetValue(uploadId, out int count) && count > 0;
    }

    public void ClearReceiveCancelled()
    {
        lock (_gate) _cancelledReceives.Clear();
    }

    public ShareTransferHandle StartReceive(string uploadId, string name, string peerName, long totalBytes, long doneBytes,
        string sessionId, string ownerClientId, Func<ShareFileCleanupResult>? cleanup) =>
        TryStartReceive(uploadId, name, peerName, totalBytes, doneBytes, sessionId, ownerClientId, cleanup)
        ?? throw new InvalidOperationException("该接收正在清理临时分片，暂时不能重新开始");

    /// <summary>开始 / 续传一次接收；旧行若正在清理分片则返回 null，避免与新任务争用文件。</summary>
    public ShareTransferHandle? TryStartReceive(string uploadId, string name, string peerName, long totalBytes, long doneBytes,
        string sessionId, string ownerClientId, Func<ShareFileCleanupResult>? cleanup)
    {
        string id = "rx:" + uploadId;
        CancellationTokenSource? oldCts = null;
        Entry entry;
        lock (_gate)
        {
            if (_tasks.TryGetValue(id, out Entry? running) && running.CleanupRunning)
                return null;
            _cancelledReceives.Remove(uploadId);
            if (_tasks.Remove(id, out Entry? old))
            {
                oldCts = old.Cts;
                old.Settled.TrySetResult(true);
            }

            entry = new Entry
            {
                Id = id,
                UploadId = uploadId,
                SessionId = sessionId,
                OwnerClientId = ownerClientId,
                Kind = ShareTransferKind.Receive,
                Name = name,
                PeerName = peerName,
                TotalBytes = Math.Max(0, totalBytes),
                DoneBytes = Math.Max(0, doneBytes),
                State = ShareTransferState.Active,
                StartedAtUtc = DateTime.UtcNow,
                LastActivityUtc = DateTime.UtcNow,
                Cleanup = cleanup,
            };
            entry.Meter.Reset(entry.DoneBytes, 0);
            _tasks[id] = entry;
        }

        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { /* 旧代已结束 */ }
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
                LastActivityUtc = DateTime.UtcNow,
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
                entry.LastActivityUtc = DateTime.UtcNow;
                entry.Meter.Record(clamped, entry.Clock.Elapsed.TotalSeconds);
                changed = true;
            }
        }

        if (changed) Notify(force: false);
    }

    internal bool TryBeginRequest(Entry entry)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(entry) || entry.State != ShareTransferState.Active) return false;
            entry.ActiveRequests++;
            entry.LastActivityUtc = DateTime.UtcNow;
            _requestCounts.TryGetValue(entry.UploadId, out int count);
            _requestCounts[entry.UploadId] = count + 1;
            return true;
        }
    }

    internal void EndRequest(Entry entry)
    {
        bool scheduleCleanup = false;
        bool finishPeer = false;
        ShareTransferSnapshot? peerSnapshot = null;
        CancellationTokenSource? peerCts = null;
        lock (_gate)
        {
            if (entry.ActiveRequests > 0) entry.ActiveRequests--;
            if (entry.UploadId.Length > 0 && _requestCounts.TryGetValue(entry.UploadId, out int count))
            {
                if (count <= 1) _requestCounts.Remove(entry.UploadId);
                else _requestCounts[entry.UploadId] = count - 1;
            }
            entry.LastActivityUtc = DateTime.UtcNow;

            if (!IsCurrentLocked(entry)) return;

            if (entry.Kind == ShareTransferKind.Receive && entry.State == ShareTransferState.Cancelling && entry.ActiveRequests == 0)
            {
                if (entry.CancelReason == ShareTransferCancelReason.Host && entry.Cleanup != null)
                {
                    if (!entry.CleanupRunning)
                    {
                        entry.CleanupRunning = true;
                        entry.CleanupFromInterrupted = false;
                        scheduleCleanup = true;
                    }
                }
                else if (entry.CancelReason is ShareTransferCancelReason.Peer
                         or ShareTransferCancelReason.Disconnected
                         or ShareTransferCancelReason.Timeout
                         or ShareTransferCancelReason.None)
                {
                    // 发送方取消 / 断线 / 超时：保留行与最后进度，供续传或主机清理已传分片。
                    entry.State = ShareTransferState.Interrupted;
                    entry.Error = "";
                    if (entry.CancelReason == ShareTransferCancelReason.None)
                        entry.CancelReason = ShareTransferCancelReason.Peer;
                    entry.CleanupFromInterrupted = false;
                    entry.LastActivityUtc = DateTime.UtcNow;
                    if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
                    peerCts = entry.Cts;
                    peerSnapshot = ToSnapshotLocked(entry);
                    entry.Settled.TrySetResult(true);
                    finishPeer = true;
                }
            }
        }

        if (scheduleCleanup)
        {
            _ = Task.Run(() => RunHostCleanup(entry));
        }
        else if (finishPeer)
        {
            if (peerCts != null)
            {
                try { peerCts.Cancel(); } catch { /* 已结束 */ }
            }
            Notify(force: true);
            if (peerSnapshot != null) FireFinished(peerSnapshot);
        }
    }

    /// <summary>请求取消：接收任务（配置了清理委托）停止写入并删除半截文件，删除失败保留残留记录。</summary>
    public bool Cancel(string id)
    {
        Entry? entry;
        CancellationTokenSource? cts = null;
        bool scheduleCleanup = false;
        bool receiveCleanup = false;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(id, out entry) || entry.State != ShareTransferState.Active) return false;
            entry.State = ShareTransferState.Cancelling;
            entry.CancelReason = ShareTransferCancelReason.Host;
            cts = entry.Cts;
            if (entry.Kind == ShareTransferKind.Receive)
            {
                if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
                if (entry.Cleanup != null)
                {
                    receiveCleanup = true;
                    if (entry.ActiveRequests == 0 && !entry.CleanupRunning)
                    {
                        entry.CleanupRunning = true;
                        scheduleCleanup = true;
                    }
                }
            }
        }

        Notify(force: true);
        try { cts!.Cancel(); } catch { /* 操作可能已结束 */ }

        if (receiveCleanup)
        {
            if (scheduleCleanup) _ = Task.Run(() => RunHostCleanup(entry));
            return true;
        }

        Entry target = entry;
        // 没有在途请求时（例如分片间隙点取消 / 另存为 / 下载）由兜底定时器收尾；只收尾发起取消的那一代。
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
                    target.Settled.TrySetResult(true);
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

    /// <summary>主机在接收界面取消失败/校验失败后残留文件删除失败：保留记录，点击「删除残留文件」重试。</summary>
    public bool RetryResidualCleanup(string id)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(id, out entry) || entry.State != ShareTransferState.Residual || entry.Cleanup == null)
                return false;
            entry.State = ShareTransferState.Cleaning;
            entry.CleanupRunning = true;
            entry.CleanupFromInterrupted = false;
            entry.Error = "";
        }
        Notify(force: true);
        Entry target = entry;
        _ = Task.Run(() => RunHostCleanup(target));
        return true;
    }

    /// <summary>主机清理发送方取消 / 断连 / 超时 / 失败后保留的已传分片：成功后移除行并提示，失败进残留记录可重试。</summary>
    public bool CleanupInterruptedReceive(string id)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(id, out entry) || entry.Kind != ShareTransferKind.Receive
                || entry.State != ShareTransferState.Interrupted || entry.Cleanup == null)
                return false;
            entry.State = ShareTransferState.Cleaning;
            entry.CleanupRunning = true;
            entry.CleanupFromInterrupted = true;
            entry.Error = "";
        }
        Notify(force: true);
        Entry target = entry;
        _ = Task.Run(() => RunHostCleanup(target));
        return true;
    }

    /// <summary>连接端清除未完成分片后，同步清掉主机窗口保留的待续传行（仅 Interrupted，不触碰活跃/残留行）。</summary>
    public bool ForgetInterruptedReceive(string uploadId)
    {
        Entry? removed;
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            string id = "rx:" + uploadId;
            if (!_tasks.TryGetValue(id, out Entry? entry) || entry.Kind != ShareTransferKind.Receive
                || entry.State != ShareTransferState.Interrupted || entry.CleanupRunning)
                return false;
            _tasks.Remove(id);
            entry.State = ShareTransferState.Cancelled;
            entry.Error = "";
            entry.CleanupFromInterrupted = false;
            cts = entry.Cts;
            entry.Settled.TrySetResult(true);
            removed = entry;
        }
        if (removed == null) return false;
        if (cts != null)
        {
            try { cts.Dispose(); } catch { /* 已结束 */ }
        }
        Notify(force: true);
        return true;
    }

    /// <summary>
    /// 扫描 .partial 并把孤儿/无主残留同步到任务表（Residual 行）。
    /// 不显示或删除活跃接收及可续传未完成项对应的分片；已经由内存任务管理的同 uploadId 行保持原状态。
    /// </summary>
    public int SyncDiskResiduals(string partialDir)
    {
        IReadOnlyList<ShareDiskResidual> residuals = SharePartials.ScanResiduals(partialDir);
        var byId = residuals.ToDictionary(r => r.UploadId, StringComparer.OrdinalIgnoreCase);
        var removedCts = new List<CancellationTokenSource>();
        bool changed = false;
        int count = 0;
        lock (_gate)
        {
            foreach (var pair in _tasks.ToList())
            {
                Entry entry = pair.Value;
                if (!entry.DiskResidual || entry.CleanupRunning) continue;
                if (byId.ContainsKey(entry.UploadId)) continue;
                _tasks.Remove(pair.Key);
                entry.State = ShareTransferState.Cancelled;
                entry.Error = "";
                entry.Settled.TrySetResult(true);
                removedCts.Add(entry.Cts);
                changed = true;
            }

            foreach (ShareDiskResidual residual in residuals)
            {
                string id = "rx:" + residual.UploadId;
                string peer = string.IsNullOrWhiteSpace(residual.FromName)
                    ? ShareOptions.FallbackPeerName
                    : residual.FromName;
                if (_tasks.TryGetValue(id, out Entry? existing))
                {
                    if (!existing.DiskResidual || existing.CleanupRunning) continue;
                    // 残留清理失败时可能已删掉 .json / 改坏 meta：保留上次可读的名称、总量与来源，避免行信息闪回 uploadId。
                    string nextName = residual.Meta != null || string.IsNullOrEmpty(existing.Name)
                        ? residual.Name
                        : existing.Name;
                    long nextTotal = residual.TotalBytes > 0 ? residual.TotalBytes : existing.TotalBytes;
                    string nextPeer = !string.IsNullOrWhiteSpace(residual.FromName)
                        ? residual.FromName
                        : (string.IsNullOrWhiteSpace(existing.PeerName) ? peer : existing.PeerName);
                    if (!string.Equals(existing.Name, nextName, StringComparison.Ordinal)
                        || existing.TotalBytes != nextTotal
                        || existing.DoneBytes != residual.PartBytes
                        || !string.Equals(existing.PeerName, nextPeer, StringComparison.Ordinal))
                    {
                        existing.Name = nextName;
                        existing.TotalBytes = nextTotal;
                        existing.DoneBytes = residual.PartBytes;
                        existing.PeerName = nextPeer;
                        changed = true;
                    }
                    count++;
                    continue;
                }

                var entry = new Entry
                {
                    Id = id,
                    UploadId = residual.UploadId,
                    SessionId = "",
                    OwnerClientId = residual.Meta?.ClientId ?? "",
                    Kind = ShareTransferKind.Receive,
                    Name = residual.Name,
                    PeerName = peer,
                    TotalBytes = Math.Max(0, residual.TotalBytes),
                    DoneBytes = Math.Max(0, residual.PartBytes),
                    State = ShareTransferState.Residual,
                    StartedAtUtc = DateTime.UtcNow,
                    LastActivityUtc = DateTime.UtcNow,
                    DiskResidual = true,
                    Cleanup = () => SharePartials.DeleteFiles(residual.PartPath, residual.MetaPath, residual.PartialDir),
                };
                entry.Meter.Reset(entry.DoneBytes, 0);
                _tasks[id] = entry;
                changed = true;
                count++;
            }
        }

        foreach (CancellationTokenSource cts in removedCts)
        {
            try { cts.Dispose(); } catch { /* 已结束 */ }
        }
        if (changed) Notify(force: true);
        return count;
    }

    private void RunHostCleanup(Entry target)
    {
        bool fromInterrupted = target.CleanupFromInterrupted;
        ShareFileCleanupResult result;
        try { result = target.Cleanup?.Invoke() ?? ShareFileCleanupResult.Success; }
        catch (Exception ex) { result = ShareFileCleanupResult.Failed(ex.Message); }

        ShareTransferSnapshot snapshot;
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (!IsCurrentLocked(target))
            {
                target.CleanupRunning = false;
                return;
            }
            bool residualRetry = !fromInterrupted && target.State == ShareTransferState.Cleaning;
            target.CleanupRunning = false;
            target.CleanupFromInterrupted = false;
            if (result.Ok)
            {
                _tasks.Remove(target.Id);
                target.State = ShareTransferState.Cancelled;
                target.Error = fromInterrupted ? "split_cleaned" : residualRetry ? "residual_removed" : "";
                snapshot = ToSnapshotLocked(target);
                cts = target.Cts;
                target.Settled.TrySetResult(true);
            }
            else
            {
                target.State = ShareTransferState.Residual;
                target.Error = result.Error;
                snapshot = ToSnapshotLocked(target);
                target.Settled.TrySetResult(true);
            }
        }

        if (cts != null)
        {
            try { cts.Dispose(); } catch { /* 已结束 */ }
        }
        Notify(force: true);
        FireFinished(snapshot);
    }

    internal ShareFileCleanupResult RunCleanupDelegate(Entry entry)
    {
        try { return entry.Cleanup?.Invoke() ?? ShareFileCleanupResult.Success; }
        catch (Exception ex) { return ShareFileCleanupResult.Failed(ex.Message); }
    }

    internal void RetainResidual(Entry entry, string error, string cleanupError)
    {
        ShareTransferSnapshot snapshot;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry)) return;
            entry.State = ShareTransferState.Residual;
            entry.CancelReason = ShareTransferCancelReason.None;
            entry.CleanupFromInterrupted = false;
            entry.Error = string.IsNullOrWhiteSpace(cleanupError)
                ? error
                : error + "；残留文件删除失败：" + cleanupError;
            snapshot = ToSnapshotLocked(entry);
        }
        Notify(force: true);
        FireFinished(snapshot);
    }

    internal ShareTransferCancelReason GetCancelReason(Entry entry)
    {
        lock (_gate) return entry.CancelReason;
    }

    internal void MarkPeerStopped(Entry entry, ShareTransferCancelReason reason, long? doneBytes = null)
    {
        CancellationTokenSource? cts = null;
        bool finishNow = false;
        ShareTransferSnapshot? snapshot = null;
        bool changed = false;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry) || entry.Kind != ShareTransferKind.Receive) return;
            if (doneBytes.HasValue)
            {
                long clamped = ClampDone(entry, doneBytes.Value);
                if (clamped != entry.DoneBytes)
                {
                    entry.DoneBytes = clamped;
                    changed = true;
                }
                entry.LastActivityUtc = DateTime.UtcNow;
            }

            if (entry.State == ShareTransferState.Active)
            {
                entry.State = ShareTransferState.Cancelling;
                entry.CancelReason = reason;
                if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
                entry.LastActivityUtc = DateTime.UtcNow;
                cts = entry.Cts;
                changed = true;
            }
            else if (entry.State == ShareTransferState.Cancelling)
            {
                // 已有更明确来源（例如发送方显式取消）时保留，不被随后到达的 RequestAborted 覆盖。
                if (entry.CancelReason is ShareTransferCancelReason.None
                    or ShareTransferCancelReason.Disconnected
                    or ShareTransferCancelReason.Timeout)
                {
                    entry.CancelReason = reason;
                    changed = true;
                }
            }
            else if (entry.State == ShareTransferState.Interrupted)
            {
                // 已保留为待续传行：只同步最后进度，不重复触发终态提示。
            }
            else
            {
                return;
            }

            if (entry.State == ShareTransferState.Cancelling
                && entry.ActiveRequests == 0 && entry.CancelReason != ShareTransferCancelReason.Host)
            {
                // 取消 / 断线 / 超时：保留行与最后进度（等续传或主机清理分片），不移除任务。
                entry.State = ShareTransferState.Interrupted;
                entry.Error = "";
                if (entry.CancelReason == ShareTransferCancelReason.None)
                    entry.CancelReason = ShareTransferCancelReason.Peer;
                entry.CleanupFromInterrupted = false;
                entry.LastActivityUtc = DateTime.UtcNow;
                snapshot = ToSnapshotLocked(entry);
                entry.Settled.TrySetResult(true);
                finishNow = true;
            }
        }

        if (changed || finishNow) Notify(force: true);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* 已结束 */ }
        }
        if (finishNow && snapshot != null) FireFinished(snapshot);
    }

    internal bool KeepInterrupted(Entry entry, string? error, long? doneBytes = null)
    {
        ShareTransferSnapshot snapshot;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry) || entry.Kind != ShareTransferKind.Receive) return false;
            if (entry.State is not (ShareTransferState.Active or ShareTransferState.Cancelling or ShareTransferState.Interrupted))
                return false;
            if (doneBytes.HasValue) entry.DoneBytes = ClampDone(entry, doneBytes.Value);
            entry.State = ShareTransferState.Interrupted;
            entry.CancelReason = ShareTransferCancelReason.None;
            entry.Error = error ?? "";
            entry.CleanupFromInterrupted = false;
            entry.LastActivityUtc = DateTime.UtcNow;
            if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
            snapshot = ToSnapshotLocked(entry);
            entry.Settled.TrySetResult(true);
        }
        Notify(force: true);
        FireFinished(snapshot);
        return true;
    }

    private static long ClampDone(Entry entry, long doneBytes)
    {
        long clamped = Math.Max(0, doneBytes);
        if (entry.TotalBytes > 0 && clamped > entry.TotalBytes) clamped = entry.TotalBytes;
        return clamped;
    }

    /// <summary>发送方显式取消端点：匹配 uploadId + sessionId + 归属后进入取消；返回任务真正结算的 Task。</summary>
    public SharePeerCancelResult CancelReceiveByPeer(string uploadId, string sessionId, string ownerClientId,
        ShareTransferCancelReason reason, out Task settled)
    {
        string id = "rx:" + uploadId;
        CancellationTokenSource? cts = null;
        ShareTransferSnapshot? snapshot = null;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(id, out Entry? entry) || entry.Kind != ShareTransferKind.Receive)
            {
                settled = Task.CompletedTask;
                return SharePeerCancelResult.NotFound;
            }
            if (!string.Equals(entry.OwnerClientId, ownerClientId, StringComparison.Ordinal))
            {
                settled = Task.CompletedTask;
                return SharePeerCancelResult.NotFound;
            }
            if (!string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal))
            {
                settled = Task.CompletedTask;
                return SharePeerCancelResult.Stale;
            }
            if (entry.State is ShareTransferState.Residual or ShareTransferState.Cleaning)
            {
                settled = Task.CompletedTask;
                return SharePeerCancelResult.Residual;
            }
            settled = entry.Settled.Task;
            if (entry.State == ShareTransferState.Cancelling)
            {
                return SharePeerCancelResult.Accepted;
            }
            if (entry.State != ShareTransferState.Active)
            {
                return SharePeerCancelResult.NotFound;
            }

            entry.State = ShareTransferState.Cancelling;
            entry.CancelReason = reason;
            entry.LastActivityUtc = DateTime.UtcNow;
            if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
            cts = entry.Cts;
            if (entry.ActiveRequests == 0)
            {
                entry.State = ShareTransferState.Interrupted;
                if (entry.CancelReason == ShareTransferCancelReason.None)
                    entry.CancelReason = ShareTransferCancelReason.Peer;
                entry.Error = "";
                entry.CleanupFromInterrupted = false;
                snapshot = ToSnapshotLocked(entry);
                entry.Settled.TrySetResult(true);
            }
        }

        Notify(force: true);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* 已结束 */ }
        }
        if (snapshot != null) FireFinished(snapshot);
        return SharePeerCancelResult.Accepted;
    }

    /// <summary>没有在途请求的接收任务超过空闲时间：按连接端超时取消并保留断点，不残留僵尸任务。</summary>
    public int SweepIdleReceives(DateTime nowUtc, TimeSpan idleFor)
    {
        var finished = new List<ShareTransferSnapshot>();
        var ctsList = new List<CancellationTokenSource>();
        lock (_gate)
        {
            foreach (Entry entry in _tasks.Values.ToList())
            {
                if (entry.Kind != ShareTransferKind.Receive) continue;
                if (entry.State != ShareTransferState.Active || entry.ActiveRequests > 0) continue;
                if (nowUtc - entry.LastActivityUtc < idleFor) continue;
                entry.State = ShareTransferState.Interrupted;
                entry.CancelReason = ShareTransferCancelReason.Timeout;
                entry.Error = "";
                entry.CleanupFromInterrupted = false;
                if (entry.UploadId.Length > 0) _cancelledReceives.Add(entry.UploadId);
                ctsList.Add(entry.Cts);
                finished.Add(ToSnapshotLocked(entry));
                entry.Settled.TrySetResult(true);
            }
        }

        foreach (CancellationTokenSource cts in ctsList)
        {
            try { cts.Cancel(); } catch { /* 已结束 */ }
        }
        if (finished.Count == 0) return 0;
        Notify(force: true);
        foreach (ShareTransferSnapshot snapshot in finished) FireFinished(snapshot);
        return finished.Count;
    }

    /// <summary>停止服务 / 重启：取消在途网络任务；本机另存为、待续传行、残留行与磁盘残留保留。</summary>
    public void CancelAllNetwork()
    {
        var removed = new List<Entry>();
        lock (_gate)
        {
            // 只取消真正在途的网络任务；待续传行、残留 / 清理行与磁盘残留分片保留给窗口继续续传或清理。
            List<Entry> network = _tasks.Values
                .Where(e => e.Kind != ShareTransferKind.SaveAs && !e.DiskResidual
                            && (e.State == ShareTransferState.Active || e.State == ShareTransferState.Cancelling))
                .ToList();
            foreach (Entry entry in network)
            {
                _tasks.Remove(entry.Id);
                if (entry.Kind == ShareTransferKind.Receive && entry.UploadId.Length > 0)
                    _cancelledReceives.Add(entry.UploadId);
                removed.Add(entry);
                entry.Settled.TrySetResult(true);
            }
        }

        var snapshots = new List<ShareTransferSnapshot>();
        foreach (Entry entry in removed)
        {
            try { entry.Cts.Cancel(); } catch { /* 已结束 */ }

            if (entry.Kind == ShareTransferKind.Receive && entry.Cleanup != null)
            {
                ShareFileCleanupResult result = RunCleanupDelegate(entry);
                if (!result.Ok)
                {
                    // 删除失败保留残留记录，服务虽停但窗口仍提供「删除残留文件」。
                    lock (_gate)
                    {
                        entry.State = ShareTransferState.Residual;
                        entry.CancelReason = ShareTransferCancelReason.Host;
                        entry.CleanupFromInterrupted = false;
                        entry.Error = result.Error;
                        _tasks[entry.Id] = entry;
                        snapshots.Add(ToSnapshotLocked(entry));
                    }
                    continue;
                }
            }

            ShareTransferSnapshot snap = SnapshotOf(entry, ShareTransferState.Cancelled);
            entry.Cts.Dispose();
            snapshots.Add(snap);
        }

        if (snapshots.Count == 0) return;
        Notify(force: true);
        foreach (ShareTransferSnapshot snap in snapshots) FireFinished(snap);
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
            if (state == ShareTransferState.Cancelled && entry.CancelReason == ShareTransferCancelReason.None)
                entry.CancelReason = ShareTransferCancelReason.Host;
            entry.State = state;
            snapshot = ToSnapshotLocked(entry);
            cts = entry.Cts;
            entry.Settled.TrySetResult(true);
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
                // 取消中的接收任务由清理/Peer 终态逻辑收尾，不能在这里提前移除（否则删除会撞占用）。
                if (entry.State == ShareTransferState.Cancelling
                    && !(entry.Kind == ShareTransferKind.Receive && entry.Cleanup != null))
                {
                    _tasks.Remove(entry.Id);
                    entry.State = ShareTransferState.Cancelled;
                    entry.Cts.Dispose();
                    snapshot = ToSnapshotLocked(entry);
                    entry.Settled.TrySetResult(true);
                    goto notifyCancelled;
                }
                return false;
            }

            commit();
            _tasks.Remove(entry.Id);
            if (!string.IsNullOrEmpty(finalName)) entry.Name = finalName!;
            entry.Error = "";
            entry.CancelReason = ShareTransferCancelReason.None;
            entry.State = ShareTransferState.Completed;
            snapshot = ToSnapshotLocked(entry);
            entry.Cts.Dispose();
            entry.Settled.TrySetResult(true);
        }

        Notify(force: true);
        FireFinished(snapshot);
        return true;

    notifyCancelled:
        Notify(force: true);
        FireFinished(snapshot);
        return false;
    }

    internal bool CompleteWithResult(Entry entry, Func<string> commit)
    {
        ShareTransferSnapshot snapshot;
        lock (_gate)
        {
            if (!IsCurrentLocked(entry)) return false;
            if (entry.State != ShareTransferState.Active)
            {
                if (entry.State == ShareTransferState.Cancelling
                    && !(entry.Kind == ShareTransferKind.Receive && entry.Cleanup != null))
                {
                    _tasks.Remove(entry.Id);
                    entry.State = ShareTransferState.Cancelled;
                    entry.Cts.Dispose();
                    snapshot = ToSnapshotLocked(entry);
                    entry.Settled.TrySetResult(true);
                    goto notifyCancelled;
                }
                return false;
            }

            string finalName = commit();
            _tasks.Remove(entry.Id);
            if (!string.IsNullOrEmpty(finalName)) entry.Name = finalName;
            entry.Error = "";
            entry.CancelReason = ShareTransferCancelReason.None;
            entry.State = ShareTransferState.Completed;
            snapshot = ToSnapshotLocked(entry);
            entry.Cts.Dispose();
            entry.Settled.TrySetResult(true);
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
            {
                cts = entry.Cts;
                entry.Settled.TrySetResult(true);
            }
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
                LastActivityUtc = DateTime.UtcNow,
            };
            entry.Meter.Reset(0, 0);
            _tasks[entry.Id] = entry;
            return entry;
        }
    }

    private ShareTransferSnapshot ToSnapshotLocked(Entry entry)
    {
        double now = entry.Clock.Elapsed.TotalSeconds;
        bool active = entry.State == ShareTransferState.Active;
        double speed = active ? entry.Meter.SpeedAt(now) : 0;
        long? eta = active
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
            SessionId = entry.SessionId,
            CancelReason = entry.CancelReason,
            DiskResidual = entry.DiskResidual,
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
        SessionId = entry.SessionId,
        CancelReason = entry.CancelReason,
        DiskResidual = entry.DiskResidual,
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
