using System;
using System.Collections.Generic;
using System.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Core.Storage;

namespace LTools.Features.Running;

/// <summary>一次运行要做的事（动作 / 试运行共用；参数已经由调用方定好）。</summary>
/// <remarks>
/// record：运行中临时换 <see cref="InitialVariables"/>（参数框）或换动作体（排队出队时重读动作）
/// 一律用 <c>with</c>，别手工重造——漏一个字段就是「子运行变成普通运行」这类静默错。
/// </remarks>
internal sealed record RunJob
{
    public required ActionProgram Program { get; init; }
    public required string Name { get; init; }
    public string ActionId { get; init; } = "";
    public string? StartPath { get; init; }
    public Action<StepTrace>? Trace { get; init; }
    public bool Notify { get; init; }
    public RunNoticeMode? NoticeOverride { get; init; }
    public Action<ActionRunResult>? Completed { get; init; }

    /// <summary>
    /// 显式资源根：草稿（<c>staging/&lt;id&gt;/files</c>）、试运行、子运行由调用方指定。
    /// 常规运行留空也行，执行前用 <see cref="ResolveResourceRoot"/> 按动作 Id 从磁盘补。
    /// </summary>
    public string? ResourceRoot { get; init; }
    public IReadOnlyDictionary<string, Value>? InitialVariables { get; init; }
    public string? StopBeforePath { get; init; }

    /// <summary>这次运行要跑的脚本动作入口（菜单点击带方法名）；空 = 步骤声明 / Main。</summary>
    public string ScriptEntry { get; init; } = "";

    /// <summary>父运行的 <c>runId</c>；顶层运行为 null。</summary>
    public string? ParentRunId { get; init; }

    /// <summary>从顶层到父运行的 ActionId 链（不含自己）；成环与深度校验用。</summary>
    public IReadOnlyList<string> AncestorActionIds { get; init; } = Array.Empty<string>();

    /// <summary>从顶层到父运行的 runId 链（不含自己）；停运行族时按 runId 命中孙运行。</summary>
    public IReadOnlyList<string> AncestorRunIds { get; init; } = Array.Empty<string>();

    /// <summary>写运行历史。<c>run.start</c> / 并行分支的子运行不写，避免把父动作的统计冲散。</summary>
    public bool RecordHistory { get; init; } = true;

    /// <summary>失败时写 <c>logs/last-failure.log</c>；子运行交给父运行写一份。</summary>
    public bool WriteFailureReport { get; init; } = true;

    /// <summary>进顶部运行指示器 / 托盘计数。子运行不进。</summary>
    public bool ShowInIndicator { get; init; } = true;

    /// <summary>
    /// 步骤路径 → 位置（编辑器「只运行选中」压紧临时动作时，把临时路径映射回原步号）。
    /// 空 = 引擎按程序现算。
    /// </summary>
    public IReadOnlyDictionary<string, StepPosition>? StepPositions { get; init; }

    /// <summary>子动作试跑：顶层 flow.return 算正常结束。</summary>
    public bool AllowReturn { get; init; }
    public RunSource Source { get; init; } = RunSource.Manual;

    /// <summary>常驻运行：不设时长 / 步数预算，不占普通运行的准入与队列。</summary>
    public bool Resident { get; init; }

    /// <summary>
    /// 允许这次「触发」来源拉起常驻动作。只有「启动后」规则会置 true；
    /// 事件 / 定时触发仍拒绝常驻，避免用户停了又被拉起来。
    /// </summary>
    public bool AllowResident { get; init; }

    public Action<SlowStepInfo>? SlowStep { get; init; }
    public int CursorX { get; init; }
    public int CursorY { get; init; }

    /// <summary>
    /// 运行路径根（并行分支用：父步骤路径 + <c>/branches/N</c>）。
    /// 空 = 普通运行，路径从 <c>/steps/0</c> 开始。
    /// </summary>
    public string? PathPrefix { get; init; }

    /// <summary>从父运行继承的剩余预算（并行分支用）；空 = 按普通运行预算。</summary>
    public RunBudget? Budget { get; init; }

    /// <summary>运行前要不要问参数（运行开始那一刻才问，排队期间动作可能已经被改）。</summary>
    public bool NeedsAsk { get; init; }

    /// <summary>
    /// 执行时真正使用的资源根：显式值（草稿 / 试运行 / 子运行）优先，否则按
    /// <see cref="ActionId"/> 找该动作的 <c>actions/&lt;id&gt;/files</c>；
    /// 动作没有 <c>files/</c> 就是 null：图片按用户资源目录 <c>resources/</c> 与数据根的顺序解析。
    /// </summary>
    /// <remarks>
    /// 常规运行（面板 / 热键 / 托盘 / 触发 / 值守）的 job 不一定带资源根，
    /// 这里统一补一次——否则编辑期写进动作 <c>files/</c> 的模板图在运行时找不到。
    /// </remarks>
    public string? ResolveResourceRoot() =>
        string.IsNullOrWhiteSpace(ResourceRoot) ? ActionStore.ResourceRootFor(ActionId) : ResourceRoot;
}

/// <summary>
/// 一次可并存的运行：身份（<c>runId</c>）、取消、按住键、线程、显示用的副本号。
/// </summary>
internal sealed class ActionRunSession
{
    private int _reason;

    public ActionRunSession(RunJob job, RunHandle handle, int copyIndex, bool exclusiveInput, bool resident = false)
    {
        Job = job;
        Handle = handle;
        RunId = handle.RunId;
        CopyIndex = copyIndex;
        ExclusiveInput = exclusiveInput;
        Resident = resident;
        Cts = new CancellationTokenSource();
        StartedTick = Environment.TickCount64;
    }

    /// <summary>自测 / 冒烟用：只给一个 runId，句柄不登记。</summary>
    internal ActionRunSession(RunJob job, string runId, int copyIndex, bool exclusiveInput, bool resident = false)
        : this(job,
            new RunHandle(runId, job.ActionId, job.Name, job.ParentRunId, job.AncestorActionIds,
                RunStatus.running, job.Source, resident),
            copyIndex, exclusiveInput, resident)
    {
    }

    public RunJob Job { get; }

    public RunHandle Handle { get; }

    public string RunId { get; }

    /// <summary>同一动作的第几份：1 = 不带后缀，2+ = 显示成「动作名 #2」。</summary>
    public int CopyIndex { get; }

    public RunSource Source => Job.Source;

    /// <summary>常驻运行（动作声明了 resident）：不设时长 / 步数预算，单独登记。</summary>
    public bool Resident { get; }

    public string ActionId => Job.ActionId;

    public string Name => Job.Name;

    /// <summary>显示名（指示器 / toast / 运行列表用）。</summary>
    public string Label => CopyIndex > 1 ? $"{Job.Name} #{CopyIndex}" : Job.Name;

    public CancellationTokenSource Cts { get; }

    /// <summary>本运行「按住不放」的键；收尾只放自己这一份（见 <see cref="InputHoldState"/>）。</summary>
    public InputHoldState Hold { get; } = new();

    /// <summary>试运行 = 整段独占输入。</summary>
    public bool ExclusiveInput { get; }

    public long StartedTick { get; }

    public Thread? Thread { get; set; }

    /// <summary>指示器 / 运行列表显示用（只写一个 int，读不需要锁）。</summary>
    public int Step { get; set; }

    /// <summary>
    /// 正在等用户操作（窗口开着 / 参数框）：运行指示器不再显示「自动化中」，
    /// 时间也不计入慢步骤。由 <see cref="ActionRunOptions.OnUserWait"/> 切换。
    /// </summary>
    public volatile bool WaitingForUser;

    /// <summary>这次运行为什么被要求停止；第一次设置生效（用户停止优先于父级联）。</summary>
    public RunStopReason Reason => (RunStopReason)System.Threading.Volatile.Read(ref _reason);

    public void MarkStop(RunStopReason reason)
    {
        if (reason == RunStopReason.none) return;
        System.Threading.Interlocked.CompareExchange(ref _reason, (int)reason, (int)RunStopReason.none);
    }

    /// <summary>兼容旧调用点：只要被要求停过就是 true。</summary>
    public bool StopRequested => Reason != RunStopReason.none;

    /// <summary>这次运行自己的失败报告路径（失败时才有）。</summary>
    public string? ReportPath { get; set; }

    private int _childStarts;

    /// <summary>已经用 run.start / 并行分支拉起了多少个子运行（累计上限用）。</summary>
    public int ChildStarts => System.Threading.Volatile.Read(ref _childStarts);

    /// <summary>再登记一个子运行；超过累计上限返回 false。</summary>
    public bool TryAddChild() =>
        System.Threading.Interlocked.Increment(ref _childStarts) <= RunLimits.MaxChildStartsPerParent;
}
