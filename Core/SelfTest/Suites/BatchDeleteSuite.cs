using System;
using System.Collections.Generic;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 三页批量删除共用的纯逻辑：选择集、结果汇总、暂存区草稿的依赖顺序与引用守卫。
/// </summary>
internal static class BatchDeleteSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("batchDelete", "选择集：勾选 / 全选当前列表 / 取消全选 / 筛选后收敛", Selection));
        cases.Add(new("batchDelete", "结果汇总：成功数 / 部分失败带原因 / 超过 3 条折叠", Outcome));
        cases.Add(new("batchDelete", "草稿批量删除：被未选中的草稿引用时拦住；调用方与被调子动作一起选按依赖顺序删掉", DraftBatch));
    }

    private static void Selection()
    {
        var pick = new BatchSelection();
        Check.Equal(0, pick.Count, "初始没勾选");
        Check.False(pick.AllSelected(new[] { "a" }), "空选择不算全选");

        pick.Set("a", true);
        pick.Set("b", true);
        Check.Equal(2, pick.Count, "勾两项");
        Check.True(pick.Contains("a") && pick.Contains("b"), "按 Id 记住");
        Check.False(pick.AllSelected(new[] { "a", "b", "c" }), "只选一部分不算全选");

        Check.True(pick.ToggleAll(new[] { "a", "b", "c" }), "全选当前列表");
        Check.Equal(3, pick.Count, "当前列表三项全选上");
        Check.True(pick.AllSelected(new[] { "a", "b", "c" }), "全选后按钮该写取消全选");

        Check.False(pick.ToggleAll(new[] { "a", "b", "c" }), "再点一次取消全选");
        Check.Equal(0, pick.Count, "取消全选清空");

        pick.Set("hidden", true);
        pick.Set("keep", true);
        pick.Prune(new[] { "keep", "new" });
        Check.Equal(1, pick.Count, "筛选后只留当前可见项");
        Check.True(pick.Contains("keep") && !pick.Contains("hidden"), "隐藏行不再算在已选里");

        pick.Toggle("keep");
        Check.False(pick.Contains("keep"), "单行再点一次取消勾选");
    }

    private static void Outcome()
    {
        var ok = new BatchDeleteOutcome();
        ok.RecordSuccess(2);
        Check.Equal("已删除 2 个动作", ok.Format("个动作"), "全部成功只说删了多少");
        Check.Equal(ToastKind.success, ok.Kind, "全部成功用成功语气");
        Check.Equal(3000, ok.DurationMs, "全部成功短提示");

        var partial = new BatchDeleteOutcome();
        partial.RecordSuccess();
        partial.RecordFailure("草稿甲", "还有 1 份草稿在调用这个子动作（草稿乙）：先把它们改掉再删。");
        string text = partial.Format("份草稿");
        Check.Contains(text, "成功 1 项，失败 1 项", "部分失败明确报成功 / 失败数");
        Check.Contains(text, "草稿甲：还有 1 份草稿在调用这个子动作", "带失败原因");
        Check.Equal(ToastKind.warning, partial.Kind, "部分失败用提醒语气");
        Check.Equal(ToastService.LongMs, partial.DurationMs, "有失败时停留更久");

        var failed = new BatchDeleteOutcome();
        failed.RecordFailure("甲", "原因一");
        failed.RecordFailure("乙", "原因二");
        failed.RecordFailure("丙", "原因三");
        failed.RecordFailure("丁", "原因四");
        string many = failed.Format("个子动作");
        Check.Contains(many, "成功 0 项，失败 4 项", "全部失败也报成功 0 项");
        Check.Contains(many, "…还有 1 项", "失败超过 3 条折叠剩余条数");
        Check.Equal(ToastKind.error, failed.Kind, "全部失败用错误语气");
    }

    private static void DraftBatch()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest-batch-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            using (DraftStore.UseDirectoryForTests(root))
            {
                DraftMeta sub = DraftStore.CreateSubAction("被调子动作", null, null, "user");
                string subId = DraftStore.SubActionIdOf(sub);
                DraftMeta caller = DraftStore.Create("调用草稿", null, null, "user");
                var program = new ActionProgram { Name = "调用草稿" };
                program.Steps.Add(Step.Of("sub.run").WithText("subAction", subId));
                DraftStore.WriteProgram(caller.Id, program);

                BatchDeletePlan plan = DraftStore.PlanDelete(new[] { sub.Id });
                Check.Equal(0, plan.Ordered.Count, "只选被调子动作：不能直接删");
                Check.Equal(1, plan.Blocked.Count, "记一条被拦住");
                Check.Contains(plan.Blocked.Count > 0 ? plan.Blocked[0].Reason : "", "调用草稿",
                    "拦住原因点名调用它的草稿");

                BatchDeleteOutcome blocked = DraftStore.DeleteMany(new[] { sub.Id });
                Check.Equal(0, blocked.Succeeded, "单条守卫生效：成功 0");
                Check.Equal(1, blocked.Failures.Count, "失败 1 项");
                Check.True(Directory.Exists(DraftStore.DirectoryOf(sub.Id)), "被引用的子动作草稿没被删掉");
                Check.True(Directory.Exists(DraftStore.DirectoryOf(caller.Id)), "调用方草稿还在");

                BatchDeletePlan both = DraftStore.PlanDelete(new[] { sub.Id, caller.Id });
                Check.Equal(2, both.Ordered.Count, "一起选：两项都能删");
                Check.Equal(caller.Id, both.Ordered[0], "先删调用方");
                Check.Equal(sub.Id, both.Ordered[1], "后删被调子动作");
                Check.Equal(0, both.Blocked.Count, "没有拦住项");

                BatchDeleteOutcome done = DraftStore.DeleteMany(new[] { sub.Id, caller.Id });
                Check.Equal(2, done.Succeeded, "一起删成功 2 项");
                Check.Equal(0, done.Failures.Count, "没有失败");
                Check.False(Directory.Exists(DraftStore.DirectoryOf(caller.Id)), "调用方目录删掉");
                Check.False(Directory.Exists(DraftStore.DirectoryOf(sub.Id)), "被调子动作目录删掉");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }
}
