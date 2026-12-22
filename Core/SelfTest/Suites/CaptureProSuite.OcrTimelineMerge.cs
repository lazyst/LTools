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
/// B6：时间线 / 列表条目分组与译文原位重绘。对照 Snow Shot v1.9.3
/// （段落模型分组 + <c>mergeOcrParagraphs</c>）的观感，在几何分析里补齐
/// 样式切换（灰字小号元信息 vs 正文）、条目间空隙 + 短行、短标签后接宽正文
/// 的边界规则；覆盖时间线条目、列表续行、链接行、深色标签、多栏、排版 / 回填 / 导出。
/// </summary>
internal static partial class CaptureProSuite
{
    private static readonly Rgb TimelineTitleColor = new(50, 58, 66);
    private static readonly Rgb TimelineBody1 = new(75, 74, 99);
    private static readonly Rgb TimelineBody2 = new(70, 66, 76);
    private static readonly Rgb TimelineBody3 = new(75, 83, 127);
    private static readonly Rgb TimelineBody4 = new(99, 73, 79);
    private static readonly Rgb TimelineBody5 = new(103, 101, 111);
    private static readonly Rgb TimelineBody6 = new(93, 88, 106);
    private static readonly Rgb TimelineBody7 = new(81, 91, 115);
    private static readonly Rgb TimelineTime1 = new(148, 135, 148);
    private static readonly Rgb TimelineTime2 = new(152, 140, 152);
    private static readonly Rgb TimelineTime3 = new(140, 134, 152);
    private static readonly Rgb TimelineTime4 = new(152, 139, 152);
    private static readonly Rgb TimelineLinkColor = new(135, 139, 152);

    private static List<OcrTextLine> TimelineCardLines() => new()
    {
        CardLine("Latest from our changelog", Quad(17, 29, 219, 25), 0, TimelineTitleColor,
            new Rect(5.3, 4.2, 209.5, 17.2)),
        CardLine("10 hours ago", Quad(53, 68, 95, 23), 1, TimelineTime1,
            new Rect(5.4, 5.7, 85.2, 13.7)),
        CardLine("Email notification fixes on github.com", Quad(53, 92, 299, 25), 2, TimelineBody1,
            new Rect(5.3, 4.0, 290.4, 17.6)),
        CardLine("10 hours ago", Quad(54, 131, 94, 23), 3, TimelineTime2,
            new Rect(4.4, 5.7, 85.3, 13.7)),
        CardLine("Claude Opus 5.6 and Claude Sonnet 5.6", Quad(54, 156, 313, 23), 4, TimelineBody2,
            new Rect(4.0, 4.0, 306.0, 18.0)),
        CardLine("in GitHub Copilot", Quad(52, 180, 145, 26), 5, TimelineBody3,
            new Rect(6.3, 4.3, 133.4, 17.2)),
        CardLine("14 hours ago", Quad(55, 221, 93, 21), 6, TimelineTime3,
            new Rect(4.0, 5.0, 85.0, 14.0)),
        CardLine("Issue timeline preview on by default and", Quad(52, 243, 322, 26), 7,
            TimelineBody4, new Rect(7.0, 6.0, 311.0, 18.0)),
        CardLine("draft issue status", Quad(54, 270, 138, 23), 8, TimelineBody5,
            new Rect(4.0, 4.0, 130.0, 15.0)),
        CardLine("18 hours ago", Quad(55, 310, 93, 20), 9, TimelineTime4,
            new Rect(4.0, 5.0, 85.0, 14.0)),
        CardLine("GPT-Ada is now in private preview for", Quad(53, 332, 300, 25), 10, TimelineBody6,
            new Rect(5.0, 4.0, 292.0, 18.0)),
        CardLine("GitHub Copilot", Quad(53, 358, 125, 24), 11, TimelineBody7,
            new Rect(5.0, 5.0, 116.0, 18.0)),
        CardLine("View changelog →", Quad(53, 396, 132, 23), 12, TimelineLinkColor,
            new Rect(5.0, 6.0, 122.0, 14.0)),
    };

    private static readonly string[] TimelineTranslations =
    {
        "最新更新日志",
        "10小时前",
        "电子邮件通知修复在 github.com",
        "10小时前",
        "GitHub Copilot 中的 Claude Opus 5.6 和 Claude Sonnet 5.6",
        "14小时前",
        "默认显示问题时间线预览和问题草稿状态",
        "18小时前",
        "GPT-Ada 现已在 GitHub Copilot 中进入内部预览阶段",
        "查看更新日志 →",
    };

    private static void OcrTimelineMergeCases()
    {
        OcrTimelineSampleCases();
        OcrTimelineRulesCases();
        OcrTimelineLayoutAndBackfillCases();
    }

    private static void OcrTimelineSampleCases()
    {
        List<OcrTextLine> card = TimelineCardLines();
        var texts = card.Select(l => l.Text).ToList();
        IReadOnlyList<OcrParagraph> paragraphs = OcrLayoutAnalyzer.Analyze(texts, card);
        Check.Equal(10, paragraphs.Count,
            "B6 时间线样例 13 个 OCR 行分成 10 个翻译单元（标题 + 4×(时间 + 正文) + 链接）");
        Check.Equal("0|1|2|3|4,5|6|7,8|9|10,11|12",
            string.Join("|", paragraphs.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 时间线单元源行映射：每条时间 / 正文各自独立，正文折行合并");
        Check.Equal("Latest from our changelog", paragraphs[0].Text, "B6 标题独立");
        Check.Equal("10 hours ago", paragraphs[1].Text, "B6 第 1 条时间独立");
        Check.Equal("Email notification fixes on github.com", paragraphs[2].Text, "B6 第 1 条正文独立");
        Check.Equal("10 hours ago", paragraphs[3].Text, "B6 第 2 条时间独立");
        Check.Equal("Claude Opus 5.6 and Claude Sonnet 5.6 in GitHub Copilot", paragraphs[4].Text,
            "B6 第 2 条正文两行合并整句");
        Check.Equal("14 hours ago", paragraphs[5].Text, "B6 第 3 条时间独立");
        Check.Equal("Issue timeline preview on by default and draft issue status", paragraphs[6].Text,
            "B6 第 3 条正文两行合并整句");
        Check.Equal("18 hours ago", paragraphs[7].Text, "B6 第 4 条时间独立");
        Check.Equal("GPT-Ada is now in private preview for GitHub Copilot", paragraphs[8].Text,
            "B6 第 4 条正文两行合并整句");
        Check.Equal("View changelog →", paragraphs[9].Text, "B6 底部链接行独立");
        Check.True(paragraphs[4].IsParagraph && paragraphs[6].IsParagraph && paragraphs[8].IsParagraph,
            "B6 正文折行单元带段落标记");
        Check.False(paragraphs[0].IsParagraph || paragraphs[1].IsParagraph || paragraphs[2].IsParagraph ||
                    paragraphs[3].IsParagraph || paragraphs[5].IsParagraph || paragraphs[7].IsParagraph ||
                    paragraphs[9].IsParagraph, "B6 标题 / 时间 / 单行正文 / 链接不带段落标记");
        Check.True(paragraphs[4].SourceLineIndices.SequenceEqual(new[] { 4, 5 }) &&
                   paragraphs[6].SourceLineIndices.SequenceEqual(new[] { 7, 8 }) &&
                   paragraphs[8].SourceLineIndices.SequenceEqual(new[] { 10, 11 }),
            "B6 三条折行正文保留各自源行索引");
        Check.Equal("Claude Opus 5.6 and Claude Sonnet 5.6|in GitHub Copilot",
            string.Join("|", paragraphs[4].SourceLineTexts), "B6 折行正文保留逐源行原文");
        Check.Equal("Issue timeline preview on by default and|draft issue status",
            string.Join("|", paragraphs[6].SourceLineTexts), "B6 第 3 条折行正文逐源行原文保留");
        Check.Equal("GPT-Ada is now in private preview for|GitHub Copilot",
            string.Join("|", paragraphs[8].SourceLineTexts), "B6 第 4 条折行正文逐源行原文保留");
        Check.True(paragraphs[4].SourceLineQuads.Count == 2 && paragraphs[4].SourceLineInkBounds.Count == 2 &&
                   paragraphs[6].SourceLineQuads.Count == 2 && paragraphs[6].SourceLineInkBounds.Count == 2 &&
                   paragraphs[8].SourceLineQuads.Count == 2 && paragraphs[8].SourceLineInkBounds.Count == 2,
            "B6 折行正文保留逐源行 quad 与墨迹框");
        Check.Equal((Rgb?)TimelineBody2, paragraphs[4].SourceLineTextColors[0], "B6 折行正文源行 0 颜色保留");
        Check.Equal((Rgb?)TimelineBody3, paragraphs[4].SourceLineTextColors[1], "B6 折行正文源行 1 颜色保留");
        Check.Equal(TimelineTime1, paragraphs[1].TextColor, "B6 时间行保留灰色字色");
        Check.Equal(TimelineLinkColor, paragraphs[9].TextColor, "B6 链接行保留灰色字色");

        TranslationOverlay original = TranslationLayout.Prepare(texts, card, TranslationLayout.Original);
        Check.Equal(13, original.Texts.Count, "B6 按原行仍是 13 个单元（不合并）");
        TranslationOverlay overlay = TranslationLayout.Prepare(texts, card, TranslationLayout.SmartMerge);
        Check.Equal(10, overlay.Texts.Count, "B6 智能合并准备 10 个翻译单元");
        Check.Equal("0|1|2|3|4,5|6|7,8|9|10,11|12",
            string.Join("|", overlay.Layer.Select(l => string.Join(",", l.SourceLineIndices))),
            "B6 翻译单元映射与版面分析一致");
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, TimelineTranslations);
        Check.Equal(string.Join("\n", TimelineTranslations), string.Join("\n", replaced.Texts),
            "B6 译文按 10 个单元一一替换");
        Check.Equal("Claude Opus 5.6 and Claude Sonnet 5.6|in GitHub Copilot",
            string.Join("|", replaced.Layer[4].SourceLineTexts), "B6 换字后折行正文源文保留");
        Check.Equal(2, replaced.Layer[4].SourceLineInkBounds.Count, "B6 换字后逐源行墨迹框保留");
        Check.True(replaced.Layer[4].SmartMergeTranslation, "B6 换字后正文合并标记保留");
        Check.Equal(TimelineTime2, replaced.Layer[3].TextColor, "B6 换字后时间行颜色保留");
        Check.False(replaced.Layer[1].SmartMergeTranslation || replaced.Layer[3].SmartMergeTranslation ||
                    replaced.Layer[5].SmartMergeTranslation || replaced.Layer[7].SmartMergeTranslation ||
                    replaced.Layer[9].SmartMergeTranslation, "B6 时间 / 链接单元不是合并段");
    }

    private static OcrTextLine TimelineLine(string text, int index, double x, double y, double w, double h,
        Rgb color, double inkW, double inkH)
    {
        var quad = Quad(x, y, w, h);
        return new OcrTextLine
        {
            Index = index,
            Text = text,
            Quad = quad,
            Direction = OcrTextDirection.Horizontal,
            SourceLineIndices = new[] { index },
            TextColor = color,
            HasTextColor = true,
            BackgroundColor = Rgb.White,
            SourceInkBounds = new Rect(Math.Max(0, (w - inkW) / 2), Math.Max(0, (h - inkH) / 2), inkW, inkH),
        };
    }

    private static IReadOnlyList<OcrParagraph> AnalyzeTimeline(IEnumerable<OcrTextLine> lines)
    {
        List<OcrTextLine> list = lines.ToList();
        return OcrLayoutAnalyzer.Analyze(list.Select(l => l.Text).ToList(), list);
    }

    private static void OcrTimelineRulesCases()
    {
        // 深色同色标签：只靠小号墨迹 + 条目空隙 + 短标签后接宽正文也要拆开。
        Rgb dark = new(60, 62, 70);
        IReadOnlyList<OcrParagraph> darkMeta = AnalyzeTimeline(new[]
        {
            TimelineLine("Changelog", 0, 17, 20, 180, 26, dark, 170, 18),
            TimelineLine("5 min ago", 1, 53, 60, 90, 22, dark, 82, 13),
            TimelineLine("Email notification fixes on github.com", 2, 53, 84, 299, 25, dark, 290, 18),
            TimelineLine("10 min ago", 3, 53, 124, 95, 22, dark, 85, 13),
            TimelineLine("Claude Opus 5.6 and Claude Sonnet 5.6", 4, 53, 148, 313, 24, dark, 305, 18),
            TimelineLine("in GitHub Copilot", 5, 53, 174, 145, 24, dark, 133, 18),
        });
        Check.Equal(5, darkMeta.Count, "B6 深色小号时间标签也各自独立成单元");
        Check.Equal("0|1|2|3|4,5",
            string.Join("|", darkMeta.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 深色时间线映射：标题 / 时间 / 正文 / 时间 / 折行正文");
        Check.Equal("Claude Opus 5.6 and Claude Sonnet 5.6 in GitHub Copilot", darkMeta[4].Text,
            "B6 深色时间线正文两行合并");

        // 同字号同色：短标签 + 条目空隙 + 短标签后接宽正文同样拆开（不依赖颜色 / 字号）。
        IReadOnlyList<OcrParagraph> plainMeta = AnalyzeTimeline(new[]
        {
            TimelineLine("Release notes", 0, 17, 20, 190, 26, dark, 180, 18),
            TimelineLine("Just now", 1, 53, 60, 85, 22, dark, 78, 18),
            TimelineLine("Email notification fixes on github.com", 2, 53, 84, 299, 25, dark, 290, 18),
            TimelineLine("2 hours ago", 3, 53, 124, 110, 22, dark, 100, 18),
            TimelineLine("Issue timeline preview on by default", 4, 53, 148, 300, 24, dark, 292, 18),
        });
        Check.Equal(5, plainMeta.Count, "B6 同字号同色短标签也按几何独立成单元");
        Check.Equal("0|1|2|3|4",
            string.Join("|", plainMeta.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 同字号时间线单元映射");

        // 列表项折行合并 + 下一项独立；缩进续行并入当前项。
        IReadOnlyList<OcrParagraph> bullets = AnalyzeTimeline(new[]
        {
            TimelineLine("• First item with a long description", 0, 24, 28, 280, 24, dark, 272, 18),
            TimelineLine("continued on the next line", 1, 40, 54, 220, 24, dark, 212, 18),
            TimelineLine("• Second item", 2, 24, 92, 150, 24, dark, 142, 18),
            TimelineLine("• Third item", 3, 24, 130, 150, 24, dark, 142, 18),
        });
        Check.Equal(3, bullets.Count, "B6 列表续行并入当前项，下一项独立");
        Check.Equal("0,1|2|3", string.Join("|", bullets.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 列表项源行映射");

        // 链接 / 动作行：与正文有明显空隙且更短，独立成单元。
        IReadOnlyList<OcrParagraph> link = AnalyzeTimeline(new[]
        {
            TimelineLine("Issue timeline preview on by default and", 0, 52, 40, 322, 26, dark, 311, 18),
            TimelineLine("draft issue status", 1, 54, 67, 138, 23, dark, 130, 15),
            TimelineLine("View changelog →", 2, 53, 96, 132, 23, new Rgb(135, 139, 152), 122, 14),
        });
        Check.Equal(2, link.Count, "B6 底部链接行独立成单元");
        Check.Equal("0,1|2", string.Join("|", link.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 正文折行合并、链接行独立");
        Check.Equal("View changelog →", link[1].Text, "B6 链接行文本原样");

        // 中文时间线：小字灰色中文时间标签与中文正文折行。
        IReadOnlyList<OcrParagraph> cjk = AnalyzeTimeline(new[]
        {
            TimelineLine("最新更新日志", 0, 17, 20, 120, 26, dark, 112, 18),
            TimelineLine("10小时前", 1, 53, 60, 70, 22, new Rgb(148, 135, 148), 62, 13),
            TimelineLine("修复了主页设置中的通知问题", 2, 53, 84, 260, 25, dark, 252, 18),
            TimelineLine("18小时前", 3, 53, 124, 70, 22, new Rgb(148, 135, 148), 62, 13),
            TimelineLine("默认显示问题时间线预览和问题草稿状态", 4, 53, 148, 322, 25, dark, 312, 18),
        });
        Check.Equal(5, cjk.Count, "B6 中文时间线标题 / 时间 / 正文各自独立");
        Check.Equal("0|1|2|3|4", string.Join("|", cjk.Select(p => string.Join(",", p.SourceLineIndices))),
            "B6 中文时间线单元映射");

        // 双栏时间线：每栏内部独立分组，不跨列合并。
        IReadOnlyList<OcrParagraph> columns = AnalyzeTimeline(new[]
        {
            TimelineLine("Left column title line one", 0, 20, 20, 190, 26, dark, 182, 18),
            TimelineLine("Left column title line two", 1, 20, 48, 190, 24, dark, 182, 18),
            TimelineLine("Right column title line one", 2, 280, 20, 190, 26, dark, 182, 18),
            TimelineLine("Right column title line two", 3, 280, 48, 190, 24, dark, 182, 18),
        });
        Check.Equal(2, columns.Count, "B6 双栏各自成段，不跨列合并");
        Check.Equal("Left column title line one Left column title line two", columns[0].Text, "B6 左栏合并");
        Check.Equal("Right column title line one Right column title line two", columns[1].Text, "B6 右栏合并");

        // 紧邻续行不因空隙规则误拆：无句末标点、行距仍在常规范围内。
        IReadOnlyList<OcrParagraph> tight = AnalyzeTimeline(new[]
        {
            TimelineLine("First line continues here", 0, 0, 0, 220, 20, dark, 212, 14),
            TimelineLine("on the next line", 1, 0, 26, 180, 20, dark, 172, 14),
        });
        Check.Equal(1, tight.Count, "B6 常规行距的无标点续行仍合并");
        Check.Equal("First line continues here on the next line", tight[0].Text, "B6 续行补空格");
    }

    private static void OcrTimelineLayoutAndBackfillCases()
    {
        List<OcrTextLine> card = TimelineCardLines();
        var texts = card.Select(l => l.Text).ToList();
        TranslationOverlay overlay = TranslationLayout.Prepare(texts, card, TranslationLayout.SmartMerge);
        TranslationOverlay replaced = TranslationLayout.ReplaceTexts(overlay, TimelineTranslations);

        // 真实 WPF 度量：时间行小字灰色，正文各自按源行墨迹定上限并在原位置折行。
        OcrLayoutPlan titlePlan = OcrTextPaint.Plan(TimelineTranslations[0], replaced.Layer[0], true, 392, 433);
        OcrLayoutPlan timePlan = OcrTextPaint.Plan(TimelineTranslations[1], replaced.Layer[1], true, 392, 433);
        OcrLayoutPlan bodyPlan = OcrTextPaint.Plan(TimelineTranslations[2], replaced.Layer[2], true, 392, 433);
        OcrLayoutPlan mergedPlan = OcrTextPaint.Plan(TimelineTranslations[4], replaced.Layer[4], true, 392, 433);
        OcrLayoutPlan linkPlan = OcrTextPaint.Plan(TimelineTranslations[9], replaced.Layer[9], true, 392, 433);
        Check.Equal(1, timePlan.Lines.Count, "B6 时间行译文单行显示");
        Check.True(timePlan.FontSize <= timePlan.FontSizeCap + 0.01 && timePlan.FontSizeCap < 15,
            $"B6 时间行保持小字号（cap {timePlan.FontSizeCap:0.##} / {timePlan.FontSize:0.##}）");
        Check.True(bodyPlan.FontSizeCap > timePlan.FontSizeCap + 2,
            $"B6 正文上限明显大于时间行（正文 {bodyPlan.FontSizeCap:0.##} / 时间 {timePlan.FontSizeCap:0.##}）");
        Check.Equal(TimelineTime1, timePlan.Lines[0].TextColor, "B6 时间行译文保持灰色");
        Check.True(timePlan.Lines[0].Bounds.Top >= 66 && timePlan.Lines[0].Bounds.Top <= 74,
            $"B6 时间行译文回到源时间位置（{timePlan.Lines[0].Bounds.Top:0.##}）");
        Check.True(bodyPlan.FontSize <= bodyPlan.FontSizeCap + 0.01 && !bodyPlan.Overflowed &&
                   bodyPlan.Lines.Count == 1, "B6 第 1 条正文整句单行不溢出");
        Check.True(bodyPlan.Lines[0].Bounds.Top >= 90 && bodyPlan.Lines[0].Bounds.Top <= 98,
            $"B6 第 1 条正文回到原正文位置（{bodyPlan.Lines[0].Bounds.Top:0.##}）");
        Check.True(mergedPlan.FontSize <= mergedPlan.FontSizeCap + 0.01 && !mergedPlan.Overflowed,
            "B6 折行正文译文不超上限不溢出");
        Check.Equal(TimelineTranslations[4].Replace(" ", ""),
            string.Concat(mergedPlan.Lines.Select(l => l.Text)).Replace(" ", ""),
            "B6 折行正文译文全部字符保留");
        Check.True(mergedPlan.Lines[0].Bounds.Top >= 154 && mergedPlan.Lines[0].Bounds.Top <= 162,
            $"B6 折行正文首行回到原位置（{mergedPlan.Lines[0].Bounds.Top:0.##}）");
        Check.True(linkPlan.FontSize <= linkPlan.FontSizeCap + 0.01 && linkPlan.Lines.Count == 1 &&
                   linkPlan.FontSizeCap < 15, "B6 链接行保持小字号单行");
        Check.Equal(TimelineLinkColor, linkPlan.Lines[0].TextColor, "B6 链接行译文保持灰色");
        Check.True(titlePlan.Lines.Count == 1 && titlePlan.Lines[0].Bounds.Top >= 28 &&
                   titlePlan.Lines[0].Bounds.Top <= 36, "B6 标题译文原位单行");
        Check.Equal(TimelineTitleColor, titlePlan.Lines[0].TextColor, "B6 标题保持深色");

        // 长译文：向下扩展 / 标溢出且保留全文，不裁剪。
        string longText = new('译', 1500);
        OcrLayoutPlan longPlan = OcrTextPaint.Plan(longText, replaced.Layer[4], true, 392, 433);
        Check.True(longPlan.Expanded || longPlan.Overflowed, "B6 时间线单元长译文触发向下扩展或溢出标记");
        Check.Equal(longText, string.Concat(longPlan.Lines.Select(l => l.Text)), "B6 长译文保留全部字符");
        Check.True(longPlan.FontSize >= OcrTypographyEngine.MinFontSize - 0.01,
            $"B6 长译文不小于最小字号（{longPlan.FontSize:0.##}）");

        // 回填只擦文字墨迹：时间行 / 折行正文各自墨迹被擦，左侧时间线圆点与竖线区域不波及。
        OcrPixelRegion timeRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[1], 392, 433, true);
        Check.True(timeRegion.Contains(70, 78), "B6 时间行文字墨迹被擦除");
        Check.False(timeRegion.Contains(27, 78), "B6 时间线圆点不被回填擦除");
        Check.False(timeRegion.Contains(27, 100), "B6 时间线竖线不被回填擦除");
        OcrPixelRegion bodyRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[4], 392, 433, true);
        Check.True(bodyRegion.Contains(70, 166) && bodyRegion.Contains(70, 190),
            "B6 折行正文两条源行墨迹都被擦除");
        Check.False(bodyRegion.Contains(27, 142), "B6 第二条圆点不被正文回填波及");
        OcrPixelRegion linkRegion = OcrBackfillPlanner.PlanLine(replaced.Layer[9], 392, 433, true);
        Check.True(linkRegion.Contains(70, 405), "B6 链接行文字墨迹被擦除");
        Check.False(linkRegion.Contains(27, 400), "B6 底部竖线不被链接回填波及");

        // 导出：10 个单元各自原位渲染，尺寸与原图一致，空白区保持底色。
        BitmapSource? exported = OcrImageRenderer.Render(Solid(392, 433, Colors.White),
            replaced.Layer, replaced.Texts, includeSource: true, fillBackground: true, translated: true);
        Check.True(exported != null, "B6 时间线 10 个单元能导出为图片");
        Check.True(exported != null && exported.PixelWidth == 392 && exported.PixelHeight == 433,
            "B6 导出图尺寸 392×433 与原图一致");
        Check.Equal(Colors.White, exported == null ? Colors.Black : PixelAt(exported, 350, 420),
            "B6 导出图文字区域外保持底色");
        Check.Equal(10, replaced.Layer.Count, "B6 复制 / 导出 / 选区共用同一份 10 个译文单元");
    }
}
