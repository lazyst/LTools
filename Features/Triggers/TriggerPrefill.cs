using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 面板磁贴右键「自动触发」的预填：把前台窗口的**进程名**写成一条窗口条件。
/// </summary>
/// <remarks>
/// <para>
/// 用进程名而不用 PID / 窗口标题：PID 下次启动就变，标题一会儿就变，只有进程名是跨会话稳定的，
/// 也正是事件源投递给 <c>window.foreground</c> 的那个值（<see cref="WindowForegroundSource"/>
/// 给的 <c>process</c> = <c>cur.ExeName</c>）。不加窗口类名：进程条件已经能命中该窗口，加类名只会把
/// 「同一程序的另一个窗口」挡在外面。
/// </para>
/// <para>
/// 识别不到可用前台（桌面 / 任务栏 / 我们自己的窗口）时不预填，条件由用户在对话框里填；
/// 「至少一条窗口条件」的门槛（<see cref="TriggerOps.WindowConditionError"/>）照旧。
/// </para>
/// </remarks>
internal static class TriggerPrefill
{
    /// <summary>
    /// 本产品自己的进程名：窗口全在宿主（<c>UiHost.exe</c>）里，执行器（<c>LTools.exe</c>）偶尔会有对话框。
    /// 只用来判「别拿自己当要绑的目标」——取词那边按 pid 查路径的名单是另一件事（还要认脚本 / 浏览器宿主）。
    /// </summary>
    private static readonly HashSet<string> OwnExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "LTools.exe", "UiHost.exe",
    };

    /// <summary>是不是我们自己的窗口（面板 / 菜单 / 设置，或执行器的对话框）。</summary>
    public static bool IsOwn(ForegroundApp? app) =>
        app != null
        && (ForegroundApp.IsOwnWindow(app.Hwnd) || OwnExeNames.Contains(app.ExeName));

    /// <summary>
    /// 能不能当「要绑的目标」：有窗口、不是桌面 / 任务栏、不是我们自己的窗口，且拿得到进程名。
    /// </summary>
    public static bool IsTarget(ForegroundApp? app) =>
        app != null
        && !string.IsNullOrWhiteSpace(app.ExeName)
        && !ForegroundApp.IsShellClassName(app.ClassName)
        && !IsOwn(app);

    /// <summary>
    /// 选「要绑的那个前台」：实时前台可用就用它；被面板 / 菜单 / 我们自己抢走时（<c>GetForegroundWindow</c>
    /// 落到面板或菜单的 HWND 上）退回面板唤起时记录的那份；桌面 / 任务栏或都不可用 → null。
    /// </summary>
    public static ForegroundApp? Choose(ForegroundApp? live, ForegroundApp? atOpen)
    {
        if (IsTarget(live)) return live;
        if (live == null || IsOwn(live)) return IsTarget(atOpen) ? atOpen : null;
        return null;
    }

    /// <summary>
    /// 面板入口的草稿：目标动作 = 这块磁贴，事件固定「窗口切换」，有可用前台时预填进程名；
    /// 其余字段留空。
    /// </summary>
    public static TriggerRule Draft(ForegroundApp? app, string actionRef)
    {
        var rule = new TriggerRule
        {
            ActionRef = actionRef,
            Kind = TriggerKind.@event,
            EventType = TriggerOps.WindowEventType,
        };
        if (IsTarget(app))
            rule.Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["process"] = app!.ExeName,
            };
        return rule;
    }
}
