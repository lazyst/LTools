using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views.CapturePro;

/// <summary>
/// 贴图的显示形态：局部显示（取景框）、缩略图小方块、标注回填，以及它们共用的内容尺寸 / 偏移落地。
/// </summary>
public partial class CapturePinWindow
{
    // 正常 ↔ 缩略图过渡：固定顶层宿主窗口，只按渲染帧推进子视觉层的变换矩阵
    // （不逐帧改分层窗口尺寸 / 位置，避免透明帧闪烁；纯几何 / 缓动在 PinMath）。
    private bool _thumbAnimating;
    private readonly Stopwatch _thumbClock = new();
    private PinMath.ThumbnailFrame _thumbFrom;
    private PinMath.ThumbnailFrame _thumbTo;
    private PinMath.ThumbnailFrame _thumbCurrent;
    private Size _thumbBaseSize;              // 基准普通视图表面大小（局部坐标 0..baseSize）
    private Rect _thumbHost;                  // 过渡期间固定宿主窗口（屏幕 DIP）
    private double _thumbCornerFrom;
    private double _thumbCornerTo;
    private double _thumbCornerCurrent;
    private int _thumbGeneration;
    private bool _thumbCommitPending;
    private bool _thumbFinalFrameDone;
    private PinTransitionCoverWindow? _thumbCover;
    private Rect _thumbCoverTarget;
    private int _thumbCoverWaitFrames;
    private int _thumbCoverHideFrames;
    private bool _thumbCommitting;
    private readonly MatrixTransform _thumbSurfaceTransform = new();
    private readonly MatrixTransform _thumbShotTransform = new();

    /// <summary>正常 ↔ 缩略图过渡正在跑吗。</summary>
    internal bool ThumbnailTransitioning => _thumbAnimating;

    /// <summary>当前视觉帧（过渡中是插值帧；静止时是真实窗口框 / 图像框），供冒烟 / 探针核对。</summary>
    internal PinMath.ThumbnailFrame ThumbnailVisualFrame => _thumbAnimating ? _thumbCurrent : SteadyThumbnailFrame();

    /// <summary>当前视觉窗口框（屏幕 DIP）；过渡中不是宿主窗口的矩形。</summary>
    internal Rect ThumbnailVisualWindow => ThumbnailVisualFrame.Window;

    // ============ 局部显示 ============

    /// <summary>
    /// 开 / 关局部显示。开：窗口缩成取景框（不超过内容，也不超过工作区），内容居中；
    /// 关：窗口回到普通视图（按内容尺寸、装不下夹到工作区），内容居中。两种切换都不跳走。
    /// </summary>
    public void SetViewport(bool on)
    {
        if (_live) return;                    // 实时贴图不切取景框：窗口尺寸一变就和选区那块脱钩了
        if (on && _ocrMode) ExitOcrMode();    // 取景框里文字层拖不动也看不全：先退出文字层
        ExitHideToTop();                      // 换形态前先退出收顶部（几何要变了）
        if (_viewport == on) return;
        if (on && _thumb)
        {
            SetThumbnail(false);              // 两种特殊形态互斥
            SettleThumbnailTransition();      // 紧接着要按取景框重排几何，不播过渡
        }
        CancelThumbnailTransition();
        _viewport = on;

        var content = ContentSize;

        if (on)
        {
            Rect work = CurrentWorkArea();
            Size allowed = AllowedViewSize(work);
            var frame = PinMath.ViewportSize(content,
                new Rect(work.X, work.Y, allowed.Width, allowed.Height));
            ResizeCentered(frame);
            _pan = PinMath.CenterPan(content, new Size(Width, Height));
        }
        else
        {
            FitNormalView();
        }

        ApplyContent();
        ApplyFrame();
        ApplyCursor();
        RefreshHoverChrome();
        SyncAnnotationOverlay();       // 取景框里不铺标注覆盖层（拖动是平移内容）
    }

    /// <summary>工作区（窗口所在显示器的 DIP 矩形）。</summary>
    private Rect CurrentWorkArea() => WindowSizing.WorkAreaOf(this);

    /// <summary>当前实际显示尺寸（DIP）；布局还没量出来时退回名义 Width / Height。</summary>
    private Size ViewSize
    {
        get
        {
            double w = ActualWidth > 0.5 ? ActualWidth : Width;
            double h = ActualHeight > 0.5 ? ActualHeight : Height;
            return new Size(Math.Max(1, w), Math.Max(1, h));
        }
    }

    /// <summary>当前显示器的 DIP 换算比例（拿不到变换时退回截图的屏幕缩放）。</summary>
    private void DeviceScale(out double sx, out double sy)
    {
        sx = _scale;
        sy = _scale;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        var transform = target.TransformToDevice;
        if (transform.M11 > 0) sx = transform.M11;
        if (transform.M22 > 0) sy = transform.M22;
    }

    /// <summary>系统最大跟踪尺寸（DIP）；拿不到 / 非法时返回正无穷（只按工作区夹）。</summary>
    private Size SystemMaxView()
    {
        int width = Win32.GetSystemMetrics(Win32.SmCxMaxTrack);
        int height = Win32.GetSystemMetrics(Win32.SmCyMaxTrack);
        if (width <= 0 || height <= 0)
            return new Size(double.PositiveInfinity, double.PositiveInfinity);
        DeviceScale(out double sx, out double sy);
        return new Size(width / sx, height / sy);
    }

    /// <summary>窗口所在显示器允许的最大尺寸：工作区与系统最大跟踪尺寸取小。</summary>
    private Size AllowedViewSize(Rect work) => PinMath.AllowedView(work.Size, SystemMaxView());

    /// <summary>内容在当前缩放下的尺寸是否超过窗口（超过就可以拖动平移看别处）。</summary>
    internal bool ContentOverflow
    {
        get
        {
            var content = ContentSize;
            var view = ViewSize;
            return content.Width > view.Width + 0.5 || content.Height > view.Height + 0.5;
        }
    }

    /// <summary>
    /// 普通贴图回到「装得下就按内容、装不下就夹到允许的边界」的窗口尺寸，内容居中；
    /// 退出取景框 / 缩略图 / 换内容 / 缩放取消后都走这一处。
    /// </summary>
    private void FitNormalView()
    {
        CancelThumbnailTransition();
        var content = ContentSize;
        Rect work = CurrentWorkArea();
        var view = PinMath.FitView(content, AllowedViewSize(work));
        ResizeCentered(view);
        _pan = PinMath.CenterPan(content, new Size(Width, Height));
    }

    /// <summary>按当前窗口几何算一次缩放的框架落点（普通贴图 / 局部显示共用，见 <see cref="PinMath.ZoomTo"/>）。</summary>
    private PinMath.ZoomFrame ZoomFrameTo(double zoom, Point at, string? mode)
    {
        Rect work = CurrentWorkArea();
        Size view = ViewSize;
        return PinMath.ZoomTo(new Point(Left, Top), _pan, view, _zoom, zoom,
            new Size(_baseWidth, _baseHeight), at, mode, AllowedViewSize(work), _viewport, work);
    }

    /// <summary>把缩放结果一次落到窗口与内容上（滚轮 / 菜单 / 快捷键共用，别各写一套）。</summary>
    private void ApplyZoomFrame(PinMath.ZoomFrame frame)
    {
        SettleThumbnailTransition();
        _zoom = frame.Zoom;
        _pan = frame.Pan;
        Width = frame.View.Width;
        Height = frame.View.Height;
        Left = frame.Origin.X;
        Top = frame.Origin.Y;
        ApplyContent();
        RefreshHoverChrome();
    }

    /// <summary>改窗口尺寸但守住中心（进入 / 退出取景框、缩小到工作区里都用它）。</summary>
    private void ResizeCentered(Size size)
    {
        CancelThumbnailTransition();
        double cx = Left + Width / 2;
        double cy = Top + Height / 2;

        Width = Math.Max(1, size.Width);
        Height = Math.Max(1, size.Height);

        var box = new Rect(cx - Width / 2, cy - Height / 2, Width, Height);
        Rect work = CurrentWorkArea();
        if (work.Width > 0 && work.Height > 0 && Width <= work.Width + 0.5 && Height <= work.Height + 0.5)
        {
            // 正常形态（取景框 / 缩略图 / 退出特殊形态）：窗口整块留在工作区里
            Point placed = PinMath.PlaceWindow(new Point(box.Left, box.Top), new Size(Width, Height), work);
            Left = placed.X;
            Top = placed.Y;
            return;
        }

        // 比工作区还大（标注覆盖层临时铺满整张图）：守住中心，只保证至少一块留在这个桌面里
        Vector delta = PinMath.ConstrainGroupMove(new Vector(0, 0), new[] { box },
            PinMath.VirtualDesktop, PinMath.KeepVisible);

        Left = box.Left + delta.X;
        Top = box.Top + delta.Y;
    }

    /// <summary>把内容尺寸与偏移写到界面（缩放 / 平移 / 进出取景框 / 缩略图都只调它）。</summary>
    private void ApplyContent()
    {
        Title = $"贴图 {PinMath.ZoomPercent(_zoom)}%";

        // 文字层 / 关闭态标注覆盖层跟着同一套几何走（源图像素 × _zoom ÷ _scale，平移共用 PanTransform）
        if (_ocrMode || _annotationOverlay) ApplyOcrGeometry();

        // 圆角跟着缩放走（图里的圆角是成品图像素，窗口描边要用当前 DIP 半径）
        Frame.CornerRadius = new CornerRadius(_thumbAnimating ? _thumbCornerCurrent
            : _thumb ? 0 : _appearance.RadiusDip(_scale, _zoom));

        if (_thumbAnimating)
        {
            // 过渡中表面固定为基准普通视图布局，只靠矩阵变换缩放 / 定位（见 ApplyThumbnailVisualFrame）
            return;
        }

        if (_thumb)
        {
            // 缩略图：整张图等比完整放进方块并居中（显式尺寸 + 左上偏移，别靠 Uniform 自己塌缩）
            ApplyShotRect(PinMath.ThumbnailShotRect(ContentSize, new Size(Math.Max(1, Width), Math.Max(1, Height))));
            return;
        }

        var content = ContentSize;
        ApplyShotRect(new Rect(0, 0, content.Width, content.Height));
        PanTransform.X = _pan.X;
        PanTransform.Y = _pan.Y;
    }

    /// <summary>把图像框摆到窗口内的指定矩形（Fill 正好铺满，不靠 Image 自己等比塌缩 / 居中）。</summary>
    private void ApplyShotRect(Rect rect)
    {
        Shot.Stretch = Stretch.Fill;
        Canvas.SetLeft(Shot, rect.X);
        Canvas.SetTop(Shot, rect.Y);
        Shot.Width = Math.Max(0.0001, rect.Width);
        Shot.Height = Math.Max(0.0001, rect.Height);
        PanTransform.X = 0;
        PanTransform.Y = 0;
    }

    /// <summary>
    /// 真实窗口尺寸（actual view）和名义 Width / Height 不一致时（SizeChanged / 系统夹取）：
    /// 把名义尺寸收回到实际尺寸，并用真实 view 重夹 / 居中平移，保证内容不会露底。
    /// </summary>
    internal void SyncActualView()
    {
        if (_syncingView || _thumbAnimating) return;
        double aw = ActualWidth, ah = ActualHeight;
        if (aw < 1 || ah < 1) return;

        _syncingView = true;
        try
        {
            var actual = new Size(aw, ah);
            if (Width > aw + 0.5) Width = aw;
            if (Height > ah + 0.5) Height = ah;

            if (_thumb)
            {
                ApplyContent();              // 缩略图按当前方块尺寸重新居中（布局后实际尺寸可能差几个物理像素）
                RefreshHoverChrome();
                return;
            }

            var content = ContentSize;
            var pan = PinMath.ClampPan(_pan, content, actual);
            bool panChanged = Math.Abs(pan.X - _pan.X) > 0.01 || Math.Abs(pan.Y - _pan.Y) > 0.01;
            _pan = pan;
            if (panChanged) ApplyContent();
            RefreshHoverChrome();
        }
        finally
        {
            _syncingView = false;
        }
    }

    /// <summary>DPI / 所在显示器变化：按新工作区重夹窗口尺寸与落点，再把平移同步到新的实际 view。</summary>
    private void ReflowForDisplay()
    {
        CancelThumbnailTransition();
        SyncActualView();
        if (_live) return;

        Rect work = CurrentWorkArea();
        Size allowed = AllowedViewSize(work);
        var content = ContentSize;

        Size view;
        if (_thumb) view = new Size(PinMath.ThumbnailSide, PinMath.ThumbnailSide);
        else if (_viewport) view = PinMath.FitView(ViewSize, allowed);
        else view = PinMath.FitView(content, allowed);

        Point placed = PinMath.PlaceWindow(new Point(Left, Top), view, work);
        Width = view.Width;
        Height = view.Height;
        Left = placed.X;
        Top = placed.Y;
        _pan = PinMath.ClampPan(_pan, content, view);
        ApplyContent();
        ApplyFrame();
        RefreshHoverChrome();
        SyncActualView();
    }

    /// <summary>
    /// 按历史记录恢复普通视图：用图像原尺寸算 100% 基准，再用记录的窗口尺寸反推缩放与落点 / 平移
    /// （<see cref="PinMath.RestoreFrame"/>）；不直接改 Width / Height 留下内容与窗口错位。
    /// </summary>
    /// <param name="baseContent">100% 内容尺寸（DIP）。</param>
    /// <param name="savedWidth">记录里的窗口宽（DIP）；非正 = 没记过。</param>
    /// <param name="savedHeight">记录里的窗口高（DIP）。</param>
    /// <param name="savedOrigin">记录里的窗口左上角（DIP）。</param>
    /// <param name="hasOrigin">记录里有没有可信落点；没有就保留构造时的默认落位。</param>
    internal void RestoreGeometry(Size baseContent, double savedWidth, double savedHeight,
        Point savedOrigin, bool hasOrigin)
    {
        SettleThumbnailTransition();
        _baseWidth = Math.Max(1, baseContent.Width);
        _baseHeight = Math.Max(1, baseContent.Height);

        Rect work = PinClipboard.WorkAreaDipFor(Area, _scale);
        Point origin = hasOrigin ? savedOrigin : new Point(Left, Top);
        var frame = PinMath.RestoreFrame(new Size(_baseWidth, _baseHeight),
            savedWidth, savedHeight, origin, work, SystemMaxView());

        _zoom = frame.Zoom;
        _pan = frame.Pan;
        Width = frame.View.Width;
        Height = frame.View.Height;
        Left = frame.Origin.X;
        Top = frame.Origin.Y;
        ApplyContent();
        RefreshHoverChrome();
    }

    // ============ 缩略图模式 ============

    /// <summary>
    /// 缩略图模式：缩成一个 <see cref="PinMath.ThumbnailSide"/> 的小方块（整张图等比居中放进去），再点一次还原。
    /// 与局部显示互斥（一个是「只露一块」、一个是「整张缩小」）；开关放在右键菜单里，双击 / 快捷键也能切。
    /// 两种形态之间用 <see cref="PinMath.ThumbnailTransitionMs"/> 的平滑过渡：固定顶层窗口，
    /// 表面与图像层按渲染帧同步做矩阵缩放 / 平移（不再逐帧改分层窗口几何）。
    /// 菜单 / 快捷键 / 批量等拿不到明确点击点的入口，以当前窗口中心为缩略图中心。
    /// </summary>
    public void SetThumbnail(bool on)
    {
        if (_live && on) return;              // 缩成方块就看不见实时的内容了；退出实时之后随便切
        if (on && _ocrMode) ExitOcrMode();    // 83 DIP 的方块里读不了字，先退出文字层
        ExitHideToTop();                      // 缩略图是另一种形态：先退出收顶部
        if (_thumb == on) return;

        SetThumbnailCore(on, default, false);
    }

    /// <summary>
    /// 带落位锚点的缩略图切换：双击进入时传双击那一刻的屏幕 DIP 坐标（缩略图中心落在那里，靠边夹进工作区）；
    /// 双击还原（<paramref name="on"/> = false）忽略锚点，以当前缩略图中心展开。
    /// </summary>
    internal void SetThumbnailAt(bool on, Point screenAnchor)
    {
        if (_live && on) return;
        if (on && _ocrMode) ExitOcrMode();
        ExitHideToTop();
        if (_thumb == on) return;

        SetThumbnailCore(on, screenAnchor, true);
    }

    private void SetThumbnailCore(bool on, Point anchorCenter, bool hasAnchor)
    {
        if (on)
        {
            if (_clickThrough) SetClickThrough(false);  // 穿透态里这块方块也点不到，先退出去（照上游 setThumbnailMode）
            if (_viewport) SetViewport(false);        // 两种特殊形态互斥
        }

        bool wasAnimating = _thumbAnimating;
        var from = wasAnimating ? _thumbCurrent : SteadyThumbnailFrame();
        double normalRadius = _appearance.RadiusDip(_scale, _zoom);
        double fromCorner = _thumb ? 0 : normalRadius;

        Rect work = CurrentWorkArea();
        Size baseSize;
        PinMath.ThumbnailFrame to;
        if (on)
        {
            _thumb = true;
            Point center = anchorCenter;
            if (!hasAnchor)
            {
                var visual = wasAnimating ? _thumbCurrent.Window : from.Window;
                center = new Point(visual.X + visual.Width / 2, visual.Y + visual.Height / 2);
            }
            to = PinMath.ThumbnailTarget(ContentSize, work, center);
            baseSize = wasAnimating ? _thumbBaseSize : from.Window.Size;
        }
        else
        {
            _thumb = false;
            var visual = wasAnimating ? _thumbCurrent.Window : from.Window;
            var center = new Point(visual.X + visual.Width / 2, visual.Y + visual.Height / 2);
            to = PinMath.NormalTarget(ContentSize, AllowedViewSize(work), work, center);
            baseSize = wasAnimating ? _thumbBaseSize : to.Window.Size;
        }

        double toCorner = on ? 0 : normalRadius;
        Rect host = wasAnimating ? Rect.Union(_thumbHost, to.Window) : PinMath.ThumbnailHost(from.Window, to.Window);
        StartThumbnailTransition(from, to, baseSize, host, fromCorner, toCorner);

        ApplyChrome();
        ApplyCursor();
        RefreshHoverChrome();
        RefreshBadges();                              // 方块里不挂徽标
        SyncAnnotationOverlay();                      // 83 DIP 的方块里不铺标注覆盖层
    }

    /// <summary>当前静止形态的窗口框与窗口内图像框（过渡起点 / 终点的统一口径）。</summary>
    private PinMath.ThumbnailFrame SteadyThumbnailFrame()
    {
        var content = ContentSize;
        var window = new Rect(Left, Top, Math.Max(1, Width), Math.Max(1, Height));
        if (_thumb)
        {
            var view = new Size(window.Width, window.Height);
            return new PinMath.ThumbnailFrame(window, PinMath.ThumbnailShotRect(content, view));
        }

        return new PinMath.ThumbnailFrame(window,
            new Rect(_pan.X, _pan.Y, Math.Max(0.0001, content.Width), Math.Max(0.0001, content.Height)));
    }

    /// <summary>
    /// 开始（或改道）正常 ↔ 缩略图过渡：顶层宿主窗口固定盖住起止窗口并集，
    /// 内部表面保持普通视图布局，只由矩阵变换按渲染帧推进。
    /// </summary>
    private void StartThumbnailTransition(PinMath.ThumbnailFrame from, PinMath.ThumbnailFrame to,
        Size baseSize, Rect host, double cornerFrom, double cornerTo)
    {
        HideTransitionCover();
        StopThumbnailTransition();
        _thumbGeneration++;
        _thumbAnimating = true;
        _thumbFrom = from;
        _thumbTo = to;
        _thumbCurrent = from;
        _thumbBaseSize = baseSize;
        _thumbHost = host;
        _thumbCornerFrom = cornerFrom;
        _thumbCornerTo = cornerTo;
        _thumbCornerCurrent = cornerFrom;
        _thumbFinalFrameDone = false;

        PrepareThumbnailBaseLayout(baseSize);
        ApplyThumbnailVisualFrame(from, cornerFrom);
        CommitThumbnailHost(host);
        SyncShadow();
        CompositionTarget.Rendering += ThumbnailRenderingTick;
        _thumbClock.Restart();
    }

    /// <summary>过渡期间把表面固定成基准普通视图布局（不随帧改尺寸 / 位置）。</summary>
    private void PrepareThumbnailBaseLayout(Size baseSize)
    {
        var content = ContentSize;
        Surface.HorizontalAlignment = HorizontalAlignment.Left;
        Surface.VerticalAlignment = VerticalAlignment.Top;
        Surface.Width = Math.Max(1, baseSize.Width);
        Surface.Height = Math.Max(1, baseSize.Height);
        Surface.Margin = new Thickness(0);
        Surface.RenderTransform = _thumbSurfaceTransform;

        _thumbSurfaceTransform.Matrix = Matrix.Identity;
        _thumbShotTransform.Matrix = Matrix.Identity;
        Shot.Stretch = Stretch.Fill;
        Canvas.SetLeft(Shot, 0);
        Canvas.SetTop(Shot, 0);
        Shot.Width = Math.Max(0.0001, content.Width);
        Shot.Height = Math.Max(0.0001, content.Height);
        Shot.RenderTransform = _thumbShotTransform;
    }

    /// <summary>按显示刷新推进过渡（约 60fps，时间戳跟渲染帧走，不堆 15ms 定时器）。</summary>
    private void ThumbnailRenderingTick(object? sender, EventArgs e)
    {
        if (!_thumbAnimating) return;

        double progress = _thumbClock.Elapsed.TotalMilliseconds / PinMath.ThumbnailTransitionMs;
        if (progress >= 1)
        {
            // 先把最后一帧精确落到目标（仍在固定宿主里）。
            if (!_thumbFinalFrameDone)
            {
                _thumbFinalFrameDone = true;
                _thumbCurrent = _thumbTo;
                _thumbCornerCurrent = _thumbCornerTo;
                ApplyThumbnailVisualFrame(_thumbTo, _thumbCornerTo);
                SyncShadow();
                if (GeometryDiffers(_thumbHost, _thumbTo.Window))
                {
                    PrepareTransitionCover(_thumbTo.Window);
                    if (_thumbCover is { IsVisible: true }) _thumbCoverWaitFrames = 2;
                }
            }

            // 收尾要改真实顶层几何：先让遮罩窗把最终帧画出来并站稳两帧，再提交几何；
            // 提交动作挪到下一次普通优先级，避免在渲染回调里同步重绘出中间态。
            if (_thumbCoverWaitFrames > 0)
            {
                _thumbCoverWaitFrames--;
                return;
            }
            if (_thumbCommitPending) return;
            _thumbCommitPending = true;
            int generation = _thumbGeneration;
            CompositionTarget.Rendering -= ThumbnailRenderingTick;
            _thumbClock.Stop();
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                _thumbCommitPending = false;
                if (_thumbAnimating && _thumbGeneration == generation)
                    CompleteThumbnailTransition();
            }));
            return;
        }

        double eased = PinMath.ThumbnailEase(progress);
        _thumbCurrent = PinMath.InterpolateThumbnailFrame(_thumbFrom, _thumbTo, eased);
        double corner = _thumbCornerFrom + (_thumbCornerTo - _thumbCornerFrom) * eased;
        _thumbCornerCurrent = corner;
        ApplyThumbnailVisualFrame(_thumbCurrent, corner);
        SyncShadow();
    }

    /// <summary>
    /// 把一帧过渡落到固定表面上的两个矩阵：表面层映射窗口框，图像层单独映射图像框
    /// （窗口非等比变化时图像仍按自己的宽高走，不被压扁 / 拉长）。
    /// </summary>
    private void ApplyThumbnailVisualFrame(PinMath.ThumbnailFrame frame, double corner)
    {
        var surface = PinMath.ThumbnailSurfaceMatrix(_thumbBaseSize, _thumbHost, frame.Window);
        _thumbSurfaceTransform.Matrix = new Matrix(surface.ScaleX, 0, 0, surface.ScaleY,
            surface.OffsetX, surface.OffsetY);

        var shot = PinMath.ThumbnailShotMatrix(ContentSize, _thumbBaseSize, _thumbHost, frame.Window, frame.Shot);
        _thumbShotTransform.Matrix = new Matrix(shot.ScaleX, 0, 0, shot.ScaleY, shot.OffsetX, shot.OffsetY);

        _thumbCornerCurrent = corner;
        Frame.CornerRadius = new CornerRadius(corner);
    }

    private void StopThumbnailTransition()
    {
        if (!_thumbAnimating) return;
        CompositionTarget.Rendering -= ThumbnailRenderingTick;
        _thumbClock.Stop();
        _thumbCommitPending = false;
        _thumbAnimating = false;
    }

    /// <summary>取消过渡但不替调用方落最终态（调用方马上要按别的形态重排几何时用）。</summary>
    private void CancelThumbnailTransition()
    {
        if (!_thumbAnimating) return;
        StopThumbnailTransition();
        HideTransitionCover();
        ResetThumbnailStage();
    }

    /// <summary>恢复真实窗口直接承载内容的静态布局（消除过渡用的固定表面 / 矩阵）。</summary>
    private void ResetThumbnailStage()
    {
        _thumbSurfaceTransform.Matrix = Matrix.Identity;
        _thumbShotTransform.Matrix = Matrix.Identity;
        Surface.HorizontalAlignment = HorizontalAlignment.Stretch;
        Surface.VerticalAlignment = VerticalAlignment.Stretch;
        Surface.Width = double.NaN;
        Surface.Height = double.NaN;
        Surface.Margin = new Thickness(0);
        Surface.RenderTransform = Transform.Identity;
        Shot.RenderTransform = PanTransform;
    }

    /// <summary>过渡还没完就让调用方先拿到最终静止态（马上要拖动 / 缩放 / 切别的形态时用）。</summary>
    private void SettleThumbnailTransition()
    {
        if (_thumbAnimating) CompleteThumbnailTransition();
    }

    private void CompleteThumbnailTransition()
    {
        if (!_thumbAnimating) return;
        var to = _thumbTo;

        // 正常自动收尾时遮罩已经提前画好；提前落最终态（拖动 / 缩放打断）时先补最终帧再盖一次。
        bool coverReady = _thumbCover is { IsVisible: true } && !GeometryDiffers(_thumbCoverTarget, to.Window);
        if (!coverReady)
        {
            _thumbCurrent = to;
            _thumbCornerCurrent = _thumbCornerTo;
            ApplyThumbnailVisualFrame(to, _thumbCornerTo);
            SyncShadow();
            if (GeometryDiffers(_thumbHost, to.Window)) PrepareTransitionCover(to.Window);
            else HideTransitionCover();
        }
        _thumbCoverWaitFrames = 0;

        // 先把最终帧映射到新窗口的局部坐标 (0,0)，再一次性用 Win32 SetWindowPos 落真实几何：
        // 不能让 Width/Height/Left/Top 逐个赋值——WPF 会在每个属性变化时同步出一帧中间尺寸。
        // 几何提交那一帧主窗分层表面是空的，由遮罩窗盖住，等主窗刷稳两帧后再收遮罩。
        _thumbHost = to.Window;
        _thumbCommitting = true;
        try
        {
            ApplyThumbnailVisualFrame(to, _thumbCornerTo);
            CommitThumbnailHost(to.Window);

            StopThumbnailTransition();
            ResetThumbnailStage();
            _pan = _thumb ? default : new Vector(to.Shot.X, to.Shot.Y);
            _thumbCornerCurrent = _thumb ? 0 : _appearance.RadiusDip(_scale, _zoom);
            ApplyContent();
            ApplyChrome();
            ApplyCursor();
            RefreshHoverChrome();
            RefreshBadges();
            SyncAnnotationOverlay();
        }
        finally
        {
            _thumbCommitting = false;
        }
        ScheduleTransitionCoverHide();
    }

    /// <summary>两段几何是否有可见差别（都没有跳位 / 改尺寸就不用临时遮罩）。</summary>
    private static bool GeometryDiffers(Rect a, Rect b, double eps = 0.5) =>
        Math.Abs(a.X - b.X) > eps || Math.Abs(a.Y - b.Y) > eps ||
        Math.Abs(a.Width - b.Width) > eps || Math.Abs(a.Height - b.Height) > eps;

    /// <summary>
    /// 把当前窗口里已摆到最终帧的那块区域（<paramref name="target"/> 屏幕 DIP）截成位图，
    /// 给收尾遮罩窗用：只截主窗自己的渲染树，跟桌面背景无关。
    /// </summary>
    private BitmapSource? SnapshotTransitionFrame(Rect target)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return null;
        try
        {
            DeviceScale(out double sx, out double sy);
            int pw = Math.Max(1, (int)Math.Ceiling(ActualWidth * sx));
            int ph = Math.Max(1, (int)Math.Ceiling(ActualHeight * sy));
            var rtb = new RenderTargetBitmap(pw, ph, 96 * sx, 96 * sy, PixelFormats.Pbgra32);
            rtb.Render(this);

            int x0 = Math.Clamp((int)Math.Round((target.X - Left) * sx), 0, pw);
            int y0 = Math.Clamp((int)Math.Round((target.Y - Top) * sy), 0, ph);
            int x1 = Math.Clamp((int)Math.Round((target.X + target.Width - Left) * sx), 0, pw);
            int y1 = Math.Clamp((int)Math.Round((target.Y + target.Height - Top) * sy), 0, ph);
            if (x1 <= x0 || y1 <= y0) return null;

            var crop = new CroppedBitmap(rtb, new Int32Rect(x0, y0, x1 - x0, y1 - y0));
            crop.Freeze();
            return crop;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把当前（已经摆到目标帧的）窗口内容盖到目标矩形上；快照失败就什么也不做。</summary>
    private void PrepareTransitionCover(Rect target)
    {
        var snapshot = SnapshotTransitionFrame(target);
        if (snapshot == null) return;
        _thumbCover ??= new PinTransitionCoverWindow();
        _thumbCover.ShowUnder(this, target, snapshot);
        _thumbCoverTarget = target;
    }

    /// <summary>立即收起过渡遮罩（不关窗；下次还能复用）。</summary>
    private void HideTransitionCover()
    {
        CompositionTarget.Rendering -= ThumbnailCoverTick;
        _thumbCoverHideFrames = 0;
        _thumbCoverWaitFrames = 0;
        if (_thumbCover is { IsVisible: true }) _thumbCover.HideCover();
        _thumbCoverTarget = default;
    }

    /// <summary>关窗时彻底带走遮罩窗口。</summary>
    private void CloseTransitionCover()
    {
        HideTransitionCover();
        if (_thumbCover != null)
        {
            try { _thumbCover.Close(); } catch { /* 已关 */ }
            _thumbCover = null;
        }
    }

    private void ScheduleTransitionCoverHide()
    {
        if (_thumbCover is not { IsVisible: true }) return;
        _thumbCoverHideFrames = 1;
        CompositionTarget.Rendering -= ThumbnailCoverTick;
        CompositionTarget.Rendering += ThumbnailCoverTick;
    }

    private void ThumbnailCoverTick(object? sender, EventArgs e)
    {
        if (_thumbCoverHideFrames > 0)
        {
            _thumbCoverHideFrames--;
            return;
        }
        CompositionTarget.Rendering -= ThumbnailCoverTick;
        if (_thumbCover is { IsVisible: true }) _thumbCover.HideCover();
        _thumbCoverTarget = default;
    }

    /// <summary>外部挪动 / 改尺寸时让遮罩跟住；形态变了就先收起，别留残影。</summary>
    private void SyncTransitionCoverGeometry()
    {
        if (_thumbCommitting || _thumbCover is not { IsVisible: true }) return;
        if (Math.Abs(Width - _thumbCover.Width) > 0.5 || Math.Abs(Height - _thumbCover.Height) > 0.5)
        {
            HideTransitionCover();
            return;
        }
        if (Math.Abs(Left - _thumbCover.Left) > 0.01 || Math.Abs(Top - _thumbCover.Top) > 0.01)
        {
            _thumbCover.Left = Left;
            _thumbCover.Top = Top;
            _thumbCover.Place(_hwnd);
        }
    }

    /// <summary>
    /// 把顶层窗口一次性落到 <paramref name="host"/>（DIP）：有句柄时走 Win32 SetWindowPos 原子提交，
    /// 避免 WPF 逐属性改尺寸在屏幕上露出中间帧；句柄未建好时退回普通赋值。
    /// </summary>
    private void CommitThumbnailHost(Rect host)
    {
        double sx = _scale, sy = _scale;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var ttd = target.TransformToDevice;
            if (ttd.M11 > 0) sx = ttd.M11;
            if (ttd.M22 > 0) sy = ttd.M22;
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(_hwnd, IntPtr.Zero,
                (int)Math.Round(host.X * sx), (int)Math.Round(host.Y * sy),
                Math.Max(1, (int)Math.Round(host.Width * sx)), Math.Max(1, (int)Math.Round(host.Height * sy)),
                Win32.SwpNozorder | Win32.SwpNoactivate);
            return;
        }

        Width = Math.Max(1, host.Width);
        Height = Math.Max(1, host.Height);
        Left = host.X;
        Top = host.Y;
    }

    // ============ 标注 ============

    /// <summary>
    /// 标注这张贴图：覆盖层开在贴图上面（冻结画面就是它自己），标完的结果换回这张贴图。
    /// 热键 / 鼠标钩子的让路在 <see cref="CaptureSession.TryEdit"/> 里，别在这里另写一份。
    /// </summary>
    private void AnnotateContent()
    {
        if (_live) return;                    // 实时贴图的内容每 200ms 换一次，标了也留不住
        ExitOcrMode();                        // 标注要回到整张图的 100%：文字层先退出
        ExitHideToTop();                      // 覆盖层要按整张图定位，收顶部状态先退出

        // 覆盖层只能把图按「像素 1:1」铺开，所以标注前先回到整张图的 100%：
        // 缩略图 / 取景框里都只看得见一部分，缩放 200% 时覆盖层与贴图本身对不上。
        if (_thumb)
        {
            SetThumbnail(false);
            SettleThumbnailTransition();
        }
        if (_viewport) SetViewport(false);
        if (Math.Abs(_zoom - 1) > 0.001) SetZoom(1);

        // 覆盖层临时要盖满整张图（物理像素 1:1），窗口在这一步铺到内容全尺寸，不受工作区上限；
        // 取消或标完都会回到受工作区约束的普通视图（见 ReplaceContent / FitNormalView）。
        ResizeCentered(ContentSize);
        _pan = default;
        ApplyContent();

        var result = CaptureSession.TryEdit(_content, PhysicalArea());
        if (result == null)
        {
            FitNormalView();
            ApplyContent();
            return;
        }

        ReplaceContent(result);
    }

    /// <summary>窗口现在占着的屏幕物理像素矩形（被拖到别的显示器时按当前 DPI 算）。</summary>
    private Int32Rect PhysicalArea()
    {
        double sx = _scale, sy = _scale;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var ttd = target.TransformToDevice;
            if (ttd.M11 > 0) sx = ttd.M11;
            if (ttd.M22 > 0) sy = ttd.M22;
        }

        return new Int32Rect(
            (int)Math.Round(Left * sx), (int)Math.Round(Top * sy),
            Math.Max(2, (int)Math.Round(Width * sx)), Math.Max(2, (int)Math.Round(Height * sy)));
    }

    /// <summary>换掉贴的内容（标注之后）：回到 100% 并按新图尺寸贴合窗口（受工作区约束）。</summary>
    private void ReplaceContent(BitmapSource image)
    {
        SettleThumbnailTransition();
        ResetOcrCache();                      // 换图之后旧的文字层对不上了
        ExitHideToTop();                      // 内容是拖放换的：先退出收顶部再重排几何
        _content = image;
        Shot.Source = image;
        _zoom = 1;
        _copies = Array.Empty<PinCardCopy>();     // 标注之后卡片上的复制热区对不上了
        _baseWidth = Math.Max(1, image.PixelWidth / _scale);
        _baseHeight = Math.Max(1, image.PixelHeight / _scale);

        if (!_viewport && !_thumb) FitNormalView();
        else _pan = PinMath.CenterPan(ContentSize, new Size(Width, Height));
        ApplyContent();
        ApplyCursor();
        RefreshHoverChrome();
    }
}
