using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 识别结果窗的翻译页：目标语言下拉、翻译 / 取消 / 原文 / 重试失败、配置指路。
/// </summary>
/// <remarks>
/// <para>
/// P5：按翻译单元（P4 版面分析产出的段落 / 行）并发流式翻译。每个单元完成 / 收到增量就更新会话快照，
/// 画布按 33ms 节流合并刷新（同一译文层只换文本，保留 P3 排版计划与底图缓存）；切回原文**保留会话与进行中状态**，
/// 再切回译文立即复用已有结果（不重新请求）；语言 / 配置 / 源文本变化才让会话失效；失败单元标红，可点击单独重试。
/// </para>
/// <para>
/// 没配端点时点「翻译」给一句可读的提示（「在设置 → 连接 → 翻译配置里配置」），
/// 配置入口只留工具条右边那颗齿轮，点了跳到设置那一页——结果窗自己不再带配置编辑器。
/// 目标语言换一下立刻落盘（<see cref="TranslationStore.SetTarget"/>），下次还是这个目标。
/// </para>
/// </remarks>
public partial class CaptureResultWindow
{
    /// <summary>增量发布合并间隔（照上游 <c>screenshotTranslationUpdateTimer</c> 的 33ms）。</summary>
    internal const int TranslationPublishIntervalMs = 33;

    private TranslationSession? _translationSession;
    private TranslationSessionSnapshot? _translationSnapshot;
    private IReadOnlyList<string>? _translatedLines;
    private TranslationOverlay? _translationOverlay;
    private IReadOnlyList<OcrTextLine>? _translationLayer;
    private string _translationSignature = "";
    private string _translationSourceText = "";
    private string _translationTarget = "";
    private string _translationUnit = "段";
    private DispatcherTimer? _translationPublishTimer;
    private bool _translationDirty;
    private bool _translationViewing;
    private bool _translationPublished;
    private bool _translationDeltaPublished;
    private bool _translationNotifiedSettled;
    private bool _translationRunning;
    private bool _translationShutdown;
    private int _translationPublishCount;
    private int _translationChangeCount;
    private bool _targetsLoading;

    /// <summary>当前显示的译文（没显示译文 = null；冒烟读它做断言）。</summary>
    internal IReadOnlyList<string>? TranslatedLines => _translatedLines;

    /// <summary>译文落点（行框 + 颜色；智能合并时行数比文字层少）。</summary>
    internal TranslationOverlay? TranslationOverlay => _translationOverlay;

    /// <summary>最近一次翻译失败的原因（成功 / 取消 / 部分失败时为空）。</summary>
    internal string TranslationError { get; private set; } = "";

    /// <summary>正在翻译（会话仍在运行且界面已同步；冒烟用它等结果）。</summary>
    internal bool Translating => _translationRunning;

    /// <summary>当前会话快照（状态 / 完成数 / 失败数；P6 导出与冒烟读它）。</summary>
    internal TranslationSessionSnapshot? TranslationSnapshot => _translationSnapshot;

    /// <summary>已经发布到画布的增量次数（验证 33ms 节流 / 增量发布）。</summary>
    internal int TranslationPublishCount => _translationPublishCount;

    /// <summary>会话状态变化次数（含流式增量）。</summary>
    internal int TranslationChangeCount => _translationChangeCount;

    /// <summary>当前是否显示译文视图。</summary>
    internal bool TranslationViewing => _translationViewing;

    /// <summary>是否有保留的翻译会话（切回原文后仍为 true）。</summary>
    internal bool TranslationHasSession => _translationSession != null;

    /// <summary>失败单元数（画布标红 / 重试按钮）。</summary>
    internal int TranslationFailedCount => _translationSnapshot?.Failed ?? 0;

    /// <summary>译文全部单元都已完成（只有这时才允许复制 / 导出译文图片）。</summary>
    internal bool TranslationComplete => TranslationExportRules.IsComplete(_translationSnapshot, _translationRunning);

    /// <summary>译文还没全部完成（进行中 / 部分失败 / 取消；P6 导出 / 复制判断可见）。</summary>
    internal bool TranslationIncomplete => _translationSession != null && !TranslationComplete;

    /// <summary>译文图片不可复制 / 导出的原因（空串 = 可以）。</summary>
    internal string TranslationImageBlockReason() =>
        TranslationExportRules.ImageBlockReason(_translationSnapshot, _translationRunning,
            _translationOverlay != null && _translatedLines != null);

    /// <summary>文本复制缺单元时的提示（完整时为空串）。</summary>
    internal string TranslationMissingHint() => TranslationExportRules.MissingHint(_translationSnapshot);

    private void FillTranslateTargets()
    {
        _targetsLoading = true;
        foreach (TranslationLanguage language in TranslationLanguages.All)
            TargetBox.Items.Add(new ComboBoxItem { Content = language.Label, Tag = language.Key });

        SelectTargetLanguage(TranslationStore.Config.Target);
        _targetsLoading = false;
        UpdateTranslateBar();
    }

    private void SelectTargetLanguage(string key)
    {
        string normalized = TranslationLanguages.Normalize(key);
        for (int i = 0; i < TargetBox.Items.Count; i++)
        {
            if (TargetBox.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, normalized, StringComparison.Ordinal))
            {
                TargetBox.SelectedIndex = i;
                return;
            }
        }

        if (TargetBox.Items.Count > 0) TargetBox.SelectedIndex = 0;
    }

    /// <summary>程序性切换下拉，不触发「用户换目标语言」的会话失效。</summary>
    private void SelectTargetLanguageSilently(string key)
    {
        bool previous = _targetsLoading;
        _targetsLoading = true;
        try
        {
            SelectTargetLanguage(key);
        }
        finally
        {
            _targetsLoading = previous;
        }
    }

    private string SelectedTarget =>
        (TargetBox.SelectedItem as ComboBoxItem)?.Tag as string ?? TranslationLanguages.DefaultTarget;

    private void TargetBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_targetsLoading) return;
        string previous = TranslationLanguages.Normalize(TranslationStore.Config.Target);
        string next = TranslationLanguages.Normalize(SelectedTarget);
        TranslationStore.SetTarget(next);
        if (!string.Equals(previous, next, StringComparison.Ordinal) && _translationSession != null)
        {
            // 目标语言变了：取消在途、丢弃旧会话（代际递增，旧回调不会写回）。
            DiscardTranslationSession();
            TranslationError = "";
            UpdateTabs();
        }

        RefreshStatus();
    }

    private void Translate_Click(object sender, RoutedEventArgs e) => _ = ToggleTranslationAsync();

    private void TranslationView_Click(object sender, RoutedEventArgs e)
    {
        if (_translationSession == null) return;
        if (_translationViewing) ClearTranslation();
        else ShowTranslationView();
    }

    private void RetryFailed_Click(object sender, RoutedEventArgs e) => RetryFailedTranslations();

    private void TranslateSettings_Click(object sender, RoutedEventArgs e) => OpenTranslationSettings();

    /// <summary>
    /// 翻译配置只在「设置 → 连接 → 翻译配置」里改：这一下把人送到那一页，结果窗自己不再带编辑器。
    /// </summary>
    private void OpenTranslationSettings() => LTools.Features.ConfigHelper.OpenTranslation();

    /// <summary>
    /// 翻一遍 / 取消 / 切回原文 / 切回译文（「翻译」按钮与「截图并翻译」入口共用）。
    /// 取消只丢弃本次在途请求；切回原文保留会话与译文，再切回不重新请求。
    /// </summary>
    internal async Task ToggleTranslationAsync()
    {
        // 正在翻译：这一下是「取消」
        if (_translationRunning || _translationSession is { State: TranslationSessionState.Running })
        {
            DiscardTranslationSession();
            TranslationError = "";
            UpdateTabs();
            RefreshStatus();
            return;
        }

        // 已经显示译文：切回原文（保留会话与进行中状态）
        if (_translationViewing && _translatedLines != null)
        {
            ClearTranslation();
            return;
        }

        if (_model == null || _model.LineCount == 0)
        {
            ToastService.Show("没有可翻译的文字", "识别结果", 1600);
            return;
        }

        // 已有会话：配置 / 语言 / 版面 / 源文本都没变，直接切回译文（0 网络请求）
        if (_translationSession != null && TryPrepareTranslation(out _, out _, out _, out string currentSignature))
        {
            if (string.Equals(currentSignature, _translationSignature, StringComparison.Ordinal))
            {
                ShowTranslationView();
                return;
            }

            DiscardTranslationSession();
        }

        if (!TryPrepareTranslation(out TranslationConfig config, out string sourceKey,
                out TranslationOverlay prepared, out string signature))
        {
            return;
        }

        await StartTranslationSessionAsync(config, sourceKey, prepared, signature);
    }

    /// <summary>准备要翻的文本与落点：校验配置、判语言 / 第二目标、按当前文字层走 P4 版面处理。</summary>
    private bool TryPrepareTranslation(out TranslationConfig config, out string sourceKey,
        out TranslationOverlay prepared, out string signature)
    {
        config = TranslationConfig.Empty;
        sourceKey = TranslationLanguages.Auto;
        prepared = TranslationLayout.Empty;
        signature = "";

        if (_model == null || _model.LineCount == 0)
        {
            ToastService.Show("没有可翻译的文字", "识别结果", 1600);
            return false;
        }

        config = TranslationStore.Config;
        if (!config.IsReady)
        {
            StatusText.Text = "翻译需要先在「设置 → 连接 → 翻译配置」里配置端点与模型，或切换到「微软翻译（免费）」";
            ToastService.Show(StatusText.Text, "识别结果", 2600, ToastKind.warning);
            return false;
        }

        // 目标语言可能在设置页刚改过：以落盘值为准（下拉只是这一处的快速切换）。
        SelectTargetLanguageSilently(config.Target);

        var source = new List<string>(_model.Lines);
        prepared = TranslationLayout.Prepare(source, _layer, TranslationStore.Layout);
        string detected = TranslationLanguages.Detect(TranslationLanguages.Join(prepared.Texts));
        sourceKey = config.Source == TranslationLanguages.Auto ? detected : config.Source;

        // 第二目标语言（照上游 resolveTranslationTarget）：自动判断出原文本来就是主目标语言时，
        // 改译成第二目标语言（中文界面译中文稿 → 出英文）；置信度不到门槛就照旧。
        string effectiveTarget = TranslationStore.ResolveTarget(config.Target,
            TranslationLanguages.Join(prepared.Texts));
        if (!TranslationLanguages.SameLanguage(effectiveTarget, config.Target))
            config = config with { Target = effectiveTarget };
        config = config with { Source = sourceKey };
        signature = TranslationSession.Signature(config, sourceKey, prepared.Texts);
        return true;
    }

    private async Task StartTranslationSessionAsync(TranslationConfig config, string sourceKey,
        TranslationOverlay prepared, string signature)
    {
        DiscardTranslationSession();
        TranslationError = "";
        _translationShutdown = false;
        _translationSignature = signature;
        _translationSourceText = _model?.AllText ?? "";
        _translationTarget = config.Target;
        _translationUnit = TranslationLayout.Normalize(TranslationStore.Layout) == TranslationLayout.Original
            ? "行"
            : "段";
        _translationPublished = false;
        _translationDeltaPublished = false;
        _translationNotifiedSettled = false;
        _translationPublishCount = 0;
        _translationChangeCount = 0;

        // 稳定落点层：只创建一次，后续增量只换文本，保留 P3 排版计划与底图缓存。
        IReadOnlyList<string> blanks = Enumerable.Repeat("", prepared.Layer.Count).ToList();
        _translationLayer = TranslationLayout.ReplaceTexts(prepared, blanks).Layer;

        var units = new List<TranslationUnit>(prepared.Texts.Count);
        for (int i = 0; i < prepared.Texts.Count; i++)
            units.Add(new TranslationUnit { Index = i, SourceText = prepared.Texts[i], Line = _translationLayer[i] });

        TranslationSession? session = null;
        session = new TranslationSession(config, sourceKey, units, cache: TranslationCache.Shared,
            onChanged: (snapshot, changed) => OnTranslationSessionChanged(session, snapshot, changed));
        _translationSession = session;
        _translationSnapshot = session.Snapshot();
        _translationRunning = true;
        TranslateBtn.Content = "取消";
        UpdateTranslateBar();
        RefreshStatus();

        // 立即切到译文视图（空 / 命中缓存 / 待派发描边），随后增量发布。
        ShowTranslationView();

        try
        {
            await session.RunAsync();
        }
        finally
        {
            if (ReferenceEquals(session, _translationSession) && !_translationShutdown)
                OnTranslationSessionChanged(session, session.Snapshot(), null);
        }
    }

    private void OnTranslationSessionChanged(TranslationSession? session, TranslationSessionSnapshot snapshot,
        int? changedUnit)
    {
        if (_translationShutdown) return;
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                    OnTranslationSessionChanged(session, snapshot, changedUnit)));
            }
            catch (InvalidOperationException)
            {
                // 窗口已关闭
            }

            return;
        }

        if (!ReferenceEquals(session, _translationSession) || session == null) return;
        // 用会话当前快照（后台回调可能在 Dispatcher 队列里排队，避免把旧快照盖到新状态上）。
        snapshot = session.Snapshot();
        _translationSnapshot = snapshot;
        _translationChangeCount++;
        if (snapshot.Settled) _translationRunning = false;

        if (snapshot.Settled && snapshot.Completed == 0 && snapshot.Failed > 0)
        {
            // 全部失败（如 401）：不显示空译文，保留失败原因。
            string error = session.LastError;
            DiscardTranslationSession();
            TranslationError = error;
            AppLog.Warn("CapturePro.Translate", "翻译失败：" + error);
            ToastService.Show("翻译失败：" + error, "识别结果", 0, ToastKind.error);
            UpdateTabs();
            RefreshStatus();
            return;
        }

        if (_translationViewing)
        {
            _translationDirty = true;
            if (snapshot.Settled)
            {
                StopPublishTimer();
                PublishTranslation(force: true);
            }
            else if (!_translationPublished || !_translationDeltaPublished)
            {
                // 首个增量立刻上屏（≤50ms 目标）；后续增量继续按 33ms 节流合并。
                PublishTranslation(force: true);
            }
            else
            {
                EnsurePublishTimer().Start();
            }
        }
        else
        {
            _translationDirty = true;
        }

        UpdateTranslateBar();
        RefreshStatus();

        if (snapshot.Settled && !_translationNotifiedSettled)
        {
            _translationNotifiedSettled = true;
            if (snapshot.Failed > 0)
            {
                ToastService.Show(string.Format(CultureInfo.CurrentCulture,
                    "已翻译 {0} {1} · {2} 个失败（可重试）", snapshot.Completed, _translationUnit,
                    snapshot.Failed), "识别结果", 2200, ToastKind.warning);
            }
            else
            {
                ToastService.Show(string.Format(CultureInfo.CurrentCulture, "已翻译 {0} {1} → {2}",
                    snapshot.Texts.Count, _translationUnit, TranslationLanguages.LabelOf(_translationTarget)),
                    "识别结果", 2000);
            }
        }
    }

    private DispatcherTimer EnsurePublishTimer()
    {
        if (_translationPublishTimer == null)
        {
            _translationPublishTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(TranslationPublishIntervalMs),
            };
            _translationPublishTimer.Tick += (_, _) =>
            {
                _translationPublishTimer?.Stop();
                if (_translationDirty) PublishTranslation();
            };
        }

        return _translationPublishTimer;
    }

    private void StopPublishTimer() => _translationPublishTimer?.Stop();

    /// <summary>把当前会话快照发布到画布（同一层只换文本，缓存保留；失败 / 待派发描边）。</summary>
    private void PublishTranslation(bool force = false)
    {
        if (_translationSession == null || _translationLayer == null) return;
        if (!force && !_translationDirty) return;
        _translationDirty = false;
        TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
        _translationSnapshot = snapshot;
        _translationDirty = false;
        _translationPublished = true;
        if (!snapshot.Settled && snapshot.Texts.Any(t => !string.IsNullOrEmpty(t)))
            _translationDeltaPublished = true;
        _translationPublishCount++;
        _translatedLines = snapshot.Texts;
        _translationOverlay = new TranslationOverlay(snapshot.Texts, _translationLayer);
        OcrCanvas.SetTranslation(_translatedLines, _translationLayer, TranslationStore.OriginalImage,
            snapshot.States);
        UpdateTabs();
        RefreshStatus();
    }

    /// <summary>切到译文视图（保留会话；立即复用已有结果 / 继续流式）。</summary>
    internal void ShowTranslationView()
    {
        if (_translationSession == null) return;
        _translationViewing = true;
        _translationDirty = true;
        PublishTranslation(force: true);
        UpdateTranslateBar();
        RefreshStatus();
    }

    /// <summary>
    /// 把译文渲染成一张图（复制译文图 / 冒烟断言）。
    /// P6：只有全部翻译单元完成才允许导出图片；未完成 / 部分失败返回 null（原因见
    /// <see cref="TranslationImageBlockReason"/>）。
    /// </summary>
    internal BitmapSource? RenderTranslationImage()
    {
        if (_translationOverlay == null) return null;
        if (!TranslationComplete) return null;
        bool onImage = TranslationStore.OriginalImage;
        return OcrImageRenderer.Render(_image, _translationOverlay.Layer, _translationOverlay.Texts,
            onImage, fillBackground: true,
            fillStyle: onImage ? TextRecognitionStore.FillStyle : null,
            highlight: onImage && TextRecognitionStore.ShowTextHighlighting,
            devicePixelRatio: VisualTreeHelper.GetDpi(this).DpiScaleX,
            translated: true);
    }

    /// <summary>
    /// 切回原文：P5 起**只切视图、保留会话与译文**（进行中的流式继续在后台收，切回译文立即复用，0 网络请求）。
    /// 真正丢弃会话用 <see cref="DiscardTranslationSession"/>（取消 / 语言或配置或源文本变化 / 关窗）。
    /// </summary>
    private void ClearTranslation()
    {
        _translationViewing = false;
        _translatedLines = null;
        _translationOverlay = null;
        _translationDirty = false;
        StopPublishTimer();
        OcrCanvas.SetTranslation(null);
        UpdateTabs();
        UpdateTranslateBar();
        RefreshStatus();
    }

    /// <summary>丢弃会话与在途请求（取消 / 语言或配置或源文本变化 / 关窗）。</summary>
    private void DiscardTranslationSession()
    {
        TranslationSession? session = _translationSession;
        _translationSession = null;
        _translationSnapshot = null;
        _translationSignature = "";
        _translationSourceText = "";
        _translationTarget = "";
        _translationLayer = null;
        _translationViewing = false;
        _translatedLines = null;
        _translationOverlay = null;
        _translationDirty = false;
        _translationPublished = false;
        _translationDeltaPublished = false;
        _translationNotifiedSettled = false;
        _translationRunning = false;
        StopPublishTimer();
        try
        {
            session?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }

        if (OcrCanvas != null && OcrCanvas.ShowingTranslation) OcrCanvas.SetTranslation(null);
        if (TranslateBtn != null) TranslateBtn.Content = "翻译";
        UpdateTranslateBar();
    }

    /// <summary>窗口关闭 / 新结果进来：取消在途并释放定时器，不再碰界面。</summary>
    private void ShutdownTranslationSession()
    {
        _translationShutdown = true;
        TranslationSession? session = _translationSession;
        _translationSession = null;
        _translationSnapshot = null;
        _translationRunning = false;
        StopPublishTimer();
        try
        {
            session?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经结束
        }

        _translatedLines = null;
        _translationOverlay = null;
        _translationLayer = null;
        _translationViewing = false;
    }

    /// <summary>只重试一个失败单元（画布点击标红单元 / 冒烟调用）。</summary>
    internal bool RetryTranslationUnit(int index)
    {
        if (_translationSession == null) return false;
        if (!_translationSession.RetryUnit(index)) return false;
        if (!_translationViewing) _translationViewing = true;
        _translationNotifiedSettled = false;
        _translationRunning = true;
        _translationSnapshot = _translationSession.Snapshot();
        _translationDirty = true;
        PublishTranslation(force: true);
        UpdateTranslateBar();
        RefreshStatus();
        return true;
    }

    /// <summary>重试全部失败单元（按钮 / 冒烟调用），返回重新派发的单元数。</summary>
    internal int RetryFailedTranslations()
    {
        if (_translationSession == null) return 0;
        TranslationSessionSnapshot snapshot = _translationSession.Snapshot();
        int count = 0;
        for (int i = 0; i < snapshot.States.Count; i++)
        {
            if (snapshot.States[i] != TranslationUnitState.Failed) continue;
            if (_translationSession.RetryUnit(i)) count++;
        }

        if (count > 0)
        {
            TranslationError = "";
            _translationNotifiedSettled = false;
            _translationRunning = true;
            _translationSnapshot = _translationSession.Snapshot();
            _translationDirty = true;
            PublishTranslation(force: true);
            UpdateTranslateBar();
            RefreshStatus();
        }

        return count;
    }

    private void OnCanvasTranslationFailedClicked(int index) => RetryTranslationUnit(index);

    private void OnSourceTextChangedForTranslation()
    {
        if (_translationSession == null) return;
        string current = _model?.AllText ?? "";
        if (string.Equals(current, _translationSourceText, StringComparison.Ordinal)) return;
        // 源文本变了：旧译文 / 进行中会话失效（缓存键也随文本变化）。
        DiscardTranslationSession();
        TranslationError = "";
        UpdateTabs();
        RefreshStatus();
    }

    /// <summary>翻译只服务文字页：别的页签把这一组收起来（不放死按钮）。</summary>
    private void UpdateTranslateBar()
    {
        if (TranslateBar == null) return;
        TranslateBar.Visibility = _tab == "text" ? Visibility.Visible : Visibility.Collapsed;
        bool running = _translationRunning;
        bool hasSession = _translationSession != null;
        bool viewing = _translationViewing && _translatedLines != null;
        if (TranslateBtn != null)
        {
            TranslateBtn.Content = running ? "取消" : viewing ? "原文" : hasSession ? "译文" : "翻译";
            TranslateBtn.IsEnabled = running || _model is { LineCount: > 0 };
            TranslateBtn.ToolTip = _model is { LineCount: > 0 }
                ? null
                : "没有识别到文字，翻译不可用";
        }

        if (TranslationViewBtn != null)
        {
            TranslationViewBtn.Visibility = running && hasSession ? Visibility.Visible : Visibility.Collapsed;
            TranslationViewBtn.Content = viewing ? "原文" : "译文";
            TranslationViewBtn.IsEnabled = hasSession;
        }

        if (RetryFailedBtn != null)
        {
            int failed = _translationSnapshot?.Failed ?? 0;
            RetryFailedBtn.Visibility = hasSession && failed > 0 ? Visibility.Visible : Visibility.Collapsed;
            RetryFailedBtn.Content = failed > 0 ? string.Format(CultureInfo.CurrentCulture, "重试失败 ({0})", failed) : "重试失败";
            RetryFailedBtn.IsEnabled = failed > 0;
        }

        if (CopyBtn != null)
        {
            string reason = viewing && TranslationStore.CopyAsImage ? TranslationImageBlockReason() : "";
            CopyBtn.ToolTip = reason.Length > 0 ? reason : null;
        }
    }

    /// <summary>译文选区变化（画布发来）：状态行上的选中字数等跟着刷新。</summary>
    private void OnCanvasTranslationSelectionChanged() => RefreshStatus();

    /// <summary>复制按钮在译文模式下的文案由这里决定（<see cref="UpdateTabs"/> 调）。</summary>
    private string CopyLabelForText()
    {
        if (_translatedLines == null) return "复制文字";
        return TranslationStore.CopyAsImage ? "复制译文图" : "复制译文";
    }
}
