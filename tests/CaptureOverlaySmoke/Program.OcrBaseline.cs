using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// P1 / P2 / P3 / P4 OCR 固定样本基线：按 <c>tests/ocr-backfill-samples/samples.json</c> 用真 WPF 渲染样本，
/// 走真识别（CaptureRecognize.Run / PP-OCRv6 小），用 OcrImageRenderer 只铺底色生成预览，
/// 量出 coverage / meanIoU / backgroundResidual / 背景污染 / 段落回填 / 颜色一致 / 渲染耗时等指标；
/// P3 另用新排版引擎（OcrTextPaint.Plan）对每行 2× 原字符数的长译文排版，
/// 统计溢出兜底（Overflowed）与排版耗时，并把长译文渲进原图出对比截图。
/// P4 的段落分组走统一版面分析 OcrLayoutAnalyzer（OcrTextTransform.SmartTexts），mergeError 按段落数核对。
/// 证据只写到 <c>%TEMP%\opencode\ocr-backfill-p4\</c>，不落仓库二进制。
/// </summary>
internal static partial class Program
{
    private const int InkThreshold = 24;
    private const int ColorTolerance = 8;

    private static void OcrBaselineSection()
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var recognizeType = asm.GetType("LTools.Features.CapturePro.CaptureRecognize")!;
        var rendererType = asm.GetType("LTools.Views.CapturePro.OcrImageRenderer")!;
        var transformType = asm.GetType("LTools.Features.CapturePro.OcrTextTransform")!;
        var paintType = asm.GetType("LTools.Views.CapturePro.OcrTextPaint")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var textLineType = asm.GetType("LTools.Features.CapturePro.OcrTextLine")!;

        MethodInfo run = recognizeType.GetMethod("Run", Stat,
            null, new[] { typeof(BitmapSource), typeof(string) }, null)!;
        MethodInfo render = rendererType.GetMethods(Stat).Single(m =>
            m.Name == "Render" && m.GetParameters().Length == 9);
        MethodInfo smartTexts = transformType.GetMethods(Stat).Single(m =>
            m.Name == "SmartTexts" && m.GetParameters().Length == 2);
        MethodInfo smartApply = transformType.GetMethods(Stat).Single(m =>
            m.Name == "Apply" && m.GetParameters().Length == 4);
        MethodInfo paintPlan = paintType.GetMethods(Stat).Single(m =>
            m.Name == "Plan" && m.GetParameters().Length == 7);

        PropertyInfo pointsProp = quadType.GetProperty("Points", Inst)!;
        PropertyInfo boundsProp = quadType.GetProperty("Bounds", Inst)!;
        PropertyInfo quadProp = textLineType.GetProperty("Quad", Inst)!;
        PropertyInfo lineBoundsProp = textLineType.GetProperty("Bounds", Inst)!;
        PropertyInfo lineTextProp = textLineType.GetProperty("Text", Inst)!;
        Type layoutPlanType = paintType.GetMethod("Plan", Stat, null, new[]
        {
            typeof(string), textLineType, typeof(bool), typeof(double), typeof(double),
            typeof(IReadOnlyList<Rect>), typeof(bool?),
        }, null)!.ReturnType;
        PropertyInfo planOverflowProp = layoutPlanType.GetProperty("Overflowed", Inst)!;

        string root = Path.Combine(Path.GetTempPath(), "opencode", "ocr-backfill-p4");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        string sampleDir = Path.Combine(root, "samples");
        string filledDir = Path.Combine(root, "filled");
        string compareDir = Path.Combine(root, "compare");
        string paragraphDir = Path.Combine(root, "paragraph");
        string longDir = Path.Combine(root, "long");
        string longCompareDir = Path.Combine(root, "longcompare");
        Directory.CreateDirectory(sampleDir);
        Directory.CreateDirectory(filledDir);
        Directory.CreateDirectory(compareDir);
        Directory.CreateDirectory(paragraphDir);
        Directory.CreateDirectory(longDir);
        Directory.CreateDirectory(longCompareDir);

        string manifest = Path.Combine(AppContext.BaseDirectory, "ocr-backfill-samples", "samples.json");
        if (!File.Exists(manifest))
            manifest = Path.Combine(AppContext.BaseDirectory, "samples.json");
        Check(File.Exists(manifest), "固定样本清单存在：" + manifest);
        if (!File.Exists(manifest)) return;

        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        BaselineManifest data = JsonSerializer.Deserialize<BaselineManifest>(
            File.ReadAllText(manifest, Encoding.UTF8), jsonOptions)!;
        Check(data.Samples.Length > 0, $"固定样本数量 = {data.Samples.Length}");

        var report = new BaselineReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Engine = "v6small",
            Command = "dotnet run --no-build -- ocrbaseline",
            Manifest = "tests/ocr-backfill-samples/samples.json",
            Threshold = InkThreshold,
            Definitions = new Dictionary<string, string>
            {
                ["coverage"] = "源图非背景（与样本底色逐通道差 > 24）的墨迹像素中，像素中心落在任一识别行 quad 内的比例。",
                ["meanIoU"] = "每个 golden 行四边形与所有识别行 quad 的 IoU 取最大，再对 golden 行求平均。",
                ["backgroundResidual"] = "用 OcrImageRenderer 只铺底色（文本传空串）生成 filled 图；原墨迹像素中与样本底色逐通道差仍 > 24 的比例。",
                ["backgroundStain"] = "原背景像素（与样本底色逐通道差 ≤ 24）在 filled 图中被改成与样本底色差 > 24 的比例（检查色块溢出 / 底图污染）。",
                ["backgroundColorError"] = "识别行估出来的 BackgroundColor 与样本底色的最大逐通道差（0 = 段落 / 行底色色块一致）。",
                ["paragraphResidual"] = "把识别层按 OcrTextTransform smart 合成段落后只铺底色；原墨迹像素中与样本底色逐通道差仍 > 24 的比例。",
                ["paragraphColorError"] = "合并段落的 BackgroundColor 与样本底色的最大逐通道差（无段落时为 0）。",
                ["renderMs"] = "OcrImageRenderer 只铺底色（文本空串、DPR 固定 1）生成 filled 图的耗时（毫秒）。",
                ["mergeError"] = "OcrTextTransform.SmartTexts（统一版面分析 OcrLayoutAnalyzer）生成的段数 − 样本 expectedParagraphs（0 = 无误差；P1 只记录）。",
                ["overflowLongLines"] = "每行换成原字符数 ×2 的 W 串，用 P3 排版引擎 OcrTextPaint.Plan（translated=true，传入图片宽高与其他行框作为相邻避让）重新排版；计划标 Overflowed=true 的行数（允许在图片边界与相邻段 / 间隙内向下扩展后仍放不下的行；0 = 长译文溢出兜底已覆盖全部样本）。",
                ["layoutMs"] = "对每行 2× 原字符数 W 长译文调用 OcrTextPaint.Plan（含 WPF 真度量与字形 / 度量缓存）的总耗时（毫秒）。",
                ["longRenderMs"] = "用 OcrImageRenderer.Render 把 2× 原字符数 W 长译文（translated=true，底图 + 回填 + 字形投影绘制）渲进原图的耗时（毫秒）。",
            },
        };

        var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var culture = CultureInfo.GetCultureInfo("zh-CN");

        foreach (BaselineSample sample in data.Samples)
        {
                Color background = ParseHex(sample.Background);
                Color textColor = ParseHex(sample.TextColor);
                BitmapSource image = RenderBaselineSample(sample, typeface, culture, background, textColor,
                    out List<GoldenLine> golden);

                string samplePath = Path.Combine(sampleDir, sample.Id + ".png");
                Save(image, samplePath);

                // 真识别（与产品结果窗 / 贴图 OCR 同一条链）
                object result = run.Invoke(null, new object?[] { image, "v6small" })!;
                string error = Prop<string>(result, "Error") ?? "";
                bool ok = (bool)Prop<object>(result, "Ok")!;
                string engine = Prop<string>(result, "Engine") ?? "";
                long elapsedMs = Convert.ToInt64(Prop<object>(result, "ElapsedMs"));
                object lines = Prop<object>(result, "Lines")!;
                object layerObj = Prop<object>(result, "TextLayer")!;

                var detected = new List<DetectedLine>();
                foreach (object line in (IEnumerable)lines)
                {
                    object quad = Prop<object>(line, "Quad")!;
                    Point[] quadPoints = (Point[])pointsProp.GetValue(quad)!;
                    Rect bounds = (Rect)boundsProp.GetValue(quad)!;
                    detected.Add(new DetectedLine
                    {
                        Text = Prop<string>(line, "Text") ?? "",
                        Quad = quadPoints,
                        Bounds = bounds,
                        Direction = Prop<object>(line, "Direction")?.ToString() ?? "Unknown",
                        Score = Convert.ToDouble(Prop<object>(line, "Score")),
                        ConfidenceKnown = (bool)Prop<object>(line, "ConfidenceKnown")!,
                    });
                }

                var layer = new List<object>();
                foreach (object item in (IEnumerable)layerObj) layer.Add(item);

                int maxLineBackgroundError = 0;
                foreach (object item in layer)
                {
                    (int R, int G, int B) color = RgbOf(item, "BackgroundColor");
                    int colorError = Math.Max(Math.Abs(color.R - background.R),
                        Math.Max(Math.Abs(color.G - background.G), Math.Abs(color.B - background.B)));
                    maxLineBackgroundError = Math.Max(maxLineBackgroundError, colorError);
                }

                // 只铺底色预览（不画字），走真实渲染器（P2 固定 DPR 1 与 P1 口径对齐）
                var emptyTexts = new string[layer.Count];
                Array.Fill(emptyTexts, "");
                var renderWatch = Stopwatch.StartNew();
                BitmapSource? filled = (BitmapSource?)render.Invoke(null,
                    new object?[] { image, layerObj, emptyTexts, true, true, null, false, 1.0, false });
                renderWatch.Stop();
                double renderMs = renderWatch.Elapsed.TotalMilliseconds;
                string filledPath = Path.Combine(filledDir, sample.Id + ".png");
                if (filled != null) Save(filled, filledPath);
                string comparePath = Path.Combine(compareDir, sample.Id + ".png");
                if (filled != null) Save(SideBySide(image, filled), comparePath);

                byte[] sourcePixels = ReadBgra(image);
                byte[] filledPixels = ReadBgra(filled ?? image);

                byte[] bg = { background.B, background.G, background.R };
                var inkPixels = new List<int>();
                int backgroundPixels = 0;
                int stainedPixels = 0;
                for (int i = 0, pixel = 0; i < sourcePixels.Length; i += 4, pixel++)
                {
                    if (MaxDiff(sourcePixels, i, bg[0], bg[1], bg[2]) > InkThreshold)
                    {
                        inkPixels.Add(pixel);
                    }
                    else
                    {
                        backgroundPixels++;
                        if (MaxDiff(filledPixels, i, bg[0], bg[1], bg[2]) > InkThreshold)
                            stainedPixels++;
                    }
                }

                int covered = 0;
                int residual = 0;
                for (int p = 0; p < inkPixels.Count; p++)
                {
                    int pixel = inkPixels[p];
                    int x = pixel % sample.Width;
                    int y = pixel / sample.Width;
                    var point = new Point(x + 0.5, y + 0.5);
                    if (detected.Any(d => PointInPolygon(d.Quad, point))) covered++;
                    int offset = pixel * 4;
                    if (MaxDiff(filledPixels, offset, bg[0], bg[1], bg[2]) > InkThreshold) residual++;
                }

                double coverage = inkPixels.Count == 0 ? 0 : covered / (double)inkPixels.Count;
                double backgroundResidual = inkPixels.Count == 0 ? 0 : residual / (double)inkPixels.Count;
                double backgroundStain = backgroundPixels == 0 ? 0 : stainedPixels / (double)backgroundPixels;

                // 段落回填：用产品同一份 OcrTextTransform smart 合并层只铺底色，检查残墨与段落色块。
                string[] layerTexts = layer.Select(l => Prop<string>(l, "Text") ?? "").ToArray();
                object smartMerged = smartApply.Invoke(null,
                    new object?[] { layerTexts, layerObj, "smart", "none" })!;
                object smartLayerObj = Prop<object>(smartMerged, "Layer")!;
                var smartLayer = ((IEnumerable)smartLayerObj).Cast<object>().ToList();
                var smartEmptyTexts = new string[smartLayer.Count];
                Array.Fill(smartEmptyTexts, "");
                BitmapSource? paragraphFilled = (BitmapSource?)render.Invoke(null,
                    new object?[] { image, smartLayerObj, smartEmptyTexts, true, true, null, false, 1.0, false });
                string paragraphPath = Path.Combine(paragraphDir, sample.Id + ".png");
                if (paragraphFilled != null) Save(paragraphFilled, paragraphPath);
                byte[] paragraphPixels = ReadBgra(paragraphFilled ?? image);
                int paragraphResidualCount = 0;
                foreach (int pixel in inkPixels)
                {
                    int offset = pixel * 4;
                    if (MaxDiff(paragraphPixels, offset, bg[0], bg[1], bg[2]) > InkThreshold)
                        paragraphResidualCount++;
                }

                double paragraphResidual = inkPixels.Count == 0
                    ? 0
                    : paragraphResidualCount / (double)inkPixels.Count;
                int paragraphColorError = 0;
                foreach (object item in smartLayer)
                {
                    (int R, int G, int B) color = RgbOf(item, "BackgroundColor");
                    int colorError = Math.Max(Math.Abs(color.R - background.R),
                        Math.Max(Math.Abs(color.G - background.G), Math.Abs(color.B - background.B)));
                    paragraphColorError = Math.Max(paragraphColorError, colorError);
                }

                var ious = new List<double>(golden.Count);
                foreach (GoldenLine gold in golden)
                    ious.Add(detected.Count == 0 ? 0 : detected.Max(d => QuadIoU(gold.Quad, d.Quad)));
                double meanIoU = ious.Count == 0 ? 0 : ious.Average();
                int matchedLines = ious.Count(v => v >= 0.5);

                // 智能合并段数
                object smart = smartTexts.Invoke(null, new object?[] { layerTexts, layerObj })!;
                int mergedParagraphs = smart is IEnumerable enumerable ? enumerable.Cast<object>().Count() : 0;

                // 长译文（2× 原字符数的 W 串）：P3 排版引擎计划 + 溢出兜底 / 排版耗时
                var longTexts = new string[layer.Count];
                var layerBounds = new Rect[layer.Count];
                for (int i = 0; i < layer.Count; i++)
                {
                    string sourceText = (string?)lineTextProp.GetValue(layer[i]) ?? "";
                    longTexts[i] = new string('W', Math.Max(1, sourceText.Length * 2));
                    layerBounds[i] = (Rect)lineBoundsProp.GetValue(layer[i])!;
                }

                int overflowLines = 0;
                var layoutWatch = Stopwatch.StartNew();
                for (int i = 0; i < layer.Count; i++)
                {
                    List<Rect>? avoid = null;
                    for (int j = 0; j < layer.Count; j++)
                    {
                        if (j == i) continue;
                        if (layerBounds[j].Width <= 0 || layerBounds[j].Height <= 0) continue;
                        avoid ??= new List<Rect>(Math.Max(0, layer.Count - 1));
                        avoid.Add(layerBounds[j]);
                    }

                    object plan = paintPlan.Invoke(null, new object?[]
                    {
                        longTexts[i], layer[i], true, (double)sample.Width, (double)sample.Height,
                        avoid, null,
                    })!;
                    if ((bool)planOverflowProp.GetValue(plan)!) overflowLines++;
                }

                layoutWatch.Stop();
                double layoutMs = layoutWatch.Elapsed.TotalMilliseconds;

                // 长译文渲进原图（translated=true）：溢出兜底 / 竖排 / 投影 / 缩字的成品对比图
                var longWatch = Stopwatch.StartNew();
                BitmapSource? longRendered = (BitmapSource?)render.Invoke(null,
                    new object?[] { image, layerObj, longTexts, true, true, null, false, 1.0, true });
                longWatch.Stop();
                double longRenderMs = longWatch.Elapsed.TotalMilliseconds;
                string longPath = Path.Combine(longDir, sample.Id + ".png");
                if (longRendered != null) Save(longRendered, longPath);
                string longComparePath = Path.Combine(longCompareDir, sample.Id + ".png");
                if (longRendered != null) Save(SideBySide(image, longRendered), longComparePath);

                var sampleReport = new BaselineSampleReport
                {
                    Id = sample.Id,
                    Category = sample.Category,
                    Width = sample.Width,
                    Height = sample.Height,
                    Ok = ok,
                    Error = error,
                    Engine = engine,
                    ElapsedMs = elapsedMs,
                    GoldenLines = golden.Count,
                    DetectedLines = detected.Count,
                    MatchedLines = matchedLines,
                    Coverage = Math.Round(coverage, 4),
                    MeanIoU = Math.Round(meanIoU, 4),
                    BackgroundResidual = Math.Round(backgroundResidual, 4),
                    BackgroundStain = Math.Round(backgroundStain, 4),
                    BackgroundColorError = maxLineBackgroundError,
                    ParagraphCount = smartLayer.Count,
                    ParagraphResidual = Math.Round(paragraphResidual, 4),
                    ParagraphColorError = paragraphColorError,
                    RenderMs = Math.Round(renderMs, 2),
                    ExpectedParagraphs = sample.ExpectedParagraphs,
                    MergedParagraphs = mergedParagraphs,
                    MergeError = mergedParagraphs - sample.ExpectedParagraphs,
                    OverflowLongLines = overflowLines,
                    LayoutMs = Math.Round(layoutMs, 2),
                    LongRenderMs = Math.Round(longRenderMs, 2),
                    SampleFile = "samples/" + sample.Id + ".png",
                    FilledFile = filled != null ? "filled/" + sample.Id + ".png" : null,
                    CompareFile = filled != null ? "compare/" + sample.Id + ".png" : null,
                    ParagraphFilledFile = paragraphFilled != null ? "paragraph/" + sample.Id + ".png" : null,
                    LongFile = longRendered != null ? "long/" + sample.Id + ".png" : null,
                    LongCompareFile = longRendered != null ? "longcompare/" + sample.Id + ".png" : null,
                    RecognizedText = string.Join("\n", detected.Select(d => d.Text)),
                    Golden = golden.Select(g => new BaselineQuadReport
                    {
                        Text = g.Text,
                        Points = Flatten(g.Quad),
                    }).ToList(),
                    Detections = detected.Select(d => new BaselineDetectionReport
                    {
                        Text = d.Text,
                        Direction = d.Direction,
                        Score = Math.Round(d.Score, 4),
                        ConfidenceKnown = d.ConfidenceKnown,
                        Points = Flatten(d.Quad),
                        Bounds = new[] { d.Bounds.X, d.Bounds.Y, d.Bounds.Width, d.Bounds.Height },
                    }).ToList(),
                };
                report.Samples.Add(sampleReport);

                Console.WriteLine($"基线 {sample.Id}：行 {detected.Count}/{golden.Count}，覆盖 {coverage:0.000}，" +
                    $"IoU {meanIoU:0.000}，残墨 {backgroundResidual:0.000}，底染 {backgroundStain:0.000}，" +
                    $"底色差 {maxLineBackgroundError}，段落残墨 {paragraphResidual:0.000} / 色差 {paragraphColorError}（{smartLayer.Count} 段），" +
                    $"合并 {mergedParagraphs}（期望 {sample.ExpectedParagraphs}），溢出 {overflowLines}，" +
                    $"排版 {layoutMs:0.0}ms，长译文渲 {longRenderMs:0.0}ms，渲底 {renderMs:0.0}ms，识别 {elapsedMs}ms");

                Check(ok && detected.Count > 0,
                    $"基线 {sample.Id}：真识别成功且有行（{detected.Count} 行，{engine}，{error}）");
                Check(inkPixels.Count > 0, $"基线 {sample.Id}：源图有墨迹像素（{inkPixels.Count}）");
                Check(coverage > 0.5, $"基线 {sample.Id}：墨迹覆盖率 > 0.5（{coverage:0.000}）");
                Check(meanIoU > 0.3, $"基线 {sample.Id}：平均行 IoU > 0.3（{meanIoU:0.000}）");
                Check(backgroundResidual <= 0.005,
                    $"基线 {sample.Id}：背景回填后残墨 ≤ 0.005（{backgroundResidual:0.0000}）");
                Check(backgroundStain <= 0.005,
                    $"基线 {sample.Id}：回填不污染原背景（底染 {backgroundStain:0.0000}）");
                Check(maxLineBackgroundError <= ColorTolerance,
                    $"基线 {sample.Id}：行底色与样本底色一致（差 {maxLineBackgroundError} ≤ {ColorTolerance}）");
                Check(paragraphResidual <= 0.005,
                    $"基线 {sample.Id}：段落回填残墨 ≤ 0.005（{paragraphResidual:0.0000}）");
                Check(paragraphColorError <= ColorTolerance,
                    $"基线 {sample.Id}：段落色块与样本底色一致（差 {paragraphColorError} ≤ {ColorTolerance}）");
                Check(File.Exists(samplePath) && filled != null && File.Exists(filledPath) &&
                      File.Exists(comparePath) && paragraphFilled != null && File.Exists(paragraphPath)
                      && longRendered != null && File.Exists(longPath) && File.Exists(longComparePath),
                    $"基线 {sample.Id}：样本 / 填底 / 对比 / 段落预览 / 长译文对比已写出");
            }
        report.Summary = new BaselineSummary
        {
            Samples = report.Samples.Count,
            OkSamples = report.Samples.Count(s => s.Ok),
            TotalGoldenLines = report.Samples.Sum(s => s.GoldenLines),
            TotalDetectedLines = report.Samples.Sum(s => s.DetectedLines),
            TotalMatchedLines = report.Samples.Sum(s => s.MatchedLines),
            MeanCoverage = Math.Round(report.Samples.Average(s => s.Coverage), 4),
            MeanIoU = Math.Round(report.Samples.Average(s => s.MeanIoU), 4),
            MeanBackgroundResidual = Math.Round(report.Samples.Average(s => s.BackgroundResidual), 4),
            MeanBackgroundStain = Math.Round(report.Samples.Average(s => s.BackgroundStain), 4),
            MaxBackgroundColorError = report.Samples.Count == 0 ? 0 : report.Samples.Max(s => s.BackgroundColorError),
            MeanParagraphResidual = Math.Round(report.Samples.Average(s => s.ParagraphResidual), 4),
            MaxParagraphColorError = report.Samples.Count == 0 ? 0 : report.Samples.Max(s => s.ParagraphColorError),
            TotalRenderMs = Math.Round(report.Samples.Sum(s => s.RenderMs), 2),
            TotalLayoutMs = Math.Round(report.Samples.Sum(s => s.LayoutMs), 2),
            TotalLongRenderMs = Math.Round(report.Samples.Sum(s => s.LongRenderMs), 2),
            MergeErrors = report.Samples.Sum(s => Math.Abs(s.MergeError)),
            TotalOverflowLongLines = report.Samples.Sum(s => s.OverflowLongLines),
            TotalElapsedMs = report.Samples.Sum(s => s.ElapsedMs),
        };

        string baselineJson = Path.Combine(root, "baseline.json");
        File.WriteAllText(baselineJson, JsonSerializer.Serialize(report, jsonOptions), Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "baseline.md"), BuildBaselineMarkdown(report), Encoding.UTF8);
        Console.WriteLine($"证据目录：{root}");
        Console.WriteLine($"基线汇总：样本 {report.Summary.Samples}，行 {report.Summary.TotalDetectedLines}/" +
            $"{report.Summary.TotalGoldenLines}，匹配 {report.Summary.TotalMatchedLines}，" +
            $"平均覆盖 {report.Summary.MeanCoverage:0.000}，平均 IoU {report.Summary.MeanIoU:0.000}，" +
            $"平均残墨 {report.Summary.MeanBackgroundResidual:0.000}，平均底染 {report.Summary.MeanBackgroundStain:0.000}，" +
            $"行底色最大差 {report.Summary.MaxBackgroundColorError}，段落平均残墨 {report.Summary.MeanParagraphResidual:0.000} / " +
            $"色差最大 {report.Summary.MaxParagraphColorError}，渲底合计 {report.Summary.TotalRenderMs:0.0} ms，" +
            $"长译文排版合计 {report.Summary.TotalLayoutMs:0.0} ms，长译文渲染合计 {report.Summary.TotalLongRenderMs:0.0} ms，" +
            $"合并误差绝对值合计 {report.Summary.MergeErrors}，长译文溢出 {report.Summary.TotalOverflowLongLines}");
    }

    private static BitmapSource RenderBaselineSample(BaselineSample sample, Typeface typeface,
        CultureInfo culture, Color background, Color textColor, out List<GoldenLine> golden)
    {
        golden = new List<GoldenLine>(sample.Lines.Length);
        var brush = new SolidColorBrush(textColor);
        brush.Freeze();
        var bgBrush = new SolidColorBrush(background);
        bgBrush.Freeze();

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, sample.Width, sample.Height));
            foreach (BaselineLine line in sample.Lines)
            {
                Point[] quote;
                if (sample.Vertical)
                {
                    double maxWidth = 0;
                    double maxHeight = 0;
                    double step = Math.Max(1, sample.FontSize * 1.1);
                    var chars = new List<FormattedText>(line.Text.Length);
                    foreach (char ch in line.Text)
                    {
                        var ft = new FormattedText(ch.ToString(), culture, FlowDirection.LeftToRight,
                            typeface, sample.FontSize, brush, 1.0);
                        chars.Add(ft);
                        maxWidth = Math.Max(maxWidth, ft.WidthIncludingTrailingWhitespace);
                        maxHeight = Math.Max(maxHeight, ft.Height);
                    }
                    double width = Math.Max(1, maxWidth);
                    double height = Math.Max(1, (Math.Max(1, chars.Count) - 1) * step + maxHeight);
                    quote = RectQuad(line.X, line.Y, width, height, line.Angle);
                    if (line.Angle != 0) dc.PushTransform(new RotateTransform(line.Angle, line.X, line.Y));
                    for (int i = 0; i < chars.Count; i++)
                        dc.DrawText(chars[i], new Point(line.X, line.Y + i * step));
                    if (line.Angle != 0) dc.Pop();
                }
                else
                {
                    var ft = new FormattedText(line.Text, culture, FlowDirection.LeftToRight,
                        typeface, sample.FontSize, brush, 1.0);
                    double width = Math.Max(1, ft.WidthIncludingTrailingWhitespace);
                    double height = Math.Max(1, ft.Height);
                    quote = RectQuad(line.X, line.Y, width, height, line.Angle);
                    if (line.Angle != 0) dc.PushTransform(new RotateTransform(line.Angle, line.X, line.Y));
                    dc.DrawText(ft, new Point(line.X, line.Y));
                    if (line.Angle != 0) dc.Pop();
                }

                foreach (Point p in quote)
                {
                    if (p.X < -0.01 || p.Y < -0.01 || p.X > sample.Width + 0.01 || p.Y > sample.Height + 0.01)
                        throw new InvalidOperationException(
                            $"样本 {sample.Id} 的文本「{line.Text}」超出画布：({p.X:0.#},{p.Y:0.#}) / {sample.Width}×{sample.Height}");
                }

                golden.Add(new GoldenLine(line.Text, quote));
            }
        }

        var bitmap = new RenderTargetBitmap(sample.Width, sample.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Point[] RectQuad(double x, double y, double w, double h, double angle)
    {
        Point[] points =
        {
            new(x, y),
            new(x + w, y),
            new(x + w, y + h),
            new(x, y + h),
        };
        if (Math.Abs(angle) < 1e-9) return points;
        double radians = angle * Math.PI / 180.0;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        return points.Select(p =>
        {
            double dx = p.X - x, dy = p.Y - y;
            return new Point(x + dx * cos - dy * sin, y + dx * sin + dy * cos);
        }).ToArray();
    }

    private static BitmapSource SideBySide(BitmapSource left, BitmapSource right)
    {
        int width = left.PixelWidth, height = left.PixelHeight;
        byte[] a = ReadBgra(left);
        byte[] b = ReadBgra(right);
        int leftStride = width * 4, outStride = leftStride * 2;
        var pixels = new byte[outStride * height];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(a, y * leftStride, pixels, y * outStride, leftStride);
            Buffer.BlockCopy(b, y * leftStride, pixels, y * outStride + leftStride, leftStride);
        }

        BitmapSource bitmap = BitmapSource.Create(width * 2, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, outStride);
        bitmap.Freeze();
        return bitmap;
    }

    private static (int R, int G, int B) RgbOf(object target, string property)
    {
        object? value = target.GetType().GetProperty(property,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(target);
        if (value == null) return (255, 255, 255);
        Type type = value.GetType();
        return ((byte)type.GetProperty("R")!.GetValue(value)!,
            (byte)type.GetProperty("G")!.GetValue(value)!,
            (byte)type.GetProperty("B")!.GetValue(value)!);
    }

    private static byte[] ReadBgra(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static int MaxDiff(byte[] pixels, int offset, byte b, byte g, byte r) =>
        Math.Max(Math.Abs(pixels[offset] - b),
            Math.Max(Math.Abs(pixels[offset + 1] - g), Math.Abs(pixels[offset + 2] - r)));

    private static bool PointInPolygon(Point[] polygon, Point point)
    {
        if (polygon.Length < 3) return false;
        bool inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            Point a = polygon[j], b = polygon[i];
            if ((b.Y > point.Y) != (a.Y > point.Y) &&
                point.X < (a.X - b.X) * (point.Y - b.Y) / (a.Y - b.Y) + b.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double QuadIoU(Point[] a, Point[] b)
    {
        double areaA = PolygonArea(a);
        double areaB = PolygonArea(b);
        if (areaA <= 1e-9 || areaB <= 1e-9) return 0;
        double intersection = PolygonArea(ClipConvex(a, b));
        if (intersection <= 1e-9) return 0;
        return intersection / (areaA + areaB - intersection);
    }

    private static double PolygonArea(Point[]? polygon)
    {
        if (polygon == null || polygon.Length < 3) return 0;
        double twice = 0;
        for (int i = 0; i < polygon.Length; i++)
        {
            Point a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            twice += a.X * b.Y - b.X * a.Y;
        }

        return Math.Abs(twice) / 2;
    }

    private static Point[] ClipConvex(Point[] subject, Point[] clip)
    {
        Point[] clipPolygon = EnsurePositiveArea(clip);
        Point[] output = EnsurePositiveArea(subject);
        for (int i = 0; i < clipPolygon.Length && output.Length > 0; i++)
        {
            Point a = clipPolygon[i], b = clipPolygon[(i + 1) % clipPolygon.Length];
            var input = output;
            var next = new List<Point>(input.Length + 2);
            Point s = input[^1];
            bool sInside = Cross(b.X - a.X, b.Y - a.Y, s.X - a.X, s.Y - a.Y) >= -1e-7;
            foreach (Point e in input)
            {
                bool eInside = Cross(b.X - a.X, b.Y - a.Y, e.X - a.X, e.Y - a.Y) >= -1e-7;
                if (eInside)
                {
                    if (!sInside) next.Add(LineIntersection(s, e, a, b));
                    next.Add(e);
                }
                else if (sInside)
                {
                    next.Add(LineIntersection(s, e, a, b));
                }

                s = e;
                sInside = eInside;
            }

            output = next.ToArray();
        }

        return output;
    }

    private static Point[] EnsurePositiveArea(Point[] polygon)
    {
        double twice = 0;
        for (int i = 0; i < polygon.Length; i++)
        {
            Point a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            twice += a.X * b.Y - b.X * a.Y;
        }

        if (twice >= 0) return polygon;
        Point[] reversed = (Point[])polygon.Clone();
        Array.Reverse(reversed);
        return reversed;
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private static Point LineIntersection(Point p1, Point p2, Point a, Point b)
    {
        double baX = b.X - a.X, baY = b.Y - a.Y;
        double denom = Cross(baX, baY, p2.X - p1.X, p2.Y - p1.Y);
        if (Math.Abs(denom) < 1e-12) return p2;
        double t = -Cross(baX, baY, p1.X - a.X, p1.Y - a.Y) / denom;
        t = Math.Clamp(t, 0, 1);
        return new Point(p1.X + (p2.X - p1.X) * t, p1.Y + (p2.Y - p1.Y) * t);
    }

    private static double[] Flatten(Point[] points)
    {
        var result = new double[points.Length * 2];
        for (int i = 0; i < points.Length; i++)
        {
            result[i * 2] = Math.Round(points[i].X, 2);
            result[i * 2 + 1] = Math.Round(points[i].Y, 2);
        }

        return result;
    }

    private static Color ParseHex(string value)
    {
        string hex = value.Trim().TrimStart('#');
        if (hex.Length != 6) throw new FormatException("颜色必须是 #RRGGBB：" + value);
        return Color.FromRgb(Convert.ToByte(hex.Substring(0, 2), 16),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16));
    }

    private static T? Prop<T>(object target, string name)
    {
        PropertyInfo? property = target.GetType().GetProperty(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property == null) return default;
        object? value = property.GetValue(target);
        return value is T typed ? typed : default;
    }

    private static string BuildBaselineMarkdown(BaselineReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# P4 OCR 版面分析与分组固定样本基线");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间：{report.GeneratedAt}");
        sb.AppendLine($"- 引擎：{report.Engine}（{report.Command}）");
        sb.AppendLine($"- 样本清单：{report.Manifest}；墨迹阈值：>{report.Threshold}");
        sb.AppendLine();
        sb.AppendLine("| 样本 | 类别 | 行（识别/golden/匹配） | coverage | meanIoU | backgroundResidual | backgroundStain | 底色差 | 段落数 | 段落残墨 | 段落色差 | 段落（合并/期望） | mergeError | overflowLongLines | 排版 ms | 长译文渲 ms | 渲底 ms | 识别 ms |");
        sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (BaselineSampleReport s in report.Samples)
        {
            sb.AppendLine($"| {s.Id} | {s.Category} | {s.DetectedLines}/{s.GoldenLines}/{s.MatchedLines} | " +
                $"{s.Coverage:0.0000} | {s.MeanIoU:0.0000} | {s.BackgroundResidual:0.0000} | " +
                $"{s.BackgroundStain:0.0000} | {s.BackgroundColorError} | {s.ParagraphCount} | " +
                $"{s.ParagraphResidual:0.0000} | {s.ParagraphColorError} | " +
                $"{s.MergedParagraphs}/{s.ExpectedParagraphs} | {s.MergeError} | {s.OverflowLongLines} | " +
                $"{s.LayoutMs:0.0} | {s.LongRenderMs:0.0} | {s.RenderMs:0.0} | {s.ElapsedMs} |");
        }

        BaselineSummary sum = report.Summary;
        sb.AppendLine();
        sb.AppendLine($"汇总：样本 {sum.Samples}（成功 {sum.OkSamples}）；行 {sum.TotalDetectedLines}/{sum.TotalGoldenLines}（IoU≥0.5 匹配 {sum.TotalMatchedLines}）；" +
            $"平均 coverage {sum.MeanCoverage:0.0000}；平均 meanIoU {sum.MeanIoU:0.0000}；" +
            $"平均 backgroundResidual {sum.MeanBackgroundResidual:0.0000}；平均 backgroundStain {sum.MeanBackgroundStain:0.0000}；" +
            $"底色最大差 {sum.MaxBackgroundColorError}；平均段落残墨 {sum.MeanParagraphResidual:0.0000}；段落色差最大 {sum.MaxParagraphColorError}；" +
            $"段落合并误差绝对值合计 {sum.MergeErrors}；overflowLongLines 合计 {sum.TotalOverflowLongLines}；" +
            $"长译文排版耗时合计 {sum.TotalLayoutMs:0.0} ms；长译文渲染耗时合计 {sum.TotalLongRenderMs:0.0} ms；" +
            $"渲底耗时合计 {sum.TotalRenderMs:0.0} ms；识别耗时合计 {sum.TotalElapsedMs} ms。");
        sb.AppendLine();
        sb.AppendLine("口径：");
        foreach (KeyValuePair<string, string> pair in report.Definitions)
            sb.AppendLine($"- `{pair.Key}`：{pair.Value}");
        return sb.ToString();
    }

    private sealed class BaselineManifest
    {
        [JsonPropertyName("samples")]
        public BaselineSample[] Samples { get; set; } = Array.Empty<BaselineSample>();
    }

    private sealed class BaselineSample
    {
        public string Id { get; set; } = "";
        public string Category { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public string Background { get; set; } = "#FFFFFF";
        public string TextColor { get; set; } = "#111111";
        public double FontSize { get; set; } = 32;
        public bool Vertical { get; set; }
        public BaselineLine[] Lines { get; set; } = Array.Empty<BaselineLine>();
        public int ExpectedParagraphs { get; set; } = 1;
    }

    private sealed class BaselineLine
    {
        public string Text { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Angle { get; set; }
    }

    private sealed record GoldenLine(string Text, Point[] Quad);

    private sealed class DetectedLine
    {
        public string Text { get; init; } = "";
        public Point[] Quad { get; init; } = Array.Empty<Point>();
        public Rect Bounds { get; init; }
        public string Direction { get; init; } = "Unknown";
        public double Score { get; init; }
        public bool ConfidenceKnown { get; init; }
    }

    private sealed class BaselineReport
    {
        public string GeneratedAt { get; set; } = "";
        public string Engine { get; set; } = "";
        public string Command { get; set; } = "";
        public string Manifest { get; set; } = "";
        public int Threshold { get; set; }
        public Dictionary<string, string> Definitions { get; set; } = new();
        public List<BaselineSampleReport> Samples { get; set; } = new();
        public BaselineSummary Summary { get; set; } = new();
    }

    private sealed class BaselineSampleReport
    {
        public string Id { get; set; } = "";
        public string Category { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public string Engine { get; set; } = "";
        public long ElapsedMs { get; set; }
        public int GoldenLines { get; set; }
        public int DetectedLines { get; set; }
        public int MatchedLines { get; set; }
        public double Coverage { get; set; }
        public double MeanIoU { get; set; }
        public double BackgroundResidual { get; set; }
        public double BackgroundStain { get; set; }
        public int BackgroundColorError { get; set; }
        public int ParagraphCount { get; set; }
        public double ParagraphResidual { get; set; }
        public int ParagraphColorError { get; set; }
        public double RenderMs { get; set; }
        public double LayoutMs { get; set; }
        public double LongRenderMs { get; set; }
        public int ExpectedParagraphs { get; set; }
        public int MergedParagraphs { get; set; }
        public int MergeError { get; set; }
        public int OverflowLongLines { get; set; }
        public string SampleFile { get; set; } = "";
        public string? FilledFile { get; set; }
        public string? CompareFile { get; set; }
        public string? ParagraphFilledFile { get; set; }
        public string? LongFile { get; set; }
        public string? LongCompareFile { get; set; }
        public string RecognizedText { get; set; } = "";
        public List<BaselineQuadReport> Golden { get; set; } = new();
        public List<BaselineDetectionReport> Detections { get; set; } = new();
    }

    private sealed class BaselineQuadReport
    {
        public string Text { get; set; } = "";
        public double[] Points { get; set; } = Array.Empty<double>();
    }

    private sealed class BaselineDetectionReport
    {
        public string Text { get; set; } = "";
        public string Direction { get; set; } = "";
        public double Score { get; set; }
        public bool ConfidenceKnown { get; set; }
        public double[] Points { get; set; } = Array.Empty<double>();
        public double[] Bounds { get; set; } = Array.Empty<double>();
    }

    private sealed class BaselineSummary
    {
        public int Samples { get; set; }
        public int OkSamples { get; set; }
        public int TotalGoldenLines { get; set; }
        public int TotalDetectedLines { get; set; }
        public int TotalMatchedLines { get; set; }
        public double MeanCoverage { get; set; }
        public double MeanIoU { get; set; }
        public double MeanBackgroundResidual { get; set; }
        public double MeanBackgroundStain { get; set; }
        public int MaxBackgroundColorError { get; set; }
        public double MeanParagraphResidual { get; set; }
        public int MaxParagraphColorError { get; set; }
        public double TotalRenderMs { get; set; }
        public double TotalLayoutMs { get; set; }
        public double TotalLongRenderMs { get; set; }
        public int MergeErrors { get; set; }
        public int TotalOverflowLongLines { get; set; }
        public long TotalElapsedMs { get; set; }
    }
}
