using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>
/// 文字层 / 译文层共用的唯一命中口径：把源图像素点落到（行 / 单元, 字符下标）。
/// 与 P3 排版计划同源：优先用 <see cref="OcrLayoutPlan.TryHit"/>（行 / 投影 / 竖排），
/// 计划落空时退回落点 quad + 最近字符；拖出画布时按同一份计划夹到最近行 / 字符。
/// </summary>
internal static class OcrSelectionHitTest
{
    /// <summary>命中文字；没点中任何行 / 单元返回 (-1, 0)。</summary>
    public static (int Line, int Char) HitTest(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer, IReadOnlyList<OcrLayoutPlan?> plans, Point point)
    {
        int count = Math.Min(Math.Min(texts.Count, layer.Count), plans.Count);
        for (int i = 0; i < count; i++)
        {
            string content = texts[i] ?? "";
            if (content.Length == 0) continue;
            OcrLayoutPlan? plan = plans[i];
            if (plan != null && plan.TryHit(point, out int charIndex))
                return (i, Math.Clamp(charIndex, 0, content.Length));
        }

        for (int i = 0; i < count; i++)
        {
            if (!layer[i].Quad.Contains(point)) continue;
            string content = texts[i] ?? "";
            int ch = 0;
            if (content.Length > 0)
            {
                OcrLayoutPlan? plan = plans[i];
                ch = plan != null
                    ? plan.NearestChar(point)
                    : 0;
                ch = Math.Clamp(ch, 0, content.Length);
            }

            return (i, ch);
        }

        return (-1, 0);
    }

    /// <summary>
    /// 拖选到文字 / 画布外面时的夹取：没有直接命中就取离落点最近的行 / 单元与字符。
    /// 没有任何文字时返回 (-1, 0)。
    /// </summary>
    public static (int Line, int Char) HitTestClamped(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer, IReadOnlyList<OcrLayoutPlan?> plans, Point point)
    {
        (int line, int ch) = HitTest(texts, layer, plans, point);
        if (line >= 0) return (line, ch);

        int count = Math.Min(Math.Min(texts.Count, layer.Count), plans.Count);
        if (count == 0) return (-1, 0);

        int best = -1;
        double bestDistance = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            if ((texts[i] ?? "").Length == 0) continue;
            Rect bounds = plans[i] is { } plan && !plan.Bounds.IsEmpty &&
                          plan.Bounds.Width > 0 && plan.Bounds.Height > 0
                ? plan.Bounds
                : layer[i].Bounds;
            double dx = point.X < bounds.Left ? bounds.Left - point.X
                : point.X > bounds.Right ? point.X - bounds.Right : 0;
            double dy = point.Y < bounds.Top ? bounds.Top - point.Y
                : point.Y > bounds.Bottom ? point.Y - bounds.Bottom : 0;
            double distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        if (best < 0) return (-1, 0);
        string content = texts[best] ?? "";
        int charIndex = 0;
        if (content.Length > 0)
        {
            OcrLayoutPlan? plan = plans[best];
            charIndex = plan != null ? plan.NearestChar(point) : 0;
            charIndex = Math.Clamp(charIndex, 0, content.Length);
        }

        return (best, charIndex);
    }

    /// <summary>选区的文字：按行 / 单元顺序拼；跨行用换行连接（空行不占行）。</summary>
    public static string ExtractText(IReadOnlyList<string> texts, IReadOnlyList<TranslationTextRange> ranges)
    {
        var parts = new List<string>(ranges.Count);
        foreach (TranslationTextRange range in ranges)
        {
            if (range.Unit < 0 || range.Unit >= texts.Count) continue;
            string content = texts[range.Unit] ?? "";
            int from = Math.Clamp(range.Start, 0, content.Length);
            int to = Math.Clamp(range.End, from, content.Length);
            if (to <= from) continue;
            parts.Add(content[from..to]);
        }

        return string.Join("\n", parts);
    }
}
