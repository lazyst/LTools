using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using LTools.Core.Actions;
using LTools.Views;
using LTools.Views.Controls;

namespace TextWindowSmoke;

internal static partial class Program
{
    /// <summary>
    /// 通用编辑辅助：真 AvalonEdit 输入 / 按键接线、所有可编辑格式生效、开关边界、
    /// Enter / Tab / 换行符 / 撤销分组、只读窗口不接管。
    /// </summary>
    private static void EditorAssistSection()
    {
        var window = new TextViewWindow("冒烟 · 编辑辅助", "", editable: true, monospace: false,
            wrap: true, activate: false, language: CodeLanguage.text);
        window.Show();
        Pump(220);

        var editor = Editor(window);
        var body = (SyntaxEditor)Field(window, "Body");
        var autoPair = (CheckBox)Field(window, "AutoPairCheck");
        var toolbar = (Panel)Field(window, "MarkdownToolbar");

        void Reset(string text, int caret = 0, int selectionStart = 0, int selectionLength = 0)
        {
            editor.Text = text;
            if (selectionLength > 0) editor.Select(selectionStart, selectionLength);
            else editor.Select(caret, 0);
            editor.Document.UndoStack.ClearAll();
            Pump(10);
        }

        void Type(string text) => editor.TextArea.PerformTextInput(text);

        KeyEventArgs MakeKey(Key key) =>
            new(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };

        bool Press(Key key)
        {
            KeyEventArgs args = MakeKey(key);
            Call(window, "OnEditorPreviewKeyDown", editor, args);
            return args.Handled;
        }

        void UndoOnce()
        {
            editor.Document.UndoStack.Undo();
            Pump(10);
        }

        Check("纯文本可编辑：不显示 Markdown 工具栏", toolbar.Visibility == Visibility.Collapsed);
        Check("纯文本可编辑：显示配对开关", autoPair.Visibility == Visibility.Visible);
        Check("纯文本可编辑：正文可写", !body.IsReadOnly);

        // —— 自动配对：所有可编辑格式（纯文本） ——
        autoPair.IsChecked = true;
        Reset("");
        Type("(");
        Check("纯文本输入 ( 自动补 )", editor.Text == "()" && editor.CaretOffset == 1,
            $"{editor.Text} · caret {editor.CaretOffset}");
        Reset("");
        Type("[");
        Check("纯文本输入 [ 自动补 ]", editor.Text == "[]" && editor.CaretOffset == 1, editor.Text);
        Reset("");
        Type("{");
        Check("纯文本输入 { 自动补 }", editor.Text == "{}" && editor.CaretOffset == 1, editor.Text);
        Reset("");
        Type("\"");
        Check("纯文本输入双引号自动配对", editor.Text == "\"\"" && editor.CaretOffset == 1, editor.Text);
        Reset("");
        Type("'");
        Check("纯文本输入单引号自动配对", editor.Text == "''" && editor.CaretOffset == 1, editor.Text);

        Reset("foo", selectionStart: 0, selectionLength: 3);
        Type("(");
        Check("选区被括号包裹并保持内层选中",
            editor.Text == "(foo)" && editor.SelectionStart == 1 && editor.SelectionLength == 3
            && editor.SelectedText == "foo",
            $"{editor.Text} · sel {editor.SelectionStart}/{editor.SelectionLength}");

        Reset("()", caret: 1);
        Type(")");
        Check("右括号跳过不重复插入", editor.Text == "()" && editor.CaretOffset == 2,
            $"{editor.Text} · caret {editor.CaretOffset}");

        Reset("\"\"", caret: 1);
        Type("\"");
        Check("右引号跳过不重复插入", editor.Text == "\"\"" && editor.CaretOffset == 2,
            $"{editor.Text} · caret {editor.CaretOffset}");

        Reset("don", caret: 3);
        Type("'");
        Check("don't 撇号不配对", editor.Text == "don'" && editor.CaretOffset == 4, editor.Text);

        Reset("foo", caret: 3);
        Type("\"");
        Check("单词后的引号不配对", editor.Text == "foo\"" && editor.CaretOffset == 4, editor.Text);

        Reset("\\", caret: 1);
        Type("\"");
        Check("反斜杠后的引号不配对", editor.Text == "\\\"" && editor.CaretOffset == 2, editor.Text);

        Reset("foo", caret: 1);
        Type("'");
        Check("标识符内部引号不配对", editor.Text == "f'oo" && editor.CaretOffset == 2, editor.Text);

        // —— 开关门控：关掉配对只影响配对 / 成对退格，不影响缩进 ——
        Reset("");
        autoPair.IsChecked = false;
        Type("(");
        Check("关闭配对：输入 ( 只插入一个字符", editor.Text == "(" && editor.CaretOffset == 1, editor.Text);

        Reset("()", caret: 1);
        bool backHandledOff = Press(Key.Back);
        Check("关闭配对：Backspace 不成对删除", !backHandledOff && editor.Text == "()", editor.Text);

        Reset("()", caret: 1);
        Type(")");
        Check("关闭配对：右括号不跳过", editor.Text == "())" && editor.CaretOffset == 2,
            $"{editor.Text} · caret {editor.CaretOffset}");

        Reset("abc", caret: 0);
        bool tabHandledWithPairOff = Press(Key.Tab);
        Check("关闭配对不影响 Tab 缩进",
            tabHandledWithPairOff && editor.Text == "    abc", $"{editor.Text} · handled={tabHandledWithPairOff}");

        autoPair.IsChecked = true;
        Reset("()", caret: 1);
        bool backHandledOn = Press(Key.Back);
        Check("开启配对：Backspace 删掉空配对两端",
            backHandledOn && editor.Text == "" && editor.CaretOffset == 0,
            $"{editor.Text} · caret {editor.CaretOffset}");

        Reset("''", caret: 1);
        Press(Key.Back);
        Check("开启配对：空引号中间 Backspace 删两端", editor.Text == "", editor.Text);

        // —— 中文 / IME ——
        Reset("");
        Type("中");
        Check("中文输入只插入一次，不被配对改写", editor.Text == "中" && editor.CaretOffset == 1, editor.Text);
        Reset("");
        Type("你好");
        Check("多字符中文输入原样插入", editor.Text == "你好" && editor.CaretOffset == 2, editor.Text);

        Reset("()", caret: 1);
        KeyEventArgs imeArgs = MakeKey(Key.ImeProcessed);
        Call(window, "OnEditorPreviewKeyDown", editor, imeArgs);
        Check("IME 组字按键放行不处理", !imeArgs.Handled && editor.Text == "()", editor.Text);

        // —— Enter：空括号展开 / 自动缩进 / 闭括号反缩进 / 换行符 / 撤销 ——
        Reset("()", caret: 1);
        bool enterHandled = Press(Key.Enter);
        Check("空括号中间 Enter 拆三行并缩进",
            enterHandled && editor.Text == "(\r\n    \r\n)" && editor.CaretOffset == 7,
            $"{editor.Text.Replace("\r\n", "\\r\\n")} · caret {editor.CaretOffset}");
        UndoOnce();
        Check("空括号展开一次撤销还原", editor.Text == "()", editor.Text.Replace("\r\n", "\\r\\n"));

        Reset("foo(x)", caret: 4);
        Press(Key.Enter);
        Check("非空括号 Enter 按普通换行缩进",
            editor.Text == "foo(\r\nx)" && editor.CaretOffset == 6,
            $"{editor.Text.Replace("\r\n", "\\r\\n")} · caret {editor.CaretOffset}");

        Reset("    foo", caret: 7);
        Press(Key.Enter);
        Check("普通 Enter 继承前导空白",
            editor.Text == "    foo\r\n    " && editor.CaretOffset == 13,
            $"{editor.Text.Replace("\r\n", "\\r\\n")} · caret {editor.CaretOffset}");

        Reset("if (x) {", caret: 8);
        Press(Key.Enter);
        Check("行尾 { 后 Enter 多缩进一级",
            editor.Text == "if (x) {\r\n    ", editor.Text.Replace("\r\n", "\\r\\n"));

        Reset("    }", caret: 5);
        Press(Key.Enter);
        Check("闭括号开头行 Enter 反缩进一级",
            editor.Text == "    }\r\n", editor.Text.Replace("\r\n", "\\r\\n"));

        Reset("    foo\nbar", caret: 7);
        Press(Key.Enter);
        Check("LF 文档 Enter 保留 LF",
            editor.Text == "    foo\n    \nbar" && !editor.Text.Contains('\r'),
            editor.Text.Replace("\n", "\\n"));

        Reset("if (x) {\r\nbody", caret: 8);
        Press(Key.Enter);
        string afterCrlf = editor.Text;
        Check("CRLF 文档 Enter 保留 CRLF 不混行",
            afterCrlf == "if (x) {\r\n    \r\nbody"
            && !afterCrlf.Replace("\r\n", "").Contains('\n')
            && !afterCrlf.Replace("\r\n", "").Contains('\r'),
            afterCrlf.Replace("\r\n", "\\r\\n"));

        Reset("- 甲", caret: 3);
        Press(Key.Enter);
        Check("纯文本 Enter 不续列表", editor.Text == "- 甲\r\n", editor.Text.Replace("\r\n", "\\r\\n"));

        // —— Tab / Shift+Tab ——
        Reset("abc", caret: 0);
        bool tabHandled = Press(Key.Tab);
        Check("Tab 无选区插入一个缩进宽度（4 空格）",
            tabHandled && editor.Text == "    abc" && editor.CaretOffset == 4,
            $"{editor.Text} · caret {editor.CaretOffset}");

        Ed("IndentLines", editor, true);
        Check("Shift+Tab 无选区删一个缩进宽度",
            editor.Text == "abc" && editor.CaretOffset == 0,
            $"{editor.Text} · caret {editor.CaretOffset}");

        editor.Options.IndentationSize = 2;
        Reset("a", caret: 0);
        Press(Key.Tab);
        Check("缩进宽度跟随 Options.IndentationSize", editor.Text == "  a", editor.Text);
        editor.Options.IndentationSize = 4;

        Reset("a\nb", selectionStart: 0, selectionLength: 3);
        Press(Key.Tab);
        Check("多行选区 Tab 整块缩进并保持选区",
            editor.Text == "    a\n    b" && editor.SelectionStart == 0 && editor.SelectionLength == 11,
            $"{editor.Text.Replace("\n", "\\n")} · sel {editor.SelectionStart}/{editor.SelectionLength}");
        UndoOnce();
        Check("多行缩进一次撤销还原", editor.Text == "a\nb", editor.Text.Replace("\n", "\\n"));

        Reset("    a\n    b", selectionStart: 0, selectionLength: 11);
        Ed("IndentLines", editor, true);
        Check("多行选区 Shift+Tab 整块反缩进",
            editor.Text == "a\nb" && editor.SelectionStart == 0 && editor.SelectionLength == 3,
            $"{editor.Text.Replace("\n", "\\n")} · sel {editor.SelectionStart}/{editor.SelectionLength}");

        // —— 行操作沿用文档换行符 & 单步撤销 ——
        Reset("A\r\nB", caret: 0);
        Ed("DuplicateLine", editor);
        Check("复制行沿用 CRLF",
            editor.Text == "A\r\nA\r\nB" && !editor.Text.Replace("\r\n", "").Contains('\n'),
            editor.Text.Replace("\r\n", "\\r\\n"));
        UndoOnce();
        Check("复制行一次撤销还原", editor.Text == "A\r\nB", editor.Text.Replace("\r\n", "\\r\\n"));

        Reset("A\r\nB\r\nC", caret: 3);
        Ed("MoveLine", editor, -1);
        Check("上移行沿用 CRLF 并保持选区",
            editor.Text == "B\r\nA\r\nC" && editor.SelectedText == "B",
            $"{editor.Text.Replace("\r\n", "\\r\\n")} · sel {editor.SelectedText}");
        UndoOnce();
        Check("移行一次撤销还原", editor.Text == "A\r\nB\r\nC", editor.Text.Replace("\r\n", "\\r\\n"));

        // —— 切到 Markdown：工具栏 + 列表续行（真 Enter） ——
        window.ApplyLanguage(CodeLanguage.markdown, fromUser: true);
        Pump(80);
        Check("Markdown 可编辑：工具栏与配对开关都显示",
            toolbar.Visibility == Visibility.Visible && autoPair.Visibility == Visibility.Visible,
            $"toolbar={toolbar.Visibility} · pair={autoPair.Visibility}");

        Reset("- 甲\nx", caret: 3);
        Press(Key.Enter);
        Check("Markdown Enter 续列表并沿用 LF",
            editor.Text == "- 甲\n- \nx" && !editor.Text.Contains('\r'),
            editor.Text.Replace("\n", "\\n"));

        Reset("- 甲\r\nx", caret: 3);
        Press(Key.Enter);
        Check("Markdown Enter 续列表并沿用 CRLF",
            editor.Text == "- 甲\r\n- \r\nx" && !editor.Text.Replace("\r\n", "").Contains('\n'),
            editor.Text.Replace("\r\n", "\\r\\n"));

        Reset("1. 第一步\nx", caret: 6);
        Press(Key.Enter);
        Check("Markdown Enter 有序列表 +1", editor.Text == "1. 第一步\n2. \nx", editor.Text.Replace("\n", "\\n"));

        Reset("- [x] 做完\nx", caret: 8);
        Press(Key.Enter);
        Check("Markdown Enter 待办续写为未勾", editor.Text == "- [x] 做完\n- [ ] \nx",
            editor.Text.Replace("\n", "\\n"));

        Reset("> 引用\nx", caret: 4);
        Press(Key.Enter);
        Check("Markdown Enter 续引用", editor.Text == "> 引用\n> \nx", editor.Text.Replace("\n", "\\n"));

        Reset("- ", caret: 2);
        Press(Key.Enter);
        Check("Markdown 空列表项 Enter 退出列表", editor.Text == "" && editor.CaretOffset == 0, editor.Text);

        Reset("x\r\ny", caret: 0);
        Md("InsertTable", editor);
        Check("插入表格沿用 CRLF 不混行",
            editor.Text.Contains("| 列 1 | 列 2 |\r\n| --- | --- |\r\n|  |  |\r\n")
            && !editor.Text.Replace("\r\n", "").Contains('\n'),
            editor.Text.Replace("\r\n", "\\r\\n"));

        // —— 只读窗口：不显示开关、不接管输入 ——
        var readOnly = new TextViewWindow("冒烟 · 只读编辑辅助", "()", editable: false, monospace: false,
            wrap: true, activate: false, language: CodeLanguage.text);
        readOnly.Show();
        Pump(120);
        var readOnlyBody = (SyntaxEditor)Field(readOnly, "Body");
        var readOnlyPair = (CheckBox)Field(readOnly, "AutoPairCheck");
        var readOnlyEditor = Editor(readOnly);
        Check("只读窗口隐藏配对开关且正文只读",
            readOnlyPair.Visibility == Visibility.Collapsed && readOnlyBody.IsReadOnly);

        var composition = new TextComposition(InputManager.Current, readOnlyEditor, "(");
        var readOnlyArgs = new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition);
        Call(readOnly, "OnEditorTextEntering", (object?)null, readOnlyArgs);
        Check("只读窗口不触发自动配对",
            !readOnlyArgs.Handled && readOnlyEditor.Text == "()", readOnlyEditor.Text);
        readOnly.Close();
        Pump(100);

        window.Close();
        Pump(150);
    }
}
