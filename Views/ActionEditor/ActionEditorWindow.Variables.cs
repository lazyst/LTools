using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 变量
/// </summary>
public partial class ActionEditorWindow
{
    // ============ 变量 ============

    private static readonly (ValueKind Kind, string Label)[] Kinds =
    {
        (ValueKind.text, "文本"),
        (ValueKind.number, "数字"),
        (ValueKind.@bool, "布尔"),
        (ValueKind.list, "列表"),
        (ValueKind.@object, "对象"),
    };

    private static readonly (VariableDirection Direction, string Label)[] Directions =
    {
        (VariableDirection.input, "输入"),
        (VariableDirection.local, "本地"),
        (VariableDirection.output, "输出"),
    };

    /// <summary>
    /// 动作（不是子动作）的方向只有两项：输入 = 运行前问你并记住，「输出」在动作里没有落点。
    /// </summary>
    private static readonly (VariableDirection Direction, string Label)[] ActionDirections =
    {
        (VariableDirection.input, "输入"),
        (VariableDirection.local, "本地"),
    };

    /// <summary>
    /// 整表重建时先压住逐行刷新：<see cref="AddVariableRow"/> 每加一行都算一遍引用统计，
    /// 几十个变量就是几十次全动作扫描（真正的 O(变量² × 步骤)），重建完统一刷一次就够。
    /// </summary>
    private int _variableRowsBuilding;

    /// <summary>补输出变量 / 刷新行首标记的闲置计时器（上万步时把整表扫描挪开）。</summary>
    private System.Windows.Threading.DispatcherTimer? _variablesTimer;

    /// <summary>变量用法说明默认收起：键盘 Enter / 空格也能展开 / 收起（标题是主题 Expander 头）。</summary>
    private void VariableHelpCard_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        VariableHelpCard.IsExpanded = !VariableHelpCard.IsExpanded;
        e.Handled = true;
    }

    private void VariableHelpCard_StateChanged(object sender, RoutedEventArgs e)
    {
        if (VariableHelpToggleHint != null)
            VariableHelpToggleHint.Text = VariableHelpCard.IsExpanded ? "收起" : "展开";
    }

    private void BuildVariableRows()
    {
        _variableRowsBuilding++;
        try
        {
            VariableRows.Children.Clear();
            _variables.Clear();

            foreach (var def in _program.Variables)
                AddVariableRow(def.Key, def.Type, def.Default, def.Direction,
                    required: def.Required, description: def.Description);
        }
        finally
        {
            _variableRowsBuilding--;
        }

        RefreshVariableTips();
    }

    private void AddVariable_Click(object sender, RoutedEventArgs e)
    {
        PushUndo("新建变量");
        AddVariableRow("", ValueKind.text, null, VariableDirection.local);
        _variables[^1].Name.Focus();
    }

    /// <summary>
    /// 清掉没有任何步骤读写的变量声明。只删有名字且读写次数都是 0 的行；
    /// 空行是刚点「新建变量」还没填的占位，不归这里管。整批删除记一次撤销。
    /// </summary>
    private void CleanUnusedVariables_Click(object sender, RoutedEventArgs e)
    {
        var unused = FindUnusedVariables();
        if (unused.Count == 0)
        {
            SetStatus("没有无引用变量", hint: true);
            return;
        }

        string names = string.Join("、", unused.Take(8).Select(row => row.Name.Text.Trim()));
        if (unused.Count > 8) names += $" 等 {unused.Count} 个";
        string body = $"下面 {unused.Count} 个变量没有任何步骤读写：\n\n{names}\n\n删除后可以按 Ctrl+Z 撤销。";
        if (!ConfirmDialog.Confirm(this, "清理无引用变量", body, okText: "清理")) return;

        RemoveUnusedVariables(unused);
        SetStatus($"已清理 {unused.Count} 个无引用变量", hint: true);
    }

    /// <summary>当前变量表里没有任何步骤读写的声明（空名字的占位行不算）。</summary>
    private List<VariableRowUi> FindUnusedVariables()
    {
        Dictionary<string, (int Reads, int Writes)> counts = ReferenceCounts();
        return _variables
            .Where(row =>
            {
                string name = row.Name.Text.Trim();
                return name.Length > 0 && !counts.ContainsKey(name);
            })
            // 脚本动作的输入变量由源码同步，不按「没人引用」清掉。
            .Where(row => !IsScriptOnly(_program)
                          || (row.Direction?.SelectedItem as DirectionChoice)?.Direction
                          != VariableDirection.input)
            .ToList();
    }

    /// <summary>删除一批变量行；调用方负责确认与撤销标签。</summary>
    private void RemoveUnusedVariables(IReadOnlyList<VariableRowUi> unused)
    {
        if (unused.Count == 0) return;

        PushUndo("清理无引用变量");
        foreach (VariableRowUi row in unused)
        {
            _variables.Remove(row);
            VariableRows.Children.Remove(row.Host);
        }
        RefreshVariableTips();
    }

    /// <summary>变量表现状（原文，不解析）——撤销快照用。</summary>
    private List<VariableDraft> CaptureVariables() =>
        _variables.Select(row => new VariableDraft(
            row.Name.Text ?? "",
            (row.Type.SelectedItem as KindChoice)?.Kind ?? ValueKind.text,
            (row.Direction?.SelectedItem as DirectionChoice)?.Direction ?? VariableDirection.local,
            row.Default.Text ?? "",
            row.Origin,
            row.AutoType,
            row.LastName,
            row.Required?.IsChecked == true,
            row.Description?.Text ?? "")).ToList();

    /// <summary>按撤销快照重建变量表（整表替换，连同「谁写进来的」小字一起回去）。</summary>
    private void RestoreVariables(List<VariableDraft> drafts)
    {
        _variableRowsBuilding++;
        try
        {
            VariableRows.Children.Clear();
            _variables.Clear();

            foreach (VariableDraft draft in drafts)
            {
                VariableRowUi row = AddVariableRow(draft.Name, draft.Kind, null, draft.Direction,
                    draft.Origin, draft.AutoType, draft.Required, draft.Description);

                // 默认值写回原文：列表 / 对象是多行文本，重新解析再格式化会把用户写的形状改掉。
                row.Default.Text = draft.Default;
                row.LastName = draft.LastName;
            }
        }
        finally
        {
            _variableRowsBuilding--;
        }

        RefreshVariableTips();
    }

    private VariableRowUi AddVariableRow(string key, ValueKind kind, Value? defaultValue,
        VariableDirection direction = VariableDirection.local,
        string origin = "", bool autoType = false, bool required = false, string description = "")
    {
        var row = new VariableRowUi();

        // 多行卡片：名称独占第一行（宽度随面板走，长变量名不截断），
        // 类型 / 方向 / 默认值在第二行；子动作输入多一行「必填 + 说明」；来源小字在最后一行。
        var card = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        card.ColumnDefinitions.Add(new ColumnDefinition());
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 第二行：类型 / 方向固定 70（两个中文标签 + 箭头刚好放得下），剩下的都给默认值。
        var meta = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Name = new TextBox
        {
            MinHeight = 26,
            Text = key,
            Margin = new Thickness(0, 0, 4, 0),
            FontFamily = (FontFamily)FindResource("MonoFont"),
            FontSize = (double)FindResource("FontSizeHint"),
        };
        // 表头没了，空名字的框要自己说清要填什么。
        TextBoxPlaceholder.SetText(row.Name, "变量名");

        row.Type = new ComboBox
        {
            MinHeight = 26,
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = (double)FindResource("FontSizeHint"),
            VerticalAlignment = VerticalAlignment.Top,
            ItemsSource = Kinds.Select(k => new KindChoice(k.Kind, k.Label)).ToList(),
        };
        row.Type.SelectedItem = ((List<KindChoice>)row.Type.ItemsSource)
            .FirstOrDefault(k => k.Kind == kind);

        // 用户自己改过类型 = 表态，之后不再被步骤声明覆盖。
        row.Type.SelectionChanged += (_, _) =>
        {
            if (_syncingKinds) return;
            row.AutoType = false;
            SyncDefaultEditor(row);
        };

        row.Default = new TextBox
        {
            MinHeight = 26,
            Text = ListText.Display(defaultValue),
            FontSize = (double)FindResource("FontSizeHint"),
            VerticalAlignment = VerticalAlignment.Top,
            // 没有全局表头了，默认值这一格自己说明身份。
            ToolTip = "变量的默认值（留空按类型的空值）",
        };
        TextBoxPlaceholder.SetText(row.Default, "默认值（可选）");
        SyncDefaultEditor(row);

        var remove = new Button
        {
            // 删除用「危险」样式：名字框里本来就有个清除 ✕，两个并排时靠悬停变红区分。
            Style = (Style)FindResource("BtnGhostDanger"),
            Content = "✕",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            FontSize = (double)FindResource("FontSizeHint"),
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "删除变量声明；仍被步骤使用的会先提示",
        };
        remove.Click += (_, _) =>
        {
            string name = row.Name.Text.Trim();
            var (reads, writes) = name.Length == 0 ? (0, 0) : ReferenceStats(name);
            if (reads + writes > 0)
            {
                // 步骤还写着这个变量（写入或 ${名}），删了会被下次同步自动加回来，还会留下读不到变量的引用。
                string detail = writes > 0 && reads > 0
                    ? $"{writes} 处写入、{reads} 处读取"
                    : writes > 0 ? $"{writes} 处写入" : $"{reads} 处读取";
                ConfirmDialog.Info(this, "删除变量",
                    $"「${{{name}}}」还被 {detail} 引用。\n" +
                    "先改掉那些步骤（或改用别的变量名），再删这里。");
                return;
            }

            PushUndo("删除变量");
            _variables.Remove(row);
            VariableRows.Children.Remove(card);
            RefreshVariableTips();
        };

        card.Children.Add(row.Name);

        Grid.SetColumn(row.Type, 0);
        meta.Children.Add(row.Type);
        Grid.SetColumn(row.Default, 2);
        meta.Children.Add(row.Default);

        Grid.SetRow(meta, 1);
        Grid.SetColumnSpan(meta, 2);
        card.Children.Add(meta);

        // 子动作输入参数：能否必填 + 说明（可选）；只在方向 = 输入时显示这一行。
        if (_isSubAction)
        {
            var paramRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            paramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            paramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Required = new CheckBox
            {
                Content = "必填",
                MinHeight = 24,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                IsChecked = required,
                ToolTip = "勾选后调用这个子动作时必须填；调用值为空时校验报错、运行前拦下。",
            };
            row.Description = new TextBox
            {
                MinHeight = 26,
                FontSize = (double)FindResource("FontSizeHint"),
                VerticalAlignment = VerticalAlignment.Top,
                Text = description ?? "",
                ToolTip = "写在调用步骤的参数下方；留空则不显示说明。",
            };
            TextBoxPlaceholder.SetText(row.Description, "说明（可选）");

            paramRow.Children.Add(row.Required);
            Grid.SetColumn(row.Description, 1);
            paramRow.Children.Add(row.Description);
            Grid.SetRow(paramRow, 2);
            Grid.SetColumnSpan(paramRow, 2);
            card.Children.Add(paramRow);
            row.ParamRow = paramRow;
        }

        // 每一种编辑器都要「方向」：子动作是 输入 / 本地 / 输出，动作只有 输入 / 本地
        // （输入 = 运行前问你，见 Features/ActionParams）。
        row.Direction = new ComboBox
        {
            MinHeight = 26,
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = (double)FindResource("FontSizeHint"),
            VerticalAlignment = VerticalAlignment.Top,
            // 以前这段解释挂在全局表头上，表头没了就挂在每一行的下拉上（悬停看得到）。
            ToolTip = _isSubAction
                ? "输入 = 调用时传入；本地 = 内部计算；输出 = 随「返回」交回调用方"
                : "输入 = 运行前问你（填过的会记住）；本地 = 不问，直接用默认值",
            ItemsSource = (_isSubAction ? Directions : ActionDirections)
                .Select(d => new DirectionChoice(d.Direction, d.Label))
                .ToList(),
        };
        row.Direction.SelectedItem = ((List<DirectionChoice>)row.Direction.ItemsSource)
            .FirstOrDefault(d => d.Direction == direction);
        Grid.SetColumn(row.Direction, 1);
        meta.Children.Add(row.Direction);

        if (_isSubAction && row.ParamRow != null)
        {
            void SyncParamRow()
            {
                bool input = (row.Direction.SelectedItem as DirectionChoice)?.Direction == VariableDirection.input;
                row.ParamRow.Visibility = input ? Visibility.Visible : Visibility.Collapsed;
            }
            row.Direction.SelectionChanged += (_, _) => SyncParamRow();
            SyncParamRow();
        }

        // 脚本动作的参数以源码为准：输入变量是 Main 签名的镜像，改这里会被下次同步覆盖。
        if (IsScriptOnly(_program) && direction == VariableDirection.input)
        {
            row.Name.IsReadOnly = true;
            row.Type.IsEnabled = false;
            row.Default.IsReadOnly = true;
            row.Direction.IsEnabled = false;
            remove.Visibility = Visibility.Collapsed;
            const string tip = "参数从源码的 Main 签名同步：改源码，再保存";
            row.Name.ToolTip = tip;
            row.Default.ToolTip = tip;
        }

        Grid.SetColumn(remove, 1);
        card.Children.Add(remove);

        // 第三行小字：这个变量是谁写进来的。
        row.OriginText = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)FindResource("HintTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        };
        Grid.SetRow(row.OriginText, _isSubAction ? 3 : 2);
        Grid.SetColumnSpan(row.OriginText, 2);
        card.Children.Add(row.OriginText);

        row.Host = card;
        row.Origin = origin;
        row.AutoType = autoType;
        row.LastName = key;
        row.Name.TextChanged += (_, _) =>
        {
            // 改名同步：a → b 时把步骤里的 ${a} / 变量取值 / 输出映射一起改掉。
            // 逐键同步（不是失焦才同步），用户看着步骤摘要一起变，不会漏改。
            string name = row.Name.Text.Trim();
            if (row.LastName.Length > 0 && name.Length > 0
                && !string.Equals(row.LastName, name, StringComparison.Ordinal))
            {
                RenameReferences(row.LastName, name);
                row.LastName = name;
                _renameTouchedSteps = true;
            }
            else if (name.Length > 0)
            {
                row.LastName = name;
            }

            RefreshVariableTips();
        };
        row.Name.LostFocus += (_, _) =>
        {
            // 步骤列表在失焦后重建一次：摘要里的 ${变量} 要跟着新名字变。
            if (!_renameTouchedSteps) return;
            _renameTouchedSteps = false;
            ReloadRows();
        };
        _variables.Add(row);
        VariableRows.Children.Add(card);
        if (_variableRowsBuilding == 0) RefreshVariableTips();
        return row;
    }

    /// <summary>
    /// 默认值输入框按类型换形态：列表 / 对象是多行的（每行一项 / JSON），
    /// 单行框会把它们挤成一条，用户根本看不出自己填了什么。
    /// </summary>
    private static void SyncDefaultEditor(VariableRowUi row)
    {
        ValueKind kind = (row.Type.SelectedItem as KindChoice)?.Kind ?? ValueKind.text;
        bool multiline = kind is ValueKind.list or ValueKind.@object;

        row.Default.AcceptsReturn = multiline;
        row.Default.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        row.Default.MinHeight = multiline ? 48 : 26;
        row.Default.MaxHeight = multiline ? LongTextInput.MaxHeight : double.PositiveInfinity;
        row.Default.VerticalScrollBarVisibility = multiline
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;

        row.Default.ToolTip = kind switch
        {
            ValueKind.list => "每行一项，也可以用逗号分隔；项里含逗号或要嵌套时写 JSON 数组，如 [\"a,b\", 1]",
            ValueKind.@object => "写 JSON 对象，如 {\"a\": 1}",
            ValueKind.number => "留空 = 0",
            ValueKind.@bool => "true / false；留空 = false",
            _ => "留空 = 空文本",
        };
    }

    /// <summary>变量表每次重建后重算提示：来源 + 被几处步骤引用（写入 / 读取分开算）。</summary>
    private void RefreshVariableTips()
    {
        Dictionary<string, (int Reads, int Writes)> counts = ReferenceCounts();
        int unused = 0;

        foreach (var row in _variables)
        {
            string name = row.Name.Text.Trim();
            if (name.Length == 0)
            {
                // 空行的小字位不空着（刚点「新建变量」时的那一行）：说明它为什么不会保存。
                row.OriginText.Text = "名字为空，保存时会忽略这一行";
                row.Host.ToolTip = "名字为空，保存时会忽略这一行";
                continue;
            }

            counts.TryGetValue(name, out (int Reads, int Writes) count);
            int refs = count.Reads + count.Writes;
            if (refs == 0) unused++;
            string origin = row.Origin.Length == 0 ? "手动创建" : row.Origin;
            row.OriginText.Text = refs > 0 ? $"{origin} · 引用 {refs} 处" : origin;
            row.OriginText.ToolTip = refs == 0
                ? "还没有步骤用到它"
                : $"被 {refs} 处步骤引用（{count.Writes} 处写入 · {count.Reads} 处读取）";
            row.Host.ToolTip = "来源：" + origin +
                (refs == 0 ? "\n还没有步骤用到它" : $"\n被 {refs} 处步骤引用（{count.Writes} 处写入 · {count.Reads} 处读取）");
        }

        CleanVariablesButton.Content = unused > 0 ? $"清理无引用（{unused}）" : "清理无引用";
        CleanVariablesButton.IsEnabled = unused > 0;
    }

    /// <summary>
    /// 一次扫描算出所有变量在步骤里的读写次数：<b>写入</b> = <see cref="Step.Out"/> 映射 / 设置变量目标，
    /// <b>读取</b> = 参数文本里的 <c>${名}</c>、变量取值。以前每个变量各扫一遍步骤（变量一多就卡）。
    /// </summary>
    private Dictionary<string, (int Reads, int Writes)> ReferenceCounts()
    {
        var counts = new Dictionary<string, (int Reads, int Writes)>(StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(
            _variables.Select(v => v.Name.Text.Trim()).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        if (known.Count == 0) return counts;

        foreach (Step step in AllStepsFlat())
        {
            foreach (var write in VariableWrites.Of(step)) Bump(write.Name, writes: true);

            // Raw 参数（代码 / 注释）里的 ${…} 是字面内容，不算变量引用。
            StepRegistry.Default.TryGet(step.Unit, out var unit);
            foreach (var pair in step.In)
            {
                InputSpec? input = unit == null
                    ? null
                    : unit.Spec.Inputs.FirstOrDefault(i =>
                        string.Equals(i.Key, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (input?.Raw == true) continue;
                CollectArg(pair.Value);
            }

            CollectConditions(step.When);
            foreach (Branch branch in step.Elif) CollectConditions(branch.When);
        }

        return counts;

        void Bump(string? name, bool writes)
        {
            string key = (name ?? "").Trim();
            if (key.Length == 0 || !known.Contains(key)) return;

            counts.TryGetValue(key, out (int Reads, int Writes) count);
            counts[key] = writes
                ? (count.Reads, count.Writes + 1)
                : (count.Reads + 1, count.Writes);
        }

        void CollectArg(StepArg? arg)
        {
            if (arg == null) return;
            switch (arg.Kind)
            {
                case StepArgKind.literal:
                    CollectValue(arg.Literal);
                    break;
                case StepArgKind.variable:
                    Bump(PathBase(arg.VariablePath), writes: false);
                    break;
            }
        }

        void CollectValue(Value value)
        {
            switch (value.Kind)
            {
                case ValueKind.text:
                    foreach (string path in TemplatePaths(value.AsText()))
                        Bump(PathBase(path), writes: false);
                    break;
                case ValueKind.list:
                    foreach (Value item in value.Items) CollectValue(item);
                    break;
                case ValueKind.@object:
                    foreach (var pair in value.Members) CollectValue(pair.Value);
                    break;
            }
        }

        void CollectConditions(ConditionSet set)
        {
            foreach (ConditionRow row in set.Rows)
            {
                CollectArg(row.Left);
                CollectArg(row.Right);
            }
        }
    }

    /// <summary>变量名在步骤里的引用次数；删除变量前的一次性提示用。</summary>
    private (int Reads, int Writes) ReferenceStats(string name) =>
        ReferenceCounts().TryGetValue((name ?? "").Trim(), out (int Reads, int Writes) count)
            ? count
            : (0, 0);

    // ============ 改名同步 ============

    /// <summary>
    /// 把步骤里对 <paramref name="oldName"/> 的引用改成 <paramref name="newName"/>：
    /// 输出映射、<c>${旧名}</c>（含 <c>旧名.成员</c> / <c>旧名[0]</c>）、变量取值。返回改动处数。
    /// </summary>
    private int RenameReferences(string oldName, string newName)
    {
        if (oldName.Length == 0 || newName.Length == 0) return 0;

        int count = 0;
        foreach (Step step in AllStepsFlat()) RenameInStep(step, oldName, newName, ref count);
        if (count > 0) SetStatus($"变量改名：{oldName} → {newName}，同步 {count} 处引用", hint: true);
        return count;
    }

    private static void RenameInStep(Step step, string oldName, string newName, ref int count)
    {
        foreach (string key in step.Out.Keys.ToList())
        {
            if (!NameEquals(step.Out[key], oldName)) continue;
            step.Out[key] = newName;
            count++;
        }

        // 并行分支的输出映射：`out.父变量=分支变量`。两个方向都可能被改：
        // 键是合并到的父变量，值是分支里写的变量；只改一端会留下取不到或写不进的结果。
        foreach (ParallelBranch branch in step.Branches)
        {
            foreach (string key in branch.Out.Keys.ToList())
            {
                string value = branch.Out[key] ?? "";
                string newKey = NameEquals(key, oldName) ? newName : key;
                string newValue = NameEquals(value, oldName) ? newName : value;
                if (string.Equals(key, newKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(value, newValue, StringComparison.Ordinal)) continue;

                branch.Out.Remove(key);
                branch.Out[newKey] = newValue;
                count++;
            }
        }

        // 「设置变量」的目标名藏在参数里，也要跟着改（否则变量表改名后那一步会写进不存在的名字）。
        count += VariableWrites.RenameTarget(step, oldName, newName);

        foreach (string key in step.In.Keys.ToList())
            step.In[key] = RenameArg(step.In[key], oldName, newName, ref count);

        RenameConditionSet(step.When, oldName, newName, ref count);
        foreach (Branch branch in step.Elif) RenameConditionSet(branch.When, oldName, newName, ref count);
    }

    private static void RenameConditionSet(ConditionSet set, string oldName, string newName, ref int count)
    {
        foreach (ConditionRow row in set.Rows)
        {
            if (row.Left != null) row.Left = RenameArg(row.Left, oldName, newName, ref count);
            if (row.Right != null) row.Right = RenameArg(row.Right, oldName, newName, ref count);
        }
    }

    /// <summary>把一个参数里对旧变量名的引用改掉（字面量里的 <c>${旧名}</c> / 变量取值）。</summary>
    private static StepArg RenameArg(StepArg arg, string oldName, string newName, ref int count)
    {
        switch (arg.Kind)
        {
            case StepArgKind.literal:
            {
                Value renamed = RenameValue(arg.Literal, oldName, newName, ref count);
                return ReferenceEquals(renamed, arg.Literal) ? arg : StepArg.FromValue(renamed);
            }

            case StepArgKind.variable:
            {
                string path = RenamePath(arg.VariablePath, oldName, newName);
                return string.Equals(path, arg.VariablePath, StringComparison.Ordinal)
                    ? arg
                    : StepArg.FromVar(path);
            }

            default:
                return arg;
        }
    }

    private static Value RenameValue(Value value, string oldName, string newName, ref int count)
    {
        switch (value.Kind)
        {
            case ValueKind.text:
                return RenameTextValue(value, oldName, newName, ref count);

            case ValueKind.list:
            {
                var items = new List<Value>(value.Items.Count);
                foreach (Value item in value.Items)
                    items.Add(RenameValue(item, oldName, newName, ref count));
                return Value.FromList(items);
            }

            case ValueKind.@object:
            {
                var members = new List<KeyValuePair<string, Value>>(value.Members.Count);
                foreach (var pair in value.Members)
                    members.Add(new KeyValuePair<string, Value>(
                        pair.Key, RenameValue(pair.Value, oldName, newName, ref count)));
                return Value.FromObject(members);
            }

            default:
                return value;
        }
    }

    private static Value RenameTextValue(Value value, string oldName, string newName, ref int count)
    {
        string renamed = RenameInText(value.AsText(), oldName, newName, out int hits);
        count += hits;
        return hits == 0 ? value : Value.FromText(renamed);
    }

    /// <summary>把文本里的 <c>${旧名…}</c> 换成 <c>${新名…}</c>；<c>$$</c> 转义的写法不动。</summary>
    private static string RenameInText(string text, string oldName, string newName, out int hits)
    {
        hits = 0;
        if (text.IndexOf("${", StringComparison.Ordinal) < 0) return text;

        var sb = new System.Text.StringBuilder(text.Length + 8);
        int i = 0;
        while (i < text.Length)
        {
            int start = text.IndexOf("${", i, StringComparison.Ordinal);
            if (start < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            int end = text.IndexOf('}', start + 2);
            if (end < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            bool escaped = start > 0 && text[start - 1] == '$';
            string inner = text[(start + 2)..end];
            bool hit = !escaped && NameEquals(PathBase(inner), oldName);
            if (hit) hits++;

            sb.Append(text, i, start - i);
            sb.Append("${");
            sb.Append(hit ? RenamePath(inner, oldName, newName) : inner);
            sb.Append('}');
            i = end + 1;
        }

        return sb.ToString();
    }

    /// <summary>只换路径的第一段（变量名），<c>a.b[0]</c> → <c>new.b[0]</c>；保留前后的空白。</summary>
    private static string RenamePath(string path, string oldName, string newName)
    {
        string trimmed = path.Trim();
        if (trimmed.Length == 0) return path;

        string baseName = PathBase(trimmed);
        if (!NameEquals(baseName, oldName)) return path;

        int lead = path.Length - path.TrimStart().Length;
        int tail = path.Length - path.TrimEnd().Length;
        return path[..lead] + newName + trimmed[baseName.Length..]
            + (tail == 0 ? "" : path[(path.Length - tail)..]);
    }

    // ============ 变量引用的小工具 ============

    private static bool NameEquals(string? a, string b) =>
        string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>a.b[0]</c> 的第一段（变量名本身）。</summary>
    private static string PathBase(string? path)
    {
        string trimmed = (path ?? "").Trim();
        int cut = trimmed.IndexOfAny(new[] { '.', '[' });
        return (cut < 0 ? trimmed : trimmed[..cut]).Trim();
    }

    /// <summary>文本里出现的 <c>${…}</c> 路径（<c>$$</c> 转义的不算）。</summary>
    private static IEnumerable<string> TemplatePaths(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;

        int i = 0;
        while (i < text.Length)
        {
            int start = text.IndexOf("${", i, StringComparison.Ordinal);
            if (start < 0) yield break;

            int end = text.IndexOf('}', start + 2);
            if (end < 0) yield break;

            bool escaped = start > 0 && text[start - 1] == '$';
            if (!escaped) yield return text[(start + 2)..end];
            i = end + 1;
        }
    }

    /// <summary>
    /// 补输出变量推到空闲（上万步时要遍历所有步骤）：小动作照旧当场补，行为不变。
    /// </summary>
    private void SyncOutputVariablesSoon(int totalSteps)
    {
        if (totalSteps <= 2000)
        {
            _variablesTimer?.Stop();
            EnsureOutputVariables();
            return;
        }

        if (_variablesTimer == null)
        {
            _variablesTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200),
            };
            _variablesTimer.Tick += (_, _) =>
            {
                _variablesTimer.Stop();
                EnsureOutputVariables();
            };
        }

        _variablesTimer.Stop();
        _variablesTimer.Start();
    }

    /// <summary>
    /// 步骤写出、还没声明的变量补进变量表（输出映射 + 设置变量的目标名，见 <see cref="VariableWrites"/>）；
    /// 类型取动作单元声明（旧版本一律登记成文本，那是错的）。已在表里的只校正「类型没被用户改过」的行；
    /// 来源写进行提示，方便看出这个变量是谁写的。
    /// </summary>
    private void EnsureOutputVariables()
    {
        var known = new Dictionary<string, VariableRowUi>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _variables)
        {
            string key = row.Name.Text.Trim();
            if (key.Length > 0) known.TryAdd(key, row);
        }

        // 步骤 → 行只建一次：以前每步都 _rows.FirstOrDefault（折叠块一多就是 O(步骤²)）。
        var rowOf = new Dictionary<Step, StepRow>(ReferenceEqualityComparer.Instance);
        foreach (StepRow row in _rows)
            if (row.Step != null) rowOf[row.Step] = row;

        _variableRowsBuilding++;
        try
        {
            foreach (Step step in AllStepsFlat())
            {
                rowOf.TryGetValue(step, out StepRow? stepRow);
                string where = stepRow == null
                    ? StepSummary.Title(step)
                    : $"第 {stepRow.Number} 步 · {stepRow.Title}";

                // 输出映射 + 设置变量的目标名（两条写变量的路都要看，见 VariableWrites）。
                foreach (var write in VariableWrites.Of(step))
                {
                    string key = write.TrimmedName;
                    if (key.Length == 0) continue;

                    ValueKind? declared = write.IsOutput ? OutputType(step, write.Key) : null;
                    string origin = write.IsOutput
                        ? $"{where}（输出 {write.Key}）"
                        : $"{where} → {key}";

                    if (known.TryGetValue(key, out var existing))
                    {
                        if (existing.AutoType && declared != null) SelectKind(existing.Type, declared.Value);
                        if (existing.Origin.Length == 0) existing.Origin = origin;
                        continue;
                    }

                    known[key] = AddVariableRow(key, declared ?? ValueKind.text, null,
                        VariableDirection.local, origin, autoType: true);
                }
            }
        }
        finally
        {
            _variableRowsBuilding--;
        }

        RefreshVariableTips();
    }

    /// <summary>某个步骤的某个输出键声明了什么类型（子动作按它的输出变量声明）。</summary>
    private ValueKind? OutputType(Step step, string key)
    {
        if (step.Unit == "sub.run")
        {
            string id = step.In.TryGetValue("subAction", out var arg) ? arg.Literal.AsText() : "";
            var def = ActionValidator.LocalResolver(_program)(id);
            return def?.Variables.FirstOrDefault(v =>
                string.Equals(v.Key, key, StringComparison.OrdinalIgnoreCase))?.Type;
        }

        if (!StepRegistry.Default.TryGet(step.Unit, out var unit)) return null;
        return unit.Spec.Outputs.FirstOrDefault(o =>
            string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))?.Type;
    }

    /// <summary>程序化改类型（不把它当成「用户改过」）。</summary>
    private void SelectKind(ComboBox combo, ValueKind kind)
    {
        if (combo.ItemsSource is not List<KindChoice> items) return;
        var match = items.FirstOrDefault(k => k.Kind == kind);
        if (match == null || ReferenceEquals(combo.SelectedItem, match)) return;

        _syncingKinds = true;
        try { combo.SelectedItem = match; }
        finally { _syncingKinds = false; }
    }

    /// <summary>
    /// 变量表 → 声明列表。
    /// <paramref name="tolerant"/> = true 时「默认值填错」不弹框、按类型给空值
    /// （自动存盘用：一个填错的默认值不该让整份副本丢掉）。
    /// </summary>
    private List<VariableDef>? ReadVariables(bool tolerant = false) =>
        ReadVariablesCore(tolerant, quiet: false, out _);

    /// <summary>切走自动保存用：校验变量默认值失败时只返回错误文案，不弹模态框。</summary>
    private List<VariableDef>? ReadVariablesForAutoSave(out string? problem) =>
        ReadVariablesCore(tolerant: false, quiet: true, out problem);

    private List<VariableDef>? ReadVariablesCore(bool tolerant, bool quiet, out string? problem)
    {
        problem = null;
        // 变量表可能还在等上一帧的重建（刚切完目标就按了确定 / 试运行）：先补上。
        EnsureTargetUiLoaded();

        var list = new List<VariableDef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _variables)
        {
            string key = row.Name.Text.Trim();
            if (key.Length == 0 || !seen.Add(key)) continue;

            ValueKind kind = (row.Type.SelectedItem as KindChoice)?.Kind ?? ValueKind.text;

            // 列表 / 对象的默认值以前在这里被直接丢掉（列表只能永远是空的）。
            // 现在按类型解析；填错就提示并拦住保存，不静默丢值。
            if (!ListText.TryParseDefault(kind, row.Default.Text, out Value? value, out string error))
            {
                if (!tolerant)
                {
                    problem = $"「{key}」的默认值填得不对：\n{error}";
                    if (!quiet)
                    {
                        ConfirmDialog.Info(this, "变量默认值", problem);
                        row.Default.Focus();
                        row.Default.SelectAll();
                    }
                    return null;
                }

                // 自动存盘：原样留着用户填的文本（下次恢复能看见自己写了什么），
                // 真正保存时照样会被拦下来重新填。
                value = Value.FromText(row.Default.Text ?? "");
            }

            VariableDef? existing = _program.Variables
                .FirstOrDefault(v => string.Equals((v.Key ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase));

            VariableDirection direction = (row.Direction?.SelectedItem as DirectionChoice)?.Direction
                ?? VariableDirection.local;
            bool subActionInput = _isSubAction && direction == VariableDirection.input;

            list.Add(new VariableDef
            {
                Key = key,
                Type = kind,
                Default = value,
                Direction = direction,
                // 动作变量的显示名 / 选项 / 多行没有编辑框（AI 写的、脚本动作同步来的、文件里手写的有），
                // 保存时别把它们抹掉；子动作输入在这张表里编辑必填与说明。
                Label = existing?.Label ?? "",
                Description = _isSubAction
                    ? (row.Description?.Text ?? "").Trim()
                    : existing?.Description ?? "",
                Options = existing?.Options ?? "",
                MultiLine = existing?.MultiLine ?? false,
                Required = _isSubAction
                    ? subActionInput && row.Required?.IsChecked == true
                    : existing?.Required ?? false,
            });
        }

        return list;
    }
}
