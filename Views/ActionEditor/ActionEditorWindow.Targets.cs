using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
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
    /// <remarks>
    /// 名称与步数都从模型现算；<see cref="Refresh"/> 在名称框输入时实时通知列表，
    /// 不必等切目标 / 保存后重建（以前左栏一直停在打开时那个名字）。
    /// </remarks>
    private sealed class SubNavRow : INotifyPropertyChanged
    {
        public SubNavRow(SubActionDef def, bool local)
        {
            Def = def;
            Local = local;
        }

        public SubActionDef Def { get; }
        public bool Local { get; }

        public string Name => string.IsNullOrWhiteSpace(Def.Name) ? Def.Id : Def.Name!;

        public string Detail => $"{Def.Id} · {Def.Steps.Count} 步";

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
        }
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
        SubActionList.ItemsSource = null;
        _subRows.Clear();

        if (local)
        {
            foreach (SubActionDef def in _actionProgram?.SubActions ?? new List<SubActionDef>())
                if (!string.IsNullOrWhiteSpace(def.Id)) _subRows.Add(new SubNavRow(def, true));
        }
        else if (_globalLoaded)
        {
            _subRows.AddRange(_globalRows);
        }
        else
        {
            // 首次进公共子动作页：先读盘的话这一拍就是几十上百毫秒的白屏，排到后台去读，
            // 读回来再贴（新建的条目先留在列表里，读回来按 id 合并）。
            _subRows.AddRange(_globalRows);
            StartGlobalLoad();
        }

        SubActionList.ItemsSource = _subRows;

        SubRenameButton.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        if (!local && !_globalLoaded && _subRows.Count == 0)
            SubListHint.Text = "正在读取公共子动作…";
        else if (_subRows.Count == 0)
            SubListHint.Text = local
                ? "还没有动作内子动作：点上方「+ 新建」创建，建好会出现在这里。"
                : "还没有公共子动作：点上方「+ 新建」创建；按「确定」写回 subactions/。";
    }

    /// <summary>公共子动作只在第一次进页面时读库（后台线程）；之后靠内存列表承接新建 / 删除。</summary>
    private void EnsureGlobalRows()
    {
        if (_globalLoaded) return;
        StartGlobalLoad();
    }

    /// <summary>
    /// 同步读一次公共子动作库（跳转「调用子动作」时用）：列表里立刻有目标，
    /// 打开的就是列表里那一条；在途的异步读取作废，免得它晚一拍把列表重建一遍。
    /// </summary>
    private void EnsureGlobalRowsNow()
    {
        if (_globalLoaded) return;

        _globalLoadGeneration++;
        _globalLoading = false;
        ApplyGlobalRows(SubActionStore.LoadAll());
    }

    private bool _globalLoading;
    private int _globalLoadGeneration;

    /// <summary>先把「正在读取」画出来，再在后台线程读整个库；读回来由 <see cref="ApplyGlobalLoad"/> 贴上。</summary>
    private void StartGlobalLoad()
    {
        if (_globalLoaded || _globalLoading) return;

        _globalLoading = true;
        int generation = ++_globalLoadGeneration;
        Task.Run(() => SubActionStore.LoadAll()).ContinueWith(task =>
        {
            // 窗口可能已经关了：关了的 Dispatcher 再 BeginInvoke 会抛。
            try
            {
                if (Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(new Action(() => ApplyGlobalLoad(generation, task)),
                    DispatcherPriority.Background);
            }
            catch (InvalidOperationException)
            {
                // 关窗时 Dispatcher 正在收尾，读回来的结果没人要了。
            }
        });
    }

    private void ApplyGlobalLoad(int generation, Task<IReadOnlyList<SubActionDef>> task)
    {
        _globalLoading = false;
        if (generation != _globalLoadGeneration || !IsLoaded) return;

        if (task.IsFaulted)
        {
            SubListHint.Text = "读取公共子动作失败：" + task.Exception?.GetBaseException().Message;
            return;
        }

        // 读盘期间可能已经点过「+ 新建」：那些还没落盘的条目要留着，别被整库覆盖掉。
        ApplyGlobalRows(task.Result);

        if (TargetNav.SelectedIndex != 2) return;

        // 还在这一页：把读到的行贴上去，并保住正在编辑的那条高亮。
        BuildSubList(local: false);
        SubNavRow? current = _subRows.FirstOrDefault(row =>
            _subDef != null && ReferenceEquals(row.Def, _subDef) && !row.Local);
        _switching = true;
        try { SubActionList.SelectedItem = current; }
        finally { _switching = false; }
    }

    /// <summary>把读到的公共子动作贴进列表：新建未落盘的留着，已删除的跳过。</summary>
    private void ApplyGlobalRows(IReadOnlyList<SubActionDef> defs)
    {
        List<SubNavRow> created = _globalRows.Where(r => _newGlobalIds.Contains(r.Def.Id)).ToList();

        _globalRows.Clear();
        foreach (SubActionDef def in defs)
        {
            if (_deletedGlobalIds.Contains(def.Id)) continue;
            if (created.Any(r => string.Equals(r.Def.Id, def.Id, StringComparison.OrdinalIgnoreCase))) continue;
            _globalRows.Add(new SubNavRow(def, false));
        }
        _globalRows.AddRange(created);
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

        // 只给真正打开过的公共子动作记基线：没动过的不用在进页面时逐个序列化。
        if (!local && !_globalBaselines.ContainsKey(def)) _globalBaselines[def] = Signature(def);

        _subDef = def;
        _isLocalSub = local;
        _localOwner = local ? _actionProgram : null;
        _target = local ? EditorTarget.LocalSub : EditorTarget.GlobalSub;
        _program = ProgramOf(def);
        LoadTargetUi();
    }

    /// <summary>把界面上的名称 / 说明 / 图标 / 变量表 / 步骤写回当前目标的模型。</summary>
    /// <remarks>
    /// 刚切完目标、两栏重建还排在下一帧时，界面上的步骤行 / 变量行仍是上一个目标的；
    /// 这时模型才是这次的真相，只回写名称 / 说明 / 图标，别把旧行读进新目标。
    /// </remarks>
    private void SyncCurrentTarget()
    {
        // 脚本动作的源码视图：切目标前先把编辑器里的源码写回去，别让切换吞掉改动。
        PushScriptSource();

        string name = (NameBox.Text ?? "").Trim();
        string description = (DescriptionBox.Text ?? "").Trim();
        string icon = IconPicker.SelectedIcon ?? "";

        if (_targetLoadPending)
        {
            ApplyChromeToModel(name, description, icon);
            return;
        }

        // 界面上还停着上一个目标的旧行时，先让这次切换的重建落地，别把旧变量写进新目标。
        EnsureTargetUiLoaded();

        List<VariableDef> variables = ReadVariables(tolerant: true) ?? new List<VariableDef>();

        if (_subDef != null)
        {
            RewriteNameReferences(_subDef.Name, name);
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
        WriteRunSettings(_actionProgram);

        _actionProgram.Variables.Clear();
        foreach (VariableDef variable in variables) _actionProgram.Variables.Add(variable.Clone());

        if (_draft != null)
        {
            _draft.Name = name;
            _draft.Icon = icon;
        }
    }

    /// <summary>名称 / 说明 / 图标：界面已经换到新目标，直接落进模型。</summary>
    private void ApplyChromeToModel(string name, string description, string icon)
    {
        if (_subDef != null)
        {
            RewriteNameReferences(_subDef.Name, name);
            _subDef.Name = name;
            _subDef.Description = description;
            _subDef.Icon = icon;
            return;
        }

        if (_actionProgram == null) return;

        _actionProgram.Name = name;
        _actionProgram.Description = description;
        _actionProgram.Icon = icon;
        WriteRunSettings(_actionProgram);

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

    /// <summary>换完 <see cref="_program"/> 后重建两栏；撤销栈按目标隔离。</summary>
    /// <remarks>
    /// 名称 / 标题 / 页签这些轻的部分当场更新（点完立刻看得见），步骤与变量两栏的整树重建
    /// 排到下一帧：先让点击的选中态画出来，再干活。重建期间盖住中间 / 右栏，避免把
    /// 还没换过来的旧行当成新目标编辑。
    /// </remarks>
    private void LoadTargetUi()
    {
        ApplyTargetChrome();
        SwapUndoStack();

        _issueByStep.Clear();
        _diagnostics.Clear();
        RefreshDiagnosticBar();

        _targetLoadPending = true;
        int generation = ++_targetLoadGeneration;
        UpdateTargetBusy(true);
        Dispatcher.BeginInvoke(new Action(() => FlushTargetUi(generation)),
            DispatcherPriority.Background);
    }

    /// <summary>名称 / 图标 / 标题 / 提示这些便宜的部分：立即生效。</summary>
    private void ApplyTargetChrome()
    {
        ClearNameError();
        NameBox.Text = _program.Name ?? "";
        DescriptionBox.Text = _program.Description ?? "";
        ReadRunSettings(_program);
        IconPicker.SelectedIcon = string.IsNullOrWhiteSpace(_program.Icon)
            ? IconCatalog.Default
            : _program.Icon;

        IconSection.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;
        UpdateCodeHint();

        if (_isSubAction)
        {
            EmptyHint.Text = "（空子动作）从左侧点一个动作单元开始，例如：设置变量 → 提示弹窗";
            VariablesHint.Text = "子动作的变量：输入 = 调用方传入（可标必填、写说明）；输出 = 运行完带回；本地 = 只在子动作里用。";
        }
        else
        {
            EmptyHint.Text = "提示：点一下动作单元先落位、再填参数；双击步骤改参数；拖到步骤之间可以调顺序";
            VariablesHint.Text =
                "步骤写出的变量（输出、设置变量）会自动登记在这里。方向选「输入」的变量会在运行前问你，" +
                "填过的值会记住；「本地」直接用默认值。";
        }

        RefreshTargetTitle();
    }

    /// <summary>
    /// 名称框实时同步：左栏子动作列表与中间标题不等保存 / 切目标就跟着改。
    /// </summary>
    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ActionNameRules.Normalize(NameBox.Text).Length > 0) ClearNameError();
        if (_subDef == null) return;

        string name = (NameBox.Text ?? "").Trim();
        RewriteNameReferences(_subDef.Name, name);
        _program.Name = name;   // 标题 / 列表共用这一个名字
        _subDef.Name = name;

        foreach (SubNavRow row in _subRows)
            if (row.Local == _isLocalSub && ReferenceEquals(row.Def, _subDef)) row.Refresh();

        RefreshTargetTitle();
    }

    /// <summary>名称为空拦保存：切到「基本」页、展开右栏、聚焦名称框并标红提示。</summary>
    private void ShowNameError(string message)
    {
        RevealRightTab(BasicTab);
        NameErrorText.Text = message;
        NameErrorText.Visibility = Visibility.Visible;
        NameErrorRing.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(NameBox, message);
        NameBox.Focus();
        NameBox.SelectAll();
        // 刚从别的页签切回「基本」页时控件可能还没完成布局，渲染后补一次聚焦（同 ValueField 选择器）。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (NameErrorText?.Visibility != Visibility.Visible) return;
            NameBox.Focus();
            NameBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    /// <summary>清掉名称错误态（改名、切目标、恢复自动存盘或保存通过时调用）。</summary>
    private void ClearNameError()
    {
        if (NameErrorText == null || NameErrorRing == null) return;
        NameErrorText.Text = "";
        NameErrorText.Visibility = Visibility.Collapsed;
        NameErrorRing.Visibility = Visibility.Collapsed;
        AutomationProperties.SetHelpText(NameBox, "");
    }

    /// <summary>子动作的标题与窗口标题：正在编辑的名字（<see cref="DisplayName"/> 读 <c>_program.Name</c>）。</summary>
    /// <remarks>独立子动作窗口（<c>_actionProgram == null</c>）的标题由调用方给，不在这里改。</remarks>
    private void RefreshTargetTitle()
    {
        if (_actionProgram == null) return;

        if (!_isSubAction)
        {
            _targetHeader = "步骤";
            Title = _baseTitle;
            UpdateStepsHeader();
            return;
        }

        string label = (_isLocalSub ? "动作内子动作" : "公共子动作") + "：" + DisplayName();
        _targetHeader = "步骤 · " + label;
        Title = _baseTitle + " · " + label;
        UpdateStepsHeader();
    }

    /// <summary>
    /// 子动作的调用名（= id）：显示成可选中的只读文本，旁边有「复制」按钮。
    /// 调用子动作时 <c>subAction</c> 填的就是这个名字。
    /// </summary>
    private void UpdateCodeHint()
    {
        if (!_isSubAction)
        {
            CodeHintPanel.Visibility = Visibility.Collapsed;
            return;
        }

        CodeHintPanel.Visibility = Visibility.Visible;
        CodeHint.Text = (_isLocalSub ? "动作内调用名：" : "调用名：") + _program.Id;
        CodeHint.Tag = _program.Id;
    }

    private void CopyCodeHint_Click(object sender, RoutedEventArgs e)
    {
        string id = CodeHint.Tag as string ?? _program.Id;
        if (string.IsNullOrWhiteSpace(id)) return;

        try
        {
            Clipboard.SetText(id);
            SetStatus($"已复制调用名：{id}", hint: true);
        }
        catch (Exception ex)
        {
            // 剪贴板被别的程序占着时只提示，不弹模态框打断编辑。
            SetStatus("复制调用名失败：" + ex.Message, hint: true);
        }
    }

    private string _targetHeader = "步骤";
    private int _targetLoadGeneration;
    private bool _targetLoadPending;

    /// <summary>排到下一帧的重建：只有还是最新一次切换才执行。</summary>
    private void FlushTargetUi(int generation)
    {
        if (!_targetLoadPending || generation != _targetLoadGeneration) return;

        try
        {
            RebuildTargetLists();
        }
        finally
        {
            _targetLoadPending = false;
            UpdateTargetBusy(false);
        }
    }

    /// <summary>任何要读界面（变量表 / 步骤行）的操作先确保目标的两栏已经建好。</summary>
    private void EnsureTargetUiLoaded()
    {
        if (!_targetLoadPending) return;

        // 让排队的那次回调失效，然后当场补上。
        _targetLoadGeneration++;
        try
        {
            RebuildTargetLists();
        }
        finally
        {
            _targetLoadPending = false;
            UpdateTargetBusy(false);
        }
    }

    private void RebuildTargetLists()
    {
        BuildVariableRows();
        ReloadRows();
        RefreshScriptPane();
    }

    private void UpdateTargetBusy(bool busy)
    {
        UpdateStepsHeader();
        StepList.IsEnabled = !busy;
        VariableRows.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    private void UpdateStepsHeader()
    {
        // 脚本动作的源码视图把「步骤」换成「脚本动作」；其它调用点（切换目标时的忙碌态）别把它改回去。
        if (_scriptView && IsScriptOnly(_program))
        {
            StepsHeader.Text = "脚本动作";
            return;
        }

        StepsHeader.Text = _targetLoadPending ? _targetHeader + " · 正在打开…" : _targetHeader;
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
