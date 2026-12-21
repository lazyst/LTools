using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;
using Point = System.Windows.Point;

namespace LTools.Core.SelfTest;

/// <summary>
/// P2：背景回填规划（quad 外扩 / 段落 sourceLineQuads 叠加）、逐行估色、降采样高斯与 DPR、
/// 纯色 / 模糊覆盖规则以及按源图 / 几何 / DPR 失效的缓存键。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrBackfillCases()
    {
        OcrBackfillPlannerCases();
        OcrBackfillPaletteCases();
        OcrBackfillBlurCases();
        OcrBackfillRenderCases();
        OcrBackfillCacheCases();
    }

    private static void OcrBackfillPlannerCases()
    {
        // —— eraseQuad：短边 ×15% 夹 2–6px 再 +1px，沿内法线偏移 ——
        TextQuad wide = OcrBackfillPlanner.EraseQuad(TextQuad.FromRect(30, 50, 100, 40));
        Near(23, wide.Bounds.Left, 1e-6, "短边 40：外扩 40×0.15=6 夹到 6 再 +1 = 7（左）");
        Near(137, wide.Bounds.Right, 1e-6, "短边 40：外扩 7（右）");
        Near(43, wide.Bounds.Top, 1e-6, "短边 40：外扩 7（上）");
        Near(97, wide.Bounds.Bottom, 1e-6, "短边 40：外扩 7（下）");

        TextQuad small = OcrBackfillPlanner.EraseQuad(TextQuad.FromRect(10, 10, 10, 10));
        Near(7, small.Bounds.Left, 1e-6, "短边 10：1.5 夹到最小 2 再 +1 = 3");
        Near(23, small.Bounds.Right, 1e-6, "短边 10：外扩 3（右）");

        TextQuad shortEdge = OcrBackfillPlanner.EraseQuad(TextQuad.FromRect(30, 50, 100, 20));
        Near(46, shortEdge.Bounds.Top, 1e-6, "短边 20：3 夹到 2–6 内再 +1 = 4（上）");
        Near(74, shortEdge.Bounds.Bottom, 1e-6, "短边 20：外扩 4（下）");
        Near(26, shortEdge.Bounds.Left, 1e-6, "长边 100 不把短边外扩放大（左）");

        // 长条只拿上下 4px；垂直方向同样口径，且不改原 quad（几何真值）。
        TextQuad longLine = TextQuad.FromRect(30, 50, 800, 20);
        var longRow = new OcrTextLine
        {
            Index = 0,
            Text = "long",
            Quad = longLine,
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion longRegion = OcrBackfillPlanner.PlanLine(longRow, 900, 140, solid: false);
        Check.True(longRegion.Contains(400, 46) && longRegion.Contains(400, 73),
            "长行外扩包含上下边缘像素（y=46 / y=73）");
        Check.False(longRegion.Contains(400, 45) || longRegion.Contains(400, 74),
            "长行外扩不越界到 y=45 / y=74");
        Check.True(longLine.Equals(TextQuad.FromRect(30, 50, 800, 20)),
            "eraseQuad 只读规划，不改动原 quad");

        // 源墨迹框：只擦实际文字墨迹外沿，保留表线 / 进度条等紧邻背景元素。
        var inkBounded = new OcrTextLine
        {
            Index = 0,
            Text = "cell",
            Quad = TextQuad.FromRect(20, 20, 100, 40),
            SourceInkBounds = new Rect(10, 10, 50, 10),
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion inkRegion = OcrBackfillPlanner.PlanLine(inkBounded, 160, 100, solid: true);
        Check.True(inkRegion.Contains(50, 35), "源墨迹框中心被擦除");
        Check.False(inkRegion.Contains(50, 23), "源墨迹框外、quad 内的表线区域保留");
        Check.False(inkRegion.Contains(15, 35), "源墨迹框外左侧保留");

        TextQuad vertical = OcrBackfillPlanner.EraseQuad(TextQuad.FromRect(20, 30, 20, 800));
        Near(16, vertical.Bounds.Left, 1e-6, "竖排长行同样按短边外扩（左）");
        Near(44, vertical.Bounds.Right, 1e-6, "竖排长行同样按短边外扩（右）");

        // —— polygon / 矩形统一像素栅格化：像素中心规则、外接框与像素数 ——
        OcrPixelRegion rectRegion = OcrPixelRegion.FromPolygon(
            TextQuad.FromRect(10, 20, 5, 3), 50, 50);
        Check.Equal(15, rectRegion.PixelCount, "矩形 5×3 栅格化 = 15 像素");
        Check.Equal(new Int32Rect(10, 20, 5, 3), rectRegion.Bounds, "矩形栅格化外接框");
        Check.True(rectRegion.Contains(10, 20) && rectRegion.Contains(14, 22),
            "矩形像素中心覆盖首尾像素");
        Check.False(rectRegion.Contains(15, 22) || rectRegion.Contains(10, 23),
            "矩形外一像素不属于区域");

        // —— 合并行 / 段落：按各源行墨迹框外扩，不再整段铺满（保留行间进度条 / 虚线 / 表格线） ——
        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = "paragraph",
            Quad = TextQuad.FromRect(30, 25, 100, 50),
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(36, 25, 70, 14),
                TextQuad.FromRect(30, 60, 100, 15),
            },
            SourceLineInkBounds = new[]
            {
                new Rect(4, 3, 60, 8),   // 局部坐标：源图 x 40..100, y 28..36
                new Rect(5, 4, 80, 8),   // 局部坐标：源图 x 35..115, y 64..72
            },
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion merged = OcrBackfillPlanner.PlanLine(paragraph, 160, 100, solid: true);
        Check.True(merged.Contains(50, 31), "第一源行墨迹区被擦除");
        Check.False(merged.Contains(55, 50), "段落中间图形（进度条 / 虚线）不再被整段 quad 擦掉");
        Check.False(merged.Contains(105, 31), "源行 quad 内、墨迹框外像素保留（外扩约 3px）");
        Check.False(merged.Contains(45, 22), "源行墨迹外扩不无限上扩（y=22 不算）");
        Check.True(merged.Contains(85, 68), "第二源行墨迹区被擦除");
        Check.False(merged.Contains(27, 65), "第二源行墨迹外扩不越到 x=27");
        Check.False(merged.Contains(29, 50), "段落外的邻像素（x=29,y=50）保持不覆盖");

        // 源行没有墨迹框时回退对应源行 quad 外扩，仍不整段铺满。
        var paragraphRowFallback = new OcrTextLine
        {
            Index = 0,
            Text = "paragraph",
            Quad = TextQuad.FromRect(30, 25, 100, 50),
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(36, 25, 70, 14),
                TextQuad.FromRect(30, 60, 100, 15),
            },
            SourceLineInkBounds = new[] { Rect.Empty, Rect.Empty },
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion rowFallback = OcrBackfillPlanner.PlanLine(paragraphRowFallback, 160, 100, true);
        Check.True(rowFallback.Contains(34, 27), "无墨迹框的源行回退对应源行 quad 外扩（第一行左沿外）");
        Check.False(rowFallback.Contains(32, 27), "源行 quad 外扩不越到 x=32");
        Check.False(rowFallback.Contains(55, 50), "回退源行 quad 时仍不整段铺满");
        Check.True(rowFallback.Contains(28, 60), "第二源行回退自身 quad 外扩（x=28）");
        Check.False(rowFallback.Contains(26, 60), "第二源行 quad 外扩不越到 x=26");

        // 没有源行记录时退化为“自己的 quad 外扩”（段落短边 50 → 6+1=7）。
        var paragraphNoRows = new OcrTextLine
        {
            Index = 0,
            Text = "paragraph",
            Quad = TextQuad.FromRect(30, 25, 100, 50),
            SmartMergeTranslation = true,
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion fallback = OcrBackfillPlanner.PlanLine(paragraphNoRows, 160, 100, true);
        Check.True(fallback.Contains(23, 50), "段落无 sourceLineQuads 时按自身 quad 外扩 7px");
        Check.False(fallback.Contains(22, 50), "退化路径同样不超过自身外扩边界");

        // —— 完全在画布外的纯色行不能被外扩“拉”回图里 ——
        var disjoint = new OcrTextLine
        {
            Index = 0,
            Text = "outside",
            Quad = TextQuad.FromRect(160.1, 20, 20, 40),
            BackgroundColor = Rgb.White,
        };
        Check.True(OcrBackfillPlanner.PlanLine(disjoint, 160, 100, solid: true).IsEmpty,
            "画布外 solid 行不产生外扩区域");
        var disjointRotated = new OcrTextLine
        {
            Index = 0,
            Text = "rotated",
            Quad = TextQuad.FromPoints(new Point(-10, 0), new Point(0, -10),
                new Point(4.8, -5.2), new Point(-5.2, 4.8)),
            BackgroundColor = Rgb.White,
        };
        Check.True(OcrBackfillPlanner.PlanLine(disjointRotated, 160, 100, solid: true).IsEmpty,
            "画布外旋转 quad 不产生外扩区域");

        var huge = new OcrTextLine
        {
            Index = 0,
            Text = "huge",
            Quad = TextQuad.FromRect(-1000000, -1000000, 2000000, 2000000),
            BackgroundColor = Rgb.White,
        };
        OcrPixelRegion hugeRegion = OcrBackfillPlanner.PlanLine(huge, 20, 10, solid: true);
        Check.True(hugeRegion.Bounds.X >= 0 && hugeRegion.Bounds.Y >= 0 &&
                   hugeRegion.Bounds.X + hugeRegion.Bounds.Width <= 20 &&
                   hugeRegion.Bounds.Y + hugeRegion.Bounds.Height <= 10,
            "超大 quad 栅格化前先裁到画布，不越界分配");
    }

    private static void OcrBackfillPaletteCases()
    {
        static Bitmap Panel(int width, int height, System.Drawing.Color background,
            Action<Graphics> paint)
        {
            var bitmap = new Bitmap(width, height,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using Graphics g = Graphics.FromImage(bitmap);
            g.Clear(background);
            paint(g);
            return bitmap;
        }

        // —— 室内 70/30 分块：按主导色估算，不是简单平均 ——
        System.Drawing.Color blue = System.Drawing.Color.FromArgb(20, 80, 210);
        System.Drawing.Color dark = System.Drawing.Color.FromArgb(30, 40, 50);
        var quad = TextQuad.FromRect(20, 20, 120, 60);
        foreach ((int majorityWidth, System.Drawing.Color expected, string what) in new[]
                 {
                     (84, blue, "70% 蓝压过 30% 深色"),
                     (36, dark, "70% 深色压过 30% 蓝"),
                 })
        {
            using Bitmap bitmap = Panel(160, 100, System.Drawing.Color.White, g =>
            {
                using var darkBrush = new SolidBrush(dark);
                using var blueBrush = new SolidBrush(blue);
                g.FillRectangle(darkBrush, 20, 20, 120, 60);
                g.FillRectangle(blueBrush, 20, 20, majorityWidth, 60);
            });
            Rgb background = OcrPalette.EstimateBackground(OcrImage.From(bitmap), quad,
                Array.Empty<TextQuad>());
            Check.Equal(new Rgb(expected.R, expected.G, expected.B), background, what);
        }

        // —— 越界 / 旋转 / 透明外沿：只取图上有效采样，仍认出深色底 ——
        using (Bitmap clipped = Panel(200, 120, System.Drawing.Color.FromArgb(48, 80, 112), _ => { }))
        {
            Rgb background = OcrPalette.EstimateBackground(OcrImage.From(clipped),
                TextQuad.FromRect(-4, -4, 208, 128), Array.Empty<TextQuad>());
            Check.Equal(new Rgb(48, 80, 112), background, "被画布裁掉一部分的 quad 仍按可见区域估色");
        }

        // —— 逐源行估字色：两行分别为红 / 蓝，不混色；代表色取有效且面积最大的行 ——
        using (Bitmap rows = Panel(200, 90, System.Drawing.Color.White, g =>
               {
                   using var red = new SolidBrush(System.Drawing.Color.FromArgb(208, 32, 32));
                   using var blue = new SolidBrush(System.Drawing.Color.FromArgb(32, 64, 208));
                   g.SmoothingMode = SmoothingMode.None;
                   for (int x = 12; x < 186; x += 9) g.FillRectangle(red, x, 12, 3, 16);
                   for (int x = 12; x < 186; x += 9) g.FillRectangle(blue, x, 54, 3, 16);
               }))
        {
            OcrImage image = OcrImage.From(rows);
            TextQuad smallRow = TextQuad.FromRect(8, 8, 60, 24);
            TextQuad largeRow = TextQuad.FromRect(8, 50, 184, 24);
            IReadOnlyList<Rgb?> colors = OcrPalette.EstimateSourceLineTextColors(image,
                new[] { smallRow, largeRow }, new[] { smallRow, largeRow });
            Check.Equal(2, colors.Count, "逐源行估色数量 = 源行数");
            Check.True(colors[0] is Rgb firstRed && firstRed.R > firstRed.G + 60 &&
                       firstRed.R > firstRed.B + 60, "第一源行估出红色字");
            Check.True(colors[1] is Rgb secondBlue && secondBlue.B > secondBlue.R + 60 &&
                       secondBlue.B > secondBlue.G + 60, "第二源行估出蓝色字（不跟第一行混）");
            Rgb? representative = OcrPalette.RepresentativeTextColor(
                new[] { smallRow, largeRow }, colors);
            Check.Equal(colors[1], representative, "段落代表字色取有效且面积最大的源行（不是首行）");
            Check.Equal(colors[1], OcrPalette.RepresentativeTextColor(new[] { largeRow, smallRow },
                new[] { colors[1], colors[0] }), "代表字色按面积而非行顺序");
            Check.Equal((Rgb?)null, OcrPalette.RepresentativeTextColor(
                new[] { smallRow }, new Rgb?[] { null }), "没有有效源行颜色时代表色为空");
        }

        // —— 智能合并：源行颜色 / 背景都取面积最大来源行，不跟着首行跑 ——
        var first = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(10, 10, 60, 20),
            SourceLineIndices = new[] { 0 },
            TextColor = new Rgb(200, 30, 30),
            HasTextColor = true,
            BackgroundColor = Rgb.White,
            SourceInkBounds = new Rect(4, 4, 50, 12),
        };
        var second = new OcrTextLine
        {
            Index = 1,
            Text = "B",
            Quad = TextQuad.FromRect(10, 32, 100, 20),
            SourceLineIndices = new[] { 1 },
            TextColor = new Rgb(30, 40, 200),
            HasTextColor = true,
            BackgroundColor = new Rgb(30, 34, 40),
            SourceInkBounds = new Rect(4, 4, 90, 12),
        };
        Check.Equal(1, OcrTextTransform.SmartTexts(new[] { "Alpha line", "Beta line" },
            new[] { first, second }).Count, "颜色用例两行合成一段");
        OcrTransformResult merged = OcrTextTransform.Apply(new[] { "Alpha line", "Beta line" },
            new[] { first, second }, "smart", "none");
        OcrTextLine paragraph = merged.Layer[0];
        Check.Equal(2, paragraph.SourceLineQuads.Count, "合并段保留全部源行 quad");
        Check.Equal(2, paragraph.SourceLineTextColors.Count, "合并段保留逐源行颜色");
        Check.Equal((Rgb?)first.TextColor, paragraph.SourceLineTextColors[0], "源行字色 0 保留");
        Check.Equal((Rgb?)second.TextColor, paragraph.SourceLineTextColors[1], "源行字色 1 保留");
        Check.Equal(2, paragraph.SourceLineInkBounds.Count, "合并段保留逐源行墨迹框");
        Check.Equal(first.SourceInkBounds, paragraph.SourceLineInkBounds[0], "源行墨迹框 0 保留");
        Check.Equal(second.SourceInkBounds, paragraph.SourceLineInkBounds[1], "源行墨迹框 1 保留");
        Check.Equal(second.TextColor, paragraph.TextColor, "合并段字色取面积更大的第二行");
        Check.Equal(second.BackgroundColor, paragraph.BackgroundColor,
            "合并段底色取面积更大的第二行");
        Check.True(paragraph.SmartMergeTranslation, "智能合并段带 SmartMergeTranslation 标记");
        OcrPixelRegion mergedRegion = OcrBackfillPlanner.PlanLine(paragraph, 200, 80, true);
        Check.True(mergedRegion.Contains(30, 20), "合并段第一源行墨迹被擦除");
        Check.False(mergedRegion.Contains(60, 31), "合并段行间图形（进度条 / 虚线）保留");
        Check.True(mergedRegion.Contains(30, 42), "合并段第二源行墨迹被擦除");

        OcrTransformResult all = OcrTextTransform.Apply(new[] { "Alpha line", "Beta line" },
            new[] { first, second }, "remove", "none");
        Check.Equal(2, all.Layer[0].SourceLineInkBounds.Count, "去换行合并行也保留逐源行墨迹框");
        Check.False(OcrBackfillPlanner.PlanLine(all.Layer[0], 200, 80, true).Contains(60, 31),
            "去换行合并行回填不整段铺满（保留行间图形）");

        TranslationOverlay overlay = TranslationLayout.Prepare(new[] { "Alpha line", "Beta line" },
            new[] { first, second }, TranslationLayout.SmartMerge);
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, new[] { "译文" });
        Check.Equal(1, replaced.Layer.Count, "译文替换保持段落数");
        Check.Equal(2, replaced.Layer[0].SourceLineQuads.Count, "译文替换保留源行 quad");
        Check.Equal(2, replaced.Layer[0].SourceLineTextColors.Count, "译文替换保留逐源行字色");
        Check.Equal(2, replaced.Layer[0].SourceLineInkBounds.Count, "译文替换保留逐源行墨迹框");
        Check.Equal(second.SourceInkBounds, replaced.Layer[0].SourceLineInkBounds[1],
            "译文替换后源行墨迹框不丢");
        Check.True(replaced.Layer[0].SmartMergeTranslation, "译文替换保留智能合并标记");
        Check.Equal(second.TextColor, replaced.Layer[0].TextColor, "译文替换保留代表字色");

        // 合并行从源图重算逐源行墨迹框（贴图持久化恢复口径）：中间进度条不被吸进墨迹框。
        using Bitmap mergedBitmap = Panel(200, 80, System.Drawing.Color.White, g =>
        {
            g.SmoothingMode = SmoothingMode.None;
            using var ink = new SolidBrush(System.Drawing.Color.FromArgb(30, 30, 35));
            using var bar = new SolidBrush(System.Drawing.Color.FromArgb(200, 200, 205));
            for (int x = 16; x < 70; x += 6) g.FillRectangle(ink, x, 12, 3, 10);
            g.FillRectangle(bar, 20, 28, 150, 5);
            for (int x = 16; x < 120; x += 6) g.FillRectangle(ink, x, 44, 3, 10);
        });
        var mergedLine = new OcrTextLine
        {
            Index = 0,
            Text = "row1 row2",
            Quad = TextQuad.FromRect(10, 8, 170, 50),
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(10, 8, 170, 20),
                TextQuad.FromRect(10, 40, 170, 20),
            },
            SourceLineTextColors = new Rgb?[] { new Rgb(30, 30, 35), new Rgb(30, 30, 35) },
            TextColor = new Rgb(30, 30, 35),
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrTextLine measured = OcrTextLayer.WithMeasuredSourceInk(new[] { mergedLine },
            OcrImage.From(mergedBitmap))[0];
        Check.Equal(2, measured.SourceLineInkBounds.Count, "重算合并行逐源行墨迹框数量");
        Check.True(measured.SourceLineInkBounds[0].Height > 0 &&
                   measured.SourceLineInkBounds[1].Height > 0, "重算合并行逐源行墨迹框非空");
        Check.False(measured.HasSourceInkBounds, "多源行合并行不写整段 SourceInkBounds");
        OcrPixelRegion measuredRegion = OcrBackfillPlanner.PlanLine(measured, 200, 80, true);
        Check.True(measuredRegion.Contains(30, 17), "重算后第一源行墨迹被擦除");
        Check.False(measuredRegion.Contains(100, 30), "重算后源行间进度条保留");
        Check.True(measuredRegion.Contains(30, 49), "重算后第二源行墨迹被擦除");

        var singleRowLine = new OcrTextLine
        {
            Index = 0,
            Text = "row1",
            Quad = TextQuad.FromRect(10, 8, 170, 20),
            SourceLineQuads = new[] { TextQuad.FromRect(10, 8, 170, 20) },
            SourceLineTextColors = new Rgb?[] { new Rgb(30, 30, 35) },
            TextColor = new Rgb(30, 30, 35),
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrTextLine singleMeasured = OcrTextLayer.WithMeasuredSourceInk(new[] { singleRowLine },
            OcrImage.From(mergedBitmap))[0];
        Check.True(singleMeasured.HasSourceInkBounds && singleMeasured.SourceLineInkBounds.Count == 1,
            "单源行重算同时写回 SourceInkBounds 与逐源行墨迹框");
    }

    private static void OcrBackfillBlurCases()
    {
        // —— DPR → sigma：夹到 ≥1 再乘逻辑 sigma 8；降采样档位、盒半径、支持半径 ——
        Check.Equal(8.0, OcrFillStyle.DeviceSigma(0.5), "DPR 0.5 夹到 1 → sigma 8");
        Check.Equal(8.0, OcrFillStyle.DeviceSigma(1.0), "DPR 1 → sigma 8");
        Check.Equal(12.0, OcrFillStyle.DeviceSigma(1.5), "DPR 1.5 → sigma 12");
        Check.Equal(16.0, OcrFillStyle.DeviceSigma(2.0), "DPR 2 → sigma 16");

        GaussianPlan plan1 = OcrBlur.Plan(8);
        Check.Equal(8, plan1.Factor, "sigma 8：降采样档位 8");
        Check.Equal((0, 0, 1), (plan1.FirstRadius, plan1.SecondRadius, plan1.ThirdRadius),
            "sigma 8 / factor 8 → 盒半径 (0,0,1)");
        Check.Equal(24, plan1.SupportRadius, "sigma 8 支持半径 = 1×8 + 2×8 = 24");

        GaussianPlan plan2 = OcrBlur.Plan(16);
        Check.Equal(16, plan2.Factor, "sigma 16：降采样档位 16");
        Check.Equal(48, plan2.SupportRadius, "sigma 16 支持半径 = 1×16 + 2×16 = 48");

        GaussianPlan plan15 = OcrBlur.Plan(12);
        Check.Equal(8, plan15.Factor, "sigma 12：降采样档位 8");
        var expectedRadii = OcrBlur.BoxRadii(12 / 8.0);
        Check.Equal(expectedRadii, (plan15.FirstRadius, plan15.SecondRadius, plan15.ThirdRadius),
            "sigma 12 盒半径按 sigma / factor 取");
        Check.Equal((plan15.FirstRadius + plan15.SecondRadius + plan15.ThirdRadius) * 8 + 16,
            plan15.SupportRadius, "sigma 12 支持半径按降采样档位折算");

        GaussianPlan planLow = OcrBlur.Plan(1);
        Check.Equal(1, planLow.Factor, "sigma 1 不降采样");
        Check.Equal(1, planLow.SupportRadius, "sigma 1 支持半径 = 1");

        // —— 未知 / 0 sigma 不产生模糊核 ——
        Check.Equal(new GaussianPlan(1, 0, 0, 0, 0), OcrBlur.Plan(0), "sigma 0 不模糊");
        Check.Equal(new GaussianPlan(1, 0, 0, 0, 0), OcrBlur.Plan(double.NaN), "sigma NaN 不模糊");

        // —— ApplyGaussian：平场模糊后颜色不变，仅掩码内叠 50% 容器底色，外部与源图都不动 ——
        const int width = 40, height = 30, stride = width * 4;
        var source = new byte[stride * height];
        for (int i = 0; i < source.Length; i += 4)
        {
            source[i] = 30;       // B
            source[i + 1] = 20;   // G
            source[i + 2] = 10;   // R
            source[i + 3] = 255;
        }

        byte[] original = (byte[])source.Clone();
        byte[] destination = (byte[])source.Clone();
        OcrPixelRegion mask = OcrPixelRegion.FromPolygon(TextQuad.FromRect(10, 10, 10, 6),
            width, height);
        OcrBlur.ApplyGaussian(source, width, height, stride, destination, width, height, stride,
            mask, OcrFillStyle.DeviceSigma(1.0), new Rgb(250, 240, 230),
            OcrFillStyle.BackgroundBlendAmount);

        int inside = (12 * width + 15) * 4;
        Check.Equal((byte)130, destination[inside], "平场模糊后叠 50% 容器底色：B≈130");
        Check.Equal((byte)130, destination[inside + 1], "平场模糊后叠 50% 容器底色：G≈130");
        Check.Equal((byte)130, destination[inside + 2], "平场模糊后叠 50% 容器底色：R≈130");
        Check.Equal((byte)255, destination[inside + 3], "alpha 保持不透明");
        int outside = (2 * width + 2) * 4;
        Check.True(destination[outside] == original[outside] &&
                   destination[outside + 1] == original[outside + 1] &&
                   destination[outside + 2] == original[outside + 2],
            "模糊只写掩码内像素，外部保持原图");
        Check.True(source.AsSpan().SequenceEqual(original), "ApplyGaussian 不修改源图字节");

        // —— DPR 的影响：同一个图案，DPR 2（sigma 16）与 DPR 1（sigma 8）输出不同 ——
        const int impulseWidth = 81, impulseHeight = 81;
        int impulseStride = impulseWidth * 4;
        var impulse = new byte[impulseStride * impulseHeight];
        for (int y = 0; y < impulseHeight; y++)
        {
            for (int x = 0; x < impulseWidth; x++)
            {
                int offset = (y * impulseWidth + x) * 4;
                byte tone = (byte)((x * 37 + y * 91 + x * y * 13) % 256);
                impulse[offset] = tone;
                impulse[offset + 1] = (byte)(255 - tone);
                impulse[offset + 2] = (byte)((tone * 3 + y) % 256);
                impulse[offset + 3] = 255;
            }
        }

        var maskImpulse = OcrPixelRegion.FromPolygon(
            TextQuad.FromRect(10, 10, 61, 61), impulseWidth, impulseHeight);
        var blurredDpr1 = (byte[])impulse.Clone();
        var blurredDpr2 = (byte[])impulse.Clone();
        OcrBlur.ApplyGaussian(impulse, impulseWidth, impulseHeight, impulseStride,
            blurredDpr1, impulseWidth, impulseHeight, impulseStride, maskImpulse,
            OcrFillStyle.DeviceSigma(1.0), Rgb.White, OcrFillStyle.BackgroundBlendAmount);
        OcrBlur.ApplyGaussian(impulse, impulseWidth, impulseHeight, impulseStride,
            blurredDpr2, impulseWidth, impulseHeight, impulseStride, maskImpulse,
            OcrFillStyle.DeviceSigma(2.0), Rgb.White, OcrFillStyle.BackgroundBlendAmount);
        int dprDiffs = 0;
        foreach (OcrSpan span in maskImpulse.Spans)
        {
            for (int x = span.X1; x < span.X2; x++)
            {
                int offset = span.Y * impulseStride + x * 4;
                for (int c = 0; c < 3; c++)
                    if (blurredDpr1[offset + c] != blurredDpr2[offset + c]) dprDiffs++;
            }
        }

        Check.True(dprDiffs > 0, $"DPR 2（sigma 16）与 DPR 1（sigma 8）模糊结果不同（差 {dprDiffs} 通道）");
        Check.Equal(impulse[5], blurredDpr1[5], "掩码外像素不被模糊/染色");

        // —— 裁剪块与整块滤波按绝对网格对齐，同一像素结果一致 ——
        const int cropWidth = 128, cropHeight = 128, cropStride = cropWidth * 4;
        var pattern = new byte[cropStride * cropHeight];
        for (int y = 0; y < cropHeight; y++)
        {
            for (int x = 0; x < cropWidth; x++)
            {
                int offset = (y * cropWidth + x) * 4;
                pattern[offset] = (byte)(x * 2);
                pattern[offset + 1] = (byte)(y * 2);
                pattern[offset + 2] = (byte)((x + y) % 256);
                pattern[offset + 3] = 255;
            }
        }

        OcrPixelRegion fullMask = OcrPixelRegion.FromPolygon(
            TextQuad.FromRect(40, 40, 32, 32), cropWidth, cropHeight);
        OcrPixelRegion subMask = OcrPixelRegion.FromPolygon(
            TextQuad.FromRect(48, 48, 16, 16), cropWidth, cropHeight);
        var fullDest = (byte[])pattern.Clone();
        var subDest = (byte[])pattern.Clone();
        OcrBlur.ApplyGaussian(pattern, cropWidth, cropHeight, cropStride,
            fullDest, cropWidth, cropHeight, cropStride, fullMask,
            OcrFillStyle.DeviceSigma(1.0), Rgb.White, 0.5);
        OcrBlur.ApplyGaussian(pattern, cropWidth, cropHeight, cropStride,
            subDest, cropWidth, cropHeight, cropStride, subMask,
            OcrFillStyle.DeviceSigma(1.0), Rgb.White, 0.5);
        bool sameCrop = true;
        foreach (OcrSpan span in subMask.Spans)
        {
            for (int x = span.X1; x < span.X2; x++)
            {
                int offset = span.Y * cropStride + x * 4;
                for (int c = 0; c < 4; c++)
                    if (fullDest[offset + c] != subDest[offset + c]) sameCrop = false;
            }
        }

        Check.True(sameCrop, "裁剪区域滤波与整块滤波在相同像素逐字节一致（绝对网格）");
    }

    private static void OcrBackfillRenderCases()
    {
        static byte[] Pattern(int width, int height, byte b, byte g, byte r)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = 255;
            }

            return pixels;
        }

        static Rgb Bgr(byte[] pixels, int width, int x, int y)
        {
            int offset = (y * width + x) * 4;
            return new Rgb(pixels[offset + 2], pixels[offset + 1], pixels[offset]);
        }

        const int width = 80, height = 50;
        byte[] sourceWhite = Pattern(width, height, 255, 255, 255);
        byte[] sourceBlack = Pattern(width, height, 0, 0, 0);

        // 1) 背景填充永不模糊：整行铺选中的不透明色，范围按 quad 外扩。
        var solidLine = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(20, 15, 40, 20),
            BackgroundColor = new Rgb(200, 30, 40),
        };
        byte[] filled = OcrBackfillRenderer.BuildBackgroundBgra(sourceWhite, width, height,
            width, height, new[] { solidLine }, useSourceBase: true, fillBackground: true,
            fillStyle: OcrFillStyle.BackgroundFill, devicePixelRatio: 1.0, Rgb.White);
        Check.Equal(new Rgb(200, 30, 40), Bgr(filled, width, 40, 25),
            "背景填充在行内铺估出的纯色");
        Check.Equal(new Rgb(200, 30, 40), Bgr(filled, width, 17, 25),
            "背景填充覆盖 quad 外扩区（不是只盖未外扩矩形）");
        Check.Equal(new Rgb(255, 255, 255), Bgr(filled, width, 2, 2),
            "背景填充不改行外像素");

        // 2) 模糊：普通行只叠 50% 容器底色，不铺行背景色；外部仍是原图。
        var blurLine = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(20, 15, 40, 20),
            BackgroundColor = new Rgb(0, 255, 0),
        };
        byte[] blurred = OcrBackfillRenderer.BuildBackgroundBgra(sourceBlack, width, height,
            width, height, new[] { blurLine }, useSourceBase: true, fillBackground: true,
            fillStyle: OcrFillStyle.Blur, devicePixelRatio: 1.0, new Rgb(255, 255, 255));
        Check.Equal(new Rgb(128, 128, 128), Bgr(blurred, width, 40, 25),
            "模糊行：黑底 + 50% 白容器 ≈ (128,128,128)（不铺绿色底）");
        Check.Equal(new Rgb(0, 0, 0), Bgr(blurred, width, 2, 2), "模糊行外保持原图");

        // 3) 智能合并段落即使在 blur 模式也铺纯色；无墨迹框的源行回退源行 quad 外扩区。
        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = "段落",
            Quad = TextQuad.FromRect(20, 10, 50, 30),
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(25, 10, 35, 10),
                TextQuad.FromRect(20, 26, 50, 10),
            },
            BackgroundColor = new Rgb(20, 40, 200),
        };
        byte[] paragraphFill = OcrBackfillRenderer.BuildBackgroundBgra(sourceBlack, width, height,
            width, height, new[] { paragraph }, useSourceBase: true, fillBackground: true,
            fillStyle: OcrFillStyle.Blur, devicePixelRatio: 1.0, Rgb.White);
        Check.Equal(new Rgb(20, 40, 200), Bgr(paragraphFill, width, 40, 22),
            "模糊模式下的段落仍铺纯色并覆盖源行外扩区");
        Check.Equal(new Rgb(20, 40, 200), Bgr(paragraphFill, width, 30, 9),
            "段落源行外扩覆盖探出段框的像素");
        Check.Equal(new Rgb(0, 0, 0), Bgr(paragraphFill, width, 19, 22),
            "段落外邻像素保持原图");

        // 4) 纯色赢重叠，并按行序覆盖；blur 在纯色之前涂。
        var blueLine = new OcrTextLine
        {
            Index = 1,
            Text = "B",
            Quad = TextQuad.FromRect(35, 15, 40, 20),
            BackgroundColor = new Rgb(30, 90, 210),
        };
        byte[] ordered = OcrBackfillRenderer.BuildBackgroundBgra(sourceWhite, width, height,
            width, height, new[] { solidLine, blueLine }, useSourceBase: true, fillBackground: true,
            fillStyle: OcrFillStyle.BackgroundFill, devicePixelRatio: 1.0, Rgb.White);
        Check.Equal(blueLine.BackgroundColor, Bgr(ordered, width, 45, 25),
            "两纯色重叠时后一行赢（保持行序）");
        byte[] solidOverBlur = OcrBackfillRenderer.BuildBackgroundBgra(sourceBlack, width, height,
            width, height, new[] { paragraph, blurLine }, useSourceBase: true, fillBackground: true,
            fillStyle: OcrFillStyle.Blur, devicePixelRatio: 1.0, Rgb.White);
        Check.Equal(paragraph.BackgroundColor, Bgr(solidOverBlur, width, 40, 22),
            "纯色段落压过后绘制的模糊区域（纯色赢重叠）");

        // 5) 导出 / 屏幕共用同一套 DPR 语义：同一图案 + blur，DPR 2 与 DPR 1 输出不同。
        const int impulseWidth = 61, impulseHeight = 61;
        var impulse = new byte[impulseWidth * impulseHeight * 4];
        for (int y = 0; y < impulseHeight; y++)
        {
            for (int x = 0; x < impulseWidth; x++)
            {
                int offset = (y * impulseWidth + x) * 4;
                byte tone = (byte)((x * 41 + y * 67 + x * y * 7) % 256);
                impulse[offset] = tone;
                impulse[offset + 1] = (byte)(255 - tone);
                impulse[offset + 2] = (byte)((tone + x * 3) % 256);
                impulse[offset + 3] = 255;
            }
        }

        BitmapSource impulseBitmap = BitmapSource.Create(impulseWidth, impulseHeight, 96, 96,
            PixelFormats.Bgra32, null, impulse, impulseWidth * 4);
        impulseBitmap.Freeze();
        var dprLine = new OcrTextLine
        {
            Index = 0,
            Text = "I",
            Quad = TextQuad.FromRect(10, 10, 41, 41),
            BackgroundColor = Rgb.White,
        };
        BitmapSource? exportDpr1 = OcrImageRenderer.Render(impulseBitmap, new[] { dprLine },
            new[] { "" }, includeSource: true, fillBackground: true, fillStyle: OcrFillStyle.Blur,
            highlight: false, devicePixelRatio: 1.0);
        BitmapSource? exportDpr2 = OcrImageRenderer.Render(impulseBitmap, new[] { dprLine },
            new[] { "" }, includeSource: true, fillBackground: true, fillStyle: OcrFillStyle.Blur,
            highlight: false, devicePixelRatio: 2.0);
        Check.True(exportDpr1 != null && exportDpr2 != null, "导出渲染在两种 DPR 下都出图");
        if (exportDpr1 != null && exportDpr2 != null)
        {
            int exportStride = impulseWidth * 4;
            var one = new byte[exportStride * impulseHeight];
            var two = new byte[exportStride * impulseHeight];
            exportDpr1.CopyPixels(one, exportStride, 0);
            exportDpr2.CopyPixels(two, exportStride, 0);
            int differences = 0;
            for (int i = 0; i < one.Length; i++)
                if (one[i] != two[i]) differences++;
            Check.True(differences > 0,
                $"导出 DPR 2 与 DPR 1 模糊结果不同（逐字节差 {differences}）");
        }
    }

    private static void OcrBackfillCacheCases()
    {
        BitmapSource sourceA = Solid(4, 4, Colors.White);
        BitmapSource sourceB = Solid(4, 4, Colors.White);
        var line = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(1, 1, 2, 2),
            BackgroundColor = Rgb.White,
        };
        var second = new OcrTextLine
        {
            Index = 1,
            Text = "B",
            Quad = TextQuad.FromRect(1, 3, 2, 1),
            BackgroundColor = Rgb.White,
        };
        System.Windows.Media.Color container = Colors.White;
        OcrBackfillCacheKey key = OcrBackfillCacheKey.Create(sourceA, new[] { line }, 4, 4,
            useSourceBase: true, fillBackground: true, OcrFillStyle.BackgroundFill, 1.0, container);
        OcrBackfillCacheKey same = OcrBackfillCacheKey.Create(sourceA, new[] { line }, 4, 4,
            true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.True(key.Equals(same) && key.GetHashCode() == same.GetHashCode(),
            "缓存键：相同源图 / 几何 / 样式 / DPR / 容器色等价");

        OcrBackfillCacheKey sourceChanged = OcrBackfillCacheKey.Create(sourceB, new[] { line },
            4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(sourceChanged), "缓存键：源图引用变化失效");

        OcrBackfillCacheKey geometryChanged = OcrBackfillCacheKey.Create(sourceA,
            new[]
            {
                new OcrTextLine
                {
                    Index = 0,
                    Text = "A",
                    Quad = TextQuad.FromRect(1, 1, 3, 2),
                    BackgroundColor = Rgb.White,
                },
            }, 4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(geometryChanged), "缓存键：quad 几何变化失效");

        OcrBackfillCacheKey rowsChanged = OcrBackfillCacheKey.Create(sourceA,
            new[]
            {
                new OcrTextLine
                {
                    Index = 0,
                    Text = "A",
                    Quad = TextQuad.FromRect(1, 1, 2, 2),
                    SourceLineQuads = new[] { TextQuad.FromRect(1, 1, 1, 2) },
                    SmartMergeTranslation = true,
                    BackgroundColor = Rgb.White,
                },
            }, 4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(rowsChanged), "缓存键：sourceLineQuads / 合并标记变化失效");

        OcrBackfillCacheKey inksChanged = OcrBackfillCacheKey.Create(sourceA,
            new[]
            {
                new OcrTextLine
                {
                    Index = 0,
                    Text = "A",
                    Quad = TextQuad.FromRect(1, 1, 2, 2),
                    SourceLineQuads = new[] { TextQuad.FromRect(1, 1, 1, 2) },
                    SourceLineInkBounds = new[] { new Rect(0, 0, 1, 1) },
                    SmartMergeTranslation = true,
                    BackgroundColor = Rgb.White,
                },
            }, 4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(inksChanged), "缓存键：sourceLineInkBounds 变化失效");

        OcrBackfillCacheKey dprChanged = OcrBackfillCacheKey.Create(sourceA, new[] { line },
            4, 4, true, true, OcrFillStyle.BackgroundFill, 2.0, container);
        Check.False(key.Equals(dprChanged), "缓存键：DPR 变化失效");

        OcrBackfillCacheKey styleChanged = OcrBackfillCacheKey.Create(sourceA, new[] { line },
            4, 4, true, true, OcrFillStyle.Blur, 1.0, container);
        Check.False(key.Equals(styleChanged), "缓存键：填充样式变化失效");

        OcrBackfillCacheKey baseChanged = OcrBackfillCacheKey.Create(sourceA, new[] { line },
            4, 4, false, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(baseChanged), "缓存键：底图模式（原图 / 白纸）变化失效");

        OcrBackfillCacheKey containerChanged = OcrBackfillCacheKey.Create(sourceA, new[] { line },
            4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, Colors.Black);
        Check.False(key.Equals(containerChanged), "缓存键：容器底色变化失效");

        OcrBackfillCacheKey fillChanged = OcrBackfillCacheKey.Create(sourceA, new[] { line },
            4, 4, true, false, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(key.Equals(fillChanged), "缓存键：填充开关变化失效");

        OcrBackfillCacheKey textOnlyChanged = OcrBackfillCacheKey.Create(sourceA,
            new[]
            {
                new OcrTextLine
                {
                    Index = 0,
                    Text = "改了文字",
                    Quad = TextQuad.FromRect(1, 1, 2, 2),
                    BackgroundColor = Rgb.White,
                },
            }, 4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.True(key.Equals(textOnlyChanged), "缓存键：只改文字内容不失效（几何 / 颜色没变）");

        var cache = new OcrBackfillCache();
        BitmapSource prepared = Solid(4, 4, Colors.Red);
        cache.Store(key, prepared);
        Check.True(ReferenceEquals(prepared, cache.Get(key)), "缓存命中复用同一张背景位图");
        Check.True(cache.Get(dprChanged) == null, "缓存在 DPR 变化后不命中");
        Check.True(cache.Get(geometryChanged) == null, "缓存在几何变化后不命中");
        cache.Clear();
        Check.True(cache.Get(key) == null && cache.Key == null, "Clear 后缓存失效");

        // 多行顺序也进几何签名：交换两行顺序应换键（后行覆盖关系会变）。
        OcrBackfillCacheKey orderA = OcrBackfillCacheKey.Create(sourceA, new[] { line, second },
            4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        OcrBackfillCacheKey orderB = OcrBackfillCacheKey.Create(sourceA, new[] { second, line },
            4, 4, true, true, OcrFillStyle.BackgroundFill, 1.0, container);
        Check.False(orderA.Equals(orderB), "缓存键：行顺序变化失效（重叠覆盖顺序不同）");
    }
}
