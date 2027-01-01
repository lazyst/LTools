using System;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features;

/// <summary>窗口样式改动的意图：<c>null</c> = 这一项不动。</summary>
/// <param name="Topmost">要置顶（true）/ 取消置顶（false）；null = 不动。</param>
/// <param name="Alpha">分层窗口的 alpha（0–255）；null = 不动。</param>
/// <param name="ClickThrough">要鼠标穿透（true）/ 取消（false）；null = 不动。</param>
internal readonly record struct WindowStylePlan(bool? Topmost, int? Alpha, bool? ClickThrough);

/// <summary>从窗口读回的样式事实。</summary>
/// <param name="Topmost">扩展样式里的 <see cref="Win32.WsExTopmost"/>。</param>
/// <param name="Alpha">分层窗口的 alpha；不是分层 alpha 窗口时为 255（不透明）。</param>
/// <param name="ClickThrough">扩展样式里的 <see cref="Win32.WsExTransparent"/>。</param>
internal readonly record struct WindowStyleState(bool Topmost, int Alpha, bool ClickThrough)
{
    /// <summary>alpha 换算成给人看的 0–100（四舍五入）。</summary>
    public int Opacity => (int)Math.Round(Alpha * 100.0 / 255.0, MidpointRounding.AwayFromZero);
}

/// <summary>一次样式改动的结果：读回的状态 + 没改成时的原因（<c>null</c> = 成功）。</summary>
internal readonly record struct WindowStyleResult(WindowStyleState State, string? Error)
{
    public bool Ok => Error == null;
}

/// <summary>样式改动要用的系统调用（抽出来是为了自测能接管，断言「不动」时一个写调用都没有）。</summary>
internal interface IWindowStyleNative
{
    /// <summary>扩展样式（<c>GWL_EXSTYLE</c>）。</summary>
    long ExStyle(IntPtr hwnd);

    /// <summary>分层窗口的 alpha（带 <see cref="Win32.LwaAlpha"/> 时）；不是分层 alpha 窗口返回 false。</summary>
    bool TryAlpha(IntPtr hwnd, out int alpha);

    /// <summary>置顶 / 取消置顶（不动位置、大小、焦点）。</summary>
    bool SetTopmost(IntPtr hwnd, bool on);

    /// <summary>加 / 去 <see cref="Win32.WsExLayered"/>。</summary>
    bool SetLayered(IntPtr hwnd, bool on);

    /// <summary>设置分层窗口的 alpha。</summary>
    bool SetAlpha(IntPtr hwnd, int alpha);

    /// <summary>加 / 去 <see cref="Win32.WsExTransparent"/>。</summary>
    bool SetTransparent(IntPtr hwnd, bool on);
}

/// <summary>
/// 窗口样式：置顶 / 透明度 / 鼠标穿透，三项各自可「不动」。
/// </summary>
/// <remarks>
/// <para>
/// 输出一律是**读回的真实状态**，不回显入参：任何一项没达到请求的值都返回原因（调用方报
/// <c>precondition</c>），绝不静默成功。别的进程的窗口会被系统拒绝时（UIPI / DWM 合成 / UWP 外壳）
/// 就在这里现形。
/// </para>
/// <para>
/// 透明度与鼠标穿透都要求窗口带 <see cref="Win32.WsExLayered"/>：透明度的 alpha 只对分层窗口生效，
/// 而单独的 <see cref="Win32.WsExTransparent"/> 对非分层顶层窗口只影响绘制顺序、仍然收输入。
/// 加过分层样式之后不会再撤掉它（撤掉会把用户自己设的 alpha 一起丢掉）。
/// </para>
/// </remarks>
internal static class WindowStyle
{
    /// <summary>真实系统实现（动作单元走这一份；自测换成假的）。</summary>
    public static IWindowStyleNative System { get; } = new Win32WindowStyleNative();

    /// <summary>
    /// 把三个参数解释成「要改什么」：留空 / <c>keep</c> = 不动，越界的透明度直接报前置条件。
    /// </summary>
    public static WindowStylePlan Plan(string? topmost, int? opacity, string? clickThrough)
    {
        int? alpha = null;
        if (opacity is int percent)
        {
            if (percent is < 0 or > 100)
                throw ActionErrors.Precondition($"透明度要在 0–100 之间（当前 {percent}）");
            alpha = (int)Math.Round(percent * 255.0 / 100.0, MidpointRounding.AwayFromZero);
        }

        return new WindowStylePlan(Switch(topmost, "置顶"), alpha, Switch(clickThrough, "鼠标穿透"));
    }

    /// <summary>读回窗口当前的样式（不做任何改动）。</summary>
    public static WindowStyleState Read(IntPtr hwnd, IWindowStyleNative native)
    {
        long ex = native.ExStyle(hwnd);
        bool layered = (ex & Win32.WsExLayered) != 0;
        int alpha = layered && native.TryAlpha(hwnd, out int value) ? value : 255;

        return new WindowStyleState((ex & Win32.WsExTopmost) != 0, alpha, (ex & Win32.WsExTransparent) != 0);
    }

    /// <summary>按计划改样式，再读回校验；只改计划里非 <c>null</c> 的那几项。</summary>
    public static WindowStyleResult Apply(IntPtr hwnd, WindowStylePlan plan, IWindowStyleNative native)
    {
        if (plan.Topmost is bool topmost && !native.SetTopmost(hwnd, topmost))
            return Fail(native, hwnd, "改置顶失败（SetWindowPos 被系统拒绝）");

        if (plan.Alpha is int alpha)
        {
            if ((native.ExStyle(hwnd) & Win32.WsExLayered) == 0 && !native.SetLayered(hwnd, true))
                return Fail(native, hwnd, "这个窗口不接受分层样式（SetWindowLongPtr 被拒绝），设不了透明度");

            if (!native.SetAlpha(hwnd, alpha))
                return Fail(native, hwnd,
                    "设透明度失败（SetLayeredWindowAttributes 被拒绝；UWP / DWM 直接合成的窗口常见）");
        }

        if (plan.ClickThrough is bool clickThrough)
        {
            // 单独的 WS_EX_TRANSPARENT 对非分层顶层窗口只是绘制顺序，加分层才是真的把鼠标让出去。
            if (clickThrough
                && (native.ExStyle(hwnd) & Win32.WsExLayered) == 0
                && !native.SetLayered(hwnd, true))
                return Fail(native, hwnd, "这个窗口不接受分层样式（SetWindowLongPtr 被拒绝），开不了鼠标穿透");

            if (!native.SetTransparent(hwnd, clickThrough))
                return Fail(native, hwnd, "改鼠标穿透失败（改不了窗口的扩展样式）");
        }

        WindowStyleState state = Read(hwnd, native);

        if (plan.Topmost is bool wantTopmost && state.Topmost != wantTopmost)
            return new WindowStyleResult(state, $"置顶没有生效：请求 {wantTopmost}，读回 {state.Topmost}");
        if (plan.Alpha is int wantAlpha && state.Alpha != wantAlpha)
            return new WindowStyleResult(state,
                $"透明度没有生效：请求 alpha {wantAlpha}（约 {AlphaPercent(wantAlpha)}%），读回 {state.Alpha}（约 {state.Opacity}%）");
        if (plan.ClickThrough is bool wantThrough && state.ClickThrough != wantThrough)
            return new WindowStyleResult(state,
                $"鼠标穿透没有生效：请求 {wantThrough}，读回 {state.ClickThrough}");

        return new WindowStyleResult(state, null);
    }

    private static WindowStyleResult Fail(IWindowStyleNative native, IntPtr hwnd, string reason) =>
        new(Read(hwnd, native), reason);

    private static int AlphaPercent(int alpha) =>
        (int)Math.Round(alpha * 100.0 / 255.0, MidpointRounding.AwayFromZero);

    /// <summary>三态开关：留空 / keep = 不动，on / off 是开与关。</summary>
    private static bool? Switch(string? value, string label) =>
        (value ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "keep" => null,
            "on" => true,
            "off" => false,
            string other => throw ActionErrors.Precondition(
                $"{label}只能是「不动」「开」「关」（当前「{other}」）"),
        };
}

/// <summary>窗口样式的真实系统调用。</summary>
internal sealed class Win32WindowStyleNative : IWindowStyleNative
{
    public long ExStyle(IntPtr hwnd) => Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();

    public bool TryAlpha(IntPtr hwnd, out int alpha)
    {
        alpha = 255;
        if (!Win32.GetLayeredWindowAttributes(hwnd, out _, out byte value, out uint flags)) return false;
        if ((flags & Win32.LwaAlpha) == 0) return false;

        alpha = value;
        return true;
    }

    public bool SetTopmost(IntPtr hwnd, bool on) =>
        Win32.SetWindowPos(hwnd, on ? Win32.HwndTopmost : Win32.HwndNoTopmost, 0, 0, 0, 0,
            Win32.SwpNomove | Win32.SwpNosize | Win32.SwpNoactivate);

    public bool SetLayered(IntPtr hwnd, bool on) => SetExStyleBit(hwnd, Win32.WsExLayered, on);

    public bool SetAlpha(IntPtr hwnd, int alpha)
    {
        // 保留窗口原有的色键（LWA_COLORKEY）：只改 alpha，别把别人设的透明色一起清掉。
        uint flags = Win32.LwaAlpha;
        uint colorKey = 0;
        if (Win32.GetLayeredWindowAttributes(hwnd, out uint existingKey, out _, out uint existingFlags)
            && (existingFlags & 1) != 0)
        {
            colorKey = existingKey;
            flags |= 1;
        }

        if (!Win32.SetLayeredWindowAttributes(hwnd, colorKey, (byte)Math.Clamp(alpha, 0, 255), flags))
            return false;

        return TryAlpha(hwnd, out int actual) && actual == Math.Clamp(alpha, 0, 255);
    }

    public bool SetTransparent(IntPtr hwnd, bool on) => SetExStyleBit(hwnd, Win32.WsExTransparent, on);

    /// <summary>置 / 清一个扩展样式位，并按读回判定（<c>SetWindowLongPtr</c> 的返回值是旧值，不能当成功标志）。</summary>
    private static bool SetExStyleBit(IntPtr hwnd, long bit, bool on)
    {
        long current = Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
        long wanted = on ? current | bit : current & ~bit;
        if (wanted != current) Win32.SetWindowLongPtr(hwnd, Win32.GwlExstyle, new IntPtr(wanted));

        long actual = Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
        return (actual & bit) == (on ? bit : 0);
    }
}

/// <summary>样式改动的目标窗口：给了句柄就只用句柄，否则按标题 / 进程名 / 类名包含匹配。</summary>
internal readonly record struct WindowStyleTarget(bool HasHandle, long Handle, WindowQuery Query);

/// <summary>把 <c>window</c> style 操作的参数解析成「改哪个窗口」。</summary>
internal static class WindowStyleTargets
{
    public static WindowStyleTarget Resolve(double handle, string? title, string? exe, string? className)
    {
        long value = (long)Math.Round(handle);
        if (value > 0) return new WindowStyleTarget(true, value, default);

        string? t = TrimToNull(title);
        string? e = TrimToNull(exe);
        string? c = TrimToNull(className);
        if (t == null && e == null && c == null)
            throw ActionErrors.Precondition(
                "窗口样式要么填句柄，要么至少填「标题包含」「进程名」「类名」之一");

        return new WindowStyleTarget(false, 0, new WindowQuery(t, c, e));
    }

    /// <summary>去首尾空白，空的当没填（空串与 null 在查询里是同一件事，只留一种写法）。</summary>
    private static string? TrimToNull(string? text)
    {
        string value = (text ?? "").Trim();
        return value.Length == 0 ? null : value;
    }
}
