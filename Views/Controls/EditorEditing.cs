using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace LTools.Views.Controls;

/// <summary>
/// 文本编辑器 / 速记共用的编辑辅助核心：把纯规则 <see cref="EditorEditRules"/> 落到 AvalonEdit 文档上。
/// 自动配对 / 成对退格（受「配对」开关控制）、Enter 缩进与空括号展开、Tab / Shift+Tab 多行缩进、
/// 包裹、复制行、上下移行、换行符推导；一次手势的改动统一合并成一个撤销组。
/// </summary>
internal static class EditorEditing
{
    public static int IndentWidth(TextEditor editor)
        => EditorEditRules.EffectiveIndentWidth(editor.Options.IndentationSize);

    /// <summary>从文档当前行 / 上一行推导换行符；空文档或没有分隔符时用 Windows CRLF。</summary>
    public static string NewLineOf(TextDocument document, int offset)
    {
        int length = document.TextLength;
        if (length == 0) return EditorEditRules.ChooseNewLine(null, null);

        offset = Math.Clamp(offset, 0, length);
        DocumentLine line = document.GetLineByOffset(offset);
        string? current = line.DelimiterLength > 0
            ? document.GetText(line.EndOffset, line.DelimiterLength)
            : null;
        string? previous = null;
        if (current == null && line.PreviousLine is { DelimiterLength: > 0 } prevLine)
            previous = document.GetText(prevLine.EndOffset, prevLine.DelimiterLength);
        return EditorEditRules.ChooseNewLine(current, previous);
    }

    /// <summary>输入法组字期间不接管；返回 true 表示已插入 / 包裹 / 跳过并吃掉这次输入。</summary>
    public static bool HandleTextEntering(TextEditor editor, TextCompositionEventArgs e, bool pairEnabled)
    {
        if (e == null) return false;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        TextComposition? composition = e.TextComposition;
        bool imeComposition = composition != null
            && EditorEditRules.IsImeCompositionText(composition.CompositionText, composition.SystemCompositionText);
        if (!EditorEditRules.CanAutoPairInput(pairEnabled, e.Text, ctrl, alt, imeComposition)) return false;

        char typed = e.Text[0];
        TextDocument document = editor.Document;
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;
        bool hasSelection = selectionLength > 0;

        char? previous = null;
        char? next = null;
        bool oddBackslashes = false;
        if (!hasSelection)
        {
            int caret = editor.CaretOffset;
            if (caret > 0) previous = document.GetCharAt(caret - 1);
            if (caret < document.TextLength) next = document.GetCharAt(caret);

            int backslashes = 0;
            for (int i = caret - 1; i >= 0 && document.GetCharAt(i) == '\\'; i--) backslashes++;
            oddBackslashes = (backslashes & 1) == 1;
        }

        string selected = hasSelection ? editor.SelectedText : "";
        EditorEditPlan? plan = EditorEditRules.PlanPairLocal(
            selectionStart, selectionLength, typed, previous, next, oddBackslashes, selected);
        if (plan == null) return false;

        ApplyPlan(editor, plan);
        e.Handled = true;
        return true;
    }

    /// <summary>Backspace 夹在一对匹配字符中间时一次删两个；开关关闭时不接管。</summary>
    public static bool HandleBackspace(TextEditor editor, bool enabled)
    {
        if (!enabled || editor.SelectionLength > 0) return false;

        int caret = editor.CaretOffset;
        TextDocument document = editor.Document;
        if (caret <= 0 || caret >= document.TextLength) return false;

        EditorEditPlan? plan = EditorEditRules.PlanBackspacePairAt(
            caret, document.GetCharAt(caret - 1), document.GetCharAt(caret));
        if (plan == null) return false;

        ApplyPlan(editor, plan);
        return true;
    }

    /// <summary>普通 Enter：空括号展开 / Markdown 续行 / 自动缩进；有选区时交回默认替换。</summary>
    public static bool HandleEnter(TextEditor editor, bool markdown)
    {
        if (editor.SelectionLength > 0) return false;

        TextDocument document = editor.Document;
        int caret = editor.CaretOffset;
        DocumentLine line = document.GetLineByOffset(caret);
        string lineText = document.GetText(line.Offset, line.Length);
        int column = caret - line.Offset;
        string newLine = NewLineOf(document, caret);

        EditorEditPlan? plan = EditorEditRules.PlanEnterLine(
            lineText, column, IndentWidth(editor), newLine, markdown);
        if (plan == null) return false;

        ApplyPlan(editor, plan.Shift(line.Offset));
        return true;
    }

    /// <summary>
    /// 通用按键：Backspace（配对开关控制）、Enter、Tab / Shift+Tab、Ctrl+D、Alt+↑↓。
    /// IME 组字中的 <see cref="Key.ImeProcessed"/> 直接放行，不抢输入法。
    /// </summary>
    public static bool HandleKey(TextEditor editor, KeyEventArgs e, bool pairEnabled, bool markdown)
    {
        if (e.Key == Key.ImeProcessed) return false;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (!ctrl && !shift && !alt && e.Key == Key.Back)
            return HandleBackspace(editor, pairEnabled);

        if (!ctrl && !shift && !alt && e.Key == Key.Enter)
            return HandleEnter(editor, markdown);

        if (!ctrl && !alt && e.Key == Key.Tab)
        {
            IndentLines(editor, outdent: shift);
            return true;
        }

        if (ctrl && !shift && !alt && e.Key == Key.D)
        {
            DuplicateLine(editor);
            return true;
        }

        if (alt && !ctrl && !shift && e.Key is Key.Up or Key.Down)
        {
            MoveLine(editor, e.Key == Key.Up ? -1 : 1);
            return true;
        }

        return false;
    }

    /// <summary>Tab / Shift+Tab：无选区按编辑器缩进宽度插 / 删；有选区整块缩进并保持选区。</summary>
    public static void IndentLines(TextEditor editor, bool outdent)
    {
        TextDocument document = editor.Document;
        int width = IndentWidth(editor);
        string unit = EditorEditRules.IndentUnit(width);

        if (editor.SelectionLength == 0)
        {
            int caret = editor.CaretOffset;
            DocumentLine line = document.GetLineByOffset(caret);
            int take = Math.Min(unit.Length, caret - line.Offset);
            string preceding = take > 0 ? document.GetText(caret - take, take) : "";
            ApplyPlan(editor, EditorEditRules.PlanIndentAtCaret(caret, preceding, outdent, width));
            return;
        }

        int start = editor.SelectionStart;
        int end = start + editor.SelectionLength;
        int first = document.GetLineByOffset(start).LineNumber;
        int last = document.GetLineByOffset(end > start ? end - 1 : end).LineNumber;

        var lines = new List<IndentLine>();
        for (int number = first; number <= last; number++)
        {
            DocumentLine line = document.GetLineByNumber(number);
            int leadingLength = Math.Min(unit.Length, line.Length);
            string leading = leadingLength > 0 ? document.GetText(line.Offset, leadingLength) : "";
            lines.Add(new IndentLine(line.Offset, line.EndOffset, leading));
        }

        IReadOnlyList<TextChange> changes = EditorEditRules.PlanIndentChanges(lines, outdent, width);
        int totalDelta = changes.Sum(change => change.Replacement.Length - change.Length);
        int firstStart = document.GetLineByNumber(first).Offset;
        int lastEnd = document.GetLineByNumber(last).EndOffset + totalDelta;
        ApplyPlan(editor, new EditorEditPlan(changes, firstStart, Math.Max(0, lastEnd - firstStart)));
    }

    /// <summary>给选区套一对记号（输入开符号 / 工具栏共用）；无选区把光标放中间。</summary>
    public static void Wrap(TextEditor editor, string open, string close)
    {
        int start = editor.SelectionStart;
        string selected = editor.SelectedText;
        ApplyPlan(editor, new EditorEditPlan(
            new[] { new TextChange(start, selected.Length, open + selected + close) },
            start + open.Length,
            selected.Length));
    }

    /// <summary>复制当前行（或选中的整行）到下一行，光标落在副本上。</summary>
    public static void DuplicateLine(TextEditor editor)
    {
        TextDocument document = editor.Document;
        int first = document.GetLineByOffset(editor.SelectionStart).LineNumber;
        int last = document.GetLineByOffset(
            editor.SelectionStart + Math.Max(0, editor.SelectionLength - 1)).LineNumber;
        DocumentLine startLine = document.GetLineByNumber(first);
        DocumentLine endLine = document.GetLineByNumber(last);

        string block = document.GetText(startLine.Offset, endLine.EndOffset - startLine.Offset);
        string newLine = NewLineOf(document, endLine.EndOffset);
        string insert = newLine + block;
        ApplyPlan(editor, new EditorEditPlan(
            new[] { new TextChange(endLine.EndOffset, 0, insert) },
            endLine.EndOffset + newLine.Length,
            block.Length));
    }

    /// <summary>把当前行（或选区覆盖的行）上移 / 下移一行；到头了就不动。</summary>
    public static void MoveLine(TextEditor editor, int delta)
    {
        if (delta == 0) return;

        TextDocument document = editor.Document;
        int first = document.GetLineByOffset(editor.SelectionStart).LineNumber;
        int last = document.GetLineByOffset(
            editor.SelectionStart + Math.Max(0, editor.SelectionLength - 1)).LineNumber;
        if (delta < 0 && first <= 1) return;
        if (delta > 0 && last >= document.LineCount) return;

        DocumentLine startLine = document.GetLineByNumber(first);
        DocumentLine endLine = document.GetLineByNumber(last);
        string block = document.GetText(startLine.Offset, endLine.EndOffset - startLine.Offset);

        if (delta < 0)
        {
            DocumentLine previous = document.GetLineByNumber(first - 1);
            string previousText = document.GetText(previous.Offset, previous.Length);
            string newLine = previous.DelimiterLength > 0
                ? document.GetText(previous.EndOffset, previous.DelimiterLength)
                : NewLineOf(document, previous.EndOffset);
            ApplyPlan(editor, new EditorEditPlan(
                new[]
                {
                    new TextChange(previous.Offset, endLine.EndOffset - previous.Offset,
                        block + newLine + previousText),
                },
                previous.Offset,
                block.Length));
        }
        else
        {
            DocumentLine next = document.GetLineByNumber(last + 1);
            string nextText = document.GetText(next.Offset, next.Length);
            string newLine = endLine.DelimiterLength > 0
                ? document.GetText(endLine.EndOffset, endLine.DelimiterLength)
                : NewLineOf(document, endLine.EndOffset);
            ApplyPlan(editor, new EditorEditPlan(
                new[]
                {
                    new TextChange(startLine.Offset, next.EndOffset - startLine.Offset,
                        nextText + newLine + block),
                },
                startLine.Offset + nextText.Length + newLine.Length,
                block.Length));
        }
    }

    /// <summary>一次单步文档修改（由 AvalonEdit 自己挪光标），包进单个撤销组。</summary>
    public static void Mutate(TextEditor editor, Action<TextDocument> mutate)
    {
        TextDocument document = editor.Document;
        document.BeginUpdate();
        try { mutate(document); }
        finally { document.EndUpdate(); }
    }

    /// <summary>
    /// 把一次手势的所有改动包进一个撤销组并设置新选区；空改动（如跳过已有右符号）不碰撤销栈。
    /// </summary>
    public static void ApplyPlan(TextEditor editor, EditorEditPlan plan)
    {
        TextDocument document = editor.Document;
        if (plan.Changes.Count > 0)
        {
            List<TextChange> ordered = plan.Changes.OrderByDescending(change => change.Offset).ToList();
            document.BeginUpdate();
            try
            {
                foreach (TextChange change in ordered)
                    document.Replace(change.Offset, change.Length, change.Replacement);
            }
            finally
            {
                document.EndUpdate();
            }
        }

        int start = Math.Clamp(plan.SelectionStart, 0, document.TextLength);
        int length = Math.Clamp(plan.SelectionLength, 0, document.TextLength - start);
        editor.Select(start, length);
    }
}
