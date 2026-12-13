using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LTools.Config;
using LTools.Core;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 设置 →「键鼠回放」：录制热键、采样与上限、回放默认值。
/// </summary>
/// <remarks>
/// <para>
/// 没有「宏清单」这一页：一段录制就是动作里「键鼠回放」步骤的 <c>data</c> 参数
/// （见 <see cref="MacroData"/>），录完直接挂成一个动作，改名 / 删除都在动作池里做。
/// </para>
/// <para>
/// 这一页的回放参数只是**初值**：录制时写进新步骤，之后改这里不影响已有步骤。
/// </para>
/// </remarks>
public partial class MacroView : UserControl
{
    private bool _loading;
    private bool _loaded;

    public MacroView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_loaded) Reload();
        };
    }

    /// <summary>设置搜索用：本页的逻辑树根。</summary>
    internal IEnumerable<(string Tag, FrameworkElement Root)> SearchRoots()
    {
        yield return ("macros", Page_Settings);
    }

    /// <summary>从配置重建整页（切到本页 / 导入配置时调用）。</summary>
    public void Reload()
    {
        _loaded = true;
        var m = ConfigStore.LoadConfig().Macros ?? new MacroConfig();

        _loading = true;
        try
        {
            EnabledCheck.IsChecked = m.Enabled;
            KeepHotkeysCheck.IsChecked = m.KeepHotkeysWhileRecording;
            CountdownBox.Text = m.CountdownMs.ToString();
            SpeedBox.Text = m.DefaultSpeed.ToString("0.##");
            LoopsBox.Text = m.Loops.ToString();
            PlaybackContentBox.SelectedIndex = MacroPlaybackContents.Parse(m.PlaybackContent) switch
            {
                MacroPlaybackContent.Keyboard => 1,
                MacroPlaybackContent.Mouse => 2,
                _ => 0,
            };
            SampleMsBox.Text = m.MouseSampleMs.ToString();
            SamplePxBox.Text = m.MouseSamplePx.ToString();
            MaxEventsBox.Text = m.MaxEvents.ToString();
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>切到本页时调用：首次建页时 Loaded 与导航都只让第一次真正 Reload。</summary>
    public void RefreshIfNeeded()
    {
        if (!_loaded) Reload();
    }

    // ============ 设置 ============

    private void Enabled_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = EnabledCheck.IsChecked == true;
        Save(m => m.Enabled = enabled);
    }

    /// <summary>录制时是否保留 LTools 键盘快捷键：关闭 = 透明录制（默认）。</summary>
    private void KeepHotkeys_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool keep = KeepHotkeysCheck.IsChecked == true;
        Save(m => m.KeepHotkeysWhileRecording = keep);
    }

    /// <summary>数字框：失焦即按上下限夹回并写盘，填错就还原成当前值。</summary>
    private void Number_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not TextBox box) return;
        var m = ConfigStore.LoadConfig().Macros ?? new MacroConfig();

        if (ReferenceEquals(box, CountdownBox))
        {
            if (!int.TryParse(box.Text.Trim(), out int v)) v = m.CountdownMs;
            v = Math.Clamp(v, 0, 10_000);
            box.Text = v.ToString();
            Save(c => c.CountdownMs = v);
        }
        else if (ReferenceEquals(box, SpeedBox))
        {
            if (!double.TryParse(box.Text.Trim(), out double v)) v = m.DefaultSpeed;
            v = Math.Clamp(v, 0.1, 5.0);
            box.Text = v.ToString("0.##");
            Save(c => c.DefaultSpeed = v);
        }
        else if (ReferenceEquals(box, LoopsBox))
        {
            if (!int.TryParse(box.Text.Trim(), out int v)) v = m.Loops;
            v = Math.Clamp(v, 1, 99);
            box.Text = v.ToString();
            Save(c => c.Loops = v);
        }
        else if (ReferenceEquals(box, SampleMsBox))
        {
            if (!int.TryParse(box.Text.Trim(), out int v)) v = m.MouseSampleMs;
            v = Math.Clamp(v, 0, 100);
            box.Text = v.ToString();
            Save(c => c.MouseSampleMs = v);
        }
        else if (ReferenceEquals(box, SamplePxBox))
        {
            if (!int.TryParse(box.Text.Trim(), out int v)) v = m.MouseSamplePx;
            v = Math.Clamp(v, 0, 20);
            box.Text = v.ToString();
            Save(c => c.MouseSamplePx = v);
        }
        else if (ReferenceEquals(box, MaxEventsBox))
        {
            if (!int.TryParse(box.Text.Trim(), out int v)) v = m.MaxEvents;
            v = Math.Clamp(v, 1_000, 2_000_000);
            box.Text = v.ToString();
            Save(c => c.MaxEvents = v);
        }
    }

    /// <summary>「回放内容」下拉：选中即写盘（与其它设置同一处 <see cref="Save"/>）。</summary>
    private void PlaybackContent_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        string id = (PlaybackContentBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        Save(c => c.PlaybackContent = id);
    }

    /// <summary>只写 <c>configs/macros.json</c>，然后把运行期设置重新载入（钩子立即生效）。</summary>
    private static void Save(Action<MacroConfig> change)
    {
        try
        {
            MacroSettings.SaveAndReload(change);
        }
        catch (Exception ex)
        {
            CrashLog.Write("MacroView.Save", ex);
            ToastService.Show("保存键鼠回放设置失败：" + ex.Message, "键鼠回放", ToastService.LongMs,
                ToastKind.error);
        }
    }

    /// <summary>去「热键 → 录制与停止热键」改录制 / 停止热键（本页不再放录入框，避免两处各存一份）。</summary>
    private void OpenHotkeySettings_Click(object sender, RoutedEventArgs e)
        => ConfigHelper.OpenHotkeys("macro");
}
