using System.Text.RegularExpressions;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace LTools.Views.Controls;

/// <summary>
/// Markdown 书写辅助：续列表 / 缩进 / 包裹记号 / 行首记号 / 插入链接与表格 / 行操作 / 自动配对。
/// 速记与文本编辑器共用这一份，避免两套行为慢慢漂移。
/// </summary>
/// <remarks>
/// <para>
/// 全部作用在 AvalonEdit 的 <see cref="TextDocument"/> 上，**不改内容模型**：仍然是纯 Markdown
/// 源码，存盘、预览、搜索都不受影响。工具栏按钮 <c>Focusable=False</c>，点它不会把选区 / 光标抢走。
/// </para>
/// <para>
/// Enter 续列表只在「光标在行尾 + 没有选区」时接管，其余情况（行中间回车、选中替换、输入法组字中的
/// <c>Key.ImeProcessed</c>）都交回 AvalonEdit 的默认行为。
/// </para>
/// </remarks>
internal static class MarkdownEditing
{
    private static readonly Regex ListLine = new(@"^(\s*)([-*+]|\d+[.)])(\s+)(\[[ xX]\]\s+)?(.*)$", RegexOptions.Compiled);
    private static readonly Regex QuoteLine = new(@"^(\s*)>\s?(.*)$", RegexOptions.Compiled);

    /// <summary>开 / 闭配对：只认这三种括号和两种引号。</summary>
    private static readonly Dictionary<char, char> Pairs = new()
    {
        ['('] = ')',
        ['['] = ']',
        ['{'] = '}',
        ['"'] = '"',
        ['\''] = '\'',
    };

    // ============ 键盘 ============

    /// <summary>Markdown 编辑区的按键增强；返回 true = 已接管，调用方把事件标成 Handled。</summary>
    public static bool HandleKey(TextEditor editor, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed) return false;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (!ctrl && !shift && !alt && e.Key == Key.Enter)
            return ContinueListOrQuote(editor);

        if (!ctrl && !alt && e.Key == Key.Tab)
        {
            IndentLines(editor, outdent: shift);
            return true;
        }

        if (ctrl && !alt)
        {
            switch (e.Key)
            {
                case Key.B: Wrap(editor, "**"); return true;
                case Key.I: Wrap(editor, "*"); return true;
                case Key.E: Wrap(editor, "`"); return true;
                case Key.K: InsertLink(editor); return true;
                case Key.D: DuplicateLine(editor); return true;
            }
        }

        if (alt && !ctrl && e.Key is Key.Up or Key.Down)
        {
            MoveLine(editor, e.Key == Key.Up ? -1 : 1);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Enter 续列表：接同一种记号（有序 +1、待办变未勾）；空项回车 = 退出列表（把记号删掉）。
    /// 引用行 <c>&gt; </c> 同样续写。
    /// </summary>
    public static bool ContinueListOrQuote(TextEditor editor)
    {
        if (editor.SelectionLength > 0) return false;

        var document = editor.Document;
        var line = document.GetLineByOffset(editor.CaretOffset);
        if (editor.CaretOffset != line.EndOffset) return false;

        string text = document.GetText(line);

        Match list = ListLine.Match(text);
        if (list.Success)
        {
            string indent = list.Groups[1].Value;
            string marker = list.Groups[2].Value;
            string gap = list.Groups[3].Value;
            bool task = list.Groups[4].Success;
            string content = list.Groups[5].Value;

            if (content.Trim().Length == 0)
            {
                document.Replace(line.Offset, line.Length, "");
                editor.CaretOffset = line.Offset;
                return true;
            }

            if (char.IsAsciiDigit(marker[0]))
            {
                int digits = marker.Length - 1;
                int number = int.Parse(marker[..digits]);
                marker = (number + 1) + marker[^1].ToString();
            }
            string next = "\n" + indent + marker + gap + (task ? "[ ] " : "");
            document.Insert(line.EndOffset, next);
            editor.CaretOffset = line.EndOffset + next.Length;
            return true;
        }

        Match quote = QuoteLine.Match(text);
        if (quote.Success)
        {
            if (quote.Groups[2].Value.Trim().Length == 0)
            {
                document.Replace(line.Offset, line.Length, "");
                editor.CaretOffset = line.Offset;
                return true;
            }
            string next = "\n" + quote.Groups[1].Value + "> ";
            document.Insert(line.EndOffset, next);
            editor.CaretOffset = line.EndOffset + next.Length;
            return true;
        }

        return false;
    }

    /// <summary>Tab 缩进两格、Shift+Tab 退两格；有选区时整块处理（代码块里的嵌套列表靠它）。</summary>
    public static void IndentLines(TextEditor editor, bool outdent)
    {
        const string unit = "  ";
        var document = editor.Document;
        int start = editor.SelectionStart;
        int end = start + editor.SelectionLength;

        if (editor.SelectionLength == 0)
        {
            if (!outdent)
            {
                document.Insert(start, unit);
                editor.CaretOffset = start + unit.Length;
                return;
            }

            var caretLine = document.GetLineByOffset(start);
            int remove = 0;
            while (remove < unit.Length && start - remove - 1 >= caretLine.Offset
                   && document.GetCharAt(start - remove - 1) == ' ')
                remove++;
            if (remove > 0)
            {
                document.Remove(start - remove, remove);
                editor.CaretOffset = start - remove;
            }
            return;
        }

        int first = document.GetLineByOffset(start).LineNumber;
        int last = document.GetLineByOffset(end > start ? end - 1 : end).LineNumber;

        // 从下往上改：上面的行挪动不会让下面的偏移失效
        for (int n = last; n >= first; n--)
        {
            var line = document.GetLineByNumber(n);
            if (!outdent)
            {
                document.Insert(line.Offset, unit);
                continue;
            }
            int remove = 0;
            while (remove < unit.Length && remove < line.Length && document.GetCharAt(line.Offset) == ' ')
            {
                document.Remove(line.Offset, 1);
                remove++;
            }
        }

        var firstLine = document.GetLineByNumber(first);
        var lastLine = document.GetLineByNumber(last);
        editor.Select(firstLine.Offset, Math.Max(0, lastLine.EndOffset - firstLine.Offset));
    }

    // ============ 记号包裹 / 插入 ============

    /// <summary>给选区套同一对记号（粗体 / 斜体 / 行内代码）；没有选区就把光标放进中间。</summary>
    public static void Wrap(TextEditor editor, string marker)
    {
        var document = editor.Document;
        int start = editor.SelectionStart;
        string selected = editor.SelectedText;

        document.Replace(start, selected.Length, marker + selected + marker);
        if (selected.Length > 0) editor.Select(start + marker.Length, selected.Length);
        else editor.CaretOffset = start + marker.Length;
        editor.Focus();
    }

    public static void InsertLink(TextEditor editor)
    {
        var document = editor.Document;
        int start = editor.SelectionStart;
        string selected = editor.SelectedText;
        string label = selected.Length > 0 ? selected : "链接文字";

        document.Replace(start, selected.Length, "[" + label + "]()");
        editor.CaretOffset = start + label.Length + 3; // 落在括号里，直接填地址
        editor.Focus();
    }

    /// <summary>行首记号开关（标题 / 列表 / 待办 / 引用）：已经有就去掉，没有就加上（缩进保留）。</summary>
    public static void ToggleLinePrefix(TextEditor editor, string prefix)
    {
        var document = editor.Document;
        var line = document.GetLineByOffset(editor.CaretOffset);
        string text = document.GetText(line);
        string indent = text[..(text.Length - text.TrimStart().Length)];
        string body = text[indent.Length..];

        if (body.StartsWith(prefix, StringComparison.Ordinal))
            document.Remove(line.Offset + indent.Length, prefix.Length);
        else
            document.Insert(line.Offset + indent.Length, prefix);

        editor.Focus();
    }

    public static void InsertTable(TextEditor editor)
    {
        var document = editor.Document;
        var line = document.GetLineByOffset(editor.CaretOffset);
        bool blankLine = document.GetText(line).Trim().Length == 0;

        string table = "| 列 1 | 列 2 |\n| --- | --- |\n|  |  |\n";
        string insert = (blankLine ? "" : "\n") + table;
        int at = blankLine ? line.Offset : line.EndOffset;
        document.Insert(at, insert);
        editor.CaretOffset = at + insert.Length - table.Length + 2; // 第一个表头格子里
        editor.Focus();
    }

    // ============ 行操作 ============

    /// <summary>复制当前行（或选中的整行）到下一行，光标落在副本上。</summary>
    public static void DuplicateLine(TextEditor editor)
    {
        var document = editor.Document;
        int first = document.GetLineByOffset(editor.SelectionStart).LineNumber;
        int last = document.GetLineByOffset(editor.SelectionStart + Math.Max(0, editor.SelectionLength - 1)).LineNumber;
        var startLine = document.GetLineByNumber(first);
        var endLine = document.GetLineByNumber(last);

        string block = document.GetText(startLine.Offset, endLine.EndOffset - startLine.Offset);
        string insert = "\n" + block;
        document.Insert(endLine.EndOffset, insert);
        editor.Select(endLine.EndOffset + 1, endLine.EndOffset - startLine.Offset);
        editor.Focus();
    }

    /// <summary>把当前行（或选区覆盖的行）上移 / 下移一行；到头了就不动。</summary>
    public static void MoveLine(TextEditor editor, int delta)
    {
        if (delta == 0) return;

        var document = editor.Document;
        int first = document.GetLineByOffset(editor.SelectionStart).LineNumber;
        int last = document.GetLineByOffset(editor.SelectionStart + Math.Max(0, editor.SelectionLength - 1)).LineNumber;
        if (delta < 0 && first <= 1) return;
        if (delta > 0 && last >= document.LineCount) return;

        var startLine = document.GetLineByNumber(first);
        var endLine = document.GetLineByNumber(last);
        string block = document.GetText(startLine.Offset, endLine.EndOffset - startLine.Offset);

        if (delta < 0)
        {
            var previous = document.GetLineByNumber(first - 1);
            string previousText = document.GetText(previous.Offset, previous.Length);
            string newline = document.GetText(previous.EndOffset, previous.DelimiterLength);
            document.Replace(previous.Offset, endLine.EndOffset - previous.Offset,
                block + newline + previousText);
            editor.Select(previous.Offset, block.Length);
        }
        else
        {
            var next = document.GetLineByNumber(last + 1);
            string nextText = document.GetText(next.Offset, next.Length);
            string newline = document.GetText(endLine.EndOffset, endLine.DelimiterLength);
            document.Replace(startLine.Offset, next.EndOffset - startLine.Offset,
                nextText + newline + block);
            editor.Select(startLine.Offset + nextText.Length + newline.Length, block.Length);
        }
        editor.Focus();
    }

    // ============ 自动配对 ============

    /// <summary>
    /// 输入左括号 / 引号时自动补右半边；选中文字时把选区包起来；再输入同一个右引号则跳过而不是重复。
    /// </summary>
    public static bool HandleTextEntering(TextEditor editor, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return false;
        if (!Pair(editor, e.Text[0])) return false;
        e.Handled = true;
        return true;
    }

    /// <summary>纯插入逻辑（不依赖 WPF 输入事件，冒烟可直接调）：补右半边 / 包选区 / 跳过已有的右引号。</summary>
    public static bool Pair(TextEditor editor, char typed)
    {
        if (!Pairs.TryGetValue(typed, out char close)) return false;

        var document = editor.Document;
        if (editor.SelectionLength > 0)
        {
            int start = editor.SelectionStart;
            string selected = editor.SelectedText;
            document.Replace(start, selected.Length, typed + selected + close);
            editor.Select(start + 1, selected.Length);
            return true;
        }

        int caret = editor.CaretOffset;
        // 再打一个相同的引号：把光标移到已有的右引号之后，不再插一个
        if ((typed == '"' || typed == '\'') && caret < document.TextLength && document.GetCharAt(caret) == typed)
        {
            editor.CaretOffset = caret + 1;
            return true;
        }

        // 英文撇号夹在字母中间（don't）不要配对
        if (typed == '\'' && caret > 0 && char.IsLetterOrDigit(document.GetCharAt(caret - 1)))
            return false;

        document.Insert(caret, typed.ToString() + close);
        editor.CaretOffset = caret + 1;
        return true;
    }

    /// <summary>Backspace 落在自动配对的两个字符中间时一次删掉两个，别留下孤零零的右半边。</summary>
    public static bool HandleBackspace(TextEditor editor, KeyEventArgs e)
    {
        if (editor.SelectionLength > 0) return false;
        int caret = editor.CaretOffset;
        if (caret <= 0 || caret >= editor.Document.TextLength) return false;

        char previous = editor.Document.GetCharAt(caret - 1);
        char next = editor.Document.GetCharAt(caret);
        if (!Pairs.TryGetValue(previous, out char close) || close != next) return false;

        editor.Document.Remove(caret - 1, 2);
        editor.CaretOffset = caret - 1;
        return true;
    }
}
