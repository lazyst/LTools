using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// P3：纯逻辑排版引擎（假度量）+ WPF 真实度量适配 / 几何缓存 / 绘制基准。
/// 覆盖源度量与字号上限、源行槽位均衡折行、16 次二分缩字到 6px、对齐 / 缩进 / 行距 / 源行颜色、
/// 竖排、旋转 / 四边投影、向下扩展边界与相邻间隙、溢出标记不裁剪、设备无关稳定性。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrTypographyCases()
    {
        OcrTypographyMetricCases();
        OcrTypographyAlignmentCases();
        OcrTypographyShrinkAndOverflowCases();
        OcrTypographyVerticalProjectionCases();
        OcrTypographyCacheAndWpfCases();
        OcrLineGeometryAndSourceInkCases();
    }

    private sealed class FakeOcrMeasurer : IOcrTextMeasurer
    {
        public double LineHeightEm { get; init; } = 1.2;

        public OcrTextMetrics Measure(string text, double fontSize, double letterSpacing)
        {
            text ??= "";
            fontSize = Math.Max(1, fontSize);
            if (text.Length == 0)
                return new OcrTextMetrics(0, fontSize * LineHeightEm, 0, 0);
            double width = 0;
            foreach (char c in text) width += Weight(c) * fontSize;
            width += Math.Max(0, letterSpacing) * Math.Max(0, text.Length - 1);
            return new OcrTextMetrics(width, fontSize * LineHeightEm, width, fontSize * 0.75);
        }

        private static double Weight(char c) => c switch
        {
            ' ' => 0.3,
            _ when c >= 0x2e80 => 1.0,
            'W' or 'M' => 0.9,
            'i' or 'l' => 0.3,
            _ => 0.6,
        };
    }

    private static void OcrTypographyMetricCases()
    {
        var fake = new FakeOcrMeasurer();
        var line = new OcrTextLine
        {
            Index = 0,
            Text = "Hello",
            Quad = TextQuad.FromRect(0, 0, 300, 40),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan plan = OcrTypographyEngine.Plan("Hello", line, fake,
            new OcrLayoutOptions { ImageWidth = 300, ImageHeight = 40 });
        Near(40 / 1.2, plan.FontSizeCap, 0.01, "源字号上限 = 行高 40 ÷ 行高 1.2em");
        Check.Equal(1, plan.Lines.Count, "短原文一行放得下");
        Near(plan.FontSizeCap, plan.FontSize, 0.01, "单行原文用源字号上限排满行高");
        OcrTextMetrics natural = fake.Measure("Hello", plan.FontSize, 0);
        Near(2.4 * plan.FontSize, natural.Width, 0.01, "假度量测拉丁字宽 2.4em");
        Near(natural.Width + plan.LetterSpacing * 4, plan.Lines[0].Width, 0.01,
            "原文行宽 = 自然宽 + 撑满行槽的字距");
        Near(plan.Lines[0].Width, plan.Lines[0].PrefixWidths[^1], 0.01,
            "前缀宽度末项 = 行宽（命中 / 选区复用）");
        Check.True(plan.LetterSpacing > 0, "原文单行用字距撑满源行槽位");
        Check.True(plan.TotalArea() > 0 && plan.Lines[0].Bounds.Height > 0, "输出几何有效");

        // 中文 1em、英文 0.6em（i=0.3em）：同一框宽下源字号上限不同，体现中英文混排字宽差。
        var cjkLine = new OcrTextLine
        {
            Index = 0,
            Text = "中中",
            Quad = TextQuad.FromRect(0, 0, 100, 200),
            Direction = OcrTextDirection.Horizontal,
        };
        var latinLine = new OcrTextLine
        {
            Index = 0,
            Text = "iiii",
            Quad = TextQuad.FromRect(0, 0, 100, 200),
            Direction = OcrTextDirection.Horizontal,
        };
        OcrLayoutPlan cjk = OcrTypographyEngine.Plan("中中", cjkLine, fake,
            new OcrLayoutOptions { ImageWidth = 100, ImageHeight = 200 });
        OcrLayoutPlan latin = OcrTypographyEngine.Plan("iiii", latinLine, fake,
            new OcrLayoutOptions { ImageWidth = 100, ImageHeight = 200 });
        Near(50, cjk.FontSizeCap, 0.01, "两个中文字符框宽 100 → 源字号上限 50");
        Near(100 / 1.2, latin.FontSizeCap, 0.01, "四个窄拉丁字符框宽 100 → 源字号上限 83.33");
        Check.True(cjk.FontSizeCap < latin.FontSizeCap, "同一框宽中文比窄拉丁更早触顶（混合字宽）");

        // 源度量从多源行高度 / 宽度 / 墨水厚度中位数估计，行距取源行节奏。
        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = "中文段落",
            Quad = TextQuad.FromRect(0, 0, 200, 80),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(0, 0, 200, 30),
                TextQuad.FromRect(0, 38, 200, 30),
            },
        };
        OcrLayoutPlan paragraphPlan = OcrTypographyEngine.Plan("中文段落", paragraph, fake,
            new OcrLayoutOptions { ImageWidth = 200, ImageHeight = 80 });
        Near(25, paragraphPlan.SourceMetrics.FontSizeCap, 0.01, "段落源字号上限按源行高 30/1.2 = 25");
        Near(25 * 0.75, paragraphPlan.SourceMetrics.InkThickness, 0.01, "源墨水厚度 = 字号 × 0.75em");
        Near(38, paragraphPlan.SourceMetrics.LineAdvance, 0.01, "源行距节奏 = 行顶差 38");
        Near(0.75, paragraphPlan.SourceMetrics.InkHeightEm, 0.001, "墨水高度 em 由度量中位数得到");

        // 译文模式的源字号上限只由源行高度决定，不随译文长短变化；长译文靠折行 + 二分缩字收敛。
        var capLine = new OcrTextLine
        {
            Index = 0,
            Text = "原文",
            Quad = TextQuad.FromRect(0, 0, 120, 48),
            Direction = OcrTextDirection.Horizontal,
        };
        OcrLayoutPlan shortTranslation = OcrTypographyEngine.Plan("短", capLine, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 120, ImageHeight = 48 });
        OcrLayoutPlan longTranslation = OcrTypographyEngine.Plan(new string('中', 30), capLine, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 120, ImageHeight = 48 });
        Near(40, shortTranslation.FontSizeCap, 0.01, "译文源字号上限 = 源行高 48 ÷ 1.2 = 40");
        Near(shortTranslation.FontSizeCap, longTranslation.FontSizeCap, 0.001,
            "长译文不改变源字号上限");
        Check.True(longTranslation.ScaleSteps > 0 && longTranslation.FontSize < longTranslation.FontSizeCap,
            $"长译文在源字号上限下二分缩字（{longTranslation.FontSizeCap:0.##} → {longTranslation.FontSize:0.##}，{longTranslation.ScaleSteps} 次）");
        Check.False(longTranslation.Overflowed, "缩字后长译文不溢出");
        Check.Equal(new string('中', 30), string.Concat(longTranslation.Lines.Select(l => l.Text)),
            "长译文折行保留完整文本");
    }

    private static void OcrTypographyAlignmentCases()
    {
        var fake = new FakeOcrMeasurer();
        var red = new Rgb(210, 30, 30);
        var blue = new Rgb(30, 50, 210);

        static OcrTextLine ParagraphLine(TextQuad q1, TextQuad q2, Rgb c1, Rgb c2) => new()
        {
            Index = 0,
            Text = "中文段落",
            Quad = TextQuad.FromRect(0, 0, 200, 80),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
            SourceLineQuads = new[] { q1, q2 },
            SourceLineTextColors = new Rgb?[] { c1, c2 },
            TextColor = c1,
            BackgroundColor = Rgb.White,
        };

        // 居中：两行左右都缩进且关于中线对称。
        OcrTextLine centered = ParagraphLine(
            TextQuad.FromRect(40, 0, 120, 30), TextQuad.FromRect(20, 38, 160, 30), red, blue);
        OcrLayoutPlan centerPlan = OcrTypographyEngine.Plan("短", centered, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 200, ImageHeight = 80 });
        Check.Equal(OcrTextAlignment.Center, centerPlan.Alignment, "从源行几何推断居中对齐");
        Check.Equal(1, centerPlan.Lines.Count, "短译文一行");
        Near((200 - 25.0) / 2, centerPlan.Lines[0].Bounds.Left, 0.01, "居中行落在框正中");
        Check.False(centerPlan.Overflowed, "居中单行不溢出");

        // 右对齐：两行都贴右边界。
        OcrTextLine right = ParagraphLine(
            TextQuad.FromRect(50, 0, 150, 30), TextQuad.FromRect(30, 38, 170, 30), red, blue);
        OcrLayoutPlan rightPlan = OcrTypographyEngine.Plan("短", right, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 200, ImageHeight = 80 });
        Check.Equal(OcrTextAlignment.Right, rightPlan.Alignment, "从源行几何推断右对齐");
        Near(200 - 25, rightPlan.Lines[0].Bounds.Left, 0.01, "右对齐行贴右边界");

        // 左对齐 + 首行缩进：首行源行缩进 20、第二行从 0 起；按源行槽位折行并保留逐源行颜色 / 行距。
        var red2 = new Rgb(190, 20, 20);
        var blue2 = new Rgb(20, 40, 190);
        OcrTextLine left = ParagraphLine(
            TextQuad.FromRect(20, 0, 140, 30), TextQuad.FromRect(0, 38, 180, 30), red2, blue2);
        const string content = "测试文本很长的一行字";
        OcrLayoutPlan leftPlan = OcrTypographyEngine.Plan(content, left, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 200, ImageHeight = 80 });
        Check.Equal(OcrTextAlignment.Left, leftPlan.Alignment, "只有首行缩进时推断左对齐");
        Near(20, leftPlan.SourceMetrics.FirstLineIndent, 0.01, "首行缩进 = 首行源行左边 20");
        Check.Equal(2, leftPlan.Lines.Count, "源行槽位均衡折成 2 行");
        Check.Equal("测试文本", leftPlan.Lines[0].Text, "第一行占 4 个中文字（贴合首行槽位）");
        Check.Equal("很长的一行字", leftPlan.Lines[1].Text, "第二行接完剩余 6 字");
        Near(20, leftPlan.Lines[0].Transform.Map(0, 0).X, 0.01, "第一行保留首行缩进 x=20");
        Near(0, leftPlan.Lines[1].Transform.Map(0, 0).X, 0.01, "第二行回到左边界 x=0");
        Near(0, leftPlan.Lines[0].Transform.Map(0, 0).Y, 0.01, "第一行对齐首行槽位顶");
        Near(38, leftPlan.Lines[1].Transform.Map(0, 0).Y, 0.01, "第二行沿源行距 38 排");
        Check.Equal(red2, leftPlan.Lines[0].TextColor, "第一行用第一源行的字色");
        Check.Equal(blue2, leftPlan.Lines[1].TextColor, "第二行用第二源行的字色（不混色）");
        Near(38, leftPlan.LineAdvance, 0.01, "段落行距保持源行节奏");
        Near(30, leftPlan.Lines[0].Height, 0.01, "行高 = 字号 25 × 1.2");
    }

    private static void OcrTypographyShrinkAndOverflowCases()
    {
        var fake = new FakeOcrMeasurer();
        var line = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(0, 0, 100, 50),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        string thirty = new('中', 30);
        OcrLayoutPlan shrunk = OcrTypographyEngine.Plan(thirty, line, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 100, ImageHeight = 50 });
        Check.True(shrunk.FontSize > 6 && shrunk.FontSize < shrunk.FontSizeCap - 0.01,
            $"超宽译文二分缩小但不触底（cap {shrunk.FontSizeCap:0.##} → {shrunk.FontSize:0.##}）");
        Check.True(shrunk.ScaleSteps is > 0 and <= OcrTypographyEngine.MaxScaleSteps,
            $"二分缩字次数在 1..16（实际 {shrunk.ScaleSteps}）");
        Check.False(shrunk.Overflowed, "缩到合适字号后不溢出");
        Check.True(shrunk.Lines.Count >= 2, $"折成多行（{shrunk.Lines.Count} 行）");
        Check.Equal(thirty, string.Concat(shrunk.Lines.Select(l => l.Text)), "折行保留全部 30 字");
        double maxLineWidth = shrunk.Lines.Max(l => l.Width);
        Check.True(maxLineWidth <= 100 + 0.3, $"每行不超框宽（最大 {maxLineWidth:0.##}）");

        // 最小 6px 也放不下：不裁剪、保留完整文本并标 Overflowed。
        var tight = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(0, 0, 60, 16),
            Direction = OcrTextDirection.Horizontal,
        };
        string forty = new('中', 40);
        OcrLayoutPlan over = OcrTypographyEngine.Plan(forty, tight, fake,
            new OcrLayoutOptions
            {
                Translated = true, ImageWidth = 60, ImageHeight = 16, AllowExpandDown = false,
            });
        Check.True(over.Overflowed, "6px 最小字号仍放不下 → Overflowed=true");
        Near(6, over.FontSize, 0.001, "缩字下限 6px");
        Check.Equal(OcrTypographyEngine.MaxScaleSteps, over.ScaleSteps, "最多 16 次二分");
        Check.Equal(forty, string.Concat(over.Lines.Select(l => l.Text)), "溢出时仍保留完整可复制文本");
        Check.True(over.Lines.Count == 4, $"按 10 字/行折成 4 行（实际 {over.Lines.Count}）");
        Check.True(over.Bounds.Height >= over.Lines.Sum(l => l.Height), "溢出时计划几何仍含全部行（无裁剪）");

        // 向下扩展：允许扩到相邻内容之前；扩展后不溢出。
        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = "A",
            Quad = TextQuad.FromRect(0, 0, 80, 20),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
        };
        string thirtyCjk = new('中', 30);
        OcrLayoutPlan expanded = OcrTypographyEngine.Plan(thirtyCjk, paragraph, fake,
            new OcrLayoutOptions
            {
                Translated = true,
                ImageWidth = 300,
                ImageHeight = 300,
                AvoidRects = new[] { new Rect(0, 24, 80, 10) },
                ExpansionGap = 1,
            });
        Check.True(expanded.Expanded, "6px 放不下 → 段落区向下扩展");
        Check.False(expanded.Overflowed, "扩展后容纳全文不标溢出");
        Near(6, expanded.FontSize, 0.001, "扩展时仍守 6px 下限");
        Check.True(expanded.ExpandedHeight >= 21.5 && expanded.ExpandedHeight <= 23.01,
            $"扩展高度停在相邻段 / 间隙之前（{expanded.ExpandedHeight:0.##}）");
        Check.Equal(thirtyCjk, string.Concat(expanded.Lines.Select(l => l.Text)), "扩展后文本完整");
        Check.True(expanded.Lines.Count == 3, $"30 字按 13 字/行折 3 行（实际 {expanded.Lines.Count}）");

        OcrLayoutPlan limited = OcrTypographyEngine.Plan(thirtyCjk, paragraph, fake,
            new OcrLayoutOptions
            {
                Translated = true,
                ImageWidth = 300,
                ImageHeight = 300,
                AvoidRects = new[] { new Rect(0, 18, 80, 10) },
                ExpansionGap = 1,
            });
        Check.True(limited.Overflowed, "相邻段太近（扩展前已无间隙）→ 标 Overflowed");
        Check.Equal(thirtyCjk, string.Concat(limited.Lines.Select(l => l.Text)), "放不下也不静默裁剪");

        OcrLayoutPlan imageBound = OcrTypographyEngine.Plan(thirtyCjk, paragraph, fake,
            new OcrLayoutOptions
            {
                Translated = true, ImageWidth = 80, ImageHeight = 21, ExpansionGap = 1,
            });
        Check.True(imageBound.Overflowed, "扩展受图片边界限制：21px 不够容纳 3 行 → Overflowed");
        Check.Equal(thirtyCjk, string.Concat(imageBound.Lines.Select(l => l.Text)), "图片边界外也保留全文");
    }

    private static void OcrTypographyVerticalProjectionCases()
    {
        var fake = new FakeOcrMeasurer();
        var vertical = new OcrTextLine
        {
            Index = 0,
            Text = "竖排ab。",
            Quad = TextQuad.FromRect(100, 40, 30, 200),
            Direction = OcrTextDirection.Vertical,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan plan = OcrTypographyEngine.Plan("竖排ab。", vertical, fake,
            new OcrLayoutOptions { ImageWidth = 300, ImageHeight = 500 });
        Check.Equal(OcrTextDirection.Vertical, plan.Direction, "竖排方向保留");
        Check.Equal(5, plan.Lines.Count, "竖排每个字（grapheme）一个格");
        Check.True(plan.Lines.Any(l => l.Rotated), "竖排拉丁字母旋转 90°");
        Check.True(plan.Lines.Any(l => !l.Rotated), "竖排中文不旋转");
        Check.Equal('\ufe12', plan.Lines[^1].Text[0], "竖排句号换成竖排标点 U+FE12");
        Check.True(plan.Lines.All(l => double.IsFinite(l.Bounds.X) && l.Bounds.Width > 0 &&
                                       l.Bounds.Height > 0), "竖排字格几何有效");
        Check.Equal(5, plan.Lines.Sum(l => l.Length), "竖排字格覆盖全部源字符");
        Check.True(plan.FontSize <= plan.FontSizeCap + 0.01, "竖排字号不超过源上限");
        Check.Equal('\ufe10', OcrTypographyEngine.VerticalDisplayText("，", out bool commaRotated)[0],
            "竖排逗号换 U+FE10");
        Check.False(commaRotated, "竖排标点不旋转");
        OcrTypographyEngine.VerticalDisplayText("a", out bool latinRotated);
        Check.True(latinRotated, "竖排拉丁旋转");
        OcrTypographyEngine.VerticalDisplayText("中", out bool cjkRotated);
        Check.False(cjkRotated, "竖排中文不旋转");

        // 四边投影：源矩形 (0,0,w,h) → 任意顺时针四点，再取投影的仿射 / 透视体现。
        var perspective = TextQuad.FromPoints(
            new Point(10, 10), new Point(120, 20), new Point(90, 80), new Point(20, 50));
        Point[] source = { new(0, 0), new(100, 0), new(100, 50), new(0, 50) };
        Check.True(OcrProjection.TryQuadToQuad(source, perspective.Points,
            out OcrProjection projection), "四边投影单应矩阵可解");
        for (int i = 0; i < 4; i++)
        {
            Point mapped = projection.Map(source[i]);
            Near(perspective.Points[i].X, mapped.X, 1e-6, $"投影角点 {i} X");
            Near(perspective.Points[i].Y, mapped.Y, 1e-6, $"投影角点 {i} Y");
        }

        OcrProjection rectProjection = OcrProjection.FromQuad(TextQuad.FromRect(10, 20, 100, 40),
            100, 40);
        Point p0 = rectProjection.Map(0, 0), p1 = rectProjection.Map(100, 40);
        Near(10, p0.X, 1e-6, "矩形投影左上 X");
        Near(20, p0.Y, 1e-6, "矩形投影左上 Y");
        Near(110, p1.X, 1e-6, "矩形投影右下 X");
        Near(60, p1.Y, 1e-6, "矩形投影右下 Y");

        // aspectFitQuadTransform 等价：等比放进目标 quad，受最大缩放限制并按对齐方式居中。
        bool fitted = OcrProjection.TryAspectFit(TextQuad.FromRect(10, 20, 100, 60), 50, 30, 1,
            OcrTextAlignment.Center, alignTop: false, out OcrProjection fit, out double scale);
        Check.True(fitted, "aspectFit 可计算");
        Near(1, scale, 1e-6, "aspectFit 受最大缩放 1 限制");
        Point fitTopLeft = fit.Map(0, 0), fitBottomRight = fit.Map(50, 30);
        Near(35, fitTopLeft.X, 1e-6, "居中 aspectFit 左边留白 25");
        Near(35, fitTopLeft.Y, 1e-6, "垂直居中留白 15");
        Near(85, fitBottomRight.X, 1e-6, "居中 aspectFit 右边对齐");
        Near(65, fitBottomRight.Y, 1e-6, "垂直居中底部");
        OcrProjection.TryAspectFit(TextQuad.FromRect(10, 20, 100, 60), 50, 30, 1,
            OcrTextAlignment.Right, alignTop: true, out OcrProjection rightFit, out _);
        Near(60, rightFit.Map(0, 0).X, 1e-6, "右对齐 aspectFit 贴右边");
        Near(20, rightFit.Map(0, 0).Y, 1e-6, "顶对齐 aspectFit 贴顶边");

        // 旋转 quad：布局仍完整、变换为有限值且落点在旋转框附近。
        double angle = 30 * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        Point Rotate(double x, double y) => new(150 + x * cos - y * sin, 100 + x * sin + y * cos);
        var rotated = new OcrTextLine
        {
            Index = 0,
            Text = "Rotated Text",
            Quad = TextQuad.FromPoints(Rotate(-90, -20), Rotate(90, -20), Rotate(90, 20), Rotate(-90, 20)),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
        };
        Check.Equal(OcrTextDirection.Horizontal, rotated.Quad.Direction, "30° 旋转长条仍为横排");
        OcrLayoutPlan rotatedPlan = OcrTypographyEngine.Plan("Rotated Text", rotated, fake,
            new OcrLayoutOptions { ImageWidth = 300, ImageHeight = 200 });
        Check.True(rotatedPlan.Lines.Count > 0, "旋转文本有排版行");
        Check.Equal("Rotated Text", string.Concat(rotatedPlan.Lines.Select(l => l.Text)),
            "旋转文本保留完整内容");
        foreach (OcrLayoutLine row in rotatedPlan.Lines)
        {
            Point origin = row.Transform.Map(0, 0);
            Check.True(double.IsFinite(origin.X) && double.IsFinite(origin.Y) &&
                       row.Bounds.Width > 0 && row.Bounds.Height > 0, "旋转行变换有限且几何有效");
        }

        // 断行 / 字号与设备无关：同一请求重复规划一致，图片更大但足够容纳时结果不变。
        OcrLayoutPlan stable1 = OcrTypographyEngine.Plan(thirtyForStability(), paragraphLineForStability(),
            fake, new OcrLayoutOptions { Translated = true, ImageWidth = 160, ImageHeight = 80 });
        OcrLayoutPlan stable2 = OcrTypographyEngine.Plan(thirtyForStability(), paragraphLineForStability(),
            fake, new OcrLayoutOptions { Translated = true, ImageWidth = 160, ImageHeight = 80 });
        OcrLayoutPlan stable3 = OcrTypographyEngine.Plan(thirtyForStability(), paragraphLineForStability(),
            fake, new OcrLayoutOptions { Translated = true, ImageWidth = 800, ImageHeight = 400 });
        Check.Equal(stable1.Lines.Count, stable2.Lines.Count, "重复规划断行一致");
        Near(stable1.FontSize, stable2.FontSize, 1e-9, "重复规划字号一致");
        Check.Equal(string.Join("|", stable1.Lines.Select(l => l.Text)),
            string.Join("|", stable3.Lines.Select(l => l.Text)), "画布设备尺寸放大不改变断行");
        Near(stable1.FontSize, stable3.FontSize, 1e-9, "画布设备尺寸放大不改变字号");
    }

    private static string thirtyForStability() => new('中', 12);

    private static OcrTextLine paragraphLineForStability() => new()
    {
        Index = 0,
        Text = "A",
        Quad = TextQuad.FromRect(0, 0, 160, 80),
        Direction = OcrTextDirection.Horizontal,
    };

    private static void OcrTypographyCacheAndWpfCases()
    {
        var cache = new OcrLruCache<int, string>(2);
        Check.Equal("1", cache.GetOrAdd(1, _ => "1"), "LRU 首次未命中并写入");
        Check.Equal("2", cache.GetOrAdd(2, _ => "2"), "LRU 第二项写入");
        Check.Equal("1", cache.GetOrAdd(1, _ => "never"), "LRU 命中返回旧值");
        Check.Equal("3", cache.GetOrAdd(3, _ => "3"), "LRU 第三项写入并淘汰最久未用");
        Check.Equal(2, cache.Count, "LRU 容量保持 2");
        Check.Equal("1", cache.GetOrAdd(1, _ => "1"), "LRU 保留最近用过的 1");
        Check.Equal("1", cache.GetOrAdd(1, _ => "1"), "LRU 再次命中");
        Check.Equal("3", cache.GetOrAdd(3, _ => "3"), "LRU 保留新写入的 3");
        Check.True(cache.Hits > 0 && cache.Misses > 0, "LRU 统计命中 / 未命中");
        cache.Clear();
        Check.Equal(0, cache.Count, "LRU Clear 清空");

        // 真实 WPF 度量适配：中文比窄拉丁宽；真实排版基准有限且不慢；绘制第二次命中几何缓存。
        OcrTextMetrics cjk = OcrTextPaint.Measurer.Measure("中", 24, 0);
        OcrTextMetrics latin = OcrTextPaint.Measurer.Measure("i", 24, 0);
        Check.True(cjk.Width > latin.Width && cjk.Height > 0 && cjk.InkHeight > 0,
            $"WPF 真实度量中文宽于窄拉丁（中 {cjk.Width:0.0} vs i {latin.Width:0.0}）");

        var line = new OcrTextLine
        {
            Index = 0,
            Text = "源行原文 Example",
            Quad = TextQuad.FromRect(0, 0, 260, 90),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(0, 0, 260, 40),
                TextQuad.FromRect(0, 50, 260, 40),
            },
        };
        var watch = Stopwatch.StartNew();
        OcrLayoutPlan plan = OcrTextPaint.Plan(
            "这是真实 WPF 度量的译文 Mixed 123，需要折行且不裁剪。", line,
            translated: true, imageWidth: 260, imageHeight: 90);
        watch.Stop();
        Check.True(plan.Lines.Count > 0, "真实 WPF 度量能产出排版行");
        Check.True(plan.FontSize > 0 && plan.FontSize <= plan.FontSizeCap + 0.01,
            "真实 WPF 排版字号不超过源字号上限");
        Check.True(plan.ScaleSteps <= OcrTypographyEngine.MaxScaleSteps, "真实 WPF 排版二分不超 16 次");
        Check.True(plan.Lines.All(l => double.IsFinite(l.Width) && double.IsFinite(l.Height) &&
                                       l.Width > 0 && l.Height > 0),
            "真实 WPF 排版行尺寸有限为正");
        Check.True(watch.ElapsedMilliseconds < 10000,
            $"真实度量排版基准耗时在宽限内（{watch.ElapsedMilliseconds} ms）");

        int hitsBefore = OcrTextPaint.GeometryCacheHits;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            OcrTextPaint.Paint(dc, plan);
            OcrTextPaint.Paint(dc, plan);
        }

        Check.True(OcrTextPaint.GeometryCacheHits > hitsBefore,
            $"第二次绘制命中字形 / 投影几何缓存（{hitsBefore} → {OcrTextPaint.GeometryCacheHits}）");

        // 四边投影几何路径：非仿射投影也能构造字形轮廓（不依赖 DrawText / 不裁剪）。
        var perspective = TextQuad.FromPoints(
            new Point(10, 10), new Point(170, 20), new Point(150, 90), new Point(20, 70));
        var projectedLine = new OcrTextLine
        {
            Index = 0,
            Text = "透视投影",
            Quad = perspective,
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
        };
        OcrLayoutPlan projectedPlan = OcrTextPaint.Plan("透视投影", projectedLine, translated: false,
            imageWidth: 200, imageHeight: 120);
        Check.True(projectedPlan.Lines.Count > 0, "透视投影排版有行");
        OcrProjection rowTransform = projectedPlan.Lines[0].Transform;
        Check.False(rowTransform.IsAffine, "透视投影行变换为非仿射单应");
        var projectedVisual = new DrawingVisual();
        using (DrawingContext dc = projectedVisual.RenderOpen())
        {
            OcrTextPaint.Paint(dc, projectedPlan);
        }

        Check.True(OcrTextPaint.GeometryCacheMisses > 0, "几何缓存统计未命中");
    }

    private static void OcrLineGeometryAndSourceInkCases()
    {
        // 近水平小倾角拉平（Snow Shot alignSmallTilts）：多数邻域行已对齐时把倾角行拉成水平矩形。
        TextQuad tilted = TextQuad.FromPoints(
            new Point(5, 6), new Point(409, 3), new Point(410, 29), new Point(6, 32));
        TextQuad[] quads =
        {
            tilted,
            TextQuad.FromRect(5, 32, 405, 23),
            TextQuad.FromRect(5, 57, 405, 24),
            TextQuad.FromRect(5, 82, 405, 24),
        };
        TextQuad[] aligned = OcrLineGeometry.PrepareDetectedLineGeometry(quads, 722, 182);
        Check.True(Math.Abs(aligned[0].TopLeft.Y - aligned[0].TopRight.Y) < 1e-6 &&
                   Math.Abs(aligned[0].BottomLeft.Y - aligned[0].BottomRight.Y) < 1e-6,
            "小倾角行在多数邻域对齐时拉平成水平矩形");
        Check.Equal(OcrTextDirection.Horizontal, aligned[0].Direction, "拉平后仍判横排");
        Near(404.01, OcrProjection.QuadSize(aligned[0]).Width, 0.05, "拉平保持水平边长");
        Near(26.02, OcrProjection.QuadSize(aligned[0]).Height, 0.05, "拉平保持行厚");
        Check.Equal(quads[1], aligned[1], "原本水平的邻域行不被改写");

        // 贴边（被图像边界裁过）与倾角 > 5° 的行保持原样。
        TextQuad clipped = TextQuad.FromPoints(
            new Point(0, 100), new Point(404, 103), new Point(405, 129), new Point(1, 132));
        TextQuad steep = TextQuad.FromPoints(
            new Point(5, 140), new Point(405, 185), new Point(404, 211), new Point(4, 166));
        TextQuad[] untouched = OcrLineGeometry.PrepareDetectedLineGeometry(
            new[] { clipped, steep, TextQuad.FromRect(5, 32, 405, 23), TextQuad.FromRect(5, 57, 405, 24),
                TextQuad.FromRect(5, 82, 405, 24) }, 722, 182);
        Check.Equal(clipped, untouched[0], "贴边行不参与拉平");
        Check.Equal(steep, untouched[1], "倾角超过 5° 的行不拉平");

        // 源图墨迹外接框：白底黑块量出实际墨迹范围。
        const int width = 80, height = 40;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 4;
                bool ink = x >= 10 && x < 50 && y >= 12 && y < 28;
                byte v = ink ? (byte)0 : (byte)255;
                pixels[at] = v;
                pixels[at + 1] = v;
                pixels[at + 2] = v;
                pixels[at + 3] = 255;
            }
        }

        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, width * 4);
        source.Freeze();
        Rect measuredInk = OcrPalette.MeasureInkBounds(OcrImage.FromBitmapSource(source),
            TextQuad.FromRect(0, 0, width, height), Rgb.White, Rgb.Black);
        Near(10, measuredInk.Left, 0.01, "墨迹框左 = 黑块左");
        Near(12, measuredInk.Top, 0.01, "墨迹框上 = 黑块上");
        Near(40, measuredInk.Width, 0.01, "墨迹框宽 = 黑块宽");
        Near(16, measuredInk.Height, 0.01, "墨迹框高 = 黑块高");

        // 单行原文按源墨迹 + 假度量定字号 / 垂直居中 / 字距撑满。
        var fake = new FakeOcrMeasurer();
        var synthetic = new OcrTextLine
        {
            Index = 0,
            Text = "Hello",
            Quad = TextQuad.FromRect(0, 0, 200, 40),
            Direction = OcrTextDirection.Horizontal,
            SourceInkBounds = new Rect(5, 8, 120, 15),
        };
        OcrLayoutPlan syntheticPlan = OcrTypographyEngine.Plan("Hello", synthetic, fake,
            new OcrLayoutOptions { ImageWidth = 200, ImageHeight = 40 });
        Near(20, syntheticPlan.FontSizeCap, 0.01, "源墨迹高 15 ÷ glyph 墨高 0.75em = 20px");
        Near(20, syntheticPlan.FontSize, 0.01, "单行原文用源墨迹字号上限");
        Near(18, syntheticPlan.LetterSpacing, 0.01, "字距按 1/64px 向下取整撑满源墨迹宽");
        Near(120, syntheticPlan.Lines[0].Width, 0.01, "撑满后行宽 = 源墨迹宽");
        Point origin = syntheticPlan.Lines[0].Transform.Map(0, 0);
        Near(5, origin.X, 0.01, "左对齐到源墨迹左");
        Near(3.5, origin.Y, 0.01, "垂直居中到源墨迹中线");

        // 报告样例 11 行（文本 / quad / 原图墨迹框内联）：WPF 真实度量下字号约 14–17px、不溢出。
        (string Text, TextQuad Quad, Rect Ink)[] sample =
        {
            ("DeepSeek V4.1 Flash auto/deepseek-v4.1-flash",
                TextQuad.FromPoints(new Point(5, 6), new Point(409, 3), new Point(410, 29), new Point(6, 32)),
                new Rect(5.2, 6.7, 393.2, 17.6)),
            ("商汤 DeepSeek V4.1 Flash·免费(关闭)、OpenCode Zen Free DeepSeek V4.1 Flash Free·免费(关闭)",
                TextQuad.FromRect(6, 32, 697, 23), new Rect(4, 5, 690, 18)),
            ("WorkBuddy", TextQuad.FromRect(6, 57, 87, 24), new Rect(4, 6, 81, 16)),
            ("剩余8.2/ 7,860积分", TextQuad.FromRect(355, 57, 152, 23), new Rect(5, 5, 145, 15)),
            ("WorkBuddy Al", TextQuad.FromRect(4, 82, 109, 24), new Rect(6, 6, 99, 16)),
            ("剩余158.78/820积分",
                TextQuad.FromPoints(new Point(354, 82), new Point(520, 80), new Point(521, 103), new Point(355, 105)),
                new Rect(5.2, 5.2, 159.2, 16.6)),
            ("OpenCode Go",
                TextQuad.FromPoints(new Point(4, 107), new Point(112, 105), new Point(113, 129), new Point(5, 131)),
                new Rect(5.4, 7.2, 99, 15.2)),
            ("剩余 5h 100%·7d 91%·本月 92%",
                TextQuad.FromPoints(new Point(355, 109), new Point(600, 107), new Point(601, 127), new Point(356, 129)),
                new Rect(4.2, 3.1, 238.2, 16.6)),
            ("Token", TextQuad.FromRect(4, 131, 52, 25), new Rect(6, 7, 40, 12)),
            ("剩余≈3.7M/16M4/5个账号", TextQuad.FromRect(357, 134, 222, 20), new Rect(3, 3, 217, 15)),
            ("近7天已省$0", TextQuad.FromRect(3, 157, 112, 24), new Rect(7, 5, 101, 15)),
        };
        foreach ((string text, TextQuad quad, Rect ink) in sample)
        {
            var line = new OcrTextLine
            {
                Index = 0,
                Text = text,
                Quad = quad,
                Direction = OcrTextDirection.Horizontal,
                SourceInkBounds = ink,
                TextColor = Rgb.Black,
                BackgroundColor = Rgb.White,
            };
            OcrLayoutPlan plan = OcrTextPaint.Plan(text, line, translated: false,
                imageWidth: 722, imageHeight: 182);
            Check.True(plan.FontSize >= 13.5 && plan.FontSize <= 17.8,
                $"样例字号在 14–17px 附近（{plan.FontSize:0.##}px，{text[..Math.Min(8, text.Length)]}）");
            Check.False(plan.Overflowed, $"样例不溢出（{text[..Math.Min(8, text.Length)]}）");
            Check.Equal(1, plan.Lines.Count, $"样例单行保持单行（{text[..Math.Min(8, text.Length)]}）");
            Rect bounds = plan.Bounds, box = quad.Bounds;
            Check.True(bounds.Left >= box.Left - 1 && bounds.Top >= box.Top - 1 &&
                       bounds.Right <= box.Right + 1 && bounds.Bottom <= box.Bottom + 1,
                $"样例 bounds 落在原行框内（{text[..Math.Min(8, text.Length)]}）");
        }

        OcrLayoutPlan footer = OcrTextPaint.Plan(sample[10].Text, new OcrTextLine
        {
            Index = 0, Text = sample[10].Text, Quad = sample[10].Quad,
            Direction = OcrTextDirection.Horizontal, SourceInkBounds = sample[10].Ink,
            TextColor = Rgb.Black, BackgroundColor = Rgb.White,
        }, translated: false, imageWidth: 722, imageHeight: 182);
        Check.True(footer.FontSize < 18.5, "底行不再放大到 18.9px");
    }

    private static double TotalArea(this OcrLayoutPlan plan) =>
        plan.Lines.Count == 0 ? plan.Bounds.Width * plan.Bounds.Height : plan.Lines.Sum(l => l.Width * l.Height);
}

