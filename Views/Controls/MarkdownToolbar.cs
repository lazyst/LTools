using System.Windows;
using System.Windows.Controls;

namespace LTools.Views.Controls;

/// <summary>
/// Markdown 工具栏的按钮表：速记与文本编辑器共用同一份（按钮文案、提示、顺序、焦点策略）。
/// 宿主只留一个空 <see cref="StackPanel"/>，在构造函数里调 <see cref="Build"/>。
/// </summary>
internal static class MarkdownToolbar
{
    private static readonly (string Key, string Content, string Tip, FontWeight Weight, FontStyle Style)[] Items =
    {
        ("bold", "B", "加粗（Ctrl+B）", FontWeights.Bold, FontStyles.Normal),
        ("italic", "I", "斜体（Ctrl+I）", FontWeights.Normal, FontStyles.Italic),
        ("code", "</>", "行内代码（Ctrl+E）", FontWeights.Normal, FontStyles.Normal),
        ("h1", "H1", "一级标题", FontWeights.Normal, FontStyles.Normal),
        ("h2", "H2", "二级标题", FontWeights.Normal, FontStyles.Normal),
        ("bullet", "•", "无序列表", FontWeights.Normal, FontStyles.Normal),
        ("ordered", "1.", "有序列表", FontWeights.Normal, FontStyles.Normal),
        ("task", "☐", "待办", FontWeights.Normal, FontStyles.Normal),
        ("quote", "❝", "引用", FontWeights.Normal, FontStyles.Normal),
        ("link", "链接", "链接（Ctrl+K）", FontWeights.Normal, FontStyles.Normal),
        ("table", "表格", "插入表格", FontWeights.Normal, FontStyles.Normal),
    };

    /// <summary>重建工具栏；<paramref name="command"/> 收到的是上面的 Key（bold / italic / …）。</summary>
    public static void Build(StackPanel host, Action<string> command)
    {
        host.Children.Clear();
        var style = host.TryFindResource("BtnGhost") as Style;
        double fontSize = host.TryFindResource("FontSizeHint") is double size ? size : 11;

        foreach (var item in Items)
        {
            var button = new Button
            {
                Content = item.Content,
                ToolTip = item.Tip,
                Focusable = false,
                Padding = new Thickness(6, 1, 6, 1),
                MinHeight = 0,
                Margin = new Thickness(0, 0, 2, 0),
                FontSize = fontSize,
                FontWeight = item.Weight,
                FontStyle = item.Style,
                Style = style,
            };
            button.Click += (_, _) => command(item.Key);
            host.Children.Add(button);
        }
    }

    public static void Command(ICSharpCode.AvalonEdit.TextEditor editor, string key)
    {
        switch (key)
        {
            case "bold": MarkdownEditing.Wrap(editor, "**"); break;
            case "italic": MarkdownEditing.Wrap(editor, "*"); break;
            case "code": MarkdownEditing.Wrap(editor, "`"); break;
            case "h1": MarkdownEditing.ToggleLinePrefix(editor, "# "); break;
            case "h2": MarkdownEditing.ToggleLinePrefix(editor, "## "); break;
            case "bullet": MarkdownEditing.ToggleLinePrefix(editor, "- "); break;
            case "ordered": MarkdownEditing.ToggleLinePrefix(editor, "1. "); break;
            case "task": MarkdownEditing.ToggleLinePrefix(editor, "- [ ] "); break;
            case "quote": MarkdownEditing.ToggleLinePrefix(editor, "> "); break;
            case "link": MarkdownEditing.InsertLink(editor); break;
            case "table": MarkdownEditing.InsertTable(editor); break;
        }
    }
}
