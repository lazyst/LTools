using System;
using System.Collections.Generic;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 键鼠回放横幅：这个动作就是一段录制（单步「键鼠回放」）时，在步骤列表上方显示
/// 数据摘要与回放参数，并提供「重新录制」与「键鼠回放设置」两个入口。
/// </summary>
/// <remarks>
/// 判定用 <see cref="MacroAction.IsMacro(ActionProgram?)"/>（结构判定），所以它随步骤列表一起刷新：
/// 用户把唯一那步改成别的动作单元，横幅立刻跟着消失。重录只改这一步的数据，动作 / 面板 / 快捷键上的引用不变。
/// </remarks>
public partial class ActionEditorWindow
{
    private string? _recordTicket;
    private bool _macroHidden;

    /// <summary>按当前动作体刷新横幅（由 <c>ReloadRows</c> 调用）。</summary>
    private void UpdateMacroPanel()
    {
        if (!MacroAction.IsMacro(_program))
        {
            MacroPanel.Visibility = Visibility.Collapsed;
            return;
        }

        MacroData? data = MacroAction.DataOf(_program);
        MacroPlayback playback = MacroAction.PlaybackOf(_program);

        MacroPanel.Visibility = Visibility.Visible;
        MacroTitle.Text = data is { IsEmpty: false }
            ? "键鼠回放 · " + data.Summary
            : "键鼠回放 · 还没有录制数据";

        var parts = new List<string> { $"{playback.Speed:0.##}×" };
        parts.Add(playback.Loops < 0 ? "无限循环" : $"{playback.Loops} 次");
        if (playback.CountdownMs > 0) parts.Add($"倒计时 {playback.CountdownMs / 1000.0:0.#} 秒");
        if (playback.GapMs > 0) parts.Add($"间隔 {playback.GapMs / 1000.0:0.#} 秒");
        parts.Add(MacroPlaybackContents.Label(playback.Content));
        MacroMetaText.Text = string.Join(" · ", parts);
    }

    /// <summary>重新录制：窗口先让开（录制期间钩子透明，编辑器上的点击也会被录进去），录完替换这一步的数据。</summary>
    private void MacroRerecord_Click(object sender, RoutedEventArgs e)
    {
        if (!MacroAction.IsMacro(_program) || MacroRecording.IsRecording) return;

        _recordTicket = Guid.NewGuid().ToString("N");
        _macroHidden = true;
        Hide();

        MacroRecording.Recorded += OnMacroRecordedForAction;
        if (!MacroRecording.StartForStep(_recordTicket, out string? error))
        {
            MacroRecording.Recorded -= OnMacroRecordedForAction;
            _recordTicket = null;
            RestoreAfterMacroRecording();
            if (!string.IsNullOrEmpty(error))
                ToastService.Show(error, "键鼠回放", ToastService.LongMs, ToastKind.error,
                    key: "macro:record:hint");
        }
    }

    /// <summary>重录完成：把数据写回那一步（不改名字、不新建动作）。</summary>
    private void OnMacroRecordedForAction(MacroRecordResult result)
    {
        if (!string.Equals(result.Ticket, _recordTicket, StringComparison.Ordinal)) return;

        MacroRecording.Recorded -= OnMacroRecordedForAction;
        _recordTicket = null;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            Step? step = MacroAction.StepOf(_program);
            if (step == null) return;

            PushUndo("重新录制键鼠回放");
            step.In[MacroAction.DataKey] = StepArg.FromText(result.Data.Serialize());
            ReloadRows();
            UpdateMacroPanel();

            ToastService.Show($"已重新录制 {result.Data.Summary}", "键鼠回放", 2600,
                ToastKind.success, key: "macro:recorded");
        }));
    }

    /// <summary>录制开始了（可能是热键 / 别处发起的）：窗口同样得让开，否则录制会把自己的点击录进去。</summary>
    private void OnMacroRecordingStarted() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_macroHidden) return;
        _macroHidden = true;
        try { Hide(); }
        catch (Exception ex) { CrashLog.Write("ActionEditorWindow.Macro", ex); }
    }));

    private void MacroSettings_Click(object sender, RoutedEventArgs e)
    {
        // 设置窗口也在宿主里（M3-5c-3d）：直接开 / 提到前面，不再转给提权进程。
        ConfigHelper.OpenMacros();
    }

    private void OnMacroRecordingStopped() => Dispatcher.BeginInvoke(new Action(() =>
    {
        // 没录到内容（或停的不是自己发起的）：把窗口放回来，横幅按当前数据刷新。
        if (!_macroHidden) return;
        RestoreAfterMacroRecording();
        UpdateMacroPanel();
    }));

    private void RestoreAfterMacroRecording()
    {
        if (!_macroHidden) return;
        _macroHidden = false;
        try
        {
            Show();
            Activate();
        }
        catch (Exception ex)
        {
            CrashLog.Write("ActionEditorWindow.Macro", ex);
        }
    }
}
