using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 内置图标网格选择器：60 个 Phosphor Bold 矢量铺成 34×34 格子（右栏 360 时 9×7，窄容器自动换行），
/// 点击选中，「不使用图标」清空选择。选中值通过 <see cref="SelectedIcon"/> 属性双向绑定。
/// </summary>
public partial class IconPicker : UserControl
{
    /// <summary>当前选中的图标名称；null = 无图标（渲染时回退默认图标）。</summary>
    public static readonly DependencyProperty SelectedIconProperty =
        DependencyProperty.Register(
            nameof(SelectedIcon), typeof(string), typeof(IconPicker),
            new FrameworkPropertyMetadata(default, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedIconChanged));

    public string? SelectedIcon
    {
        get => (string?)GetValue(SelectedIconProperty);
        set => SetValue(SelectedIconProperty, value);
    }

    /// <summary>选中值变化（含清空）时触发；动作编辑器的图标预览行监听它。</summary>
    public event EventHandler? SelectedIconChanged;

    private readonly List<RadioButton> _cells = new();
    private readonly List<string> _names = new();
    private bool _loading;

    public IconPicker()
    {
        InitializeComponent();
        BuildCells();
        SyncCheck();
    }

    private void BuildCells()
    {
        foreach (string name in IconCatalog.Names)
        {
            _names.Add(name);
            var rb = new RadioButton
            {
                Style = (Style)Resources["IconCell"],
                Tag = name,
                ToolTip = string.IsNullOrEmpty(IconCatalog.LabelOf(name))
                    ? $"图标：{name}"
                    : $"图标：{name} · {IconCatalog.LabelOf(name)}",
                Margin = new Thickness(1),
                Width = 34,
                Height = 34,
            };
            string captured = name;
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                // 单选：先取消其它格子
                _loading = true;
                try
                {
                    foreach (var other in _cells)
                        if (other != rb) other.IsChecked = false;
                }
                finally { _loading = false; }
                SelectedIcon = captured;
            };
            _cells.Add(rb);
        }

        // WrapPanel 按可用宽度自动换行：360 右栏正好 9 列（9×36 = 324），
        // 窄容器（如组合动作窗口右栏约 244px）自动减列，不靠固定列数。
        foreach (var c in _cells) CellPanel.Children.Add(c);
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => SelectedIcon = null;

    private void SyncCheck()
    {
        _loading = true;
        try
        {
            for (int i = 0; i < _cells.Count; i++)
                _cells[i].IsChecked = (_names[i] == SelectedIcon);
            HintText.Text = SelectedIcon == null
                ? "未选图标（将使用默认「应用」图标）"
                : $"已选图标：{SelectedIcon}";
        }
        finally { _loading = false; }
    }

    private static void OnSelectedIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (IconPicker)d;
        picker.SyncCheck();
        picker.SelectedIconChanged?.Invoke(picker, EventArgs.Empty);
    }
}
