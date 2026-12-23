using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 文本编辑器的 Markdown 编辑增强：工具栏、书写辅助、自动配对、行操作、跳行、缩放、纯文本粘贴。
/// 行为与速记共用 <see cref="MarkdownEditing"/> / <see cref="MarkdownToolbar"/>。
/// </summary>
public partial class TextViewWindow
{
    private double _editorFontSize;
    private double _previewFontSize;

    private void InitializeMarkdownEditing()
    {
        LTools.Views.Controls.MarkdownToolbar.Build(MarkdownToolbar,
            key => LTools.Views.Controls.MarkdownToolbar.Command(Body.Editor, key));

        _editorFontSize = Body.Editor.FontSize;
        _previewFontSize = MarkdownView.FontSize;

        Body.Editor.PreviewKeyDown += OnEditorPreviewKeyDown;
        Body.Editor.TextArea.TextEntering += OnEditorTextEntering;
        Body.Editor.PreviewMouseWheel += OnEditorPreviewMouseWheel;
        MarkdownView.PreviewMouseWheel += OnPreviewMouseWheel;

        UpdateMarkdownVisibility();
    }

    /// <summary>工具栏只在「可编辑 + Markdown + 源码视图」出现；配对开关只对 Markdown 有意义。</summary>
    private void UpdateMarkdownVisibility()
    {
        bool markdownEditable = _editable && IsMarkdown;
        bool source = PreviewCheck.IsChecked != true;
        MarkdownToolbar.Visibility = markdownEditable && source
            ? Visibility.Visible
            : Visibility.Collapsed;
        AutoPairCheck.Visibility = markdownEditable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEditorPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_editable) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (IsMarkdown && MarkdownEditing.HandleBackspace(Body.Editor, e))
        {
            e.Handled = true;
            return;
        }

        if (ctrl && shift && e.Key == Key.V)
        {
            PastePlainText();
            e.Handled = true;
            return;
        }

        // 行操作不分语言：代码窗口同样好用
        if (ctrl && !shift && !alt && e.Key == Key.D)
        {
            MarkdownEditing.DuplicateLine(Body.Editor);
            e.Handled = true;
            return;
        }
        if (alt && !ctrl && !shift && e.Key is Key.Up or Key.Down)
        {
            MarkdownEditing.MoveLine(Body.Editor, e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
            return;
        }

        if (IsMarkdown && MarkdownEditing.HandleKey(Body.Editor, e))
        {
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key is Key.OemPlus or Key.Add)
        {
            ZoomBy(1);
            e.Handled = true;
        }
        else if (ctrl && e.Key is Key.OemMinus or Key.Subtract)
        {
            ZoomBy(-1);
            e.Handled = true;
        }
        else if (ctrl && e.Key is Key.D0 or Key.NumPad0)
        {
            ResetZoom();
            e.Handled = true;
        }
    }

    private void OnEditorTextEntering(object? sender, TextCompositionEventArgs e)
    {
        if (!_editable || !IsMarkdown || AutoPairCheck.IsChecked != true) return;
        MarkdownEditing.HandleTextEntering(Body.Editor, e);
    }

    private void OnEditorPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ZoomBy(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ZoomBy(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void ZoomBy(double delta)
    {
        _editorFontSize = Math.Clamp(_editorFontSize + delta, 9, 32);
        _previewFontSize = Math.Clamp(_previewFontSize + delta, 9, 32);
        Body.Editor.FontSize = _editorFontSize;
        MarkdownView.FontSize = _previewFontSize;
    }

    private void ResetZoom()
    {
        double editorBase = FindResource("FontSizeSecondary") is double editorSize ? editorSize : 13;
        double previewBase = FindResource("FontSizeBody") is double previewSize ? previewSize : 13;
        _editorFontSize = editorBase;
        _previewFontSize = previewBase;
        Body.Editor.FontSize = _editorFontSize;
        MarkdownView.FontSize = _previewFontSize;
    }

    /// <summary>跳到源码的指定行（从预览双击 / Ctrl+G 进来）；会先切回源码。</summary>
    private void JumpToLine(int line)
    {
        if (Body.Editor.Document is not { LineCount: > 0 } document) return;
        if (IsMarkdown && PreviewCheck.IsChecked == true)
        {
            PreviewCheck.IsChecked = false;
            ApplyView();
        }

        line = Math.Clamp(line, 1, document.LineCount);
        Body.Editor.CaretOffset = document.GetOffset(line, 1);
        Body.Editor.ScrollTo(line, 1);
        Body.Editor.Focus();
    }

    private void GoToLine()
    {
        var (ok, text) = InputDialog.Show(this, "跳转到行", "行号：",
            (Body.Editor.TextArea.Caret.Line).ToString());
        if (!ok || !int.TryParse(text.Trim(), out int line)) return;
        JumpToLine(line);
    }

    /// <summary>Ctrl+Shift+V：只把剪贴板里的纯文本插进来，不带外部富文本格式。</summary>
    private void PastePlainText()
    {
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(this, "粘贴为纯文本", ex.Message);
            return;
        }

        int start = Body.Editor.SelectionStart;
        int length = Body.Editor.SelectionLength;
        Body.Editor.Document.Replace(start, length, text);
        Body.Editor.CaretOffset = start + text.Length;
        Body.Editor.Focus();
    }
}
