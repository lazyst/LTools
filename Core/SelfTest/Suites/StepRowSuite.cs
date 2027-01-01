using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using LTools.Core.Actions;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 步骤行的视觉语义（不是像素）：单色富文本分段、注释 / 条件 / 标记的写法、流程分组与色板。
/// </summary>
/// <remarks>
/// 只断言纯数据（<see cref="StepSegment"/> / <see cref="Color"/>），不开窗口、不找资源。
/// 颜色由 <c>FlowPalette</c> 定，行模板只负责把 Brush 绑到关键字 / 竖条 / 块头底色。
/// </remarks>
internal static class StepRowSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("steprow", "行内容分段：名称 / 字符串 / 数字 / 变量 / 枚举 / 文件 / 标识符", Segments));
        cases.Add(new("steprow", "注释 / 条件 / 标记行的分段", SpecialRows));
        cases.Add(new("steprow", "流程分组与色板", FlowGroups));
        cases.Add(new("steprow", "备注行内文案：压成一行、超长截断", NoteText));
    }

    private static void Segments()
    {
        // 文本字面量：名称半粗、值保留引号；默认值不占摘要。
        var toast = Step.Of("ui.toast").WithText("text", "你好，世界");
        List<StepSegment> parts = StepSummary.Segments(toast);
        Check.Equal("消息提示", parts[0].Text, "第一段是动作单元名");
        Check.Equal(StepTone.Name, parts[0].Tone, "普通动作单元名用 Name 语气");
        Check.True(parts.Any(p => p.Tone == StepTone.Text && p.Text == "\"你好，世界\""),
            "文本值保留引号");

        // 流程单元名：用 Keyword 语气（颜色由行的 FlowKind 决定）。
        var delay = Step.Of("flow.delay").With("ms", StepArg.FromNumber(1500));
        List<StepSegment> delayParts = StepSummary.Segments(delay);
        Check.Equal("等待", delayParts[0].Text, "流程步骤名");
        Check.Equal(StepTone.Keyword, delayParts[0].Tone, "流程步骤名用 Keyword 语气");
        Check.True(delayParts.Any(p => p.Tone == StepTone.Number && p.Text == "1500"),
            "数字用 Number 语气");
        Check.True(delayParts.Any(p => p.Tone == StepTone.Label && p.Text == "毫秒"),
            "参数名用 Label 语气");

        // 默认值不进行内容（和纯文本摘要同一口径）。
        Check.Equal(1, StepSummary.Segments(Step.Of("flow.delay")).Count,
            "全默认的步骤只显示名字");

        // 变量引用：${名} 用 Variable 语气。
        var varStep = Step.Of("ui.toast").WithVar("text", "who");
        Check.True(StepSummary.Segments(varStep)
                .Any(p => p.Tone == StepTone.Variable && p.Text == "${who}"),
            "变量引用用变量语气并保留 ${…}");

        // 枚举：显示中文选项名，用 Option 语气。
        var capture = Step.Of("screen").WithText("operation", "capture").WithText("mode", "screen");
        Check.True(StepSummary.Segments(capture)
                .Any(p => p.Tone == StepTone.Option && p.Text == "整个屏幕"),
            "枚举值翻成中文选项名");

        // 屏幕区域：一组数字，不加引号。
        var region = Step.Of("screen").WithText("operation", "capture")
            .WithText("mode", "rect").WithText("rect", "0,0,100,100");
        Check.True(StepSummary.Segments(region)
                .Any(p => p.Tone == StepTone.Number && p.Text == "0,0,100,100"),
            "屏幕区域用数字语气（不加引号）");

        // 文件路径：不加引号、用 File 语气。
        var open = Step.Of("file").WithText("operation", "open").WithText("path", "files/a.png");
        Check.True(StepSummary.Segments(open)
                .Any(p => p.Tone == StepTone.File && p.Text == "files/a.png"),
            "文件路径用文件语气且不加引号");

        // 设置变量的目标变量名是标识符：半粗、不加引号。
        var set = Step.Of("flow.set").WithText("name", "flag").WithText("value", "x");
        Check.True(StepSummary.Segments(set)
                .Any(p => p.Tone == StepTone.Identifier && p.Text == "flag"),
            "设置变量的目标变量名用标识符语气");
        Check.False(StepSummary.Segments(set)
                .Any(p => p.Tone == StepTone.Text && p.Text == "\"flag\""),
            "目标变量名不会被当成字符串加引号");

        // 最多 3 个参数（第 4 个不挤进行内容）。
        Step web = Step.Of("web").WithText("operation", "request")
            .WithText("url", "https://example.com/api")
            .WithText("method", "post")
            .WithText("body", "{\"a\":1}")
            .WithText("headers", "Authorization: Bearer x");
        List<StepSegment> webParts = StepSummary.Segments(web);
        Check.False(webParts.Any(p => p.Text.Contains("Authorization", StringComparison.Ordinal)),
            "第 4 个参数被上限截掉");
    }

    private static void SpecialRows()
    {
        // 注释：只显示正文（行首 // 由行模板画），次要色斜体；空注释给一句占位。
        var comment = Step.Of("flow.comment").WithText("text", " 整理今天的报表截图 ");
        List<StepSegment> parts = StepSummary.Segments(comment);
        Check.Equal(1, parts.Count, "注释行只有正文一段");
        Check.Equal("整理今天的报表截图", parts[0].Text, "注释正文去掉首尾空白");
        Check.Equal(StepTone.Comment, parts[0].Tone, "注释用注释语气（斜体）");

        List<StepSegment> blank = StepSummary.Segments(Step.Of("flow.comment"));
        Check.Equal(StepTone.Muted, blank[0].Tone, "空注释用提示色");
        Check.Equal("（空注释）", blank[0].Text, "空注释有明确占位");

        // 如果：关键字 + 条件（变量 / 比较词 / 带引号的文本）。
        var branch = Step.Of("flow.if");
        branch.When.Rows.Add(ConditionRow.Of(
            StepArg.FromVar("title"), "contains", StepArg.FromText("Excel")));
        List<StepSegment> condition = StepSummary.Segments(branch);
        Check.Equal("如果", condition[0].Text, "条件块第一段是「如果」");
        Check.Equal(StepTone.Keyword, condition[0].Tone, "「如果」用流程关键字语气");
        Check.True(condition.Any(p => p.Tone == StepTone.Variable && p.Text == "${title}"),
            "条件左边是变量");
        Check.True(condition.Any(p => p.Tone == StepTone.Text && p.Text == "\"Excel\""),
            "条件右边文本加引号");

        // 显式 isFalse：摘要用「为假」且不带取反外壳；取反摘要仍包「非（…）」。
        var flip = Step.Of("flow.if");
        flip.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("ok"), "isFalse"));
        string flipText = StepSummary.ConditionText(flip.When);
        Check.Contains(flipText, "${ok}", "isFalse 保留左值");
        Check.Contains(flipText, "为假", "显式 isFalse 的摘要标签是「为假」");
        Check.False(flipText.Contains("非（", StringComparison.Ordinal), "显式否定不带取反外壳");

        var negated = Step.Of("flow.if");
        negated.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("ok"), "isTrue", negate: true));
        string negatedText = StepSummary.ConditionText(negated.When);
        Check.Contains(negatedText, "非（", "取反仍带否定外壳");
        Check.Contains(negatedText, "为真", "取反不改变 isTrue 的标签");

        var notEmpty = Step.Of("flow.if");
        notEmpty.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("text"), "isNotEmpty"));
        Check.Contains(StepSummary.ConditionText(notEmpty.When), "不为空", "显式 isNotEmpty 的摘要标签是「不为空」");

        // 空条件：明确说「未设置条件」，不显示半截比较。
        List<StepSegment> empty = StepSummary.Segments(Step.Of("flow.if"));
        Check.True(empty.Any(p => p.Text == "（未设置条件）"), "空条件有占位");

        // 标记行：否则用正文半粗，结束用次要色；连接符由行模板单独画。
        List<StepSegment> otherwise = StepSummary.ClosingSegments("否则", strong: true);
        Check.Equal(1, otherwise.Count, "否则只有一个文字段（不再带括号）");
        Check.Equal(StepTone.MarkerStrong, otherwise[0].Tone, "否则用正文半粗");

        List<StepSegment> closing = StepSummary.ClosingSegments("结束如果");
        Check.Equal(StepTone.Marker, closing[0].Tone, "结束标记用 Marker 语气");

        List<StepSegment> elseif = StepSummary.ElseSegments("否则如果", new ConditionSet());
        Check.True(elseif.Any(p => p.Tone == StepTone.MarkerStrong && p.Text == "否则如果"),
            "否则如果是标记行的主语");
        Check.True(elseif.Any(p => p.Tone == StepTone.Muted && p.Text == "（未设置条件）"),
            "否则如果没条件时明确提示");

        List<StepSegment> branchRow = StepSummary.BranchSegments("抓取", 1,
            new[] { "savedToken = token", "savedCount = count" });
        Check.True(branchRow.Any(p => p.Tone == StepTone.MarkerStrong && p.Text == "分支"),
            "并行分支显示「分支」");
        Check.True(branchRow.Any(p => p.Text == "「抓取」"), "并行分支显示名字");
        Check.True(branchRow.Any(p => p.Tone == StepTone.Variable
                                      && p.Text == "savedToken = token、savedCount = count"),
            "分支输出用父变量 = 分支变量，变量语气");
        Check.False(branchRow.Any(p => p.Text.Contains("→", StringComparison.Ordinal)
                                       || p.Text.Contains("->", StringComparison.Ordinal)),
            "分支输出不再出现方向相反的箭头");

        List<StepSegment> placeholder = StepSummary.PlaceholderSegments("这一支为空");
        Check.Equal(1, placeholder.Count, "占位行只有提示文字");
        Check.Equal(StepTone.Muted, placeholder[0].Tone, "占位行用提示色");

        // 步骤组：流程关键字语气 + 组名（可选），不新增流程色。
        var group = Step.Of("flow.group").WithText("title", "准备阶段");
        List<StepSegment> groupParts = StepSummary.Segments(group);
        Check.Equal("步骤组", groupParts[0].Text, "步骤组块头");
        Check.Equal(StepTone.Keyword, groupParts[0].Tone, "步骤组名用流程关键字语气");
        Check.True(groupParts.Any(p => p.Text.Contains("准备阶段", StringComparison.Ordinal)),
            "组名进到行内容里");
        Check.False(groupParts.Any(p => p.Text == "异步"), "同步步骤组不显示异步标记");
        Check.Equal("组名 准备阶段", StepSummary.Describe(group), "同步步骤组摘要保持旧文案");

        var asyncGroup = Step.Of("flow.group").WithText("title", "准备阶段")
            .With("async", StepArg.FromBool(true));
        List<StepSegment> asyncParts = StepSummary.Segments(asyncGroup);
        Check.Equal("步骤组", asyncParts[0].Text, "异步组块头仍是步骤组");
        Check.True(asyncParts.Any(p => p.Text == "异步"), "异步组块头带异步标记");
        Check.True(asyncParts.Any(p => p.Text.Contains("准备阶段", StringComparison.Ordinal)),
            "异步组仍显示组名");
        Check.False(asyncParts.Any(p => p.Text == "是" || p.Text.Contains("异步运行", StringComparison.Ordinal)),
            "异步开关不重复显示成通用布尔参数");
        Check.Equal("异步 · 组名 准备阶段", StepSummary.Describe(asyncGroup), "异步组摘要写异步标记");
    }

    private static void NoteText()
    {
        Check.Equal("", StepNoteText.Flatten(null), "没有备注");
        Check.Equal("", StepNoteText.Flatten("   \r\n  "), "只有空白当没有");
        Check.Equal("这一张要给客户看", StepNoteText.Flatten("这一张要给客户看"), "单行原样");
        Check.Equal("第一行 · 第二行", StepNoteText.Flatten("第一行\r\n第二行"), "多行压成一行");
        Check.Equal("第一行 · 第三行", StepNoteText.Flatten("第一行\n\n  \n第三行"), "空行丢掉");
        Check.Equal("首尾留白去掉", StepNoteText.Flatten("  首尾留白去掉  "), "首尾空白去掉");

        string longNote = new string('备', StepNoteText.MaxChars + 30);
        string cut = StepNoteText.Flatten(longNote);
        Check.Equal(StepNoteText.MaxChars + 1, cut.Length, "超过上限截到 200 字再加省略号");
        Check.Equal('…', cut[^1], "截断带省略号");

        string exactly = new string('注', StepNoteText.MaxChars);
        Check.Equal(exactly, StepNoteText.Flatten(exactly), "正好 200 字不截");
    }

    private static void FlowGroups()
    {
        // 语义分组：同组同色；普通 / 注释 / 等待 / 设置变量不参与流程色。
        Check.Equal(FlowKind.condition, FlowPalette.KindOf("flow.if"), "如果 → 条件");
        Check.Equal(FlowKind.condition, FlowPalette.KindOf("flow.while"), "条件循环 → 条件");
        Check.Equal(FlowKind.loop, FlowPalette.KindOf("flow.repeat"), "重复 → 循环");
        Check.Equal(FlowKind.loop, FlowPalette.KindOf("flow.forEach"), "遍历列表 → 循环");
        Check.Equal(FlowKind.parallel, FlowPalette.KindOf("flow.parallel"), "并行 → 并行");
        Check.Equal(FlowKind.control, FlowPalette.KindOf("flow.break"), "跳出循环 → 控制");
        Check.Equal(FlowKind.control, FlowPalette.KindOf("flow.continue"), "继续下一次 → 控制");
        Check.Equal(FlowKind.control, FlowPalette.KindOf("flow.stop"), "停止 → 控制");
        Check.Equal(FlowKind.control, FlowPalette.KindOf("flow.return"), "结束子动作 → 控制");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("flow.comment"), "注释不参与流程色");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("flow.set"), "设置变量不参与流程色");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("flow.delay"), "等待不参与流程色");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("flow.group"), "步骤组中性不参与流程色");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("ui.toast"), "普通步骤不参与流程色");
        Check.Equal(FlowKind.condition, FlowPalette.KindOf("FLOW.IF"), "单元键大小写不敏感");

        // 4 组流程色互不重复，关键字在白底上可读，竖条比关键字浅但仍有颜色。
        FlowKind[] groups = { FlowKind.condition, FlowKind.loop, FlowKind.parallel, FlowKind.control };
        var keywords = new HashSet<Color>();
        foreach (FlowKind kind in groups)
        {
            FlowPalette.FlowStyle style = FlowPalette.StyleOf(kind);
            Check.True(keywords.Add(style.Keyword), $"{kind} 的关键字色不重复");
            Check.True(Luminance(style.Keyword) < 0.45, $"{kind} 的关键字色白底可读");
            Check.True(Luminance(style.Rail) > Luminance(style.Keyword), $"{kind} 的竖条比关键字浅");
            Check.NotEqual(Colors.Transparent, style.Rail, $"{kind} 有竖条颜色");
        }

        // 块头底色只给三种块；控制 / 普通行不铺底色。
        Check.NotEqual(Colors.Transparent, FlowPalette.StyleOf(FlowKind.condition).Tint, "条件块有淡底");
        Check.NotEqual(Colors.Transparent, FlowPalette.StyleOf(FlowKind.loop).Tint, "循环块有淡底");
        Check.NotEqual(Colors.Transparent, FlowPalette.StyleOf(FlowKind.parallel).Tint, "并行块有淡底");
        Check.Equal(Colors.Transparent, FlowPalette.StyleOf(FlowKind.control).Tint, "控制行不铺底色");
        Check.Equal(Colors.Transparent, FlowPalette.StyleOf(FlowKind.none).Tint, "普通行不铺底色");

        // 普通行 / 未知块走中性导轨，不会变成彩色。
        Check.Equal(Color.FromRgb(0xD8, 0xDC, 0xE4), FlowPalette.StyleOf(FlowKind.none).Rail,
            "中性导轨颜色");
        Check.Equal(FlowKind.none, FlowPalette.KindOf("legacy.unknown"), "未知单元按普通步骤");
        Check.Equal(FlowKind.none, FlowPalette.KindOf(""), "空单元键按普通步骤");
    }

    /// <summary>WCAG 相对亮度（只看关键字 / 竖条是否太浅）。</summary>
    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
