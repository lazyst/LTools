using System;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Features.CapturePro;

namespace LTools.Views;

/// <summary>
/// 设置「连接 → 翻译配置」页的在线翻译卡片（照 Snow Shot 的 <c>screenshot_translation/*</c>）：
/// 服务端点 / 模型 / 密钥 / 超时、源与目标语言、第二目标语言、检测门槛、断行处理与两个显示项。
/// </summary>
/// <remarks>
/// <para>
/// 端点类配置**只有这一处入口**：识别结果窗的翻译条只留一句「在设置里配置」+ 跳转按钮。
/// 读写全在 <see cref="TranslationStore"/>（<c>configs/settings.json</c> 的 <c>Translation</c> 段），
/// 与识别结果窗、<c>text.translate</c> 动作单元共用同一份值。
/// </para>
/// <para>
/// 文本框失焦 / 回车落盘，下拉与勾选当场落盘——与设置页其它卡片一致，没有「保存」按钮。
/// 填错时把原因写在卡片底部，并且**不写盘**（不让一个半截值悄悄覆盖掉好配置）。
/// </para>
/// </remarks>
public partial class ConfigHelperWindow
{
    private bool _translationLoading;    // 回填期间抑制写盘
    private bool _translationKeyShown;   // 密钥是否显示明文
    private string _translationKey = ""; // 真值（遮起来时控件里放的是掩码）
    private bool _translationTesting;

    /// <summary>把翻译设置刷到控件（调用方负责 <c>_initializing</c>）。</summary>
    private void PopulateTranslation()
    {
        _translationLoading = true;
        try
        {
            if (TranslationSourceCombo.Items.Count == 0) BuildTranslationChoices();

            TranslationConfig config = TranslationStore.Config;
            TranslationEndpointBox.Text = config.Endpoint;
            TranslationModelBox.Text = config.Model;
            _translationKey = config.ApiKey;
            _translationKeyShown = false;
            TranslationKeyShowBox.IsChecked = false;
            RefreshTranslationKeyBox();
            TranslationTimeoutBox.Text = Math.Max(1, config.TimeoutMs / 1000)
                .ToString(CultureInfo.InvariantCulture);
            TranslationConcurrencyBox.Text = config.Concurrency.ToString(CultureInfo.InvariantCulture);

            SelectTag(TranslationSourceCombo, TranslationLanguages.NormalizeSource(config.Source));
            SelectTag(TranslationTargetCombo, TranslationLanguages.Normalize(config.Target));
            SelectTag(TranslationSecondaryCombo, TranslationStore.SecondaryTarget);
            SelectTag(TranslationLayoutCombo, TranslationStore.Layout);
            TranslationLayoutHint.Text = TranslationLayout.Describe(TranslationStore.Layout);

            TranslationOriginalImageBox.IsChecked = TranslationStore.OriginalImage;
            TranslationCopyAsImageBox.IsChecked = TranslationStore.CopyAsImage;
            TranslationThresholdBox.Text = TranslationStore.DetectionThreshold
                .ToString(CultureInfo.InvariantCulture);

            TranslationTestText.Text = "";
            ShowTranslationError("");
            UpdateTranslationSummary(config);
        }
        finally { _translationLoading = false; }
    }

    /// <summary>语言 / 断行下拉的选项：叫法与键只有 <see cref="TranslationLanguages"/> 与 <see cref="TranslationLayout"/> 一份。</summary>
    private void BuildTranslationChoices()
    {
        TranslationSourceCombo.Items.Add(new ComboBoxItem
        {
            Content = "自动判断",
            Tag = TranslationLanguages.Auto,
        });
        foreach (TranslationLanguage language in TranslationLanguages.All)
            TranslationSourceCombo.Items.Add(new ComboBoxItem
            {
                Content = language.Label,
                Tag = language.Key,
            });

        foreach (TranslationLanguage language in TranslationLanguages.All)
            TranslationTargetCombo.Items.Add(new ComboBoxItem
            {
                Content = language.Label,
                Tag = language.Key,
            });

        // 第一项 = 不用（照上游：空值就是不换目标语言）
        TranslationSecondaryCombo.Items.Add(new ComboBoxItem { Content = "不用", Tag = "" });
        foreach (TranslationLanguage language in TranslationLanguages.All)
            TranslationSecondaryCombo.Items.Add(new ComboBoxItem
            {
                Content = language.Label,
                Tag = language.Key,
            });

        foreach (string key in TranslationLayout.Keys)
            TranslationLayoutCombo.Items.Add(new ComboBoxItem
            {
                Content = TranslationLayout.LabelOf(key),
                Tag = key,
            });
    }

    /// <summary>摘要一行：配好就给服务与语言链路，没配就说清楚这一份配置给谁用。</summary>
    private void UpdateTranslationSummary(TranslationConfig config)
    {
        if (!config.IsReady)
        {
            TranslationSummaryText.Text =
                "还没配翻译服务：填上「服务端点」与「模型」。识别结果窗的翻译与动作步骤 text.translate 都用这一份。";
            return;
        }

        string source = config.Source == TranslationLanguages.Auto
            ? "自动判断原文语言"
            : TranslationLanguages.LabelOf(config.Source);
        string target = TranslationLanguages.LabelOf(config.Target);
        string secondary = TranslationStore.SecondaryTarget;
        string secondText = secondary.Length == 0 ? "不换" : TranslationLanguages.LabelOf(secondary);

        TranslationSummaryText.Text = string.Format(CultureInfo.CurrentCulture,
            "服务：{0} · {1}；{2} → {3}（原文已是{3}时译成 {4}）。",
            config.Model, config.Endpoint, source, target, secondText);
    }

    // ============ 密钥显隐 ============

    private void TranslationKeyShow_Changed(object sender, RoutedEventArgs e)
    {
        if (_translationLoading) return;
        _translationKeyShown = TranslationKeyShowBox.IsChecked == true;
        RefreshTranslationKeyBox();
    }

    /// <summary>显示 = 可编辑的明文；遮起来 = 只读掩码（改密钥要先勾「显示」）。</summary>
    private void RefreshTranslationKeyBox()
    {
        TranslationKeyBox.IsReadOnly = !_translationKeyShown;
        TranslationKeyBox.Text = _translationKeyShown ? _translationKey : TokenUtil.Mask(_translationKey);
    }

    // ============ 落盘 ============

    private void TranslationTextBox_LostFocus(object sender, RoutedEventArgs e) => CommitTranslation();

    private void TranslationTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitTranslation();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    /// <summary>下拉 / 勾选：当场落盘（与同页其它卡片一致）。</summary>
    private void TranslationDisplay_Changed(object sender, RoutedEventArgs e)
    {
        if (!_translationLoading) TranslationLayoutHint.Text = TranslationLayout.Describe(TagOf(TranslationLayoutCombo));
        CommitTranslation();
    }

    private void TranslationLanguage_Changed(object sender, SelectionChangedEventArgs e) => CommitTranslation();

    /// <summary>
    /// 把控件里的值读成配置：端点非空就得是合法网址，超时 1–120 秒，门槛 30–100。
    /// 出错返回空配置，调用方据此不写盘。
    /// </summary>
    private TranslationConfig ReadTranslationConfig(out string error)
    {
        error = "";
        string endpoint = TranslationEndpointBox.Text.Trim().TrimEnd('/');
        string model = TranslationModelBox.Text.Trim();
        string key = _translationKeyShown ? TranslationKeyBox.Text.Trim() : _translationKey;
        _translationKey = key;

        if (endpoint.Length > 0 && !TranslationClient.ValidateEndpoint(endpoint, out error))
            return TranslationConfig.Empty;

        if (endpoint.Length > 0 && model.Length == 0)
        {
            error = "请填模型名（例如 gpt-4o-mini）";
            return TranslationConfig.Empty;
        }

        int seconds = 30;
        string timeoutText = TranslationTimeoutBox.Text.Trim();
        if (timeoutText.Length > 0 &&
            (!int.TryParse(timeoutText, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out seconds) || seconds is < 1 or > 120))
        {
            error = "超时请填 1–120 秒";
            return TranslationConfig.Empty;
        }

        int concurrency = TranslationConfig.DefaultConcurrency;
        string concurrencyText = TranslationConcurrencyBox.Text.Trim();
        if (concurrencyText.Length > 0 &&
            (!int.TryParse(concurrencyText, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out concurrency) ||
             concurrency is < TranslationConfig.MinConcurrency or > TranslationConfig.MaxConcurrency))
        {
            error = $"并发上限请填 {TranslationConfig.MinConcurrency}–{TranslationConfig.MaxConcurrency} 的整数（默认 {TranslationConfig.DefaultConcurrency}）";
            return TranslationConfig.Empty;
        }

        return TranslationConfig.Normalize(endpoint, model, key, TagOf(TranslationTargetCombo),
            TagOf(TranslationSourceCombo), seconds * 1000, concurrency);
    }

    /// <summary>检测门槛（30–100，默认 60）；填错给一句人话。</summary>
    private int ReadTranslationThreshold(out string error)
    {
        error = "";
        string text = TranslationThresholdBox.Text.Trim();
        if (text.Length == 0) return TranslationLanguages.DefaultThreshold;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent))
        {
            error = "检测门槛请填 30–100 的数字（默认 60）";
            return TranslationLanguages.DefaultThreshold;
        }

        return TranslationLanguages.NormalizeThreshold(percent);
    }

    /// <summary>一次写全：端点 / 模型 / 密钥 / 超时 + 语言 + 断行 + 两个显示项。</summary>
    private void CommitTranslation()
    {
        if (_initializing || _translationLoading) return;

        TranslationConfig config = ReadTranslationConfig(out string error);
        if (error.Length > 0)
        {
            ShowTranslationError(error);
            return;
        }

        int threshold = ReadTranslationThreshold(out string thresholdError);
        if (thresholdError.Length > 0)
        {
            ShowTranslationError(thresholdError);
            return;
        }

        ShowTranslationError("");
        TranslationStore.Save(config,
            TranslationOriginalImageBox.IsChecked == true,
            TranslationCopyAsImageBox.IsChecked == true,
            TagOf(TranslationLayoutCombo),
            TagOf(TranslationSecondaryCombo),
            threshold);

        TranslationThresholdBox.Text = threshold.ToString(CultureInfo.InvariantCulture);
        TranslationConcurrencyBox.Text = config.Concurrency.ToString(CultureInfo.InvariantCulture);
        UpdateTranslationSummary(config);
    }

    /// <summary>卡片底部的错误行：有字就显示，没字就收起（不留一条空行把卡片撑高）。</summary>
    private void ShowTranslationError(string message)
    {
        TranslationErrorText.Text = message;
        TranslationErrorText.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ============ 测试连接 ============

    /// <summary>真发一条 <c>["Hello, world!"]</c> 出去：成功把译文显示在按钮右边，失败显示原因。</summary>
    private async void TranslationTest_Click(object sender, RoutedEventArgs e)
    {
        if (_translationTesting) return;

        TranslationConfig config = ReadTranslationConfig(out string error);
        if (error.Length > 0)
        {
            ShowTranslationError(error);
            return;
        }

        if (!config.IsReady)
        {
            ShowTranslationError("先填端点与模型，再测试连接");
            return;
        }

        ShowTranslationError("");
        TranslationTestText.Foreground = (Brush)FindResource("SecondaryTextBrush");
        TranslationTestText.Text = "正在测试 " + TranslationClient.ChatUrl(config.Endpoint) + " …";
        TranslationTestButton.IsEnabled = false;
        _translationTesting = true;

        try
        {
            TranslationResult result = await TranslationClient.TranslateAsync(config,
                new[] { "Hello, world!" }, TranslationLanguages.Detect("Hello, world!"),
                CancellationToken.None).ConfigureAwait(true);

            if (result.Ok)
            {
                TranslationTestText.Foreground = (Brush)FindResource("SuccessBrush");
                TranslationTestText.Text = "连接成功：" + (result.Lines.Count > 0 ? result.Lines[0] : "（空）");
            }
            else
            {
                TranslationTestText.Foreground = (Brush)FindResource("DangerBrush");
                TranslationTestText.Text = result.Error;
            }
        }
        finally
        {
            TranslationTestButton.IsEnabled = true;
            _translationTesting = false;
        }
    }
}
