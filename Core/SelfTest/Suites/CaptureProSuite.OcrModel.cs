using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;
using Point = System.Windows.Point;
using RapidTextBlock = RapidOcrNet.TextBlock;

namespace LTools.Core.SelfTest;

/// <summary>
/// P1：OCR 几何（TextQuad 规范化 / AABB 派生 / 方向 / 夹取）、预处理口径、
/// Paddle 置信度过滤与边界映射、单次解码与 ToBitmap 像素保真。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrGeometryCases()
    {
        TextQuad rect = TextQuad.FromRect(10, 20, 100, 30);
        Check.Equal(new Rect(10, 20, 100, 30), rect.Bounds, "矩形 quad 派生 Bounds");
        Check.Equal(new Int32Rect(10, 20, 100, 30), rect.PixelBounds, "矩形 quad 派生 PixelBounds");
        Check.Equal(OcrTextDirection.Horizontal, rect.Direction, "宽大于高 = 横排");
        Near(0, rect.AngleDegrees, 0.001, "水平 quad 角度为 0");
        Check.True(rect.Contains(new Point(10, 20)) && rect.Contains(new Point(110, 50)),
            "点包含含边界");
        Check.False(rect.Contains(new Point(9.9, 20)), "边界外不算包含");

        // 轮换起点 / 逆时针输入也规范成顺时针；按 x 分左右、各侧按 y 定上下（Snow Shot order_clockwise）
        Point[] clockwise = rect.Points;
        TextQuad rotatedStart = TextQuad.FromPoints(clockwise[2], clockwise[3], clockwise[0], clockwise[1]);
        Check.Equal(rect, rotatedStart, "轮换起点规范后与标准矩形一致");
        Check.True(TextQuad.FromPoints(clockwise[3], clockwise[2], clockwise[1], clockwise[0])
            .Equals(rect), "逆时针输入翻正为顺时针");
        TextQuad halfTurn = TextQuad.FromPoints(clockwise[2], clockwise[1], clockwise[0], clockwise[3]);
        Check.Equal(rect, halfTurn, "180° 旋转输入规范回标准矩形");

        // 轻微上扬：TR.y < TL.y 不能把 quad 旋转 90°
        TextQuad risingLine = TextQuad.FromPoints(
            new Point(5, 6), new Point(409, 3), new Point(410, 29), new Point(6, 32));
        Check.Equal(new Point(5, 6), risingLine.TopLeft, "上扬倾角 TL 取最左点");
        Check.Equal(new Point(409, 3), risingLine.TopRight, "上扬倾角 TR 保持右侧上点");
        Check.Equal(new Point(410, 29), risingLine.BottomRight, "上扬倾角 BR 保持右侧下点");
        Check.Equal(new Point(6, 32), risingLine.BottomLeft, "上扬倾角 BL 保持左侧下点");
        Check.Equal(OcrTextDirection.Horizontal, risingLine.Direction, "上扬倾角长条仍判横排");
        Near(404.01, OcrProjection.QuadSize(risingLine).Width, 0.05, "上扬倾角水平边长 ≈404");
        Near(26.02, OcrProjection.QuadSize(risingLine).Height, 0.05, "上扬倾角垂直边长 ≈26");
        Near(-0.425, risingLine.AngleDegrees, 0.01, "上扬倾角角度为小负角");

        // 近竖直 / 退化点 / 夹边
        TextQuad nearVertical = TextQuad.FromPoints(
            new Point(30, 1), new Point(29, 100), new Point(9, 99), new Point(10, 0));
        Check.Equal(OcrTextDirection.Vertical, nearVertical.Direction, "近竖直框判竖排");
        Check.Equal(new Point(10, 0), nearVertical.TopLeft, "近竖直框 TL 取左上点");
        Check.Equal(new Point(29, 100), nearVertical.BottomRight, "近竖直框 BR 取右下点");
        TextQuad degenerate = TextQuad.FromPoints(
            new Point(3, 4), new Point(3, 4), new Point(3, 4), new Point(3, 4));
        Check.True(degenerate.IsEmpty, "四点重合退化为空 quad");
        Check.Equal(OcrTextDirection.Unknown, degenerate.Direction, "退化 quad 方向未知");
        TextQuad collinear = TextQuad.FromPoints(
            new Point(0, 0), new Point(10, 10), new Point(20, 20), new Point(30, 30));
        Check.True(collinear.IsEmpty, "共线四点退化为空 quad");
        TextQuad clampedTilted = risingLine.Clamp(400, 25);
        Check.True(clampedTilted.Points.All(p => p.X >= 0 && p.X <= 400 && p.Y >= 0 && p.Y <= 25),
            "倾角超界 quad 夹回源图后仍在界内");
        Check.Equal(OcrTextDirection.Horizontal, clampedTilted.Direction, "夹边后长条仍判横排");
        Check.True(OcrProjection.QuadSize(clampedTilted).Width > OcrProjection.QuadSize(clampedTilted).Height,
            "夹边后长边仍为水平轴");

        // 倾斜 30° 的横排长条
        double radians = 30 * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        Point Rotate(double x, double y) => new(50 + x * cos - y * sin, 50 + x * sin + y * cos);
        TextQuad tilted = TextQuad.FromPoints(
            Rotate(-60, -10), Rotate(60, -10), Rotate(60, 10), Rotate(-60, 10));
        Check.Equal(OcrTextDirection.Horizontal, tilted.Direction, "倾斜长条仍判横排");
        Near(30, tilted.AngleDegrees, 0.001, "倾斜 30° 角度");

        // 反向倾斜（上扬 30°）：规范起点会移到原右上角，方向与角度仍须正确
        double rise = -30 * Math.PI / 180;
        double rcos = Math.Cos(rise), rsin = Math.Sin(rise);
        Point Rise(double x, double y) => new(120 + x * rcos - y * rsin, 90 + x * rsin + y * rcos);
        TextQuad rising = TextQuad.FromPoints(
            Rise(-60, -10), Rise(60, -10), Rise(60, 10), Rise(-60, 10));
        Check.Equal(OcrTextDirection.Horizontal, rising.Direction, "上扬倾斜长条仍判横排");
        Near(-30, rising.AngleDegrees, 0.001, "上扬 30° 角度为 -30°");
        TextQuad steep = TextQuad.FromPoints(
            Rise(-60, -10), Rise(60, -10), Rise(60, 10), Rise(-60, 10));
        Check.True(steep.Clamp(1000, 1000).Bounds.Width > 0, "旋转 quad 仍可夹取");
        Near(120 * cos + 20 * sin, tilted.Bounds.Width, 0.01, "倾斜 quad 的 AABB 宽按四顶点派生");
        Near(120 * sin + 20 * cos, tilted.Bounds.Height, 0.01, "倾斜 quad 的 AABB 高按四顶点派生");

        // 竖排：长边沿竖直方向
        TextQuad vertical = TextQuad.FromRect(30, 20, 24, 120);
        Check.Equal(OcrTextDirection.Vertical, vertical.Direction, "高大于宽 = 竖排");
        Near(90, vertical.AngleDegrees, 0.001, "竖排主轴角 90°");
        TextQuad square = TextQuad.FromRect(0, 0, 30, 30);
        Check.Equal(OcrTextDirection.Unknown, square.Direction, "近似方形不伪造方向");

        // Snow Shot source_quad：逐点夹进 [0,width] × [0,height]
        TextQuad outside = TextQuad.FromPoints(
            new Point(5, 4), new Point(133.72, 13.05), new Point(130, 66), new Point(-1.28, 73));
        TextQuad clamped = outside.Clamp(130, 70);
        Check.True(clamped.Points.All(p => p.X >= 0 && p.X <= 130 && p.Y >= 0 && p.Y <= 70),
            "超界 quad 全部顶点夹回源图");
        Rect clampedBounds = clamped.Bounds;
        Near(0, clampedBounds.Left, 0.001, "夹取后左边界 = 0");
        Near(130, clampedBounds.Right, 0.001, "夹取后右边界 = 宽");
        Near(70, clampedBounds.Bottom, 0.001, "夹取后下边界 = 高");
    }

    private static void OcrPreprocessCases()
    {
        Check.Equal(32, OcrPreprocess.Align32(1), "对齐至少 32");
        Check.Equal(32, OcrPreprocess.Align32(32), "32 的倍数不变");
        Check.Equal(64, OcrPreprocess.Align32(33), "向上对齐 32");

        DetectorInputPlan small = OcrPreprocess.PlanDetector(300, 200);
        Check.Equal(300, small.ContentWidth, "小图内容宽不变");
        Check.Equal(200, small.ContentHeight, "小图内容高不变");
        Check.Equal(320, small.Width, "宽补到 32 倍数");
        Check.Equal(224, small.Height, "高补到 32 倍数");
        Check.Equal(20, small.PadRight, "右补 20");
        Check.Equal(24, small.PadBottom, "下补 24");

        DetectorInputPlan hd = OcrPreprocess.PlanDetector(1920, 1080);
        Check.Equal(1920, hd.Width, "1080p 宽已对齐");
        Check.Equal(1088, hd.Height, "1080 高补到 1088");
        Check.Equal(1.0, hd.ScaleX, "未超限不缩放");

        DetectorInputPlan huge = OcrPreprocess.PlanDetector(5000, 4000);
        Check.True(huge.ContentWidth < 5000 && huge.ContentHeight < 4000, "超限先等比缩小内容");
        Check.True(huge.ScaleX > 0 && huge.ScaleX < 1 && huge.ScaleY > 0 && huge.ScaleY < 1,
            "超限缩放比例在 (0,1)");
        Check.True(huge.Width % 32 == 0 && huge.Height % 32 == 0, "超限后仍对齐到 32");
        Check.True((long)huge.Width * huge.Height <= OcrPreprocess.MaxMapPixels,
            "超限后不超过检测 map 像素上限");
        Check.True(huge.Width <= OcrPreprocess.MaxLongSide && huge.Height <= OcrPreprocess.MaxLongSide,
            "超限后不超过检测长边上限");

        // 样例 722×182 → 736×192（与 Snow Shot Native 一致）；宽扁 / 矮图 / >1600 大图不二次缩放或 letterbox。
        DetectorInputPlan samplePlan = OcrPreprocess.PlanDetector(722, 182);
        Check.Equal(736, samplePlan.Width, "样例 722×182 补到 736 宽");
        Check.Equal(192, samplePlan.Height, "样例 722×182 补到 192 高");
        Check.Equal(14, samplePlan.PadRight, "样例右补 14");
        Check.Equal(10, samplePlan.PadBottom, "样例下补 10");
        DetectorInputPlan widePlan = OcrPreprocess.PlanDetector(2400, 200);
        Check.Equal(2400, widePlan.ContentWidth, "宽扁 >8:1 内容宽不变");
        Check.Equal(200, widePlan.ContentHeight, "宽扁 >8:1 内容高不变");
        Check.Equal(224, widePlan.Height, "宽扁图只补到 32 倍数，不加纵向 letterbox");
        DetectorInputPlan shortPlan = OcrPreprocess.PlanDetector(800, 24);
        Check.Equal(24, shortPlan.ContentHeight, "高度 <30 不放大短边");
        Check.Equal(32, shortPlan.Height, "矮图只补到 32 高");
        DetectorInputPlan largePlan = OcrPreprocess.PlanDetector(2000, 1000);
        Check.Equal(2000, largePlan.ContentWidth, ">1600 大图不缩到 1600");
        Check.Equal(1000, largePlan.ContentHeight, ">1600 大图高度不变");
        Check.Equal(2016, largePlan.Width, "大图宽补到 32 倍数");
        Check.Equal(1024, largePlan.Height, "大图高补到 32 倍数");

        RapidOcrOptions native = PaddleOcr.BuildOptions();
        Check.Equal(0, native.Padding, "RapidOcrNet 不额外加白边");
        Check.Equal(0, native.ImgResize, "RapidOcrNet 不走旧式长边封顶");
        Check.Equal(0, native.LimitSideLen, "RapidOcrNet 不放大短边");
        Check.Equal(0, native.MinSideLen, "RapidOcrNet 不放大短边下限");
        Check.Equal(OcrPreprocess.MaxLongSide, native.MaxSideLen, "RapidOcrNet 长边上限与 PlanDetector 一致");
        Check.Equal(-1f, native.WidthHeightRatio, "RapidOcrNet 不加宽扁 letterbox");
        Check.Equal(-1, native.MinHeight, "RapidOcrNet 不加矮图 letterbox");
        using (var sampleBitmap = new SKBitmap(samplePlan.Width, samplePlan.Height))
        {
            ScaleParam scale = ScaleParam.GetAdaptiveScaleParam(sampleBitmap, native.LimitSideLen);
            Check.Equal(samplePlan.Width, scale.DstWidth, "LimitSideLen=0 且已 32 对齐：检测宽不再缩放");
            Check.Equal(samplePlan.Height, scale.DstHeight, "LimitSideLen=0 且已 32 对齐：检测高不再缩放");
        }

        foreach (PaddleOcr.Tier tier in new[] { PaddleOcr.Tier.Tiny, PaddleOcr.Tier.Small, PaddleOcr.Tier.Medium })
        {
            RapidOcrModelSet models = PaddleOcr.ModelSetOf(tier);
            Check.True(models.DetMean.All(value => value == 127.5f) &&
                       models.DetStd.All(value => value == 127.5f),
                $"{tier} 检测器 mean/std = 127.5");
            Check.True(models.DetModelPath.Contains("det_", StringComparison.Ordinal) &&
                       models.RecModelPath.Contains("rec_", StringComparison.Ordinal) &&
                       models.KeysPath.Contains("dict_", StringComparison.Ordinal),
                $"{tier} 模型集路径完整");
        }

        // 四角均值：(sum + 2) / 4
        const int w = 2, h = 2, stride = w * 4;
        byte[] pixels = new byte[stride * h];
        void Put(int x, int y, byte b, byte g, byte r, byte a = 255)
        {
            int i = y * stride + x * 4;
            pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = a;
        }
        Put(0, 0, 10, 20, 30);
        Put(1, 0, 20, 30, 40);
        Put(0, 1, 30, 40, 50);
        Put(1, 1, 40, 50, 60);
        var avg = OcrPreprocess.CornerAverageBgra(pixels, w, h, stride);
        Check.Equal((byte)25, avg.B, "四角均值 B");
        Check.Equal((byte)35, avg.G, "四角均值 G");
        Check.Equal((byte)45, avg.R, "四角均值 R");
        Check.Equal((byte)255, avg.A, "四角均值 A");

        // 识别宽度：精度 320 / 速度 48 下限 + 向上对齐 32
        RecognitionWidthPlan accShort = OcrPreprocess.PlanRecognition(100, 48, speedFirst: false);
        Check.Equal(100, accShort.NaturalWidth, "自然宽度 = ceil(48*w/h)");
        Check.Equal(320, accShort.TensorWidth, "精度优先张量宽下限 320");
        Check.Equal(100, accShort.ResizedWidth, "有效宽度不超过自然宽");

        RecognitionWidthPlan speedShort = OcrPreprocess.PlanRecognition(100, 48, speedFirst: true);
        Check.Equal(128, speedShort.TensorWidth, "速度优先张量宽对齐 32（100 → 128）");
        Check.Equal(64, OcrPreprocess.PlanRecognition(10, 48, speedFirst: true).TensorWidth,
            "速度优先 48 下限向上对齐到 32 倍数 = 64");

        RecognitionWidthPlan accLong = OcrPreprocess.PlanRecognition(400, 48, speedFirst: false);
        Check.Equal(400, accLong.NaturalWidth, "长条自然宽度 400");
        Check.Equal(416, accLong.TensorWidth, "自然宽 400 向上对齐 416");
        Check.Equal(400, accLong.ResizedWidth, "有效宽度保持自然宽");
    }

    private static void PaddleBoundaryCases()
    {
        static SKPointI[] Pts(params (int X, int Y)[] points) =>
            points.Select(p => new SKPointI(p.X, p.Y)).ToArray();

        var result = new OcrResult
        {
            StrRes = "x",
            TextBlocks = new[]
            {
                new RapidTextBlock
                {
                    Text = "旋转",
                    BoxScore = 0.1f,
                    BoxPoints = Pts((10, 10), (110, 20), (100, 50), (0, 40)),
                    Chars = null,
                    CharScores = new[] { 0.8f, 0.9f },
                    WordResults = new[]
                    {
                        new WordBox
                        {
                            Text = "旋", Score = 0.9f,
                            BoxPoints = Pts((10, 10), (110, 20), (100, 50), (0, 40)),
                        },
                        new WordBox { Text = "", Score = 0.9f, BoxPoints = Pts((0, 0), (1, 0), (1, 1), (0, 1)) },
                        new WordBox { Text = "坏", Score = 0.1f, BoxPoints = Pts((5, 5), (5, 5), (5, 5), (5, 5)) },
                    },
                },
                new RapidTextBlock
                {
                    Text = "低分",
                    BoxScore = 0.99f,
                    BoxPoints = Pts((0, 0), (10, 0), (10, 10), (0, 10)),
                    Chars = null,
                    CharScores = new[] { 0.499f },
                },
                new RapidTextBlock
                {
                    Text = "非有限",
                    BoxScore = 0.9f,
                    BoxPoints = Pts((0, 0), (10, 0), (10, 10), (0, 10)),
                    Chars = null,
                    CharScores = new[] { 0.9f, float.NaN },
                },
                new RapidTextBlock
                {
                    Text = "无字符分",
                    BoxScore = 0.99f,
                    BoxPoints = Pts((0, 0), (10, 0), (10, 10), (0, 10)),
                    Chars = null,
                    CharScores = null,
                },
                new RapidTextBlock
                {
                    Text = "   ",
                    BoxScore = 0.99f,
                    BoxPoints = Pts((0, 0), (10, 0), (10, 10), (0, 10)),
                    Chars = null,
                    CharScores = new[] { 0.99f },
                },
                new RapidTextBlock
                {
                    Text = "竖排",
                    BoxScore = 0.1f,
                    BoxPoints = Pts((20, 10), (50, 10), (50, 110), (20, 110)),
                    Chars = null,
                    CharScores = new[] { 0.5f, 0.5f },
                },
                new RapidTextBlock
                {
                    Text = "越界",
                    BoxScore = 0.9f,
                    BoxPoints = Pts((-20, 10), (100, -10), (140, 60), (-10, 80)),
                    Chars = null,
                    CharScores = new[] { 0.95f },
                },
            },
        };

        List<OcrLineBox> lines = PaddleOcr.BuildLines(result, 120, 80);
        Check.Equal(3, lines.Count, "空文本 / 低识别分 / 非有限分数 / 缺字符分 / 检测框低分但识别分高的行按识别分过滤");
        Check.Equal("旋转", lines[0].Text, "接受行保留文本");
        Near(0.85, lines[0].Score, 1e-6, "行置信度 = 识别字符概率均值（不取检测框 BoxScore）");
        Check.True(lines[0].ConfidenceKnown, "Paddle 行置信度已知");
        Check.Equal(OcrTextDirection.Horizontal, lines[0].Direction, "横倾斜框判横排");
        Check.Equal(1, lines[0].Words.Count, "空词与退化词框被过滤");
        Check.Equal("旋", lines[0].Words[0].Text, "词框保留");
        Check.True(lines[0].Words[0].ConfidenceKnown, "词框置信度已知");
        Check.Equal(0, lines[0].Quad.PixelBounds.X, "倾斜外接框左界派生正确");
        Check.Equal(10, lines[0].Quad.PixelBounds.Y, "倾斜外接框上界派生正确");

        Check.Equal(OcrTextDirection.Vertical, lines[1].Direction, "高大于宽的行判竖排");
        Near(0.5, lines[1].Score, 1e-6, "识别分阈值 0.5 本身接受");

        Check.Equal("越界", lines[2].Text, "边界样本保留");
        Near(0.95, lines[2].Score, 1e-6, "单字符识别分 = 字符概率");
        Rect clipped = lines[2].Bounds;
        Check.True(clipped.Left >= 0 && clipped.Top >= 0 && clipped.Right <= 120 && clipped.Bottom <= 80,
            "输出 quad 夹回源图边界");

        // 缩放比例映射：内容坐标 0..50 映回源图 0..100（倍率 2）
        var scaled = new OcrResult
        {
            StrRes = "x",
            TextBlocks = new[]
            {
                new RapidTextBlock
                {
                    Text = "缩放",
                    BoxScore = 0.9f,
                    BoxPoints = Pts((10, 10), (40, 10), (40, 20), (10, 20)),
                    Chars = null,
                    CharScores = new[] { 0.9f },
                },
            },
        };
        List<OcrLineBox> mapped = PaddleOcr.BuildLines(scaled, 100, 50, 50, 25);
        Check.Equal(new Rect(20, 20, 60, 20), mapped[0].Bounds, "超限缩放后坐标映射回原图");
    }

    private static void CaptureDecodeCases()
    {
        const int width = 3, height = 2, stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7 + 3);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                pixels[y * stride + x * 4 + 3] = (byte)(x == 1 ? 128 : 255);

        BitmapSource source = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        source.Freeze();

        using (Bitmap bitmap = CaptureRecognize.ToBitmap(source))
        {
            Check.Equal(width, bitmap.Width, "ToBitmap 宽不变");
            Check.Equal(height, bitmap.Height, "ToBitmap 高不变");
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var actual = new byte[stride * height];
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), actual, y * stride, stride);
                Check.True(actual.SequenceEqual(pixels), "ToBitmap 像素逐字节保真（不做 PNG 编解码）");
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        // 共享同一次解码：OCR / 估色 / 二维码拿到的是同一张 Bitmap
        int decodes = 0;
        Bitmap? ocrSeen = null, layerSeen = null, qrSeen = null;
        RecognizeResult recognized = CaptureRecognize.RunCore(source, null,
            _ =>
            {
                decodes++;
                return new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            },
            (bitmap, _) =>
            {
                ocrSeen = bitmap;
                return Array.Empty<OcrLineBox>();
            },
            (_, bitmap) =>
            {
                layerSeen = bitmap;
                return Array.Empty<OcrTextLine>();
            },
            bitmap =>
            {
                qrSeen = bitmap;
                return ("", "");
            });

        Check.Equal(1, decodes, "同一张图只解码一次");
        Check.True(ReferenceEquals(ocrSeen, layerSeen) && ReferenceEquals(layerSeen, qrSeen),
            "OCR / 估色 / 二维码共用同一张 Bitmap");
        Check.True(recognized.Ok && recognized.Lines.Count == 0, "共享解码路径结果结构正常");
    }

    private static void OcrMetadataCases()
    {
        var boxes = new[]
        {
            new OcrLineBox
            {
                Text = "Alpha line",
                Quad = TextQuad.FromRect(10, 10, 80, 20),
                Direction = OcrTextDirection.Horizontal,
                Score = 0.8,
                ConfidenceKnown = true,
            },
            new OcrLineBox
            {
                Text = "Beta line",
                Quad = TextQuad.FromRect(10, 32, 80, 20),
                Direction = OcrTextDirection.Vertical,
                Score = 0.6,
                ConfidenceKnown = true,
            },
        };

        // 无图夹具：元数据原样带过来，并记录源行索引
        IReadOnlyList<OcrTextLine> layer = OcrTextLayer.FromLines(boxes);
        Check.Equal(2, layer.Count, "FromLines 行数保持");
        Check.Equal(OcrTextDirection.Horizontal, layer[0].Direction, "FromLines 带方向");
        Check.Equal(0.8, layer[0].Score, "FromLines 带分值");
        Check.True(layer[0].ConfidenceKnown, "FromLines 带置信度已知标记");
        Check.True(layer[0].SourceLineIndices.Count == 1 && layer[0].SourceLineIndices[0] == 0,
            "FromLines 源行索引 = 0");
        Check.True(layer[1].SourceLineIndices.Count == 1 && layer[1].SourceLineIndices[0] == 1,
            "FromLines 源行索引 = 1");

        // 有图：估色层仍带同一组元数据与源行索引
        using (Bitmap bars = Bars(120, 60, System.Drawing.Color.White, System.Drawing.Color.Black, 4))
        {
            IReadOnlyList<OcrTextLine> built = OcrTextLayer.Build(boxes, OcrImage.From(bars));
            Check.Equal(OcrTextDirection.Vertical, built[1].Direction, "Build 带方向");
            Check.Equal(0.6, built[1].Score, "Build 带分值");
            Check.True(built[1].ConfidenceKnown, "Build 带置信度已知标记");
            Check.True(built[1].SourceLineIndices.Count == 1 && built[1].SourceLineIndices[0] == 1,
                "Build 源行索引 = 1");
        }

        // 保留换行：逐行保留原 quad 与源行索引
        OcrTransformResult keep = OcrTextTransform.Apply(new[] { "Alpha line", "Beta line" }, layer,
            "keep", "none");
        Check.Equal(2, keep.Layer.Count, "保留换行行数不变");
        Check.True(keep.Layer[1].Quad.Equals(boxes[1].Quad), "保留换行保留原 quad");
        Check.Equal(OcrTextDirection.Vertical, keep.Layer[1].Direction, "保留换行保留方向");
        Check.Equal(0.6, keep.Layer[1].Score, "保留换行保留分值");
        Check.True(keep.Layer[1].ConfidenceKnown, "保留换行保留置信度标记");
        Check.True(keep.Layer[1].SourceLineIndices.Count == 1 && keep.Layer[1].SourceLineIndices[0] == 1,
            "保留换行保留源行索引 = 1");

        // 智能合并（P4）：水平行按版面成段；竖排行原样保留，不参与横排段落合并
        OcrTransformResult smart = OcrTextTransform.Apply(new[] { "Alpha line", "Beta line" }, layer,
            "smart", "none");
        Check.Equal(2, smart.Layer.Count, "智能合并：水平行成段、竖排行原样保留");
        Check.Equal(new Int32Rect(10, 10, 80, 20), smart.Layer[0].PixelBounds, "水平单行段框 = 自己");
        Check.Equal(OcrTextDirection.Horizontal, smart.Layer[0].Direction, "水平段方向保留");
        Check.Equal(0.8, smart.Layer[0].Score, "水平段分值保留");
        Check.True(smart.Layer[0].ConfidenceKnown, "水平段置信度标记保留");
        Check.True(smart.Layer[0].SourceLineIndices.Count == 1 &&
                   smart.Layer[0].SourceLineIndices[0] == 0,
            "水平段源行索引 = 0");
        Check.Equal(new Int32Rect(10, 32, 80, 20), smart.Layer[1].PixelBounds, "竖排行保留原 quad");
        Check.Equal(OcrTextDirection.Vertical, smart.Layer[1].Direction, "竖排行保留方向");
        Check.Equal(0.6, smart.Layer[1].Score, "竖排行保留分值");
        Check.True(smart.Layer[1].ConfidenceKnown, "竖排行保留置信度标记");
        Check.True(smart.Layer[1].SourceLineIndices.Count == 1 &&
                   smart.Layer[1].SourceLineIndices[0] == 1,
            "竖排行保留源行索引 = 1");

        // 翻译排版与替换译文：quad 与元数据不丢
        TranslationOverlay overlay = TranslationLayout.Prepare(new[] { "Alpha line", "Beta line" }, layer,
            TranslationLayout.SmartMerge);
        Check.Equal(2, overlay.Layer.Count, "翻译智能合并保留水平段 + 竖排行");
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, new[] { "译文" });
        Check.Equal("译文", replaced.Layer[0].Text, "替换后文本换成译文");
        Check.True(replaced.Layer[0].Quad.Equals(overlay.Layer[0].Quad), "替换译文保留段 quad");
        Check.Equal(OcrTextDirection.Horizontal, replaced.Layer[0].Direction, "替换译文保留方向");
        Check.Equal(0.8, replaced.Layer[0].Score, "替换译文保留分值");
        Check.True(replaced.Layer[0].ConfidenceKnown, "替换译文保留置信度标记");
        Check.True(replaced.Layer[0].SourceLineIndices.Count == 1 &&
                   replaced.Layer[0].SourceLineIndices[0] == 0,
            "替换译文保留源行索引");
    }
}
