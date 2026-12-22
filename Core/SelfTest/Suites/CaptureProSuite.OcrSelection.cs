using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// B4 文本划选命中：命中 / 绘制 / 选区 / 复制共用同一份排版几何与坐标换算。
/// 覆盖合并行、多列同一视觉行、字符中心 / 行首尾、缩放 / DPR / 画布偏移、
/// 拖动跨行、Shift 扩展、双击整行、译文框选与夹取。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrSelectionHitCases()
    {
        var fake = new FakeOcrMeasurer();

        OcrTextLine Line(string text, Rect quad, OcrTextDirection direction = OcrTextDirection.Horizontal) => new()
        {
            Index = 0,
            Text = text,
            Quad = TextQuad.FromRect(quad.X, quad.Y, quad.Width, quad.Height),
            Direction = direction,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };

        OcrLayoutPlan Plan(string text, OcrTextLine line, int width, int height) =>
            OcrTypographyEngine.Plan(text, line, fake,
                new OcrLayoutOptions { ImageWidth = width, ImageHeight = height });

        Point CharCenter(OcrLayoutLine row, int local)
        {
            double x = row.PrefixWidths.Length > 1
                ? (row.PrefixWidths[Math.Clamp(local, 0, row.PrefixWidths.Length - 2)] +
                   row.PrefixWidths[Math.Clamp(local + 1, 1, row.PrefixWidths.Length - 1)]) / 2
                : row.Width / 2;
            return row.Transform.Map(new Point(x, row.Height / 2));
        }

        // ---- 坐标换算集中一处：文档（源图像素）↔ 画布局部 DIP ↔ 屏幕物理像素 ----
        Point document = new(123.4, 56.7);
        var originDip = new Point(43.2, 122.4);
        foreach (double zoom in new[] { 0.8, 1.0, 1.25, 2.0 })
        {
            Point canvas = OcrCanvasCoordinates.DocumentToCanvas(document, zoom);
            Near(document.X * zoom, canvas.X, 1e-9, $"zoom {zoom} 文档→画布 X");
            Near(document.Y * zoom, canvas.Y, 1e-9, $"zoom {zoom} 文档→画布 Y");
            Point roundTrip = OcrCanvasCoordinates.CanvasToDocument(canvas, zoom);
            Near(document.X, roundTrip.X, 1e-9, $"zoom {zoom} 画布→文档 X 往返");
            Near(document.Y, roundTrip.Y, 1e-9, $"zoom {zoom} 画布→文档 Y 往返");
            var rect = new Rect(10, 20, 30, 40);
            Rect scaled = OcrCanvasCoordinates.DocumentToCanvas(rect, zoom);
            Near(30 * zoom, scaled.Width, 1e-9, $"zoom {zoom} 矩形宽按缩放");
            Near(40 * zoom, scaled.Height, 1e-9, $"zoom {zoom} 矩形高按缩放");
            Rect rectBack = OcrCanvasCoordinates.CanvasToDocument(scaled, zoom);
            Near(rect.X, rectBack.X, 1e-9, $"zoom {zoom} 矩形往返 X");
            Near(rect.Width, rectBack.Width, 1e-9, $"zoom {zoom} 矩形往返宽");

            foreach (double dpr in new[] { 1.0, 1.25, 1.5, 2.0 })
            {
                Point physical = OcrCanvasCoordinates.DocumentToPhysical(document, dpr, zoom, originDip);
                Point expectedDip = new(originDip.X + document.X * zoom, originDip.Y + document.Y * zoom);
                Point dipFromPhysical = OcrCanvasCoordinates.PhysicalToDip(physical, dpr);
                Near(expectedDip.X, dipFromPhysical.X, 1e-9, $"zoom {zoom} dpr {dpr} 物理→DIP X");
                Near(expectedDip.Y, dipFromPhysical.Y, 1e-9, $"zoom {zoom} dpr {dpr} 物理→DIP Y");
                Point back = OcrCanvasCoordinates.PhysicalToDocument(physical, dpr, zoom, originDip);
                Near(document.X, back.X, 1e-9, $"zoom {zoom} dpr {dpr} 物理→文档 X");
                Near(document.Y, back.Y, 1e-9, $"zoom {zoom} dpr {dpr} 物理→文档 Y");
            }
        }

        Check.Equal(1.0, OcrCanvasCoordinates.SafeZoom(0), "非法 zoom 回退 1");
        Check.Equal(1.0, OcrCanvasCoordinates.SafeDpr(double.NaN), "非法 DPR 回退 1");

        // ---- 单行：字符中心 / 行首 / 行尾 / 夹取，与绘制行矩形同源 ----
        const string SingleText = "DeepSeek Flash 42";
        OcrTextLine single = Line(SingleText, new Rect(10, 10, 240, 30));
        OcrLayoutPlan singlePlan = Plan(SingleText, single, 400, 200);
        Check.True(singlePlan.Lines.Count == 1, "单行排版计划 1 行");
        OcrLayoutLine singleRow = singlePlan.Lines[0];
        var singleLayer = new[] { single };
        var singlePlans = new OcrLayoutPlan?[] { singlePlan };
        for (int i = 0; i < SingleText.Length; i++)
        {
            Point center = CharCenter(singleRow, i);
            var hit = OcrSelectionHitTest.HitTest(new[] { SingleText }, singleLayer, singlePlans, center);
            Check.Equal(0, hit.Line, $"单行字符 {i} 命中行");
            Check.Equal(i, hit.Char, $"单行字符 {i} 中心命中该字符");
            Rect local = singleRow.LocalRangeRect(i, i + 1);
            Rect drawn = singleRow.Transform.BoundsOf(local);
            Check.True(drawn.Contains(center), $"单行字符 {i} 绘制高亮矩形包住字符中心");
            foreach (double zoom in new[] { 0.8, 1.25, 2.0 })
            {
                Point canvas = OcrCanvasCoordinates.DocumentToCanvas(center, zoom);
                Point sourceAgain = OcrCanvasCoordinates.CanvasToDocument(canvas, zoom);
                var canvasHit = OcrSelectionHitTest.HitTest(new[] { SingleText }, singleLayer, singlePlans,
                    sourceAgain);
                Check.Equal(i, canvasHit.Char, $"zoom {zoom} 画布坐标命中字符 {i}");
            }
        }

        Point leftStart = singleRow.Transform.Map(new Point(0, singleRow.Height / 2));
        Point rightEnd = singleRow.Transform.Map(new Point(singleRow.Width, singleRow.Height / 2));
        Check.Equal(0, OcrSelectionHitTest.HitTest(new[] { SingleText }, singleLayer, singlePlans, leftStart).Char,
            "行首命中字符 0");
        Check.Equal(SingleText.Length,
            OcrSelectionHitTest.HitTest(new[] { SingleText }, singleLayer, singlePlans, rightEnd).Char,
            "行尾命中行尾下标");
        var clampedLeft = OcrSelectionHitTest.HitTestClamped(new[] { SingleText }, singleLayer, singlePlans,
            new Point(-40, 20));
        Check.True(clampedLeft.Line == 0 && clampedLeft.Char == 0, "左侧画布外夹到行首");
        var clampedRight = OcrSelectionHitTest.HitTestClamped(new[] { SingleText }, singleLayer, singlePlans,
            new Point(500, 20));
        Check.True(clampedRight.Line == 0 && clampedRight.Char == SingleText.Length, "右侧画布外夹到行尾");

        // ---- 多列同一视觉行（键值行）：左右列命中各自字符，不串行 ----
        const string KeyValueText = "WorkBuddy剩余8.2/7,860积分";
        var keyValue = new OcrTextLine
        {
            Index = 0,
            Text = KeyValueText,
            Quad = TextQuad.FromRect(10, 60, 490, 24),
            Direction = OcrTextDirection.Horizontal,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(10, 60, 80, 24),
                TextQuad.FromRect(360, 60, 140, 24),
            },
            SourceLineTextColors = new Rgb?[] { new Rgb(40, 40, 48), new Rgb(104, 104, 111) },
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan keyValuePlan = Plan(KeyValueText, keyValue, 722, 182);
        Check.True(keyValuePlan.Lines.Count == 1, "同视觉行左右键值列排版为 1 行");
        OcrLayoutLine keyValueRow = keyValuePlan.Lines[0];
        var keyValueLayer = new[] { keyValue };
        var keyValuePlans = new OcrLayoutPlan?[] { keyValuePlan };
        int valueStart = KeyValueText.IndexOf("剩余", StringComparison.Ordinal);
        Check.True(valueStart > 0, "键值文本包含左右两列");
        var leftHit = OcrSelectionHitTest.HitTest(new[] { KeyValueText }, keyValueLayer, keyValuePlans,
            CharCenter(keyValueRow, 2));
        var rightHit = OcrSelectionHitTest.HitTest(new[] { KeyValueText }, keyValueLayer, keyValuePlans,
            CharCenter(keyValueRow, valueStart + 2));
        Check.True(leftHit.Line == 0 && leftHit.Char == 2, "键值行左列命中左列字符");
        Check.True(rightHit.Line == 0 && rightHit.Char == valueStart + 2, "键值行右列命中右列字符");
        Check.False(leftHit.Char >= valueStart || rightHit.Char < valueStart, "左右列命中不串列");

        var keyValueModel = new OcrTextEditModel();
        keyValueModel.Load(new[] { KeyValueText });
        keyValueModel.SetCaret(0, valueStart);
        keyValueModel.ExtendCaret(0, KeyValueText.Length);
        Check.Equal("剩余8.2/7,860积分", keyValueModel.SelectionText(), "键值行右列拖选复制只取右列文本");
        keyValueModel.SelectLine(0);
        Check.Equal(KeyValueText, keyValueModel.SelectionText(), "双击整行选中整行文本");
        keyValueModel.ClearSelection();
        Check.False(keyValueModel.HasSelection, "清除选区后无选区");

        // ---- 合并段落（多源行）：每行槽位字符中心命中该行该字符 ----
        const string ParagraphText = "第一行文字内容比较长第二行文字内容也比较长";
        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = ParagraphText,
            Quad = TextQuad.FromRect(0, 0, 220, 80),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                TextQuad.FromRect(0, 0, 220, 35),
                TextQuad.FromRect(0, 45, 220, 35),
            },
            SourceLineTextColors = new Rgb?[] { new Rgb(30, 30, 35), new Rgb(104, 104, 111) },
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan paragraphPlan = Plan(ParagraphText, paragraph, 300, 200);
        Check.True(paragraphPlan.Lines.Count >= 2, "合并段落按源行折成多行");
        var paragraphLayer = new[] { paragraph };
        var paragraphPlans = new OcrLayoutPlan?[] { paragraphPlan };
        foreach (OcrLayoutLine row in paragraphPlan.Lines)
        {
            for (int local = 0; local < row.Length; local++)
            {
                Point center = CharCenter(row, local);
                var hit = OcrSelectionHitTest.HitTest(new[] { ParagraphText }, paragraphLayer,
                    paragraphPlans, center);
                Check.True(hit.Line == 0 && hit.Char == row.Start + local,
                    $"合并段落第 {row.Start} 行字符 {local} 命中同一行同一字符");
            }
        }

        OcrLayoutLine firstRow = paragraphPlan.Lines[0];
        OcrLayoutLine lastRow = paragraphPlan.Lines[^1];
        var firstHit = OcrSelectionHitTest.HitTest(new[] { ParagraphText }, paragraphLayer, paragraphPlans,
            CharCenter(firstRow, 1));
        var lastHit = OcrSelectionHitTest.HitTest(new[] { ParagraphText }, paragraphLayer, paragraphPlans,
            CharCenter(lastRow, lastRow.Length - 1));
        var paragraphModel = new OcrTextEditModel();
        paragraphModel.Load(new[] { ParagraphText });
        paragraphModel.SetCaret(firstHit.Line, firstHit.Char);
        paragraphModel.ExtendCaret(lastHit.Line, lastHit.Char);
        Check.Equal(ParagraphText[firstHit.Char..lastHit.Char], paragraphModel.SelectionText(),
            "合并段落拖动跨源行选区与命中一致");
        paragraphModel.MoveCaret(1, extend: true);
        Check.Equal(ParagraphText[firstHit.Char..(lastHit.Char + 1)], paragraphModel.SelectionText(),
            "Shift 扩展（ExtendCaret）按字符下标扩展选区");
        Check.Equal(paragraphModel.SelectionText(),
            OcrSelectionHitTest.ExtractText(new[] { ParagraphText },
                new[] { new TranslationTextRange(0, firstHit.Char, lastHit.Char + 1) }),
            "复制抽取与选区文本一致");

        // ---- 译文选区：命中 / 线性拖选 / 框选 / 夹取与排版计划同源 ----
        var translationLayer = new[]
        {
            Line("source one", new Rect(0, 0, 200, 40)),
            Line("source two", new Rect(0, 60, 200, 40)),
        };
        var translationTexts = new[] { "译文第一行", "译文第二行" };
        var translationPlans = new OcrLayoutPlan?[]
        {
            Plan(translationTexts[0], translationLayer[0], 400, 200),
            Plan(translationTexts[1], translationLayer[1], 400, 200),
        };
        Point t0 = CharCenter(translationPlans[0]!.Lines[0], 1);
        Point t1 = CharCenter(translationPlans[1]!.Lines[0], 2);
        var th0 = OcrSelectionHitTest.HitTest(translationTexts, translationLayer, translationPlans, t0);
        var th1 = OcrSelectionHitTest.HitTest(translationTexts, translationLayer, translationPlans, t1);
        Check.True(th0 == (0, 1) && th1 == (1, 2), "译文两行字符中心命中各自单元与字符");
        var translationSelection = new TranslationSelection();
        translationSelection.SetCaret(th0.Line, th0.Char);
        translationSelection.ExtendCaret(th1.Line, th1.Char);
        Check.Equal("文第一行\n译文", translationSelection.ExtractText(translationTexts, translationPlans),
            "译文拖动跨单元选区文本与命中一致");

        OcrLayoutLine trow = translationPlans[0]!.Lines[0];
        Rect rowBounds = trow.Transform.BoundsOf(new Rect(0, 0, trow.Width, trow.Height));
        translationSelection.SetBox(new Rect(rowBounds.X - 1, rowBounds.Y - 1,
            rowBounds.Width + 2, rowBounds.Height + 2));
        var boxed = translationSelection.Ranges(translationTexts, translationPlans);
        Check.True(boxed.Count == 1 && boxed[0].Unit == 0 &&
                   boxed[0].Start == 0 && boxed[0].End == translationTexts[0].Length,
            "译文框选只选中矩形相交的第一行全文");
        Check.Equal(translationTexts[0], translationSelection.ExtractText(translationTexts, translationPlans),
            "译文框选抽取文本正确");

        var outside = OcrSelectionHitTest.HitTestClamped(translationTexts, translationLayer, translationPlans,
            new Point(-80, -80));
        Check.True(outside.Line >= 0 && outside.Char >= 0 && outside.Char <= translationTexts[outside.Line].Length,
            "译文画布外拖选夹到最近单元合法字符");
        var noHit = OcrSelectionHitTest.HitTest(translationTexts, translationLayer, translationPlans,
            new Point(-80, -80));
        Check.Equal(-1, noHit.Line, "译文空白处直接命中返回 -1");

        // ---- 源文字层跨行 Shift 扩展 / 复制 / 双击整行 ----
        var edit = new OcrTextEditModel();
        edit.Load(new[] { "Alpha 12", "Beta 34", "Gamma 56" });
        edit.SetCaret(0, 2);
        edit.ExtendCaret(1, 3);
        Check.Equal("pha 12\nBet", edit.SelectionText(), "源文字层跨行拖选抽取一致");
        edit.SetCaret(0, 0);
        edit.MoveCaret(1, extend: true);
        edit.MoveCaret(1, extend: true);
        Check.Equal("Al", edit.SelectionText(), "源文字层 Shift+方向扩展按字符下标");
        edit.SelectLine(2);
        Check.Equal("Gamma 56", edit.SelectionText(), "源文字层双击整行");
        edit.SelectAll();
        Check.Equal("Alpha 12\nBeta 34\nGamma 56", edit.SelectionText(), "源文字层全选复制");
    }

    private static TextQuad FromRect(Rect rect) => TextQuad.FromRect(rect.X, rect.Y, rect.Width, rect.Height);
}
