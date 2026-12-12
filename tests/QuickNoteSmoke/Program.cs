using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
        Check((Prop(status, "Text") as string ?? "").Contains("未保存"), "改正文会标脏（状态栏提示未保存）");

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

        // 预览里「去改这一块」是双击：单击只做选中 / 点链接，不再一点就掉回源码
        InvokeResult(preview, "ScrollToVerticalOffset", new object?[] { 0.0 }); // 查找把视图滚下去了，先回顶部
        Flush(win);
        var firstBlockRect = previewDoc.Blocks.FirstBlock!.ContentStart
            .GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
        bool jumped = (bool)InvokeResult(win, "TryJumpFromPreviewPoint",
            new Point(firstBlockRect.Left + 4, firstBlockRect.Top + firstBlockRect.Height / 2))!;
        Check(jumped, "双击预览第一块 → 回到源码");
        Check((Visibility)Prop(preview, "Visibility")! == Visibility.Collapsed, "双击后回到编辑");
        Invoke(win, "TogglePreview"); // 回到预览，后面的检查照旧在预览里做
        Flush(win);

        // 回源码定位：行号 → 光标偏移（命中哪一块才算点击成功，靠真机点）。
        var sourceDoc = (ICSharpCode.AvalonEdit.Document.TextDocument)Prop(body, "Document")!;
        int targetLine = 12;
        InvokeWith(win, "JumpToLine", targetLine);
        Check(Prop(body, "CaretOffset") is int offset && offset == sourceDoc.GetOffset(targetLine, 1),
            "JumpToLine 把光标放到那一行行首");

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

        // 书写辅助（P3）：续列表 / 缩进 / 包裹 / 行首记号 / 链接 / 表格
        Editing(win, body);

        // 外部写入（脚本 / ltools.noteWrite）：窗口要跟上，不能等切分类。
        ExternalWriteSection(lt, win, body, title, status, root);

        // 空态：新建后占位文字回来，截图留着人眼看一眼位置对不对。
        Invoke(win, "NewNote");
        Flush(win);
        Check(PlaceholderVisible(placeholder), "新建后占位文字重新出现");
        CheckPlaceholderAligned(win, body, placeholder, textArea);
        Save(Render(win), Path.Combine(_out, "empty.png"));

        // 冒烟改过正文：清掉脏标记，别弹「未保存」确认框（无人值守时会一直等）。
        win.GetType().GetField("_dirty", Any)?.SetValue(win, false);
        win.Close();
        Flush(win);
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
    /// 宿主的速记窗口：脚本（<c>ltools.noteWrite</c> / <c>noteReplace</c> / <c>noteDelete</c>）写完速记后要跟上。
    /// </summary>
    /// <remarks>
    /// 冒烟直接 new 的窗口没经过 <c>QuickNote.TryOpen</c>，所以把协调器的 <c>_form</c> 指过去：
    /// 之后调的就是宿主 <c>NoteHost</c> 落盘后用的那条通知链（<c>QuickNote.NotesChanged</c>）。
    /// 没有未保存改动 → 直接载入磁盘版本；有未保存改动 → 不覆盖编辑器，保存前确认一次。
    /// </remarks>
    private static void ExternalWriteSection(Assembly lt, Window win, object body, object title,
                                             object status, string root)
    {
        Type actionsType = lt.GetType("LTools.Features.NoteActions", true)!;
        Type requestType = lt.GetType("LTools.Features.NoteWriteRequest", true)!;
        Type quickNoteType = lt.GetType("LTools.Features.QuickNote", true)!;
        object badge = Field(win, "SaveBadge");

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
        Check(Prop(badge, "Text") as string == "已保存", "重载后角标仍是「已保存」（没有标脏）");
        Check((string?)Prop(status, "Text") == "磁盘已更新 · 已载入最新版本", "状态栏说明已载入磁盘版本");

        // 3) 有未保存改动：不覆盖编辑器，只标「磁盘已更新」
        PropSet(body, "Text", shown + "\n本地草稿一行\n");
        Flush(win);
        AppendRow("| 09:20 | 丙 |");
        string edited = Normalize((string)Prop(body, "Text")!);
        Check(edited.Contains("本地草稿一行"), "有未保存改动：编辑器内容原样保留");
        Check(!edited.Contains("| 09:20 | 丙 |"), "外部追加的行没有盖进编辑器");
        Check(File.ReadAllText(path).Contains("| 09:20 | 丙 |", StringComparison.Ordinal),
            "外部追加的行确实还在磁盘上");
        Check(Prop(badge, "Text") as string == "磁盘已更新", "角标标出「磁盘已更新」");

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
        Check(Prop(badge, "Text") as string == "已保存", "保存后角标回到「已保存」");

        // 4) 外部删除：编辑区跟着清空，不留指向已删文件的「正在编辑」
        InvokeStatic(actionsType, "Delete", path, root);
        InvokeStatic(quickNoteType, "NotesChanged", path);
        Flush(win);
        Check(((string)Prop(body, "Text")!).Length == 0, "外部删除后编辑区清空",
            "文件还在 " + File.Exists(path) + " · 正文 = " + Normalize((string)Prop(body, "Text")!));
        Check((string?)Prop(status, "Text") == "这条速记已在外部删除", "状态栏说明已在外部删除",
            "状态栏 = " + Prop(status, "Text"));

        quickNoteType.GetField("_form", Any)!.SetValue(null, null);
    }

    private static bool _confirmClicked;
    private static DispatcherTimer? _confirmTimer;

    /// <summary>
    /// 排一个定时器：确认框一出现就点指定按钮（无人值守时模态框不能留在屏幕上）。
    /// 模态框有自己的消息循环，定时器照常跑。
    /// </summary>
    private static void ClickConfirmSoon(string button)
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
            var target = (System.Windows.Controls.Button)dialog.FindName(button);
            try { target.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            catch { dialog.Close(); }
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        _confirmTimer = timer;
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

    /// <summary>编辑器 / 文件两边的换行可能不同（AvalonEdit 与 File.WriteAllText 各自归一），比较前统一。</summary>
    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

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
}
