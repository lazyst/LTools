using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using LTools.Core;

namespace LTools.Views;

/// <summary>
/// 速记的 Markdown 预览（Ctrl+P）：只读渲染 + 复制源码 + 点某一块回到源码对应行。
/// </summary>
/// <remarks>
/// 预览永远是**派生**的：只读 <see cref="QuickNoteWindow"/> 里编辑器当前的文本，不反向写回，
/// 渲染失败也不影响编辑区。真正写盘仍走 <c>SaveCurrent</c>。
/// </remarks>
public partial class QuickNoteWindow
{
    private bool _previewMode;

    /// <summary>Ctrl+P / 标题栏按钮：在「Markdown 源码」和「渲染预览」之间切。</summary>
    private void TogglePreview()
    {
        if (_previewMode) ExitPreview();
        else EnterPreview();
    }

    private void EnterPreview()
    {
        // 再渲染一次（预览里粘了图、或换了笔记）时沿用预览自己的滚动位置，别按源码重算
        bool rerender = _previewMode;
        double keepOffset = rerender ? PreviewBox.VerticalOffset : 0;
        int anchor = rerender ? 0 : TopSourceLine();

        FindBar.Visibility = Visibility.Collapsed;
        _findMatches.Clear();
        HideFindHighlights();
        PreviewBox.Document = MarkdownRender.Build(BodyBox.Text, PreviewBaseDirectory(), this);
        PreviewBox.Visibility = Visibility.Visible;
        BodyBox.Visibility = Visibility.Collapsed;
        BodyPlaceholder.Visibility = Visibility.Collapsed;
        MarkdownToolbar.Visibility = Visibility.Collapsed;
        CopyMarkdownBtn.Visibility = Visibility.Visible;
        PreviewToggleBtn.Content = "编辑";
        _previewMode = true;
        PreviewBox.Focus();

        if (rerender)
        {
            PreviewBox.UpdateLayout();
            PreviewBox.ScrollToVerticalOffset(keepOffset);
        }
        else
        {
            // 编辑区视口顶部那一行 → 预览里对应的那一块，整篇不再跳回顶部
            ScrollPreviewToLine(anchor);
        }
    }

    private void ExitPreview()
    {
        if (!_previewMode) return;
        int anchor = TopPreviewLine();   // 清文档之前先记：回到源码时视线还停在原处
        _previewMode = false;
        FindBar.Visibility = Visibility.Collapsed;
        _findMatches.Clear();
        HideFindHighlights();
        PreviewBox.Visibility = Visibility.Collapsed;
        PreviewBox.Document = new FlowDocument(); // 丢掉渲染出来的那份（RichTextBox 不接受 null）
        BodyBox.Visibility = Visibility.Visible;
        BodyPlaceholder.Visibility = BodyBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkdownToolbar.Visibility = Visibility.Visible;
        CopyMarkdownBtn.Visibility = Visibility.Collapsed;
        PreviewToggleBtn.Content = "预览";
        BodyBox.Focus();
        ScrollEditorToLine(anchor);
    }

    // ============ 滚动位置（编辑 ↔ 预览） ============
    // 两边的「第几行」只靠两个锚点对齐：源码取视口顶部那一行，预览取视口顶部那一块的 Tag（渲染时打的行号）。
    // 别按比例算：预览里标题 / 代码块 / 图片的高度和源码差得远，比例算反而越切越偏。

    /// <summary>源码编辑区视口顶部那一行（布局还没就绪时退回光标行）。</summary>
    private int TopSourceLine()
    {
        if (BodyBox.Document is not { LineCount: > 0 }) return 1;
        try
        {
            var textView = BodyBox.TextArea.TextView;
            return textView.GetDocumentLineByVisualTop(textView.ScrollOffset.Y).LineNumber;
        }
        catch
        {
            return Math.Max(1, BodyBox.TextArea.Caret.Line);
        }
    }

    /// <summary>预览里视口顶部那一块对应的源码行（0 = 认不出来，那就别动源码的滚动）。</summary>
    private int TopPreviewLine()
    {
        if (!_previewMode || PreviewBox.Document == null) return 0;

        int best = 0;
        foreach (var (line, element) in TaggedBlocks(PreviewBox.Document))
        {
            Rect rect = element.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty) continue;          // 这一块还没排出来（比如没加载完的图）：跳过
            if (rect.Top > 0.5) break;           // 视口坐标：Top ≤ 0 才是已经滚到视口上方的那几块
            best = line;
        }
        return best;
    }

    /// <summary>把预览滚到「包含这一行的那一块」。</summary>
    private void ScrollPreviewToLine(int line)
    {
        if (line <= 0 || PreviewBox.Document == null) return;
        PreviewBox.UpdateLayout();   // 换过 Document 之后先跑一次布局，否则 GetCharacterRect 没有值

        TextElement? target = null;
        bool isFirst = false;
        bool first = true;
        foreach (var (blockLine, element) in TaggedBlocks(PreviewBox.Document))
        {
            if (blockLine > line) break;
            target = element;
            isFirst = first;
            first = false;
        }
        if (target == null) return;

        // 第一块就在屏幕顶上时给 0：它那点外边距（标题的 Margin）不该被当成「滚了 4 像素」
        if (isFirst)
        {
            PreviewBox.ScrollToVerticalOffset(0);
            return;
        }

        Rect rect = target.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty) return;
        PreviewBox.ScrollToVerticalOffset(Math.Max(0, PreviewBox.VerticalOffset + rect.Top));
    }

    /// <summary>把源码滚到这一行（<b>不搬光标</b>：切回来只是「视线还在原处」，原来的插入点照旧）。</summary>
    private void ScrollEditorToLine(int line)
    {
        if (line <= 0 || BodyBox.Document is not { LineCount: > 0 } document) return;
        line = Math.Clamp(line, 1, document.LineCount);
        BodyBox.UpdateLayout();
        BodyBox.ScrollToVerticalOffset(BodyBox.TextArea.TextView.GetVisualTopByDocumentLine(line));
    }

    /// <summary>预览文档里所有带源码行号的块（文档顺序；列表 / 引用 / 表格里的块也算）。</summary>
    private static IEnumerable<(int Line, TextElement Element)> TaggedBlocks(FlowDocument document) =>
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

    /// <summary>图片的相对路径按这条速记所在的分类目录解析；还没保存的笔记按速记根目录。</summary>
    private string PreviewBaseDirectory()
    {
        string? path = _current?.Path;
        if (!string.IsNullOrEmpty(path))
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) return dir;
        }
        return AppPaths.NotesDir;
    }

    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => TogglePreview();

    private void CopyMarkdown_Click(object sender, RoutedEventArgs e)
    {
        string text = BodyBox.Text;
        if (text.Length == 0)
        {
            TrayService.Notify("这条速记还没有内容");
            return;
        }
        try
        {
            Clipboard.SetText(text);
            TrayService.Notify("已复制 Markdown 源码");
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(this, "复制 Markdown", ex.Message);
        }
    }

    /// <summary>
    /// 双击预览里的某一块 → 回到源码的对应行。
    /// </summary>
    /// <remarks>
    /// 单击不跳转：原来单击（光标落在正文里、没有拖选）就直接退出预览，想「选中一句复制」或
    /// 只是点一下看光标位置，都会莫名其妙掉回源码。现在单击只做选中 / 点链接，双击才是「去改这一块」。
    /// 双击落在链接上时不动（要跳浏览器）。
    /// </remarks>
    private void PreviewBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_previewMode) return;
        if (VisualTree.FindAncestor<Hyperlink>(e.OriginalSource as DependencyObject) != null) return;
        TryJumpFromPreviewPoint(e.GetPosition(PreviewBox));
    }

    /// <summary>双击预览里的某一点：定位到源码行并切回源码，返回是否跳了（冒烟直接调它）。</summary>
    internal bool TryJumpFromPreviewPoint(Point point)
    {
        if (!_previewMode) return false;
        TextPointer? position = PreviewBox.GetPositionFromPoint(point, true);
        int? line = position == null ? null : SourceLineOf(position);
        if (line == null) return false;

        ExitPreview();
        JumpToLine(line.Value);
        return true;
    }

    /// <summary>从命中的段落往上找最近一个带源码行号的块（渲染时每块都打了 <c>Tag = 行号</c>）。</summary>
    private static int? SourceLineOf(TextPointer position)
    {
        DependencyObject? node = position.Paragraph;
        while (node != null)
        {
            if (node is TextElement { Tag: int line }) return line;
            node = (node as FrameworkContentElement)?.Parent ?? (node as FrameworkElement)?.Parent;
        }
        return null;
    }

    private void JumpToLine(int line)
    {
        var document = BodyBox.Document;
        if (document == null || document.LineCount == 0) return;
        line = Math.Clamp(line, 1, document.LineCount);
        BodyBox.CaretOffset = document.GetOffset(line, 1);
        BodyBox.ScrollToLine(line);
        BodyBox.Focus();
    }
}
