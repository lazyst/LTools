using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 运行内核的纯逻辑：准入表、注册表、队列、输入闸、按运行隔离（日志 runId / 按住键 / 等待按键）。
/// 真并发跑动作走 <c>tests/RunConcurrencySmoke</c>；钩子行为只能真机点。
/// </summary>
internal static class RunSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("runAdmission", "独占档：空闲开跑，忙碌直接拒", Exclusive));
        cases.Add(new("runAdmission", "互操作档：忙碌拒（不排队）", Interop));
        cases.Add(new("runAdmission", "排队档：忙碌排队，队列满了才拒", QueueMode));
        cases.Add(new("runAdmission", "并发档：未满就再开一份（同一动作也算）", Concurrent));
        cases.Add(new("runAdmission", "队列里已有同名：拒（不越按越多）", SameActionQueued));
        cases.Add(new("runAdmission", "单实例：默认拒绝同动作重复 / 开关与四档组合矩阵", SingleInstanceMatrix));
        cases.Add(new("runAdmission", "自动触发 / 试运行：忙碌不排队", TriggerAndTrial));
        cases.Add(new("runChild", "子运行：只在并发档开跑，永不排队", ChildAdmission));
        cases.Add(new("runChild", "停顶层运行能级联停到孙运行（按 runId 链）", FamilyGrandchild));
        cases.Add(new("runHandle", "句柄：排队就定型，完成信号可等待", HandleBasics));
        cases.Add(new("runHandle", "句柄：排队 / 出队是同一个 runId", QueueKeepsRunId));
        cases.Add(new("runHandle", "排队中的运行也能按 runId 停掉", QueuedCancel));
        cases.Add(new("runUnits", "运行原语：注册 / 试运行禁用 / 拒绝等自己", RunUnitsBasics));
        cases.Add(new("runUnits", "run.wait 只查一次（waitMs=0）报运行中，不算超时", WaitZeroState));
        cases.Add(new("runUnits", "run.wait 带回子运行声明为 output 的变量", WaitOutputs));
        cases.Add(new("runAdmission", "配置夹取与各档的有效上限", ConfigClamp));
        cases.Add(new("runCore", "注册表：登记 / 摘除 / 计数 / 快照", RegistryBasics));
        cases.Add(new("runCore", "注册表：同一动作的副本号与显示名", CopyIndex));
        cases.Add(new("runCore", "注册表：按 runId 停一个 / 全停", CancelOneAndAll));
        cases.Add(new("runCore", "按住键是每运行一份（互不干扰）", HoldIsolation));
        cases.Add(new("runCore", "失败报告按运行分文件，runId 不会跑出目录", ReportPaths));
        cases.Add(new("runCore", "运行资源根：常规运行按动作 files/ 补，草稿用显式值", JobResourceRoot));
        cases.Add(new("runCore", "开跑前让位：只有面板还开着才等，停止令牌优先", InputSettle));
        cases.Add(new("runQueue", "队列：先进先出 / 同名去重 / 清空", QueueBasics));
        cases.Add(new("runHook", "动作运行时：档位决定钩子让路", HookPolicy));
        cases.Add(new("runHook", "运行中轻按 CapsLock 不补 Esc", CapsLockTap));
        cases.Add(new("runHook", "「被拒」提示 1 秒内只提示一次", BusyThrottle));
        cases.Add(new("runTarget", "目标窗口：留空不动、找不到报「未找到」", TargetWindow));
        cases.Add(new("runObservability", "托盘计数：没有运行时是 LTools，有运行时带个数", TrayCount));
        cases.Add(new("runGate", "输入闸：同线程可重入、跨线程互斥", GateExclusion));
        cases.Add(new("runGate", "输入闸：等待时按停止能取消", GateCancellation));
        cases.Add(new("runLog", "日志 runId 按运行隔离，单运行时给别处线程兜底", LogScope));
        cases.Add(new("runKeyWaiter", "等待按键：多个等待者先 arm 先命中", Waiters));
    }

    private static RunJob Job(string name, string actionId = "", RunSource source = RunSource.Manual) => new()
    {
        Program = new ActionProgram { Name = name },
        Name = name,
        ActionId = actionId,
        Source = source,
    };

    private static void Exclusive()
    {
        var cfg = new ActionRunConfig(ActionRunMode.exclusive);
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 0, 0, false, RunSource.Panel, false, true), "空闲直开");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Panel, false, true),
            "独占档忙碌直接拒");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, true, RunSource.Panel, false, true),
            "独占档不看同名排队");
    }

    private static void Interop()
    {
        var cfg = new ActionRunConfig(ActionRunMode.interop);
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 0, 0, false, RunSource.Hotkey, false, true), "空闲直开");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Hotkey, false, true),
            "互操作档不排队");
        Check.Equal(0, cfg.Normalized().EffectiveMaxQueued, "互操作档的有效队列上限是 0");
    }

    private static void QueueMode()
    {
        var cfg = new ActionRunConfig(ActionRunMode.queue, MaxQueued: 2);
        Check.Equal(AdmissionOutcome.Queued, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Hotkey, false, true), "忙碌排队");
        Check.Equal(AdmissionOutcome.Queued, RunAdmission.Decide(cfg, 1, 1, false, RunSource.Hotkey, false, true),
            "队列还没满继续排");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 2, false, RunSource.Hotkey, false, true),
            "队列满了才拒");
        Check.Equal(1, cfg.EffectiveMaxConcurrent, "排队档仍是单跑");
    }

    private static void Concurrent()
    {
        var cfg = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 3, MaxQueued: 5);
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Floating, false, true),
            "未满就再开一份");
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 1, 0, true, RunSource.Floating, false, true),
            "同一动作也可以再开一份");
        Check.Equal(AdmissionOutcome.Queued, RunAdmission.Decide(cfg, 3, 0, false, RunSource.Floating, false, true),
            "满了排队");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 3, 5, false, RunSource.Floating, false, true),
            "满员且队列满就拒");
    }

    private static void SameActionQueued()
    {
        var cfg = new ActionRunConfig(ActionRunMode.queue, MaxQueued: 5);
        Check.Equal(AdmissionOutcome.RefuseQueued, RunAdmission.Decide(cfg, 1, 1, true, RunSource.Panel, false, true),
            "队列里已有同名：拒");
        var conc = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 1, MaxQueued: 5);
        Check.Equal(AdmissionOutcome.RefuseQueued, RunAdmission.Decide(conc, 1, 1, true, RunSource.Panel, false, true),
            "并发档满了也按同名去重");
    }

    private static void TriggerAndTrial()
    {
        var cfg = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 8, MaxQueued: 8);
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Trigger, false, true),
            "自动触发忙碌丢弃");
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 0, 0, false, RunSource.Trigger, false, true),
            "自动触发空闲照跑");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Editor, false, true),
            "试运行忙碌直接拒");
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 0, 0, false, RunSource.Editor, false, true),
            "试运行空闲照跑");
        Check.Equal(AdmissionOutcome.RefuseFull, RunAdmission.Decide(cfg, 1, 0, false, RunSource.SubAction, false, true),
            "子动作试运行也不排队");
        Check.Equal(AdmissionOutcome.Start, RunAdmission.Decide(cfg, 1, 0, false, RunSource.Mcp, false, true),
            "MCP 正式动作走并发准入：有空位就开");
        var queueCfg = new ActionRunConfig(ActionRunMode.queue, MaxQueued: 2);
        Check.Equal(AdmissionOutcome.Queued, RunAdmission.Decide(queueCfg, 1, 0, false, RunSource.Mcp, false, true),
            "MCP 正式动作在排队档按普通规则排队");
    }

    private static void SingleInstanceMatrix()
    {
        ActionRunConfig Config(ActionRunMode mode, int maxConcurrent = 2, int maxQueued = 2) =>
            new(mode, MaxConcurrent: maxConcurrent, MaxQueued: maxQueued);

        foreach (ActionRunMode mode in Enum.GetValues<ActionRunMode>())
        {
            ActionRunConfig cfg = Config(mode);
            Check.Equal(AdmissionOutcome.SingleInstance,
                RunAdmission.Decide(cfg, 1, 0, false, RunSource.Panel, sameActionRunning: true,
                    allowMultipleInstances: false), $"{mode}：默认单实例，同动作运行中拒绝");
            Check.Equal(AdmissionOutcome.SingleInstance,
                RunAdmission.Decide(cfg, 1, 1, true, RunSource.Panel, sameActionRunning: false,
                    allowMultipleInstances: false), $"{mode}：默认单实例，同动作排队中拒绝");
            Check.Equal(AdmissionOutcome.SingleInstance,
                RunAdmission.Decide(cfg, 0, 1, true, RunSource.Panel, sameActionRunning: false,
                    allowMultipleInstances: false), $"{mode}：默认单实例，排队占用优先于空闲直开");
        }

        // 不同动作：完全保持原行为（独占 / 互操作拒，排队档排队，并发档有空位直开）。
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.exclusive), 1, 0, false, RunSource.Panel, false, false),
            "独占档：不同动作仍被全局拒绝");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.interop), 1, 0, false, RunSource.Panel, false, false),
            "互操作档：不同动作仍被全局拒绝");
        Check.Equal(AdmissionOutcome.Queued,
            RunAdmission.Decide(Config(ActionRunMode.queue), 1, 0, false, RunSource.Panel, false, false),
            "排队档：不同动作照常排队");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 0, false, RunSource.Panel, false, false),
            "并发档：不同动作照常并发");

        // 开启开关：完全按全局档位走。
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.exclusive), 1, 0, false, RunSource.Panel, true, true),
            "开启开关 + 独占档：同动作也按全局拒绝");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.interop), 1, 0, false, RunSource.Panel, true, true),
            "开启开关 + 互操作档：同动作也按全局拒绝");
        Check.Equal(AdmissionOutcome.Queued,
            RunAdmission.Decide(Config(ActionRunMode.queue), 1, 0, false, RunSource.Panel, true, true),
            "开启开关 + 排队档：同动作第二次入队");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 0, false, RunSource.Panel, true, true),
            "开启开关 + 并发档：同动作再开一份");
        Check.Equal(AdmissionOutcome.RefuseQueued,
            RunAdmission.Decide(Config(ActionRunMode.queue), 1, 1, true, RunSource.Panel, true, true),
            "开启开关 + 排队档：同动作已在队列仍去重");
        Check.Equal(AdmissionOutcome.RefuseQueued,
            RunAdmission.Decide(Config(ActionRunMode.concurrent, maxConcurrent: 1), 1, 1, true, RunSource.Panel,
                true, true),
            "开启开关 + 并发档满员：同动作排队去重");

        // 子运行（run.start / 并行分支 / 异步组）不走单实例。
        foreach (ActionRunMode mode in new[] { ActionRunMode.exclusive, ActionRunMode.interop, ActionRunMode.queue })
        {
            Check.Equal(AdmissionOutcome.RefuseFull,
                RunAdmission.Decide(Config(mode), 0, 0, false, RunSource.Child, sameActionRunning: true,
                    allowMultipleInstances: false), $"Child + {mode}：仍只按并发档 / 槽位拒绝");
        }
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 0, false, RunSource.Child, true, false),
            "Child：同动作父运行中不受单实例限制");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 1, true, RunSource.Child, true, false),
            "Child：队列同动作也不受单实例限制");

        // 试运行（Editor / SubAction 特判）与自动触发（Trigger）保持原规则。
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 0, 0, false, RunSource.Editor, true, false),
            "Editor 特判在单实例之前：空闲照旧");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 0, false, RunSource.Editor, true, false),
            "Editor 忙时仍直接拒");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 0, 0, false, RunSource.SubAction, true, false),
            "SubAction 特判在单实例之前：空闲照旧");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 1, 0, false, RunSource.Trigger, true, false),
            "Trigger 忙时仍直接拒");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 0, 0, false, RunSource.Trigger, false, false),
            "Trigger 空闲照跑");
        Check.Equal(AdmissionOutcome.SingleInstance,
            RunAdmission.Decide(Config(ActionRunMode.concurrent), 0, 1, true, RunSource.Panel, false, false),
            "MCP / 面板同动作排队中：默认单实例拒绝");

        // 队列容量已满时，单实例冲突仍优先于容量拒绝。
        Check.Equal(AdmissionOutcome.SingleInstance,
            RunAdmission.Decide(Config(ActionRunMode.queue, maxQueued: 1), 1, 1, true, RunSource.Mcp, true, false),
            "单实例优先于队列容量判断");
    }

    private static void ConfigClamp()
    {
        Check.Equal(32, RunLimits.MaxConcurrentCeiling, "并发上限常量是 32");
        Check.Equal(32, RunLimits.DefaultMaxConcurrent, "默认并发数等于上限");
        Check.Equal(8, RunLimits.DefaultMaxQueued, "默认队列 8");

        Check.Equal(32, new ActionRunConfig(MaxConcurrent: 999).Normalized().MaxConcurrent, "上限夹到 32");
        Check.Equal(1, new ActionRunConfig(MaxConcurrent: 0).Normalized().MaxConcurrent, "下限夹到 1");
        Check.Equal(32, new ActionRunConfig(MaxQueued: 99).Normalized().MaxQueued, "队列夹到 32");
        Check.Equal(0, new ActionRunConfig(MaxQueued: -1).Normalized().MaxQueued, "队列夹到 0");
        Check.Equal(ActionRunMode.concurrent, ActionRunConfig.Default.Mode, "出厂档是「并发运行」");
        Check.True(new ActionRunConfig(ActionRunMode.concurrent).AllowsConcurrency, "并发档允许并发");
        Check.False(new ActionRunConfig(ActionRunMode.queue).AllowsConcurrency, "排队档不并发");
    }

    private static void RegistryBasics()
    {
        int before = RunningActions.Count;
        var a = new ActionRunSession(Job("A", "act-a"), "run-test-a", 1, false);
        var b = new ActionRunSession(Job("B", "act-b"), "run-test-b", 1, false);

        Check.True(RunningActions.TryAdd(a), "登记 A");
        Check.True(RunningActions.TryAdd(b), "登记 B");
        Check.Equal(before + 2, RunningActions.Count, "计数 +2");
        Check.True(RunningActions.IsAny, "有任何一个在跑");

        IReadOnlyList<ActionRunSession> snapshot = RunningActions.Snapshot();
        Check.Contains(string.Join(",", snapshot.Select(x => x.RunId)), "run-test-a", "快照含 A");

        RunningActions.Remove(a);
        Check.Equal(before + 1, RunningActions.Count, "摘掉一个计数 -1");
        RunningActions.Remove(b);
        Check.Equal(before, RunningActions.Count, "摘掉后回到原计数");
        Check.Equal(before > 0, RunningActions.IsAny, "全空后 IsAny 与计数一致");
    }

    private static void CopyIndex()
    {
        string id = "act-copy-" + Guid.NewGuid().ToString("N")[..6];
        Check.Equal(1, RunningActions.NextCopyIndex(id), "第一份是 1");
        Check.Equal(2, RunningActions.NextCopyIndex(id), "第二份是 2");

        var first = new ActionRunSession(Job("同动作", id), "run-copy-1-" + id, 1, false);
        var second = new ActionRunSession(Job("同动作", id), "run-copy-2-" + id, 2, false);
        Check.Equal("同动作", first.Label, "第一份不带后缀");
        Check.Equal("同动作 #2", second.Label, "第二份带 #2");
        Check.Equal(2, RunningActions.CountOf(id), "计数按动作算");

        RunningActions.TryAdd(first);
        RunningActions.TryAdd(second);

        // 归还：两次 NextCopyIndex 对应两次 Remove
        RunningActions.Remove(first);
        Check.Equal(1, RunningActions.CountOf(id), "摘一份后还剩 1");
        RunningActions.Remove(second);
        Check.Equal(0, RunningActions.CountOf(id), "全摘掉后计数归零");
    }

    private static void CancelOneAndAll()
    {
        var a = new ActionRunSession(Job("停A", "act-stop-a"), "run-stop-a", 1, false);
        var b = new ActionRunSession(Job("停B", "act-stop-b"), "run-stop-b", 1, false);
        RunningActions.TryAdd(a);
        RunningActions.TryAdd(b);

        Check.True(RunningActions.Cancel(a.RunId), "按 runId 停一个");
        Check.True(a.Cts.IsCancellationRequested, "只有那个被取消");
        Check.False(b.Cts.IsCancellationRequested, "另一个不受影响");

        int cancelled = RunningActions.CancelAll();
        Check.True(cancelled >= 2, "全停覆盖两个");
        Check.True(b.Cts.IsCancellationRequested, "全停取消另一个");

        RunningActions.Remove(a);
        RunningActions.Remove(b);
        Check.False(RunningActions.Cancel("run-none"), "停不存在的 runId 返回 false");
    }

    private static void HoldIsolation()
    {
        var a = new InputHoldState();
        var b = new InputHoldState();

        a.PressKey(0x11);
        a.PressMouse(1);
        Check.Equal(2, a.HeldCount, "A 记了两个");
        Check.Equal(0, b.HeldCount, "B 不受影响");

        a.ReleaseKey(0x11);
        Check.Equal(1, a.HeldCount, "A 放掉一个");
        Check.Equal(0, b.HeldCount, "B 仍是 0");
    }

    private static void ReportPaths()
    {
        string path = FailureLog.PathFor("run-abc/../x");
        string name = Path.GetFileName(path);
        Check.True(name.EndsWith(".log", StringComparison.Ordinal), "报告是 .log");
        Check.NotContains(name, "/", "文件名不含目录分隔符");
        Check.NotContains(name, "..", "文件名不含 ..");
        Check.Contains(path, Path.Combine("logs", "failures"), "报告进 logs/failures/");

        string normal = FailureLog.PathFor("run-3f2a");
        Check.Equal("run-3f2a.log", Path.GetFileName(normal), "正常 runId 原样保留");
    }

    private static void QueueBasics()
    {
        RunQueue.Clear();

        static RunRequest Request(string actionId, string name) => new(
            new RunJob { Program = new ActionProgram(), Name = name, ActionId = actionId },
            new RunHandle("run-q-" + actionId + "-" + Guid.NewGuid().ToString("N")[..4],
                actionId, name, null, null, RunStatus.queued));

        RunRequest a = Request("act-q-a", "A");
        RunRequest b = Request("act-q-b", "B");

        Check.True(RunQueue.TryEnqueue(a), "入队 A");
        Check.False(RunQueue.TryEnqueue(a), "同名不重复入队");
        Check.True(RunQueue.TryEnqueue(b), "入队 B");
        Check.Equal(2, RunQueue.Count, "队列两条");
        Check.True(RunQueue.Contains("act-q-a"), "Contains 命中");

        Check.Equal("act-q-a", RunQueue.TryDequeue()?.ActionId, "先进先出");
        Check.Equal("act-q-b", RunQueue.TryDequeue()?.ActionId, "第二条接着出");
        Check.Equal(0, RunQueue.TryDequeue() is null ? 0 : 1, "空了就取不到");

        RunQueue.TryEnqueue(a);
        RunQueue.TryEnqueue(b);
        Check.Equal(2, RunQueue.Clear().Count, "清空返回条数");
        Check.Equal(0, RunQueue.Count, "清空后为空");
    }

    private static void FamilyGrandchild()
    {
        string top = "run-top-" + Guid.NewGuid().ToString("N")[..6];
        string mid = "run-mid-" + Guid.NewGuid().ToString("N")[..6];
        var grand = new ActionRunSession(new RunJob
        {
            Program = new ActionProgram { Name = "孙" },
            Name = "孙",
            ActionId = "act-grand",
            Source = RunSource.Child,
            ParentRunId = mid,
            AncestorActionIds = new[] { "act-mid", "act-top" },
            AncestorRunIds = new[] { top, mid },
        }, "run-grand-" + Guid.NewGuid().ToString("N")[..6], 1, false);
        RunningActions.TryAdd(grand);

        int cancelled = RunCoordinator.CancelFamily(top);
        Check.True(cancelled >= 1, "停顶层运行能停到孙运行");
        Check.True(grand.Cts.IsCancellationRequested, "孙运行已被取消");

        RunningActions.Remove(grand);
    }

    private static void ChildAdmission()
    {
        var exclusive = new ActionRunConfig(ActionRunMode.exclusive);
        var interop = new ActionRunConfig(ActionRunMode.interop);
        var queue = new ActionRunConfig(ActionRunMode.queue);
        var concurrent = new ActionRunConfig(ActionRunMode.concurrent);

        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(exclusive, 0, 0, false, RunSource.Child, false, true), "独占档：子运行不开");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(interop, 0, 0, false, RunSource.Child, false, true), "互操作档：子运行不开");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(queue, 0, 0, false, RunSource.Child, false, true),
            "排队档 + 常驻父（不占普通表）：子运行也不开");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(concurrent, 0, 0, false, RunSource.Child, false, true), "并发档空闲：开");
        Check.Equal(AdmissionOutcome.Start,
            RunAdmission.Decide(concurrent, 31, 0, false, RunSource.Child, false, true), "并发档还有位：开");
        Check.Equal(AdmissionOutcome.RefuseFull,
            RunAdmission.Decide(concurrent, 32, 0, false, RunSource.Child, false, true), "并发档满了：拒（不排队）");
    }

    private static void HandleBasics()
    {
        string id = "run-h-" + Guid.NewGuid().ToString("N")[..6];
        var handle = new RunHandle(id, "act-h", "句柄", null, null, RunStatus.queued);

        Check.Equal(RunStatus.queued, handle.Status, "初始是排队");
        RunRegistry.Register(handle);
        Check.True(RunRegistry.TryGet(id, out _), "登记后按 runId 找得到");
        Check.False(handle.Wait(TimeSpan.Zero, CancellationToken.None), "没完成时等待立刻超时");

        handle.MarkRunning();
        Check.Equal(RunStatus.running, handle.Status, "开跑后是 running");
        handle.Complete(RunStatus.done, RunStopReason.none,
            ActionRunResult.Success(new Dictionary<string, Value>(), 3, TimeSpan.FromMilliseconds(12)));

        Check.True(handle.Wait(TimeSpan.Zero, CancellationToken.None), "完成后等待立刻返回");
        Check.True(handle.IsFinished, "完成后 IsFinished");
        Check.Equal(3, handle.Steps, "结果摘要带步数");

        RunRegistry.MarkFinished(handle);
        Check.True(RunRegistry.TryGet(id, out RunHandle? found) && found?.Status == RunStatus.done,
            "结束后仍在最近结果里可查");
    }

    private static void QueuedCancel()
    {
        RunQueue.Clear();
        string runId = "run-qc-" + Guid.NewGuid().ToString("N")[..6];
        var handle = new RunHandle(runId, "act-qc", "排队可停", null, null, RunStatus.queued);
        RunJob job = Job("排队可停", "act-qc");
        Check.True(RunQueue.TryEnqueue(new RunRequest(job, handle)), "入队");
        Check.Equal(1, RunQueue.Count, "队列里有 1 条");

        Check.True(RunCoordinator.Cancel(runId, RunStopReason.user), "按 runId 停排队中的运行");
        Check.True(handle.IsFinished, "排队句柄已结束");
        Check.Equal(RunStatus.cancelled, handle.Status, "状态是 cancelled");
        Check.Equal(0, RunQueue.Count, "排队项已撤掉");
        Check.False(RunCoordinator.Cancel(runId, RunStopReason.user), "再停一次返回 false");
        RunQueue.Clear();
    }

    private static void QueueKeepsRunId()
    {
        RunQueue.Clear();
        string runId = "run-keep-" + Guid.NewGuid().ToString("N")[..6];
        var handle = new RunHandle(runId, "act-keep", "排队", null, null, RunStatus.queued);
        var request = new RunRequest(
            new RunJob { Program = new ActionProgram(), Name = "排队", ActionId = "act-keep" },
            handle);

        Check.True(RunQueue.TryEnqueue(request), "入队");
        RunRequest? got = RunQueue.TryDequeue();
        Check.Equal(runId, got?.Handle.RunId, "出队还是同一个 runId");
        Check.True(ReferenceEquals(handle, got?.Handle), "出队还是同一个句柄");
        RunQueue.Clear();
    }

    private static void WaitZeroState()
    {
        string runId = "run-wz-" + Guid.NewGuid().ToString("N")[..6];
        var target = new RunHandle(runId, "act-wz", "查一次", null, null, RunStatus.running);
        RunRegistry.Register(target);

        var program = new ActionProgram { Name = "查一次" };
        program.Variables.Add(new VariableDef { Key = "st", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "dn", Type = ValueKind.@bool });
        var step = new Step { Unit = "run.wait" }.WithText("run", runId).WithText("waitMs", "0");
        step.Out["state"] = "st";
        step.Out["done"] = "dn";
        program.Steps.Add(step);

        ActionRunResult result = new ActionEngine().Run(program,
            new ActionRunOptions { RunId = "run-outer", ActionId = "act-outer" });

        Check.True(result.Ok, "waitMs=0 不算失败");
        Check.Equal("running", result.Variables.TryGetValue("st", out Value? st) ? st?.AsText() ?? "" : "",
            "没结束时报 running，不是 timeout");
        Check.True(result.Variables.TryGetValue("dn", out Value? dn) && dn?.BoolValue == false, "done=false");

        target.Complete(RunStatus.done, RunStopReason.none,
            ActionRunResult.Success(new Dictionary<string, Value>(), 1, TimeSpan.FromMilliseconds(5)));
        RunRegistry.MarkFinished(target);
    }

    private static void WaitOutputs()
    {
        string runId = "run-out-" + Guid.NewGuid().ToString("N")[..6];
        var handle = new RunHandle(runId, "act-out", "带输出", null, null, RunStatus.running,
            outputKeys: new[] { "answer" });
        RunRegistry.Register(handle);
        handle.Complete(RunStatus.done, RunStopReason.none, ActionRunResult.Success(
            new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["answer"] = Value.FromText("42"),
                ["internal"] = Value.FromText("不该带出来"),
            }, 2, TimeSpan.FromMilliseconds(7)));
        RunRegistry.MarkFinished(handle);

        Check.Equal(1, handle.Outputs.Count, "句柄只留声明的输出");
        Check.Equal("42", handle.Outputs["answer"].AsText(), "输出值保留");

        var program = new ActionProgram { Name = "等输出" };
        program.Variables.Add(new VariableDef { Key = "outputs", Type = ValueKind.@object });
        program.Steps.Add(Step.Of("run.wait").WithText("run", runId).WithText("waitMs", "0")
            .Output("outputs", "outputs"));
        ActionRunResult waited = new ActionEngine().Run(program,
            new ActionRunOptions { RunId = "run-outer", ActionId = "act-outer" });
        Check.True(waited.Ok, "run.wait 应成功：" + waited.Error);
        Value outputs = waited.Variables["outputs"];
        Check.Equal(ValueKind.@object, outputs.Kind, "outputs 是对象");
        Check.Equal("42", outputs.Members["answer"].AsText(), "带回了声明的输出");
        Check.False(outputs.Members.ContainsKey("internal"), "未声明的变量不挂在句柄上");

        string emptyId = "run-out-empty-" + Guid.NewGuid().ToString("N")[..6];
        var emptyHandle = new RunHandle(emptyId, "act-out-empty", "没声明输出", null, null,
            RunStatus.running, outputKeys: Array.Empty<string>());
        RunRegistry.Register(emptyHandle);
        emptyHandle.Complete(RunStatus.done, RunStopReason.none, ActionRunResult.Success(
            new Dictionary<string, Value> { ["x"] = Value.FromText("1") }, 1, TimeSpan.Zero));
        RunRegistry.MarkFinished(emptyHandle);

        var emptyProgram = new ActionProgram { Name = "等空输出" };
        emptyProgram.Variables.Add(new VariableDef { Key = "outputs", Type = ValueKind.@object });
        emptyProgram.Steps.Add(Step.Of("run.wait").WithText("run", emptyId).WithText("waitMs", "0")
            .Output("outputs", "outputs"));
        ActionRunResult emptyWaited = new ActionEngine().Run(emptyProgram,
            new ActionRunOptions { RunId = "run-outer", ActionId = "act-outer" });
        Check.True(emptyWaited.Ok, "没声明输出也要成功：" + emptyWaited.Error);
        Check.Equal(0, emptyWaited.Variables["outputs"].Members.Count, "没声明时是空对象");

        // 大输出先截断再挂句柄：句柄留约 10 分钟，一个几十 MB 的列表不能整个挂上去。
        string bigId = "run-out-big-" + Guid.NewGuid().ToString("N")[..6];
        var bigHandle = new RunHandle(bigId, "act-out-big", "大输出", null, null, RunStatus.running,
            outputKeys: new[] { "huge" });
        RunRegistry.Register(bigHandle);
        string huge = new('x', 40 * 1024);
        bigHandle.Complete(RunStatus.done, RunStopReason.none, ActionRunResult.Success(
            new Dictionary<string, Value> { ["huge"] = Value.FromText(huge) }, 1, TimeSpan.Zero));
        RunRegistry.MarkFinished(bigHandle);

        string clipped = bigHandle.Outputs["huge"].AsText();
        Check.True(clipped.Length < huge.Length, "超过上限的输出被截断");
        Check.Contains(clipped, "已截断", "截断后的值写明原因");
    }

    private static void RunUnitsBasics()
    {
        Check.True(StepRegistry.Default.TryGet("run.start", out IStepUnit? start) && start.Spec.DynamicInputs,
            "run.start 已注册且按变量名收参数");
        Check.True(StepRegistry.Default.TryGet("run.wait", out _), "run.wait 已注册");
        Check.True(StepRegistry.Default.TryGet("run.stop", out _), "run.stop 已注册");

        var waitSelf = new ActionProgram { Name = "等待自己" };
        waitSelf.Steps.Add(new Step { Unit = "run.wait" }.WithText("run", "run-self"));
        ActionRunResult waited = new ActionEngine().Run(waitSelf,
            new ActionRunOptions { RunId = "run-self", ActionId = "act-self" });
        Check.False(waited.Ok, "不能等待当前运行自己");
        Check.Contains(waited.Error ?? "", "自己", "错误里说清楚是自己");

        var trialStart = new ActionProgram { Name = "试运行启动" };
        trialStart.Steps.Add(new Step { Unit = "run.start" }.WithText("action", "act-x"));
        ActionRunResult trial = new ActionEngine().Run(trialStart,
            new ActionRunOptions { IsTrial = true, RunId = "run-trial", ActionId = "act-self" });
        Check.False(trial.Ok, "试运行里不能启动其它运行");
        Check.Contains(trial.Error ?? "", "试运行", "错误里说明是试运行限制");

        var stopSelf = new ActionProgram { Name = "停自己" };
        stopSelf.Steps.Add(new Step { Unit = "run.stop" }.WithText("run", "run-self"));
        ActionRunResult stopped = new ActionEngine().Run(stopSelf,
            new ActionRunOptions { RunId = "run-self", ActionId = "act-self" });
        Check.False(stopped.Ok, "不能停当前运行自己");
    }

    private static void HookPolicy()
    {
        var exclusive = new ActionRunConfig(ActionRunMode.exclusive);
        var interop = new ActionRunConfig(ActionRunMode.interop);
        var queue = new ActionRunConfig(ActionRunMode.queue);
        var concurrent = new ActionRunConfig(ActionRunMode.concurrent);

        // 空闲时任何档都接管（正常运行）。
        foreach (ActionRunConfig cfg in new[] { exclusive, interop, queue, concurrent })
        {
            Check.True(RunHookPolicy.HandlesHotkey(cfg, 0), $"{cfg.Mode}：空闲接管热键");
            Check.True(RunHookPolicy.MouseGesturesEnabled(cfg, 0), $"{cfg.Mode}：空闲鼠标手势可用");
        }

        Check.False(RunHookPolicy.HandlesHotkey(exclusive, 1), "独占档：运行中热键整段让路");
        Check.False(RunHookPolicy.MouseGesturesEnabled(exclusive, 1), "独占档：运行中鼠标手势让路");

        Check.True(RunHookPolicy.HandlesHotkey(interop, 1), "互操作档：运行中热键照常接管");
        Check.True(RunHookPolicy.MouseGesturesEnabled(interop, 1), "互操作档：运行中可开面板");
        Check.True(RunHookPolicy.HandlesHotkey(queue, 3), "排队档：运行中热键照常接管");
        Check.True(RunHookPolicy.HandlesHotkey(concurrent, 32), "并发档：32 个在跑也接管热键");

        // CapsLock 轻按：只有完全没有运行时才补 Esc。
        Check.True(RunHookPolicy.CapsLockTapSendsEsc(0), "空闲轻按 CapsLock 发 Esc");
        Check.False(RunHookPolicy.CapsLockTapSendsEsc(1), "运行中轻按 CapsLock 不发 Esc");
    }

    private static void CapsLockTap()
    {
        // 与上一条同一口径，但单独列出来：它是「运行中不许往目标程序补 Esc」的验收点。
        Check.False(RunHookPolicy.CapsLockTapSendsEsc(2), "两个运行在跑时也不补 Esc");
        Check.Equal(1000, RunHookPolicy.BusyNotifyIntervalMs, "提示节流窗口 1 秒");
    }

    private static void BusyThrottle()
    {
        Check.True(RunHookPolicy.ShouldNotifyBusy(0, 1000), "第一次（没有上次）要提示");
        Check.False(RunHookPolicy.ShouldNotifyBusy(1000, 1500), "500ms 内不重复提示");
        Check.False(RunHookPolicy.ShouldNotifyBusy(1000, 1999), "差 1ms 到窗口仍不提示");
        Check.True(RunHookPolicy.ShouldNotifyBusy(1000, 2000), "满 1 秒再提示");
        Check.True(RunHookPolicy.ShouldNotifyBusy(1000, 9000), "很久之后再按照常提示");
    }

    private static void TargetWindow()
    {
        // 留空 = 什么都不做（不查窗口、不抛错）。
        RunTarget.Activate("", null, "测试");
        RunTarget.Activate("   ", null, "测试");

        // 找不到 → 「未找到」性质（不是 unknown：调用方可以把它当「等等再来」）。
        string missing = "__不存在的窗口__" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            RunTarget.Activate(missing, null, "模拟按键");
            Check.True(false, "找不到窗口时必须报错");
        }
        catch (ActionException ex)
        {
            Check.Equal(ActionErrorKind.notFound, ActionErrors.KindOf(ex), "找不到窗口 = 未找到");
            Check.Contains(ex.Message, "模拟按键", "文案带动作单元名");
        }
    }

    private static void TrayCount()
    {
        int before = RunningActions.Count;
        Check.Equal(before > 0 ? $"LTools · 正在运行 {before} 个动作" : "LTools",
            TrayMenu.TooltipText(), "托盘提示跟随注册表");

        var session = new ActionRunSession(Job("托盘计数", "act-tray"), "run-tray-selftest", 1, false);
        RunningActions.TryAdd(session);
        try
        {
            Check.Contains(TrayMenu.TooltipText(), $"{before + 1} 个动作", "加一个运行后带个数");
        }
        finally
        {
            RunningActions.Remove(session);
        }

        Check.Equal(before > 0 ? $"LTools · 正在运行 {before} 个动作" : "LTools",
            TrayMenu.TooltipText(), "摘掉后回到原样");
    }

    private static void GateExclusion()
    {
        Check.False(InputGate.IsHeld, "初始没被占");

        bool otherEntered = false;
        var release = new ManualResetEventSlim(false);
        Task other;

        using (InputGate.Enter(InputKind.Mouse))
        {
            Check.True(InputGate.IsHeld, "进入后持有");

            using (InputGate.Enter(InputKind.Mouse))
                Check.True(InputGate.IsHeld, "同线程重入仍然持有");

            Check.True(InputGate.IsHeld, "内层释放后外层还持有");

            // 另一个线程应该进不来：给它 120ms，拿不到就是互斥生效。
            other = Task.Run(() =>
            {
                using (InputGate.Enter(InputKind.Text))
                {
                    otherEntered = true;
                    release.Wait(2000);
                }
            });

            Thread.Sleep(120);
            Check.False(otherEntered, "跨线程互斥（另一个进不来）");
        }

        // 外层释放之后它才能进来（上面不能等它，否则自己把自己锁住）。
        release.Set();
        other.Wait(3000);
        Check.True(otherEntered, "释放后另一个进来了");
        Check.False(InputGate.IsHeld, "全部释放后不持有");
    }

    private static void GateCancellation()
    {
        using var held = InputGate.Enter(InputKind.Mouse);
        using var cts = new CancellationTokenSource();

        var waiter = Task.Run(() =>
        {
            try
            {
                using (InputGate.Enter(InputKind.Keyboard, cts.Token))
                    return "entered";
            }
            catch (ActionAbortedException)
            {
                return "aborted";
            }
        });

        Thread.Sleep(80);
        cts.Cancel();
        Check.Equal("aborted", waiter.GetAwaiter().GetResult(), "等锁时取消 → 按已停止抛出");
    }

    private static void LogScope()
    {
        AppLog.SetSingleRunFallback(null);
        Check.True(AppLog.CurrentRunId == null, "没有运行时为 null");

        using (AppLog.BeginRun("run-log-1"))
            Check.Equal("run-log-1", AppLog.CurrentRunId, "本线程拿到自己的 runId");

        Check.True(AppLog.CurrentRunId == null, "释放后清掉");
        AppLog.SetSingleRunFallback("run-log-single");
        Check.Equal("run-log-single", AppLog.CurrentRunId, "单运行时给别处线程兜底");
        AppLog.SetSingleRunFallback(null);

        // 两个线程各自的 runId 不串。
        string? a = null, b = null;
        Task t1 = Task.Run(() => { using (AppLog.BeginRun("run-log-a")) { Thread.Sleep(60); a = AppLog.CurrentRunId; } });
        Task t2 = Task.Run(() => { using (AppLog.BeginRun("run-log-b")) { Thread.Sleep(60); b = AppLog.CurrentRunId; } });
        Task.WaitAll(t1, t2);
        Check.Equal("run-log-a", a, "线程 A 的 runId");
        Check.Equal("run-log-b", b, "线程 B 的 runId");
    }

    private static void Waiters()
    {
        KeyWaiter.Waiter? first = null, second = null, quiet = null;
        try
        {
            first = KeyWaiter.Arm("", swallow: true);      // 任意键，吞
            second = KeyWaiter.Arm("", swallow: true);     // 任意键，吞（排在后面）
            quiet = KeyWaiter.Arm("", swallow: false);     // 任意键，不吞

            // 先 arm 的先命中；同一次按键只给一个等待者。
            Check.True(KeyWaiter.HandleKey(0x41, isDown: true, isUp: false), "第一个等待者吞下按键");
            Check.True(first.Done, "第一个 Done");
            Check.False(second.Done, "第二个没拿到");
            Check.False(quiet.Done, "第三个也没拿到");

            Check.True(KeyWaiter.HandleKey(0x41, isDown: false, isUp: true), "配对的抬起被吞");
            Check.False(KeyWaiter.HandleKey(0x41, isDown: false, isUp: true), "抬起只吞一次");

            KeyWaiter.Disarm(first);
            KeyWaiter.Disarm(second);

            Check.False(KeyWaiter.HandleKey(0x42, isDown: true, isUp: false), "不吞的等待者放过按键");
            Check.True(quiet.Done, "但它自己算等到了");
        }
        finally
        {
            if (first != null) KeyWaiter.Disarm(first);
            if (second != null) KeyWaiter.Disarm(second);
            if (quiet != null) KeyWaiter.Disarm(quiet);
        }
    }

    /// <summary>
    /// 运行资源根：常规运行（面板 / 热键 / 触发 / 值守）的 job 不带根，执行前按动作 Id
    /// 补成 <c>actions/&lt;id&gt;/files</c>；草稿 / 试运行的显式根原样保留。
    /// </summary>
    private static void JobResourceRoot()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-selftest-job-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        string previous = ActionStore.Anchor;
        const string ActionId = "01j0jobrootselftest00000";

        try
        {
            ActionStore.Anchor = anchor;

            var job = new RunJob { Program = new ActionProgram(), Name = "冒烟", ActionId = ActionId };
            Check.True(job.ResolveResourceRoot() == null, "动作没有 files/ 时资源根为空");

            string files = ActionStore.FilesDir(anchor, ActionId);
            Check.Equal(files, ActionStore.EnsureResourceRootFor(ActionId),
                "产物归动作的单元按需建出 files/");
            Check.True(Directory.Exists(files), "files/ 已经建出来");
            Check.Equal(Path.GetDirectoryName(files), ActionStore.ActionDirFor(ActionId),
                "动作目录按 Id 取到（不要求 files/）");
            Check.Equal(files, job.ResolveResourceRoot(), "常规运行按动作 files/ 补资源根");
            Check.True(ActionStore.EnsureResourceRootFor("bad/../id") == null,
                "非法动作 Id 不建目录");

            string staged = Path.Combine(root, "staging", "d1", "files");
            var draft = new RunJob
            {
                Program = new ActionProgram(),
                Name = "草稿",
                ActionId = ActionId,
                ResourceRoot = staged,
            };
            Check.Equal(staged, draft.ResolveResourceRoot(), "草稿 / 试运行的显式资源根不被覆盖");
        }
        catch (Exception ex)
        {
            Check.True(false, "运行资源根解析抛异常：" + ex.Message);
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>
    /// 开跑前让位：只有面板 / 菜单还开着才等（最多 80 ms），停止令牌随时优先。
    /// 固定等待会把每次运行白抬 80 ms，见 <c>AutomationRunner.WaitInputSettled</c>。
    /// </summary>
    private static void InputSettle()
    {
        HookMirror.PanelSnapshot saved = HookMirror.Panel;
        try
        {
            HookMirror.PublishPanel(HookMirror.PanelSnapshot.Empty);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            Check.True(AutomationRunner.WaitInputSettled(CancellationToken.None), "触发源没开着：直接开跑");
            Check.True(watch.ElapsedMilliseconds < 40, $"触发源没开着不等（{watch.ElapsedMilliseconds} ms）");

            HookMirror.PublishPanel(new HookMirror.PanelSnapshot { Open = true });
            watch.Restart();
            Check.True(AutomationRunner.WaitInputSettled(CancellationToken.None), "面板开着：等到上限仍然开跑");
            Check.True(watch.ElapsedMilliseconds >= 60, $"面板开着会等（{watch.ElapsedMilliseconds} ms）");
            Check.True(watch.ElapsedMilliseconds < 400, $"最多等 80 ms 量级（{watch.ElapsedMilliseconds} ms）");

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            watch.Restart();
            Check.False(AutomationRunner.WaitInputSettled(cts.Token), "令牌已取消：不再开跑");
            Check.True(watch.ElapsedMilliseconds < 40, $"已取消立即返回（{watch.ElapsedMilliseconds} ms）");
        }
        finally
        {
            HookMirror.PublishPanel(saved);
        }
    }
}
