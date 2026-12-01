using System;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features;

/// <summary>
/// 试放一段录制数据（面板磁贴右键菜单用）：后台回放，失败只提示一次。
/// </summary>
/// <remarks>
/// 要键鼠注入，只能在执行器里跑；宿主里的面板经 <c>PanelOps.ReplayMacro</c> 转过来。
/// 与「运行这个动作」的区别是不写运行历史、不进失败重试——就是「放一遍看看」。
/// </remarks>
internal static class MacroPlaybackRunner
{
    /// <summary>按动作里那一步的数据与回放参数试放。</summary>
    public static bool PlayAction(string actionId, out string? error)
    {
        ActionDto? action = ActionRegistry.FindById(actionId);
        if (action == null)
        {
            error = "动作不存在（可能刚被删掉）";
            return false;
        }

        MacroData? data = MacroAction.DataOf(action);
        if (data == null || data.IsEmpty)
        {
            error = "这个动作还没有录制数据";
            return false;
        }

        return Play(data, MacroAction.PlaybackOf(action.Program), out error);
    }

    /// <summary>试放一段数据；忙（录制中 / 另一段在放）或空数据时给原因。</summary>
    public static bool Play(MacroData data, MacroPlayback playback, out string? error)
    {
        error = null;

        if (MacroRecorder.IsRecording)
        {
            error = "正在录制，先停止录制再试放";
            return false;
        }
        if (MacroPlayer.IsPlaying)
        {
            error = "已经有一段键鼠回放在运行";
            return false;
        }
        if (data.IsEmpty)
        {
            error = "这一段还没有录制数据";
            return false;
        }

        _ = Task.Run(() =>
        {
            try
            {
                MacroPlayer.PlaySync(data, playback);
            }
            catch (Exception ex)
            {
                AppLog.Error("Macro", "试放失败", ex);
                ToastService.Show("试放失败：" + ex.Message, "键鼠回放", ToastService.LongMs,
                    ToastKind.error, key: "macro:play:hint");
            }
        });
        return true;
    }
}
