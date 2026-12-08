using System;
using System.Linq;
using System.Windows;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 「调用子动作」行的跳转：打开被调用的子动作，之后还能一键回到调用处。
/// </summary>
/// <remarks>
/// <para>
/// 目标解析是纯逻辑（<see cref="SubActionLookup"/>）：动作内优先、公共库兜底；
/// 变量 / 模板做 id 的步骤运行前才知道调谁，不假装能打开。
/// </para>
/// <para>
/// 跳转复用左侧「子动作 / 公共子动作」页，不另开窗口；切走前跟手动切目标一样
/// 同步当前模型、收尾抽屉。返回时按记住的目标切回去，并把发起跳转的那一步选中。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    /// <summary>跳转前停在哪：目标、调用它的那一步、以及当时编辑的子动作。</summary>
    private sealed record JumpOrigin(EditorTarget Target, Step Step, SubActionDef? Sub, bool Local);

    private JumpOrigin? _jumpOrigin;

    private void JumpSubAction_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { Step: { } step }) JumpToSubAction(step);
    }

    /// <summary>打开这一步调用的子动作（动作内优先、公共库兜底）。</summary>
    private void JumpToSubAction(Step step)
    {
        if (_actionProgram == null) return;

        SubActionMatch match = SubActionLookup.Resolve(step, _actionProgram,
            includeDrafts: DraftSubActions.IsDraftRoot(ResourceRoot));
        switch (match.Scope)
        {
            case SubActionScope.none:
                SetStatus("这一步还没选子动作：双击它先选一个", hint: true);
                return;
            case SubActionScope.dynamic:
                ConfirmDialog.Info(this, "打开子动作",
                    "这一步的子动作是按变量 / 模板选的，运行前才知道调哪一个，没法直接打开。");
                return;
            case SubActionScope.missing:
                ConfirmDialog.Info(this, "打开子动作",
                    $"找不到子动作「{match.Id}」，可能已经删除或改名。\n"
                    + "到左侧「子动作 / 公共子动作」页重新选一个。");
                return;
            case SubActionScope.draft:
                ConfirmDialog.Info(this, "打开子动作",
                    $"「{match.Id}」是暂存区里的子动作草稿（还没采纳）。\n"
                    + "到面板「暂存区」页里打开它；采纳成正式子动作后这里才能跳转。");
                return;
        }

        // 跳转前跟手动切目标一样收尾：抽屉里有没保存的表单先问一句。
        if (!ConfirmReplaceDrawer()) return;
        CloseDrawer();

        var origin = new JumpOrigin(_target, step, _subDef, _isLocalSub);
        OpenSubTarget(match);

        _jumpOrigin = origin;
        JumpBackButton.Visibility = Visibility.Visible;
    }

    private void JumpBack_Click(object sender, RoutedEventArgs e) => JumpBack();

    /// <summary>回到跳转前的位置，并选中发起跳转的那一步。</summary>
    private void JumpBack()
    {
        JumpOrigin? origin = _jumpOrigin;
        if (origin == null) return;
        if (!ConfirmReplaceDrawer()) return;
        CloseDrawer();

        _jumpOrigin = null;
        JumpBackButton.Visibility = Visibility.Collapsed;

        if (origin.Target == EditorTarget.Action)
        {
            NavigateToActionPage();
        }
        else
        {
            if (origin.Sub == null) return;
            if (!origin.Local) EnsureGlobalRowsNow();
            NavigateToSubPage(origin.Local);
            SelectSubRow(origin.Sub, origin.Local);
            OpenSub(origin.Sub, origin.Local);
        }

        EnsureTargetUiLoaded();
        ReloadRows(origin.Step);
        SetStatus("已回到调用处", hint: true);
    }

    /// <summary>切到目标子动作所在的那一页并打开它。</summary>
    private void OpenSubTarget(SubActionMatch match)
    {
        bool local = match.Scope == SubActionScope.local;
        SubActionDef def = match.Def!;

        if (!local)
        {
            // 公共库还没读：先同步读一次，列表里立刻能看到它，打开的也是列表里那一条。
            EnsureGlobalRowsNow();
            if (!_globalRows.Any(row => ReferenceEquals(row.Def, def)))
                _globalRows.Add(new SubNavRow(def, false));
        }

        NavigateToSubPage(local);
        SelectSubRow(def, local);
        OpenSub(def, local);
    }

    /// <summary>切回「动作单元」页（事件里会顺便把中间栏切回动作）。</summary>
    private void NavigateToActionPage()
    {
        if (TargetNav.SelectedIndex != 0) TargetNav.SelectedIndex = 0;
        else ShowToolboxPage();
    }

    /// <summary>切到「子动作 / 公共子动作」页；已经在这一页就只重建列表。</summary>
    private void NavigateToSubPage(bool local)
    {
        int index = local ? 1 : 2;
        if (TargetNav.SelectedIndex != index) TargetNav.SelectedIndex = index;
        else ShowSubPage(local);
    }
}
