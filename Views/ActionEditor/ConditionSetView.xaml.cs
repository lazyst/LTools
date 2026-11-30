using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 条件组的编辑器：一行一个比较（左值 / 比较方式 / 右值 / 取反），
/// 下面「＋ 再加一个条件」，多行时给组合方式（全部满足 / 任一满足）。
/// </summary>
/// <remarks>
/// <para>
/// 「如果」「否则如果」「条件循环」共用这一份；条件和步骤参数无关，
/// 所以它不挂在 <see cref="InputSpec"/> 上，而是由 <see cref="StepFormView"/>
/// 按 <see cref="UnitSpec.Conditioned"/> 创建并写进 <c>step.When</c>。
/// </para>
/// <para>
/// 条件组不做嵌套：要 <c>A 且 (B 或 C)</c> 请用嵌套的「如果」。
/// </para>
/// </remarks>
public partial class ConditionSetView : UserControl
{
    private readonly ActionProgram? _program;
    private readonly Func<IEnumerable<string>>? _variableNames;
    private readonly Func<IReadOnlyList<VariableInfo>>? _variableInfos;
    private readonly string? _resourceRoot;

    private readonly List<Row> _rows = new();
    private bool _loading;

    public ConditionSetView(ActionProgram? program,
        Func<IEnumerable<string>>? variableNames,
        Func<IReadOnlyList<VariableInfo>>? variableInfos,
        string? resourceRoot)
    {
        InitializeComponent();
        _program = program;
        _variableNames = variableNames;
        _variableInfos = variableInfos;
        _resourceRoot = resourceRoot;
    }

    /// <summary>条件改动（行 / 比较方式 / 取反 / 组合方式）：宿主据此刷新摘要与脏标记。</summary>
    public event Action? Changed;

    private sealed class Row
    {
        public required Grid Host { get; init; }
        public required ValueField Left { get; init; }
        public required ComboBox Op { get; init; }
        public required ValueField Right { get; init; }
        public required CheckBox Negate { get; init; }
    }

    /// <summary>把一组条件铺到界面上（空组也会给一行空的，便于直接填）。</summary>
    public void Bind(ConditionSet set)
    {
        _loading = true;
        RowsHost.Children.Clear();
        _rows.Clear();

        foreach (ConditionRow row in set.Rows) AddRow(row.Clone());
        if (_rows.Count == 0) AddRow(new ConditionRow { Op = "equals" });

        MatchBox.SelectedIndex = set.Match == ConditionMatch.any ? 1 : 0;
        _loading = false;
        SyncMatchVisibility();
    }

    /// <summary>把界面写回条件组：完全没填的行丢掉（校验器会提示「还没有条件」）。</summary>
    public void Sync(ConditionSet target)
    {
        target.Match = MatchBox.SelectedIndex == 1 ? ConditionMatch.any : ConditionMatch.all;
        target.Rows.Clear();

        foreach (Row row in _rows)
        {
            var item = new ConditionRow
            {
                Left = row.Left.Value,
                Op = OpOf(row),
                Right = row.Right.Visibility == Visibility.Visible ? row.Right.Value : null,
                Negate = row.Negate.IsChecked == true,
            };

            if (item.IsBlank) continue;
            target.Rows.Add(item);
        }
    }

    // ============ 行 ============

    /// <summary>
    /// 一行条件占两行：上面「左值 + 比较方式 + 取反 / 删除」，下面「右值」。
    /// 抽屉默认只有 440 宽，一排三个输入框会把左值 / 右值挤到只剩几个字符；
    /// 右值单独占一整行（横跨所有列），左值也不会再被取反 / 删除挤掉一大截。
    /// 一元判断没有右值，下面那一行自然收成 0 高，又回到一行。
    /// </summary>
    private void AddRow(ConditionRow source)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var valueColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        grid.ColumnDefinitions.Add(valueColumn);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        ValueField left = MakeField(ConditionSpecs.Left, "左值");
        left.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var op = new ComboBox
        {
            // 固定一个够放最长选项（「大于等于」「匹配正则」）的宽度：Auto 列按内容撑开的话
            // 会把左值挤窄一截。
            MinWidth = 104,
            MinHeight = 28,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (string key in FlowUnits.Compare.Ops)
            op.Items.Add(new ComboBoxItem { Content = OptionLabels.Of(key), Tag = key });
        Grid.SetColumn(op, 1);
        grid.Children.Add(op);

        // 右值占满整行：它通常是最长的那一段（路径 / 变量表达式）。
        ValueField right = MakeField(ConditionSpecs.Right, "右值");
        right.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 0);
        Grid.SetColumnSpan(right, 3);
        grid.Children.Add(right);

        var negate = new CheckBox
        {
            Content = "取反",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = ConditionSpecs.Negate.Description,
        };

        var remove = new Button
        {
            Style = (Style)FindResource("BtnGhost"),
            Content = "✕",
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "删掉这一行条件",
        };

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tools.Children.Add(negate);
        tools.Children.Add(remove);
        Grid.SetColumn(tools, 2);
        grid.Children.Add(tools);

        var row = new Row
        {
            Host = grid,
            Left = left,
            Op = op,
            Right = right,
            Negate = negate,
        };

        left.Value = source.Left ?? StepArg.FromText("");
        right.Value = source.Right ?? StepArg.FromText("");
        SelectOp(op, source.Op);
        negate.IsChecked = source.Negate;

        left.Changed += () => Notify();
        right.Changed += () => Notify();
        op.SelectionChanged += (_, _) => UpdateRowShape(row);
        negate.Checked += (_, _) => Notify();
        negate.Unchecked += (_, _) => Notify();
        remove.Click += (_, _) => RemoveRow(row);

        _rows.Add(row);
        RowsHost.Children.Add(grid);
        UpdateRowShape(row);
    }

    private void RemoveRow(Row row)
    {
        if (_loading) return;

        RowsHost.Children.Remove(row.Host);
        _rows.Remove(row);
        SyncMatchVisibility();
        Notify();
    }

    private ValueField MakeField(InputSpec spec, string placeholder) =>
        new()
        {
            Spec = spec,
            Type = spec.Type,
            Compact = true,
            Placeholder = placeholder,
            Program = _program,
            VariableNameSource = _variableNames,
            VariableInfoSource = _variableInfos,
            ResourceRoot = _resourceRoot,
        };

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        AddRow(new ConditionRow { Op = "equals" });
        SyncMatchVisibility();
        Notify();
        // 焦点交给新加那一行的左值，接着就能直接填
        if (_rows.Count > 0) _rows[^1].Left.Focus();
    }

    private void Match_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) Notify();
    }

    private void Notify()
    {
        if (!_loading) Changed?.Invoke();
    }

    // ============ 形状 ============

    private static string OpOf(Row row) =>
        (row.Op.SelectedItem as ComboBoxItem)?.Tag as string ?? "equals";

    private static void SelectOp(ComboBox op, string? value)
    {
        string wanted = (value ?? "").Trim();
        if (wanted.Length == 0) wanted = "equals";

        foreach (object item in op.Items)
        {
            if (item is ComboBoxItem { Tag: string key }
                && string.Equals(key, wanted, StringComparison.OrdinalIgnoreCase))
            {
                op.SelectedItem = item;
                return;
            }
        }

        // 认不出的比较方式：原样保留成一个「未知选项」，别静默改成第一项
        // （否则打开一次对话框就会把配置改掉）。
        var unknown = new ComboBoxItem { Content = wanted + "（未知）", Tag = wanted };
        op.Items.Add(unknown);
        op.SelectedItem = unknown;
    }

    private void UpdateRowShape(Row row)
    {
        // 一元判断没有右值：收起来，下面那一行自然变 0 高（取反 / 删除跨两行不受影响）。
        bool needsRight = FlowUnits.Compare.NeedsRight(OpOf(row));
        row.Right.Visibility = needsRight ? Visibility.Visible : Visibility.Collapsed;

        if (!_loading) Notify();
    }

    private void SyncMatchVisibility()
    {
        MatchHost.Visibility = _rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把焦点放到第一行的左值上（表单打开时用）。</summary>
    internal bool FocusFirst()
    {
        if (_rows.Count == 0) return false;
        _rows[0].Left.FocusEditor();
        return true;
    }
}
