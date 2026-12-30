using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Running;
using LTools.Features;
using LTools.Features.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 值守的纯逻辑：重启条件、指数退避、稳定清零、模型 / 校验。
/// 真重启 / 用户停止 / 托盘提示见 <c>tests/RunConcurrencySmoke</c> 的值守段。
/// </summary>
internal static class JobSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("job", "重启条件：off / onFailure / always 各认哪些结束原因", RestartMatrix));
        cases.Add(new("job", "退避：500–60000，按 2 的幂递增，稳定 60 秒清零", Backoff));
        cases.Add(new("job", "模型：restart / restartBackoffMs 往返，克隆不丢", Model));
        cases.Add(new("job", "校验：非常驻不能重启，退避越界报错；子动作固定 off", Validation));
        cases.Add(new("job", "再次运行策略：notify / ignore / action 与无效目标回落", RepeatPolicy));
    }

    // ============ 重启条件 ============

    private static void RestartMatrix()
    {
        Check.False(JobRestartPolicy.ShouldRestart(RestartMode.off, RunStopReason.failed), "off 永不重启");

        foreach (RunStopReason reason in new[]
                 {
                     RunStopReason.failed, RunStopReason.budget, RunStopReason.startFailed,
                 })
        {
            Check.True(JobRestartPolicy.ShouldRestart(RestartMode.onFailure, reason),
                $"失败后重启认 {reason}");
        }

        foreach (RunStopReason reason in new[]
                 {
                     RunStopReason.none, RunStopReason.flowStop, RunStopReason.user,
                     RunStopReason.parent, RunStopReason.supervisor, RunStopReason.appExit,
                 })
        {
            Check.False(JobRestartPolicy.ShouldRestart(RestartMode.onFailure, reason),
                $"失败后重启不认 {reason}");
        }

        foreach (RunStopReason reason in new[]
                 {
                     RunStopReason.none, RunStopReason.flowStop, RunStopReason.budget,
                     RunStopReason.failed, RunStopReason.startFailed, RunStopReason.cancelled,
                 })
        {
            Check.True(JobRestartPolicy.ShouldRestart(RestartMode.always, reason),
                $"总是重启认 {reason}");
        }

        foreach (RunStopReason reason in new[]
                 {
                     RunStopReason.user, RunStopReason.parent, RunStopReason.supervisor,
                     RunStopReason.appExit,
                 })
        {
            Check.False(JobRestartPolicy.ShouldRestart(RestartMode.always, reason),
                $"总是重启也放过 {reason}");
        }
    }

    // ============ 退避 ============

    private static void Backoff()
    {
        Check.Equal(1000, JobRestartPolicy.NormalizeBackoff(0), "0 按默认 1000");
        Check.Equal(1000, JobRestartPolicy.NormalizeBackoff(-5), "负数按默认 1000");
        Check.Equal(500, JobRestartPolicy.NormalizeBackoff(100), "低于下限夹到 500");
        Check.Equal(60_000, JobRestartPolicy.NormalizeBackoff(999_999), "高于上限夹到 60000");

        Check.Equal(1000, JobRestartPolicy.NextDelayMs(0, 1000, 500), "第一次 1s");
        Check.Equal(2000, JobRestartPolicy.NextDelayMs(1, 1000, 500), "第二次 2s");
        Check.Equal(4000, JobRestartPolicy.NextDelayMs(2, 1000, 500), "第三次 4s");
        Check.Equal(60_000, JobRestartPolicy.NextDelayMs(6, 1000, 500), "封顶 60s");
        Check.Equal(60_000, JobRestartPolicy.NextDelayMs(60, 1000, 500), "次数再多也不越界");

        Check.Equal(1000, JobRestartPolicy.NextDelayMs(5, 1000, 60_000), "稳定 60 秒后从 1s 重来");
        Check.Equal(0, JobRestartPolicy.NormalizeAttempts(5, 60_000), "稳定后次数清零");
        Check.Equal(5, JobRestartPolicy.NormalizeAttempts(5, 59_999), "没到 60 秒不清零");
    }

    // ============ 模型 ============

    private static void Model()
    {
        var program = new ActionProgram { Name = "值守", Resident = true };
        Check.Equal(RestartMode.off, program.Restart, "默认不重启");
        Check.Equal(ActionProgram.DefaultRestartBackoffMs, program.RestartBackoffMs, "默认退避 1000");

        program.Restart = RestartMode.onFailure;
        program.RestartBackoffMs = 2500;
        string json = JsonSerializer.Serialize(program);
        Check.Contains(json, "\"restart\":\"onFailure\"", "JSON 写成 onFailure");
        Check.Contains(json, "\"restartBackoffMs\":2500", "JSON 写出退避");

        ActionProgram back = JsonSerializer.Deserialize<ActionProgram>(json)!;
        Check.Equal(RestartMode.onFailure, back.Restart, "重启方式往返");
        Check.Equal(2500, back.RestartBackoffMs, "退避往返");
        Check.Equal(json, JsonSerializer.Serialize(back), "往返 JSON 一致");

        ActionProgram clone = program.Clone();
        Check.Equal(RestartMode.onFailure, clone.Restart, "克隆保留重启方式");
        Check.Equal(2500, clone.RestartBackoffMs, "克隆保留退避");

        ActionProgram absent = JsonSerializer.Deserialize<ActionProgram>("{\"name\":\"x\"}")!;
        Check.Equal(RestartMode.off, absent.Restart, "旧 JSON 没 restart = off");
        Check.Equal(ActionProgram.DefaultRestartBackoffMs, absent.RestartBackoffMs, "旧 JSON 用默认退避");

        var handle = new RunHandle("run-j", "a1", "值守", null, null, RunStatus.running,
            RunSource.Supervisor, resident: true);
        RunSnapshot snapshot = RunSnapshot.From(handle);
        Check.Equal(RunSource.Supervisor, snapshot.Source, "运行快照带来源");
        Check.True(snapshot.Resident, "运行快照带常驻标记");
        Check.False(snapshot.IsFinished, "running 不算结束");
        handle.Complete(RunStatus.failed, RunStopReason.failed, null);
        Check.True(RunSnapshot.From(handle).IsFinished, "failed 算结束");
    }

    // ============ 校验 ============

    private static void Validation()
    {
        ActionProgram valid = Program(resident: true, RestartMode.onFailure, 1000);
        Check.Equal(0, ActionValidator.Validate(valid).Errors, "常驻 + 失败重启合法");

        ActionProgram notResident = Program(resident: false, RestartMode.onFailure, 1000);
        Check.True(HasError(notResident, "只有常驻动作"), "非常驻不能设重启");

        ActionProgram tooSmall = Program(resident: true, RestartMode.onFailure, 100);
        Check.True(HasError(tooSmall, "500–60000"), "退避低于下限报错");

        ActionProgram tooBig = Program(resident: true, RestartMode.always, 60001);
        Check.True(HasError(tooBig, "500–60000"), "退避高于上限报错");

        ActionProgram off = Program(resident: false, RestartMode.off, 100);
        Check.Equal(0, ActionValidator.Validate(off).Errors, "不重启时非常驻不报错");

        // 子动作草稿写入前固定 off，agent 写了也要被抹平。
        var sub = Program(resident: true, RestartMode.always, 5000);
        SubActionDraft.Normalize(sub, "demo");
        Check.False(sub.Resident, "子动作不能常驻");
        Check.Equal(RestartMode.off, sub.Restart, "子动作不能值守");
    }

    // ============ 再次运行策略（纯判定） ============

    private static void RepeatPolicy()
    {
        var normal = new ActionDto
        {
            Id = "target-normal",
            Name = "普通目标",
            Program = new ActionProgram { Id = "target-normal", Name = "普通目标" },
        };
        var resident = new ActionDto
        {
            Id = "target-resident",
            Name = "常驻目标",
            Program = new ActionProgram { Id = "target-resident", Name = "常驻目标", Resident = true },
        };
        var targets = new Dictionary<string, ActionDto>(StringComparer.OrdinalIgnoreCase)
        {
            [normal.Id] = normal,
            [resident.Id] = resident,
        };
        ActionDto? Resolve(string id) => targets.TryGetValue((id ?? "").Trim(), out ActionDto? hit) ? hit : null;

        ResidentRepeatDecision notify =
            ResidentRepeatPolicy.Decide(ResidentRepeat.notify, "target-normal", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, notify.Outcome, "notify 走原提示");
        Check.True(notify.Warning == null, "notify 不该带回落警告");

        ResidentRepeatDecision ignore =
            ResidentRepeatPolicy.Decide(ResidentRepeat.ignore, "target-normal", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Ignore, ignore.Outcome, "ignore 静默忽略");
        Check.True(ignore.Warning == null, "ignore 不看目标");

        ResidentRepeatDecision action =
            ResidentRepeatPolicy.Decide(ResidentRepeat.action, " target-normal ", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Action, action.Outcome, "action 运行目标");
        Check.Equal("target-normal", action.ActionId, "action 带目标 Id");
        Check.True(action.Warning == null, "有效目标无警告");

        ResidentRepeatDecision missing =
            ResidentRepeatPolicy.Decide(ResidentRepeat.action, "no-such", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, missing.Outcome, "目标不存在回落提示");
        Check.True(missing.Warning != null, "目标不存在带警告");

        ResidentRepeatDecision empty =
            ResidentRepeatPolicy.Decide(ResidentRepeat.action, " ", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, empty.Outcome, "空目标回落提示");
        Check.True(empty.Warning != null, "空目标带警告");

        ResidentRepeatDecision self =
            ResidentRepeatPolicy.Decide(ResidentRepeat.action, "self", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, self.Outcome, "自指回落提示");
        Check.True(self.Warning != null, "自指带警告");

        ResidentRepeatDecision residentTarget =
            ResidentRepeatPolicy.Decide(ResidentRepeat.action, "target-resident", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, residentTarget.Outcome, "目标为常驻回落提示");
        Check.True(residentTarget.Warning != null, "目标为常驻带警告");

        ResidentRepeatDecision unknown =
            ResidentRepeatPolicy.Decide((ResidentRepeat)99, "target-normal", Resolve, "self");
        Check.Equal(ResidentRepeatOutcome.Notify, unknown.Outcome, "未知策略值回落提示");
        Check.True(unknown.Warning != null, "未知策略带警告");

        using JsonDocument repeatJson = JsonDocument.Parse(
            """{"name":"x","resident":true,"onRepeat":"action","onRepeatAction":"target-normal"}""");
        List<string> unknownKeys = ProgramDiff.UnknownKeys(repeatJson.RootElement);
        Check.False(unknownKeys.Any(), "ProgramDiff 不把 onRepeat / onRepeatAction 当未知键：" + string.Join(" / ", unknownKeys));
        Check.Equal("repeat", RunHistory.SourceKey(RunSource.Repeat), "RunSource.Repeat 存盘键");
        Check.Equal("再次触发", RunHistory.SourceLabel("repeat"), "RunSource.Repeat 中文名");
        using JsonDocument allowJson = JsonDocument.Parse("""{"name":"x","allowMultipleInstances":true}""");
        Check.False(ProgramDiff.UnknownKeys(allowJson.RootElement).Any(),
            "ProgramDiff 不把 allowMultipleInstances 当未知键");
        string diff = System.Text.Json.JsonSerializer.Serialize(ProgramDiff.Describe(
            new ActionProgram { Name = "x", AllowMultipleInstances = false },
            new ActionProgram { Name = "x", AllowMultipleInstances = true }));
        Check.Contains(diff, "/allowMultipleInstances", "ProgramDiff 记录允许并发多实例变化");
    }

    private static ActionProgram Program(bool resident, RestartMode restart, int backoffMs)
    {
        var program = new ActionProgram
        {
            Name = "值守测试",
            Resident = resident,
            Restart = restart,
            RestartBackoffMs = backoffMs,
        };
        program.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
        return program;
    }

    private static bool HasError(ActionProgram program, string text) =>
        ActionValidator.Validate(program).Issues.Any(i =>
            i.Severity == IssueSeverity.error && i.Message.Contains(text, StringComparison.Ordinal));
}
