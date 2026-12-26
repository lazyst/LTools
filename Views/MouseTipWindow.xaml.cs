using System;
using System.Windows;
using LTools.Core;
using LTools.Native;

namespace LTools.Views;

/// <summary>跟随鼠标右下角的轻量提示文本框（替代系统托盘气球）。
/// 无边框置顶 + 白底深色字（与角落提示卡片同一份 TipCard 样式）；按光标位置自动避开屏幕边缘。</summary>
public partial class MouseTipWindow : Window
{
    public MouseTipWindow()
    {
        InitializeComponent();
        ShowActivated = false;
        DpiChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) PlaceNearCursor(); }));
        };
    }

    /// <summary>设置文本（支持 \n 换行）。</summary>
    public void SetText(string text) => TipText.Text = text;

    /// <summary>
    /// 定位到光标右下角，避开屏幕边缘。
    /// 目标显示器与有效 DPI 按光标物理点实时查询（<see cref="Screens.At"/>），
    /// 物理 → DIP 只用该显示器自己的 <see cref="ScreenGeometry.Scale"/>，不再信任窗口旧
    /// <c>TransformFromDevice</c>。落点算法只有 <see cref="HintPlacement.Place"/> 一份。
    /// </summary>
    public void PlaceNearCursor()
    {
        if (!Win32.GetCursorPos(out var pt)) return;

        ScreenGeometry? screen = Screens.At(pt.X, pt.Y);
        if (screen == null) return;

        double scale = screen.Scale;
        double cx = pt.X / scale;
        double cy = pt.Y / scale;
        double w = ActualWidth > 0 ? ActualWidth : 200; // DIP
        double h = ActualHeight > 0 ? ActualHeight : 32;

        // 卡片样式自带 Margin，留白 / 阴影要一起算；落点按可见卡片算，再加回 Margin。
        Thickness pad = Card.Margin;
        var cardSize = new Size(Math.Max(1, w - pad.Left - pad.Right),
            Math.Max(1, h - pad.Top - pad.Bottom));

        Rect box = HintPlacement.Place(new Point(cx, cy), cardSize, screen.WorkAreaDip);
        double leftDip = box.X - pad.Left;
        double topDip = box.Y - pad.Top;
        Left = leftDip;
        Top = topDip;

        // 复用窗口隐藏期间的 HwndSource DPI 可能落后；按目标显示器物理矩形钉一次，跨屏不闪不偏。
        WindowPlacement.ApplyPhysical(this, new Int32Rect(
            (int)Math.Round(leftDip * scale),
            (int)Math.Round(topDip * scale),
            Math.Max(1, (int)Math.Round(w * scale)),
            Math.Max(1, (int)Math.Round(h * scale))));
    }
}
