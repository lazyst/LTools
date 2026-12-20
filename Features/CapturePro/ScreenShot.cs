using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Native;
using LTools.Views;

namespace LTools.Features.CapturePro;

/// <summary>
/// 冻结画面的取景：覆盖**所有显示器**（跨屏选区），并把逐块抓到的画面拼成一张。
/// </summary>
/// <remarks>
/// <para>
/// 抓帧一律**逐块显示器**做：混合 DPI 下一次 <c>BitBlt</c> 跨屏可能拿到被系统缩放过的内容，
/// 逐块抓再按物理坐标贴回去才不会（每块都比自己那块，1:1，不做任何缩放）。
/// </para>
/// <para>
/// 坐标一律物理像素，与截图 / 找图 / 鼠标注入同一套。<see cref="Union"/> / <see cref="Intersect"/>
/// 是纯函数，<c>--selftest</c> 直接断言。
/// </para>
/// </remarks>
internal static class ScreenShot
{
    /// <summary>所有显示器的物理矩形（按系统枚举顺序；枚举不到时退回虚拟桌面，至少一块）。</summary>
    public static List<Int32Rect> Monitors()
    {
        var list = new List<Int32Rect>();
        foreach (var screen in Screens.All())
            list.Add(new Int32Rect(screen.Left, screen.Top, Math.Max(1, screen.Width), Math.Max(1, screen.Height)));

        if (list.Count == 0)
            list.Add(new Int32Rect(ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop,
                Math.Max(1, ScreenCapture.VirtualWidth), Math.Max(1, ScreenCapture.VirtualHeight)));

        return list;
    }

    /// <summary>所有显示器的并集 = 跨屏选区的取景范围。</summary>
    public static Int32Rect Bounds() => Union(Monitors());

    /// <summary>并集；空表 / 全是空矩形时返回空矩形（宽高为 0）。</summary>
    public static Int32Rect Union(IEnumerable<Int32Rect> rects)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        bool any = false;

        foreach (var r in rects)
        {
            if (r.Width <= 0 || r.Height <= 0) continue;
            any = true;
            left = Math.Min(left, r.X);
            top = Math.Min(top, r.Y);
            right = Math.Max(right, r.X + r.Width);
            bottom = Math.Max(bottom, r.Y + r.Height);
        }

        return any ? new Int32Rect(left, top, right - left, bottom - top) : Int32Rect.Empty;
    }

    /// <summary>交集；不相交时返回空矩形（宽高为 0）。</summary>
    public static Int32Rect Intersect(Int32Rect a, Int32Rect b)
    {
        int left = Math.Max(a.X, b.X);
        int top = Math.Max(a.Y, b.Y);
        int right = Math.Min(a.X + a.Width, b.X + b.Width);
        int bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);

        return right - left > 0 && bottom - top > 0
            ? new Int32Rect(left, top, right - left, bottom - top)
            : Int32Rect.Empty;
    }

    /// <summary>拍下整块区域（物理像素）。区域不在任何显示器上时抛异常（调用方给提示）。</summary>
    /// <param name="area">抓取区域（屏幕物理像素）。</param>
    /// <param name="withCursor">
    /// 是否把鼠标指针画进画面（照上游 <c>screenshot/capture_cursor</c>）。
    /// 只有「截图」自己的抓帧会传 true，模板找图 / OCR 的抓帧一律不画。
    /// </param>
    public static BitmapSource Capture(Int32Rect area, bool withCursor = false)
    {
        if (area.Width <= 0 || area.Height <= 0)
            throw new ArgumentException("截图区域尺寸必须大于 0");

        // 提示卡片是置顶窗口，会被截进成品（屏幕角落里的提示卡就出现在画面里）：
        // 抓帧前收起，抓完立刻放回来。覆盖层整段会话自己也会收一次，这里只是兜底（可嵌套）。
        using var suppressed = ToastService.SuppressForCapture();

        var pieces = new List<(Int32Rect Rect, BitmapSource Image)>();
        foreach (var monitor in Monitors())
        {
            var part = Intersect(monitor, area);
            if (part.Width <= 0 || part.Height <= 0) continue;

            using var bitmap = ScreenCapture.Capture(part.X, part.Y, part.Width, part.Height);
            pieces.Add((part, ScreenPicker.ToBitmapSource(bitmap)));
        }

        if (pieces.Count == 0) throw new InvalidOperationException("截图区域不在任何显示器上");

        BitmapSource result = pieces.Count == 1 && Same(pieces[0].Rect, area)
            ? pieces[0].Image                                // 单屏：不复制一遍
            : Compose(area, pieces);

        return withCursor ? WithCursor(result, area) : result;
    }

    /// <summary>把当前鼠标指针叠进画面（取不到光标就原样返回）。</summary>
    public static BitmapSource WithCursor(BitmapSource image, Int32Rect area)
    {
        try
        {
            var shape = CursorCapture.TryRead(out var position);
            return CursorCapture.Apply(image, area, shape, position);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.ScreenShot", "叠加鼠标指针失败：" + ex.Message);
            return image;
        }
    }

    /// <summary>把逐块画面按物理坐标贴进一张 Bgra32 位图（纯像素搬运，不走渲染栈）。</summary>
    private static BitmapSource Compose(Int32Rect area, List<(Int32Rect Rect, BitmapSource Image)> pieces)
    {
        int stride = area.Width * 4;
        var pixels = new byte[stride * area.Height];

        foreach (var (rect, image) in pieces)
        {
            // 只认 Bgra32：ToBitmapSource 给的就是它，万一换了抓帧实现就在这里转一次
            BitmapSource source = image.Format == PixelFormats.Bgra32
                ? image
                : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);

            int pieceStride = rect.Width * 4;
            var buffer = new byte[pieceStride * rect.Height];
            source.CopyPixels(buffer, pieceStride, 0);

            int offsetX = (rect.X - area.X) * 4;
            int offsetY = rect.Y - area.Y;
            for (int y = 0; y < rect.Height; y++)
                Buffer.BlockCopy(buffer, y * pieceStride, pixels, (offsetY + y) * stride + offsetX, pieceStride);
        }

        var composed = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        composed.Freeze();
        return composed;
    }

    /// <summary>区域中心所在显示器的 DPI 缩放比（窗口 / 贴图换算 DIP 用）；取不到按 100%。</summary>
    public static double ScaleOf(Int32Rect area)
    {
        var rect = ToRectangle(area);
        var (sx, _) = ScreenPickerWindow.MonitorScale(rect);
        return sx > 0 ? sx : 1;
    }

    /// <summary>
    /// 实时贴图的一帧：抓源窗口**整窗**，裁到 <paramref name="area"/> 那块再贴进同尺寸的画布
    /// （窗口只露一半就只画一半，完全挪开就整张透明）。窗口关了 / 抓不到返回 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 画布尺寸永远是选区那块矩形，所以贴图窗口的尺寸 / 位置一拍都不变；
    /// 裁剪与偏移由 <see cref="PinLive.Intersect"/> 算（纯函数，<c>--selftest</c> 直接断言）。
    /// </remarks>
    public static BitmapSource? CaptureWindow(IntPtr hwnd, Int32Rect area)
    {
        if (hwnd == IntPtr.Zero || area.Width <= 0 || area.Height <= 0) return null;
        if (!Win32.GetWindowRect(hwnd, out var rect)) return null;

        var windowRect = new Int32Rect(rect.Left, rect.Top,
            Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
        if (windowRect.Width <= 0 || windowRect.Height <= 0) return null;

        BitmapSource window;
        try
        {
            using var bitmap = ScreenCapture.CaptureWindow(hwnd);
            window = ScreenPicker.ToBitmapSource(bitmap);
        }
        catch
        {
            // 最小化 / 正被销毁 / 提权窗口：这一拍没有内容，调用方保留上一帧
            return null;
        }

        int stride = area.Width * 4;
        var canvas = new byte[stride * area.Height];          // 默认全透明（Bgra32）

        if (PinLive.Intersect(windowRect, area) is LiveCrop crop)
        {
            BitmapSource source = window.Format == PixelFormats.Bgra32
                ? window
                : new FormatConvertedBitmap(window, PixelFormats.Bgra32, null, 0);

            int sourceStride = crop.Source.Width * 4;
            var buffer = new byte[sourceStride * crop.Source.Height];
            source.CopyPixels(crop.Source, buffer, sourceStride, 0);

            for (int y = 0; y < crop.Source.Height; y++)
                Buffer.BlockCopy(buffer, y * sourceStride, canvas,
                    (crop.Target.Y + y) * stride + crop.Target.X * 4, sourceStride);
        }

        var composed = BitmapSource.Create(area.Width, area.Height, 96, 96,
            PixelFormats.Bgra32, null, canvas, stride);
        composed.Freeze();
        return composed;
    }

    /// <summary>
    /// 长截图的一帧：**优先抓屏幕上那块选区**，抓不到再从目标窗口的 <c>PrintWindow</c> 里裁。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 长截图期间覆盖层是透明壳（<c>Root.Background = Transparent</c>、冻结画面收起），选区里看到的
    /// 就是页面本身；屏幕抓取拿到的是**真正当前的画面**，而且不要求选区整块落在某个窗口里
    /// （框到窗口边缘也能截）。snow-shot 的滚动抓帧同样是对「屏幕上的选区」开流，不是对窗口。
    /// </para>
    /// <para>
    /// 屏幕抓取只允许在 <paramref name="allowScreen"/> 为 true 时走：进入长截图时先用
    /// <see cref="ScrollCaptureShield"/> 把覆盖层（侧边预览面板 / 描边 / 提示）和本进程其他可见窗口
    /// 设成 <c>WDA_EXCLUDEFROMCAPTURE</c>，保证屏幕帧里只有目标窗口内容；系统不支持排除窗口时
    /// 传 false，直接走 <c>PrintWindow</c>，绝不抓带自己浮层的屏幕帧。
    /// </para>
    /// <para>
    /// 屏幕这一帧是纯白 / 纯黑 / 全透明（真的空白，或者选区落在了没窗户的桌面上）时，才退回
    /// <c>PrintWindow</c>：它对 UWP / 硬件加速窗口常常就画一张白纸，但屏幕被别的置顶窗挡住时
    /// 它是唯一能拿到内容的路径。这条路径要求选区整块落在窗口里，否则不接（返回 <c>null</c>）。
    /// </para>
    /// <para>
    /// 窗口最小化 / 关掉 / 抓不到、且屏幕也没内容时返回 <c>null</c>，调用方跳过这一帧。
    /// </para>
    /// </remarks>
    public static BitmapSource? CaptureRegion(IntPtr hwnd, Int32Rect area, bool allowScreen)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;

        // ① 屏幕：不依赖窗口矩形，透明壳下面就是页面（已用抓帧保护排除自己的窗口）。
        if (allowScreen)
        {
            try
            {
                using var screen = ScreenCapture.Capture(area.X, area.Y, area.Width, area.Height);
                var shot = ScreenPicker.ToBitmapSource(screen);
                shot.Freeze();
                if (!LooksBlank(shot)) return shot;
            }
            catch (Exception ex)
            {
                LogMiss("屏幕抓取失败：" + ex.Message);
            }
        }

        // ② PrintWindow 兜底：屏幕上是空白（被挡住 / 选区跨到桌面），或不能保证屏幕帧干净时才走。
        if (hwnd == IntPtr.Zero) return null;
        if (!Win32.IsWindow(hwnd)) { LogMiss("窗口不见了"); return null; }
        if (Win32.IsIconic(hwnd)) { LogMiss("窗口最小化了"); return null; }
        if (!Win32.GetWindowRect(hwnd, out var rect)) { LogMiss("读不到窗口矩形"); return null; }

        var windowRect = new Int32Rect(rect.Left, rect.Top,
            Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
        if (windowRect.Width <= 0 || windowRect.Height <= 0) { LogMiss("窗口没有可见尺寸"); return null; }

        if (PinLive.Intersect(windowRect, area) is not LiveCrop crop)
        {
            LogMiss($"选区不在窗口里：窗口 {windowRect.X},{windowRect.Y} {windowRect.Width}×{windowRect.Height}，" +
                    $"选区 {area.X},{area.Y} {area.Width}×{area.Height}");
            return null;
        }

        if (crop.Source.Width != area.Width || crop.Source.Height != area.Height)
        {
            LogMiss($"选区跨出了窗口：裁到 {crop.Source.Width}×{crop.Source.Height}，选区 {area.Width}×{area.Height}");
            return null;
        }

        try
        {
            using var bitmap = ScreenCapture.CaptureWindow(hwnd);
            var window = ScreenPicker.ToBitmapSource(bitmap);
            BitmapSource source = window.Format == PixelFormats.Bgra32
                ? window
                : new FormatConvertedBitmap(window, PixelFormats.Bgra32, null, 0);

            var frame = new CroppedBitmap(source, crop.Source);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            LogMiss("PrintWindow 失败：" + ex.Message);
            return null;
        }
    }

    private static long _captureMissLoggedTick;

    /// <summary>抓帧被拒（几何 / 状态）最多每 5 秒记一次：连续抓帧每帧都失败，别把日志刷爆。</summary>
    private static void LogMiss(string why)
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _captureMissLoggedTick);
        if (now - last < 5000) return;
        if (Interlocked.CompareExchange(ref _captureMissLoggedTick, now, last) != last) return;
        AppLog.Warn("CapturePro.Scroll", "抓帧被拒：" + why);
    }

    /// <summary>
    /// 整帧是**同一种颜色**、而且这种颜色接近纯白 / 纯黑 / 全透明 —— 也就是「没画出来」，
    /// 而不是「一页内容恰好很素」。
    /// </summary>
    /// <remarks>
    /// <c>PrintWindow</c> 对 UWP / 硬件加速窗口常常只画一张白纸（照片 / 设置 / 商店这类
    /// ApplicationFrameWindow 实测九成以上是纯白）；纯黑 / 全透明也是同一类失败。
    /// 只判「均匀」不够：深色主题整页、大面积留白的页面都可能取样点几乎同色，
    /// 那会把真实画面误判成空白、退回更旧的 <c>PrintWindow</c> 帧。
    /// </remarks>
    internal static bool LooksBlank(BitmapSource frame)
    {
        BitmapSource source = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        int width = source.PixelWidth, height = source.PixelHeight;
        if (width < 2 || height < 2) return true;

        int stride = width * 4;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(stride * height);
        try
        {
            source.CopyPixels(buffer, stride, 0);

            const int grid = 24;
            int first = -1;
            int minB = 255, minG = 255, minR = 255;
            int maxB = 0, maxG = 0, maxR = 0;
            for (int gy = 0; gy < grid; gy++)
            {
                int y = Math.Min(height - 1, gy * height / grid);
                for (int gx = 0; gx < grid; gx++)
                {
                    int x = Math.Min(width - 1, gx * width / grid);
                    int i = y * stride + x * 4;
                    if (first < 0) first = i;

                    byte b = buffer[i], g = buffer[i + 1], r = buffer[i + 2];
                    if (b < minB) minB = b;
                    if (g < minG) minG = g;
                    if (r < minR) minR = r;
                    if (b > maxB) maxB = b;
                    if (g > maxG) maxG = g;
                    if (r > maxR) maxR = r;
                }
            }

            // 容一点点渲染噪声：同一种底色的页面差值都在个位数
            const int tolerance = 6;
            if (maxB - minB > tolerance || maxG - minG > tolerance || maxR - minR > tolerance)
                return false;

            // 均匀，但只有接近纯白 / 纯黑 / 全透明才算「没画出来」。
            int alpha = buffer[first + 3];
            int luminance = (buffer[first + 2] * 299 + buffer[first + 1] * 587 + buffer[first] * 114) / 1000;
            return alpha <= 8 || luminance >= 244 || luminance <= 12;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>物理矩形 → <see cref="System.Drawing.Rectangle"/>（窗口探测那套 API 用它）。</summary>
    public static System.Drawing.Rectangle ToRectangle(Int32Rect rect) =>
        new(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height));

    private static bool Same(Int32Rect a, Int32Rect b) =>
        a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height;
}
