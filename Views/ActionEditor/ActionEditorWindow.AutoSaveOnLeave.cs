using System;
using System.Collections.Generic;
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

namespace LTools.Views;

/// <summary>
/// 「切走自动保存」：参数表单 / 动作修改后，离开表单、切换步骤或目标、切走窗口、关闭编辑器时
/// 自动把改动写进正式动作（或子动作），失败时留在当前界面并给出可见提示。
/// </summary>
/// <remarks>
/// <para>
/// 与 <c>Autosave.cs</c> 的崩溃恢复副本是两件事：那份只写 <c>cache/editor/</c> 等用户主动恢复，
/// 这里写的是正式内容，走调用方注入的持久化回调（动作写入仍是 <see cref="ActionWrites"/>，
/// 面板结构仍走 <see cref="PanelLibrary"/> / <c>ConfigStore</c>）。
/// </para>
/// <para>
/// 不在每次按键时写盘：表单输入一半的中间值（例如「1」->「15」->「150」）没有保存价值，
/// 还会白白产生撤销与磁盘写入；所有保存都在「离开」边界发生，校验不通过就拦截这次离开。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    /// <summary>动作持久化回调：成功返回 null，失败返回给用户看的错误文案。由 <see cref="ActionEditor"/> 注入。</summary>
    internal Func<ActionDto, string?>? AutoSaveActionHandler { get; set; }

    /// <summary>独立子动作窗口的持久化回调。</summary>
    internal Func<SubActionDef, string?>? AutoSaveSubActionHandler { get; set; }

    private bool _autoSaveOnLeave = true;
    private bool _syncingAutoSaveToggle;
    private bool _autoSaveBusy;

    /// <summary>取消按钮 = 明确放弃当前编辑并关窗，不再触发关闭时自动保存。</summary>
    private bool _discardOnClose;

    internal bool AutoSaveOnLeave => _autoSaveOnLeave;

    /// <summary>
    /// 调用方是否注入了持久化回调（正式入口都会注入；直接构造窗口的冒烟 / 预览没有回调，
    /// 这时「自动保存」无从落盘，保持原来的手动保存 / 关窗确认语义）。
    /// </summary>
    internal bool CanAutoSave => (_actionProgram == null && _isSubAction)
        ? AutoSaveSubActionHandler != null
        : _actionProgram != null && AutoSaveActionHandler != null;

    private void SetupAutoSaveOnLeave()
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)
                ? ConfigLocator.FindPath()
                : ConfigStore.ConfigPath;
            _autoSaveOnLeave = UiStore.Read(path).EditorAutoSaveOnLeave;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor", $"读切走自动保存开关失败：{ex.Message}");
        }

        _syncingAutoSaveToggle = true;
        try
        {
            if (AutoSaveOnLeaveBox != null) AutoSaveOnLeaveBox.IsChecked = _autoSaveOnLeave;
        }
        finally
        {
            _syncingAutoSaveToggle = false;
        }
    }

    private void AutoSaveOnLeave_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingAutoSaveToggle) return;
        bool on = AutoSaveOnLeaveBox?.IsChecked == true;
        if (on == _autoSaveOnLeave) return;
        _autoSaveOnLeave = on;
        SaveAutoSaveOnLeavePreference(on);
        if (!_closed)
        {
            SetAutoSaveResult(on
                ? "切走自动保存：开启"
                : "切走自动保存：关闭（由手动保存）", error: false);
        }
    }

    private static void SaveAutoSaveOnLeavePreference(bool on)
    {
        // 和左右栏收起状态一致：没初始化配置路径的冒烟 / 预览宿主不碰磁盘。
        if (string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)) return;
        try
        {
            UiStore.Modify(ConfigStore.ConfigPath, ui => ui.EditorAutoSaveOnLeave = on);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor", $"保存切走自动保存开关失败：{ex.Message}");
        }
    }

    // ============ 触发入口 ============

    private void OnAutoSaveWindowDeactivated()
    {
        if (_closed || !_autoSaveOnLeave || !CanAutoSave || _autoSaveBusy) return;
        if (OwnedWindows.Cast<Window>().Any(w => w.IsVisible)) return;   // 模态框 / 自己的子窗口不算切走
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed || !_autoSaveOnLeave || !CanAutoSave || _autoSaveBusy) return;
            TryAutoSaveOnLeaveNow("切走窗口");
        }), DispatcherPriority.Input);
    }

    private void OnDrawerFormLostKeyboardFocus(DrawerFrame frame, IInputElement? newFocus)
    {
        if (_closed || !_autoSaveOnLeave || !CanAutoSave || _autoSaveBusy) return;
        if (!ReferenceEquals(_frame, frame) || !frame.Form.HasEdits) return;

        // 只在焦点移到同一扇编辑器的其他地方时触发；弹出选择器 / 切到别的程序由窗口失活或后续动作处理。
        if (newFocus is not DependencyObject next) return;
        if (!ReferenceEquals(Window.GetWindow(next), this)) return;
        if (IsWithin(frame.Form, next)) return;
        // 点「确定 / 取消」由按钮自己的流程收尾：确定会提交，取消是明确放弃，别先自动保存一次。
        if ((CancelButton != null && IsWithin(CancelButton, next))
            || (ConfirmButton != null && IsWithin(ConfirmButton, next)))
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed || !_autoSaveOnLeave || !CanAutoSave || _autoSaveBusy) return;
            if (!ReferenceEquals(_frame, frame) || !frame.Form.HasEdits) return;
            TryAutoSaveOnLeaveNow("离开参数");
        }), DispatcherPriority.Input);
    }

    private bool HasPendingAutoSave()
    {
        if (_frame?.Form.HasEdits == true) return true;
        if (IsDirty()) return true;
        return GlobalSubsChanged();
    }

    /// <summary>
    /// 切换步骤 / 目标前看的是「当前正在编辑的目标」有没有改动：刚在列表里新建、还没打开的公共子动作
    /// 先留在内存里排队（原有「按确定才写回库 / 取消整窗丢弃」语义），不因为切去看它就提前落盘。
    /// </summary>
    private bool HasCurrentTargetPendingChanges()
    {
        if (_frame?.Form.HasEdits == true) return true;
        SyncCurrentTarget();
        if (_target == EditorTarget.GlobalSub && _subDef != null)
            return _globalBaselines.TryGetValue(_subDef, out string? sig)
                   && !string.Equals(sig, Signature(_subDef), StringComparison.Ordinal);
        if (_actionProgram != null)
            return !string.Equals(_actionBaseline, Signature(_actionProgram), StringComparison.Ordinal);
        return _subDef != null
               && !string.Equals(_subBaseline, Signature(_subDef), StringComparison.Ordinal);
    }

    /// <summary>
    /// 执行一次切走自动保存；返回 false 时调用方必须取消切换 / 关闭，保留用户改动。
    /// <paramref name="atExit"/> = 退出动作编辑器 / 关闭窗口等离开边界：此时必须校验名称（空名称定位名称框并拦下）。
    /// 编辑器内部边界（切换步骤 / 目标、离开参数表单、切走窗口等）遇到空名称只延后正式落盘：
    /// 不写非法数据、不更新基线、不弹名称错误，也不拦住内部操作。
    /// </summary>
    private bool TryAutoSaveOnLeaveNow(string reason, bool atExit = false)
    {
        if (!_autoSaveOnLeave) return true;
        if (!CanAutoSave) return true;
        if (_closed) return false;
        if (_autoSaveBusy) return true;
        if (!HasPendingAutoSave()) return true;

        _autoSaveBusy = true;
        try
        {
            EnsureTargetUiLoaded();

            // 先把抽屉里正在编辑的表单收进步骤树；格式不对就停在这张表单上。
            DrawerFrame? frame = _frame;
            if (frame != null && frame.Form.HasEdits)
            {
                if (!TryLocateStep(frame.Owner, frame.Original, out _, out _))
                {
                    // 这一步已经被撤销 / 删除了：表单里的修改已经无处可写，丢弃它继续保存其它改动。
                    CloseDrawer();
                    SetAutoSaveResult("步骤已被撤销或删除，表单里未保存的修改已丢弃。", error: true);
                }
                else
                {
                    if (!frame.Form.TrySaveStep())
                    {
                        string problem = frame.Form.ProblemMessage;
                        SetAutoSaveResult("自动保存失败：" + (problem.Length > 0 ? problem : "参数格式不对"), error: true);
                        return false;
                    }

                    if (!ApplyFrame(frame, allowContinue: false, quiet: true)) return false;
                    frame.Form.MarkSavedByHost();
                }
            }

            SyncCurrentTarget();

            // 独立子动作窗口（子动作库 / 子动作草稿）：只写它自己的存储。
            if (_actionProgram == null && _isSubAction)
                return TryAutoSaveStandaloneSub(reason, atExit);

            bool savedGlobal = false;
            if (GlobalSubsChanged())
            {
                if (!TryAutoSaveGlobalSubs(out bool anyGlobal)) return false;
                savedGlobal = anyGlobal;
                if (savedGlobal) ConfigStore.NotifyChanged();
            }

            bool persisted = savedGlobal;
            if (_actionProgram != null && _draft != null)
            {
                bool actionChanged = !string.Equals(_actionBaseline, Signature(_actionProgram),
                    StringComparison.Ordinal);
                if (actionChanged)
                {
                    if (!TryPrepareActionForAutoSave(atExit, out ActionDto? dto)) return false;
                    if (dto != null)
                    {
                        string? error = AutoSaveActionHandler?.Invoke(dto);
                        if (!string.IsNullOrWhiteSpace(error))
                        {
                            SetAutoSaveResult("自动保存失败：" + error, error: true);
                            return false;
                        }

                        if (AutoSaveActionHandler != null) persisted = true;
                        _actionBaseline = Signature(_actionProgram);
                        _draft.Name = _actionProgram.Name;
                        _draft.Icon = _actionProgram.Icon;
                    }
                }
            }

            if (persisted && !string.IsNullOrEmpty(reason))
                SetAutoSaveResult($"已自动保存 · {reason}", error: false);
            return true;
        }
        finally
        {
            _autoSaveBusy = false;
        }
    }

    private bool TryAutoSaveStandaloneSub(string reason, bool atExit)
    {
        if (!TryPrepareSubForAutoSave(atExit, out SubActionDef? dto)) return false;
        if (dto == null) return true;

        string? error = AutoSaveSubActionHandler?.Invoke(dto);
        if (!string.IsNullOrWhiteSpace(error))
        {
            SetAutoSaveResult("自动保存失败：" + error, error: true);
            return false;
        }

        _subBaseline = Signature(_subDef!);
        if (AutoSaveSubActionHandler != null)
            SetAutoSaveResult($"已自动保存 · {reason}", error: false);
        return true;
    }

    // ============ 保存前校验与快照 ============

    /// <summary>
    /// 自动保存前整理动作快照。返回 true 且 <paramref name="dto"/> 为 null 表示内部边界遇到空名称、
    /// 本次先延后正式落盘（不调用持久化回调，也不改基线）；返回 false 表示校验失败要拦下。
    /// </summary>
    private bool TryPrepareActionForAutoSave(bool atExit, out ActionDto? dto)
    {
        dto = null;
        if (_actionProgram == null || _draft == null)
        {
            SetAutoSaveResult("自动保存失败：缺少动作内容。", error: true);
            return false;
        }

        if (_subDef == null)
        {
            if (StepBody.FirstProblem(_actionProgram.Steps) is string bodyProblem)
            {
                SetAutoSaveResult("自动保存失败：" + bodyProblem, error: true);
                return false;
            }

            string name = ActionNameRules.Normalize(NameBox.Text);
            if (ActionNameRules.Problem(name, isSubAction: false) is string nameProblem)
            {
                if (!atExit) return true;
                ShowNameError(nameProblem);
                SetAutoSaveResult("自动保存失败：" + nameProblem, error: true);
                return false;
            }
            ClearNameError();

            _actionProgram.Name = name;
            _actionProgram.Icon = IconPicker.SelectedIcon ?? "";
            _actionProgram.Description = (DescriptionBox.Text ?? "").Trim();
            if (!TryWriteRunSettingsForAutoSave(_actionProgram, out string? runProblem))
            {
                SetAutoSaveResult("自动保存失败：" + (runProblem ?? "运行设置填得不对"), error: true);
                return false;
            }

            List<VariableDef>? variables = ReadVariablesForAutoSave(out string? variableProblem);
            if (variables == null)
            {
                SetAutoSaveResult("自动保存失败：" + (variableProblem ?? "变量表校验没通过"), error: true);
                return false;
            }
            _actionProgram.Variables.Clear();
            foreach (VariableDef variable in variables) _actionProgram.Variables.Add(variable);

            CommitScriptSource();
            AddImplicitOutputVariablesForAutoSave(_actionProgram);
        }
        else
        {
            // 正在看子动作：SyncCurrentTarget 已把子动作同步回动作的 SubActions，这里只校验动作本体。
            if (StepBody.FirstProblem(_actionProgram.Steps) is string bodyProblem)
            {
                SetAutoSaveResult("自动保存失败：" + bodyProblem, error: true);
                return false;
            }

            string name = ActionNameRules.Normalize(_actionProgram.Name);
            if (ActionNameRules.Problem(name, isSubAction: false) is string nameProblem)
            {
                if (!atExit) return true;
                SetAutoSaveResult("自动保存失败：" + nameProblem, error: true);
                return false;
            }
            _actionProgram.Name = name;

            List<VariableDef>? variables = ReadVariablesForAutoSave(out string? variableProblem);
            if (variables == null)
            {
                SetAutoSaveResult("自动保存失败：" + (variableProblem ?? "变量表校验没通过"), error: true);
                return false;
            }
            _actionProgram.Variables.Clear();
            foreach (VariableDef variable in variables) _actionProgram.Variables.Add(variable);
        }

        _actionProgram.Id = _draft.Id ?? "";

        dto = new ActionDto
        {
            Id = _draft.Id ?? "",
            Name = _actionProgram.Name,
            Icon = _actionProgram.Icon,
            SimpleKind = _draft.SimpleKind,
            Program = _actionProgram.Clone(),
        };
        return true;
    }

    private void AddImplicitOutputVariablesForAutoSave(ActionProgram program)
    {
        if (_isSubAction) return;

        var declared = new HashSet<string>(
            program.Variables.Select(v => v.Key), StringComparer.OrdinalIgnoreCase);
        bool added = false;
        foreach (var step in program.Steps.SelectMany(s => s.SelfAndDescendants()))
        {
            foreach (var write in VariableWrites.Of(step))
            {
                string key = write.TrimmedName;
                if (key.Length == 0 || !declared.Add(key)) continue;
                program.Variables.Add(new VariableDef { Key = key, Type = ValueKind.text });
                added = true;
            }
        }

        if (added && ReferenceEquals(program, _program)) BuildVariableRows();
    }

    private bool TryPrepareSubForAutoSave(bool atExit, out SubActionDef? dto)
    {
        dto = null;
        if (_subDef == null)
        {
            SetAutoSaveResult("自动保存失败：缺少子动作内容。", error: true);
            return false;
        }

        if (StepBody.FirstProblem(_program.Steps) is string bodyProblem)
        {
            SetAutoSaveResult("自动保存失败：" + bodyProblem, error: true);
            return false;
        }

        string name = ActionNameRules.Normalize(NameBox.Text);
        if (ActionNameRules.Problem(name, isSubAction: true) is string nameProblem)
        {
            if (!atExit) return true;
            ShowNameError(nameProblem);
            SetAutoSaveResult("自动保存失败：" + nameProblem, error: true);
            return false;
        }
        ClearNameError();

        _program.Name = name;
        _program.Icon = IconPicker.SelectedIcon ?? "";
        _program.Description = (DescriptionBox.Text ?? "").Trim();
        if (!TryWriteRunSettingsForAutoSave(_program, out string? runProblem))
        {
            SetAutoSaveResult("自动保存失败：" + (runProblem ?? "运行设置填得不对"), error: true);
            return false;
        }

        List<VariableDef>? variables = ReadVariablesForAutoSave(out string? variableProblem);
        if (variables == null)
        {
            SetAutoSaveResult("自动保存失败：" + (variableProblem ?? "变量表校验没通过"), error: true);
            return false;
        }
        _program.Variables.Clear();
        foreach (VariableDef variable in variables) _program.Variables.Add(variable);

        CommitScriptSource();

        SubActionDef def = _subDef;
        RewriteNameReferences(def.Name, name);
        def.Name = name;
        def.Icon = _program.Icon;
        def.Description = _program.Description;

        def.Variables.Clear();
        foreach (VariableDef variable in _program.Variables) def.Variables.Add(variable);
        def.Steps.Clear();
        foreach (Step step in _program.Steps) def.Steps.Add(step);

        dto = def.Clone();
        return true;
    }

    private bool TryWriteRunSettingsForAutoSave(ActionProgram program, out string? problem)
    {
        problem = null;
        if (!TryWriteResidentSettings(program, out _, out string? residentProblem))
        {
            problem = residentProblem ?? "再次运行时设置填得不对";
            return false;
        }

        if (_isSubAction)
        {
            program.StepDefaults = new ActionStepDefaults();
            return true;
        }

        if (!TryReadStepDefaults(out ActionStepDefaults defaults, out _, out string? defaultProblem))
        {
            problem = defaultProblem ?? "步骤默认选项填得不对";
            return false;
        }

        program.StepDefaults = defaults;
        return true;
    }

    private bool TryAutoSaveGlobalSubs(out bool saved)
    {
        saved = false;
        foreach (string id in _deletedGlobalIds.ToList())
        {
            try
            {
                SubActionStore.Delete(id);
                _deletedGlobalIds.Remove(id);
                saved = true;
            }
            catch (Exception ex)
            {
                SetAutoSaveResult($"自动保存失败：删除子动作「{id}」失败：{ex.Message}", error: true);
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
                saved = true;
            }
            catch (Exception ex)
            {
                SetAutoSaveResult($"自动保存失败：「{def.Name}」写回子动作库失败：{ex.Message}", error: true);
                return false;
            }
        }

        return true;
    }

    // ============ 状态与辅助 ============

    private void SetAutoSaveResult(string text, bool error)
    {
        if (_closed) return;
        if (AutoSaveResultText != null)
        {
            AutoSaveResultText.Text = text;
            AutoSaveResultText.ToolTip = text;
            AutoSaveResultText.Foreground = (TryFindResource(error ? "DangerBrush" : "HintTextBrush") as Brush
                                             ?? Brushes.Gray);
            AutoSaveResultText.Visibility = Visibility.Visible;
        }
        SetStatus(text, hint: !error, danger: error);
    }

    private static bool IsWithin(DependencyObject root, DependencyObject? node)
    {
        while (node != null)
        {
            if (ReferenceEquals(root, node)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }
}
