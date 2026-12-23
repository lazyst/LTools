using System.Windows.Input;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 速记正文的 Markdown 书写辅助：行为都在 <see cref="Controls.MarkdownEditing"/>，这里只接到正文编辑器。
/// </summary>
public partial class QuickNoteWindow
{
    private void BodyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.V)
        {
            if (PasteImageFromClipboard()) e.Handled = true;
            return;
        }

        if (MarkdownEditing.HandleKey(BodyBox, e)) e.Handled = true;
        else if (MarkdownEditing.HandleBackspace(BodyBox, e)) e.Handled = true;
    }

    private bool ContinueListOrQuote() => MarkdownEditing.ContinueListOrQuote(BodyBox);

    private void IndentLines(bool outdent) => MarkdownEditing.IndentLines(BodyBox, outdent);

    private void Wrap(string marker) => MarkdownEditing.Wrap(BodyBox, marker);

    private void InsertLink() => MarkdownEditing.InsertLink(BodyBox);

    private void ToggleLinePrefix(string prefix) => MarkdownEditing.ToggleLinePrefix(BodyBox, prefix);

    private void InsertTable() => MarkdownEditing.InsertTable(BodyBox);

    /// <summary>工具栏与文本编辑器共用同一份按钮表（见 <see cref="Controls.MarkdownToolbar"/>）。</summary>
    private void BuildMarkdownToolbar()
        => LTools.Views.Controls.MarkdownToolbar.Build(MarkdownToolbar,
            key => LTools.Views.Controls.MarkdownToolbar.Command(BodyBox, key));
}
