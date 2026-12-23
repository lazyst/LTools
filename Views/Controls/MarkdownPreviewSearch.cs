using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Text.RegularExpressions;

namespace LTools.Views.Controls;

/// <summary>
/// 预览文档里的文本搜索：把每段压平成「字符 + 指针」再走正则，跨 Run（粗体 / 链接里的半个词）也能命中。
/// 另附「命中矩形」与「源码行号块」的取法，文本编辑器的预览查找与双击跳回共用。
/// </summary>
internal static class MarkdownPreviewSearch
{
    public sealed record Match(TextPointer Start, TextPointer End);

    /// <summary>在一篇预览文档里找所有命中（不跨段落；空匹配跳过）。</summary>
    public static List<Match> Find(FlowDocument document, Regex regex)
    {
        var result = new List<Match>();
        if (document == null) return result;

        foreach (Paragraph paragraph in Paragraphs(document))
        {
            var chars = new List<char>();
            var pointers = new List<TextPointer>();

            void Walk(InlineCollection inlines)
            {
                foreach (Inline inline in inlines)
                {
                    switch (inline)
                    {
                        case Run run:
                            TextPointer cursor = run.ContentStart;
                            foreach (char c in run.Text)
                            {
                                chars.Add(c);
                                pointers.Add(cursor);
                                cursor = cursor.GetPositionAtOffset(1) ?? cursor;
                            }
                            break;

                        case LineBreak lineBreak:
                            chars.Add('\n');
                            pointers.Add(lineBreak.ContentStart);
                            break;

                        case Span span:
                            Walk(span.Inlines);
                            break;
                    }
                }
            }

            Walk(paragraph.Inlines);
            if (chars.Count == 0) continue;

            string text = new(chars.ToArray());
            foreach (System.Text.RegularExpressions.Match m in regex.Matches(text))
            {
                if (m.Length == 0) continue;
                TextPointer start = pointers[m.Index];
                TextPointer end = pointers[m.Index + m.Length - 1].GetPositionAtOffset(1) ?? start;
                result.Add(new Match(start, end));
            }
        }
        return result;
    }

    /// <summary>一段命中覆盖到的每个矩形（软换行折成两行时按行拆开，别画成一个大方块）。</summary>
    public static List<Rect> Rects(Match match)
    {
        var rects = new List<Rect>();
        Rect line = Rect.Empty;
        double lineTop = double.NaN;
        TextPointer? pointer = match.Start;
        for (int guard = 0; pointer != null && pointer.CompareTo(match.End) < 0 && guard < 5000; guard++)
        {
            Rect rect = pointer.GetCharacterRect(LogicalDirection.Forward);
            if (!rect.IsEmpty)
            {
                if (double.IsNaN(lineTop)) lineTop = rect.Top;
                if (Math.Abs(rect.Top - lineTop) > 1)
                {
                    if (!line.IsEmpty) rects.Add(line);
                    line = Rect.Empty;
                    lineTop = rect.Top;
                }
                line = line.IsEmpty ? rect : Rect.Union(line, rect);
            }
            pointer = pointer.GetNextInsertionPosition(LogicalDirection.Forward);
        }
        if (!line.IsEmpty) rects.Add(line);
        return rects;
    }

    /// <summary>预览文档里所有带源码行号的块（文档顺序；列表 / 引用 / 表格里的块也算）。</summary>
    public static IEnumerable<(int Line, TextElement Element)> TaggedBlocks(FlowDocument document) =>
        Tagged(document.Blocks);

    private static IEnumerable<(int Line, TextElement Element)> Tagged(BlockCollection blocks)
    {
        foreach (Block block in blocks)
        {
            if (block.Tag is int line) yield return (line, block);

            switch (block)
            {
                case Section section:
                    foreach (var found in Tagged(section.Blocks)) yield return found;
                    break;

                case List list:
                    foreach (ListItem item in list.ListItems)
                        foreach (var found in Tagged(item.Blocks)) yield return found;
                    break;

                case Table table:
                    foreach (TableRowGroup group in table.RowGroups)
                        foreach (TableRow row in group.Rows)
                            foreach (TableCell cell in row.Cells)
                                foreach (var found in Tagged(cell.Blocks)) yield return found;
                    break;
            }
        }
    }

    /// <summary>从命中的段落往上找最近一个带源码行号的块（渲染时每块都打了 <c>Tag = 行号</c>）。</summary>
    public static int? SourceLineOf(TextPointer position)
    {
        DependencyObject? node = position.Paragraph;
        while (node != null)
        {
            if (node is TextElement { Tag: int line }) return line;
            node = (node as FrameworkContentElement)?.Parent ?? (node as FrameworkElement)?.Parent;
        }
        return null;
    }

    private static IEnumerable<Paragraph> Paragraphs(FlowDocument document)
    {
        foreach (Block block in document.Blocks)
            foreach (Paragraph paragraph in Paragraphs(block))
                yield return paragraph;
    }

    private static IEnumerable<Paragraph> Paragraphs(Block block)
    {
        switch (block)
        {
            case Paragraph paragraph:
                yield return paragraph;
                break;

            case Section section:
                foreach (Block child in section.Blocks)
                    foreach (Paragraph found in Paragraphs(child))
                        yield return found;
                break;

            case List list:
                foreach (ListItem item in list.ListItems)
                    foreach (Block child in item.Blocks)
                        foreach (Paragraph found in Paragraphs(child))
                            yield return found;
                break;

            case Table table:
                foreach (TableRowGroup group in table.RowGroups)
                    foreach (TableRow row in group.Rows)
                        foreach (TableCell cell in row.Cells)
                            foreach (Block child in cell.Blocks)
                                foreach (Paragraph found in Paragraphs(child))
                                    yield return found;
                break;
        }
    }
}
