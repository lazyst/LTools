using System;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features.CapturePro;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 屏幕取点的入口：先把 LTools 自己的窗口最小化、拍下光标所在显示器，
/// 再弹 <see cref="ScreenPickerWindow"/> 让用户框选 / 单击。
/// </summary>
/// <remarks>
/// 截图 / 框选期间本进程的窗口全部最小化，所以模板图与取色结果都不含 LTools 自己；
/// 结束后原样恢复（模态对话框重新显示并回到前台）。
/// 注意用最小化而非 Hide——Hide 会结束 ShowDialog 的模态循环，见 <see cref="TransientMinimize"/>。
/// </remarks>
internal static class ScreenPicker
{
    /// <summary>框选一块屏幕区域。成功时 <paramref name="area"/> 是物理像素矩形，<paramref name="image"/> 是裁剪图。</summary>
    /// <remarks>
    /// 走的是**截图 Pro 的覆盖层**（<c>CaptureSession.TryCapture(selectionOnly: true)</c>）：
    /// 吸附 / 智能选区 / 多屏 / 延时那一套与「截图」完全一致，只是这一次不出成品——
    /// 不复制、不贴图、不识别、不记采集历史，只把区域和一张 png 带回来。
    /// 取点 / 取色仍用本类自己的轻量遮罩（要放大镜，Pro 没有）。
    /// </remarks>
    public static bool TryPickRegion(Window? owner, out Int32Rect area, out BitmapSource image)
    {
        area = default;
        image = null!;

        // 提示卡片（置顶）收起来：它会出现在冻结画面里
        using var toasts = ToastService.SuppressForCapture();
        try
        {
            // 这些入口都是「选一块给别的功能用」：发起它的窗口（编辑器 / 辅助工具 / 录屏条）挡着要选的地方，
            // 所以这里仍然收起 LTools 自己的窗口。
            CaptureOutcome? outcome = CaptureSession.TryCapture(owner, out _,
                wantImage: true, hideOwnWindows: true, selectionOnly: true);
            if (outcome?.File is not { Length: > 0 } file || outcome.Area.Width <= 0) return false;

            BitmapSource? picture = CaptureCatalog.LoadImage(file);
            if (picture == null) return false;

            area = outcome.Area;
            image = picture;
            return true;
        }
        catch (Exception ex)
        {
            CrashLog.Write("ScreenPicker.Region", ex);
            ToastService.Show("框选截图失败：" + ex.Message, "截图",
                ToastService.LongMs, ToastKind.error, key: "picker:region",
                onClick: LTools.Features.AutomationRunner.OpenLogsFolder, actionText: "查看日志");
            return false;
        }
    }

    /// <summary>在屏幕上单击取点：只留十字准线与坐标，不显示放大镜。</summary>
    /// <param name="hint">遮罩顶部那句提示的前半句（「屏幕取点」的提示文字）；空 = 只用默认提示。</param>
    public static bool TryPickPoint(Window? owner, string hint, out int x, out int y)
        => PickPoint(owner, wantColor: false, hint, out x, out y, out _);

    /// <inheritdoc cref="TryPickPoint(Window?, string, out int, out int)"/>
    public static bool TryPickPoint(Window? owner, out int x, out int y)
        => TryPickPoint(owner, "", out x, out y);

    /// <summary>在屏幕上单击取色：显示放大镜，成功时 <paramref name="hex"/> 是 <c>#RRGGBB</c>。</summary>
    public static bool TryPickColor(Window? owner, out string hex)
        => PickPoint(owner, wantColor: true, "", out _, out _, out hex);

    /// <summary>同上，并带回取色点的屏幕坐标（「辅助工具」的取色卡要一起给出 x / y）。</summary>
    public static bool TryPickColor(Window? owner, out string hex, out int x, out int y)
        => PickPoint(owner, wantColor: true, "", out x, out y, out hex);

    /// <summary>
    /// 在屏幕上按住拖一次：一次拿到起点与终点（屏幕物理像素）。
    /// 「拖动」的起点 + 位移、「拖动到」的起点 + 目标都由这两个点算出来，用户不用自己减坐标；
    /// 拖动期间起点一直高亮，看得出来是从哪儿开始的。
    /// </summary>
    public static bool TryPickDrag(Window? owner, out int fromX, out int fromY, out int toX, out int toY)
    {
        fromX = fromY = toX = toY = 0;

        ScreenPickerWindow? picker = ShowPicker(owner, wantColor: false, "", dragMode: true);
        if (picker == null) return false;

        fromX = picker.DragFromX;
        fromY = picker.DragFromY;
        toX = picker.DragToX;
        toY = picker.DragToY;
        return true;
    }

    private static bool PickPoint(Window? owner, bool wantColor, string hint, out int x, out int y, out string hex)
    {
        x = y = 0;
        hex = "";

        ScreenPickerWindow? picker = ShowPicker(owner, wantColor, hint, dragMode: false);
        if (picker == null) return false;

        x = picker.PointX;
        y = picker.PointY;
        hex = picker.Hex;
        return true;
    }

    /// <summary>
    /// 收起自己的窗口 → 拍下光标所在显示器 → 弹遮罩等用户点 / 拖。
    /// 取消（Esc / 右键 / 关窗）返回 <c>null</c>。
    /// </summary>
    private static ScreenPickerWindow? ShowPicker(Window? owner, bool wantColor, string hint, bool dragMode)
    {
        var restore = TransientMinimize.MinimizeAll(owner);
        var toasts = ToastService.SuppressForCapture();
        try
        {
            Thread.Sleep(TransientMinimize.SettleMs);
            var monitor = MonitorUnderCursor();
            using var bmp = ScreenCapture.Capture(monitor.X, monitor.Y, monitor.Width, monitor.Height);
            var shot = ToBitmapSource(bmp);

            var picker = new ScreenPickerWindow(shot, monitor, wantColor, hint, dragMode);
            picker.ShowDialog();
            return picker.Confirmed ? picker : null;
        }
        catch (Exception ex)
        {
            CrashLog.Write(dragMode ? "ScreenPicker.Drag" : "ScreenPicker.Point", ex);
            ToastService.Show((dragMode ? "屏幕拖动" : "屏幕取点") + "失败：" + ex.Message, "屏幕取点",
                ToastService.LongMs, ToastKind.error, key: "picker:point",
                onClick: LTools.Features.AutomationRunner.OpenLogsFolder, actionText: "查看日志");
            return null;
        }
        finally
        {
            restore();
            toasts.Dispose();
        }
    }

    /// <summary>光标所在的显示器（物理像素）；取不到时退回整个虚拟桌面。</summary>
    internal static System.Drawing.Rectangle MonitorUnderCursor()
    {
        if (Win32.GetCursorPos(out var pt))
        {
            var hmon = Win32.MonitorFromPoint(pt, Win32.MonitorDefaultToNearest);
            var mi = new Win32.MonitorInfo { cbSize = Marshal.SizeOf<Win32.MonitorInfo>() };
            if (hmon != IntPtr.Zero && Win32.GetMonitorInfo(hmon, ref mi))
            {
                var r = mi.rcMonitor;
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w > 0 && h > 0) return new System.Drawing.Rectangle(r.Left, r.Top, w, h);
            }
        }

        return new System.Drawing.Rectangle(
            ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop,
            ScreenCapture.VirtualWidth, ScreenCapture.VirtualHeight);
    }

    /// <summary>GDI 位图 → 96 DPI 的 BitmapSource（1 像素 = 1 DIP，放大镜与坐标换算都按像素来）。</summary>
    internal static BitmapSource ToBitmapSource(System.Drawing.Bitmap bitmap)
    {
        var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            var bytes = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var source = BitmapSource.Create(
                bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Bgra32, null, bytes, stride);
            source.Freeze();
            return source;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
