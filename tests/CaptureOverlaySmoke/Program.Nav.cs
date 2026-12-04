using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 设置页「截图 Pro」一级导航 + 二级分类（2026-11-20）：左栏结构、八个子页、
/// 点父项落到默认子页、记住上次子页、展开状态与当前页落盘、
/// 以及「这些设置真的搬出了通用页」（控件最近的 ScrollViewer 就是它自己的子页）。
/// </summary>
internal static partial class Program
{
    private static void NavSection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        string configRoot = Path.Combine(_outDir, "nav-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        string configPath = Path.Combine(configRoot, "LTools.json");

        configPathSet.Invoke(null, new object[] { configPath });

        Window? settings = null;
        try
        {
            settings = new LTools.Views.ConfigHelperWindow(configPath);
            settings.Show();
            Pump(settings);
            Pump(settings);

            var applyNav = typeof(LTools.Views.ConfigHelperWindow).GetMethod("ApplyNavPage", Inst)!;
            void Nav(string tag) { applyNav.Invoke(settings, new object[] { tag }); Pump(settings); }

            T Named<T>(string name) where T : class =>
                (T)(settings.FindName(name) ?? throw new InvalidOperationException("找不到 " + name));
            FrameworkElement Page(string name) => Named<FrameworkElement>(name);

            // ============ ① 左栏结构 ============
            var navList = Named<StackPanel>("NavList");
            var parents = navList.Children.OfType<RadioButton>().ToList();
            var navCapture = Named<RadioButton>("NavCapture");
            Check(Equals(navCapture.Tag, "capture"), "左栏有「截图 Pro」父项");
            Check(parents.Contains(navCapture), "「截图 Pro」是一级项");
            Check(!parents.Any(rb => Equals(rb.Tag, "output")), "「截图输出」不再是一级项（已并进截图 Pro）");
            Check(Named<TextBlock>("NavCaptureChevron").Text.Length > 0, "父项带展开箭头");

            var sub = Named<StackPanel>("CaptureSubNav");
            var items = sub.Children.OfType<RadioButton>().ToList();
            Check(items.Count == 8, $"二级分类 8 项（实际 {items.Count}）");
            Check(string.Join(",", items.Select(i => i.Tag)) ==
                  "capture-general,capture-behavior,capture-drawing,capture-overlay,"
                  + "capture-pin,capture-record,capture-history,capture-output",
                "二级项顺序与 tag：" + string.Join(",", items.Select(i => i.Tag)));
            Check(string.Join(",", items.Select(i => i.Content?.ToString())) ==
                  "常规,截图行为,绘制行为,界面与参考线,贴图窗口,录屏,采集历史,截图输出",
                "二级项中文名：" + string.Join(",", items.Select(i => i.Content)));
            Check(items.All(i => i.GroupName == "subnav-capture"), "二级项同一 GroupName（互斥）");

            // 「文字识别」已升为一级页：不在「截图 Pro」的子项里，自己是一级项
            var navOcr = Named<RadioButton>("NavOcr");
            Check(Equals(navOcr.Tag, "ocr") && parents.Contains(navOcr), "「文字识别」是一级导航项");
            Check(items.All(i => Equals(i.Tag, "capture-ocr") == false), "「截图 Pro」下不再有文字识别子项");

            // ============ ② 八个子页 + 文字识别页都在 ============
            var pages = new (string Page, string Viewer, string Anchor)[]
            {
                ("general", "Page_CaptureGeneral", "ScreenshotDelayCombo"),
                ("behavior", "Page_CaptureBehavior", "CaptureCursorBox"),
                ("drawing", "Page_CaptureDrawing", "CaptureAutoSelectBox"),
                ("overlay", "Page_CaptureOverlay", "CaptureToolbarSizeCombo"),
                ("pin", "Page_CapturePin", "PinShowBorderBox"),
                ("record", "Page_CaptureRecord", "RecordClarityCombo"),
                ("history", "Page_CaptureHistory", "CaptureHistoryDaysBox"),
                ("output", "Page_Output", "ExportDirBox"),
            };

            foreach (var (_, viewer, _) in pages)
                Check(settings.FindName(viewer) is ScrollViewer, $"{viewer} 存在");
            Check(settings.FindName("Page_CaptureOcr") is ScrollViewer, "Page_CaptureOcr 存在（一级页）");

            // 设置真的搬出来了：控件最近的 ScrollViewer 就是它自己的子页（不在「通用」里）
            string? OwnerPage(object control)
            {
                DependencyObject? node = (DependencyObject)control;
                string? viewer = null;
                while (node != null)
                {
                    // 页容器多数是 ScrollViewer，但「通用」页外面还包了一层 Grid（顶部有页内锚点条），
                    // 所以先认「名字是 Page_* 的祖先」，认不到再退回最近的 ScrollViewer。
                    if (node is FrameworkElement named && named.Name.StartsWith("Page_", StringComparison.Ordinal))
                        return named.Name;
                    if (node is ScrollViewer scroller) viewer ??= scroller.Name;
                    DependencyObject? next = System.Windows.LogicalTreeHelper.GetParent(node);
                    next ??= System.Windows.Media.VisualTreeHelper.GetParent(node);
                    node = next;
                }
                return viewer;
            }

            foreach (var (_, viewer, anchor) in pages)
            {
                object? control = settings.FindName(anchor);
                Check(control != null, $"{anchor} 存在");
                if (control == null) continue;
                Check(OwnerPage(control) == viewer,
                    $"{anchor} 在 {viewer} 里（实际 {OwnerPage(control)}）");
            }

            object? ocrAnchor = settings.FindName("OcrModelCombo");
            Check(ocrAnchor != null, "OcrModelCombo 存在");
            if (ocrAnchor != null)
                Check(OwnerPage(ocrAnchor) == "Page_CaptureOcr",
                    $"OcrModelCombo 在 Page_CaptureOcr 里（实际 {OwnerPage(ocrAnchor)}）");

            Check(OwnerPage(Named<CheckBox>("CapsLockModifierBox")) == "Page_General",
                "「通用」只剩工具开关 / 开机自启 / 运行提示 / 托盘");

            // ============ ①c 通用页的页内锚点条（只定位、不切页） ============
            Nav("general");
            var generalNav = Named<WrapPanel>("GeneralNavHost");
            var generalScroll = Named<ScrollViewer>("GeneralScroll");
            var chips = generalNav.Children.OfType<Button>().ToList();
            Check(string.Join(",", chips.Select(c => c.Content?.ToString()))
                  == "工具开关,开机自启,运行提示,动作运行时,托盘图标,脚本",
                "锚点条按小节顺序列出：" + string.Join(",", chips.Select(c => c.Content)));
            Check(chips.Count > 0 && Equals(chips[0].Tag, "Active"), "刚进页时高亮第一段");
            Check(generalScroll.VerticalOffset == 0, "刚进页时在顶部");

            // 点最后一枚：把「脚本」滚到顶上，而且末尾留白得让它真能滚到顶
            Button lastChip = chips[^1];
            lastChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(settings);
            Check(generalScroll.VerticalOffset > 0,
                $"点最后一个锚点会滚下去（实际 {generalScroll.VerticalOffset:F0}）");
            Check(Equals(lastChip.Tag, "Active"), "点过的那一段高亮");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-general-nav.png"));
            Check(generalScroll.VerticalOffset >= generalScroll.ScrollableHeight - 1,
                $"末尾留白让最后一段也能滚到顶（偏移 {generalScroll.VerticalOffset:F0} / 可滚 {generalScroll.ScrollableHeight:F0}）");

            // 滚回顶部：高亮跟着回到第一段（用户自己拉滚动条也一样）
            generalScroll.ScrollToTop();
            Pump(settings);
            Check(Equals(chips[0].Tag, "Active"), "滚回顶部后高亮回到第一段");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-general.png"));

            // ============ ③ 点父项 → 默认子页「常规」 ============
            Nav("capture");
            Check(Page("Page_CaptureGeneral").Visibility == Visibility.Visible, "点父项先落到「常规」");
            Check(Page("Page_General").Visibility == Visibility.Collapsed, "「通用」页让位");
            Check(items[0].IsChecked == true, "「常规」子项高亮");
            Check(navCapture.IsChecked == true, "父项高亮");
            Check(Named<Border>("CaptureSubNavHost").Visibility == Visibility.Visible,
                "进分组后二级下拉展开");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-capture-general.png"));

            // ============ ④ 逐个切子页：只有它可见 ============
            foreach (var (page, viewer, _) in pages)
            {
                Nav("capture-" + page);

                Check(Page(viewer).Visibility == Visibility.Visible, $"{page}：{viewer} 可见");
                foreach (var (otherPage, otherViewer, _) in pages)
                {
                    if (otherPage == page) continue;
                    Check(Page(otherViewer).Visibility == Visibility.Collapsed,
                        $"{page}：{otherViewer} 收起");
                }

                var want = items.First(i => Equals(i.Tag, "capture-" + page));
                Check(want.IsChecked == true, $"{page}：对应子项高亮");
                Check(items.Count(i => i.IsChecked == true) == 1, $"{page}：只高亮一项");
                if (page is "overlay" or "history")
                    Save(RenderHi(settings), Path.Combine(_outDir, $"settings-capture-{page}.png"));
            }

            // ============ ④b 文字识别：一级页，自己切 ============
            typeof(LTools.Views.ConfigHelperWindow).GetMethod("SelectNavItem", Inst)!
                .Invoke(settings, new object[] { "ocr" });
            Nav("ocr");
            Check(Page("Page_CaptureOcr").Visibility == Visibility.Visible, "文字识别：它自己可见");
            Check(pages.All(p => Page(p.Viewer).Visibility == Visibility.Collapsed),
                "文字识别：截图 Pro 的子页都收起");
            Check(navOcr.IsChecked == true, "文字识别导航项高亮");
            Check(items.All(i => i.IsChecked != true), "文字识别：截图 Pro 的子项不再高亮（不会两处同时亮）");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-ocr.png"));

            // ============ ④c 热键：父项 + 三个子页 ============
            var navHotkeys = Named<RadioButton>("NavHotkeys");
            Check(Equals(navHotkeys.Tag, "hotkeys") && parents.Contains(navHotkeys), "「热键」是一级导航项（父项）");
            Check(Named<TextBlock>("NavHotkeysChevron").Text.Length > 0, "「热键」父项带展开箭头");

            var hotkeySub = Named<StackPanel>("HotkeysSubNav");
            var hotkeyItems = hotkeySub.Children.OfType<RadioButton>().ToList();
            Check(hotkeyItems.Count == 3, $"热键分组 3 个子页（实际 {hotkeyItems.Count}）");
            Check(string.Join(",", hotkeyItems.Select(i => i.Tag)) ==
                  "hotkeys-groups,hotkeys-macro,hotkeys-capture",
                "热键子页顺序：" + string.Join(",", hotkeyItems.Select(i => i.Tag)));
            Check(string.Join(",", hotkeyItems.Select(i => i.Content?.ToString())) == "预设组,键鼠回放,截图热键",
                "热键子页中文名：" + string.Join(",", hotkeyItems.Select(i => i.Content)));
            Check(hotkeyItems.All(i => i.GroupName == "subnav-hotkeys"), "热键子项同一 GroupName（互斥）");

            // 父项 → 默认子页「预设组」；旧的一级 tag「hotkeys」不再是普通一级页
            var normalizeNav = typeof(LTools.Views.ConfigHelperWindow).GetMethod("NormalizeSavedNav", Inst)!;
            Check((string)normalizeNav.Invoke(settings, new object?[] { "hotkeys" })! == "hotkeys-groups",
                "存的是父项「hotkeys」→ 默认落到「预设组」");

            Nav("hotkeys");
            Check(Page("Page_HotkeysMacro").Visibility == Visibility.Collapsed
                  && Page("Page_HotkeysCapture").Visibility == Visibility.Collapsed,
                "热键默认子页：另两个子页收起");
            Check(Named<ContentControl>("Host_Hotkeys").Visibility == Visibility.Visible, "热键默认子页是「预设组」");
            Check(navHotkeys.IsChecked == true && hotkeyItems[0].IsChecked == true, "父项与「预设组」同时高亮");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-hotkeys-groups.png"));

            Nav("hotkeys-macro");
            Check(Page("Page_HotkeysMacro").Visibility == Visibility.Visible, "「键鼠回放」子页可见");
            Check(Named<ContentControl>("Host_Hotkeys").Visibility == Visibility.Collapsed
                  && Page("Page_HotkeysCapture").Visibility == Visibility.Collapsed, "「键鼠回放」：另两页收起");
            Check(hotkeyItems[1].IsChecked == true && hotkeyItems[0].IsChecked != true, "「键鼠回放」子项高亮");
            var recordBox = settings.FindName("MacroRecordHotkeyBox") as TextBox;
            var playBox = settings.FindName("MacroPlayHotkeyBox") as TextBox;
            var residentStopBox = settings.FindName("MacroResidentStopHotkeyBox") as TextBox;
            Check(recordBox != null && playBox != null && residentStopBox != null,
                "键鼠回放子页有录制 / 停止普通 / 停止常驻三个热键框");
            if (recordBox != null)
                Check(OwnerPage(recordBox) == "Page_HotkeysMacro", "录制热键框在 Page_HotkeysMacro 里");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-hotkeys-macro.png"));

            Nav("hotkeys-capture");
            Check(Page("Page_HotkeysCapture").Visibility == Visibility.Visible, "「截图热键」子页可见");
            var captureShortcutBtn = settings.FindName("CaptureShortcutsButton");
            Check(captureShortcutBtn != null, "截图热键页有「设置…」入口");
            if (captureShortcutBtn != null)
                Check(OwnerPage(captureShortcutBtn) == "Page_HotkeysCapture",
                    $"全局截图热键入口已搬出截图 Pro 常规页（实际 {OwnerPage(captureShortcutBtn)}）");
            Check(settings.FindName("CaptureShortcutsSummary") is TextBlock, "截图热键页有已绑摘要");
            // 覆盖层内的按键仍留在「截图 Pro → 常规」
            var keymapBtn = settings.FindName("CaptureKeymapButton");
            Check(keymapBtn != null && OwnerPage(keymapBtn) == "Page_CaptureGeneral",
                "覆盖层内快捷键仍归「截图 Pro → 常规」");
            Save(RenderHi(settings), Path.Combine(_outDir, "settings-hotkeys-capture.png"));

            // ============ ⑤ 记住上次子页 ============
            Nav("capture-record");
            Nav("actions");
            Check(items.All(i => i.IsChecked != true), "离开分组后子项不再高亮（不会两处同时亮）");
            Nav("capture");
            Check(Page("Page_CaptureRecord").Visibility == Visibility.Visible,
                "再点父项回到上次看的「录屏」");

            // ============ ⑥ 落盘：当前页 + 展开状态 ============
            typeof(LTools.Views.ConfigHelperWindow).GetMethod("FlushNavPersist", Inst)!
                .Invoke(settings, null);
            string uiPath = Path.Combine(configRoot, "configs", "ui.json");
            // 落盘走后台任务（不占 UI 线程）：等它写完，最多 3 秒
            for (int i = 0; i < 30 && !File.Exists(uiPath); i++) PumpFor(100);
            Check(File.Exists(uiPath), "切页写出 ui.json");
            if (File.Exists(uiPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(uiPath));
                var root = doc.RootElement;
                Check(root.TryGetProperty("LastNavPage", out var last) && last.GetString() == "capture-record",
                    "LastNavPage 记的是具体子页（" + (root.TryGetProperty("LastNavPage", out var l2) ? l2.GetString() : "缺") + "）");
                var groups = root.TryGetProperty("NavExpandedGroups", out var g) && g.ValueKind == JsonValueKind.Array
                    ? g.EnumerateArray().Select(x => x.GetString()).ToList()
                    : new List<string?>();
                Check(groups.Contains("capture"), "展开状态记进 NavExpandedGroups");
            }

            // ============ ⑦ 存的是父项 / 旧 tag 时怎么落 ============
            var normalize = typeof(LTools.Views.ConfigHelperWindow)
                .GetMethod("NormalizeSavedNav", Inst)!;
            Check((string)normalize.Invoke(settings, new object?[] { "capture" })! == "capture-general",
                "存的是父项 → 落到默认子页「常规」");
            Check((string)normalize.Invoke(settings, new object?[] { "capture-ocr" })! == "actions",
                "旧的 capture-ocr 不再是合法 tag（文字识别已升为一级页，回到动作管理）");
            Check((string)normalize.Invoke(settings, new object?[] { "ocr" })! == "ocr",
                "文字识别一级页原样保留");
            Check((string)normalize.Invoke(settings, new object?[] { "browser" })! == "browser",
                "浏览器自动化一级页原样保留（曾被手写白名单漏掉，重开跳回动作管理）");
            Check((string)normalize.Invoke(settings, new object?[] { "output" })! == "actions",
                "「截图输出」不再是合法一级页（旧值回到动作管理，不做旧 tag 兼容）");

            // 左栏里的每个 tag 都必须能恢复：合法值直接问左栏，别再维护手写白名单。
            // 以后新增一级页只在 XAML 里加 RadioButton、忘了同步别的表，这条会先炸。
            foreach (var rb in parents)
            {
                string navTag = (string)rb.Tag;
                string restored = (string)normalize.Invoke(settings, new object?[] { navTag })!;
                Check(restored == navTag || restored.StartsWith(navTag + "-", StringComparison.Ordinal),
                    $"左栏 tag「{navTag}」能恢复（实际 {restored}）");
            }

            // ============ ⑧ 重开设置：展开状态要真的恢复 ============
            // 只把 capture 记进 NavExpandedGroups、启动却只套另外四个分组时，界面仍是折叠的，
            // 第一下点父项会被当成「收起」（什么都看不见），用户得连点好几下才展开。
            settings.Close();
            settings = null;
            PumpFor(150);

            var reopened = new LTools.Views.ConfigHelperWindow(configPath);
            try
            {
                reopened.Show();
                Pump(reopened);
                Pump(reopened);
                var host = (Border)reopened.FindName("CaptureSubNavHost")!;
                Check(host.Visibility == Visibility.Visible,
                    "重开设置后「截图 Pro」二级下拉按记录展开（不是折叠着等用户点）");
                var chevron = (TextBlock)reopened.FindName("NavCaptureChevron")!;
                Check(chevron.RenderTransform is System.Windows.Media.RotateTransform { Angle: 90 },
                    "箭头也是展开态（90°）");

                // 状态一致之后，第一下点击就该是「收起」，再点一下展开——不用连点
                var toggle = typeof(LTools.Views.ConfigHelperWindow).GetMethod("ToggleNavGroup", Inst)!;
                toggle.Invoke(reopened, new object[] { "capture" });
                PumpFor(300);   // 收起动画 170ms
                Check(host.Visibility == Visibility.Collapsed, "状态一致后点一下父项就收起");
                toggle.Invoke(reopened, new object[] { "capture" });
                PumpFor(300);
                Check(host.Visibility == Visibility.Visible, "再点一下又展开（不用连点）");
            }
            finally
            {
                reopened.Close();
                PumpFor(100);
            }

            // ============ ⑨ 浏览器自动化页重开必须回到自己 ============
            // 原 bug：切到「浏览器自动化」能显示，落盘后重开被当成旧 tag 回退到「动作管理」
            // （合法 tag 靠一份手写白名单，新增一级页漏登记）。现在合法值直接问左栏。
            File.WriteAllText(uiPath, "{\"LastNavPage\":\"browser\"}");
            var browserWindow = new LTools.Views.ConfigHelperWindow(configPath);
            try
            {
                browserWindow.Show();
                Pump(browserWindow);
                Pump(browserWindow);
                var browserPage = (FrameworkElement)browserWindow.FindName("Page_Browser")!;
                Check(browserPage.Visibility == Visibility.Visible,
                    "重开设置后回到「浏览器自动化」页（不是动作管理）");
                Check(browserWindow.FindName("BrowserAllowedHostsBox") is TextBox,
                    "浏览器页有站点白名单输入框");
                Check(browserWindow.FindName("BrowserInputModeBox") is ComboBox,
                    "浏览器页有输入方式下拉框");
                Check(((FrameworkElement)browserWindow.FindName("Page_Actions")!).Visibility
                      == Visibility.Collapsed, "「动作管理」页收起");
                var reopenedNavList = (StackPanel)browserWindow.FindName("NavList")!;
                var browserNav = reopenedNavList.Children.OfType<RadioButton>()
                    .First(rb => Equals(rb.Tag, "browser"));
                Check(browserNav.IsChecked == true, "「浏览器自动化」导航项高亮");

                // ============ ⑨b 关于页 / 底部操作栏版本号 ============
                var versionButton = (Button)browserWindow.FindName("AboutVersionButton")!;
                string versionLabel = versionButton.Content?.ToString() ?? "";
                Check(versionLabel.StartsWith("LTools ", StringComparison.Ordinal)
                      && char.IsDigit(versionLabel[^1]),
                    "底部显示版本号（实际 " + versionLabel + "）");

                // 点侧栏版本号要真的切到「关于」页（验证 Click 接线，不只验证标签）
                versionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(browserWindow);
                Check(((FrameworkElement)browserWindow.FindName("Page_About")!).Visibility
                      == Visibility.Visible, "点版本号切到「关于」页");
                Check(((FrameworkElement)browserWindow.FindName("Page_Browser")!).Visibility
                      == Visibility.Collapsed, "「关于」页显示时浏览器页收起");
                Check(reopenedNavList.Children.OfType<RadioButton>()
                        .First(rb => Equals(rb.Tag, "about")).IsChecked == true,
                    "「关于」导航项高亮");

                string aboutVersion = ((TextBlock)browserWindow.FindName("AboutVersionText")!).Text;
                Check(aboutVersion.StartsWith("v", StringComparison.Ordinal) && aboutVersion.Length > 3,
                    "关于页显示版本号（实际 " + aboutVersion + "）");
                string aboutBuild = ((TextBlock)browserWindow.FindName("AboutBuildText")!).Text;
                Check(aboutBuild.Contains("·", StringComparison.Ordinal)
                      && (aboutBuild.Contains("Release", StringComparison.Ordinal)
                          || aboutBuild.Contains("Debug", StringComparison.Ordinal)),
                    "关于页显示构建与运行时（实际 " + aboutBuild + "）");
                Check(((TextBlock)browserWindow.FindName("AboutDataDirText")!).Text.Length > 0,
                    "关于页显示数据目录");
                string repoLink = ((Button)browserWindow.FindName("AboutRepoLink")!).Content?.ToString() ?? "";
                Check(repoLink.StartsWith("项目主页：https://", StringComparison.Ordinal),
                    "链接一行一个、带完整地址（实际 " + repoLink + "）");
                Save(RenderHi(browserWindow), Path.Combine(_outDir, "settings-about.png"));
            }
            finally
            {
                browserWindow.Close();
                PumpFor(100);
            }

            // ============ ⑩ 动作编辑器：网页元素参数的来源菜单有拾取入口 ============
            var pickerField = new LTools.Views.ValueField
            {
                Spec = new LTools.Core.Actions.InputSpec("locator", "网页元素",
                    LTools.Core.Actions.ValueKind.text, Required: true,
                    Pickers: LTools.Core.Actions.PickerKind.variable
                             | LTools.Core.Actions.PickerKind.browserElement
                             | LTools.Core.Actions.PickerKind.clear),
            };
            Check(pickerField.Pickers.HasFlag(LTools.Core.Actions.PickerKind.browserElement),
                "定位器参数带 browserElement 来源");

            var addPickers = typeof(LTools.Views.ValueField).GetMethod("AddSelectionPickers", Inst)!;
            addPickers.Invoke(pickerField, null);
            var pickerMenu = (StackPanel)pickerField.FindName("MenuList")!;
            var pickerLabels = pickerMenu.Children.OfType<Border>()
                .Select(b => b.Child is Grid grid
                    ? grid.Children.OfType<TextBlock>().Skip(1).FirstOrDefault()?.Text
                    : null)
                .Where(t => t != null)
                .ToList();
            Check(pickerLabels.Contains("拾取网页元素…"),
                "来源菜单里有「拾取网页元素…」（实际 " + string.Join(" / ", pickerLabels) + "）");

            // 会话这种参数不该出现拾取入口（入口只给「网页元素」）。
            var plainField = new LTools.Views.ValueField
            {
                Spec = new LTools.Core.Actions.InputSpec("session", "浏览器会话",
                    LTools.Core.Actions.ValueKind.text,
                    Pickers: LTools.Core.Actions.PickerKind.variable
                             | LTools.Core.Actions.PickerKind.clear),
            };
            addPickers.Invoke(plainField, null);
            var plainMenu = (StackPanel)plainField.FindName("MenuList")!;
            Check(!plainMenu.Children.OfType<Border>().Any(), "会话参数不出现拾取入口");
        }
        finally
        {
            settings?.Close();
            configPathSet.Invoke(null, new object[] { oldConfigPath });
        }
    }
}
