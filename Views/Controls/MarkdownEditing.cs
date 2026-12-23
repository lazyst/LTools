using System;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace LTools.Views.Controls;

/// <summary>
/// Markdown 专用书写辅助：续列表 / 引用、包裹记号 / 行首记号 / 插入链接与表格、Markdown 快捷键。
/// 通用编辑能力（自动配对、Enter 缩进、Tab 多行缩进、行操作、换行符）在
/// <see cref="EditorEditing"/> / <see cref="EditorEditRules"/>，速记与文本编辑器共用同一份。
/// </summary>
/// <remarks>
/// 全部作用在 AvalonEdit 的 <see cref="TextDocument"/> 上，**不改内容模型**：仍然是纯 Markdown
/// 源码，存盘、预览、搜索都不受影响。工具栏按钮 <c>Focusable=False</c>，点它不会把选区 / 光标抢走。
/// </remarks>
internal static class MarkdownEditing
{
    // ============ 键盘 ============

    /// <summary>
    /// Markdown 专用快捷键（Ctrl+B/I/E/K）；通用按键（Backspace / Enter / Tab / 行操作）先走
    /// <see cref="EditorEditing.HandleKey"/>。返回 true = 已接管，调用方把事件标成 Handled。
    /// </summary>
    public static bool HandleKey(TextEditor editor, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed) return false;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (!ctrl || alt) return false;

        switch (e.Key)
        {
            case Key.B: Wrap(editor, "**"); return true;
            case Key.I: Wrap(editor, "*"); return true;
            case Key.E: Wrap(editor, "`"); return true;
            case Key.K: InsertLink(editor); return true;
            default: return false;
        }
    }

    /// <summary>
    /// Enter 续列表：接同一种记号（有序 +1、待办变未勾）；空项回车 = 退出列表（把记号删掉）。
    /// 引用行 <c>&gt; </c> 同样续写。换行符跟随文档现有行分隔符。
    /// </summary>
    public static bool ContinueListOrQuote(TextEditor editor)
    {
        if (editor.SelectionLength > 0) return false;

        TextDocument document = editor.Document;
        DocumentLine line = document.GetLineByOffset(editor.CaretOffset);
        if (editor.CaretOffset != line.EndOffset) return false;

        string text = document.GetText(line.Offset, line.Length);
        string newLine = EditorEditing.NewLineOf(document, editor.CaretOffset);
        EditorEditPlan? plan = EditorEditRules.PlanMarkdownContinueLine(text, newLine);
        if (plan == null) return false;

        EditorEditing.ApplyPlan(editor, plan.Shift(line.Offset));
        return true;
    }

    // ============ 记号包裹 / 插入 ============

    /// <summary>给选区套同一对记号（粗体 / 斜体 / 行内代码）；没有选区就把光标放进中间。</summary>
    public static void Wrap(TextEditor editor, string marker)
    {
        EditorEditing.Wrap(editor, marker, marker);
        editor.Focus();
    }

    public static void InsertLink(TextEditor editor)
    {
        int start = editor.SelectionStart;
        string selected = editor.SelectedText;
        string label = selected.Length > 0 ? selected : "链接文字";

        EditorEditing.ApplyPlan(editor, new EditorEditPlan(
            new[] { new TextChange(start, selected.Length, "[" + label + "]()") },
            start + label.Length + 3,
            0));
        editor.Focus();
    }

    /// <summary>行首记号开关（标题 / 列表 / 待办 / 引用）：已经有就去掉，没有就加上（缩进保留）。</summary>
    public static void ToggleLinePrefix(TextEditor editor, string prefix)
    {
        TextDocument document = editor.Document;
        DocumentLine line = document.GetLineByOffset(editor.CaretOffset);
        string text = document.GetText(line.Offset, line.Length);
        string indent = text[..(text.Length - text.TrimStart().Length)];
        string body = text[indent.Length..];

        EditorEditing.Mutate(editor, doc =>
        {
            if (body.StartsWith(prefix, StringComparison.Ordinal))
                doc.Remove(line.Offset + indent.Length, prefix.Length);
            else
                doc.Insert(line.Offset + indent.Length, prefix);
        });

        editor.Focus();
    }

    public static void InsertTable(TextEditor editor)
    {
        TextDocument document = editor.Document;
        DocumentLine line = document.GetLineByOffset(editor.CaretOffset);
        bool blankLine = document.GetText(line.Offset, line.Length).Trim().Length == 0;

        string newLine = EditorEditing.NewLineOf(document, line.Offset);
        string table = "| 列 1 | 列 2 |" + newLine
                       + "| --- | --- |" + newLine
                       + "|  |  |" + newLine;
        string insert = (blankLine ? "" : newLine) + table;
        int at = blankLine ? line.Offset : line.EndOffset;

        EditorEditing.ApplyPlan(editor, new EditorEditPlan(
            new[] { new TextChange(at, 0, insert) },
            at + insert.Length - table.Length + 2, // 第一个表头格子里
            0));
        editor.Focus();
    }
}
