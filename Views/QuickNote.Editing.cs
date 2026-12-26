using System.Windows.Input;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 速记正文的编辑辅助：通用部分走 <see cref="Controls.EditorEditing"/>，Markdown 专用部分走
/// <see cref="Controls.MarkdownEditing"/>，这里只接到正文编辑器。
/// </summary>
public partial class QuickNoteWindow
{
    /// <summary>
    /// 速记是 Markdown 专用编辑器，保留历史两空格缩进；宽度只从
    /// <c>BodyBox.Options.IndentationSize</c> 取，规则里不写死。
    /// </summary>
    private void InitializeBodyEditing()
    {
        BodyBox.Options.IndentationSize = 2;
        BodyBox.Options.ConvertTabsToSpaces = true;
        // 取词会在本产品窗口里模拟 Ctrl+C：AvalonEdit 默认无选区时复制整行，读选区会误把整行当选中文本；
        // 关掉它，只复制真正的选区（没有选区就返回空）。
        BodyBox.Options.CutCopyWholeLine = false;
        BodyBox.TextArea.TextEntering += BodyBox_TextEntering;
    }

    private void BodyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.V)
        {
            if (PasteImageFromClipboard()) e.Handled = true;
            return;
        }

        if (EditorEditing.HandleKey(BodyBox, e, AutoPairCheck.IsChecked == true, markdown: true))
        {
            e.Handled = true;
            return;
        }

        if (MarkdownEditing.HandleKey(BodyBox, e)) e.Handled = true;
    }

    private void BodyBox_TextEntering(object? sender, TextCompositionEventArgs e)
    {
        if (_previewMode) return;
        EditorEditing.HandleTextEntering(BodyBox, e, AutoPairCheck.IsChecked == true);
    }

    private bool ContinueListOrQuote() => MarkdownEditing.ContinueListOrQuote(BodyBox);

    private void IndentLines(bool outdent) => EditorEditing.IndentLines(BodyBox, outdent);

    private void Wrap(string marker) => MarkdownEditing.Wrap(BodyBox, marker);

    private void InsertLink() => MarkdownEditing.InsertLink(BodyBox);

    private void ToggleLinePrefix(string prefix) => MarkdownEditing.ToggleLinePrefix(BodyBox, prefix);

    private void InsertTable() => MarkdownEditing.InsertTable(BodyBox);

    /// <summary>工具栏与文本编辑器共用同一份按钮表（见 <see cref="Controls.MarkdownToolbar"/>）。</summary>
    private void BuildMarkdownToolbar()
        => LTools.Views.Controls.MarkdownToolbar.Build(MarkdownToolbar,
            key => LTools.Views.Controls.MarkdownToolbar.Command(BodyBox, key));
}
