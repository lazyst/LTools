using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// B5：翻译单元语义合并与译文原位重绘。对照 Snow Shot v1.9.3 的
/// <c>mergeOcrLayoutImpl → lineSegments → regions → paragraphs</c> 口径，
/// 覆盖换行同句 / 中文长句 / 标点续行 / 连字符 / 列表 / 按钮 / 标题 / 键值 / 多栏，
/// 以及合并后的源行几何、逐行颜色、字号上限、折行、回填与导出。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void OcrSemanticMergeCases()
    {
        OcrSemanticMergeCardSampleCases();
        OcrSemanticMergeRulesCases();
        OcrSemanticMergeGeometryAndLayoutCases();
        OcrSemanticMergeBackfillAndExportCases();
    }

    private static readonly Rgb SemanticTitleColor = new(52, 53, 66);
    private static readonly Rgb SemanticBlueColor = new(54, 129, 224);
    private static readonly Rgb SemanticGray1 = new(109, 118, 126);
    private static readonly Rgb SemanticGray2 = new(129, 130, 143);
    private static readonly Rgb SemanticGray3 = new(126, 123, 144);
    private static readonly Rgb SemanticButtonColor = new(54, 57, 60);

    private static OcrTextLine CardLine(string text, TextQuad quad, int index, Rgb color, Rect ink,
        Rgb? background = null) => new()
    {
        Index = index,
        Text = text,
        Quad = quad,
        Direction = OcrTextDirection.Horizontal,
        SourceLineIndices = new[] { index },
        TextColor = color,
        HasTextColor = true,
        BackgroundColor = background ?? Rgb.White,
        SourceInkBounds = ink,
    };

    private static List<OcrTextLine> GitHubCardLines() => new()
    {
        CardLine("Pin your homepage", Quad(27, 18, 164, 26), 0, SemanticTitleColor,
            new Rect(5.3, 4.1, 154.2, 18.5)),
        CardLine("New", Quad(315, 12, 50, 33), 1, SemanticBlueColor,
            new Rect(5.5, 3.3, 44.1, 25.2)),
        CardLine("Choose whether github.com opens to", Quad(26, 52, 302, 28), 2, SemanticGray1,
            new Rect(6.4, 5.8, 290.2, 18.3)),
        CardLine("Home or Feed. Select the pin next to either", Quad(25, 79, 340, 28), 3,
            SemanticGray2, new Rect(7.3, 4.2, 331.2, 18.6)),
        CardLine("one.", Quad(24, 105, 47, 28), 4, SemanticGray3, new Rect(8.4, 9.5, 31, 10.2)),
        CardLine("Got it", Quad(35, 155, 55, 29), 5, SemanticButtonColor,
            new Rect(9, 9, 37, 12), new Rgb(246, 248, 250)),
    };

    private static readonly string[] GitHubCardTranslations =
    {
        "固定到您的主页",
        "选择 github.com 打开时显示“主页”还是“动态”。点击任一选项旁边的图钉。",
        "明白了",
        "新建",
    };

    private static void OcrSemanticMergeCardSampleCases()
    {
        List<OcrTextLine> card = GitHubCardLines();
        var texts = card.Select(l => l.Text).ToList();
        IReadOnlyList<OcrParagraph> paragraphs = OcrLayoutAnalyzer.Analyze(texts, card);
        Check.Equal(4, paragraphs.Count, "B5 样例 6 个 OCR 行合成 4 个翻译单元（标题 / 正文 / 按钮 / 徽标）");
        Check.Equal("0|2,3,4|5|1",
            string.Join("|", paragraphs.Select(p => string.Join(",", p.SourceLineIndices))),
            "B5 样例单元源行映射：标题 [0] / 正文 [2,3,4] / 按钮 [5] / 徽标 [1]");
        Check.Equal("Pin your homepage", paragraphs[0].Text, "B5 标题独立且文本原样");
        Check.Equal("Choose whether github.com opens to Home or Feed. Select the pin next to either one.",
            paragraphs[1].Text, "B5 正文三行合并为同一段（补空格）");
        Check.Equal("Got it", paragraphs[2].Text, "B5 按钮独立且文本原样");
        Check.Equal("New", paragraphs[3].Text, "B5 徽标独立且文本原样");
        Check.True(paragraphs[1].IsParagraph, "B5 正文合并段带段落标记");
        Check.False(paragraphs[0].IsParagraph || paragraphs[2].IsParagraph || paragraphs[3].IsParagraph,
            "B5 标题 / 按钮 / 徽标是单行单元，不带段落标记");
        Check.Equal(OcrParagraphKind.Paragraph, paragraphs[0].Kind, "B5 标题不误归表格单元格");
        Check.Equal(OcrParagraphKind.Label, paragraphs[3].Kind, "B5 徽标归独立标签");
        Check.Equal(3, paragraphs[1].SourceLineQuads.Count, "B5 合并段保留 3 条源行 quad");
        Check.Equal(3, paragraphs[1].SourceLineInkBounds.Count, "B5 合并段保留 3 条源行墨迹框");
        Check.Equal(3, paragraphs[1].SourceLineTexts.Count, "B5 合并段保留 3 条源行原文");
        Check.Equal("Choose whether github.com opens to|Home or Feed. Select the pin next to either|one.",
            string.Join("|", paragraphs[1].SourceLineTexts), "B5 逐源行原文与源行索引对齐");
        Check.Equal((Rgb?)SemanticGray1, paragraphs[1].SourceLineTextColors[0], "B5 源行 0 颜色保留");
        Check.Equal((Rgb?)SemanticGray2, paragraphs[1].SourceLineTextColors[1], "B5 源行 1 颜色保留");
        Check.Equal((Rgb?)SemanticGray3, paragraphs[1].SourceLineTextColors[2], "B5 源行 2 颜色保留");
        Check.True(paragraphs[1].SourceLineInkBounds[0].Equals(card[2].SourceInkBounds) &&
                   paragraphs[1].SourceLineInkBounds[1].Equals(card[3].SourceInkBounds) &&
                   paragraphs[1].SourceLineInkBounds[2].Equals(card[4].SourceInkBounds),
            "B5 合并段逐源行墨迹框与输入一致");

        TranslationOverlay original = TranslationLayout.Prepare(texts, card, TranslationLayout.Original);
        Check.Equal(6, original.Texts.Count, "B5 按原行仍是 6 个单元（不合并）");
        TranslationOverlay overlay = TranslationLayout.Prepare(texts, card, TranslationLayout.SmartMerge);
        Check.Equal(4, overlay.Texts.Count, "B5 智能合并准备 4 个翻译单元");
        Check.Equal("0|2,3,4|5|1",
            string.Join("|", overlay.Layer.Select(l => string.Join(",", l.SourceLineIndices))),
            "B5 翻译单元映射与版面分析一致");
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, GitHubCardTranslations);
        Check.Equal(4, replaced.Texts.Count, "B5 译文替换保持 4 个单元");
        Check.Equal("固定到您的主页", replaced.Texts[0], "B5 标题译文");
        Check.Equal(GitHubCardTranslations[1], replaced.Texts[1], "B5 正文译文整句保留");
        Check.Equal("明白了", replaced.Texts[2], "B5 按钮译文");
        Check.Equal("新建", replaced.Texts[3], "B5 徽标译文");
        Check.Equal("Pin your homepage", replaced.Layer[0].SourceLineTexts[0], "B5 换字后标题源文保留");
        Check.Equal("Choose whether github.com opens to|Home or Feed. Select the pin next to either|one.",
            string.Join("|", replaced.Layer[1].SourceLineTexts), "B5 换字后合并段逐源行源文保留");
        Check.Equal(3, replaced.Layer[1].SourceLineInkBounds.Count, "B5 换字后逐源行墨迹框保留");
        Check.Equal(3, replaced.Layer[1].SourceLineQuads.Count, "B5 换字后逐源行 quad 保留");
        Check.True(replaced.Layer[1].SmartMergeTranslation, "B5 换字后合并标记保留");
    }

    private static void OcrSemanticMergeRulesCases()
    {
        // 中文长句换行合并（不补空格）。
        IReadOnlyList<OcrParagraph> cjkLong = AnalyzeLayout(new[]
        {
            ("这是一个很长的中文句子，需要在", Quad(20, 20, 260, 24)),
            ("界面里自动折行并且合并成同一段", Quad(20, 46, 260, 24)),
            ("翻译单元后再原位重绘译文。", Quad(20, 72, 260, 24)),
        });
        Check.Equal(1, cjkLong.Count, "B5 中文长句三行合并成一个翻译单元");
        Check.Equal("这是一个很长的中文句子，需要在界面里自动折行并且合并成同一段翻译单元后再原位重绘译文。",
            cjkLong[0].Text, "B5 中文长句合并文本不补空格");

        // 行尾逗号 / 无标点续行：同一段；连字符续行去连字符。
        IReadOnlyList<OcrParagraph> comma = AnalyzeLayout(new[]
        {
            ("Select the option you prefer,", Quad(0, 0, 220, 20)),
            ("then confirm your choice", Quad(0, 24, 220, 20)),
        });
        Check.Equal(1, comma.Count, "B5 行尾逗号续行合并");
        Check.True(comma[0].Text.Contains("Select the option you prefer,") &&
                   comma[0].Text.Contains("then confirm your choice"), "B5 行尾逗号两段文字都在");
        IReadOnlyList<OcrParagraph> plain = AnalyzeLayout(new[]
        {
            ("First line continues", Quad(0, 0, 200, 20)),
            ("on the next line", Quad(0, 24, 200, 20)),
        });
        Check.Equal(1, plain.Count, "B5 无标点续行合并");
        Check.Equal("First line continues on the next line", plain[0].Text, "B5 无标点续行补空格");
        IReadOnlyList<OcrParagraph> hyphen = AnalyzeLayout(new[]
        {
            ("multi-", Quad(0, 0, 120, 20)),
            ("line word", Quad(0, 24, 160, 20)),
        });
        Check.Equal(1, hyphen.Count, "B5 行尾连字符续行合并");
        Check.Equal("multiline word", hyphen[0].Text, "B5 行尾连字符合并去掉连字符");

        // 行尾句号 / 问号 / 感叹号：正常行距仍是同一段；大段距才分开。
        IReadOnlyList<OcrParagraph> tightPeriod = AnalyzeLayout(new[]
        {
            ("First sentence ends here.", Quad(0, 0, 240, 20)),
            ("Second sentence follows", Quad(0, 24, 240, 20)),
        });
        Check.Equal(1, tightPeriod.Count, "B5 行尾句号正常行距仍合并为同一段");
        IReadOnlyList<OcrParagraph> question = AnalyzeLayout(new[]
        {
            ("Is this the first question?", Quad(0, 0, 240, 20)),
            ("Yes it is", Quad(0, 44, 240, 20)),
        });
        Check.Equal(2, question.Count, "B5 行尾问号 + 大段距分成两段");
        IReadOnlyList<OcrParagraph> exclaim = AnalyzeLayout(new[]
        {
            ("This is the first line!", Quad(0, 0, 240, 20)),
            ("And this is the next", Quad(0, 44, 240, 20)),
        });
        Check.Equal(2, exclaim.Count, "B5 行尾感叹号 + 大段距分成两段");

        // 编号 / 列表项各自独立，不并入上一段，也不跨项合并。
        IReadOnlyList<OcrParagraph> list = AnalyzeLayout(new[]
        {
            ("说明文字接着看", Quad(24, 28, 300, 26)),
            ("1. First item", Quad(24, 64, 150, 20)),
            ("2. Second item", Quad(24, 88, 150, 20)),
            ("• Bullet one", Quad(24, 112, 150, 20)),
            ("• Bullet two", Quad(24, 136, 150, 20)),
        });
        Check.Equal(5, list.Count, "B5 编号 / 列表项不并入正文、不跨项合并");
        Check.Equal("1. First item,2. Second item,• Bullet one,• Bullet two",
            string.Join(",", list.Skip(1).Select(p => p.Text)), "B5 列表项文本原样");
        Check.True(list.Skip(1).All(p => p.Kind == OcrParagraphKind.ListItem), "B5 列表项归类 ListItem");

        // 按钮 / 居中标题 / 短标签与正文分离。
        IReadOnlyList<OcrParagraph> button = AnalyzeLayout(new[]
        {
            ("Choose the option that fits your needs best.", Quad(0, 0, 300, 20)),
            ("Continue", Quad(110, 42, 80, 20)),
        });
        Check.Equal(2, button.Count, "B5 按钮不并入正文");
        Check.Equal("Continue", button[1].Text, "B5 按钮文本原样");
        IReadOnlyList<OcrParagraph> centered = AnalyzeLayout(new[]
        {
            ("Welcome to Settings", Quad(100, 0, 200, 26)),
            ("Choose an option below to continue", Quad(40, 50, 320, 28)),
            ("and review your changes before saving", Quad(40, 78, 320, 28)),
        });
        Check.Equal(2, centered.Count, "B5 居中标题不并入正文，正文两行合并");
        Check.Equal("Welcome to Settings", centered[0].Text, "B5 居中标题独立");
        Check.Equal("Choose an option below to continue and review your changes before saving",
            centered[1].Text, "B5 居中标题下正文合并");
        IReadOnlyList<OcrParagraph> label = AnalyzeLayout(new[]
        {
            ("说明文字接着看", Quad(17, 24, 193, 40)),
            ("Version", Quad(24, 80, 120, 40)),
            ("第二段继续说明文字", Quad(17, 136, 193, 40)),
        });
        Check.Equal(3, label.Count, "B5 短标签与上下正文分离");

        // 键值左右列：同一视觉行左右拼成一个单元，不纵向串列、不跨列合并。
        IReadOnlyList<OcrParagraph> keyValue = AnalyzeLayout(new[]
        {
            ("Name", Quad(0, 0, 60, 20)),
            ("Alice", Quad(200, 0, 80, 20)),
            ("Role", Quad(0, 24, 60, 20)),
            ("Admin", Quad(200, 24, 80, 20)),
            ("Team", Quad(0, 48, 60, 20)),
            ("Core", Quad(200, 48, 80, 20)),
        });
        Check.Equal(3, keyValue.Count, "B5 键值左右列按视觉行分成 3 个单元");
        Check.Equal("Name Alice|Role Admin|Team Core",
            string.Join("|", keyValue.Select(p => p.Text)), "B5 键值行左→右拼接，不纵向串列");
        Check.Equal("0,1|2,3|4,5",
            string.Join("|", keyValue.Select(p => string.Join(",", p.SourceLineIndices))),
            "B5 键值行源行索引成对保留");

        // 多栏不跨列合并（每列至少 2 行才成立列结构）。
        IReadOnlyList<OcrParagraph> columns = AnalyzeLayout(new[]
        {
            ("左栏第一行说明文字", Quad(22, 31, 239, 30)),
            ("右栏第一行说明文字", Quad(336, 30, 241, 33)),
            ("左栏第二行说明文字", Quad(19, 63, 243, 35)),
            ("右栏第二行说明文字", Quad(335, 63, 243, 35)),
        });
        Check.Equal(2, columns.Count, "B5 双栏不跨列合并");
        Check.Equal("左栏第一行说明文字左栏第二行说明文字", columns[0].Text, "B5 左栏成段");
        Check.Equal("右栏第一行说明文字右栏第二行说明文字", columns[1].Text, "B5 右栏成段");
    }

    private static void OcrSemanticMergeGeometryAndLayoutCases()
    {
        List<OcrTextLine> card = GitHubCardLines();
        var texts = card.Select(l => l.Text).ToList();
        OcrTransformResult smart = OcrTextTransform.Apply(texts, card, OcrFormatting.Smart,
            OcrPunctuation.None);
        Check.Equal(4, smart.Layer.Count, "B5 smart 排版与翻译合并都是 4 个单元");
        Check.Equal("Choose whether github.com opens to|Home or Feed. Select the pin next to either|one.",
            string.Join("|", smart.Layer[1].SourceLineTexts), "B5 smart 合并层保留逐源行原文");
        Check.Equal(3, smart.Layer[1].SourceLineInkBounds.Count, "B5 smart 合并层保留逐源行墨迹框");
        Check.True(smart.Layer[1].SmartMergeTranslation, "B5 smart 合并层带 SmartMergeTranslation");

        TranslationOverlay overlay = TranslationLayout.Prepare(texts, card, TranslationLayout.SmartMerge);
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, GitHubCardTranslations);
        OcrTextLine body = replaced.Layer[1];

        // 真实 WPF 度量：字号上限取源行墨迹（约 16.14px），不是 OCR 框高 / 译文长度。
        OcrLayoutPlan bodyPlan = OcrTextPaint.Plan(GitHubCardTranslations[1], body, true, 365, 198);
        Near(16.14, bodyPlan.FontSizeCap, 0.35, "B5 正文合并段字号上限按逐源行墨迹加权中位");
        Check.True(bodyPlan.FontSize <= bodyPlan.FontSizeCap + 0.01 &&
                   bodyPlan.FontSize >= bodyPlan.FontSizeCap * 0.95,
            $"B5 正文译文贴近源字号上限（cap {bodyPlan.FontSizeCap:0.##}，实际 {bodyPlan.FontSize:0.##}）");
        Check.Equal(2, bodyPlan.Lines.Count, "B5 正文译文按整段宽度折成 2 行（不被短尾行拖成 3 行缩字）");
        Check.False(bodyPlan.Overflowed, "B5 正文译文不溢出");
        Check.Equal(GitHubCardTranslations[1], string.Concat(bodyPlan.Lines.Select(l => l.Text)),
            "B5 正文译文全部字符保留");
        Check.True(bodyPlan.Lines[0].Bounds.Top >= 51 && bodyPlan.Lines[0].Bounds.Top <= 54,
            $"B5 正文译文首行回到源正文首行位置（{bodyPlan.Lines[0].Bounds.Top:0.##}）");
        Check.True(bodyPlan.Lines[1].Bounds.Top > bodyPlan.Lines[0].Bounds.Top + 20 &&
                   bodyPlan.Lines[1].Bounds.Top < bodyPlan.Lines[0].Bounds.Top + 32,
            "B5 正文译文第二行沿源行节奏下移");
        Check.False("，。！？；：、）】》」』”’".Contains(bodyPlan.Lines[1].Text[0]),
            "B5 正文译文续行不以收尾标点开头");
        Check.True(bodyPlan.Lines.All(l => l.TextColor == body.TextColor),
            "B5 合并段译文使用代表色（不混入逐行估色差异）");
        Check.Equal(SemanticGray2, body.TextColor, "B5 合并段代表色取面积最大的源行");

        OcrLayoutPlan titlePlan = OcrTextPaint.Plan(GitHubCardTranslations[0], replaced.Layer[0], true,
            365, 198);
        Near(16.65, titlePlan.FontSizeCap, 0.35, "B5 标题字号上限取源行墨迹（不是译文宽度）");
        Check.True(titlePlan.FontSize <= titlePlan.FontSizeCap + 0.01 && titlePlan.Lines.Count == 1,
            "B5 标题单行不缩字不溢出");
        Check.Equal(SemanticTitleColor, titlePlan.Lines[0].TextColor, "B5 标题保留源字色");
        OcrLayoutPlan buttonPlan = OcrTextPaint.Plan(GitHubCardTranslations[2], replaced.Layer[2], true,
            365, 198);
        Check.True(buttonPlan.FontSize <= buttonPlan.FontSizeCap + 0.01 && buttonPlan.Lines.Count == 1,
            "B5 按钮单行不缩字");
        Check.Equal(SemanticButtonColor, buttonPlan.Lines[0].TextColor, "B5 按钮保留源字色");
        OcrLayoutPlan badgePlan = OcrTextPaint.Plan(GitHubCardTranslations[3], replaced.Layer[3], true,
            365, 198);
        Check.True(badgePlan.FontSize <= badgePlan.FontSizeCap + 0.01 && badgePlan.Lines.Count == 1,
            "B5 徽标单行不缩字");
        Check.Equal(SemanticBlueColor, badgePlan.Lines[0].TextColor, "B5 徽标保留蓝色");

        // 假度量：合并段字号上限由逐源行原文 + 墨迹决定，与译文内容长短无关；源行槽位过窄时按整段重排。
        var fake = new FakeOcrMeasurer();
        OcrTextLine synthetic = new()
        {
            Index = 0,
            Text = "Choose whether github.com opens to Home or Feed. Select the pin next to either one.",
            Quad = Quad(24, 52, 340, 81),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
            SourceLineQuads = new[]
            {
                Quad(26, 52, 302, 28),
                Quad(25, 79, 340, 28),
                Quad(24, 105, 47, 28),
            },
            SourceLineInkBounds = new[]
            {
                new Rect(6.4, 5.8, 290.2, 18.3),
                new Rect(7.3, 4.2, 331.2, 18.6),
                new Rect(8.4, 9.5, 31, 10.2),
            },
            SourceLineTexts = new[]
            {
                "Choose whether github.com opens to",
                "Home or Feed. Select the pin next to either",
                "one.",
            },
            TextColor = SemanticGray2,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        OcrLayoutPlan fakeShort = OcrTypographyEngine.Plan("译", synthetic, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 365, ImageHeight = 198 });
        OcrLayoutPlan fakeLong = OcrTypographyEngine.Plan(GitHubCardTranslations[1], synthetic, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 365, ImageHeight = 198 });
        Near(fakeShort.FontSizeCap, fakeLong.FontSizeCap, 0.001, "B5 合并段字号上限不随译文长短变化");
        Check.True(fakeLong.FontSizeCap < 20 && fakeLong.FontSizeCap > 10,
            $"B5 合并段字号上限来自源行墨迹（{fakeLong.FontSizeCap:0.##}），不是 OCR 框高 23.3");
        Check.True(fakeLong.FontSize <= fakeLong.FontSizeCap + 0.01, "B5 假度量译文不超源字号上限");
        Near(26.5, fakeLong.SourceMetrics.LineAdvance, 0.01, "B5 合并段行距保留源行节奏 26.5");

        // 长译文溢出 / 向下扩展路径仍完整保留全部字符。
        string longText = new('译', 1500);
        OcrLayoutPlan longPlan = OcrTextPaint.Plan(longText, body, true, 365, 198);
        Check.True(longPlan.Expanded || longPlan.Overflowed, "B5 长译文触发向下扩展或溢出标记");
        Check.Equal(longText, string.Concat(longPlan.Lines.Select(l => l.Text)),
            "B5 长译文溢出 / 扩展仍保留全部字符");
        Check.True(longPlan.FontSize >= OcrTypographyEngine.MinFontSize - 0.01,
            $"B5 长译文不小于最小字号（{longPlan.FontSize:0.##}）");
    }

    private static void OcrSemanticMergeBackfillAndExportCases()
    {
        List<OcrTextLine> card = GitHubCardLines();
        var texts = card.Select(l => l.Text).ToList();
        TranslationOverlay overlay = TranslationLayout.Prepare(texts, card, TranslationLayout.SmartMerge);
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, GitHubCardTranslations);

        // 逐源行墨迹回填：三行正文各自的墨迹被擦除，不波及行外 / 按钮区；按钮 chip 边框 / 背景保留。
        OcrPixelRegion bodyRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[1], 365, 198, true);
        Check.True(bodyRegion.Contains(60, 62), "B5 正文源行 0 墨迹被擦除");
        Check.True(bodyRegion.Contains(200, 90), "B5 正文源行 1 墨迹被擦除");
        Check.True(bodyRegion.Contains(40, 119), "B5 正文源行 2 墨迹被擦除");
        Check.False(bodyRegion.Contains(200, 140), "B5 正文回填不波及按钮 / 空白区域");
        var spaced = new OcrTextLine
        {
            Index = 0,
            Quad = Quad(0, 0, 200, 70),
            SmartMergeTranslation = true,
            SourceLineQuads = new[] { Quad(0, 0, 200, 24), Quad(0, 38, 200, 24) },
            SourceLineInkBounds = new[] { new Rect(4, 4, 180, 14), new Rect(4, 4, 180, 14) },
        };
        OcrPixelRegion spacedRegion = OcrBackfillPlanner.PlanLine(spaced, 200, 70, true);
        Check.True(spacedRegion.Contains(50, 12) && spacedRegion.Contains(50, 48),
            "B5 宽松行距合并段逐源行墨迹被擦除");
        Check.False(spacedRegion.Contains(50, 30), "B5 宽松行距合并段行间进度条 / 空白保留");
        OcrPixelRegion buttonRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[2], 365, 198, true);
        Check.True(buttonRegion.Contains(60, 170), "B5 按钮文字墨迹被擦除");
        Check.False(buttonRegion.Contains(37, 170), "B5 按钮 chip 边框保留");
        Check.False(buttonRegion.Contains(50, 158), "B5 按钮 chip 背景保留");
        OcrPixelRegion badgeRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[3], 365, 198, true);
        Check.True(badgeRegion.Contains(335, 25), "B5 徽标文字墨迹被擦除");
        Check.False(badgeRegion.Contains(200, 100), "B5 徽标回填不波及正文区域");

        // 复制 / 导出：译文单元列表完整，导出图尺寸与原图一致，选区层与单元一一对应。
        Check.Equal(string.Join("\n", GitHubCardTranslations), string.Join("\n", replaced.Texts),
            "B5 复制 / 导出共用合并后的 4 个译文单元");
        Check.Equal(4, replaced.Layer.Count, "B5 选区层与 4 个译文单元一一对应");
        Check.Equal("2,3,4", string.Join(",", replaced.Layer[1].SourceLineIndices),
            "B5 合并单元保留源行索引供选区映射");
        BitmapSource? exported = OcrImageRenderer.Render(Solid(365, 198, Colors.White),
            replaced.Layer, replaced.Texts, includeSource: true, fillBackground: true, translated: true);
        Check.True(exported != null, "B5 合并译文能导出为图片");
        Check.True(exported != null && exported.PixelWidth == 365 && exported.PixelHeight == 198,
            "B5 导出图尺寸与原图一致");
        Check.Equal(Colors.White, exported == null ? Colors.Black : PixelAt(exported, 350, 190),
            "B5 导出图文字区域外保持原底色");
    }
}
