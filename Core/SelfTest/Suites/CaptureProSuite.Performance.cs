using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// P7 缓存上限 / LRU 淘汰 / 50 图切换不增长 / 长任务取消令牌（纯逻辑与轻量 WPF 对象，不开窗口）。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void PerformanceCacheCases()
    {
        OcrLruCacheEvictionCases();
        TranslationCacheLimitCases();
        OcrTextPaintCacheLimitCases();
        CanvasCacheReleaseCases();
        CancellationCases();
    }

    private static void OcrLruCacheEvictionCases()
    {
        var cache = new OcrLruCache<string, int>(3);
        Check.Equal(3, cache.Capacity, "LRU 容量 = 3");
        cache.GetOrAdd("a", _ => 1);
        cache.GetOrAdd("b", _ => 2);
        cache.GetOrAdd("c", _ => 3);
        Check.Equal(3, cache.Count, "LRU 写满 3 条");
        Check.True(cache.TryGet("a", out int a) && a == 1, "LRU 命中 a");
        cache.GetOrAdd("d", _ => 4);
        Check.Equal(3, cache.Count, "LRU 超容量后仍 3 条");
        Check.False(cache.TryGet("b", out _), "LRU 淘汰最久未用的 b");
        Check.True(cache.TryGet("a", out _) && cache.TryGet("c", out _) && cache.TryGet("d", out _),
            "LRU 保留刚访问的 a 与最新的 c/d");
        cache.Clear();
        Check.Equal(0, cache.Count, "LRU Clear 清空");
        Check.Equal(0, cache.Hits, "LRU Clear 清零命中计数");
    }

    private static void TranslationCacheLimitCases()
    {
        var cache = new TranslationCache();
        Check.Equal(512, TranslationCache.Capacity, "翻译缓存容量上限 = 512");
        Check.Equal(512, cache.MaxEntries, "翻译缓存实例容量 = 512");
        for (int i = 0; i < TranslationCache.Capacity + 16; i++)
            cache.Put("key-" + i, "value-" + i);
        Check.Equal(512, cache.Count, "翻译缓存写 528 条后仍不超过 512");
        Check.False(cache.TryGet("key-0", out _), "翻译缓存最旧的 key-0 被淘汰");
        Check.True(cache.TryGet("key-527", out string latest) && latest == "value-527",
            "翻译缓存保留最新条目");
        cache.Clear();
        Check.Equal(0, cache.Count, "翻译缓存 Clear 清空");
    }

    private static void OcrTextPaintCacheLimitCases()
    {
        OcrTextPaint.ClearCaches();
        Check.Equal(256, OcrTextPaint.GlyphCacheCapacity, "字形几何缓存上限 256");
        Check.Equal(384, OcrTextPaint.ProjectedCacheCapacity, "投影几何缓存上限 384");
        Check.Equal(512, OcrTextPaint.MeasurerCacheCapacity, "度量缓存上限 512");
        Check.Equal(256, OcrTextPaint.BrushCacheCapacity, "画刷缓存上限 256");

        for (int i = 0; i < OcrTextPaint.BrushCacheCapacity + 80; i++)
        {
            Rgb color = new((byte)(i * 7 % 256), (byte)(i * 13 % 256), (byte)(i * 29 % 256));
            _ = OcrTextPaint.Brush(color);
        }

        Check.Equal(OcrTextPaint.BrushCacheCapacity, OcrTextPaint.BrushCacheCount,
            "画刷写 336 色后封顶 256（LRU）");

        // 模拟切 100 张图：每张图 8 行独有文本 / 颜色，缓存填满后计数只受容量约束、不随图片数增长。
        const int linesPerImage = 8;
        var countsAt50 = new int[4];
        for (int image = 0; image < 100; image++)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                for (int row = 0; row < linesPerImage; row++)
                {
                    string content = $"图{image} 第{row}行长文本 Example paragraph {image}-{row}";
                    var line = new OcrTextLine
                    {
                        Index = row,
                        Text = content,
                        Quad = TextQuad.FromRect(0, row * 24, 300, 22),
                        Direction = OcrTextDirection.Horizontal,
                        TextColor = new Rgb((byte)((image * 5 + row * 17) % 256), (byte)(30 + row * 9),
                            (byte)(200 - image % 120)),
                        BackgroundColor = Rgb.White,
                    };
                    OcrLayoutPlan plan = OcrTextPaint.Plan(content, line, translated: false,
                        imageWidth: 320, imageHeight: 240);
                    OcrTextPaint.Paint(dc, plan);
                    OcrTextPaint.Paint(dc, plan);
                }
            }

            if (image == 49)
            {
                countsAt50[0] = OcrTextPaint.GlyphCacheCount;
                countsAt50[1] = OcrTextPaint.ProjectedCacheCount;
                countsAt50[2] = OcrTextPaint.BrushCacheCount;
                countsAt50[3] = OcrTextPaint.MeasurerCacheCount;
            }
        }

        int[] countsAt100 =
        {
            OcrTextPaint.GlyphCacheCount, OcrTextPaint.ProjectedCacheCount,
            OcrTextPaint.BrushCacheCount, OcrTextPaint.MeasurerCacheCount,
        };
        Check.Equal(OcrTextPaint.GlyphCacheCapacity, countsAt50[0],
            $"50 张图后字形缓存封顶 {OcrTextPaint.GlyphCacheCapacity}");
        Check.Equal(OcrTextPaint.ProjectedCacheCapacity, countsAt50[1],
            $"50 张图后投影缓存封顶 {OcrTextPaint.ProjectedCacheCapacity}");
        Check.Equal(OcrTextPaint.BrushCacheCapacity, countsAt50[2],
            $"50 张图后画刷缓存封顶 {OcrTextPaint.BrushCacheCapacity}");
        Check.Equal(OcrTextPaint.MeasurerCacheCapacity, countsAt50[3],
            $"50 张图后度量缓存封顶 {OcrTextPaint.MeasurerCacheCapacity}");
        Check.True(countsAt100.SequenceEqual(countsAt50),
            $"切到 100 张图后缓存计数与 50 张时相同（{string.Join("/", countsAt100)}）");
        OcrTextPaint.ClearCaches();
        Check.Equal(0, OcrTextPaint.GeometryCacheCount, "ClearCaches 清几何缓存");
        Check.Equal(0, OcrTextPaint.BrushCacheCount, "ClearCaches 清画刷缓存");
        Check.Equal(0, OcrTextPaint.MeasurerCacheCount, "ClearCaches 清度量缓存");
    }

    private static void CanvasCacheReleaseCases()
    {
        // P2 回填单槽缓存：换键即覆盖，不累积。
        var backfill = new OcrBackfillCache();
        Check.Equal(1, OcrBackfillCache.Capacity, "回填缓存容量 = 1（单槽）");
        var line = new OcrTextLine
        {
            Index = 0,
            Text = "cache",
            Quad = TextQuad.FromRect(0, 0, 80, 24),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        OcrBackfillCacheKey key1 = OcrBackfillCacheKey.Create(null, new[] { line }, 100, 40,
            false, true, "background_fill", 1.0, Colors.White);
        OcrBackfillCacheKey key2 = OcrBackfillCacheKey.Create(null, new[] { line }, 120, 40,
            false, true, "background_fill", 1.0, Colors.White);
        BitmapSource? tiny = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
            new byte[16], 8);
        backfill.Store(key1, tiny);
        Check.Equal(1, backfill.Count, "回填缓存存 1 条");
        Check.True(backfill.Get(key1) != null, "回填缓存命中同键");
        backfill.Store(key2, tiny);
        Check.Equal(1, backfill.Count, "回填缓存换键仍是 1 条");
        Check.True(backfill.Get(key1) == null, "回填缓存换键后旧键失效");
        backfill.Clear();
        Check.Equal(0, backfill.Count, "回填缓存 Clear 清空");

        // 画布：50 次换图（Attach）后排版 / 回填缓存都归零；ReleaseCaches 释放模型与引用。
        var canvas = new CaptureOcrCanvas();
        for (int image = 0; image < 50; image++)
        {
            var model = new OcrTextEditModel();
            model.Load(new[] { "第" + image + "张图" });
            var layer = new[]
            {
                new OcrTextLine
                {
                    Index = 0,
                    Text = "第" + image + "张图",
                    Quad = TextQuad.FromRect(0, 0, 120, 24),
                    Direction = OcrTextDirection.Horizontal,
                    TextColor = Rgb.Black,
                    BackgroundColor = Rgb.White,
                },
            };
            canvas.Attach(model, layer, 160, 60);
            if (canvas.LayoutCacheCount != 0 || canvas.BackfillCacheCount != 0 ||
                canvas.CacheEntryCount != 0 || canvas.BackfillPending)
            {
                Check.False(true, $"第 {image} 张图 Attach 后画布缓存应清空");
                break;
            }
        }

        Check.Equal(0, canvas.LayoutCacheCount, "50 张图切换后排版计划计数 = 0");
        Check.Equal(0, canvas.BackfillCacheCount, "50 张图切换后回填缓存计数 = 0");
        Check.Equal(0, canvas.CacheEntryCount, "50 张图切换后画布缓存总计数 = 0");
        Check.Equal(1, canvas.LayoutSlotCount, "Attach 新图后槽位数 = 新层行数（1）");
        Check.Equal(1, canvas.LayoutCacheCapacity, "槽位随当前层重建，不沿用旧层容量");
        Check.Equal(0, canvas.LayoutCacheCount, "新层槽位内无旧层已算计划残留");

        // 当前层排版计划槽容量 = 当前层行数（不再固定 64、不参与 LRU 淘汰）。
        var finalModel = new OcrTextEditModel();
        finalModel.Load(new[] { "第一行", "第二行" });
        var finalLayer = new[]
        {
            new OcrTextLine
            {
                Index = 0,
                Text = "第一行",
                Quad = TextQuad.FromRect(0, 0, 160, 24),
                Direction = OcrTextDirection.Horizontal,
                TextColor = Rgb.Black,
                BackgroundColor = Rgb.White,
            },
            new OcrTextLine
            {
                Index = 1,
                Text = "第二行",
                Quad = TextQuad.FromRect(0, 28, 160, 24),
                Direction = OcrTextDirection.Horizontal,
                TextColor = Rgb.Black,
                BackgroundColor = Rgb.White,
            },
        };
        canvas.Attach(finalModel, finalLayer, 200, 80);
        Check.Equal(2, canvas.LayoutCacheCapacity, "当前层排版槽容量 = 当前层行数（2）");
        Check.Equal(0, canvas.BuildPlansForTest(), "两行小批同步补完计划（missing = 0）");
        Check.Equal(2, canvas.LayoutCacheCount, "两行计划常驻槽位");
        Check.False(canvas.PlansPending, "小批同步补完无在途计划任务");

        canvas.ReleaseCaches();
        Check.Equal(0, canvas.LayoutCacheCount, "ReleaseCaches 后排版计划 = 0");
        Check.Equal(0, canvas.BackfillCacheCount, "ReleaseCaches 后回填缓存 = 0");
        Check.False(canvas.BackfillPending, "ReleaseCaches 后没有在途回填");
        Check.False(canvas.PlansPending, "ReleaseCaches 后没有在途计划");
        Check.Equal(0, canvas.LayoutCacheCapacity, "ReleaseCaches 后排版槽容量归零");
    }

    private static void CancellationCases()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CancellationToken token = cts.Token;

        BitmapSource image = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null,
            new byte[8 * 8 * 4], 8 * 4);
        bool toBitmapCancelled = false;
        try { using var _ = CaptureRecognize.ToBitmap(image, token); }
        catch (OperationCanceledException) { toBitmapCancelled = true; }
        Check.True(toBitmapCancelled, "ToBitmap 预先取消会立刻抛 OperationCanceledException");

        bool runCancelled = false;
        try
        {
            _ = CaptureRecognize.RunCore(image, null, _ => new System.Drawing.Bitmap(8, 8),
                (_, _) => Array.Empty<OcrLineBox>(),
                (_, _) => Array.Empty<OcrTextLine>(),
                _ => ("", ""), token);
        }
        catch (OperationCanceledException) { runCancelled = true; }
        Check.True(runCancelled, "CaptureRecognize.RunCore 预先取消会抛 OperationCanceledException");

        bool decodeCancelled = false;
        using (var mid = new CancellationTokenSource())
        {
            try
            {
                _ = CaptureRecognize.RunCore(image, null, _ =>
                    {
                        mid.Cancel();
                        return new System.Drawing.Bitmap(8, 8);
                    },
                    (_, _) => Array.Empty<OcrLineBox>(),
                    (_, _) => Array.Empty<OcrTextLine>(),
                    _ => ("", ""), mid.Token);
            }
            catch (OperationCanceledException) { decodeCancelled = true; }
        }

        Check.True(decodeCancelled, "解码返回后取消令牌生效，不再进入 OCR / 估色");

        var layer = new[]
        {
            new OcrLineBox
            {
                Text = "取消",
                Quad = TextQuad.FromRect(0, 0, 80, 24),
                Direction = OcrTextDirection.Horizontal,
            },
        };
        var bitmap = new System.Drawing.Bitmap(100, 40);
        try
        {
            OcrImage pixels = OcrImage.From(bitmap);
            bool buildCancelled = false;
            try { _ = OcrTextLayer.Build(layer, pixels, token); }
            catch (OperationCanceledException) { buildCancelled = true; }
            Check.True(buildCancelled, "OcrTextLayer.Build 预先取消会抛 OperationCanceledException");

            bool backgroundCancelled = false;
            try { _ = OcrPalette.EstimateBackground(pixels, layer[0].Quad, Array.Empty<TextQuad>(), token); }
            catch (OperationCanceledException) { backgroundCancelled = true; }
            Check.True(backgroundCancelled, "OcrPalette.EstimateBackground 预先取消会抛 OperationCanceledException");

            bool textCancelled = false;
            try
            {
                _ = OcrPalette.EstimateTextColor(pixels, layer[0].Quad, Rgb.White,
                    Array.Empty<TextQuad>(), token);
            }
            catch (OperationCanceledException) { textCancelled = true; }
            Check.True(textCancelled, "OcrPalette.EstimateTextColor 预先取消会抛 OperationCanceledException");

            bool sourceColorsCancelled = false;
            try
            {
                _ = OcrPalette.EstimateSourceLineTextColors(pixels, new[] { layer[0].Quad },
                    Array.Empty<TextQuad>(), token);
            }
            catch (OperationCanceledException) { sourceColorsCancelled = true; }
            Check.True(sourceColorsCancelled,
                "OcrPalette.EstimateSourceLineTextColors 预先取消会抛 OperationCanceledException");

            bool backfillCancelled = false;
            try
            {
                _ = OcrBackfillRenderer.BuildBackgroundBgra(null, 0, 0, 8, 8,
                    Array.Empty<OcrTextLine>(), false, false, null, 1.0, Rgb.White, token);
            }
            catch (OperationCanceledException) { backfillCancelled = true; }
            Check.True(backfillCancelled, "回填渲染预先取消会抛 OperationCanceledException");
        }
        finally
        {
            bitmap.Dispose();
        }
    }
}
