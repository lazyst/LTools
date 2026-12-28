using System;
using System.Collections.Generic;

namespace LTools.Features.CapturePro;

/// <summary>表格网格的纯几何结果：列宽与行高。</summary>
internal readonly record struct TableGridGeometry(double[] ColumnWidths, double[] RowHeights);

/// <summary>
/// 表格网格度量（纯逻辑，测试用假度量）：基础列宽 / 合并格补齐 / 视口均摊每次都从文档重算，
/// 不把上一轮的列宽叠进下一轮；视口变窄列宽能缩回。
/// </summary>
internal static class TableGridMetrics
{
    public const double Padding = 8;
    public const double LineWidth = 1;
    public const double MinimumColumnWidth = 88;
    public const double MaximumColumnWidth = 360;
    public const double BaseRowHeight = 34;
    public const int MaximumVisibleLines = 3;

    /// <summary>量一次表格：列宽按当前视口从基础列宽重算，行高只依赖文档与行高。</summary>
    public static TableGridGeometry Measure(TableDocument document, double viewportWidth,
        Func<string, bool, double> measureText, double lineHeight)
    {
        double[] baseWidths = MeasureBaseColumns(document, measureText);
        return new TableGridGeometry(ApplyViewport(baseWidths, viewportWidth),
            MeasureRows(document, lineHeight));
    }

    /// <summary>
    /// 与视口无关的基础列宽：单格最大文字宽（夹最小 / 最大）→ 合并格按跨列合计补足。
    /// 文档内容 / 字体 / DPI 不变时结果稳定。
    /// </summary>
    public static double[] MeasureBaseColumns(TableDocument document, Func<string, bool, double> measureText)
    {
        int rows = document.RowCount;
        int columns = document.ColumnCount;
        if (rows <= 0 || columns <= 0) return Array.Empty<double>();

        var widths = new double[columns];
        Array.Fill(widths, MinimumColumnWidth);

        double overhead = Padding * 2 + LineWidth * 2;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                TableCell? cell = document.AnchorCellAt(row, column);
                if (cell == null || cell.ColumnSpan > 1) continue;
                double width = measureText(cell.Text ?? "", cell.Header) + overhead;
                if (width > widths[column]) widths[column] = width;
            }
        }

        for (int column = 0; column < columns; column++)
            widths[column] = Math.Clamp(widths[column], MinimumColumnWidth, MaximumColumnWidth);

        // 合并格：跨几列就按这几列合计补足（只在基础列宽上补，不从上一轮结果累积）。
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                TableCell? cell = document.AnchorCellAt(row, column);
                if (cell == null || cell.ColumnSpan <= 1) continue;
                int span = Math.Min(cell.ColumnSpan, columns - column);
                double available = 0;
                for (int offset = 0; offset < span; offset++) available += widths[column + offset];
                double needed = Math.Min(MaximumColumnWidth * span,
                    measureText(cell.Text ?? "", cell.Header) + overhead);
                if (needed <= available) continue;

                double extra = (needed - available) / span;
                for (int offset = 0; offset < span; offset++)
                {
                    widths[column + offset] = Math.Min(MaximumColumnWidth,
                        widths[column + offset] + extra);
                }
            }
        }

        return widths;
    }

    /// <summary>把基础列宽按当前视口克隆后均摊剩余宽度（视口频繁变化只影响这一层）。</summary>
    public static double[] ApplyViewport(IReadOnlyList<double> baseWidths, double viewportWidth)
    {
        int columns = baseWidths.Count;
        var widths = new double[columns];
        for (int column = 0; column < columns; column++) widths[column] = baseWidths[column];
        if (columns == 0) return widths;

        double total = 0;
        foreach (double width in widths) total += width;
        double availableWidth = Math.Max(viewportWidth, total) - 2;
        if (total < availableWidth)
        {
            double remaining = availableWidth - total;
            for (int column = 0; column < columns && remaining > 0; column++)
            {
                double share = Math.Max(1, remaining / (columns - column));
                double growth = Math.Min(share, MaximumColumnWidth - widths[column]);
                widths[column] += growth;
                remaining -= growth;
            }
        }

        return widths;
    }

    /// <summary>行高：按每行最多 3 行文本折算（只依赖文档与行高）。</summary>
    public static double[] MeasureRows(TableDocument document, double lineHeight)
    {
        int rows = document.RowCount;
        int columns = document.ColumnCount;
        if (rows <= 0 || columns <= 0) return Array.Empty<double>();

        var heights = new double[rows];
        for (int row = 0; row < rows; row++)
        {
            int lines = 1;
            for (int column = 0; column < columns; column++)
            {
                TableCell? cell = document.AnchorCellAt(row, column);
                if (cell == null) continue;
                int count = (cell.Text ?? "").Split('\n').Length;
                lines = Math.Max(lines, Math.Min(MaximumVisibleLines, count));
            }

            heights[row] = Math.Max(BaseRowHeight,
                lines * lineHeight + Padding * 2 + LineWidth * 2);
        }

        return heights;
    }
}
