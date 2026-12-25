using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 文本编辑器的编辑增强：工具栏、通用编辑辅助（配对 / 缩进 / Enter / 行操作）、Markdown 书写辅助、
/// 跳行、缩放、纯文本粘贴。通用部分与速记共用 <see cref="EditorEditing"/>，
/// Markdown 专用部分与速记共用 <see cref="MarkdownEditing"/> / <see cref="MarkdownToolbar"/>。
/// </summary>
public partial class TextViewWindow
{
    private double _fontSize = TextWindowFont.Default;

    private void InitializeMarkdownEditing()
    {
        LTools.Views.Controls.MarkdownToolbar.Build(MarkdownToolbar,
            key => LTools.Views.Controls.MarkdownToolbar.Command(Body.Editor, key));

        TextWindowFont.Changed += OnSharedFontChanged;
        ApplyFontSize(TextWindowFont.Read(), persist: false);

        Body.Editor.PreviewKeyDown += OnEditorPreviewKeyDown;
        Body.Editor.TextArea.TextEntering += OnEditorTextEntering;
        Body.Editor.PreviewMouseWheel += OnEditorPreviewMouseWheel;
        MarkdownView.PreviewMouseWheel += OnPreviewMouseWheel;

        UpdateMarkdownVisibility();
    }

    /// <summary>
    /// 工具栏只在「可编辑 + Markdown + 源码视图」出现；配对开关对所有可编辑格式显示（含纯文本 / 代码）。
    /// </summary>
    private void UpdateMarkdownVisibility()
    {
        bool source = PreviewCheck.IsChecked != true;
        MarkdownToolbar.Visibility = _editable && IsMarkdown && source
            ? Visibility.Visible
            : Visibility.Collapsed;
        AutoPairCheck.Visibility = _editable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEditorPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_editable) return;
        if (e.Key == Key.ImeProcessed) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (ctrl && shift && e.Key == Key.V)
        {
            PastePlainText();
            e.Handled = true;
            return;
        }

        // 通用编辑辅助（配对退格 / Enter 缩进 / Tab / 行操作）对所有可编辑格式生效
        if (EditorEditing.HandleKey(
                Body.Editor, e, pairEnabled: AutoPairCheck.IsChecked == true, markdown: IsMarkdown))
        {
            e.Handled = true;
            return;
        }

        // Markdown 专用快捷键（Ctrl+B/I/E/K）只在 Markdown 格式接管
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
        if (!_editable) return;
        EditorEditing.HandleTextEntering(Body.Editor, e, AutoPairCheck.IsChecked == true);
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

    private void ZoomBy(int steps) =>
        ApplyFontSize(TextWindowFont.Step(_fontSize, steps), persist: true);

    private void ResetZoom() => ApplyFontSize(TextWindowFont.Default, persist: true);

    /// <summary>打开 / 复用窗口时按 <c>ui.json</c> 里记住的字号重新应用（不写盘）。</summary>
    internal void ApplySavedFontSize() => ApplyFontSize(TextWindowFont.Read(), persist: false);

    private void OnSharedFontChanged(double size) => ApplyFontSize(size, persist: false);

    /// <summary>源码与 Markdown 预览共用同一个字号；只有正文缩放，窗口其它 UI 不动。</summary>
    private void ApplyFontSize(double size, bool persist)
    {
        double normalized = TextWindowFont.Normalize(size);
        bool changed = Math.Abs(normalized - _fontSize) > 0.01;
        _fontSize = normalized;
        Body.EditorFontSize = normalized;
        MarkdownView.FontSize = normalized;
        if (changed && IsMarkdown) RenderMarkdown();
        if (!persist) return;

        TextWindowFont.Save(normalized);
        TextWindowFont.Publish(normalized);
    }

    /// <summary>跳到源码的指定行（Ctrl+G 跳行）；会先切回源码。</summary>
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
