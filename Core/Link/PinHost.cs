using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using LTools.Features.CapturePro;
using LTools.Native;
using LTools.Views.CapturePro;

namespace LTools.Core.Link;

/// <summary>
/// 贴图的**宿主侧**：动作要在屏幕上贴一张图，窗口本身只能在宿主里建（<c>docs/architecture.md</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 落点与缩放都走贴图窗口既有能力：给了 <see cref="PinImageRequest.X"/> / <see cref="PinImageRequest.Y"/>
/// 就是「左上角 = 这个物理坐标、显示尺寸 = 原图像素 × 缩放」；留空就是「光标所在显示器工作区居中、
/// 装不下自动缩小」，与「贴剪贴板 / 贴文件」同一个出场函数（<see cref="CapturePinManager"/>）。
/// </para>
/// <para>
/// 回复里是窗口的**实际**屏幕矩形（<c>GetWindowRect</c>），不是请求里那份推算：多屏与混合 DPI 下
/// 推算会差几个像素，调用方要拿它做后续点击 / 截图就得是真实的。
/// </para>
/// </remarks>
internal static class PinHost
{
    /// <summary>处理一条贴图请求；不是贴图方法时返回 null（调用方回「未知命令」）。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request) => request.Method switch
    {
        LinkMethods.PinImage => ImageAsync(request),
        _ => null,
    };

    private static async Task<LinkMessage> ImageAsync(LinkMessage request)
    {
        PinImageRequest? req = request.Read<PinImageRequest>();
        if (req == null || string.IsNullOrWhiteSpace(req.Path))
            return LinkMessage.Response(request, new PinImageReply(false, 0, 0, 0, 0, "缺少图片路径"));

        var done = new TaskCompletionSource<PinImageReply>(TaskCreationOptions.RunContinuationsAsynchronously);

        // 建窗口、量尺寸都要在 UI 线程上做；结果（含失败原因）原样带回链路。
        Ui.Post(() =>
        {
            try { done.TrySetResult(Show(req)); }
            catch (Exception ex) { done.TrySetResult(new PinImageReply(false, 0, 0, 0, 0, ex.Message)); }
        });

        return LinkMessage.Response(request, await done.Task.ConfigureAwait(false));
    }

    private static PinImageReply Show(PinImageRequest req)
    {
        BitmapSource? image = CaptureCatalog.LoadImage(req.Path);
        if (image == null)
            return new PinImageReply(false, 0, 0, 0, 0, "图片读不出来：" + req.Path);

        double screenScale = PinClipboard.ScreenScale();
        CapturePinWindow pin;
        if (req.X is int x && req.Y is int y)
        {
            // 指定落点：贴图画布按原图像素建（贴图窗口的内容区就是图片那块），
            // 再按缩放改窗口大小、把左上角钉回请求的物理坐标。
            double zoom = PinMath.ClampZoom(req.Scale is > 0 ? req.Scale.Value : 1);
            var area = new Int32Rect(x, y, image.PixelWidth, image.PixelHeight);
            double ownScale = ScreenShot.ScaleOf(area);
            if (!(ownScale > 0)) ownScale = screenScale > 0 ? screenScale : 1;

            pin = CapturePinManager.Pin(image, area, PinStore.SourceFiles);
            if (Math.Abs(zoom - 1) > 0.001) pin.SetZoom(zoom);
            pin.Left = x / ownScale;
            pin.Top = y / ownScale;
        }
        else
        {
            // 居中：沿用「贴文件」的出场（工作区居中，装不下等比缩小）；显式给了缩放就按它覆盖。
            Rect workArea = PinClipboard.WorkAreaDip(screenScale);
            pin = CapturePinManager.PinClipboardImage(image, screenScale, workArea, PinStore.SourceFiles);
            if (req.Scale is > 0) pin.SetZoom(req.Scale.Value);
        }

        pin.UpdateLayout();
        IntPtr hwnd = new WindowInteropHelper(pin).Handle;
        if (hwnd != IntPtr.Zero && Win32.GetWindowRect(hwnd, out Win32.Rect rect))
            return new PinImageReply(true, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, null);

        // 句柄还没建好（极少见）：按窗口的 DIP 几何换算，别把这一张贴图报成失败。
        return new PinImageReply(true,
            (int)Math.Round(pin.Left * screenScale), (int)Math.Round(pin.Top * screenScale),
            (int)Math.Round(pin.Width * screenScale), (int)Math.Round(pin.Height * screenScale), null);
    }
}
