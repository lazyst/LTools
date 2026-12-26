using System;
using System.Collections.Generic;
using LTools.Hooks;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 鼠标钩子来源分类（纯函数）：只判 flags / dwExtraInfo，不装钩子。
/// 覆盖物理、触控 / 笔签名、远程无标签注入、低完整性注入、自身标记、第三方自动化注入与已知真实输入值。
/// </summary>
internal static class MouseHookSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("mouse", "来源分类：触控/笔 / 无标签注入 / 自身 / 第三方自动化", Origins));
        cases.Add(new("mouse", "来源分类：长截图滚轮观察只认用户来源", WheelObservation));
    }

    private static void Origins()
    {
        IntPtr own = Win32.InjectionTag;
        IntPtr touch = unchecked((IntPtr)(long)0x00000000FF515700L);
        IntPtr touchSignExtended = unchecked((IntPtr)(long)0xFFFFFFFFFF515700L);
        IntPtr touchCursor = unchecked((IntPtr)(long)0x00000000FF5157FFL);
        uint inj = Win32.LlmhfInjected;
        uint lower = Win32.LlmhfLowerIlInjected;

        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(0, IntPtr.Zero), "物理事件");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, IntPtr.Zero), "无标签注入（UU / 远程 SendInput）");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(lower, IntPtr.Zero), "低完整性无标签注入");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj | lower, IntPtr.Zero), "两种注入位并存也无标签放行");
        Check.Equal(MouseHook.MouseEventOrigin.SelfInjected, MouseHook.ClassifyMouseOrigin(inj, own), "自身注入标记");
        Check.Equal(MouseHook.MouseEventOrigin.SelfInjected, MouseHook.ClassifyMouseOrigin(0, own), "自身标记不看注入位");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, touch), "触控/笔签名（零扩展）");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, touchSignExtended), "触控/笔签名（x64 符号扩展）");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(0, touch), "触控/笔签名不带注入位也算用户");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, touchCursor), "触控游标号低字节变化");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, new IntPtr(100)), "已知真实值 100");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, new IntPtr(1129464880)), "已知真实值 1129464880");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(inj, new IntPtr(1447969536)), "已知真实值 1447969536");
        Check.Equal(MouseHook.MouseEventOrigin.ForeignAutomationInjected,
            MouseHook.ClassifyMouseOrigin(inj, unchecked((IntPtr)(long)0xDEADBEEFL)), "第三方自动化带标签注入");
        Check.Equal(MouseHook.MouseEventOrigin.ForeignAutomationInjected,
            MouseHook.ClassifyMouseOrigin(lower, new IntPtr(1)), "低完整性带标签注入");
        Check.Equal(MouseHook.MouseEventOrigin.User,
            MouseHook.ClassifyMouseOrigin(0, unchecked((IntPtr)(long)0xDEADBEEFL)), "物理事件不看非零 extra");
    }

    private static void WheelObservation()
    {
        // 长截图滚轮观察与入口使用同一分类：自身与外部自动化不观察，触控 / 远程零标签观察。
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(Win32.LlmhfInjected, IntPtr.Zero), "远程滚轮可观察");
        Check.Equal(MouseHook.MouseEventOrigin.User, MouseHook.ClassifyMouseOrigin(Win32.LlmhfInjected, new IntPtr(0xFF515700)), "触控滚轮可观察");
        Check.Equal(MouseHook.MouseEventOrigin.SelfInjected,
            MouseHook.ClassifyMouseOrigin(Win32.LlmhfInjected, Win32.InjectionTag), "自动滚动自身滚轮不观察");
        Check.Equal(MouseHook.MouseEventOrigin.ForeignAutomationInjected,
            MouseHook.ClassifyMouseOrigin(Win32.LlmhfInjected, new IntPtr(0x5A5A)), "外部自动化滚轮不观察");
    }
}
