using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 步骤行 / 工具箱动作单元的右键菜单与多选批量操作。
/// </summary>
/// <remarks>
/// 菜单每次现建（和悬浮窗一致），项的状态直接读当前行与选中项，不维护一份「菜单状态」。
/// 右键点在某一行上时：这一行已在多选里就保留整组，否则先把它单独选中——
/// 菜单里说的「选中的 N 步」与列表高亮永远一致。
/// </remarks>
public partial class ActionEditorWindow
{
    /// <summary>进程内步骤剪贴板：复制即覆盖，可跨动作窗口粘贴（按行顺序存多步）。</summary>
    private static readonly List<Step> _stepClipboard = new();

    /// <summary>
    /// 右键菜单必须在**按下时**就装好。WPF 的 ContextMenu 服务是在
    /// <c>ContextMenuOpening</c> 触发之后才取菜单，在事件里现赋会赶不上——第一次右键只把菜单存下来、
    /// 不弹出（用户报过「打开编辑器后第一次右键没反应」）。键盘（Shift+F10）仍走 Opening 兜底。
    /// </summary>
    private void StepList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) =>
        StepList.ContextMenu = BuildStepMenu(RowAt(e.OriginalSource as DependencyObject));

    private void StepList_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        StepList.ContextMenu = BuildStepMenu(RowAt(e.OriginalSource as DependencyObject));

    /// <summary>当前正在打开 / 正在淡出的编辑器右键菜单（用来判断点击后是否还要等 Closed）。</summary>
    private ContextMenu? _openEditorMenu;

    /// <summary>建一份编辑器菜单，并记住它的开 / 关状态（点击延后要靠这个判断菜单是否还在收）。</summary>
    private ContextMenu NewEditorMenu()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => _openEditorMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openEditorMenu, menu)) _openEditorMenu = null;
        };
        return menu;
    }

    /// <summary>按当前行现建一份菜单（冒烟也直接调它，不用伪造右键事件）。</summary>
    private ContextMenu BuildStepMenu(StepRow? row)
    {
        if (row?.Step != null && !StepList.SelectedItems.Contains(row))
        {
            StepList.SelectedItems.Clear();
            StepList.SelectedItem = row;
        }

        var menu = NewEditorMenu();
        List<StepRow> selected = SelectedRows();
        bool multi = row?.Step != null && selected.Count > 1 && selected.Contains(row);

        if (multi)
        {
            int count = selected.Count;
            Item(menu, $"运行选中的 {count} 步", RunSelected, icon: "play");
            menu.Items.Add(new Separator());
            Item(menu, $"复制选中的 {count} 步", CopySelected, "Ctrl+C", icon: "copy");
            Item(menu, $"复制选中的 {count} 步为文本", CopyStepsAsText, "Ctrl+Shift+C", icon: "copy");
            Item(menu, $"复制一份选中的 {count} 步", DuplicateSelected, "Ctrl+D", icon: "copy");
            Item(menu, AllDisabled(selected) ? $"启用选中的 {count} 步" : $"跳过选中的 {count} 步",
                ToggleDisabledSelected, "Space", icon: "check");
            menu.Items.Add(new Separator());
            menu.Items.Add(InsertUnitMenu(menu, "在上方插入动作单元", row!.Owner!, row.Index));
            menu.Items.Add(InsertUnitMenu(menu, "在下方插入动作单元", row.Owner!, row.Index + 1));
            menu.Items.Add(new Separator());
            Item(menu, $"删除选中的 {count} 步", DeleteSelected, icon: "delete", danger: true);
        }
        else if (row?.Step != null && row.Owner != null)
        {
            Item(menu, "编辑…", () => EditSelected(row), "Enter", icon: "edit");
            if (SubActionLookup.Resolve(row.Step, _actionProgram).CanJump)
                Item(menu, "打开子动作", () => JumpToSubAction(row.Step!), icon: "sub");
            if (SpecOf(row.Step)?.Body == BodyKind.thenElse)
                Item(menu, "加一路「否则如果」…", () => AddElif(row.Step!), icon: "add");
            else if (SpecOf(row.Step)?.Body == BodyKind.branches)
                Item(menu, "加一路并行分支…", () => AddParallelBranch(row.Step!), icon: "add");
            menu.Items.Add(new Separator());
            Item(menu, "复制一份", DuplicateSelected, "Ctrl+D", icon: "copy");
            Item(menu, "复制", CopySelected, "Ctrl+C", icon: "copy");
            Item(menu, "复制为文本", CopyStepsAsText, "Ctrl+Shift+C", icon: "copy");
            Item(menu, "粘贴到下方", () => PasteAt(row.Owner!, row.Index + 1),
                "Ctrl+V", _stepClipboard.Count > 0, icon: "paste");
            Item(menu, "粘贴步骤（文本）", PasteStepsFromText,
                "Ctrl+Shift+V", ClipboardHasText(), icon: "paste");
            menu.Items.Add(new Separator());
            menu.Items.Add(InsertUnitMenu(menu, "在上方插入动作单元", row.Owner, row.Index));
            menu.Items.Add(InsertUnitMenu(menu, "在下方插入动作单元", row.Owner, row.Index + 1));
            menu.Items.Add(new Separator());
            Item(menu, "只运行这一步", RunSelected, icon: "play");
            Item(menu, "从此行试运行", () =>
            {
                StepList.SelectedItems.Clear();
                StepList.SelectedItem = row;
                StartRun(RunScope.FromRow);
            }, enabled: ReferenceEquals(row.Owner, _program.Steps), icon: "play");
            Item(menu, AllDisabled(selected) ? "启用这一步" : "跳过这一步",
                ToggleDisabledSelected, "Space", icon: "check");
            menu.Items.Add(new Separator());

            int children = row.Step.Body.Count + row.Step.Then.Count + row.Step.Else.Count
                           + row.Step.Elif.Sum(b => b.Steps.Count)
                           + row.Step.Branches.Sum(b => b.Steps.Count);
            if (children > 0)
            {
                Item(menu, _collapsed.Contains(row.Step)
                        ? $"展开子步骤（{children} 步）"
                        : $"折叠子步骤（{children} 步）",
                    () => ToggleFold(row.Step));
                menu.Items.Add(new Separator());
            }

            Item(menu, "上移", () => MoveRow(row, -1), enabled: row.Index > 0, icon: "up");
            Item(menu, "下移", () => MoveRow(row, 1), enabled: row.Index + 1 < row.Owner.Count, icon: "down");
            menu.Items.Add(new Separator());
            Item(menu, "删除（含子步骤）", DeleteSelected, "Delete", icon: "delete", danger: true);
        }
        else if (row?.Owner != null)
        {
            // 否则 / 结束如果 / 结束循环 / 空分支占位：只有「往这个位置加」有意义
            if (row.Branch != null && row.BranchOwner != null)
            {
                Item(menu, "编辑这一支的条件…", () => EditElif(row.BranchOwner, row.Branch), icon: "edit");
                Item(menu, "删除这一支", () => DeleteElif(row.BranchOwner, row.Branch), icon: "delete", danger: true);
                menu.Items.Add(new Separator());
            }
            else if (row.Parallel != null && row.ParallelOwner != null)
            {
                Item(menu, "改名称 / 输出…", () => EditParallelBranch(row.ParallelOwner, row.Parallel, attached: true), icon: "edit");
                Item(menu, "删除这一支", () => DeleteParallelBranch(row.ParallelOwner, row.Parallel), icon: "delete", danger: true);
                menu.Items.Add(new Separator());
            }

            Item(menu, "粘贴到此处", () => PasteAt(row.Owner!, row.Index),
                "Ctrl+V", _stepClipboard.Count > 0, icon: "paste");
            Item(menu, "粘贴步骤（文本）到此处", PasteStepsFromText,
                "Ctrl+Shift+V", ClipboardHasText(), icon: "paste");
            menu.Items.Add(InsertUnitMenu(menu, "插入动作单元到此处", row.Owner, row.Index));
        }
        else
        {
            Item(menu, "粘贴到末尾", () => PasteAt(_program.Steps, _program.Steps.Count),
                "Ctrl+V", _stepClipboard.Count > 0, icon: "paste");
            Item(menu, "粘贴步骤（文本）到末尾", PasteStepsFromText,
                "Ctrl+Shift+V", ClipboardHasText(), icon: "paste");
            Item(menu, "复制整份动作为文本", CopyStepsAsText, "Ctrl+Shift+C",
                _program.Steps.Count > 0, icon: "copy");
            menu.Items.Add(InsertUnitMenu(menu, "在末尾插入动作单元", _program.Steps, _program.Steps.Count));
            menu.Items.Add(new Separator());
            Item(menu, "全部展开", ExpandAll, enabled: _collapsed.Count > 0, icon: "list");
            Item(menu, "折叠所有块", CollapseAll, enabled: _program.Steps.Count > 0, icon: "list");
        }

        return menu;
    }

    /// <summary>工具箱里某个具体操作 / 例外单元的小菜单：插入并填参数 / 只插入默认参数。</summary>
    private ContextMenu BuildUnitMenu(UnitCatalogEntry entry)
    {
        UnitSpec spec = entry.Spec;
        string? operation = entry.Operation?.Key;
        var menu = NewEditorMenu();
        Item(menu, "插入并填参数", () => InsertStep(spec.Key, operation), icon: "add");
        Item(menu, "只插入（默认参数）", () =>
        {
            var (list, index, _) = InsertionTarget();
            AddStepAtOperation(spec.Key, list, index, openDrawer: false, operation: operation);
        }, icon: "add");
        menu.Items.Add(new Separator());
        Item(menu, "添加到末尾并填参数",
            () => AddStepAtOperation(spec.Key, _program.Steps, _program.Steps.Count, openDrawer: true, operation: operation),
            icon: "add");
        menu.Items.Add(new Separator());
        Item(menu, IsFavorite(entry.Token) ? "取消收藏" : "收藏（置顶）",
            () => ToggleFavorite(entry.Token), icon: "star");
        return menu;
    }

    /// <summary>工具箱模块行的右键菜单：默认操作三项 +「选择操作…」子菜单 + 收藏默认操作。</summary>
    private ContextMenu BuildModuleMenu(UnitSpec spec)
    {
        UnitCatalogEntry defaultEntry = UnitCatalog.DefaultEntry(spec);
        string defaultLabel = UnitCatalog.DefaultOperationLabel(spec);
        var menu = NewEditorMenu();

        Item(menu, $"插入并填参数（默认：{defaultLabel}）", () =>
        {
            var (list, index, _) = InsertionTarget();
            AddStepAtOperation(spec.Key, list, index, openDrawer: true, operation: null);
        }, icon: "add");
        Item(menu, "只插入（默认参数）", () =>
        {
            var (list, index, _) = InsertionTarget();
            AddStepAtOperation(spec.Key, list, index, openDrawer: false, operation: null);
        }, icon: "add");
        menu.Items.Add(new Separator());
        Item(menu, "添加到末尾并填参数",
            () => AddStepAtOperation(spec.Key, _program.Steps, _program.Steps.Count, openDrawer: true, operation: null),
            icon: "add");
        menu.Items.Add(new Separator());

        MenuItem pick = MenuBuild.CreateSubmenu("选择操作…", spec.Icon,
            $"{UnitCatalog.ModuleHint(spec)}；选择具体操作并打开参数抽屉");
        foreach (UnitCatalogEntry entry in UnitCatalog.EntriesFor(spec))
        {
            OperationSpec? op = entry.Operation;
            if (op == null) continue;
            string text = string.Equals(op.Key, spec.DefaultOperation, StringComparison.Ordinal)
                ? $"{op.Label}（默认）"
                : op.Label;
            string? operationKey = op.Key;
            pick.Items.Add(MenuBuild.Item(text, () => InvokeAfterMenuClosed(menu, () =>
            {
                var (list, index, _) = InsertionTarget();
                AddStepAtOperation(spec.Key, list, index, openDrawer: true, operation: operationKey);
            }), icon: spec.Icon, tooltip: $"{spec.Key}#{operationKey}"));
        }
        menu.Items.Add(pick);
        menu.Items.Add(new Separator());
        Item(menu, IsFavorite(defaultEntry.Token)
                ? $"取消收藏默认操作（{defaultLabel}）"
                : $"收藏默认操作（{defaultLabel}）",
            () => ToggleFavorite(defaultEntry.Token), icon: "star");
        return menu;
    }

    /// <summary>按分类列全部可插步骤的单元，点了就插到 <paramref name="list"/> 的第 <paramref name="index"/> 项之前。</summary>
    private MenuItem InsertUnitMenu(ContextMenu menu, string header, List<Step> list, int index)
    {
        var root = MenuBuild.CreateSubmenu(header, "add");

        foreach (var group in StepRegistry.Default.StepUnits
                     .GroupBy(u => u.Spec.Category ?? "")
                     .OrderBy(g => UnitCategories.Rank(g.Key))
                     .ThenBy(g => g.Key, StringComparer.CurrentCulture))
        {
            string categoryName = group.Key.Length == 0 ? "其它" : group.Key;
            var category = MenuBuild.CreateSubmenu(categoryName, "folder");
            foreach (var unit in group.OrderBy(u => u.Spec.Name, StringComparer.CurrentCulture))
            {
                UnitSpec spec = unit.Spec;
                if (spec.DeclaresOperations)
                {
                    string moduleTitle = UnitCatalog.ModuleMenuTitle(spec, categoryName);
                    string moduleTooltip = $"{spec.Key}\n{UnitCatalog.ModuleHint(spec)}；悬停或 → 查看全部操作";
                    UnitSpec capturedSpec = spec;
                    MenuItem sub = MenuBuild.CreateActionableSubmenu(moduleTitle, spec.Icon, moduleTooltip,
                        () => InvokeAfterMenuClosed(menu, () => AddStepAtOperation(capturedSpec.Key, list, index,
                            openDrawer: true, operation: null)));
                    foreach (UnitCatalogEntry entry in UnitCatalog.EntriesFor(spec))
                    {
                        OperationSpec? op = entry.Operation;
                        string text = op == null ? spec.Name : op.Label;
                        string? operationKey = op?.Key;
                        sub.Items.Add(MenuBuild.Item(text, () => InvokeAfterMenuClosed(menu,
                            () => AddStepAtOperation(spec.Key, list, index, openDrawer: true, operation: operationKey)),
                            icon: spec.Icon, tooltip: $"{spec.Key}#{operationKey}"));
                    }
                    category.Items.Add(sub);
                    continue;
                }

                category.Items.Add(UnitItem(menu, spec, list, index));
            }

            root.Items.Add(category);
        }

        return root;
    }

    private MenuItem UnitItem(ContextMenu menu, UnitSpec spec, List<Step> list, int index)
    {
        var item = MenuBuild.Item(spec.Name, () => InvokeAfterMenuClosed(menu,
            () => AddStepAt(spec.Key, list, index, openDrawer: true)), icon: spec.Icon, tooltip: spec.Key);
        return item;
    }

    private void Item(ContextMenu menu, string header, Action click,
        string? gesture = null, bool enabled = true, string? icon = null, bool danger = false)
    {
        var item = MenuBuild.Item(header, () => InvokeAfterMenuClosed(menu, click),
            icon, danger, enabled, gesture);
        menu.Items.Add(item);
    }

    /// <summary>
    /// 菜单项点击后先等菜单真的收起来，再执行命令（下一 Dispatcher 周期）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不能拿 <see cref="ContextMenu.IsOpen"/> 判断「已经收好」：真实点击时 WPF 在
    /// <c>PreviewClick</c> 里就把 IsOpen 置 false 去启动关闭，Popup 还要淡出
    /// （<c>SystemParameters.MenuPopupAnimationKey</c>，通常 150–250ms）才真正收起、
    /// 才触发 <c>Closed</c>。以前添加步骤 / 打开对话框 / 重建列表都同步跑在 Click 里，
    /// 会卡住这段关闭动画，用户看到的就是「点了菜单不立刻收、不跟手」。
    /// </para>
    /// <para>
    /// 所以这里等 <c>Closed</c>（菜单没开时直接排到后台），再在 Dispatcher 后台优先级执行；
    /// 同时记住点击时的动作 / 目标 / 子动作上下文，关窗或期间切了目标就丢弃这次过期请求。
    /// </para>
    /// </remarks>
    private void InvokeAfterMenuClosed(ContextMenu menu, Action action)
    {
        ActionProgram program = _program;
        EditorTarget target = _target;
        SubActionDef? subDef = _subDef;
        bool local = _isLocalSub;

        void Run()
        {
            if (_closed || !IsLoaded) return;
            if (!ReferenceEquals(_program, program) || _target != target
                || !ReferenceEquals(_subDef, subDef) || _isLocalSub != local) return;
            action();
        }

        if (!ReferenceEquals(_openEditorMenu, menu))
        {
            // 菜单本来就没开，或已经彻底收完了：没有关闭过程可等。
            DeferMenuAction(Run);
            return;
        }

        bool done = false;
        DispatcherTimer? timeout = null;

        void Finish()
        {
            if (done) return;
            done = true;
            menu.Closed -= OnClosed;
            timeout?.Stop();
            DeferMenuAction(Run);
        }

        void OnClosed(object? sender, EventArgs e) => Finish();

        menu.Closed += OnClosed;
        if (menu.IsOpen) menu.IsOpen = false;

        // 兜底：Closed 理论上一定来；万一被别处摘掉 / 没触发，别把命令吞了。
        timeout = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        timeout.Tick += (_, _) => Finish();
        timeout.Start();
    }

    private void DeferMenuAction(Action action) =>
        Dispatcher.BeginInvoke(action, DispatcherPriority.Background);

    // ============ 复制 / 粘贴 / 复制一份 / 批量删除与跳过 ============

    private static bool AllDisabled(IReadOnlyList<StepRow> rows) =>
        rows.Count > 0 && rows.All(r => r.Step!.Disabled);

    private void CopySelected()
    {
        List<StepRow> rows = SelectedRows();
        if (rows.Count == 0) return;

        _stepClipboard.Clear();
        foreach (StepRow row in rows) _stepClipboard.Add(row.Step!.Clone());
        SetStatus($"已复制 {rows.Count} 步", hint: true);
    }

    private void DuplicateSelected()
    {
        List<StepRow> rows = SelectedRows();
        if (rows.Count == 0) return;

        PushUndo(rows.Count == 1 ? "复制一份" : $"复制一份（{rows.Count} 步）");

        var copies = new List<Step>();
        // 从后往前插，前面的行下标不会被打乱
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            StepRow row = rows[i];
            Step copy = row.Step!.Clone();
            row.Owner!.Insert(Math.Min(row.Index + 1, row.Owner.Count), copy);
            copies.Insert(0, copy);
        }

        SelectSteps(copies);
    }

    private void PasteAt(List<Step> list, int index) =>
        InsertSteps(_stepClipboard, list, index, null);

    /// <summary>
    /// 把一组步骤插到 <paramref name="list"/> 的第 <paramref name="index"/> 项之前
    /// （步骤剪贴板与「粘贴步骤（文本）」共用这一条路：Undo + 插入 + 选中）。
    /// </summary>
    private void InsertSteps(IReadOnlyList<Step> steps, List<Step> list, int index, string? label)
    {
        if (steps.Count == 0) return;

        PushUndo(label ?? (steps.Count == 1 ? "粘贴步骤" : $"粘贴 {steps.Count} 步"));

        int at = Math.Clamp(index, 0, list.Count);
        var inserted = new List<Step>();
        foreach (Step step in steps)
        {
            Step copy = step.Clone();
            list.Insert(at++, copy);
            inserted.Add(copy);
        }

        SelectSteps(inserted);
    }

    private void ToggleDisabledSelected()
    {
        List<StepRow> rows = SelectedRows();
        if (rows.Count == 0) return;

        bool disable = !AllDisabled(rows);
        PushUndo(disable ? "跳过步骤" : "启用步骤");
        foreach (StepRow row in rows) row.Step!.Disabled = disable;
        ReloadRows();
    }

    /// <summary>删除选中的步骤（含子步骤）。被另一个选中步骤包含的后代只删一次。</summary>
    private void DeleteSelected()
    {
        List<StepRow> rows = SelectedRows();
        if (rows.Count == 0)
        {
            StepRow? single = SelectedRow();
            if (single?.Step != null && single.Owner != null) rows.Add(single);
        }
        if (rows.Count == 0) return;

        List<StepRow> roots = rows
            .Where(r => !rows.Any(o => !ReferenceEquals(o, r) && ContainsStep(o.Step!, r.Step!)))
            .ToList();

        int withChildren = roots.Count(r =>
            r.Step!.Body.Count + r.Step.Then.Count + r.Step.Else.Count
            + r.Step.Elif.Sum(b => b.Steps.Count)
            + r.Step.Branches.Sum(b => b.Steps.Count) > 0);

        string message = roots.Count == 1
            ? $"「{StepSummary.Title(roots[0].Step!)}」带有子步骤，会一起删除。"
            : $"选中的 {roots.Count} 步会被删除"
              + (withChildren > 0 ? $"，其中 {withChildren} 步带有子步骤。" : "。");

        // 单步且没子步骤时直接删（和以前一样），只有批量或带子步骤才确认
        if ((roots.Count > 1 || withChildren > 0)
            && !ConfirmDialog.Confirm(this, "删除步骤", message, danger: true)) return;

        PushUndo(roots.Count == 1 ? "删除步骤" : $"删除 {roots.Count} 步");

        foreach (var group in roots.GroupBy(r => r.Owner!))
            foreach (StepRow row in group.OrderByDescending(r => r.Index))
                group.Key.Remove(row.Step!);

        ReloadRows();
    }

    /// <summary>重建列表后把这几步一起选中（粘贴 / 复制一份后）。</summary>
    private void SelectSteps(IReadOnlyList<Step> steps)
    {
        ReloadRows(steps.Count > 0 ? steps[0] : null);
        for (int i = 1; i < steps.Count; i++)
        {
            var row = _rows.FirstOrDefault(r => ReferenceEquals(r.Step, steps[i]));
            if (row != null) StepList.SelectedItems.Add(row);
        }
    }

    /// <summary><paramref name="ancestor"/> 的分支里（任意深度）有没有 <paramref name="candidate"/>。</summary>
    private static bool ContainsStep(Step ancestor, Step candidate)
    {
        foreach (Branch branch in ancestor.Elif)
        {
            foreach (Step child in branch.Steps)
            {
                if (ReferenceEquals(child, candidate) || ContainsStep(child, candidate)) return true;
            }
        }
        foreach (Step child in ancestor.Then)
        {
            if (ReferenceEquals(child, candidate) || ContainsStep(child, candidate)) return true;
        }
        foreach (Step child in ancestor.Else)
        {
            if (ReferenceEquals(child, candidate) || ContainsStep(child, candidate)) return true;
        }
        foreach (Step child in ancestor.Body)
        {
            if (ReferenceEquals(child, candidate) || ContainsStep(child, candidate)) return true;
        }
        foreach (ParallelBranch branch in ancestor.Branches)
        {
            foreach (Step child in branch.Steps)
            {
                if (ReferenceEquals(child, candidate) || ContainsStep(child, candidate)) return true;
            }
        }
        return false;
    }
}
