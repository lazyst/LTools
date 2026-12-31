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
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>PanelManageView 的「常规」页部分。</summary>
public partial class PanelManageView : UserControl
{
    // ============ 常规 ============

    private void EnabledBox_Changed(object sender, RoutedEventArgs e)
    {
        ApplyEnabledState();
        if (_loading) return;
        Settings.SetSuperPanelEnabled(EnabledBox.IsChecked == true);
    }

    /// <summary>
    /// 总开关关：三种鼠标弹出方式与两个阈值全置灰（仍显示当前值）。
    /// 分方式关：只置灰它自己的阈值行。
    /// </summary>
    private void ApplyEnabledState()
    {
        bool global = EnabledBox.IsChecked == true;
        LongPressEnabledBox.IsEnabled = global;
        RightDragEnabledBox.IsEnabled = global;
        MiddleClickEnabledBox.IsEnabled = global;
        ThresholdRow.IsEnabled = global && LongPressEnabledBox.IsChecked == true;
        RightDragThresholdRow.IsEnabled = global && RightDragEnabledBox.IsChecked == true;
    }

    private void LongPressEnabledBox_Changed(object sender, RoutedEventArgs e)
    {
        ApplyEnabledState();
        if (_loading) return;
        bool on = LongPressEnabledBox.IsChecked == true;
        AppState.SuperPanelLongPressEnabled = on;
        try
        {
            PanelStore.Modify(ConfigStore.ConfigPath, p => p.SuperPanel.LongPressEnabled = on);
            SetStatus(on ? "已开启长按右键弹出" : "已关闭长按右键弹出", ok: true);
        }
        catch (Exception ex)
        {
            SetStatus("保存弹出方式失败：" + ex.Message, ok: false);
        }
    }

    private void RightDragEnabledBox_Changed(object sender, RoutedEventArgs e)
    {
        ApplyEnabledState();
        if (_loading) return;
        bool on = RightDragEnabledBox.IsChecked == true;
        AppState.SuperPanelRightDragEnabled = on;
        try
        {
            PanelStore.Modify(ConfigStore.ConfigPath, p => p.SuperPanel.RightDragEnabled = on);
            SetStatus(on ? "已开启按住右键移动弹出" : "已关闭按住右键移动弹出", ok: true);
        }
        catch (Exception ex)
        {
            SetStatus("保存弹出方式失败：" + ex.Message, ok: false);
        }
    }

    private void MiddleClickEnabledBox_Changed(object sender, RoutedEventArgs e)
    {
        ApplyEnabledState();
        if (_loading) return;
        bool on = MiddleClickEnabledBox.IsChecked == true;
        AppState.SuperPanelMiddleClickEnabled = on;
        try
        {
            PanelStore.Modify(ConfigStore.ConfigPath, p => p.SuperPanel.MiddleClickEnabled = on);
            SetStatus(on ? "已开启鼠标中键弹出" : "已关闭鼠标中键弹出", ok: true);
        }
        catch (Exception ex)
        {
            SetStatus("保存弹出方式失败：" + ex.Message, ok: false);
        }
    }

    private void ThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThresholdText == null) return;   // XAML 设置 Minimum/Maximum 时控件还没建好
        ThresholdText.Text = $"{(int)ThresholdSlider.Value} ms";
        if (_loading) return;
        AppState.SuperPanelThresholdMs = (int)ThresholdSlider.Value;
        _thresholdTimer.Stop();
        _thresholdTimer.Start();
    }

    private void SaveThreshold()
    {
        try
        {
            int v = (int)ThresholdSlider.Value;
            PanelStore.Modify(ConfigStore.ConfigPath, p => p.SuperPanel.LongPressThresholdMs = v);
            SetStatus($"长按阈值已保存：{v} ms", ok: true);
        }
        catch (Exception ex)
        {
            SetStatus("保存长按阈值失败：" + ex.Message, ok: false);
        }
    }

    private void RightDragThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RightDragThresholdText == null) return;   // XAML 设置 Minimum/Maximum 时控件还没建好
        RightDragThresholdText.Text = $"{(int)RightDragThresholdSlider.Value} px";
        if (_loading) return;
        AppState.SuperPanelRightDragThresholdPx = (int)RightDragThresholdSlider.Value;
        _rightDragThresholdTimer.Stop();
        _rightDragThresholdTimer.Start();
    }

    private void SaveRightDragThreshold()
    {
        try
        {
            int v = (int)RightDragThresholdSlider.Value;
            PanelStore.Modify(ConfigStore.ConfigPath, p => p.SuperPanel.RightDragThresholdPx = v);
            SetStatus($"移动阈值已保存：{v} px", ok: true);
        }
        catch (Exception ex)
        {
            SetStatus("保存移动阈值失败：" + ex.Message, ok: false);
        }
    }

    private void Prefs_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var prefs = PanelLibrary.Current.Preferences;
        prefs.ShowGroupTitles = ShowGroupTitlesBox.IsChecked == true;
        prefs.CompactTiles = CompactTilesBox.IsChecked == true;
        PanelLibrary.Save();
    }

    /// <summary>悬浮偏好：立即写盘（悬浮窗在执行器里，它收到 config.changed 后自己重建）。</summary>
    private void FloatPrefs_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var prefs = FloatingLibrary.Prefs;
        prefs.MiddleClickClose = FloatMiddleCloseBox.IsChecked == true;
        prefs.ShowTooltip = FloatTooltipBox.IsChecked == true;
        prefs.SnapToEdges = FloatSnapBox.IsChecked == true;
        FloatingLibrary.SavePreferences();
    }

    private void FloatCloseAll_Click(object sender, RoutedEventArgs e)
    {
        // 悬浮窗在提权进程里：转过去关（宿主里没有悬浮库）。连不上时桥自己写日志，别假装关掉了。
        if (PanelHostBridge.TryCloseAllFloating()) return;
        FloatingManager.CloseAll();
    }

    private void ResetHint_Click(object sender, RoutedEventArgs e)
    {
        PanelLibrary.Current.HintDismissed = false;
        PanelLibrary.Save();
        SetStatus("已恢复「尚未添加专用设置」提示", ok: true);
    }

}
