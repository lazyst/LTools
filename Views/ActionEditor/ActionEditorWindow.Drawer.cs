using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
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
    /// <summary>抽屉里正在编辑的那一步：一份表单 + 它保存后往哪写。</summary>
    private sealed class DrawerFrame
    {
        public required StepFormView Form { get; init; }

        /// <summary>步骤落在 <c>Owner[Index]</c>；保存时按 <see cref="Original"/> 重新定位（拖动会让下标变）。</summary>
        public List<Step>? Owner { get; set; }

        public int Index { get; set; }

        /// <summary>
        /// 「编辑」打开时那一步的对象引用。保存前用它确认「这一格还是刚才那一步」——
        /// 编辑期间撤销 / 删除 / 拖动会把它挪走，按旧下标写回会改错步骤。
        /// 保存成功后换成刚写进列表的那一步（抽屉不关，可以接着改）。
        /// </summary>
        public Step? Original { get; set; }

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
            UiStateFile ui = UiStore.Read(path);
            double saved = ui.EditorDrawerWidth;
            if (saved >= MinDrawerWidth && saved <= MaxDrawerWidth) _drawerWidth = saved;
            _leftCollapsed = ui.EditorLeftCollapsed;
            _rightCollapsed = ui.EditorRightCollapsed;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor", $"读抽屉宽度失败：{ex.Message}");
        }
    }

    /// <summary>拖完分隔条：只记「抽屉打开时」的宽度（关着抽屉拖的是变量页，仍按 360 收）。</summary>
    private void RightSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_rightCollapsed || _rightPaneAnimating) return;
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
    private void RightSplitter_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_rightCollapsed && !_rightPaneAnimating) ClampRightColumn();
    }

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
    private void ApplyDrawerWidth()
    {
        if (_rightCollapsed || _rightPaneAnimating) return;
        RightColumn.Width = new GridLength(
            Math.Clamp(_drawerWidth, MinDrawerWidth, MaxFittingRightWidth()));
    }

    /// <summary>窗口变窄 / 拖分隔条时把右栏收回到放得下的宽度（不覆盖用户记下的偏好）。</summary>
    private void ClampRightColumn()
    {
        if (_rightCollapsed || _rightPaneAnimating) return;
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
        if (top != null && ReferenceEquals(top.Original, row.Step))
        {
            // 已经在编辑这一步（连点两下 / ✎ / Enter / 右键编辑）：不重建表单、不丢未保存输入，
            // 只把右栏展开并切回「参数」页（用户可能刚切去看别的页签或收起了右栏）。
            ShowDrawer();
            return;
        }

        if (!ConfirmReplaceDrawer()) return;

        OpenRootEdit(row.Step, row.Owner, row.Index);
    }

    /// <summary>
    /// 新增一步之后打开抽屉：步骤已经落进列表，关掉抽屉也留着（只是参数还是默认 / 空的）。
    /// 显示「保存并继续添加」：保存后接着在它后面再落一个同单元的空步骤。
    /// </summary>
    private void EditStepInDrawer(Step step, List<Step> owner, int index)
    {
        if (!ConfirmReplaceDrawer()) return;
        OpenRootEdit(step, owner, index, continueAdding: true);
    }

    private DispatcherTimer? _drawerTimer;
    private Step? _drawerPendingStep;
    private List<Step>? _drawerPendingOwner;
    private int _drawerPendingIndex;

    /// <summary>
    /// 从工具箱添加后开抽屉：**推迟 90ms**。连点添加时只开最后一步的表单，
    /// 每次点击都先落位（立即爽快），不再每点一次造一张表单。
    /// </summary>
    private void OpenDrawerSoon(Step step, List<Step> owner, int index)
    {
        _drawerPendingStep = step;
        _drawerPendingOwner = owner;
        _drawerPendingIndex = index;

        if (_drawerTimer == null)
        {
            _drawerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _drawerTimer.Tick += (_, _) =>
            {
                _drawerTimer.Stop();
                FlushPendingDrawer();
            };
        }

        _drawerTimer.Stop();
        _drawerTimer.Start();
    }

    private void FlushPendingDrawer()
    {
        _drawerTimer?.Stop();
        Step? step = _drawerPendingStep;
        List<Step>? owner = _drawerPendingOwner;
        int index = _drawerPendingIndex;
        _drawerPendingStep = null;
        _drawerPendingOwner = null;
        if (step == null || owner == null || !IsLoaded) return;

        // 这 90ms 里可能又被拖动 / 撤销过：按引用找回当前位置再开。
        if (!TryLocateStep(owner, step, out List<Step> liveOwner, out int liveIndex)) return;
        EditStepInDrawer(step, liveOwner, liveIndex);
    }

    private void OpenRootEdit(Step step, List<Step> owner, int index, bool continueAdding = false)
    {
        // 有明确的编辑目标了：取消还没打开的那次「连点后补表单」。
        _drawerTimer?.Stop();
        _drawerPendingStep = null;
        _drawerPendingOwner = null;

        var form = CreateStepForm(step);
        form.UseDrawerMode();

        // 「上一步 / 下一步」：按**当前行**在列表里的邻居算，保存后照旧能顺着改一串。
        StepRow? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, step));
        if (row != null)
            form.EnableNavigation(NeighborStepRow(row, -1) != null, NeighborStepRow(row, 1) != null);

        if (continueAdding) form.EnableContinueAdding();

        PushFrame(new DrawerFrame
        {
            Form = form,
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
        frame.Form.LostKeyboardFocus += (_, e) => OnDrawerFormLostKeyboardFocus(frame, e.NewFocus);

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

        // 右栏收起时双击步骤 / 新加一步：参数抽屉要看得见，先把右栏展开并切到「参数」。
        RevealRightTab(ParamsTab);

        ApplyDrawerWidth();
    }

    /// <summary>收起抽屉：右栏回到「变量」与原来的宽度。</summary>
    private void CloseDrawer()
    {
        // 连点添加后还没打开的那张表单也一起取消。
        _drawerTimer?.Stop();
        _drawerPendingStep = null;
        _drawerPendingOwner = null;

        _frame = null;
        DrawerHost.Content = null;
        if (!_rightCollapsed)
        {
            // 抽屉可能在右栏展开动画途中被关掉：先停掉旧动画再定宽度，别让 Completed 再改回去。
            StopPaneWidthAnimation(left: false);
            RightColumn.Width = new GridLength(VariablesColumnWidth);
        }

        if (VariablesTab.IsChecked != true) VariablesTab.IsChecked = true;
        UpdateRightPages();
    }

    /// <summary>
    /// 保存：编辑写回原位、新增插到发起时的位置。
    /// <paramref name="allowContinue"/> 为 false 时不再续开下一步（窗口「确定」/ 关闭前收尾用）。
    /// <paramref name="quiet"/> = true 时（切走自动保存）不弹提示框，失败写进底部状态。
    /// </summary>
    private bool ApplyFrame(DrawerFrame frame, bool allowContinue = true, bool quiet = false)
    {
        if (_drawerBusy) return false;
        if (frame.Form.Result is not Step result)
        {
            CancelFrame(frame);
            return false;
        }

        if (!ReferenceEquals(_frame, frame)) return false;

        _drawerBusy = true;
        try
        {
            // 编辑期间撤销 / 删除 / 拖动都可能把它挪走：按引用在树里重新定位，
            // 只要还在就照常保存（拖动会让下标变，别拿旧下标写回别的步骤）。
            if (!TryLocateStep(frame.Owner, frame.Original, out List<Step> owner, out int index))
            {
                CloseDrawer();
                if (quiet)
                    SetAutoSaveResult("自动保存失败：步骤已经变了，这次修改没有保存。", error: true);
                else
                    ConfirmDialog.Info(this, "步骤已经变了",
                        "编辑这一步的时候，动作里的步骤被撤销、删除或移动过，这次修改没有保存。");
                return false;
            }

            PushUndo($"编辑「{StepSummary.Title(frame.UnitKey)}」");

            // 表单只管参数 / 选项、不动分支：分支结构以列表里的实时内容为准。
            // （抽屉开着时把步骤拖进了块体，表单里那份克隆还是空的，直接写回会把子步骤弄丢。）
            Step previous = owner[index];
            AdoptChildren(previous, result);
            owner[index] = result;

            // 抽屉不关：表单继续编辑的是同一格，下一次保存要按新对象再认一次。
            frame.Owner = owner;
            frame.Index = index;
            frame.Original = result;
            ReplaceStepRow(previous, result);

            // 「保存并继续添加」：这一步已经落位，接着在它后面再放一个同单元的空步骤，
            // 参数继续在抽屉里填；关掉抽屉这些步骤都还在。
            if (allowContinue && frame.Form.ContinueAdding)
            {
                Step next = StepDefaults.Build(frame.UnitKey);
                int at = Math.Clamp(frame.Index + 1, 0, owner.Count);
                PushUndo($"添加「{StepSummary.Title(frame.UnitKey)}」");
                owner.Insert(at, next);
                NoteUnitUsed(frame.UnitKey);
                ReloadRows(next);
                OpenRootEdit(next, owner, at, continueAdding: true);
                return true;
            }

            int delta = allowContinue ? frame.Form.NavigateDelta : 0;
            if (delta == 0)
            {
                // 抽屉是常驻面板，不是弹窗：保存完继续开着，只把步骤行刷新成新内容。
                return true;
            }

            StepRow? saved = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, result));
            StepRow? nextRow = saved == null ? null : NeighborStepRow(saved, delta);
            if (nextRow?.Step == null || nextRow.Owner == null)
            {
                CloseDrawer();
                return true;
            }

            OpenRootEdit(nextRow.Step, nextRow.Owner, nextRow.Index);

            // 高亮跟着正在编辑的那一步走：以前列表还停在上一步上，
            // 看起来就是「打开的是第 1 步、选中的却是第 2 步」。
            StepList.SelectedItems.Clear();
            StepList.SelectedItems.Add(nextRow);
            StepList.ScrollIntoView(nextRow);
            return true;
        }
        finally
        {
            _drawerBusy = false;
        }
    }

    /// <summary>
    /// 在动作的步骤树里按**引用**找这一步：先看记下的列表（便宜），再全树找一遍。
    /// 拖动 / 移动只改变位置、不换对象；撤销或删除才会找不到。
    /// </summary>
    private bool TryLocateStep(List<Step>? preferred, Step? step,
        out List<Step> owner, out int index)
    {
        owner = _program.Steps;
        index = -1;
        if (step == null) return false;

        if (preferred != null)
        {
            int at = preferred.IndexOf(step);
            if (at >= 0)
            {
                owner = preferred;
                index = at;
                return true;
            }
        }

        return SearchStep(_program.Steps, step, ref owner, ref index);
    }

    private static bool SearchStep(List<Step> steps, Step step, ref List<Step> owner, ref int index)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            Step current = steps[i];
            if (ReferenceEquals(current, step))
            {
                owner = steps;
                index = i;
                return true;
            }

            if (SearchStep(current.Then, step, ref owner, ref index)
                || SearchStep(current.Else, step, ref owner, ref index)
                || SearchStep(current.Body, step, ref owner, ref index))
                return true;
            foreach (Branch branch in current.Elif)
                if (SearchStep(branch.Steps, step, ref owner, ref index)) return true;
            foreach (ParallelBranch branch in current.Branches)
                if (SearchStep(branch.Steps, step, ref owner, ref index)) return true;
        }

        return false;
    }

    /// <summary>
    /// 表单不动分支：保存时把列表里的实时分支搬到要写回的步骤上。
    /// 抽屉打开后（表单里是那一刻的克隆）把步骤拖进块体 / 从块体拖走，都以列表里的结构为准。
    /// </summary>
    private static void AdoptChildren(Step live, Step result)
    {
        if (ReferenceEquals(live, result)) return;

        result.Body.Clear();
        result.Body.AddRange(live.Body);
        result.Then.Clear();
        result.Then.AddRange(live.Then);
        result.Elif.Clear();
        result.Elif.AddRange(live.Elif);
        result.Else.Clear();
        result.Else.AddRange(live.Else);
        result.Branches.Clear();
        result.Branches.AddRange(live.Branches);
    }

    /// <summary>取消正在编辑的那一步。</summary>
    private void CancelFrame(DrawerFrame frame)
    {
        if (!ReferenceEquals(_frame, frame)) return;
        CloseDrawer();
    }

    /// <summary>
    /// 抽屉里已经有表单改过内容时，换步骤 / 目标前先收尾：
    /// 开启「切走自动保存」时直接自动保存（校验 / 写盘失败就留在当前表单），
    /// 关闭时保持原来的「放弃当前编辑？」确认，别静默丢掉刚填的东西。
    /// </summary>
    private bool ConfirmReplaceDrawer()
    {
        if (_autoSaveOnLeave && CanAutoSave)
        {
            if (!HasCurrentTargetPendingChanges()) return true;
            return TryAutoSaveOnLeaveNow("切换");
        }

        if (_frame?.Form.HasEdits != true) return true;

        return ConfirmDialog.Confirm(this, "放弃当前编辑？",
            "右侧还有一步没保存，换到别的步骤会丢掉那部分改动。",
            danger: true, okText: "放弃并切换");
    }

    // ============ 右栏 tab ============

    /// <summary>按选中的 tab 只切换四页的显示 / 隐藏：不重建内容，输入、焦点与滚动位置都留着。</summary>
    private void UpdateRightPages()
    {
        if (BasicPage == null || VariablesPage == null || RunPage == null || ParamsPage == null) return;

        BasicPage.Visibility = BasicTab?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        VariablesPage.Visibility = VariablesTab?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RunPage.Visibility = RunTab?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ParamsPage.Visibility = ParamsTab?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ParamsEmptyHint != null)
        {
            ParamsEmptyHint.Visibility = ParamsTab?.IsChecked == true && !DrawerOpen
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RightTab_Checked(object sender, RoutedEventArgs e)
    {
        // 构造期 XAML 还没建完，Checked 可能比所有页面字段更早到。
        if (BasicPage == null || VariablesPage == null || RunPage == null || ParamsPage == null) return;
        UpdateRightPages();
    }

    /// <summary>显示右栏的指定页签：右栏收起时先展开，再切页签并同步四页可见性。</summary>
    private void RevealRightTab(RadioButton tab)
    {
        if (_rightCollapsed) ToggleRightPane();
        if (tab.IsChecked != true) tab.IsChecked = true;
        UpdateRightPages();
    }

    // ============ 窗口收尾 ============

    /// <summary>
    /// 窗口「确定」/ 关闭时选保存：先把抽屉里正在编辑的表单收尾。
    /// 校验不过返回 false（留在编辑器里，表单自己会标出缺哪一项）。
    /// </summary>
    private bool TryCommitDrawer()
    {
        if (_frame == null) return true;

        // 抽屉保存过、之后没再动：模型里已经是这一步的最新内容，别重复写一遍（会多一条撤销）。
        if (!_frame.Form.HasEdits) return true;

        if (!_frame.Form.TrySaveStep()) return false;

        // 窗口马上要关了：不再续开下一步（上一步 / 下一步 / 继续添加都按「就到这里」处理）。
        return ApplyFrame(_frame, allowContinue: false);
    }

    /// <summary>窗口「取消」：抽屉里的东西一起丢掉。</summary>
    private void DiscardDrawer() => CloseDrawer();
}
