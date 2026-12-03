using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 左栏导航：动作单元 / 子动作 / 公共子动作。
/// </summary>
/// <remarks>
/// <para>
/// 三页共用中间「步骤」与右侧「变量」两栏：切到子动作时把 <see cref="_program"/> 换成子动作的
/// 模型（与独立子动作窗口同一套编辑代码），切回动作再换回来。动作本体的对象一直是
/// <see cref="_actionProgram"/>，切走前把名称 / 变量表（界面上现读）同步回去。
/// </para>
/// <para>
/// 动作内子动作跟着动作的「确定」一起保存；公共子动作是独立文件，按「确定」时写回
/// <see cref="SubActionStore"/>，取消则整窗丢弃。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    private enum EditorTarget { Action, LocalSub, GlobalSub }

    private EditorTarget _target = EditorTarget.Action;
    private bool _navReady;
    private bool _switching;
    private string _baseTitle = "动作";

    /// <summary>公共子动作加载时的模型签名：按「确定」时只写回签名变了的。</summary>
    private readonly Dictionary<SubActionDef, string> _globalBaselines = new();

    private readonly List<SubNavRow> _subRows = new();
    private readonly List<SubNavRow> _globalRows = new();
    private bool _globalLoaded;

    /// <summary>列表里的一行（本地 / 全局子动作都走这里）。</summary>
    private sealed record SubNavRow(SubActionDef Def, bool Local)
    {
        public string Name => string.IsNullOrWhiteSpace(Def.Name) ? Def.Id : Def.Name!;

        public string Detail => $"{Def.Id} · {Def.Steps.Count} 步";
    }

    // ============ 导航 ============

    private void TargetNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_navReady || _switching || _actionProgram == null) return;

        switch (TargetNav.SelectedIndex)
        {
            case 1:
                ShowSubPage(local: true);
                break;
            case 2:
                ShowSubPage(local: false);
                break;
            default:
                ShowToolboxPage();
                break;
        }
    }

    private void ShowToolboxPage()
    {
        if (_subDef != null && _actionProgram != null && !SwitchToAction()) { RestoreNavSelection(); return; }
        SetPageChrome(toolbox: true);
    }

    private void SetPageChrome(bool toolbox)
    {
        _switching = true;
        try
        {
            CategoryNavPane.Visibility = toolbox ? Visibility.Visible : Visibility.Collapsed;
            ToolboxPane.Visibility = toolbox ? Visibility.Visible : Visibility.Collapsed;
            SubListPane.Visibility = toolbox ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _switching = false;
        }
    }

    private void RestoreNavSelection()
    {
        _switching = true;
        try { TargetNav.SelectedIndex = _subDef == null ? 0 : (_isLocalSub ? 1 : 2); }
        finally { _switching = false; }
    }

    private void ShowSubPage(bool local)
    {
        if (!ConfirmReplaceDrawer()) { RestoreNavSelection(); return; }
        CloseDrawer();

        // 从「本地子动作」页切到「公共子动作」页：中间栏先回动作，别一边显示另一类的子动作。
        if (_subDef != null && _isLocalSub != local && _actionProgram != null && !SwitchToAction())
        {
            RestoreNavSelection();
            return;
        }

        SetPageChrome(toolbox: false);

        SubListTitle.Text = local ? "动作内子动作" : "公共子动作";
        SubListHint.Text = local
            ? "只属于当前动作，随动作保存 / 分享，不进公共库。新建 / 删除 / 改 id 用本页上方按钮。"
            : "全局子动作库；新建 / 删除 / 改完都按「确定」一起写回 subactions/，取消则整窗丢弃。";

        BuildSubList(local);

        SubNavRow? current = _subRows.FirstOrDefault(row =>
            _subDef != null && ReferenceEquals(row.Def, _subDef) && row.Local == local);

        // 只高亮正在编辑的那条；首次进来不替用户打开第一项（点击才切编辑目标）。
        _switching = true;
        try { SubActionList.SelectedItem = current; }
        finally { _switching = false; }

        if (_subRows.Count == 0 && _subDef != null && _isLocalSub == local) SwitchToAction();
    }

    private void BuildSubList(bool local)
    {
        _subRows.Clear();

        if (local)
        {
            foreach (SubActionDef def in _actionProgram?.SubActions ?? new List<SubActionDef>())
                if (!string.IsNullOrWhiteSpace(def.Id)) _subRows.Add(new SubNavRow(def, true));
        }
        else
        {
            EnsureGlobalRows();
            _subRows.AddRange(_globalRows);
        }

        SubActionList.ItemsSource = null;
        SubActionList.ItemsSource = _subRows;

        SubRenameButton.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        if (_subRows.Count == 0)
            SubListHint.Text = local
                ? "还没有动作内子动作：点上方「+ 新建」创建，建好会出现在这里。"
                : "还没有公共子动作：点上方「+ 新建」创建；按「确定」写回 subactions/。";
    }

    /// <summary>公共子动作只在第一次进页面时读库；之后靠内存列表承接新建 / 删除。</summary>
    private void EnsureGlobalRows()
    {
        if (_globalLoaded) return;

        _globalRows.Clear();
        foreach (SubActionDef def in SubActionStore.LoadAll().OrderBy(d => d.Name))
        {
            if (string.IsNullOrWhiteSpace(def.Id)) continue;
            _globalRows.Add(new SubNavRow(def, false));
            _globalBaselines[def] = Signature(def);
        }

        _globalLoaded = true;
    }

    internal static string Signature(SubActionDef def) =>
        System.Text.Json.JsonSerializer.Serialize(def, LTools.Config.ConfigBundle.Options);

    internal static string Signature(ActionProgram program) =>
        System.Text.Json.JsonSerializer.Serialize(program, LTools.Config.ConfigBundle.Options);

    private void SubActionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switching) return;
        OpenSelectedSub();
    }

    private void OpenSelectedSub()
    {
        if (SubActionList.SelectedItem is not SubNavRow row) return;
        OpenSub(row.Def, row.Local);
    }

    // ============ 切换编辑目标 ============

    private bool SwitchToAction()
    {
        if (_actionProgram == null) return true;
        if (!ConfirmReplaceDrawer()) return false;
        if (_subDef == null) return true;
        CloseDrawer();

        SyncCurrentTarget();

        _subDef = null;
        _isLocalSub = false;
        _localOwner = null;
        _program = _actionProgram;
        _target = EditorTarget.Action;
        LoadTargetUi();
        return true;
    }

    private void OpenSub(SubActionDef def, bool local)
    {
        if (_subDef != null && ReferenceEquals(_subDef, def) && _isLocalSub == local) return;
        if (!ConfirmReplaceDrawer())
        {
            RestoreNavSelection();
            return;
        }
        CloseDrawer();

        SyncCurrentTarget();

        _subDef = def;
        _isLocalSub = local;
        _localOwner = local ? _actionProgram : null;
        _target = local ? EditorTarget.LocalSub : EditorTarget.GlobalSub;
        _program = ProgramOf(def);
        LoadTargetUi();
    }

    /// <summary>把界面上的名称 / 说明 / 图标 / 变量表 / 步骤写回当前目标的模型。</summary>
    private void SyncCurrentTarget()
    {
        string name = (NameBox.Text ?? "").Trim();
        string description = (DescriptionBox.Text ?? "").Trim();
        string icon = IconPicker.SelectedIcon ?? "";
        List<VariableDef> variables = ReadVariables(tolerant: true) ?? new List<VariableDef>();

        if (_subDef != null)
        {
            _subDef.Name = name;
            _subDef.Description = description;
            _subDef.Icon = icon;

            _subDef.Variables.Clear();
            foreach (VariableDef variable in variables) _subDef.Variables.Add(variable.Clone());

            _subDef.Steps.Clear();
            foreach (Step step in _program.Steps) _subDef.Steps.Add(step.Clone());
            return;
        }

        if (_actionProgram == null) return;

        _actionProgram.Name = name;
        _actionProgram.Description = description;
        _actionProgram.Icon = icon;

        _actionProgram.Variables.Clear();
        foreach (VariableDef variable in variables) _actionProgram.Variables.Add(variable.Clone());

        if (_draft != null)
        {
            _draft.Name = name;
            _draft.Icon = icon;
        }
    }

    private static ActionProgram ProgramOf(SubActionDef def)
    {
        var program = new ActionProgram
        {
            Id = def.Id,
            Name = def.Name,
            Icon = def.Icon,
            Description = def.Description,
        };

        foreach (VariableDef variable in def.Variables) program.Variables.Add(variable.Clone());
        foreach (Step step in def.Steps) program.Steps.Add(step.Clone());
        return program;
    }

    /// <summary>换完 <see cref="_program"/> 后重建两栏；撤销栈按目标隔离，直接清空。</summary>
    private void LoadTargetUi()
    {
        NameBox.Text = _program.Name ?? "";
        DescriptionBox.Text = _program.Description ?? "";
        IconPicker.SelectedIcon = string.IsNullOrWhiteSpace(_program.Icon)
            ? IconCatalog.Default
            : _program.Icon;

        IconSection.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;
        CodeHint.Visibility = _isSubAction ? Visibility.Visible : Visibility.Collapsed;

        if (_isSubAction)
        {
            CodeHint.Text = (_isLocalSub ? "动作内调用名：" : "调用名：") + _program.Id;
            EmptyHint.Text = "（空子动作）从左侧点一个动作单元开始，例如：设置变量 → 提示弹窗";
            VariablesHint.Text = "子动作的变量：输入 = 调用方传入；输出 = 运行完带回；本地 = 只在子动作里用。";
        }
        else
        {
            VariablesHint.Text =
                "步骤写出的变量（输出、设置变量）会自动登记在这里。方向选「输入」的变量会在运行前问你，" +
                "填过的值会记住；「本地」直接用默认值。";
        }

        string label = _isSubAction
            ? (_isLocalSub ? "动作内子动作" : "公共子动作") + "：" + DisplayName()
            : "";
        StepsHeader.Text = label.Length > 0 ? "步骤 · " + label : "步骤";
        Title = label.Length > 0 ? _baseTitle + " · " + label : _baseTitle;

        BuildVariableRows();
        ReloadRows();
        SwapUndoStack();

        _issueByStep.Clear();
        _diagnostics.Clear();
        RefreshDiagnosticBar();
    }

    private string DisplayName() =>
        string.IsNullOrWhiteSpace(_program.Name) ? _program.Id : _program.Name!;

    // ============ 脏标记 / 公共子动作保存 ============

    /// <summary>有公共子动作的内容和打开时不一样（按「确定」要写回库）。</summary>
    private bool GlobalSubsChanged()
    {
        if (_newGlobalIds.Count > 0 || _deletedGlobalIds.Count > 0) return true;

        foreach (KeyValuePair<SubActionDef, string> pair in _globalBaselines)
            if (!string.Equals(pair.Value, Signature(pair.Key), StringComparison.Ordinal))
                return true;

        return false;
    }

    /// <summary>「确定」时把新建 / 删除 / 改过的公共子动作写回库；失败就留在窗口里。</summary>
    private bool SaveGlobalSubs()
    {
        foreach (string id in _deletedGlobalIds.ToList())
        {
            try
            {
                SubActionStore.Delete(id);
                _deletedGlobalIds.Remove(id);
            }
            catch (Exception ex)
            {
                ConfirmDialog.Info(this, "保存公共子动作", $"删除子动作「{id}」失败：{ex.Message}");
                return false;
            }
        }

        foreach (KeyValuePair<SubActionDef, string> pair in _globalBaselines.ToList())
        {
            SubActionDef def = pair.Key;
            if (string.Equals(pair.Value, Signature(def), StringComparison.Ordinal)) continue;

            bool createNew = _newGlobalIds.Contains(def.Id) || pair.Value.Length == 0;
            try
            {
                SubActionStore.Save(def, createNew);
                _globalBaselines[def] = Signature(def);
                _newGlobalIds.Remove(def.Id);
            }
            catch (Exception ex)
            {
                ConfirmDialog.Info(this, "保存公共子动作", $"「{def.Name}」写回子动作库失败：{ex.Message}");
                return false;
            }
        }

        return true;
    }
}
