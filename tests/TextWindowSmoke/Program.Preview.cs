using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using LTools.Core.Actions;
using LTools.Views;
using LTools.Views.Controls;

namespace TextWindowSmoke;

internal static partial class Program
{
    /// <summary>
    /// Markdown 预览双击：真实鼠标双击只触发 RichTextBox 原生选词，不切回源码、不改文本 / 脏标记；
    /// 失焦后选区仍可见；取消底栏「预览」回源码编辑，勾选再回预览。读写与只读窗口都覆盖。
    /// </summary>
    private static void PreviewDoubleClickSection()
    {
        const string markdown = "alpha beta";

        // —— 读写窗口：可编辑 Markdown，底栏「预览」勾选即预览 ——
        var window = new TextViewWindow("冒烟 · 预览双击（读写）", markdown, editable: true,
            monospace: false, wrap: true, activate: true, language: CodeLanguage.markdown);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 140;
        window.Top = 110;
        window.Width = 680;
        window.Height = 440;
        window.Show();
        Pump(250);
        BringToFront(window);

        var preview = (CheckBox)Field(window, "PreviewCheck");
        var view = (RichTextBox)Field(window, "MarkdownView");
        var body = (SyntaxEditor)Field(window, "Body");
        var editor = Editor(window);
        var reset = (Button)Field(window, "ResetBtn");
        var ok = (Button)Field(window, "OkBtn");

        preview.IsChecked = true;
        Pump(250);
        view.Focus();
        Pump(120);
        Check("读写 Markdown：勾选预览后预览可见、源码隐藏",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed);
        Check("预览状态下源码不可聚焦编辑", body.Visibility == Visibility.Collapsed && !body.EditorHasFocus);
        Check("预览只读且保留失焦选区高亮属性",
            view.IsReadOnly && view.IsInactiveSelectionHighlightEnabled && view.SelectionOpacity < 1.0,
            $"readonly={view.IsReadOnly} · inactiveHighlight={view.IsInactiveSelectionHighlightEnabled}"
            + $" · opacity={view.SelectionOpacity}");

        string textBefore = editor.Text;
        bool pointOk = TryGetPreviewTextPoint(view, out Point textPoint);
        Check("能定位到预览文字的真实屏幕坐标", pointOk, pointOk ? textPoint.ToString() : PreviewPointDiagnostic(view));
        if (pointOk) DoubleClickAt(textPoint);

        string selected = view.Selection.Text;
        Check("真实双击预览文字后选中了文本", selected.Trim().Length > 0, $"选中「{selected}」");
        Check("双击预览不切回源码、不取消「预览」勾选",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed,
            $"preview={preview.IsChecked} · view={view.Visibility} · body={body.Visibility}");
        Check("双击预览不改文档内容、不标脏",
            editor.Text == textBefore && !window.Changed && !reset.IsEnabled,
            $"text={editor.Text} · changed={window.Changed} · reset={reset.IsEnabled}");
        SaveShot(window, "markdown-preview-doubleclick.png");

        // 焦点离开预览：选区仍在、仍只读，失焦选区高亮属性保持
        ok.Focus();
        Pump(120);
        Check("焦点离开预览后选区仍保留",
            !view.IsKeyboardFocusWithin && view.Selection.Text == selected && view.Selection.Text.Trim().Length > 0,
            $"focus={view.IsKeyboardFocusWithin} · 选中「{view.Selection.Text}」");
        Check("焦点离开后预览仍只读且保留失焦选区高亮",
            view.IsReadOnly && view.IsInactiveSelectionHighlightEnabled);
        SaveShot(window, "markdown-preview-doubleclick-inactive.png");

        // 再抛一次双击路由事件：没有旧处理器改变视图 / 内容
        string textBeforeRoute = editor.Text;
        var doubleClickArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Control.MouseDoubleClickEvent,
        };
        view.RaiseEvent(doubleClickArgs);
        Pump(80);
        Check("路由双击事件不会切回源码或改文本",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed && editor.Text == textBeforeRoute);

        // 取消「预览」回源码可编辑；再勾选回只读预览
        preview.IsChecked = false;
        Pump(160);
        Check("取消勾选预览回到源码且可编辑",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed && !body.IsReadOnly && !editor.IsReadOnly);
        body.FocusEditor();
        Pump(120);
        Check("取消预览后源码可重新获得焦点", body.EditorHasFocus);
        int beforeLength = editor.Text.Length;
        editor.TextArea.PerformTextInput("!");
        Pump(80);
        Check("取消预览后源码可输入",
            editor.Text.Length == beforeLength + 1 && window.Changed,
            $"len {beforeLength} → {editor.Text.Length} · changed={window.Changed}");

        preview.IsChecked = true;
        Pump(200);
        Check("重新勾选预览回到只读预览",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed && view.IsReadOnly);

        window.Close();
        Pump(140);

        // —— 只读窗口：默认预览，双击同样只选词 ——
        var readOnly = new TextViewWindow("冒烟 · 预览双击（只读）", markdown, editable: false,
            monospace: false, wrap: true, activate: true, language: CodeLanguage.markdown);
        readOnly.WindowStartupLocation = WindowStartupLocation.Manual;
        readOnly.Left = 180;
        readOnly.Top = 140;
        readOnly.Width = 680;
        readOnly.Height = 440;
        readOnly.Show();
        Pump(250);
        BringToFront(readOnly);

        var roPreview = (CheckBox)Field(readOnly, "PreviewCheck");
        var roView = (RichTextBox)Field(readOnly, "MarkdownView");
        var roBody = (SyntaxEditor)Field(readOnly, "Body");
        var roClose = (Button)Field(readOnly, "CloseBtn");

        Check("只读 Markdown：默认停在只读预览",
            roPreview.IsChecked == true && roView.Visibility == Visibility.Visible
            && roBody.Visibility == Visibility.Collapsed && roBody.IsReadOnly);

        roView.Focus();
        Pump(120);
        bool roPointOk = TryGetPreviewTextPoint(roView, out Point roPoint);
        Check("只读窗口能定位到预览文字坐标", roPointOk, roPointOk ? roPoint.ToString() : PreviewPointDiagnostic(roView));
        if (roPointOk) DoubleClickAt(roPoint);

        string roSelected = roView.Selection.Text;
        Check("只读窗口双击预览选中文本且不切回源码",
            roSelected.Trim().Length > 0 && roPreview.IsChecked == true
            && roView.Visibility == Visibility.Visible && roBody.Visibility == Visibility.Collapsed,
            $"选中「{roSelected}」 · preview={roPreview.IsChecked} · body={roBody.Visibility}");
        Check("只读窗口双击不改文本、不标脏",
            readOnly.Text == markdown && !readOnly.Changed && roBody.IsReadOnly,
            $"text={readOnly.Text} · changed={readOnly.Changed} · bodyReadOnly={roBody.IsReadOnly}");

        roClose.Focus();
        Pump(100);
        Check("只读窗口失焦后选区仍在且保持只读高亮",
            !roView.IsKeyboardFocusWithin && roView.Selection.Text == roSelected
            && roView.Selection.Text.Trim().Length > 0 && roView.IsReadOnly
            && roView.IsInactiveSelectionHighlightEnabled);

        readOnly.Close();
        Pump(120);
    }

    /// <summary>
    /// Ctrl+P 切换 Markdown 预览：读写 / 只读 Markdown 都能开 / 关；源码、底栏复选框、查找框焦点都生效；
    /// 非 Markdown（代码 / 纯文本）不处理、不吞键；Ctrl+F 既有快捷键不受影响；IME 组字键不触发。
    /// </summary>
    private static void PreviewCtrlPSection()
    {
        const byte Ctrl = 0x11;
        const byte P = 0x50;
        const byte F = 0x46;

        var window = new TextViewWindow("冒烟 · Ctrl+P 预览（读写）", "alpha beta", editable: true,
            monospace: false, wrap: true, activate: true, language: CodeLanguage.markdown);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 140;
        window.Top = 110;
        window.Width = 680;
        window.Height = 440;
        window.Show();
        Pump(250);
        BringToFront(window);

        var preview = (CheckBox)Field(window, "PreviewCheck");
        var view = (RichTextBox)Field(window, "MarkdownView");
        var body = (SyntaxEditor)Field(window, "Body");
        var editor = Editor(window);
        var findBar = (Border)Field(window, "FindBar");
        var findBox = (TextBox)Field(window, "FindBox");

        Check("Ctrl+P 用例：读写 Markdown 默认源码",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed);
        Check("预览开关提示注明 Ctrl+P", (preview.ToolTip as string)?.Contains("Ctrl+P") == true,
            preview.ToolTip as string);

        // 1) 焦点在源码编辑器：Ctrl+P 打开只读预览，再按回源码可编辑
        body.FocusEditor();
        Pump(100);
        Check("Ctrl+P 前焦点在源码编辑器", body.EditorHasFocus);
        PressCtrlKey(Ctrl, P);
        Check("源码焦点 Ctrl+P 打开只读预览",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed,
            $"preview={preview.IsChecked} · view={view.Visibility} · body={body.Visibility}");
        PressCtrlKey(Ctrl, P);
        Check("源码焦点再按 Ctrl+P 回源码可编辑",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed && !body.IsReadOnly && !editor.IsReadOnly,
            $"preview={preview.IsChecked} · body={body.Visibility} · readonly={body.IsReadOnly}");

        // 2) 焦点在预览里：Ctrl+P 同样切回源码
        body.FocusEditor();
        Pump(80);
        PressCtrlKey(Ctrl, P);
        Check("预览状态重新打开", preview.IsChecked == true && view.Visibility == Visibility.Visible);
        view.Focus();
        Pump(80);
        Check("焦点在只读预览里", view.IsKeyboardFocusWithin);
        PressCtrlKey(Ctrl, P);
        Check("焦点在预览时 Ctrl+P 切回源码",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed);

        // 3) 焦点在底栏「预览」复选框：Ctrl+P 也能切换
        preview.Focus();
        Pump(80);
        Check("焦点在预览复选框", preview.IsKeyboardFocusWithin);
        PressCtrlKey(Ctrl, P);
        Check("焦点在预览复选框时 Ctrl+P 打开预览",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed);
        PressCtrlKey(Ctrl, P);
        Check("焦点在预览复选框时 Ctrl+P 关闭预览",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed);

        // 4) 焦点在查找框：先验 Ctrl+F 仍打开查找条并聚焦，再 Ctrl+P 开 / 关预览
        body.FocusEditor();
        Pump(80);
        PressCtrlKey(Ctrl, F);
        Check("Ctrl+F 仍打开查找条并聚焦查找框",
            findBar.Visibility == Visibility.Visible && findBox.IsKeyboardFocusWithin,
            $"findBar={findBar.Visibility} · focus={findBox.IsKeyboardFocusWithin}");
        PressCtrlKey(Ctrl, P);
        Check("查找框焦点 Ctrl+P 打开预览",
            preview.IsChecked == true && view.Visibility == Visibility.Visible
            && body.Visibility == Visibility.Collapsed);
        PressCtrlKey(Ctrl, P);
        Check("查找框焦点再按 Ctrl+P 关预览",
            preview.IsChecked == false && body.Visibility == Visibility.Visible
            && view.Visibility == Visibility.Collapsed);
        Call(window, "CloseFind");
        Pump(80);

        // 5) IME 组字键不是比较键，不触发预览切换
        var imeArgs = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.ImeProcessed)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        typeof(TextViewWindow)
            .GetMethod("OnPreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!
            .Invoke(window, new object?[] { window, imeArgs });
        Check("IME 组字按键不切换预览、不吞键",
            !imeArgs.Handled && preview.IsChecked == false && body.Visibility == Visibility.Visible,
            $"handled={imeArgs.Handled} · preview={preview.IsChecked}");

        window.Close();
        Pump(140);

        // 6) 只读 Markdown：默认预览，Ctrl+P 源码 / 预览互切且源码保持只读
        var readOnly = new TextViewWindow("冒烟 · Ctrl+P 预览（只读）", "alpha beta", editable: false,
            monospace: false, wrap: true, activate: true, language: CodeLanguage.markdown);
        readOnly.WindowStartupLocation = WindowStartupLocation.Manual;
        readOnly.Left = 180;
        readOnly.Top = 140;
        readOnly.Width = 680;
        readOnly.Height = 440;
        readOnly.Show();
        Pump(250);
        BringToFront(readOnly);

        var roPreview = (CheckBox)Field(readOnly, "PreviewCheck");
        var roView = (RichTextBox)Field(readOnly, "MarkdownView");
        var roBody = (SyntaxEditor)Field(readOnly, "Body");

        Check("只读 Markdown 默认停在只读预览",
            roPreview.IsChecked == true && roView.Visibility == Visibility.Visible
            && roBody.Visibility == Visibility.Collapsed && roBody.IsReadOnly);
        roView.Focus();
        Pump(80);
        PressCtrlKey(Ctrl, P);
        Check("只读 Markdown Ctrl+P 切回只读源码",
            roPreview.IsChecked == false && roBody.Visibility == Visibility.Visible
            && roView.Visibility == Visibility.Collapsed && roBody.IsReadOnly,
            $"preview={roPreview.IsChecked} · body={roBody.Visibility} · readonly={roBody.IsReadOnly}");
        PressCtrlKey(Ctrl, P);
        Check("只读 Markdown 再按 Ctrl+P 回只读预览",
            roPreview.IsChecked == true && roView.Visibility == Visibility.Visible
            && roBody.Visibility == Visibility.Collapsed && roBody.IsReadOnly);

        readOnly.Close();
        Pump(140);

        // 7) 非 Markdown（代码 / 纯文本）：不处理 Ctrl+P、不吞键、不改变预览开关
        var code = new TextViewWindow("冒烟 · Ctrl+P 非 Markdown", "var x = 1;", editable: true,
            monospace: false, wrap: true, activate: true, language: CodeLanguage.csharp);
        code.WindowStartupLocation = WindowStartupLocation.Manual;
        code.Left = 200;
        code.Top = 160;
        code.Width = 680;
        code.Height = 440;
        code.Show();
        Pump(250);
        BringToFront(code);

        var codePreview = (CheckBox)Field(code, "PreviewCheck");
        var codeBody = (SyntaxEditor)Field(code, "Body");
        var codeView = (RichTextBox)Field(code, "MarkdownView");

        bool? beforeChecked = codePreview.IsChecked;
        codeBody.FocusEditor();
        Pump(80);
        Check("非 Markdown 预览开关隐藏且看源码",
            codePreview.Visibility == Visibility.Collapsed && codePreview.IsChecked != true
            && codeBody.Visibility == Visibility.Visible && codeBody.EditorHasFocus,
            $"visible={codePreview.Visibility} · checked={codePreview.IsChecked} · focus={codeBody.EditorHasFocus}");
        PressCtrlKey(Ctrl, P);
        Check("代码格式 Ctrl+P 不切预览、不改勾选",
            codePreview.IsChecked == beforeChecked && codePreview.Visibility == Visibility.Collapsed
            && codeBody.Visibility == Visibility.Visible && codeView.Visibility == Visibility.Collapsed,
            $"checked={codePreview.IsChecked} · body={codeBody.Visibility} · view={codeView.Visibility}");

        code.ApplyLanguage(CodeLanguage.text, fromUser: true);
        Pump(100);
        codeBody.FocusEditor();
        Pump(80);
        beforeChecked = codePreview.IsChecked;
        PressCtrlKey(Ctrl, P);
        Check("纯文本格式 Ctrl+P 不切预览、不改勾选",
            codePreview.IsChecked == beforeChecked && codePreview.Visibility == Visibility.Collapsed
            && codeBody.Visibility == Visibility.Visible && codeView.Visibility == Visibility.Collapsed,
            $"checked={codePreview.IsChecked} · body={codeBody.Visibility} · view={codeView.Visibility}");

        code.Close();
        Pump(120);
    }

    private static void PressCtrlKey(byte ctrl, byte key)
    {
        keybd_event(ctrl, 0, 0, UIntPtr.Zero);
        try
        {
            Pump(25);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            Pump(25);
            keybd_event(key, 0, KeyUp, UIntPtr.Zero);
        }
        finally
        {
            keybd_event(ctrl, 0, KeyUp, UIntPtr.Zero);
        }
        Pump(180);
    }

    private static string PreviewPointDiagnostic(RichTextBox view)
    {
        Block? first = view.Document?.Blocks.FirstBlock;
        string blockType = first?.GetType().Name ?? "<null>";
        int blocks = view.Document?.Blocks.Count ?? -1;
        string text = first is Paragraph p
            ? new TextRange(p.ContentStart, p.ContentEnd).Text
            : "<not paragraph>";
        var probe = view.GetPositionFromPoint(new Point(24, 24), true);
        string probeText = probe == null ? "<null>" : new TextRange(probe, probe.GetPositionAtOffset(1) ?? probe).Text;
        System.Windows.Rect docRect = view.Document?.ContentStart.GetCharacterRect(LogicalDirection.Forward) ?? default;
        return $"blocks={blocks} · first={blockType} · text={text} · size={view.ActualWidth:0.#}x{view.ActualHeight:0.#}"
               + $" · visible={view.IsVisible} · loaded={view.IsLoaded} · focus={view.IsKeyboardFocusWithin}"
               + $" · probe={probeText} · docRect={docRect}";
    }

    private static bool TryGetPreviewTextPoint(RichTextBox view, out Point screenPoint)
    {
        view.UpdateLayout();
        double left = view.Padding.Left + 2;
        double top = view.Padding.Top + 2;
        double maxX = Math.Min(view.ActualWidth - 2, left + 240);
        double maxY = Math.Min(view.ActualHeight - 2, top + 120);
        for (double y = top; y <= maxY; y += 4)
        {
            for (double x = left; x <= maxX; x += 4)
            {
                var local = new Point(x, y);
                TextPointer? pointer = view.GetPositionFromPoint(local, true);
                if (pointer == null) continue;
                TextPointer end = pointer.GetPositionAtOffset(1) ?? pointer;
                string ch = new TextRange(pointer, end).Text;
                if (ch.Length == 0 || char.IsWhiteSpace(ch[0]) || ch[0] is '\r' or '\n') continue;
                screenPoint = view.PointToScreen(local);
                return true;
            }
        }
        screenPoint = default;
        return false;
    }

    private static void DoubleClickAt(Point point)
    {
        MoveTo(point);
        Pump(30);
        mouse_event(MouseLeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(25);
        mouse_event(MouseLeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(45);
        mouse_event(MouseLeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(25);
        mouse_event(MouseLeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(220);
    }
}
