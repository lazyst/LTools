using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;

namespace LTools.Features.Running;

/// <summary>值守状态的一行（<c>state/job-state.json</c>）。</summary>
internal sealed class JobStateEntry
{
    [JsonPropertyName("actionId")]
    public string ActionId { get; set; } = "";

    /// <summary>已经由值守重启过的次数（首次手动启动 = 0）。</summary>
    [JsonPropertyName("attempts")]
    public int Attempts { get; set; }

    /// <summary>最近一次结束原因（<see cref="LTools.Core.Running.RunStopReason"/> 的名字）。</summary>
    [JsonPropertyName("lastExitReason")]
    public string LastExitReason { get; set; } = "";

    /// <summary>本次运行开始的 <see cref="Environment.TickCount64"/>（跨进程只用于展示 / 诊断）。</summary>
    [JsonPropertyName("lastStartTick")]
    public long LastStartTick { get; set; }

    public JobStateEntry Clone() => new()
    {
        ActionId = ActionId,
        Attempts = Attempts,
        LastExitReason = LastExitReason,
        LastStartTick = LastStartTick,
    };
}

/// <summary>
/// 值守状态落盘：<c>state/job-state.json</c>，最多 20 条，原子替换、后台排队写。
/// </summary>
/// <remarks>
/// 只是展示 / 诊断用的旁路状态，读坏了按空表处理；写失败只记日志，绝不挡住运行。
/// </remarks>
internal static class JobStateStore
{
    private const int MaxEntries = 20;

    private static readonly object Gate = new();
    private static readonly object WriteGate = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static List<JobStateEntry>? _pending;
    private static bool _writing;

    /// <summary>每次 Save / SaveNow 递增；写盘前比版本，旧快照不覆盖新快照。</summary>
    private static long _version;
    private static long _pendingVersion;
    private static long _writtenVersion = long.MinValue;

    public static string FilePath => Path.Combine(AppPaths.StateDir, "job-state.json");

    /// <summary>把当前值守表排进写队列（同一时刻最多一个写线程，后写覆盖先写）。</summary>
    public static void Save(IEnumerable<JobStateEntry> entries)
    {
        List<JobStateEntry> snapshot = Normalize(entries);
        lock (Gate)
        {
            _pending = snapshot;
            _pendingVersion = ++_version;
            if (_writing) return;
            _writing = true;
        }

        ThreadPool.QueueUserWorkItem(static _ => WriteLoop());
    }

    /// <summary>退出 / 用户停止时同步落盘一次（小文件，几毫秒）。</summary>
    public static void SaveNow(IEnumerable<JobStateEntry> entries)
    {
        List<JobStateEntry> snapshot = Normalize(entries);
        long version;
        lock (Gate)
        {
            _pending = null;   // 丢掉还没写的旧快照，退出时以这一份为准。
            version = ++_version;
        }
        Write(snapshot, version);
    }

    private static List<JobStateEntry> Normalize(IEnumerable<JobStateEntry> entries) =>
        entries.Select(e => e.Clone())
            .Where(e => !string.IsNullOrWhiteSpace(e.ActionId))
            .OrderBy(e => e.ActionId, StringComparer.Ordinal)
            .Take(MaxEntries)
            .ToList();

    private static void WriteLoop()
    {
        while (true)
        {
            List<JobStateEntry>? next;
            long version;
            lock (Gate)
            {
                next = _pending;
                version = _pendingVersion;
                _pending = null;
                if (next == null)
                {
                    _writing = false;
                    return;
                }
            }

            Write(next, version);
        }
    }

    private static void Write(List<JobStateEntry> entries, long version)
    {
        try
        {
            lock (WriteGate)
            {
                // 已经有更新的一份写过了（例如 SaveNow 抢先）：旧快照直接丢弃。
                if (version < _writtenVersion) return;
                AtomicFile.WriteJson(FilePath, entries, Json);
                _writtenVersion = version;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("Job", $"值守状态写入失败：{ex.Message}");
        }
    }
}
