using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using Microsoft.Win32;

namespace LTools.Views;

/// <summary>
/// 值的两态（字面量 / 变量引用）与输入框事件：加载、面板刷新、清空、插入变量。
/// </summary>
public partial class ValueField
{
    // ============ 值的两态 ============

    private void Load(StepArg? value)
    {
        _loading = true;
        try
        {
            value ??= StepArg.FromText("");
            _boundVariable = null;
            _listLiteral = null;

            switch (value.Kind)
            {
                case StepArgKind.variable:
                    _boundVariable = value.VariablePath;
                    SetCurrentText(VariableNameMode
                        ? value.VariablePath
                        : "${" + value.VariablePath + "}");
                    break;

                default:
                    _listLiteral = value.Literal.Kind == ValueKind.list ? value.Literal : null;
                    SetCurrentText(_listLiteral != null
                        ? ListText.Display(_listLiteral)
                        : value.Literal.AsText());
                    break;
            }

            UpdatePanels();
        }
        finally { _loading = false; }
    }

    private void UpdatePanels()
    {
        bool image = _spec?.Editor == InputEditor.image;
        bool rich = _multiline && _editor != null;

        // 输入框永远可见：字面量 / 变量都在这一个框里表达，图片缩略图只是下面多一行。
        Box.Visibility = rich ? Visibility.Collapsed : Visibility.Visible;
        Box.IsReadOnly = false;
        Box.Cursor = Cursors.IBeam;

        EditorHost.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
        if (rich)
        {
            _editor!.IsReadOnly = false;
            _editor.Cursor = Cursors.IBeam;
        }

        ThumbPanel.Visibility = image ? Visibility.Visible : Visibility.Collapsed;

        if (image) UpdateImage();

        UpdateStatus();
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e) => EditorTextChanged();

    private void EditorTextChanged()
    {
        if (_loading) return;

        ClearBrowserPickNote();

        // 手动改过文本就不再是「整串一个变量」：${a}${b} 这种模板仍按文本存。
        if (_boundVariable != null && CurrentText.Trim() != "${" + _boundVariable + "}")
            _boundVariable = null;

        if (_missing) MarkMissing(false);
        UpdatePanels();
        Changed?.Invoke();
    }

    /// <summary>
    /// 标出「必填但还空着」：状态行换成红字。用状态行而不是红框——输入框的边框
    /// 归主题样式（悬停 / 焦点各有自己的颜色），就地改会盖掉那套视觉。
    /// </summary>
    public void MarkMissing(bool on)
    {
        if (_missing == on) return;
        _missing = on;
        UpdateStatus();
    }

    // ============ 插入 / 选择 ============

    private void InsertVariable(string name)
    {
        if (VariableNameMode)
        {
            SetCurrentText(name, name.Length);
            FocusEditor();
            Changed?.Invoke();
            return;
        }

        string token = "${" + name + "}";
        string text = CurrentText;
        int start;
        int length;

        if (TextSelectionLength > 0)
        {
            start = Math.Clamp(TextSelectionStart, 0, text.Length);
            length = Math.Clamp(TextSelectionLength, 0, text.Length - start);
        }
        else if (string.Equals(text.Trim(), name, StringComparison.OrdinalIgnoreCase))
        {
            // 整段就是个变量名（常见的「写成文本」错误）：直接换掉。
            start = 0;
            length = text.Length;
        }
        else if (TextHasFocus)
        {
            start = Math.Clamp(TextCaret, 0, text.Length);
            length = 0;
        }
        else
        {
            start = text.Length;
            length = 0;
        }

        SetCurrentText(text.Remove(start, length).Insert(start, token), start + token.Length);

        // 整串正好是一个变量 → 存成引用，保留 list / object / number 类型。
        _boundVariable = string.Equals(CurrentText.Trim(), token, StringComparison.Ordinal) ? name : null;
        if (_multiline && _editor != null) _editor.IsReadOnly = false;
        else Box.IsReadOnly = false;
        UpdatePanels();
        FocusEditor();
        Changed?.Invoke();
    }

    private void SetLiteral(string text)
    {
        LiteralText = text;
        Changed?.Invoke();
    }

    private void ClearValue()
    {
        _boundVariable = null;
        _listLiteral = null;
        SetCurrentText("");
        UpdatePanels();
        Changed?.Invoke();
    }
}
