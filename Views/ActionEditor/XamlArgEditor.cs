using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Core.Actions;
using LTools.Features.UserUi;
using LTools.Core.Link;
using LTools.Views.Controls;
using Microsoft.Win32;

namespace LTools.Views;

/// <summary>
/// <c>ui.xaml</c> 的 XAML 参数：等宽文本框 + 校验 / 预览 / 模板 / 导入导出。
/// </summary>
/// <remarks>
/// 不做设计器（Quicker 也没有）：用户写 XAML，点「校验」看行号，「预览」用假数据把窗口摆出来。
/// 预览窗口里的按钮不会执行事件——它只是让人看布局，真正的逻辑要运行动作才跑。
/// </remarks>
internal sealed class XamlArgEditor : IArgEditor
{
    private readonly SyntaxEditor _box;
    private readonly TextBlock _status;
    private readonly ArgEditorContext _context;

    public XamlArgEditor(ArgEditorContext context)
    {
        _context = context;

        _box = new SyntaxEditor
        {
            SyntaxLanguage = CodeLanguage.xaml,
            Text = context.Current?.Literal.AsText() ?? "",
            MinHeight = 320,
            MaxHeight = LongTextInput.MaxHeight,
            WordWrap = false,
            ShowCheck = false,
            EditorTitle = "编辑 XAML",
            ToolTip = "根节点必须是 <Window>。事件用 lt:Att.Action=\"sub:名字\"。",
        };

        _status = new TextBlock
        {
            FontSize = 12,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)context.Owner.FindResource("SecondaryTextBrush"),
        };

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        bar.Children.Add(Button("校验", "检查 XAML 能否解析、事件引用的子动作是否存在（不会执行）", Validate));
        bar.Children.Add(Button("预览…", "用示例数据把窗口显示出来（按钮不执行事件）", Preview));
        var templateButton = Button("模板 ▾", "选择一份官方界面模板插入（当前内容非空会先确认）", null);
        templateButton.Click += (_, _) => OpenTemplates(templateButton);
        bar.Children.Add(templateButton);
        bar.Children.Add(Button("导入…", "从 .xaml 文件读取", Import));
        bar.Children.Add(Button("导出…", "把当前 XAML 存成 .xaml 文件", Export));
        bar.Children.Add(_status);

        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(_box);
        Grid.SetRow(bar, 1);
        panel.Children.Add(bar);

        Element = panel;
        _box.TextChanged += (_, _) => context.Edited();
    }

    public FrameworkElement Element { get; }

    public StepArg? Read() => StepArg.FromText(_box.Text ?? "");

    public ValueField? Field => null;

    private Button Button(string label, string tip, Action? click)
    {
        var button = new Button
        {
            Content = label,
            Style = (Style)_context.Owner.FindResource("Btn"),
            MinHeight = 28,
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = tip,
        };
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    private void Validate()
    {
        string xaml = _box.Text ?? "";
        string? error = UiXamlLoader.Sanitize(xaml, out _);
        if (error == null)
        {
            // 真的解析一次：XML 合法不等于 WPF 能实例化（属性名 / 类型都可能错）。
            Window? window = UiXamlLoader.Load(xaml, out error);
            window?.Close();
        }

        if (error != null)
        {
            ShowStatus(error, ok: false);
            return;
        }

        var missing = MissingSubActions(xaml);
        if (missing.Count > 0)
        {
            ShowStatus("XAML 能解析，但这些事件引用的动作内子动作不存在：" + string.Join("、", missing), ok: false);
            return;
        }

        ShowStatus("XAML 能解析。", ok: true);
    }

    private void Preview()
    {
        string xaml = _box.Text ?? "";
        Window? window = UiXamlLoader.Load(xaml, out string? error);
        if (window == null)
        {
            ShowStatus(error ?? "XAML 加载失败", ok: false);
            return;
        }

        var request = new UiWindowOpenRequest(
            "preview-" + Guid.NewGuid().ToString("N")[..8],
            "preview",
            xaml,
            PreviewState(xaml));

        try
        {
            var preview = new UiXamlHostWindow(window, request) { };
            window = preview.Window;
            window.Title = (window.Title.Length == 0 ? "用户界面" : window.Title) + "（预览）";
            preview.Show();
            ShowStatus("预览已打开；按钮不会执行事件。", ok: true);
        }
        catch (Exception ex)
        {
            try { window.Close(); } catch { /* 还没显示 */ }
            ShowStatus("预览失败：" + ex.Message, ok: false);
        }
    }

    private void OpenTemplates(Button anchor)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (XamlTemplate template in XamlTemplates.All)
        {
            var item = new MenuItem
            {
                Header = template.Name,
                ToolTip = template.Description,
            };
            item.Click += (_, _) => InsertTemplate(template);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void InsertTemplate(XamlTemplate template)
    {
        string current = (_box.Text ?? "").Trim();
        if (current.Length > 0
            && !ConfirmDialog.Confirm(Window.GetWindow(_context.Owner), "插入模板",
                $"当前 XAML 会被替换成「{template.Name}」，继续？", danger: false, okText: "替换"))
        {
            return;
        }

        _box.Text = template.Xaml;
        _box.CaretIndex = 0;
        ShowStatus($"已插入模板「{template.Name}」；把 {{Binding 键}} 换成动作变量，并为 sub:* 建同名子动作。", ok: true);
    }

    private void Import()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 XAML",
            Filter = "XAML 文件|*.xaml|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(_context.Owner)) != true) return;

        try
        {
            _box.Text = File.ReadAllText(dialog.FileName);
            ShowStatus("已导入：" + Path.GetFileName(dialog.FileName), ok: true);
        }
        catch (Exception ex)
        {
            ShowStatus("导入失败：" + ex.Message, ok: false);
        }
    }

    private void Export()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 XAML",
            Filter = "XAML 文件|*.xaml|所有文件|*.*",
            FileName = "界面.xaml",
            AddExtension = true,
            DefaultExt = ".xaml",
        };
        if (dialog.ShowDialog(Window.GetWindow(_context.Owner)) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, _box.Text ?? "");
            ShowStatus("已导出：" + Path.GetFileName(dialog.FileName), ok: true);
        }
        catch (Exception ex)
        {
            ShowStatus("导出失败：" + ex.Message, ok: false);
        }
    }

    private List<string> MissingSubActions(string xaml)
    {
        var known = new HashSet<string>(
            (_context.Program?.SubActions ?? new List<SubActionDef>())
                .Select(sub => (sub.Id ?? "").Trim())
                .Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var missing = new List<string>();
        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            string text = action.Trim();
            if (!text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) continue;

            string id = text[4..].Trim();
            if (id.Length > 0 && !known.Contains(id)) missing.Add(id);
        }

        return missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private Dictionary<string, Value> PreviewState(string xaml)
    {
        var infos = (_context.VariableInfos?.Invoke() ?? Array.Empty<VariableInfo>())
            .Where(info => info.Name.Length > 0)
            .GroupBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Kind, StringComparer.OrdinalIgnoreCase);

        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in UiXamlLoader.ReferencedKeys(xaml))
            state[key] = infos.TryGetValue(key, out ValueKind kind) ? Sample(kind) : Value.FromText("示例文本");

        return state;
    }

    private static Value Sample(ValueKind kind) => kind switch
    {
        ValueKind.number => Value.FromNumber(1),
        ValueKind.@bool => Value.FromBool(true),
        ValueKind.list => Value.FromList(new[]
        {
            Value.Object(("name", Value.FromText("示例 A")), ("path", Value.FromText(""))),
            Value.Object(("name", Value.FromText("示例 B")), ("path", Value.FromText(""))),
        }),
        ValueKind.@object => Value.Object(("name", Value.FromText("示例"))),
        _ => Value.FromText("示例文本"),
    };

    private void ShowStatus(string text, bool ok)
    {
        _status.Foreground = (Brush)_context.Owner.FindResource(ok ? "SecondaryTextBrush" : "DangerBrush");
        _status.Text = text;
    }
}
