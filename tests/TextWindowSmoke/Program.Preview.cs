using System;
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
        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        Pump(25);
        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        Pump(45);
        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        Pump(25);
        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        Pump(220);
    }
}
