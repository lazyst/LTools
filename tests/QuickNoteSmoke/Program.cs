using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

/// <summary>
/// 速记 Markdown 编辑器技术冒烟：真窗口、真渲染、真落盘。
/// </summary>
/// <remarks>
/// 只断言「看得见的行为」：正文换成了 AvalonEdit、Markdown 高亮定义加载成功并按主题上色、
/// 空正文的占位文字会显隐、改了正文会标脏、Ctrl+S 那条保存路径仍写出完整正文；
/// 最后渲染一张 png 并逐像素确认代码色与链接色真的画出来了。
/// 中文输入法的组字手感自动化替不了，仍需真机人工点一遍。
/// </remarks>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int _pass, _fail;
    private static string _out = "";

    private const string Sample = """
        # 速记改造草稿

        把速记改成 **Markdown** 之后，长笔记应该更好读：

        - 列表要能 *续写*
        - 行内代码 `dotnet build -p:NoWin32Manifest=true`
        - 链接 [OpenCode](https://opencode.ai)
        - 待办 [ ] 验证中文输入法

        > 引用块：粘贴图片走 `笔记名.files/`，不要写绝对路径。

        ```csharp
        Console.WriteLine("围栏代码块");
        ```

        | 阶段 | 成本 |
        | --- | --- |
        | P1 存储 | 0.5 天 |
        """;

    [STAThread]
    private static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        _out = Path.Combine(Path.GetTempPath(), "opencode", "quicknote-smoke", "out");
        Directory.CreateDirectory(_out);

        try { Run(); }
        catch (Exception ex) { Check(false, "未抛异常", ex.ToString()); }

        Console.WriteLine();
        Console.WriteLine($"结果：pass={_pass} fail={_fail}（截图：{Path.Combine(_out, "editor.png")}）");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run()
    {
        Assembly lt = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "LTools.dll"));
        Assembly edit = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "ICSharpCode.AvalonEdit.dll"));
        Type editorType = edit.GetType("ICSharpCode.AvalonEdit.TextEditor", true)!;
        Type repoType = lt.GetType("LTools.Features.NoteRepository", true)!;
        Type winType = lt.GetType("LTools.Views.QuickNoteWindow", true)!;

        string root = Path.Combine(_out, "notes");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);

        object repo = Activator.CreateInstance(repoType, Any, null, new object[] { root }, null)!;
        var win = (Window)Activator.CreateInstance(winType, Any, null, new[] { repo }, null)!;
        win.Width = 980;
        win.Height = 620;
        win.Show();
        Flush(win);

        object body = Field(win, "BodyBox");
        object placeholder = Field(win, "BodyPlaceholder");
        object title = Field(win, "TitleBox");
        object status = Field(win, "StatusBar");
        object textArea = Prop(body, "TextArea")!;

        Check(body.GetType() == editorType, "正文是 AvalonEdit TextEditor（不再是 TextBox）");
        Check(Prop(Prop(body, "Options")!, "CutCopyWholeLine") is false,
            "正文关闭 AvalonEdit 的 CutCopyWholeLine（无选区模拟 Ctrl+C 不会复制整行）");
        Type syntaxEditorType = lt.GetType("LTools.Views.Controls.SyntaxEditor", true)!;
        object syntaxEditor = Activator.CreateInstance(syntaxEditorType)!;
        object syntaxCore = Field(syntaxEditor, "_editor");
        Check(Prop(Prop(syntaxCore, "Options")!, "CutCopyWholeLine") is false,
            "SyntaxEditor 关闭 AvalonEdit 的 CutCopyWholeLine（无选区模拟 Ctrl+C 不会复制整行）");
        Check(Prop(body, "WordWrap") is true, "长行仍然自动折行（WordWrap=True，和原来的 TextBox 一致）");
        Check(Prop(body, "ShowLineNumbers") is true, "正文显示行号");
        var menu = Prop(body, "ContextMenu") as System.Windows.Controls.ContextMenu;
        var menuItems = menu?.Items.OfType<System.Windows.Controls.MenuItem>().ToList() ?? new();
        Check(menuItems.Count == 6, "正文有右键菜单（撤销/重做/剪切/复制/粘贴/全选，实际 " + menuItems.Count + " 项）");
        var pasteItem = menuItems.FirstOrDefault(m => (string)m.Header == "粘贴");
        Check(pasteItem != null && pasteItem.Command == null
              && menuItems.Count(m => m.Command != null) == menuItems.Count - 1,
            "右键菜单只有「粘贴」由速记自己接（图片 / 图片文件），其余走标准命令");
        Check(PlaceholderVisible(placeholder), "空正文时占位文字可见");
        CheckPlaceholderAligned(win, body, placeholder, textArea);

        // 保存按钮：没有未保存改动时是次要按钮且不可点（新建态也不该是点了没反应的可用按钮）
        var saveButton = (System.Windows.Controls.Button)Field(win, "SaveButton");
        var saveState = (System.Windows.Controls.TextBlock)Field(win, "SaveStateText");
        var toolbar = (System.Windows.Controls.StackPanel)Field(win, "MarkdownToolbar");
        var autoPair = (System.Windows.Controls.CheckBox)Field(win, "AutoPairCheck");
        Check(autoPair.Visibility == Visibility.Visible, "速记标题行有本地「配对」开关");
        Check(!saveButton.IsEnabled, "新建无改动：状态栏「保存」不可点");
        Check(StyleIs(saveButton, "Btn"), "新建无改动：「保存」是次要按钮样式");
        Check((saveState.Text ?? "").Length == 0, "新建无改动：按钮旁不写字");

        // 置顶：默认不置顶；标题栏上有图钉，点了翻转并把状态交给 QuickNote 落盘
        var titleBar = Field(win, "NoteTitleBar");
        Check(!win.Topmost, "速记窗口默认不置顶（不再常驻压着别的程序）");
        Check((bool)Prop(titleBar, "ShowPin")!, "标题栏带「置顶」按钮");
        var pinButton = (UIElement)Field(titleBar, "PinButton");
        Check(pinButton.Visibility == Visibility.Visible, "置顶按钮是显示的");
        win.GetType().GetMethod("ApplyTopmost", Any)!.Invoke(win, new object[] { true });
        Check(win.Topmost && (bool)Prop(titleBar, "IsPinned")!, "ApplyTopmost(true) 置顶并点亮图钉");
        bool? pinnedReported = null;
        // internal 事件的 add 方法不公开：冒烟直接挂到它的 backing field 上
        FieldInfo pinField = win.GetType().GetField("TopmostChanged", Any)!;
        EventHandler<bool> pinHandler = (_, on) => pinnedReported = on;
        pinField.SetValue(win, Delegate.Combine((Delegate?)pinField.GetValue(win), pinHandler));
        InvokeResult(win, "TitleBar_PinClicked", new object?[] { null, EventArgs.Empty });
        Flush(win);
        Check(!win.Topmost && !(bool)Prop(titleBar, "IsPinned")!, "点图钉翻转成不置顶");
        Check(pinnedReported == false, "翻转会通知外面（状态要写进 configs/ui.json）");
        pinField.SetValue(win, null);

        object? syntax = Prop(body, "SyntaxHighlighting");
        Check(syntax != null, "Markdown 高亮定义已加载");
        Check(Prop(syntax, "Name") as string == "Markdown", "高亮定义名为 Markdown");
        object? codeBlock = syntax?.GetType().GetMethod("GetNamedColor", new[] { typeof(string) })
            ?.Invoke(syntax, new object[] { "CodeBlock" });
        Check(codeBlock != null, "高亮定义里有 CodeBlock");
        Check(Prop(codeBlock, "Background") != null, "CodeBlock 带背景色（围栏块能看出来）");

        int transformers = (int)Prop(Prop(Prop(textArea, "TextView"), "LineTransformers"), "Count")!;
        Check(transformers > 0, $"高亮器挂到了正文视图上（LineTransformers={transformers}）");

        var selection = Prop(textArea, "SelectionBrush") as SolidColorBrush;
        // 拿主题里的颜色比，别写死字面量：这个值按用户体验调过（#D4D4D8 → #B4B4BE），
        // 写死的话改一次颜色就得改一次冒烟。
        var expectedSelection = (Color)Application.Current.Resources["EditorSelectionColor"];
        Check(selection?.Color == expectedSelection,
            $"选区用主题的 EditorSelectionColor（实际 {selection?.Color}，期望 {expectedSelection}）");

        PropSet(title, "Text", "冒烟");
        PropSet(body, "Text", Sample);
        Flush(win);

        Check(!PlaceholderVisible(placeholder), "有正文后占位文字隐藏");
        Check((Prop(status, "Text") as string ?? "").Length == 0, "改正文标脏：状态行不留旧消息（状态写在保存按钮旁）");

        // ============ 保存按钮：脏标记 → 主操作 / 次要按钮，点一次真写盘 ============
        Check(saveButton.IsEnabled, "有未保存改动：状态栏「保存」可点");
        Check(StyleIs(saveButton, "BtnPrimary"), "有未保存改动：「保存」换主色实心样式");
        Check(IsPrimaryFill(saveButton), "有未保存改动：按钮底色就是 PrimaryBrush（不只是换了个 Style 引用）");
        Check(saveState.Text == "未保存", "有未保存改动：按钮旁写「未保存」（实际 " + saveState.Text + "）");
        double saveButtonWidth = saveButton.ActualWidth;
        double saveStateWidth = saveState.ActualWidth;
        Point saveAt = saveButton.TranslatePoint(new Point(0, 0), win);
        Save(Render(win, 2), Path.Combine(_out, "save-button-dirty-2x.png"));

        // 最小宽度（窗口 MinWidth=600）：工具栏与保存都留在窗口里，保存按钮不被文案挤动
        double wideWidth = win.Width;
        win.Width = win.MinWidth;
        Flush(win);
        Point saveAtNarrow = saveButton.TranslatePoint(new Point(0, 0), win);
        Check(saveAtNarrow.X >= 0 && saveAtNarrow.X + saveButton.ActualWidth <= win.ActualWidth + 0.5,
            "最小宽度下「保存」完整落在窗口里（右缘 " + (saveAtNarrow.X + saveButton.ActualWidth).ToString("0.#")
            + " / 窗口 " + win.ActualWidth.ToString("0.#") + "）");
        Point stateAtNarrow = saveState.TranslatePoint(new Point(0, 0), win);
        double gapAtNarrow = saveAtNarrow.X - (stateAtNarrow.X + saveState.ActualWidth);
        Check(gapAtNarrow >= 0 && gapAtNarrow <= 20,
            "最小宽度下状态文案与「保存」不重叠（间距 " + gapAtNarrow.ToString("0.#") + "）");
        FrameworkElement lastTool = (FrameworkElement)toolbar.Children[^1];
        double toolRight = lastTool.TranslatePoint(new Point(lastTool.ActualWidth, 0), win).X;
        double contentRight = win.ActualWidth - 14;   // 右列右侧留白
        Check(toolRight <= contentRight + 0.5,
            "最小宽度下 Markdown 工具栏没有溢出右列（右缘 " + toolRight.ToString("0.#")
            + " / 可用 " + contentRight.ToString("0.#") + "）");
        double pairRight = autoPair.TranslatePoint(new Point(autoPair.ActualWidth, 0), win).X;
        Check(pairRight <= contentRight + 0.5,
            "最小宽度下「配对」开关没有溢出右列（右缘 " + pairRight.ToString("0.#")
            + " / 可用 " + contentRight.ToString("0.#") + "）");
        Save(Render(win, 2), Path.Combine(_out, "save-button-narrow-2x.png"));
        win.Width = wideWidth;
        Flush(win);

        saveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Flush(win);
        Check(!saveButton.IsEnabled, "点「保存」后清脏：按钮回到不可点");
        Check(StyleIs(saveButton, "Btn"), "点「保存」后清脏：回到次要按钮样式");
        Check(saveState.Text == "已保存", "点「保存」后按钮旁写「已保存」（实际 " + saveState.Text + "）");
        Check((Prop(status, "Text") as string ?? "").Length == 0,
            "保存成功不在状态行重复写「已保存」（状态在按钮旁）");
        Check(Math.Abs(saveButton.ActualWidth - saveButtonWidth) < 0.5,
            "样式切换不改按钮宽度（" + saveButtonWidth.ToString("0.#") + " → " + saveButton.ActualWidth.ToString("0.#") + "）");
        Check(Math.Abs(saveState.ActualWidth - saveStateWidth) < 0.5,
            "文案换长度不改文案位宽度（" + saveStateWidth.ToString("0.#") + " → " + saveState.ActualWidth.ToString("0.#") + "）");
        Point saveAfter = saveButton.TranslatePoint(new Point(0, 0), win);
        Check(Math.Abs(saveAfter.X - saveAt.X) < 0.5,
            "「未保存」→「已保存」按钮不左右跳（" + saveAt.X.ToString("0.#") + " → " + saveAfter.X.ToString("0.#") + "）");
        object? current = Field(win, "_current");
        string savedPath = current == null ? "" : (string?)Prop(current, "Path") ?? "";
        Check(savedPath.Length > 0 && File.Exists(savedPath), "保存后磁盘上有这一篇：" + savedPath);
        if (savedPath.Length > 0)
        {
            string disk = File.ReadAllText(savedPath);
            Check(disk.Contains("围栏代码块") && disk.Contains("P1 存储"),
                "磁盘正文已更新（不是只清了个标记）");
        }
        Save(Render(win, 2), Path.Combine(_out, "save-button-saved-2x.png"));

        // 再改一次：按钮重新可用（同一个入口，Ctrl+S 也走 SaveCurrent）
        PropSet(title, "Text", "冒烟2");
        Flush(win);
        Check(saveButton.IsEnabled, "再改一次：按钮重新可点");
        Check(StyleIs(saveButton, "BtnPrimary"), "再改一次：按钮重新是主色实心");
        Check(saveState.Text == "未保存", "再改一次：文案回到「未保存」");
        PropSet(title, "Text", "冒烟");
        Flush(win);
        int savedFiles = Directory.GetFiles(Path.GetDirectoryName(savedPath)!, "*.md").Length;
        Check(savedFiles == 1, "还没点保存：磁盘上没有多出第二篇（实际 " + savedFiles + " 篇）");

        // 高亮「真的落在对的字符上」：围栏块要跨行、不能漏到下一段；粗体要带 FontWeight。
        // 直接拿同一个定义对整篇文本跑一遍（TextEditor 内部也是 DocumentHighlighter）。
        var doc = (ICSharpCode.AvalonEdit.Document.TextDocument)Prop(body, "Document")!;
        var highlighter = new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(
            doc, (ICSharpCode.AvalonEdit.Highlighting.IHighlightingDefinition)syntax!);
        string[] lines = Normalize(doc.Text).Split('\n');
        int LineOf(string needle)
        {
            int index = Array.FindIndex(lines, l => l.Contains(needle, StringComparison.Ordinal));
            return index + 1; // 1-based
        }

        var insideFence = highlighter.HighlightLine(LineOf("围栏代码块"));
        Check(insideFence.Sections.Any(s => s.Color.Name == "CodeBlock" && s.Color.Background != null),
            "围栏代码块的内容行上了 CodeBlock 色（multiline span 真的跨行）");
        var afterFence = highlighter.HighlightLine(LineOf("P1 存储"));
        Check(!afterFence.Sections.Any(s => s.Color.Name == "CodeBlock"),
            "围栏块在收尾 ``` 处正确闭合（没漏到表格）");
        var strong = highlighter.HighlightLine(LineOf("Markdown"));
        Check(strong.Sections.Any(s => s.Color.Name == "Strong" && s.Color.FontWeight == FontWeights.Bold),
            "**粗体** 命中 Strong 且带 FontWeight=Bold");

        // 正文有焦点时 Ctrl+Del 必须是「删到词尾」，不能被窗口当成「删除这条速记」。
        // 焦点只在窗口激活时才设得进去（无头 / 非前台时 Focus() 会静默失败），先激活。
        MethodInfo caretFocused = win.GetType().GetMethod("IsTextCaretFocused", Any)!;
        win.Activate();
        Flush(win);
        body.GetType().GetMethod("Focus", Type.EmptyTypes)!.Invoke(body, null);
        Flush(win);
        Check((bool)caretFocused.Invoke(win, null)!, "焦点在正文时 IsTextCaretFocused = true（Ctrl+Del 留给编辑）");
        var search = (UIElement)Field(win, "SearchBox");
        Keyboard.Focus(search);
        Flush(win);
        Check((bool)caretFocused.Invoke(win, null)!, "焦点在搜索框时也是 true（那是文本框，Ctrl+Del 同样留给编辑）");
        var list = (UIElement)Field(win, "NoteList");
        Keyboard.Focus(list);
        Flush(win);
        Check(!(bool)caretFocused.Invoke(win, null)!,
            $"焦点在列表时 IsTextCaretFocused = false（Ctrl+Del 删速记；实际焦点 {Keyboard.FocusedElement?.GetType().Name}）");

        // 预览：Ctrl+P 那条路径（这里直接调 TogglePreview），文档结构 + 回源码的行号 + 截图。
        var copyMd = (UIElement)Field(win, "CopyMarkdownBtn");
        var toggleBtn = (UIElement)Field(win, "PreviewToggleBtn");
        var preview = Field(win, "PreviewBox");
        Invoke(win, "TogglePreview");
        Flush(win);
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Visible, "预览可见");
        Check((Visibility)Prop(body, "Visibility")! == Visibility.Collapsed, "预览时源码编辑区隐藏");
        Check((Visibility)Prop(copyMd, "Visibility")! == Visibility.Visible, "预览时露出「复制 Markdown」");
        Check((string?)Prop(toggleBtn, "Content") == "编辑", "切换按钮变成「编辑」");
        var previewDoc = (System.Windows.Documents.FlowDocument)Prop(preview, "Document")!;
        Check(previewDoc.Blocks.Count >= 6, $"预览文档有内容（{previewDoc.Blocks.Count} 块）");
        Check(Prop(previewDoc.Blocks.FirstBlock!, "Tag") is 1, "预览第一块带源码行号 1");
        string previewText = new System.Windows.Documents.TextRange(
            previewDoc.ContentStart, previewDoc.ContentEnd).Text;
        Check(previewText.Contains("围栏代码块") && previewText.Contains("P1 存储"),
            "预览里有代码块与表格的正文");
        Keyboard.Focus((UIElement)preview);
        Flush(win);
        Check((bool)caretFocused.Invoke(win, null)!, "焦点在预览里时也不做 Ctrl+Del 删速记");
        Save(Render(win), Path.Combine(_out, "preview.png"));
        Save(Render(win, 2), Path.Combine(_out, "preview-2x.png"));

        // 预览里 Ctrl+F：段落内铺平搜索（跨 Run 也算命中），Enter 走下一处
        var findBar = (UIElement)Field(win, "FindBar");
        var findBox = (UIElement)Field(win, "FindBox");
        var findCount = (UIElement)Field(win, "FindCount");
        var findLayer = (System.Windows.Controls.Panel)Field(win, "FindLayer");
        Invoke(win, "ShowFinder");
        Flush(win);
        Check((Visibility)Prop(findBar, "Visibility")! == Visibility.Visible, "Ctrl+F 露出查找条");
        PropSet(findBox, "Text", "代码");
        Flush(win);
        Check((string?)Prop(findCount, "Text") == "1/2",
            "「代码」找到两处、当前第一处（实际 " + Prop(findCount, "Text") + "）");
        Check(!((System.Windows.Documents.TextSelection)Prop(preview, "Selection")!).IsEmpty, "命中处被选中");
        var selectionRange = (System.Windows.Documents.TextSelection)Prop(preview, "Selection")!;
        Check(new System.Windows.Documents.TextRange(selectionRange.Start, selectionRange.End).Text == "代码",
            "选中的就是命中的那段文字");
        // WPF 的「无焦点选中」用的是系统浅灰（#F0F0F0），在查找框里打字时看不见，所以命中框是自己画的。
        Check((Visibility)Prop(findLayer, "Visibility")! == Visibility.Visible, "命中处自己画高亮（不靠无焦点选中）");
        Check(findLayer.Children.Count == 2, "两处命中各一个高亮框（实际 " + findLayer.Children.Count + "）");
        var currentBox = (FrameworkElement)findLayer.Children[0];
        double currentOpacity = (double)Prop(currentBox, "Opacity")!;
        double otherOpacity = (double)Prop(findLayer.Children[1], "Opacity")!;
        Check(currentOpacity > otherOpacity && currentOpacity >= 0.5, "当前命中比其余命中显眼");
        var findShot = Render(win, 2);
        Point corner = currentBox.TranslatePoint(new Point(2, 3), win);
        Color shaded = PixelAt(findShot, (int)(corner.X * 2), (int)(corner.Y * 2));
        // 命中底色是主色系的浅蓝，B 通道天然接近 255；只要 R/G 明显压过白底就算画出来了。
        Check(shaded.R < 250 && shaded.G < 250 && (shaded.R + shaded.G + shaded.B) < 750,
            $"命中的底色真的画在画面上（框内角落像素 {shaded}）");
        Save(findShot, Path.Combine(_out, "preview-find-2x.png"));
        InvokeWith(win, "StepFind", 1);
        Flush(win);
        Check((string?)Prop(findCount, "Text") == "2/2", "下一个走到第二处");
        Check((double)Prop(findLayer.Children.Cast<UIElement>().Last(), "Opacity")! >= 0.5
              && findLayer.Children.Count == 2,
            "换到第二处后实心框跟着挪");
        Invoke(win, "CloseFinder");
        Flush(win);
        Check((Visibility)Prop(findBar, "Visibility")! == Visibility.Collapsed, "关闭后查找条收起");
        Check((Visibility)Prop(findLayer, "Visibility")! == Visibility.Collapsed, "关闭后高亮也收掉");

        // 预览里选中文字必须还看得见：选区色是画在文字**上面**的一层，
        // SelectionOpacity=1 等于拿一块不透明的灰把字整块盖住（踩过，表现为「选中的字看不见」）。
        double selectionOpacity = (double)Prop(preview, "SelectionOpacity")!;
        Check(selectionOpacity < 1.0, $"预览选区是半透明的（{selectionOpacity}），不会盖住文字");
        // 上面的查找把预览滚下去了；选中的是文档开头，先回顶部否则取样矩形落在视口外。
        InvokeResult(preview, "ScrollToVerticalOffset", new object?[] { 0.0 });
        Flush(win);
        var selectedStart = previewDoc.ContentStart
            .GetNextInsertionPosition(System.Windows.Documents.LogicalDirection.Forward)!;
        var selectedEnd = selectedStart.GetPositionAtOffset(6) ?? selectedStart;
        var previewSelection = (System.Windows.Documents.TextSelection)Prop(preview, "Selection")!;
        previewSelection.Select(selectedStart, selectedEnd);
        Flush(win);
        Rect selectedBox = Rect.Union(
            selectedStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward),
            selectedEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward));
        Point selectedOrigin = ((UIElement)preview)
            .TranslatePoint(new Point(selectedBox.Left, selectedBox.Top), win);
        int darkInSelection = CountDarkIn(Render(win, 2),
            new Rect(selectedOrigin, new Size(selectedBox.Width, selectedBox.Height)), 2);
        Check(darkInSelection > 10, $"选中的文字真的还看得见（选区里深色像素 {darkInSelection} 个）");
        previewSelection.Select(previewDoc.ContentStart, previewDoc.ContentStart);
        Flush(win);

        // 预览里的双击是 RichTextBox 自带的文本选词，应用不再挂双击处理器。
        // 不走真鼠标双击：那要求窗口抢到前台，本机（无人值守 / 被别的窗口盖住）会偶发读不到选区，
        // 对原始代码同样会红。这里断言可观测的结果：控件能选中一段文字、视图留在预览；
        // 再对 PreviewBox 抛一次 MouseDoubleClick 路由事件，确认应用没有自己的处理器改变视图。
        InvokeResult(preview, "ScrollToVerticalOffset", new object?[] { 0.0 }); // 查找把视图滚下去了，先回顶部
        Flush(win);
        var firstBlock = previewDoc.Blocks.FirstBlock!;
        var probeStart = firstBlock.ContentStart
            .GetNextInsertionPosition(System.Windows.Documents.LogicalDirection.Forward)
            ?? firstBlock.ContentStart;
        var probeEnd = probeStart.GetPositionAtOffset(3) ?? probeStart;
        previewSelection.Select(probeStart, probeEnd);
        Flush(win);
        var probeSelection = (System.Windows.Documents.TextSelection)Prop(preview, "Selection")!;
        string selectedWord = new System.Windows.Documents.TextRange(
            probeSelection.Start, probeSelection.End).Text;
        Check(selectedWord.Trim().Length > 0, "预览里能选中一段文字（读到「" + selectedWord + "」）");
        Check((bool)Field(win, "_previewMode"), "选中后仍在预览（不再跳回源码）");
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Visible, "选中后预览仍然可见");
        Check((Visibility)Prop(body, "Visibility")! == Visibility.Collapsed, "选中后源码编辑区仍然隐藏");

        var doubleClickArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent,
        };
        ((UIElement)preview).RaiseEvent(doubleClickArgs);
        Flush(win);
        Check((bool)Field(win, "_previewMode")
              && (Visibility)Prop(preview, "Visibility")! == Visibility.Visible
              && (Visibility)Prop(body, "Visibility")! == Visibility.Collapsed,
            "双击事件交给控件自己处理：视图仍是预览，不跳回源码");
        Check(win.GetType().GetMethod("PreviewBox_MouseDoubleClick", Any) == null
              && win.GetType().GetMethod("TryJumpFromPreviewPoint", Any) == null,
            "速记窗口没有双击跳回源码的处理器");
        Save(Render(win, 2), Path.Combine(_out, "preview-doubleclick-2x.png"));

        Invoke(win, "TogglePreview");
        Flush(win);
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Collapsed, "切回编辑后预览收起");
        Check(((System.Windows.Documents.FlowDocument)Prop(preview, "Document")!).Blocks.Count == 0,
            "切回编辑时预览文档被清空");
        Check((Visibility)Prop(body, "Visibility")! == Visibility.Visible, "源码编辑区回来");

        BitmapSource shot = Render(win);
        string png = Path.Combine(_out, "editor.png");
        Save(shot, png);
        Save(Render(win, 2), Path.Combine(_out, "editor-2x.png"));

        int code = CountNear(shot, Color.FromRgb(0xB4, 0x53, 0x09), 40);
        int link = CountNear(shot, Color.FromRgb(0x3A, 0x55, 0xE5), 40);
        Check(code > 20, $"代码色真的画出来了（{code} 像素）");
        Check(link > 10, $"链接色真的画出来了（{link} 像素）");

        Invoke(win, "SaveCurrent");
        Flush(win);

        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Check(files.Length == 1, $"保存后落盘一个文件（实际 {files.Length} 个）");
        if (files.Length == 1)
        {
            Check(files[0].EndsWith(".md", StringComparison.OrdinalIgnoreCase),
                "落盘是 .md（P1 之后重写扩展名）");
            Check(Normalize(File.ReadAllText(files[0])) == Normalize(Sample),
                "落盘正文与编辑器里的 Markdown 一字不差");
        }

        // 预览里切另一条笔记：模式保留（读几条笔记不用来回按 Ctrl+P）
        Invoke(win, "TogglePreview");
        Flush(win);
        object? entryAgain = repoType.GetMethod("Load", Any)!.Invoke(repo, new object[] { files[0] });
        win.GetType().GetMethod("LoadEntry", Any)!.Invoke(win, new[] { entryAgain });
        Flush(win);
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Visible, "切笔记后仍在预览");
        Invoke(win, "TogglePreview");
        Flush(win);

        // 图片附件：剪贴板粘贴 → 落「笔记名.files/」+ 相对链接；改名后目录与正文一起搬家；删笔记连带删目录。
        string notePath = files[0];
        string attachDir = (string)InvokeStatic(repoType, "AttachmentsDirFor", notePath)!;
        Check(Path.GetFileName(attachDir) == Path.GetFileNameWithoutExtension(notePath) + ".files",
            "附件目录名 = 笔记名 + .files（" + Path.GetFileName(attachDir) + "）");

        var pixels = new byte[120 * 80 * 4];
        for (int y = 0; y < 80; y++)
        for (int x = 0; x < 120; x++)
        {
            int i = (y * 120 + x) * 4;
            pixels[i] = (byte)(0x30 + x);       // B
            pixels[i + 1] = (byte)(0x90 + y);   // G
            pixels[i + 2] = 0xE0;               // R
            pixels[i + 3] = 0xFF;               // A
        }
        var image = BitmapSource.Create(120, 80, 96, 96, PixelFormats.Bgr32, null, pixels, 120 * 4);
        bool pasted = false;
        for (int attempt = 0; attempt < 5 && !pasted; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(120);
            SetClipboardImage(image);
            pasted = (bool)InvokeResult(win, "PasteImageFromClipboard")!;
        }
        Check(pasted, "剪贴板里有图时接管 Ctrl+V");
        Check(Directory.Exists(attachDir), "附件目录建在笔记旁边");
        string[] pastedImages = Directory.GetFiles(attachDir, "*.png");
        Check(pastedImages.Length == 1, "图片落盘一张（实际 " + pastedImages.Length + "）");
        string dirName = Path.GetFileName(attachDir);
        Check(Normalize((string)Prop(body, "Text")!).Contains("](" + dirName + "/") || Normalize((string)Prop(body, "Text")!).Contains("](<" + dirName + "/"),
            "正文里插的是相对路径链接");

        // 浏览器「复制图片」只放 PNG 注册格式（没有 DIB）：Clipboard.ContainsImage() 是 false，
        // 老实现会落到文本粘贴上，表现就是「粘完什么都没发生」。
        bool pngPasted = false;
        for (int attempt = 0; attempt < 5 && !pngPasted; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(120);
            SetClipboardPng(image);
            pngPasted = (bool)InvokeResult(win, "PasteImageFromClipboard")!;
        }
        Check(pngPasted, "PNG 注册格式的剪贴板也接管粘贴（浏览器复制图片）");
        Check(Directory.GetFiles(attachDir, "*.png").Length == 2, "PNG 载荷也落成附件（实际 "
            + Directory.GetFiles(attachDir, "*.png").Length + " 张）");

        // 资源管理器里复制图片文件：剪贴板只有 FileDrop，也要复制进附件目录
        string dropped = Path.Combine(_out, "dropped.png");
        Save(image, dropped);
        bool filePasted = false;
        for (int attempt = 0; attempt < 5 && !filePasted; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(120);
            SetClipboardFileDrop(dropped);
            filePasted = (bool)InvokeResult(win, "PasteImageFromClipboard")!;
        }
        Check(filePasted, "剪贴板里是图片文件时也接管粘贴");
        Check(File.Exists(Path.Combine(attachDir, "dropped.png")), "图片文件被复制进附件目录");

        // 右键「粘贴」：没图时走编辑器自己的文本粘贴（不能因为接管了图片就不贴文本）
        bool textPasted = false;
        for (int attempt = 0; attempt < 5 && !textPasted; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(120);
            SetClipboardText("右键粘贴的文本");
            InvokeResult(win, "PasteMenu_Click", new object?[] { null, new RoutedEventArgs() });
            Flush(win);
            textPasted = ((string)Prop(body, "Text")!).Contains("右键粘贴的文本");
        }
        Check(textPasted, "右键「粘贴」没有图时照常贴文本");

        Invoke(win, "TogglePreview");
        Flush(win);
        var withImage = (System.Windows.Documents.FlowDocument)Prop(preview, "Document")!;
        Check(HasImage(withImage), "预览把附件图片渲染成 Image");
        // 预览是只读的，但粘图也要接住并重渲染（否则正文变了、预览还是旧的）
        int imagesBefore = CountImages(withImage);
        bool previewPasted = false;
        for (int attempt = 0; attempt < 5 && !previewPasted; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(120);
            SetClipboardPng(image);
            previewPasted = (bool)InvokeResult(win, "PasteInPreview")!;
        }
        Check(previewPasted, "预览里粘图也被接管");
        Check(CountImages((System.Windows.Documents.FlowDocument)Prop(preview, "Document")!) > imagesBefore,
            "粘完预览立刻重渲染，多出一张图");
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Visible, "粘完仍停在预览");
        Save(Render(win, 2), Path.Combine(_out, "preview-image-2x.png"));
        Invoke(win, "TogglePreview");
        Flush(win);

        PropSet(title, "Text", "改名后");
        Invoke(win, "SaveCurrent");
        Flush(win);
        string[] renamed = Directory.GetFiles(root, "*.md", SearchOption.AllDirectories);
        Check(renamed.Length == 1 && Path.GetFileName(renamed[0]).Contains("改名后"),
            "改名后笔记落盘成新名字");
        string movedDir = Path.Combine(Path.GetDirectoryName(renamed[0])!,
            Path.GetFileNameWithoutExtension(renamed[0]) + ".files");
        Check(Directory.Exists(movedDir), "附件目录跟着改名（" + Path.GetFileName(movedDir) + "）");
        Check(!Directory.Exists(attachDir), "旧附件目录已经不在了");
        string movedBody = Normalize(File.ReadAllText(renamed[0]));
        Check(movedBody.Contains("](" + Path.GetFileName(movedDir) + "/") || movedBody.Contains("](<" + Path.GetFileName(movedDir) + "/"), "正文里的相对路径一起改写");
        Check(Directory.GetFiles(movedDir, "*.png").Length == 4, "图片跟着搬过去了（4 张）");
        Save(Render(win, 2), Path.Combine(_out, "list-2x.png"));

        repoType.GetMethod("Delete", Any)!.Invoke(repo, new object[] { renamed[0] });
        Check(!File.Exists(renamed[0]), "删除笔记");
        Check(!Directory.Exists(movedDir), "删除笔记连带删掉附件目录");

        // 当前这篇被（这一进程里直接调仓库）删掉：文件监听同样看得到，编辑区跟着清空
        WaitDisk(win);
        Check(((string)Prop(body, "Text")!).Length == 0, "当前笔记被删：编辑区清空（不留指向已删文件的旧内容）");
        Check(!File.Exists(renamed[0]), "当前笔记被删：没有补写空文件");

        // 书写辅助（P3）：续列表 / 缩进 / 包裹 / 行首记号 / 链接 / 表格
        Editing(win, body);
        EditorAssist(win, body);

        // 外部写入（脚本 / ltools.note 的 write 操作）：窗口要跟上，不能等切分类。
        ExternalWriteSection(lt, win, body, title, status, root);

        // 实时监听：别的程序直接改 / 删 / 改名 / 连发写入当前笔记（不经过 NoteHost 通知）。
        LiveReloadSection(win, body, title, status, root);

        // 分类移动 / 多选批量 / 批量删除：真窗口 + 真磁盘。
        BatchSection(win, repo, root);

        // 空态：新建后占位文字回来，截图留着人眼看一眼位置对不对。
        Invoke(win, "NewNote");
        Flush(win);
        Check(PlaceholderVisible(placeholder), "新建后占位文字重新出现");
        CheckPlaceholderAligned(win, body, placeholder, textArea);
        Save(Render(win), Path.Combine(_out, "empty.png"));

        // 「打开速记」不再是一开一关：被盖住时唤起，前台时才关。
        ToggleSection(lt, win);

        // 冒烟改过正文：清掉脏标记，别弹「未保存」确认框（无人值守时会一直等）。
        win.GetType().GetField("_dirty", Any)?.SetValue(win, false);
        win.Close();
        Flush(win);
        Check(win.GetType().GetField("_noteWatch", Any)?.GetValue(win) == null
              && win.GetType().GetField("_diskTimer", Any)?.GetValue(win) == null,
            "窗口关闭后文件监听与防抖计时都释放（不会留下第二个）");
    }

    private static bool PlaceholderVisible(object placeholder)
        => (Visibility)Prop(placeholder, "Visibility")! == Visibility.Visible;

    /// <summary>
    /// 占位文字必须跟正文文字起点对齐：行号栏在编辑器左边占一条，占位字压在上面就是「正文错位」。
    /// </summary>
    private static void CheckPlaceholderAligned(Window win, object body, object placeholder, object textArea)
    {
        var textView = (UIElement)Prop(textArea, "TextView")!;
        Point textOrigin = textView.TranslatePoint(new Point(0, 0), win);
        Point placeholderOrigin = ((FrameworkElement)placeholder).TranslatePoint(new Point(0, 0), win);

        Check(Math.Abs(placeholderOrigin.X - textOrigin.X) <= 3,
            $"占位文字与正文起点对齐（占位 {placeholderOrigin.X:0.#} / 正文 {textOrigin.X:0.#}）");
        Check(placeholderOrigin.Y >= textOrigin.Y - 4 && placeholderOrigin.Y <= textOrigin.Y + 8,
            $"占位文字在第一行的高度上（占位 {placeholderOrigin.Y:0.#} / 正文 {textOrigin.Y:0.#}）");
    }

    /// <summary>
    /// 宿主（<c>lt.Notes</c> / <c>ltools.note</c> 的 write 操作）写完速记后窗口要跟上：没有未保存改动就载入磁盘版本；
    /// 有未保存改动时问一次「重新载入 / 保留我的」，保存前再确认一次。
    /// </summary>
    /// <remarks>
    /// 冒烟直接 new 的窗口没经过 <c>QuickNote.TryOpen</c>，所以把协调器的 <c>_form</c> 指过去：
    /// 之后调的就是宿主 <c>NoteHost</c> 落盘后用的那条通知链（<c>QuickNote.NotesChanged</c>）。
    /// 这条通知与文件监听走同一个处理（<see cref="Views.QuickNoteWindow.HandleDiskChange"/>）。
    /// </remarks>
    private static void ExternalWriteSection(Assembly lt, Window win, object body, object title,
                                             object status, string root)
    {
        Type actionsType = lt.GetType("LTools.Features.NoteActions", true)!;
        Type requestType = lt.GetType("LTools.Features.NoteWriteRequest", true)!;
        Type quickNoteType = lt.GetType("LTools.Features.QuickNote", true)!;
        object saveState = Field(win, "SaveStateText");
        var saveButton = (System.Windows.Controls.Button)Field(win, "SaveButton");

        quickNoteType.GetField("_form", Any)!.SetValue(null, win);

        object Request(params (string Name, object? Value)[] properties)
        {
            object request = Activator.CreateInstance(requestType)!;
            foreach ((string name, object? value) in properties)
                requestType.GetProperty(name, Any)!.SetValue(request, value);
            return request;
        }

        // 1) 窗口自己存一篇，正文末尾是一张表格
        Invoke(win, "NewNote");
        Flush(win);
        PropSet(title, "Text", "速记");
        PropSet(body, "Text", "把所选文本按表格记入同一篇速记。\n\n| 时间 | 内容 |\n| --- | --- |\n| 09:00 | 甲 |\n");
        Flush(win);
        Invoke(win, "SaveCurrent");
        Flush(win);

        string path = (string)Prop(Field(win, "_current"), "Path")!;
        Check(File.Exists(path), "窗口自己存出了这篇速记（" + Path.GetFileName(path) + "）");

        void AppendRow(string row)
        {
            // 与 note 单元同一个写实现：append + target，正文仍按「表格续行」拼
            InvokeStatic(actionsType, "Write",
                Request(("Body", row), ("Append", true), ("Target", path), ("Stamp", false)), root);
            InvokeStatic(quickNoteType, "NotesChanged", path);   // = NoteHost 落盘后的通知
            Flush(win);
        }

        // 2) 没有未保存改动：外部追加的行立刻出现在编辑器里
        AppendRow("| 09:10 | 乙 |");
        string shown = Normalize((string)Prop(body, "Text")!);
        Check(shown.Contains("| 09:00 | 甲 |\n| 09:10 | 乙 |"),
            "没有未保存改动：外部追加的行直接出现在编辑器里");
        Check(Prop(saveState, "Text") as string == "已保存", "重载后按钮旁仍是「已保存」（没有标脏）");
        Check((string?)Prop(status, "Text") == "磁盘已更新 · 已载入最新版本", "状态栏说明已载入磁盘版本");

        // 3) 有未保存改动：不覆盖编辑器，先问一次；选「保留我的」后继续编辑，状态区「磁盘已更新」
        PropSet(body, "Text", shown + "\n本地草稿一行\n");
        Flush(win);
        ClickConfirmSoon("CancelBtn");   // 取消 = 保留我的
        AppendRow("| 09:20 | 丙 |");
        Check(_confirmClicked, "有未保存改动 + 外部写入：弹出「重新载入 / 保留我的」");
        string edited = Normalize((string)Prop(body, "Text")!);
        Check(edited.Contains("本地草稿一行"), "选「保留我的」：编辑器内容原样保留");
        Check(!edited.Contains("| 09:20 | 丙 |"), "外部追加的行没有盖进编辑器");
        Check(File.ReadAllText(path).Contains("| 09:20 | 丙 |", StringComparison.Ordinal),
            "外部追加的行确实还在磁盘上");
        Check(Prop(saveState, "Text") as string == "磁盘已更新", "保存状态写「磁盘已更新」（与「未保存」可区分）");
        Check(saveButton.IsEnabled && StyleIs(saveButton, "BtnPrimary"),
            "磁盘已更新 + 有未保存改动：保存仍是可点的主色实心按钮");
        Save(Render(win, 2), Path.Combine(_out, "save-button-external-2x.png"));

        // 保存前确认：取消 = 两边都不动；覆盖 = 编辑器正文写进磁盘
        ClickConfirmSoon("CancelBtn");
        Invoke(win, "SaveCurrent");
        Flush(win);
        Check(_confirmClicked, "磁盘已更新 + 有未保存改动：Ctrl+S 前弹出确认框");
        string afterCancel = File.ReadAllText(path);
        Check(afterCancel.Contains("| 09:20 | 丙 |", StringComparison.Ordinal)
              && !afterCancel.Contains("本地草稿一行", StringComparison.Ordinal),
            "取消保存：磁盘版本原样留着（外部追加的行没丢）");
        Check(Normalize((string)Prop(body, "Text")!).Contains("本地草稿一行"), "取消保存：编辑器里的草稿也还在");

        ClickConfirmSoon("OkBtn");
        Invoke(win, "SaveCurrent");
        Flush(win);
        Check(_confirmClicked, "「覆盖保存」同样先确认");
        Check(File.ReadAllText(path).Contains("本地草稿一行", StringComparison.Ordinal),
            "覆盖保存：编辑器正文写回磁盘");
        Check(Prop(saveState, "Text") as string == "已保存", "保存后状态文案回到「已保存」");

        // 4) 外部删除：编辑区跟着清空，不留指向已删文件的「正在编辑」；不补写空文件
        InvokeStatic(actionsType, "Delete", path, root);
        InvokeStatic(quickNoteType, "NotesChanged", path);
        Flush(win);
        Check(((string)Prop(body, "Text")!).Length == 0, "外部删除后编辑区清空",
            "文件还在 " + File.Exists(path) + " · 正文 = " + Normalize((string)Prop(body, "Text")!));
        Check((string?)Prop(status, "Text") == "这条速记已在外部删除", "状态栏说明已在外部删除",
            "状态栏 = " + Prop(status, "Text"));
        WaitDisk(win);
        Check(!File.Exists(path), "外部删除后没有补写一个空文件");

        quickNoteType.GetField("_form", Any)!.SetValue(null, null);
    }

    /// <summary>
    /// 实时监听（文件层面）：别的程序直接写 / 删 / 改名 / 连发写入当前笔记，窗口当场跟上。
    /// </summary>
    /// <remarks>
    /// 全部走真磁盘 + 真 <see cref="FileSystemWatcher"/>，断言看得见的结果（正文 / 光标 / 滚动 / 状态文案 / 列表）；
    /// 重载与提问次数用窗口上的 <c>DiskReloadCount</c> / <c>DiskPromptCount</c> 数。
    /// </remarks>
    private static void LiveReloadSection(Window win, object body, object title, object status, string root)
    {
        var list = (System.Windows.Controls.ListBox)Field(win, "NoteList");
        object saveState = Field(win, "SaveStateText");

        int Reloads() => (int)Prop(win, "DiskReloadCount")!;
        int Prompts() => (int)Prop(win, "DiskPromptCount")!;
        string Text() => Normalize((string)Prop(body, "Text")!);
        int CaretLine() => (int)Prop(Prop(Prop(body, "TextArea"), "Caret"), "Line")!;
        int CaretColumn() => (int)Prop(Prop(Prop(body, "TextArea"), "Caret"), "Column")!;
        bool HasRow(string path) => list.Items.OfType<object>()
            .Any(r => string.Equals((string?)Prop(r, "Path"), path, StringComparison.OrdinalIgnoreCase));

        int notesBefore = Directory.GetFiles(root, "*.md", SearchOption.AllDirectories).Length;
        var created = new List<string>();

        string SaveNote(string noteTitle, string text)
        {
            Invoke(win, "NewNote");
            Flush(win);
            PropSet(title, "Text", noteTitle);
            PropSet(body, "Text", text);
            Flush(win);
            Invoke(win, "SaveCurrent");
            Flush(win);
            string saved = (string)Prop(Field(win, "_current"), "Path")!;
            created.Add(saved);
            return saved;
        }

        // 1) 本地干净：外部改写 → 静默重载（内容变、光标与滚动保住、不弹提示、只重载一次）
        string path = SaveNote("实时", string.Join("\n", Enumerable.Range(1, 40).Select(i => "第" + i + "行")));
        string firstText = Text();
        PropSet(body, "CaretOffset", firstText.IndexOf("第20行", StringComparison.Ordinal) + "第20行".Length);
        InvokeResult(body, "ScrollToVerticalOffset", new object?[] { 240.0 });
        Flush(win);
        int lineBefore = CaretLine(), columnBefore = CaretColumn();
        int topLineBefore = (int)InvokeResult(win, "TopSourceLine")!;
        double scrollBefore = (double)Prop(body, "VerticalOffset")!;
        int reloadsBefore = Reloads(), promptsBefore = Prompts();
        Save(Render(win, 2), Path.Combine(_out, "live-before-2x.png"));

        File.WriteAllText(path, File.ReadAllText(path).Replace("第30行", "外部改过的第30行"));
        WaitDisk(win);
        Check(Text().Contains("外部改过的第30行"), "本地干净 + 外部改写：编辑器内容跟着变");
        Check(CaretLine() == lineBefore && CaretColumn() == columnBefore,
            "静默重载保住光标位置（行 " + lineBefore + " / 列 " + columnBefore
            + " → " + CaretLine() + " / " + CaretColumn() + "）");
        Check((int)InvokeResult(win, "TopSourceLine")! == topLineBefore,
            "静默重载保住视口顶部那一行（" + topLineBefore + "）");
        Check(Math.Abs((double)Prop(body, "VerticalOffset")! - scrollBefore) < 20,
            "静默重载不跳回顶部（" + scrollBefore.ToString("0.#") + " → "
            + ((double)Prop(body, "VerticalOffset")!).ToString("0.#") + "）");
        Check(Reloads() == reloadsBefore + 1, "只重载一次（实际 " + (Reloads() - reloadsBefore) + "）");
        Check(Prompts() == promptsBefore, "本地干净：不弹选择框");
        Check(Prop(saveState, "Text") as string == "已保存", "静默重载后状态仍是「已保存」");
        Save(Render(win, 2), Path.Combine(_out, "live-after-2x.png"));

        // 2) 本地有改动 + 外部改写：不覆盖，问一次；选「保留我的」后同一版不再重复问
        PropSet(body, "Text", Text() + "\n本地草稿一行");
        Flush(win);
        Check(Prop(saveState, "Text") as string == "未保存", "本地改动标脏（未保存）");
        int promptsDirty = Prompts(), reloadsDirty = Reloads();
        ClickConfirmSoon("CancelBtn", Path.Combine(_out, "live-conflict-2x.png"));   // 取消 = 保留我的
        string diskBefore = File.ReadAllText(path);
        File.WriteAllText(path, diskBefore + "\n外部第二行\n");
        WaitDisk(win);
        Check(_confirmClicked, "本地有改动 + 外部改写：弹出「重新载入 / 保留我的」");
        Check(Prompts() == promptsDirty + 1, "只问一次（实际 " + (Prompts() - promptsDirty) + "）");
        string kept = Text();
        Check(kept.Contains("本地草稿一行") && !kept.Contains("外部第二行"),
            "选「保留我的」：本地内容保留，没被覆盖");
        Check(Prop(saveState, "Text") as string == "磁盘已更新", "状态区写「磁盘已更新」");
        Check((bool)Field(win, "_dirty"), "保留我的之后仍是未保存状态（接着编辑）");
        Check(Reloads() == reloadsDirty, "选「保留我的」不重载编辑器");

        File.WriteAllText(path, File.ReadAllText(path));   // 同一版内容再写一次（只改 mtime）
        WaitDisk(win);
        Check(Prompts() == promptsDirty + 1, "同一版磁盘内容不再重复弹框（实际 +" + (Prompts() - promptsDirty) + "）");

        ClickConfirmSoon("OkBtn", Path.Combine(_out, "live-conflict-reload-2x.png"));   // 确认 = 重新载入
        File.WriteAllText(path, diskBefore + "\n外部第二行\n外部第三行\n");
        WaitDisk(win);
        Check(Prompts() == promptsDirty + 2, "磁盘又出新版本：再问一次（实际 +" + (Prompts() - promptsDirty) + "）");
        string reloaded = Text();
        Check(reloaded.Contains("外部第三行") && !reloaded.Contains("本地草稿一行"),
            "选「重新载入」：内容换成磁盘那份，本地改动丢弃");
        Check(Prop(saveState, "Text") as string == "已保存", "重新载入后清脏，状态回到「已保存」");

        // 3) 自己保存写出的变化不回灌、不重载
        int reloadsSelf = Reloads(), promptsSelf = Prompts();
        PropSet(body, "Text", Text() + "\n自己再改一行");
        Flush(win);
        Invoke(win, "SaveCurrent");
        Flush(win);
        WaitDisk(win);
        Check(Reloads() == reloadsSelf, "自己保存不触发重载（实际 +" + (Reloads() - reloadsSelf) + "）");
        Check(Prompts() == promptsSelf, "自己保存不弹选择框");
        Check(Text().Contains("自己再改一行") && Prop(saveState, "Text") as string == "已保存",
            "自己保存后内容与状态都保持不变");

        // 4) 外部删除（本地干净）：编辑区清空、列表不再有它、不补写空文件
        string gonePath = SaveNote("外部删", "这一篇会被外部删掉");
        Flush(win);
        File.Delete(gonePath);
        WaitDisk(win);
        Check(Text().Length == 0, "外部删除（本地干净）：编辑区清空");
        Check(!File.Exists(gonePath), "外部删除（本地干净）：没有补写空文件");
        Check((string?)Prop(status, "Text") == "这条速记已在外部删除", "状态栏说明已在外部删除");
        Check(!HasRow(gonePath), "列表里不再有这条");

        // 5) 外部删除（有未保存改动）：不覆盖、不写回；选「保留我的」后保存另存出一份
        string deletePath = SaveNote("外部删保留", "底稿一行");
        PropSet(body, "Text", Text() + "\n本地一行");
        Flush(win);
        int promptsDelete = Prompts();
        ClickConfirmSoon("CancelBtn", Path.Combine(_out, "live-deleted-conflict-2x.png"));   // 取消 = 保留我的
        File.Delete(deletePath);
        WaitDisk(win);
        Check(_confirmClicked, "外部删除 + 有未保存改动：弹出「保留我的 / 关闭这篇」");
        Check(Prompts() == promptsDelete + 1, "外部删除也只问一次");
        Check(Text().Contains("本地一行"), "选「保留我的」：编辑区内容保留");
        Check(!File.Exists(deletePath), "选「保留我的」：不写回、文件仍不存在");
        Check(Prop(saveState, "Text") as string == "磁盘已更新", "删除冲突同样写「磁盘已更新」");
        Check(!HasRow(deletePath), "列表里不再有已删条目");

        ClickConfirmSoon("OkBtn");   // 覆盖保存 = 按原文件名另存一份
        Invoke(win, "SaveCurrent");
        Flush(win);
        Check(File.Exists(deletePath), "保存时按原文件名重新写出一份");
        Check(File.ReadAllText(deletePath).Contains("本地一行"), "写出的是编辑区内容，不是空文件");

        // 5b) 外部删除后再来一次，选「关闭这篇」：编辑区清空，文件仍不存在
        string closePath = SaveNote("外部删关闭", "再建一篇");
        PropSet(body, "Text", Text() + "\n没保存的一行");
        Flush(win);
        ClickConfirmSoon("OkBtn");   // 确认 = 关闭这篇
        File.Delete(closePath);
        WaitDisk(win);
        Check(_confirmClicked, "外部删除的选择框再次出现（换一篇）");
        Check(Text().Length == 0, "选「关闭这篇」：编辑区清空");
        Check(!File.Exists(closePath), "选「关闭这篇」：没有写回空文件");

        // 6) 连发多次写入：静默期后只重载一次，内容是最后稳定下来的那一版
        string debouncePath = SaveNote("防抖", "第一版");
        int reloadsDebounce = Reloads();
        File.WriteAllText(debouncePath, "第二版");
        Flush(win);
        System.Threading.Thread.Sleep(80);
        File.WriteAllText(debouncePath, "第三版");
        Flush(win);
        System.Threading.Thread.Sleep(80);
        File.WriteAllText(debouncePath, "最终版");
        WaitDisk(win);
        Check(Reloads() == reloadsDebounce + 1,
            "连发三次写入只重载一次（实际 +" + (Reloads() - reloadsDebounce) + "）");
        Check(Text() == "最终版", "重载的是最后稳定下来的内容（实际「" + Text() + "」）");

        // 7) 外部改名：列表换到新条目，旧条目消失；当前这篇按「已不在原路径」处理
        string renamePath = SaveNote("改名前", "外部改名的一篇");
        string renamedPath = Path.Combine(Path.GetDirectoryName(renamePath)!, "2099-01-01 外部改的名.md");
        File.Move(renamePath, renamedPath);
        WaitDisk(win);
        Check(!HasRow(renamePath), "外部改名：旧条目从列表消失");
        Check(HasRow(renamedPath), "外部改名：列表出现新路径");
        Check(Text().Length == 0, "外部改名：当前这篇不再指向旧路径（编辑区清空）");

        // 8) 预览里也换成磁盘版本，不偷偷切回源码
        string previewPath = SaveNote("预览同步", "# 标题\n\n第一段");
        Invoke(win, "TogglePreview");
        Flush(win);
        Check((bool)Field(win, "_previewMode"), "进入预览");
        File.WriteAllText(previewPath, "# 标题\n\n外部写入的段落");
        WaitDisk(win);
        var previewDoc = (System.Windows.Documents.FlowDocument)Prop(Field(win, "PreviewBox"), "Document")!;
        string previewText = new System.Windows.Documents.TextRange(
            previewDoc.ContentStart, previewDoc.ContentEnd).Text;
        Check(previewText.Contains("外部写入的段落"), "预览跟着换成磁盘版本");
        Check((bool)Field(win, "_previewMode"), "重载不会偷偷切回源码");
        Invoke(win, "TogglePreview");
        Flush(win);

        // 收尾：这一节建的笔记全部删掉，别影响后面「全部视图有几篇」的断言
        foreach (string made in created.Distinct(StringComparer.OrdinalIgnoreCase))
            if (File.Exists(made)) File.Delete(made);
        if (File.Exists(renamedPath)) File.Delete(renamedPath);
        WaitDisk(win);
        Check(Directory.GetFiles(root, "*.md", SearchOption.AllDirectories).Length == notesBefore,
            "实时监听这一节建的笔记已清掉（回到 " + notesBefore + " 篇）");
    }

    /// <summary>
    /// 分类移动与批量：右键菜单的「移动分类 ▸」、多选整组移动、批量删除（确认框报条数）。
    /// 全部在真窗口里点菜单项，再对磁盘上的文件核对归属。
    /// </summary>
    private static void BatchSection(Window win, object repo, string root)
    {
        var title = Field(win, "TitleBox");
        var body = Field(win, "BodyBox");
        var list = (System.Windows.Controls.ListBox)Field(win, "NoteList");
        var moveRoot = (System.Windows.Controls.MenuItem)Field(win, "MoveCategoryItem");
        var deleteItem = (System.Windows.Controls.MenuItem)Field(win, "DeleteNoteItem");

        MethodInfo ensure = repo.GetType().GetMethod("EnsureCategory", Any)!;
        ensure.Invoke(repo, new object[] { "工作" });
        ensure.Invoke(repo, new object[] { "归档" });

        InvokeWith(win, "PopulateCategoryBox", "工作");
        Invoke(win, "ReloadList");
        foreach ((string name, string text) in new[] { ("甲", "甲正文"), ("乙", "乙正文"), ("丙", "丙正文") })
        {
            Invoke(win, "NewNote");
            PropSet(title, "Text", name);
            PropSet(body, "Text", text);
            Flush(win);
            Invoke(win, "SaveCurrent");
            Flush(win);
        }
        Check(list.Items.Count == 3, "「工作」里建了三篇速记（实际 " + list.Items.Count + "）");

        object Row(string name) => list.Items.Cast<object>()
            .First(r => (string?)Prop(r, "Title") == name);

        void Select(params object[] rows)
        {
            list.SelectedItems.Clear();
            foreach (object row in rows) list.SelectedItems.Add(row);
        }

        void OpenMenu(object clicked)
        {
            SetField(win, "_menuRow", clicked);
            var args = (System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(
                typeof(System.Windows.Controls.ContextMenuEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null, new object?[] { list, true }, null)!;
            InvokeWith(win, "NoteList_ContextMenuOpening", list, args);
            Flush(win);
        }

        void MoveTo(string category)
        {
            var item = moveRoot.Items.OfType<System.Windows.Controls.MenuItem>()
                .First(m => (string?)m.Header == "移到「" + category + "」");
            item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Flush(win);
        }

        string[] Notes() => Directory.GetFiles(root, "*.md", SearchOption.AllDirectories);

        // 1) 右键一篇 → 移动分类
        object first = Row("甲");
        Select(first);
        OpenMenu(first);
        Check(moveRoot.Items.Count == 3, "右键菜单列出全部分类（实际 " + moveRoot.Items.Count + "）");
        Check(moveRoot.Items.OfType<System.Windows.Controls.MenuItem>().Any(m => (string?)m.Header == "移到「归档」"),
            "菜单里有目标分类「归档」");
        var checkedItems = moveRoot.Items.OfType<System.Windows.Controls.MenuItem>()
            .Where(m => m.IsChecked).ToList();
        Check(checkedItems.Count == 1 && (string?)checkedItems[0].Header == "移到「工作」",
            "当前分类打勾（实际勾 " + checkedItems.Count + " 项）");
        MoveTo("归档");

        Check(list.Items.Count == 2, "单篇移动后列表立刻少一条");
        Check(Notes().Any(p => p.Contains(Path.Combine("归档", ""), StringComparison.Ordinal)
                               && Path.GetFileName(p).Contains("甲", StringComparison.Ordinal)),
            "磁盘上「甲」已在归档分类");
        Check(!Notes().Any(p => p.Contains(Path.Combine("工作", ""), StringComparison.Ordinal)
                                && Path.GetFileName(p).Contains("甲", StringComparison.Ordinal)),
            "「工作」里已经没有「甲」");

        // 2) 多选两篇 → 批量移动
        Select(Row("乙"), Row("丙"));
        OpenMenu(Row("乙"));
        Check((string?)deleteItem.Header == "删除 2 篇…",
            "多选时删除项写明条数（实际 " + deleteItem.Header + "）");
        MoveTo("归档");

        Check(list.Items.Count == 0, "批量移动后「工作」清空");
        Check(Notes().Count(p => p.Contains(Path.Combine("归档", ""), StringComparison.Ordinal)) == 3,
            "三篇都到了归档分类");

        // 3) 全部视图里多选两篇 → 批量删除
        InvokeWith(win, "PopulateCategoryBox", "全部");
        Invoke(win, "ReloadList");
        Check(list.Items.Count == 3, "全部视图看到三篇");
        Select(Row("甲"), Row("乙"));
        OpenMenu(Row("甲"));

        ClickConfirmSoon("OkBtn");
        deleteItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        Flush(win);
        Check(_confirmClicked, "批量删除先弹确认框");
        Check(list.Items.Count == 1, "批量删除后列表只剩一篇（实际 " + list.Items.Count + "）");
        Check(Notes().Length == 1, "磁盘上也只剩一篇（实际 " + Notes().Length + "）");
        Check(Notes()[0].Contains("丙", StringComparison.Ordinal), "留下的是没被选中的「丙」");

        Save(Render(win), Path.Combine(_out, "batch-list.png"));
    }

    /// <summary>
    /// 「打开速记」：被别的窗口盖住时触发 → 到前台且不关闭；紧接着在前台再触发 → 关闭。
    /// </summary>
    private static void ToggleSection(Assembly lt, Window win)
    {
        Type quickNoteType = lt.GetType("LTools.Features.QuickNote", true)!;
        Type appRoleType = lt.GetType("LTools.Core.AppRole", true)!;
        appRoleType.GetMethod("MarkUiHost", Any)!.Invoke(null, null);
        quickNoteType.GetField("_form", Any)!.SetValue(null, win);

        IntPtr noteHwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;

        var blocker = new Window
        {
            Width = 240,
            Height = 120,
            WindowStyle = WindowStyle.ToolWindow,
            ShowInTaskbar = false,
            Title = "盖住速记的窗口",
        };
        blocker.Show();
        blocker.Activate();
        IntPtr blockerHwnd = new System.Windows.Interop.WindowInteropHelper(blocker).Handle;
        SetForegroundWindow(blockerHwnd);
        Flush(win);
        Check(GetForegroundWindow() == blockerHwnd, "先让另一个窗口在前台（速记被盖住）");

        quickNoteType.GetMethod("Toggle", Any)!.Invoke(null, null);
        Flush(win);
        Check(win.IsVisible, "被盖住时触发「打开速记」→ 不关闭");
        Check(GetForegroundWindow() == noteHwnd, "被盖住时触发「打开速记」→ 唤到前台（实际 "
            + GetForegroundWindow() + "）");

        quickNoteType.GetMethod("Toggle", Any)!.Invoke(null, null);
        Flush(win);
        Check(!win.IsVisible, "在前台时再触发 → 关闭");
        Check(quickNoteType.GetField("_form", Any)!.GetValue(null) == null,
            "关掉后协调器不再留着窗口");

        blocker.Close();
    }

    private static bool _confirmClicked;
    private static DispatcherTimer? _confirmTimer;

    /// <summary>
    /// 排一个定时器：确认框一出现就截一张图（可选）、点指定按钮（无人值守时模态框不能留在屏幕上）。
    /// 模态框有自己的消息循环，定时器照常跑。
    /// </summary>
    private static void ClickConfirmSoon(string button, string? shotPath = null)
    {
        _confirmClicked = false;
        _confirmTimer?.Stop();

        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Send, (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ConfirmDialog");
            if (dialog == null) return;

            _confirmClicked = true;
            timer!.Stop();
            if (shotPath != null) Save(Render(dialog, 2), shotPath);
            var target = (System.Windows.Controls.Button)dialog.FindName(button);
            try { target.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            catch { dialog.Close(); }
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        _confirmTimer = timer;
    }

    /// <summary>
    /// 等文件监听的防抖走完：投递事件 → 过静默期 → 让计时器触发。写文件的进程与监听回调
    /// 不在同一拍上（系统送事件有先后），所以多来一轮，避免事件恰好在两次 Flush 之间才到。
    /// </summary>
    private static void WaitDisk(Window win)
    {
        for (int round = 0; round < 3; round++)
        {
            Flush(win);                              // 监听事件投到 UI 线程、起防抖计时
            System.Threading.Thread.Sleep(450);      // 静默期（300ms）走完
            Flush(win);                              // 计时器触发 → 处理磁盘变化
        }
    }

    /// <summary>书写辅助（P3）：直接调那些私有方法，断言文档真的变成了期望的 Markdown 文本。</summary>
    private static void Editing(Window win, object body)
    {
        void Set(string text, int? caret = null)
        {
            PropSet(body, "Text", text);
            Flush(win);
            PropSet(body, "CaretOffset", caret ?? text.Length);
            Flush(win);
        }

        string Text() => Normalize((string)Prop(body, "Text")!);
        bool Continue() => (bool)InvokeResult(win, "ContinueListOrQuote")!;

        Set("- 已有一项");
        Check(Continue(), "列表行回车被接管");
        Check(Text() == "- 已有一项\n- ", "续写成同样的记号：" + Text().Replace("\n", "\\n"));

        Set("1. 第一步");
        Continue();
        Check(Text() == "1. 第一步\n2. ", "有序列表编号 +1");

        Set("- [x] 做完");
        Continue();
        Check(Text() == "- [x] 做完\n- [ ] ", "待办续写成未勾");

        Set("> 引用");
        Continue();
        Check(Text() == "> 引用\n> ", "引用行续写");

        Set("- ");
        Continue();
        Check(Text() == "", "空列表项回车 = 退出列表");

        Set("普通一行");
        Check(!Continue(), "普通行回车不被接管");

        Set("abc");
        body.GetType().GetMethod("Select", new[] { typeof(int), typeof(int) })!
            .Invoke(body, new object[] { 0, 3 });
        InvokeWith(win, "Wrap", "**");
        Check(Text() == "**abc**", "选中文字加粗");
        Check((string?)Prop(body, "SelectedText") == "abc", "加粗后选区仍包住原文");

        Set("abc", 0);
        InvokeWith(win, "IndentLines", false);
        Check(Text() == "  abc", "Tab 缩进两格");
        InvokeWith(win, "IndentLines", true);
        Check(Text() == "abc", "Shift+Tab 退两格");

        Set("标题", 0);
        InvokeWith(win, "ToggleLinePrefix", "## ");
        Check(Text() == "## 标题", "行首加二级标题");
        InvokeWith(win, "ToggleLinePrefix", "## ");
        Check(Text() == "标题", "再点一次去掉记号");

        Set("链接文字");
        body.GetType().GetMethod("Select", new[] { typeof(int), typeof(int) })!
            .Invoke(body, new object[] { 0, 4 });
        Invoke(win, "InsertLink");
        Check(Text() == "[链接文字]()", "选中文字变链接");
        Check(Prop(body, "CaretOffset") is int caret && caret == 7, "光标落在括号里");

        Set("", 0);
        Invoke(win, "InsertTable");
        Check(Text().Contains("| 列 1 | 列 2 |"), "插入表格模板");
        Check(Text().Contains("| --- | --- |"), "表格模板带分隔行");

        var toolbar = (System.Windows.Controls.Panel)Field(win, "MarkdownToolbar");
        Check(toolbar.Children.Count == 11, "工具栏 11 个按钮（实际 " + toolbar.Children.Count + "）");
        Check(toolbar.Children.OfType<System.Windows.Controls.Button>().All(b => !b.Focusable),
            "工具栏按钮都不抢焦点（Focusable=False）");
    }

    /// <summary>
    /// 通用编辑辅助：真 AvalonEdit 输入 / 按键接线、配对开关、成对退格、Enter 空括号 / 续行、
    /// Tab 整块缩进、换行符保持、一次撤销、中文输入；速记 Markdown 缩进保留 2 空格。
    /// </summary>
    private static void EditorAssist(Window win, object body)
    {
        var autoPair = (System.Windows.Controls.CheckBox)Field(win, "AutoPairCheck");
        object textArea = Prop(body, "TextArea")!;
        MethodInfo performInput = textArea.GetType()
            .GetMethod("PerformTextInput", Any, null, new[] { typeof(string) }, null)!;

        void Type(string text)
        {
            performInput.Invoke(textArea, new object[] { text });
            Flush(win);
        }

        void Set(string text, int? caret = null)
        {
            PropSet(body, "Text", text);
            Flush(win);
            body.GetType().GetMethod("Select", new[] { typeof(int), typeof(int) })!
                .Invoke(body, new object[] { caret ?? text.Length, 0 });
            Flush(win);
        }

        int Caret() => (int)Prop(body, "CaretOffset")!;
        string Text() => Normalize((string)Prop(body, "Text")!);
        string RawText() => (string)Prop(body, "Text")!;

        void Select(int start, int length)
        {
            body.GetType().GetMethod("Select", new[] { typeof(int), typeof(int) })!
                .Invoke(body, new object[] { start, length });
            Flush(win);
        }

        void Press(Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            InvokeWith(win, "BodyBox_PreviewKeyDown", win, args);
            Flush(win);
        }

        void ClearUndo()
        {
            object stack = Prop(Prop(body, "Document")!, "UndoStack")!;
            stack.GetType().GetMethod("ClearAll", Any)!.Invoke(stack, null);
        }

        void Undo()
        {
            object stack = Prop(Prop(body, "Document")!, "UndoStack")!;
            stack.GetType().GetMethod("Undo", Any)!.Invoke(stack, null);
            Flush(win);
        }

        Check(autoPair.IsChecked == true, "速记配对开关默认开启");
        Check((autoPair.Content as string) == "配对", "速记配对开关文案与文本编辑器一致");
        Check(!autoPair.Focusable, "速记配对开关不抢焦点");
        Check((int)Prop(Prop(body, "Options")!, "IndentationSize")! == 2,
            "速记 Markdown 保留 2 空格缩进（Options.IndentationSize=2）");

        autoPair.IsChecked = true;
        Set("");
        ClearUndo();
        Type("(");
        Check(Text() == "()" && Caret() == 1, "速记输入 ( 自动补 )：" + RawText());
        Undo();
        Check(Text() == "", "速记配对一次撤销还原：" + RawText());

        Set("abc");
        Select(0, 3);
        Type("(");
        Check(Text() == "(abc)" && (string?)Prop(body, "SelectedText") == "abc",
            "速记选区包裹并保持内层选中：" + RawText());

        Set("don", 3);
        Type("'");
        Check(Text() == "don'", "速记英文撇号不配对：" + RawText());

        Set("()", 1);
        Type(")");
        Check(Text() == "()" && Caret() == 2, "速记右括号跳过不重复插入：" + RawText());

        autoPair.IsChecked = false;
        Set("");
        Type("(");
        Check(Text() == "(", "关闭速记配对：输入 ( 只插一个字符：" + RawText());
        Set("()", 1);
        Press(Key.Back);
        Check(Text() == "()", "关闭速记配对：Backspace 不成对删除：" + RawText());

        autoPair.IsChecked = true;
        Set("()", 1);
        ClearUndo();
        Press(Key.Back);
        Check(Text() == "" && Caret() == 0, "开启速记配对：Backspace 删空配对两端：" + RawText());
        Undo();
        Check(Text() == "()", "速记成对退格一次撤销还原：" + RawText());

        Set("()", 1);
        ClearUndo();
        Press(Key.Enter);
        Check(RawText() == "(\r\n  \r\n)" && Caret() == 5,
            "速记空括号 Enter 拆三行并按 2 空格缩进：" + RawText().Replace("\r\n", "\\r\\n")
            + " · caret " + Caret());
        Undo();
        Check(Text() == "()", "速记空括号展开一次撤销还原：" + RawText().Replace("\r\n", "\\r\\n"));

        Set("  {", 3);
        Press(Key.Enter);
        Check(RawText() == "  {\r\n    ",
            "速记行尾 { 后 Enter 按 2 空格多缩进一级：" + RawText().Replace("\r\n", "\\r\\n"));

        Set("- 甲\nx", 3);
        Press(Key.Enter);
        Check(Text() == "- 甲\n- \nx" && !RawText().Contains('\r'),
            "速记 Enter 续列表并沿用 LF：" + RawText().Replace("\n", "\\n"));

        Set("- 甲\r\nx", 3);
        Press(Key.Enter);
        Check(RawText() == "- 甲\r\n- \r\nx" && !RawText().Replace("\r\n", "").Contains('\n'),
            "速记 Enter 续列表并沿用 CRLF：" + RawText().Replace("\r\n", "\\r\\n"));

        Set("a\nb");
        Select(0, 3);
        ClearUndo();
        Press(Key.Tab);
        Check(Text() == "  a\n  b" && (int?)Prop(body, "SelectionLength") == 7,
            "速记多行 Tab 按 2 空格整块缩进并保持选区：" + RawText().Replace("\n", "\\n"));
        Undo();
        Check(Text() == "a\nb", "速记多行缩进一次撤销还原：" + RawText().Replace("\n", "\\n"));

        Set("");
        Type("中");
        Check(Text() == "中" && Caret() == 1, "速记中文输入只插一次：" + RawText());

        Set("()", 1);
        Press(Key.ImeProcessed);
        Check(Text() == "()", "速记 IME 组字按键不触发编辑辅助：" + RawText());

        autoPair.IsChecked = true;
    }

    /// <summary>编辑器 / 文件两边的换行可能不同（AvalonEdit 与 File.WriteAllText 各自归一），比较前统一。</summary>
    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static BitmapSource Render(Window win, int scale = 1)
    {
        win.UpdateLayout();
        double dpi = 96.0 * scale;
        int w = Math.Max(1, (int)(win.ActualWidth * scale));
        int h = Math.Max(1, (int)(win.ActualHeight * scale));
        var bmp = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(win);
        bmp.Freeze();
        return bmp;
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static int CountNear(BitmapSource bmp, Color target, int tolerance)
    {
        int stride = bmp.PixelWidth * 4;
        var buffer = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(buffer, stride, 0);
        int hits = 0;
        for (int i = 0; i < buffer.Length; i += 4)
        {
            if (Math.Abs(buffer[i + 2] - target.R) <= tolerance
                && Math.Abs(buffer[i + 1] - target.G) <= tolerance
                && Math.Abs(buffer[i] - target.B) <= tolerance)
                hits++;
        }
        return hits;
    }

    /// <summary>数一块区域（窗口 DIP 坐标）里的深色像素——选中之后文字还在，就还有深色像素。</summary>
    private static int CountDarkIn(BitmapSource bmp, Rect dipArea, double scale)
    {
        int stride = bmp.PixelWidth * 4;
        var buffer = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(buffer, stride, 0);
        int x0 = Math.Max(0, (int)(dipArea.Left * scale));
        int y0 = Math.Max(0, (int)(dipArea.Top * scale));
        int x1 = Math.Min(bmp.PixelWidth, (int)(dipArea.Right * scale));
        int y1 = Math.Min(bmp.PixelHeight, (int)(dipArea.Bottom * scale));
        int hits = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = y * stride + x * 4;
                // 选区色是浅主色（#DCE4FE）半透明压在字上，混出来的字比旧灰选区略亮；160 仍明显深于白底。
                if (buffer[i + 2] < 160 && buffer[i + 1] < 160 && buffer[i] < 160) hits++;
            }
        return hits;
    }

    /// <summary>取一个像素（BGRA / Pbgra32，已按白色合成）。</summary>
    private static Color PixelAt(BitmapSource bmp, int x, int y)    {
        x = Math.Clamp(x, 0, bmp.PixelWidth - 1);
        y = Math.Clamp(y, 0, bmp.PixelHeight - 1);
        int stride = bmp.PixelWidth * 4;
        var buffer = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(buffer, stride, 0);
        int i = y * stride + x * 4;
        return Color.FromRgb(buffer[i + 2], buffer[i + 1], buffer[i]);
    }

    private static void Flush(Window win)
        => win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static object Field(object target, string name)
        => target.GetType().GetField(name, Any)?.GetValue(target)
           ?? throw new InvalidOperationException($"找不到字段 {name}");

    private static void SetField(object target, string name, object? value)
        => (target.GetType().GetField(name, Any)
            ?? throw new InvalidOperationException($"找不到字段 {name}")).SetValue(target, value);

    private static object? Prop(object? target, string name)
        => target?.GetType().GetProperty(name, Any)?.GetValue(target);

    private static void PropSet(object target, string name, object value)
        => target.GetType().GetProperty(name, Any)!.SetValue(target, value);

    private static void Invoke(object target, string name)
        => target.GetType().GetMethod(name, Any)!.Invoke(target, null);

    private static void InvokeWith(object target, string name, params object?[] args)
        => target.GetType().GetMethod(name, Any)!.Invoke(target, args);

    private static object? InvokeResult(object target, string name, params object?[] args)
        => target.GetType().GetMethod(name, Any)!.Invoke(target, args.Length == 0 ? null : args);

    private static object? InvokeStatic(Type type, string name, params object?[] args)
        => type.GetMethod(name, Any)!.Invoke(null, args);

    /// <summary>剪贴板是全局独占：上一个进程刚退出时偶尔被占住，重试几次再放弃。</summary>
    private static void SetClipboardImage(BitmapSource image)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return;
            }
            catch when (attempt < 5)
            {
                System.Threading.Thread.Sleep(50);
            }
        }
    }

    /// <summary>模拟浏览器「复制图片」：只放 PNG 注册格式，没有 DIB。</summary>
    private static void SetClipboardPng(BitmapSource image)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                var stream = new MemoryStream();
                encoder.Save(stream);
                stream.Position = 0;
                var data = new DataObject();
                data.SetData("PNG", stream);
                Clipboard.SetDataObject(data, true);
                return;
            }
            catch when (attempt < 5)
            {
                System.Threading.Thread.Sleep(50);
            }
        }
    }

    private static void SetClipboardText(string text)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch when (attempt < 5)
            {
                System.Threading.Thread.Sleep(50);
            }
        }
    }

    /// <summary>模拟资源管理器里复制图片文件：剪贴板里只有 FileDrop。</summary>
    private static void SetClipboardFileDrop(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var files = new System.Collections.Specialized.StringCollection();
                files.Add(path);
                Clipboard.SetFileDropList(files);
                return;
            }
            catch when (attempt < 5)
            {
                System.Threading.Thread.Sleep(50);
            }
        }
    }

    private static bool HasImage(System.Windows.Documents.FlowDocument document)
        => document.Blocks.Any(HasImage);

    private static bool HasImage(System.Windows.Documents.Block block)
    {
        switch (block)
        {
            case System.Windows.Documents.Paragraph paragraph:
                return paragraph.Inlines.OfType<System.Windows.Documents.InlineUIContainer>()
                           .Any(c => c.Child is System.Windows.Controls.Image)
                       || paragraph.Inlines.OfType<System.Windows.Documents.Span>()
                           .Any(s => s.Inlines.OfType<System.Windows.Documents.InlineUIContainer>()
                               .Any(c => c.Child is System.Windows.Controls.Image));
            case System.Windows.Documents.Section section:
                return section.Blocks.Any(HasImage);
            case System.Windows.Documents.List list:
                return list.ListItems.Any(item => item.Blocks.Any(HasImage));
            case System.Windows.Documents.Table table:
                return table.RowGroups.Any(group => group.Rows.Any(row =>
                    row.Cells.Any(cell => cell.Blocks.Any(HasImage))));
            default:
                return false;
        }
    }

    private static int CountImages(System.Windows.Documents.FlowDocument document)
        => document.Blocks.Sum(CountImages);

    private static int CountImages(System.Windows.Documents.Block block) => block switch
    {
        System.Windows.Documents.Paragraph paragraph => paragraph.Inlines.Sum(CountImages),
        System.Windows.Documents.Section section => section.Blocks.Sum(CountImages),
        System.Windows.Documents.List list => list.ListItems.Sum(i => i.Blocks.Sum(CountImages)),
        System.Windows.Documents.Table table => table.RowGroups.Sum(g =>
            g.Rows.Sum(r => r.Cells.Sum(c => c.Blocks.Sum(CountImages)))),
        _ => 0,
    };

    private static int CountImages(System.Windows.Documents.Inline inline) => inline switch
    {
        System.Windows.Documents.InlineUIContainer container
            => container.Child is System.Windows.Controls.Image ? 1 : 0,
        System.Windows.Documents.Span span => span.Inlines.Sum(CountImages),
        _ => 0,
    };

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine($"  ok  {what}"); }
        else { _fail++; Console.WriteLine($"FAIL  {what}"); }
    }

    private static void Check(bool ok, string what, string detail)
    {
        Check(ok, what);
        if (!ok) Console.WriteLine(detail);
    }

    /// <summary>按钮当前样式是不是主题里的那个资源（XAML 与代码换样式都拿同一个实例）。</summary>
    private static bool StyleIs(System.Windows.Controls.Button button, string key)
        => ReferenceEquals(button.Style, Application.Current.TryFindResource(key));

    /// <summary>按钮底色就是主色（证明真的换到了实心主操作，而不只是换了个 Style 引用）。</summary>
    private static bool IsPrimaryFill(System.Windows.Controls.Button button)
        => button.Background is SolidColorBrush fill
           && Application.Current.TryFindResource("PrimaryBrush") is SolidColorBrush primary
           && fill.Color == primary.Color;
}
