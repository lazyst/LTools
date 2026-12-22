using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 贴图翻译（P6）：识别 → 翻译 → 原文 / 译文切换 → 划选 / 复制；译文用 P3 排版 + P2 回填，
/// 屏幕与导出（<see cref="ComposeContent"/>）共用同一套渲染；结果与可见状态随贴图持久化。
/// </summary>
/// <remarks>
/// <para>
/// 交互约定照贴图既有模式：右键菜单「翻译」子菜单 + 快捷键（<c>Ctrl+T</c>）；贴图不抢焦点，
/// 复制出口仍在菜单 / 选区旁工具条 / 双击行。进入翻译先退出点击穿透 / 收顶部 / 缩略图，
/// 与文字层共用 <c>_ocrMode</c> 门禁（拖动 / 滚轮 / 中键在文字层里不生效）。
/// </para>
/// <para>
/// 与「显示文字」的关系：<c>_ocrMode</c> = 文字层（原文或译文）铺在贴图上；<see cref="PinTranslationState.View"/>
/// 决定铺的是原文文字层还是译文层。切回原文**保留会话与进行中状态**（流式在后台继续收），
/// 再切回译文立即复用；「重新翻译」才丢弃旧会话重来（同配置同文本会命中译文缓存，0 网络请求）。
/// </para>
/// </remarks>
public partial class CapturePinWindow
{
    /// <summary>增量发布合并间隔（与结果窗同一口径：33ms）。</summary>
    internal const int PinTranslationPublishIntervalMs = 33;

    private readonly PinTranslationState _translationState = new();
    private TranslationSession? _translationSession;
    private TranslationSessionSnapshot? _translationSnapshot;
    private IReadOnlyList<string>? _translatedLines;
    private IReadOnlyList<OcrTextLine>? _translationLayer;
    private IReadOnlyList<string> _translationSources = Array.Empty<string>();
    private string _translationTarget = "";
    private string _translationLayout = TranslationLayout.SmartMerge;
    private string _translationConfigFingerprint = "";
    private string _translationSignature = "";
    private bool _translationRunning;
    private bool _translationShutdown;
    private bool _pendingTranslationStart;
    private bool _translationNotifiedSettled;
    private bool _translationDirty;
    private int _translationPublishCount;
    private DispatcherTimer? _translationPublishTimer;

    // —— 持久化 ——
    private string _recognitionSourceFingerprint = "";
    private string _recognitionPending = "";

    /// <summary>冒烟 / 自测可注入的翻译客户端（null = 真走 <see cref="TranslationClient"/>）。</summary>
    internal ITranslationUnitClient? TranslationClientFixture { get; set; }

    /// <summary>有翻译会话（切回原文 / 文字层关着时仍在）。</summary>
    internal bool PinTranslationHasSession => _translationSession != null;

    /// <summary>当前真的在显示译文层（文字层开着 + 视图选译文 + 有会话）。</summary>
    internal bool PinTranslationViewing => IsPinTranslationViewing;

    /// <summary>翻译会话进行中（含重试在途）。</summary>
    internal bool PinTranslationRunning => _translationRunning;

    /// <summary>最近一次发布到画布的译文（没有 = null；冒烟断言用）。</summary>
    internal IReadOnlyList<string>? PinTranslationLines => _translatedLines;

    /// <summary>失败单元数。</summary>
    internal int PinTranslationFailedCount => _translationSnapshot?.Failed ?? 0;

    /// <summary>完成单元数。</summary>
    internal int PinTranslationCompletedCount => _translationSnapshot?.Completed ?? 0;

    /// <summary>翻译单元总数。</summary>
    internal int PinTranslationTotal => _translationSnapshot?.Texts.Count ?? 0;

    /// <summary>翻译目标语言键（空 = 没翻译）。</summary>
    internal string PinTranslationTarget => _translationTarget;

    /// <summary>翻译状态机阶段（原文 / 译文 / 进行中 / 失败 / 重试）。</summary>
    internal PinTranslationPhase PinTranslationPhase => _translationState.Phase;

    /// <summary>翻译全部单元完成（只有这时才允许导出译文图片）。</summary>
    internal bool PinTranslationComplete =>
        TranslationExportRules.IsComplete(_translationSnapshot, _translationRunning);

    /// <summary>译文选区文本（译文视图里划选 / 整行 / 框选的文字）。</summary>
    internal string PinTranslationSelectionText => IsPinTranslationViewing ? OcrCanvas.TranslationSelectionText : "";

    /// <summary>译文视图里有没有选区。</summary>
    internal bool PinTranslationHasSelection =>
        IsPinTranslationViewing && OcrCanvas.TranslationSelectionText.Length > 0;

    /// <summary>当前视图（原文 / 译文；没会话时原文）。</summary>
    internal PinTranslationView PinTranslationView => _translationState.View;

    /// <summary>译文图片不能导出的原因（空串 = 可以 / 当前不是译文视图）。</summary>
    internal string PinTranslationImageBlockReason()
    {
        if (!IsPinTranslationViewing) return "";
        return TranslationExportRules.ImageBlockReason(_translationSnapshot, _translationRunning, true);
    }

    /// <summary>文本复制缺单元时的提示（完整时为空串）。</summary>
    internal string PinTranslationMissingHint() => TranslationExportRules.MissingHint(_translationSnapshot);

    private bool IsPinTranslationViewing =>
        _ocrMode && _translationSession != null && _translationState.ViewingTranslation;

    // ============ 入口 ============

    /// <summary>
    /// 菜单 / 快捷键的主入口：没有会话 = 开始翻译（没识别先识别）；
    /// 进行中 = 取消；完成 = 重新翻译；部分失败 / 取消 = 只重试未完成单元。
    /// </summary>
    internal void TogglePinTranslation()
    {
        if (_live)
        {
            ToastService.Show("实时贴图不能翻译", "贴图翻译", 2200, ToastKind.warning, key: "pin-translate");
            return;
        }

        if (!OcrCanRecognize)
        {
            ToastService.Show($"图片尺寸过大，最多 {PinOcr.MaxPixels / 1_000_000} 百万像素",
                "贴图翻译", 3200, ToastKind.warning, key: "pin-translate");
            return;
        }

        if (_translationRunning ||
            _translationSession is { State: TranslationSessionState.Running })
        {
            CancelPinTranslation();
            return;
        }

        if (_translationSession == null)
        {
            BeginPinTranslationFlow();
            return;
        }

        switch (_translationState.Phase)
        {
            case PinTranslationPhase.Completed:
                RestartPinTranslation();
                return;

            case PinTranslationPhase.Partial:
            case PinTranslationPhase.Failed:
            case PinTranslationPhase.Cancelled:
                if (RetryUnfinishedPinTranslation() == 0) RestartPinTranslation();
                return;

            default:
                BeginPinTranslationFlow();
                return;
        }
    }

    /// <summary>确保 OCR 就绪后开始翻译（第一次点：先「显示文字」再自动接着翻）。</summary>
    private void BeginPinTranslationFlow()
    {
        if (_ocrModel != null && _ocrPhase == PinOcrPhase.Ready)
        {
            if (!_ocrMode) EnterOcrMode();
            if (_ocrMode) StartPinTranslation();
            return;
        }

        _pendingTranslationStart = true;
        if (!_ocrMode)
        {
            EnterOcrMode();           // 没识别过：先识别，StoreOcrResult 回来后接着翻
        }
        else if (_ocrPhase != PinOcrPhase.Busy)
        {
            _pendingTranslationStart = false;
            _ = RecognizeAsync();
        }
    }

    /// <summary>手动重新翻译（丢弃旧会话；同配置同文本走译文缓存，不重复请求）。</summary>
    internal void RestartPinTranslation()
    {
        if (_live) return;
        if (_ocrModel == null || _ocrPhase != PinOcrPhase.Ready || _ocrLayer.Count == 0)
        {
            BeginPinTranslationFlow();
            return;
        }

        if (!_ocrMode) EnterOcrMode();
        if (!_ocrMode) return;
        StartPinTranslation();
    }

    /// <summary>取消在途翻译：已完成的保留，未完成的标取消；可稍后「重试未完成」。</summary>
    internal void CancelPinTranslation()
    {
        TranslationSession? session = _translationSession;
        if (session == null) return;
        try
        {
            session.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }
    }

    /// <summary>只重试未完成（失败 / 取消）单元，返回重新派发的数量。</summary>
    internal int RetryUnfinishedPinTranslation()
    {
        if (_translationSession == null) return 0;
        TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
        int count = 0;
        for (int i = 0; i < snapshot.States.Count; i++)
        {
            TranslationUnitState state = snapshot.States[i];
            if (state is not (TranslationUnitState.Failed or TranslationUnitState.Cancelled)) continue;
            if (_translationSession.RetryUnit(i)) count++;
        }

        if (count == 0) return 0;

        _translationNotifiedSettled = false;
        _translationRunning = true;
        _translationState.MarkRetry();
        _translationSnapshot = _translationSession.Snapshot();
        _translationDirty = true;
        PublishPinTranslation(force: true);
        RefreshSelectionBar();
        return count;
    }

    /// <summary>原文 / 译文切换（有会话才生效；进行中也可切回原文看，流式继续收）。</summary>
    internal void TogglePinTranslationView()
    {
        if (_translationSession == null) return;
        if (_translationState.View == PinTranslationView.Translation) ShowPinSourceView();
        else ShowPinTranslationView();
    }

    /// <summary>切到译文视图（立即复用已有结果 / 继续流式）；文字层关着就先进文字层。</summary>
    internal void ShowPinTranslationView()
    {
        if (_translationSession == null) return;
        _translationState.ShowTranslation();
        if (!_ocrMode) EnterOcrMode();
        if (!_ocrMode) return;
        ApplyPinTranslationView();
        RefreshSelectionBar();
        PersistRecognition();
    }

    /// <summary>切回原文文字层（保留会话 / 进行中 / 译文；0 网络请求）。</summary>
    internal void ShowPinSourceView()
    {
        if (_translationSession == null) return;
        _translationState.ShowSource();
        if (!_ocrMode) return;
        OcrCanvas.SetTranslation(null);
        _translationState.EnterLayer();
        ApplyOcrGeometry();
        RefreshSelectionBar();
        PersistRecognition();
    }

    /// <summary>把当前视图（原文 / 译文）落到画布上；只换层，不重跑识别。</summary>
    private void ApplyPinTranslationView()
    {
        if (!_ocrMode || _translationSession == null || _translationLayer == null) return;
        if (_translationState.View == PinTranslationView.Translation)
        {
            TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
            _translationSnapshot = snapshot;
            _translatedLines = snapshot.Texts;
            OcrCanvas.SetTranslation(_translatedLines, _translationLayer, onOriginalImage: true,
                states: snapshot.States);
            _translationState.EnterLayer();
        }
        else
        {
            OcrCanvas.SetTranslation(null);
            _translationState.EnterLayer();
        }

        OcrCanvas.Visibility = Visibility.Visible;
        ApplyOcrGeometry();
    }

    // ============ 会话 ============

    private void StartPinTranslation()
    {
        if (_live || _ocrModel == null || _ocrLayer.Count == 0 || _ocrModel.LineCount == 0)
        {
            ToastService.Show("没有可翻译的文字", "贴图翻译", 2000, ToastKind.warning, key: "pin-translate");
            return;
        }

        TranslationConfig rawConfig = TranslationStore.Config;
        if (!rawConfig.IsReady)
        {
            const string hint = "翻译需要先在「设置 → 连接 → 翻译配置」里配置端点与模型，或切换到「微软翻译（免费）」";
            ToastService.Show(hint, "贴图翻译", 3200, ToastKind.warning, key: "pin-translate");
            return;
        }

        string layout = TranslationStore.Layout;
        TranslationOverlay prepared = TranslationLayout.Prepare(_ocrModel.Lines, _ocrLayer, layout);
        if (prepared.Texts.Count == 0)
        {
            ToastService.Show("没有可翻译的文字", "贴图翻译", 2000, ToastKind.warning, key: "pin-translate");
            return;
        }

        DiscardPinTranslationSession();

        string sourceText = TranslationLanguages.Join(prepared.Texts);
        string sourceKey = rawConfig.Source == TranslationLanguages.Auto
            ? TranslationLanguages.Detect(sourceText)
            : rawConfig.Source;
        string effectiveTarget = TranslationStore.ResolveTarget(rawConfig.Target, sourceText);
        TranslationConfig config = rawConfig with { Source = sourceKey, Target = effectiveTarget };
        string signature = TranslationSession.Signature(config, sourceKey, prepared.Texts);
        string configFingerprint = PinRecognitionPayload.ConfigFingerprintOf(rawConfig, layout);

        IReadOnlyList<string> blanks = Enumerable.Repeat("", prepared.Layer.Count).ToList();
        _translationLayer = TranslationLayout.ReplaceTexts(prepared, blanks).Layer;
        _translationSources = prepared.Texts.ToList();
        _translationTarget = effectiveTarget;
        _translationLayout = layout;
        _translationConfigFingerprint = configFingerprint;
        _translationSignature = signature;
        _translationNotifiedSettled = false;
        _translationPublishCount = 0;
        _translationShutdown = false;
        _translationDirty = true;

        var units = new List<TranslationUnit>(prepared.Texts.Count);
        for (int i = 0; i < prepared.Texts.Count; i++)
            units.Add(new TranslationUnit { Index = i, SourceText = prepared.Texts[i], Line = _translationLayer[i] });

        TranslationSession? session = null;
        session = new TranslationSession(config, sourceKey, units, client: TranslationClientFixture,
            cache: TranslationCache.Shared,
            onChanged: (snapshot, changed) => OnPinTranslationChanged(session, snapshot, changed));
        _translationSession = session;
        _translationSnapshot = session.Snapshot();
        _translationRunning = true;
        _translationState.Begin(prepared.Texts.Count);
        _translationState.Apply(_translationSnapshot);

        // 立刻切到译文视图（空 / 命中缓存 / 待派发描边），随后增量发布。
        if (!_ocrMode)
        {
            DiscardPinTranslationSession();
            return;
        }

        _translatedLines = _translationSnapshot.Texts;
        PublishPinTranslation(force: true);
        PersistRecognition();
        _ = RunPinTranslationAsync(session);
    }

    private async Task RunPinTranslationAsync(TranslationSession session)
    {
        try
        {
            await session.RunAsync();
        }
        finally
        {
            if (ReferenceEquals(session, _translationSession) && !_translationShutdown)
                OnPinTranslationChanged(session, session.Snapshot(), null);
        }
    }

    private void OnPinTranslationChanged(TranslationSession? session, TranslationSessionSnapshot snapshot,
        int? changedUnit)
    {
        if (_translationShutdown) return;
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                    OnPinTranslationChanged(session, snapshot, changedUnit)));
            }
            catch (InvalidOperationException)
            {
                // 窗口已关闭
            }

            return;
        }

        if (!ReferenceEquals(session, _translationSession) || session == null) return;
        snapshot = session.Snapshot();
        _translationSnapshot = snapshot;
        _translationState.Apply(snapshot);
        if (snapshot.Settled) _translationRunning = false;

        _translationDirty = true;
        bool viewing = _ocrMode && _translationState.View == PinTranslationView.Translation;
        if (viewing)
        {
            if (snapshot.Settled)
            {
                StopPinTranslationTimer();
                PublishPinTranslation(force: true);
            }
            else if (_translationPublishCount == 0)
            {
                PublishPinTranslation(force: true);
            }
            else
            {
                EnsurePinTranslationTimer().Start();
            }
        }

        if (snapshot.Settled)
        {
            PersistRecognition();
            if (!_translationNotifiedSettled)
            {
                _translationNotifiedSettled = true;
                if (snapshot.Failed > 0)
                {
                    ToastService.Show(string.Format(CultureInfo.CurrentCulture,
                        "已翻译 {0} {1} · {2} 个失败（可重试）", snapshot.Completed, _translationUnit,
                        snapshot.Failed), "贴图翻译", 2200, ToastKind.warning, key: "pin-translate");
                }
                else
                {
                    ToastService.Show(string.Format(CultureInfo.CurrentCulture, "已翻译 {0} {1} → {2}",
                        snapshot.Texts.Count, _translationUnit,
                        TranslationLanguages.LabelOf(_translationTarget)), "贴图翻译", 2000,
                        ToastKind.info, key: "pin-translate");
                }
            }
        }

        RefreshSelectionBar();
    }

    private string _translationUnit => TranslationLayout.Normalize(_translationLayout) == TranslationLayout.Original
        ? "行"
        : "段";

    private DispatcherTimer EnsurePinTranslationTimer()
    {
        if (_translationPublishTimer == null)
        {
            _translationPublishTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(PinTranslationPublishIntervalMs),
            };
            _translationPublishTimer.Tick += (_, _) =>
            {
                _translationPublishTimer?.Stop();
                if (_translationDirty) PublishPinTranslation();
            };
        }

        return _translationPublishTimer;
    }

    private void StopPinTranslationTimer() => _translationPublishTimer?.Stop();

    private void PublishPinTranslation(bool force = false)
    {
        if (_translationSession == null || _translationLayer == null) return;
        if (!force && !_translationDirty) return;
        _translationDirty = false;
        TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
        _translationSnapshot = snapshot;
        _translatedLines = snapshot.Texts;
        _translationPublishCount++;

        if (_ocrMode && _translationState.View == PinTranslationView.Translation)
        {
            OcrCanvas.SetTranslation(_translatedLines, _translationLayer, onOriginalImage: true,
                states: snapshot.States);
            _translationState.EnterLayer();
            OcrCanvas.Visibility = Visibility.Visible;
            ApplyOcrGeometry();
        }

        RefreshSelectionBar();
    }

    /// <summary>丢弃会话（重新翻译 / 换图 / 关窗）：取消在途、停定时器，不碰 OCR 缓存。</summary>
    private void DiscardPinTranslationSession()
    {
        TranslationSession? session = _translationSession;
        _translationSession = null;
        _translationSnapshot = null;
        _translatedLines = null;
        _translationLayer = null;
        _translationSources = Array.Empty<string>();
        _translationTarget = "";
        _translationConfigFingerprint = "";
        _translationSignature = "";
        _translationRunning = false;
        _translationNotifiedSettled = false;
        _translationDirty = false;
        _pendingTranslationStart = false;
        StopPinTranslationTimer();
        try
        {
            session?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }

        _translationState.Reset();
        if (OcrCanvas != null && OcrCanvas.ShowingTranslation) OcrCanvas.SetTranslation(null);
    }

    /// <summary>换图 / 关闭：彻底清掉翻译状态（持久化载荷由调用方清或写）。</summary>
    private void ResetPinTranslation(bool clearPersisted)
    {
        _translationShutdown = false;
        DiscardPinTranslationSession();
        if (clearPersisted) PinStore.UpdateRecognition(PinId, "");
        RefreshSelectionBar();
    }

    /// <summary>关窗：取消在途、停定时器，不再回调界面（结果由 <see cref="PersistRecognition"/> 落盘）。</summary>
    private void ShutdownPinTranslation()
    {
        _translationShutdown = true;
        _pendingTranslationStart = false;
        StopPinTranslationTimer();
        TranslationSession? session = _translationSession;
        if (session == null) return;
        try
        {
            session.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }
    }

    // ============ 持久化 ============

    /// <summary>贴图关闭重开时由 <see cref="CapturePinManager"/> 交过来的 OCR / 翻译载荷（等窗口就绪后按指纹校验恢复）。</summary>
    internal void RestoreRecognition(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            _recognitionPending = "";
            return;
        }

        _recognitionPending = payload;
        ApplyRecognitionPending();
    }

    private void ApplyRecognitionPending()
    {
        string payload = _recognitionPending;
        _recognitionPending = "";
        if (string.IsNullOrEmpty(payload) || _live) return;

        string sourceFingerprint = PinRecognitionPayload.SourceFingerprintOf(_content);
        _recognitionSourceFingerprint = sourceFingerprint;

        var parsed = new PinRecognitionPayload();
        if (!parsed.TryParse(payload))
        {
            AppLog.Warn("CapturePro.PinTranslate", "贴图识别载荷损坏或版本不符，丢弃");
            return;
        }

        TranslationConfig config = TranslationStore.Config;
        string configFingerprint = config.IsReady
            ? PinRecognitionPayload.ConfigFingerprintOf(config, TranslationStore.Layout)
            : "";
        if (!parsed.Validate(sourceFingerprint, configFingerprint))
        {
            AppLog.Warn("CapturePro.PinTranslate", "贴图识别载荷指纹不匹配，丢弃");
            return;
        }

        RecognizeResult result = parsed.ToRecognizeResult();
        var layer = result.TextLayer.Count > 0 ? result.TextLayer : OcrTextLayer.FromLines(result.Lines);
        if (layer.Count == 0) return;
        if (_content != null)
        {
            try
            {
                layer = OcrTextLayer.WithMeasuredSourceInk(layer, OcrImage.FromBitmapSource(_content));
            }
            catch (Exception)
            {
                // 源图不可用时退回按行框估算字号，不阻断恢复。
            }
        }

        if (_ocrModel != null) _ocrModel.Changed -= OnOcrModelChanged;
        var model = new OcrTextEditModel();
        model.Load(layer.Select(line => line.Text));
        model.Changed += OnOcrModelChanged;
        _ocrModel = model;
        _ocrLayer = layer;
        _ocrText = model.AllText;
        _ocrPhase = PinOcrPhase.Ready;

        BindAnnotations();

        bool restoredTranslation = false;
        if (parsed.HasTranslation)
            restoredTranslation = RestorePinTranslationFromPayload(parsed, layer, model);

        if (parsed.Visible)
        {
            _ocrMode = true;
            EnsureOcrSubscribed();
            _translationState.EnterLayer();
            ShowOcrLayer();
            if (restoredTranslation && _translationState.View == PinTranslationView.Translation)
                ApplyPinTranslationView();
            else
                RefreshSelectionBar();
        }
        else
        {
            _ocrMode = false;
            _translationState.ExitLayer();
            OcrCanvas.Visibility = Visibility.Collapsed;
        }
    }

    private bool RestorePinTranslationFromPayload(PinRecognitionPayload payload, IReadOnlyList<OcrTextLine> layer,
        OcrTextEditModel model)
    {
        if (!payload.HasTranslation || payload.Units.Count == 0) return false;
        TranslationConfig rawConfig = TranslationStore.Config;
        if (!rawConfig.IsReady) return false;

        string layout = TranslationLayout.Normalize(payload.Layout);
        TranslationOverlay prepared = TranslationLayout.Prepare(model.Lines, layer, layout);
        if (prepared.Texts.Count != payload.Units.Count) return false;

        var states = new TranslationUnitState[payload.Units.Count];
        var texts = new string[payload.Units.Count];
        for (int i = 0; i < payload.Units.Count; i++)
        {
            PinRecognitionTranslationUnit unit = payload.Units[i];
            var state = (TranslationUnitState)unit.State;
            if (state is TranslationUnitState.Pending or TranslationUnitState.Streaming)
                state = TranslationUnitState.Cancelled;
            states[i] = state;
            texts[i] = unit.Text ?? "";
        }

        IReadOnlyList<OcrTextLine> translationLayer =
            TranslationLayout.ReplaceTexts(prepared, texts).Layer;

        string sourceText = TranslationLanguages.Join(prepared.Texts);
        string sourceKey = rawConfig.Source == TranslationLanguages.Auto
            ? TranslationLanguages.Detect(sourceText)
            : rawConfig.Source;
        string target = string.IsNullOrEmpty(payload.TargetLang)
            ? TranslationStore.ResolveTarget(rawConfig.Target, sourceText)
            : payload.TargetLang;
        TranslationConfig config = rawConfig with { Source = sourceKey, Target = target };
        string configFingerprint = PinRecognitionPayload.ConfigFingerprintOf(rawConfig, layout);

        var units = new List<TranslationUnit>(prepared.Texts.Count);
        for (int i = 0; i < prepared.Texts.Count; i++)
            units.Add(new TranslationUnit { Index = i, SourceText = prepared.Texts[i], Line = translationLayer[i] });

        TranslationSession? session = null;
        session = new TranslationSession(config, sourceKey, units, client: TranslationClientFixture,
            cache: TranslationCache.Shared,
            onChanged: (snapshot, changed) => OnPinTranslationChanged(session, snapshot, changed),
            restoredStates: states, restoredTexts: texts);
        _translationSession = session;
        _translationSnapshot = session.Snapshot();
        _translatedLines = _translationSnapshot.Texts;
        _translationLayer = translationLayer;
        _translationSources = prepared.Texts.ToList();
        _translationTarget = target;
        _translationLayout = layout;
        _translationConfigFingerprint = configFingerprint;
        _translationSignature = TranslationSession.Signature(config, sourceKey, prepared.Texts);
        _translationRunning = false;
        _translationNotifiedSettled = true;
        _translationShutdown = false;

        _translationState.Reset();
        _translationState.Begin(prepared.Texts.Count);
        _translationState.Apply(_translationSnapshot);
        if (payload.ViewKind == PinRecognitionView.Translation) _translationState.ShowTranslation();
        else _translationState.ShowSource();
        return true;
    }

    /// <summary>
    /// 把 OCR / 翻译结果与可见状态写回贴图历史（识别就绪 / 翻译完成 / 切换视图 / 关闭时）。
    /// 载荷指纹含源图像素与翻译配置，重开时不匹配即丢弃。
    /// </summary>
    private void PersistRecognition()
    {
        if (PinId.Length == 0 || _live) return;
        if (_ocrModel == null || _ocrLayer.Count == 0 || _ocrPhase != PinOcrPhase.Ready)
        {
            return;
        }

        if (_recognitionSourceFingerprint.Length == 0)
            _recognitionSourceFingerprint = PinRecognitionPayload.SourceFingerprintOf(_content);
        if (_recognitionSourceFingerprint.Length == 0) return;

        PinRecognitionView view = _translationState.View == PinTranslationView.Translation &&
                                  _translationSession != null
            ? PinRecognitionView.Translation
            : PinRecognitionView.Source;
        PinRecognitionPayload payload = PinRecognitionPayload.FromLayer(_ocrLayer, _recognitionSourceFingerprint,
            view);
        payload.Visible = _ocrMode;
        payload.View = view == PinRecognitionView.Translation ? "translation" : "source";

        if (_translationSession != null && _translationLayer != null && _translationSources.Count > 0)
        {
            TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
            if (snapshot.Texts.Count == _translationSources.Count)
            {
                payload.WithTranslation(_translationSources, snapshot.Texts, snapshot.States,
                    _translationTarget, _translationLayout, _translationConfigFingerprint, view);
            }
        }

        PinStore.UpdateRecognition(PinId, payload.ToPayload());
    }
}
