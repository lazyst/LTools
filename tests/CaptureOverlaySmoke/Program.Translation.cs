using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 截图 Pro →「连接 · 翻译配置」页的翻译卡片：端点 / 模型 / 密钥 / 超时 / 语言 / 断行与显示项的回显与落盘，
/// 以及「原文已经是目标语言就改译第二目标语言」这条真行为。
/// </summary>
internal static partial class Program
{
    private static void TranslationSection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        var storeType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;

        string configRoot = Path.Combine(_outDir, "translation-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        string configPath = Path.Combine(configRoot, "LTools.json");
        string settingsFile = Path.Combine(configRoot, "configs", "settings.json");

        configPathSet.Invoke(null, new object[] { configPath });

        Window? settings = null;
        try
        {
            settings = new LTools.Views.ConfigHelperWindow(configPath);
            settings.Show();
            Pump(settings);
            Pump(settings);

            var initField = typeof(LTools.Views.ConfigHelperWindow).GetField("_initializing", Inst)!;
            initField.SetValue(settings, false);
            typeof(LTools.Views.ConfigHelperWindow).GetMethod("PopulateTranslation", Inst)!
                .Invoke(settings, null);

            ComboBox Combo(string name) => (ComboBox)settings.FindName(name)!;
            TextBox Input(string name) => (TextBox)settings.FindName(name)!;
            TextBlock Text(string name) => (TextBlock)settings.FindName(name)!;
            CheckBox Box(string name) => (CheckBox)settings.FindName(name)!;
            var commit = typeof(LTools.Views.ConfigHelperWindow).GetMethod("CommitTranslation", Inst)!;

            var provider = Combo("TranslationProviderCombo");
            var providerHint = Text("TranslationProviderHint");
            var endpoint = Input("TranslationEndpointBox");
            var model = Input("TranslationModelBox");
            var key = Input("TranslationKeyBox");
            var keyShow = Box("TranslationKeyShowBox");
            var timeout = Input("TranslationTimeoutBox");
            var source = Combo("TranslationSourceCombo");
            var target = Combo("TranslationTargetCombo");
            var secondary = Combo("TranslationSecondaryCombo");
            var threshold = Input("TranslationThresholdBox");
            var concurrency = Input("TranslationConcurrencyBox");
            var layout = Combo("TranslationLayoutCombo");
            var original = Box("TranslationOriginalImageBox");
            var copy = Box("TranslationCopyAsImageBox");

            // ============ ① 回显（默认值照上游 configurationschema）============
            Check(source.Items.Count == 10, $"源语言 = 自动判断 + 9 门（实际 {source.Items.Count}）");
            Check(target.Items.Count == 9, $"目标语言 9 门（实际 {target.Items.Count}）");
            Check(secondary.Items.Count == 10, $"第二目标语言 = 不用 + 9 门（实际 {secondary.Items.Count}）");
            Check(layout.Items.Count == 2, $"断行处理两项（实际 {layout.Items.Count}）");
            Check(Equals(TagOf(source), "auto"), "源语言默认自动判断");
            Check(Equals(TagOf(target), "zh-CN"), "目标语言默认简体中文");
            Check(Equals(TagOf(secondary), ""), "第二目标语言默认不用");
            Check(threshold.Text == "60", "检测门槛默认 60");
            Check(timeout.Text == "30", "超时默认 30 秒");
            Check(concurrency.Text == "4", "并发上限默认 4");
            Check(endpoint.Text == "" && model.Text == "", "没配过时端点与模型是空的");
            Check(provider.Items.Count == 2, $"翻译服务两项（实际 {provider.Items.Count}）");
            Check(Equals(TagOf(provider), "openai"), "翻译服务默认 OpenAI 兼容端点");
            Check(endpoint.IsEnabled && model.IsEnabled && key.IsEnabled && keyShow.IsEnabled,
                "OpenAI 时端点 / 模型 / 密钥可编辑");
            Check(Text("TranslationSummaryText").Text.Contains("还没配"), "没配服务时摘要提示去配置");
            Check(!File.Exists(settingsFile), "只回显不写盘");

            // ============ ①b 免费服务：无需端点 / 模型即可保存；禁用字段但保留值 ============
            SelectTag(provider, "microsoft-free");
            Pump(settings);
            Check(TranslationField(settingsFile, "Provider") == "microsoft-free",
                "切到微软免费立刻落盘 Provider");
            Check(Text("TranslationErrorText").Visibility != Visibility.Visible,
                "免费服务空端点 / 模型保存不报错");
            Check(!endpoint.IsEnabled && !model.IsEnabled && !key.IsEnabled && !keyShow.IsEnabled,
                "免费服务禁用端点 / 模型 / 密钥");
            Check(providerHint.Text.Contains("Microsoft") && providerHint.Text.Contains("限流") &&
                  providerHint.Text.Contains("失效"), "免费服务下方常驻隐私 / 限流提示");
            Check(Text("TranslationSummaryText").Text.Contains("微软翻译（免费）"), "摘要显示微软免费服务");
            Check(!Text("TranslationSummaryText").Text.Contains("还没配"), "免费服务不算未配置");

            SelectTag(provider, "openai");
            Pump(settings);
            Check(TranslationField(settingsFile, "Provider") == "openai", "切回 OpenAI 落盘 Provider");
            Check(endpoint.IsEnabled && model.IsEnabled && key.IsEnabled && keyShow.IsEnabled,
                "切回 OpenAI 恢复可编辑");
            Check(Text("TranslationSummaryText").Text.Contains("还没配"), "切回未配置 OpenAI 摘要提示去配置");

            // ============ ② 端点 / 模型 / 密钥 / 超时：提交即落盘到 Translation 段 ============
            endpoint.Text = "http://127.0.0.1:1/v1/";
            model.Text = "smoke-model";
            keyShow.IsChecked = true;
            key.Text = "sk-smoke-key";
            timeout.Text = "45";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "Endpoint") == "http://127.0.0.1:1/v1",
                "端点去尾斜杠后落盘：" + TranslationField(settingsFile, "Endpoint"));
            Check(TranslationField(settingsFile, "Model") == "smoke-model", "模型落盘");
            Check(TranslationField(settingsFile, "ApiKey") == "sk-smoke-key", "密钥落盘");
            Check(TranslationField(settingsFile, "TimeoutMs") == "45000", "超时按毫秒落盘");

            concurrency.Text = "6";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "Concurrency") == "6", "并发上限 6 落盘");
            concurrency.Text = "99";
            commit.Invoke(settings, null);
            Check(Text("TranslationErrorText").Visibility == Visibility.Visible, "并发上限越界显示原因");
            Check(TranslationField(settingsFile, "Concurrency") == "6", "并发上限越界不写盘");
            concurrency.Text = "6";

            keyShow.IsChecked = false;
            Check(key.Text != "sk-smoke-key" && key.IsReadOnly, "不勾「显示」时密钥遮起来且只读");

            // 填错端点：报原因，不写盘（好配置不被半截值盖掉）。
            endpoint.Text = "not-a-url";
            commit.Invoke(settings, null);
            Check(Text("TranslationErrorText").Visibility == Visibility.Visible, "填错端点时显示原因");
            Check(TranslationField(settingsFile, "Endpoint") == "http://127.0.0.1:1/v1", "填错端点不写盘");
            endpoint.Text = "http://127.0.0.1:1/v1";

            timeout.Text = "aaa";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "TimeoutMs") == "45000", "超时填错不写盘");
            timeout.Text = "45";

            // ============ ②b 切到微软免费：保留 OpenAI 字段值；免费并发上限 8 ============
            SelectTag(provider, "microsoft-free");
            Pump(settings);
            Check(TranslationField(settingsFile, "Provider") == "microsoft-free", "已配置后切免费落盘 Provider");
            Check(TranslationField(settingsFile, "Endpoint") == "http://127.0.0.1:1/v1", "切免费保留端点");
            Check(TranslationField(settingsFile, "Model") == "smoke-model", "切免费保留模型");
            Check(TranslationField(settingsFile, "ApiKey") == "sk-smoke-key", "切免费保留密钥");
            Check(!endpoint.IsEnabled && !model.IsEnabled && !key.IsEnabled, "切免费禁用端点 / 模型 / 密钥");
            Check(Text("TranslationSummaryText").Text.Contains("内置端点") &&
                  Text("TranslationSummaryText").Text.Contains("无需密钥"),
                "免费摘要写明内置端点 / 无需密钥");
            concurrency.Text = "9";
            commit.Invoke(settings, null);
            Check(Text("TranslationErrorText").Visibility == Visibility.Visible, "免费并发超过 8 显示原因");
            Check(Text("TranslationErrorText").Text.Contains("1–8"), "免费并发越界提示上限 8");
            Check(TranslationField(settingsFile, "Concurrency") == "6", "免费并发越界不写盘");
            concurrency.Text = "8";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "Concurrency") == "8", "免费并发 8 可保存");
            SelectTag(provider, "openai");
            Pump(settings);
            Check(TranslationField(settingsFile, "Provider") == "openai", "切回 OpenAI 落盘");
            Check(endpoint.IsEnabled && endpoint.Text == "http://127.0.0.1:1/v1" &&
                  model.Text == "smoke-model", "切回 OpenAI 恢复保留的端点 / 模型");
            Check(Text("TranslationSummaryText").Text.Contains("smoke-model"), "切回 OpenAI 摘要显示当前服务");
            concurrency.Text = "6";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "Concurrency") == "6", "并发恢复 6");

            // ============ ③ 语言 / 门槛 / 断行 / 显示项 ============
            SelectTag(target, "en");
            Pump(settings);
            Check(TranslationField(settingsFile, "Target") == "en", "目标语言改成 English 立刻落盘");

            SelectTag(secondary, "ja");
            Pump(settings);
            Check(TranslationField(settingsFile, "SecondaryTarget") == "ja", "第二目标语言落盘");

            SelectTag(source, "auto");
            SelectTag(secondary, "");
            Pump(settings);
            Check(TranslationField(settingsFile, "SecondaryTarget") == "", "第二目标选「不用」→ 落空");

            threshold.Text = "45";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "DetectionThreshold") == "45", "门槛 45 落盘");

            threshold.Text = "5";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "DetectionThreshold") == "30", "低于 30 夹到 30");
            Check(threshold.Text == "30", "夹取后写回控件");

            threshold.Text = "abc";
            commit.Invoke(settings, null);
            Check(TranslationField(settingsFile, "DetectionThreshold") == "30", "填错门槛不写盘");
            threshold.Text = "60";

            SelectTag(layout, "original");
            original.IsChecked = true;
            copy.IsChecked = true;
            Pump(settings);
            Check(TranslationField(settingsFile, "LayoutProcessing") == "original", "断行处理落盘");
            Check(TranslationField(settingsFile, "OriginalImage") == "true", "译文画进原图落盘");
            Check(TranslationField(settingsFile, "CopyAsImage") == "true", "复制成图片落盘");

            // ============ ④ 真行为：原文已经是目标语言就改译第二目标语言 ============
            SelectTag(target, "zh-CN");
            SelectTag(secondary, "en");
            threshold.Text = "60";
            commit.Invoke(settings, null);
            Pump(settings);

            var resolve = storeType.GetMethod("ResolveTarget", BindingFlags.Static | BindingFlags.Public
                | BindingFlags.NonPublic)!;
            Check((string)resolve.Invoke(null, new object?[] { "zh-CN", "这是一段中文" })! == "en",
                "中文稿 + 目标中文 → 改译英文");
            Check((string)resolve.Invoke(null, new object?[] { "zh-CN", "Hello world" })! == "zh-CN",
                "英文稿 + 目标中文 → 照旧译中文");

            // ============ ⑤ 关掉重开：值还在（读的是真磁盘配置）============
            settings.Close();
            var reopened = new LTools.Views.ConfigHelperWindow(configPath);
            settings = reopened;
            reopened.Show();
            Pump(reopened);
            Pump(reopened);
            initField.SetValue(reopened, false);
            typeof(LTools.Views.ConfigHelperWindow).GetMethod("PopulateTranslation", Inst)!
                .Invoke(reopened, null);
            reopened.NavigateTo("link-translation");
            Pump(reopened);
            Pump(reopened);

            Check(Input("TranslationEndpointBox").Text == "http://127.0.0.1:1/v1",
                "重开设置：端点还在（" + Input("TranslationEndpointBox").Text + "）");
            Check(Equals(TagOf(Combo("TranslationProviderCombo")), "openai"),
                "重开设置：翻译服务还是 OpenAI");
            Check(Input("TranslationModelBox").Text == "smoke-model", "重开设置：模型还在");
            Check(Input("TranslationTimeoutBox").Text == "45", "重开设置：超时还在");
            Check(Input("TranslationConcurrencyBox").Text == "6", "重开设置：并发上限还在");
            Check(Input("TranslationKeyBox").IsReadOnly &&
                  Input("TranslationKeyBox").Text != "sk-smoke-key",
                "重开设置：密钥默认遮起来（只读 + 打码）");
            Check(Text("TranslationSummaryText").Text.Contains("smoke-model"), "重开设置：摘要显示当前服务");
            Check(Equals(TagOf(Combo("TranslationLayoutCombo")), "original"), "重开设置：断行处理还在");
            Check(Box("TranslationOriginalImageBox").IsChecked == true, "重开设置：译文画进原图还在");
            Check(Box("TranslationCopyAsImageBox").IsChecked == true, "重开设置：复制成图片还在");

            // ============ ⑥ 测试连接（本地假 OpenAI 端点）：显示「连接成功（N ms）：译文」============
            using (var testServer = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       string content = "[\"你好，世界！\"]";
                       await FakeStreamingServer.WriteJsonAsync(stream, 200,
                           "{\"choices\":[{\"message\":{\"content\":" +
                           JsonSerializer.Serialize(content) + "}}]}", token);
                   }))
            {
                TextBox currentEndpoint = Input("TranslationEndpointBox");
                currentEndpoint.Text = testServer.Url;
                commit.Invoke(reopened, null);
                var testBtn = (Button)reopened.FindName("TranslationTestButton")!;
                testBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var testWait = System.Diagnostics.Stopwatch.StartNew();
                while (testWait.ElapsedMilliseconds < 3000 &&
                       !Text("TranslationTestText").Text.StartsWith("连接成功（", StringComparison.Ordinal))
                {
                    Pump(reopened);
                    Thread.Sleep(10);
                }

                string testText = Text("TranslationTestText").Text;
                Check(testText.StartsWith("连接成功（", StringComparison.Ordinal),
                    "测试连接成功提示带耗时：" + testText);
                Check(testText.Contains(" ms）："), "测试连接显示毫秒耗时：" + testText);
                Check(testText.Contains("你好，世界！"), "测试连接显示译文：" + testText);
                Check(testServer.Requests == 1, "测试连接只发一次请求");
                currentEndpoint.Text = "http://127.0.0.1:1/v1";
                commit.Invoke(reopened, null);
            }

            // 截图：设置 → 连接 → 翻译配置（真窗口、真 XAML、真配置）。
            // 把窗口临时拉高，好让整张翻译卡片一次进画面（Render 只画客户区里看得到的部分）。
            var endpointBox = Input("TranslationEndpointBox");
            Border? card = null;
            for (DependencyObject? node = endpointBox; node != null;
                 node = VisualTreeHelper.GetParent(node))
            {
                if (node is Border { Parent: StackPanel } border) { card = border; break; }
            }

            Check(card != null, "翻译卡片是 StackPanel 里的一张 CardBox");
            reopened.Height = 1320;
            reopened.Width = 1000;
            reopened.UpdateLayout();
            card?.BringIntoView();
            Pump(reopened);
            Pump(reopened);

            Save(Render(reopened), Path.Combine(_outDir, "settings-translation.png"));
            if (card != null)
                Save(CropElement(reopened, card), Path.Combine(_outDir, "settings-translation-card.png"));

            // 免费服务状态截图（真窗口、真 XAML）：隐私提示 / 禁用字段 / 摘要
            SelectTag(Combo("TranslationProviderCombo"), "microsoft-free");
            Pump(reopened);
            Check(Text("TranslationSummaryText").Text.Contains("微软翻译（免费）"), "重开切免费摘要更新");
            Check(!Input("TranslationEndpointBox").IsEnabled, "重开切免费禁用端点");
            if (card != null)
                Save(CropElement(reopened, card), Path.Combine(_outDir, "settings-translation-free-card.png"));
            SelectTag(Combo("TranslationProviderCombo"), "openai");
            Pump(reopened);
        }
        finally
        {
            settings?.Close();
            configPathSet.Invoke(null, new object[] { oldConfigPath });
        }
    }

    /// <summary>读 settings.json 里 Translation 段的某个字段（缺文件 / 缺字段 = 空串）。</summary>
    private static string TranslationField(string settingsFile, string name)
    {
        if (!File.Exists(settingsFile)) return "";
        using var doc = JsonDocument.Parse(File.ReadAllText(settingsFile));
        if (!doc.RootElement.TryGetProperty("Translation", out var translation)) return "";
        if (!translation.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "",
            _ => value.GetRawText(),
        };
    }
}
