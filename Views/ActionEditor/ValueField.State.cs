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
            _displayChoice = false;
            _displayLiteral = "";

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

            RefreshChoiceDisplay();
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

        // 用户改了输入框（含框内清除 ×）：不再显示候选项名称，按当前文本走原值。
        _displayChoice = false;
        _displayLiteral = "";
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
        _displayChoice = false;
        _displayLiteral = "";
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
        _displayChoice = false;
        _displayLiteral = "";
        SetCurrentText("");
        UpdatePanels();
        Changed?.Invoke();
    }

    // ============ 候选项名称显示 ============

    /// <summary>输入框里现在代表存的值的原文（显示候选项名称时是记下的原始值）。</summary>
    private string StoredText => _displayChoice ? _displayLiteral : CurrentText;

    /// <summary>当前原文能对上候选项时，把输入框换成候选项名称显示（值仍按原文存）。</summary>
    private void RefreshChoiceDisplay()
    {
        if (!ShowChoiceLabel || _boundVariable != null || _multiline) return;
        string raw = CurrentText;
        if (raw.Trim().Length == 0 || raw.Contains("${", StringComparison.Ordinal)) return;

        StepChoice? match = FindChoice(raw.Trim());
        if (match == null) return;

        _displayChoice = true;
        _displayLiteral = raw;
        bool previous = _loading;
        _loading = true;
        try
        {
            Box.Text = match.Label;
            Box.CaretIndex = 0;
        }
        finally { _loading = previous; }
    }

    /// <summary>点进输入框准备改 / 粘贴时，切回真正存进步骤的原文。</summary>
    private void BeginChoiceEdit()
    {
        if (!_displayChoice) return;
        string raw = _displayLiteral;
        _displayChoice = false;
        _displayLiteral = "";
        bool previous = _loading;
        _loading = true;
        try { SetCurrentText(raw, raw.Length); }
        finally { _loading = previous; }
        UpdatePanels();
    }

    /// <summary>离开输入框：原文对上候选项时换回名称显示。</summary>
    private void EndChoiceEdit()
    {
        if (!ShowChoiceLabel) return;
        RefreshChoiceDisplay();
        UpdatePanels();
    }
}
