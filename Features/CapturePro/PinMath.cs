using System;
using System.Collections.Generic;
using System.Windows;
using LTools.Native;

namespace LTools.Features.CapturePro;

/// <summary>
/// 贴图窗口的纯计算：缩放 / 不透明度步进、一次缩放后的框架落点与平移（<c>ZoomTo</c>）、
/// 适配比例、初始落点、局部显示的内容偏移、成组移动的位移夹取。
/// </summary>
/// <remarks>
/// 放在这里而不是窗口里，<c>--selftest</c> 才能直接断言（不用开窗口）：
/// 滚轮缩放要「光标下的那个点不动」，这条最容易写成「窗口左上角不动」。
/// </remarks>
internal static class PinMath
{
    public const double ZoomMin = 0.1;
    public const double ZoomMax = 4.0;

    public const double OpacityMin = 0.2;
    public const double OpacityMax = 1.0;

    /// <summary>滚轮一格（120）走几档；按整数倍取，免得来回滚一次回不到原值。</summary>
    private static int Steps(int delta) => delta == 0 ? 0 : Math.Max(1, (int)Math.Round(Math.Abs(delta) / 120.0));

    /// <summary>
    /// 缩放一步（<paramref name="delta"/> 为滚轮增量，正 = 放大）。
    /// </summary>
    /// <remarks>
    /// 照上游 <c>applyWheelScaleSteps</c>：滚轮在「步长的整数倍」这排档位之间跳，
    /// 不是往当前值上加减——拖边框得到 137% 时滚一格是 140%，不是 147%。
    /// <paramref name="stepPercent"/> 来自 <see cref="PinSettings.ZoomStepPercent"/>（默认 10）。
    /// </remarks>
    public static double NextZoom(double zoom, int delta, int stepPercent = PinSettings.DefaultZoomStep)
    {
        int steps = Steps(delta);
        if (steps == 0) return ClampZoom(zoom);

        int step = PinSettings.NormalizeStep(stepPercent, PinSettings.DefaultZoomStep);
        int displayed = (int)Math.Round(ClampZoom(zoom) * 100);
        bool up = delta > 0;
        double currentLevel = (double)displayed / step;
        double level = up ? Math.Floor(currentLevel) : Math.Ceiling(currentLevel);
        int target = (int)Math.Round(level * step + (up ? steps : -steps) * step);
        return ClampZoom(Math.Round(target / 100.0, 4));
    }

    /// <summary>
    /// 不透明度一步（<paramref name="delta"/> 为滚轮增量，正 = 更不透明）。
    /// 照上游 <c>handleOpacityWheel</c>：直接加减步长（百分点），夹在 20–100。
    /// </summary>
    public static double NextOpacity(double opacity, int delta, int stepPercent = PinSettings.DefaultOpacityStep)
    {
        int steps = Steps(delta);
        if (steps == 0) return ClampOpacity(opacity);

        int step = PinSettings.NormalizeStep(stepPercent, PinSettings.DefaultOpacityStep);
        int displayed = (int)Math.Round(ClampOpacity(opacity) * 100);
        int target = displayed + (delta > 0 ? steps : -steps) * step;
        return ClampOpacity(Math.Round(target / 100.0, 4));
    }

    public static double ClampZoom(double zoom) => Math.Clamp(zoom, ZoomMin, ZoomMax);

    public static double ClampOpacity(double opacity) => Math.Clamp(opacity, OpacityMin, OpacityMax);

    /// <summary>缩放显示用的整数百分比（与 <see cref="ClampZoom"/> 同口径）。</summary>
    public static int ZoomPercent(double zoom) => (int)Math.Round(ClampZoom(zoom) * 100);

    /// <summary>内容在当前缩放下的 DIP 尺寸（至少 1）。</summary>
    public static Size ContentSize(Size baseContent, double zoom)
    {
        double z = ClampZoom(zoom);
        return new Size(Math.Max(1, baseContent.Width * z), Math.Max(1, baseContent.Height * z));
    }

    /// <summary>普通贴图的窗口尺寸：内容装得下就按内容，装不下夹到工作区（超出部分靠平移看）。</summary>
    public static Size FitView(Size content, Size workArea) => new(
        Math.Max(1, Math.Min(content.Width, Math.Max(1, workArea.Width))),
        Math.Max(1, Math.Min(content.Height, Math.Max(1, workArea.Height))));

    /// <summary>
    /// 窗口允许的最大尺寸：工作区与系统最大跟踪尺寸取小（至少 1）。
    /// 系统上限传非正 / 非有限值 = 不额外限制，只按工作区夹。
    /// </summary>
    public static Size AllowedView(Size workArea, Size systemLimit)
    {
        double width = Math.Max(1, workArea.Width);
        double height = Math.Max(1, workArea.Height);
        if (systemLimit.Width > 0 && double.IsFinite(systemLimit.Width))
            width = Math.Min(width, systemLimit.Width);
        if (systemLimit.Height > 0 && double.IsFinite(systemLimit.Height))
            height = Math.Min(height, systemLimit.Height);
        return new Size(Math.Max(1, width), Math.Max(1, height));
    }

    /// <summary>把窗口左上角夹进工作区（窗口比工作区还大时贴左上，不甩出屏幕）。</summary>
    public static Point PlaceWindow(Point origin, Size view, Rect workArea)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0) return origin;
        double maxLeft = Math.Max(workArea.Left, workArea.Right - Math.Max(1, view.Width));
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - Math.Max(1, view.Height));
        return new Point(
            Math.Clamp(origin.X, workArea.Left, maxLeft),
            Math.Clamp(origin.Y, workArea.Top, maxTop));
    }

    /// <summary>菜单「适应窗口」：装不下就等比缩到工作区，装得下保持 100%（不放大）。</summary>
    public static double FitZoom(Size baseContent, Size workArea)
    {
        if (baseContent.Width <= 0 || baseContent.Height <= 0) return 1;
        if (workArea.Width <= 0 || workArea.Height <= 0) return 1;
        double fit = Math.Min(1, Math.Min(workArea.Width / baseContent.Width,
            workArea.Height / baseContent.Height));
        return ClampZoom(fit);
    }

    /// <summary>缩放后整个贴图框架的落点与平移（纯数据，自检直接断言）。</summary>
    public readonly record struct ZoomFrame(double Zoom, Point Origin, Size View, Vector Pan);

    /// <summary>
    /// 一次缩放的完整几何：窗口左上角 / 尺寸与内容平移（普通贴图窗口不超工作区、取景框尺寸不变）。
    /// 保证 <paramref name="at"/> 下的内容点（光标或中心）在屏幕上不跳；缩小到内容小于窗口时居中。
    /// </summary>
    /// <param name="origin">缩放前窗口左上角（DIP）。</param>
    /// <param name="pan">缩放前内容相对窗口的偏移（DIP）。</param>
    /// <param name="view">缩放前窗口尺寸（DIP）。</param>
    /// <param name="baseContent">100% 下的内容尺寸（DIP）。</param>
    /// <param name="maxView">普通贴图窗口的最大尺寸（工作区）。</param>
    /// <param name="fixedView">局部显示：窗口尺寸固定不跟图走。</param>
    /// <param name="workArea">工作区；窗口左上角夹在里面，不把图撑出屏幕。</param>
    public static ZoomFrame ZoomTo(
        Point origin, Vector pan, Size view, double oldZoom, double newZoom,
        Size baseContent, Point at, string? mode, Size maxView, bool fixedView, Rect? workArea = null)
    {
        double from = oldZoom > 0.0001 ? oldZoom : 1;
        double to = ClampZoom(newZoom);
        Size content = ContentSize(baseContent, to);
        Size nextView = fixedView
            ? new Size(Math.Max(1, view.Width), Math.Max(1, view.Height))
            : FitView(content, maxView);

        var (rx, ry) = Ratio(view, mode, at);
        var oldAnchor = new Point(rx * view.Width, ry * view.Height);
        var newAnchor = new Point(rx * nextView.Width, ry * nextView.Height);

        // 先按锚点算窗口该往哪挪；撞到工作区边缘就把窗口夹回去，同一屏内用平移补偿锚点
        var tentative = new Point(
            origin.X + oldAnchor.X - newAnchor.X,
            origin.Y + oldAnchor.Y - newAnchor.Y);
        Point placed = workArea is { } work ? PlaceWindow(tentative, nextView, work) : tentative;

        double anchorX = newAnchor.X + (tentative.X - placed.X);
        double anchorY = newAnchor.Y + (tentative.Y - placed.Y);
        double scale = to / from;
        var rawPan = new Vector(
            anchorX - (oldAnchor.X - pan.X) * scale,
            anchorY - (oldAnchor.Y - pan.Y) * scale);

        return new ZoomFrame(to, placed, nextView, ClampPan(rawPan, content, nextView));
    }

    /// <summary>
    /// 按贴图记录恢复普通视图：记录只存了关窗时的窗口尺寸与落点，没有单独的缩放，
    /// 所以用「100% 内容尺寸 × 缩放后的窗口 = 关窗尺寸（可能被工作区夹过）」反推缩放，
    /// 再按当前允许范围重算窗口尺寸 / 落点 / 居中平移。
    /// </summary>
    /// <param name="baseContent">100% 下的内容尺寸（DIP，图片像素 ÷ 屏幕缩放）。</param>
    /// <param name="savedWidth">记录里的窗口宽（DIP）；非正 = 没记过，按 100%。</param>
    /// <param name="savedHeight">记录里的窗口高（DIP）。</param>
    /// <param name="savedOrigin">记录里的窗口左上角（DIP）。</param>
    /// <param name="workArea">窗口所在显示器工作区（DIP）。</param>
    /// <param name="systemLimit">系统最大跟踪尺寸（DIP）；非正 = 不限。</param>
    public static ZoomFrame RestoreFrame(
        Size baseContent, double savedWidth, double savedHeight, Point savedOrigin,
        Rect workArea, Size systemLimit)
    {
        double baseW = Math.Max(1, baseContent.Width);
        double baseH = Math.Max(1, baseContent.Height);
        var allowed = AllowedView(workArea.Size, systemLimit);

        double zoom = 1;
        if (savedWidth >= 1 && savedHeight >= 1)
        {
            bool widthUncapped = savedWidth < allowed.Width - 0.5;
            bool heightUncapped = savedHeight < allowed.Height - 0.5;

            // 被工作区夹住的那个轴不能拿来反推缩放：用没被夹的轴；两个都被夹时取能撑满两者的最小缩放。
            if (heightUncapped) zoom = savedHeight / baseH;
            else if (widthUncapped) zoom = savedWidth / baseW;
            else zoom = Math.Max(savedWidth / baseW, savedHeight / baseH);
        }

        zoom = ClampZoom(zoom);
        Size content = ContentSize(new Size(baseW, baseH), zoom);
        Size view = FitView(content, allowed);
        Point origin = double.IsFinite(savedOrigin.X) && double.IsFinite(savedOrigin.Y)
            ? PlaceWindow(savedOrigin, view, workArea)
            : PlaceWindow(default, view, workArea);
        return new ZoomFrame(zoom, origin, view, CenterPan(content, view));
    }

    /// <summary>
    /// 缩放后窗口左上角该放哪：让窗口里 <paramref name="at"/> 那个点（DIP）缩放前后**落在同一处屏幕位置**。
    /// 没有它的话滚轮缩放会「窗口左上角不动」，光标下的内容跟着跑。
    /// </summary>
    public static Point AnchoredOrigin(Point origin, Size oldSize, Size newSize, Point at) =>
        AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomMousePosition);

    /// <summary>
    /// 按滚轮锚点设置缩放：<c>mouse_position</c> 用光标在窗口里的比例，
    /// 四角 / 中心用固定比例（照上游 <c>scaleAnchorFromSetting</c>）。
    /// </summary>
    public static Point AnchoredOrigin(Point origin, Size oldSize, Size newSize, Point at, string? mode)
    {
        var (rx, ry) = Ratio(oldSize, mode, at);
        return new Point(
            origin.X + rx * (oldSize.Width - newSize.Width),
            origin.Y + ry * (oldSize.Height - newSize.Height));
    }

    /// <summary>某个滚轮锚点在窗口里的实际位置（取景框里当缩放锚点用）。</summary>
    public static Point AnchorPoint(Size size, string? mode, Point at)
    {
        var (rx, ry) = Ratio(size, mode, at);
        return new Point(rx * size.Width, ry * size.Height);
    }

    private static (double X, double Y) Ratio(Size size, string? mode, Point at)
    {
        var (rx, ry) = PinSettings.AnchorRatio(mode);
        if (!double.IsNaN(rx)) return (rx, ry);

        rx = size.Width > 0.5 ? Math.Clamp(at.X / size.Width, 0, 1) : 0.5;
        ry = size.Height > 0.5 ? Math.Clamp(at.Y / size.Height, 0, 1) : 0.5;
        return (rx, ry);
    }

    /// <summary>
    /// 贴图刚出现时放在哪：正好盖住截图的那块区域（屏幕物理像素 → DIP）。
    /// 100% 缩放时用户看到的和刚才截下来的一模一样。
    /// </summary>
    public static Rect PlaceAt(Rect physicalArea, double scale)
    {
        double s = scale > 0 ? scale : 1;
        return new Rect(physicalArea.X / s, physicalArea.Y / s,
            Math.Max(1, physicalArea.Width / s), Math.Max(1, physicalArea.Height / s));
    }

    // ============ 局部显示（放大后只露一块） ============

    /// <summary>拖动 / 成组移动时至少留多少 DIP 在桌面里（拖出去就找不回来了）。</summary>
    public const double KeepVisible = 40;

    /// <summary>虚拟桌面（DIP）：其它按 DIP 夹取的调用方用的边界（多屏时可能为负）。实时按显示器枚举计算。</summary>
    public static Rect VirtualDesktop => Screens.VirtualDesktopDip();

    /// <summary>虚拟桌面并集（物理像素）：物理像素拖动 / 穿透栏移动的边界（多屏时可能为负）。实时按显示器枚举计算。</summary>
    public static Rect VirtualDesktopPhysical
    {
        get
        {
            Int32Rect bounds = Screens.VirtualDesktopBounds();
            return bounds.Width > 0 && bounds.Height > 0
                ? new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height)
                : Rect.Empty;
        }
    }

    /// <summary>
    /// 成组移动的可见留白换算成物理像素：<see cref="KeepVisible"/> DIP × 光标所在显示器的有效缩放。
    /// 100% 屏上正好是 40 像素（与 DIP 口径一致）；缩放无效按 100% 算。
    /// </summary>
    public static double KeepVisiblePixels(double scale) => KeepVisible * (scale > 0 ? scale : 1);

    /// <summary>
    /// 物理像素长度折成 DIP（按所在显示器的有效缩放；缩放无效按 100%）。
    /// 多选的 4 DIP 位移门槛与抖动的 48 DIP 识别门槛都用它从物理位移折算，100% 屏上与原先一致。
    /// </summary>
    public static double DipFromPixels(double pixels, double scale) => pixels / (scale > 0 ? scale : 1);

    /// <summary>物理点所在显示器的实时有效缩放（96 DPI = 1）；读不到显示器按 1。</summary>
    public static double ScaleAt(Point physical)
    {
        ScreenGeometry? screen = Screens.At((int)Math.Round(physical.X), (int)Math.Round(physical.Y));
        return screen != null && screen.Scale > 0 ? screen.Scale : 1;
    }

    /// <summary>
    /// 局部显示里内容的偏移夹紧：内容比取景框大就限制在「始终盖住取景框」的范围里（不露出空白），
    /// 比取景框小就居中（否则缩小时内容贴在左上角，看着像画歪了）。
    /// </summary>
    public static Vector ClampPan(Vector pan, Size content, Size view)
        => new(ClampAxis(pan.X, content.Width, view.Width), ClampAxis(pan.Y, content.Height, view.Height));

    private static double ClampAxis(double pan, double content, double view)
    {
        if (content <= 0) return 0;
        if (content <= view) return (view - content) / 2;
        return Math.Clamp(pan, view - content, 0);
    }

    /// <summary>刚进局部显示时看哪一块：内容比取景框大就先居中。</summary>
    public static Vector CenterPan(Size content, Size view)
        => ClampPan(new Vector((view.Width - content.Width) / 2, (view.Height - content.Height) / 2), content, view);

    /// <summary>
    /// 局部显示里换缩放：让窗口里 <paramref name="anchor"/> 那个点（取景框坐标）下的内容不跑。
    /// 与 <see cref="AnchoredOrigin"/> 是同一件事的两个坐标空间——那边挪窗口，这边挪内容。
    /// </summary>
    public static Vector ZoomAnchoredPan(Vector pan, Point anchor, double oldZoom, double newZoom)
    {
        if (oldZoom <= 0.0001) return pan;
        double px = (anchor.X - pan.X) / oldZoom;      // 锚点下的内容坐标（未缩放）
        double py = (anchor.Y - pan.Y) / oldZoom;
        return new Vector(anchor.X - px * newZoom, anchor.Y - py * newZoom);
    }

    /// <summary>局部显示的取景框尺寸：不超过内容，也不超过桌面（内容只有一小块时窗口不该比图还大）。</summary>
    public static Size ViewportSize(Size content, Rect desktop)
        => new(Math.Max(1, Math.Min(content.Width, Math.Max(1, desktop.Width))),
               Math.Max(1, Math.Min(content.Height, Math.Max(1, desktop.Height))));

    // ============ 缩略图模式 ============

    /// <summary>缩略图模式的窗口边长（DIP）：一个固定的小方块，内容等比缩进去（照 Snow Shot 的 83px）。</summary>
    public const double ThumbnailSide = 83;

    /// <summary>正常 ↔ 缩略图过渡时长（毫秒）：按渲染帧同步推进，缓入缓出约 12 帧。</summary>
    public const int ThumbnailTransitionMs = 200;

    /// <summary>一次正常 / 缩略图形态的窗口框与内容框（Window 屏幕 DIP；Shot 窗口内 DIP）。</summary>
    public readonly record struct ThumbnailFrame(Rect Window, Rect Shot);

    /// <summary>过渡层用一个 2D 缩放 + 平移矩阵映射到固定宿主窗口里（只含 0/非 0 对角项）。</summary>
    public readonly record struct ThumbnailMatrix(double ScaleX, double ScaleY, double OffsetX, double OffsetY);

    /// <summary>正常 ↔ 缩略图过渡的缓动（与收顶部同一套 InOutCubic）。</summary>
    public static double ThumbnailEase(double progress) => PinHideToTop.EaseInOutCubic(progress);

    /// <summary>过渡期间固定宿主窗口要盖住的范围：起止两帧窗口框的并集（中间帧落在并集里）。</summary>
    public static Rect ThumbnailHost(Rect fromWindow, Rect toWindow) => Rect.Union(fromWindow, toWindow);

    /// <summary>
    /// 缩略图里的图像框：在 <paramref name="view"/> 里**等比完整**放下整张图并水平 / 垂直居中，
    /// 四边留白相等（返回的是窗口内坐标；宽高保持源图比例）。
    /// </summary>
    public static Rect ThumbnailShotRect(Size content, Size view)
    {
        double cw = content.Width > 0.0001 ? content.Width : 1;
        double ch = content.Height > 0.0001 ? content.Height : 1;
        double vw = Math.Max(1, view.Width);
        double vh = Math.Max(1, view.Height);
        double scale = Math.Min(vw / cw, vh / ch);
        double w = Math.Max(0.0001, cw * scale);
        double h = Math.Max(0.0001, ch * scale);
        return new Rect((vw - w) / 2, (vh - h) / 2, w, h);
    }

    /// <summary>
    /// 进入缩略图的目标框：窗口变成 <paramref name="side"/> 方块、以 <paramref name="anchorCenter"/> 为中心
    /// （靠边时夹进工作区）；图像在方块里等比完整居中。
    /// </summary>
    public static ThumbnailFrame ThumbnailTarget(Size content, Rect workArea, Point anchorCenter,
        double side = ThumbnailSide)
    {
        double s = Math.Max(1, side);
        var view = new Size(s, s);
        Point origin = PlaceWindow(new Point(anchorCenter.X - s / 2, anchorCenter.Y - s / 2), view, workArea);
        Rect window = new(origin, view);
        return new ThumbnailFrame(window, ThumbnailShotRect(content, view));
    }

    /// <summary>
    /// 退出缩略图的目标框：回到普通贴图视图（按工作区夹窗口、内容居中），以传入的缩略图中心展开；
    /// 与 <see cref="FitView"/> + <see cref="CenterPan"/> 的最终态一致。
    /// </summary>
    public static ThumbnailFrame NormalTarget(Size content, Size allowed, Rect workArea, Point anchorCenter)
    {
        Size view = FitView(content, allowed);
        Point origin = PlaceWindow(new Point(anchorCenter.X - view.Width / 2, anchorCenter.Y - view.Height / 2),
            view, workArea);
        Vector pan = CenterPan(content, view);
        return new ThumbnailFrame(new Rect(origin, view),
            new Rect(pan.X, pan.Y, Math.Max(0.0001, content.Width), Math.Max(0.0001, content.Height)));
    }

    /// <summary>过渡中间帧：窗口框与图像框各自线性插值（调用方先做缓动；端点就是起止态）。</summary>
    public static ThumbnailFrame InterpolateThumbnailFrame(ThumbnailFrame from, ThumbnailFrame to, double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        return new ThumbnailFrame(LerpRect(from.Window, to.Window, t), LerpRect(from.Shot, to.Shot, t));
    }

    /// <summary>
    /// 固定宿主窗口里的「窗口层」矩阵：把基准普通视图大小的表面（局部 0..baseSize）
    /// 映射到当前帧窗口在宿主里的位置与大小。
    /// </summary>
    public static ThumbnailMatrix ThumbnailSurfaceMatrix(Size baseSize, Rect host, Rect window)
    {
        double bw = Math.Max(0.0001, baseSize.Width);
        double bh = Math.Max(0.0001, baseSize.Height);
        return new ThumbnailMatrix(
            Math.Max(0.0001, window.Width) / bw,
            Math.Max(0.0001, window.Height) / bh,
            window.X - host.X,
            window.Y - host.Y);
    }

    /// <summary>
    /// 固定宿主窗口里的「图像层」矩阵：基准表面里整张图按内容尺寸铺满，
    /// 经过 <see cref="ThumbnailSurfaceMatrix"/> 之后正好落在当前帧的屏幕图像框上
    /// （窗口非等比变化时图像仍按自己的宽高走，不被窗口压扁 / 拉长）。
    /// </summary>
    public static ThumbnailMatrix ThumbnailShotMatrix(
        Size content, Size baseSize, Rect host, Rect window, Rect shot)
    {
        var surface = ThumbnailSurfaceMatrix(baseSize, host, window);
        double cw = Math.Max(0.0001, content.Width);
        double ch = Math.Max(0.0001, content.Height);
        double lx = shot.X / surface.ScaleX;
        double ly = shot.Y / surface.ScaleY;
        double lw = Math.Max(0.0001, shot.Width) / surface.ScaleX;
        double lh = Math.Max(0.0001, shot.Height) / surface.ScaleY;
        return new ThumbnailMatrix(lw / cw, lh / ch, lx, ly);
    }

    private static Rect LerpRect(Rect a, Rect b, double t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Width + (b.Width - a.Width) * t,
        a.Height + (b.Height - a.Height) * t);

    /// <summary>
    /// 悬停按钮（✕）在小窗口里会盖住内容：窗口小于这个尺寸就干脆不显示，
    /// 出口仍留着（双击 / 右键菜单）。
    /// </summary>
    public const double HoverButtonMinSide = 56;

    /// <summary>这个尺寸的贴图要不要在悬停时显示右上角的按钮（缩略图里一律不显示：会盖住内容）。</summary>
    public static bool ShowsHoverButtons(double width, double height, bool thumbnail) =>
        !thumbnail && width >= HoverButtonMinSide && height >= HoverButtonMinSide;


    // ============ 抖动提醒（贴到重复内容时） ============

    /// <summary>抖动一次的时长（毫秒，照上游 <c>shakeForAttention</c> 的 300）。</summary>
    public const int ShakeDurationMs = 300;

    /// <summary>抖动幅度（DIP）：上游是 6 × 屏幕缩放，DIP 下就是 6。</summary>
    public const double ShakeAmplitude = 6;

    /// <summary>
    /// 抖动的关键帧（照上游）：1/6 拍 −1、2/6 拍 +1、3/6 拍 −0.75、4/6 拍 +0.5、5/6 拍 −0.25，
    /// 两端都是 0。返回的是**幅度倍数**（−1…1），乘 <see cref="ShakeAmplitude"/> 才是 DIP。
    /// </summary>
    private static readonly (double At, double Value)[] ShakeKeys =
    {
        (0.0, 0.0),
        (1.0 / 6.0, -1.0),
        (2.0 / 6.0, 1.0),
        (3.0 / 6.0, -0.75),
        (4.0 / 6.0, 0.5),
        (5.0 / 6.0, -0.25),
        (1.0, 0.0),
    };

    /// <summary>
    /// 抖动在 <paramref name="progress"/>（0…1）时的水平偏移（DIP）。
    /// 纯函数，<c>--selftest</c> 直接断言曲线与端点。
    /// </summary>
    public static double ShakeOffset(double progress)
    {
        if (!double.IsFinite(progress) || progress <= 0) return 0;
        if (progress >= 1) return 0;

        for (int i = 1; i < ShakeKeys.Length; i++)
        {
            var (at, value) = ShakeKeys[i];
            if (progress > at) continue;

            var (prevAt, prevValue) = ShakeKeys[i - 1];
            double span = at - prevAt;
            if (span <= 0) return value * ShakeAmplitude;
            double t = (progress - prevAt) / span;
            return (prevValue + (value - prevValue) * t) * ShakeAmplitude;
        }

        return 0;
    }

    // ============ 成组移动 ============

    /// <summary>
    /// 成组移动的位移：整组共用一个，且没有一张被推出桌面。
    /// **各自夹会把相对位置压扁**——拖到边上时有的先停、有的还在走，组就散了。
    /// 单张贴图也走这里（<paramref name="boxes"/> 只有自己那一张），夹法只有一份。
    /// </summary>
    public static Vector ConstrainGroupMove(Vector delta, IReadOnlyList<Rect> boxes, Rect desktop, double margin)
    {
        double minX = double.NegativeInfinity, maxX = double.PositiveInfinity;
        double minY = double.NegativeInfinity, maxY = double.PositiveInfinity;

        foreach (var box in boxes)
        {
            minX = Math.Max(minX, desktop.Left - box.Width + margin - box.Left);
            maxX = Math.Min(maxX, desktop.Right - margin - box.Left);
            minY = Math.Max(minY, desktop.Top - box.Height + margin - box.Top);
            maxY = Math.Min(maxY, desktop.Bottom - margin - box.Top);
        }

        // 一张都没有 → ±∞ 范围（原样放行）；某一轴比桌面还大 → 那个轴别动
        double x = minX <= maxX ? Math.Clamp(delta.X, minX, maxX) : 0;
        double y = minY <= maxY ? Math.Clamp(delta.Y, minY, maxY) : 0;
        return new Vector(x, y);
    }
}
