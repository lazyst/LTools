using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Features.CapturePro;

/// <summary>一个翻译单元的状态（段落 / 行）：<c>Pending</c> 未派发、<c>Streaming</c> 流式进行中、
/// <c>Completed</c> 完成、<c>Failed</c> 失败（可显式重试）、<c>Cancelled</c> 被取消。</summary>
internal enum TranslationUnitState
{
    Pending,
    Streaming,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>翻译会话的整体状态（界面与 P6/P7 导出据此判断完成度）。</summary>
internal enum TranslationSessionState
{
    Running,
    Completed,
    Partial,
    Failed,
    Cancelled,
}

/// <summary>一个翻译单元（由 P4 版面分析产出：段落 / 行）。</summary>
internal sealed class TranslationUnit
{
    public int Index { get; init; }

    /// <summary>要翻译的源文本（段落或行）。</summary>
    public string SourceText { get; init; } = "";

    /// <summary>落点（段框 / 源行 quad / 颜色 / 段落标记），来自 <see cref="TranslationOverlay.Layer"/>。</summary>
    public OcrTextLine Line { get; init; } = new();

    public TranslationUnitState State { get; set; } = TranslationUnitState.Pending;

    /// <summary>当前可见译文：流式时是部分正文，完成后是完整译文。</summary>
    public string Text { get; set; } = "";

    public string Error { get; set; } = "";

    public TranslationFailure Failure { get; set; } = TranslationFailure.none;

    public int Attempts { get; set; }
}

/// <summary>
/// 一次翻译会话的只读快照（不可变）：给界面 / 导出按帧读，不暴露内部可变单元列表。
/// </summary>
internal sealed record TranslationSessionSnapshot(
    IReadOnlyList<TranslationUnitState> States,
    IReadOnlyList<string> Texts,
    int Completed,
    int Failed,
    int Pending,
    int Streaming,
    TranslationSessionState State)
{
    public bool HasFailed => Failed > 0;

    public bool Complete => State == TranslationSessionState.Completed;

    /// <summary>已无在途 / 待派发（完成、部分失败、全失败或取消）。</summary>
    public bool Settled => State != TranslationSessionState.Running;
}

/// <summary>译文缓存：键 = 端点 / 模型 / 源语言 / 目标语言 + 源文本（配置或文本变化即不命中）。</summary>
internal sealed class TranslationCache
{
    /// <summary>内存缓存容量上限（LRU；超出按最久未用淘汰）。</summary>
    public const int Capacity = 512;

    private readonly OcrLruCache<string, string> _entries = new(Capacity);

    /// <summary>窗口共用的一份缓存（换会话 / 重开仍能命中；键不同自动失效）。</summary>
    public static TranslationCache Shared { get; } = new();

    public int Count => _entries.Count;

    public int MaxEntries => _entries.Capacity;

    public bool TryGet(string key, out string value) => _entries.TryGet(key, out value);

    public void Put(string key, string value) => _entries.GetOrAdd(key, _ => value);

    public void Clear() => _entries.Clear();
}

/// <summary>
/// 翻译单元调度器的运行时依赖：一次单元请求。自测注入假客户端，
/// 真跑走 <see cref="TranslationClient"/>（流式 + 非流式回退）。
/// </summary>
internal interface ITranslationUnitClient
{
    Task<TranslationResult> TranslateUnitAsync(TranslationConfig config, string sourceText, string sourceKey,
        CancellationToken token, Action<string> onPartial);
}

/// <summary>默认客户端：<see cref="TranslationClient.TranslateUnitStreamingAsync"/>（流式 + 回退）。</summary>
internal sealed class StreamingTranslationUnitClient : ITranslationUnitClient
{
    public Task<TranslationResult> TranslateUnitAsync(TranslationConfig config, string sourceText,
        string sourceKey, CancellationToken token, Action<string> onPartial) =>
        TranslationClient.TranslateUnitStreamingAsync(config, sourceText, sourceKey, token, onPartial);
}

/// <summary>
/// 翻译会话状态机 + 调度器（纯逻辑，不依赖 WPF）：把 P4 版面分析产出的翻译单元按并发上限派发，
/// 处理去重、取消代际、超时重试、429 停派 / <c>Retry-After</c> 恢复、鉴权失败停派、局部失败与单单元重试，
/// 同时维护「相同文本 / 语言 / 配置」的译文缓存（配置或文本变化即失效）。
/// </summary>
/// <remarks>
/// <para>
/// **并发**默认取 <see cref="TranslationConfig.Concurrency"/>（默认 4）。同一时刻最多 <c>Concurrency</c>
/// 个在途请求；空文本单元直接视为完成。相同文本的单元合并成一个请求（去重）。
/// </para>
/// <para>
/// **429 停派**：某单元收到 429 时置停派冷却（<c>Retry-After</c> 或指数退避），冷却期间不派发新单元、
/// 保留已完成结果；冷却结束后自动恢复派发。若所有剩余单元都因 429 进入退避，会话等到冷却结束再继续，
/// 不会把未派发单元误标为失败。重试最多 <see cref="MaxAttempts"/> 次，耗尽后该单元标失败（其它单元继续）。
/// </para>
/// <para>
/// **取消 / 代际**：每次取消 / 失效递增代际号；在途请求取消后回调一律丢弃，不会把旧结果写回。
/// </para>
/// </remarks>
internal sealed class TranslationSession
{
    /// <summary>单个单元最多请求次数（含首次）。</summary>
    public const int MaxAttempts = 3;

    /// <summary>指数退避基数（毫秒）：第 1 次重试 500ms，第 2 次 1000ms。</summary>
    public const int BaseRetryDelayMs = 500;

    public const int MaxRetryDelayMs = 8000;

    private readonly object _gate = new();
    private readonly TranslationCache _cache;
    private readonly List<TranslationUnit> _units;
    private readonly Dictionary<int, (int Generation, string Key)> _inFlight = new();
    private readonly Dictionary<int, List<int>> _requests = new();
    private readonly HashSet<int> _delays = new();
    private readonly ITranslationUnitClient _client;
    private readonly Action<TranslationSessionSnapshot, int?>? _onChanged;

    private TranslationConfig _config;
    private string _sourceKey;
    private string _cacheScope;
    private int _generation;
    private int _nextRequestId;
    private int _active;
    private int _effectiveConcurrency;
    private int _successStreak;
    private bool _running;
    private bool _pumping;
    private bool _authBlocked;
    private bool _rateLimited;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;
    private string _lastError = "";
    private TaskCompletionSource<bool>? _idle;
    private CancellationTokenSource _generationCts = new();

    public TranslationSession(TranslationConfig config, string sourceKey, IReadOnlyList<TranslationUnit> units,
        ITranslationUnitClient? client = null, TranslationCache? cache = null,
        Action<TranslationSessionSnapshot, int?>? onChanged = null,
        IReadOnlyList<TranslationUnitState>? restoredStates = null,
        IReadOnlyList<string>? restoredTexts = null)
    {
        _config = config;
        _sourceKey = TranslationLanguages.NormalizeSource(sourceKey);
        _client = client ?? new StreamingTranslationUnitClient();
        _cache = cache ?? new TranslationCache();
        _onChanged = onChanged;
        _units = new List<TranslationUnit>(units.Count);
        for (int i = 0; i < units.Count; i++)
        {
            _units.Add(new TranslationUnit
            {
                Index = i,
                SourceText = units[i].SourceText ?? "",
                Line = units[i].Line ?? new OcrTextLine(),
            });
        }

        if (cache != null)
        {
            // 共享缓存已在 TranslationCache 里；这里只需要按当前键查命中。
        }

        _cacheScope = CacheScope(config, _sourceKey);
        _effectiveConcurrency = config.Concurrency;
        foreach (TranslationUnit unit in _units)
        {
            if (string.IsNullOrWhiteSpace(unit.SourceText))
            {
                unit.State = TranslationUnitState.Completed;
            }
            else if (_cache.TryGet(CacheKey(unit.SourceText), out string hit))
            {
                unit.State = TranslationUnitState.Completed;
                unit.Text = hit;
            }
        }

        // P6 持久化恢复：贴图重开后把上次的译文 / 状态直接装回去（不重新发请求）。
        // Pending / Streaming 在关闭时已没有在途请求，按 Cancelled 恢复（菜单可「重试未完成」）。
        if (restoredStates != null && restoredStates.Count == _units.Count)
        {
            for (int i = 0; i < _units.Count; i++)
            {
                TranslationUnit unit = _units[i];
                TranslationUnitState state = restoredStates[i];
                string text = restoredTexts != null && i < restoredTexts.Count ? restoredTexts[i] ?? "" : "";
                if (state is TranslationUnitState.Pending or TranslationUnitState.Streaming)
                    state = TranslationUnitState.Cancelled;
                unit.State = state;
                unit.Text = text;
                unit.Error = state == TranslationUnitState.Failed ? "上次翻译未完成（可重试）" : "";
                unit.Failure = state == TranslationUnitState.Failed ? TranslationFailure.unknown : TranslationFailure.none;
            }
        }
    }

    /// <summary>单元数量。</summary>
    public int UnitCount
    {
        get
        {
            lock (_gate) return _units.Count;
        }
    }

    /// <summary>会话使用的译文缓存（给测试 / 窗口复用）。</summary>
    public TranslationCache Cache => _cache;

    /// <summary>当前快照。</summary>
    public TranslationSessionSnapshot Snapshot()
    {
        lock (_gate) return BuildSnapshotLocked();
    }

    /// <summary>取单元的副本（只读）。</summary>
    public TranslationUnit UnitAt(int index)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _units.Count) throw new ArgumentOutOfRangeException(nameof(index));
            return CloneUnit(_units[index]);
        }
    }

    /// <summary>当前整体状态。</summary>
    public TranslationSessionState State => Snapshot().State;

    /// <summary>最近一次失败原因（没有失败为空）。</summary>
    public string LastError
    {
        get
        {
            lock (_gate) return _lastError;
        }
    }

    /// <summary>当前是否被 429 限流停派（冷却中）。</summary>
    public bool RateLimited
    {
        get
        {
            lock (_gate) return _rateLimited;
        }
    }

    /// <summary>当前有效并发上限（默认等于配置并发；429 后自动减半，连续成功后再逐步恢复）。</summary>
    public int EffectiveConcurrency
    {
        get
        {
            lock (_gate) return _effectiveConcurrency;
        }
    }

    /// <summary>开始 / 继续调度：等到所有单元完成、失败或取消。</summary>
    public async Task<TranslationSessionState> RunAsync(CancellationToken token = default)
    {
        TaskCompletionSource<bool> wait;
        lock (_gate)
        {
            _running = true;
            wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idle = wait;
            Pump();
            if (!_running) return BuildSnapshotLocked().State;
        }

        CancellationTokenRegistration registration = default;
        if (token.CanBeCanceled)
        {
            registration = token.Register(() =>
            {
                bool cancel;
                lock (_gate) cancel = _running && _idle == wait;
                if (cancel) Cancel();
            });
        }

        try
        {
            await wait.Task.ConfigureAwait(false);
        }
        finally
        {
            registration.Dispose();
        }

        return Snapshot().State;
    }

    /// <summary>取消全部在途 / 待派发：状态置取消，代际递增；已完成保留。</summary>
    public void Cancel()
    {
        TranslationSessionSnapshot snapshot;
        lock (_gate)
        {
            _generation++;
            CancelGenerationTokenLocked();
            _inFlight.Clear();
            _requests.Clear();
            _delays.Clear();
            _active = 0;
            _authBlocked = false;
            _rateLimited = false;
            _cooldownUntil = DateTimeOffset.MinValue;
            foreach (TranslationUnit unit in _units)
            {
                if (unit.State is TranslationUnitState.Pending or TranslationUnitState.Streaming)
                    unit.State = TranslationUnitState.Cancelled;
            }

            _running = false;
            snapshot = BuildSnapshotLocked();
            _idle?.TrySetResult(true);
            _idle = null;
        }

        Notify(snapshot, null);
    }

    /// <summary>
    /// 配置 / 源语言 / 版面 / 源文本变化：取消在途、缓存失效，全部重置为待派发（空文本仍完成）。
    /// 配置与文本都没变时返回 <c>false</c> 且不动会话。
    /// </summary>
    public bool Invalidate(TranslationConfig config, string sourceKey, IReadOnlyList<string>? sourceTexts = null)
    {
        string scope = CacheScope(config, sourceKey);
        TranslationSessionSnapshot snapshot;
        lock (_gate)
        {
            bool sourcesChanged = sourceTexts != null && !SameSourcesLocked(sourceTexts);
            if (string.Equals(scope, _cacheScope, StringComparison.Ordinal) && !sourcesChanged) return false;
            _cacheScope = scope;
            _config = config;
            _sourceKey = TranslationLanguages.NormalizeSource(sourceKey);
            if (sourcesChanged && sourceTexts != null)
            {
                for (int i = 0; i < _units.Count && i < sourceTexts.Count; i++)
                {
                    if (!string.Equals(_units[i].SourceText, sourceTexts[i], StringComparison.Ordinal))
                        _units[i] = CopyUnit(_units[i], sourceTexts[i]);
                }
            }

            _generation++;
            CancelGenerationTokenLocked();
            _inFlight.Clear();
            _requests.Clear();
            _delays.Clear();
            _active = 0;
            _effectiveConcurrency = _config.Concurrency;
            _successStreak = 0;
            _authBlocked = false;
            _rateLimited = false;
            _cooldownUntil = DateTimeOffset.MinValue;
            _lastError = "";
            foreach (TranslationUnit unit in _units)
            {
                unit.State = string.IsNullOrWhiteSpace(unit.SourceText)
                    ? TranslationUnitState.Completed
                    : TranslationUnitState.Pending;
                unit.Text = "";
                unit.Error = "";
                unit.Failure = TranslationFailure.none;
                unit.Attempts = 0;
            }

            _running = false;
            snapshot = BuildSnapshotLocked();
            _idle?.TrySetResult(true);
            _idle = null;
        }

        Notify(snapshot, null);
        return true;
    }

    /// <summary>
    /// 只重试一个失败（或已取消）单元：仅该单元重新排队并清空 429 / 鉴权停派，其它已完成 / 在途不受影响。
    /// 返回是否真的重新派发。
    /// </summary>
    public bool RetryUnit(int index)
    {
        TranslationSessionSnapshot snapshot;
        lock (_gate)
        {
            if (index < 0 || index >= _units.Count) return false;
            TranslationUnit unit = _units[index];
            if (unit.State is not (TranslationUnitState.Failed or TranslationUnitState.Cancelled)) return false;
            if (string.IsNullOrWhiteSpace(unit.SourceText)) return false;
            unit.State = TranslationUnitState.Pending;
            unit.Text = "";
            unit.Error = "";
            unit.Failure = TranslationFailure.none;
            unit.Attempts = 0;
            _authBlocked = false;
            _rateLimited = false;
            _cooldownUntil = DateTimeOffset.MinValue;
            _effectiveConcurrency = _config.Concurrency;
            _successStreak = 0;
            _lastError = "";
            _running = true;
            Pump();
            snapshot = BuildSnapshotLocked();
        }

        Notify(snapshot, index);
        return true;
    }

    // ============ 调度（全部持有 _gate 调用） ============

    private void CancelGenerationTokenLocked()
    {
        CancellationTokenSource old = _generationCts;
        _generationCts = new CancellationTokenSource();
        try
        {
            old.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经取消
        }
    }

    private void Pump()
    {
        if (_pumping) return; // 递归进入时由外层循环继续，避免重入两次派发
        _pumping = true;
        try
        {
            while (true)
            {
                if (!_running || _authBlocked) break;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (_cooldownUntil > now)
                {
                    ScheduleCooldownLocked(_cooldownUntil - now);
                    break;
                }

                _rateLimited = false;
                int generation = _generation;
                while (_active < _effectiveConcurrency)
                {
                    if (_cooldownUntil > DateTimeOffset.UtcNow)
                    {
                        ScheduleCooldownLocked(_cooldownUntil - DateTimeOffset.UtcNow);
                        break;
                    }

                    TranslationUnit? next = NextPendingLocked();
                    if (next == null) break;
                    if (_cache.TryGet(CacheKey(next.SourceText), out string hit))
                    {
                        next.State = TranslationUnitState.Completed;
                        next.Text = hit;
                        next.Error = "";
                        next.Failure = TranslationFailure.none;
                        continue;
                    }

                    // 去重：相同文本的待派发单元合并成一个请求（只请求一次，结果写回每个单元）。
                    var group = new List<int>();
                    foreach (TranslationUnit unit in _units)
                    {
                        if (unit.State == TranslationUnitState.Pending && !_inFlight.ContainsKey(unit.Index) &&
                            !_delays.Contains(unit.Index) &&
                            string.Equals(unit.SourceText, next.SourceText, StringComparison.Ordinal))
                        {
                            group.Add(unit.Index);
                        }
                    }

                    if (group.Count == 0) break;
                    int requestId = ++_nextRequestId;
                    string key = CacheKey(next.SourceText);
                    foreach (int index in group)
                    {
                        TranslationUnit unit = _units[index];
                        unit.State = TranslationUnitState.Streaming;
                        unit.Text = "";
                        unit.Attempts++;
                        _inFlight[index] = (generation, key);
                    }

                    _requests[requestId] = group;
                    _active++;
                    TranslationConfig config = _config;
                    string sourceKey = _sourceKey;
                    string sourceText = next.SourceText;
                    CancellationToken token = _generationCts.Token;
                    _ = Task.Run(() => RunUnitAsync(requestId, generation, config, sourceKey, sourceText, token));
                }

                break;
            }

            FinishIfSettledLocked();
        }
        finally
        {
            _pumping = false;
        }
    }

    private void ScheduleCooldownLocked(TimeSpan delay)
    {
        if (_delays.Contains(-1)) return;
        _delays.Add(-1);
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        _ = Task.Delay(delay).ContinueWith(_ => OnCooldownElapsed());
    }

    private void OnCooldownElapsed()
    {
        TranslationSessionSnapshot snapshot;
        lock (_gate)
        {
            _delays.Remove(-1);
            if (!_running) return;
            if (_cooldownUntil > DateTimeOffset.UtcNow)
            {
                ScheduleCooldownLocked(_cooldownUntil - DateTimeOffset.UtcNow);
                return;
            }

            _rateLimited = false;
            Pump();
            snapshot = BuildSnapshotLocked();
        }

        Notify(snapshot, null);
    }

    private TranslationUnit? NextPendingLocked()
    {
        foreach (TranslationUnit unit in _units)
        {
            if (unit.State == TranslationUnitState.Pending && !_inFlight.ContainsKey(unit.Index) &&
                !_delays.Contains(unit.Index))
                return unit;
        }

        return null;
    }

    private async Task RunUnitAsync(int requestId, int generation, TranslationConfig config,
        string sourceKey, string sourceText, CancellationToken token)
    {
        TranslationResult result;
        try
        {
            result = await _client.TranslateUnitAsync(config, sourceText, sourceKey, token,
                partial => OnPartial(requestId, generation, partial)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = TranslationResult.Fail("翻译失败：" + ex.Message, TranslationFailure.unknown);
        }

        OnUnitCompleted(requestId, generation, result);
    }

    private void OnPartial(int requestId, int generation, string partial)
    {
        TranslationSessionSnapshot snapshot;
        int changedIndex = 0;
        lock (_gate)
        {
            if (generation != _generation || !_requests.TryGetValue(requestId, out List<int>? group)) return;
            string text = partial ?? "";
            bool changed = false;
            foreach (int index in group)
            {
                TranslationUnit unit = _units[index];
                if (unit.State != TranslationUnitState.Streaming) continue;
                if (string.Equals(unit.Text, text, StringComparison.Ordinal)) continue;
                unit.Text = text;
                changed = true;
            }

            if (!changed) return;
            changedIndex = group[0];
            snapshot = BuildSnapshotLocked();
        }

        Notify(snapshot, changedIndex);
    }

    private void OnUnitCompleted(int requestId, int generation, TranslationResult result)
    {
        TranslationSessionSnapshot snapshot;
        int changedIndex = 0;
        lock (_gate)
        {
            if (generation != _generation || !_requests.TryGetValue(requestId, out List<int>? group)) return;
            _requests.Remove(requestId);
            _active = Math.Max(0, _active - 1);
            TranslationUnit first = _units[group[0]];
            changedIndex = group[0];
            string key = _inFlight.TryGetValue(group[0], out var entry) ? entry.Key : CacheKey(first.SourceText);
            foreach (int index in group) _inFlight.Remove(index);

            if (first.State != TranslationUnitState.Streaming)
            {
                Pump();
                snapshot = BuildSnapshotLocked();
            }
            else if (result.Ok)
            {
                string text = result.Lines.Count > 0 ? result.Lines[0] : "";
                foreach (int index in group)
                {
                    TranslationUnit unit = _units[index];
                    unit.State = TranslationUnitState.Completed;
                    unit.Text = text;
                    unit.Error = "";
                    unit.Failure = TranslationFailure.none;
                }

                _cache.Put(key, text);
                _successStreak++;
                if (_effectiveConcurrency < _config.Concurrency && _successStreak >= 2)
                {
                    _effectiveConcurrency++;
                    _successStreak = 0;
                }

                Pump();
                snapshot = BuildSnapshotLocked();
            }
            else if (result.Failure == TranslationFailure.cancelled)
            {
                foreach (int index in group) _units[index].State = TranslationUnitState.Cancelled;
                Pump();
                snapshot = BuildSnapshotLocked();
            }
            else if (TranslationClient.IsAuthFailure(result))
            {
                // 鉴权 / 权限失败：该单元不重试，也不再派新单元；其余待派发单元一并标失败，在途请求照常收尾。
                foreach (int index in group)
                {
                    TranslationUnit unit = _units[index];
                    unit.State = TranslationUnitState.Failed;
                    unit.Error = result.Error;
                    unit.Failure = result.Failure;
                }

                _authBlocked = true;
                _lastError = result.Error;
                _delays.Clear();
                foreach (TranslationUnit unit in _units)
                {
                    if (unit.State != TranslationUnitState.Pending) continue;
                    unit.State = TranslationUnitState.Failed;
                    unit.Error = result.Error;
                    unit.Failure = result.Failure;
                }

                Pump();
                snapshot = BuildSnapshotLocked();
            }
            else if (first.Attempts < MaxAttempts && TranslationClient.IsRetryable(result))
            {
                // 可重试（超时 / 网络 / 5xx / 429）：单元回到待派发，延迟后由冷却 / 重试计时器恢复派发。
                foreach (int index in group)
                {
                    TranslationUnit unit = _units[index];
                    unit.State = TranslationUnitState.Pending;
                    unit.Error = result.Error;
                    unit.Failure = result.Failure;
                }

                _lastError = result.Error;
                TimeSpan backoff = TimeSpan.FromMilliseconds(BackoffMs(first.Attempts));
                if (TranslationClient.IsRateLimited(result))
                {
                    // 429：对该端点停派新单元（保留已完成），按 Retry-After 或退避冷却后恢复。
                    TimeSpan wait = result.RetryAfter is { } after && after > TimeSpan.Zero ? after : backoff;
                    if (wait > TimeSpan.FromMilliseconds(MaxRetryDelayMs)) wait = TimeSpan.FromMilliseconds(MaxRetryDelayMs);
                    _rateLimited = true;
                    _successStreak = 0;
                    _effectiveConcurrency = Math.Max(1, _effectiveConcurrency / 2);
                    DateTimeOffset until = DateTimeOffset.UtcNow + wait;
                    if (until > _cooldownUntil) _cooldownUntil = until;
                    Pump();
                }
                else
                {
                    foreach (int index in group) ScheduleRetryLocked(index, backoff);
                    Pump();
                }

                snapshot = BuildSnapshotLocked();
            }
            else
            {
                foreach (int index in group)
                {
                    TranslationUnit unit = _units[index];
                    unit.State = TranslationUnitState.Failed;
                    unit.Error = result.Error;
                    unit.Failure = result.Failure;
                }

                _lastError = result.Error;
                Pump();
                snapshot = BuildSnapshotLocked();
            }
        }

        Notify(snapshot, changedIndex);
    }

    private void ScheduleRetryLocked(int index, TimeSpan delay)
    {
        if (!_delays.Add(index)) return;
        _ = Task.Delay(delay).ContinueWith(_ => OnRetryDelayElapsed(index));
    }

    private void OnRetryDelayElapsed(int index)
    {
        TranslationSessionSnapshot snapshot;
        lock (_gate)
        {
            _delays.Remove(index);
            if (!_running) return;
            Pump();
            snapshot = BuildSnapshotLocked();
        }

        Notify(snapshot, index);
    }

    private void FinishIfSettledLocked()
    {
        if (_active > 0 || _delays.Count > 0) return;
        foreach (TranslationUnit unit in _units)
            if (unit.State is TranslationUnitState.Pending or TranslationUnitState.Streaming) return;
        if (!_running) return;
        _running = false;
        _idle?.TrySetResult(true);
        _idle = null;
    }

    private bool SameSourcesLocked(IReadOnlyList<string> sourceTexts)
    {
        if (sourceTexts.Count != _units.Count) return false;
        for (int i = 0; i < _units.Count; i++)
            if (!string.Equals(_units[i].SourceText, sourceTexts[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private TranslationSessionSnapshot BuildSnapshotLocked()
    {
        int completed = 0, failed = 0, pending = 0, streaming = 0, cancelled = 0;
        var states = new TranslationUnitState[_units.Count];
        var texts = new string[_units.Count];
        for (int i = 0; i < _units.Count; i++)
        {
            TranslationUnit unit = _units[i];
            states[i] = unit.State;
            texts[i] = unit.Text;
            switch (unit.State)
            {
                case TranslationUnitState.Completed: completed++; break;
                case TranslationUnitState.Failed: failed++; break;
                case TranslationUnitState.Streaming: streaming++; break;
                case TranslationUnitState.Cancelled: cancelled++; break;
                default: pending++; break;
            }
        }

        TranslationSessionState state;
        if (pending > 0 || streaming > 0 || _active > 0 || _running) state = TranslationSessionState.Running;
        else if (failed > 0) state = completed > 0 ? TranslationSessionState.Partial : TranslationSessionState.Failed;
        else if (completed == _units.Count) state = TranslationSessionState.Completed;
        else if (cancelled > 0) state = TranslationSessionState.Cancelled;
        else state = TranslationSessionState.Partial;
        return new TranslationSessionSnapshot(states, texts, completed, failed, pending, streaming, state);
    }

    private void Notify(TranslationSessionSnapshot snapshot, int? changedUnit)
    {
        if (_onChanged == null) return;
        try
        {
            _onChanged(snapshot, changedUnit);
        }
        catch (Exception)
        {
            // 界面回调异常不打断调度。
        }
    }

    private string CacheKey(string sourceText) =>
        string.Concat(_cacheScope, "\u001f", sourceText);

    /// <summary>缓存作用域（服务 / 端点 / 模型 / 源语言 / 目标语言）；同一作用域下再按源文本区分。</summary>
    public static string CacheScope(TranslationConfig config, string sourceKey) =>
        string.Join("\u001e", TranslationProviders.Normalize(config.Provider), config.Endpoint, config.Model,
            TranslationLanguages.NormalizeSource(sourceKey), config.Target);

    /// <summary>会话签名：配置作用域 + 全部单元源文本；语言 / 配置 / 版面 / 源文本变化即不同。</summary>
    public static string Signature(TranslationConfig config, string sourceKey, IReadOnlyList<string> texts) =>
        string.Concat(CacheScope(config, sourceKey), "\u001d", string.Join("\u001f", texts));

    /// <summary>指数退避（毫秒）：第 1 次重试 <see cref="BaseRetryDelayMs"/>，每次翻倍直到 <see cref="MaxRetryDelayMs"/>。</summary>
    public static int BackoffMs(int attempt) =>
        (int)Math.Min(MaxRetryDelayMs, BaseRetryDelayMs * Math.Pow(2, Math.Max(0, attempt - 1)));

    private static TranslationUnit CloneUnit(TranslationUnit unit) => new()
    {
        Index = unit.Index,
        SourceText = unit.SourceText,
        Line = unit.Line,
        State = unit.State,
        Text = unit.Text,
        Error = unit.Error,
        Failure = unit.Failure,
        Attempts = unit.Attempts,
    };

    internal static TranslationUnit CopyUnit(TranslationUnit unit, string? sourceText = null) => new()
    {
        Index = unit.Index,
        SourceText = sourceText ?? unit.SourceText,
        Line = unit.Line,
        State = unit.State,
        Text = unit.Text,
        Error = unit.Error,
        Failure = unit.Failure,
        Attempts = unit.Attempts,
    };
}
