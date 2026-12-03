using LTools.Core;
using LTools.Features.Running;

namespace LTools.Features;

/// <summary>
/// 停止热键的唯一路由：普通动作 / 宏回放一个键，常驻动作另一个键；吞键配对状态各一份。
/// </summary>
/// <remarks>
/// <para>
/// CapsLock 前缀无法用 <c>RegisterHotKey</c> 注册，所以这里匹配物理键状态（包括 CapsLock），
/// 是默认 <c>CapsLock+F3</c> / <c>CapsLock+F4</c> 的主路径；<c>MacroHotkey</c> 的系统热键只是
/// 非 CapsLock 自定义组合的兜底。
/// </para>
/// <para>
/// 只停在跑的那一类：普通键遇到只有常驻时给一次提示，反过来也一样；动作全停用运行列表 /
/// 「全部停止」，不在停止键里偷偷扩大范围。
/// </para>
/// </remarks>
internal static class StopKeyRouter
{
    private static volatile bool _swallowedNormal;
    private static volatile bool _swallowedResident;

    /// <summary>钩子里的停止入口。</summary>
    public static bool HandleKey(ushort vk, bool isDown, bool isUp)
    {
        bool normalKey = vk == MacroSettings.PlaybackStopVk;
        bool residentKey = vk == MacroSettings.ResidentStopVk;
        if (!normalKey && !residentKey) return false;

        if (isUp)
        {
            bool swallowed = (normalKey && _swallowedNormal) || (residentKey && _swallowedResident);
            if (normalKey) _swallowedNormal = false;
            if (residentKey) _swallowedResident = false;
            return swallowed;
        }

        if (!isDown) return false;

        bool anyNormal = RunningActions.IsAny;
        bool anyResident = ResidentActions.IsAny;
        bool macro = MacroPlayer.IsPlaying;
        if (!anyNormal && !anyResident && !macro) return false;

        bool normalHit = normalKey && MacroSettings.IsPlaybackStopChordDown(vk);
        bool residentHit = residentKey && MacroSettings.IsResidentStopChordDown(vk);
        if (!normalHit && !residentHit) return false;

        if (normalHit)
        {
            _swallowedNormal = true;
            AppState.OtherKeyPressed = true;   // CapsLock 只是修饰键，别在抬起时补一下 Esc
            if (anyNormal || macro) AutomationRunner.StopNormal();
            else if (anyResident) ShowHint($"常驻动作请按 {MacroSettings.ResidentStopHotkeyDisplay} 停止");
            return true;
        }

        _swallowedResident = true;
        AppState.OtherKeyPressed = true;
        if (anyResident) AutomationRunner.StopResident();
        else if (anyNormal) ShowHint($"普通动作请按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止");
        return true;
    }

    /// <summary>按错停止键时给一次提示；用固定 key 去重，连按不会堆卡片。</summary>
    private static void ShowHint(string text) =>
        ToastService.Show(text, "停止热键", 2500, ToastKind.info, key: "run:stopHint");
}
