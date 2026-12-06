using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Running;
using LTools.Features.Panel;
using LTools.Features.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板运行角标：普通 + 常驻按动作 Id 合并份数、面板「停止运行」的路由、宿主侧运行表镜像。
/// </summary>
/// <remarks>
/// 纯数据部分在这里断言；「绿点亮 / 数字 / 右键菜单项」在 <c>tests/PanelDragSmoke</c> 里用真窗口验。
/// </remarks>
internal static class PanelRunSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelRun", "运行角标：份数合并 / 停止路由 / 队列撤销 / 镜像替换", Cases));
    }

    private static void Cases()
    {
        ActionRunSession a1 = Session("run-1", "a1", resident: false);
        ActionRunSession a1Copy = Session("run-2", "a1", resident: false);
        ActionRunSession a1Resident = Session("run-3", "a1", resident: true);
        ActionRunSession a2 = Session("run-4", "a2", resident: false);

        try
        {
            Check.True(RunningActions.TryAdd(a1), "登记 a1 普通 #1");
            Check.True(RunningActions.TryAdd(a1Copy), "登记 a1 普通 #2");
            Check.True(ResidentActions.TryAdd(a1Resident), "登记 a1 常驻");
            Check.True(RunningActions.TryAdd(a2), "登记 a2");

            IReadOnlyList<RunTileState> snapshot = RunStatePublisher.BuildSnapshot();
            Check.Equal(3, snapshot.First(x => x.ActionId == "a1").Count,
                "同一动作的普通 + 常驻合并成 3 份");
            Check.Equal(1, snapshot.First(x => x.ActionId == "a2").Count, "别的动作单独计数");
            Check.Equal(1, snapshot.Count(x => x.ActionId == "a1"), "运行表按动作去重");

            // 摘掉一份普通：同一个动作仍有 2 份（1 普通 + 1 常驻）。
            RunningActions.Remove(a1Copy);
            Check.Equal(2, RunStatePublisher.BuildSnapshot().First(x => x.ActionId == "a1").Count,
                "摘掉一份后回到 2 份");

            // 队列里还排着的那一条也要能被「停止运行」撤掉。
            RunQueue.RemoveAction("a1");
            RunQueue.TryEnqueue(new RunRequest(
                new RunJob { Program = new ActionProgram(), Name = "冒烟", ActionId = "a1" },
                new RunHandle("run-q-a1", "a1", "冒烟", null, null, RunStatus.queued)));
            Check.Equal(1, RunQueue.RemoveAction("a1").Count, "停止时撤掉队列里的同动作运行");
            Check.Equal(0, RunQueue.RemoveAction("a1").Count, "第二次不会再撤到东西");

            // 停止路由：a1 的普通 + 常驻都停，a2 不碰。
            int stopped = RunCoordinator.CancelAction("a1");
            Check.Equal(2, stopped, "停止 a1 的 2 份运行");
            Check.True(a1.Cts.IsCancellationRequested, "普通运行收到取消");
            Check.True(a1Resident.Cts.IsCancellationRequested, "常驻运行收到取消");
            Check.False(a2.Cts.IsCancellationRequested, "别的动作不受影响");

            // 宿主镜像：整份替换，不做增量拼接。
            PanelRunState.Set(new[] { new RunTileState("a1", 2) });
            Check.Equal(1, PanelRunState.Current.Count, "宿主镜像整份替换");
            Check.Equal(2, PanelRunState.Current[0].Count, "宿主镜像保留份数");
            PanelRunState.Set(null);
            Check.Equal(0, PanelRunState.Current.Count, "清空运行表");
        }
        finally
        {
            RunningActions.Remove(a1);
            RunningActions.Remove(a1Copy);
            ResidentActions.Remove(a1Resident);
            RunningActions.Remove(a2);
            a1.Cts.Dispose();
            a1Copy.Cts.Dispose();
            a1Resident.Cts.Dispose();
            a2.Cts.Dispose();
            PanelRunState.Set(null);
            RunQueue.RemoveAction("a1");
        }
    }

    private static ActionRunSession Session(string runId, string actionId, bool resident) =>
        new(new RunJob
        {
            Program = new ActionProgram(),
            Name = "冒烟",
            ActionId = actionId,
        }, runId, copyIndex: 1, exclusiveInput: false, resident: resident);
}
