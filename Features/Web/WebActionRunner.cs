using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features.Running;

namespace LTools.Features.Web;

/// <summary>
/// 页面事件里的 <c>action:</c>：启动另一个已存在的动作（独立运行），并给出 runId。
/// </summary>
/// <remarks>
/// <para>
/// 只从应用里显式绑定的动作 id 出发，不接受请求里带的任意 id；动作不存在 / 常驻 / 准入不过都直接拒。
/// 运行来源记 <see cref="RunSource.WebApp"/>，运行历史里能看出是哪个应用点起来的。
/// </para>
/// <para>
/// 不把动作输出并回页面数据：动作是独立运行，输出只进它自己的变量表；需要结果就用
/// <c>/app/&lt;key&gt;/runs/&lt;id&gt;</c> 查状态。要「页面显示结果」请用 <c>sub:</c>。
/// </para>
/// </remarks>
internal static class WebActionRunner
{
    /// <summary>启动一个动作；返回 runId（排队时可能为空）与拒绝原因。</summary>
    public static (bool Ok, string? RunId, string Message) Start(string actionId,
        IReadOnlyDictionary<string, Value>? values)
    {
        string id = (actionId ?? "").Trim();
        if (id.Length == 0) return (false, null, "没有指定动作");

        ActionDto? action = ActionRegistry.FindById(id);
        if (action?.Program == null) return (false, null, "动作不存在");

        if (action.Program.Resident)
            return (false, null, "常驻动作不能从 Web 应用拉起：先改成普通动作");

        // 只传目标动作声明过的输入；别的键丢掉，避免把页面数据灌进动作变量。
        var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        if (values != null)
        {
            foreach (VariableDef input in ActionParams.InputsOf(action.Program))
            {
                if (values.TryGetValue(input.Key, out Value? value)) initial[input.Key] = value;
            }
        }

        var job = new RunJob
        {
            Program = action.Program,
            Name = action.Name,
            ActionId = action.Id,
            InitialVariables = initial,
            Source = RunSource.WebApp,
            NeedsAsk = false,
            Notify = false,
        };

        (RunSubmission submission, RunHandle? handle) = RunCoordinator.SubmitCore(job);

        return submission switch
        {
            RunSubmission.Started or RunSubmission.Queued or RunSubmission.AlreadyQueued =>
                (true, handle?.RunId, submission == RunSubmission.Started ? "started" : "queued"),
            _ => (false, null, "没有可用的运行槽：稍后再试"),
        };
    }

    /// <summary>查本应用启动的某个运行的状态；找不到（已结束 / 不是本应用的）返回 null。</summary>
    public static string? Status(string runId) =>
        RunningActions.TryGet(runId, out ActionRunSession? session) && session != null
            ? session.Handle.Status.ToString()
            : null;

    /// <summary>停止本应用启动的某个运行。</summary>
    public static bool Stop(string runId) => RunCoordinator.Cancel(runId, RunStopReason.user);
}
