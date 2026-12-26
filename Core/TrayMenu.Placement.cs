using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using LTools.Native;

namespace LTools.Core;

/// <summary>
/// 托盘右键菜单的物理落位：接管 H.NotifyIcon 的弹出路径，按实时物理光标 + 所在显示器工作区
/// 钉位并夹回工作区，不再让库的静态 <c>DpiFactor</c> 参与坐标换算。
/// </summary>
internal sealed partial class TrayMenu
{
    /// <summary>OpenAtCursor 防重入（IsOpen 置位前事件可能回环）。</summary>
    private bool _opening;

    /// <summary>本次打开需要物理钉位；非接管路径（测试直接设 IsOpen 等）不干预。</summary>
    private bool _placePending;

    private int _placeCursorX;
    private int _placeCursorY;

    /// <summary>
    /// 按实时物理光标弹出菜单：先用光标所在屏的实时缩放给 <c>AbsolutePoint</c> DIP 初值落首帧，
    /// 随后取 popup HWND，按实时工作区 + 实际物理宽高调 <see cref="ScreenPlacement.PlaceContextMenuPhysical"/>
    /// 并用 <c>SetWindowPos</c> 物理夹取（同时 <c>SetForegroundWindow</c> 保持点外关闭 / 键盘操作）。
    /// </summary>
    internal void OpenAtCursor()
    {
        if (Menu.IsOpen || _opening) return;

        _opening = true;
        try
        {
            int cursorX, cursorY;
            if (Win32.GetCursorPos(out var pt))
            {
                cursorX = pt.X;
                cursorY = pt.Y;
            }
            else
            {
                ScreenGeometry? fallback = Screens.Primary();
                if (fallback == null) return;
                Int32Rect bounds = fallback.WorkBounds;
                cursorX = bounds.X + bounds.Width - 1;
                cursorY = bounds.Y + bounds.Height - 1;
            }

            ScreenGeometry? screen = Screens.At(cursorX, cursorY) ?? Screens.Primary();
            if (screen == null) return;
            double scale = screen.Scale > 0 ? screen.Scale : 1.0;

            _placeCursorX = cursorX;
            _placeCursorY = cursorY;
            _placePending = true;

            // 首帧只按目标屏实时缩放给 DIP 初值；即使 popup 的 WPF DPI 与 screen 不同，下一步会物理校正。
            Menu.Placement = PlacementMode.AbsolutePoint;
            Menu.HorizontalOffset = cursorX / scale;
            Menu.VerticalOffset = cursorY / scale;
            Menu.IsOpen = true;
        }
        finally
        {
            _opening = false;
        }

        PositionContextMenuPhysical();
        // popup HWND 通常要在 Opened / Loaded 才就绪：下一帧再试一次（幂等）。
        Menu.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PositionContextMenuPhysical));
    }

    /// <summary>popup 已打开且有句柄时做一次物理夹取；未就绪就留给 Opened / Loaded 重试。</summary>
    private void PositionContextMenuPhysical()
    {
        if (!_placePending || !Menu.IsOpen) return;

        IntPtr hwnd = PopupHwnd();
        if (hwnd == IntPtr.Zero) return;

        Win32.SetForegroundWindow(hwnd);

        if (!Win32.GetWindowRect(hwnd, out Win32.Rect rect)) return;
        int width = Math.Max(1, rect.Right - rect.Left);
        int height = Math.Max(1, rect.Bottom - rect.Top);

        ScreenGeometry? screen = Screens.At(_placeCursorX, _placeCursorY) ?? Screens.Primary();
        if (screen == null)
        {
            _placePending = false;
            return;
        }

        Int32Rect target = ScreenPlacement.PlaceContextMenuPhysical(
            screen.WorkBounds, _placeCursorX, _placeCursorY, width, height);
        Win32.SetWindowPos(hwnd, IntPtr.Zero, target.X, target.Y, 0, 0,
            Win32.SwpNosize | Win32.SwpNozorder | Win32.SwpNoactivate);
        _placePending = false;
    }

    private IntPtr PopupHwnd() =>
        PresentationSource.FromVisual(Menu) is HwndSource source ? source.Handle : IntPtr.Zero;
}
