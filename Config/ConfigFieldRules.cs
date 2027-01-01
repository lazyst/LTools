using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LTools.Core;
using LTools.Core.Running;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.CapturePro.Collage;
using LTools.Features.Script;
using LTools.Features.Tray;

namespace LTools.Config;

/// <summary>
/// MCP 配置域（settings / ui / floating / macros）的纯字段校验与归一。
/// 规则口径来自各设置页与运行期 Store：页面允许的值这里允许，页面拒绝的值这里报字段级问题。
/// </summary>
internal static class ConfigFieldRules
{
    private const string Invalid = "invalid_value";

    private static void Add(List<ConfigIssue> issues, string path, string message,
        string code = Invalid) => issues.Add(new ConfigIssue(path, code, message));

    private static bool OneOf(string? value, params string[] allowed)
    {
        string text = (value ?? "").Trim();
        foreach (string item in allowed)
            if (string.Equals(item, text, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool Range(int value, int min, int max) => value >= min && value <= max;
    private static bool Range(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;

    private static bool IsFinite(double value) => double.IsFinite(value);

    private static bool TryColorArgb(string? text, bool allowAlpha)
    {
        string value = (text ?? "").Trim();
        if (value.StartsWith('#')) value = value[1..];
        if ((value.Length != 6 && value.Length != 8) || (value.Length == 8 && !allowAlpha)) return false;
        return value.All(Uri.IsHexDigit);
    }

    private static bool TryColorRgb(string? text, out System.Windows.Media.Color color) =>
        ToolStyleFormat.TryParseColor(text, out color);

    private static bool TryColorRgba(string? text, out System.Windows.Media.Color color) =>
        ColorPresets.TryParse(text, out color);

    // ============ settings ============

    public static List<ConfigIssue> ValidateSettings(SettingsFile file)
    {
        var issues = new List<ConfigIssue>();
        if (!Enum.IsDefined(file.EdgeWheelVolumeEdge))
            Add(issues, "/edgeWheelVolumeEdge", "edgeWheelVolumeEdge 只能是 bottom / top / both。");
        if (!Enum.IsDefined(file.RunNotice))
            Add(issues, "/runNotice", "runNotice 只能是 onFailure / always。");
        if (!Enum.IsDefined(file.ToastPosition))
            Add(issues, "/toastPosition", "toastPosition 不是已知的提示落点。");
        if (!Enum.IsDefined(file.TrayDoubleClick))
            Add(issues, "/trayDoubleClick", "trayDoubleClick 不是已知的托盘双击行为。");

        if (file.TerminalPaths != null)
        {
            foreach ((string key, string value) in file.TerminalPaths)
            {
                if (string.IsNullOrWhiteSpace(key))
                    Add(issues, "/terminalPaths", "terminalPaths 的键不能为空。");
                if (value == null)
                    Add(issues, "/terminalPaths/" + ConfigPatch_Escape(key), "terminalPaths 的值不能为 null。");
            }
        }

        // Browser
        BrowserConfig browser = file.Browser ?? new BrowserConfig();
        if (!OneOf(browser.DefaultBrowser, "auto", "chrome", "edge", "brave", "vivaldi", "chromium", "firefox"))
            Add(issues, "/browser/defaultBrowser", "defaultBrowser 只能是 auto / chrome / edge / brave / vivaldi / chromium / firefox。");
        if (!Range(browser.DefaultTimeoutMs, 100, 600_000))
            Add(issues, "/browser/defaultTimeoutMs", "defaultTimeoutMs 必须在 100–600000 毫秒之间。");
        if (!OneOf(browser.InputMode, "auto", "synthetic", "cdp"))
            Add(issues, "/browser/inputMode", "inputMode 只能是 auto / synthetic / cdp。");

        // ActionRun
        ActionRunFile actionRun = file.ActionRun ?? new ActionRunFile();
        if (!Enum.IsDefined(actionRun.Mode))
            Add(issues, "/actionRun/mode", "actionRun.mode 只能是 exclusive / interop / queue / concurrent。");
        if (!Range(actionRun.MaxConcurrent, 1, RunLimits.MaxConcurrentCeiling))
            Add(issues, "/actionRun/maxConcurrent", $"actionRun.maxConcurrent 必须在 1–{RunLimits.MaxConcurrentCeiling} 之间。");
        if (!Range(actionRun.MaxQueued, 0, RunLimits.MaxQueuedCeiling))
            Add(issues, "/actionRun/maxQueued", $"actionRun.maxQueued 必须在 0–{RunLimits.MaxQueuedCeiling} 之间。");

        // Logging
        LogConfig logging = file.Logging ?? new LogConfig();
        if (!Enum.IsDefined(logging.Level))
            Add(issues, "/logging/level", "logging.level 只能是 error / warn / info / debug。");
        if (!Range(logging.RetentionDays, 0, 3650))
            Add(issues, "/logging/retentionDays", "logging.retentionDays 必须在 0–3650 之间（0 = 不自动清理）。");

        ValidateRecord(file.Record ?? new RecordOptions(), issues);
        ValidateShare(file.Share, issues);
        ValidateTranslation(file.Translation, issues);
        ValidateTextRecognition(file.TextRecognition, issues);
        if (file.CaptureHistory != null) ValidateRetention(file.CaptureHistory.RetentionDays,
            file.CaptureHistory.MaxEntries, file.CaptureHistory.MaxDiskMiB, "/captureHistory", 7, issues);
        if (file.PinnedHistory != null) ValidateRetention(file.PinnedHistory.RetentionDays,
            file.PinnedHistory.MaxEntries, file.PinnedHistory.MaxDiskMiB, "/pinnedHistory", 30, issues);
        ValidateFloatingToolbar(file.FloatingToolbar, issues);
        ValidatePinText(file.PinText, issues);
        ValidatePinToScreen(file.PinToScreen, issues);
        ValidateCollage(file.Collage, issues);
        ValidateQuickSearch(file.QuickSearch, issues);
        ValidateScreenshot(file.Screenshot ?? new ScreenshotFile(), issues);
        ValidateCaptureShortcuts(file.CaptureShortcuts ?? new CaptureShortcutsFile(), issues);
        ValidateDrawing(file.Drawing, issues);
        ValidateExport(file.Export, issues);
        return issues;
    }

    public static void NormalizeSettings(SettingsFile file)
    {
        file.TerminalPaths ??= new Dictionary<string, string>();
        file.Browser ??= new BrowserConfig();
        BrowserConfig browser = file.Browser;
        browser.DefaultBrowser = (browser.DefaultBrowser ?? "auto").Trim().ToLowerInvariant();
        if (browser.DefaultBrowser.Length == 0) browser.DefaultBrowser = "auto";
        browser.InputMode = Settings.NormalizeInputMode(browser.InputMode);
        browser.AllowedHosts = Settings.NormalizeAllowedHosts(browser.AllowedHosts);
        browser.DefaultTimeoutMs = Math.Clamp(browser.DefaultTimeoutMs, 100, 600_000);

        file.ActionRun ??= new ActionRunFile();
        file.ActionRun = ActionRunFile.From(file.ActionRun.ToConfig());

        file.PythonInterpreter = (file.PythonInterpreter ?? "").Trim();
        file.Logging ??= new LogConfig();
        file.Logging.RetentionDays = Math.Clamp(file.Logging.RetentionDays, 0, 3650);

        file.Record = (file.Record ?? new RecordOptions()).Normalized();

        ShareOptions share = file.Share ?? new ShareOptions();
        file.Share = new ShareOptions
        {
            Port = share.Port,
            Running = share.Running,
            Inbound = Enum.IsDefined(share.Inbound) ? share.Inbound : ShareInbound.allow,
            InboxDir = ShareOptions.NormalizeDir(share.InboxDir),
            MaxUploadBytes = share.MaxUploadBytes < 0 ? ShareOptions.DefaultMaxUploadBytes : share.MaxUploadBytes,
            RequireToken = share.RequireToken,
            Token = (share.Token ?? "").Trim().ToLowerInvariant(),
            DeviceName = ShareOptions.CleanDeviceName(share.DeviceName, ""),
        };

        TranslationFile tr = file.Translation ?? new TranslationFile();
        tr.Provider = TranslationProviders.Normalize(tr.Provider);
        tr.Endpoint = (tr.Endpoint ?? "").Trim().TrimEnd('/');
        tr.Model = (tr.Model ?? "").Trim();
        tr.ApiKey = (tr.ApiKey ?? "").Trim();
        tr.Target = TranslationLanguages.Normalize(tr.Target);
        tr.Source = TranslationLanguages.NormalizeSource(tr.Source);
        tr.TimeoutMs = Math.Clamp(tr.TimeoutMs <= 0 ? 30000 : tr.TimeoutMs, 1000, 120000);
        tr.LayoutProcessing = TranslationLayout.Normalize(tr.LayoutProcessing);
        string secondary = TranslationLanguages.NormalizeSecondary(tr.SecondaryTarget);
        tr.SecondaryTarget = secondary.Length == 0 ? null : secondary;
        tr.DetectionThreshold = TranslationLanguages.NormalizeThreshold(tr.DetectionThreshold);
        tr.Concurrency = TranslationConfig.NormalizeConcurrency(tr.Concurrency, tr.Provider);
        file.Translation = tr;

        TextRecognitionFile ocr = file.TextRecognition ?? new TextRecognitionFile();
        ocr.DefaultFormatting = OcrFormatting.Normalize(ocr.DefaultFormatting);
        ocr.DefaultPunctuation = OcrPunctuation.Normalize(ocr.DefaultPunctuation);
        ocr.ModelType = TextRecognitionStore.NormalizeModelType(ocr.ModelType);
        ocr.ResidentProcess ??= TextRecognitionStore.DefaultResidentProcess;
        ocr.ModelHotStart ??= TextRecognitionStore.DefaultModelHotStart;
        ocr.FillStyle = TextRecognitionStore.NormalizeFillStyle(ocr.FillStyle);
        ocr.ShowTextHighlighting ??= TextRecognitionStore.DefaultShowTextHighlighting;
        ocr.SaveRecognitionResultAsImage ??= TextRecognitionStore.DefaultSaveResultAsImage;
        ocr.ShowOriginalImagePreview ??= TextRecognitionStore.DefaultShowOriginalPreview;
        file.TextRecognition = ocr;

        file.CaptureHistory ??= new CaptureHistoryFile();
        file.PinnedHistory ??= new PinnedHistoryFile();

        file.FloatingToolbar ??= new FloatingToolbarFile();
        FloatingToolbarFile bar = file.FloatingToolbar;
        bar.Mode = FloatingToolbarStore.ModeOf(bar.Mode);
        bar.DropBehavior = FloatingToolbarStore.DropBehaviorOf(bar.DropBehavior);
        bar.Opacity = bar.Opacity <= 0 ? 50 : Math.Clamp(bar.Opacity, FloatingToolbarSettings.MinOpacity, FloatingToolbarSettings.MaxOpacity);
        bar.Positions = bar.Positions?.Select(item => (item ?? "").Trim()).Where(item => item.Length > 0).ToList();
        bar.Hidden = bar.Hidden?.Select(item => (item ?? "").Trim()).Where(item => item.Length > 0).ToList();

        PinTextFile pinText = file.PinText ?? new PinTextFile();
        pinText.MaximumWidth = PinTextRules.NormalizeMaximumWidth(pinText.MaximumWidth);
        pinText.FontFamily = PinTextRules.NormalizeFontFamily(pinText.FontFamily);
        pinText.FontSize = PinTextRules.NormalizeFontSize(pinText.FontSize);
        pinText.TextColor = NormalizePinTextColor(pinText.TextColor);
        pinText.BackgroundColor = NormalizePinTextColor(pinText.BackgroundColor);
        file.PinText = pinText;

        file.PinToScreen = NormalizePinToScreen(file.PinToScreen ?? new PinToScreenFile());

        CollageFile collage = file.Collage ?? new CollageFile();
        collage.Direction = CollageSettings.ParseDirection(collage.Direction).ToString().ToLowerInvariant() switch
        {
            "horizontal" => "horizontal",
            "custom" => "custom",
            _ => "vertical",
        };
        collage.Sizing = collage.Sizing?.Trim().ToLowerInvariant() == "original" ? "original" : "uniform";
        collage.Background = CollageColor.Format(CollageColor.Parse(collage.Background));
        collage.PdfStitchingMethod = (collage.PdfStitchingMethod ?? "page_based").Trim().ToLowerInvariant() == "template_based"
            ? "template_based" : "page_based";
        collage.PdfTemplateType = (collage.PdfTemplateType ?? "two_images").Trim().ToLowerInvariant();
        collage.PdfPaperSize = (collage.PdfPaperSize ?? "a4").Trim().ToLowerInvariant();
        collage.PdfOrientation = (collage.PdfOrientation ?? "portrait").Trim().ToLowerInvariant() == "landscape"
            ? "landscape" : "portrait";
        collage.PdfExportMode = (collage.PdfExportMode ?? "combined").Trim().ToLowerInvariant() == "per_page"
            ? "per_page" : "combined";
        double margin = collage.PdfMarginTopMm;
        collage.PdfMarginBottomMm = margin;
        collage.PdfMarginLeftMm = margin;
        collage.PdfMarginRightMm = margin;
        file.Collage = collage;

        QuickSearchFile quick = file.QuickSearch ?? new QuickSearchFile();
        quick.Engine = QuickSearchRules.NormalizeEngine(quick.Engine);
        quick.UrlTemplate = (quick.UrlTemplate ?? "").Trim();
        quick.Browser = (quick.Browser ?? "").Trim();
        file.QuickSearch = quick;

        file.Screenshot = NormalizeScreenshot(file.Screenshot ?? new ScreenshotFile());
        file.CaptureShortcuts = NormalizeCaptureShortcuts(file.CaptureShortcuts ?? new CaptureShortcutsFile());
        file.Drawing ??= new DrawingFile();
        file.Drawing.AutomaticSelectionExcludedTools = CaptureToolIds.Normalize(file.Drawing.AutomaticSelectionExcludedTools);
        file.Drawing.QuickSelectionDisabledTools = CaptureToolIds.Normalize(file.Drawing.QuickSelectionDisabledTools);
        file.Export = NormalizeExport(file.Export ?? new ExportFile());
    }

    private static string ConfigPatch_Escape(string token) =>
        token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static void ValidateRecord(RecordOptions rec, List<ConfigIssue> issues)
    {
        if (!Enum.IsDefined(rec.Codec)) Add(issues, "/record/codec", "codec 只能是 auto / h264 / hevc。");
        if (!Enum.IsDefined(rec.CameraShape)) Add(issues, "/record/cameraShape", "cameraShape 只能是 square / circle。");
        if (!Enum.IsDefined(rec.CameraOrientation))
            Add(issues, "/record/cameraOrientation", "cameraOrientation 必须是 0–7 的方向值。");
        if (!Range(rec.MicrophoneGainDb, RecordGain.MinDb, RecordGain.MaxDb))
            Add(issues, "/record/microphoneGainDb", "microphoneGainDb 必须在 −24–+24 dB 之间。");
        if (!Range(rec.SystemAudioGainDb, RecordGain.MinDb, RecordGain.MaxDb))
            Add(issues, "/record/systemAudioGainDb", "systemAudioGainDb 必须在 −24–+24 dB 之间。");
        if (rec.CameraDevice < -1) Add(issues, "/record/cameraDevice", "cameraDevice 不能小于 −1。");
        if (!Range(rec.CameraSize, RecordOptions.MinCameraSize, RecordOptions.MaxCameraSize))
            Add(issues, "/record/cameraSize", $"cameraSize 必须在 {RecordOptions.MinCameraSize}–{RecordOptions.MaxCameraSize} 之间。");
        if (rec.CameraOffsetLeft < 0) Add(issues, "/record/cameraOffsetLeft", "cameraOffsetLeft 不能为负数。");
        if (rec.CameraOffsetBottom < 0) Add(issues, "/record/cameraOffsetBottom", "cameraOffsetBottom 不能为负数。");
        if (!Range(rec.MouseHighlightRadius, RecordOptions.MinHighlightRadius, RecordOptions.MaxHighlightRadius))
            Add(issues, "/record/mouseHighlightRadius", $"mouseHighlightRadius 必须在 {RecordOptions.MinHighlightRadius}–{RecordOptions.MaxHighlightRadius} 之间。");
        if (!OneOf(rec.Clarity, RecordOptions.ClarityOptions))
            Add(issues, "/record/clarity", "clarity 只能是 4k / 2k / 1080p / 720p / 480p。");
        if (!Range(rec.FrameRate, RecordOptions.MinFrameRate, RecordOptions.MaxFrameRate))
            Add(issues, "/record/frameRate", $"frameRate 必须在 {RecordOptions.MinFrameRate}–{RecordOptions.MaxFrameRate} 之间。");
        if (!OneOf(rec.AnimatedClarity, RecordOptions.AnimatedClarityOptions))
            Add(issues, "/record/animatedClarity", "animatedClarity 只能是 1080p / 720p / 480p。");
        if (!Range(rec.AnimatedFrameRate, RecordOptions.MinAnimatedFrameRate, RecordOptions.MaxAnimatedFrameRate))
            Add(issues, "/record/animatedFrameRate", $"animatedFrameRate 必须在 {RecordOptions.MinAnimatedFrameRate}–{RecordOptions.MaxAnimatedFrameRate} 之间。");
        if (!OneOf(rec.OutputFormat, RecordOptions.FormatOptions))
            Add(issues, "/record/outputFormat", "outputFormat 只能是 mp4 / gif / apng / webp。");
        if (!Range(rec.TrailDurationMs, RecordOptions.MinTrailDurationMs, RecordOptions.MaxTrailDurationMs))
            Add(issues, "/record/trailDurationMs", $"trailDurationMs 必须在 {RecordOptions.MinTrailDurationMs}–{RecordOptions.MaxTrailDurationMs} 之间。");
        if (!Range(rec.KeyboardSize, RecordOptions.MinKeyboardSize, RecordOptions.MaxKeyboardSize))
            Add(issues, "/record/keyboardSize", $"keyboardSize 必须在 {RecordOptions.MinKeyboardSize}–{RecordOptions.MaxKeyboardSize} 之间。");
        if (!Range(rec.VideoQuality, 0, 100)) Add(issues, "/record/videoQuality", "videoQuality 必须在 0–100 之间。");
        if (!OneOf(rec.EncodingPreset, RecordOptions.PresetOptions))
            Add(issues, "/record/encodingPreset", "encodingPreset 不是已知的 x264 / x265 速度档。");
        if (!Range(rec.StartDelaySeconds, 0, RecordOptions.MaxStartDelaySeconds))
            Add(issues, "/record/startDelaySeconds", $"startDelaySeconds 必须在 0–{RecordOptions.MaxStartDelaySeconds} 之间。");
        foreach ((string field, string? value) in new (string, string?)[]
                 {
                     ("laserColor", rec.LaserColor), ("clickColor", rec.ClickColor),
                     ("keyboardBackgroundColor", rec.KeyboardBackgroundColor),
                     ("keyboardForegroundColor", rec.KeyboardForegroundColor),
                     ("mouseHighlightColor", rec.MouseHighlightColor),
                     ("progressBarColor", rec.ProgressBarColor),
                 })
        {
            if (!TryColorArgb(value, allowAlpha: true))
                Add(issues, "/record/" + field, field + " 必须是 #RRGGBB 或 #AARRGGBB。");
        }
    }

    private static void ValidateShare(ShareOptions? share, List<ConfigIssue> issues)
    {
        if (share == null) return;
        if (!Range(share.Port, 1024, 65535)) Add(issues, "/share/port", "share.port 必须在 1024–65535 之间。");
        if (!Enum.IsDefined(share.Inbound)) Add(issues, "/share/inbound", "share.inbound 只能是 allow / confirm / block。");
        string inbox = (share.InboxDir ?? "").Trim();
        if (inbox.Length > 0 && !Path.IsPathFullyQualified(inbox))
            Add(issues, "/share/inboxDir", "share.inboxDir 只能是空或绝对路径。");
        if (share.MaxUploadBytes < 0)
            Add(issues, "/share/maxUploadBytes", "share.maxUploadBytes 不能为负数（0 = 不限，默认 4 GiB）。");
        string token = (share.Token ?? "").Trim();
        if (token.Length > 0 && (token.Length != ShareOptions.TokenHexLength || !token.All(Uri.IsHexDigit)))
            Add(issues, "/share/token", $"share.token 必须是空或 {ShareOptions.TokenHexLength} 位十六进制。");
        string deviceName = (share.DeviceName ?? "").Trim();
        if (deviceName.Length > ShareOptions.DeviceNameMaxLength)
            Add(issues, "/share/deviceName", $"share.deviceName 不能超过 {ShareOptions.DeviceNameMaxLength} 个字符。");
        else if (deviceName.Any(char.IsControl))
            Add(issues, "/share/deviceName", "share.deviceName 不能包含控制字符。");
    }

    private static void ValidateTranslation(TranslationFile? tr, List<ConfigIssue> issues)
    {
        if (tr == null) return;
        string provider = (tr.Provider ?? "").Trim();
        if (provider.Length > 0 && !TranslationProviders.IsKnown(provider))
            Add(issues, "/translation/provider", "translation.provider 只能是 openai / microsoft-free。");
        TranslationProviderInfo info = TranslationProviders.Get(provider);
        string endpoint = (tr.Endpoint ?? "").Trim();
        if (endpoint.Length > 0)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                Add(issues, "/translation/endpoint", "translation.endpoint 必须是 http(s) 绝对地址或空。");
        }
        if (!Range(tr.TimeoutMs, 1000, 120_000))
            Add(issues, "/translation/timeoutMs", "translation.timeoutMs 必须在 1000–120000 毫秒之间。");
        string target = (tr.Target ?? "").Trim();
        if (target.Length > 0 && !TranslationLanguages.All.Any(lang => string.Equals(lang.Key, target, StringComparison.OrdinalIgnoreCase)))
            Add(issues, "/translation/target", "translation.target 不是已知语言键。");
        string source = (tr.Source ?? "").Trim();
        if (source.Length > 0 && !string.Equals(source, TranslationLanguages.Auto, StringComparison.OrdinalIgnoreCase)
            && !TranslationLanguages.All.Any(lang => string.Equals(lang.Key, source, StringComparison.OrdinalIgnoreCase)))
            Add(issues, "/translation/source", "translation.source 必须是 auto 或已知语言键。");
        string secondary = (tr.SecondaryTarget ?? "").Trim();
        if (secondary.Length > 0 && !string.Equals(secondary, "none", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(secondary, TranslationLanguages.Auto, StringComparison.OrdinalIgnoreCase)
            && !TranslationLanguages.All.Any(lang => string.Equals(lang.Key, secondary, StringComparison.OrdinalIgnoreCase)))
            Add(issues, "/translation/secondaryTarget", "translation.secondaryTarget 必须是空 / auto / none 或已知语言键。");
        string layout = (tr.LayoutProcessing ?? "").Trim();
        if (layout.Length > 0 && !string.Equals(layout, TranslationLayout.SmartMerge, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(layout, TranslationLayout.Original, StringComparison.OrdinalIgnoreCase))
            Add(issues, "/translation/layoutProcessing", "translation.layoutProcessing 只能是 smart_merge / original。");
        if (!Range(tr.DetectionThreshold, TranslationLanguages.MinThreshold, TranslationLanguages.MaxThreshold))
            Add(issues, "/translation/detectionThreshold", $"translation.detectionThreshold 必须在 {TranslationLanguages.MinThreshold}–{TranslationLanguages.MaxThreshold} 之间。");
        if (!Range(tr.Concurrency, TranslationConfig.MinConcurrency, info.MaxConcurrency))
            Add(issues, "/translation/concurrency", $"translation.concurrency 必须在 {TranslationConfig.MinConcurrency}–{info.MaxConcurrency} 之间。");
    }

    private static void ValidateTextRecognition(TextRecognitionFile? ocr, List<ConfigIssue> issues)
    {
        if (ocr == null) return;
        if (ocr.DefaultFormatting != null && !OneOf(ocr.DefaultFormatting, OcrFormatting.Keys.ToArray()))
            Add(issues, "/textRecognition/defaultFormatting", "defaultFormatting 只能是 none / keep / remove / smart。");
        if (ocr.DefaultPunctuation != null && !OneOf(ocr.DefaultPunctuation, OcrPunctuation.Keys.ToArray()))
            Add(issues, "/textRecognition/defaultPunctuation", "defaultPunctuation 只能是 none / half / full。");
        if (ocr.ModelType != null && !OneOf(ocr.ModelType, TextRecognitionStore.ModelExtraSmall,
                TextRecognitionStore.ModelSmall, TextRecognitionStore.ModelMedium))
            Add(issues, "/textRecognition/modelType", "modelType 只能是 extra_small / small / medium。");
        if (ocr.FillStyle != null && !OneOf(ocr.FillStyle, OcrFillStyle.Blur, OcrFillStyle.BackgroundFill))
            Add(issues, "/textRecognition/fillStyle", "fillStyle 只能是 blur / background_fill。");
    }

    private static void ValidateRetention(int retentionDays, int maxEntries, int maxDiskMiB,
        string basePath, int defaultDays, List<ConfigIssue> issues)
    {
        if (!Range(retentionDays, 1, 365))
            Add(issues, basePath + "/retentionDays", $"retentionDays 必须在 1–365 之间（默认 {defaultDays}）。");
        if (!Range(maxEntries, 1, 1000))
            Add(issues, basePath + "/maxEntries", "maxEntries 必须在 1–1000 之间。");
        if (!Range(maxDiskMiB, 128, 10240))
            Add(issues, basePath + "/maxDiskMiB", "maxDiskMiB 必须在 128–10240 之间。");
    }

    private static void ValidateFloatingToolbar(FloatingToolbarFile? bar, List<ConfigIssue> issues)
    {
        if (bar == null) return;
        if (bar.Mode != null && !OneOf(bar.Mode, FloatingToolbarSettings.ModeIcon, FloatingToolbarSettings.ModeToolbar))
            Add(issues, "/floatingToolbar/mode", "floatingToolbar.mode 只能是 icon / toolbar。");
        if (!Range(bar.Opacity, FloatingToolbarSettings.MinOpacity, FloatingToolbarSettings.MaxOpacity))
            Add(issues, "/floatingToolbar/opacity", $"floatingToolbar.opacity 必须在 {FloatingToolbarSettings.MinOpacity}–{FloatingToolbarSettings.MaxOpacity} 之间。");
        if (bar.DropBehavior != null && !OneOf(bar.DropBehavior,
                FloatingToolbarSettings.DropPin, FloatingToolbarSettings.DropStitch,
                FloatingToolbarSettings.DropSplit, FloatingToolbarSettings.DropEdit))
            Add(issues, "/floatingToolbar/dropBehavior", "floatingToolbar.dropBehavior 只能是 pin_to_screen / image_stitching / image_splitting / image_editing。");
        if (bar.Placement != null && (!IsFinite(bar.Placement.Left) || !IsFinite(bar.Placement.Top)))
            Add(issues, "/floatingToolbar/placement", "floatingToolbar.placement 坐标必须是有限数。");
        ValidateStringList(bar.Positions, "/floatingToolbar/positions", issues);
        ValidateStringList(bar.Hidden, "/floatingToolbar/hidden", issues);
    }

    private static void ValidateStringList(List<string>? list, string path, List<ConfigIssue> issues)
    {
        if (list == null) return;
        for (int i = 0; i < list.Count; i++)
            if (string.IsNullOrWhiteSpace(list[i]))
                Add(issues, path + "/" + i, "列表项不能为空字符串。");
    }

    private static void ValidatePinText(PinTextFile? pinText, List<ConfigIssue> issues)
    {
        if (pinText == null) return;
        if (pinText.MaximumWidth is { } width && !Range(width, PinTextRules.MinMaximumWidth, PinTextRules.MaxMaximumWidth))
            Add(issues, "/pinText/maximumWidth", $"pinText.maximumWidth 必须在 {PinTextRules.MinMaximumWidth}–{PinTextRules.MaxMaximumWidth} 之间。");
        if (pinText.FontSize is { } size && !Range(size, PinTextRules.MinFontSize, PinTextRules.MaxFontSize))
            Add(issues, "/pinText/fontSize", $"pinText.fontSize 必须在 {PinTextRules.MinFontSize}–{PinTextRules.MaxFontSize} 之间。");
        if ((pinText.FontFamily ?? "").Trim().Length > PinTextRules.MaxFontFamilyLength)
            Add(issues, "/pinText/fontFamily", "pinText.fontFamily 不能超过 1024 字符。");
        foreach ((string field, string? value) in new[] { ("textColor", pinText.TextColor), ("backgroundColor", pinText.BackgroundColor) })
        {
            string text = (value ?? "").Trim();
            if (text.Length == 0 || string.Equals(text, PinTextRules.SystemColor, StringComparison.OrdinalIgnoreCase)) continue;
            if (PinTextRules.ParseColor(text) == null)
                Add(issues, "/pinText/" + field, "pinText." + field + " 必须是 system 或 #RRGGBB / #AARRGGBB。");
        }
    }

    private static void ValidatePinToScreen(PinToScreenFile? file, List<ConfigIssue> issues)
    {
        if (file == null) return;
        foreach ((string field, string? value) in new[]
                 {
                     ("doubleClickAction", file.DoubleClickAction), ("middleButtonAction", file.MiddleButtonAction),
                 })
        {
            if (value == null) continue;
            string text = value.Trim();
            if (text.Length == 0) continue;
            if (!PointerActions.PinOptions.Any(item => string.Equals(item.Key, text, StringComparison.OrdinalIgnoreCase)))
                Add(issues, "/pinToScreen/" + field, "pinToScreen." + field + " 不是已知的贴图指针动作。");
        }
        foreach ((string field, string? value) in new[]
                 {
                     ("borderColor", file.BorderColor), ("borderActiveColor", file.BorderActiveColor),
                     ("lockedBorderColor", file.LockedBorderColor), ("shadowColor", file.ShadowColor),
                     ("shadowActiveColor", file.ShadowActiveColor), ("lockedShadowColor", file.LockedShadowColor),
                 })
        {
            if (value == null) continue;
            if (!TryColorRgba(value, out _)) Add(issues, "/pinToScreen/" + field, "pinToScreen." + field + " 必须是 #RRGGBB / #RRGGBBAA。");
        }
        if (file.MouseWheelZoomMode != null && !OneOf(file.MouseWheelZoomMode, PinSettings.ZoomModes.Select(item => item.Key).ToArray()))
            Add(issues, "/pinToScreen/mouseWheelZoomMode", "pinToScreen.mouseWheelZoomMode 不是已知的缩放锚点。");
        if (file.MouseWheelOpacityStep is { } opacityStep && !Range(opacityStep, PinSettings.MinStep, PinSettings.MaxStep))
            Add(issues, "/pinToScreen/mouseWheelOpacityStep", $"mouseWheelOpacityStep 必须在 {PinSettings.MinStep}–{PinSettings.MaxStep} 之间。");
        if (file.MouseWheelZoomStep is { } zoomStep && !Range(zoomStep, PinSettings.MinStep, PinSettings.MaxStep))
            Add(issues, "/pinToScreen/mouseWheelZoomStep", $"mouseWheelZoomStep 必须在 {PinSettings.MinStep}–{PinSettings.MaxStep} 之间。");
        if (file.DuplicateContentAction != null && !OneOf(file.DuplicateContentAction, PinSettings.DuplicateActions.Select(item => item.Key).ToArray()))
            Add(issues, "/pinToScreen/duplicateContentAction", "pinToScreen.duplicateContentAction 不是已知取值。");
        if (file.QuickTextAnnotationStyles != null)
        {
            foreach ((string key, PinTextAnnotationStyleFile? style) in file.QuickTextAnnotationStyles)
            {
                if (!OneOf(key, PinSettings.AnnotationTools.Select(item => item.Key).ToArray()))
                {
                    Add(issues, "/pinToScreen/quickTextAnnotationStyles/" + ConfigPatch_Escape(key), "未知的快速标注工具键：" + key);
                    continue;
                }
                if (style == null) continue;
                string p = "/pinToScreen/quickTextAnnotationStyles/" + key;
                if (style.Color != null && style.Color.Trim().Length > 0 && !TryColorRgba(style.Color, out _))
                    Add(issues, p + "/color", "颜色必须是 #RRGGBBAA。");
                if (style.Width is { } w && (!IsFinite(w) || w <= 0 || w > 72))
                    Add(issues, p + "/width", "width 必须在 0–72 之间。");
                if (style.StrokeStyle is { } ss && !Range(ss, 0, 2))
                    Add(issues, p + "/strokeStyle", "strokeStyle 只能是 0 / 1 / 2。");
                if (style.RenderingStyle is { } rs && !Range(rs, 0, 2))
                    Add(issues, p + "/renderingStyle", "renderingStyle 只能是 0 / 1 / 2。");
            }
        }
    }

    private static void ValidateCollage(CollageFile? collage, List<ConfigIssue> issues)
    {
        if (collage == null) return;
        if (!OneOf(collage.Direction, "vertical", "horizontal", "custom"))
            Add(issues, "/collage/direction", "collage.direction 只能是 vertical / horizontal / custom。");
        if (!OneOf(collage.Sizing, "uniform", "original"))
            Add(issues, "/collage/sizing", "collage.sizing 只能是 uniform / original。");
        if (collage.BorderPx < 0) Add(issues, "/collage/borderPx", "collage.borderPx 不能为负数。");
        if (collage.SpacingPx < 0) Add(issues, "/collage/spacingPx", "collage.spacingPx 不能为负数。");
        if (collage.Rows < 1) Add(issues, "/collage/rows", "collage.rows 不能小于 1。");
        if (collage.Columns < 1) Add(issues, "/collage/columns", "collage.columns 不能小于 1。");
        if (!TryColorRgba(collage.Background, out _))
            Add(issues, "/collage/background", "collage.background 必须是 #RRGGBBAA。");
        if (!OneOf(collage.PdfStitchingMethod, "page_based", "template_based"))
            Add(issues, "/collage/pdfStitchingMethod", "pdfStitchingMethod 只能是 page_based / template_based。");
        if (!OneOf(collage.PdfTemplateType, "two_images", "id_card", "three_images", "four_images",
                "five_images", "six_images", "seven_images", "eight_images", "nine_images"))
            Add(issues, "/collage/pdfTemplateType", "pdfTemplateType 不是已知模板。");
        if (!OneOf(collage.PdfPaperSize, "a3", "a4", "a5", "b5", "letter", "legal", "custom", "image_size"))
            Add(issues, "/collage/pdfPaperSize", "pdfPaperSize 不是已知纸张。");
        if (!OneOf(collage.PdfOrientation, "portrait", "landscape"))
            Add(issues, "/collage/pdfOrientation", "pdfOrientation 只能是 portrait / landscape。");
        if (!OneOf(collage.PdfExportMode, "combined", "per_page"))
            Add(issues, "/collage/pdfExportMode", "pdfExportMode 只能是 combined / per_page。");
        if (!Range(collage.PdfImageQuality, 0, 100))
            Add(issues, "/collage/pdfImageQuality", "pdfImageQuality 必须在 0–100 之间。");
        if (!IsFinite(collage.PdfImageSpacingMm) || collage.PdfImageSpacingMm < 0)
            Add(issues, "/collage/pdfImageSpacingMm", "pdfImageSpacingMm 必须是非负有限数。");
        if (!IsFinite(collage.PdfCustomWidthMm) || collage.PdfCustomWidthMm <= 0)
            Add(issues, "/collage/pdfCustomWidthMm", "pdfCustomWidthMm 必须是正数。");
        if (!IsFinite(collage.PdfCustomHeightMm) || collage.PdfCustomHeightMm <= 0)
            Add(issues, "/collage/pdfCustomHeightMm", "pdfCustomHeightMm 必须是正数。");
        foreach ((string field, double value) in new[]
                 {
                     ("pdfMarginTopMm", collage.PdfMarginTopMm), ("pdfMarginBottomMm", collage.PdfMarginBottomMm),
                     ("pdfMarginLeftMm", collage.PdfMarginLeftMm), ("pdfMarginRightMm", collage.PdfMarginRightMm),
                 })
        {
            if (!IsFinite(value) || value < 0) Add(issues, "/collage/" + field, "页边距必须是非负有限数。");
        }
    }

    private static void ValidateQuickSearch(QuickSearchFile? quick, List<ConfigIssue> issues)
    {
        if (quick == null) return;
        if (!OneOf(quick.Engine, QuickSearchRules.Bing, QuickSearchRules.Google, QuickSearchRules.Baidu, QuickSearchRules.Custom))
            Add(issues, "/quickSearch/engine", "quickSearch.engine 只能是 bing / google / baidu / custom。");
        string? error = QuickSearchRules.TemplateError(quick.Engine, quick.UrlTemplate);
        if (error != null) Add(issues, "/quickSearch/urlTemplate", error);
    }

    private static readonly string[] OverlayActions = { "copy", "save", "quick_save", "pin", "ocr", "ocr_copy", "cancel", "none" };
    private static readonly string[] OcrActions =
    {
        "no_action", "copy_text", "copy_text_and_end_screenshot", "quick_copy_text",
        "quick_copy_text_and_end_screenshot", "enable_edit_mode",
    };

    private static void ValidateScreenshot(ScreenshotFile shot, List<ConfigIssue> issues)
    {
        if (shot.DelaySeconds is { } delay && !Range(delay, 1, 10))
            Add(issues, "/screenshot/delaySeconds", "screenshot.delaySeconds 必须在 1–10 之间。");
        if (shot.DoubleClickAction != null && !OneOf(shot.DoubleClickAction, OverlayActions))
            Add(issues, "/screenshot/doubleClickAction", "doubleClickAction 不是已知的覆盖层完成动作。");
        if (shot.MiddleButtonAction != null && !OneOf(shot.MiddleButtonAction, OverlayActions))
            Add(issues, "/screenshot/middleButtonAction", "middleButtonAction 不是已知的覆盖层完成动作。");
        if (shot.AutoExecuteAfterTextRecognition != null && !OneOf(shot.AutoExecuteAfterTextRecognition, OcrActions))
            Add(issues, "/screenshot/autoExecuteAfterTextRecognition", "autoExecuteAfterTextRecognition 不是已知的识别后动作。");
        ValidatePresets(shot.StrokeColorPresets, "/screenshot/strokeColorPresets", issues);
        ValidatePresets(shot.FillColorPresets, "/screenshot/fillColorPresets", issues);
        ValidatePresets(shot.HighlightColorPresets, "/screenshot/highlightColorPresets", issues);
        if (shot.ScrollingAutoScrollIntervalMs is { } interval
            && !Range(interval, ScreenshotBehavior.MinScrollingAutoScrollIntervalMs, ScreenshotBehavior.MaxScrollingAutoScrollIntervalMs))
            Add(issues, "/screenshot/scrollingAutoScrollIntervalMs",
                $"scrollingAutoScrollIntervalMs 必须在 {ScreenshotBehavior.MinScrollingAutoScrollIntervalMs}–{ScreenshotBehavior.MaxScrollingAutoScrollIntervalMs} 之间。");
        if (shot.SelectionResizeMode != null && !OneOf(shot.SelectionResizeMode,
                ScreenshotBehavior.ResizeFollowMovement, ScreenshotBehavior.ResizeFollowPosition))
            Add(issues, "/screenshot/selectionResizeMode", "selectionResizeMode 只能是 follow_mouse_movement / follow_mouse_position。");
        if (shot.HidpiImageScaling != null)
        {
            string value = shot.HidpiImageScaling.Trim();
            if (!string.Equals(value, ScreenshotBehavior.HidpiDisabled, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(value, ScreenshotBehavior.HidpiAuto, StringComparison.OrdinalIgnoreCase)
                && !ScreenshotBehavior.TryParsePercentage(value, out _))
                Add(issues, "/screenshot/hidpiImageScaling", "hidpiImageScaling 只能是 disabled / auto / 125–350 的 25 倍数。");
        }
        if (shot.PdfPageSize != null && !OneOf(shot.PdfPageSize,
                ScreenshotBehavior.PdfImageSize, ScreenshotBehavior.PdfA4Portrait, ScreenshotBehavior.PdfA4Landscape))
            Add(issues, "/screenshot/pdfPageSize", "pdfPageSize 只能是 image_size / a4_portrait / a4_landscape。");
        if (shot.ToolbarSize != null && !OneOf(shot.ToolbarSize, OverlayUiSettings.ToolbarNormal, OverlayUiSettings.ToolbarSmall))
            Add(issues, "/screenshot/toolbarSize", "toolbarSize 只能是 normal / small。");
        if (shot.SelectionTransitionAnimation is { } transition
            && transition is not (OverlayUiSettings.TransitionNone or OverlayUiSettings.TransitionSoft or OverlayUiSettings.TransitionFast))
            Add(issues, "/screenshot/selectionTransitionAnimation", "selectionTransitionAnimation 只能是 0 / 32 / 72。");
        if (shot.SelectionDisplayUnit != null && !OneOf(shot.SelectionDisplayUnit,
                OverlayUiSettings.UnitPhysical, OverlayUiSettings.UnitLogical))
            Add(issues, "/screenshot/selectionDisplayUnit", "selectionDisplayUnit 只能是 physical_pixels / logical_pixels。");
        if (shot.ColorPickerDisplayMode != null && !OneOf(shot.ColorPickerDisplayMode,
                OverlayUiSettings.PickerHideOutsideSelection, OverlayUiSettings.PickerAlwaysShow, OverlayUiSettings.PickerAlwaysHide))
            Add(issues, "/screenshot/colorPickerDisplayMode", "colorPickerDisplayMode 不是已知取值。");
        if (shot.ColorPickerCoordinateMode != null && !OneOf(shot.ColorPickerCoordinateMode,
                OverlayUiSettings.CoordGlobal, OverlayUiSettings.CoordRelative))
            Add(issues, "/screenshot/colorPickerCoordinateMode", "colorPickerCoordinateMode 只能是 global / relative。");
        if (shot.ColorPickerFormat != null && !OneOf(shot.ColorPickerFormat,
                OverlayUiSettings.FormatHex, OverlayUiSettings.FormatHexWithoutHash,
                OverlayUiSettings.FormatRgb, OverlayUiSettings.FormatHsl, OverlayUiSettings.FormatHsb))
            Add(issues, "/screenshot/colorPickerFormat", "colorPickerFormat 不是已知色值格式。");
        if (shot.ShortcutHintOpacity is { } opacity && !Range(opacity, OverlayUiSettings.MinHintOpacity, OverlayUiSettings.MaxHintOpacity))
            Add(issues, "/screenshot/shortcutHintOpacity", "shortcutHintOpacity 必须在 0–100 之间。");
        foreach ((string field, string? value) in new[]
                 {
                     ("selectionBorderColor", shot.SelectionBorderColor), ("selectionMaskColor", shot.SelectionMaskColor),
                     ("cursorGuideLineColor", shot.CursorGuideLineColor),
                     ("selectionCenterGuideLineColor", shot.SelectionCenterGuideLineColor),
                     ("monitorCenterGuideLineColor", shot.MonitorCenterGuideLineColor),
                     ("colorPickerCenterGuideLineColor", shot.ColorPickerCenterGuideLineColor),
                 })
        {
            if (value == null) continue;
            if (!TryColorRgba(value, out _)) Add(issues, "/screenshot/" + field, "screenshot." + field + " 必须是 #RRGGBB / #RRGGBBAA。");
        }
    }

    private static void ValidatePresets(List<string>? presets, string path, List<ConfigIssue> issues)
    {
        if (presets == null) return;
        if (presets.Count != 5)
        {
            Add(issues, path, "颜色预设必须正好 5 个。");
            return;
        }
        for (int i = 0; i < presets.Count; i++)
            if (!TryColorRgba(presets[i], out _))
                Add(issues, path + "/" + i, "颜色预设必须是 #RRGGBBAA。");
    }

    private static void ValidateCaptureShortcuts(CaptureShortcutsFile file, List<ConfigIssue> issues)
    {
        ValidateShortcutMap(CaptureShortcutScope.Screenshot, file.Screenshot, "/captureShortcuts/screenshot", issues);
        ValidateShortcutMap(CaptureShortcutScope.Drawing, file.Drawing, "/captureShortcuts/drawing", issues);
        ValidateShortcutMap(CaptureShortcutScope.PinToScreen, file.PinToScreen, "/captureShortcuts/pinToScreen", issues);
        ValidateShortcutMap(CaptureShortcutScope.Recording, file.Recording, "/captureShortcuts/recording", issues);
    }

    private static void ValidateShortcutMap(CaptureShortcutScope scope, Dictionary<string, List<string>>? map,
        string basePath, List<ConfigIssue> issues)
    {
        if (map == null) return;
        foreach ((string id, List<string>? chords) in map)
        {
            if (!CaptureShortcutTable.Of(scope).Any(entry => string.Equals(entry.Id, id, StringComparison.Ordinal)))
            {
                Add(issues, basePath + "/" + ConfigPatch_Escape(id), "未知的快捷键动作键：" + id);
                continue;
            }
            if (chords == null)
            {
                Add(issues, basePath + "/" + ConfigPatch_Escape(id), "快捷键列表不能为 null。");
                continue;
            }
            for (int i = 0; i < chords.Count; i++)
            {
                string text = (chords[i] ?? "").Trim();
                if (text.Length == 0 || !CaptureChord.TryParse(text, out _))
                    Add(issues, basePath + "/" + ConfigPatch_Escape(id) + "/" + i, "快捷键无效：" + (chords[i] ?? ""));
            }
        }
    }

    private static void ValidateDrawing(DrawingFile? drawing, List<ConfigIssue> issues)
    {
        if (drawing == null) return;
        ValidateToolIds(drawing.AutomaticSelectionExcludedTools, "/drawing/automaticSelectionExcludedTools", issues);
        ValidateToolIds(drawing.QuickSelectionDisabledTools, "/drawing/quickSelectionDisabledTools", issues);
    }

    private static void ValidateToolIds(List<string>? ids, string path, List<ConfigIssue> issues)
    {
        if (ids == null) return;
        for (int i = 0; i < ids.Count; i++)
            if (CaptureToolIds.Parse(ids[i]) == null)
                Add(issues, path + "/" + i, "未知的绘图工具键：" + (ids[i] ?? ""));
    }

    private static void ValidateExport(ExportFile? export, List<ConfigIssue> issues)
    {
        if (export == null) return;
        if (export.Format != null && !OneOf(export.Format, "png", "jpeg", "bmp", "tiff"))
            Add(issues, "/export/format", "export.format 只能是 png / jpeg / bmp / tiff。");
        if (export.Quality is { } quality && !Range(quality, 0, 100))
            Add(issues, "/export/quality", "export.quality 必须在 0–100 之间。");
        if (export.Compression != null && !OneOf(export.Compression, "low", "medium", "high"))
            Add(issues, "/export/compression", "export.compression 只能是 low / medium / high。");
        if (export.SaveAsDialog != null && !OneOf(export.SaveAsDialog, "builtin", "system"))
            Add(issues, "/export/saveAsDialog", "export.saveAsDialog 只能是 builtin / system。");
        if (export.AutoSaveAfterExecutionActions != null)
        {
            for (int i = 0; i < export.AutoSaveAfterExecutionActions.Count; i++)
            {
                string key = (export.AutoSaveAfterExecutionActions[i] ?? "").Trim().ToLowerInvariant();
                if (!ExportSettings.Scenarios.Any(item => item.Key == key))
                    Add(issues, "/export/autoSaveAfterExecutionActions/" + i, "未知的自动保存场景键：" + export.AutoSaveAfterExecutionActions[i]);
            }
        }
    }

    private static string? NormalizePinTextColor(string? value)
    {
        string text = (value ?? "").Trim();
        if (text.Length == 0) return null;
        if (string.Equals(text, PinTextRules.SystemColor, StringComparison.OrdinalIgnoreCase))
            return PinTextRules.SystemColor;
        return PinTextRules.FormatColor(PinTextRules.ParseColor(text));
    }

    private static PinToScreenFile NormalizePinToScreen(PinToScreenFile file)
    {
        file.ShowBorderByDefault ??= true;
        file.ShowShadowByDefault ??= false;
        file.BorderColor = NormalizeRgbaColor(file.BorderColor, "#DBDBDBFF");
        file.BorderActiveColor = NormalizeRgbaColor(file.BorderActiveColor, "#69B1FFFF");
        file.LockedBorderColor = NormalizeRgbaColor(file.LockedBorderColor, "#FAAD14FF");
        file.ShadowColor = NormalizeRgbaColor(file.ShadowColor, "#BFBFBFFF");
        file.ShadowActiveColor = NormalizeRgbaColor(file.ShadowActiveColor, "#69B1FFFF");
        file.LockedShadowColor = NormalizeRgbaColor(file.LockedShadowColor, "#FAAD14FF");
        file.MouseWheelZoomMode = PinSettings.NormalizeZoomMode(file.MouseWheelZoomMode);
        file.MouseWheelZoomStep = PinSettings.NormalizeStep(file.MouseWheelZoomStep, PinSettings.DefaultZoomStep);
        file.MouseWheelOpacityStep = PinSettings.NormalizeStep(file.MouseWheelOpacityStep, PinSettings.DefaultOpacityStep);
        file.ShowWindowButtons ??= true;
        file.ConfirmBeforeClosingWindow ??= false;
        file.DuplicateContentAction = PinSettings.NormalizeDuplicateAction(file.DuplicateContentAction);
        file.AutoResizeWindow ??= true;
        file.QuickAnnotationForSelectedText ??= true;
        if (file.DoubleClickAction != null) file.DoubleClickAction = (file.DoubleClickAction ?? "").Trim().ToLowerInvariant();
        if (file.MiddleButtonAction != null) file.MiddleButtonAction = (file.MiddleButtonAction ?? "").Trim().ToLowerInvariant();
        return file;
    }

    private static string NormalizeRgbaColor(string? value, string fallback) =>
        TryColorRgba(value, out var color) ? ColorPresets.Format(color) : fallback;

    private static ScreenshotFile NormalizeScreenshot(ScreenshotFile shot)
    {
        shot.DelaySeconds ??= 3;
        shot.DoubleClickAction = (shot.DoubleClickAction ?? "copy").Trim().ToLowerInvariant();
        shot.MiddleButtonAction = (shot.MiddleButtonAction ?? "pin").Trim().ToLowerInvariant();
        shot.AutoExecuteAfterTextRecognition = ScreenshotBehavior.NormalizeOcrAction(shot.AutoExecuteAfterTextRecognition);
        shot.ShutterSound ??= true;
        shot.ScreenshotSound ??= false;
        if (shot.StrokeColorPresets != null) shot.StrokeColorPresets = NormalizePresets(shot.StrokeColorPresets);
        if (shot.FillColorPresets != null) shot.FillColorPresets = NormalizePresets(shot.FillColorPresets);
        if (shot.HighlightColorPresets != null) shot.HighlightColorPresets = NormalizePresets(shot.HighlightColorPresets);
        shot.ScrollingAutoScrollIntervalMs = ScreenshotBehavior.NormalizeInterval(shot.ScrollingAutoScrollIntervalMs);
        shot.CaptureCursor ??= false;
        shot.ConfirmBeforeExitViaShortcut ??= false;
        shot.QuickSelectionModification ??= true;
        shot.SelectionResizeMode = ScreenshotBehavior.NormalizeResizeMode(shot.SelectionResizeMode);
        shot.HidpiImageScaling = ScreenshotBehavior.NormalizeHidpi(shot.HidpiImageScaling);
        shot.PdfPageSize = ScreenshotBehavior.NormalizePdfPageSize(shot.PdfPageSize);
        shot.ToolbarSize = OverlayUiSettings.NormalizeToolbarSize(shot.ToolbarSize);
        shot.SelectionTransitionAnimation = OverlayUiSettings.TransitionValue(
            OverlayUiSettings.NormalizeTransition(shot.SelectionTransitionAnimation));
        shot.SelectionDisplayUnit = OverlayUiSettings.NormalizeUnit(shot.SelectionDisplayUnit);
        shot.SelectionToolbarHidden ??= false;
        shot.ShowEditSelectionToolbar ??= true;
        shot.ColorPickerDisplayMode = OverlayUiSettings.NormalizePickerMode(shot.ColorPickerDisplayMode);
        shot.ColorPickerCoordinateMode = OverlayUiSettings.NormalizeCoordinateMode(shot.ColorPickerCoordinateMode);
        shot.ColorPickerFormat = OverlayUiSettings.NormalizeColorFormat(shot.ColorPickerFormat);
        shot.SelectionBorderColor = NormalizeRgbaColor(shot.SelectionBorderColor, "#4D6BFEFF");
        shot.SelectionMaskColor = NormalizeRgbaColor(shot.SelectionMaskColor, "#00000080");
        shot.ShortcutHintOpacity = OverlayUiSettings.NormalizeOpacity(shot.ShortcutHintOpacity);
        shot.AreaTypeHintEnabled ??= true;
        shot.ShowGuidesByDefault ??= false;
        shot.AdaptiveGuideColors ??= true;
        shot.CursorGuideLineColor = NormalizeRgbaColor(shot.CursorGuideLineColor, "#000000FF");
        shot.SelectionCenterGuideLineColor = NormalizeRgbaColor(shot.SelectionCenterGuideLineColor, "#4D6BFEFF");
        shot.MonitorCenterGuideLineColor = NormalizeRgbaColor(shot.MonitorCenterGuideLineColor, "#FF0000FF");
        shot.ColorPickerCenterGuideLineColor = NormalizeRgbaColor(shot.ColorPickerCenterGuideLineColor, "#00000000");
        return shot;
    }

    private static List<string> NormalizePresets(List<string> presets)
    {
        var result = new List<string>(5);
        foreach (string item in presets)
            result.Add(TryColorRgba(item, out var color) ? ColorPresets.Format(color) : item);
        return result;
    }

    private static CaptureShortcutsFile NormalizeCaptureShortcuts(CaptureShortcutsFile file)
    {
        file.Screenshot = NormalizeShortcutMap(file.Screenshot);
        file.Drawing = NormalizeShortcutMap(file.Drawing);
        file.PinToScreen = NormalizeShortcutMap(file.PinToScreen);
        file.Recording = NormalizeShortcutMap(file.Recording);
        return file;
    }

    private static Dictionary<string, List<string>> NormalizeShortcutMap(Dictionary<string, List<string>>? map)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (map == null) return result;
        foreach ((string key, List<string> value) in map)
            result[key] = CaptureShortcutTable.Normalize(value ?? new List<string>());
        return result;
    }

    private static ExportFile NormalizeExport(ExportFile export)
    {
        string format = (export.Format ?? "png").Trim().ToLowerInvariant();
        export.Format = format is "jpeg" or "bmp" or "tiff" ? format : "png";
        export.Quality = ExportSettings.NormalizeQuality(export.Quality);
        export.Compression = ExportSettings.CompressionKey(ExportSettings.ParseCompression(export.Compression));
        export.SaveDirectory = ExportSettings.NormalizeDirectory(export.SaveDirectory);
        export.ManualFileNameFormat = ExportSettings.NormalizeNameFormat(export.ManualFileNameFormat);
        export.AutoFileNameFormat = ExportSettings.NormalizeNameFormat(export.AutoFileNameFormat);
        export.SaveAsDialog = string.Equals(export.SaveAsDialog, "system", StringComparison.OrdinalIgnoreCase) ? "system" : "builtin";
        export.ShowSaveResult ??= false;
        export.CopyImageFileToClipboard ??= false;
        export.AutoSaveAfterExecutionActions = (export.AutoSaveAfterExecutionActions ?? new List<string>())
            .Select(key => (key ?? "").Trim().ToLowerInvariant())
            .Where(key => ExportSettings.Scenarios.Any(item => item.Key == key))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return export;
    }

    // ============ ui ============

    public static List<ConfigIssue> ValidateUi(UiStateFile file)
    {
        var issues = new List<ConfigIssue>();
        ValidateStrings(file.NavExpandedGroups, "/navExpandedGroups", issues);
        ValidateStrings(file.ToolboxCollapsedGroups, "/toolboxCollapsedGroups", issues);
        ValidateStrings(file.ToolboxExpandedUnits, "/toolboxExpandedUnits", issues);
        ValidateStrings(file.RecentActionIds, "/recentActionIds", issues);
        ValidateStrings(file.FavoriteUnits, "/favoriteUnits", issues);
        ValidateStrings(file.RecentUnits, "/recentUnits", issues);
        ValidateStrings(file.RecentApps, "/recentApps", issues);
        if (!(file.EditorDrawerWidth == 0 || Range(file.EditorDrawerWidth, 300, 720)))
            Add(issues, "/editorDrawerWidth", "editorDrawerWidth 必须是 0（默认）或 300–720。");
        if (!(file.EditorRunPanelRatio == 0 || Range(file.EditorRunPanelRatio, 0, 1)))
            Add(issues, "/editorRunPanelRatio", "editorRunPanelRatio 必须是 0（默认）或 (0, 1]。");
        if (!(file.ScriptEditorFontSize == 0 || Range(file.ScriptEditorFontSize, ScriptEditorFont.Min, ScriptEditorFont.Max)))
            Add(issues, "/scriptEditorFontSize", $"scriptEditorFontSize 必须是 0 或 {ScriptEditorFont.Min}–{ScriptEditorFont.Max}。");
        if (!(file.TextWindowFontSize == 0 || Range(file.TextWindowFontSize, TextWindowFont.Min, TextWindowFont.Max)))
            Add(issues, "/textWindowFontSize", $"textWindowFontSize 必须是 0 或 {TextWindowFont.Min}–{TextWindowFont.Max}。");
        if (!(file.PinPageSize is 0 or 10 or 20 or 50))
            Add(issues, "/pinPageSize", "pinPageSize 只能是 0 / 10 / 20 / 50。");
        if (!(file.CaptureHistoryPageSize is 0 or 10 or 20 or 50))
            Add(issues, "/captureHistoryPageSize", "captureHistoryPageSize 只能是 0 / 10 / 20 / 50。");

        if (file.CaptureToolGroups != null)
        {
            for (int i = 0; i < file.CaptureToolGroups.Count; i++)
                ValidateToolGroupLine(file.CaptureToolGroups[i], "/captureToolGroups/" + i, issues);
        }
        if (file.CaptureToolHidden != null)
        {
            for (int i = 0; i < file.CaptureToolHidden.Count; i++)
            {
                string key = (file.CaptureToolHidden[i] ?? "").Trim();
                if (!Enum.GetNames<CaptureTool>().Any(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase)))
                    Add(issues, "/captureToolHidden/" + i, "未知的绘图工具键：" + file.CaptureToolHidden[i]);
            }
        }
        if (file.CaptureActionGroups != null)
        {
            for (int i = 0; i < file.CaptureActionGroups.Count; i++)
                ValidateActionGroupLine(file.CaptureActionGroups[i], "/captureActionGroups/" + i, issues);
        }
        if (file.CaptureActionHidden != null)
        {
            for (int i = 0; i < file.CaptureActionHidden.Count; i++)
            {
                string key = (file.CaptureActionHidden[i] ?? "").Trim();
                if (CaptureActionLayout.ToolOf(key) == null)
                    Add(issues, "/captureActionHidden/" + i, "未知的完成动作键：" + file.CaptureActionHidden[i]);
            }
        }
        if (file.CaptureLastTool != null && file.CaptureLastTool.Trim().Length > 0
            && CaptureToolIds.Parse(file.CaptureLastTool) == null)
            Add(issues, "/captureLastTool", "captureLastTool 不是已知工具键：" + file.CaptureLastTool);
        ValidateCaptureStyles(file.CaptureStyles, issues);
        ValidateCaptureSelection(file.CaptureSelection, issues);
        ValidateTrayMenu(file.TrayMenu, issues);
        return issues;
    }

    public static void NormalizeUi(UiStateFile file)
    {
        file.LastNavPage = string.IsNullOrWhiteSpace(file.LastNavPage) ? "actions" : file.LastNavPage.Trim();
        if (file.ScriptEditorFontSize != 0) file.ScriptEditorFontSize = ScriptEditorFont.Normalize(file.ScriptEditorFontSize);
        if (file.TextWindowFontSize != 0) file.TextWindowFontSize = TextWindowFont.Normalize(file.TextWindowFontSize);
        if (file.CaptureToolGroups != null)
            file.CaptureToolGroups = file.CaptureToolGroups.Select(line => (line ?? "").Trim()).ToList();
        if (file.CaptureToolHidden != null)
            file.CaptureToolHidden = file.CaptureToolHidden
                .Select(key => (key ?? "").Trim()).Where(key => key.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (file.CaptureActionGroups != null)
            file.CaptureActionGroups = file.CaptureActionGroups.Select(line => (line ?? "").Trim()).ToList();
        if (file.CaptureActionHidden != null)
            file.CaptureActionHidden = file.CaptureActionHidden
                .Select(key => (key ?? "").Trim()).Where(key => key.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (file.CaptureLastTool != null)
        {
            CaptureTool? parsed = CaptureToolIds.Parse(file.CaptureLastTool);
            file.CaptureLastTool = parsed is { } tool ? CaptureToolIds.Of(tool) : null;
        }
        if (file.CaptureStyles != null) file.CaptureStyles = ToolStyleSet.FromFile(file.CaptureStyles).ToFile();
        if (file.CaptureSelection != null) file.CaptureSelection = NormalizeCaptureSelection(file.CaptureSelection);
        if (file.TrayMenu != null) NormalizeTrayMenu(file.TrayMenu);
    }

    private static void ValidateStrings(List<string>? list, string path, List<ConfigIssue> issues)
    {
        if (list == null) return;
        for (int i = 0; i < list.Count; i++)
            if (string.IsNullOrWhiteSpace(list[i]))
                Add(issues, path + "/" + i, "列表项不能为空字符串。");
    }

    private static void ValidateToolGroupLine(string? line, string path, List<ConfigIssue> issues)
    {
        string text = (line ?? "").Trim();
        if (text.Length == 0) return;
        foreach (string token in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (token.Length == 0) continue;
            if (!Enum.GetNames<CaptureTool>().Any(name => string.Equals(name, token, StringComparison.OrdinalIgnoreCase)))
                Add(issues, path, "未知的绘图工具键：" + token);
        }
    }

    private static void ValidateActionGroupLine(string? line, string path, List<ConfigIssue> issues)
    {
        string text = (line ?? "").Trim();
        if (text.Length == 0) return;
        if (text == CaptureActionLayout.SeparatorKey || text.Equals("separator", StringComparison.OrdinalIgnoreCase)) return;
        foreach (string token in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (token.Length == 0) continue;
            if (CaptureActionLayout.ToolOf(token) == null)
                Add(issues, path, "未知的完成动作键：" + token);
        }
    }

    private static void ValidateCaptureStyles(CaptureStylesFile? styles, List<ConfigIssue> issues)
    {
        if (styles == null) return;
        if (styles.SharedColor != null && styles.SharedColor.Trim().Length > 0 && !TryColorRgb(styles.SharedColor, out _))
            Add(issues, "/captureStyles/sharedColor", "sharedColor 必须是 #RRGGBB。");
        if (styles.Families != null)
        {
            foreach ((string family, CaptureToolStyleDto? dto) in styles.Families)
            {
                if (!StyleFamilies.IsKnown(family))
                {
                    Add(issues, "/captureStyles/families/" + ConfigPatch_Escape(family), "未知的样式族：" + family);
                    continue;
                }
                if (dto == null) continue;
                string basePath = "/captureStyles/families/" + family;
                foreach ((string field, string? value) in new[]
                         {
                             ("color", dto.Color), ("fillColor", dto.FillColor),
                             ("arrowOutlineColor", dto.ArrowOutlineColor), ("strokeColor", dto.StrokeColor),
                         })
                {
                    if (value != null && value.Trim().Length > 0 && !TryColorRgb(value, out _))
                        Add(issues, basePath + "/" + field, field + " 必须是 #RRGGBB。");
                }
                foreach ((string field, double? value) in new[]
                         {
                             ("width", dto.Width), ("fontSize", dto.FontSize), ("block", dto.Block),
                             ("opacity", dto.Opacity), ("cornerRadius", dto.CornerRadius),
                             ("filterStrength", dto.FilterStrength), ("factor", dto.Factor),
                             ("arrowRatio", dto.ArrowRatio), ("arrowOutlineWidth", dto.ArrowOutlineWidth),
                             ("watermarkAngle", dto.WatermarkAngle), ("watermarkGap", dto.WatermarkGap),
                             ("watermarkOpacity", dto.WatermarkOpacity), ("textSize", dto.TextSize),
                             ("textStrokeWidth", dto.TextStrokeWidth), ("distanceFactor", dto.DistanceFactor),
                             ("endpointScale", dto.EndpointScale),
                         })
                {
                    if (value is { } number && !double.IsFinite(number))
                        Add(issues, basePath + "/" + field, field + " 必须是有限数。");
                }
            }
        }
        if (styles.WatermarkTemplates != null)
        {
            for (int i = 0; i < styles.WatermarkTemplates.Count; i++)
            {
                CaptureWatermarkTemplate? template = styles.WatermarkTemplates[i];
                if (template == null)
                {
                    Add(issues, "/captureStyles/watermarkTemplates/" + i, "水印模板不能为 null。");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(template.Name))
                    Add(issues, "/captureStyles/watermarkTemplates/" + i + "/name", "水印模板名不能为空。");
            }
        }
    }

    private static void ValidateCaptureSelection(CaptureSelectionFile? selection, List<ConfigIssue> issues)
    {
        if (selection == null) return;
        ValidateSelectionCore(selection, "/captureSelection", issues);
        if (selection.Previous != null) ValidateSelectionPreset(selection.Previous, "/captureSelection/previous", issues);
        if (selection.Presets != null)
        {
            for (int i = 0; i < selection.Presets.Count; i++)
                if (selection.Presets[i] != null) ValidateSelectionPreset(selection.Presets[i], "/captureSelection/presets/" + i, issues);
        }
    }

    private static void ValidateSelectionCore(CaptureSelectionFile file, string basePath, List<ConfigIssue> issues)
    {
        if (!Range(file.CornerRadius, 0, 256)) Add(issues, basePath + "/cornerRadius", "cornerRadius 必须在 0–256 之间。");
        if (!Range(file.ShadowWidth, 0, 64)) Add(issues, basePath + "/shadowWidth", "shadowWidth 必须在 0–64 之间。");
        if (!Range(file.BorderWidth, 0, 64)) Add(issues, basePath + "/borderWidth", "borderWidth 必须在 0–64 之间。");
        if (!Range(file.BackgroundOpacityPercent, 0, 100)) Add(issues, basePath + "/backgroundOpacityPercent", "backgroundOpacityPercent 必须在 0–100 之间。");
        if (!Range(file.BackgroundBlurPercent, 0, 100)) Add(issues, basePath + "/backgroundBlurPercent", "backgroundBlurPercent 必须在 0–100 之间。");
        if (!Range(file.LayoutCompactionSpacing, 0, 100)) Add(issues, basePath + "/layoutCompactionSpacing", "layoutCompactionSpacing 必须在 0–100 之间。");
        if (file.ShadowColor != null && file.ShadowColor.Trim().Length > 0 && !TryColorRgb(file.ShadowColor, out _))
            Add(issues, basePath + "/shadowColor", "shadowColor 必须是 #RRGGBB。");
        if (file.BorderColor != null && file.BorderColor.Trim().Length > 0 && !TryColorRgb(file.BorderColor, out _))
            Add(issues, basePath + "/borderColor", "borderColor 必须是 #RRGGBB。");
        if (file.BorderType != null && file.BorderType.Trim().Length > 0 && !OneOf(file.BorderType, "shadow", "border"))
            Add(issues, basePath + "/borderType", "borderType 只能是 shadow / border。");
        if (file.AspectPreset != null && file.AspectPreset.Trim().Length > 0
            && !OneOf(file.AspectPreset, SelectionAspects.All.Select(SelectionAspects.Id).ToArray()))
            Add(issues, basePath + "/aspectPreset", "aspectPreset 不是已知比例预设。");
        if (file.SmartSelection != null && file.SmartSelection.Trim().Length > 0
            && !OneOf(file.SmartSelection, "window_sub_element", "window", "disabled"))
            Add(issues, basePath + "/smartSelection", "smartSelection 只能是 window_sub_element / window / disabled。");
        if (file.RegionType != null && file.RegionType.Trim().Length > 0
            && !OneOf(file.RegionType, "rectangle", "polyline", "curve", "freehand"))
            Add(issues, basePath + "/regionType", "regionType 只能是 rectangle / polyline / curve / freehand。");
    }

    private static void ValidateSelectionPreset(CaptureSelectionPreset preset, string basePath, List<ConfigIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(preset.Name)) Add(issues, basePath + "/name", "快速集名称不能为空。");
        if (preset.Width < 2 || preset.Height < 2)
            Add(issues, basePath + "/width", "选区快速集的宽高必须至少为 2。");
        if (!Range(preset.CornerRadius, 0, 256)) Add(issues, basePath + "/cornerRadius", "cornerRadius 必须在 0–256 之间。");
        if (!Range(preset.ShadowWidth, 0, 64)) Add(issues, basePath + "/shadowWidth", "shadowWidth 必须在 0–64 之间。");
        if (!Range(preset.BorderWidth, 0, 64)) Add(issues, basePath + "/borderWidth", "borderWidth 必须在 0–64 之间。");
        if (!Range(preset.BackgroundOpacityPercent, 0, 100)) Add(issues, basePath + "/backgroundOpacityPercent", "backgroundOpacityPercent 必须在 0–100 之间。");
        if (!Range(preset.BackgroundBlurPercent, 0, 100)) Add(issues, basePath + "/backgroundBlurPercent", "backgroundBlurPercent 必须在 0–100 之间。");
        if (preset.ShadowColor != null && preset.ShadowColor.Trim().Length > 0 && !TryColorRgb(preset.ShadowColor, out _))
            Add(issues, basePath + "/shadowColor", "shadowColor 必须是 #RRGGBB。");
        if (preset.BorderColor != null && preset.BorderColor.Trim().Length > 0 && !TryColorRgb(preset.BorderColor, out _))
            Add(issues, basePath + "/borderColor", "borderColor 必须是 #RRGGBB。");
        if (preset.BorderType != null && preset.BorderType.Trim().Length > 0 && !OneOf(preset.BorderType, "shadow", "border"))
            Add(issues, basePath + "/borderType", "borderType 只能是 shadow / border。");
    }

    private static CaptureSelectionFile NormalizeCaptureSelection(CaptureSelectionFile file)
    {
        file.CornerRadius = Math.Clamp(file.CornerRadius, 0, 256);
        file.ShadowWidth = Math.Clamp(file.ShadowWidth, 0, 64);
        file.BorderWidth = Math.Clamp(file.BorderWidth, 0, 64);
        file.BackgroundOpacityPercent = Math.Clamp(file.BackgroundOpacityPercent, 0, 100);
        file.BackgroundBlurPercent = Math.Clamp(file.BackgroundBlurPercent, 0, 100);
        file.LayoutCompactionSpacing = Math.Clamp(file.LayoutCompactionSpacing, 0, 100);
        if (file.ShadowColor != null) file.ShadowColor = TryColorRgb(file.ShadowColor, out var shadow) ? ToolStyleFormat.Hex(shadow) : file.ShadowColor;
        if (file.BorderColor != null) file.BorderColor = TryColorRgb(file.BorderColor, out var border) ? ToolStyleFormat.Hex(border) : file.BorderColor;
        file.BorderType = string.Equals(file.BorderType, "border", StringComparison.OrdinalIgnoreCase) ? "border" : "shadow";
        file.AspectPreset = SelectionAspects.Id(SelectionAspects.FromId(file.AspectPreset));
        file.SmartSelection = (file.SmartSelection ?? "").Trim().ToLowerInvariant() switch
        {
            "window" => "window",
            "disabled" => "disabled",
            _ => "window_sub_element",
        };
        file.RegionType = (file.RegionType ?? "").Trim().ToLowerInvariant() switch
        {
            "polyline" => "polyline",
            "curve" => "curve",
            "freehand" => "freehand",
            _ => "rectangle",
        };
        file.Presets ??= new List<CaptureSelectionPreset>();
        if (file.Previous != null) NormalizeSelectionPreset(file.Previous);
        foreach (CaptureSelectionPreset preset in file.Presets)
            if (preset != null) NormalizeSelectionPreset(preset);
        return file;
    }

    private static void NormalizeSelectionPreset(CaptureSelectionPreset preset)
    {
        preset.Name = (preset.Name ?? "").Trim();
        preset.CornerRadius = Math.Clamp(preset.CornerRadius, 0, 256);
        preset.ShadowWidth = Math.Clamp(preset.ShadowWidth, 0, 64);
        preset.BorderWidth = Math.Clamp(preset.BorderWidth, 0, 64);
        preset.BackgroundOpacityPercent = Math.Clamp(preset.BackgroundOpacityPercent, 0, 100);
        preset.BackgroundBlurPercent = Math.Clamp(preset.BackgroundBlurPercent, 0, 100);
        if (preset.ShadowColor != null && TryColorRgb(preset.ShadowColor, out var shadow)) preset.ShadowColor = ToolStyleFormat.Hex(shadow);
        if (preset.BorderColor != null && TryColorRgb(preset.BorderColor, out var border)) preset.BorderColor = ToolStyleFormat.Hex(border);
        preset.BorderType = string.Equals(preset.BorderType, "border", StringComparison.OrdinalIgnoreCase) ? "border" : "shadow";
    }

    private static void ValidateTrayMenu(TrayMenuFile? tray, List<ConfigIssue> issues)
    {
        if (tray?.Items == null)
        {
            if (tray != null) Add(issues, "/trayMenu/items", "trayMenu.items 必须是数组。");
            return;
        }
        if (tray.Items.Count > TrayMenuCatalog.MaxItems)
            Add(issues, "/trayMenu/items", $"托盘菜单最多 {TrayMenuCatalog.MaxItems} 项。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool previousSeparator = false;
        for (int i = 0; i < tray.Items.Count; i++)
        {
            TrayMenuItemFile? item = tray.Items[i];
            string path = "/trayMenu/items/" + i;
            if (item == null)
            {
                Add(issues, path, "托盘菜单项不能为 null。");
                continue;
            }
            string kind = (item.Kind ?? "").Trim();
            string reference = (item.Ref ?? "").Trim();
            if (kind == TrayMenuKinds.Separator)
            {
                if (i == 0 || i == tray.Items.Count - 1)
                    Add(issues, path, "分隔线不能放在菜单开头或结尾。");
                if (previousSeparator) Add(issues, path, "不允许连续两条分隔线。");
                previousSeparator = true;
                continue;
            }
            previousSeparator = false;
            if (kind != TrayMenuKinds.Feature && kind != TrayMenuKinds.Action && kind != TrayMenuKinds.Command)
            {
                Add(issues, path + "/kind", "kind 只能是 feature / action / command / separator。");
                continue;
            }
            if (reference.Length == 0)
            {
                Add(issues, path + "/ref", "ref 不能为空。");
                continue;
            }
            var probe = new TrayMenuItemFile { Kind = kind, Ref = reference };
            if (!TrayMenuCatalog.IsLive(probe))
            {
                Add(issues, path + "/ref", "托盘菜单引用的功能 / 动作 / 命令不存在：" + reference);
                continue;
            }
            string key = kind + "" + reference;
            if (!seen.Add(key))
                Add(issues, path, "托盘菜单条目重复：" + reference);
        }
    }


    private static void NormalizeTrayMenu(TrayMenuFile tray)
    {
        var result = new List<TrayMenuItemFile>();
        foreach (TrayMenuItemFile item in tray.Items ?? new List<TrayMenuItemFile>())
        {
            if (item == null) continue;
            string kind = (item.Kind ?? "").Trim();
            if (kind == TrayMenuKinds.Separator)
                result.Add(new TrayMenuItemFile { Kind = kind, Ref = "" });
            else
                result.Add(new TrayMenuItemFile { Kind = kind, Ref = (item.Ref ?? "").Trim() });
        }
        tray.Items = result;
    }

    // ============ floating ============

    public static List<ConfigIssue> ValidateFloating(FloatingFile file)
    {
        var issues = new List<ConfigIssue>();
        if (file.Floating == null)
        {
            Add(issues, "/floating", "floating 必须是对象。");
            return issues;
        }
        if (file.Floating.Preferences == null)
        {
            Add(issues, "/floating/preferences", "floating.preferences 必须是对象。");
            return issues;
        }
        FloatingPreferencesDto prefs = file.Floating.Preferences;
        if (!Range(prefs.SnapDistance, 4, 48))
            Add(issues, "/floating/preferences/snapDistance", "snapDistance 必须在 4–48 之间。");
        if (!Range(prefs.DefaultSize, 28, 96))
            Add(issues, "/floating/preferences/defaultSize", "defaultSize 必须在 28–96 之间。");
        if (!Range(prefs.DefaultOpacity, 0.3, 1))
            Add(issues, "/floating/preferences/defaultOpacity", "defaultOpacity 必须在 0.3–1 之间。");
        if (!Range(prefs.MaxItems, 1, 200))
            Add(issues, "/floating/preferences/maxItems", "maxItems 必须在 1–200 之间。");
        return issues;
    }

    public static void NormalizeFloating(FloatingFile file)
    {
        file.Floating ??= new FloatingConfig();
        file.Floating.Preferences ??= new FloatingPreferencesDto();
        FloatingPreferencesDto prefs = file.Floating.Preferences;
        prefs.SnapDistance = Math.Clamp(prefs.SnapDistance, 4, 48);
        prefs.DefaultSize = Math.Clamp(prefs.DefaultSize, 28, 96);
        prefs.DefaultOpacity = Math.Clamp(prefs.DefaultOpacity, 0.3, 1);
        prefs.MaxItems = Math.Clamp(prefs.MaxItems, 1, 200);
    }

    // ============ macros ============

    public static List<ConfigIssue> ValidateMacros(MacroConfig macros)
    {
        var issues = new List<ConfigIssue>();
        ValidateMacroHotkey(macros.RecordHotkey, "/macros/recordHotkey", issues);
        ValidateMacroHotkey(macros.PlaybackStopHotkey, "/macros/playbackStopHotkey", issues);
        ValidateMacroHotkey(macros.ResidentStopHotkey, "/macros/residentStopHotkey", issues);
        if (!Range(macros.CountdownMs, 0, 10_000))
            Add(issues, "/macros/countdownMs", "countdownMs 必须在 0–10000 之间。");
        if (!Range(macros.MouseSampleMs, 0, 100))
            Add(issues, "/macros/mouseSampleMs", "mouseSampleMs 必须在 0–100 之间。");
        if (!Range(macros.MouseSamplePx, 0, 20))
            Add(issues, "/macros/mouseSamplePx", "mouseSamplePx 必须在 0–20 之间。");
        if (!Range(macros.MaxEvents, 1_000, 2_000_000))
            Add(issues, "/macros/maxEvents", "maxEvents 必须在 1000–2000000 之间。");
        if (!Range(macros.DefaultSpeed, 0.1, 5.0))
            Add(issues, "/macros/defaultSpeed", "defaultSpeed 必须在 0.1–5.0 之间。");
        if (!Range(macros.Loops, 1, 99))
            Add(issues, "/macros/loops", "loops 必须在 1–99 之间。");
        if (macros.PlaybackContent != null && !OneOf(macros.PlaybackContent, "all", "keyboard", "mouse"))
            Add(issues, "/macros/playbackContent", "playbackContent 只能是 all / keyboard / mouse。");
        return issues;
    }

    private static void ValidateMacroHotkey(string? value, string path, List<ConfigIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (!HotkeyChord.TryParse(value, out _, out string error))
            Add(issues, path, "热键无效：" + error, "chord_invalid");
    }

    public static void NormalizeMacros(MacroConfig macros)
    {
        macros.RecordHotkey = string.IsNullOrWhiteSpace(macros.RecordHotkey)
            ? MacroSettings.DefaultRecordHotkey : MacroSettings.NormalizeHotkey(macros.RecordHotkey);
        macros.PlaybackStopHotkey = string.IsNullOrWhiteSpace(macros.PlaybackStopHotkey)
            ? MacroSettings.DefaultPlaybackStopHotkey : MacroSettings.NormalizeHotkey(macros.PlaybackStopHotkey);
        macros.ResidentStopHotkey = string.IsNullOrWhiteSpace(macros.ResidentStopHotkey)
            ? MacroSettings.DefaultResidentStopHotkey : MacroSettings.NormalizeHotkey(macros.ResidentStopHotkey);
        macros.CountdownMs = Math.Clamp(macros.CountdownMs, 0, 10_000);
        macros.MouseSampleMs = Math.Clamp(macros.MouseSampleMs, 0, 100);
        macros.MouseSamplePx = Math.Clamp(macros.MouseSamplePx, 0, 20);
        macros.MaxEvents = Math.Clamp(macros.MaxEvents, 1_000, 2_000_000);
        macros.DefaultSpeed = Math.Clamp(macros.DefaultSpeed, 0.1, 5.0);
        macros.Loops = Math.Clamp(macros.Loops, 1, 99);
        macros.PlaybackContent = (macros.PlaybackContent ?? "all").Trim().ToLowerInvariant() is var content
                                 && content is "keyboard" or "mouse" ? content : "all";
    }
}
