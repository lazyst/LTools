using System;
using System.Collections.Generic;
using System.Windows;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 进度窗的登记处：按复用键复用窗口、就地更新百分比、统一关窗。
/// </summary>
/// <remarks>
/// <para>
/// 只在普通权限宿主（<c>UiHost.exe</c>）里创建窗口；执行器通过 <c>UiBridge</c> 发请求，
/// 不自己开窗。窗口不是模态的，也不抢焦点。
/// </para>
/// <para>
/// 一个复用键只留一扇窗：循环里反复刷新进度不会刷出一屏窗口。留空 = 默认那一扇。
/// </para>
/// </remarks>
internal static class ProgressService
{
    private static readonly Dictionary<string, ProgressWindow> ByKey = new(StringComparer.Ordinal);

    /// <summary>
    /// 显示 / 更新 / 关闭一扇进度窗。**可以在任意线程调用**：内部投递到 UI 线程。
    /// </summary>
    /// <returns>show / update：窗口在显示中；close：真的关掉了一扇。</returns>
    public static bool Apply(string mode, string key, string title, double value, string text)
    {
        var app = Application.Current;
        if (app == null) return false;
        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Apply(mode, key, title, value, text));

        key = key?.Trim() ?? "";
        mode = (mode ?? "").Trim().ToLowerInvariant();

        if (mode == "close")
        {
            if (!ByKey.TryGetValue(key, out ProgressWindow? closing)) return false;
            ByKey.Remove(key);
            if (!closing.IsClosed) closing.Close();
            return true;
        }

        if (ByKey.TryGetValue(key, out ProgressWindow? existing) && !existing.IsClosed)
        {
            existing.SetState(title, text, value);
            WindowFront.RaiseNoActivate(existing);
            return true;
        }

        var window = new ProgressWindow(title, text, value);
        window.Closed += (_, _) =>
        {
            if (ByKey.TryGetValue(key, out ProgressWindow? mapped) && ReferenceEquals(mapped, window))
                ByKey.Remove(key);
        };

        ByKey[key] = window;
        window.Show();
        WindowFront.ShowNoActivate(window);
        return true;
    }

    /// <summary>这个复用键现在有没有开着的窗口（冒烟 / 排查用）。</summary>
    public static bool IsOpen(string key)
    {
        var app = Application.Current;
        if (app == null || !app.Dispatcher.CheckAccess()) return false;
        return ByKey.TryGetValue(key?.Trim() ?? "", out ProgressWindow? window) && !window.IsClosed;
    }

    /// <summary>关掉所有进度窗（宿主退出时兜底）。</summary>
    public static void CloseAll()
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(CloseAll);
            return;
        }

        var windows = new List<ProgressWindow>(ByKey.Values);
        ByKey.Clear();
        foreach (ProgressWindow window in windows)
            if (!window.IsClosed) window.Close();
    }
}
