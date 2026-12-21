using System;
using System.Collections.Generic;
using System.Globalization;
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
/// 所以文字与原始行框永远对得上，缩放只改变观感。
/// </para>
/// </remarks>
internal sealed class CaptureOcrCanvas : FrameworkElement
{
    private readonly Dictionary<int, FormattedText> _textCache = new();
    private readonly Dictionary<int, double> _sizeCache = new();
    private readonly OcrBackfillCache _backfillCache = new();
    private OcrBackfillCacheKey? _pendingBackfillKey;
    private int _backfillGeneration;

    private OcrTextEditModel? _model;
    private IReadOnlyList<OcrTextLine> _lines = Array.Empty<OcrTextLine>();
    private IReadOnlyList<string>? _translation;
    private IReadOnlyList<OcrTextLine>? _translationLayer;
    private ImageSource? _sourceImage;
    private bool _translationOnImage;
    private PinTextAnnotationDocument? _annotations;

    private int _hoverLine = -1;
    private int _dragLine = -1;
    private bool _dragging;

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
        _model.Changed += OnModelChanged;
        InvalidateBackfill();
        ResetMeasure();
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

    /// <summary>
    /// 把文字层换成译文 / 换回原文。译文模式下**只读**：不画选区与光标、点不中行，
    /// 这样译文不会被误编辑，划选仍交给窗口里的「复制译文」。
    /// </summary>
    /// <param name="lines">译文（null = 切回原文）。</param>
    /// <param name="layer">译文落在哪些行框上（null = 与文字层一一对应）。</param>
    /// <param name="onOriginalImage">译文画在截图上（底图换原图，照上游 originalImageTranslation）。</param>
    public void SetTranslation(IReadOnlyList<string>? lines, IReadOnlyList<OcrTextLine>? layer = null,
        bool onOriginalImage = false)
    {
        if (ReferenceEquals(_translation, lines) && ReferenceEquals(_translationLayer, layer) &&
            _translationOnImage == onOriginalImage)
        {
            return;
        }

        _translation = lines;
        _translationLayer = lines == null ? null : layer ?? _lines;
        _translationOnImage = lines != null && onOriginalImage;
        _hoverLine = -1;
        _dragLine = -1;
        _dragging = false;
        Cursor = Cursors.Arrow;
        InvalidateBackfill();
        ResetMeasure();
        InvalidateVisual();
    }

    /// <summary>换缩放（DPI / 窗口拟合）。</summary>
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

    private void ResetMeasure()
    {
        _textCache.Clear();
        _sizeCache.Clear();
    }

    private void OnModelChanged()
    {
        _textCache.Clear();
        InvalidateVisual();
        SelectionChanged?.Invoke();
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
                PinTextAnnotationPainter.PaintHighlights(dc, only, RangeRect);
                PinTextAnnotationPainter.PaintLines(dc, only, RangeRect);
                dc.Pop();
            }

            return;
        }

        // 译文画进原图时底图是截图本身（上游 originalImageTranslation 的画布）。
        // 文字层默认也用原图作底（上游 OcrPresentationMode::BackgroundAndText）：原图 + 回填 + 文字；
        // 没有原图才退回白纸（纯文本结果页）。P2：底图 + 回填走同一张后台准备好的缓存位图。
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
        var (selStartLine, selStartChar, selEndLine, selEndChar) = Selection();

        // 高亮压在文字**下面**：WPF 没有 Multiply，只能靠半透明色 + 先画来近似（见绘制器注释）
        if (_annotations is { Empty: false } annotations && _translation == null)
            PinTextAnnotationPainter.PaintHighlights(dc, annotations, RangeRect);

        // 1) 文字区域的底已在上面按整张缓存位图画完（纯色 / 降采样模糊 + 段落回填）。

        // 2) 反向文字遮罩：整块压暗、字形区域留空（上游 setTextHighlighting 的 viewport - textRegions）
        if (HighlightText) DrawTextHighlight(dc, layer, text);

        // 3) 悬停：整行铺一层更淡的高亮（系统文本选择的观感；虚线框像「贴纸」）。
        //    压在文字下面画，字本身不受影响。
        if (_translation == null && _hoverLine >= 0 && _hoverLine < layer.Count)
            dc.DrawRectangle(new SolidColorBrush(PrimaryColor(0.12)), null, BoxOf(layer[_hoverLine]));

        // 4) 文字
        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            string content = i < text.Count ? text[i] : line.Text;
            Rect box = BoxOf(line);

            if (content.Length == 0) continue;

            FormattedText formatted = TextFor(i, content, line);
            formatted.SetForegroundBrush(OcrTextPaint.Brush(line.TextColor));
            double top = box.Y + (box.Height - formatted.Height) / 2;
            var origin = new Point(box.X, top);

            dc.PushClip(new RectangleGeometry(box));
            dc.DrawText(formatted, origin);
            dc.Pop();
        }

        if (_translation == null && _model != null && _model.HasSelection)
        {
            DrawSelection(dc, text, selStartLine, selStartChar, selEndLine, selEndChar);
        }
        else if (_translation == null && _model != null && IsKeyboardFocusWithin)
        {
            DrawCaret(dc, text);
        }

        // 线标注画在最上面（文字 / 选区之上）
        if (_annotations is { Empty: false } lines && _translation == null)
            PinTextAnnotationPainter.PaintLines(dc, lines, RangeRect);

        dc.Pop();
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
        System.Windows.Media.Color localContainer = container;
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

    /// <summary>
    /// 反向文字遮罩：整块画布铺遮罩色，字形矩形挖空（EvenOdd）。
    /// 与上游 <c>viewport.subtracted(textRegions)</c> 同一个形状。
    /// </summary>
    private void DrawTextHighlight(DrawingContext dc, IReadOnlyList<OcrTextLine> layer,
        IReadOnlyList<string> text)
    {
        Color mask = OverlayUiSettings.SelectionMaskColor;
        if (mask.A == 0) return;

        var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geometry.Children.Add(new RectangleGeometry(new Rect(0, 0, ImageWidth, ImageHeight)));

        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            string content = i < text.Count ? text[i] : line.Text;
            Rect box = BoxOf(line);

            Rect hole;
            if (content.Length == 0)
            {
                hole = new Rect(box.X, box.Y, Math.Max(1, box.Width * 0.1), box.Height);
            }
            else
            {
                FormattedText formatted = TextFor(i, content, line);
                double top = box.Y + (box.Height - formatted.Height) / 2;
                double width = Math.Min(box.Width,
                    Math.Max(1, formatted.WidthIncludingTrailingWhitespace));
                hole = new Rect(box.X, top, width, Math.Max(1, formatted.Height));
            }

            geometry.Children.Add(new RectangleGeometry(hole));
        }

        dc.DrawGeometry(new SolidColorBrush(mask), null, geometry);
    }

    /// <summary>一段源文本在画布坐标（源图像素）里的矩形；越界 / 空行返回 <c>null</c>。</summary>
    private Rect? RangeRect(PinTextRange range) => RangeRect(range, PixelsPerDip);
    /// <summary>
    /// 同上，但文字度量按 <paramref name="pixelsPerDip"/> 算：导出 png 时传 1，
    /// 保证标注落点与**源图像素**一致（屏幕上那个像素比是显示器给的）。
    /// </summary>
    private Rect? RangeRect(PinTextRange range, double pixelsPerDip)
    {
        if (_model == null || range.SourceLine < 0 || range.SourceLine >= _lines.Count) return null;
        if (range.SourceLine >= _model.LineCount) return null;

        OcrTextLine line = _lines[range.SourceLine];
        string content = _model.Lines[range.SourceLine];
        Rect box = BoxOf(line);

        int from = Math.Clamp(range.Start, 0, content.Length);
        int to = Math.Clamp(range.End, from, content.Length);

        double x1 = box.X + PrefixWidth(range.SourceLine, line, content, from, pixelsPerDip);
        double x2 = box.X + PrefixWidth(range.SourceLine, line, content, to, pixelsPerDip);
        if (x2 - x1 < 1.5) x2 = x1 + 1.5;

        double height = Math.Max(4, box.Height);
        double top = box.Y + (box.Height - height) / 2;
        return new Rect(x1, top, x2 - x1, height);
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

    private void DrawSelection(DrawingContext dc, IReadOnlyList<string> text, int startLine,
        int startChar, int endLine, int endChar)
    {
        var fill = new SolidColorBrush(PrimaryColor(0.28));
        for (int i = startLine; i <= endLine && i < _lines.Count; i++)
        {
            OcrTextLine line = _lines[i];
            string content = i < text.Count ? text[i] : line.Text;
            Rect box = BoxOf(line);

            int from = i == startLine ? startChar : 0;
            int to = i == endLine ? endChar : content.Length;
            from = Math.Clamp(from, 0, content.Length);
            to = Math.Clamp(to, from, content.Length);

            double height = Math.Max(4, box.Height);
            double top = box.Y + (box.Height - height) / 2;
            if (content.Length == 0)
            {
                dc.DrawRectangle(fill, null, new Rect(box.X, top, Math.Max(3, box.Height * 0.12),
                    height));
                continue;
            }

            double x1 = box.X + PrefixWidth(i, line, content, from, PixelsPerDip);
            double x2 = box.X + PrefixWidth(i, line, content, to, PixelsPerDip);
            if (x2 - x1 < 1.5) x2 = x1 + 1.5;
            dc.DrawRectangle(fill, null, new Rect(x1, top, x2 - x1, height));
        }
    }

    private void DrawCaret(DrawingContext dc, IReadOnlyList<string> text)
    {
        if (_model == null || _model.CaretLine >= _lines.Count) return;

        int index = _model.CaretLine;
        OcrTextLine line = _lines[index];
        string content = index < text.Count ? text[index] : line.Text;
        int caret = Math.Clamp(_model.CaretChar, 0, content.Length);
        Rect box = BoxOf(line);
        double x = box.X + PrefixWidth(index, line, content, caret, PixelsPerDip);
        double height = Math.Max(4, box.Height * 0.92);
        dc.DrawRectangle(PrimaryBrush(), null,
            new Rect(x, box.Y + (box.Height - height) / 2, 1.6, height));
    }

    private FormattedText TextFor(int index, string content, OcrTextLine line)
    {
        double available = Math.Max(1, BoxOf(line).Width);
        if (_textCache.TryGetValue(index, out FormattedText? cached) &&
            cached.Text == content && Math.Abs(cached.MaxTextWidth - available) < 0.5)
        {
            return cached;
        }

        (FormattedText text, double fitted) = OcrTextPaint.Fit(content, line, PixelsPerDip);
        _textCache[index] = text;
        _sizeCache[index] = fitted;
        return text;
    }

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    /// <summary>前 <paramref name="count"/> 个字符的宽度（源图像素）。</summary>
    private double PrefixWidth(int index, OcrTextLine line, string content, int count,
        double pixelsPerDip)
    {
        if (count <= 0) return 0;
        double size = BestSize(index, content, line);
        if (count >= content.Length)
            return OcrTextPaint.Create(content, size, pixelsPerDip).WidthIncludingTrailingWhitespace;

        return OcrTextPaint.Create(content[..count], size, pixelsPerDip)
            .WidthIncludingTrailingWhitespace;
    }

    private double BestSize(int index, string content, OcrTextLine line)
    {
        if (_sizeCache.TryGetValue(index, out double size)) return size;

        TextFor(index, content, line);
        if (_sizeCache.TryGetValue(index, out size)) return size;
        return line.FontSize ?? Math.Max(1, BoxOf(line).Height * 0.82);
    }

    // ============ 命中 ============

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_model == null || _translation != null) return;

        Focus();
        Point point = e.GetPosition(this);
        (int line, double x) = HitTest(point);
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

        int ch = CharAt(line, x);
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
            (int line, double x) = HitTest(point);
            if (line < 0) line = point.Y < 0 ? 0 : _lines.Count - 1;
            if (line >= 0 && line < _lines.Count)
            {
                _model.ExtendCaret(line, CharAt(line, x));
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

    /// <summary>DIP 点 → (行号, 行内 x)。不在任何行上时行号为 -1。</summary>
    internal (int Line, double X) HitTest(Point point)
    {
        double ix = point.X / Zoom;
        double iy = point.Y / Zoom;

        for (int i = 0; i < _lines.Count; i++)
        {
            OcrTextLine line = _lines[i];
            Rect bounds = BoxOf(line);
            if (!line.Quad.Contains(new Point(ix, iy))) continue;
            return (i, ix - bounds.X);
        }

        return (-1, 0);
    }

    /// <summary>
    /// 当前选区在**画布 DIP**（未含 RenderTransform）里的外接矩形；没有选区返回 <c>null</c>。
    /// 文字层用它把「复制 / 标注」工具条摆在选区旁边。
    /// </summary>
    internal Rect? SelectionBounds()
    {
        if (_model == null || _translation != null || !_model.HasSelection || _lines.Count == 0)
            return null;

        var (startLine, startChar, endLine, endChar) = Selection();
        var text = _model.Lines;
        Rect union = Rect.Empty;

        for (int i = startLine; i <= endLine && i < _lines.Count; i++)
        {
            OcrTextLine line = _lines[i];
            string content = i < text.Count ? text[i] : line.Text;
            Rect box = BoxOf(line);

            int from = i == startLine ? startChar : 0;
            int to = i == endLine ? endChar : content.Length;
            from = Math.Clamp(from, 0, content.Length);
            to = Math.Clamp(to, from, content.Length);

            double height = Math.Max(4, box.Height);
            double top = box.Y + (box.Height - height) / 2;

            Rect piece;
            if (content.Length == 0)
            {
                piece = new Rect(box.X, top, Math.Max(3, box.Height * 0.12), height);
            }
            else
            {
                double x1 = box.X + PrefixWidth(i, line, content, from, PixelsPerDip);
                double x2 = box.X + PrefixWidth(i, line, content, to, PixelsPerDip);
                if (x2 - x1 < 1.5) x2 = x1 + 1.5;
                piece = new Rect(x1, top, x2 - x1, height);
            }

            union = union.IsEmpty ? piece : Rect.Union(union, piece);
        }

        if (union.IsEmpty) return null;
        union.Scale(Zoom, Zoom);
        return union;
    }

    /// <summary>行内 x（源图像素）→ 字符下标。</summary>
    internal int CharAt(int line, double x)
    {
        if (_model == null || line < 0 || line >= _lines.Count) return 0;
        if (line >= _model.LineCount) return 0;

        string content = _model.Lines[line];
        if (content.Length == 0 || x <= 0) return 0;

        double available = Math.Max(1, BoxOf(_lines[line]).Width);
        double size = BestSize(line, content, _lines[line]);

        // 二分：宽度随字符数单调增长
        int low = 0, high = content.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            var prefix = OcrTextPaint.Create(content[..middle], size, PixelsPerDip);
            if (prefix.WidthIncludingTrailingWhitespace <= x) low = middle;
            else high = middle - 1;
        }

        return low;
    }

    /// <summary>纯函数版命中：<paramref name="prefixWidths"/>[k] = 前 k 个字符的宽度。</summary>
    internal static int CharIndexAt(IReadOnlyList<double> prefixWidths, double x)
    {
        if (prefixWidths.Count == 0) return 0;
        if (x <= 0) return 0;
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
