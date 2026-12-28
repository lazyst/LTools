using System;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 值字段的多行形态：单行仍是主题的 <see cref="TextBox"/>，多行换成
/// <see cref="SyntaxEditor"/>（高亮 / 格式化 / 文本编辑器），其余三态与来源逻辑不变。
/// </summary>
public partial class ValueField
{
    private SyntaxEditor? _editor;
    private CodeLanguage _language = CodeLanguage.text;
    private bool _multiline;

    /// <summary>多行字面量（命令 / 正文 / 按键列表）。</summary>
    public bool Multiline
    {
        get => _multiline;
        set
        {
            if (_multiline == value) return;
            _multiline = value;

            if (value)
            {
                EnsureEditor();
            }
            else if (_editor != null)
            {
                Box.Text = _editor.Text;
                EditorHost.Content = null;
                _editor = null;
            }

            Box.AcceptsReturn = value;
            Box.TextWrapping = value ? TextWrapping.Wrap : TextWrapping.NoWrap;
            Box.MinHeight = value ? 76 : 30;
            Box.MaxHeight = value ? LongTextInput.MaxHeight : double.PositiveInfinity;
            Box.VerticalContentAlignment = value ? VerticalAlignment.Top : VerticalAlignment.Center;
            Box.VerticalScrollBarVisibility =
                value ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            UpdatePanels();
        }
    }

    /// <summary>多行文本的语法（高亮 / 格式化 / 文本编辑器）。</summary>
    public CodeLanguage SyntaxLanguage
    {
        get => _language;
        set
        {
            _language = value;
            if (_editor != null)
            {
                _editor.SyntaxLanguage = value;
                _editor.EditorTitle = "编辑 " + CodeLanguages.NameOf(value);
            }
        }
    }

    /// <summary>当前文本：多行走 AvalonEdit，单行走 TextBox。</summary>
    private string CurrentText => _multiline && _editor != null ? _editor.Text : (Box.Text ?? "");

    private void SetCurrentText(string text)
    {
        text ??= "";
        if (_multiline && _editor != null) _editor.Text = text;
        else Box.Text = text;
    }

    private int TextCaret =>
        _multiline && _editor != null ? _editor.CaretIndex : Box.CaretIndex;

    private int TextSelectionStart =>
        _multiline && _editor != null ? _editor.SelectionStart : Box.SelectionStart;

    private int TextSelectionLength =>
        _multiline && _editor != null ? _editor.SelectionLength : Box.SelectionLength;

    private bool TextHasFocus =>
        _multiline && _editor != null ? _editor.EditorHasFocus : Box.IsKeyboardFocusWithin;

    /// <summary>换文本并把光标放好（插入变量 / 选择器回填）。</summary>
    private void SetCurrentText(string text, int caret)
    {
        if (_multiline && _editor != null)
        {
            _editor.SetText(text ?? "", caret);
            return;
        }

        Box.Text = text ?? "";
        Box.CaretIndex = Math.Clamp(caret, 0, Box.Text.Length);
    }

    private void EnsureEditor()
    {
        if (_editor != null) return;

        _editor = new SyntaxEditor
        {
            SyntaxLanguage = _language,
            MinHeight = 76,
            MaxHeight = LongTextInput.MaxHeight,
            WordWrap = true,
            EditorTitle = "编辑 " + CodeLanguages.NameOf(_language),
        };
        _editor.TextChanged += (_, _) => EditorTextChanged();
        _editor.Text = Box.Text ?? "";
        EditorHost.Content = _editor;
    }
}
