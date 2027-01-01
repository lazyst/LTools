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
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 步骤列表 / 工具箱 / 增删改
/// </summary>
public partial class ActionEditorWindow
{
    // ============ 步骤列表 ============

    /// <summary>被折叠的块（如果 / 循环 / 并行 / 步骤组）。按步骤对象记，重建列表后仍然有效；只在本次编辑期间有效。</summary>
    private readonly HashSet<Step> _collapsed = new();

    private void ReloadRows(Step? select = null, bool refreshIssues = true)
    {
        // 多选：按步骤引用记住选中项，重建列表后恢复（不传 select 时保留当前多选）
        List<Step> keep = select != null
            ? new List<Step> { select }
            : SelectedRows().Select(r => r.Step!).ToList();

        // 行对象很便宜（摘要 / 片段 / chips 都是延迟算），先建一份新表，再和现有行做最小差异。
        var next = new List<StepRow>(_rows.Count + 8);
        // 行号与引擎 / 轨迹共用 StepLocator：折叠、禁用都不影响号，子步骤顺序只有一套。
        IReadOnlyDictionary<Step, int> numbers = StepLocator.Numbers(_program.Steps);
        Walk(_program.Steps, 0, numbers, Array.Empty<Brush>(), next);

        // 行首标记（缺必填参数 / 找不到子动作…）随结构变化刷新：小动作当场算，
        // 上万步时排到空闲（整表校验几十毫秒，别压在每次点击 / 保存上）。
        if (refreshIssues) RefreshIssuesSoon(numbers.Count);

        // 只增删改真正变化的那一段：不重置 ItemsSource，已实化的容器不会被整批扔掉重建。
        ApplyRowDiff(next);

        int total = numbers.Count;
        _stepCount = total;
        bool empty = total == 0;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        StepCountText.Text = empty ? "" : $"{total} 步";

        // 空动作：中间给几条起步模板（插进来就是普通步骤，之后照常改）
        TemplatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) BuildTemplatePanel();

        StepList.SelectedItems.Clear();
        StepRow? first = null;
        foreach (Step step in keep)
        {
            var target = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, step));
            if (target == null) continue;
            StepList.SelectedItems.Add(target);
            first ??= target;
        }
        if (first != null) StepList.ScrollIntoView(first);

        UpdateMacroPanel();
        SyncOutputVariablesSoon(numbers.Count);
    }

    /// <summary>
    /// 一步原地更新后只刷新这一行（不重建整张表：上万步时省掉一次全表扫描 + 重新实化）。
    /// 步骤对象与分支列表都没换，子步骤行原样保留；行号也不会变。
    /// 按步骤**引用**记住当前选中项再恢复：自动保存刷新行对象时不能把用户刚点的新步骤
    /// 强行选回正在保存的那一步。
    /// </summary>
    private void RefreshStepRow(Step step)
    {
        // 替换行对象会让 ListBox 丢掉 / 重置选中项：先按 Step 引用记下当前选中。
        List<Step> selected = StepList.SelectedItems.OfType<StepRow>()
            .Where(r => r.Step != null)
            .Select(r => r.Step!)
            .ToList();

        StepRow? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, step));
        if (row == null)
        {
            // 行此刻不在列表里（例如所在块被折叠）：整表重建，再按原选中恢复。
            ReloadRows();
            RestoreStepSelection(selected);
            return;
        }

        int at = _rows.IndexOf(row);
        int number = int.TryParse(row.Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed : 0;

        // 标记先算：新行一进列表就可能被实化并读 IssueMark。
        RefreshIssuesSoon(_stepCount);

        var fresh = MakeRow(step, row.Owner!, row.Index, row.Depth, number, row.Rails,
            row.HasChildren, row.IsCollapsed);
        _rows[at] = fresh;
        RestoreStepSelection(selected);

        SyncOutputVariablesSoon(_stepCount);
        UpdateMacroPanel();
    }

    /// <summary>
    /// 刷新行后把 StepList 选中项按步骤引用还原（旧行换成新行，其余按引用重新找回）。
    /// 只增删有变化的项，不清空重选：没被刷新的选中行连焦点一起原样留着。
    /// </summary>
    private void RestoreStepSelection(List<Step> selected)
    {
        var desired = new List<StepRow>(selected.Count);
        foreach (Step kept in selected)
        {
            StepRow? target = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, kept));
            if (target != null && !desired.Contains(target)) desired.Add(target);
        }

        foreach (StepRow stale in StepList.SelectedItems.OfType<StepRow>()
                     .Where(r => r.Step != null && !desired.Contains(r)).ToList())
            StepList.SelectedItems.Remove(stale);
        foreach (StepRow target in desired)
        {
            if (!StepList.SelectedItems.Contains(target))
                StepList.SelectedItems.Add(target);
        }
    }

    /// <summary>整张表里一共有多少步（标记行不算）；快速追加时靠它给步号。</summary>
    private int _stepCount;

    /// <summary>
    /// 往根列表末尾追加一步：只建这一步的行，不重建整张表（连点添加的常态路径）。
    /// 步号接在最后，后面的行不存在，所以已实化的行都不用刷新。
    /// </summary>
    private void AppendRootStep(Step step, int index)
    {
        var rows = new List<StepRow>(4);
        int number = _stepCount + 1;
        var numbers = new Dictionary<Step, int> { [step] = number };

        // 先把标记算好再建行：行一进列表就可能被实化并读 IssueMark，晚了会读到空的旧值。
        RefreshIssuesSoon(number);

        BuildStepRows(_program.Steps, index, 0, numbers, Array.Empty<Brush>(), rows);

        foreach (StepRow row in rows) _rows.Add(row);

        _stepCount = number;
        StepCountText.Text = $"{number} 步";
        EmptyHint.Visibility = Visibility.Collapsed;
        TemplatePanel.Visibility = Visibility.Collapsed;

        StepList.SelectedItems.Clear();
        StepList.SelectedItems.Add(rows[0]);
        StepList.ScrollIntoView(rows[0]);

        SyncOutputVariablesSoon(number);
        UpdateMacroPanel();
    }

    /// <summary>
    /// 把新表最小差异地写进 <see cref="_rows"/>：前后相同的两段直接复用，
    /// 只对中间变化段做 Insert / Remove（行号与下标就地同步）。
    /// </summary>
    private void ApplyRowDiff(List<StepRow> next)
    {
        if (StepList.ItemsSource == null)
        {
            // 第一次挂源：先填后挂，避免 1 万次集合通知各触发一次重排。
            _rows.Clear();
            foreach (StepRow row in next) _rows.Add(row);
            StepList.ItemsSource = _rows;
            return;
        }

        int oldCount = _rows.Count;
        int p = 0;
        int max = Math.Min(oldCount, next.Count);
        while (p < max && SameRow(_rows[p], next[p])) p++;

        int oldEnd = oldCount;
        int newEnd = next.Count;
        while (oldEnd > p && newEnd > p && SameRow(_rows[oldEnd - 1], next[newEnd - 1]))
        {
            oldEnd--;
            newEnd--;
        }

        // 大改（撤销 / 换目标）：整表换掉比逐条通知便宜。
        if (oldEnd - p + (newEnd - p) > 300)
        {
            StepList.ItemsSource = null;
            _rows.Clear();
            foreach (StepRow row in next) _rows.Add(row);
            StepList.ItemsSource = _rows;
            return;
        }

        for (int i = oldEnd - 1; i >= p; i--) _rows.RemoveAt(i);
        for (int i = p; i < newEnd; i++) _rows.Insert(i, next[i]);

        for (int i = 0; i < p; i++) SyncRow(_rows[i], next[i]);
        for (int i = newEnd; i < _rows.Count; i++) SyncRow(_rows[i], next[i]);
    }

    /// <summary>两行是不是「同一条」（行号 / 下标会变，不算差异）。</summary>
    private static bool SameRow(StepRow a, StepRow b) =>
        ReferenceEquals(a.Step, b.Step)
        && ReferenceEquals(a.Owner, b.Owner)
        && a.Depth == b.Depth
        && a.IsMarker == b.IsMarker
        && a.IsPlaceholder == b.IsPlaceholder
        && ReferenceEquals(a.Branch, b.Branch)
        && ReferenceEquals(a.Parallel, b.Parallel)
        && a.IsCollapsed == b.IsCollapsed
        && a.HasChildren == b.HasChildren
        && string.Equals(a.MarkerText, b.MarkerText, StringComparison.Ordinal);

    /// <summary>复用的行：同步可变字段；内容缓存作废（就地改过的步骤也能刷新）。</summary>
    private static void SyncRow(StepRow live, StepRow fresh)
    {
        live.Index = fresh.Index;
        live.Number = fresh.Number;
        live.InvalidateContent();
    }

    private void Walk(List<Step> list, int depth, IReadOnlyDictionary<Step, int> numbers,
        IReadOnlyList<Brush> rails, List<StepRow> into)
    {
        for (int i = 0; i < list.Count; i++) BuildStepRows(list, i, depth, numbers, rails, into);
    }

    /// <summary>给 <paramref name="list"/> 的第 <paramref name="i"/> 步建行（块还会带空占位 / 结束标记）。</summary>
    private void BuildStepRows(List<Step> list, int i, int depth,
        IReadOnlyDictionary<Step, int> numbers, IReadOnlyList<Brush> rails, List<StepRow> into)
    {
        Step step = list[i];

        BodyKind body = SpecOf(step)?.Body ?? BodyKind.none;
        bool hasChildren = body != BodyKind.none
            && (step.Body.Count + step.Then.Count + step.Else.Count + step.Elif.Count
                + step.Branches.Count > 0 || body == BodyKind.branches);
        bool collapsed = hasChildren && _collapsed.Contains(step);

        FlowKind kind = FlowPalette.KindOf(step.Unit);
        Brush ownRail = FlowPalette.RailBrush(kind);

        into.Add(MakeRow(step, list, i, depth,
            numbers.TryGetValue(step, out int number) ? number : 0,
            rails, hasChildren, collapsed));

        if (body == BodyKind.none) return;

        // 折叠的块不占行，但步号由定位器算好，后面的号不会因为折叠而变化。
        if (collapsed) return;

        var childRails = new List<Brush>(rails) { ownRail };

        if (body == BodyKind.thenElse)
        {
            AddBranch(step.Then, depth + 1, "真分支为空 · 选中这一行后从左侧添加",
                numbers, childRails, into);
            for (int b = 0; b < step.Elif.Count; b++)
            {
                Branch branch = step.Elif[b];
                string condition = branch.When.IsEmpty
                    ? "" : StepSummary.ConditionText(branch.When);
                string marker = condition.Length == 0
                    ? $"否则如果 {b + 1}（未设置条件）" : $"否则如果 {condition}";
                into.Add(MarkerRow(marker, depth, branch.Steps, 0, branch, step,
                    rails: rails, connected: true, connectorBrush: ownRail,
                    segments: StepSummary.ElseSegments(
                        condition.Length == 0 ? $"否则如果 {b + 1}" : "否则如果", branch.When)));
                AddBranch(branch.Steps, depth + 1, "这一支为空 · 选中这一行后从左侧添加",
                    numbers, childRails, into);
            }
            into.Add(MarkerRow("否则", depth, step.Else, 0,
                rails: rails, connected: true, connectorBrush: ownRail,
                segments: StepSummary.ClosingSegments("否则", strong: true)));
            AddBranch(step.Else, depth + 1, "假分支为空 · 选中这一行后从左侧添加",
                numbers, childRails, into);
            into.Add(MarkerRow("结束如果", depth, list, i + 1,
                rails: rails, connected: true, closing: true, connectorBrush: ownRail,
                segments: StepSummary.ClosingSegments("结束如果")));
        }
        else if (body == BodyKind.body)
        {
            AddBranch(step.Body, depth + 1, "循环体为空 · 选中这一行后从左侧添加",
                numbers, childRails, into);
            into.Add(MarkerRow("结束循环", depth, list, i + 1,
                rails: rails, connected: true, closing: true, connectorBrush: ownRail,
                segments: StepSummary.ClosingSegments("结束循环")));
        }
        else if (body == BodyKind.group)
        {
            AddBranch(step.Body, depth + 1, "分组为空 · 选中这一行后从左侧添加",
                numbers, childRails, into);
            into.Add(MarkerRow("结束分组", depth, list, i + 1,
                rails: rails, connected: true, closing: true, connectorBrush: ownRail,
                segments: StepSummary.ClosingSegments("结束分组")));
        }
        else if (body == BodyKind.branches)
        {
            if (step.Branches.Count == 0)
            {
                // 没有分支时这一行只是提示；选中后从工具箱加步骤，落在并行步骤之后（不落到动作末尾）。
                into.Add(MarkerRow("还没有分支 · 用行内「＋」或右键加一支", depth + 1,
                    list, i + 1, parallelOwner: step, rails: childRails,
                    segments: StepSummary.PlaceholderSegments("还没有分支 · 用行内「＋」或右键加一支")));
            }
            else
            {
                for (int b = 0; b < step.Branches.Count; b++)
                {
                    ParallelBranch branch = step.Branches[b];
                    string name = (branch.Name ?? "").Trim();
                    string title = name.Length == 0 ? $"分支 {b + 1}（未命名）" : $"分支「{name}」";
                    List<string> outputs = branch.Out
                        .Where(pair => !string.IsNullOrWhiteSpace(pair.Key)
                                       && !string.IsNullOrWhiteSpace(pair.Value))
                        .Select(pair => ParallelBranchOut.Line(pair.Key, pair.Value))
                        .ToList();
                    if (outputs.Count > 0) title += " · 输出 " + string.Join("、", outputs);
                    into.Add(MarkerRow(title, depth, branch.Steps, 0,
                        parallel: branch, parallelOwner: step,
                        rails: rails, connected: true, connectorBrush: ownRail,
                        segments: StepSummary.BranchSegments(name, b + 1, outputs)));
                    AddBranch(branch.Steps, depth + 1, "这一支为空 · 选中这一行后从左侧添加",
                        numbers, childRails, into);
                }
            }
            into.Add(MarkerRow("结束并行", depth, list, i + 1,
                rails: rails, connected: true, closing: true, connectorBrush: ownRail,
                segments: StepSummary.ClosingSegments("结束并行")));
        }
    }

    /// <summary>一个块里一共有多少个子步骤（折叠摘要「已折叠 N 步」用；步号由定位器算）。</summary>
    internal static int DescendantCount(Step step) =>
        step.Then.Sum(s => 1 + DescendantCount(s))
        + step.Else.Sum(s => 1 + DescendantCount(s))
        + step.Elif.Sum(b => b.Steps.Sum(s => 1 + DescendantCount(s)))
        + step.Body.Sum(s => 1 + DescendantCount(s))
        + step.Branches.Sum(b => b.Steps.Sum(s => 1 + DescendantCount(s)));

    private void AddBranch(List<Step> branch, int depth, string emptyHint,
        IReadOnlyDictionary<Step, int> numbers, IReadOnlyList<Brush> rails, List<StepRow> into)
    {
        if (branch.Count == 0)
            into.Add(MarkerRow(emptyHint, depth, branch, 0, rails: rails,
                segments: StepSummary.PlaceholderSegments(emptyHint), placeholder: true));
        else
            Walk(branch, depth, numbers, rails, into);
    }

    private StepRow MakeRow(Step step, List<Step> owner, int index, int depth, int number,
        IReadOnlyList<Brush> rails, bool hasChildren = false, bool collapsed = false)
    {
        UnitSpec? spec = SpecOf(step);
        string title = spec?.Name ?? step.Unit;
        bool isComment = spec?.EditorOnly == true;
        bool isBlock = spec != null && spec.Body != BodyKind.none;
        FlowKind flow = FlowPalette.KindOf(step.Unit);
        bool isControl = flow == FlowKind.control && !isBlock;

        // 摘要 / 片段 / chips / 问题标记都是延迟算的（虚拟化列表只会读实化行）。
        return new StepRow
        {
            Step = step,
            Owner = owner,
            Index = index,
            Depth = depth,
            Number = number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "",
            Title = title,
            IsBlock = isBlock,
            IsComment = isComment,
            IsFlowControl = isControl,
            FlowKind = flow,
            FlowBrush = FlowPalette.KeywordBrush(flow),
            RowTintBrush = isBlock ? FlowPalette.TintBrush(flow) : Brushes.Transparent,
            Rails = rails,
            HasChildren = hasChildren,
            IsCollapsed = collapsed,
            CanAddElif = spec?.Body == BodyKind.thenElse,
            CanAddParallel = spec?.Body == BodyKind.branches,
            Host = this,
            Program = _program,
            ActionProgram = _actionProgram,
        };
    }

    /// <summary>行内「＋」：给「如果」加一路「否则如果」，给「并行」加一支；加完直接编辑。</summary>
    private void AddElif_Click(object sender, RoutedEventArgs e)
    {
        StepRow? row = RowOf(sender);
        if (row?.Step == null) return;

        BodyKind? body = SpecOf(row.Step)?.Body;
        if (body == BodyKind.branches) AddParallelBranch(row.Step);
        else AddElif(row.Step);
    }

    /// <summary>折叠箭头：收起 / 展开这一块（子步骤不占行，选中项与滚动位置尽量保留）。</summary>
    private void FoldToggle_Click(object sender, RoutedEventArgs e)
    {
        StepRow? row = RowOf(sender);
        if (row?.Step != null) ToggleFold(row.Step);
    }

    private void ToggleFold(Step step)
    {
        if (!_collapsed.Remove(step)) _collapsed.Add(step);
        ReloadRows();
    }

    private void CollapseAll()
    {
        foreach (Step step in AllStepsFlat())
            if (step.Body.Count + step.Then.Count + step.Else.Count
                + step.Elif.Sum(b => b.Steps.Count)
                + step.Branches.Sum(b => b.Steps.Count) > 0) _collapsed.Add(step);
        ReloadRows();
    }

    private void ExpandAll()
    {
        _collapsed.Clear();
        ReloadRows();
    }

    /// <summary>
    /// 按执行顺序列出全部步骤（**含已折叠块里的**）与它的祖先链。
    /// 搜索定位要用祖先链自动展开，变量引用统计不能漏掉折叠块。
    /// </summary>
    private List<(Step Step, List<Step> Ancestors)> AllSteps()
    {
        var list = new List<(Step, List<Step>)>();
        CollectAll(_program.Steps, new List<Step>(), list);
        return list;
    }

    /// <summary>按执行顺序列出全部步骤（含折叠块），不复制祖先链：引用统计 / 自动补变量用。</summary>
    private IEnumerable<Step> AllStepsFlat()
    {
        foreach (Step step in _program.Steps)
            foreach (Step item in step.SelfAndDescendants())
                yield return item;
    }

    private static void CollectAll(List<Step> steps, List<Step> ancestors,
        List<(Step Step, List<Step> Ancestors)> into)
    {
        foreach (Step step in steps)
        {
            into.Add((step, new List<Step>(ancestors)));
            ancestors.Add(step);
            CollectAll(step.Then, ancestors, into);
            foreach (Branch branch in step.Elif) CollectAll(branch.Steps, ancestors, into);
            CollectAll(step.Else, ancestors, into);
            CollectAll(step.Body, ancestors, into);
            foreach (ParallelBranch branch in step.Branches) CollectAll(branch.Steps, ancestors, into);
            ancestors.RemoveAt(ancestors.Count - 1);
        }
    }

    /// <summary>
    /// 标记行（否则 / 结束如果 / 结束循环）：<c>Owner</c> / <c>Index</c> 决定「选中这一行再加步骤」落到哪里——
    /// 「否则」= 假分支开头，「结束如果」「结束循环」= 这一块之后的下一行。
    /// </summary>
    private static StepRow MarkerRow(string text, int depth, List<Step>? owner = null, int index = 0,
        Branch? branch = null, Step? branchOwner = null,
        ParallelBranch? parallel = null, Step? parallelOwner = null,
        IReadOnlyList<StepSegment>? segments = null,
        IReadOnlyList<Brush>? rails = null,
        bool connected = false,
        bool closing = false,
        Brush? connectorBrush = null,
        bool placeholder = false) => new()
    {
        Depth = depth,
        IsMarker = true,
        IsPlaceholder = placeholder,
        MarkerText = text,
        MarkerSegments = segments ?? Array.Empty<StepSegment>(),
        Rails = rails ?? Array.Empty<Brush>(),
        MarkerConnected = connected,
        MarkerClosing = closing,
        MarkerConnectorBrush = connectorBrush ?? Brushes.Transparent,
        Owner = owner,
        Index = index,
        Branch = branch,
        BranchOwner = branchOwner,
        Parallel = parallel,
        ParallelOwner = parallelOwner,
    };

    private StepRow? SelectedRow() => StepList.SelectedItem as StepRow;

    /// <summary>当前选中的所有步骤行（按列表顺序）；标记行 / 空分支占位行不算。</summary>
    private List<StepRow> SelectedRows() =>
        StepList.SelectedItems.OfType<StepRow>()
            .Where(r => r.Step != null && r.Owner != null)
            .OrderBy(r => _rows.IndexOf(r))
            .ToList();

    private static UnitSpec? SpecOf(Step step) =>
        StepRegistry.Default.TryGet(step.Unit, out var unit) ? unit.Spec : null;

    /// <summary>新步骤插到哪里：选中行之后 / 空分支占位处 / 末尾。</summary>
    private (List<Step> List, int Index, int Depth) InsertionTarget()
    {
        // 拖 / 点工具箱时可能刚切完目标，步骤行还没换过来：先补上再按选中行算位置。
        EnsureTargetUiLoaded();

        StepRow? row = SelectedRow();
        if (row?.Owner != null)
        {
            int index = row.Step != null ? row.Index + 1 : row.Index;
            return (row.Owner, Math.Clamp(index, 0, row.Owner.Count), row.Depth);
        }

        return (_program.Steps, _program.Steps.Count, 0);
    }

    private IEnumerable<string> VariableNames() =>
        _variables.Select(v => v.Name.Text.Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>带类型与来源的变量表：参数框的 ▾ 菜单据此显示「文本 · 第 2 步写」。</summary>
    private IReadOnlyList<VariableInfo> VariableInfos() =>
        _variables
            .Select(v => new
            {
                Name = v.Name.Text.Trim(),
                Kind = (v.Type.SelectedItem as KindChoice)?.Kind ?? ValueKind.text,
                v.Origin,
            })
            .Where(v => v.Name.Length > 0)
            .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new VariableInfo(g.Key, g.First().Kind, g.First().Origin))
            .OrderBy(v => v.Name, StringComparer.CurrentCulture)
            .ToList();

    // ============ 增删改 ============

    /// <summary>点一下动作单元：先落进步骤栏，再打开抽屉顺手填参数（关掉抽屉步骤也留着）。</summary>
    private void AddStep(string unitKey) => InsertStep(unitKey, null);

    /// <summary>按模块操作插入并填参数；operation 为空时用单元默认。</summary>
    private void InsertStep(string unitKey, string? operation)
    {
        var (list, index, _) = InsertionTarget();
        AddStepAtOperation(unitKey, list, index, openDrawer: true, operation: operation);
    }

    /// <summary>
    /// 把动作单元插到指定位置。**先落位**：缺必填参数也先建一步（<see cref="StepDefaults.Build"/>），
    /// 参数可以之后在抽屉 / 双击里补；<paramref name="openDrawer"/> 只决定要不要顺手打开参数表单。
    /// </summary>
    private void AddStepAt(string unitKey, List<Step> list, int index, bool openDrawer) =>
        AddStepAtOperation(unitKey, list, index, openDrawer, null);

    private void AddStepAtOperation(string unitKey, List<Step> list, int index, bool openDrawer, string? operation)
    {
        Step step = StepDefaults.Build(unitKey);
        if (!string.IsNullOrWhiteSpace(operation))
            step.In["operation"] = StepArg.FromText(operation.Trim());

        // 快速连点工具箱时，一串添加合成一次撤销（每次都克隆整份动作，几万步时就是几百毫秒）。
        PushUndoBurst("add-step", $"添加「{StepSummary.Title(unitKey)}」");
        int at = Math.Clamp(index, 0, list.Count);
        bool appendedAtRootEnd = ReferenceEquals(list, _program.Steps) && at == list.Count;
        list.Insert(at, step);

        // 落进折叠的块时把祖先展开：否则步骤进去了却看不见，抽屉还开着。
        // （没有任何折叠块时不用走完整棵树——上万步时 AllSteps() 会给每步造一份祖先链。）
        if (_collapsed.Count > 0)
        {
            foreach (var entry in AllSteps())
            {
                if (!ReferenceEquals(entry.Step, step)) continue;
                foreach (Step ancestor in entry.Ancestors) _collapsed.Remove(ancestor);
                break;
            }
        }

        NoteUnitUsed(UnitCatalog.StepToken(step));

        // 连点添加的常态：往根列表末尾追加。只给这一步建行（含块的空占位 / 结束标记），
        // 不重扫一万步；行号也不变，已实化的行一个都不用碰。
        if (appendedAtRootEnd && StepList.ItemsSource == _rows)
            AppendRootStep(step, at);
        else
            ReloadRows(step);

        if (openDrawer) OpenDrawerSoon(step, list, at);
    }

    private void EditStep_Click(object sender, RoutedEventArgs e) => EditSelected(RowOf(sender));

    private void StepList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VisualTree.FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;

        // 只有真的双击在某一行上才编辑：点在列表空白处时不要拿「当前选中行」凑数
        StepRow? row = RowAt(e.OriginalSource as DependencyObject);

        // 「否则如果」标记行双击 = 改这一支的条件（它不是步骤，走另一个编辑器）
        if (row?.Branch != null && row.BranchOwner != null)
        {
            EditElif(row.BranchOwner, row.Branch);
            return;
        }

        // 「并行分支」标记行双击 = 改名称 / 输出映射
        if (row?.Parallel != null && row.ParallelOwner != null)
        {
            EditParallelBranch(row.ParallelOwner, row.Parallel, attached: true);
            return;
        }

        if (row?.Step == null || row.Owner == null) return;
        EditSelected(row);
    }

    /// <summary>加一路「否则如果」，加完立刻打开条件编辑器。</summary>
    private void AddElif(Step step)
    {
        EnsureTargetUiLoaded();
        if (!YieldDrawerFor(step, "加一路「否则如果」")) return;

        PushUndo("加一路否则如果");
        var branch = new Branch();
        step.Elif.Add(branch);
        ReloadRows();

        // 用户取消 = 不留下一支没有条件的空分支（校验器会把它算成一个错误）
        if (!EditElif(step, branch, undo: false))
        {
            step.Elif.Remove(branch);
            ReloadRows();
        }
    }

    /// <summary>
    /// 编辑一支「否则如果」的条件（复用步骤表单，只显示条件那几行）。
    /// 返回 false = 用户取消 / 没填；<paramref name="undo"/> 由调用方决定（加支时已经记过一份）。
    /// </summary>
    private bool EditElif(Step owner, Branch branch, bool undo = true)
    {
        if (undo && !YieldDrawerFor(owner, "改这一支条件")) return false;

        var draft = new Step { Unit = owner.Unit };
        draft.When.CopyFrom(branch.When);

        var dialog = new StepEditorDialog(draft, program: _program, variableNames: VariableNames,
            resourceRoot: ResourceRoot, variableInfos: VariableInfos, conditionOnly: true);
        if (WindowDialogs.ShowDialog(dialog, this) != true || dialog.Result == null) return false;

        if (undo) PushUndo("修改否则如果条件");
        branch.When.CopyFrom(dialog.Result.When);
        ReloadRows();
        return true;
    }

    /// <summary>删掉一支「否则如果」（连着它的子步骤一起）。</summary>
    private void DeleteElif(Step owner, Branch branch)
    {
        if (!YieldDrawerFor(owner, "删掉这一支")) return;

        if (branch.Steps.Count > 0 && !ConfirmDialog.Confirm(this, "删除这一支",
                $"这一支「否则如果」里有 {branch.Steps.Count} 步，会一起删除。", danger: true))
            return;

        PushUndo("删除否则如果");
        owner.Elif.Remove(branch);
        _collapsed.Remove(owner);
        ReloadRows();
    }

    /// <summary>加一支并行分支；名称 / 输出在一个对话框里填。取消 = 不加。</summary>
    private void AddParallelBranch(Step owner)
    {
        EnsureTargetUiLoaded();
        if (!YieldDrawerFor(owner, "加一路并行分支")) return;

        var branch = new ParallelBranch { Name = $"分支 {owner.Branches.Count + 1}" };
        if (!EditParallelBranch(owner, branch, attached: false)) return;

        PushUndo("加一路并行分支");
        owner.Branches.Add(branch);
        _collapsed.Remove(owner);
        ReloadRows();
    }

    /// <summary>改一支并行分支的名称 / 输出映射。名称非空且不重；父变量在本步内唯一。</summary>
    private bool EditParallelBranch(Step owner, ParallelBranch branch, bool attached)
    {
        if (attached && !YieldDrawerFor(owner, "改这一支并行")) return false;

        var lines = new List<string> { (branch.Name ?? "").Trim() };
        foreach (var pair in branch.Out) lines.Add(ParallelBranchOut.Line(pair.Key, pair.Value));

        var (ok, text) = InputDialog.Show(this, "并行分支",
            "第一行：分支名（必填，不能和别的分支重名）\n" +
            $"其余每行：{ParallelBranchOut.Shape}（可留空，留空表示这一支不带回）",
            string.Join("\n", lines), multiline: true);
        if (!ok) return false;

        string[] typed = text.Replace("\r\n", "\n").Split('\n');
        string name = typed.Length == 0 ? "" : typed[0].Trim();
        if (name.Length == 0)
        {
            ToastService.Show("分支名不能为空", "并行分支", 3000, ToastKind.error);
            return false;
        }
        if (owner.Branches.Any(b => !ReferenceEquals(b, branch)
                && string.Equals((b.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            ToastService.Show($"已经有一支叫「{name}」了", "并行分支", 3000, ToastKind.error);
            return false;
        }

        var outs = new List<(string Parent, string Source)>();
        for (int i = 1; i < typed.Length; i++)
        {
            string line = typed[i].Trim();
            if (line.Length == 0) continue;

            if (!ParallelBranchOut.TryParseLine(line, out string parent, out string source))
            {
                ToastService.Show(
                    $"第 {i + 1} 行要写成「{ParallelBranchOut.Shape}」",
                    "并行分支", 3500, ToastKind.error);
                return false;
            }

            bool taken = outs.Any(o => string.Equals(o.Parent, parent, StringComparison.OrdinalIgnoreCase))
                || owner.Out.Values.Any(v => string.Equals((v ?? "").Trim(), parent, StringComparison.OrdinalIgnoreCase))
                || owner.Branches.Any(b => !ReferenceEquals(b, branch)
                    && b.Out.Keys.Any(k => string.Equals((k ?? "").Trim(), parent, StringComparison.OrdinalIgnoreCase)));
            if (taken)
            {
                ToastService.Show($"父变量「{parent}」被写了两遍（并行时后完成的会覆盖）",
                    "并行分支", 3500, ToastKind.error);
                return false;
            }

            outs.Add((parent, source));
        }

        if (attached) PushUndo("修改并行分支");
        branch.Name = name;
        branch.Out.Clear();
        foreach (var (parent, source) in outs) branch.Out[parent] = source;
        if (attached) ReloadRows();
        return true;
    }

    /// <summary>删掉一支并行分支（连着它的子步骤）。</summary>
    private void DeleteParallelBranch(Step owner, ParallelBranch branch)
    {
        if (!YieldDrawerFor(owner, "删掉这一支")) return;

        string name = (branch.Name ?? "").Trim();
        if (branch.Steps.Count > 0 && !ConfirmDialog.Confirm(this, "删除这一支",
                $"这一支「{name}」里有 {branch.Steps.Count} 步，会一起删除。", danger: true))
            return;

        PushUndo("删除并行分支");
        owner.Branches.Remove(branch);
        _collapsed.Remove(owner);
        ReloadRows();
    }

    /// <summary>
    /// 正要改的这一步，是不是右侧抽屉里正在编辑的那一份？是就先收掉抽屉。
    /// </summary>
    /// <remarks>
    /// 抽屉里是打开时的副本，保存时会把整步换回去（<c>owner[i] = result</c>），
    /// 期间加的「否则如果」/ 改的子步骤会被静默盖掉。有未保存的改动先问一句。
    /// </remarks>
    private bool YieldDrawerFor(Step step, string what)
    {
        if (_frame?.Original == null || !ReferenceEquals(_frame.Original, step)) return true;

        if (_autoSaveOnLeave && CanAutoSave)
        {
            if (HasCurrentTargetPendingChanges() && !TryAutoSaveOnLeaveNow("修改步骤")) return false;
            CloseDrawer();
            return true;
        }

        if (_frame.Form.HasEdits
            && !ConfirmDialog.Confirm(this, "放弃当前编辑？",
                $"右侧还有一步没保存，{what}会丢掉那部分改动。", danger: true, okText: "放弃并继续"))
            return false;

        CloseDrawer();
        return true;
    }

    /// <summary>按钮所在的那一行（行内按钮的 DataContext 就是 <see cref="StepRow"/>）。</summary>
    private static StepRow? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as StepRow;

    /// <summary>
    /// 编辑一行步骤（工具栏按钮 / 右键「编辑…」/ Enter / 双击）。<paramref name="row"/> 必须是真正的那一行，
    /// 不要在这里兜底「没有就编辑当前选中行」——双击空白处会因此误开选中步骤。
    /// </summary>
    private void EditSelected(StepRow? row)
    {
        if (row?.Step == null || row.Owner == null) return;

        // 在右栏抽屉里编辑：步骤列表不会被遮住，「上一步 / 下一步」也在这个抽屉里续开。
        EditInDrawer(row);
    }

    /// <summary>相邻的可编辑步骤行（跳过标记行 / 空分支占位行）；没有就返回 null。</summary>
    private StepRow? NeighborStepRow(StepRow row, int delta)
    {
        int index = _rows.IndexOf(row);
        if (index < 0) return null;

        for (int i = index + delta; i >= 0 && i < _rows.Count; i += delta)
        {
            StepRow candidate = _rows[i];
            if (candidate.Step != null && candidate.Owner != null) return candidate;
        }

        return null;
    }

    private void DeleteStep_Click(object sender, RoutedEventArgs e)
    {
        // 行内按钮点下去不会选中那一行（按钮吃掉了鼠标事件），所以优先用按钮自己的 DataContext，
        // 不能只看当前选中项——否则删掉一步后什么都没选中，再点第二个删除就「没反应」。
        StepRow? row = RowOf(sender) ?? SelectedRow();
        if (row != null) DeleteRow(row);
    }

    /// <summary>删除一行（含子步骤），删完把选中项落到相邻一行。</summary>
    private void DeleteRow(StepRow row)
    {
        if (row?.Step == null || row.Owner == null) return;

        if (row.Step.Body.Count + row.Step.Then.Count + row.Step.Else.Count
            + row.Step.Elif.Sum(b => b.Steps.Count)
            + row.Step.Branches.Sum(b => b.Steps.Count) > 0
            && !ConfirmDialog.Confirm(this, "删除步骤",
                $"「{StepSummary.Title(row.Step)}」带有子步骤，会一起删除。", danger: true))
            return;

        // 删完把选中项落到下一行（没有下一行就上一行），连点删除才能一直生效。
        int index = row.Index;
        List<Step> owner = row.Owner;
        Step? next = index + 1 < owner.Count ? owner[index + 1]
            : index > 0 ? owner[index - 1] : null;

        PushUndo($"删除「{StepSummary.Title(row.Step)}」");
        owner.RemoveAt(index);
        ReloadRows(next);
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        EnsureTargetUiLoaded();
        StepRow? row = SelectedRow();
        if (row != null) MoveRow(row, delta);
    }

    private void MoveRow(StepRow row, int delta)
    {
        if (row.Step == null || row.Owner == null) return;

        int target = row.Index + delta;
        if (target < 0 || target >= row.Owner.Count) return;

        PushUndo("移动步骤");
        (row.Owner[row.Index], row.Owner[target]) = (row.Owner[target], row.Owner[row.Index]);
        ReloadRows(row.Step);
    }

    private void StepList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        EnsureTargetUiLoaded();

        StepRow? row = SelectedRow();
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        // 文本形式（DSL）：Ctrl+Shift+C / V 与普通复制粘贴分开，普通 Ctrl+C 仍是内部格式
        if (ctrl && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            switch (e.Key)
            {
                case Key.C:
                    CopyStepsAsText();
                    e.Handled = true;
                    return;
                case Key.V:
                    PasteStepsFromText();
                    e.Handled = true;
                    return;
            }
        }

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.C:
                    CopySelected();
                    e.Handled = true;
                    return;
                case Key.V:
                    PasteToSelection();
                    e.Handled = true;
                    return;
                case Key.D:
                    DuplicateSelected();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space)
        {
            ToggleDisabledSelected();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && row?.Step != null)
        {
            EditSelected(row);
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) return;

        if (e.Key == Key.Up) { MoveSelected(-1); e.Handled = true; }
        else if (e.Key == Key.Down) { MoveSelected(1); e.Handled = true; }
    }

    /// <summary>Ctrl+V：选中步骤 → 粘到它下面；标记行 / 空分支 → 粘进那个位置；没选中 → 粘到末尾。</summary>
    private void PasteToSelection()
    {
        StepRow? row = SelectedRow();
        if (row?.Owner == null)
        {
            PasteAt(_program.Steps, _program.Steps.Count);
            return;
        }

        int index = row.Step != null ? row.Index + 1 : row.Index;
        PasteAt(row.Owner, index);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // BuildToolbox 每次都重建整个左栏可视树（几十个分类头 + 动作单元按钮）；
        // 每敲一键都跑会顶住鼠标，停手 150ms 再建一次。
        if (IsInitialized) _toolboxSearchDebounce.Signal();
    }
}
