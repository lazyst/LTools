using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// 当前层排版计划槽与表格网格度量：无淘汰、按 key 精准失效、单飞 / 代际 / 取消、
/// 表格列宽幂等与视口缩回。纯逻辑，不开窗口。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrPlanSlotsCases()
    {
        foreach (int n in new[] { 65, 67, 128, 300 })
        {
            var slots = new OcrPlanSlots(n);
            var keys = new LayoutKey[n];
            var plans = new OcrLayoutPlan[n];
            for (int i = 0; i < n; i++)
            {
                keys[i] = new LayoutKey(i, "第 " + i + " 行", false, 730, 999, Rect.Empty);
                plans[i] = new OcrLayoutPlan { Text = keys[i].Content };
                slots.Set(i, keys[i], plans[i]);
            }

            Check.Equal(n, slots.Count, $"{n} 行计划槽容量 = 行数");
            Check.Equal(n, slots.PopulatedCount, $"{n} 行全部常驻（无容量淘汰）");
            Check.Equal(0, slots.FindMissing(keys).Count, $"{n} 行写满后第二次 FindMissing 为空");
            Check.True(ReferenceEquals(plans[0], slots.TryGet(0, keys[0], out OcrLayoutPlan? first) ? first : null),
                $"{n} 行：最早那行仍保留计划（不再被容量 64 驱逐）");
            Check.True(slots.TryGet(n - 1, keys[n - 1], out OcrLayoutPlan? last) && ReferenceEquals(plans[n - 1], last),
                $"{n} 行：最后一行计划命中");
        }

        // 内容失效精准：改第 k 行只缺 k，其余 N-1 行命中；层间互不驱逐；Clear 归零。
        {
            const int n = 67;
            var source = new OcrPlanSlots(n);
            var translated = new OcrPlanSlots(n);
            var keys = new LayoutKey[n];
            var translatedKeys = new LayoutKey[n];
            for (int i = 0; i < n; i++)
            {
                keys[i] = new LayoutKey(i, "原文 " + i, false, 730, 999, Rect.Empty);
                translatedKeys[i] = new LayoutKey(i, "译文 " + i, true, 730, 999, Rect.Empty);
                source.Set(i, keys[i], new OcrLayoutPlan { Text = keys[i].Content });
                translated.Set(i, translatedKeys[i], new OcrLayoutPlan { Text = translatedKeys[i].Content });
            }

            const int changed = 17;
            keys[changed] = keys[changed] with { Content = "改过的内容" };
            IReadOnlyList<int> missing = source.FindMissing(keys);
            Check.Equal(1, missing.Count, "改一行后只缺这一行");
            Check.Equal(changed, missing[0], "缺失下标就是改动行");
            Check.True(source.TryGet((changed + 1) % n, keys[(changed + 1) % n], out _),
                "未改动的相邻行仍命中");
            Check.Equal(n, translated.PopulatedCount, "原文层改动不影响译文层槽位");
            Check.Equal(0, translated.FindMissing(translatedKeys).Count, "译文层仍全部命中");

            int before = source.PopulatedCount;
            source.Set(changed, keys[changed], new OcrLayoutPlan { Text = "改过的内容" });
            Check.Equal(before, source.PopulatedCount, "重算改行仍占同一槽位");
            Check.Equal(0, source.FindMissing(keys).Count, "重算后不再缺失");

            source.Clear();
            Check.Equal(0, source.PopulatedCount, "Clear 后槽位清空");
            Check.Equal(n, source.Count, "Clear 不改变槽位数");
            Check.Equal(n, translated.PopulatedCount, "清原文层不影响译文层");
            Check.Equal(0L, source.Hits, "Clear 重置命中计数");
            Check.Equal(0L, source.Misses, "Clear 重置未命中计数");
        }

        CanvasPlanSlotCases();
    }

    private static OcrTextLine[] CanvasLines(int count)
    {
        var lines = new OcrTextLine[count];
        for (int i = 0; i < count; i++)
        {
            double y = 2 + i * 14;
            lines[i] = new OcrTextLine
            {
                Index = i,
                Text = "第 " + i + " 行 排版计划槽测试文本",
                Quad = TextQuad.FromRect(8, y, 300, 12),
                Direction = OcrTextDirection.Horizontal,
                SourceLineIndices = new[] { i },
                BackgroundColor = Rgb.White,
                TextColor = Rgb.Black,
            };
        }

        return lines;
    }

    private static void CanvasPlanSlotCases()
    {
        const int count = 67;
        OcrTextLine[] lines = CanvasLines(count);
        var model = new OcrTextEditModel();
        model.Load(lines.Select(line => line.Text));
        var canvas = new CaptureOcrCanvas();
        canvas.Attach(model, lines, 730, 999);

        Check.True(canvas.LayoutSlotCount == count, $"画布当前层计划槽 = 层行数（{canvas.LayoutSlotCount}）");
        Check.Equal(0, canvas.LayoutCacheCount, "Attach 后槽位为空");

        // 单飞：同一缺失签名重复渲染只启动一次后台任务。
        int missingFirst = canvas.BuildPlansForTest();
        Check.True(missingFirst > 2, $"首次渲染缺 {missingFirst} 行（>2 走后台）");
        Check.True(canvas.PlansPending, "后台计划任务在途");
        Check.Equal(1, canvas.PlanJobsStarted, "首次启动 1 个后台计划任务");
        var job = canvas.CurrentPlanJobForTest;
        Check.True(job != null, "能拿到在途任务对象");

        int missingSecond = canvas.BuildPlansForTest();
        Check.Equal(missingFirst, missingSecond, "再次渲染仍缺同样行");
        Check.Equal(1, canvas.PlanJobsStarted, "同一 missing 签名不重复启动任务");

        // 取消：任务作废后不再写槽、不再请求重绘。
        canvas.SuspendBackgroundWork();
        Check.False(canvas.PlansPending, "取消后 PlansPending 立即归 false");
        if (job != null)
        {
            OcrLayoutPlan?[] built = FakeBuiltPlans(job);
            bool applied = canvas.ApplyPlanResultsForTest(job, built);
            Check.False(applied, "取消后的旧任务完成回调被丢弃");
            Check.Equal(0, canvas.LayoutCacheCount, "取消后的旧任务不写槽");
            Check.Equal(0, canvas.PlanInvalidateCount, "取消后的旧任务不请求重绘");
        }

        // 代际：换图（Attach 新图）使旧任务代际失效，完成结果丢弃。
        int restartMissing = canvas.BuildPlansForTest();
        Check.True(restartMissing > 2, "重新可见/重试后再次缺行");
        Check.Equal(2, canvas.PlanJobsStarted, "取消后重新启动新任务");
        var stale = canvas.CurrentPlanJobForTest;
        Check.True(stale != null, "拿到旧代际任务");
        OcrTextLine[] lines2 = CanvasLines(count);
        var model2 = new OcrTextEditModel();
        model2.Load(lines2.Select(line => line.Text));
        canvas.Attach(model2, lines2, 730, 999);
        Check.False(canvas.PlansPending, "换图后旧任务被取消");
        Check.Equal(0, canvas.LayoutCacheCount, "换图后旧槽位清空");
        if (stale != null)
        {
            bool applied = canvas.ApplyPlanResultsForTest(stale, FakeBuiltPlans(stale));
            Check.False(applied, "旧代际任务完成回调被丢弃");
            Check.Equal(0, canvas.LayoutCacheCount, "旧代际结果不写新槽位");
            Check.Equal(0, canvas.PlanInvalidateCount, "旧代际结果不触发重绘");
        }

        // 正常提交：一次落满槽位，后续 BuildPlans 不再缺行、不再启动任务。
        canvas.BuildPlansForTest();
        var current = canvas.CurrentPlanJobForTest;
        Check.True(current != null, "新代际任务已启动");
        if (current != null)
        {
            Check.True(canvas.ApplyPlanResultsForTest(current, FakeBuiltPlans(current)),
                "当前代际任务完成回调写槽");
        }

        Check.Equal(count, canvas.LayoutCacheCount, "67 行计划全部常驻槽位");
        Check.False(canvas.PlansPending, "完成后 PlansPending 归 false");
        int jobsAfterComplete = canvas.PlanJobsStarted;
        int builtAfterComplete = canvas.PlansBuilt;
        Check.Equal(0, canvas.BuildPlansForTest(), "完成后再次渲染 missing = 0");
        Check.Equal(jobsAfterComplete, canvas.PlanJobsStarted, "完成后不再启动计划任务");
        Check.Equal(builtAfterComplete, canvas.PlansBuilt, "完成后不再重算计划");

        // 编辑一行：只重算这一行（同步补），其余 66 行槽位保留。
        long missesBeforeEdit = canvas.LayoutCacheMisses;
        model2.ReplaceLine(5, "只改这一行");
        int missingEdit = canvas.BuildPlansForTest();
        Check.Equal(0, missingEdit, "编辑一行同步补齐后无剩余缺失");
        Check.Equal(1L, canvas.LayoutCacheMisses - missesBeforeEdit, "编辑一行只缺 1 行（其余 66 行命中）");
        Check.Equal(builtAfterComplete + 1, canvas.PlansBuilt, "编辑一行只构建 1 个新计划");
        Check.Equal(jobsAfterComplete, canvas.PlanJobsStarted, "单行编辑走同步补，不起后台任务");
        Check.Equal(count, canvas.LayoutCacheCount, "编辑后仍是 67 个常驻槽位");

        canvas.ReleaseCaches();
        Check.Equal(0, canvas.LayoutCacheCount, "ReleaseCaches 后排版槽清空");
        Check.Equal(0, canvas.LayoutSlotCount, "ReleaseCaches 后槽位容量归零");
        Check.False(canvas.PlansPending, "ReleaseCaches 后无在途计划");
    }

    private static OcrLayoutPlan?[] FakeBuiltPlans(CaptureOcrCanvas.PlanPrepJob job)
    {
        var built = new OcrLayoutPlan?[job.Slots.Count];
        foreach (int index in job.MissingIndices)
            built[index] = new OcrLayoutPlan { Text = "built-" + index };
        return built;
    }

    private static void TableGridMetricsCases()
    {
        var document = new TableDocument(10, 4, firstRowIsHeader: true);
        string[] names = { "名称", "大小", "修改日期", "类型" };
        for (int column = 0; column < 4; column++)
            document.SetCellText(0, column, names[column]);
        for (int row = 1; row < 10; row++)
        {
            document.SetCellText(row, 0, "桌面图标-" + row);
            document.SetCellText(row, 1, (row * 13) + " KB");
            document.SetCellText(row, 2, "2026-12-2" + (row % 10));
            document.SetCellText(row, 3, row == 4 ? "应用程序\n快捷方式\n第三行" : "文件夹");
        }

        double Measure(string text, bool bold)
        {
            int longest = 0;
            foreach (string part in (text ?? "").Split('\n'))
                longest = Math.Max(longest, part.Length);
            return longest * 9 + (bold ? 6 : 0);
        }

        const double lineHeight = 20;
        TableGridGeometry wide = TableGridMetrics.Measure(document, 1200, Measure, lineHeight);
        TableGridGeometry wideAgain = TableGridMetrics.Measure(document, 1200, Measure, lineHeight);
        Check.True(wide.ColumnWidths.SequenceEqual(wideAgain.ColumnWidths), "同视口重复测量列宽完全一致（幂等）");
        Check.True(wide.RowHeights.SequenceEqual(wideAgain.RowHeights), "同视口重复测量行高完全一致");
        Check.Equal(4, wide.ColumnWidths.Length, "4 列宽度");

        TableGridGeometry narrow = TableGridMetrics.Measure(document, 500, Measure, lineHeight);
        TableGridGeometry narrowAgain = TableGridMetrics.Measure(document, 500, Measure, lineHeight);
        Check.True(narrow.ColumnWidths.SequenceEqual(narrowAgain.ColumnWidths), "窄视口重复测量列宽一致");
        Check.True(narrow.ColumnWidths.Sum() <= wide.ColumnWidths.Sum() + 1e-6,
            $"视口变窄列宽能缩回（{narrow.ColumnWidths.Sum():0.#} ≤ {wide.ColumnWidths.Sum():0.#}）");
        double[] shrunkWide = TableGridMetrics.ApplyViewport(
            TableGridMetrics.MeasureBaseColumns(document, Measure), 500);
        Check.True(shrunkWide.SequenceEqual(narrow.ColumnWidths),
            "先大后小重算结果与直接窄视口一致（不基于旧列宽累积）");
        Check.True(narrow.ColumnWidths.All(width => width >= TableGridMetrics.MinimumColumnWidth - 1e-6),
            "列宽不低于最小 88");
        Check.True(wide.ColumnWidths.All(width => width <= TableGridMetrics.MaximumColumnWidth + 1e-6),
            "列宽不超过最大 360");
        Check.True(narrow.RowHeights[4] >= 3 * lineHeight + TableGridMetrics.Padding * 2,
            "三行文本的行高按 3 行折算");
        Check.True(Math.Abs(narrow.RowHeights[0] - TableGridMetrics.BaseRowHeight) < 1e-6 ||
                   narrow.RowHeights[0] >= TableGridMetrics.BaseRowHeight,
            "单行行高不低于基础行高");

        var longDoc = new TableDocument(2, 3);
        longDoc.SetCellText(0, 0, new string('长', 120));
        longDoc.SetCellText(0, 1, "短");
        longDoc.SetCellText(0, 2, "中");
        TableGridGeometry longGeometry = TableGridMetrics.Measure(longDoc, 2000, Measure, lineHeight);
        Check.True(longGeometry.ColumnWidths[0] <= TableGridMetrics.MaximumColumnWidth + 1e-6,
            "超长文本列宽被夹到最大 360");

        var merged = new TableDocument(2, 2);
        merged.SetCellText(0, 0, "很长的合并单元格文字内容");
        merged.SetCellText(1, 0, "A");
        merged.SetCellText(1, 1, "B");
        Check.True(merged.Merge(new TableRange(0, 0, 0, 1)), "准备跨两列合并格");
        TableGridGeometry mergedGeometry = TableGridMetrics.Measure(merged, 300, Measure, lineHeight);
        double needed = Measure("很长的合并单元格文字内容", false) + TableGridMetrics.Padding * 2 +
                        TableGridMetrics.LineWidth * 2;
        Check.True(mergedGeometry.ColumnWidths.Sum() >= Math.Min(needed, TableGridMetrics.MaximumColumnWidth * 2) ||
                   mergedGeometry.ColumnWidths.Sum() >= 298,
            $"合并格按跨列合计补足或铺满视口（宽 {mergedGeometry.ColumnWidths.Sum():0.#} / 需 {needed:0.#}）");
        Check.True(mergedGeometry.ColumnWidths.All(width => width <= TableGridMetrics.MaximumColumnWidth + 1e-6),
            "合并格补齐后单列仍不超最大宽度");
    }
}
