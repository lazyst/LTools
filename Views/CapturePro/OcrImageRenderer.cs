using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 把文字层（原文或译文）渲染成一张图，供「复制译文为图片」「保存识别结果图片」使用。
/// </summary>
/// <remarks>
/// <para>
/// 照上游 <c>renderScreenshotRecognitionImage</c>（<c>screenshotrecognitionimage.cpp</c>）：
/// 底图 + 逐行文字 → 成品图。<c>includeSource = true</c> 就是上游的
/// <c>originalImageTranslation</c>（译文画进原图：底图是截图，原字被回填盖掉，再画译文），
/// <c>false</c> 是上游的 <c>translationDocumentImage()</c>（只把文字排版渲成一张图）。
/// </para>
/// <para>
/// P2：背景 / 颜色走与屏幕画布同一套 <see cref="OcrBackfillRenderer"/>。
/// P3：文字排版与屏幕共用 <see cref="OcrTypographyEngine"/> 的同一份 <see cref="OcrLayoutPlan"/>
/// （源行槽位 / 缩字到 6px / 对齐 / 竖排 / 四边投影 / 向下扩展 / 溢出不裁剪），绘制走字形轮廓几何；
/// 导出与屏幕同口径。
/// </para>
/// </remarks>
internal static class OcrImageRenderer
{
    /// <summary>
    /// 渲染一张图；没有可画的内容时返回 <c>null</c>（调用方据此退回复制文本）。
    /// </summary>
    /// <param name="source">原图（<paramref name="includeSource"/> 为真时作底图，也作模糊的只读来源）。</param>
    /// <param name="layer">行框与颜色（原文层或译文层）。</param>
    /// <param name="texts">每一行要画的文字（与 <paramref name="layer"/> 对齐）。</param>
    /// <param name="includeSource">true = 译文画进原图；false = 只画文字（白底）。</param>
    /// <param name="fillBackground">是否铺每行回填底色（关掉只剩文字 / 原图）。</param>
    /// <param name="fillStyle">
    /// 文字区域填充样式（<c>background_fill</c> / <c>blur</c>，照上游 <c>text_recognition/fill_style</c>）；
    /// 空 = 背景填充。模糊只读 <paramref name="source"/>，没有源图时回退纯色底。
    /// </param>
    /// <param name="highlight">是否叠反向文字遮罩（整块压暗、字形区域留空）。</param>
    /// <param name="devicePixelRatio">屏幕 DPR（与画布一致；夹到 ≥1 后乘逻辑 sigma 8）。</param>
    /// <param name="translated">true = 译文（受源字号上限约束并按源行节奏重排）；false = 原文。</param>
    public static BitmapSource? Render(BitmapSource? source, IReadOnlyList<OcrTextLine> layer,
        IReadOnlyList<string> texts, bool includeSource, bool fillBackground,
        string? fillStyle = null, bool highlight = false, double devicePixelRatio = 1.0,
        bool translated = false)
    {
        if (layer.Count == 0) return null;

        bool hasSource = includeSource && source != null;
        int width = hasSource ? source!.PixelWidth : Extent(layer, true);
        int height = hasSource ? source!.PixelHeight : Extent(layer, false);
        if (width <= 0 || height <= 0) return null;

        // #3110：原图上的译文按同一份可扩展空间 / 拟合结果排版，与屏幕画布 / 选区 / 复制口径一致。
        IReadOnlyList<OcrTextLine> effectiveLayer = layer;
        if (translated && hasSource && source != null)
        {
            OcrImage ocrImage = OcrImage.FromBitmapSource(source);
            OcrTranslationSpace? space = OcrTranslationSpace.Analyze(ocrImage, layer);
            if (space != null && space.Matches(layer))
            {
                IReadOnlyList<Rect> rects =
                    new OcrTranslationFitter(space).Fit(layer, texts, OcrTextPaint.Measurer);
                if (rects.Count == layer.Count)
                {
                    var fitted = new List<OcrTextLine>(layer.Count);
                    bool changed = false;
                    for (int i = 0; i < layer.Count; i++)
                    {
                        Rect rect = rects[i];
                        if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                        {
                            fitted.Add(layer[i].WithTranslationRect(rect));
                            changed = true;
                        }
                        else
                        {
                            fitted.Add(layer[i]);
                        }
                    }

                    if (changed) effectiveLayer = fitted;
                }
            }
        }

        var plans = new OcrLayoutPlan[layer.Count];
        double maxRight = width, maxBottom = height;
        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = effectiveLayer[i];
            string content = i < texts.Count ? texts[i] : line.Text;
            var avoid = NewAvoidList(layer, i);
            OcrLayoutPlan plan = OcrTextPaint.Plan(content, line, translated,
                hasSource ? source!.PixelWidth : 0,
                hasSource ? source!.PixelHeight : 0,
                avoid);
            plans[i] = plan;
            if (!hasSource)
            {
                if (plan.Bounds.Right > maxRight) maxRight = plan.Bounds.Right;
                if (plan.Bounds.Bottom > maxBottom) maxBottom = plan.Bounds.Bottom;
                if (plan.Overflowed)
                {
                    // 纯文字导出图：溢出时也不裁剪，按完整排版实际外接框扩画布。
                    Rect bounds = plan.Bounds;
                    if (bounds.Width > 0 && bounds.Height > 0)
                    {
                        maxRight = Math.Max(maxRight, bounds.Right);
                        maxBottom = Math.Max(maxBottom, bounds.Bottom);
                    }
                }
            }
        }

        if (!hasSource)
        {
            width = Math.Max(1, (int)Math.Ceiling(maxRight));
            height = Math.Max(1, (int)Math.Ceiling(maxBottom));
        }

        OcrLuminanceRange[] blurRanges;
        BitmapSource? background = OcrBackfillRenderer.BuildBackground(source, layer, width, height,
            useSourceBase: hasSource, fillBackground, fillStyle,
            devicePixelRatio, OcrBackfillRenderer.ContainerColor(), out blurRanges);
        if (background == null) return null;

        bool canBlur = hasSource && OcrFillStyle.IsBlur(fillStyle);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawImage(background, new Rect(0, 0, width, height));

            // 反向文字遮罩（导出图与屏幕上同一份排版计划 / 同一形状）
            if (highlight)
            {
                Color mask = OverlayUiSettings.SelectionMaskColor;
                if (mask.A != 0)
                {
                    var brush = new SolidColorBrush(mask);
                    brush.Freeze();
                    Geometry maskGeometry = OcrTextPaint.HighlightGeometry(plans,
                        new Rect(0, 0, width, height));
                    dc.DrawGeometry(brush, null, maskGeometry);
                }
            }

            for (int i = 0; i < plans.Length; i++)
            {
                OcrTextLine line = effectiveLayer[i];
                OcrLuminanceRange range = i < blurRanges.Length ? blurRanges[i] : OcrLuminanceRange.Empty;
                bool solid = !canBlur || line.SmartMergeTranslation;
                OcrTextPaint.PaintWithInk(dc, plans[i], rowColor => ResolveInk(line, rowColor, solid, range,
                    fillBackground));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>纯色底按填充底色判 3.0 对比度；模糊底按实际渲染背景的亮度范围判。</summary>
    internal static Rgb ResolveInk(OcrTextLine line, Rgb rowColor, bool solid, OcrLuminanceRange range,
        bool fillBackground = true)
    {
        if (!fillBackground) return rowColor;
        if (solid) return OcrContrast.ContrastingTextColor(line.BackgroundColor, rowColor);
        return range.IsEmpty ? rowColor : range.ContrastingTextColor(rowColor);
    }

    private static List<Rect>? NewAvoidList(IReadOnlyList<OcrTextLine> layer, int self)
    {
        List<Rect>? avoid = null;
        for (int i = 0; i < layer.Count; i++)
        {
            if (i == self) continue;
            Rect bounds = layer[i].Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            avoid ??= new List<Rect>(Math.Max(0, layer.Count - 1));
            avoid.Add(bounds);
        }

        return avoid;
    }

    private static int Extent(IReadOnlyList<OcrTextLine> layer, bool horizontal)
    {
        int max = 1;
        foreach (OcrTextLine line in layer)
        {
            int value = horizontal
                ? (int)Math.Ceiling(line.Bounds.Right)
                : (int)Math.Ceiling(line.Bounds.Bottom);
            value = Math.Max(value, 1);
            if (value > max) max = value;
        }

        return max;
    }
}
