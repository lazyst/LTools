using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit;
using LTools.Core.Actions;
using LTools.Views;
using LTools.Views.Controls;

namespace TextWindowSmoke;

internal static partial class Program
{
    // ============ 反射小工具 ============

    private static readonly Type MarkdownEditingType =
        typeof(TextViewWindow).Assembly.GetType("LTools.Views.Controls.MarkdownEditing")!;

    private static readonly Type EditorEditingType =
        typeof(TextViewWindow).Assembly.GetType("LTools.Views.Controls.EditorEditing")!;

    private static object? Md(string name, params object?[] args) =>
        MarkdownEditingType.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);

    private static object? Ed(string name, params object?[] args) =>
        EditorEditingType.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);

    private static object? Call(TextViewWindow window, string name, params object?[] args) =>
        typeof(TextViewWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, args);

    private static TextEditor Editor(TextViewWindow window) =>
        (TextEditor)typeof(SyntaxEditor).GetProperty("Editor", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(Field(window, "Body"))!;

    // ============ Markdown 编辑器：工具栏 / 书写辅助 / 查找替换 / 预览 / 跳行 / 缩放 ============

    private static void MarkdownEditorSection()
    {
        var window = new TextViewWindow("冒烟 · Markdown 编辑", "", editable: true, monospace: false,
            wrap: true, activate: false, language: CodeLanguage.markdown);
        window.Show();
        Pump(250);

        var editor = Editor(window);
        var toolbar = (Panel)Field(window, "MarkdownToolbar");
        var body = (SyntaxEditor)Field(window, "Body");
        var preview = (CheckBox)Field(window, "PreviewCheck");
        var view = (RichTextBox)Field(window, "MarkdownView");
        var findBar = (Border)Field(window, "FindBar");
        var findBox = (TextBox)Field(window, "FindBox");
        var findCount = (TextBlock)Field(window, "FindCount");
        var findCase = (CheckBox)Field(window, "FindCase");
        var findWhole = (CheckBox)Field(window, "FindWhole");
        var findRegex = (CheckBox)Field(window, "FindRegex");
        var replaceBox = (TextBox)Field(window, "ReplaceBox");
        var replaceAll = (Button)Field(window, "ReplaceAll");
        var replaceStatus = (TextBlock)Field(window, "ReplaceStatus");
        var findLayer = (Canvas)Field(window, "FindLayer");
        var autoPair = (CheckBox)Field(window, "AutoPairCheck");

        Check("可编辑 Markdown：工具栏出现", toolbar.Visibility == Visibility.Visible);
        Check("工具栏 11 个按钮", toolbar.Children.Count == 11, $"实际 {toolbar.Children.Count}");
        Check("工具栏按钮都不抢焦点",
            toolbar.Children.OfType<Button>().All(button => !button.Focusable));

        // 回车续列表（单行文档没有既有分隔符 → 默认 CRLF）
        editor.Text = "- 甲";
        editor.CaretOffset = editor.Text.Length;
        bool continued = (bool)Md("ContinueListOrQuote", editor)!;
        Check("回车续列表", continued && editor.Text == "- 甲\r\n- ",
            editor.Text.Replace("\r\n", "\\r\\n").Replace("\n", "\\n"));

        editor.Text = "- 甲\nx";
        editor.CaretOffset = 3;
        bool continuedLf = (bool)Md("ContinueListOrQuote", editor)!;
        Check("回车续列表沿用 LF", continuedLf && editor.Text == "- 甲\n- \nx",
            editor.Text.Replace("\r\n", "\\r\\n").Replace("\n", "\\n"));

        // 包裹 / 行操作
        editor.Text = "foo bar";
        editor.Select(0, 3);
        Md("Wrap", editor, "**");
        Check("Ctrl+B 包裹选区", editor.Text == "**foo** bar", editor.Text);

        editor.Text = "A\nB";
        editor.CaretOffset = 0;
        Ed("DuplicateLine", editor);
        Check("Ctrl+D 复制当前行", editor.Text == "A\nA\nB", editor.Text.Replace("\n", "\\n"));

        editor.Text = "A\nB\nC";
        editor.CaretOffset = 2;
        Ed("MoveLine", editor, -1);
        Check("Alt+↑ 上移当前行", editor.Text == "B\nA\nC", editor.Text.Replace("\n", "\\n"));

        // 自动配对（真实 AvalonEdit TextEntering 路径）
        editor.Text = "";
        editor.CaretOffset = 0;
        autoPair.IsChecked = true;
        editor.TextArea.PerformTextInput("(");
        Check("自动配对括号", editor.Text == "()" && editor.CaretOffset == 1,
            $"{editor.Text} · caret {editor.CaretOffset}");
        editor.TextArea.PerformTextInput("\"");
        Check("自动配对引号", editor.Text == "(\"\")" && editor.CaretOffset == 2,
            $"{editor.Text} · caret {editor.CaretOffset}");

        // 查找 / 选项 / 替换
        editor.Text = "foo Foo FOO\n第二行 foo";
        editor.CaretOffset = 0;
        Call(window, "OpenFind", false, false);
        Pump(100);
        Check("Ctrl+F 打开查找条", findBar.Visibility == Visibility.Visible);

        findBox.Text = "foo";
        Pump(120);
        Check("查找计数（忽略大小写 4）", findCount.Text == "1/4", findCount.Text);
        findCase.IsChecked = true;
        Pump(120);
        Check("区分大小写后 2 处", findCount.Text == "1/2", findCount.Text);
        findCase.IsChecked = false;
        Pump(100);

        Call(window, "StepFind", 1);
        Pump(60);
        Check("下一个命中", findCount.Text == "2/4", findCount.Text);

        replaceBox.Text = "bar";
        replaceAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(150);
        Check("全部替换", editor.Text == "bar bar bar\n第二行 bar", editor.Text.Replace("\n", "\\n"));
        Check("替换数量提示", replaceStatus.Text.Contains("4"), replaceStatus.Text);

        // 正则 / 全词
        editor.Text = "a1 b2 c3";
        findRegex.IsChecked = true;
        findBox.Text = @"[a-z]\d";
        Pump(120);
        Check("正则查找 3 处", findCount.Text == "1/3", findCount.Text);
        findRegex.IsChecked = false;

        editor.Text = "cat scatter cat";
        findWhole.IsChecked = true;
        findBox.Text = "cat";
        Pump(120);
        Check("全词匹配 2 处", findCount.Text == "1/2", findCount.Text);
        findWhole.IsChecked = false;

        // 查找条开着时改正文：只重算命中，不能把光标拽到第一个命中上
        editor.Text = "cat cat";
        findBox.Text = "cat";
        Pump(120);
        editor.CaretOffset = editor.Text.Length;
        editor.Document.Insert(editor.CaretOffset, "!");
        Pump(80);
        Check("查找条开着时改正文不抢光标",
            editor.SelectionLength == 0 && editor.CaretOffset == editor.Text.Length,
            $"caret {editor.CaretOffset} · len {editor.Text.Length} · sel {editor.SelectionLength}");

        SaveShot(window, "markdown-editor.png");
        window.Width = 560;
        Pump(180);
        SaveShot(window, "markdown-editor-560.png");
        window.Width = 720;
        Pump(120);

        // 预览查找（双击选词另见 PreviewDoubleClickSection）
        editor.Text = "# 标题\n\n正文 cat";
        preview.IsChecked = true;
        Pump(250);
        Check("预览模式隐藏工具栏", toolbar.Visibility == Visibility.Collapsed);
        findBox.Text = "标题";
        Pump(180);
        Check("预览查找命中", findCount.Text.Contains("/") && findLayer.Children.Count > 0,
            $"{findCount.Text} · 框 {findLayer.Children.Count}");
        SaveShot(window, "markdown-preview.png");

        Check("预览保持只读预览，不自动切回源码",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed);
        Check("旧的双击跳回处理器已移除",
            typeof(TextViewWindow).GetMethod("MarkdownView_MouseDoubleClick",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null
            && typeof(TextViewWindow).GetMethod("TryJumpFromPreviewPoint",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null);

        // 跳行 / 缩放：Ctrl+G 仍会先切回源码再定位
        Call(window, "JumpToLine", 3);
        Pump(60);
        Check("跳转到第 3 行", editor.TextArea.Caret.Line == 3, $"line {editor.TextArea.Caret.Line}");

        double before = editor.FontSize;
        double beforePreview = view.FontSize;
        double chromeFont = window.FontSize;
        Check("默认正文字号 16", Math.Abs(before - 16) < 0.01 && Math.Abs(beforePreview - 16) < 0.01,
            $"源码 {before} · 预览 {beforePreview}");

        // 同时再开一扇：改字号时已打开的窗口要同步。
        var sibling = new TextViewWindow("冒烟 · 字号同步", "兄弟窗口", editable: false, monospace: false,
            wrap: true, activate: false);
        sibling.Show();
        Pump(120);
        var siblingEditor = Editor(sibling);
        Check("兄弟窗口默认也是 16", Math.Abs(siblingEditor.FontSize - 16) < 0.01, siblingEditor.FontSize.ToString());

        // Ctrl+滚轮 / Ctrl+加号都走 ZoomBy：16 → 18，并写入临时 ui.json。
        Call(window, "ZoomBy", 1);
        Pump(80);
        Check("Ctrl+滚轮放大源码", Math.Abs(editor.FontSize - 18) < 0.01, $"16 → {editor.FontSize}");
        Check("Markdown 预览共用同一字号", Math.Abs(view.FontSize - 18) < 0.01, view.FontSize.ToString());
        Check("预览文档字号也放大", view.Document != null && Math.Abs(view.Document.FontSize - 18) < 0.01,
            view.Document?.FontSize.ToString() ?? "null");
        Check("窗口其它 UI 不跟着缩放", Math.Abs(window.FontSize - chromeFont) < 0.01,
            $"{chromeFont} → {window.FontSize}");
        Check("已打开的兄弟窗口同步放大", Math.Abs(siblingEditor.FontSize - 18) < 0.01,
            siblingEditor.FontSize.ToString());
        Check("放大写入 ui.json", Math.Abs(SavedTextWindowFontSize() - 18) < 0.01,
            SavedTextWindowFontSize().ToString("0.##"));

        // 重开窗口沿用保存的字号；动作编辑器参数入口（ForEditor）同样读保存值。
        var reopened = new TextViewWindow("冒烟 · 字号沿用", "", editable: false, monospace: false,
            wrap: true, activate: false, language: CodeLanguage.markdown);
        reopened.Show();
        Pump(120);
        Check("重开窗口沿用保存字号 18",
            Math.Abs(Editor(reopened).FontSize - 18) < 0.01
            && Math.Abs(((RichTextBox)Field(reopened, "MarkdownView")).FontSize - 18) < 0.01,
            $"{Editor(reopened).FontSize} / {((RichTextBox)Field(reopened, "MarkdownView")).FontSize}");
        reopened.Close();
        Pump(80);

        double modalFont = 0;
        TextViewWindow modal = TextViewWindow.ForEditor(null, "冒烟 · 字号", "x", CodeLanguage.text);
        modal.Loaded += (_, _) =>
        {
            modalFont = Editor(modal).FontSize;
            modal.CloseWithResult(false);
        };
        modal.ShowEditorDialog();
        Check("参数编辑器（ForEditor）也沿用保存字号 18", Math.Abs(modalFont - 18) < 0.01, modalFont.ToString());

        // Ctrl+0：回到默认 16 并写回配置，兄弟窗口同步回 16。
        Call(window, "ResetZoom");
        Pump(80);
        Check("Ctrl+0 恢复默认 16", Math.Abs(editor.FontSize - 16) < 0.01 && Math.Abs(view.FontSize - 16) < 0.01,
            $"{editor.FontSize} / {view.FontSize}");
        Check("Ctrl+0 写回默认 16", Math.Abs(SavedTextWindowFontSize() - 16) < 0.01,
            SavedTextWindowFontSize().ToString("0.##"));
        Check("重置也同步到兄弟窗口", Math.Abs(siblingEditor.FontSize - 16) < 0.01,
            siblingEditor.FontSize.ToString());
        sibling.Close();
        Pump(80);
        Check("默认 16 下再次复位仍保持 16", Math.Abs(editor.FontSize - 16) < 0.01, editor.FontSize.ToString());

        Check("可编辑时露出「配对」开关", autoPair.Visibility == Visibility.Visible);
        Check("源码编辑器仍显示行号", body.ShowLineNumbers);

        // 切到代码格式：Markdown 工具栏收起，但配对开关与通用编辑辅助仍对所有可编辑格式生效
        preview.IsChecked = false;
        Pump(80);
        window.ApplyLanguage(CodeLanguage.csharp, fromUser: true);
        Pump(80);
        Check("代码格式收起 Markdown 工具栏但保留配对开关",
            toolbar.Visibility == Visibility.Collapsed && autoPair.Visibility == Visibility.Visible,
            $"toolbar={toolbar.Visibility} · pair={autoPair.Visibility}");

        window.Close();
        Pump(150);
    }

    private static double SavedTextWindowFontSize()
    {
        string path = Path.Combine(_configRoot, "configs", "ui.json");
        if (!File.Exists(path)) return 0;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("TextWindowFontSize", out JsonElement size)
            && !doc.RootElement.TryGetProperty("textWindowFontSize", out size))
            return 0;
        return size.TryGetDouble(out double value) ? value : 0;
    }

    private static void SaveShot(Window window, string name)
    {
        window.UpdateLayout();
        int width = Math.Max(1, (int)window.ActualWidth);
        int height = Math.Max(1, (int)window.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "textwindow-smoke");
        Directory.CreateDirectory(dir);
        using var stream = File.Create(Path.Combine(dir, name));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("图片：" + Path.Combine(dir, name));
    }
}
