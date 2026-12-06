using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 右栏的步骤参数抽屉（P1-1）：编辑 / 新增步骤都在这里，**步骤列表始终看得见**。
/// </summary>
/// <remarks>
/// <para>
/// 抽屉里只有一份 <see cref="StepFormView"/>：要改哪一步就把它放进来，一次只有一步。
/// </para>
/// <para>
/// 表单**只在抽屉里交互**：保存 / 取消由 <see cref="StepFormView.Saved"/> / <see cref="StepFormView.Cancelled"/>
/// 回到这里，再写回动作（<c>Owner[Index]</c> / 插入）。
/// 没有任何 <c>ShowDialog</c>：以前的模态循环会把步骤列表完全遮住，用户不知道自己改的是哪一步。
/// </para>
/// <para>
/// 右栏宽度是「跟着抽屉走」的：打开时用记住的抽屉宽度（默认 440，够放下参数行；拖动中间的分隔条可改，
/// 记在 <c>configs/ui.json</c> 的 <c>EditorDrawerWidth</c>），收起回到 360（`VariablesColumnWidth`，
/// 与「变量」页同宽，切页时中间那栏不跳）。窗口的 <c>MinWidth</c> 1046 是给「左栏 242 + 中栏 360 +
/// 右栏 440」留的余量，别再调回 900。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    private enum DrawerKind
    {
        /// <summary>编辑已有步骤（可上一步 / 下一步）。</summary>
        edit,

        /// <summary>新增步骤（可「保存并继续添加」）。</summary>
        add,
    }

    /// <summary>抽屉里正在编辑的那一步：一份表单 + 它保存后往哪写。</summary>
    private sealed class DrawerFrame
    {
        public required StepFormView Form { get; init; }

        public required DrawerKind Kind { get; init; }

        /// <summary>步骤落在 <c>Owner[Index]</c>（新增时是插入位置）。</summary>
        public List<Step>? Owner { get; init; }

        public int Index { get; init; }

        /// <summary>
        /// 「编辑」打开时那一步的对象引用。保存前用它确认「这一格还是刚才那一步」——
        /// 编辑期间撤销 / 删除 / 拖动会把它挪走，按旧下标写回会改错步骤。
        /// </summary>
        public Step? Original { get; init; }

        public string UnitKey { get; init; } = "";
    }

    private DrawerFrame? _frame;

    /// <summary>抽屉默认宽度：够放下参数行，又不把步骤列表挤没。窗口 <c>MinWidth</c> 按它留的余量。</summary>
    private const double DefaultDrawerWidth = 440;

    /// <summary>抽屉宽度可拖动的范围（拖太窄 / 太宽都夹回这里）。</summary>
    private const double MinDrawerWidth = 300;
    private const double MaxDrawerWidth = 720;

    /// <summary>抽屉打开时右栏的宽度；用户拖过分隔条就记住（<c>configs/ui.json</c> 的 <c>EditorDrawerWidth</c>）。</summary>
    private double _drawerWidth = DefaultDrawerWidth;

    /// <summary>构造时读一次记住的抽屉宽度（读不出来就用默认值，不挡打开编辑器）。</summary>
    private void SetupDrawerWidth()
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)
                ? ConfigLocator.FindPath()
                : ConfigStore.ConfigPath;
            double saved = UiStore.Read(path).EditorDrawerWidth;
            if (saved >= MinDrawerWidth && saved <= MaxDrawerWidth) _drawerWidth = saved;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor", $"读抽屉宽度失败：{ex.Message}");
        }
    }

    /// <summary>拖完分隔条：只记「抽屉打开时」的宽度（关着抽屉拖的是变量页，仍按 360 收）。</summary>
    private void RightSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        ClampRightColumn();
        if (!DrawerOpen) return;

        double width = CurrentRightWidth();
        width = Math.Clamp(width, MinDrawerWidth, Math.Min(MaxDrawerWidth, MaxFittingRightWidth()));
        if (Math.Abs(width - _drawerWidth) < 0.5) return;

        _drawerWidth = width;
        try
        {
            UiStore.Modify(ui => ui.EditorDrawerWidth = width);
        }
        catch (Exception ex)
        {
            // 记不住宽度不是错误：这次照样是用户拖出来的宽度，下次回到默认值而已。
            AppLog.Warn("Editor", $"记抽屉宽度失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 拖动分隔条时也夹一下：<c>GridSplitter</c> 只保证中栏不小于它的 MinWidth，
    /// 右栏继续往右拉会把三栏总宽撑出窗口，多出来的部分直接被裁掉（右栏右侧看不见、按钮点不到）。
    /// </summary>
    private void RightSplitter_DragDelta(object sender, DragDeltaEventArgs e) => ClampRightColumn();

    /// <summary>右栏当前宽度（拖分隔条时它是绝对像素，平时按实际布局取）。</summary>
    private double CurrentRightWidth() =>
        RightColumn.Width.IsAbsolute ? RightColumn.Width.Value : RightColumn.ActualWidth;

    /// <summary>
    /// 右栏现在最多能有多宽：窗口内容宽度 − 左栏 − 步骤列表的最小宽度。
    /// 兜底给 <see cref="MinDrawerWidth"/>（窗口窄到极限时宁可挤中栏，也别让右栏整块被裁掉）。
    /// </summary>
    private double MaxFittingRightWidth()
    {
        double total = EditorColumns.ActualWidth;
        if (total <= 0) return MaxDrawerWidth;

        double left = LeftColumn.ActualWidth > 0 ? LeftColumn.ActualWidth : LeftColumn.Width.Value;
        return Math.Max(MinDrawerWidth, total - left - StepsColumn.MinWidth);
    }

    /// <summary>按偏好宽度放出抽屉，但不超过当前窗口放得下的宽度。</summary>
    private void ApplyDrawerWidth() =>
        RightColumn.Width = new GridLength(
            Math.Clamp(_drawerWidth, MinDrawerWidth, MaxFittingRightWidth()));

    /// <summary>窗口变窄 / 拖分隔条时把右栏收回到放得下的宽度（不覆盖用户记下的偏好）。</summary>
    private void ClampRightColumn()
    {
        double fit = MaxFittingRightWidth();
        if (CurrentRightWidth() > fit) RightColumn.Width = new GridLength(fit);
    }

    /// <summary>保存过程中重入保护（保存会重建步骤列表，行事件可能再回来一次）。</summary>
    private bool _drawerBusy;

    private bool DrawerOpen => _frame != null;

    // ============ 入口（Steps.cs 调） ============

    /// <summary>编辑一行步骤：在抽屉里打开它。<paramref name="row"/> 必须是真正的那一行。</summary>
    private void EditInDrawer(StepRow row)
    {
        if (row.Step == null || row.Owner == null) return;
        EnsureTargetUiLoaded();

        DrawerFrame? top = _frame;
        if (top != null && top.Kind == DrawerKind.edit
            && ReferenceEquals(top.Owner, row.Owner) && top.Index == row.Index)
            return;   // 已经在编辑这一步（连点两下 / ✎）：别白扔表单里刚填的内容

        if (!ConfirmReplaceDrawer()) return;

        OpenRootEdit(row.Step, row.Owner, row.Index);
    }

    /// <summary>新增步骤（没有默认参数、要走表单的那种）。</summary>
    private void AddInDrawer(string unitKey, List<Step> list, int index)
    {
        if (!ConfirmReplaceDrawer()) return;

        var form = CreateStepForm(Step.Of(unitKey));
        form.EnableContinueAdding();
        PushFrame(new DrawerFrame
        {
            Form = form,
            Kind = DrawerKind.add,
            Owner = list,
            Index = Math.Clamp(index, 0, list.Count),
            UnitKey = unitKey,
        });
    }

    private void OpenRootEdit(Step step, List<Step> owner, int index)
    {
        var form = CreateStepForm(step);

        // 「上一步 / 下一步」：按**当前行**在列表里的邻居算，保存后照旧能顺着改一串。
        StepRow? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, step));
        if (row != null)
            form.EnableNavigation(NeighborStepRow(row, -1) != null, NeighborStepRow(row, 1) != null);

        PushFrame(new DrawerFrame
        {
            Form = form,
            Kind = DrawerKind.edit,
            Owner = owner,
            Index = index,
            Original = step,
            UnitKey = step.Unit,
        });
    }

    private StepFormView CreateStepForm(Step step)
    {
        // 表单要读变量名 / 类型做下拉与提示：刚切完目标时先让变量表重建落地。
        EnsureTargetUiLoaded();
        return new StepFormView(step, program: _program, variableNames: VariableNames,
            resourceRoot: ResourceRoot, variableInfos: VariableInfos);
    }

    // ============ 抽屉本身 ============

    private void PushFrame(DrawerFrame frame)
    {
        _frame = frame;
        frame.Form.Saved += () => ApplyFrame(frame);
        frame.Form.Cancelled += () => CancelFrame(frame);

        ShowDrawer();
    }

    /// <summary>把抽屉放出来（内容、右栏宽度一起切过去）。</summary>
    private void ShowDrawer()
    {
        if (_frame == null)
        {
            CloseDrawer();
            return;
        }

        DrawerHost.Content = _frame.Form;

        ParamsPage.Visibility = Visibility.Visible;
        VariablesPage.Visibility = Visibility.Collapsed;
        if (ParamsTab.IsChecked != true) ParamsTab.IsChecked = true;

        ApplyDrawerWidth();
    }

    /// <summary>收起抽屉：右栏回到「变量」与原来的宽度。</summary>
    private void CloseDrawer()
    {
        _frame = null;
        DrawerHost.Content = null;
        ParamsPage.Visibility = Visibility.Collapsed;
        VariablesPage.Visibility = Visibility.Visible;
        RightColumn.Width = new GridLength(VariablesColumnWidth);

        if (VariablesTab.IsChecked != true) VariablesTab.IsChecked = true;
    }

    /// <summary>
    /// 保存：编辑写回原位、新增插到发起时的位置。
    /// <paramref name="allowContinue"/> 为 false 时不再续开下一步（窗口「确定」/ 关闭前收尾用）。
    /// </summary>
    private void ApplyFrame(DrawerFrame frame, bool allowContinue = true)
    {
        if (_drawerBusy) return;
        if (frame.Form.Result is not Step result)
        {
            CancelFrame(frame);
            return;
        }

        if (!ReferenceEquals(_frame, frame)) return;

        _drawerBusy = true;
        try
        {
            // 编辑期间撤销 / 删除 / 拖动可能把目标列表整条换掉：先确认真实还在动作里。
            if (!IsLiveList(frame.Owner))
            {
                CloseDrawer();
                ConfirmDialog.Info(this, "步骤已经变了",
                    "编辑这一步的时候，动作里的步骤被撤销、删除或移动过，这次修改没有保存。");
                return;
            }

            List<Step> owner = frame.Owner!;

            if (frame.Kind == DrawerKind.edit)
            {
                // 再确认那一格还是刚才那一步（列表还在、但这一步被挪走了）。
                if (frame.Original == null
                    || frame.Index >= owner.Count
                    || !ReferenceEquals(owner[frame.Index], frame.Original))
                {
                    CloseDrawer();
                    ConfirmDialog.Info(this, "步骤已经变了",
                        "编辑这一步的时候，动作里的步骤被撤销、删除或移动过，这次修改没有保存。");
                    return;
                }

                PushUndo($"编辑「{StepSummary.Title(frame.UnitKey)}」");
                owner[frame.Index] = result;
                ReloadRows(result);

                int delta = allowContinue ? frame.Form.NavigateDelta : 0;
                if (delta == 0)
                {
                    CloseDrawer();
                    return;
                }

                StepRow? saved = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, result));
                StepRow? next = saved == null ? null : NeighborStepRow(saved, delta);
                if (next?.Step == null || next.Owner == null)
                {
                    CloseDrawer();
                    return;
                }

                OpenRootEdit(next.Step, next.Owner, next.Index);

                // 高亮跟着正在编辑的那一步走：以前列表还停在上一步上，
                // 看起来就是「打开的是第 1 步、选中的却是第 2 步」。
                StepList.SelectedItems.Clear();
                StepList.SelectedItems.Add(next);
                StepList.ScrollIntoView(next);
                return;
            }

            // 新增：插到发起时的位置，接着可能再开一个同样的空表单。
            PushUndo($"添加「{StepSummary.Title(frame.UnitKey)}」");
            int at = Math.Clamp(frame.Index, 0, owner.Count);
            owner.Insert(at, result);
            NoteUnitUsed(frame.UnitKey);
            ReloadRows(result);

            if (!allowContinue || !frame.Form.ContinueAdding)
            {
                CloseDrawer();
                return;
            }

            _frame = null;
            AddInDrawer(frame.UnitKey, owner, at + 1);
        }
        finally
        {
            _drawerBusy = false;
        }
    }

    /// <summary>这个列表还挂在动作的步骤树里吗（撤销 / 删除会把整条分支换掉）。</summary>
    private bool IsLiveList(List<Step>? list) =>
        list != null && (ReferenceEquals(list, _program.Steps) || ContainsList(_program.Steps, list));

    private static bool ContainsList(List<Step> steps, List<Step> target)
    {
        foreach (Step step in steps)
        {
            if (ReferenceEquals(step.Then, target) || ReferenceEquals(step.Else, target)
                || ReferenceEquals(step.Body, target))
                return true;
            foreach (Branch branch in step.Elif)
                if (ReferenceEquals(branch.Steps, target)) return true;
            foreach (ParallelBranch branch in step.Branches)
                if (ReferenceEquals(branch.Steps, target)) return true;

            if (ContainsList(step.Then, target) || ContainsList(step.Else, target)
                || ContainsList(step.Body, target))
                return true;
            foreach (Branch branch in step.Elif)
                if (ContainsList(branch.Steps, target)) return true;
            foreach (ParallelBranch branch in step.Branches)
                if (ContainsList(branch.Steps, target)) return true;
        }

        return false;
    }

    /// <summary>取消正在编辑的那一步。</summary>
    private void CancelFrame(DrawerFrame frame)
    {
        if (!ReferenceEquals(_frame, frame)) return;
        CloseDrawer();
    }

    /// <summary>抽屉里已经有表单改过内容时，换目标先问一句（别静默丢掉刚填的东西）。</summary>
    private bool ConfirmReplaceDrawer()
    {
        // 还没进主栏的**新步骤**：点别处就是「不要这一步了」，直接收掉，不用问
        // （这一步压根还没进动作，问「放弃当前编辑？」只会挡住用户）。
        if (_frame?.Kind == DrawerKind.add)
        {
            CloseDrawer();
            return true;
        }

        if (_frame?.Form.HasEdits != true) return true;

        return ConfirmDialog.Confirm(this, "放弃当前编辑？",
            "右侧还有一步没保存，换到别的步骤会丢掉那部分改动。",
            danger: true, okText: "放弃并切换");
    }

    // ============ 右栏 tab ============

    private void RightTab_Checked(object sender, RoutedEventArgs e)
    {
        // 构造期 XAML 还没建完，Checked 可能比字段更早到。
        if (VariablesPage == null || ParamsPage == null || ParamsTab == null) return;

        if (ParamsTab.IsChecked == true && !DrawerOpen)
        {
            // 没有正在编辑的步骤时「参数」页是空的：直接弹回「变量」。
            if (VariablesTab.IsChecked != true) VariablesTab.IsChecked = true;
            return;
        }

        bool showParams = ParamsTab.IsChecked == true;
        VariablesPage.Visibility = showParams ? Visibility.Collapsed : Visibility.Visible;
        ParamsPage.Visibility = showParams ? Visibility.Visible : Visibility.Collapsed;
    }

    // ============ 窗口收尾 ============

    /// <summary>
    /// 窗口「确定」/ 关闭时选保存：先把抽屉里正在编辑的表单收尾。
    /// 校验不过返回 false（留在编辑器里，表单自己会标出缺哪一项）。
    /// </summary>
    private bool TryCommitDrawer()
    {
        if (_frame == null) return true;
        if (!_frame.Form.TrySaveStep()) return false;

        // 窗口马上要关了：不再续开下一步（上一步 / 下一步 / 继续添加都按「就到这里」处理）。
        ApplyFrame(_frame, allowContinue: false);
        return true;
    }

    /// <summary>窗口「取消」：抽屉里的东西一起丢掉。</summary>
    private void DiscardDrawer() => CloseDrawer();
}
