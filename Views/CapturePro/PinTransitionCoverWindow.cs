using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Native;

namespace LTools.Views.CapturePro;

/// <summary>
/// 缩略图过渡收尾用的临时遮罩窗：主窗口一次性提交最终几何时，WPF 分层窗会在下一帧才把
/// 新局部坐标的表面刷上去，中间会露一帧透明洞。这里先用最终帧快照盖住最终矩形，
/// 等主窗口画稳再收起。只短暂存在：不抢焦点、鼠标穿透，永远跟着贴图同置顶层级。
/// </summary>
internal sealed class PinTransitionCoverWindow : Window
{
    private readonly Image _image;
    private IntPtr _hwnd;

    public PinTransitionCoverWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsTabStop = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = true;

        _image = new Image
        {
            IsHitTestVisible = false,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        Content = _image;

        SourceInitialized += (_, _) =>
        {
            _hwnd = OverlayShell.MakeNonActivating(this, excludeFromCapture: false);
            if (_hwnd == IntPtr.Zero) return;
            long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GwlExstyle).ToInt64();
            Win32.SetWindowLongPtr(_hwnd, Win32.GwlExstyle, (IntPtr)(ex | Win32.WsExTransparent));
        };
    }

    /// <summary>放到最终矩形上，内容为最终帧快照；插到贴图窗口下面（贴图透明时透出它）。</summary>
    public void ShowUnder(Window pin, Rect target, BitmapSource snapshot)
    {
        _image.Source = snapshot;
        _image.Width = Math.Max(1, target.Width);
        _image.Height = Math.Max(1, target.Height);
        Left = target.X;
        Top = target.Y;
        Width = Math.Max(1, target.Width);
        Height = Math.Max(1, target.Height);
        if (Topmost != pin.Topmost) Topmost = pin.Topmost;
        if (!IsVisible) Show();
        UpdateLayout();
        Place(new WindowInteropHelper(pin).Handle);
    }

    /// <summary>跟着贴图挪 / 重插到它下面（<paramref name="above"/> = 贴图句柄）。</summary>
    public void Place(IntPtr above)
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;
        Win32.SetWindowPos(_hwnd, above == IntPtr.Zero ? Win32.HwndTopmost : above,
            0, 0, 0, 0, Win32.SwpNomove | Win32.SwpNosize | Win32.SwpNoactivate);
    }

    public void HideCover()
    {
        if (IsVisible) Hide();
    }
}
