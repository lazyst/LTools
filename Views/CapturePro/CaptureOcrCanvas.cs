using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 识别结果的「文字层」：把 OCR 的行框重排成可读、可选中、可编辑的文字，并按原图像素估出的
/// 字色 / 底色绘制。
/// </summary>
/// <remarks>
/// <para>
/// 照上游 <c>screenshotocrtextlayer.cpp</c> 的定位：**文字层不是只读文本框**——它的坐标仍属于
/// 源图片，所以可以逐行点中、框选、双击整行改写，而「显示原图」只是把同一块画布换成原图。
/// </para>
/// <para>
/// 画布坐标 = **源图像素**，整体乘一个 <see cref="Zoom"/>（DPI 与窗口宽高的拟合），
/// 所以文字与原始行框永远对得上，缩放只改变观感。P3：文字几何 / 断行 / 缩字 / 竖排 / 投影
/// 由 <see cref="OcrTypographyEngine"/> 统一生成 <see cref="OcrLayoutPlan"/>，本画布只做
/// WPF 绘制、命中与缓存；不再在 <c>OnRender</c> 里直接构造 <c>FormattedText</c> 或裁剪文字。
/// </para>
/// </remarks>
internal sealed class CaptureOcrCanvas : FrameworkElement
{
    private readonly OcrLruCache<LayoutKey, OcrLayoutPlan> _plans = new(64);
    private readonly OcrBackfillCache _backfillCache = new();
    private OcrBackfillCacheKey? _pendingBackfillKey;
    private int _backfillGeneration;

    private OcrTextEditModel? _model;
    private IReadOnlyList<OcrTextLine> _lines = Array.Empty<OcrTextLine>();
    private IReadOnlyList<string>? _translation;
    private IReadOnlyList<OcrTextLine>? _translationLayer;
    private IReadOnlyList<TranslationUnitState>? _translationStates;
    private ImageSource? _sourceImage;
    private bool _translationOnImage;
    private PinTextAnnotationDocument? _annotations;

    private int _hoverLine = -1;
    private int _dragLine = -1;
    private bool _dragging;

    private readonly record struct LayoutKey(int Index, string Content, bool Translated, int Width, int Height);

    public CaptureOcrCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>画布缩放：DIP / 源图像素。</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>文字层是否铺每行估出来的底色（关掉 = 只画文字）。</summary>
    public bool FillBackground { get; set; } = true;

    /// <summary>
    /// 文字区域的填充样式（照上游 <c>text_recognition/fill_style</c>）：
    /// <c>background_fill</c> = 铺每行估出来的底色；<c>blur</c> = 把原图对应块模糊后叠 50% 容器底色。
    /// </summary>
    public string FillStyle { get; private set; } = OcrFillStyle.Default;

    /// <summary>
    /// 反向文字遮罩（照上游 <c>text_recognition/show_text_highlighting</c>）：
    /// 整块区域压暗、字形区域留空，遮罩色取 <see cref="OverlayUiSettings.SelectionMaskColor"/>。
    /// </summary>
    public bool HighlightText { get; private set; }

    /// <summary>
    /// 只画文字标注（原图 / 文字 / 填充 / 选区都不画）：关闭「显示文字」后已画的注记仍看得见，
    /// 但画布不接鼠标、不参与文字选中（拖图片 / 滚轮照常）。
    /// </summary>
    public bool AnnotationsOnly { get; private set; }

    /// <summary>切到 / 退出只画标注模式。</summary>
    public void SetAnnotationsOnly(bool on)
    {
        if (AnnotationsOnly == on) return;
        AnnotationsOnly = on;
        _hoverLine = -1;
        _dragLine = -1;
        _dragging = false;
        Cursor = on ? Cursors.Arrow : Cursors.IBeam;
        InvalidateVisual();
    }

    /// <summary>
    /// 文字层用原图作底（照上游 <c>OcrPresentationMode::BackgroundAndText</c>）：
    /// 原图 + 每行估出来的底色 / 模糊块 + 重画的文字。关着（默认）铺白纸，
    /// 那是「纯文本结果页」的容器底色（识别结果窗那种没有原图的页）。
    /// </summary>
    /// <param name="on">开着时必须有源图（<see cref="SetSourceImage"/>），没给就退回白纸。</param>
    public void SetImageBase(bool on)
    {
        if (ImageBase == on) return;
        ImageBase = on;
        InvalidateBackfill();
        InvalidateVisual();
    }

    /// <summary>文字层的底图是不是原图（否则白纸）。</summary>
    public bool ImageBase { get; private set; }

    /// <summary>后台背景回填是否已经准备好（冒烟等它出现再截屏；纯逻辑缓存键由自测覆盖）。</summary>
    internal bool BackfillReady => _backfillCache.Key != null;

    /// <summary>排版计划缓存命中 / 未命中计数（避免绘制帧里重复构造布局）。</summary>
    internal int LayoutCacheHits => (int)_plans.Hits;

    internal int LayoutCacheMisses => (int)_plans.Misses;

    internal int LayoutCacheCount => _plans.Count;

    /// <summary>当前画布 DPR（屏幕物理像素 / DIP；传给模糊 sigma，与导出同义）。</summary>
    private double DevicePixelRatio
    {
        get
        {
            double dpr = VisualTreeHelper.GetDpi(this).DpiScaleX;
            return double.IsFinite(dpr) && dpr > 0 ? dpr : 1.0;
        }
    }

    /// <summary>源图像素宽高（决定画布大小）。</summary>
    public int ImageWidth { get; private set; } = 1;

    public int ImageHeight { get; private set; } = 1;

    /// <summary>双击某一行（贴图据此「选整行 + 复制」，结果窗只是刷新状态）。</summary>
    public event Action<int>? LineDoubleClicked;

    /// <summary>译文模式下点中一个失败单元（结果窗据此只重试该单元）。</summary>
    public event Action<int>? TranslationFailedLineClicked;

    /// <summary>用户改了选区 / 文字（界面据此刷新状态行）。</summary>
    public event Action? SelectionChanged;

    /// <summary>光标所在的行（-1 = 不在任何行上）。</summary>
    public int HoverLine => _hoverLine;

    /// <summary>当前是否有选区（工具栏据此显隐）。</summary>
    internal bool IsSelecting => _model is { HasSelection: true } && _translation == null;

    /// <summary>挂上快速文字标注（同一份文档由窗口持有；null = 不画）。</summary>
    public void SetAnnotations(PinTextAnnotationDocument? document)
    {
        if (ReferenceEquals(_annotations, document)) return;
        _annotations = document;
        InvalidateVisual();
    }

    /// <summary>标注变了（文档是同一个对象，只是内容改了）。</summary>
    public void InvalidateAnnotations() => InvalidateVisual();

    /// <summary>
    /// 把标注按**源图像素**画进别的画布（导出 png / 拖出成文件用）。
    /// 与屏幕上是同一套几何，只把文字度量的像素比固定成 1。
    /// </summary>
    internal void PaintAnnotations(DrawingContext dc, PinTextAnnotationDocument document)
    {
        if (_model == null || document.Empty) return;
        PinTextAnnotationPainter.PaintHighlights(dc, document, range => RangeRect(range, 1));
        PinTextAnnotationPainter.PaintLines(dc, document, range => RangeRect(range, 1));
    }

    public void Attach(OcrTextEditModel model, IReadOnlyList<OcrTextLine> lines, int imageWidth,
        int imageHeight)
    {
        if (_model != null) _model.Changed -= OnModelChanged;
        _model = model;
        _lines = lines;
        _translation = null;
        _translationLayer = null;
        _translationOnImage = false;
        ImageWidth = Math.Max(1, imageWidth);
        ImageHeight = Math.Max(1, imageHeight);
        _plans.Clear();
        _model.Changed += OnModelChanged;
        InvalidateBackfill();
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>
    /// 译文的底图（照上游 <c>originalImageTranslation</c>）：给了它且
    /// <see cref="SetTranslation"/> 打开「画进原图」时，画布底色换成这张原图。
    /// </summary>
    public void SetSourceImage(ImageSource? image)
    {
        if (ReferenceEquals(_sourceImage, image)) return;
        _sourceImage = image;
        InvalidateBackfill();
        InvalidateVisual();
    }

    /// <summary>文字层现在显示的是译文（照上游的 overlay translation：同一批行框换成译文）。</summary>
    public bool ShowingTranslation => _translation != null;

    /// <summary>当前显示的译文行（没开翻译时为 null）。</summary>
    public IReadOnlyList<string>? TranslationLines => _translation;

    /// <summary>译文落在哪些行框上（智能合并时行数比文字层少；没开翻译时为 null）。</summary>
    public IReadOnlyList<OcrTextLine>? TranslationLayer => _translationLayer;

    /// <summary>译文是不是画在截图上（上游 <c>originalImageTranslation</c>：底图换成原图）。</summary>
    public bool TranslationOnImage => _translation != null && _translationOnImage;

    /// <summary>译文各单元的状态（失败标红、待派发 / 流式中描边；没开翻译时为 null）。</summary>
    public IReadOnlyList<TranslationUnitState>? TranslationStates => _translationStates;

    /// <summary>
    /// 把文字层换成译文 / 换回原文。译文模式下**只读**：不画选区与光标、点不中行，
    /// 这样译文不会被误编辑，划选仍交给窗口里的「复制译文」。
    /// P5：同一译文层（同一组落点）只换文本 / 状态时保留排版计划与底图缓存，只重算变化的单元；
    /// 失败单元描红并支持点击单独重试。
    /// </summary>
    /// <param name="lines">译文（null = 切回原文）。</param>
    /// <param name="layer">译文落在哪些行框上（null = 与文字层一一对应）。</param>
    /// <param name="onOriginalImage">译文画在截图上（底图换原图，照上游 originalImageTranslation）。</param>
    /// <param name="states">逐单元状态（可选；失败 / 流式中给画布描边）。</param>
    public void SetTranslation(IReadOnlyList<string>? lines, IReadOnlyList<OcrTextLine>? layer = null,
        bool onOriginalImage = false, IReadOnlyList<TranslationUnitState>? states = null)
    {
        if (ReferenceEquals(_translation, lines) && ReferenceEquals(_translationLayer, layer) &&
            _translationOnImage == onOriginalImage && ReferenceEquals(_translationStates, states))
        {
            return;
        }

        bool wasTranslation = _translation != null;
        bool nowTranslation = lines != null;
        IReadOnlyList<OcrTextLine>? resolvedLayer = nowTranslation ? layer ?? _lines : null;
        bool sameView = wasTranslation && nowTranslation;
        bool sameLayer = sameView && ReferenceEquals(_translationLayer, resolvedLayer);
        bool sameOnImage = _translationOnImage == (nowTranslation && onOriginalImage);
        bool structuralChange = !sameView || !sameLayer || !sameOnImage;

        _translation = lines;
        _translationLayer = resolvedLayer;
        _translationOnImage = nowTranslation && onOriginalImage;
        _translationStates = nowTranslation ? states : null;

        if (structuralChange)
        {
            _hoverLine = -1;
            _dragLine = -1;
            _dragging = false;
            Cursor = Cursors.Arrow;
            _plans.Clear();
            InvalidateBackfill();
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    /// <summary>换缩放（DPI / 窗口拟合）。布局计划只依赖源图像素，缩放不重排断行。</summary>
    public void SetZoom(double zoom)
    {
        zoom = Math.Clamp(zoom, 0.05, 8);
        if (Math.Abs(zoom - Zoom) < 0.0005) return;
        Zoom = zoom;
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>底色开关变了。</summary>
    public void SetFillBackground(bool fill)
    {
        if (FillBackground == fill) return;
        FillBackground = fill;
        InvalidateBackfill();
        InvalidateVisual();
    }

    /// <summary>换填充样式（<c>background_fill</c> / <c>blur</c>）。</summary>
    public void SetFillStyle(string? style)
    {
        string next = OcrFillStyle.Normalize(style);
        if (next == FillStyle) return;
        FillStyle = next;
        InvalidateBackfill();
        InvalidateVisual();
    }

    /// <summary>开 / 关反向文字遮罩。</summary>
    public void SetHighlightText(bool on)
    {
        if (HighlightText == on) return;
        HighlightText = on;
        InvalidateVisual();
    }

    /// <summary>让某一行进入视野并选中它（诊断 / 定位用）。</summary>
    public void SelectLine(int index)
    {
        if (_model == null || index < 0 || index >= _model.LineCount) return;
        _model.SelectLine(index);
        BringIntoView(index);
    }

    /// <summary>把某一行滚进视野（<see cref="System.Windows.Controls.ScrollViewer"/> 里也能用）。</summary>
    public void BringIntoView(int index)
    {
        if (index < 0 || index >= _lines.Count) return;
        Rect box = BoxOf(_lines[index]);
        var rect = new Rect(box.X * Zoom, box.Y * Zoom, Math.Max(1, box.Width * Zoom),
            Math.Max(1, box.Height * Zoom));
        InvalidateVisual();
        BringIntoView(rect);
    }

    // ============ 布局 ============

    protected override Size MeasureOverride(Size availableSize) =>
        new(ImageWidth * Zoom, ImageHeight * Zoom);

    protected override Size ArrangeOverride(Size finalSize) => new(ImageWidth * Zoom,
        ImageHeight * Zoom);

    private void OnModelChanged()
    {
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private OcrLayoutPlan PlanFor(int index, string content, bool translated,
        IReadOnlyList<OcrTextLine> layer)
    {
        var key = new LayoutKey(index, content, translated, ImageWidth, ImageHeight);
        return _plans.GetOrAdd(key, _ =>
        {
            OcrTextLine line = layer[index];
            List<Rect>? avoid = null;
            for (int i = 0; i < layer.Count; i++)
            {
                if (i == index) continue;
                Rect bounds = layer[i].Bounds;
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                avoid ??= new List<Rect>(Math.Max(0, layer.Count - 1));
                avoid.Add(bounds);
            }

            return OcrTextPaint.Plan(content, line, translated, ImageWidth, ImageHeight, avoid);
        });
    }

    private OcrLayoutPlan?[] BuildPlans(IReadOnlyList<OcrTextLine> layer, IReadOnlyList<string> text,
        bool translated)
    {
        var plans = new OcrLayoutPlan?[layer.Count];
        for (int i = 0; i < layer.Count; i++)
        {
            string content = i < text.Count ? text[i] : layer[i].Text;
            plans[i] = content.Length == 0 ? null : PlanFor(i, content, translated, layer);
        }

        return plans;
    }

    // ============ 绘制 ============

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(0, 0, ImageWidth * Zoom, ImageHeight * Zoom);

        // 关闭文字层后只留标注：不换底、不画文字 / 填充 / 选区 / 悬停，底下的原图照旧。
        if (AnnotationsOnly)
        {
            if (_annotations is { Empty: false } only && _translation == null)
            {
                dc.PushTransform(new ScaleTransform(Zoom, Zoom));
                PinTextAnnotationPainter.PaintHighlights(dc, only, range => RangeRect(range, 1));
                PinTextAnnotationPainter.PaintLines(dc, only, range => RangeRect(range, 1));
                dc.Pop();
            }

            return;
        }

        // 译文画进原图时底图是截图本身；文字层默认也用原图作底（上游 BackgroundAndText）；
        // 没有原图才退回白纸。P2：底图 + 回填走同一张后台准备好的缓存位图。
        BitmapSource? prepared = FillBackground ? EnsureBackfill() : null;
        if (prepared != null)
        {
            dc.DrawImage(prepared, bounds);
        }
        else if ((ImageBase || TranslationOnImage) && _sourceImage is ImageSource source)
        {
            dc.DrawImage(source, bounds);
        }
        else
        {
            dc.DrawRectangle(Brushes.White, null, bounds);
        }

        dc.PushTransform(new ScaleTransform(Zoom, Zoom));

        IReadOnlyList<OcrTextLine> layer = _translation != null ? _translationLayer ?? _lines : _lines;
        IReadOnlyList<string> text = _translation ?? _model?.Lines ?? Array.Empty<string>();
        bool translated = _translation != null;
        OcrLayoutPlan?[] plans = BuildPlans(layer, text, translated);
        var (selStartLine, selStartChar, selEndLine, selEndChar) = Selection();

        // 高亮压在文字**下面**：WPF 没有 Multiply，只能靠半透明色 + 先画来近似（见绘制器注释）
        if (_annotations is { Empty: false } annotations && _translation == null)
            PinTextAnnotationPainter.PaintHighlights(dc, annotations, range => RangeRect(range, 1));

        // 1) 文字区域的底已在上面按整张缓存位图画完（纯色 / 降采样模糊 + 段落回填）。

        // 2) 反向文字遮罩：整块压暗、字形区域留空（同一份 LayoutPlan）
        if (HighlightText)
        {
            Color mask = OverlayUiSettings.SelectionMaskColor;
            if (mask.A != 0)
            {
                Geometry geometry = OcrTextPaint.HighlightGeometry(
                    plans.OfType<OcrLayoutPlan>(), new Rect(0, 0, ImageWidth, ImageHeight));
                dc.DrawGeometry(new SolidColorBrush(mask), null, geometry);
            }
        }

        // 3) 悬停：整行铺一层更淡的高亮（压在文字下面画，字本身不受影响）。
        if (_translation == null && _hoverLine >= 0 && _hoverLine < layer.Count)
        {
            Rect hover = plans[_hoverLine] is { Lines.Count: > 0 } plan
                ? UnionLineBounds(plan, BoxOf(layer[_hoverLine]))
                : BoxOf(layer[_hoverLine]);
            dc.DrawRectangle(new SolidColorBrush(PrimaryColor(0.12)), null, hover);
        }

        // 4) 文字：字形轮廓几何 + 每行投影（竖排 / 旋转 / 四边投影），不裁剪。
        for (int i = 0; i < layer.Count; i++)
        {
            if (plans[i] is { } plan) OcrTextPaint.Paint(dc, plan);
        }

        // 4b) 译文单元状态：失败描红（可点击重试），待派发 / 流式中描淡边（进度可辨）。
        if (_translation != null && _translationStates != null)
        {
            for (int i = 0; i < layer.Count && i < _translationStates.Count; i++)
            {
                TranslationUnitState state = _translationStates[i];
                if (state == TranslationUnitState.Failed)
                {
                    Rect box = BoxOf(layer[i]);
                    dc.DrawRectangle(FailedFillBrush, FailedOutlinePen, box);
                }
                else if (state is TranslationUnitState.Pending or TranslationUnitState.Streaming)
                {
                    Rect box = BoxOf(layer[i]);
                    dc.DrawRectangle(null, PendingOutlinePen, box);
                }
            }
        }

        if (_translation == null && _model != null && _model.HasSelection)
        {
            DrawSelection(dc, layer, plans, text, selStartLine, selStartChar, selEndLine, selEndChar);
        }
        else if (_translation == null && _model != null && IsKeyboardFocusWithin)
        {
            DrawCaret(dc, layer, plans, text);
        }

        // 线标注画在最上面（文字 / 选区之上）
        if (_annotations is { Empty: false } lines && _translation == null)
            PinTextAnnotationPainter.PaintLines(dc, lines, range => RangeRect(range, 1));

        dc.Pop();
    }

    private static Rect UnionLineBounds(OcrLayoutPlan plan, Rect fallback)
    {
        Rect bounds = plan.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return fallback;
        return bounds;
    }

    private static Rect BoxOf(OcrTextLine line)
    {
        Rect bounds = line.Bounds;
        return new Rect(bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
    }

    private void InvalidateBackfill()
    {
        _backfillGeneration++;
        _pendingBackfillKey = null;
        _backfillCache.Clear();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateBackfill();
        InvalidateVisual();
    }

    /// <summary>
    /// 取当前文字层的背景缓存；没命中就在后台准备整张底图（构造 / 切样式 / DPR 变化都换键），
    /// 完成后回到 UI 线程换掉缓存并重绘。等待期间当前帧只画底图，不阻塞 UI。
    /// </summary>
    private BitmapSource? EnsureBackfill()
    {
        if (!FillBackground || _model == null) return null;

        bool useSourceBase = (ImageBase || TranslationOnImage) && _sourceImage != null;
        IReadOnlyList<OcrTextLine> layer = _translation != null ? _translationLayer ?? _lines : _lines;
        double dpr = DevicePixelRatio;
        Color container = OcrBackfillRenderer.ContainerColor();
        BitmapSource? source = _sourceImage as BitmapSource;
        OcrBackfillCacheKey key = OcrBackfillCacheKey.Create(source, layer, ImageWidth, ImageHeight,
            useSourceBase, fillBackground: true, FillStyle, dpr, container);

        BitmapSource? cached = _backfillCache.Get(key);
        if (cached != null) return cached;
        if (_pendingBackfillKey != null && _pendingBackfillKey.Equals(key)) return null;

        // 源图不在后台线程碰 WPF 非冻结对象：不是冻结的就先拷一份冻结快照。
        if (source != null && !source.IsFrozen)
        {
            try
            {
                source = source.Clone();
                source.Freeze();
            }
            catch (InvalidOperationException)
            {
                source = null;
            }
        }

        BitmapSource? snapshot = source;
        IReadOnlyList<OcrTextLine> layerSnapshot = layer;
        int width = ImageWidth, height = ImageHeight;
        bool useBase = useSourceBase;
        string fillStyle = FillStyle;
        int generation = _backfillGeneration;
        double localDpr = dpr;
        Color localContainer = container;
        _pendingBackfillKey = key;

        _ = Task.Run(() =>
        {
            BitmapSource? built = null;
            try
            {
                built = OcrBackfillRenderer.BuildBackground(snapshot, layerSnapshot, width, height,
                    useBase, fillBackground: true, fillStyle, localDpr, localContainer);
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.OcrBackfill", "背景回填准备失败：" + ex.Message);
            }

            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (generation != _backfillGeneration) return;
                _pendingBackfillKey = null;
                if (built == null) return;
                _backfillCache.Store(key, built);
                InvalidateVisual();
            }));
        });

        return null;
    }

    /// <summary>一段源文本在画布坐标（源图像素）里的矩形；越界 / 空行返回 <c>null</c>。</summary>
    private Rect? RangeRect(PinTextRange range) => RangeRect(range, PixelsPerDip);

    /// <summary>
    /// 同上，但按 <see cref="OcrLayoutPlan"/> 的源图像素几何换算（忽略旧文字度量像素比参数，
    /// 保证导出 png 与屏幕上落点完全一致）。
    /// </summary>
    private Rect? RangeRect(PinTextRange range, double pixelsPerDip)
    {
        _ = pixelsPerDip;
        if (_model == null || _translation != null || range.SourceLine < 0 ||
            range.SourceLine >= _lines.Count || range.SourceLine >= _model.LineCount)
            return null;

        string content = _model.Lines[range.SourceLine];
        OcrLayoutPlan? plan = content.Length == 0
            ? null
            : PlanFor(range.SourceLine, content, false, _lines);
        if (plan == null || plan.Lines.Count == 0)
            return BoxOf(_lines[range.SourceLine]);

        int from = Math.Clamp(range.Start, 0, content.Length);
        int to = Math.Clamp(range.End, from, content.Length);
        Rect union = Rect.Empty;
        foreach (OcrLayoutLine row in plan.Lines)
        {
            int a = Math.Max(from, row.Start);
            int b = Math.Min(to, row.Start + row.Length);
            if (b <= a) continue;
            Rect local = row.LocalRangeRect(a - row.Start, b - row.Start);
            Rect mapped = OcrTextPaint.RowRectBounds(row, local);
            union = union.IsEmpty ? mapped : Rect.Union(union, mapped);
        }

        if (union.IsEmpty)
        {
            OcrLayoutLine row = plan.Lines[^1];
            int localIndex = Math.Clamp(to - row.Start, 0, Math.Max(0, row.PrefixWidths.Length - 1));
            double x = row.PrefixWidths.Length > 0 ? row.PrefixWidths[localIndex] : 0;
            return OcrTextPaint.RowRectBounds(row, new Rect(x, 0, 1.5, Math.Max(2, row.Height)));
        }

        return union;
    }

    /// <summary>当前选区按行拆成源文本区间（没有选区 / 译文态 = 空）。</summary>
    internal IReadOnlyList<PinTextRange> SelectionRanges()
    {
        if (_model == null || _translation != null || !_model.HasSelection)
            return Array.Empty<PinTextRange>();

        var (startLine, startChar, endLine, endChar) = Selection();
        var ranges = new List<PinTextRange>();
        for (int i = startLine; i <= endLine && i < _lines.Count && i < _model.LineCount; i++)
        {
            string content = _model.Lines[i];
            int from = i == startLine ? startChar : 0;
            int to = i == endLine ? endChar : content.Length;
            from = Math.Clamp(from, 0, content.Length);
            to = Math.Clamp(to, from, content.Length);
            if (to > from) ranges.Add(new PinTextRange(i, from, to));
        }

        return ranges;
    }

    private void DrawSelection(DrawingContext dc, IReadOnlyList<OcrTextLine> layer,
        OcrLayoutPlan?[] plans, IReadOnlyList<string> text, int startLine, int startChar,
        int endLine, int endChar)
    {
        var fill = new SolidColorBrush(PrimaryColor(0.28));
        fill.Freeze();
        for (int i = startLine; i <= endLine && i < layer.Count; i++)
        {
            string content = i < text.Count ? text[i] : layer[i].Text;
            int from = i == startLine ? startChar : 0;
            int to = i == endLine ? endChar : content.Length;
            from = Math.Clamp(from, 0, content.Length);
            to = Math.Clamp(to, from, content.Length);
            OcrLayoutPlan? plan = plans[i];
            if (plan == null || plan.Lines.Count == 0)
            {
                Rect box = BoxOf(layer[i]);
                dc.DrawRectangle(fill, null, new Rect(box.X, box.Y, Math.Max(3, box.Height * 0.12),
                    Math.Max(4, box.Height)));
                continue;
            }

            foreach (OcrLayoutLine row in plan.Lines)
            {
                int a = Math.Max(from, row.Start);
                int b = Math.Min(to, row.Start + row.Length);
                if (b <= a) continue;
                Rect local = row.LocalRangeRect(a - row.Start, b - row.Start);
                dc.DrawGeometry(fill, null, OcrTextPaint.RowRectGeometry(row, local));
            }
        }
    }

    private void DrawCaret(DrawingContext dc, IReadOnlyList<OcrTextLine> layer,
        OcrLayoutPlan?[] plans, IReadOnlyList<string> text)
    {
        if (_model == null || _model.CaretLine < 0 || _model.CaretLine >= layer.Count) return;
        int index = _model.CaretLine;
        string content = index < text.Count ? text[index] : layer[index].Text;
        int caret = Math.Clamp(_model.CaretChar, 0, content.Length);
        OcrLayoutPlan? plan = plans[index];
        if (plan == null || plan.Lines.Count == 0) return;

        OcrLayoutLine row = plan.Lines.FirstOrDefault(
            r => caret >= r.Start && caret <= r.Start + r.Length) ?? plan.Lines[^1];
        int localIndex = Math.Clamp(caret - row.Start, 0, Math.Max(0, row.PrefixWidths.Length - 1));
        double x = row.PrefixWidths.Length > 0 ? row.PrefixWidths[localIndex] : 0;
        double height = Math.Max(4, row.Height);
        dc.DrawGeometry(PrimaryBrush(), null,
            OcrTextPaint.RowRectGeometry(row, new Rect(x, 0, 1.6, height)));
    }

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    // ============ 命中 ============

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_model == null) return;
        if (_translation != null)
        {
            int failed = HitTestTranslationFailed(e.GetPosition(this));
            if (failed >= 0)
            {
                TranslationFailedLineClicked?.Invoke(failed);
                e.Handled = true;
            }

            return;
        }

        Focus();
        Point point = e.GetPosition(this);
        (int line, int ch) = HitTest(point);
        if (line < 0)
        {
            _model.ClearSelection();
            _dragLine = -1;
            return;
        }

        if (e.ClickCount >= 2)
        {
            // 照上游：双击 = 选中整行（贴图那边顺手复制这一行；结果窗只是刷新状态）
            _model.SelectLine(line);
            LineDoubleClicked?.Invoke(line);
            _dragLine = -1;
            e.Handled = true;
            return;
        }

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (shift) _model.ExtendCaret(line, ch);
        else _model.SetCaret(line, ch);

        _dragLine = line;
        _dragging = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_model == null) return;
        if (_translation != null)
        {
            if (_hoverLine >= 0)
            {
                _hoverLine = -1;
                InvalidateVisual();
            }

            Cursor = Cursors.Arrow;
            return;
        }

        Point point = e.GetPosition(this);

        if (_dragging && _dragLine >= 0)
        {
            (int line, int ch) = HitTest(point);
            if (line < 0) line = point.Y < 0 ? 0 : _lines.Count - 1;
            if (line >= 0 && line < _lines.Count)
            {
                _model.ExtendCaret(line, ch);
            }

            return;
        }

        int hover = HitTest(point).Line;
        if (hover == _hoverLine) return;
        _hoverLine = hover;
        Cursor = hover >= 0 ? Cursors.IBeam : Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            _dragLine = -1;
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragging) return;
        if (_hoverLine < 0) return;
        _hoverLine = -1;
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    /// <summary>源图像素点 → (所在行, 行内字符下标)。不在任何行上时行号为 -1。</summary>
    internal (int Line, int Char) HitTest(Point point)
    {
        if (_model == null || _translation != null || _lines.Count == 0) return (-1, 0);
        string content = "";
        for (int i = 0; i < _lines.Count && i < _model.LineCount; i++)
        {
            content = _model.Lines[i];
            if (content.Length == 0) continue;
            OcrLayoutPlan plan = PlanFor(i, content, false, _lines);
            if (plan.TryHit(point, out int charIndex))
                return (i, Math.Clamp(charIndex, 0, content.Length));
        }

        for (int i = 0; i < _lines.Count && i < _model.LineCount; i++)
        {
            if (!_lines[i].Quad.Contains(point)) continue;
            content = _model.Lines[i];
            int ch = content.Length == 0
                ? 0
                : Math.Clamp(PlanFor(i, content, false, _lines).NearestChar(point), 0, content.Length);
            return (i, ch);
        }

        return (-1, 0);
    }

    /// <summary>源图像素点 → (行号, 行内字符下标)，兼容旧调用；<see cref="HitTest(Point)"/> 的别名。</summary>
    internal (int Line, int Char) Locate(Point point) => HitTest(point);

    /// <summary>
    /// 当前选区在**画布 DIP**（未含 RenderTransform）里的外接矩形；没有选区返回 <c>null</c>。
    /// 文字层用它把「复制 / 标注」工具条摆在选区旁边。
    /// </summary>
    internal Rect? SelectionBounds()
    {
        if (_model == null || _translation != null || !_model.HasSelection || _lines.Count == 0)
            return null;

        Rect union = Rect.Empty;
        foreach (PinTextRange range in SelectionRanges())
        {
            Rect? piece = RangeRect(range, 1);
            if (piece == null) continue;
            union = union.IsEmpty ? piece.Value : Rect.Union(union, piece.Value);
        }

        if (union.IsEmpty) return null;
        union.Scale(Zoom, Zoom);
        return union;
    }

    /// <summary>旧版按字符前缀宽度命中；新布局保留静态换算工具供选区 / 自测复用。</summary>
    internal static int CharIndexAt(IReadOnlyList<double> prefixWidths, double x)
    {
        if (prefixWidths.Count == 0) return 0;
        if (x <= 0) return 0;
        if (x >= prefixWidths[^1]) return prefixWidths.Count - 1;
        int low = 0, high = prefixWidths.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (prefixWidths[middle] <= x) low = middle;
            else high = middle - 1;
        }

        return low;
    }

    private (int StartLine, int StartChar, int EndLine, int EndChar) Selection()
    {
        if (_model == null) return (0, 0, 0, 0);

        int anchorLine = _model.AnchorLine, anchorChar = _model.AnchorChar;
        int caretLine = _model.CaretLine, caretChar = _model.CaretChar;

        bool forward = anchorLine < caretLine ||
                       (anchorLine == caretLine && anchorChar <= caretChar);
        return forward
            ? (anchorLine, anchorChar, caretLine, caretChar)
            : (caretLine, caretChar, anchorLine, anchorChar);
    }

    /// <summary>译文模式下点中的失败单元下标（画布 DIP → 源图像素；没有失败 / 没点中返回 -1）。</summary>
    internal int HitTestTranslationFailed(Point dip)
    {
        if (_translationLayer == null || _translationStates == null) return -1;
        double zoom = Zoom > 0.0001 ? Zoom : 1;
        Point point = new(dip.X / zoom, dip.Y / zoom);
        for (int i = 0; i < _translationLayer.Count && i < _translationStates.Count; i++)
        {
            if (_translationStates[i] != TranslationUnitState.Failed) continue;
            if (_translationLayer[i].Quad.Contains(point)) return i;
        }

        return -1;
    }

    private static Brush FailedFillBrush { get; } = FreezeBrush(Color.FromArgb(36, 220, 48, 48));

    private static Pen FailedOutlinePen { get; } = FreezePen(Color.FromArgb(210, 220, 48, 48), 1.5);

    private static Pen PendingOutlinePen { get; } = FreezePen(Color.FromArgb(80, 43, 108, 246), 1.0);

    private static Brush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FreezePen(Color color, double thickness)
    {
        var pen = new Pen(FreezeBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static Brush PrimaryBrush() => Theme("PrimaryBrush", Color.FromRgb(0x2B, 0x6C, 0xF6));

    private static Color PrimaryColor(double alpha)
    {
        Color color = (Theme("PrimaryBrush", Color.FromRgb(0x2B, 0x6C, 0xF6)) as SolidColorBrush)?.Color
                      ?? Color.FromRgb(0x2B, 0x6C, 0xF6);
        return Color.FromArgb((byte)Math.Round(alpha * 255), color.R, color.G, color.B);
    }

    private static Brush Theme(string key, Color fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
