using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 右栏「运行」页的读写：常驻运行 / 值守 + 动作级默认步骤选项。
/// 编辑器里写 <see cref="ActionProgram"/> 的几个入口（保存、校验、试运行、自动存盘、切目标）共用这一份，
/// 别各读各的控件。
/// </summary>
public partial class ActionEditorWindow
{
    /// <summary>反填 / 切页期间压住「改了就更新模型」的事件。</summary>
    private bool _syncingRunSettings;

    /// <summary>再次运行策略 = 运行指定动作时选中的目标动作 Id（UI 上由选择器维护，保存时写进模型）。</summary>
    private string _repeatActionId = "";

    /// <summary>容错写运行页（自动存盘 / 切目标）：填错的步骤默认值按旧默认回落，不弹框。</summary>
    private void WriteRunSettings(ActionProgram program)
    {
        WriteResidentSettings(program);
        program.StepDefaults = _isSubAction ? new ActionStepDefaults() : ReadStepDefaultsTolerant();
    }

    /// <summary>严格写运行页（确定 / 校验 / 试运行）：运行页设置不合法时提示并聚焦，返回 false。</summary>
    private bool TryWriteRunSettings(ActionProgram program)
    {
        if (!TryWriteResidentSettings(program, out Control? focus, out string? problem))
        {
            ConfirmDialog.Info(this, "再次运行时", problem ?? "再次运行时设置填得不对");
            focus?.Focus();
            return false;
        }

        if (_isSubAction)
        {
            program.StepDefaults = new ActionStepDefaults();
            return true;
        }

        if (!TryReadStepDefaults(out ActionStepDefaults defaults, out focus, out problem))
        {
            ConfirmDialog.Info(this, "步骤默认选项", problem ?? "步骤默认选项填得不对");
            if (focus != null)
            {
                focus.Focus();
                if (focus is TextBox box) box.SelectAll();
            }
            return false;
        }

        program.StepDefaults = defaults;
        return true;
    }

    /// <summary>把运行页设置灌回右栏（动作级默认 / 常驻 / 值守）。</summary>
    private void ReadRunSettings(ActionProgram program)
    {
        ReadResidentSettings(program);
        ReadStepDefaults(program);
    }

    // ============ 常驻 / 值守 / 再次运行时 ============

    /// <summary>把右栏的常驻 / 值守 / 再次运行设置写进动作体（子动作永远常驻 = false、值守 = off、再次运行 = notify）。</summary>
    private void WriteResidentSettings(ActionProgram program)
    {
        bool allowed = !_isSubAction;
        bool resident = allowed && ResidentBox.IsChecked == true;
        bool allowMultiple = allowed && !resident && AllowMultipleInstancesBox.IsChecked == true;

        ResidentRepeat repeat = resident ? SelectedRepeat() : ResidentRepeat.notify;
        string target = resident && repeat == ResidentRepeat.action ? (_repeatActionId ?? "").Trim() : "";
        // 容错路径（自动存盘 / 切目标）：策略值认不出或目标已失效就回落默认提示，不把半截值落盘。
        if (repeat == ResidentRepeat.action && !IsValidRepeatTarget(target))
        {
            repeat = ResidentRepeat.notify;
            target = "";
        }

        program.Resident = resident;
        program.AllowMultipleInstances = allowMultiple;
        program.Restart = resident ? SelectedRestart() : RestartMode.off;
        program.RestartBackoffMs = resident
            ? ReadRestartBackoff()
            : ActionProgram.DefaultRestartBackoffMs;
        program.OnRepeat = repeat;
        program.OnRepeatAction = target;

        RestartPanel.IsEnabled = resident;
        RepeatPanel.IsEnabled = resident;
    }

    /// <summary>
    /// 严格写常驻 / 值守 / 再次运行设置：再次运行策略选了运行指定动作时，目标必须是存在、
    /// 非自身、非常驻的普通动作；不合法时给出提示控件与文案，返回 false。
    /// </summary>
    private bool TryWriteResidentSettings(ActionProgram program, out Control? focus, out string? problem)
    {
        focus = null;
        problem = null;

        bool allowed = !_isSubAction;
        bool resident = allowed && ResidentBox.IsChecked == true;
        ResidentRepeat repeat = resident ? SelectedRepeat() : ResidentRepeat.notify;
        string target = resident && repeat == ResidentRepeat.action ? (_repeatActionId ?? "").Trim() : "";

        if (repeat == ResidentRepeat.action)
        {
            if (target.Length == 0)
            {
                focus = RepeatActionPickButton;
                problem = "再次运行策略选了「运行指定动作」，要选一个目标动作";
                return false;
            }

            if (string.Equals(target, SelfActionId(), StringComparison.OrdinalIgnoreCase))
            {
                focus = RepeatActionPickButton;
                problem = "再次运行策略的目标不能是这个动作自己";
                return false;
            }

            ActionDto? targetAction = ActionRegistry.FindById(target);
            if (targetAction?.Program == null)
            {
                focus = RepeatActionPickButton;
                problem = $"再次运行要打开的动作不存在（{target}）：请重新选一个普通动作";
                return false;
            }

            if (targetAction.Program.Resident)
            {
                focus = RepeatActionPickButton;
                problem = $"再次运行的目标必须是普通动作：「{targetAction.Name}」是常驻动作";
                return false;
            }
        }

        program.Resident = resident;
        program.AllowMultipleInstances = allowed && !resident && AllowMultipleInstancesBox.IsChecked == true;
        program.Restart = resident ? SelectedRestart() : RestartMode.off;
        program.RestartBackoffMs = resident
            ? ReadRestartBackoff()
            : ActionProgram.DefaultRestartBackoffMs;
        program.OnRepeat = repeat;
        program.OnRepeatAction = target;

        RestartPanel.IsEnabled = resident;
        RepeatPanel.IsEnabled = resident;
        return true;
    }

    /// <summary>把动作体的常驻 / 值守 / 再次运行设置灌回右栏（含子动作时隐藏整块）。</summary>
    private void ReadResidentSettings(ActionProgram program)
    {
        _syncingRunSettings = true;
        try
        {
            ResidentBox.IsChecked = !_isSubAction && program.Resident;
            ResidentSection.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;

            bool resident = !_isSubAction && program.Resident;
            InstanceSection.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;
            AllowMultipleInstancesBox.IsChecked = !_isSubAction && !resident && program.AllowMultipleInstances;
            AllowMultipleInstancesBox.IsEnabled = !_isSubAction && !resident;

            RestartCombo.SelectedIndex = program.Restart switch
            {
                RestartMode.onFailure => 1,
                RestartMode.always => 2,
                _ => 0,
            };
            RestartBackoffBox.Text = program.RestartBackoffMs.ToString(CultureInfo.InvariantCulture);
            RestartPanel.IsEnabled = !_isSubAction && program.Resident;

            ResidentRepeat repeat = program.OnRepeat;
            RepeatCombo.SelectedIndex = repeat switch
            {
                ResidentRepeat.ignore => 1,
                ResidentRepeat.action => 2,
                _ => 0,
            };
            _repeatActionId = (program.OnRepeatAction ?? "").Trim();
            RepeatActionBox.Text = DescribeRepeatAction(_repeatActionId);
            RepeatActionPanel.Visibility = repeat == ResidentRepeat.action ? Visibility.Visible : Visibility.Collapsed;
            RepeatPanel.IsEnabled = !_isSubAction && program.Resident;
        }
        finally
        {
            _syncingRunSettings = false;
        }
    }

    private RestartMode SelectedRestart() => RestartCombo.SelectedIndex switch
    {
        1 => RestartMode.onFailure,
        2 => RestartMode.always,
        _ => RestartMode.off,
    };

    private ResidentRepeat SelectedRepeat() => RepeatCombo.SelectedIndex switch
    {
        1 => ResidentRepeat.ignore,
        2 => ResidentRepeat.action,
        _ => ResidentRepeat.notify,
    };

    private string SelfActionId()
    {
        string programId = (_program?.Id ?? "").Trim();
        return programId.Length > 0 ? programId : (_draft?.Id ?? "").Trim();
    }

    private bool IsValidRepeatTarget(string targetId)
    {
        string id = (targetId ?? "").Trim();
        if (id.Length == 0) return false;
        if (string.Equals(id, SelfActionId(), StringComparison.OrdinalIgnoreCase)) return false;
        ActionDto? action = ActionRegistry.FindById(id);
        return action?.Program != null && !action.Program.Resident;
    }

    private static string DescribeRepeatAction(string id)
    {
        string key = (id ?? "").Trim();
        if (key.Length == 0) return "";
        ActionDto? action = ActionRegistry.FindById(key);
        if (action?.Program == null) return $"（已不存在）{key}";
        string name = string.IsNullOrWhiteSpace(action.Name) ? key : action.Name;
        return $"{name}（{key}）";
    }

    private int ReadRestartBackoff()
    {
        string text = (RestartBackoffBox.Text ?? "").Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int milliseconds))
            return ActionProgram.DefaultRestartBackoffMs;

        return Math.Clamp(milliseconds, JobRestartPolicy.MinBackoffMs, JobRestartPolicy.MaxBackoffMs);
    }

    private void Resident_Changed(object sender, RoutedEventArgs e)
    {
        if (RestartPanel != null)
            RestartPanel.IsEnabled = !_isSubAction && ResidentBox.IsChecked == true;
        if (RepeatPanel != null)
            RepeatPanel.IsEnabled = !_isSubAction && ResidentBox.IsChecked == true;

        // 常驻运行固定单实例：勾选常驻时多实例复选框禁用并取消勾选。
        if (AllowMultipleInstancesBox != null)
        {
            bool resident = !_isSubAction && ResidentBox.IsChecked == true;
            AllowMultipleInstancesBox.IsEnabled = !_isSubAction && !resident;
            if (resident && AllowMultipleInstancesBox.IsChecked == true)
                AllowMultipleInstancesBox.IsChecked = false;
        }
    }

    private void AllowMultipleInstances_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingRunSettings || _program == null || _isSubAction) return;
        bool allowed = ResidentBox.IsChecked != true;
        bool multiple = allowed && AllowMultipleInstancesBox.IsChecked == true;
        if (_program.AllowMultipleInstances != multiple) _program.AllowMultipleInstances = multiple;
    }

    private void Repeat_Changed(object sender, SelectionChangedEventArgs e)
    {
        bool actionMode = RepeatCombo.SelectedIndex == 2;
        if (RepeatActionPanel != null)
            RepeatActionPanel.Visibility = actionMode ? Visibility.Visible : Visibility.Collapsed;
        // 切回非 action 模式就清掉目标 Id（模型里同样只保留 action 模式的目标）。
        if (!actionMode && !_syncingRunSettings && RepeatActionBox != null)
        {
            _repeatActionId = "";
            RepeatActionBox.Text = "";
        }
    }

    private void RepeatActionPick_Click(object sender, RoutedEventArgs e)
    {
        string selfId = SelfActionId();
        string? picked = ActionPoolPicker.Show(this, "选择再次运行时运行的动作", _repeatActionId,
            action => action.Program != null
                      && !action.Program.Resident
                      && (selfId.Length == 0 || !string.Equals(action.Id, selfId, StringComparison.OrdinalIgnoreCase)));
        if (string.IsNullOrWhiteSpace(picked)) return;
        _repeatActionId = picked.Trim();
        RepeatActionBox.Text = DescribeRepeatAction(_repeatActionId);
    }

    private void RepeatActionClear_Click(object sender, RoutedEventArgs e)
    {
        _repeatActionId = "";
        RepeatActionBox.Text = "";
    }

    // ============ 动作级默认步骤选项 ============

    private void ReadStepDefaults(ActionProgram program)
    {
        ActionStepDefaults defaults = program.StepDefaults ?? new ActionStepDefaults();

        _syncingRunSettings = true;
        try
        {
            DefaultFailBox.SelectedIndex = defaults.OnFail == FailMode.@continue ? 1 : 0;
            DefaultDelayBox.Text = defaults.DelayMs == 0
                ? "" : defaults.DelayMs.ToString(CultureInfo.InvariantCulture);
            DefaultRetryBox.Text = defaults.Retry == 0
                ? "" : defaults.Retry.ToString(CultureInfo.InvariantCulture);
            DefaultRetryDelayBox.Text = defaults.RetryDelayMs == Step.DefaultRetryDelayMs
                ? "" : defaults.RetryDelayMs.ToString(CultureInfo.InvariantCulture);

            StepDefaultsGroup.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;
            RunSubHint.Visibility = _isSubAction ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncingRunSettings = false;
        }

        _frame?.Form.UpdateActionDefaults(defaults);
    }

    /// <summary>输入框变动时：按容错规则更新模型，并同步步骤页占位 / 默认提示、行 chips 与问题标记。</summary>
    private void StepDefault_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingRunSettings || _program == null || _isSubAction) return;

        ActionStepDefaults next = ReadStepDefaultsTolerant();
        _program.StepDefaults = next;
        _frame?.Form.UpdateActionDefaults(next);

        RefreshIssuesSoon(_rows.Count);
        foreach (StepRow row in _rows) row.InvalidateContent();
    }

    /// <summary>容错读步骤默认选项：空 = 默认；填错 / 越界按默认值回落。</summary>
    private ActionStepDefaults ReadStepDefaultsTolerant()
    {
        var defaults = new ActionStepDefaults
        {
            OnFail = DefaultFailBox.SelectedIndex == 1 ? FailMode.@continue : FailMode.stop,
        };

        string delayText = (DefaultDelayBox.Text ?? "").Trim();
        if (delayText.Length > 0
            && int.TryParse(delayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)
            && delay >= 0)
            defaults.DelayMs = delay;

        string retryText = (DefaultRetryBox.Text ?? "").Trim();
        if (retryText.Length > 0
            && int.TryParse(retryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int retry)
            && retry >= 0 && retry <= Step.MaxRetry)
            defaults.Retry = retry;

        string retryDelayText = (DefaultRetryDelayBox.Text ?? "").Trim();
        if (retryDelayText.Length > 0
            && int.TryParse(retryDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int retryDelay)
            && retryDelay >= 0)
            defaults.RetryDelayMs = retryDelay;

        return defaults;
    }

    private bool TryReadStepDefaults(out ActionStepDefaults defaults, out Control? focus, out string? problem)
    {
        defaults = new ActionStepDefaults
        {
            OnFail = DefaultFailBox.SelectedIndex == 1 ? FailMode.@continue : FailMode.stop,
        };
        focus = null;
        problem = null;

        string delayText = (DefaultDelayBox.Text ?? "").Trim();
        if (delayText.Length > 0)
        {
            if (!int.TryParse(delayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)
                || delay < 0)
            {
                focus = DefaultDelayBox;
                problem = $"「执行后等待」要写非负整数毫秒（填的是「{delayText}」）";
                return false;
            }
            defaults.DelayMs = delay;
        }

        string retryText = (DefaultRetryBox.Text ?? "").Trim();
        if (retryText.Length > 0)
        {
            if (!int.TryParse(retryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int retry)
                || retry < 0 || retry > Step.MaxRetry)
            {
                focus = DefaultRetryBox;
                problem = $"「失败时重试」要在 0–{Step.MaxRetry} 之间（填的是「{retryText}」）";
                return false;
            }
            defaults.Retry = retry;
        }

        string retryDelayText = (DefaultRetryDelayBox.Text ?? "").Trim();
        if (retryDelayText.Length > 0)
        {
            if (!int.TryParse(retryDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int retryDelay)
                || retryDelay < 0)
            {
                focus = DefaultRetryDelayBox;
                problem = $"「重试间隔」要写非负整数毫秒（填的是「{retryDelayText}」）";
                return false;
            }
            defaults.RetryDelayMs = retryDelay;
        }

        return true;
    }
}
