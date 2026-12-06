using System.Globalization;
using System.Windows;
using LTools.Core.Actions;
using LTools.Core.Running;

namespace LTools.Views;

/// <summary>
/// 右栏「常驻运行 / 值守」的读写：编辑器里写 <see cref="ActionProgram"/> 的几个入口
/// （保存、校验、试运行、自动存盘、切目标）共用这一份，别各读各的控件。
/// </summary>
public partial class ActionEditorWindow
{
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
}
