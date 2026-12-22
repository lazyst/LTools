using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using LTools.Config;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// P6 译文交互 / 贴图翻译与持久化（纯逻辑）：
/// 译文选区（线性 / 整行 / 全选 / 框选 / 夹取 / 多行 / 竖排 / 投影 / 段落）、
/// 导出完成度规则、OriginalImage 新默认、PinStore 载荷序列化往返 + 指纹 + 大小限制、
/// 贴图翻译状态机（原文 / 译文 / 进行中 / 失败 / 重试）。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void TranslationInteractionCases()
    {
        TranslationSelectionCases();
        TranslationExportRuleCases();
        TranslationOriginalImageDefaultCases();
        PinRecognitionPayloadCases();
        PinTranslationStateCases();
    }

    private static void TranslationSelectionCases()
    {
        var fake = new FakeOcrMeasurer();

        OcrTextLine Line(string text, int x, int y, int w, int h, OcrTextDirection dir = OcrTextDirection.Horizontal) => new()
        {
            Text = text,
            Quad = TextQuad.FromRect(x, y, w, h),
            Direction = dir,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };

        var layer = new[]
        {
            Line("hello world", 0, 0, 200, 40),
            Line("second line", 0, 60, 200, 40),
        };
        var texts = new[] { "你好世界", "第二行" };
        OcrLayoutPlan Plan(int i, string content) => OcrTypographyEngine.Plan(content, layer[i], fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 400, ImageHeight = 200 });
        var plans = new OcrLayoutPlan?[] { Plan(0, texts[0]), Plan(1, texts[1]) };

        Point CellCenter(OcrLayoutPlan plan, int rowIndex, int charIndex)
        {
            OcrLayoutLine row = plan.Lines[rowIndex];
            int local = Math.Clamp(charIndex - row.Start, 0, Math.Max(0, row.PrefixWidths.Length - 2));
            double x = row.PrefixWidths.Length > 1
                ? (row.PrefixWidths[local] + row.PrefixWidths[local + 1]) / 2
                : 1;
            return row.Transform.Map(new Point(x, row.Height / 2));
        }

        // 命中：按 P3 排版计划落到（单元, 字符）
        Point first = CellCenter(plans[0]!, 0, 0);
        var hit = OcrSelectionHitTest.HitTest(texts, layer, plans, first);
        Check.Equal(0, hit.Line, "译文命中：点第一行落在单元 0");
        Check.Equal(0, hit.Char, "译文命中：点在第一个字上落在字符 0");
        Point secondLine = CellCenter(plans[1]!, 0, 0);
        var hit2 = OcrSelectionHitTest.HitTest(texts, layer, plans, secondLine);
        Check.Equal(1, hit2.Line, "译文命中：点第二行落在单元 1");
        Check.Equal(0, hit2.Char, "译文命中：第二行首字");

        // 线性跨行划选 + 反向拖选归一化
        var selection = new TranslationSelection();
        selection.SetCaret(0, 1);
        selection.ExtendCaret(1, 2);
        Check.True(selection.HasSelection(texts, plans), "划选后有选区");
        var ranges = selection.Ranges(texts, plans);
        Check.Equal(2, ranges.Count, "跨行选区拆成 2 段");
        Check.Equal((0, 1, 4), (ranges[0].Unit, ranges[0].Start, ranges[0].End), "第一行从字符 1 到末尾");
        Check.Equal((1, 0, 2), (ranges[1].Unit, ranges[1].Start, ranges[1].End), "第二行从开头到字符 2");
        Check.Equal("好世界\n第二", selection.ExtractText(texts, plans), "跨行选区文字用换行连接");
        Check.Equal(5, selection.SelectionLength(texts, plans), "选区字符数不计换行");

        selection.Clear();
        selection.SetCaret(1, 2);
        selection.ExtendCaret(0, 1);
        Check.Equal("好世界\n第二", selection.ExtractText(texts, plans), "反向拖选与正向结果一致");

        // 双击整行 / 全选
        selection.SelectUnit(1, texts[1].Length);
        Check.Equal("第二行", selection.ExtractText(texts, plans), "双击选整行只拿该行文字");
        selection.SelectAll(texts);
        Check.Equal("你好世界\n第二行", selection.ExtractText(texts, plans), "全选拿全部译文");

        // 流式增量重排后夹取：行变少 / 某行变短都不越界
        var shorter = new[] { "你好" };
        selection.Clamp(shorter);
        var clamped = selection.Ranges(shorter, new[] { plans[0] });
        Check.True(clamped.Count == 1, "文本缩短后选区仍合法（只覆盖当前文字）");
        Check.True(clamped[0].Start >= 0 && clamped[0].End <= shorter[0].Length,
            $"夹取后字符范围不越界（{clamped[0].Start}..{clamped[0].End} / {shorter[0].Length}）");
        Check.Equal("你好", selection.ExtractText(shorter, new[] { plans[0] }), "夹取后抽取的是当前文字");
        selection.Clear();
        selection.SelectAll(shorter);
        selection.Clamp(Array.Empty<string>());
        Check.False(selection.HasSelection(Array.Empty<string>(), Array.Empty<OcrLayoutPlan?>()),
            "文本清空后选区自动清掉");

        // 框选：只框第一行
        OcrLayoutLine row0 = plans[0]!.Lines[0];
        Rect rowRect = row0.Transform.BoundsOf(new Rect(0, 0, Math.Max(1, row0.Width), Math.Max(1, row0.Height)));
        selection.SetBox(new Rect(rowRect.X - 1, rowRect.Y - 1, rowRect.Width + 2, rowRect.Height + 2));
        var boxed = selection.Ranges(texts, plans);
        Check.Equal(1, boxed.Count, "框选第一行只命中 1 个单元");
        Check.Equal(0, boxed[0].Unit, "框选命中单元 0");
        Check.Equal("你好世界", selection.ExtractText(texts, plans), "框选拿到的文字是整行");
        selection.SetBox(Rect.Empty);
        Check.False(selection.HasSelection(texts, plans), "空框 = 没有选区");

        // 竖排：逐字竖格也走同一套命中 / 选区
        var verticalLayer = new[] { Line("vertical", 0, 0, 40, 200, OcrTextDirection.Vertical) };
        var verticalTexts = new[] { "竖排译文" };
        OcrLayoutPlan verticalPlan = OcrTypographyEngine.Plan(verticalTexts[0], verticalLayer[0], fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 100, ImageHeight = 300 });
        var verticalPlans = new OcrLayoutPlan?[] { verticalPlan };
        Check.True(verticalPlan.Lines.Count >= 2, "竖排译文按逐字成格排出多行");
        Point verticalHitPoint = CellCenter(verticalPlan, 0, 0);
        var vh = OcrSelectionHitTest.HitTest(verticalTexts, verticalLayer, verticalPlans, verticalHitPoint);
        Check.Equal(0, vh.Line, "竖排命中单元 0");
        Check.Equal(0, vh.Char, "竖排命中首字");
        selection.SelectAll(verticalTexts);
        Check.Equal("竖排译文", selection.ExtractText(verticalTexts, verticalPlans), "竖排全选抽取完整译文");
        OcrLayoutLine vrow = verticalPlan.Lines[0];
        Rect vrect = vrow.Transform.BoundsOf(new Rect(0, 0, Math.Max(1, vrow.Width), Math.Max(1, vrow.Height)));
        selection.SetBox(new Rect(vrect.X - 1, vrect.Y - 1, vrect.Width + 2, vrect.Height + 2));
        var vr = selection.Ranges(verticalTexts, verticalPlans);
        Check.True(vr.Count == 1 && vr[0].End > vr[0].Start, "竖排框选能选中字格");

        // 四边投影（梯形）：命中与框选仍按投影几何
        var projectedLine = new OcrTextLine
        {
            Text = "perspective",
            Quad = TextQuad.FromPoints(new Point(20, 10), new Point(220, 0), new Point(230, 50), new Point(10, 60)),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        var projectedTexts = new[] { "投影译文" };
        OcrLayoutPlan projectedPlan = OcrTypographyEngine.Plan(projectedTexts[0], projectedLine, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 300, ImageHeight = 100 });
        var projectedPlans = new OcrLayoutPlan?[] { projectedPlan };
        Point projectedHitPoint = CellCenter(projectedPlan, 0, 0);
        var ph = OcrSelectionHitTest.HitTest(projectedTexts, new[] { projectedLine }, projectedPlans,
            projectedHitPoint);
        Check.Equal(0, ph.Line, "投影译文命中单元 0");
        Check.True(projectedPlan.Lines.Count > 0, "投影译文有排版计划");
        OcrLayoutLine prow = projectedPlan.Lines[0];
        Rect prect = projectedPlan.Bounds;
        selection.SetBox(new Rect(prect.X - 2, prect.Y - 2, prect.Width + 4, prect.Height + 4));
        Check.Equal("投影译文", selection.ExtractText(projectedTexts, projectedPlans), "投影框选能选中整段");

        // 段落：长译文在段框里折行，选区按当前排版行抽取完整文字
        var paragraph = new OcrTextLine
        {
            Text = "long paragraph",
            Quad = TextQuad.FromRect(0, 0, 160, 90),
            Direction = OcrTextDirection.Horizontal,
            SmartMergeTranslation = true,
            SourceLineQuads = new[] { TextQuad.FromRect(0, 0, 160, 40), TextQuad.FromRect(0, 45, 160, 40) },
            SourceLineTextColors = new Rgb?[] { new Rgb(200, 20, 20), new Rgb(20, 20, 200) },
            TextColor = Rgb.Black,
            BackgroundColor = Rgb.White,
        };
        var paragraphTexts = new[] { "这是一段需要折行的较长译文内容，用来验证段落选区抽取" };
        OcrLayoutPlan paragraphPlan = OcrTypographyEngine.Plan(paragraphTexts[0], paragraph, fake,
            new OcrLayoutOptions { Translated = true, ImageWidth = 300, ImageHeight = 300 });
        Check.True(paragraphPlan.Lines.Count >= 2, "长译文段落折成多行");
        var paragraphPlans = new OcrLayoutPlan?[] { paragraphPlan };
        selection.SelectAll(paragraphTexts);
        Check.Equal(paragraphTexts[0], selection.ExtractText(paragraphTexts, paragraphPlans),
            "段落全选抽取完整译文");
        Rect pblock = paragraphPlan.Bounds;
        selection.SetBox(new Rect(pblock.X - 2, pblock.Y - 2, pblock.Width + 4, pblock.Height + 4));
        Check.Equal(paragraphTexts[0], selection.ExtractText(paragraphTexts, paragraphPlans),
            "框住整个段落拿到完整译文");
        var pr = selection.Ranges(paragraphTexts, paragraphPlans);
        Check.True(pr.Count == 1 && pr[0].Start == 0 && pr[0].End == paragraphTexts[0].Length,
            "段落框选范围覆盖全文");

        // 拖到文字外的夹取：最近单元 + 最近字符
        var outside = new Point(-50, -50);
        var clampedHit = OcrSelectionHitTest.HitTestClamped(texts, layer, plans, outside);
        Check.Equal(0, clampedHit.Line, "拖到文字外夹到最近的单元");
        Check.True(clampedHit.Char >= 0 && clampedHit.Char <= texts[0].Length, "夹取字符下标在合法范围");
    }

    private static TranslationSessionSnapshot Snapshot(int completed, int failed, int pending, int streaming,
        TranslationSessionState state, int total = 2)
    {
        var states = new TranslationUnitState[total];
        var texts = new string[total];
        int index = 0;
        for (int i = 0; i < completed; i++) states[index++] = TranslationUnitState.Completed;
        for (int i = 0; i < failed; i++) states[index++] = TranslationUnitState.Failed;
        for (int i = 0; i < pending; i++) states[index++] = TranslationUnitState.Pending;
        for (int i = 0; i < streaming; i++) states[index++] = TranslationUnitState.Streaming;
        for (int i = index; i < total; i++) states[i] = TranslationUnitState.Cancelled;
        for (int i = 0; i < total; i++) texts[i] = states[i] == TranslationUnitState.Completed ? "译" + i : "";
        return new TranslationSessionSnapshot(states, texts, completed, failed, pending, streaming, state);
    }

    private static void TranslationExportRuleCases()
    {
        Check.False(TranslationExportRules.IsComplete(null, false), "没有会话不算完成");
        Check.Equal("还没有译文", TranslationExportRules.ImageBlockReason(null, false, false),
            "没有译文时导出图片给出原因");

        var running = Snapshot(1, 0, 1, 0, TranslationSessionState.Running);
        Check.False(TranslationExportRules.IsComplete(running, true), "进行中不算完成");
        Check.True(TranslationExportRules.ImageBlockReason(running, true, true).Contains("尚未全部完成"),
            "进行中拒绝导出译文图片并说明原因");
        Check.True(TranslationExportRules.MissingHint(running).Contains("1"),
            "进行中文本复制提示还有 1 个单元");
        Check.Equal("译0", TranslationExportRules.VisibleText(new[] { "译0", "", "" }),
            "可见译文文本跳过空单元");

        var partial = Snapshot(1, 1, 0, 0, TranslationSessionState.Partial);
        Check.False(TranslationExportRules.IsComplete(partial, false), "部分失败不算完成");
        string partialReason = TranslationExportRules.ImageBlockReason(partial, false, true);
        Check.True(partialReason.Contains("1") && partialReason.Contains("失败"),
            "部分失败拒绝导出译文图片并说明缺失数量：" + partialReason);
        Check.True(TranslationExportRules.MissingHint(partial).Contains("1"),
            "部分失败文本复制提示缺失 1 个单元");

        var failedAll = Snapshot(0, 2, 0, 0, TranslationSessionState.Failed);
        Check.True(TranslationExportRules.ImageBlockReason(failedAll, false, true).Contains("2"),
            "全部失败也拒绝导出图片");

        var complete = Snapshot(2, 0, 0, 0, TranslationSessionState.Completed);
        Check.True(TranslationExportRules.IsComplete(complete, false), "全部完成才允许导出图片");
        Check.Equal("", TranslationExportRules.ImageBlockReason(complete, false, true), "完成后没有阻止原因");
        Check.Equal("", TranslationExportRules.MissingHint(complete), "完成后文本复制不提示缺失");
        Check.Equal("译0\r\n译1", TranslationExportRules.VisibleText(new[] { "译0", "译1" }),
            "完整译文按行拼接");
    }

    private static void TranslationOriginalImageDefaultCases()
    {
        Check.True(new TranslationFile().OriginalImage, "TranslationFile.OriginalImage 默认开");
        TranslationFile missing = JsonSerializer.Deserialize<TranslationFile>("{}")!;
        Check.True(missing.OriginalImage, "配置缺 OriginalImage 键时按新默认 true");
        TranslationFile explicitFalse =
            JsonSerializer.Deserialize<TranslationFile>("{\"OriginalImage\":false}")!;
        Check.False(explicitFalse.OriginalImage, "显式保存的 false 不被覆盖");
        TranslationFile explicitTrue =
            JsonSerializer.Deserialize<TranslationFile>("{\"OriginalImage\":true}")!;
        Check.True(explicitTrue.OriginalImage, "显式保存的 true 保持");

        var settings = new SettingsFile
        {
            Translation = new TranslationFile { OriginalImage = false },
        };
        ConfigFieldRules.NormalizeSettings(settings);
        Check.False(settings.Translation!.OriginalImage, "归一化保留显式 false");
        var fresh = new SettingsFile();
        ConfigFieldRules.NormalizeSettings(fresh);
        Check.True(fresh.Translation!.OriginalImage, "归一化后未配置项仍是新默认 true");
    }

    private static void PinRecognitionPayloadCases()
    {
        byte[] pixelsA = { 1, 2, 3, 255, 4, 5, 6, 255 };
        byte[] pixelsB = { 1, 2, 3, 255, 4, 5, 7, 255 };
        string sourceA = PinRecognitionPayload.SourceFingerprintFromPixels(2, 1, pixelsA);
        string sourceB = PinRecognitionPayload.SourceFingerprintFromPixels(2, 1, pixelsB);
        Check.True(sourceA.Length == 32, "源图指纹是 16 字节十六进制");
        Check.True(sourceA != sourceB, "源图内容变了指纹就变");

        var paragraph = new OcrTextLine
        {
            Index = 0,
            Text = "段落原文",
            Quad = TextQuad.FromRect(10, 10, 180, 80),
            Direction = OcrTextDirection.Horizontal,
            Score = 0.91,
            ConfidenceKnown = true,
            SmartMergeTranslation = true,
            SourceLineIndices = new[] { 0, 1 },
            SourceLineQuads = new[] { TextQuad.FromRect(10, 10, 180, 36), TextQuad.FromRect(10, 50, 180, 36) },
            SourceLineTextColors = new Rgb?[] { new Rgb(210, 30, 30), new Rgb(30, 50, 210) },
            TextColor = new Rgb(15, 15, 15),
            HasTextColor = true,
            BackgroundColor = Rgb.White,
        };
        var line2 = new OcrTextLine
        {
            Index = 1,
            Text = "第二行",
            Quad = TextQuad.FromRect(10, 110, 120, 30),
            Direction = OcrTextDirection.Horizontal,
            TextColor = Rgb.Black,
            BackgroundColor = new Rgb(240, 240, 240),
        };
        var layer = new[] { paragraph, line2 };
        var raw = new[]
        {
            new OcrLineBox { Text = "段落原文", Quad = paragraph.Quad, Direction = OcrTextDirection.Horizontal, Score = 0.91, ConfidenceKnown = true },
            new OcrLineBox { Text = "第二行", Quad = line2.Quad, Direction = OcrTextDirection.Horizontal },
        };

        TranslationConfig config = TranslationConfig.Normalize("https://example.invalid/v1", "m", "", "zh-CN",
            "auto", 30000, 4);
        string configFp = PinRecognitionPayload.ConfigFingerprintOf(config, TranslationLayout.SmartMerge);
        Check.True(configFp.Length == 32, "配置指纹是十六进制串");
        string configFp2 = PinRecognitionPayload.ConfigFingerprintOf(config with { Target = "ja" },
            TranslationLayout.SmartMerge);
        Check.True(configFp != configFp2, "目标语言变了配置指纹就变");

        PinRecognitionPayload payload = PinRecognitionPayload.FromOcr(raw, layer, sourceA,
            PinRecognitionView.Translation);
        payload.Visible = true;
        payload.WithTranslation(new[] { "段落原文", "第二行" }, new[] { "Translated paragraph", "Second line" },
            new[] { TranslationUnitState.Completed, TranslationUnitState.Failed }, "en",
            TranslationLayout.SmartMerge, configFp, PinRecognitionView.Translation);
        string json = payload.ToPayload();
        Check.True(json.Length > 0, "载荷能序列化");
        Check.True(json.Length <= PinStore.MaxRecognitionPayloadBytes, "载荷不超过大小上限");

        var parsed = new PinRecognitionPayload();
        Check.True(parsed.TryParse(json), "载荷往返解析成功");
        Check.Equal(PinRecognitionPayload.Version, parsed.FormatVersion, "版本号往返一致");
        Check.Equal("translation", parsed.View, "可见视图往返（译文）");
        Check.True(parsed.Visible, "可见状态往返");
        Check.Equal("en", parsed.TargetLang, "目标语言往返");
        Check.Equal(2, parsed.Units.Count, "翻译单元数往返");
        Check.Equal((int)TranslationUnitState.Failed, parsed.Units[1].State, "失败单元状态往返");
        Check.False(parsed.TranslationComplete, "含失败单元不算完整");
        Check.Equal(2, parsed.OcrLines.Count, "OCR 行数往返");
        Check.True(parsed.Validate(sourceA, configFp), "源图 / 配置指纹匹配时校验通过");
        Check.True(parsed.HasTranslation, "匹配时保留译文");

        RecognizeResult restored = parsed.ToRecognizeResult();
        Check.Equal(2, restored.TextLayer.Count, "恢复出 2 行文字层");
        OcrTextLine restoredParagraph = restored.TextLayer[0];
        Check.Equal("段落原文", restoredParagraph.Text, "恢复段落文本");
        Check.True(restoredParagraph.SmartMergeTranslation, "恢复合并段标记");
        Check.Equal(2, restoredParagraph.SourceLineQuads.Count, "恢复段落源行 quad");
        Check.Equal(2, restoredParagraph.SourceLineTextColors.Count, "恢复逐源行颜色");
        Check.Equal(new Rgb(210, 30, 30), restoredParagraph.SourceLineTextColors[0], "第一源行字色往返");
        Check.Equal(new Rgb(30, 50, 210), restoredParagraph.SourceLineTextColors[1], "第二源行字色往返");
        Check.Equal(new Rgb(15, 15, 15), restoredParagraph.TextColor, "字色往返");
        Check.True(restoredParagraph.HasTextColor, "HasTextColor 往返");
        Check.Equal(Rgb.White, restoredParagraph.BackgroundColor, "底色往返");
        Check.Equal(0.91, restoredParagraph.Score, "置信度往返");
        Check.True(restoredParagraph.ConfidenceKnown, "置信度已知标记往返");
        Check.Equal(2, restoredParagraph.SourceLineIndices.Count, "源行下标往返");
        Check.Equal(new Rgb(240, 240, 240), restored.TextLayer[1].BackgroundColor, "第二行底色往返");

        // 源图不匹配：整份丢弃
        var mismatched = new PinRecognitionPayload();
        Check.True(mismatched.TryParse(json), "重新解析一份用于指纹测试");
        Check.False(mismatched.Validate(sourceB, configFp), "源图指纹不匹配整份丢弃");

        // 配置不匹配：只丢译文，保留 OCR
        var configChanged = new PinRecognitionPayload();
        Check.True(configChanged.TryParse(json), "重新解析一份用于配置指纹测试");
        Check.True(configChanged.Validate(sourceA, configFp2), "配置变化不丢 OCR");
        Check.False(configChanged.HasTranslation, "配置指纹变化丢弃译文");
        Check.Equal("source", configChanged.View, "译文丢弃后视图回落原文");
        Check.True(configChanged.HasOcr, "配置指纹变化仍保留 OCR 结果");
        Check.True(configChanged.Validate(sourceA, ""), "没配翻译时只恢复 OCR");

        // 损坏 / 版本不对 / 超大：一律拒绝
        Check.False(new PinRecognitionPayload().TryParse("{bad json"), "损坏载荷解析失败");
        Check.False(new PinRecognitionPayload().TryParse(""), "空载荷解析失败");
        string oldVersion = json.Replace("\"FormatVersion\":2", "\"FormatVersion\":1");
        Check.False(new PinRecognitionPayload().TryParse(oldVersion), "版本不对的载荷被拒绝");
        string tampered = json.Replace("Translated paragraph", "Tampered paragraph");
        var tamperedPayload = new PinRecognitionPayload();
        Check.False(tamperedPayload.TryParse(tampered) && tamperedPayload.Validate(sourceA, configFp),
            "内容被篡改（指纹不符）的载荷被拒绝");

        // 大小限制：超过上限不产出载荷
        var huge = PinRecognitionPayload.FromLayer(layer, sourceA);
        huge.OcrLines[0].Text = new string('长', PinStore.MaxRecognitionPayloadBytes);
        Check.Equal("", huge.ToPayload(), "超过上限的载荷不落盘（返回空串）");
        Check.False(new PinRecognitionPayload().TryParse(new string('x', PinStore.MaxRecognitionPayloadBytes + 1)),
            "超过上限的文本直接拒绝");

        // 全部完成才算完整
        var complete = new PinRecognitionPayload();
        Check.True(complete.TryParse(PinRecognitionPayload.FromLayer(layer, sourceA)
            .WithTranslation(new[] { "段落原文", "第二行" }, new[] { "A", "B" },
                new[] { TranslationUnitState.Completed, TranslationUnitState.Completed }, "en",
                TranslationLayout.SmartMerge, configFp, PinRecognitionView.Translation).ToPayload()),
            "完整译文载荷可解析");
        Check.True(complete.TranslationComplete, "全部单元完成标记为完整");
        Check.Equal(2, complete.CompletedCount, "完成计数 = 2");

        Check.Equal(2, PinStore.FormatVersion, "pins.json 格式版本 = 2（记录带识别载荷）");
        Check.Equal(2, new PinStoreFile().Version, "PinStoreFile 默认写当前格式版本");
        Check.Equal(256 * 1024, PinStore.MaxRecognitionPayloadBytes, "单条识别载荷上限 256 KB");
        var sized = new PinRecord { Id = "no-such-p6-record", Annotations = "abc", Recognition = "12345" };
        Check.Equal(8L, PinStore.EntryBytes(sized), "EntryBytes 计入标注与识别载荷字节（磁盘清理不低估）");
        var (kept, dropped) = PinStore.PlanDiskPrune(
            new[] { new PinRecord { Id = "no-such-p6-a", CreatedAt = "2026-01-01T00:00:00", Recognition = new string('x', 100) },
                    new PinRecord { Id = "no-such-p6-b", CreatedAt = "2026-01-02T00:00:00" } },
            99, PinStore.EntryBytes);
        Check.True(kept.Count == 1 && dropped.Count == 1 && dropped[0].Id == "no-such-p6-a",
            "磁盘清理按含载荷的字节从最旧开始丢");
    }

    private static void PinTranslationStateCases()
    {
        var state = new PinTranslationState();
        Check.Equal(PinTranslationPhase.Idle, state.Phase, "初始：没翻译");
        Check.False(state.HasSession, "初始没有会话");
        PinTranslationMenuState menu = state.Menu();
        Check.Equal("翻译", menu.PrimaryLabel, "初始主按钮 = 翻译");
        Check.False(menu.ShowTranslationVisible, "初始不显示「显示译文」");
        Check.False(menu.RestartVisible, "初始不显示「重新翻译」");

        state.Begin(2);
        Check.Equal(PinTranslationPhase.Running, state.Phase, "开始翻译 = 进行中");
        Check.Equal(PinTranslationView.Translation, state.View, "开始翻译立刻切到译文视图");
        Check.True(state.ViewingTranslation, "开始翻译后正在显示译文");
        menu = state.Menu();
        Check.Equal("取消翻译", menu.PrimaryLabel, "进行中主按钮 = 取消翻译");
        Check.True(menu.ShowTranslationVisible && menu.ShowTranslationChecked, "进行中可切译文且勾选");
        Check.True(menu.StatusText.Contains("0/2"), "进行中状态行报进度");

        state.Apply(Snapshot(1, 0, 0, 1, TranslationSessionState.Running));
        Check.Equal(PinTranslationPhase.Running, state.Phase, "流式增量仍进行中");
        Check.Equal(1, state.Completed, "完成数 1");
        Check.Equal(1, state.Streaming, "流式中 1");
        Check.Equal(1, state.Unfinished, "未完成 1");

        // 原文 / 译文切换：切回原文保留会话，再切回译文
        state.ShowSource();
        Check.Equal(PinTranslationView.Source, state.View, "切回原文");
        Check.False(state.ViewingTranslation, "切回原文后不再显示译文");
        Check.False(state.Menu().ShowTranslationChecked, "菜单「显示译文」不勾");
        Check.True(state.HasSession, "切回原文保留会话");
        state.ShowTranslation();
        Check.True(state.ViewingTranslation, "切回译文");
        Check.True(state.Menu().ShowTranslationChecked, "菜单「显示译文」勾上");

        state.Apply(Snapshot(2, 0, 0, 0, TranslationSessionState.Completed));
        Check.Equal(PinTranslationPhase.Completed, state.Phase, "全部完成 = Completed");
        Check.Equal(0, state.Unfinished, "完成时未完成数 = 0");
        menu = state.Menu();
        Check.Equal("重新翻译", menu.PrimaryLabel, "完成后主按钮 = 重新翻译");
        Check.True(menu.RestartVisible, "完成后可重新翻译");
        Check.False(menu.RetryVisible, "完成后不显示重试");

        // 部分失败 + 单单元重试
        state.Apply(Snapshot(1, 1, 0, 0, TranslationSessionState.Partial));
        Check.Equal(PinTranslationPhase.Partial, state.Phase, "部分失败 = Partial");
        Check.Equal(1, state.Failed, "失败数 1");
        menu = state.Menu();
        Check.Equal("重试未完成 (1)", menu.PrimaryLabel, "部分失败主按钮 = 重试未完成 (1)");
        Check.True(menu.RetryVisible && menu.RestartVisible, "部分失败露出重试且可重新翻译");
        Check.True(menu.RestartVisible, "部分失败也能重新翻译");
        Check.True(menu.StatusText.Contains("1"), "状态行报未完成数");

        state.MarkRetry();
        Check.Equal(PinTranslationPhase.Running, state.Phase, "重试后回到进行中");
        state.Apply(Snapshot(1, 0, 0, 1, TranslationSessionState.Running));
        Check.Equal(PinTranslationPhase.Running, state.Phase, "重试流式中");
        state.Apply(Snapshot(2, 0, 0, 0, TranslationSessionState.Completed));
        Check.Equal(PinTranslationPhase.Completed, state.Phase, "重试完成");

        // 全部失败 / 取消
        state.Apply(Snapshot(0, 2, 0, 0, TranslationSessionState.Failed));
        Check.Equal(PinTranslationPhase.Failed, state.Phase, "全部失败 = Failed");
        Check.Equal("重试未完成 (2)", state.Menu().PrimaryLabel, "全部失败主按钮 = 重试未完成 (2)");
        Check.True(state.Menu().RetryVisible, "全部失败可重试");

        state.Begin(2);
        state.Cancel();
        Check.Equal(PinTranslationPhase.Cancelled, state.Phase, "取消 = Cancelled");
        state.Apply(Snapshot(1, 0, 0, 0, TranslationSessionState.Cancelled));
        Check.Equal(PinTranslationPhase.Cancelled, state.Phase, "取消快照 = Cancelled");
        Check.Equal(1, state.Unfinished, "取消后还有 1 个未完成");
        Check.Equal("重试未完成 (1)", state.Menu().PrimaryLabel, "取消后可重试未完成");
        Check.True(state.Menu().StatusText.Contains("已取消"), "取消状态行写已取消");

        state.ExitLayer();
        Check.False(state.ViewingTranslation, "文字层关掉后不显示译文（但视图保留）");
        state.EnterLayer();
        Check.True(state.ViewingTranslation, "再进文字层恢复译文视图");

        state.Reset();
        Check.Equal(PinTranslationPhase.Idle, state.Phase, "Reset 回到 Idle");
        Check.False(state.HasSession, "Reset 后没有会话");
        Check.Equal(0, state.Total, "Reset 清空计数");
    }
}
