using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Core.Running;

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

    /// <summary>容错写运行页（自动存盘 / 切目标）：填错的步骤默认值按旧默认回落，不弹框。</summary>
    private void WriteRunSettings(ActionProgram program)
    {
        WriteResidentSettings(program);
        program.StepDefaults = _isSubAction ? new ActionStepDefaults() : ReadStepDefaultsTolerant();
    }

    /// <summary>严格写运行页（确定 / 校验 / 试运行）：步骤默认值填错时提示并聚焦，返回 false。</summary>
    private bool TryWriteRunSettings(ActionProgram program)
    {
        WriteResidentSettings(program);
        if (_isSubAction)
        {
            program.StepDefaults = new ActionStepDefaults();
            return true;
        }

        if (!TryReadStepDefaults(out ActionStepDefaults defaults, out Control? focus, out string? problem))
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

    // ============ 常驻 / 值守 ============

    /// <summary>把右栏的常驻 / 值守设置写进动作体（子动作永远常驻 = false、值守 = off）。</summary>
    private void WriteResidentSettings(ActionProgram program)
    {
        bool allowed = !_isSubAction;
        bool resident = allowed && ResidentBox.IsChecked == true;

        program.Resident = resident;
        program.Restart = resident ? SelectedRestart() : RestartMode.off;
        program.RestartBackoffMs = resident
            ? ReadRestartBackoff()
            : ActionProgram.DefaultRestartBackoffMs;

        RestartPanel.IsEnabled = resident;
    }

    /// <summary>把动作体的常驻 / 值守设置灌回右栏（含子动作时隐藏整块）。</summary>
    private void ReadResidentSettings(ActionProgram program)
    {
        _syncingRunSettings = true;
        try
        {
            ResidentBox.IsChecked = !_isSubAction && program.Resident;
            ResidentSection.Visibility = _isSubAction ? Visibility.Collapsed : Visibility.Visible;

            RestartCombo.SelectedIndex = program.Restart switch
            {
                RestartMode.onFailure => 1,
                RestartMode.always => 2,
                _ => 0,
            };
            RestartBackoffBox.Text = program.RestartBackoffMs.ToString(CultureInfo.InvariantCulture);
            RestartPanel.IsEnabled = !_isSubAction && program.Resident;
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

    /// <summary>输入框变动时：按容错规则更新模型，并同步步骤页继承提示、行 chips 与问题标记。</summary>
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
