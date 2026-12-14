using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LTools.Features.CapturePro.AutoFilter;
using LTools.Views;

namespace LTools.Features.CapturePro;

/// <summary>
/// 覆盖层的画面：底图 + 标注 + 压暗 + 选区框。
/// </summary>
/// <remarks>
/// <para>
/// 画面一律**从 <see cref="CaptureDocument"/> 画**（不是把截屏贴上去再盖元素）：
/// 标注、压暗、选区框都在一次 <see cref="OnRender"/> 里画完，导出与显示共用
/// <see cref="MarkRenderer"/>，所以「所见」与「所得」不会分叉。
/// </para>
/// <para>
/// 坐标是窗口 DIP。位图本身的像素尺寸在 <see cref="CaptureDocument.Base"/>，
/// 只有马赛克取底图那一步按 <see cref="CaptureDocument.Scale"/> 换成物理像素。
/// </para>
/// </remarks>
internal sealed class CaptureCanvas : FrameworkElement
{
    /// <summary>选区框的宽度（DIP，照上游 <c>kSelectionBorderWidth = 2.0</c>）。</summary>
    public const double SelectionBorderWidth = 2.0;

    private SolidColorBrush _maskBrush = ThemeBrush.Frozen(Color.FromArgb(0x80, 0, 0, 0));
    private Pen _framePen = ThemeBrush.Pen(Color.FromArgb(0xFF, 0x4D, 0x6B, 0xFE), SelectionBorderWidth);
    private Color _maskColor = Color.FromArgb(0x80, 0, 0, 0);
    private Color _borderColor = Color.FromArgb(0xFF, 0x4D, 0x6B, 0xFE);

    /// <summary>选区外压暗色（照上游 <c>screenshot_ui/selection_mask_color</c>）。</summary>
    public Color SelectionMaskColor
    {
        get => _maskColor;
        set
        {
            if (_maskColor == value) return;
            _maskColor = value;
            _maskBrush = ThemeBrush.Frozen(value);
            InvalidateVisual();
        }
    }

    /// <summary>选区边框色（照上游 <c>screenshot_ui/selection_border_color</c>）。</summary>
    public Color SelectionBorderColor
    {
        get => _borderColor;
        set
        {
            if (_borderColor == value) return;
            _borderColor = value;
            _framePen = ThemeBrush.Pen(value, SelectionBorderWidth);
            InvalidateVisual();
        }
    }

    /// <summary>要不要画参考线（光标十字 + 显示器中心 + 选区中心；Alt 切换）。</summary>
    public bool ShowGuides { get; set; }

    /// <summary>参考线的光标位置（窗口 DIP）。</summary>
    public Point GuideCursor { get; set; }

    /// <summary>光标十字线颜色（已经过自适应反色）。</summary>
    public Color GuideCursorColor { get; set; } = Color.FromArgb(0xFF, 0, 0, 0);

    /// <summary>显示器中心十字线颜色（已经过自适应反色）。</summary>
    public Color GuideMonitorColor { get; set; } = Color.FromArgb(0xFF, 0xFF, 0, 0);

    /// <summary>选区中心十字线颜色（已经过自适应反色）；全透明 = 不画。</summary>
    public Color GuideSelectionColor { get; set; } = Color.FromArgb(0xFF, 0x4D, 0x6B, 0xFE);

    /// <summary>取色器取样点（窗口 DIP）；空 = 没在取色。</summary>
    public Point? PickerPoint { get; set; }

    /// <summary>取色器取样点那四条参考线的颜色；全透明 = 只画取样像素的小方框。</summary>
    public Color PickerGuideColor { get; set; } = Colors.Transparent;

    /// <summary>取样像素小方框的颜色（照上游 <c>readableTextColor</c>）。</summary>
    public Color PickerMarkerColor { get; set; } = Colors.White;

    /// <summary>选中标注的虚线框（和工具栏的选中色一致）。</summary>
    private static readonly Pen SelectPen = ThemeBrush.DashPen(Color.FromRgb(0x4D, 0x6B, 0xFE), 1.2);

    /// <summary>标注缩放手柄的填充 / 描边（与选区的八个把手同款）。</summary>
    private static readonly SolidColorBrush HandleFill = ThemeBrush.Frozen(Colors.White);
    private static readonly Pen HandleEdge = ThemeBrush.Pen(Color.FromRgb(0x1B, 0x1F, 0x27), 1);

    /// <summary>放大镜移动手柄的六个小点（选中色）。</summary>
    private static readonly SolidColorBrush GripFill = ThemeBrush.Frozen(Color.FromRgb(0x4D, 0x6B, 0xFE));

    /// <summary>正在圈 / 正在点的选区：白色虚线 + 深色底描边（浅底上也看得见）。</summary>
    private static readonly Pen PendingPen = ThemeBrush.DashPen(Colors.White, 1.5);
    private static readonly Pen PendingShadow = ThemeBrush.DashPen(Color.FromArgb(0xAA, 0, 0, 0), 3);

    // 自动打码（照上游：命中红 / 已填绿，框选蓝）
    private static readonly Color AutoRed = Color.FromRgb(0xFF, 0x4D, 0x4F);
    private static readonly Color AutoGreen = Color.FromRgb(0x52, 0xC4, 0x1A);
    private static readonly Color AutoBlue = Color.FromRgb(0x4D, 0x6B, 0xFE);
    private static readonly SolidColorBrush AutoRedFill = ThemeBrush.Frozen(Color.FromArgb(51, AutoRed.R, AutoRed.G, AutoRed.B));
    private static readonly Pen AutoRedPen = ThemeBrush.Pen(AutoRed, 1);
    private static readonly SolidColorBrush AutoGreenFill = ThemeBrush.Frozen(Color.FromArgb(51, AutoGreen.R, AutoGreen.G, AutoGreen.B));
    private static readonly Pen AutoGreenPen = ThemeBrush.Pen(AutoGreen, 1);
    private static readonly SolidColorBrush AutoMarqueeFill = ThemeBrush.Frozen(Color.FromArgb(0x33, AutoBlue.R, AutoBlue.G, AutoBlue.B));
    private static readonly Pen AutoMarqueePen = ThemeBrush.Pen(AutoBlue, 1);

    /// <summary>内容真源（底图 + 标注列表）。</summary>
    public CaptureDocument? Document { get; set; }

    /// <summary>选区（窗口 DIP）；空 = 还没框选。</summary>
    public Rect Selection { get; set; } = Rect.Empty;

    /// <summary>
    /// 选区合起来的几何（窗口 DIP）：多块、自由 / 折线、挖洞都按它裁；空 = 一整块矩形，看 <see cref="Selection"/>。
    /// 由 <c>CaptureOverlayWindow.SelectionGeometry</c> 给出，和导出用的是同一份 <see cref="SelectionSet"/> 规则。
    /// </summary>
    public Geometry? SelectionGeometry { get; set; }

    /// <summary>正在圈（套索）/ 正在点（折线）的选区，还没闭合；空 = 没有。</summary>
    public Point[]? PendingPolygon { get; set; }

    /// <summary>上面那条虚线要不要画成平滑曲线（曲线选区；折线是直的）。</summary>
    public bool PendingSmooth { get; set; }

    /// <summary>悬停命中的窗口 / 控件（窗口 DIP）；只在还没选区时显示。</summary>
    public Rect Hover { get; set; } = Rect.Empty;

    /// <summary>正在画的那一笔（还没进文档）；空 = 没有。</summary>
    public Mark? Preview { get; set; }

    /// <summary>拖动中的那条（由 <see cref="Preview"/> 代画），按列表下标跳过，避免同一笔画两遍。</summary>
    public int SkipIndex { get; set; } = -1;

    /// <summary>被选中的标注下标（-1 = 没有）；画一圈虚线框，告诉用户 Delete 会删哪一条。</summary>
    public int SelectedIndex { get; set; } = -1;

    /// <summary>
    /// 选中的全部标注（多选：框选 / Shift+点选）。顺序即加入顺序，<see cref="SelectedIndex"/> 是最后那个（主选中项）。
    /// 空 = 退回只看 <see cref="SelectedIndex"/>（单选 / 冒烟夹具直接设单条）。
    /// </summary>
    public IReadOnlyList<int> SelectedIndices { get; set; } = Array.Empty<int>();

    /// <summary>多选整体拖动时的那几条（由预览代画，按 <see cref="SelectedIndices"/> 跳过原件）。</summary>
    public IReadOnlyList<Mark>? Previews { get; set; }

    /// <summary>正在框选标注的矩形（选择工具空白拖动，照上游 <c>InteractionState::MarqueeSelection</c>）。</summary>
    public Rect MarkMarquee { get; set; } = Rect.Empty;

    /// <summary>框选过程中已命中的标注（只画候选轮廓，松手才真的选中）。</summary>
    public IReadOnlyList<int> MarqueeHits { get; set; } = Array.Empty<int>();

    /// <summary>
    /// 选中的标注要不要画八个缩放手柄：只有「选择」工具下、且这一条能缩放（序号徽标是固定尺寸的）。
    /// 判定用 <see cref="MarkGeometry.PaddedFrame"/>，拖手柄也按它算，看到的就是按得到的。
    /// </summary>
    public bool ShowHandles { get; set; }

    /// <summary>
    /// 要不要画「截图的选区那一套」：标注裁剪、压暗、选区框 / 外观、悬停高亮、待定折线。
    /// 覆盖层恒为 true；图片编辑窗（整张图就是一个矩形文档）设成 false，
    /// 否则整张图会被压暗、外面再套一圈白框。
    /// </summary>
    public bool ShowSelectionChrome { get; set; } = true;

    /// <summary>
    /// 自动打码的界面状态（识别结果 / 扫描光带 / 闪红 / 悬停 / 框选）；空 = 没在用这个工具。
    /// 由覆盖层在切工具时给上 / 清掉，画布只读。
    /// </summary>
    public AutoFilterState? AutoFilter { get; set; }

    /// <summary>自动打码当前的滤镜类型：判断「这一块是不是已经用同类型填过」（绿 / 红高亮）。</summary>
    public FilterKind AutoFillKind { get; set; } = FilterKind.Mosaic;

    /// <summary>
    /// 要不要画底图（默认画）。全屏画布是**透明实时表面**、没有底图，设成 false；
    /// 标注、选中框、框选这些都照常画。
    /// </summary>
    public bool ShowBase { get; set; } = true;

    /// <summary>
    /// 画布 → 窗口 DIP 的视图矩阵（全屏画布的缩放 / 平移）。
    /// 默认 <see cref="Matrix.Identity"/> = 截图覆盖层那种 1:1 平铺，行为完全不变。
    /// 换矩阵时元素本身不用改尺寸：绘制时推这个矩阵，元素保持视口大小。
    /// </summary>
    public Matrix View
    {
        get => _view;
        set
        {
            if (value == _view) return;
            _view = value;
            InvalidateVisual();
        }
    }

    private Matrix _view = Matrix.Identity;

    /// <summary>
    /// 换掉传给标注渲染器的「画布矩形」：水印平铺范围 / 聚光压暗范围按它算。
    /// 空 = 用 <see cref="CaptureDocument.Canvas"/>；全屏画布没有底图，传视口在画布坐标下的矩形。
    /// </summary>
    public Rect? CanvasOverride { get; set; }

    /// <summary>扫描光带这一刻的位置（选区 DIP）；空选区 = 不画。</summary>
    public long AutoFilterClock { get; set; } = Environment.TickCount64;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var doc = Document;
        if (doc == null) return;

        bool transformed = !View.IsIdentity;
        if (transformed) dc.PushTransform(new MatrixTransform(View));
        try
        {
            RenderContent(dc, doc);
        }
        finally
        {
            if (transformed) dc.Pop();
        }
    }

    private void RenderContent(DrawingContext dc, CaptureDocument doc)
    {
        var canvas = CanvasOverride ?? doc.Canvas;

        // 选区（合并几何）：标注裁剪、压暗、选区框、背景垫片都按它算
        Geometry? selectionGeo = null;
        if (ShowSelectionChrome)
        {
            selectionGeo = SelectionGeometry;
            if (selectionGeo == null && Selection.Width >= 0.5 && Selection.Height >= 0.5)
                selectionGeo = new RectangleGeometry(Selection);
        }

        // 底图：位图物理像素，按文档换算成 DIP 整块铺满窗口（全屏画布没有底图）
        if (ShowBase) dc.DrawImage(doc.Base, canvas);

        // 鼠标指针（照上游 capture_cursor）：属于「冻结画面」的一部分，画在底图上面、标注下面
        if (ShowBase) doc.DrawCursor(dc);

        // 选区背景（不透明度 / 背景模糊，照上游 <c>renderScreenshotSelectionBackground</c>）：
        // 垫在成品后面的那张底图只从「形状外那一圈」（圆角外 + 阴影留白）露出来，
        // 所以预览就画这一圈——所见 = 导出时圆角外的那片毛玻璃。
        if (ShowBase && selectionGeo != null) DrawBackgroundBand(dc, doc, canvas, selectionGeo);

        // 标注：裁到选区，显示与导出看到的是同一块内容（多块 / 自由 / 折线 / 挖洞按合并几何裁）
        // 图片编辑窗（ShowSelectionChrome = false）整张图就是文档，不裁也不压暗。
        if (selectionGeo != null) dc.PushClip(selectionGeo);
        bool dragging = Previews is { Count: > 0 };
        for (int i = 0; i < doc.Marks.Count; i++)
        {
            if (i == SkipIndex) continue;
            if (dragging && SelectedIndices.Contains(i)) continue;   // 整组拖动：原件让位给预览
            MarkRenderer.Draw(dc, doc.Marks[i], doc.Base, canvas, doc.Scale);
        }
        if (Preview != null) MarkRenderer.Draw(dc, Preview, doc.Base, canvas, doc.Scale);
        if (Previews != null)
            foreach (var preview in Previews) MarkRenderer.Draw(dc, preview, doc.Base, canvas, doc.Scale);

        DrawAutoFilter(dc);

        // 选中的那些：单条 = 它自己一圈虚线 + 八个把手；
        // 多选 = **一个**统一外框（选区的并集），不给每条各画一圈——用户看到的是一组
        var selection = SelectedIndices.Count > 0
            ? SelectedIndices
            : SelectedIndex >= 0 ? new[] { SelectedIndex } : Array.Empty<int>();
        bool handles = ShowHandles && selection.Count == 1;

        if (selection.Count > 1)
        {
            var frames = new List<Rect>(selection.Count);
            foreach (int index in selection)
            {
                if (index < 0 || index >= doc.Marks.Count || index == SkipIndex) continue;
                frames.Add(doc.Marks[index].Frame);
            }

            Rect group = MarkGeometry.GroupFrame(frames);
            if (!group.IsEmpty) dc.DrawRectangle(null, SelectPen, group);
        }
        else
        {
            foreach (int index in selection)
            {
                if (index < 0 || index >= doc.Marks.Count || index == SkipIndex) continue;
                var mark = doc.Marks[index];
                var box = MarkGeometry.PaddedFrame(mark.Frame);
                if (box.IsEmpty) continue;

                dc.DrawRectangle(null, SelectPen, box);
                if (handles && mark.CanScale) DrawHandles(dc, box);
            }
        }

        // 放大镜额外画源轮廓与移动手柄（照上游 overlay_composition 的
        // magnifier_source_outline + magnifier_move_grip）：源轮廓一直看得见，
        // 手柄在镜头下方 24 DIP，抓着它 = 只挪镜头。多选时也照画（那是那一条自己的装饰）
        foreach (int index in selection)
        {
            if (index < 0 || index >= doc.Marks.Count || index == SkipIndex) continue;
            if (doc.Marks[index] is Mark.Magnifier magnifier) DrawMagnifierChrome(dc, magnifier);
        }

        // 正在框选标注：蓝色虚线框（与自动打码的框选同一个观感）
        if (MarkMarquee.Width > 0.5 && MarkMarquee.Height > 0.5)
        {
            // 框里已经命中的先描一圈候选轮廓（上游 marquee_candidate_elements 的即时反馈）
            foreach (int index in MarqueeHits)
            {
                if (index < 0 || index >= doc.Marks.Count) continue;
                var box = MarkGeometry.PaddedFrame(doc.Marks[index].Frame);
                if (!box.IsEmpty) dc.DrawRectangle(null, SelectPen, box);
            }

            dc.DrawRectangle(AutoMarqueeFill, AutoMarqueePen, MarkMarquee);
        }

        if (selectionGeo != null) dc.Pop();

        if (!ShowSelectionChrome) return;

        // 压暗：EvenOdd 挖洞，选区（或悬停命中的元素）保持原亮度
        var full = new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
        Geometry? hole = selectionGeo
            ?? (Hover.Width >= 0.5 && Hover.Height >= 0.5 ? new RectangleGeometry(Hover) : null);
        var geo = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geo.Children.Add(new RectangleGeometry(full));
        if (hole != null) geo.Children.Add(hole);
        geo.Freeze();
        dc.DrawGeometry(_maskBrush, null, geo);

        // 参考线（照上游 paintScreenshotGuideLines）：画在压暗之上、选区框之下。
        // 光标十字是虚线，显示器中心 / 选区中心是实线；三条各自按取样处反色。
        DrawGuides(dc, full, selectionGeo, doc.Scale);

        // 选区框：一整块矩形 / 其它几何都按配置色描边（上游只有一层，宽 2.0）
        if (selectionGeo != null)
        {
            var style = doc.Style.Clamp();
            var bounds = selectionGeo.Bounds;
            double radius = style.EffectiveRadius(bounds);

            // 选区外观（圆角 / 阴影 / 边框，P3）：先画效果，再把选区框压在最上面。
            // 预览与导出共用同一份 SelectionStyle，只是这里宽度是 DIP（导出乘 Scale 换成像素）。
            if (style.EffectWidth > 0)
            {
                if (style.BorderType == SelectionBorderType.Border)
                    SelectionEffects.DrawBorder(dc, selectionGeo, bounds, radius, style.EffectWidth, style.BorderColor);
                else
                    SelectionEffects.DrawShadow(dc, selectionGeo, bounds, radius, style.EffectWidth, style.ShadowColor);
            }

            if (selectionGeo is RectangleGeometry rect)
                dc.DrawRoundedRectangle(null, _framePen, rect.Rect, rect.RadiusX, rect.RadiusY);
            else
                dc.DrawGeometry(null, _framePen, selectionGeo);
        }

        // 正在圈 / 正在点的选区：白色虚线跟手（深色底描边先画）；
        // 折线刚点下第一个点时还没有线段，画个小圆圈给个落点
        if (PendingPolygon is { Length: > 0 } pending)
        {
            if (pending.Length == 1)
            {
                dc.DrawEllipse(null, PendingShadow, pending[0], 4, 4);
                dc.DrawEllipse(null, PendingPen, pending[0], 4, 4);
            }
            else
            {
                var line = SelectionShape.Geometry(pending, closed: false, smooth: PendingSmooth);
                dc.DrawGeometry(null, PendingShadow, line);
                dc.DrawGeometry(null, PendingPen, line);
            }
        }
    }

    /// <summary>
    /// 选区背景那一圈（照上游 <c>background_opacity_percent</c> + <c>background_blur_percent</c>）：
    /// 「形状外扩 <see cref="SelectionStyle.EffectWidth"/> 的框」减去「圆角后的形状」，
    /// 里面按不透明度铺一层（模糊过的）底图。导出时这一圈正是成品里能看见背景的地方。
    /// </summary>
    private static void DrawBackgroundBand(DrawingContext dc, CaptureDocument doc, Rect canvas,
        Geometry selection)
    {
        var style = doc.Style.Clamp();
        if (style.BackgroundOpacity <= 0) return;

        var bounds = selection.Bounds;
        Geometry rounded = SelectionEffects.Round(selection, bounds, style.EffectiveRadius(bounds));

        // 外沿是成品的矩形边（导出时整张成品都是「背景 + 被内容盖住的部分」），
        // 不是阴影形状本身——否则预览的角上会少一块导出时其实看得见的背景。
        double effect = Math.Max(0, style.EffectWidth);
        Rect frame = new(bounds.X - effect, bounds.Y - effect,
            bounds.Width + effect * 2, bounds.Height + effect * 2);
        var band = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(frame), rounded);
        if (band.IsEmpty()) return;

        dc.PushClip(band);
        dc.PushOpacity(style.BackgroundOpacity / 100.0);
        dc.DrawImage(doc.BackgroundBase(style, preview: true), canvas);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>
    /// 参考线（照上游 <c>screenshotguidelinerendering.h</c>）：光标十字（虚线）+ 显示器中心十字（实线）+
    /// 选区中心十字（实线，颜色透明就不画），外加取色器取样点那一圈短线与小方框。
    /// </summary>
    /// <remarks>
    /// 虚线长度 / 间隔是**物理像素**（10 / 3），所以笔宽取 <c>1 / scale</c> DIP、镜头线吸附到像素中心；
    /// 这样 125% / 150% 缩放下也是干净的 1 物理像素线，不会糊成两像素。
    /// </remarks>
    private void DrawGuides(DrawingContext dc, Rect viewport, Geometry? selectionGeo, double scale)
    {
        double s = scale > 0 ? scale : 1;

        if (ShowGuides)
        {
            var cursor = GuideLines.Cross(viewport, GuideCursor, s);
            DrawCrosshair(dc, cursor, GuideCursorColor, dashed: true, s);

            var monitor = GuideLines.Cross(viewport, new Point(viewport.Width / 2, viewport.Height / 2), s);
            DrawCrosshair(dc, monitor, GuideMonitorColor, dashed: false, s);

            if (selectionGeo != null && GuideSelectionColor.A > 0)
            {
                var bounds = selectionGeo.Bounds;
                var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                DrawCrosshair(dc, GuideLines.Cross(viewport, center, s), GuideSelectionColor, false, s);
            }
        }

        if (PickerPoint is not { } picked) return;

        // 取色器：四条短线从视口边走到取样像素边缘（中间给取样像素留空），
        // 再给那一格画一圈与底色反差最大的方框（上游 <c>readableTextColor</c>）。
        var reticle = GuideLines.PickerReticle(viewport, picked, s);

        if (PickerGuideColor.A > 0)
        {
            var pen = PhysicalPen(PickerGuideColor, s, dashed: false);
            dc.DrawLine(pen, reticle.TopStart, reticle.TopEnd);
            dc.DrawLine(pen, reticle.BottomStart, reticle.BottomEnd);
            dc.DrawLine(pen, reticle.LeftStart, reticle.LeftEnd);
            dc.DrawLine(pen, reticle.RightStart, reticle.RightEnd);
        }

        dc.DrawRectangle(null, PhysicalPen(PickerMarkerColor, s, false), reticle.Marker);
    }

    private static void DrawCrosshair(DrawingContext dc, GuideLines.Crosshair cross, Color color,
        bool dashed, double scale)
    {
        if (color.A == 0 || cross.IsEmpty) return;

        var pen = PhysicalPen(color, scale, dashed);
        if (cross.HasVertical) dc.DrawLine(pen, cross.VerticalStart, cross.VerticalEnd);
        if (cross.HasHorizontal) dc.DrawLine(pen, cross.HorizontalStart, cross.HorizontalEnd);
    }

    /// <summary>1 物理像素宽的笔（长 / 间隔也按物理像素，所以 dash 数组直接是 10 / 3 个单位）。</summary>
    private static Pen PhysicalPen(Color color, double scale, bool dashed)
    {
        double width = 1.0 / Math.Max(0.01, scale);
        var pen = new Pen(ThemeBrush.Frozen(color), width);
        if (dashed) pen.DashStyle = new DashStyle(new[] { GuideLines.DashLength, GuideLines.DashGap }, 0);
        pen.Freeze();
        return pen;
    }

    /// <summary>
    /// 自动打码的覆盖层（照上游 <c>ScreenshotAutoFilterVisual</c> + <c>auto_filter_highlights</c>）：
    /// 悬停 / 框中的区域描边 + 半透明填充（已用同类型填过 → 绿，否则红）、框选矩形（蓝）、
    /// 检测中的扫描光带、结果刚到时的整批闪红。
    /// </summary>
    private void DrawAutoFilter(DrawingContext dc)
    {
        var state = AutoFilter;
        if (state == null) return;

        var marks = Document?.Marks ?? (IReadOnlyList<Mark>)Array.Empty<Mark>();

        // 高亮：拖动中是整批命中，否则只是光标下那一块（同面积取 id 小的那块，见 AutoFilterLogic）
        IReadOnlyList<int> hits = state.GestureActive
            ? state.Hits
            : state.HoverId >= 0 ? new[] { state.HoverId } : Array.Empty<int>();

        foreach (int id in hits)
        {
            var region = state.Regions.FirstOrDefault(r => r.Id == id);
            if (region.Bounds.Width <= 0 || region.Bounds.Height <= 0) continue;
            bool filled = AutoFilterLogic.FilledWith(marks, id, AutoFillKind);
            dc.DrawRectangle(filled ? AutoGreenFill : AutoRedFill,
                filled ? AutoGreenPen : AutoRedPen, region.Bounds);
        }

        // 框选矩形（上游就是选区套索那一套颜色：蓝描边 + 20% 填充）
        if (state.Marquee is { } marquee && marquee.Width > 0 && marquee.Height > 0)
            dc.DrawRectangle(AutoMarqueeFill, AutoMarqueePen, marquee);

        // 检测中的扫描光带：42 高，中心 y 按 1400ms 一圈从上走到下（带子从选区上下各多出 30）
        if (state.Detecting)
        {
            var box = state.Bounds.Width > 0 ? state.Bounds : Selection;
            if (box.Width > 0 && box.Height > 0)
            {
                double y = state.ScanY(AutoFilterClock);
                var glow = new LinearGradientBrush
                {
                    StartPoint = new Point(0.5, 0),
                    EndPoint = new Point(0.5, 1),
                    MappingMode = BrushMappingMode.RelativeToBoundingBox,
                };
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x4D, 0x6B, 0xFE), 0));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(45, 0x4D, 0x6B, 0xFE), 0.70));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(145, 0x60, 0xDC, 0xFF), 0.76));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x4D, 0x6B, 0xFE), 1));
                glow.Freeze();
                dc.DrawRectangle(glow, null, new Rect(box.Left, y - 30, box.Width, 42));
            }
        }

        // 结果刚到：整批红框闪一下（300ms，上游 <c>m_flashUntil = arrived + 300</c>）
        if (state.Flashing(AutoFilterClock))
        {
            foreach (var region in state.Regions)
                dc.DrawRectangle(AutoRedFill, AutoRedPen, region.Bounds);
        }
    }

    /// <summary>标注的缩放手柄：白底深边的小方块（与选区那八个把手同尺寸、同一套位置）。</summary>
    private static void DrawHandles(DrawingContext dc, Rect box)
    {
        const double size = MarkGeometry.HandleSize;
        foreach (var handle in MarkGeometry.Handles)
        {
            var at = MarkGeometry.GripPoint(box, handle);
            dc.DrawRectangle(HandleFill, HandleEdge,
                new Rect(at.X - size / 2, at.Y - size / 2, size, size));
        }
    }

    /// <summary>
    /// 选中放大镜时的两件套（照上游 <c>overlay_composition.rs</c> + <c>selection_overlay.rs</c>）：
    /// ① 源区域轮廓（选中色、1 DIP 虚线，形状跟着镜头走，圆角是镜头圆角 ÷ 倍率）；
    /// ② 移动手柄（镜头下缘 +24 DIP，14×14 的 2×3 六个小点）——抓着它只挪镜头。
    /// </summary>
    private static void DrawMagnifierChrome(DrawingContext dc, Mark.Magnifier magnifier)
    {
        var spec = magnifier.Spec;
        double radius = spec.Shape == ShapeKind.Rectangle ? spec.CornerRadius / Math.Max(1, spec.Factor) : 0;
        var source = MagnifierInk.Outline(magnifier.SourceRect, spec.Shape, radius);
        if (!source.IsEmpty()) dc.DrawGeometry(null, SelectPen, source);

        const double unit = MagnifierInk.MoveGripSize / 14.0;
        var grip = MagnifierInk.MoveGrip(magnifier.Lens);
        foreach (double gx in new[] { -1.5, 1.5 })
            foreach (double gy in new[] { -2.5, 0.0, 2.5 })
                dc.DrawEllipse(GripFill, null,
                    new Point(grip.X + gx * unit, grip.Y + gy * unit), 0.65 * unit, 0.65 * unit);
    }

}
