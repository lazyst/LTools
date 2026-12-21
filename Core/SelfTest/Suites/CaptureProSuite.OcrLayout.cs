using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// P4 版面分析与分组（<see cref="OcrLayoutAnalyzer"/>，规则移植自 Snow Shot <c>screenshotocrlayout.cpp</c>）。
/// 覆盖双栏、表格 / 网格、独立标签、列表记号、段落内多行、源行几何 / 颜色保留、旋转 / 竖排 / 倾斜 quad、
/// 空 / 单行输入、中英数字混排，以及与 P3 排版 / P2 回填 / 翻译分组的联动。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrLayoutCases()
    {
        OcrLayoutParagraphCases();
        OcrLayoutColumnAndTableCases();
        OcrLayoutLabelAndListCases();
        OcrLayoutReadingOrderCases();
        OcrLayoutGeometryAndEdgeCases();
        OcrLayoutIntegrationCases();
        OcrLayoutSampleCases();
    }

    private static TextQuad Quad(double x, double y, double w, double h = 20) =>
        TextQuad.FromRect(x, y, w, h);

    private static OcrTextLine LayoutLine(string text, TextQuad quad, int index,
        OcrTextDirection direction = OcrTextDirection.Horizontal, Rgb? color = null,
        Rgb? background = null) => new()
    {
        Index = index,
        Text = text,
        Quad = quad,
        Direction = direction,
        SourceLineIndices = new[] { index },
        TextColor = color ?? Rgb.Black,
        HasTextColor = color.HasValue,
        BackgroundColor = background ?? Rgb.White,
    };

    private static IReadOnlyList<OcrParagraph> AnalyzeLayout(
        IEnumerable<(string Text, TextQuad Quad)> lines,
        OcrTextDirection direction = OcrTextDirection.Horizontal)
    {
        var list = lines.ToList();
        var layer = new List<OcrTextLine>(list.Count);
        for (int i = 0; i < list.Count; i++)
            layer.Add(LayoutLine(list[i].Text, list[i].Quad, i, direction));
        return OcrLayoutAnalyzer.Analyze(list.Select(l => l.Text).ToList(), layer);
    }

    private static void OcrLayoutParagraphCases()
    {
        // 1) 段落内多行：同列、紧行距、行宽足够 → 成段；英文补空格、并集 quad、逐源行几何 / 索引保留。
        var english = new List<OcrTextLine>
        {
            LayoutLine("This is the first line", Quad(0, 0, 180), 0),
            LayoutLine("continued on the next line", Quad(0, 24, 210), 1),
        };
        IReadOnlyList<OcrParagraph> paragraphs = OcrLayoutAnalyzer.Analyze(
            new[] { "This is the first line", "continued on the next line" }, english);
        Check.Equal(1, paragraphs.Count, "紧行距两行英文合成一段");
        Check.Equal("This is the first line continued on the next line", paragraphs[0].Text,
            "英文段落补空格");
        Check.Equal(OcrParagraphKind.Paragraph, paragraphs[0].Kind, "两行正文归类 Paragraph");
        Check.True(paragraphs[0].IsParagraph, "多行段落 IsParagraph=true");
        Check.Equal(new Rect(0, 0, 210, 44), paragraphs[0].Quad.Bounds, "段落 box = 源行并集");
        Check.Equal("0,1", string.Join(",", paragraphs[0].SourceLineIndices), "源行索引按阅读顺序保留");
        Check.Equal(2, paragraphs[0].SourceLineQuads.Count, "逐源行 quad 保留");
        Check.True(paragraphs[0].SourceLineQuads[0].Equals(english[0].Quad) &&
                   paragraphs[0].SourceLineQuads[1].Equals(english[1].Quad), "逐源行 quad 与输入一致");

        // 2) 中文不补空格
        var cjk = new List<OcrTextLine>
        {
            LayoutLine("第一行保持紧密间距写满一段内容", Quad(24, 28, 397, 32), 0),
            LayoutLine("第二行继续这段中文文本用于分段", Quad(24, 61, 398, 35), 1),
        };
        IReadOnlyList<OcrParagraph> cjkParagraphs = OcrLayoutAnalyzer.Analyze(
            cjk.Select(l => l.Text).ToList(), cjk);
        Check.Equal(1, cjkParagraphs.Count, "中文两行合成一段");
        Check.Equal("第一行保持紧密间距写满一段内容第二行继续这段中文文本用于分段", cjkParagraphs[0].Text,
            "中文接段落不补空格");

        // 3) 竖向间距大 / 行高差大 → 另起一段
        var gaps = AnalyzeLayout(new[]
        {
            ("第一段正文内容足够长", Quad(0, 0, 260, 20)),
            ("第二段正文内容足够长", Quad(0, 60, 260, 20)),
            ("第三段正文内容足够长", Quad(0, 120, 260, 20)),
        });
        Check.Equal(3, gaps.Count, "行距超过阈值 → 各成一 段");
        Check.True(gaps.All(p => !p.IsParagraph), "单行段 IsParagraph=false");

        var heading = AnalyzeLayout(new[]
        {
            ("A large heading", Quad(0, 0, 300, 36)),
            ("Body starts below", Quad(0, 40, 260, 20)),
        });
        Check.Equal(2, heading.Count, "行高差超 1.45 倍（标题 / 正文）另起一段");

        // 4) 句末句号 + 大间距 → 分段；连字符续行 → 合并并去掉连字符
        var sentence = AnalyzeLayout(new[]
        {
            ("The first paragraph ends.", Quad(0, 0, 240, 20)),
            ("Another paragraph starts here", Quad(0, 38, 250, 20)),
        });
        Check.Equal(2, sentence.Count, "句末标点 + 段距 → 两段");
        var hyphen = AnalyzeLayout(new[]
        {
            ("This is trans-", Quad(0, 0, 160, 20)),
            ("lation continued", Quad(0, 24, 180, 20)),
        });
        Check.Equal(1, hyphen.Count, "断词连字符续行合成一段");
        Check.Equal("This is translation continued", hyphen[0].Text, "断词连字符合并时去掉连字符");

        // 5) 同排两截（同一行）接成一段
        var sameRow = AnalyzeLayout(new[]
        {
            ("Hello", Quad(0, 0, 50, 20)),
            ("world", Quad(56, 0, 50, 20)),
        });
        Check.Equal(1, sameRow.Count, "同一行两截合并");
        Check.Equal("Hello world", sameRow[0].Text, "同一行两截英文补空格");
        var sameRowCjk = AnalyzeLayout(new[]
        {
            ("你好", Quad(0, 0, 40, 20)),
            ("世界", Quad(44, 0, 40, 20)),
        });
        Check.Equal("你好世界", sameRowCjk[0].Text, "同一行两截中文不补空格");

        // 6) 中英数字混排
        var mixed = AnalyzeLayout(new[]
        {
            ("2024 年收入增长", Quad(0, 0, 260, 20)),
            ("12.5 超过预期", Quad(0, 24, 260, 20)),
        });
        Check.Equal(1, mixed.Count, "中英数字混排两行合成一段");
        Check.Equal("2024 年收入增长12.5 超过预期", mixed[0].Text, "混排衔接保持原空格规则");
        Check.False(OcrLayoutAnalyzer.IsListItem("2024 年收入增长"), "纯数字年份不是列表项");

        // 7) 首行缩进：缩进首行 + 齐头续行 + 短尾行 → 同一段；下一段缩进另起一段
        var indented = AnalyzeLayout(new[]
        {
            ("first paragraph starts with an indent", Quad(24, 0, 420, 30)),
            ("continues on the full body width", Quad(0, 36, 500, 30)),
            ("ends on a short last line", Quad(0, 72, 240, 30)),
            ("next paragraph starts indented", Quad(24, 108, 430, 30)),
            ("continues with body text", Quad(0, 144, 490, 30)),
        });
        Check.Equal(2, indented.Count, "首行缩进段落：短尾行后新缩进另起一段");
        Check.True(indented[0].Text.StartsWith("first paragraph") &&
                   indented[0].Text.EndsWith("ends on a short last line"),
            $"首行缩进段落完整：'{indented[0].Text}'");
        Check.True(indented[1].Text.StartsWith("next paragraph"), "第二段从缩进行开始");

        // 8) 从源行几何推断对齐方式（左 / 居中 / 右）
        var centered = AnalyzeLayout(new[]
        {
            ("Centered first line", Quad(40, 0, 120, 20)),
            ("Centered second line longer", Quad(20, 24, 160, 20)),
        });
        Check.Equal(1, centered.Count, "居中两行合成一段");
        Check.Equal(OcrTextAlignment.Center, centered[0].Alignment, "源行居中 → Alignment=Center");
        Check.Equal("0,1", string.Join(",", centered[0].SourceIndices), "SourceIndices 与 SourceLineIndices 同源");

        var rightAligned = AnalyzeLayout(new[]
        {
            ("Right aligned first line", Quad(50, 0, 120, 20)),
            ("Right aligned second line", Quad(30, 24, 140, 20)),
        });
        Check.Equal(1, rightAligned.Count, "右对齐两行合成一段");
        Check.Equal(OcrTextAlignment.Right, rightAligned[0].Alignment, "源行右对齐 → Alignment=Right");

        var leftAligned = AnalyzeLayout(new[]
        {
            ("Left aligned first line", Quad(0, 0, 120, 20)),
            ("Left aligned second line", Quad(0, 24, 160, 20)),
        });
        Check.Equal(1, leftAligned.Count, "左对齐两行合成一段");
        Check.Equal(OcrTextAlignment.Left, leftAligned[0].Alignment, "源行左对齐 → Alignment=Left");
        Check.True(leftAligned[0].BlockQuad.Equals(leftAligned[0].Quad), "BlockQuad 与 Quad 一致");
    }

    private static void OcrLayoutColumnAndTableCases()
    {
        // 1) 双栏：左右栏各自成段，不跨栏合并（固定样本 layout_columns 口径）
        var columns = AnalyzeLayout(new[]
        {
            ("左栏第一行说明文字", Quad(22, 31, 239, 30)),
            ("右栏第一行说明文字", Quad(336, 30, 241, 33)),
            ("左栏第二行说明文字", Quad(19, 63, 243, 35)),
            ("右栏第二行说明文字", Quad(335, 63, 243, 35)),
        });
        Check.Equal(2, columns.Count, "双栏分成 2 段（不跨栏合并）");
        Check.Equal("左栏第一行说明文字左栏第二行说明文字", columns[0].Text, "第一段是左栏两行");
        Check.Equal("右栏第一行说明文字右栏第二行说明文字", columns[1].Text, "第二段是右栏两行");
        Check.True(columns[0].Quad.Bounds.Left < 100 && columns[1].Quad.Bounds.Left > 300,
            "两段各自落在左右栏框内");

        // 2) 三栏正文：不误判成表格，各栏各自成段（上游 multi-column body 用例）
        var body = AnalyzeLayout(new[]
        {
            ("Column one starts here", Quad(0, 0, 205, 24)),
            ("Column two starts here", Quad(300, 0, 205, 24)),
            ("Column three starts here", Quad(600, 0, 225, 24)),
            ("and carries the thought", Quad(0, 24, 210, 24)),
            ("with the next sentence", Quad(300, 24, 210, 24)),
            ("through another line", Quad(600, 24, 185, 24)),
            ("before ending normally", Quad(0, 48, 210, 24)),
            ("inside the same column", Quad(300, 48, 215, 24)),
            ("without table spacing", Quad(600, 48, 195, 24)),
        });
        Check.Equal(3, body.Count, "三栏正文分成 3 段（不是 9 个单元格）");
        Check.Equal("Column one starts here and carries the thought before ending normally", body[0].Text,
            "第一栏成段");
        Check.Equal("Column two starts here with the next sentence inside the same column", body[1].Text,
            "第二栏成段");
        Check.Equal("Column three starts here through another line without table spacing", body[2].Text,
            "第三栏成段");

        // 3) 表格 / 网格：对齐的行列单元格保持独立块，不跨列合并（3 行 × 2 列，固定样本 layout_table 口径）
        var table = AnalyzeLayout(new[]
        {
            ("First name", Quad(0, 0, 100, 20)),
            ("Order status", Quad(150, 0, 110, 20)),
            ("Alice Smith", Quad(0, 28, 105, 20)),
            ("Active now", Quad(150, 28, 95, 20)),
            ("Bob Stone", Quad(0, 56, 90, 20)),
            ("Paused now", Quad(150, 56, 96, 20)),
        });
        Check.Equal(6, table.Count, "表格 6 个单元格各成独立块");
        Check.True(table.All(p => p.Kind == OcrParagraphKind.TableCell), "表格块归类 TableCell");
        Check.Equal("First name,Alice Smith,Bob Stone,Order status,Active now,Paused now",
            string.Join(",", table.Select(p => p.Text)), "表格按列优先阅读，不跨列合并");

        // 4) 紧贴的表格行（行间 0 间隙）仍是 12 个单元格（上游 touchingTable 用例）
        var touching = new List<(string, TextQuad)>();
        foreach (int y in new[] { 0, 20, 40, 68 })
        {
            foreach (int x in new[] { 0, 250, 500 })
                touching.Add(("Several words in this cell", Quad(x, y, 200, 20)));
        }

        IReadOnlyList<OcrParagraph> touchingCells = AnalyzeLayout(touching);
        Check.Equal(12, touchingCells.Count, "紧贴表格 12 个单元格不合并");

        // 5) 表内带前导装饰（* 列）：装饰与同格文本合并在一格，不同列不合并（上游 adornments 用例）
        var adorned = AnalyzeLayout(new[]
        {
            ("*", Quad(0, 0, 20, 24)), ("Advanced Paste", Quad(44, 0, 154, 24)),
            ("*", Quad(300, 0, 20, 24)), ("Always on Top", Quad(344, 0, 148, 24)),
            ("*", Quad(0, 40, 20, 24)), ("Color Picker", Quad(44, 40, 128, 24)),
            ("*", Quad(300, 40, 20, 24)), ("Command Palette", Quad(344, 40, 184, 24)),
            ("*", Quad(0, 80, 20, 24)), ("File Explorer Add-ons", Quad(44, 80, 212, 24)),
            ("*", Quad(300, 80, 20, 24)), ("File Locksmith", Quad(344, 80, 144, 24)),
        });
        Check.Equal(6, adorned.Count, "表格前导装饰留在各自单元格（6 格）");
        Check.Equal("*Advanced Paste", adorned[0].Text, "装饰与同格文本合并");
        Check.Equal("*File Locksmith", adorned[^1].Text, "右列最后一格不跨列");
    }

    private static void OcrLayoutLabelAndListCases()
    {
        // 1) 短独立标签与正文分离（不并入相邻段落）
        var label = AnalyzeLayout(new[]
        {
            ("说明文字接着看", Quad(17, 24, 193, 40)),
            ("Version", Quad(24, 80, 120, 40)),
            ("第二段继续说明文字", Quad(17, 136, 193, 40)),
        });
        Check.Equal(3, label.Count, "短标签与上下正文分离");
        Check.Equal(OcrParagraphKind.Label, label[1].Kind, "短标签归类 Label");
        Check.Equal("Version", label[1].Text, "标签文本原样");

        // 纯中文短标签（无空格、无句末标点、宽高比 ≤ 6.2）
        var cjkLabel = AnalyzeLayout(new[]
        {
            ("设置说明", Quad(24, 24, 110, 26)),
            ("这是下面的一段说明文字内容", Quad(24, 60, 300, 26)),
        });
        Check.Equal(2, cjkLabel.Count, "纯中文短标签与正文分离");
        Check.Equal(OcrParagraphKind.Label, cjkLabel[0].Kind, "中文短标签归类 Label");

        // 菜单项（同一行短标签）各自独立
        var menu = AnalyzeLayout(new[]
        {
            ("File", Quad(0, 0, 32, 20)),
            ("Edit", Quad(66, 0, 32, 20)),
            ("View", Quad(132, 0, 36, 20)),
        });
        Check.Equal(3, menu.Count, "菜单项各自独立");
        Check.Equal("File,Edit,View", string.Join(",", menu.Select(p => p.Text)), "菜单按从左到右排列");

        // 2) 列表：记号留行首、不并入上一段；连续项目各成一项；续行仍归本项
        var items = AnalyzeLayout(new[]
        {
            ("说明文字接着看", Quad(24, 28, 300, 26)),
            ("• 项目一", Quad(24, 66, 240, 26)),
            ("• 项目二", Quad(24, 104, 240, 26)),
        });
        Check.Equal(3, items.Count, "列表项不并入上一段");
        Check.Equal(OcrParagraphKind.ListItem, items[1].Kind, "项目符号行归类 ListItem");
        Check.Equal("• 项目一", items[1].Text, "列表记号保留在行首");
        Check.Equal("• 项目二", items[2].Text, "第二个列表记号保留");

        // OCR 丢失项目号后的空格（固定样本 layout_list 实际输出）：仍识别为列表项
        var tightBullets = AnalyzeLayout(new[]
        {
            ("说明文字接着看", Quad(17, 24, 193, 40)),
            ("·项目一", Quad(18, 63, 107, 40)),
            ("·项目二", Quad(18, 102, 107, 39)),
        });
        Check.Equal(3, tightBullets.Count, "紧贴项目符号也各自成项");
        Check.False(tightBullets[1].IsParagraph && tightBullets[1].Text.Contains("项目二"),
            "紧贴项目符号不并入上一项（上游按独立短标签处理）");

        var ordered = AnalyzeLayout(new[]
        {
            ("1. First item", Quad(0, 0, 150, 20)),
            ("continued description", Quad(20, 24, 200, 20)),
            ("2. Second item", Quad(0, 48, 150, 20)),
        });
        Check.Equal(2, ordered.Count, "编号列表：续行归本项，下一编号另起");
        Check.Equal("1. First item continued description", ordered[0].Text, "列表项续行合并");
        Check.Equal("2. Second item", ordered[1].Text, "第二编号独立");

        // 3) 内嵌编号列表块拆成多项（上游 embedded list 用例）
        var embedded = AnalyzeLayout(new[]
        {
            ("1. First\ncontinuation\n2. Second\n3. Third", Quad(0, 0, 200, 80)),
        });
        Check.Equal(3, embedded.Count, "内嵌编号列表拆成 3 项");
        Check.Equal("1. First continuation", embedded[0].Text, "第一项续行接起来");
        Check.Equal("2. Second", embedded[1].Text, "第二项独立");
        Check.Equal("3. Third", embedded[2].Text, "第三项独立");
        Check.True(embedded[0].IsParagraph && !embedded[1].IsParagraph && !embedded[2].IsParagraph,
            "内嵌列表首项保留段落标记，后续单项不带");

        // 非连续编号不拆
        var nonSequential = AnalyzeLayout(new[]
        {
            ("1. First\n3. Third", Quad(0, 0, 200, 40)),
        });
        Check.Equal(1, nonSequential.Count, "非连续编号不拆列表");
        Check.Equal("1. First\n3. Third", nonSequential[0].Text, "非连续编号文本原样保留换行");
    }

    private static void OcrLayoutReadingOrderCases()
    {
        // 英文多列 + 段落顺序（上游 column reading order 用例）
        var leftRight = AnalyzeLayout(new[]
        {
            ("Left first paragraph", Quad(0, 0, 170, 20)),
            ("continues here", Quad(0, 24, 135, 20)),
            ("Right column starts", Quad(300, 12, 170, 20)),
            ("continues separately", Quad(300, 36, 180, 20)),
            ("Left second paragraph", Quad(0, 70, 185, 20)),
            ("continues too", Quad(0, 94, 120, 20)),
        });
        Check.Equal(3, leftRight.Count, "多列 + 两段：3 段");
        Check.Equal("Left first paragraph continues here", leftRight[0].Text, "第一段在左栏上方");
        Check.Equal("Left second paragraph continues too", leftRight[1].Text, "第二段在左栏下方");
        Check.Equal("Right column starts continues separately", leftRight[2].Text, "右栏整段排在最后");

        // 乱序输入不影响结果
        var shuffled = new[]
        {
            ("Right column starts", Quad(300, 12, 170, 20)),
            ("continues here", Quad(0, 24, 135, 20)),
            ("Left second paragraph", Quad(0, 70, 185, 20)),
            ("Left first paragraph", Quad(0, 0, 170, 20)),
            ("continues too", Quad(0, 94, 120, 20)),
            ("continues separately", Quad(300, 36, 180, 20)),
        };
        IReadOnlyList<OcrParagraph> reordered = AnalyzeLayout(shuffled);
        Check.Equal(string.Join("|", leftRight.Select(p => p.Text)),
            string.Join("|", reordered.Select(p => p.Text)), "输入乱序不影响分组与阅读顺序");
    }

    private static void OcrLayoutGeometryAndEdgeCases()
    {
        // 1) 竖排 / 旋转 / 持久化空 quad 原样保留，不参与横排合并
        Point[] RotatedQuad(double x, double y, double w, double h, double degrees)
        {
            double radians = degrees * Math.PI / 180.0;
            double cos = Math.Cos(radians), sin = Math.Sin(radians);
            Point R(double px, double py) => new(x + px * cos - py * sin, y + px * sin + py * cos);
            return new[] { R(0, 0), R(w, 0), R(w, h), R(0, h) };
        }

        var mixedLayer = new List<OcrTextLine>
        {
            LayoutLine("This is the first line", Quad(0, 0, 180), 0),
            LayoutLine("continued on the next line", Quad(0, 24, 210), 1),
            LayoutLine("vertical text", Quad(300, 0, 20, 160), 2, OcrTextDirection.Vertical),
            LayoutLine("rotated text", TextQuad.FromPoints(RotatedQuad(400, 0, 100, 20, 20)), 3),
            LayoutLine("missing", TextQuad.Empty, 4),
            LayoutLine("tilted text", TextQuad.FromPoints(RotatedQuad(120, 120, 160, 22, 5)), 5),
        };
        var mixedTexts = mixedLayer.Select(l => l.Text).ToList();
        IReadOnlyList<OcrParagraph> preserved = OcrLayoutAnalyzer.Analyze(mixedTexts, mixedLayer);
        Check.Equal(5, preserved.Count, "横排段落 + 竖排 / 旋转 / 空 quad / 倾斜各自保留");
        Check.Equal("This is the first line continued on the next line", preserved[0].Text, "横排段落正常合并");
        Check.True(preserved[1].Quad.Equals(mixedLayer[2].Quad) &&
                   preserved[1].Direction == OcrTextDirection.Vertical, "竖排 quad 与方向原样保留");
        Check.True(preserved[2].Quad.Equals(mixedLayer[3].Quad), "旋转 quad 原样保留、不参与合并");
        Check.True(preserved[3].Text == "missing" && preserved[3].Quad.IsEmpty, "空 quad 文本不丢");
        Check.True(preserved[4].Quad.Equals(mixedLayer[5].Quad), "5° 倾斜 quad 原样保留、不参与合并");

        // 竖排两列：即使紧挨着也不合并成横排段落
        var vertical = new List<OcrTextLine>
        {
            LayoutLine("右列上", Quad(180, 60, 20, 66), 0, OcrTextDirection.Vertical),
            LayoutLine("右列下", Quad(180, 132, 20, 66), 1, OcrTextDirection.Vertical),
            LayoutLine("左列上", Quad(140, 60, 20, 66), 2, OcrTextDirection.Vertical),
            LayoutLine("左列下", Quad(140, 132, 20, 66), 3, OcrTextDirection.Vertical),
        };
        IReadOnlyList<OcrParagraph> verticalParagraphs = OcrLayoutAnalyzer.Analyze(
            vertical.Select(l => l.Text).ToList(), vertical);
        Check.Equal(4, verticalParagraphs.Count, "竖排行不参与横排段落合并");
        Check.True(verticalParagraphs.All(p => p.Direction == OcrTextDirection.Vertical),
            "竖排方向保留");

        // 2) 空 / 单行输入
        IReadOnlyList<OcrParagraph> empty = OcrLayoutAnalyzer.Analyze(Array.Empty<string>(),
            Array.Empty<OcrTextLine>());
        Check.Equal(0, empty.Count, "空输入不产出段落");
        var single = new List<OcrTextLine> { LayoutLine("唯一一行正文内容", Quad(10, 10, 200), 0) };
        IReadOnlyList<OcrParagraph> one = OcrLayoutAnalyzer.Analyze(new[] { "唯一一行正文内容" }, single);
        Check.Equal(1, one.Count, "单行输入输出 1 段");
        Check.Equal("0", string.Join(",", one[0].SourceLineIndices), "单行源行索引 = 0");
        Check.True(one[0].Quad.Equals(single[0].Quad) && !one[0].IsParagraph, "单行保留原 quad、不开段落标记");

        // 3) 空白行不产出空段
        var blank = new List<OcrTextLine>
        {
            LayoutLine("Hello", Quad(10, 10, 140), 0),
            LayoutLine("   ", Quad(10, 32, 140), 1),
            LayoutLine("world", Quad(10, 82, 140), 2),
        };
        IReadOnlyList<OcrParagraph> skipped = OcrLayoutAnalyzer.Analyze(new[] { "Hello", "   ", "world" }, blank);
        Check.False(skipped.Any(p => p.Text.Length == 0), "空白行不产出空段");
        Check.Equal("Hello", skipped[0].Text, "空白行之前的文字照常");

        // 4) 未知方向（Windows OCR 保守轴对齐）按水平处理
        var unknownDirection = AnalyzeLayout(new[]
        {
            ("Hello unknown direction", Quad(0, 0, 180, 20)),
            ("second line continues", Quad(0, 24, 180, 20)),
        }, OcrTextDirection.Unknown);
        Check.Equal(1, unknownDirection.Count, "Unknown 方向的轴对齐行按水平合并");
        Check.Equal("Hello unknown direction second line continues", unknownDirection[0].Text,
            "Unknown 方向段落文本补空格");
    }

    private static void OcrLayoutIntegrationCases()
    {
        // 1) 源行映射与颜色：代表字色取有效且面积最大的源行（不取首行）、逐源行颜色保留；
        //    不修改输入层（输入层逐行 quad / 颜色原样）。
        var red = new Rgb(200, 30, 30);
        var blue = new Rgb(30, 40, 200);
        var first = LayoutLine("Alpha line", Quad(10, 10, 60, 20), 0, color: red, background: Rgb.White);
        var second = LayoutLine("Beta line", Quad(10, 32, 100, 20), 1, color: blue,
            background: new Rgb(30, 34, 40));
        var layer = new[] { first, second };
        IReadOnlyList<OcrParagraph> colored = OcrLayoutAnalyzer.Analyze(new[] { "Alpha line", "Beta line" }, layer);
        Check.Equal(1, colored.Count, "颜色段落合成一段");
        Check.Equal(2, colored[0].SourceLineTextColors.Count, "段落保留逐源行颜色");
        Check.Equal((Rgb?)red, colored[0].SourceLineTextColors[0], "源行颜色 0 保留");
        Check.Equal((Rgb?)blue, colored[0].SourceLineTextColors[1], "源行颜色 1 保留");
        Check.Equal(blue, colored[0].TextColor, "段落代表字色取面积更大的第二行");
        Check.Equal(second.BackgroundColor, colored[0].BackgroundColor, "段落底色取面积更大的第二行");
        Check.True(first.SourceLineQuads.Count == 0 && first.Text == "Alpha line", "分析不修改输入层");

        // 2) smart 排版与翻译分组共用 OcrLayoutAnalyzer：结果与直接调用分析一致
        OcrTransformResult smart = OcrTextTransform.Apply(new[] { "Alpha line", "Beta line" },
            layer, OcrFormatting.Smart, OcrPunctuation.None);
        Check.Equal("Alpha line Beta line", smart.Lines[0], "smart 排版文本与版面分析一致");
        Check.Equal(colored[0].Quad, smart.Layer[0].Quad, "smart 排版 quad 与版面分析一致");
        TranslationOverlay overlay = TranslationLayout.Prepare(new[] { "Alpha line", "Beta line" },
            layer, TranslationLayout.SmartMerge);
        Check.Equal(1, overlay.Layer.Count, "翻译智能合并与 smart 排版段数一致");
        Check.Equal(2, overlay.Layer[0].SourceLineQuads.Count, "翻译分组保留逐源行 quad");
        Check.Equal((Rgb?)blue, overlay.Layer[0].TextColor, "翻译分组保留代表字色");

        // 3) 双栏样本走 smart 排版：两段，各自 quad 不跨栏
        var columnLayer = new List<OcrTextLine>
        {
            LayoutLine("左栏第一行说明文字", Quad(22, 31, 239, 30), 0),
            LayoutLine("右栏第一行说明文字", Quad(336, 30, 241, 33), 1),
            LayoutLine("左栏第二行说明文字", Quad(19, 63, 243, 35), 2),
            LayoutLine("右栏第二行说明文字", Quad(335, 63, 243, 35), 3),
        };
        OcrTransformResult columnSmart = OcrTextTransform.Apply(
            columnLayer.Select(l => l.Text).ToList(), columnLayer, OcrFormatting.Smart, OcrPunctuation.None);
        Check.Equal(2, columnSmart.Layer.Count, "双栏 smart 排版产出 2 段");
        Check.Equal("0,2", string.Join(",", columnSmart.Layer[0].SourceLineIndices), "左栏段源行索引 0,2");
        Check.Equal("1,3", string.Join(",", columnSmart.Layer[1].SourceLineIndices), "右栏段源行索引 1,3");
        Check.True(columnSmart.Layer[0].PixelBounds.X + columnSmart.Layer[0].PixelBounds.Width < 300 &&
                   columnSmart.Layer[1].PixelBounds.X > 300, "两段 quad 各自不跨栏");

        // 4) 与 P2 段落回填联动：段落带 SmartMergeTranslation + 逐源行 quad；
        //    非段落单行（标签 / 单元格 / 列表项）不带段落标记，回填按普通行处理。
        Check.True(columnSmart.Layer[0].SmartMergeTranslation && columnSmart.Layer[1].SmartMergeTranslation,
            "多行段落带 SmartMergeTranslation");
        var tableSmart = OcrTextTransform.Apply(
            new[] { "First name", "Order status", "Alice Smith", "Active now", "Bob Stone", "Paused now" },
            new[]
            {
                LayoutLine("First name", Quad(0, 0, 100, 20), 0),
                LayoutLine("Order status", Quad(150, 0, 110, 20), 1),
                LayoutLine("Alice Smith", Quad(0, 28, 105, 20), 2),
                LayoutLine("Active now", Quad(150, 28, 95, 20), 3),
                LayoutLine("Bob Stone", Quad(0, 56, 90, 20), 4),
                LayoutLine("Paused now", Quad(150, 56, 96, 20), 5),
            }, OcrFormatting.Smart, OcrPunctuation.None);
        Check.Equal(6, tableSmart.Layer.Count, "表格单元格 smart 排版各成 1 块");
        Check.True(tableSmart.Layer.All(l => !l.SmartMergeTranslation && l.PixelBounds.Width <= 110),
            "表格单元格不带段落标记、各自保持源框");

        // 5) 与 P3 排版联动：段落映射回源行槽位 → 长译文按源行节奏重排、不溢出、源行颜色逐行保留。
        var paragraphLayer = new List<OcrTextLine>
        {
            LayoutLine("第一行保持紧密间距写满一段内容", Quad(24, 28, 397, 32), 0, color: red),
            LayoutLine("第二行继续这段中文文本用于分段", Quad(24, 61, 398, 35), 1, color: blue),
        };
        OcrTransformResult paragraphSmart = OcrTextTransform.Apply(
            paragraphLayer.Select(l => l.Text).ToList(), paragraphLayer, OcrFormatting.Smart,
            OcrPunctuation.None);
        Check.Equal(1, paragraphSmart.Layer.Count, "段落 smart 排版合成 1 段");
        OcrTextLine paragraphLine = paragraphSmart.Layer[0];
        Check.Equal(2, paragraphLine.SourceLineQuads.Count, "段落带 2 条源行槽位 quad");
        OcrLayoutPlan plan = OcrTextPaint.Plan("这是翻译后的长段落文本，需要在源行槽位里折行排版并且不能溢出。",
            paragraphLine, translated: true, imageWidth: 640, imageHeight: 190);
        Check.Equal(2, plan.Lines.Count, "P3 排版按源行槽位折成 2 行");
        Check.True(plan.FontSize > 6 && plan.FontSize <= plan.FontSizeCap + 0.01,
            $"段落译文不超过源字号上限（cap {plan.FontSizeCap:0.##}，实际 {plan.FontSize:0.##}）");
        Check.False(plan.Overflowed, "段落译文不溢出");
        Check.Equal(string.Format("{0:0} vs {1:0}", paragraphLine.SourceLineQuads[0].Bounds.Left,
                paragraphLine.SourceLineQuads[1].Bounds.Left),
            string.Format("{0:0} vs {1:0}", plan.Lines[0].Bounds.Left, plan.Lines[1].Bounds.Left),
            "两行落回各自源行槽位左边界");
        Check.True(plan.Lines[1].Bounds.Top > plan.Lines[0].Bounds.Top + 20, "第二行沿源行距下移");
        Check.True(plan.Lines.Any(l => l.TextColor == red) && plan.Lines.Any(l => l.TextColor == blue),
            "P3 排版逐行使用保留的源行字色");
    }

    private static void OcrLayoutSampleCases()
    {
        // 报告样例 11 行（small 1x，P0-1/P0-2 后的文本 / quad 内联）：全宽标题独立、键值行同行分组、行带阅读顺序。
        (string Text, TextQuad Quad)[] sample =
        {
            ("DeepSeek V4.1 Flash auto/deepseek-v4.1-flash", Quad(5.5, 4.5, 404, 26)),
            ("商汤 DeepSeek V4.1 Flash·免费(关闭)、OpenCode Zen Free DeepSeek V4.1 Flash Free·免费(关闭)",
                Quad(6, 32, 697, 23)),
            ("WorkBuddy", Quad(6, 57, 87, 24)),
            ("剩余8.2/ 7,860积分", Quad(355, 57, 152, 23)),
            ("WorkBuddy Al", Quad(4, 82, 109, 24)),
            ("剩余158.78/820积分", Quad(354.5, 81, 166, 23)),
            ("OpenCode Go", Quad(4.5, 106, 108, 24)),
            ("剩余 5h 100%·7d 91%·本月 92%", Quad(355.5, 108, 245, 20)),
            ("Token", Quad(4, 131, 52, 25)),
            ("剩余≈3.7M/16M4/5个账号", Quad(357, 134, 222, 20)),
            ("近7天已省$0", Quad(3, 157, 112, 24)),
        };
        var sampleLayer = new List<OcrTextLine>();
        for (int i = 0; i < sample.Length; i++)
            sampleLayer.Add(LayoutLine(sample[i].Text, sample[i].Quad, i));
        IReadOnlyList<OcrParagraph> sampleResult = OcrLayoutAnalyzer.Analyze(
            sample.Select(line => line.Text).ToList(), sampleLayer);
        Check.Equal(7, sampleResult.Count, "样例 11 行按全宽标题 + 键值行 + 底行分成 7 块");
        Check.Equal("0|1|2,3|4,5|6,7|8,9|10",
            string.Join("|", sampleResult.Select(p => string.Join(",", p.SourceLineIndices))),
            "样例按行带 top→bottom、行内 left→right 输出");
        Check.Equal(sample[1].Text, sampleResult[1].Text, "全宽副标题 [1] 独立成块");
        Check.Equal("2,3", string.Join(",", sampleResult[2].SourceLineIndices), "第一行键值同行分组");
        Check.Equal("WorkBuddy剩余8.2/ 7,860积分", sampleResult[2].Text, "键值行左→右拼接");
        Check.Equal("6,7", string.Join(",", sampleResult[4].SourceLineIndices),
            "长状态值也与左标签同行分组");
        Check.True(sampleResult.All(p => !p.SourceLineIndices.Contains(1) || p.SourceLineIndices.Count == 1),
            "右列不并入副标题 / 标题段");

        // 全宽标题 + 双栏正文：标题独立在前，正文仍按左栏 / 右栏各成段（不退化）。
        var titleColumns = AnalyzeLayout(new[]
        {
            ("全宽标题横跨两栏", Quad(0, 0, 600, 28)),
            ("左栏第一行说明文字内容", Quad(0, 44, 240, 24)),
            ("右栏第一行说明文字内容", Quad(360, 44, 240, 24)),
            ("左栏第二行说明文字内容", Quad(0, 70, 240, 24)),
            ("右栏第二行说明文字内容", Quad(360, 70, 240, 24)),
        });
        Check.Equal(3, titleColumns.Count, "全宽标题与双栏正文分成 3 块");
        Check.Equal("全宽标题横跨两栏", titleColumns[0].Text, "全宽标题优先输出且独立");
        Check.Equal("左栏第一行说明文字内容左栏第二行说明文字内容", titleColumns[1].Text, "标题下左栏仍成段");
        Check.Equal("右栏第一行说明文字内容右栏第二行说明文字内容", titleColumns[2].Text, "标题下右栏仍成段");

        // 表格长数值 / 状态文本：TableItem 放宽后仍按单元格保留、不被纵向段落吞并。
        var numericTable = AnalyzeLayout(new[]
        {
            ("Model", Quad(0, 0, 100, 20)),
            ("剩余 5h 100%·7d 91%·本月 92%", Quad(150, 0, 220, 20)),
            ("Alpha", Quad(0, 28, 100, 20)),
            ("剩余158.78/820积分", Quad(150, 28, 220, 20)),
            ("Beta", Quad(0, 56, 100, 20)),
            ("剩余≈3.7M/16M4/5个账号", Quad(150, 56, 220, 20)),
        });
        Check.Equal(6, numericTable.Count, "长数值表格仍保留 6 个单元格");
        Check.True(numericTable.All(p => p.Kind == OcrParagraphKind.TableCell), "长数值单元格归类 TableCell");
        Check.Equal("剩余 5h 100%·7d 91%·本月 92%", numericTable[3].Text, "长状态值完整保留为独立单元格");
    }
}
