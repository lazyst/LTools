using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Features;

namespace LTools.Features.CapturePro;

/// <summary>译文里的一段选区：单元下标 + 该单元内的 [<see cref="Start"/>, <see cref="End"/>) 字符下标。</summary>
internal readonly record struct TranslationTextRange(int Unit, int Start, int End);

/// <summary>
/// 译文层的命中：把源图像素点落到（翻译单元, 字符下标）。
/// 与 P3 排版计划同源：优先用 <see cref="OcrLayoutPlan.TryHit"/>（行 / 投影 / 竖排），
/// 计划落空时退回落点 quad + 最近字符。
/// </summary>
internal static class TranslationHitTest
{
    /// <summary>命中译文文字；没点中任何单元返回 (-1, 0)。</summary>
    public static (int Unit, int Char) HitTest(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer, IReadOnlyList<OcrLayoutPlan?> plans, Point point)
    {
        int count = Math.Min(texts.Count, layer.Count);
        for (int i = 0; i < count && i < plans.Count; i++)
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
                OcrLayoutPlan? plan = i < plans.Count ? plans[i] : null;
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
    /// 拖选到文字外面时的夹取：没有直接命中就取离落点最近的单元 / 字符。
    /// 没有任何单元时返回 (-1, 0)。
    /// </summary>
    public static (int Unit, int Char) HitTestClamped(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer, IReadOnlyList<OcrLayoutPlan?> plans, Point point)
    {
        (int unit, int ch) = HitTest(texts, layer, plans, point);
        if (unit >= 0) return (unit, ch);

        int count = Math.Min(texts.Count, layer.Count);
        if (count == 0) return (-1, 0);

        int best = 0;
        double bestDistance = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            Rect bounds = i < plans.Count && plans[i] is { } plan && !plan.Bounds.IsEmpty &&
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

        string content = texts[best] ?? "";
        int charIndex = 0;
        if (content.Length > 0)
        {
            OcrLayoutPlan? plan = best < plans.Count ? plans[best] : null;
            charIndex = plan != null ? plan.NearestChar(point) : 0;
            charIndex = Math.Clamp(charIndex, 0, content.Length);
        }

        return (best, charIndex);
    }

    /// <summary>选区的文字：按单元顺序拼；跨单元用换行连接（空单元不占行）。</summary>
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

/// <summary>
/// 译文层的选区（只读译文，可划选 / 双击整行 / 框选 / 复制）。
/// </summary>
/// <remarks>
/// <para>
/// 与源文字层 <see cref="OcrTextEditModel"/> 的选区**互不共享**：切原文 / 切译文各自保留；
/// 选区只存「单元 + 字符下标」或一个源图像素矩形（框选），文字抽取时按当前译文实时算，
/// 所以流式增量重排后只要 <see cref="Clamp"/> 一下就不会越界，不保存任何旧文本片段。
/// </para>
/// <para>
/// 纯逻辑、不碰 WPF 控件：真窗口的画布只负责命中、绘制与鼠标事件；
/// 这里的规则在 <c>--selftest</c> 直接断言。
/// </para>
/// </remarks>
internal sealed class TranslationSelection
{
    public enum ModeKind
    {
        None,
        Linear,
        Box,
    }

    public ModeKind Mode { get; private set; } = ModeKind.None;

    public int AnchorUnit { get; private set; }

    public int AnchorChar { get; private set; }

    public int CaretUnit { get; private set; }

    public int CaretChar { get; private set; }

    /// <summary>框选矩形（源图像素；仅 <see cref="ModeKind.Box"/> 有效）。</summary>
    public Rect Box { get; private set; }

    public bool IsBoxMode => Mode == ModeKind.Box;

    public bool IsLinearMode => Mode == ModeKind.Linear;

    public void Clear()
    {
        Mode = ModeKind.None;
        AnchorUnit = AnchorChar = CaretUnit = CaretChar = 0;
        Box = Rect.Empty;
    }

    /// <summary>把光标放到某处（丢弃选区；双击 / 单击起点）。</summary>
    public void SetCaret(int unit, int ch)
    {
        Mode = ModeKind.Linear;
        AnchorUnit = CaretUnit = Math.Max(0, unit);
        AnchorChar = CaretChar = Math.Max(0, ch);
        Box = Rect.Empty;
    }

    /// <summary>拖动选区：不动起点，只挪终点；从框选切回来时以新点为起点。</summary>
    public void ExtendCaret(int unit, int ch)
    {
        if (Mode != ModeKind.Linear)
        {
            Mode = ModeKind.Linear;
            AnchorUnit = CaretUnit = Math.Max(0, unit);
            AnchorChar = CaretChar = Math.Max(0, ch);
            Box = Rect.Empty;
            return;
        }

        CaretUnit = Math.Max(0, unit);
        CaretChar = Math.Max(0, ch);
    }

    /// <summary>选中一整行（双击）。</summary>
    public void SelectUnit(int unit, int length)
    {
        Mode = ModeKind.Linear;
        AnchorUnit = CaretUnit = Math.Max(0, unit);
        AnchorChar = 0;
        CaretChar = Math.Max(0, length);
        Box = Rect.Empty;
    }

    /// <summary>全选当前译文。</summary>
    public void SelectAll(IReadOnlyList<string> texts)
    {
        if (texts.Count == 0)
        {
            Clear();
            return;
        }

        Mode = ModeKind.Linear;
        AnchorUnit = 0;
        AnchorChar = 0;
        CaretUnit = texts.Count - 1;
        CaretChar = (texts[^1] ?? "").Length;
        Box = Rect.Empty;
    }

    /// <summary>设置框选矩形（源图像素）；空矩形等于清除。</summary>
    public void SetBox(Rect box)
    {
        if (box.IsEmpty || box.Width <= 0 || box.Height <= 0)
        {
            Clear();
            return;
        }

        Mode = ModeKind.Box;
        Box = box;
        AnchorUnit = CaretUnit = 0;
        AnchorChar = CaretChar = 0;
    }

    /// <summary>
    /// 文字变化（流式增量 / 重排）后把选区夹回合法范围：
    /// 行数变少 / 某行变短都不越界；框选只保留矩形，由当前排版实时求交。
    /// </summary>
    public void Clamp(IReadOnlyList<string> texts)
    {
        if (Mode == ModeKind.None) return;
        if (Mode == ModeKind.Box)
        {
            if (texts.Count == 0) Clear();
            return;
        }

        if (texts.Count == 0)
        {
            Clear();
            return;
        }

        AnchorUnit = Math.Clamp(AnchorUnit, 0, texts.Count - 1);
        CaretUnit = Math.Clamp(CaretUnit, 0, texts.Count - 1);
        AnchorChar = Math.Clamp(AnchorChar, 0, (texts[AnchorUnit] ?? "").Length);
        CaretChar = Math.Clamp(CaretChar, 0, (texts[CaretUnit] ?? "").Length);
    }

    /// <summary>归一化后的线性选区（起点在终点之前）；非线性的返回 null。</summary>
    public (int StartUnit, int StartChar, int EndUnit, int EndChar)? Linear()
    {
        if (Mode != ModeKind.Linear) return null;
        bool forward = AnchorUnit < CaretUnit ||
                       (AnchorUnit == CaretUnit && AnchorChar <= CaretChar);
        return forward
            ? (AnchorUnit, AnchorChar, CaretUnit, CaretChar)
            : (CaretUnit, CaretChar, AnchorUnit, AnchorChar);
    }

    /// <summary>
    /// 当前选区按单元拆成字符区间（线性：跨行连续；框选：按当前排版计划与矩形求交）。
    /// 没有任何有效字符返回空表。
    /// </summary>
    public IReadOnlyList<TranslationTextRange> Ranges(IReadOnlyList<string> texts,
        IReadOnlyList<OcrLayoutPlan?>? plans = null)
    {
        if (Mode == ModeKind.None) return Array.Empty<TranslationTextRange>();

        if (Mode == ModeKind.Linear)
        {
            var (startUnit, startChar, endUnit, endChar) = Linear()!.Value;
            if (texts.Count == 0) return Array.Empty<TranslationTextRange>();
            startUnit = Math.Clamp(startUnit, 0, texts.Count - 1);
            endUnit = Math.Clamp(endUnit, 0, texts.Count - 1);
            startChar = Math.Clamp(startChar, 0, (texts[startUnit] ?? "").Length);
            endChar = Math.Clamp(endChar, 0, (texts[endUnit] ?? "").Length);

            var ranges = new List<TranslationTextRange>();
            for (int i = startUnit; i <= endUnit; i++)
            {
                string content = texts[i] ?? "";
                int from = i == startUnit ? startChar : 0;
                int to = i == endUnit ? endChar : content.Length;
                from = Math.Clamp(from, 0, content.Length);
                to = Math.Clamp(to, from, content.Length);
                if (to > from) ranges.Add(new TranslationTextRange(i, from, to));
            }

            return ranges;
        }

        if (plans == null) return Array.Empty<TranslationTextRange>();
        if (Box.IsEmpty || Box.Width <= 0 || Box.Height <= 0) return Array.Empty<TranslationTextRange>();

        var boxed = new List<TranslationTextRange>();
        int count = Math.Min(texts.Count, plans.Count);
        for (int i = 0; i < count; i++)
        {
            string content = texts[i] ?? "";
            OcrLayoutPlan? plan = plans[i];
            if (content.Length == 0 || plan == null || plan.Lines.Count == 0) continue;

            int min = int.MaxValue, max = -1;
            foreach (OcrLayoutLine row in plan.Lines)
            {
                int rowStart = Math.Clamp(row.Start, 0, content.Length);
                int rowEnd = Math.Clamp(row.Start + row.Length, rowStart, content.Length);
                for (int ch = rowStart; ch < rowEnd; ch++)
                {
                    Rect local = row.LocalRangeRect(ch - row.Start, ch - row.Start + 1);
                    if (!RowCellIntersects(row, local, Box)) continue;
                    if (ch < min) min = ch;
                    if (ch + 1 > max) max = ch + 1;
                }
            }

            if (max > min) boxed.Add(new TranslationTextRange(i, min, max));
        }

        return boxed;
    }

    private static bool RowCellIntersects(OcrLayoutLine row, Rect local, Rect box)
    {
        Point[] corners = row.MapLocalRect(local);
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (Point point in corners)
        {
            if (point.X < left) left = point.X;
            if (point.X > right) right = point.X;
            if (point.Y < top) top = point.Y;
            if (point.Y > bottom) bottom = point.Y;
        }

        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(right) || !double.IsFinite(bottom)) return false;
        var bounds = new Rect(left, top, Math.Max(0.5, right - left), Math.Max(0.5, bottom - top));
        return bounds.IntersectsWith(box);
    }

    /// <summary>选区的文字（按当前译文实时抽取；跨单元换行连接）。</summary>
    public string ExtractText(IReadOnlyList<string> texts, IReadOnlyList<OcrLayoutPlan?>? plans = null) =>
        TranslationHitTest.ExtractText(texts, Ranges(texts, plans));

    /// <summary>有没有非空选区（空译文 / 空框不算）。</summary>
    public bool HasSelection(IReadOnlyList<string> texts, IReadOnlyList<OcrLayoutPlan?>? plans = null) =>
        Ranges(texts, plans).Any(range => range.End > range.Start);

    /// <summary>选区字符数（跨单元不算换行）。</summary>
    public int SelectionLength(IReadOnlyList<string> texts, IReadOnlyList<OcrLayoutPlan?>? plans = null) =>
        Ranges(texts, plans).Sum(range => Math.Max(0, range.End - range.Start));
}
