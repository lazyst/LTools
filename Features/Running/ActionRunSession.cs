using System;
using System.Collections.Generic;
using System.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Running;

/// <summary>一次运行要做的事（动作 / 试运行共用；参数已经由调用方定好）。</summary>
internal sealed class RunJob
{
    public required ActionProgram Program { get; init; }
    public required string Name { get; init; }
    public string ActionId { get; init; } = "";
    public string? StartPath { get; init; }
    public Action<StepTrace>? Trace { get; init; }
    public bool Notify { get; init; }
    public RunNoticeMode? NoticeOverride { get; init; }
    public Action<ActionRunResult>? Completed { get; init; }
    public string? ResourceRoot { get; init; }
    public IReadOnlyDictionary<string, Value>? InitialVariables { get; init; }
    public string? StopBeforePath { get; init; }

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

    /// <summary>运行前要不要问参数（运行开始那一刻才问，排队期间动作可能已经被改）。</summary>
    public bool NeedsAsk { get; init; }
}

/// <summary>
/// 一次可并存的运行：身份（<c>runId</c>）、取消、按住键、线程、显示用的副本号。
/// </summary>
internal sealed class ActionRunSession
{
    public ActionRunSession(RunJob job, string runId, int copyIndex, bool exclusiveInput, bool resident = false)
    {
        Job = job;
        RunId = runId;
        CopyIndex = copyIndex;
        ExclusiveInput = exclusiveInput;
        Resident = resident;
        Cts = new CancellationTokenSource();
        StartedTick = Environment.TickCount64;
    }

    public RunJob Job { get; }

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

    public volatile bool StopRequested;

    /// <summary>这次运行自己的失败报告路径（失败时才有）。</summary>
    public string? ReportPath { get; set; }
}
