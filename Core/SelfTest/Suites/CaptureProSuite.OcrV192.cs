using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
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
/// Snow Shot v1.9.2 OCR / 翻译改进对齐的自测：#2885 / #3039 背景与对比度、#3110 译文扩展空间与拟合、#3034 矩形识别底图。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrV192Cases()
    {
        OcrContrastV192Cases();
        OcrPaletteV192Cases();
        OcrTranslationV192Cases();
        OcrRecognitionRectV192Cases();
    }

    private static void OcrContrastV192Cases()
    {
        Near(0, OcrContrast.LinearChannel(0), 1e-12, "sRGB 0 线性化");
        Near(1, OcrContrast.LinearChannel(255), 1e-12, "sRGB 255 线性化");
        Near(1, OcrContrast.RelativeLuminance(Rgb.White), 1e-6, "白相对亮度 = 1");
        Near(0, OcrContrast.RelativeLuminance(Rgb.Black), 1e-12, "黑相对亮度 = 0");

        // 纯色底：保留读得清的原字色；白底浅灰 / 白字退到黑，近黑底退到白。
        Check.Equal(Rgb.Black, OcrContrast.ContrastingTextColor(Rgb.White, null), "白底无字色 → 黑");
        Check.Equal(Rgb.White, OcrContrast.ContrastingTextColor(Rgb.Black, null), "黑底无字色 → 白");
        Check.Equal(Rgb.White, OcrContrast.ContrastingTextColor(new Rgb(2, 3, 3), null),
            "近黑底（#2885）无字色 → 白");
        var red = new Rgb(220, 20, 20);
        Check.Equal(red, OcrContrast.ContrastingTextColor(Rgb.White, red), "白底红字对比足够保留");
        Check.Equal(red, OcrContrast.ContrastingTextColor(new Rgb(2, 3, 3), red),
            "近黑底红字对比足够保留");
        Check.Equal(Rgb.Black, OcrContrast.ContrastingTextColor(Rgb.White, new Rgb(225, 225, 225)),
            "白底浅灰字低于 3.0 对比 → 黑");

        // 模糊底范围：按最不利的一端判断，空范围保持调用方兜底。
        var whiteRange = new OcrLuminanceRange(1.0, 1.0);
        Check.Equal(Rgb.Black, whiteRange.ContrastingTextColor(Rgb.White), "白模糊底白字 → 黑");
        Check.Equal(Rgb.Black, whiteRange.ContrastingTextColor(null), "白模糊底无字色 → 黑");
        var darkRange = new OcrLuminanceRange(0.0, 0.0);
        Check.Equal(Rgb.White, darkRange.ContrastingTextColor(Rgb.Black), "黑模糊底黑字 → 白");
        Check.True(whiteRange.Readable(0), "白底黑字读得清");
        Check.False(whiteRange.Readable(1), "白底白字读不清");
        var gradient = new OcrLuminanceRange(0.0, 0.15);
        Check.True(gradient.Readable(1.0), "深到中暗范围的亮字仍读得清");
        var lightRange = new OcrLuminanceRange(0.8, 1.0);
        Check.True(lightRange.Readable(0.0), "亮范围的黑字读得清");
        Check.Equal(Rgb.Black, lightRange.ContrastingTextColor(null), "亮范围无字色 → 黑");
        Check.Equal(new Rgb(12, 200, 12), OcrLuminanceRange.Empty.ContrastingTextColor(new Rgb(12, 200, 12)),
            "空范围不否决");
    }

    private static void OcrPaletteV192Cases()
    {
        TextQuad horizontalSample = OcrPalette.TextColorSampleQuad(
            TextQuad.FromRect(10, 20, 100, 20));
        Near(10, horizontalSample.Bounds.Left, 1e-6, "字色采样框横向不缩左");
        Near(110, horizontalSample.Bounds.Right, 1e-6, "字色采样框横向不缩右");
        Near(20.5, horizontalSample.Bounds.Top, 1e-6, "字色采样框上沿收 0.5px");
        Near(39.5, horizontalSample.Bounds.Bottom, 1e-6, "字色采样框下沿收 0.5px");
        TextQuad verticalSample = OcrPalette.TextColorSampleQuad(
            TextQuad.FromRect(10, 20, 20, 100));
        Near(10.5, verticalSample.Bounds.Left, 1e-6, "竖排字色采样框左沿收 0.5px");
        Near(29.5, verticalSample.Bounds.Right, 1e-6, "竖排字色采样框右沿收 0.5px");
        Near(20, verticalSample.Bounds.Top, 1e-6, "竖排字色采样框纵向不缩上");
        Near(120, verticalSample.Bounds.Bottom, 1e-6, "竖排字色采样框纵向不缩下");

        // ---- #2885：黑色气泡 + 近黑代码底板 + 白字，底色必须收敛到近黑面板，不能混成灰色 ----
        using (var bubble = new Bitmap(580, 120, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bubble))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var pill = new GraphicsPath();
                const int x = 17, y = 31, w = 546, h = 67, r = 33;
                pill.AddArc(x, y, r * 2, r * 2, 180, 90);
                pill.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
                pill.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
                pill.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
                pill.CloseFigure();
                using var black = new SolidBrush(System.Drawing.Color.Black);
                g.FillPath(black, pill);
                using var code = new SolidBrush(System.Drawing.Color.FromArgb(2, 3, 3));
                g.FillRectangle(code, 170, 47, 363, 38);
                using var white = new SolidBrush(System.Drawing.Color.White);
                for (int bx = 42; bx < 530; bx += 24) g.FillRectangle(white, bx, 54, 4, 22);
            }

            OcrImage image = OcrImage.From(bubble);
            TextQuad quad = TextQuad.FromPoints(
                new System.Windows.Point(34, 50), new System.Windows.Point(532, 54),
                new System.Windows.Point(532, 82), new System.Windows.Point(34, 78));
            Rgb background = OcrPalette.EstimateBackground(image, quad, Array.Empty<TextQuad>());
            Check.Equal(new Rgb(2, 3, 3), background,
                "近黑代码底板应与白字 / 黑气泡分开，收敛到观测色 (2,3,3)");

            Rgb? ink = OcrPalette.EstimateTextColor(image, quad, background, Array.Empty<TextQuad>());
            Check.True(ink is Rgb text && text.Luma > 220, "近黑底板上的白字仍估成白色");

            var line = new OcrTextLine
            {
                Index = 0,
                Text = "",
                Quad = quad,
                TextColor = ink ?? Rgb.White,
                HasTextColor = ink.HasValue,
                BackgroundColor = background,
            };
            byte[] bg = OcrBackfillRenderer.BuildBackgroundBgra(
                ReadBgra(bubble), bubble.Width, bubble.Height, bubble.Width, bubble.Height,
                new[] { line }, useSourceBase: true, fillBackground: true,
                fillStyle: OcrFillStyle.BackgroundFill, devicePixelRatio: 1.0, Rgb.White);
            Rgb erased = PixelRgb(bg, bubble.Width, 200, 65);
            Check.Equal(new Rgb(2, 3, 3), erased, "纯色回填把白字像素盖成近黑面板色");
        }

        // ---- #3039：粗体密集字幕 / 花底 / 底板外圈 ----
        var panelBack = new Rgb(35, 22, 25);
        using (var caption = new Bitmap(400, 130, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(caption))
            {
                g.Clear(ToDrawing(panelBack));
                using var whiteBrush = new SolidBrush(System.Drawing.Color.White);
                for (int y = 20; y <= 80; y += 30)
                    for (int x = 20; x < 380; x += 12)
                        g.FillRectangle(whiteBrush, x, y + 1, 9, 22);
            }

            OcrImage image = OcrImage.From(caption);
            TextQuad box = TextQuad.FromRect(20, 20, 360, 84);
            var rows = new[]
            {
                TextQuad.FromRect(20, 20, 360, 24),
                TextQuad.FromRect(20, 50, 360, 24),
                TextQuad.FromRect(20, 80, 360, 24),
            };
            Rgb? ink = OcrPalette.EstimateTextColor(image, box, panelBack, rows);
            Check.True(ink is Rgb inkWhite && inkWhite.R > 240 && inkWhite.G > 240 &&
                       inkWhite.B > 240,
                "粗体白字幕估成白字，不被抗锯齿 / 深底带偏");
            Rgb fill = OcrPalette.EstimateBackground(image, box, rows, ink);
            Check.Equal(panelBack, fill, "带字色证据重估背景：白字被排除，底色保持深面板");
        }

        // 紧贴框边的字幕底板（外圈是另一种浅色）：底板本身才是背景，字是黑。
        using (var tight = new Bitmap(400, 70, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(tight))
            {
                g.Clear(System.Drawing.Color.FromArgb(16, 16, 16));
                using var panelBrush = new SolidBrush(System.Drawing.Color.White);
                g.FillRectangle(panelBrush, 20, 20, 360, 14);
                using var black = new SolidBrush(System.Drawing.Color.Black);
                for (int x = 24; x < 376; x += 11) g.FillRectangle(black, x, 23, 4, 8);
            }

            OcrImage image = OcrImage.From(tight);
            TextQuad box = TextQuad.FromRect(20, 20, 360, 14);
            Rgb panel = OcrPalette.EstimateBackground(image, box, Array.Empty<TextQuad>());
            Check.Equal(Rgb.White, panel, "captionPanel：贴着 OCR 框的白色字幕底板胜过框外深灰");
            Rgb? ink = OcrPalette.EstimateTextColor(image, box, panel, Array.Empty<TextQuad>());
            Check.True(ink is Rgb c && c.Luma < 40, "字幕底板上的黑字估成黑色");
        }

        // 花底：纯花底不出字色；连续色带不冒充字；重复短笔画才认得白字。
        var split = new Rgb(174, 148, 127);
        using (var splitBmp = new Bitmap(400, 70, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(splitBmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(48, 52, 65));
                using var tan = new SolidBrush(ToDrawing(split));
                g.FillRectangle(tan, 200, 0, 200, 70);
            }

            OcrImage image = OcrImage.From(splitBmp);
            TextQuad box = TextQuad.FromRect(20, 20, 360, 24);
            Rgb bg = OcrPalette.EstimateBackground(image, box, Array.Empty<TextQuad>());
            Check.True(bg == new Rgb(48, 52, 65) || bg == split,
                "双色面板底色选观测到的某一侧颜色，不混色");
            Check.True(OcrPalette.EstimateTextColor(image, box, bg, Array.Empty<TextQuad>()) == null,
                "双色花底没有字迹证据时宁可不出字色");

            using (var stripe = new Bitmap(splitBmp))
            {
                using (Graphics g = Graphics.FromImage(stripe))
                using (var white = new SolidBrush(System.Drawing.Color.White))
                    g.FillRectangle(white, 20, 27, 360, 10);
                OcrImage stripeImage = OcrImage.From(stripe);
                Rgb stripeBg = OcrPalette.EstimateBackground(stripeImage, box,
                    Array.Empty<TextQuad>());
                Check.True(OcrPalette.EstimateTextColor(stripeImage, box, stripeBg,
                    Array.Empty<TextQuad>()) == null, "连续横条不是重复笔画，不冒充字色");
            }

            using (var strokes = new Bitmap(splitBmp))
            {
                using (Graphics g = Graphics.FromImage(strokes))
                using (var white = new SolidBrush(System.Drawing.Color.White))
                    for (int x = 24; x < 376; x += 11) g.FillRectangle(white, x, 23, 6, 18);
                OcrImage strokeImage = OcrImage.From(strokes);
                Rgb strokeBg = OcrPalette.EstimateBackground(strokeImage, box,
                    Array.Empty<TextQuad>());
                Rgb? ink = OcrPalette.EstimateTextColor(strokeImage, box, strokeBg,
                    Array.Empty<TextQuad>());
                Check.True(ink is Rgb c && c.R > 235 && c.G > 235 && c.B > 235,
                    "跨过整行可见带的重复白笔画在双色底上仍估成白字");
            }
        }

        // 纯色 + sourceInk 排除：深底上粗白字盖住大部分框，排除字色后底色保持深面板。
        using (var dense = new Bitmap(400, 110, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(dense))
            {
                g.Clear(ToDrawing(panelBack));
                using var white = new SolidBrush(System.Drawing.Color.White);
                for (int x = 20; x < 380; x += 12) g.FillRectangle(white, x, 21, 9, 84);
            }

            OcrImage image = OcrImage.From(dense);
            TextQuad box = TextQuad.FromRect(20, 20, 360, 86);
            Rgb without = OcrPalette.EstimateBackground(image, box, Array.Empty<TextQuad>());
            Rgb with = OcrPalette.EstimateBackground(image, box, Array.Empty<TextQuad>(),
                new Rgb(255, 255, 255));
            Check.Equal(Rgb.White, without, "未给字色时粗白笔画面积大，暂按白底看");
            Check.Equal(panelBack, with, "已知字色为白后排除贴近字色的样本，恢复深面板底色");
        }

        // ---- 模糊底亮度范围与绘制回退 ----
        var red = new Rgb(220, 20, 20);
        var nearBlack = new Rgb(2, 3, 3);
        Check.Equal(Rgb.White, OcrImageRenderer.ResolveInk(
            new OcrTextLine { BackgroundColor = nearBlack, TextColor = nearBlack }, nearBlack,
            solid: true, OcrLuminanceRange.Empty), "近黑底黑字 → 白字");
        Check.Equal(Rgb.Black, OcrImageRenderer.ResolveInk(
            new OcrTextLine { BackgroundColor = Rgb.White, TextColor = Rgb.White }, Rgb.White,
            solid: true, OcrLuminanceRange.Empty), "白底白字 → 黑字");
        Check.Equal(red, OcrImageRenderer.ResolveInk(
            new OcrTextLine { BackgroundColor = Rgb.White, TextColor = red }, red,
            solid: true, OcrLuminanceRange.Empty), "对比足够的红字保留");
        Check.Equal(Rgb.Black, OcrImageRenderer.ResolveInk(
            new OcrTextLine { BackgroundColor = Rgb.White, TextColor = Rgb.White }, Rgb.White,
            solid: false, new OcrLuminanceRange(1.0, 1.0)), "白模糊底白字按范围退到黑");
        Check.Equal(Rgb.White, OcrImageRenderer.ResolveInk(
            new OcrTextLine { BackgroundColor = Rgb.White, TextColor = Rgb.White }, Rgb.White,
            solid: false, OcrLuminanceRange.Empty), "模糊范围为空时保留字色");

        const int rangeWidth = 40, rangeHeight = 30;
        var pattern = new byte[rangeWidth * rangeHeight * 4];
        for (int y = 0; y < rangeHeight; y++)
        {
            for (int x = 0; x < rangeWidth; x++)
            {
                int at = (y * rangeWidth + x) * 4;
                byte v = (byte)(x < rangeWidth / 2 ? 0 : 255);
                pattern[at] = v;
                pattern[at + 1] = v;
                pattern[at + 2] = v;
                pattern[at + 3] = 255;
            }
        }

        OcrLuminanceRange halfWhite = OcrBackfillRenderer.SampleLuminanceRange(pattern,
            rangeWidth, rangeHeight, TextQuad.FromRect(5, 5, 30, 20));
        Near(0, halfWhite.Minimum, 1e-6, "跨黑白模糊底范围最小亮度");
        Near(1, halfWhite.Maximum, 1e-6, "跨黑白模糊底范围最大亮度");
        OcrLuminanceRange onlyWhite = OcrBackfillRenderer.SampleLuminanceRange(pattern,
            rangeWidth, rangeHeight, TextQuad.FromRect(25, 8, 12, 12));
        Near(1, onlyWhite.Minimum, 1e-6, "白区模糊底范围最小 = 1");
        Near(1, onlyWhite.Maximum, 1e-6, "白区模糊底范围最大 = 1");

        BitmapSource half = BitmapSource.Create(rangeWidth, rangeHeight, 96, 96,
            PixelFormats.Bgra32, null, pattern, rangeWidth * 4);
        half.Freeze();
        var blurLine = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(5, 5, 30, 20),
            TextColor = Rgb.White,
            BackgroundColor = Rgb.Black,
        };
        OcrLuminanceRange[] ranges = OcrBackfillRenderer.SampleBlurRanges(
            OcrBackfillRenderer.BuildBackground(half, new[] { blurLine }, rangeWidth, rangeHeight,
                useSourceBase: true, fillBackground: true, fillStyle: OcrFillStyle.Blur,
                devicePixelRatio: 1.0, OcrBackfillRenderer.ContainerColor())!, new[] { blurLine },
            solidBackgroundFill: false);
        Check.Equal(1, ranges.Length, "模糊底逐行范围数量");
        Check.False(ranges[0].IsEmpty, "模糊回填后该行采到实际背景亮度范围");
        Check.True(ranges[0].Maximum - ranges[0].Minimum > 0.02, "跨黑白模糊底范围有变化");
    }

    private static void OcrTranslationV192Cases()
    {
        var fake = new FakeOcrMeasurer();
        var options = new OcrLayoutOptions
        {
            Translated = true,
            AllowExpandDown = false,
            ImageWidth = 400,
            ImageHeight = 120,
        };

        // ---- 排版：TranslationRect 目标框平移 / 放大，字号上限仍按原框交叉轴 ----
        var horizontal = new OcrTextLine
        {
            Index = 0,
            Text = "Hello",
            Quad = TextQuad.FromRect(10, 20, 100, 24),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        var movedRect = new Rect(0.2, 0.5, 1.0, 1.0);
        OcrLayoutPlan moved = OcrTypographyEngine.Plan("Hi", horizontal.WithTranslationRect(movedRect),
            fake, options);
        Near(30, moved.BlockBounds.X, 1e-6, "TranslationRect 平移目标框 X");
        Near(32, moved.BlockBounds.Y, 1e-6, "TranslationRect 平移目标框 Y");
        Near(100, moved.BlockBounds.Width, 1e-6, "TranslationRect 平移目标框宽");
        Near(24, moved.BlockBounds.Height, 1e-6, "TranslationRect 平移目标框高");
        Check.True(moved.Bounds.Left >= 30 - 0.01 && moved.Bounds.Right <= 130 + 0.01 &&
                   moved.Bounds.Top >= 32 - 0.01 && moved.Bounds.Bottom <= 56 + 0.01,
            $"译文行完全落在平移后的目标框内（{moved.Bounds}）");
        Rect expanded = new(0, 0, 2, 1);
        OcrLayoutPlan wide = OcrTypographyEngine.Plan("Hi", horizontal.WithTranslationRect(expanded),
            fake, options);
        Check.Equal(new Rect(10, 20, 200, 24), wide.BlockBounds, "TranslationRect 宽度扩展 2 倍");

        // 长译文在 1 倍宽度装不下、2 倍宽能放大字号。
        string longText = "WWWWWWWWWW";
        OcrLayoutPlan unitPlan = OcrTypographyEngine.Plan(longText, horizontal, fake, options);
        OcrLayoutPlan widePlan = OcrTypographyEngine.Plan(longText,
            horizontal.WithTranslationRect(expanded), fake, options);
        Check.True(widePlan.FontSize > unitPlan.FontSize + 0.01,
            $"扩展目标框让更长的译文放大字号（{unitPlan.FontSize:0.##} → {widePlan.FontSize:0.##}）");
        Check.Equal(unitPlan.FontSizeCap, widePlan.FontSizeCap,
            "扩展目标框不放大源字号上限（按原框交叉轴估算）");

        // 竖排：目标框变大时上限仍按原框宽度，不随扩展变大。
        var vertical = new OcrTextLine
        {
            Index = 0,
            Text = "vertical",
            Quad = TextQuad.FromRect(20, 20, 24, 96),
            Direction = OcrTextDirection.Vertical,
            TextColor = Rgb.Black,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan verticalUnit = OcrTypographyEngine.Plan("vertical", vertical, fake, options);
        OcrLayoutPlan verticalWide = OcrTypographyEngine.Plan("vertical",
            vertical.WithTranslationRect(new Rect(0, 0, 2.0, 1.0)), fake, options);
        Check.Equal(verticalUnit.FontSizeCap, verticalWide.FontSizeCap,
            "竖排扩展目标框不改变源字号上限");
        Check.Equal(new Rect(20, 20, 48, 96), verticalWide.BlockBounds,
            "竖排目标框映射到宽度 2 倍的目标区域");
        Check.True(verticalWide.Lines.Count > 0 && verticalWide.Lines.All(row =>
                row.Bounds.Left >= 20 - 0.01 && row.Bounds.Right <= 68 + 0.01),
            "竖排目标框内每列都落在扩展后的区域");

        // ---- 空间分析：空白可扩展 / 表格线阻挡 / 透明阻断 / 邻居与失配 / 取消 ----
        using var whiteBmp = new Bitmap(400, 100, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(whiteBmp)) g.Clear(System.Drawing.Color.White);
        OcrImage white = OcrImage.From(whiteBmp);
        var line = new OcrTextLine
        {
            Index = 0,
            Text = "",
            Quad = TextQuad.FromRect(40, 30, 60, 24),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrTranslationSpace? space = OcrTranslationSpace.Analyze(white, new[] { line });
        Check.True(space != null && space.Matches(new[] { line }), "空白图上译文空间可分析且几何匹配");
        if (space != null)
        {
            OcrTranslationSpace.Block block = space.Blocks[0];
            Check.True(block.Areas.Count > 0, "空白图至少找到一块可扩展区域");
            Check.True(block.Reach.Right > 110, $"空白图向右扩展（reach {block.Reach.Right:0.#}）");
            Check.True(block.Reach.Left < 35, $"空白图向左扩展（reach {block.Reach.Left:0.#}）");
            var shifted = new OcrTextLine
            {
                Index = 0,
                Text = "",
                Quad = TextQuad.FromRect(41, 30, 60, 24),
                Direction = OcrTextDirection.Horizontal,
                TextColor = Rgb.Black,
                HasTextColor = true,
                BackgroundColor = Rgb.White,
            };
            Check.False(space.Matches(new[] { shifted }), "行的 quad 变化后空间失效");
        }

        Check.True(OcrTranslationSpace.Analyze(white, new[] { line }, new CancellationToken(true)) == null,
            "取消的分析直接返回 null");

        // 竖表格线挡路：扩展停在黑线左侧。
        using (var ruled = new Bitmap(whiteBmp))
        {
            using (Graphics g = Graphics.FromImage(ruled))
            using (var black = new SolidBrush(System.Drawing.Color.Black))
                g.FillRectangle(black, 220, 0, 2, 100);
            OcrTranslationSpace? ruledSpace = OcrTranslationSpace.Analyze(
                OcrImage.From(ruled), new[] { line });
            Check.True(ruledSpace != null && ruledSpace.Blocks[0].Reach.Right < 220 &&
                       ruledSpace.Blocks[0].Reach.Right > 150,
                $"表格线阻挡横向扩展（reach {ruledSpace?.Blocks[0].Reach.Right:0.#}）");
        }

        // 透明像素挡住扩展：不能把译文画到没有底图保证的透明区。
        using (var transparent = new Bitmap(whiteBmp))
        {
            using (Graphics g = Graphics.FromImage(transparent))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.FillRectangle(new SolidBrush(System.Drawing.Color.FromArgb(0, 0, 0, 0)),
                    200, 0, 4, 100);
            }

            OcrTranslationSpace? transparentSpace = OcrTranslationSpace.Analyze(
                OcrImage.From(transparent), new[] { line });
            Check.True(transparentSpace != null && transparentSpace.Blocks[0].Reach.Right < 202,
                $"透明带阻断横向扩展（reach {transparentSpace?.Blocks[0].Reach.Right:0.#}）");
        }

        // ---- 拟合：文字放大 / 邻居等分 / streaming pending 不借位 / 完成才借 / 缓存 ----
        using (Graphics g = Graphics.FromImage(whiteBmp)) g.Clear(System.Drawing.Color.White);
        white = OcrImage.From(whiteBmp);
        OcrTranslationSpace? fitSpace = OcrTranslationSpace.Analyze(white, new[] { line });
        Check.True(fitSpace != null, "拟合用空间可分析");
        if (fitSpace != null)
        {
            var fitter = new OcrTranslationFitter(fitSpace);
            string fitText = "WWWWWWWWWWWWWW";
            IReadOnlyList<Rect> rects = fitter.Fit(new[] { line }, new[] { fitText }, fake);
            Check.Equal(1, rects.Count, "拟合返回逐单元矩形");
            Rect fitted = rects[0];
            Check.True(!fitted.IsEmpty && (fitted.Width > 1.01 || fitted.Height > 1.01),
                $"空白图上长译文拟合出更大的目标框（{fitted}）");
            OcrLayoutPlan unitLayout = OcrTypographyEngine.Plan(fitText, line, fake, options);
            OcrLayoutPlan fittedPlan = OcrTypographyEngine.Plan(fitText,
                line.WithTranslationRect(fitted), fake, options);
            Check.True(fittedPlan.FontSize > unitLayout.FontSize + 0.02,
                $"拟合后的字号大于原框内字号（{unitLayout.FontSize:0.##} → {fittedPlan.FontSize:0.##}）");
            Rect mapped = OcrProjection.FromQuad(line.Quad, 1, 1).BoundsOf(fitted);
            Check.True(mapped.Left >= -0.01 && mapped.Top >= -0.01 && mapped.Right <= 400.01 &&
                       mapped.Bottom <= 100.01, $"拟合目标框落在图片内（{mapped}）");
            IReadOnlyList<Rect> cached = fitter.Fit(new[] { line }, new[] { fitText }, fake);
            Check.Equal(fitted, cached[0], "同输入再拟合命中行缓存结果一致");
            Check.Equal(0, fitter.Fit(new[] { line }, new[] { fitText }, fake,
                token: new CancellationToken(true)).Count, "取消的拟合返回空");
            var shiftedLine = new OcrTextLine
            {
                Index = 0,
                Text = "",
                Quad = TextQuad.FromRect(45, 30, 60, 24),
                Direction = OcrTextDirection.Horizontal,
                TextColor = Rgb.Black,
                HasTextColor = true,
                BackgroundColor = Rgb.White,
            };
            Check.Equal(0, fitter.Fit(new[] { shiftedLine }, new[] { longText }, fake).Count,
                "几何失配的拟合返回空");
        }

        // 两个邻居：line1 短译文在原框已满格（占位仍是原框），line0 完成才允许借位；line1 未完成时只留等分份额。
        // 上下用黑线、左侧用黑墙封住，只留横向扩展，借位差异才可直接观察。
        using var pairBmp = new Bitmap(400, 100, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(pairBmp))
        {
            g.Clear(System.Drawing.Color.White);
            using var wall = new SolidBrush(System.Drawing.Color.Black);
            g.FillRectangle(wall, 0, 0, 10, 100);
            g.FillRectangle(wall, 0, 26, 400, 2);
            g.FillRectangle(wall, 0, 72, 400, 2);
        }

        OcrImage pairImage = OcrImage.From(pairBmp);
        var line0 = new OcrTextLine
        {
            Index = 0,
            Text = "",
            Quad = TextQuad.FromRect(20, 30, 60, 40),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        var line1 = new OcrTextLine
        {
            Index = 1,
            Text = "",
            Quad = TextQuad.FromRect(120, 30, 60, 40),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrTranslationSpace? pair = OcrTranslationSpace.Analyze(pairImage, new[] { line0, line1 });
        Check.True(pair != null, "双行空间可分析");
        if (pair != null)
        {
            Check.True(pair.Blocks[0].Neighbors.Contains(1) && pair.Blocks[1].Neighbors.Contains(0),
                "相邻行互为邻居");
            var fitter = new OcrTranslationFitter(pair);
            string[] texts = { "WWWWWWWWWWWW", "i" };
            IReadOnlyList<Rect> pending = fitter.Fit(new[] { line0, line1 }, texts, fake,
                new HashSet<int> { 1 });
            IReadOnlyList<Rect> free = fitter.Fit(new[] { line0, line1 }, texts, fake);
            Check.True(!pending[0].IsEmpty && !free[0].IsEmpty, "双行拟合都给左行返回目标框");
            double pendingRight = (pending[0].X + pending[0].Width) * 60 + 20;
            double freeRight = (free[0].X + free[0].Width) * 60 + 20;
            Check.True(pendingRight <= 100.5,
                $"邻居未完成时左行只在等分份额内（右边 {pendingRight:0.##}）");
            Check.True(freeRight > pendingRight + 4,
                $"邻居完成后左行借用空余（未完成 {pending[0]} → 完成 {free[0]}）");
        }

        // ---- 导出图与屏幕同一份拟合：长译文能画到原框右侧 ----
        using (var exportBmp = new Bitmap(240, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(exportBmp))
            {
                g.Clear(System.Drawing.Color.White);
                using var wall = new SolidBrush(System.Drawing.Color.Black);
                g.FillRectangle(wall, 0, 0, 6, 80);
                g.FillRectangle(wall, 0, 22, 240, 2);
                g.FillRectangle(wall, 0, 56, 240, 2);
            }

            byte[] exportPixels = ReadBgra(exportBmp);
            BitmapSource exportSource = BitmapSource.Create(240, 80, 96, 96, PixelFormats.Bgra32,
                null, exportPixels, 240 * 4);
            exportSource.Freeze();
            var exportLine = new OcrTextLine
            {
                Index = 0,
                Text = "WWWWWWWWWWWW",
                Quad = TextQuad.FromRect(30, 30, 40, 20),
                Direction = OcrTextDirection.Horizontal,
                TextColor = Rgb.Black,
                HasTextColor = true,
                BackgroundColor = Rgb.White,
            };
            BitmapSource? translatedImage = OcrImageRenderer.Render(exportSource,
                new[] { exportLine }, new[] { "WWWWWWWWWWWW" }, includeSource: true,
                fillBackground: true, translated: true);
            BitmapSource? sourceImage = OcrImageRenderer.Render(exportSource,
                new[] { exportLine }, new[] { "WWWWWWWWWWWW" }, includeSource: true,
                fillBackground: true, translated: false);
            Check.True(translatedImage != null && sourceImage != null, "译文导出与原图导出都能成图");
            if (translatedImage != null && sourceImage != null)
            {
                Check.True(CountDarkPixels(translatedImage, 72, 26, 228, 54) > 0,
                    "译文导出使用拟合后的扩展框，字画到原 quad 右侧之外");
                Check.Equal(0, CountDarkPixels(sourceImage, 72, 26, 228, 54),
                    "原文导出不触发译文拟合，不越过原框");
            }
        }

        // 译文行命中：扩展后的目标框内也能命中该行。
        var hitLayer = new[] { line.WithTranslationRect(new Rect(0, 0, 2.0, 1.0)) };
        OcrLayoutPlan hitPlan = OcrTypographyEngine.Plan("WWWWWW", hitLayer[0], fake, options);
        var hitPlans = new OcrLayoutPlan?[] { hitPlan };
        System.Windows.Point insideExpanded = new(140, 42);
        var hit = OcrSelectionHitTest.HitTest(new[] { "WWWWWW" }, hitLayer, hitPlans, insideExpanded);
        Check.Equal(0, hit.Line, "扩展目标框区域内的点命中译文单元");

        // ReplaceTexts 保留派生 TranslationRect，渲染快照不丢扩展框。
        var overlay = new TranslationOverlay(new[] { "x" }, hitLayer);
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, new[] { "y" });
        Check.Equal(hitLayer[0].TranslationRect, replaced.Layer[0].TranslationRect,
            "替换译文文本保留 TranslationRect");
    }

    private static void OcrRecognitionRectV192Cases()
    {
        // #3034：识别 / 结果窗底图按选区外接矩形渲染（不加圆角 / 边框 / 阴影），
        // 截图成品导出（Render）仍保持选区形状特效契约。
        using var baseBmp = new Bitmap(12, 12, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(baseBmp)) g.Clear(System.Drawing.Color.FromArgb(20, 90, 160));
        BitmapSource white = CreateBitmapSource(baseBmp);
        var doc = new CaptureDocument(white, new Int32Rect(100, 100, 12, 12), 1.0)
        {
            Area = new Int32Rect(100, 100, 4, 4),
            Style = SelectionStyle.None with
            {
                CornerRadius = 2,
                BorderType = SelectionBorderType.Shadow,
                ShadowWidth = 3,
                BackgroundOpacity = 50,
            },
        };
        BitmapSource styled = doc.Render();
        Check.True(styled.PixelWidth > 4 || styled.PixelHeight > 4,
            "截图成品带阴影留白 / 圆角特效");
        var recognized = new CaptureDocument(white, new Int32Rect(100, 100, 12, 12), 1.0)
        {
            Area = new Int32Rect(100, 100, 4, 4),
            Style = doc.Style,
        };
        BitmapSource rectangular = recognized.RenderRectangular();
        Check.Equal(4, rectangular.PixelWidth, "矩形识别底图宽 = 选区外接矩形宽");
        Check.Equal(4, rectangular.PixelHeight, "矩形识别底图高 = 选区外接矩形高");
        System.Windows.Media.Color corner = Pixel(rectangular, 0, 0);
        Check.Equal((byte)255, corner.A, "矩形识别底图四角不透明（不按圆角裁剪）");
        Check.Equal((byte)20, corner.R, "矩形识别底图是选区原像素");
        Check.Equal((byte)90, corner.G, "矩形识别底图原图 G");
        Check.Equal((byte)160, corner.B, "矩形识别底图原图 B");

        var result = new CaptureResult(new Int32Rect(100, 100, 4, 4), styled,
            PinAppearance.None, false) { RecognitionImage = rectangular };
        Check.True(ReferenceEquals(rectangular, result.RecognitionImage),
            "CaptureResult 保留单独的矩形识别底图");
        Check.True(ReferenceEquals(styled, result.Image), "截图成品图不因识别而改变");
    }

    private static System.Drawing.Color ToDrawing(Rgb rgb) =>
        System.Drawing.Color.FromArgb(rgb.R, rgb.G, rgb.B);

    private static byte[] ReadBgra(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[bitmap.Width * bitmap.Height * 4];
            for (int y = 0; y < bitmap.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(
                    data.Scan0 + y * data.Stride, bytes, y * bitmap.Width * 4, bitmap.Width * 4);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static Rgb PixelRgb(byte[] bgra, int width, int x, int y)
    {
        int at = (y * width + x) * 4;
        return new Rgb(bgra[at + 2], bgra[at + 1], bgra[at]);
    }

    private static BitmapSource CreateBitmapSource(Bitmap bitmap)
    {
        byte[] bytes = ReadBgra(bitmap);
        BitmapSource source = BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96,
            PixelFormats.Bgra32, null, bytes, bitmap.Width * 4);
        source.Freeze();
        return source;
    }

    private static int CountDarkPixels(BitmapSource image, int left, int top, int right, int bottom)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        byte[] bytes = new byte[width * height * 4];
        image.CopyPixels(bytes, width * 4, 0);
        int count = 0;
        for (int y = Math.Max(0, top); y < Math.Min(height, bottom); y++)
        {
            for (int x = Math.Max(0, left); x < Math.Min(width, right); x++)
            {
                int at = (y * width + x) * 4;
                int alpha = bytes[at + 3];
                if (alpha == 0) continue;
                int sum = bytes[at] + bytes[at + 1] + bytes[at + 2];
                if (sum < 300) count++;
            }
        }

        return count;
    }
}
