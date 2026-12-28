using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    private OcrLuminanceRange[]? _blurRanges;
    private int _blurRangesGeneration = -1;
    private IReadOnlyList<OcrTextLine>? _blurRangesLayer;
    private BitmapSource? _blurRangesBackground;

    private readonly OcrBackfillCache _backfillCache = new();
    private OcrPlanSlots _sourcePlans = new();
    private OcrPlanSlots _translationPlans = new();
    private IReadOnlyList<OcrTextLine>? _translationPlansLayer;
    private PlanPrepJob? _planJob;
    private BackfillJob? _backfillJob;
    private int _layerGeneration;
    private int _backfillGeneration;
    private int _renderCount;
    private int _planJobsStarted;
    private int _plansBuilt;
    private int _planInvalidateCount;
    private bool _pendingZoomLayout;
    private ScaleTransform _zoomTransform = FrozenZoom(1);
    private OcrBackfillCacheKey? _cachedBackfillKey;
    private IReadOnlyList<OcrTextLine>? _cachedKeyLayer;
    private ImageSource? _cachedKeySource;
    private bool _cachedKeyUseSourceBase;
    private bool _cachedKeyFill;
    private string _cachedKeyFillStyle = "";
    private double _cachedKeyDpr;
    private Color _cachedKeyContainer;
    private int _cachedKeyWidth;
    private int _cachedKeyHeight;

    private static ScaleTransform FrozenZoom(double zoom)
    {
        var transform = new ScaleTransform(zoom, zoom);
        transform.Freeze();
        return transform;
    }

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

    // —— 译文选区（只读、可选可复制；与源文字层选区独立）——
    private readonly TranslationSelection _translationSelection = new();
    private IReadOnlyList<OcrTextLine>? _translationSelectionLayer;

    // #3110 译文扩展空间 / 拟合（同一源图 + 同一批行几何复用；换图或换层才重新扫描）
    private OcrImage? _translationOcrImage;
    private BitmapSource? _translationOcrImageSource;
    private OcrTranslationSpace? _translationSpace;
    private BitmapSource? _translationSpaceImage;
    private IReadOnlyList<OcrTextLine>? _translationSpaceLayer;
    private OcrTranslationFitter? _translationFitter;
    private IReadOnlyList<OcrTextLine>? _effectiveTranslationLayer;
    private IReadOnlyList<OcrTextLine>? _effectiveTranslationRaw;
    private IReadOnlyList<string>? _effectiveTranslationTexts;
    private BitmapSource? _effectiveTranslationSource;
    private int[]? _effectiveTranslationPendingStates;
    private bool _translationDragging;
    private bool _translationDraggingBox;
    private Point? _translationDragAnchor;
    private Rect _translationDragBox = Rect.Empty;

    private IReadOnlyList<string> TextOf(IReadOnlyList<OcrTextLine> layer) =>
        _translation ?? _model?.Lines ?? Array.Empty<string>();

    public CaptureOcrCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        IsVisibleChanged += (_, _) => HandleVisibilityChanged();
        UpdateBitmapScalingMode();
    }

    /// <summary>
    /// 画布缩放 × DPR 正好落在 1 物理像素比 1 源像素时，底图用最近邻直拷，避免 WPF 线性采样把
    /// 进度条 / 引导线等 1px 细节抹灰；其它缩放仍用默认高质量插值。
    /// </summary>
    private void UpdateBitmapScalingMode()
    {
        BitmapScalingMode mode = Math.Abs(Zoom * DevicePixelRatio - 1.0) < 0.01
            ? BitmapScalingMode.NearestNeighbor
            : BitmapScalingMode.Linear;
        if (RenderOptions.GetBitmapScalingMode(this) != mode)
            RenderOptions.SetBitmapScalingMode(this, mode);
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

    /// <summary>排版计划槽命中 / 未命中计数（当前层槽按行命中；避免绘制帧里重复构造布局）。</summary>
    internal int LayoutCacheHits => (int)(_sourcePlans.Hits + _translationPlans.Hits);

    internal int LayoutCacheMisses => (int)(_sourcePlans.Misses + _translationPlans.Misses);

    /// <summary>当前已落槽的排版计划数（原文层 + 译文层）。</summary>
    internal int LayoutCacheCount => _sourcePlans.PopulatedCount + _translationPlans.PopulatedCount;

    /// <summary>当前层排版槽容量（= 两层层行数之和，不参与淘汰）。</summary>
    internal int LayoutCacheCapacity => _sourcePlans.Count + _translationPlans.Count;

    /// <summary>两层层槽位总容量（冒烟 / 自测断言用）。</summary>
    internal int LayoutSlotCount => LayoutCacheCapacity;

    /// <summary>后台排版计划任务启动次数（单飞 / 空闲断言用）。</summary>
    internal int PlanJobsStarted => _planJobsStarted;

    /// <summary>实际构建的排版计划数（同步 + 后台提交；增量只重算变化行）。</summary>
    internal int PlansBuilt => _plansBuilt;

    /// <summary>OnRender 调用次数（空闲 1s 断言无持续渲染）。</summary>
    internal int RenderCount => _renderCount;

    /// <summary>计划任务完成后请求重绘的次数（取消 / 过期回调不应增加）。</summary>
    internal int PlanInvalidateCount => _planInvalidateCount;

    /// <summary>回填缓存是否已有结果（单槽：0 / 1；换图 / 关窗释放）。</summary>
    internal int BackfillCacheCount => _backfillCache.Key != null ? 1 : 0;

    /// <summary>是否还有后台回填任务在途。</summary>
    internal bool BackfillPending => _backfillJob != null;

    /// <summary>是否还有后台排版计划 / 字形预热任务在途。</summary>
    internal bool PlansPending => _planJob != null;

    /// <summary>当前画布全部缓存条目数（排版计划槽 + 回填底图；冒烟 / 自测核对换图后不增长）。</summary>
    internal int CacheEntryCount => LayoutCacheCount + BackfillCacheCount;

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

    /// <summary>用户改了选区 / 文字（界面据此刷新状态行）；也用于贴图工具条显隐。</summary>
    public event Action? SelectionChanged;

    /// <summary>用户触发了译文选区变化（划选 / 整行 / 框选 / 清空 / 全选）；结果窗与贴图据此刷新状态与工具条。</summary>
    public event Action? TranslationSelectionChanged;

    /// <summary>光标所在的行（-1 = 不在任何行上）。</summary>
    public int HoverLine => _hoverLine;

    /// <summary>当前是否有选区（工具栏据此显隐；译文层选区与源文字层选区各自独立）。</summary>
    internal bool IsSelecting => _translation != null
        ? _translationSelection.HasSelection(_translation, CurrentTranslationPlans())
        : _model is { HasSelection: true };

    /// <summary>当前显示的是译文选区还是源文字层选区（供窗口决定复制哪边）。</summary>
    internal bool IsTranslationSelecting => _translation != null &&
        _translationSelection.HasSelection(_translation, CurrentTranslationPlans());

    /// <summary>译文选区文本（没有译文 / 没有选区 = 空串）。</summary>
    internal string TranslationSelectionText => _translation != null
        ? _translationSelection.ExtractText(_translation, CurrentTranslationPlans())
        : "";

    /// <summary>译文选区按单元拆成的字符区间（没开译文 / 没有选区 = 空表）。</summary>
    internal IReadOnlyList<TranslationTextRange> TranslationSelectionRanges() => _translation != null
        ? _translationSelection.Ranges(_translation, CurrentTranslationPlans())
        : Array.Empty<TranslationTextRange>();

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

    /// <summary>画布当前是否就是这份已附着源（同一模型 / 行层 / 尺寸且未在译文层）。</summary>
    internal bool IsAttachedTo(OcrTextEditModel model, IReadOnlyList<OcrTextLine> lines,
        int imageWidth, int imageHeight) =>
        ReferenceEquals(_model, model) && ReferenceEquals(_lines, lines) &&
        ImageWidth == Math.Max(1, imageWidth) && ImageHeight == Math.Max(1, imageHeight) &&
        _translation == null && _translationLayer == null;

    public void Attach(OcrTextEditModel model, IReadOnlyList<OcrTextLine> lines, int imageWidth,
        int imageHeight)
    {
        if (_model != null) _model.Changed -= OnModelChanged;
        _model = model;
        _lines = lines;
        _translation = null;
        _translationLayer = null;
        _translationOnImage = false;
        _translationStates = null;
        _translationSelection.Clear();
        _translationSelectionLayer = null;
        ClearTranslationFit();
        _translationDragging = false;
        _translationDraggingBox = false;
        _translationDragBox = Rect.Empty;
        _translationDragAnchor = null;
        ImageWidth = Math.Max(1, imageWidth);
        ImageHeight = Math.Max(1, imageHeight);
        ResetPlans(_lines.Count);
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
        ClearTranslationFit();
        InvalidateBackfill();
        InvalidateVisual();
    }

    private void ClearTranslationFit()
    {
        _translationOcrImage = null;
        _translationOcrImageSource = null;
        _translationSpace = null;
        _translationSpaceImage = null;
        _translationSpaceLayer = null;
        _translationFitter = null;
        _effectiveTranslationLayer = null;
        _effectiveTranslationRaw = null;
        _effectiveTranslationTexts = null;
        _effectiveTranslationSource = null;
        _effectiveTranslationPendingStates = null;
    }

    /// <summary>
    /// 译文当前实际用于排版 / 命中 / 选区 / 绘制的行层：按 #3110 的空间分析与拟合结果附加
    /// <see cref="OcrTextLine.TranslationRect"/>。没有源图 / 空间分析失败 / 失配时退回原始层。
    /// </summary>
    private IReadOnlyList<OcrTextLine> EffectiveTranslationLayer()
    {
        if (_translation == null) return _lines;
        IReadOnlyList<OcrTextLine> raw = _translationLayer ?? _lines;
        BitmapSource? source = _sourceImage as BitmapSource;
        int[]? pendingStates = SnapshotPendingStates();
        if (_effectiveTranslationLayer != null &&
            ReferenceEquals(_effectiveTranslationRaw, raw) &&
            ReferenceEquals(_effectiveTranslationTexts, _translation) &&
            ReferenceEquals(_effectiveTranslationSource, source) &&
            PendingEqual(_effectiveTranslationPendingStates, pendingStates))
        {
            return _effectiveTranslationLayer;
        }

        IReadOnlyList<OcrTextLine> effective = raw;
        if (source != null && raw.Count > 0 && _translation.Count > 0)
        {
            if (_translationSpace == null || _translationFitter == null ||
                !ReferenceEquals(_translationSpaceImage, source) ||
                !_translationSpace.Matches(raw))
            {
                if (!ReferenceEquals(_translationOcrImageSource, source) || _translationOcrImage == null)
                {
                    _translationOcrImage = OcrImage.FromBitmapSource(source);
                    _translationOcrImageSource = source;
                }

                OcrTranslationSpace? space = OcrTranslationSpace.Analyze(_translationOcrImage, raw);
                if (space != null && space.Matches(raw))
                {
                    _translationSpace = space;
                    _translationFitter = new OcrTranslationFitter(space);
                }
                else
                {
                    _translationSpace = null;
                    _translationFitter = null;
                }

                _translationSpaceImage = source;
                _translationSpaceLayer = raw;
            }

            if (_translationSpace != null && _translationFitter != null &&
                _translationSpace.Matches(raw))
            {
                HashSet<int>? pending = null;
                if (pendingStates != null)
                {
                    for (int i = 0; i < pendingStates.Length; i++)
                    {
                        if (pendingStates[i] == 0) continue;
                        pending ??= new HashSet<int>();
                        pending.Add(i);
                    }
                }

                IReadOnlyList<Rect> rects = _translationFitter.Fit(raw, _translation,
                    OcrTextPaint.Measurer, pending);
                if (rects.Count == raw.Count)
                {
                    var fitted = new List<OcrTextLine>(raw.Count);
                    bool changed = false;
                    for (int i = 0; i < raw.Count; i++)
                    {
                        Rect rect = rects[i];
                        if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                        {
                            fitted.Add(raw[i].WithTranslationRect(rect));
                            changed = true;
                        }
                        else
                        {
                            fitted.Add(raw[i]);
                        }
                    }

                    if (changed) effective = fitted;
                }
            }
        }

        _effectiveTranslationLayer = effective;
        _effectiveTranslationRaw = raw;
        _effectiveTranslationTexts = _translation;
        _effectiveTranslationSource = source;
        _effectiveTranslationPendingStates = pendingStates;
        return effective;
    }

    private int[]? SnapshotPendingStates()
    {
        if (_translationStates == null) return null;
        var flags = new int[_translationStates.Count];
        for (int i = 0; i < flags.Length; i++)
        {
            TranslationUnitState state = _translationStates[i];
            flags[i] = state is TranslationUnitState.Pending or TranslationUnitState.Streaming ? 1 : 0;
        }

        return flags;
    }

    private static bool PendingEqual(int[]? left, int[]? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left == null || right == null || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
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
    /// 把文字层换成译文 / 换回原文。译文模式**只读但可交互**：划选、双击整行、框选、复制选中文本
    /// （不能直接编辑译文）；源文字层选区与译文选区各自独立保留。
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
        _effectiveTranslationLayer = null;
        _effectiveTranslationTexts = null;
        _effectiveTranslationPendingStates = null;

        // P6：译文层可只读划选 / 整行 / 框选；流式增量重排后夹取，不越界。
        // 源文字层选区（_model）与译文选区（_translationSelection）各自独立；切回原文保留译文选区，
        // 切回同一译文层（同一组落点）继续保留；换了一层（新会话 / 重新翻译）才清。
        if (nowTranslation)
        {
            IReadOnlyList<string> translationText = lines ?? Array.Empty<string>();
            if (_translationSelectionLayer != null &&
                !ReferenceEquals(_translationSelectionLayer, resolvedLayer))
            {
                _translationSelection.Clear();
            }

            _translationSelectionLayer = resolvedLayer;
            _translationSelection.Clamp(translationText);
        }

        if (structuralChange)
        {
            _hoverLine = -1;
            _dragLine = -1;
            _dragging = false;
            _translationDragging = false;
            _translationDraggingBox = false;
            _translationDragBox = Rect.Empty;
            _translationDragAnchor = null;
            Cursor = nowTranslation ? Cursors.Arrow : Cursors.IBeam;
            CancelPlanPrep();
            _layerGeneration++;
            if (nowTranslation)
            {
                IReadOnlyList<OcrTextLine> translationLayer = resolvedLayer ?? _lines;
                if (!ReferenceEquals(_translationPlansLayer, translationLayer))
                {
                    _translationPlans = new OcrPlanSlots(translationLayer.Count);
                    _translationPlansLayer = translationLayer;
                }
            }

            ClearTranslationFit();
            InvalidateBackfill();
            InvalidateMeasure();
        }
        else if (_translationDragging)
        {
            _translationDragging = false;
            _translationDraggingBox = false;
            _translationDragBox = Rect.Empty;
            _translationDragAnchor = null;
            try { ReleaseMouseCapture(); } catch { /* 未捕获 */ }
        }

        InvalidateVisual();
        if (nowTranslation) { SelectionChanged?.Invoke(); TranslationSelectionChanged?.Invoke(); }
    }

    /// <summary>
    /// 释放画布持有的缓存与引用（关窗 / 换图）：取消在途回填、清排版计划与回填底图、
    /// 清译文 / 源文字层选区与模型订阅，避免窗口切换后继续占着旧图与旧几何。
    /// </summary>
    internal void ReleaseCaches()
    {
        InvalidateBackfill();
        ResetPlans();
        if (_model != null) _model.Changed -= OnModelChanged;
        _model = null;
        _lines = Array.Empty<OcrTextLine>();
        _translation = null;
        _translationLayer = null;
        _translationStates = null;
        _translationPlansLayer = null;
        _translationSelection.Clear();
        _translationSelectionLayer = null;
        ClearTranslationFit();
        _translationDragging = false;
        _translationDraggingBox = false;
        _translationDragBox = Rect.Empty;
        _translationDragAnchor = null;
        _sourceImage = null;
        _annotations = null;
        _hoverLine = -1;
        _dragLine = -1;
        _dragging = false;
        InvalidateVisual();
    }

    /// <summary>换缩放（DPI / 窗口拟合）。布局计划只依赖源图像素，缩放不重排断行。</summary>
    public void SetZoom(double zoom)
    {
        zoom = Math.Clamp(zoom, OcrCanvasCoordinates.MinimumZoom, OcrCanvasCoordinates.MaximumZoom);
        if (Math.Abs(zoom - Zoom) < 0.0005) return;
        Zoom = zoom;
        _zoomTransform = FrozenZoom(zoom);
        UpdateBitmapScalingMode();
        if (IsVisible)
        {
            InvalidateMeasure();
            InvalidateVisual();
        }
        else
        {
            _pendingZoomLayout = true;
        }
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
        Rect rect = OcrCanvasCoordinates.DocumentToCanvas(box, Zoom);
        rect = new Rect(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height));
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
        // 编辑一行只让该行内容 key 失效（槽位保留其余行）；不取消全部有效槽，也不起新任务。
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private void ResetPlans(int sourceCount = 0)
    {
        CancelPlanPrep();
        _layerGeneration++;
        _sourcePlans = new OcrPlanSlots(sourceCount);
        _translationPlans = new OcrPlanSlots();
        _translationPlansLayer = null;
    }

    private void CancelPlanPrep()
    {
        PlanPrepJob? job = _planJob;
        _planJob = null;
        job?.Cancel();
    }

    private void CancelPendingBackfill()
    {
        _backfillGeneration++;
        BackfillJob? job = _backfillJob;
        _backfillJob = null;
        job?.Cancel();
    }

    private void HandleVisibilityChanged()
    {
        if (!IsVisible)
        {
            SuspendBackgroundWork();
            return;
        }

        if (_pendingZoomLayout)
        {
            _pendingZoomLayout = false;
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    /// <summary>画布不可见 / 切离文字页签 / 最小化：取消在途排版计划与回填（已完成槽位与底图保留）。</summary>
    internal void SuspendBackgroundWork()
    {
        CancelPlanPrep();
        CancelPendingBackfill();
    }

    /// <summary>画布重新可见 / 窗口还原：重绘并按已有槽位补齐未完成部分。</summary>
    internal void ResumeBackgroundWork()
    {
        if (!IsVisible) return;
        if (_pendingZoomLayout)
        {
            _pendingZoomLayout = false;
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    private OcrPlanSlots SlotsFor(bool translated, int count)
    {
        OcrPlanSlots slots = translated ? _translationPlans : _sourcePlans;
        if (slots.Count == count) return slots;
        CancelPlanPrep();
        slots = new OcrPlanSlots(count);
        if (translated) _translationPlans = slots;
        else _sourcePlans = slots;
        return slots;
    }

    private OcrLayoutPlan PlanFor(int index, string content, bool translated,
        IReadOnlyList<OcrTextLine> layer)
    {
        OcrTextLine line = layer[index];
        Rect translationRect = translated && line.HasTranslationRect ? line.TranslationRect : Rect.Empty;
        var key = new LayoutKey(index, content, translated, ImageWidth, ImageHeight, translationRect);
        OcrPlanSlots slots = SlotsFor(translated, layer.Count);
        if (slots.TryGet(index, key, out OcrLayoutPlan? cached) && cached != null) return cached;

        OcrLayoutPlan plan = BuildPlan(content, line, translated, ImageWidth, ImageHeight, layer, index);
        _plansBuilt++;
        slots.Set(index, key, plan);
        return plan;
    }

    private static OcrLayoutPlan BuildPlan(string content, OcrTextLine line, bool translated,
        int imageWidth, int imageHeight, IReadOnlyList<OcrTextLine> layer, int index)
    {
        List<Rect>? avoid = null;
        for (int i = 0; i < layer.Count; i++)
        {
            if (i == index) continue;
            Rect bounds = layer[i].Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            avoid ??= new List<Rect>(Math.Max(0, layer.Count - 1));
            avoid.Add(bounds);
        }

        return OcrTextPaint.Plan(content, line, translated, imageWidth, imageHeight, avoid);
    }

    private OcrLayoutPlan?[] BuildPlans(IReadOnlyList<OcrTextLine> layer, IReadOnlyList<string> text,
        bool translated)
    {
        int count = layer.Count;
        var plans = new OcrLayoutPlan?[count];
        if (count == 0) return plans;

        OcrPlanSlots slots = SlotsFor(translated, count);
        var keys = new LayoutKey[count];
        var contents = new string[count];
        List<int>? missing = null;
        int missingChars = 0;
        for (int i = 0; i < count; i++)
        {
            string content = i < text.Count ? text[i] : layer[i].Text;
            contents[i] = content;
            Rect translationRect = translated && layer[i].HasTranslationRect
                ? layer[i].TranslationRect
                : Rect.Empty;
            keys[i] = new LayoutKey(i, content, translated, ImageWidth, ImageHeight, translationRect);
            if (content.Length == 0) continue;
            if (slots.TryGet(i, keys[i], out OcrLayoutPlan? cached) && cached != null)
            {
                plans[i] = cached;
            }
            else
            {
                missing ??= new List<int>();
                missing.Add(i);
                missingChars += content.Length;
            }
        }

        if (missing == null) return plans;

        // 小改动（编辑一行 / 流式首个增量）同步算完，画布立刻更新；
        // 首次打开长文 / 4K 多行把排版测量与字形预热放后台，避免 UI 线程一次阻塞上百毫秒。
        // 槽位容量 = 当前层行数，后台写完不回淘汰自己：完成后必然 missing == 0。
        if (missing.Count <= 2 && missingChars <= 600)
        {
            foreach (int i in missing)
            {
                OcrLayoutPlan plan = BuildPlan(contents[i], layer[i], translated, ImageWidth, ImageHeight,
                    layer, i);
                _plansBuilt++;
                slots.Set(i, keys[i], plan);
                plans[i] = plan;
            }

            return plans;
        }

        EnsurePlanJob(slots, layer, contents, translated, keys, missing);
        return plans;
    }

    private void EnsurePlanJob(OcrPlanSlots slots, IReadOnlyList<OcrTextLine> layer, string[] contents,
        bool translated, LayoutKey[] keys, List<int> missing)
    {
        string signature = BuildPlanSignature(translated, layer.Count, contents, keys, missing);
        if (_planJob is { Cancelled: false } existing &&
            string.Equals(existing.Signature, signature, StringComparison.Ordinal))
        {
            return;
        }

        CancelPlanPrep();
        int generation = _layerGeneration;
        int width = ImageWidth, height = ImageHeight;
        OcrTextLine[] layerSnapshot = layer.ToArray();
        int[] missingIndices = missing.ToArray();
        var job = new PlanPrepJob(generation, translated, slots, keys, missingIndices, signature);
        _planJob = job;
        _planJobsStarted++;

        _ = Task.Run(() =>
        {
            var built = new OcrLayoutPlan?[layerSnapshot.Length];
            try
            {
                try
                {
                    foreach (int i in missingIndices)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        if (job.Cancelled) return;
                        if (generation != Volatile.Read(ref _layerGeneration)) return;
                        built[i] = BuildPlan(contents[i], layerSnapshot[i], translated, width, height,
                            layerSnapshot, i);
                        OcrTextPaint.Warm(built[i]);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("CapturePro.OcrLayout", "后台排版计划准备失败：" + ex.Message);
                }

                if (job.Cancelled || job.Token.IsCancellationRequested) return;
                if (generation != Volatile.Read(ref _layerGeneration)) return;
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(new Action(() => ApplyPlanResults(job, built)));
            }
            finally
            {
                job.Dispose();
            }
        });
    }

    private string BuildPlanSignature(bool translated, int count, string[] contents, LayoutKey[] keys,
        List<int> missing)
    {
        var signatureBuilder = new System.Text.StringBuilder();
        signatureBuilder.Append(_layerGeneration).Append('|').Append(translated ? '1' : '0').Append('|')
            .Append(ImageWidth).Append('x').Append(ImageHeight).Append('|').Append(count);
        foreach (int i in missing)
        {
            LayoutKey key = keys[i];
            signatureBuilder.Append('\u001F').Append(i).Append(':').Append(contents[i]).Append(':')
                .Append(key.TranslationRect.X).Append(',').Append(key.TranslationRect.Y).Append(',')
                .Append(key.TranslationRect.Width).Append(',').Append(key.TranslationRect.Height);
        }

        return signatureBuilder.ToString();
    }

    private bool ApplyPlanResults(PlanPrepJob job, OcrLayoutPlan?[] built)
    {
        if (job.Cancelled) return false;
        if (!ReferenceEquals(_planJob, job)) return false;
        if (job.Generation != _layerGeneration) return false;
        OcrPlanSlots current = job.Translated ? _translationPlans : _sourcePlans;
        if (!ReferenceEquals(job.Slots, current)) return false;

        _planJob = null;
        bool any = false;
        foreach (int i in job.MissingIndices)
        {
            OcrLayoutPlan? plan = i >= 0 && i < built.Length ? built[i] : null;
            if (plan == null) continue;
            if (job.Slots.HasConflictingKey(i, job.Keys[i])) continue;
            job.Slots.Set(i, job.Keys[i], plan);
            _plansBuilt++;
            any = true;
        }

        if (any && IsVisible)
        {
            _planInvalidateCount++;
            InvalidateVisual();
        }

        return any;
    }

    /// <summary>自测：直接对当前层跑一次 BuildPlans（返回仍缺计划的行数）。</summary>
    internal int BuildPlansForTest()
    {
        IReadOnlyList<OcrTextLine> layer = _translation != null ? EffectiveTranslationLayer() : _lines;
        IReadOnlyList<string> text = TextOf(layer);
        OcrLayoutPlan?[] plans = BuildPlans(layer, text, _translation != null);
        int missing = 0;
        foreach (OcrLayoutPlan? plan in plans)
            if (plan == null) missing++;
        return missing;
    }

    internal PlanPrepJob? CurrentPlanJobForTest => _planJob;

    internal bool ApplyPlanResultsForTest(PlanPrepJob job, OcrLayoutPlan?[] built) =>
        ApplyPlanResults(job, built);

    /// <summary>当前层第 index 行的排版计划（冒烟矩阵核对断行 / 字号与设备缩放无关；空行 / 越界 = null）。</summary>
    internal OcrLayoutPlan? LayoutPlanAt(int index)
    {
        IReadOnlyList<OcrTextLine> layer = _translation != null ? EffectiveTranslationLayer() : _lines;
        IReadOnlyList<string> text = _translation ?? _model?.Lines ?? Array.Empty<string>();
        if (index < 0 || index >= layer.Count || index >= text.Count) return null;
        string content = text[index];
        return content.Length == 0 ? null : PlanFor(index, content, _translation != null, layer);
    }

    // ============ 绘制 ============

    protected override void OnRender(DrawingContext dc)
    {
        _renderCount++;
        RenderCore(dc);
    }

    private void RenderCore(DrawingContext dc)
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

        dc.PushTransform(_zoomTransform);

        IReadOnlyList<OcrTextLine> layer = _translation != null ? EffectiveTranslationLayer() : _lines;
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
        //    纯色底按填充底色判对比度；模糊底按实际背景位图的逐行亮度范围判。
        bool blurStyle = OcrFillStyle.IsBlur(FillStyle);
        bool hasBlurBackground = FillBackground && blurStyle && _sourceImage != null && prepared != null;
        OcrLuminanceRange[]? blurRanges = null;
        if (hasBlurBackground)
        {
            if (_blurRanges == null || _blurRangesGeneration != _backfillGeneration ||
                !ReferenceEquals(_blurRangesLayer, layer) ||
                !ReferenceEquals(_blurRangesBackground, prepared))
            {
                _blurRanges = OcrBackfillRenderer.SampleBlurRanges(prepared!, layer,
                    solidBackgroundFill: false);
                _blurRangesGeneration = _backfillGeneration;
                _blurRangesLayer = layer;
                _blurRangesBackground = prepared;
            }

            blurRanges = _blurRanges;
        }

        for (int i = 0; i < layer.Count; i++)
        {
            OcrLayoutPlan? plan = plans[i];
            if (plan == null) continue;
            if (!FillBackground || (blurStyle && _sourceImage != null && prepared == null))
            {
                OcrTextPaint.Paint(dc, plan);
                continue;
            }

            OcrTextLine line = layer[i];
            bool solid = !blurStyle || _sourceImage == null || line.SmartMergeTranslation;
            OcrLuminanceRange range = blurRanges != null && i < blurRanges.Length
                ? blurRanges[i]
                : OcrLuminanceRange.Empty;
            OcrTextPaint.PaintWithInk(dc, plan,
                rowColor => OcrImageRenderer.ResolveInk(line, rowColor, solid, range));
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
        else if (_translation != null)
        {
            DrawTranslationSelection(dc, layer, plans, text);
            DrawTranslationDragBox(dc);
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
        CancelPendingBackfill();
        _backfillCache.Clear();
        _cachedBackfillKey = null;
        _cachedKeyLayer = null;
        _cachedKeySource = null;
        _cachedKeyFillStyle = "";
        _blurRanges = null;
        _blurRangesGeneration = -1;
        _blurRangesLayer = null;
        _blurRangesBackground = null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateBitmapScalingMode();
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
        OcrBackfillCacheKey key;
        if (_cachedBackfillKey != null &&
            ReferenceEquals(_cachedKeyLayer, layer) &&
            ReferenceEquals(_cachedKeySource, source) &&
            _cachedKeyUseSourceBase == useSourceBase &&
            _cachedKeyFill &&
            string.Equals(_cachedKeyFillStyle, FillStyle, StringComparison.Ordinal) &&
            _cachedKeyDpr.Equals(dpr) &&
            _cachedKeyContainer == container &&
            _cachedKeyWidth == ImageWidth && _cachedKeyHeight == ImageHeight)
        {
            key = _cachedBackfillKey;
        }
        else
        {
            key = OcrBackfillCacheKey.Create(source, layer, ImageWidth, ImageHeight,
                useSourceBase, fillBackground: true, FillStyle, dpr, container);
            _cachedBackfillKey = key;
            _cachedKeyLayer = layer;
            _cachedKeySource = source;
            _cachedKeyUseSourceBase = useSourceBase;
            _cachedKeyFill = true;
            _cachedKeyFillStyle = FillStyle;
            _cachedKeyDpr = dpr;
            _cachedKeyContainer = container;
            _cachedKeyWidth = ImageWidth;
            _cachedKeyHeight = ImageHeight;
        }

        BitmapSource? cached = _backfillCache.Get(key);
        if (cached != null) return cached;
        if (_backfillJob != null)
        {
            if (_backfillJob.Key.Equals(key)) return null;
            CancelPendingBackfill();
        }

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
        var job = new BackfillJob(key, generation);
        _backfillJob = job;
        CancellationToken token = job.Token;

        _ = Task.Run(() =>
        {
            BitmapSource? built = null;
            try
            {
                try
                {
                    built = OcrBackfillRenderer.BuildBackground(snapshot, layerSnapshot, width, height,
                        useBase, fillBackground: true, fillStyle, localDpr, localContainer, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("CapturePro.OcrBackfill", "背景回填准备失败：" + ex.Message);
                }

                if (job.Cancelled || token.IsCancellationRequested) return;
                if (generation != Volatile.Read(ref _backfillGeneration)) return;
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(new Action(() => ApplyBackfillResults(job, built)));
            }
            finally
            {
                job.Dispose();
            }
        });

        return null;
    }

    private void ApplyBackfillResults(BackfillJob job, BitmapSource? built)
    {
        if (job.Cancelled || !ReferenceEquals(_backfillJob, job)) return;
        _backfillJob = null;
        if (job.Generation != _backfillGeneration) return;
        if (built == null) return;
        _backfillCache.Store(job.Key, built);
        if (IsVisible) InvalidateVisual();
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

    /// <summary>译文态的排版计划（只读缓存；没开译文 / 没落点 = 空表）。绘制与选区抽取共用同一份。</summary>
    private OcrLayoutPlan?[] CurrentTranslationPlans()
    {
        if (_translation == null) return Array.Empty<OcrLayoutPlan?>();
        IReadOnlyList<OcrTextLine> layer = EffectiveTranslationLayer();
        OcrLayoutPlan?[] plans = new OcrLayoutPlan?[layer.Count];
        for (int i = 0; i < layer.Count; i++)
        {
            string content = i < _translation.Count ? _translation[i] ?? "" : "";
            plans[i] = content.Length == 0 ? null : PlanFor(i, content, true, layer);
        }

        return plans;
    }

    /// <summary>
    /// 选区 / 拖动框 / 光标等在源图像素坐标下画到画布（整体已乘 <see cref="Zoom"/>）。
    /// 译文选区高亮与源文字层同一口径；失败 / 待派发描边已在上面画过，这里不盖。
    /// </summary>
    private void DrawTranslationSelection(DrawingContext dc, IReadOnlyList<OcrTextLine> layer,
        OcrLayoutPlan?[] plans, IReadOnlyList<string> text)
    {
        if (!_translationSelection.HasSelection(text, plans)) return;

        var fill = new SolidColorBrush(PrimaryColor(0.28));
        fill.Freeze();
        foreach (TranslationTextRange range in _translationSelection.Ranges(text, plans))
        {
            if (range.Unit < 0 || range.Unit >= layer.Count || range.Unit >= text.Count) continue;
            string content = text[range.Unit] ?? "";
            int from = Math.Clamp(range.Start, 0, content.Length);
            int to = Math.Clamp(range.End, from, content.Length);
            if (to <= from) continue;
            OcrLayoutPlan? plan = range.Unit < plans.Length ? plans[range.Unit] : null;
            if (plan == null || plan.Lines.Count == 0)
            {
                Rect box = BoxOf(layer[range.Unit]);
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

        // 线性选区在终点画一条光标（框选不画；译文只读，光标只是位置提示）。
        if (_translationSelection.Linear() is { } linear)
        {
            int unit = linear.EndUnit;
            int caret = linear.EndChar;
            if (unit < 0 || unit >= plans.Length || unit >= text.Count) return;
            string content = text[unit] ?? "";
            OcrLayoutPlan? plan = plans[unit];
            if (plan == null || plan.Lines.Count == 0) return;
            caret = Math.Clamp(caret, 0, content.Length);
            OcrLayoutLine row = plan.Lines.FirstOrDefault(
                r => caret >= r.Start && caret <= r.Start + r.Length) ?? plan.Lines[^1];
            int localIndex = Math.Clamp(caret - row.Start, 0, Math.Max(0, row.PrefixWidths.Length - 1));
            double x = row.PrefixWidths.Length > 0 ? row.PrefixWidths[localIndex] : 0;
            double height = Math.Max(4, row.Height);
            dc.DrawGeometry(PrimaryBrush(), null,
                OcrTextPaint.RowRectGeometry(row, new Rect(x, 0, 1.6, height)));
        }
    }

    /// <summary>框选拖动中的矩形提示（源图像素；虚线描边 + 淡填充）。</summary>
    private void DrawTranslationDragBox(DrawingContext dc)
    {
        if (!_translationDraggingBox || _translationDragBox.IsEmpty ||
            _translationDragBox.Width <= 0 || _translationDragBox.Height <= 0) return;
        var fill = new SolidColorBrush(PrimaryColor(0.10));
        fill.Freeze();
        var pen = new Pen(PrimaryBrush(), 1.2) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        dc.DrawRectangle(fill, pen, _translationDragBox);
    }

    /// <summary>清空译文选区（窗口「原文 / 译文」切换或 Esc 用；不动源文字层选区）。</summary>
    internal void ClearTranslationSelection()
    {
        if (_translation == null) return;
        if (_translationSelection.Mode == TranslationSelection.ModeKind.None) return;
        _translationSelection.Clear();
        _translationDragging = false;
        _translationDraggingBox = false;
        _translationDragBox = Rect.Empty;
        _translationDragAnchor = null;
        InvalidateVisual();
        TranslationSelectionChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>全选当前译文（Ctrl+A 用；没译文时什么也不做）。</summary>
    internal void SelectAllTranslation()
    {
        if (_translation == null || _translation.Count == 0) return;
        _translationSelection.SelectAll(_translation);
        InvalidateVisual();
        TranslationSelectionChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>画布局部 DIP → 译文（单元, 字符）命中。</summary>
    internal (int Unit, int Char) HitTestTranslationFromCanvas(Point dip) =>
        HitTestTranslation(OcrCanvasCoordinates.CanvasToDocument(dip, Zoom));

    /// <summary>源图像素点 → 译文（单元, 字符）命中；没开译文 / 没有译文返回 (-1, 0)。</summary>
    internal (int Unit, int Char) HitTestTranslation(Point point)
    {
        if (_translation == null) return (-1, 0);
        IReadOnlyList<OcrTextLine> layer = EffectiveTranslationLayer();
        return OcrSelectionHitTest.HitTest(_translation, layer, CurrentTranslationPlans(), point);
    }

    /// <summary>画布局部 DIP → 译文（单元, 字符），拖选到文字外时夹到最近的单元 / 字符。</summary>
    internal (int Unit, int Char) HitTestTranslationClampedFromCanvas(Point dip) =>
        HitTestTranslationClamped(OcrCanvasCoordinates.CanvasToDocument(dip, Zoom));

    /// <summary>源图像素点 → 译文（单元, 字符），拖选到文字外时夹到最近的单元 / 字符。</summary>
    internal (int Unit, int Char) HitTestTranslationClamped(Point point)
    {
        if (_translation == null) return (-1, 0);
        IReadOnlyList<OcrTextLine> layer = EffectiveTranslationLayer();
        return OcrSelectionHitTest.HitTestClamped(_translation, layer, CurrentTranslationPlans(), point);
    }

    /// <summary>译文选区在画布 DIP（未含 RenderTransform）里的外接矩形；没有选区返回 null。</summary>
    internal Rect? TranslationSelectionBounds()
    {
        if (_translation == null) return null;
        IReadOnlyList<OcrTextLine> layer = EffectiveTranslationLayer();
        OcrLayoutPlan?[] plans = CurrentTranslationPlans();
        IReadOnlyList<TranslationTextRange> ranges = _translationSelection.Ranges(_translation, plans);
        if (ranges.Count == 0) return null;

        Rect union = Rect.Empty;
        foreach (TranslationTextRange range in ranges)
        {
            Rect? piece = TranslationRangeRect(range, layer, plans);
            if (piece == null) continue;
            union = union.IsEmpty ? piece.Value : Rect.Union(union, piece.Value);
            _ = range;
        }

        if (union.IsEmpty) return null;
        return OcrCanvasCoordinates.DocumentToCanvas(union, Zoom);
    }

    private static Rect? TranslationRangeRect(TranslationTextRange range, IReadOnlyList<OcrTextLine> layer,
        OcrLayoutPlan?[] plans)
    {
        if (range.Unit < 0 || range.Unit >= layer.Count) return null;
        OcrLayoutPlan? plan = range.Unit < plans.Length ? plans[range.Unit] : null;
        string content = plan?.Text ?? "";
        if (plan == null || plan.Lines.Count == 0)
        {
            Rect box = BoxOf(layer[range.Unit]);
            return box;
        }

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
            OnTranslationMouseDown(e);
            return;
        }

        Point dip = e.GetPosition(this);
        (int line, int ch) = HitTestFromCanvas(dip);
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
            OnTranslationMouseMove(e);
            return;
        }

        Point dip = e.GetPosition(this);

        if (_dragging && _dragLine >= 0)
        {
            (int line, int ch) = HitTestClampedFromCanvas(dip);
            if (line >= 0 && line < _lines.Count)
            {
                _model.ExtendCaret(line, ch);
            }

            return;
        }

        int hover = HitTestFromCanvas(dip).Line;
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

        if (_translationDragging)
        {
            _translationDragging = false;
            if (_translationDraggingBox && _translation != null)
            {
                // 松手时才把框选矩形交给选区模型：拖动过程中只画提示框，不反复求交
                _translationSelection.SetBox(_translationDragBox);
            }

            _translationDraggingBox = false;
            _translationDragBox = Rect.Empty;
            _translationDragAnchor = null;
            try { ReleaseMouseCapture(); } catch { /* 未捕获 */ }
            InvalidateVisual();
            TranslationSelectionChanged?.Invoke();
            SelectionChanged?.Invoke();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragging || _translationDragging) return;
        if (_hoverLine < 0) return;
        _hoverLine = -1;
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    /// <summary>指针捕获意外丢失（切窗 / 关窗 / 系统抢占）时收尾，避免拖选状态卡住。</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        bool changed = false;
        if (_dragging)
        {
            _dragging = false;
            _dragLine = -1;
        }

        if (_translationDragging)
        {
            bool box = _translationDraggingBox && _translation != null && !_translationDragBox.IsEmpty;
            Rect finalBox = _translationDragBox;
            _translationDragging = false;
            _translationDraggingBox = false;
            _translationDragBox = Rect.Empty;
            _translationDragAnchor = null;
            if (box) _translationSelection.SetBox(finalBox);
            changed = true;
        }

        if (changed)
        {
            InvalidateVisual();
            TranslationSelectionChanged?.Invoke();
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>
    /// 译文态（只读）：左键 = 划选 / 双击整行 / Shift 扩展；Alt+拖动 = 框选（源图像素矩形，与排版计划求交）。
    /// 空处单击 = 清除选区；失败单元点击 = 重试该单元（不改变选区）。
    /// </summary>
    private void OnTranslationMouseDown(MouseButtonEventArgs e)
    {
        IReadOnlyList<string> text = _translation ?? Array.Empty<string>();
        if (text.Count == 0) return;

        Point dip = e.GetPosition(this);
        Point point = OcrCanvasCoordinates.CanvasToDocument(dip, Zoom);

        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (!alt)
        {
            int failedHit = HitTestTranslationFailed(dip);
            if (failedHit >= 0)
            {
                TranslationFailedLineClicked?.Invoke(failedHit);
                e.Handled = true;
                return;
            }
        }

        if (e.ClickCount >= 2)
        {
            (int hitUnit, _) = HitTestTranslation(point);
            if (hitUnit >= 0)
            {
                Focus();
                _translationSelection.SelectUnit(hitUnit, (text[hitUnit] ?? "").Length);
                _translationDragging = false;
                _translationDraggingBox = false;
                InvalidateVisual();
                TranslationSelectionChanged?.Invoke();
                SelectionChanged?.Invoke();
                LineDoubleClicked?.Invoke(hitUnit);
                e.Handled = true;
                return;
            }
        }

        if (alt)
        {
            _translationDragging = true;
            _translationDraggingBox = true;
            _translationDragAnchor = point;
            _translationDragBox = new Rect(point, new Size(0.5, 0.5));
            CaptureMouse();
            e.Handled = true;
            return;
        }

        (int unit, int ch) = HitTestTranslation(point);
        if (unit < 0)
        {
            // 空处按下：先清掉旧选区；继续拖动就是框选（与 Alt+拖动同一套矩形求交），
            // 只是单击 / 双击空处仍然等于清选区。
            _translationSelection.Clear();
            _translationDragging = true;
            _translationDraggingBox = true;
            _translationDragAnchor = point;
            _translationDragBox = new Rect(point, new Size(0.5, 0.5));
            CaptureMouse();
            InvalidateVisual();
            TranslationSelectionChanged?.Invoke();
            SelectionChanged?.Invoke();
            e.Handled = true;
            return;
        }

        Focus();
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (shift) _translationSelection.ExtendCaret(unit, ch);
        else _translationSelection.SetCaret(unit, ch);

        _translationDragging = true;
        _translationDraggingBox = false;
        _translationDragBox = Rect.Empty;
        _translationDragAnchor = null;
        CaptureMouse();
        InvalidateVisual();
        TranslationSelectionChanged?.Invoke();
        SelectionChanged?.Invoke();
        e.Handled = true;
    }

    private void OnTranslationMouseMove(MouseEventArgs e)
    {
        if (_hoverLine >= 0)
        {
            _hoverLine = -1;
            InvalidateVisual();
        }

        Point dip = e.GetPosition(this);
        Point point = OcrCanvasCoordinates.CanvasToDocument(dip, Zoom);

        if (_translationDragging)
        {
            if (_translationDraggingBox)
            {
                _translationDragBox = NormalizedBox(point);
                InvalidateVisual();
                return;
            }

            (int dragUnit, int dragChar) = HitTestTranslationClamped(point);
            if (dragUnit >= 0)
            {
                _translationSelection.ExtendCaret(dragUnit, dragChar);
                InvalidateVisual();
                TranslationSelectionChanged?.Invoke();
                SelectionChanged?.Invoke();
            }

            return;
        }

        // 鼠标悬停在译文文字 / 失败单元上显示 IBeam，其余箭头（译文只读，但可划选）
        bool overText = HitTestTranslation(point).Unit >= 0;
        bool overFailed = HitTestTranslationFailed(dip) >= 0;
        Cursor = overText || overFailed ? Cursors.IBeam : Cursors.Arrow;
    }

    private Rect NormalizedBox(Point point)
    {
        if (_translationDraggingBox && _translationDragAnchor is { } anchor)
        {
            return new Rect(
                Math.Min(anchor.X, point.X),
                Math.Min(anchor.Y, point.Y),
                Math.Abs(point.X - anchor.X),
                Math.Abs(point.Y - anchor.Y));
        }

        return new Rect(point, new Size(0.5, 0.5));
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

    /// <summary>画布局部 DIP（鼠标事件坐标）→ (所在行, 行内字符下标)。</summary>
    internal (int Line, int Char) HitTestFromCanvas(Point dip) =>
        HitTest(OcrCanvasCoordinates.CanvasToDocument(dip, Zoom));

    /// <summary>画布局部 DIP → (行, 字符)，拖选到文字 / 画布外时夹到最近的合法位置。</summary>
    internal (int Line, int Char) HitTestClampedFromCanvas(Point dip) =>
        HitTestClamped(OcrCanvasCoordinates.CanvasToDocument(dip, Zoom));

    /// <summary>源图像素点 → (所在行, 行内字符下标)。不在任何行上时行号为 -1。</summary>
    internal (int Line, int Char) HitTest(Point point)
    {
        if (_model == null || _translation != null || _lines.Count == 0) return (-1, 0);
        return OcrSelectionHitTest.HitTest(_model.Lines, _lines, SourcePlans(), point);
    }

    /// <summary>
    /// 拖选夹取：优先直接命中；落在文字 / 画布外时按同一份排版计划的几何取最近行与最近字符，
    /// 保证拖出画布再松手也停在最近的字符边界，而不是跳回行首或旧行。
    /// </summary>
    internal (int Line, int Char) HitTestClamped(Point point)
    {
        if (_model == null || _translation != null || _lines.Count == 0) return (-1, 0);
        return OcrSelectionHitTest.HitTestClamped(_model.Lines, _lines, SourcePlans(), point);
    }

    /// <summary>源文字层当前排版计划（与绘制 / 选区同一份 <see cref="PlanFor"/> 缓存）。</summary>
    private OcrLayoutPlan?[] SourcePlans()
    {
        if (_model == null) return Array.Empty<OcrLayoutPlan?>();
        int count = Math.Min(_lines.Count, _model.LineCount);
        var plans = new OcrLayoutPlan?[count];
        for (int i = 0; i < count; i++)
        {
            string content = _model.Lines[i];
            if (content.Length > 0) plans[i] = PlanFor(i, content, false, _lines);
        }

        return plans;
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
        return OcrCanvasCoordinates.DocumentToCanvas(union, Zoom);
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
        Point point = OcrCanvasCoordinates.CanvasToDocument(dip, Zoom);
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

    /// <summary>后台排版计划任务：统一持有取消源与代际，完成回调按代际 / 任务身份 / key 校验后落槽。</summary>
    internal sealed class PlanPrepJob
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _cts;
        private volatile bool _cancelled;

        public PlanPrepJob(int generation, bool translated, OcrPlanSlots slots, LayoutKey[] keys,
            int[] missingIndices, string signature)
        {
            Generation = generation;
            Translated = translated;
            Slots = slots;
            Keys = keys;
            MissingIndices = missingIndices;
            Signature = signature;
            _cts = new CancellationTokenSource();
            Token = _cts.Token;
        }

        public int Generation { get; }

        public bool Translated { get; }

        public OcrPlanSlots Slots { get; }

        public LayoutKey[] Keys { get; }

        public int[] MissingIndices { get; }

        public string Signature { get; }

        public CancellationToken Token { get; }

        public bool Cancelled => _cancelled;

        public void Cancel()
        {
            lock (_gate)
            {
                _cancelled = true;
                try
                {
                    _cts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 任务已经结束
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                CancellationTokenSource? cts = _cts;
                _cts = null;
                cts?.Dispose();
            }
        }
    }

    /// <summary>后台背景回填任务：取消源只由本对象持有与释放，回调按代际 / 任务身份校验。</summary>
    private sealed class BackfillJob
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _cts;
        private volatile bool _cancelled;

        public BackfillJob(OcrBackfillCacheKey key, int generation)
        {
            Key = key;
            Generation = generation;
            _cts = new CancellationTokenSource();
            Token = _cts.Token;
        }

        public OcrBackfillCacheKey Key { get; }

        public int Generation { get; }

        public CancellationToken Token { get; }

        public bool Cancelled => _cancelled;

        public void Cancel()
        {
            lock (_gate)
            {
                _cancelled = true;
                try
                {
                    _cts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 任务已经结束
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                CancellationTokenSource? cts = _cts;
                _cts = null;
                cts?.Dispose();
            }
        }
    }
}
