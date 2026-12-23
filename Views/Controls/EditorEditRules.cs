using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LTools.Views.Controls;

/// <summary>自动配对的一次输入会做什么；<see cref="PairAction.None"/> 交回 AvalonEdit 默认输入。</summary>
internal enum PairAction
{
    None,
    InsertPair,
    InsertOpenOnly,
    WrapSelection,
    SkipOver,
}

/// <summary>对原文 [Offset, Offset + Length) 替换成 Replacement。</summary>
internal readonly record struct TextChange(int Offset, int Length, string Replacement);

/// <summary>一行在原文里的范围与行首空白前缀（用于缩进 / 反缩进）。</summary>
internal readonly record struct IndentLine(int Start, int End, string Leading);

/// <summary>一次编辑辅助动作的完整结果：文档改动 + 新光标 / 选区（偏移都相对同一份原文）。</summary>
internal sealed record EditorEditPlan(IReadOnlyList<TextChange> Changes, int SelectionStart, int SelectionLength)
{
    public int CaretOffset => SelectionLength > 0 ? SelectionStart + SelectionLength : SelectionStart;

    public string ApplyTo(string text) => EditorEditRules.ApplyChanges(text, Changes);

    public EditorEditPlan Shift(int delta) => new(
        Changes.Select(change => change with { Offset = change.Offset + delta }).ToList(),
        SelectionStart + delta,
        SelectionLength);
}

/// <summary>
/// 文本编辑器 / 速记共用的编辑辅助纯规则：自动配对、成对退格、Enter 缩进 / 空括号展开、
/// Markdown 续行、换行符选择、缩进 / 反缩进文本变换。不碰 WPF / AvalonEdit，直接进 selftest。
/// </summary>
internal static class EditorEditRules
{
    private static readonly Regex ListLine =
        new(@"^(\s*)([-*+]|\d+[.)])(\s+)(\[[ xX]\]\s+)?(.*)$", RegexOptions.Compiled);
    private static readonly Regex QuoteLine = new(@"^(\s*)>\s?(.*)$", RegexOptions.Compiled);

    /// <summary>开 / 闭配对：只认 ASCII 三种括号与两种引号（中文全角等不在本阶段）。</summary>
    private static readonly Dictionary<char, char> Pairs = new()
    {
        ['('] = ')',
        ['['] = ']',
        ['{'] = '}',
        ['"'] = '"',
        ['\''] = '\'',
    };

    /// <summary>空文档 / 找不到任何行分隔符时的默认换行（Windows 风格；有既有行时沿用文档自己的分隔符）。</summary>
    public const string DefaultNewLine = "\r\n";

    // ============ 输入门控 ============

    /// <summary>输入法组字（CompositionText / SystemCompositionText 非空）期间不接管配对。</summary>
    public static bool IsImeCompositionText(string? compositionText, string? systemCompositionText)
        => !string.IsNullOrEmpty(compositionText) || !string.IsNullOrEmpty(systemCompositionText);

    /// <summary>
    /// TextEntering 是否允许尝试配对：开关开、无 Ctrl/Alt、非输入法组字、单个非代理对字符。
    /// </summary>
    public static bool CanAutoPairInput(
        bool enabled, string? text, bool ctrl, bool alt, bool imeComposition = false)
        => enabled && !ctrl && !alt && !imeComposition
           && !string.IsNullOrEmpty(text) && text!.Length == 1 && !char.IsSurrogate(text[0]);

    // ============ 配对 ============

    public static bool TryPairClose(char typed, out char close) => Pairs.TryGetValue(typed, out close);

    public static bool IsOpenBracket(char c) => c is '(' or '[' or '{';

    public static bool IsCloseBracket(char c) => c is ')' or ']' or '}';

    public static bool IsQuote(char c) => c is '"' or '\'';

    private static bool IsAsciiWordChar(char c)
        => c < 128 && (char.IsLetterOrDigit(c) || c == '_');

    /// <summary>
    /// 纯判定：现有选区时开符号 / 引号包裹选区，右括号不脱壳（交回默认替换）；
    /// 无选区时输入右符号且右边紧邻同一字符 → 跳过；开符号后已是匹配闭符号 → 只插开符号；
    /// 引号在 ASCII 单词 / 标识符后（don't、it's、foo'bar）或奇数个反斜杠后不自动配对。
    /// </summary>
    public static PairAction DecidePair(
        char typed, char? previous, char? next, bool oddBackslashesBefore, bool hasSelection)
    {
        if (IsCloseBracket(typed))
            return !hasSelection && next == typed ? PairAction.SkipOver : PairAction.None;

        if (!Pairs.TryGetValue(typed, out char close)) return PairAction.None;

        if (hasSelection) return PairAction.WrapSelection;

        if (IsQuote(typed))
        {
            if (next == typed) return PairAction.SkipOver;
            if (oddBackslashesBefore) return PairAction.None;
            if (previous is char prev && IsAsciiWordChar(prev)) return PairAction.None;
            return PairAction.InsertPair;
        }

        if (IsOpenBracket(typed))
            return next == close ? PairAction.InsertOpenOnly : PairAction.InsertPair;

        return PairAction.None;
    }

    /// <summary>
    /// 按光标附近的局部信息规划配对输入（AvalonEdit 接线只取相邻字符，不整篇拷贝）。
    /// 返回 null = 交回默认输入。
    /// </summary>
    public static EditorEditPlan? PlanPairLocal(
        int selectionStart, int selectionLength, char typed,
        char? previous, char? next, bool oddBackslashesBefore, string? selectedText)
    {
        bool hasSelection = selectionLength > 0;
        PairAction action = DecidePair(typed, previous, next, oddBackslashesBefore, hasSelection);
        if (action == PairAction.None) return null;

        int caret = selectionStart;
        if (action == PairAction.SkipOver)
            return new EditorEditPlan(Array.Empty<TextChange>(), caret + 1, 0);

        if (action == PairAction.WrapSelection)
        {
            char close = Pairs[typed];
            string selected = selectedText ?? "";
            return new EditorEditPlan(
                new[] { new TextChange(selectionStart, selectionLength, typed + selected + close) },
                selectionStart + 1,
                selectionLength);
        }

        if (action == PairAction.InsertOpenOnly)
            return new EditorEditPlan(new[] { new TextChange(caret, 0, typed.ToString()) }, caret + 1, 0);

        char closing = Pairs[typed];
        return new EditorEditPlan(
            new[] { new TextChange(caret, 0, typed.ToString() + closing) },
            caret + 1,
            0);
    }

    /// <summary>
    /// 按一份完整文本规划配对输入（纯测试入口；AvalonEdit 接线走 <see cref="PlanPairLocal"/>）。
    /// 返回 null = 交回默认输入。
    /// </summary>
    public static EditorEditPlan? PlanPair(string text, int selectionStart, int selectionLength, char typed)
    {
        text ??= "";
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        bool hasSelection = selectionLength > 0;
        int caret = selectionStart;
        char? previous = caret > 0 ? text[caret - 1] : null;
        char? next = caret < text.Length ? text[caret] : null;
        int backslashes = 0;
        for (int i = caret - 1; i >= 0 && text[i] == '\\'; i--) backslashes++;
        string selected = hasSelection ? text.Substring(selectionStart, selectionLength) : "";
        return PlanPairLocal(
            selectionStart, selectionLength, typed, previous, next, (backslashes & 1) == 1, selected);
    }

    // ============ 成对退格 ============

    /// <summary>按光标前后两个相邻字符规划成对退格（无选区且夹在一对匹配的开 / 闭字符中间）。</summary>
    public static EditorEditPlan? PlanBackspacePairAt(int caret, char? previous, char? next)
    {
        if (previous is not char open || next is not char close) return null;
        if (!Pairs.TryGetValue(open, out char expected) || expected != close) return null;
        return new EditorEditPlan(new[] { new TextChange(caret - 1, 2, "") }, caret - 1, 0);
    }

    /// <summary>按完整文本规划成对退格（纯测试入口；AvalonEdit 接线走 <see cref="PlanBackspacePairAt"/>）。</summary>
    public static EditorEditPlan? PlanBackspacePair(string text, int selectionStart, int selectionLength)
    {
        if (selectionLength > 0) return null;
        text ??= "";
        int caret = Math.Clamp(selectionStart, 0, text.Length);
        if (caret <= 0 || caret >= text.Length) return null;
        return PlanBackspacePairAt(caret, text[caret - 1], text[caret]);
    }

    // ============ 换行符 ============

    /// <summary>从文档现有行分隔符选择：当前行 → 上一行 → fallback；空文档 / 无分隔符用 Windows CRLF。</summary>
    public static string ChooseNewLine(string? currentDelimiter, string? previousDelimiter, string? fallback = null)
    {
        if (!string.IsNullOrEmpty(currentDelimiter)) return currentDelimiter!;
        if (!string.IsNullOrEmpty(previousDelimiter)) return previousDelimiter!;
        return string.IsNullOrEmpty(fallback) ? DefaultNewLine : fallback!;
    }

    /// <summary>从一段文本的当前行 / 上一行分隔符选择换行（纯测试入口）。</summary>
    public static string PickNewLine(string text, int offset, string? fallback = null)
    {
        text ??= "";
        if (text.Length == 0) return ChooseNewLine(null, null, fallback);

        offset = Math.Clamp(offset, 0, text.Length);
        int lineStart = LineStart(text, offset);
        int lineEnd = LineEnd(text, lineStart);
        string? current = lineEnd < text.Length ? ReadDelimiter(text, lineEnd) : null;

        string? previous = null;
        if (lineStart > 0)
        {
            int p = lineStart - 1;
            if (text[p] == '\n') previous = p > 0 && text[p - 1] == '\r' ? "\r\n" : "\n";
            else if (text[p] == '\r') previous = "\r";
        }

        return ChooseNewLine(current, previous, fallback);
    }

    private static string ReadDelimiter(string text, int index)
    {
        if (text[index] == '\r')
            return index + 1 < text.Length && text[index + 1] == '\n' ? "\r\n" : "\r";
        return "\n";
    }

    // ============ Enter：空括号 / Markdown 续行 / 自动缩进 ============

    public static int EffectiveIndentWidth(int configured) => configured > 0 ? configured : 4;

    public static string IndentUnit(int indentWidth) => new(' ', EffectiveIndentWidth(indentWidth));

    /// <summary>纯文本入口：按整份文本取出当前行与光标列，再走和 AvalonEdit 接线相同的一行规则。</summary>
    public static EditorEditPlan? PlanEnter(
        string text, int selectionStart, int selectionLength,
        int indentWidth, string? newLine, bool markdown)
    {
        if (selectionLength != 0) return null;
        text ??= "";
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);

        int lineStart = LineStart(text, selectionStart);
        int lineEnd = LineEnd(text, lineStart);
        string lineText = text.Substring(lineStart, lineEnd - lineStart);
        int column = selectionStart - lineStart;

        EditorEditPlan? linePlan = PlanEnterLine(
            lineText, column, indentWidth,
            string.IsNullOrEmpty(newLine) ? DefaultNewLine : newLine!, markdown);
        return linePlan?.Shift(lineStart);
    }

    /// <summary>
    /// 当前行规则（偏移相对行首）：
    /// 1) 光标夹在空括号中间 → 拆三行并缩进；2) Markdown 行尾续列表 / 引用；3) 自动缩进 / 闭括号行反缩进。
    /// </summary>
    public static EditorEditPlan? PlanEnterLine(
        string lineText, int caretColumn, int indentWidth, string? newLine, bool markdown)
    {
        lineText ??= "";
        string nl = string.IsNullOrEmpty(newLine) ? DefaultNewLine : newLine!;
        int width = EffectiveIndentWidth(indentWidth);
        string unit = IndentUnit(width);
        caretColumn = Math.Clamp(caretColumn, 0, lineText.Length);

        char? previous = caretColumn > 0 ? lineText[caretColumn - 1] : null;
        char? next = caretColumn < lineText.Length ? lineText[caretColumn] : null;

        if (previous is char prev && next is char following
            && IsOpenBracket(prev) && TryPairClose(prev, out char close) && close == following)
        {
            string baseIndent = LeadingWhitespace(lineText);
            string inner = baseIndent + unit;
            string insert = nl + inner + nl + baseIndent;
            return new EditorEditPlan(
                new[] { new TextChange(caretColumn, 0, insert) },
                caretColumn + nl.Length + inner.Length,
                0);
        }

        if (markdown && caretColumn == lineText.Length)
        {
            EditorEditPlan? continued = PlanMarkdownContinueLine(lineText, nl);
            if (continued != null) return continued;
        }

        string indent = LeadingWhitespace(lineText);
        string before = lineText.Substring(0, caretColumn);
        string trimmedBefore = before.TrimEnd(' ', '\t');
        bool atLineEnd = caretColumn == lineText.Length;
        string nextIndent;
        if (atLineEnd && trimmedBefore.Length > 0 && IsOpenBracket(trimmedBefore[^1]))
            nextIndent = indent + unit;
        else if (StartsWithCloseBracket(lineText))
            nextIndent = Dedent(indent, unit);
        else
            nextIndent = indent;

        string inserted = nl + nextIndent;
        return new EditorEditPlan(
            new[] { new TextChange(caretColumn, 0, inserted) },
            caretColumn + inserted.Length,
            0);
    }

    /// <summary>Markdown 行尾续列表 / 引用；空项回车清掉当前行记号。返回相对行首的改动。</summary>
    public static EditorEditPlan? PlanMarkdownContinueLine(string lineText, string? newLine)
    {
        string nl = string.IsNullOrEmpty(newLine) ? DefaultNewLine : newLine!;

        Match list = ListLine.Match(lineText);
        if (list.Success)
        {
            string indent = list.Groups[1].Value;
            string marker = list.Groups[2].Value;
            string gap = list.Groups[3].Value;
            bool task = list.Groups[4].Success;
            string content = list.Groups[5].Value;

            if (content.Trim().Length == 0)
                return new EditorEditPlan(new[] { new TextChange(0, lineText.Length, "") }, 0, 0);

            if (char.IsAsciiDigit(marker[0]))
            {
                int digits = marker.Length - 1;
                if (int.TryParse(marker[..digits], out int number))
                    marker = (number + 1) + marker[^1].ToString();
            }

            string next = nl + indent + marker + gap + (task ? "[ ] " : "");
            return new EditorEditPlan(
                new[] { new TextChange(lineText.Length, 0, next) },
                lineText.Length + next.Length,
                0);
        }

        Match quote = QuoteLine.Match(lineText);
        if (quote.Success)
        {
            if (quote.Groups[2].Value.Trim().Length == 0)
                return new EditorEditPlan(new[] { new TextChange(0, lineText.Length, "") }, 0, 0);

            string next = nl + quote.Groups[1].Value + "> ";
            return new EditorEditPlan(
                new[] { new TextChange(lineText.Length, 0, next) },
                lineText.Length + next.Length,
                0);
        }

        return null;
    }

    private static bool StartsWithCloseBracket(string lineText)
    {
        string trimmed = lineText.TrimStart(' ', '\t');
        return trimmed.Length > 0 && IsCloseBracket(trimmed[0]);
    }

    private static string Dedent(string indent, string unit)
    {
        if (indent.Length == 0) return indent;
        if (indent[^1] == '\t') return indent[..^1];

        int remove = 0;
        while (remove < unit.Length && remove < indent.Length && indent[indent.Length - 1 - remove] == ' ')
            remove++;
        return remove > 0 ? indent[..^remove] : indent;
    }

    // ============ Tab / Shift+Tab 缩进 / 反缩进 ============

    /// <summary>
    /// 无选区：Tab 在光标处插一个缩进单位；Shift+Tab 删光标前最多一个单位空格（不越过行首）。
    /// <paramref name="precedingWithinLine"/> 是光标前最多一个单位长度的文本。
    /// </summary>
    public static EditorEditPlan PlanIndentAtCaret(
        int caret, string? precedingWithinLine, bool outdent, int indentWidth)
    {
        string unit = IndentUnit(indentWidth);
        if (!outdent)
            return new EditorEditPlan(new[] { new TextChange(caret, 0, unit) }, caret + unit.Length, 0);

        string preceding = precedingWithinLine ?? "";
        int remove = 0;
        while (remove < unit.Length && remove < preceding.Length
               && preceding[preceding.Length - 1 - remove] == ' ')
            remove++;
        if (remove == 0)
            return new EditorEditPlan(Array.Empty<TextChange>(), caret, 0);
        return new EditorEditPlan(new[] { new TextChange(caret - remove, remove, "") }, caret - remove, 0);
    }

    /// <summary>整块缩进 / 反缩进改动：每个选中的行行首加一个单位，或删最多一个单位的行首空格。</summary>
    public static IReadOnlyList<TextChange> PlanIndentChanges(
        IEnumerable<IndentLine> lines, bool outdent, int indentWidth)
    {
        string unit = IndentUnit(indentWidth);
        var changes = new List<TextChange>();
        foreach (IndentLine line in lines)
        {
            if (!outdent)
            {
                changes.Add(new TextChange(line.Start, 0, unit));
                continue;
            }

            int remove = 0;
            while (remove < unit.Length && remove < line.Leading.Length && line.Leading[remove] == ' ')
                remove++;
            if (remove > 0) changes.Add(new TextChange(line.Start, remove, ""));
        }
        return changes;
    }

    /// <summary>
    /// 纯文本缩进：无选区 Tab 在光标处插一个缩进单位、Shift+Tab 删光标前最多一个单位空格；
    /// 有选区时整块每行加 / 减（从行首删最多一个单位），结束后选区覆盖整块行内容（不含行分隔符）。
    /// </summary>
    public static EditorEditPlan PlanIndent(
        string text, int selectionStart, int selectionLength, bool outdent, int indentWidth)
    {
        text ??= "";
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        string unit = IndentUnit(indentWidth);

        if (selectionLength == 0)
        {
            int caret = selectionStart;
            int lineStart = LineStart(text, caret);
            int take = Math.Min(unit.Length, caret - lineStart);
            string preceding = take > 0 ? text.Substring(caret - take, take) : "";
            return PlanIndentAtCaret(caret, preceding, outdent, indentWidth);
        }

        int firstLine = LineNumberAt(text, selectionStart);
        int lastLine = LineNumberAt(text, selectionStart + selectionLength - 1);
        List<LineSpan> lines = Lines(text);
        var selected = new List<IndentLine>();
        foreach (LineSpan line in lines)
        {
            if (line.Number < firstLine || line.Number > lastLine) continue;
            int leadingLength = Math.Min(unit.Length, line.End - line.Start);
            string leading = leadingLength > 0 ? text.Substring(line.Start, leadingLength) : "";
            selected.Add(new IndentLine(line.Start, line.End, leading));
        }

        IReadOnlyList<TextChange> changes = PlanIndentChanges(selected, outdent, indentWidth);
        int newStart = lines[firstLine - 1].Start;
        int totalDelta = changes.Sum(change => change.Replacement.Length - change.Length);
        int newEnd = lines[lastLine - 1].End + totalDelta;
        return new EditorEditPlan(changes, newStart, Math.Max(0, newEnd - newStart));
    }

    // ============ 文本变换工具 ============

    internal static string ApplyChanges(string text, IEnumerable<TextChange> changes)
    {
        var ordered = changes.OrderByDescending(change => change.Offset).ToList();
        if (ordered.Count == 0) return text;

        var builder = new StringBuilder(text);
        foreach (TextChange change in ordered)
        {
            builder.Remove(change.Offset, change.Length);
            if (change.Replacement.Length > 0) builder.Insert(change.Offset, change.Replacement);
        }
        return builder.ToString();
    }

    private readonly record struct LineSpan(int Number, int Start, int End);

    private static List<LineSpan> Lines(string text)
    {
        var lines = new List<LineSpan>();
        int number = 1;
        int start = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] != '\r' && text[i] != '\n')
            {
                i++;
                continue;
            }

            int end = i;
            int next = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? i + 2 : i + 1;
            lines.Add(new LineSpan(number++, start, end));
            start = next;
            i = next;
        }
        lines.Add(new LineSpan(number, start, text.Length));
        return lines;
    }

    private static int LineNumberAt(string text, int offset)
    {
        List<LineSpan> lines = Lines(text);
        offset = Math.Clamp(offset, 0, text.Length);
        for (int i = 0; i < lines.Count; i++)
        {
            LineSpan line = lines[i];
            if (offset >= line.Start && offset <= line.End) return line.Number;
            if (i + 1 < lines.Count && offset > line.End && offset < lines[i + 1].Start) return line.Number;
        }
        return lines[^1].Number;
    }

    private static int LineStart(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int pos = offset;
        while (pos > 0 && text[pos - 1] != '\r' && text[pos - 1] != '\n') pos--;
        return pos;
    }

    private static int LineEnd(string text, int lineStart)
    {
        int pos = Math.Clamp(lineStart, 0, text.Length);
        while (pos < text.Length && text[pos] != '\r' && text[pos] != '\n') pos++;
        return pos;
    }

    private static string LeadingWhitespace(string lineText)
    {
        int i = 0;
        while (i < lineText.Length && (lineText[i] == ' ' || lineText[i] == '\t')) i++;
        return lineText[..i];
    }
}
