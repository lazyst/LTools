using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 图标选择器：60 个 Phosphor Bold 内置图标铺成 34×34 格子（360 右栏 9×7，窄容器自动换行）。
/// 简单动作目标类可额外打开「默认（目标图标）」页签，页内预览 64px 目标图标并把选中值写回 <c>"target"</c>。
/// </summary>
/// <remarks>
/// 动作编辑器与简单动作的「更换图标…」共用这一份控件与样式；P2 的「自定义」页签接在同一页签条上。
/// </remarks>
public partial class IconPicker : UserControl
{
    /// <summary>当前选中的图标值；null = 无图标（渲染时回退默认图标，简单动作确定时回退种类默认）。</summary>
    public static readonly DependencyProperty SelectedIconProperty =
        DependencyProperty.Register(
            nameof(SelectedIcon), typeof(string), typeof(IconPicker),
            new FrameworkPropertyMetadata(default, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedIconChanged));

    public string? SelectedIcon
    {
        get => (string?)GetValue(SelectedIconProperty);
        set => SetValue(SelectedIconProperty, value);
    }

    /// <summary>选中值变化（含清空 / 切到目标默认）时触发；动作编辑器与简单动作编辑器的预览行监听它。</summary>
    public event EventHandler? SelectedIconChanged;

    private readonly List<RadioButton> _cells = new();
    private readonly List<string> _names = new();
    private bool _loading;
    private bool _built;

    private bool _showDefaultTab;
    private ActionIconRef _defaultIconRef;

    public IconPicker()
    {
        InitializeComponent();
        DefaultPreviewView.TargetStateChanged += (_, _) => UpdateDefaultPanelText();
        BuildCells();
        _built = true;
        ApplyTabs();
        SyncCheck();
    }

    /// <summary>目标类简单动作才显示「默认（目标图标）」页签；动作编辑器 / 非目标简单动作保持只有「内置」。</summary>
    public bool ShowDefaultTab
    {
        get => _showDefaultTab;
        set
        {
            if (_showDefaultTab == value) return;
            _showDefaultTab = value;
            ApplyTabs();
        }
    }

    /// <summary>默认页的图标引用（目标键 + 当前表单目标值）：用于 64px 预览与目标文件名。</summary>
    public ActionIconRef DefaultIconRef
    {
        get => _defaultIconRef;
        set
        {
            _defaultIconRef = value;
            RefreshDefaultPanel();
        }
    }

    private void BuildCells()
    {
        foreach (string name in IconCatalog.Names)
        {
            _names.Add(name);
            var rb = new RadioButton
            {
                Style = (Style)Resources["IconCell"],
                Tag = ActionIconRef.FromKey(name),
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

    private void ApplyTabs()
    {
        if (!_built) return;
        DefaultTab.Visibility = _showDefaultTab ? Visibility.Visible : Visibility.Collapsed;
        if (!_showDefaultTab)
        {
            DefaultTab.IsChecked = false;
            BuiltInTab.IsChecked = true;
        }
        else if (string.Equals(SelectedIcon, SimpleActions.TargetIcon, StringComparison.Ordinal))
        {
            DefaultTab.IsChecked = true;
        }

        SyncView();
    }

    private void DefaultTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_built) SyncView();
    }

    private void BuiltInTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_built) SyncView();
    }

    private void SyncView()
    {
        bool defaultPage = _showDefaultTab && DefaultTab.IsChecked == true;
        DefaultPanel.Visibility = defaultPage ? Visibility.Visible : Visibility.Collapsed;
        CellPanel.Visibility = defaultPage ? Visibility.Collapsed : Visibility.Visible;
        BuiltInBadge.Visibility = defaultPage ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshDefaultPanel()
    {
        if (!_built) return;
        DefaultPreviewView.IconRef = _defaultIconRef;
        UpdateDefaultPanelText();
    }

    private void UpdateDefaultPanelText()
    {
        string name = SimpleActions.TargetDisplayName(_defaultIconRef.Target);
        string text = DefaultPreviewView.TargetMissing || name.Length == 0
            ? "未找到目标，使用默认图标"
            : $"{name} · 跟随目标文件";
        DefaultNameText.Text = text;
        DefaultNameText.ToolTip = text;
    }

    private void DefaultCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        SelectedIcon = SimpleActions.TargetIcon;
        e.Handled = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => SelectedIcon = null;

    private void SyncCheck()
    {
        if (!_built) return;
        _loading = true;
        try
        {
            for (int i = 0; i < _cells.Count; i++)
                _cells[i].IsChecked = (_names[i] == SelectedIcon);

            bool defaultSelected = _showDefaultTab
                && string.Equals(SelectedIcon, SimpleActions.TargetIcon, StringComparison.Ordinal);
            DefaultCheck.Visibility = defaultSelected ? Visibility.Visible : Visibility.Collapsed;
            DefaultCard.BorderBrush = (Brush)FindResource(defaultSelected ? "PrimaryBrush" : "BorderBrush");
            DefaultCard.Background = (Brush)FindResource(defaultSelected ? "SelectedBgBrush" : "SurfaceBrush");

            if (defaultSelected && DefaultTab.IsChecked != true)
            {
                // 程序化把 SelectedIcon 设成 target（例如打开已有默认图标的表单）时自动切回默认页。
                DefaultTab.IsChecked = true;
            }

            HintText.Text = SelectedIcon == null
                ? (_showDefaultTab ? "未选图标（确定时使用默认图标）" : "未选图标（将使用默认「应用」图标）")
                : defaultSelected
                    ? "已选图标：默认（目标图标）"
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
