using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core.Link;

namespace LTools.Views;

/// <summary>
/// 声明式表单窗口（<c>ui.form</c>）：按字段清单生成输入控件，确定后把每个字段读成文本。
/// </summary>
/// <remarks>
/// 非模态（与 <see cref="InputDialog"/> 的宿主路径一致）：停止热键 / <c>ui.cancel</c> 能关掉它。
/// 校验只做「必填 / 数字 / 范围」；更复杂的规则交给动作。
/// </remarks>
internal sealed class FormDialog : Window
{
    private readonly List<Reader> _readers = new();
    private readonly TextBlock _error = new()
    {
        Foreground = Brushes.IndianRed,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed,
    };

    private sealed record Reader(UiFormField Field, Func<string> Read);

    public bool Ok { get; private set; }

    public bool IsClosed { get; private set; }

    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FormDialog(string title, IReadOnlyList<UiFormField> fields)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "填写" : title;
        Width = 440;
        MaxHeight = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        var root = new StackPanel { Margin = new Thickness(18) };
        string? group = null;
        foreach (UiFormField field in fields)
        {
            if (!string.IsNullOrWhiteSpace(field.Group)
                && !string.Equals(group, field.Group, StringComparison.Ordinal))
            {
                group = field.Group;
                root.Children.Add(new TextBlock
                {
                    Text = group,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, root.Children.Count == 0 ? 0 : 12, 0, 6),
                });
            }

            root.Children.Add(BuildField(field));
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };

        var cancel = new Button { Content = "取消", MinWidth = 88, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => { Ok = false; Close(); };
        var ok = new Button { Content = "确定", MinWidth = 88, IsDefault = true };
        ok.Click += (_, _) => Confirm();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        root.Children.Add(_error);
        root.Children.Add(buttons);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root,
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Ok = false;
            Close();
            e.Handled = true;
        };

        Loaded += (_, _) =>
        {
            if (root.Children.Count > 0)
            {
                var first = FindFirstInput(root);
                first?.Focus();
            }
        };

        Closed += (_, _) => IsClosed = true;
    }

    public static FormDialog ShowNonModal(string title, IReadOnlyList<UiFormField> fields)
    {
        var dialog = new FormDialog(title, fields);
        dialog.Show();
        WindowFront.Bring(dialog);
        dialog.Focus();
        return dialog;
    }

    private FrameworkElement BuildField(UiFormField field)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var label = new TextBlock { Text = field.Label, Margin = new Thickness(0, 0, 0, 3) };
        if (field.Required)
        {
            label.Inlines.Add(new System.Windows.Documents.Run(" *")
            {
                Foreground = Brushes.IndianRed,
            });
        }

        box.Children.Add(label);
        string type = (field.Type ?? "text").Trim().ToLowerInvariant();
        string initial = field.Default ?? "";

        if (type == "boolean")
        {
            var check = new CheckBox
            {
                Content = field.Help ?? "",
                IsChecked = ParseBool(initial),
            };
            box.Children.Add(check);
            _readers.Add(new Reader(field, () => check.IsChecked == true ? "true" : "false"));
            return box;
        }

        if (type is "select" or "radio")
        {
            var combo = new ComboBox { ItemsSource = field.Options ?? new List<string>() };
            if (!string.IsNullOrEmpty(initial)) combo.SelectedItem = initial;
            else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
            box.Children.Add(combo);
            _readers.Add(new Reader(field, () => combo.SelectedItem?.ToString() ?? ""));
            AddHelp(box, field.Help);
            return box;
        }

        if (type == "password")
        {
            var password = new PasswordBox { Password = initial };
            box.Children.Add(password);
            _readers.Add(new Reader(field, () => password.Password ?? ""));
            AddHelp(box, field.Help);
            return box;
        }

        var input = new TextBox
        {
            Text = initial,
            AcceptsReturn = type == "textarea",
            TextWrapping = type == "textarea" ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = type == "textarea" ? 84 : 26,
            VerticalScrollBarVisibility = type == "textarea" ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalContentAlignment = type == "textarea" ? VerticalAlignment.Top : VerticalAlignment.Center,
        };

        if (type is "number" or "integer")
        {
            string range = field.Min != null || field.Max != null
                ? $"（{field.Min?.ToString(CultureInfo.InvariantCulture) ?? "-∞"}–{field.Max?.ToString(CultureInfo.InvariantCulture) ?? "+∞"}）"
                : "";
            input.ToolTip = (type == "integer" ? "整数" : "数字") + range;
        }
        else if (type == "dateTime")
        {
            input.ToolTip = field.OnlyDate ? "日期：yyyy-MM-dd" : "日期时间：yyyy-MM-dd HH:mm";
        }

        box.Children.Add(input);
        _readers.Add(new Reader(field, () =>
        {
            string text = input.Text ?? "";
            if (type == "number" || type == "integer")
                text = NormalizeNumber(field, text, type == "integer");
            return text;
        }));
        AddHelp(box, field.Help);
        return box;
    }

    private static void AddHelp(StackPanel box, string? help)
    {
        if (string.IsNullOrWhiteSpace(help)) return;
        box.Children.Add(new TextBlock
        {
            Text = help,
            Opacity = 0.65,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });
    }

    private static string NormalizeNumber(UiFormField field, string text, bool integer)
    {
        if (text.Trim().Length == 0) return text;
        if (integer)
        {
            if (!long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
                throw new FormatException($"「{field.Label}」要填整数（当前 {text}）");
            CheckRange(field, value);
            return value.ToString(CultureInfo.InvariantCulture);
        }

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            throw new FormatException($"「{field.Label}」要填数字（当前 {text}）");
        CheckRange(field, number);
        return number.ToString(CultureInfo.InvariantCulture);
    }

    private static void CheckRange(UiFormField field, double value)
    {
        if (field.Min is { } min && value < min)
            throw new FormatException($"「{field.Label}」不能小于 {min.ToString(CultureInfo.InvariantCulture)}");
        if (field.Max is { } max && value > max)
            throw new FormatException($"「{field.Label}」不能大于 {max.ToString(CultureInfo.InvariantCulture)}");
    }

    private void Confirm()
    {
        Values.Clear();
        _error.Visibility = Visibility.Collapsed;

        try
        {
            foreach (Reader reader in _readers)
            {
                string value = reader.Read();
                if (reader.Field.Required && value.Trim().Length == 0)
                    throw new FormatException($"「{reader.Field.Label}」是必填项");
                Values[reader.Field.Key] = value;
            }
        }
        catch (FormatException ex)
        {
            _error.Text = ex.Message;
            _error.Visibility = Visibility.Visible;
            return;
        }

        Ok = true;
        Close();
    }

    private static Control? FindFirstInput(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox or PasswordBox or ComboBox or CheckBox) return (Control)child;
            if (FindFirstInput(child) is { } found) return found;
        }

        return null;
    }

    private static bool ParseBool(string? text) =>
        string.Equals(text?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(text?.Trim(), "1", StringComparison.Ordinal);
}

