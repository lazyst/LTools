using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Script;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 步骤选项（失败策略 / 执行后等待 / 重试 / 只重试 / 跳过 / 备注）与打开表单时的初始焦点。
/// 四项继承型选项（失败时 / 执行后等待 / 重试次数 / 重试间隔）可勾「跟随动作」使用运行页的动作级默认，
/// 取消勾选即显式覆盖。
/// </summary>
public partial class StepFormView
{
    // ============ 选项 ============

    /// <summary>当前动作级默认步骤选项（由动作编辑器在「运行」页改动时实时更新）。</summary>
    private ActionStepDefaults _actionDefaults = new();

    /// <summary>运行页改了动作级默认值时同步这里：只更新继承提示 / 占位 / 显隐，不标脏。</summary>
    internal void UpdateActionDefaults(ActionStepDefaults defaults)
    {
        _actionDefaults = defaults?.Clone() ?? new ActionStepDefaults();
        SyncOptionControls();
        SyncRetryOnRow();
    }

    private void BuildOptions()
    {
        // 反填也是「改控件」：期间不许标脏（否则打开表单就显示有改动）。
        _syncing = true;
        try
        {
            FailFollow.IsChecked = _step.OnFail == null;
            DelayFollow.IsChecked = _step.DelayMs == null;
            RetryFollow.IsChecked = _step.Retry == null;
            RetryDelayFollow.IsChecked = _step.RetryDelayMs == null;

            FailMode effectiveFail = _step.OnFail ?? _actionDefaults.OnFail;
            FailBox.SelectedIndex = effectiveFail == FailMode.@continue ? 1 : 0;

            DelayBox.Text = _step.DelayMs is int delay && delay > 0
                ? delay.ToString(CultureInfo.InvariantCulture) : "";
            RetryBox.Text = _step.Retry is int retry && retry > 0
                ? retry.ToString(CultureInfo.InvariantCulture) : "";
            RetryDelayBox.Text = _step.RetryDelayMs is int retryDelay
                                 && retryDelay != Step.DefaultRetryDelayMs
                ? retryDelay.ToString(CultureInfo.InvariantCulture) : "";

            // 「只重试」是可编辑下拉：常用组合一点就有，特殊的组合（precondition,unknown）可以直接写。
            RetryOnBox.Items.Clear();
            foreach (string preset in new[] { "notFound", "timeout", "notFound,timeout", "precondition" })
                RetryOnBox.Items.Add(preset);
            RetryOnBox.Text = ActionErrors.Normalize(_step.RetryOn);

            DisabledBox.IsChecked = _step.Disabled;
            NoteBox.Text = _step.Note ?? "";
            SyncOptionControls();
            SyncRetryOnRow();
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>跟随动作时：禁用控件、占位显示继承值、灰字说明「跟随动作默认：…」；显式时恢复可编辑。</summary>
    private void SyncOptionControls()
    {
        bool wasSyncing = _syncing;
        _syncing = true;
        try
        {
            bool failFollow = FailFollow.IsChecked == true;
            bool delayFollow = DelayFollow.IsChecked == true;
            bool retryFollow = RetryFollow.IsChecked == true;
            bool retryDelayFollow = RetryDelayFollow.IsChecked == true;
            ActionStepDefaults defaults = _actionDefaults;

            FailBox.IsEnabled = !failFollow;
            DelayBox.IsEnabled = !delayFollow;
            RetryBox.IsEnabled = !retryFollow;
            RetryDelayBox.IsEnabled = !retryDelayFollow;

            if (failFollow)
                FailBox.SelectedIndex = defaults.OnFail == FailMode.@continue ? 1 : 0;

            if (delayFollow)
            {
                DelayBox.Text = "";
                TextBoxPlaceholder.SetText(DelayBox, defaults.DelayMs.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                TextBoxPlaceholder.SetText(DelayBox, "0");
            }

            if (retryFollow)
            {
                RetryBox.Text = "";
                TextBoxPlaceholder.SetText(RetryBox, defaults.Retry.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                TextBoxPlaceholder.SetText(RetryBox, "0");
            }

            if (retryDelayFollow)
            {
                RetryDelayBox.Text = "";
                TextBoxPlaceholder.SetText(RetryDelayBox,
                    defaults.RetryDelayMs.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                TextBoxPlaceholder.SetText(RetryDelayBox, Step.DefaultRetryDelayMs.ToString(CultureInfo.InvariantCulture));
            }

            FailFollowHint.Text = "跟随动作默认：" +
                (defaults.OnFail == FailMode.@continue ? "记录错误后继续下一步" : "停止整个动作");
            FailFollowHint.Visibility = failFollow ? Visibility.Visible : Visibility.Collapsed;

            DelayFollowHint.Text = $"跟随动作默认：{defaults.DelayMs} 毫秒";
            DelayFollowHint.Visibility = delayFollow ? Visibility.Visible : Visibility.Collapsed;

            RetryFollowHint.Text = $"跟随动作默认：{defaults.Retry} 次";
            RetryFollowHint.Visibility = retryFollow ? Visibility.Visible : Visibility.Collapsed;

            RetryDelayFollowHint.Text = $"跟随动作默认：{defaults.RetryDelayMs} 毫秒";
            RetryDelayFollowHint.Visibility = retryDelayFollow ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    /// <summary>步骤选项改了（失败策略 / 延迟 / 重试 / 只重试 / 跳过 / 备注）：只标脏，不重建输出。</summary>
    private void Option_Changed(object sender, RoutedEventArgs e) => OptionChanged();

    private void OptionChanged()
    {
        if (_syncing) return;
        HasEdits = true;
    }

    /// <summary>「跟随动作」勾选变化：切到显式时把继承值带进输入框，切到跟随时清空占位显示继承值。</summary>
    private void Follow_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;

        ActionStepDefaults defaults = _actionDefaults;
        if (ReferenceEquals(sender, DelayFollow) && DelayFollow.IsChecked != true && DelayBox.Text.Trim().Length == 0)
            DelayBox.Text = defaults.DelayMs > 0 ? defaults.DelayMs.ToString(CultureInfo.InvariantCulture) : "";
        else if (ReferenceEquals(sender, RetryFollow) && RetryFollow.IsChecked != true && RetryBox.Text.Trim().Length == 0)
            RetryBox.Text = defaults.Retry > 0 ? defaults.Retry.ToString(CultureInfo.InvariantCulture) : "";
        else if (ReferenceEquals(sender, RetryDelayFollow) && RetryDelayFollow.IsChecked != true
                 && RetryDelayBox.Text.Trim().Length == 0)
        {
            RetryDelayBox.Text = defaults.RetryDelayMs != Step.DefaultRetryDelayMs
                ? defaults.RetryDelayMs.ToString(CultureInfo.InvariantCulture) : "";
        }

        SyncOptionControls();
        SyncRetryOnRow();
        OptionChanged();
    }

    /// <summary>
    /// 「只重试」是 <c>IsEditable</c> 的 ComboBox：手打文本不会发 <c>SelectionChanged</c>，
    /// 要挂模板里那个输入框冒上来的 <c>TextChanged</c> 才知道用户改了。
    /// </summary>
    private void AttachOptionTracking()
    {
        RetryOnBox.AddHandler(TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => OptionChanged()));
    }

    /// <summary>
    /// 「只重试」只在真的会重试时才显示：次数留空 / 0 时这一组没有意义，
    /// 也省得那一行把「步骤选项」撑成两行（窄抽屉里最容易变形的地方）。
    /// 跟随动作时按动作级默认的重试次数判断。
    /// </summary>
    private void SyncRetryOnRow()
        => RetryOnRow.Visibility = EffectiveRetryCount() > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>当前生效的重试次数（跟随动作 = 动作默认，否则读输入框）。</summary>
    private int EffectiveRetryCount()
    {
        if (RetryFollow.IsChecked == true) return Math.Max(0, _actionDefaults.Retry);
        return RetryCount();
    }

    /// <summary>当前填的重试次数（读不懂 = 0，由保存时的校验去提示）。</summary>
    private int RetryCount()
        => int.TryParse(RetryBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            ? Math.Max(0, n) : 0;

    private void RetryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SyncRetryOnRow();
        OptionChanged();
    }

    private void FocusFirstEditor()
    {
        var first = _rows.FirstOrDefault(r => r.Host.Visibility == Visibility.Visible);
        if (first == null)
        {
            _conditions?.FocusFirst();
            return;
        }

        if (first.Editor.Field is { } value) value.FocusEditor();
        else if (first.Editor.Element is TextBox box) { box.Focus(); box.SelectAll(); }
        else if (first.Editor.Element is Panel panel && FindEditorBox(panel) is { } inner)
        {
            inner.Focus();
            if (first.Spec.Editor == InputEditor.code) inner.CaretIndex = 0;
        }
    }

    /// <summary>包装过的编辑器（文件 / 代码）里第一个可输入的文本框，用于打开对话框时聚焦。</summary>
    private static TextBox? FindEditorBox(DependencyObject root) =>
        FindChild<TextBox>(root, box => box.IsEnabled && box.IsVisible);

    private static T? FindChild<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T typed && match(typed)) return typed;
            if (FindChild(child, match) is { } found) return found;
        }
        return null;
    }
}
