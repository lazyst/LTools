using System.Collections.Generic;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 模态弹窗的统一呈现决策（<see cref="WindowDialogs"/>）：哪些窗口能当宿主、
/// 有 / 无宿主时置顶与任务栏按钮怎么定。纯逻辑，不开窗口。
/// </summary>
internal static class DialogChromeSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("window", "弹窗宿主判定：隐藏 / 未加载 / 最小化 / 自己 / 别的线程都不算宿主", OwnerUsability));
        cases.Add(new("window", "弹窗呈现：无宿主 → 普通窗口（任务栏有按钮、不置顶、屏幕居中）；有宿主跟随置顶且相对宿主居中", ChromeDecision));
        cases.Add(new("window", "弹窗呈现：显式要求置顶时保留，无宿主仍是普通任务栏窗口", ExplicitTopmost));
    }

    private static void OwnerUsability()
    {
        Check.True(WindowDialogs.CanOwn(true, false, true, true, false, true),
            "已加载 + 可见 + 未最小化 + 非自己 + 同线程 = 可当宿主");
        Check.False(WindowDialogs.CanOwn(false, false, true, true, false, true), "没有窗口不算宿主");
        Check.False(WindowDialogs.CanOwn(true, true, true, true, false, true), "不能把自己当宿主");
        Check.False(WindowDialogs.CanOwn(true, false, false, true, false, true), "还没加载的窗口不算宿主");
        Check.False(WindowDialogs.CanOwn(true, false, true, false, false, true), "隐藏（让开）的窗口不算宿主");
        Check.False(WindowDialogs.CanOwn(true, false, true, true, true, true), "最小化的窗口不算宿主");
        Check.False(WindowDialogs.CanOwn(true, false, true, true, false, false), "别的 UI 线程上的窗口不算宿主");
    }

    private static void ChromeDecision()
    {
        ModalChrome noOwner = WindowDialogs.ResolveChrome(hasOwner: false, ownerTopmost: false, requestedTopmost: false);
        Check.False(noOwner.Owned, "无宿主：不挂 Owner");
        Check.False(noOwner.Topmost, "无宿主：不强制置顶（普通弹窗）");
        Check.True(noOwner.ShowInTaskbar, "无宿主：任务栏有按钮");
        Check.False(noOwner.CenterOnOwner, "无宿主：屏幕居中而不是相对 Owner");

        ModalChrome owned = WindowDialogs.ResolveChrome(hasOwner: true, ownerTopmost: false, requestedTopmost: false);
        Check.True(owned.Owned, "有宿主：挂 Owner");
        Check.False(owned.Topmost, "宿主不置顶：弹窗也不置顶");
        Check.False(owned.ShowInTaskbar, "有宿主：不单独占任务栏按钮");
        Check.True(owned.CenterOnOwner, "有宿主：相对宿主居中");

        ModalChrome pinnedOwner = WindowDialogs.ResolveChrome(hasOwner: true, ownerTopmost: true, requestedTopmost: false);
        Check.True(pinnedOwner.Topmost, "宿主置顶（面板 / 贴图）：弹窗跟随置顶，不被宿主盖住");
        Check.False(pinnedOwner.ShowInTaskbar, "跟随置顶的弹窗仍然归宿主");

        ModalChrome explicitOnOwner = WindowDialogs.ResolveChrome(hasOwner: true, ownerTopmost: false, requestedTopmost: true);
        Check.True(explicitOnOwner.Topmost, "调用方显式要求置顶：保留置顶");
    }

    private static void ExplicitTopmost()
    {
        ModalChrome noOwnerTop = WindowDialogs.ResolveChrome(hasOwner: false, ownerTopmost: false, requestedTopmost: true);
        Check.True(noOwnerTop.Topmost, "无宿主但显式要求置顶（跨进程钉住面板）：保留置顶");
        Check.True(noOwnerTop.ShowInTaskbar, "显式置顶的无宿主弹窗仍然有任务栏按钮");
        Check.False(noOwnerTop.Owned, "无宿主：没有 Owner");
    }
}
