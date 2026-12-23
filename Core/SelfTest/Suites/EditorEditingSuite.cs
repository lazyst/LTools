using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// 通用编辑辅助纯规则（<see cref="EditorEditRules"/>）：配对 / 上下文引号 / 包裹 / 成对退格 /
/// Enter 缩进与空括号展开 / Markdown 续行 / 换行符 / Tab 缩进与开关门控。
/// 真 AvalonEdit 接线与撤销由 <c>tests/TextWindowSmoke</c> / <c>tests/QuickNoteSmoke</c> 守。
/// </summary>
internal static class EditorEditingSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("editorEditing", "自动配对：括号 / 引号插入、选区包裹、跳过右半边", Pairing));
        cases.Add(new("editorEditing", "引号上下文：单词 / 标识符 / 英文撇号 / 反斜杠转义", QuoteContext));
        cases.Add(new("editorEditing", "成对退格：相邻匹配开闭字符一次删掉", BackspacePair));
        cases.Add(new("editorEditing", "开关与输入法门控", InputGating));
        cases.Add(new("editorEditing", "换行符跟随文档既有分隔符，空文档默认 CRLF", NewLineSelection));
        cases.Add(new("editorEditing", "Enter：自动缩进 / 闭括号反缩进 / 空括号展开", EnterIndent));
        cases.Add(new("editorEditing", "Enter：Markdown 续列表 / 待办 / 有序 / 引用 / 空项退出", MarkdownContinuation));
        cases.Add(new("editorEditing", "Tab / Shift+Tab：单行与多行选区缩进", Indentation));
        cases.Add(new("editorEditing", "缩进宽度取自配置，默认 4", IndentWidth));
    }

    private static string Apply(string text, EditorEditPlan? plan)
        => plan == null ? text : plan.ApplyTo(text);

    private static void Pairing()
    {
        foreach (char open in "([{\"'")
        {
            EditorEditPlan? plan = EditorEditRules.PlanPair("", 0, 0, open);
            Check.True(plan != null, $"空文档输入 {open} 有配对计划");
            Check.Equal(open == '"' || open == '\'' ? $"{open}{open}" : $"{open}{PairClose(open)}",
                Apply("", plan), $"输入 {open} 自动补右半边");
            Check.Equal(1, plan!.SelectionStart, $"输入 {open} 光标停在中间");
            Check.Equal(0, plan.SelectionLength, $"输入 {open} 无选区");
        }

        EditorEditPlan? wrap = EditorEditRules.PlanPair("foo", 0, 3, '(');
        Check.Equal("(foo)", Apply("foo", wrap), "选区被括号包裹");
        Check.Equal(1, wrap!.SelectionStart, "包裹后选区起点在开符号后");
        Check.Equal(3, wrap.SelectionLength, "包裹后内层原文仍选中");

        EditorEditPlan? quoteWrap = EditorEditRules.PlanPair("foo", 0, 3, '"');
        Check.Equal("\"foo\"", Apply("foo", quoteWrap), "选区被双引号包裹");
        Check.Equal(3, quoteWrap!.SelectionLength, "引号包裹保持内层选区");

        Check.Equal(null, EditorEditRules.PlanPair("foo", 0, 3, ')'), "右括号遇选区交回默认替换");

        EditorEditPlan? skip = EditorEditRules.PlanPair("()", 1, 0, ')');
        Check.True(skip != null && skip.Changes.Count == 0, "右括号右侧紧邻同符号时跳过");
        Check.Equal(2, skip!.SelectionStart, "跳过右括号后光标在它后面");
        Check.Equal("()", Apply("()", skip), "跳过不产生文本修改");

        EditorEditPlan? quoteSkip = EditorEditRules.PlanPair("\"\"", 1, 0, '"');
        Check.True(quoteSkip != null && quoteSkip.Changes.Count == 0 && quoteSkip.SelectionStart == 2,
            "已有匹配右引号时跳过而不重复插入");

        EditorEditPlan? openBeforeClose = EditorEditRules.PlanPair(")", 0, 0, '(');
        Check.Equal("()", Apply(")", openBeforeClose), "已有右半边时只插开符号");
        Check.Equal(1, openBeforeClose!.SelectionStart, "只插开符号后光标仍夹在中间");

        EditorEditPlan? nestedOpen = EditorEditRules.PlanPair("()", 1, 0, '(');
        Check.Equal("(()", Apply("()", nestedOpen), "空括号中间再打左括号不重复补右半边");
        Check.Equal(2, nestedOpen!.SelectionStart, "嵌套开括号后光标在中间");

        Check.Equal(null, EditorEditRules.PlanPair("", 0, 0, 'a'), "普通字母不配对");
        Check.Equal(null, EditorEditRules.PlanPair("x", 1, 0, ')'), "没有紧邻右符号的右括号交回默认输入");
    }

    private static char PairClose(char open) => open switch
    {
        '(' => ')',
        '[' => ']',
        '{' => '}',
        _ => open,
    };

    private static void QuoteContext()
    {
        Check.Equal(null, EditorEditRules.PlanPair("don", 3, 0, '\''), "don't 的撇号不配对");
        Check.Equal(null, EditorEditRules.PlanPair("it", 2, 0, '\''), "it's 的撇号不配对");
        Check.Equal(null, EditorEditRules.PlanPair("foo", 3, 0, '\''), "foo'bar 的词尾撇号不配对");
        Check.Equal(null, EditorEditRules.PlanPair("foo", 1, 0, '\''), "标识符内部的引号不配对");
        Check.Equal(null, EditorEditRules.PlanPair("foo", 3, 0, '"'), "ASCII 单词后的双引号不配对");
        Check.Equal(null, EditorEditRules.PlanPair("a1_", 3, 0, '"'), "标识符字符（数字 / 下划线）后不配对");

        EditorEditPlan? afterSpace = EditorEditRules.PlanPair("say ", 4, 0, '\'');
        Check.Equal("say ''", Apply("say ", afterSpace), "空白后引号正常配对");
        Check.Equal(5, afterSpace!.SelectionStart, "空白后配对光标在中间");

        EditorEditPlan? afterEquals = EditorEditRules.PlanPair("x=", 2, 0, '"');
        Check.Equal("x=\"\"", Apply("x=", afterEquals), "等号后引号正常配对");

        EditorEditPlan? afterOpen = EditorEditRules.PlanPair("(", 1, 0, '"');
        Check.Equal("(\"\"", Apply("(", afterOpen), "括号后引号正常配对");
        Check.Equal(2, afterOpen!.SelectionStart, "括号后配对光标在中间");

        EditorEditPlan? afterComma = EditorEditRules.PlanPair(",", 1, 0, '\'');
        Check.Equal(",''", Apply(",", afterComma), "逗号后引号正常配对");

        Check.Equal(null, EditorEditRules.PlanPair("\\", 1, 0, '"'), "奇数个反斜杠后的引号不配对");
        EditorEditPlan? escapedPair = EditorEditRules.PlanPair("\\\\", 2, 0, '"');
        Check.Equal("\\\\\"\"", Apply("\\\\", escapedPair), "偶数个反斜杠后的引号正常配对");

        EditorEditPlan? atStart = EditorEditRules.PlanPair("foo", 0, 0, '\'');
        Check.Equal("''foo", Apply("foo", atStart), "单词开头前的引号仍可配对（不是词内 / 撇号）");

        EditorEditPlan? skipAfterWord = EditorEditRules.PlanPair("don\"", 3, 0, '"');
        Check.True(skipAfterWord != null && skipAfterWord.Changes.Count == 0 && skipAfterWord.SelectionStart == 4,
            "已有右引号时即使前面是单词也跳过");
    }

    private static void BackspacePair()
    {
        EditorEditPlan? bracket = EditorEditRules.PlanBackspacePair("()", 1, 0);
        Check.Equal("", Apply("()", bracket), "空括号中间退格删两端");
        Check.Equal(0, bracket!.SelectionStart, "成对退格后光标回到开符号位置");

        EditorEditPlan? quote = EditorEditRules.PlanBackspacePair("''", 1, 0);
        Check.Equal("", Apply("''", quote), "空引号中间退格删两端");

        EditorEditPlan? doubleQuote = EditorEditRules.PlanBackspacePair("\"\"", 1, 0);
        Check.Equal("", Apply("\"\"", doubleQuote), "空双引号中间退格删两端");

        Check.Equal(null, EditorEditRules.PlanBackspacePair("(x)", 1, 0), "非空配对不整对删");
        Check.Equal(null, EditorEditRules.PlanBackspacePair("(]", 1, 0), "不匹配的相邻字符不整对删");
        Check.Equal(null, EditorEditRules.PlanBackspacePair("()", 0, 0), "光标在行首不删");
        Check.Equal(null, EditorEditRules.PlanBackspacePair("()", 2, 0), "光标在行尾不删");
        Check.Equal(null, EditorEditRules.PlanBackspacePair("()", 0, 1), "有选区时不接管成对退格");
    }

    private static void InputGating()
    {
        Check.True(EditorEditRules.CanAutoPairInput(true, "(", false, false), "开关开、单字符正常尝试配对");
        Check.False(EditorEditRules.CanAutoPairInput(false, "(", false, false), "开关关时不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "(", true, false), "带 Ctrl 不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "(", false, true), "带 Alt 不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "", false, false), "空文本不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "ab", false, false), "多字符不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, null, false, false), "null 文本不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "\uD83D", false, false), "代理对半字符不配对");
        Check.False(EditorEditRules.CanAutoPairInput(true, "(", false, false, imeComposition: true),
            "输入法组字期间不配对");

        Check.True(EditorEditRules.IsImeCompositionText("ni", null), "CompositionText 非空判为组字");
        Check.True(EditorEditRules.IsImeCompositionText(null, "ni"), "SystemCompositionText 非空判为组字");
        Check.False(EditorEditRules.IsImeCompositionText("", null), "普通输入不是组字");
        Check.False(EditorEditRules.IsImeCompositionText(null, null), "无组合文本不是组字");
    }

    private static void NewLineSelection()
    {
        Check.Equal("\r\n", EditorEditRules.PickNewLine("", 0), "空文档默认 CRLF");
        Check.Equal("\n", EditorEditRules.PickNewLine("a\nb", 0), "LF 文档沿用 LF");
        Check.Equal("\n", EditorEditRules.PickNewLine("a\nb", 2), "LF 文档末行沿用上一行 LF");
        Check.Equal("\r\n", EditorEditRules.PickNewLine("a\r\nb", 0), "CRLF 文档沿用 CRLF");
        Check.Equal("\r\n", EditorEditRules.PickNewLine("a\r\nb", 3), "CRLF 文档末行沿用上一行 CRLF");
        Check.Equal("\r\n", EditorEditRules.PickNewLine("abc", 1), "无分隔符默认 CRLF");
        Check.Equal("\n", EditorEditRules.PickNewLine("", 0, "\n"), "空文档可用显式 fallback");

        string mixed = "a\nb\r\nc";
        Check.Equal("\n", EditorEditRules.PickNewLine(mixed, 0), "混行文档当前行是 LF 用 LF");
        Check.Equal("\r\n", EditorEditRules.PickNewLine(mixed, 2), "混行文档当前行是 CRLF 用 CRLF");
        Check.Equal("\r\n", EditorEditRules.PickNewLine(mixed, 5), "混行文档末行沿用上一行 CRLF");

        Check.Equal("\n", EditorEditRules.ChooseNewLine("\n", "\r\n"), "当前行分隔符优先");
        Check.Equal("\r\n", EditorEditRules.ChooseNewLine(null, "\r\n"), "当前行没有分隔符时取上一行");
        Check.Equal("\r\n", EditorEditRules.ChooseNewLine(null, null), "都没有时默认 CRLF");
    }

    private static void EnterIndent()
    {
        EditorEditPlan? plain = EditorEditRules.PlanEnter("    foo", 7, 0, 4, "\n", false);
        Check.Equal("    foo\n    ", Apply("    foo", plain), "普通 Enter 继承当前行前导空白");
        Check.Equal(12, plain!.SelectionStart, "普通 Enter 光标落在新行缩进后");

        EditorEditPlan? brace = EditorEditRules.PlanEnter("if (x) {", 8, 0, 4, "\r\n", false);
        Check.Equal("if (x) {\r\n    ", Apply("if (x) {", brace), "行尾 { 额外缩进一级并沿用 CRLF");
        Check.Equal(14, brace!.SelectionStart, "{ 后 Enter 光标缩进一级");

        foreach (char open in "([{")
        {
            string line = "    " + open;
            EditorEditPlan? plan = EditorEditRules.PlanEnter(line, line.Length, 0, 4, "\n", false);
            Check.Equal(line + "\n        ", Apply(line, plan), $"行尾 {open} 额外缩进一级");
        }

        EditorEditPlan? emptyBracket = EditorEditRules.PlanEnter("    ()", 5, 0, 4, "\r\n", false);
        Check.Equal("    (\r\n        \r\n    )", Apply("    ()", emptyBracket),
            "空括号中间 Enter 拆三行并保持缩进");
        Check.Equal(15, emptyBracket!.SelectionStart, "空括号拆分后光标在中间缩进行");

        EditorEditPlan? nonEmpty = EditorEditRules.PlanEnter("foo(x)", 4, 0, 4, "\n", false);
        Check.Equal("foo(\nx)", Apply("foo(x)", nonEmpty), "非空括号按普通换行加当前行缩进");

        EditorEditPlan? openOnly = EditorEditRules.PlanEnter("foo(", 4, 0, 4, "\n", false);
        Check.Equal("foo(\n    ", Apply("foo(", openOnly), "行尾开括号后 Enter 多缩进一级");

        EditorEditPlan? closeBrace = EditorEditRules.PlanEnter("    }", 5, 0, 4, "\n", false);
        Check.Equal("    }\n", Apply("    }", closeBrace), "闭括号开头行回车反缩进一级");
        EditorEditPlan? closeParen = EditorEditRules.PlanEnter("        )", 9, 0, 4, "\n", false);
        Check.Equal("        )\n    ", Apply("        )", closeParen), "8 空格闭括号行反缩进后留 4 空格");
        EditorEditPlan? closeBracket = EditorEditRules.PlanEnter("  ]", 3, 0, 4, "\n", false);
        Check.Equal("  ]\n", Apply("  ]", closeBracket), "不足一级的闭括号行反缩进到行首");

        EditorEditPlan? tabIndent = EditorEditRules.PlanEnter("\tfoo", 4, 0, 4, "\n", false);
        Check.Equal("\tfoo\n\t", Apply("\tfoo", tabIndent), "Tab 前导空白也原样继承");
        EditorEditPlan? tabClose = EditorEditRules.PlanEnter("\t}", 2, 0, 4, "\n", false);
        Check.Equal("\t}\n", Apply("\t}", tabClose), "Tab 缩进的闭括号行反缩进一个 Tab");

        Check.Equal(null, EditorEditRules.PlanEnter("abc", 0, 2, 4, "\n", false), "有选区时 Enter 交回默认替换");
    }

    private static void MarkdownContinuation()
    {
        EditorEditPlan? bullet = EditorEditRules.PlanEnter("- 甲", 3, 0, 4, "\n", true);
        Check.Equal("- 甲\n- ", Apply("- 甲", bullet), "Markdown 续无序列表");
        Check.Equal(6, bullet!.SelectionStart, "续列表光标落在新记号后");

        EditorEditPlan? crlfBullet = EditorEditRules.PlanEnter("- 甲", 3, 0, 4, "\r\n", true);
        Check.Equal("- 甲\r\n- ", Apply("- 甲", crlfBullet), "Markdown 续列表沿用 CRLF");

        EditorEditPlan? star = EditorEditRules.PlanEnter("* 甲", 3, 0, 4, "\n", true);
        Check.Equal("* 甲\n* ", Apply("* 甲", star), "* 列表续写同种记号");
        EditorEditPlan? plus = EditorEditRules.PlanEnter("+ 甲", 3, 0, 4, "\n", true);
        Check.Equal("+ 甲\n+ ", Apply("+ 甲", plus), "+ 列表续写同种记号");

        EditorEditPlan? ordered = EditorEditRules.PlanEnter("1. 第一步", 6, 0, 4, "\n", true);
        Check.Equal("1. 第一步\n2. ", Apply("1. 第一步", ordered), "有序列表编号 +1");
        EditorEditPlan? orderedParen = EditorEditRules.PlanEnter("9) 项", 4, 0, 4, "\n", true);
        Check.Equal("9) 项\n10) ", Apply("9) 项", orderedParen), "有序列表保留 ) 风格并 +1");

        EditorEditPlan? task = EditorEditRules.PlanEnter("- [x] 做完", 8, 0, 4, "\n", true);
        Check.Equal("- [x] 做完\n- [ ] ", Apply("- [x] 做完", task), "待办续写成未勾 [ ]");

        EditorEditPlan? quote = EditorEditRules.PlanEnter("> 引用", 4, 0, 4, "\n", true);
        Check.Equal("> 引用\n> ", Apply("> 引用", quote), "引用行续写 > ");

        EditorEditPlan? indented = EditorEditRules.PlanEnter("  - 项", 5, 0, 4, "\n", true);
        Check.Equal("  - 项\n  - ", Apply("  - 项", indented), "缩进列表续写保留缩进");

        EditorEditPlan? emptyList = EditorEditRules.PlanEnter("- ", 2, 0, 4, "\n", true);
        Check.Equal("", Apply("- ", emptyList), "空列表项回车退出列表");
        Check.Equal(0, emptyList!.SelectionStart, "退出列表后光标在行首");

        EditorEditPlan? emptyQuote = EditorEditRules.PlanEnter("> ", 2, 0, 4, "\n", true);
        Check.Equal("", Apply("> ", emptyQuote), "空引用项回车退出引用");

        EditorEditPlan? plain = EditorEditRules.PlanEnter("- 甲", 3, 0, 4, "\n", false);
        Check.Equal("- 甲\n", Apply("- 甲", plain), "非 Markdown 模式不续列表");

        EditorEditPlan? midLine = EditorEditRules.PlanEnter("- 甲乙", 2, 0, 4, "\n", true);
        Check.Equal("- \n甲乙", Apply("- 甲乙", midLine), "非行尾不续列表，只拆行");
    }

    private static void Indentation()
    {
        EditorEditPlan? tab = EditorEditRules.PlanIndent("abc", 0, 0, false, 4);
        Check.Equal("    abc", Apply("abc", tab), "无选区 Tab 插入一个缩进单位");
        Check.Equal(4, tab!.SelectionStart, "Tab 后光标在缩进后");

        EditorEditPlan? shiftTab = EditorEditRules.PlanIndent("    abc", 4, 0, true, 4);
        Check.Equal("abc", Apply("    abc", shiftTab), "无选区 Shift+Tab 删一个缩进单位");
        Check.Equal(0, shiftTab!.SelectionStart, "反缩进后光标回到行首");

        EditorEditPlan? partial = EditorEditRules.PlanIndent("  abc", 2, 0, true, 4);
        Check.Equal("abc", Apply("  abc", partial), "不足一级的行首空格全部反缩进");

        EditorEditPlan? noSpaces = EditorEditRules.PlanIndent("abc", 1, 0, true, 4);
        Check.Equal("abc", Apply("abc", noSpaces), "光标前没有空格时 Shift+Tab 不动文本");
        Check.True(noSpaces!.Changes.Count == 0, "无改动不产生撤销项");

        EditorEditPlan? block = EditorEditRules.PlanIndent("a\nb", 0, 3, false, 4);
        Check.Equal("    a\n    b", Apply("a\nb", block), "多行选区整块缩进");
        Check.Equal(0, block!.SelectionStart, "块缩进后选区起点在首行行首");
        Check.Equal(11, block.SelectionLength, "块缩进后选区覆盖整块");

        EditorEditPlan? outdentBlock = EditorEditRules.PlanIndent("    a\n  b\nc", 0, 11, true, 4);
        Check.Equal("a\nb\nc", Apply("    a\n  b\nc", outdentBlock), "多行选区整块反缩进（逐行最多一级）");
        Check.Equal(0, outdentBlock!.SelectionStart, "块反缩进后选区起点在首行行首");
        Check.Equal(5, outdentBlock.SelectionLength, "块反缩进后选区覆盖剩余整块");

        EditorEditPlan? firstLineOnly = EditorEditRules.PlanIndent("a\nb", 0, 1, false, 4);
        Check.Equal("    a\nb", Apply("a\nb", firstLineOnly), "只选中首行时只缩进首行");
        Check.Equal(5, firstLineOnly!.SelectionLength, "只选中首行时选区仍只覆盖首行");

        EditorEditPlan? includeNextLineStart = EditorEditRules.PlanIndent("a\nb", 0, 2, false, 4);
        Check.Equal("    a\nb", Apply("a\nb", includeNextLineStart),
            "选区停在下一行行首时不缩进下一行");

        EditorEditPlan? emptyLine = EditorEditRules.PlanIndent("a\n\nb", 0, 4, false, 2);
        Check.Equal("  a\n  \n  b", Apply("a\n\nb", emptyLine), "空行也随整块缩进");
    }

    private static void IndentWidth()
    {
        Check.Equal(4, EditorEditRules.EffectiveIndentWidth(0), "未配置时默认 4");
        Check.Equal(4, EditorEditRules.EffectiveIndentWidth(-1), "非法配置回落到 4");
        Check.Equal(2, EditorEditRules.EffectiveIndentWidth(2), "配置 2 时用 2");
        Check.Equal(4, EditorEditRules.EffectiveIndentWidth(4), "配置 4 时用 4");
        Check.Equal("    ", EditorEditRules.IndentUnit(4), "4 空格缩进单位");
        Check.Equal("  ", EditorEditRules.IndentUnit(2), "2 空格缩进单位");

        EditorEditPlan? twoSpaces = EditorEditRules.PlanIndent("a", 0, 0, false, 2);
        Check.Equal("  a", Apply("a", twoSpaces), "缩进宽度 2 按 2 空格插入");
    }
}
