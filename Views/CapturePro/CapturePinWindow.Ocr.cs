using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;

namespace LTools.Views.CapturePro;

/// <summary>
/// 贴图上的文字：两套形态共用一份识别结果。
/// </summary>
/// <remarks>
/// <para>
/// **文字层**（<c>show_text_recognition_results</c>，P4-j）：原图作底、每行按原图行框铺回去
/// （照上游 <c>OcrPresentationMode::BackgroundAndText</c>：原图 + 每行填充 + 重画的文字），
/// 可拖动选择、复制、双击一行直接复制。坐标 = 源图像素 × (<c>_zoom / _scale</c>)。
/// </para>
/// <para>
/// **关闭「显示文字」= 纯原图**：文字层收起、选区清空、复制 / 标注工具条收起，任何位置都不再
/// 拦截鼠标（拖动 / 滚轮 / 菜单照旧）。识别结果留着，再点「显示文字」秒开。
/// </para>
/// <para>
/// **已画注记在关闭态仍可见**：只铺一层不接鼠标、不参与选中的标注覆盖层
/// （<see cref="CaptureOcrCanvas.SetAnnotationsOnly"/>），不影响拖动 / 缩放。
/// </para>
/// <para>
/// **识别只按需跑**：贴图贴上来**不做**任何后台识别（用户要求：贴图不要自动文字识别）。
/// 第一次点「显示文字」才去识别，结果留着，退出再进不必重跑。
/// </para>
/// <para>
/// **鼠标可达的出口**：贴图不抢焦点（<c>WS_EX_NOACTIVATE</c>），键盘 Ctrl+C 走不到这里，
/// 所以出口都挂在右键菜单与双击上（文字层），选区旁另有复制 / 标注工具条。
/// </para>
/// </remarks>
public partial class CapturePinWindow
{
    private PinOcrPhase _ocrPhase = PinOcrPhase.Idle;
    private bool _ocrMode;
    private bool _ocrSubscribed;

    /// <summary>最近一次识别结果（退出文字层后仍留着，再点「显示文字」不必重跑）。</summary>
    private OcrTextEditModel? _ocrModel;
    private IReadOnlyList<OcrTextLine> _ocrLayer = Array.Empty<OcrTextLine>();
    private string _ocrText = "";

    /// <summary>文字层自己的平移（与 <c>PanTransform</c> 同步，但各自一份，别让两个元素共用一个变换）。</summary>
    private TranslateTransform? _ocrPan;

    /// <summary>识别轮次：退出 / 关窗 / 换图都会加一，在途结果回来时据此丢弃。</summary>
    private int _ocrRun;

    /// <summary>在途识别取消源：退出文字层 / 换图 / 关窗时取消解码与逐行估色。</summary>
    private CancellationTokenSource? _ocrCts;

    // —— 关闭态标注覆盖层（只画已画的注记，不接鼠标、不参与选中）——

    private bool _annotationOverlay;
    private string _selectedText = "";      // 当前选中的文字（工具条字数 / 冒烟断言用）

    // —— 快速文字标注（P9-d3，照上游 screenshotpinnedtextannotation.cpp）——

    /// <summary>标注文档（源文本一变就整体作废；贴回时按记录里的载荷恢复）。</summary>
    private PinTextAnnotationDocument? _annotations;

    /// <summary>贴回时带过来的载荷：等识别结果回来、算完指纹再校验。</summary>
    private string _annotationPending = "";

    /// <summary>上一次见到的文本签名（区分「只是选区变了」与「文字被改了」）。</summary>
    private string _annotationTextSignature = "";

    /// <summary>样式面板在编辑哪一种工具（<c>null</c> = 还没选过）。</summary>
    private PinTextAnnotationTool? _annotationTool;

    /// <summary>样式面板开着没有。</summary>
    private bool _annotationStyleOpen;

    /// <summary>冒烟夹具：给一份结果就不跑真 OCR（与 <see cref="CapturePinWindow.LiveFrame"/> 同一套做法）。</summary>
    internal RecognizeResult? OcrFixture = null;

    /// <summary>文字层开着没有（贴图右键菜单里叫「显示文字」）。</summary>
    internal bool OcrMode => _ocrMode;

    /// <summary>文字层真的铺在贴图上（识别缓存 Ready 但已退出时是 false；菜单勾选只认它）。</summary>
    internal bool OcrActive => _ocrMode && _ocrModel != null && _ocrPhase == PinOcrPhase.Ready;

    /// <summary>关闭态标注覆盖层铺着没有（只画已画的注记，不接鼠标）。</summary>
    internal bool AnnotationOverlayVisible => _annotationOverlay;

    /// <summary>文字层当前选中的文字（空串 = 没选）。</summary>
    internal string OcrSelectionText => _ocrModel?.SelectionText() ?? "";

    /// <summary>菜单用的阶段（超出识别上限时直接是「尺寸过大」）。</summary>
    internal PinOcrPhase OcrPhase =>
        OcrCanRecognize ? _ocrPhase : PinOcrPhase.TooLarge;

    /// <summary>这张图能不能识别：静态内容 + 不超过上游的像素上限。</summary>
    internal bool OcrCanRecognize =>
        !_live && PinOcr.WithinPixelLimit(_content.PixelWidth, _content.PixelHeight);

    /// <summary>最近一次识别出来的全文（空串 = 还没识别 / 没找到）。</summary>
    internal string OcrText => _ocrText;

    /// <summary>文字层里的行数（0 = 没有文字层）。</summary>
    internal int OcrLineCount => _ocrModel?.LineCount ?? 0;

    /// <summary>快速文字标注的载荷（空串 = 没有标注；冒烟断言 / 历史落盘用）。</summary>
    internal string AnnotationsPayload => _annotations?.ToPayload() ?? "";

    /// <summary>标注文档（冒烟直接查 run / 样式）。</summary>
    internal PinTextAnnotationDocument? Annotations => _annotations;

    /// <summary>当前选区按行拆成的源文本区间（冒烟断言 / 工具栏用）。</summary>
    internal IReadOnlyList<PinTextRange> AnnotationSelection => OcrCanvas.SelectionRanges();

    /// <summary>样式面板正在编辑的工具（<c>null</c> = 没开）。</summary>
    internal PinTextAnnotationTool? AnnotationTool => _annotationTool;

    // ============ 文字层开关 ============

    /// <summary>菜单 / 指针动作 / 快捷键的入口：没铺文字层就识别，铺着就退出。</summary>
    internal void ToggleOcrMode()
    {
        if (_ocrMode)
        {
            ExitOcrMode();
            return;
        }

        EnterOcrMode();
    }

    /// <summary>
    /// 进入文字层：照上游 <c>activateRecognitionMode</c>，先退出点击穿透 / 收顶部 / 缩略图，
    /// 再识别（有缓存就直接铺）。
    /// </summary>
    internal void EnterOcrMode()
    {
        if (_live) return;                      // 实时贴图的内容每 200ms 换一次，识别了也留不住
        if (!OcrCanRecognize)
        {
            ToastService.Show($"图片尺寸过大，最多 {PinOcr.MaxPixels / 1_000_000} 百万像素",
                "贴图文字", 3200, ToastKind.warning, key: "pin-ocr");
            return;
        }

        if (_clickThrough) SetClickThrough(false);
        ExitHideToTop();
        if (_thumb) SetThumbnail(false);
        SettleThumbnailTransition();

        HideAnnotationOverlay();               // 文字层接管这块画布
        _ocrMode = true;
        _translationState.EnterLayer();
        EnsureOcrSubscribed();
        ApplyOcrChrome();

        if (_ocrModel != null && _ocrPhase == PinOcrPhase.Ready)
        {
            ShowOcrLayer();
            if (_translationSession != null) ApplyPinTranslationView();
            if (_pendingTranslationStart)
            {
                _pendingTranslationStart = false;
                StartPinTranslation();
            }
            else
            {
                RefreshSelectionBar();
                PersistRecognition();
            }

            return;
        }

        ToastService.Show("正在识别文字…", "贴图文字", 1400, ToastKind.info, key: "pin-ocr");
        _ = RecognizeAsync();
    }

    /// <summary>退出文字层：回到纯原图（拖动 / 缩放 / 菜单照旧）。识别结果留着，下次秒开。</summary>
    internal void ExitOcrMode()
    {
        if (!_ocrMode) return;

        _ocrMode = false;
        _pendingTranslationStart = false;
        _translationState.ExitLayer();
        if (_translationRunning) CancelPinTranslation();
        CancelOcrRun();
        _ocrRun++;                              // 在途识别结果作废
        if (_ocrPhase == PinOcrPhase.Busy) _ocrPhase = PinOcrPhase.Idle;

        _annotationStyleOpen = false;
        _selectedText = "";
        _ocrModel?.ClearSelection();            // 关闭态不许留选区
        CollapseSelectionBar();

        OcrCanvas.Visibility = Visibility.Collapsed;
        OcrCanvas.SetAnnotationsOnly(false);
        ApplyCursor();
        RefreshHoverChrome();
        SyncAnnotationOverlay();                // 有注记就只留一层不接鼠标的标注覆盖层
        PersistRecognition();                   // 记录「文字层关着」的可见状态（缓存与译文仍留着）
    }

    /// <summary>换图之后文字层对不上了：退出并把缓存清干净（标注 / 拖放替换都要调）。</summary>
    private void ResetOcrCache()
    {
        ExitOcrMode();
        CancelOcrRun();
        HideAnnotationOverlay();
        _annotationPending = "";                // 换图 = 换了源，贴回载荷也作废
        ClearAnnotations(persist: true);        // 源文本没了，标注也留不住（照上游 clearTextAnnotations）
        ResetPinTranslation(clearPersisted: true);
        _recognitionPending = "";
        _recognitionSourceFingerprint = "";
        _ocrPhase = PinOcrPhase.Idle;
        _ocrModel = null;
        _ocrLayer = Array.Empty<OcrTextLine>();
        _ocrText = "";
        OcrCanvas.ReleaseCaches();              // 换图：画布排版 / 回填 / 选区缓存整体释放
        OcrCanvas.Visibility = Visibility.Collapsed;
        OcrCanvas.SetAnnotationsOnly(false);
        OcrCanvas.IsHitTestVisible = true;
    }

    private void CancelOcrRun()
    {
        CancellationTokenSource? cts = _ocrCts;
        _ocrCts = null;
        try
        {
            cts?.Cancel();
            cts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }
    }

    // ============ 识别 ============

    /// <summary>后台跑一次识别（用的是「新建 OCR 取值」同一套引擎偏好）。只按需跑，不预取。</summary>
    private async Task RecognizeAsync()
    {
        CancelOcrRun();
        int run = ++_ocrRun;
        _ocrPhase = PinOcrPhase.Busy;
        var cts = new CancellationTokenSource();
        _ocrCts = cts;
        CancellationToken token = cts.Token;

        var image = _content;
        string? engine = OcrEnginePreference.DefaultForNewProbe;
        var fixture = OcrFixture;

        RecognizeResult result;
        try
        {
            result = fixture ?? await Task.Run(() => CaptureRecognize.Run(image, engine, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            // CaptureRecognize 自己说不抛，这里只是兜底：把后台异常变成一条状态，不炸窗口
            CrashLog.Write("CapturePro.PinOcr", ex);
            if (run != _ocrRun) return;
            _pendingTranslationStart = false;
            if (_ocrMode)
            {
                FailOcrLayer(PinOcrPhase.Empty);
                ToastService.Show("文字识别失败：" + ex.Message, "贴图文字", 3600, ToastKind.error,
                    key: "pin-ocr");
            }

            return;
        }
        finally
        {
            if (ReferenceEquals(_ocrCts, cts))
            {
                _ocrCts = null;
                cts.Dispose();
            }
        }

        if (token.IsCancellationRequested) return;
        if (run != _ocrRun) return;
        if (!IsVisible) return;
        if (!_ocrMode) return;

        StoreOcrResult(result);
    }

    /// <summary>
    /// 把一份识别结果铺到贴图上（识别线程回来时调；冒烟直接灌结果，不跑真 OCR）。
    /// </summary>
    internal void ApplyOcrResult(RecognizeResult result)
    {
        if (!_ocrMode) return;
        StoreOcrResult(result);
    }

    private void StoreOcrResult(RecognizeResult result)
    {
        var layer = result.TextLayer.Count > 0 ? result.TextLayer : OcrTextLayer.FromLines(result.Lines);
        if (layer.Count == 0)
        {
            _ocrModel = null;
            _ocrLayer = Array.Empty<OcrTextLine>();
            _ocrText = "";
            _pendingTranslationStart = false;
            DiscardPinTranslationSession();
            PinStore.UpdateRecognition(PinId, "");
            ClearAnnotations(persist: true);    // 没有文字就没有标注
            FailOcrLayer(PinOcrPhase.Empty);
            ToastService.Show(PinOcr.EmptyHint, "贴图文字", 2600, ToastKind.warning, key: "pin-ocr");
            return;
        }

        if (_ocrModel != null) _ocrModel.Changed -= OnOcrModelChanged;
        var model = new OcrTextEditModel();
        model.Load(layer.Select(line => line.Text));
        model.Changed += OnOcrModelChanged;

        _ocrModel = model;
        _ocrLayer = layer;
        _ocrText = model.AllText;
        _ocrPhase = PinOcrPhase.Ready;

        BindAnnotations();                      // 源文本到位：绑定 / 校验标注（贴回时按指纹恢复）
        ShowOcrLayer();

        if (_translationSession != null && _translationState.View == PinTranslationView.Translation)
            ApplyPinTranslationView();
        else
            RefreshSelectionBar();

        if (_pendingTranslationStart)
        {
            _pendingTranslationStart = false;
            StartPinTranslation();
        }
        else
        {
            PersistRecognition();
        }
    }

    /// <summary>识别不到 / 失败：文字层没有可铺的内容，退出文字层状态（菜单不勾、恢复可拖动）。</summary>
    private void FailOcrLayer(PinOcrPhase phase)
    {
        _ocrMode = false;
        _ocrPhase = phase;
        _pendingTranslationStart = false;
        CancelOcrRun();
        _translationState.ExitLayer();
        if (_translationRunning) CancelPinTranslation();
        _annotationStyleOpen = false;
        _selectedText = "";
        _ocrModel?.ClearSelection();
        CollapseSelectionBar();
        OcrCanvas.Visibility = Visibility.Collapsed;
        OcrCanvas.SetAnnotationsOnly(false);
        OcrCanvas.IsHitTestVisible = true;
        ApplyCursor();
        RefreshHoverChrome();
        SyncAnnotationOverlay();
    }

    /// <summary>把缓存的结果铺成文字层（原图作底 + 每行填充与文字）。</summary>
    private void ShowOcrLayer()
    {
        if (_ocrModel == null || _ocrLayer.Count == 0) return;

        OcrCanvas.SetAnnotationsOnly(false);
        OcrCanvas.IsHitTestVisible = true;
        // 同一张贴图的文字层反复开/关：不要重新 Attach（会清掉当前层排版槽与回填缓存，
        // 切回时又重算一遍）；只有换图 / 换模型 / 译文层残留才重建。
        if (!OcrCanvas.IsAttachedTo(_ocrModel, _ocrLayer, _content.PixelWidth, _content.PixelHeight))
            OcrCanvas.Attach(_ocrModel, _ocrLayer, _content.PixelWidth, _content.PixelHeight);
        OcrCanvas.SetSourceImage(_content);
        OcrCanvas.SetImageBase(true);      // 原图作底（不是白纸）：字更清楚，图还是那张图
        OcrCanvas.SetFillBackground(true);
        OcrCanvas.SetFillStyle(TextRecognitionStore.FillStyle);
        OcrCanvas.SetHighlightText(TextRecognitionStore.ShowTextHighlighting);
        OcrCanvas.SetAnnotations(_annotations);
        ApplyOcrGeometry();
        OcrCanvas.Visibility = Visibility.Visible;
        OcrCanvas.InvalidateVisual();
    }

    // ============ 关闭态标注覆盖层 ============

    /// <summary>
    /// 按状态铺 / 收关闭态标注覆盖层：文字层关着、有注记、有识别缓存的源文本、且不在
    /// 缩略图 / 取景框 / 实时贴图里时才铺。只画注记，<c>IsHitTestVisible=false</c>、无选区、无工具条。
    /// </summary>
    internal void SyncAnnotationOverlay()
    {
        bool enabled = PinOcr.AnnotationOverlayEnabled(
            hasAnnotations: _annotations is { Empty: false },
            ocrMode: _ocrMode,
            thumbnail: _thumb,
            live: _live,
            viewport: _viewport,
            visible: IsVisible,
            hasResult: _ocrModel != null && _ocrPhase == PinOcrPhase.Ready && _ocrLayer.Count > 0);

        if (!enabled)
        {
            HideAnnotationOverlay();
            return;
        }

        EnsureOcrSubscribed();

        if (!_annotationOverlay)
        {
            _annotationOverlay = true;
            _selectedText = "";
            _ocrModel!.ClearSelection();
            if (!OcrCanvas.IsAttachedTo(_ocrModel!, _ocrLayer, _content.PixelWidth, _content.PixelHeight))
                OcrCanvas.Attach(_ocrModel!, _ocrLayer, _content.PixelWidth, _content.PixelHeight);
            OcrCanvas.SetAnnotationsOnly(true);
            OcrCanvas.SetAnnotations(_annotations);
            OcrCanvas.Visibility = Visibility.Visible;
        }

        OcrCanvas.SetAnnotationsOnly(true);
        OcrCanvas.IsHitTestVisible = false;
        ApplyOcrGeometry();
        CollapseSelectionBar();
    }

    /// <summary>收起关闭态标注覆盖层（不清识别结果与注记）。</summary>
    private void HideAnnotationOverlay()
    {
        _annotationStyleOpen = false;
        SelectionStylePanel.Visibility = Visibility.Collapsed;

        if (!_annotationOverlay)
        {
            CollapseSelectionBar();
            return;
        }

        _annotationOverlay = false;
        _selectedText = "";
        _ocrModel?.ClearSelection();
        CollapseSelectionBar();
        OcrCanvas.IsHitTestVisible = true;
        OcrCanvas.SetAnnotationsOnly(false);
        OcrCanvas.Visibility = Visibility.Collapsed;
    }

    private void CollapseSelectionBar()
    {
        SelectionBar.Visibility = Visibility.Collapsed;
        SelectionStylePanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 文字层选区变了 / 几何变了：把复制 / 标注工具条摆到选区右下（放不下翻上方），
    /// 四个标注开关只在「快速标注设置开着 + 已经有源文本」时出现。关闭态一律收起。
    /// </summary>
    internal void RefreshSelectionBar()
    {
        bool translationView = IsPinTranslationViewing;
        bool hasSelection = translationView
            ? PinTranslationHasSelection
            : _ocrModel is { HasSelection: true };
        if (!PinOcr.SelectionBarEnabled(_ocrMode, hasSelection))
        {
            _annotationStyleOpen = false;
            CollapseSelectionBar();
            return;
        }

        _selectedText = translationView
            ? OcrCanvas.TranslationSelectionText
            : _ocrModel?.SelectionText() ?? "";
        Rect? bounds = translationView
            ? (_selectedText.Length > 0 ? OcrCanvas.TranslationSelectionBounds() : null)
            : (_selectedText.Length > 0 ? OcrCanvas.SelectionBounds() : null);

        // 四个标注开关只在「原文文字层有选区 + 设置开着 + 已经有源文本」时出现（译文只读，不挂标注）
        bool annotate = !translationView && bounds != null && _annotations != null &&
                        PinSettings.QuickAnnotationForSelectedText;

        SetAnnotationButtonsVisible(annotate);
        if (annotate) SyncAnnotationButtons();
        else _annotationStyleOpen = false;

        SelectionBarText.Text = _selectedText.Length > 0 ? $"已选 {_selectedText.Length} 字" : "已选文字";

        if (bounds == null)
        {
            CollapseSelectionBar();
            return;
        }

        SelectionBar.Visibility = Visibility.Visible;
        SelectionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = SelectionBar.DesiredSize;

        Point topLeft = OcrCanvas.TranslatePoint(new Point(bounds.Value.X, bounds.Value.Y), this);
        Point bottomRight = OcrCanvas.TranslatePoint(new Point(bounds.Value.Right, bounds.Value.Bottom), this);

        double x = bottomRight.X - size.Width;
        double y = bottomRight.Y + 6;
        if (y + size.Height > Height - 6) y = topLeft.Y - size.Height - 6;   // 下方放不下翻上方

        x = Math.Clamp(x, 6, Math.Max(6, Width - size.Width - 6));
        y = Math.Clamp(y, 6, Math.Max(6, Height - size.Height - 6));
        System.Windows.Controls.Canvas.SetLeft(SelectionBar, x);
        System.Windows.Controls.Canvas.SetTop(SelectionBar, y);

        SelectionStylePanel.Visibility = annotate && _annotationStyleOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (SelectionStylePanel.Visibility == Visibility.Visible) PositionAnnotationStylePanel();
    }

    /// <summary>样式面板贴在工具条上方（上方放不下翻下方），左右跟着工具栏夹进窗口。</summary>
    private void PositionAnnotationStylePanel()
    {
        SelectionStylePanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = SelectionStylePanel.DesiredSize;

        double barX = System.Windows.Controls.Canvas.GetLeft(SelectionBar);
        double barY = System.Windows.Controls.Canvas.GetTop(SelectionBar);
        double barHeight = SelectionBar.ActualHeight > 0 ? SelectionBar.ActualHeight : SelectionBar.DesiredSize.Height;

        double x = Math.Clamp(barX, 6, Math.Max(6, Width - size.Width - 6));
        double y = barY - size.Height - 4;
        if (y < 6) y = barY + barHeight + 4;
        y = Math.Clamp(y, 6, Math.Max(6, Height - size.Height - 6));

        System.Windows.Controls.Canvas.SetLeft(SelectionStylePanel, x);
        System.Windows.Controls.Canvas.SetTop(SelectionStylePanel, y);
    }

    /// <summary>取消文字层选区（工具条上的 ✕）：原文清源选区，译文视图清译文选区（互不串）。</summary>
    internal void ClearOcrSelection()
    {
        if (IsPinTranslationViewing) OcrCanvas.ClearTranslationSelection();
        else _ocrModel?.ClearSelection();
        RefreshSelectionBar();
    }

    // ============ 快速文字标注（P9-d3） ============

    /// <summary>
    /// 源文本到位 / 变了：绑定标注文档并按指纹校验（照上游 <c>synchronizeTextAnnotations</c>）。
    /// 贴回时带过来的载荷在这里才落地——指纹对不上就整份丢掉，绝不画到别的字上。
    /// </summary>
    private void BindAnnotations()
    {
        if (_ocrModel == null || _ocrLayer.Count == 0) return;

        _annotations ??= new PinTextAnnotationDocument();
        OcrCanvas.SetAnnotations(_annotations);

        _annotationTextSignature = TextSignature(_ocrModel);
        string fingerprint = PinTextAnnotationDocument.FingerprintOf(_ocrLayer, _ocrModel.Lines);

        if (_annotationPending.Length > 0)
        {
            string payload = _annotationPending;
            _annotationPending = "";
            _annotations.Restore(payload);
        }

        _annotations.BindSource(PinTextAnnotationDocument.SourceOcr, fingerprint);
        OcrCanvas.InvalidateAnnotations();
    }

    /// <summary>文本签名（每行原文拼起来）：只用来判断「文字有没有被改」。</summary>
    private static string TextSignature(OcrTextEditModel model) => string.Join("\n", model.Lines);

    /// <summary>
    /// 贴回时把记录里的标注载荷交给这张贴图（识别结果回来后才按指纹校验，见 <see cref="BindAnnotations"/>）。
    /// </summary>
    internal void RestoreAnnotations(string? payload)
    {
        if (string.IsNullOrEmpty(payload)) return;

        _annotationPending = payload;
        _annotations ??= new PinTextAnnotationDocument();
        OcrCanvas.SetAnnotations(_annotations);
        if (_ocrModel != null && _ocrLayer.Count > 0) BindAnnotations();
    }

    /// <summary>
    /// 丢掉全部标注（换图 / 文字被改）；<paramref name="persist"/> = 同步写回历史记录。
    /// </summary>
    /// <remarks>
    /// **不动 <see cref="_annotationPending"/>**：贴回时「先交载荷、后出识别结果」，
    /// 这中间如果来一份空结果（还没识别出文字 / 识别失败），把待校验的载荷一起清掉，
    /// 等真正的结果回来就再也恢复不了。载荷只在「换了图」（<see cref="ResetOcrCache"/>）或
    /// 「真的校验过」（<see cref="BindAnnotations"/>）时作废。
    /// </remarks>
    private void ClearAnnotations(bool persist)
    {
        _annotationTextSignature = "";
        _annotationStyleOpen = false;
        _annotationTool = null;
        SelectionStylePanel.Visibility = Visibility.Collapsed;

        if (_annotations == null || _annotations.Empty) return;

        _annotations.Clear();
        OcrCanvas.InvalidateAnnotations();
        if (persist) PersistAnnotations();
    }

    /// <summary>把标注载荷写回贴图历史（没记历史的贴图 / 实时贴图不写）。</summary>
    private void PersistAnnotations()
    {
        if (PinId.Length == 0 || _live) return;
        PinStore.UpdateAnnotations(PinId, _annotations?.ToPayload() ?? "");
    }

    /// <summary>
    /// 给当前选区切换一种标注（工具栏按钮）。返回是否真的改了内容。
    /// 冒烟直接调它，不用伪造鼠标事件。
    /// </summary>
    internal bool AnnotateSelection(PinTextAnnotationTool tool)
    {
        if (_annotations == null || _ocrModel == null) return false;

        IReadOnlyList<PinTextRange> selection = OcrCanvas.SelectionRanges();
        if (selection.Count == 0) return false;

        PinTextAnnotationStyle style = PinSettings.AnnotationStyle(tool);
        if (!_annotations.Toggle(selection, tool, style)) return false;

        _annotationTool = tool;
        OcrCanvas.InvalidateAnnotations();
        PersistAnnotations();
        SyncAnnotationButtons();
        RefreshSelectionBar();
        return true;
    }

    /// <summary>选区里这一种工具是不是整段都已有标注（按钮的激活态）。</summary>
    internal bool AnnotationActive(PinTextAnnotationTool tool) =>
        _annotations?.HasStyle(OcrCanvas.SelectionRanges(), tool, requireFull: true) == true;

    /// <summary>改一种工具的样式，并把选区里已有的同类标注一起改掉（照上游 <c>updateStyle</c>）。</summary>
    internal void SetAnnotationStyle(PinTextAnnotationTool tool, PinTextAnnotationStyle style,
        int properties = PinTextAnnotationDocument.PropertyAll)
    {
        PinSettings.SetAnnotationStyle(tool, style);
        _annotationTool = tool;

        if (_annotations != null && _annotations.UpdateStyle(OcrCanvas.SelectionRanges(), tool, style, properties))
        {
            OcrCanvas.InvalidateAnnotations();
            PersistAnnotations();
        }

        if (_annotationStyleOpen && _annotationTool == tool) BuildAnnotationStylePanel(tool);
        SyncAnnotationButtons();
    }

    private IEnumerable<(Button Button, PinTextAnnotationTool Tool)> AnnotationButtons()
    {
        yield return (SelectionHighlightBtn, PinTextAnnotationTool.Highlight);
        yield return (SelectionWavyBtn, PinTextAnnotationTool.WavyUnderline);
        yield return (SelectionUnderlineBtn, PinTextAnnotationTool.Underline);
        yield return (SelectionStrikeBtn, PinTextAnnotationTool.Strikethrough);
    }

    private void SetAnnotationButtonsVisible(bool on)
    {
        Visibility visibility = on ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, _) in AnnotationButtons()) button.Visibility = visibility;
        SelectionStyleBtn.Visibility = visibility;
    }

    /// <summary>按选区回显四个按钮的激活态（<c>Tag="Active"</c> 走 <c>PinBarBtn</c> 的模板触发器）。</summary>
    private void SyncAnnotationButtons()
    {
        IReadOnlyList<PinTextRange> selection = OcrCanvas.SelectionRanges();
        foreach (var (button, tool) in AnnotationButtons())
        {
            bool active = _annotations?.HasStyle(selection, tool, requireFull: true) == true;
            button.Tag = active ? "Active" : null;
        }
    }

    /// <summary>样式面板的内容（高亮只有颜色；三种线标注再加线宽 / 线型 / 笔触）。</summary>
    private void BuildAnnotationStylePanel(PinTextAnnotationTool tool)
    {
        PinTextAnnotationStyle style = PinSettings.AnnotationStyle(tool);
        var body = SelectionStyleBody;
        body.Children.Clear();

        body.Children.Add(new TextBlock
        {
            Text = $"{PinSettings.AnnotationToolLabel(tool)}样式",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAF)),
            Margin = new Thickness(0, 0, 0, 4),
        });

        var colors = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        ColorPresetFamily family = tool == PinTextAnnotationTool.Highlight
            ? ColorPresetFamily.Highlight
            : ColorPresetFamily.Stroke;
        foreach (Color color in ColorPresets.Get(family))
        {
            Color picked = color;
            var border = new Border
            {
                Background = new SolidColorBrush(color),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(1),
            };
            var swatch = new Button
            {
                Style = (Style)FindResource("PinSwatchBtn"),
                Content = border,
                Tag = SameColor(color, style.Color) ? "Active" : null,
                ToolTip = ColorPresets.Format(color),
            };
            swatch.Click += (_, _) => SetAnnotationStyle(tool,
                PinSettings.AnnotationStyle(tool) with { Color = picked },
                PinTextAnnotationDocument.PropertyColor);
            colors.Children.Add(swatch);
        }

        body.Children.Add(colors);

        if (tool != PinTextAnnotationTool.Highlight)
        {
            body.Children.Add(OptionRow("线宽", new (string Label, bool Active, Action Apply)[]
            {
                WidthOption(1, style, tool), WidthOption(2, style, tool), WidthOption(3, style, tool),
                WidthOption(4, style, tool), WidthOption(6, style, tool), WidthOption(8, style, tool),
            }));

            body.Children.Add(OptionRow("线型", new (string, bool, Action)[]
            {
                StrokeOption("实线", StrokeKind.Solid, style, tool),
                StrokeOption("虚线", StrokeKind.Dashed, style, tool),
                StrokeOption("点线", StrokeKind.Dotted, style, tool),
            }));

            body.Children.Add(OptionRow("笔触", new (string, bool, Action)[]
            {
                RenderingOption("干净", StrokeRendering.Architect, style, tool),
                RenderingOption("手绘", StrokeRendering.Artist, style, tool),
                RenderingOption("涂鸦", StrokeRendering.Cartoonist, style, tool),
            }));
        }
    }

    private (string, bool, Action) WidthOption(double width, PinTextAnnotationStyle style,
        PinTextAnnotationTool tool) =>
        ($"{width:0}", Math.Abs(style.Width - width) < 0.01,
            () => SetAnnotationStyle(tool,
                PinSettings.AnnotationStyle(tool) with { Width = width },
                PinTextAnnotationDocument.PropertyWidth));

    private (string, bool, Action) StrokeOption(string label, StrokeKind kind,
        PinTextAnnotationStyle style, PinTextAnnotationTool tool) =>
        (label, style.StrokeStyle == kind,
            () => SetAnnotationStyle(tool, PinSettings.AnnotationStyle(tool) with { StrokeStyle = kind },
                PinTextAnnotationDocument.PropertyStrokeStyle));

    private (string, bool, Action) RenderingOption(string label, StrokeRendering rendering,
        PinTextAnnotationStyle style, PinTextAnnotationTool tool) =>
        (label, style.RenderingStyle == rendering,
            () => SetAnnotationStyle(tool, PinSettings.AnnotationStyle(tool) with { RenderingStyle = rendering },
                PinTextAnnotationDocument.PropertyRenderingStyle));

    private FrameworkElement OptionRow(string label, (string Label, bool Active, Action Apply)[] options)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Width = 32,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAF)),
        });

        foreach (var (text, active, apply) in options)
        {
            var button = new Button
            {
                Style = (Style)FindResource("PinBarBtn"),
                Content = text,
                Width = 32,
                Padding = new Thickness(0),
                Tag = active ? "Active" : null,
                Margin = new Thickness(0, 0, 2, 0),
            };
            button.Click += (_, _) => apply();
            row.Children.Add(button);
        }

        return row;
    }

    private static bool SameColor(Color left, Color right) =>
        left.R == right.R && left.G == right.G && left.B == right.B && left.A == right.A;

    // ============ 界面 ============

    private void EnsureOcrSubscribed()
    {
        if (_ocrSubscribed) return;
        _ocrSubscribed = true;
        OcrCanvas.SelectionChanged += OnOcrSelectionChanged;
        OcrCanvas.TranslationSelectionChanged += OnOcrSelectionChanged;
        OcrCanvas.LineDoubleClicked += OnOcrLineDoubleClicked;
    }

    /// <summary>
    /// 双击一行：选中整行并**直接复制**（照上游 <c>mouseDoubleClickEvent</c> 的
    /// 「选整行 + copyVisibleContentToClipboard」）。贴图不抢焦点，这是最快的取字路径。
    /// 译文视图里复制的是该行译文。
    /// </summary>
    private void OnOcrLineDoubleClicked(int line)
    {
        if (!_ocrMode) return;
        if (IsPinTranslationViewing)
        {
            string translated = OcrCanvas.TranslationSelectionText;
            if (translated.Length == 0 && _translatedLines != null && line >= 0 && line < _translatedLines.Count)
                translated = _translatedLines[line] ?? "";
            if (translated.Length > 0) NativeClipboard.SetText(translated);
            RefreshSelectionBar();
            return;
        }

        if (_ocrModel == null) return;
        string text = _ocrModel.SelectionText();
        if (text.Length == 0 && line >= 0 && line < _ocrModel.LineCount) text = _ocrModel.Lines[line];
        if (text.Length == 0) return;

        NativeClipboard.SetText(text);
    }

    private void OnOcrSelectionChanged()
    {
        RefreshSelectionBar();
    }

    private void OnOcrModelChanged()
    {
        // 选区变化与文字改写都会走到这里：只有文字真的变了才丢标注（照上游 contentsChanged）。
        if (_ocrModel != null)
        {
            string signature = TextSignature(_ocrModel);
            if (signature != _annotationTextSignature)
            {
                _annotationTextSignature = signature;
                if (_annotations is { Empty: false }) ClearAnnotations(persist: true);
                BindAnnotations();              // 指纹跟着新文本走（同一份源重复绑定是空操作）
            }
        }
        RefreshSelectionBar();
    }

    /// <summary>文字层的显隐（阶段一变就调）。</summary>
    private void ApplyOcrChrome()
    {
        OcrCanvas.Visibility = _ocrMode && _ocrModel != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 文字层 / 关闭态标注覆盖层跟着贴图的缩放与平移走（同一套几何：源图像素 × _zoom ÷ _scale）。
    /// </summary>
    private void ApplyOcrGeometry()
    {
        if (!_ocrMode && !_annotationOverlay) return;

        // 位置 = 与图片相同的偏移；缩放 = 物理像素 → DIP（图本身是按 _baseWidth = 像素 ÷ _scale 铺的）
        _ocrPan ??= new TranslateTransform();
        _ocrPan.X = _pan.X;
        _ocrPan.Y = _pan.Y;
        OcrCanvas.RenderTransform = _ocrPan;
        OcrCanvas.SetZoom(_zoom / Math.Max(0.01, _scale));

        if (_ocrMode) RefreshSelectionBar();
    }


    // ============ 复制 ============

    /// <summary>复制拖选中的文字（右键菜单 / 选区工具条用）；译文视图复制选中的译文。</summary>
    private void CopyOcrSelection()
    {
        if (IsPinTranslationViewing)
        {
            string translated = OcrCanvas.TranslationSelectionText;
            if (translated.Length == 0) return;
            if (NativeClipboard.SetText(translated))
            {
                string missing = PinTranslationMissingHint();
                if (missing.Length > 0)
                    ToastService.Show(missing, "贴图翻译", 2800, ToastKind.warning, key: "pin-translate");
            }

            return;
        }

        string text = _ocrModel?.SelectionText() ?? "";
        if (text.Length == 0) return;

        NativeClipboard.SetText(text);
    }

    /// <summary>复制识别出的全部文字；译文视图复制当前可见译文（缺单元时提示）。</summary>
    private void CopyOcrAll()
    {
        if (IsPinTranslationViewing)
        {
            IReadOnlyList<string>? lines = _translatedLines;
            string translated = TranslationExportRules.VisibleText(lines);
            if (translated.Length == 0) return;
            if (NativeClipboard.SetText(translated))
            {
                string missing = PinTranslationMissingHint();
                if (missing.Length > 0)
                    ToastService.Show(missing, "贴图翻译", 2800, ToastKind.warning, key: "pin-translate");
            }

            return;
        }

        if (_ocrText.Length == 0) return;

        NativeClipboard.SetText(_ocrText);
    }


    private void SelectionCopy_Click(object sender, RoutedEventArgs e) => CopyOcrSelection();

    private void SelectionClear_Click(object sender, RoutedEventArgs e) => ClearOcrSelection();

    /// <summary>四个标注开关：整段已有就整段去掉，否则整段加上（照上游 <c>toggle</c>）。</summary>
    private void AnnotateTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;
        AnnotateSelection(PinSettings.AnnotationToolOf(key));
    }

    /// <summary>「样式」：给最近用过的那种工具开 / 关样式面板（还没用过 = 高亮）。</summary>
    private void AnnotateStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_annotations == null) return;

        if (_annotationStyleOpen)
        {
            _annotationStyleOpen = false;
            SelectionStylePanel.Visibility = Visibility.Collapsed;
            return;
        }

        _annotationTool ??= PinTextAnnotationTool.Highlight;
        _annotationStyleOpen = true;
        BuildAnnotationStylePanel(_annotationTool.Value);
        RefreshSelectionBar();
    }

    /// <summary>关窗前把在途识别 / 翻译作废，并把识别 / 翻译结果与可见状态落盘。</summary>
    private void ShutdownOcr()
    {
        ShutdownPinTranslation();
        PersistRecognition();
        CancelOcrRun();
        _ocrRun++;
        _ocrMode = false;
        _annotationOverlay = false;
        OcrCanvas.ReleaseCaches();
    }
}
