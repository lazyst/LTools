using LTools.Core;
using LTools.Features.Running;

namespace LTools.Features;

/// <summary>
/// 停止热键的唯一路由：普通动作 / 宏回放一个键，常驻动作另一个键。
/// </summary>
/// <remarks>
/// <para>
/// CapsLock 前缀无法用 <c>RegisterHotKey</c> 注册，所以这里匹配物理键状态（包括 CapsLock），
/// 是默认 <c>CapsLock+F3</c> / <c>CapsLock+F4</c> 的主路径；<c>MacroHotkey</c> 的系统热键只是
/// 非 CapsLock 自定义组合的兜底。
/// </para>
/// <para>
/// 只判 keydown；命中的 keydown 由键盘钩子的统一按键所有权表吞掉自动重复与配对 keyup，
/// 这里不再自存「已吞 keydown」标志。
/// </para>
/// <para>
/// 只停在跑的那一类：普通键遇到只有常驻时给一次提示，反过来也一样；动作全停用运行列表 /
/// 「全部停止」，不在停止键里偷偷扩大范围。
/// </para>
/// </remarks>
internal static class StopKeyRouter
{
    /// <summary>钩子里的停止入口：命中返回 true（keydown 要吞掉并入统一所有权表）。</summary>
    public static bool HandleKeyDown(ushort vk)
    {
        bool normalKey = vk == MacroSettings.PlaybackStopVk;
        bool residentKey = vk == MacroSettings.ResidentStopVk;
        if (!normalKey && !residentKey) return false;

        bool anyNormal = RunningActions.IsAny;
        bool anyResident = ResidentActions.IsAny;
        bool macro = MacroPlayer.IsPlaying;
        if (!anyNormal && !anyResident && !macro) return false;

        bool normalHit = normalKey && MacroSettings.IsPlaybackStopChordDown(vk);
        bool residentHit = residentKey && MacroSettings.IsResidentStopChordDown(vk);
        if (!normalHit && !residentHit) return false;

        if (normalHit)
        {
            AppState.OtherKeyPressed = true;   // CapsLock 只是修饰键，别在抬起时补一下 Esc
            if (anyNormal || macro) AutomationRunner.StopNormal();
            else if (anyResident) ShowHint($"常驻动作请按 {MacroSettings.ResidentStopHotkeyDisplay} 停止");
            return true;
        }

        AppState.OtherKeyPressed = true;
        if (anyResident) AutomationRunner.StopResident();
        else if (anyNormal) ShowHint($"普通动作请按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止");
        return true;
    }

    /// <summary>按错停止键时给一次提示；用固定 key 去重，连按不会堆卡片。</summary>
    private static void ShowHint(string text) =>
        ToastService.Show(text, "停止热键", 2500, ToastKind.info, key: "run:stopHint");
}
