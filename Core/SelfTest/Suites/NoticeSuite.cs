using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 消息提示的统一口径：停止原因分流 / 聚合文案、试运行单源策略、RunNotice 枚举校验、无 key 同文去重边界。
/// 纯判定函数，不创建窗口、不写配置。
/// </summary>
internal static class NoticeSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("notice", "停止提示：用户停止不按运行弹、预算算自动停止、flow.stop 走成功、聚合文案只一条",
            StopPolicyAndSummary));
        cases.Add(new("notice", "试运行提示单源：面板 / 编辑器提示、MCP 不弹", TrialNotice));
        cases.Add(new("notice", "RunNotice 枚举与配置校验：只认 onFailure / always，默认只在失败时", RunNoticeEnumAndValidation));
        cases.Add(new("notice", "Toast 同文去重边界：无 key 同标题正文语气 1 秒内合并，其余不合并", ToastDedupeBounds));
    }

    private static ActionRunResult Success(bool stopped, RunStopReason reason) =>
        ActionRunResult.Success(new Dictionary<string, Value>(), 1, TimeSpan.FromMilliseconds(5), stopped, reason);

    private static ActionRunResult Failure(bool stopped, RunStopReason reason) =>
        ActionRunResult.Failure(new Dictionary<string, Value>(), 1, TimeSpan.FromMilliseconds(5),
            "失败原因", null, stopped, stopReason: reason);

    private static void StopPolicyAndSummary()
    {
        // 用户主动停止：不再按运行弹「已停止」，由 StopCore 的唯一聚合提示负责。
        foreach (RunStopReason reason in new[]
                 {
                     RunStopReason.user, RunStopReason.parent, RunStopReason.supervisor,
                     RunStopReason.appExit, RunStopReason.cancelled,
                 })
        {
            ActionRunResult stopped = Failure(stopped: true, reason);
            Check.Equal(RunResultNotice.none, RunNoticePolicy.Classify(stopped), $"{reason} 停止不按运行弹提示");
            Check.False(RunNoticePolicy.ShouldShow(RunNoticePolicy.Classify(stopped), RunNoticeMode.always),
                $"{reason} 即使「成功也提示」也不弹按运行停止");
        }

        // 预算 / 超时自动停止：失败性质，始终可见（不受 RunNotice 档位影响）。
        ActionRunResult budget = Failure(stopped: true, RunStopReason.budget);
        Check.Equal(RunResultNotice.autoStopped, RunNoticePolicy.Classify(budget), "预算耗尽归类为自动停止");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.autoStopped, RunNoticeMode.onFailure),
            "预算自动停止在「只在失败时」也提示");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.autoStopped, RunNoticeMode.always),
            "预算自动停止在「成功也提示」也提示");

        // flow.stop / 分步停止点：正常提前收尾，走成功分支，默认静默。
        ActionRunResult flowStop = Success(stopped: true, RunStopReason.flowStop);
        Check.Equal(RunResultNotice.success, RunNoticePolicy.Classify(flowStop), "flow.stop 归类为正常收尾");
        Check.False(RunNoticePolicy.ShouldShow(RunResultNotice.success, RunNoticeMode.onFailure),
            "flow.stop 在「只在失败时」不弹");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.success, RunNoticeMode.always),
            "flow.stop 在「成功也提示」弹成功");
        Check.Equal(RunResultNotice.success,
            RunNoticePolicy.Classify(Success(stopped: false, RunStopReason.flowStop)),
            "分步停止点也按正常收尾");
        Check.Equal(RunResultNotice.success, RunNoticePolicy.Classify(Success(stopped: false, RunStopReason.none)),
            "普通成功归类为成功");
        Check.False(RunNoticePolicy.ShouldShow(RunResultNotice.success, RunNoticeMode.onFailure),
            "普通成功默认静默");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.success, RunNoticeMode.always),
            "普通成功在「成功也提示」弹");

        // 普通失败始终可见。
        ActionRunResult failed = Failure(stopped: false, RunStopReason.failed);
        Check.Equal(RunResultNotice.failure, RunNoticePolicy.Classify(failed), "步骤失败归类为失败");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.failure, RunNoticeMode.onFailure),
            "失败在「只在失败时」提示");
        Check.True(RunNoticePolicy.ShouldShow(RunResultNotice.failure, RunNoticeMode.always),
            "失败在「成功也提示」也提示");

        // StopCore 聚合文案：一次停止只出一条，标题固定「已停止」，正文说清数量 / 名称 / 队列。
        Check.Equal("已停止「朗读文本」", RunNoticePolicy.StopSummary(1, "朗读文本", 0, false), "单个停止带动作名");
        Check.Equal("已停止 1 个动作", RunNoticePolicy.StopSummary(1, null, 0, false), "单个无名称说数量");
        Check.Equal("已停止 3 个动作", RunNoticePolicy.StopSummary(3, "朗读文本", 0, false),
            "多个停止只说总数（不列单个名称）");
        Check.Equal("已停止 2 个动作 · 清空队列 4 项", RunNoticePolicy.StopSummary(2, null, 4, false),
            "停止 + 清队列合并在一条");
        Check.Equal("已停止「朗读文本」 · 清空队列 1 项", RunNoticePolicy.StopSummary(1, "朗读文本", 1, false),
            "单个停止 + 清队列");
        Check.Equal("已清空队列 2 项", RunNoticePolicy.StopSummary(0, null, 2, false), "只清队列不重复「已停止」");
        Check.Equal("键鼠回放已停止", RunNoticePolicy.StopSummary(0, null, 0, true), "只停宏回放有自己的说法");
        Check.Equal("", RunNoticePolicy.StopSummary(0, null, 0, false), "什么都没停不出提示");
    }

    private static void TrialNotice()
    {
        Check.Equal(RunNoticeMode.always, RunNoticePolicy.TrialNotice(notify: true),
            "面板 / 编辑器试运行传 always（只由 RunCore 提示一次）");
        Check.Equal<RunNoticeMode?>(null, RunNoticePolicy.TrialNotice(notify: false),
            "MCP / 子动作试运行不传提示策略（不弹桌面提示）");
    }

    private static void RunNoticeEnumAndValidation()
    {
        Check.Equal("onFailure,always", string.Join(",", Enum.GetNames<RunNoticeMode>()),
            "RunNoticeMode 只保留 onFailure / always（off 已删除）");
        Check.False(Enum.TryParse("off", ignoreCase: true, out RunNoticeMode _), "旧值 off 不再被识别");
        Check.Equal(RunNoticeMode.onFailure, new SettingsFile().RunNotice, "设置默认只在失败时提示");
        Check.Equal(RunNoticeMode.onFailure, new AppConfig().RunNotice, "聚合配置默认只在失败时提示");

        List<ConfigIssue> ok = ConfigFieldRules.ValidateSettings(new SettingsFile());
        Check.False(ok.Any(i => i.Path == "/runNotice"), "默认设置通过 runNotice 校验");
        foreach (RunNoticeMode mode in Enum.GetValues<RunNoticeMode>())
        {
            Check.Equal(0, ConfigFieldRules.ValidateSettings(new SettingsFile { RunNotice = mode })
                .Count(i => i.Path == "/runNotice"), $"{mode} 通过校验");
        }

        SettingsFile bad = new() { RunNotice = (RunNoticeMode)99 };
        ConfigIssue? issue = ConfigFieldRules.ValidateSettings(bad).FirstOrDefault(i => i.Path == "/runNotice");
        Check.True(issue != null, "未知 runNotice 报字段问题");
        Check.Contains(issue?.Message ?? "", "onFailure / always", "错误信息只列合法档位");
        Check.False((issue?.Message ?? "").Contains("off", StringComparison.Ordinal), "错误信息不再提 off");
    }

    private static void ToastDedupeBounds()
    {
        const long t = 10_000;
        Check.True(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "提示", "已保存", ToastKind.info, t + 1000), "1 秒边界内同文合并（无 key 同标题正文语气）");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "提示", "已保存", ToastKind.info, t + 1001), "超过 1 秒不合并");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "提示", "已保存", ToastKind.info, t - 1), "时间倒流不合并");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "提示", "已保存", ToastKind.success, t + 100), "语气不同不合并");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "提示", "已删除", ToastKind.info, t + 100), "正文不同不合并");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            null, "结果", "已保存", ToastKind.info, t + 100), "标题不同不合并");
        Check.False(ToastDedupe.ShouldMerge("k1", "提示", "已保存", ToastKind.info, t,
            null, "提示", "已保存", ToastKind.info, t + 100), "带 key 的已有卡片不参与同文合并");
        Check.False(ToastDedupe.ShouldMerge(null, "提示", "已保存", ToastKind.info, t,
            "k2", "提示", "已保存", ToastKind.info, t + 100), "带 key 的新调用不参与同文合并");
        Check.True(ToastDedupe.ShouldMerge(null, null, "已保存", ToastKind.info, t,
            null, "", "已保存", ToastKind.info, t + 100), "空标题 / null 标题等价");

        Check.Equal(4000, ToastService.DefaultDurationMs, "普通提示默认停留 4 秒");
        Check.Equal(15000, ToastService.LongMs, "失败 / 长停留 15 秒（会自己消失）");
        Check.True(Enum.IsDefined(ToastService.ResolveDefaultPosition()), "默认提示位置解析为已定义落点");
    }
}
