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
/// 输入框下方那一行状态说明：该填什么 / 来自变量 X（类型 · 第 2 步写）/
/// 「这里写的是文本，不是变量」。
/// </summary>
public partial class ValueField
{
    private void UpdateStatus()
    {
        // 颜色也在这里定：必填红字 / 「写成文本了」红字都要能回到主题的提示色。
        StatusText.ClearValue(TextBlock.ForegroundProperty);
        UpdateSpecialChip();

        string description = _spec?.Description?.Trim() ?? "";
        bool descriptionInStatus = false;

        if (_missing)
        {
            StatusText.Text = "必填：这一项还没填";
            StatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        // 刚拾取过：先报匹配数（匹配大于 1 是提醒，不是错误）。
        else if (_browserPickNote.Length > 0)
        {
            StatusText.Text = _browserPickNote;
            StatusText.Foreground = (Brush)FindResource(_browserPickWarn ? "WarningBrush" : "SuccessBrush");
        }
        else
        {
            string hint = _spec == null ? "" : InputHint.Of(_spec);
            StatusText.ToolTip = hint.Length > 0 ? hint : null;

            if (_boundVariable != null)
            {
                var info = VariableInfos().FirstOrDefault(v =>
                    string.Equals(v.Name, _boundVariable, StringComparison.OrdinalIgnoreCase));
                string type = info == null ? "" : "（" + ValueKindText.Of(info.Kind) + "）";
                string from = string.IsNullOrWhiteSpace(info?.Origin) ? "" : " · " + info!.Origin;
                StatusText.Text = $"来自变量 {_boundVariable}{type}{from}";
            }
            else
            {
                // 文本里正好写了某个变量名（没加 ${}）：运行时会被当成字面量，「如果」就永远成立。
                // 变量名输入框（flow.set 的变量名）里本来就该是裸名字，跳过。
                string literal = StoredText.Trim();
                if (!VariableNameMode && literal.Length > 0
                    && !literal.Contains("${", StringComparison.Ordinal)
                    && VariableInfos().Any(v =>
                        string.Equals(v.Name, literal, StringComparison.OrdinalIgnoreCase)))
                {
                    StatusText.Text = $"这里写的是文本「{literal}」；要取值请写成 ${{{literal}}}";
                    StatusText.Foreground = (Brush)FindResource("DangerBrush");
                }
                else if (ShowChoiceLabel && literal.Length > 0
                         && !literal.Contains("${", StringComparison.Ordinal))
                {
                    // 名称已经显示在输入框里：状态行给 Id 与来源；找不到时明确说找不到。
                    StepChoice? match = FindChoice(literal);
                    if (match != null)
                    {
                        string group = string.IsNullOrWhiteSpace(match.Group) ? "" : " · " + match.Group;
                        StatusText.Text = "Id：" + literal + group;
                    }
                    else
                    {
                        StatusText.Text = $"找不到{ChoiceNoun}「{literal}」";
                        StatusText.Foreground = (Brush)FindResource("DangerBrush");
                    }
                }
                else
                {
                    string selected = ChoiceLabelOf(literal);
                    StatusText.Text = selected.Length == 0
                        ? hint
                        : hint.Length == 0 ? selected : selected + " · " + hint;
                    descriptionInStatus = description.Length > 0 && string.Equals(hint, description, StringComparison.Ordinal);
                }
            }
        }

        // 说明始终显示在输入框下方：状态行被别的提示占用时另起一行，不挤掉绑定 / 必填提示。
        string note = description.Length > 0 && !descriptionInStatus ? description : "";
        DescText.Text = note;
        DescText.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 当前值正好等于参数声明的某个特殊值（0 / -1 / 留空）时，在状态行前面标出它的含义。
    /// 必填还空着 / 绑定了变量时不标：那两种状态说的是别的事，别互相打架。
    /// </summary>
    private void UpdateSpecialChip()
    {
        SpecialValue? special = null;
        if (!_missing && _boundVariable == null && _spec?.SpecialValues is { Count: > 0 } values)
            special = values.FirstOrDefault(v =>
                string.Equals(v.Value, StoredText, StringComparison.Ordinal));

        if (special == null)
        {
            SpecialChip.Visibility = Visibility.Collapsed;
            SpecialChip.ToolTip = null;
            return;
        }

        SpecialChipText.Text = special.Label;
        SpecialChip.ToolTip = string.IsNullOrWhiteSpace(special.Description) ? null : special.Description;
        SpecialChip.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 当前值正好是某个候选项（子动作存的是 Id）：状态行补一句「已选 …」，
    /// 输入框里仍然是真实存进步骤的值，不玩「显示名 ≠ 存的值」。
    /// </summary>
    private string ChoiceLabelOf(string literal)
    {
        StepChoice? match = FindChoice(literal);
        return match == null ? "" : "已选「" + match.Label + "」";
    }

    /// <summary>按原始值找候选项（按键 / 子动作库）；候选源取不到时按没匹配处理。</summary>
    private StepChoice? FindChoice(string literal)
    {
        if (literal.Length == 0 || ChoiceSource == null || !Pickers.HasFlag(PickerKind.choices))
            return null;

        try
        {
            return ChoiceSource().FirstOrDefault(c =>
                string.Equals(c.Value, literal, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<VariableInfo> VariableInfos()
    {
        try
        {
            if (VariableInfoSource != null) return VariableInfoSource();
            return (VariableNameSource?.Invoke() ?? Enumerable.Empty<string>())
                .Select(n => (n ?? "").Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.CurrentCulture)
                .Select(n => new VariableInfo(n, ValueKind.text, ""))
                .ToList();
        }
        catch
        {
            return Array.Empty<VariableInfo>();
        }
    }

    private static IReadOnlyList<string> NoteCategories()
    {
        try
        {
            return Directory.Exists(AppPaths.NotesDir)
                ? Directory.GetDirectories(AppPaths.NotesDir)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n!)
                    .OrderBy(n => n, StringComparer.CurrentCulture)
                    .ToList()
                : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

}
