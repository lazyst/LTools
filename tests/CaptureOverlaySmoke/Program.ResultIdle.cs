using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 结果窗 / 表格页 / 原文预览的空闲稳定性与取消语义：
/// 当前层排版计划槽（无 LRU 自激）、切页取消后台、表格幂等测量与视口回退、预览合并重排与手动缩放保持。
/// 固定 730×999 图 + 67/128 行文字 + 10×4 表格 + 自动原文预览。
/// </summary>
internal static partial class Program
{
    private static void ResultIdleSection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        Type configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        PropertyInfo configPathProp = configStoreType.GetProperty("ConfigPath", Stat)!;
        MethodInfo configPathSet = configPathProp.GetSetMethod(true)!;
        Type recognitionStoreType = asm.GetType("LTools.Features.CapturePro.TextRecognitionStore")!;
        MethodInfo invalidateStore = recognitionStoreType.GetMethod("Invalidate", Stat)!;
        MethodInfo setPreview = recognitionStoreType.GetMethod("SetShowOriginalPreview", Stat)!;

        string oldConfigPath = (string)configPathProp.GetValue(null)!;
        string configRoot = Path.Combine(Path.GetTempPath(), "opencode", "result-idle-config",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });
        invalidateStore.Invoke(null, null);
        setPreview.Invoke(null, new object[] { true });

        Window? window = null;
        try
        {
            // ============ ① 67 行 + 表格 + 自动原文预览：首屏就绪后空闲稳定 ============
            (object result, BitmapSource image) = BuildResultIdleFixture(asm, 67);
            window = CreateResultIdleWindow(asm, result, image);
            window.Show();
            Pump(window);

            var canvas = Field(window, "OcrCanvas");
            var canvasType = canvas.GetType();
            object? CanvasProp(string name) =>
                canvasType.GetProperty(name, Inst)?.GetValue(canvas);
            object? WindowProp(string name) =>
                window.GetType().GetProperty(name, Inst)?.GetValue(window);

            bool WaitTextIdle(int timeoutMs)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    PumpFor(window, 10);
                    if ((bool)CanvasProp("BackfillReady")! && !(bool)CanvasProp("PlansPending")!) return true;
                }

                Pump(window);
                return (bool)CanvasProp("BackfillReady")! && !(bool)CanvasProp("PlansPending")!;
            }

            Check(WaitTextIdle(5000), "resultidle：67 行文字页后台回填与排版计划在 5 秒内就绪");
            PumpFor(window, 150);
            Pump(window);

            int slotCapacity = (int)CanvasProp("LayoutCacheCapacity")!;
            int slotCount = (int)CanvasProp("LayoutCacheCount")!;
            int jobsStarted = (int)CanvasProp("PlanJobsStarted")!;
            Check(slotCapacity == 67, $"resultidle：当前层排版槽容量 = 67 行（实际 {slotCapacity}）");
            Check(slotCount == 67, $"resultidle：67 行计划全部常驻槽位（实际 {slotCount}）");
            Check(!(bool)CanvasProp("PlansPending")!, "resultidle：首屏就绪后没有在途排版计划");
            Check(!(bool)CanvasProp("BackfillPending")!, "resultidle：首屏就绪后没有在途背景回填");
            Check(jobsStarted <= 2, $"resultidle：首屏只启动有限次排版计划任务（实际 {jobsStarted}）");

            var originalToggle = (CheckBox)Field(window, "OriginalToggle");
            var previewHost = (FrameworkElement)Field(window, "PreviewHost");
            var previewPane = Field(window, "PreviewPane");
            Check(originalToggle.IsChecked == true, "resultidle：配置打开自动原文预览");
            Check(previewHost.Visibility == Visibility.Visible, "resultidle：自动打开原文预览栏");

            object? ViewProp(string name) =>
                previewPane.GetType().GetProperty(name, Inst)?.GetValue(previewPane);
            double PreviewZoom() => (double)ViewProp("Zoom")!;
            bool PreviewFitted() => (bool)ViewProp("Fitted")!;
            int applyCount = (int)WindowProp("ApplyPreviewPlanCount")!;
            int paneSideCount = (int)WindowProp("SetPaneSideCount")!;
            int setImageCount = (int)ViewProp("SetImageCount")!;
            Check(applyCount <= 2,
                $"resultidle：自动开预览只触发有限次 ApplyPreviewPlan（实际 {applyCount}）");
            Check(paneSideCount <= 2,
                $"resultidle：自动开预览只触发有限次 SetPaneSide（实际 {paneSideCount}）");
            Check(setImageCount <= 2,
                $"resultidle：自动开预览只触发有限次 SetImage（实际 {setImageCount}）");

            // 空闲 1 秒：无新计划、无持续重绘、没有无限排版循环。
            int renderBefore = (int)CanvasProp("RenderCount")!;
            int jobsBefore = (int)CanvasProp("PlanJobsStarted")!;
            int builtBefore = (int)CanvasProp("PlansBuilt")!;
            var idleWatch = Stopwatch.StartNew();
            PumpFor(window, 1000);
            Pump(window);
            idleWatch.Stop();
            int renderDelta = (int)CanvasProp("RenderCount")! - renderBefore;
            Check((int)CanvasProp("PlanJobsStarted")! == jobsBefore,
                $"resultidle：文字页空闲 1 秒不重启排版计划任务（{jobsBefore}）");
            Check((int)CanvasProp("PlansBuilt")! == builtBefore,
                $"resultidle：文字页空闲 1 秒不再构建排版计划（{builtBefore}）");
            Check(renderDelta <= 1,
                $"resultidle：文字页空闲 {idleWatch.ElapsedMilliseconds}ms 重绘次数受限（+{renderDelta}）");

            // ============ ② 切到表格页：表格测量幂等 + 视口缩放可回落 ============
            ((RadioButton)Field(window, "TabTable")).IsChecked = true;
            Pump(window);
            PumpFor(window, 180);
            Pump(window);

            var tableCanvas = Field(window, "TableCanvas");
            var tableScroll = (ScrollViewer)Field(window, "TableScroll");
            object? TableProp(string name) =>
                tableCanvas.GetType().GetProperty(name, Inst)?.GetValue(tableCanvas);
            double[] ColumnWidths() => (double[])TableProp("ColumnWidthsForTest")!;
            double[] RowHeights() => (double[])TableProp("RowHeightsForTest")!;

            double[] columnsWide = ColumnWidths();
            double[] rowsWide = RowHeights();
            Check(columnsWide.Length == 4 && rowsWide.Length == 10,
                $"resultidle：表格 10×4 列宽 / 行高齐全（{columnsWide.Length}×{rowsWide.Length}）");
            Check(columnsWide.All(w => w >= 88 - 0.01 && w <= 360 + 0.01),
                $"resultidle：列宽都在 88..360 内（{string.Join("/", columnsWide.Select(w => w.ToString("0")))}）");
            double scrollableWide = tableScroll.ScrollableWidth;
            Check(scrollableWide <= 0.5,
                $"resultidle：4 列桌面图标表在宽视口下无横向滚动（ScrollableWidth={scrollableWide:0.##}）");

            int tableMeasure = (int)TableProp("MeasureCount")!;
            int tableRender = (int)TableProp("RenderCount")!;
            int tableTextBuilds = (int)TableProp("FormattedTextBuilds")!;
            PumpFor(window, 500);
            Pump(window);
            Check((int)TableProp("MeasureCount")! == tableMeasure,
                $"resultidle：表格稳定后 500ms 不再重复 Measure（{tableMeasure} → {(int)TableProp("MeasureCount")!}）");
            Check((int)TableProp("RenderCount")! == tableRender,
                $"resultidle：表格稳定后 500ms 无持续重绘（{tableRender} → {(int)TableProp("RenderCount")!}）");
            Check((int)TableProp("FormattedTextBuilds")! == tableTextBuilds,
                $"resultidle：表格稳定后 500ms 不再重建 FormattedText（{tableTextBuilds} → {(int)TableProp("FormattedTextBuilds")!}）");

            // 连续改窗口宽度（不中途泵消息）：视口同步应合并，放大 → 缩小列宽能回落。
            double wideSum = ColumnWidths().Sum();
            int syncBefore = (int)WindowProp("TableViewportSyncCount")!;
            window.Width = 1300;
            window.Width = 1120;
            window.Width = 1000;
            PumpFor(window, 220);
            Pump(window);
            double narrowSum = ColumnWidths().Sum();
            Check(narrowSum <= wideSum + 0.5,
                $"resultidle：窗口缩窄后表格列宽回落（{wideSum:0.#} → {narrowSum:0.#}）");
            Check((int)WindowProp("TableViewportSyncCount")! - syncBefore <= 2,
                $"resultidle：连续改宽只合并同步表格视口（+{((int)WindowProp("TableViewportSyncCount")! - syncBefore)}）");
            Check(tableScroll.ScrollableWidth <= 0.5,
                $"resultidle：缩窄后 4 列仍完整显示无横向滚动（ScrollableWidth={tableScroll.ScrollableWidth:0.##}）");

            window.Width = 1600;
            PumpFor(window, 200);
            Pump(window);
            double[] widenedColumns = ColumnWidths();
            Check(widenedColumns.Sum() > narrowSum + 1,
                $"resultidle：再放大窗口列宽能回涨（{narrowSum:0.#} → {widenedColumns.Sum():0.#}）");
            Check(widenedColumns.All(w => w <= 360 + 0.01),
                "resultidle：放大后单列仍不超过最大列宽 360");

            // ============ ③ 原文预览：重排合并 + 手动缩放保持 ============
            Pump(window);
            object? CallWindow(string name, params object?[] args) =>
                window.GetType().GetMethod(name, Inst)!.Invoke(window, args);

            double zoomBeforeManual = PreviewZoom();
            Point anchor = new(80, 80);
            previewPane.GetType().GetMethod("ZoomAt", Inst)!
                .Invoke(previewPane, new object[] { anchor, Math.Min(zoomBeforeManual * 1.6, 8d) });
            Pump(window);
            double manualZoom = PreviewZoom();
            Check(!PreviewFitted() && manualZoom > zoomBeforeManual + 0.001,
                $"resultidle：预览手动滚轮缩放生效（{zoomBeforeManual:0.00} → {manualZoom:0.00}）");

            int queuedBefore = (int)WindowProp("PreviewReplanQueuedCount")!;
            int appliedBefore = (int)WindowProp("PreviewReplanAppliedCount")!;
            CallWindow("ReplanPreview");
            CallWindow("ReplanPreview");
            CallWindow("ReplanPreview");
            Check((int)WindowProp("PreviewReplanQueuedCount")! == queuedBefore + 1,
                $"resultidle：连续 3 次 ReplanPreview 只排队 1 次（+{((int)WindowProp("PreviewReplanQueuedCount")! - queuedBefore)}）");
            Check((bool)WindowProp("PreviewReplanQueued")!, "resultidle：重排请求已入队");
            Pump(window);
            Check(!(bool)WindowProp("PreviewReplanQueued")!, "resultidle：重排执行后队列标记清掉");
            Check((int)WindowProp("PreviewReplanAppliedCount")! == appliedBefore + 1,
                $"resultidle：合并后的重排只执行 1 次（+{((int)WindowProp("PreviewReplanAppliedCount")! - appliedBefore)}）");
            Check(Math.Abs(PreviewZoom() - manualZoom) < 0.001 && !PreviewFitted(),
                $"resultidle：重排保持手动缩放状态（{manualZoom:0.00} → {PreviewZoom():0.00}）");

            // ============ ④ 关窗：释放槽位与在途工作 ============
            var keptCanvas = canvas;
            var keptCanvasType = canvasType;
            window.Close();
            PumpFor(window, 80);
            window = null;
            Check((int)keptCanvasType.GetProperty("LayoutCacheCount", Inst)!.GetValue(keptCanvas)! == 0 &&
                  (int)keptCanvasType.GetProperty("CacheEntryCount", Inst)!.GetValue(keptCanvas)! == 0 &&
                  !(bool)keptCanvasType.GetProperty("PlansPending", Inst)!.GetValue(keptCanvas)!,
                "resultidle：关窗后画布排版槽 / 回填清空且无在途计划");
        }
        finally
        {
            if (window != null)
            {
                try { window.Close(); } catch { /* 已关闭 */ }
                PumpFor(20);
            }
        }

        // ============ ⑤ 128 行：首帧后立即切表格，在途计划 / 回填在一个 UI 周期内取消 ============
        Window? bigWindow = null;
        try
        {
            (object result, BitmapSource image) = BuildResultIdleFixture(asm, 128);
            bigWindow = CreateResultIdleWindow(asm, result, image);
            bigWindow.Show();
            Pump(bigWindow); // 只让首帧渲染，后台 128 行整批计划不等待完成

            var canvas = Field(bigWindow, "OcrCanvas");
            var canvasType = canvas.GetType();
            bool Pending(string name) =>
                (bool)canvasType.GetProperty(name, Inst)!.GetValue(canvas)!;
            int Count(string name) =>
                (int)canvasType.GetProperty(name, Inst)!.GetValue(canvas)!;
            bool wasPending = Pending("PlansPending") || Pending("BackfillPending");

            ((RadioButton)Field(bigWindow, "TabTable")).IsChecked = true;
            bigWindow.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Check(!Pending("PlansPending") && !Pending("BackfillPending"),
                $"resultidle：128 行首帧后切表格页，一个 UI 周期内 PlansPending / BackfillPending 均取消" +
                $"（切前在途={wasPending}，PlanJobs={Count("PlanJobsStarted")}）");

            int jobs = Count("PlanJobsStarted");
            int renders = Count("RenderCount");
            int invalidations = Count("PlanInvalidateCount");
            // 窗口刚显示时 WPF 自身还有一份首帧合成 / 软件栅格要排掉（打开窗口不是空闲态）：
            // 按 250ms 空闲探针等它落稳（最长 6 秒）；若存在持续重绘/后台任务会一直不落稳并失败。
            // 主断言仍是上面的计划/回填取消 + 计划任务 / 重绘 / 失效计数零增量，CPU 仅兜底。
            var settleWatch = Stopwatch.StartNew();
            double settleProbeMs = double.MaxValue;
            while (settleWatch.ElapsedMilliseconds < 6000)
            {
                var settleCpu0 = Process.GetCurrentProcess().TotalProcessorTime;
                PumpFor(bigWindow, 250);
                settleProbeMs = (Process.GetCurrentProcess().TotalProcessorTime - settleCpu0).TotalMilliseconds;
                if (settleProbeMs < 25) break;
            }
            Check(settleProbeMs < 25,
                $"resultidle：切表格后首帧合成在 6 秒内落稳（最后 250ms CPU {settleProbeMs:0.0}ms）");

            var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            PumpFor(bigWindow, 1000);
            bigWindow.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var cpuAfter = Process.GetCurrentProcess().TotalProcessorTime;
            double cpuMs = (cpuAfter - cpuBefore).TotalMilliseconds;
            Check(Count("PlanJobsStarted") == jobs,
                $"resultidle：切表格后空闲 1 秒无新排版计划任务（{jobs}）");
            Check(Count("PlanInvalidateCount") == invalidations,
                $"resultidle：切表格后空闲 1 秒无排版计划完成回调（{invalidations}）");
            Check(Count("RenderCount") == renders,
                $"resultidle：切表格后空闲 1 秒文字画布无持续重绘（+{Count("RenderCount") - renders}）");
            Check(cpuMs < 50,
                $"resultidle：切表格后空闲 1 秒进程 CPU 增量 < 50ms（实测 {cpuMs:0.0}ms）");

            bigWindow.Close();
            PumpFor(bigWindow, 50);
            bigWindow = null;
        }
        finally
        {
            if (bigWindow != null)
            {
                try { bigWindow.Close(); } catch { /* 已关闭 */ }
                PumpFor(20);
            }

            configPathSet.Invoke(null, new object[] { oldConfigPath });
            invalidateStore.Invoke(null, null);
            try { Directory.Delete(configRoot, true); } catch { /* 临时配置被占用时忽略 */ }
        }
    }

    private static Window CreateResultIdleWindow(Assembly asm, object result, BitmapSource image)
    {
        Type windowType = asm.GetType("LTools.Views.CapturePro.CaptureResultWindow")!;
        return (Window)Activator.CreateInstance(windowType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, new object[] { result, image }, null)!;
    }

    private static (object Result, BitmapSource Image) BuildResultIdleFixture(Assembly asm, int lineCount)
    {
        Type lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        Type quadType = asm.GetType("LTools.Features.TextQuad")!;
        Type tableType = asm.GetType("LTools.Features.CapturePro.OcrTable")!;
        Type resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        Type dirType = asm.GetType("LTools.Features.OcrTextDirection")!;

        static void Set(object target, string name, object value) =>
            target.GetType().GetProperty(name)!.SetValue(target, value);

        MethodInfo fromRect = quadType.GetMethod("FromRect", BindingFlags.Public | BindingFlags.Static,
            null, new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!;
        object Quad(double x, double y, double w, double h) =>
            fromRect.Invoke(null, new object[] { x, y, w, h })!;
        object horizontal = Enum.Parse(dirType, "Horizontal");

        object MakeLine(string text, double x, double y, double w, double h)
        {
            object line = Activator.CreateInstance(lineType)!;
            Set(line, "Text", text);
            Set(line, "Quad", Quad(x, y, w, h));
            Set(line, "Direction", horizontal);
            return line;
        }

        const int width = 730, height = 999;
        var textLines = Array.CreateInstance(lineType, lineCount);
        var fullText = new System.Text.StringBuilder();
        double top = 12, usable = height - 24;
        double step = usable / Math.Max(1, lineCount);
        double lineHeight = Math.Clamp(step * 0.68, 4, 18);
        for (int i = 0; i < lineCount; i++)
        {
            string text = $"第 {i + 1} 行 识别结果表格负载测试文本 Row {i + 1} content sample paragraph";
            double x = 14 + (i % 3) * 3;
            double y = top + i * step;
            double w = Math.Min(width - x - 12, 696 - (i % 5) * 10);
            textLines.SetValue(MakeLine(text, x, y, w, lineHeight), i);
            if (i > 0) fullText.Append("\r\n");
            fullText.Append(text);
        }

        // 10×4 表格：每个格子一条无词框 OcrLineBox，OcrTable.Build 按坐标聚成 10 行 × 4 列。
        string[][] tableRows =
        {
            new[] { "名称", "大小", "修改日期", "类型" },
            new[] { "桌面图标-1", "13 KB", "2026-12-25", "文件夹" },
            new[] { "桌面图标-2", "26 KB", "2026-12-24", "文件夹" },
            new[] { "桌面图标-3", "39 KB", "2026-12-23", "快捷方式" },
            new[] { "桌面图标-4", "52 KB", "2026-12-22", "应用程序" },
            new[] { "桌面图标-5", "65 KB", "2026-12-21", "文档" },
            new[] { "桌面图标-6", "78 KB", "2026-12-20", "图片" },
            new[] { "桌面图标-7", "91 KB", "2026-12-19", "压缩包" },
            new[] { "桌面图标-8", "104 KB", "2026-12-18", "安装包" },
            new[] { "桌面图标-9", "117 KB", "2026-12-17", "其他" },
        };
        double[] columnX = { 16, 190, 410, 590 };
        double[] columnW = { 120, 170, 130, 120 };
        var tableLines = Array.CreateInstance(lineType, tableRows.Length * 4);
        for (int row = 0; row < tableRows.Length; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                object cell = MakeLine(tableRows[row][column], columnX[column], 24 + row * 22,
                    columnW[column], 16);
                tableLines.SetValue(cell, row * 4 + column);
            }
        }

        object table = tableType.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, new object[] { tableLines })!;
        object result = Activator.CreateInstance(resultType)!;
        Set(result, "Text", fullText.ToString());
        Set(result, "Lines", textLines);
        Set(result, "Table", table);
        Set(result, "QrText", "");
        Set(result, "QrType", "");
        Set(result, "Engine", "resultidle fixture");
        Set(result, "ElapsedMs", 1L);
        Set(result, "Error", "");

        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xF2;
            pixels[i + 1] = 0xF6;
            pixels[i + 2] = 0xFA;
            pixels[i + 3] = 0xFF;
        }

        BitmapSource image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, width * 4);
        image.Freeze();
        return (result, image);
    }
}
