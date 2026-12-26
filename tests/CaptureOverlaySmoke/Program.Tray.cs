using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace CaptureOverlaySmoke;

/// <summary>
/// 托盘菜单（tray）：条目 / 顺序 / 层级，以及「截图」二级菜单的悬停展开。
/// </summary>
/// <remarks>
/// 菜单结构由 <c>LTools.Core.TrayMenu</c> 造（<c>App</c> 只负责把它挂到托盘图标上），所以这里能
/// 直接构造出来断言，不必真把托盘图标建起来；悬停那条用真鼠标走一遍（MenuFx 的展开 / 离开收起）。
/// </remarks>
internal static partial class Program
{
    private const BindingFlags TrayAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags TrayAnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static void TraySection()
    {
        var asm = typeof(LTools.Views.CapturePro.CaptureOverlayWindow).Assembly;

        // 托盘菜单从 ui.json 读；本段指到自己的临时目录，避免读到开发机上真实的菜单配置。
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;
        string configRoot = Path.Combine(_outDir, "tray-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        var type = asm.GetType("LTools.Core.TrayMenu")!;
        int exitCalls = 0, triggerCalls = 0;

        var tray = Activator.CreateInstance(type, TrayAny, null,
            new object[] { (Action)(() => exitCalls++), (Action)(() => triggerCalls++) }, null)!;
        var menu = (ContextMenu)type.GetProperty("Menu", TrayAny)!.GetValue(tray)!;

        // ---- 顶层：截图相关的 5 项不再平铺，收进「截图」二级菜单 ----
        // 录制 / 运行中这些标题会随状态变：先归一成固定名字，顺序断言才与运行状态无关。
        var top = Texts(menu.Items);
        var stable = CollapseSeparators(top
            .Where(t => !t.StartsWith("运行中的动作", StringComparison.Ordinal))
            .Select(StableTrayText));
        var expectedTop = new[]
        {
            "打开速记", "打开超级面板", "打开设置", "辅助工具", "局域网共享",
            "截图", "—",
            "录制键鼠回放", "录制操作指南", "键鼠回放", "—",
            "切换 CapsLock 修饰键", "启用超级面板", "暂停自动触发（紧急禁用）", "—",
            "关闭所有悬浮项", "—", "退出 LTools",
        };
        Check(stable.SequenceEqual(expectedTop), "托盘顶层条目 / 顺序：" + string.Join(" | ", stable));
        Check(!top.Contains("采集历史…") && !top.Contains("贴图管理…") && !top.Contains("图片编辑…")
              && !top.Contains("切图…") && !top.Contains("拼图…"),
            "截图相关的管理窗口不再平铺在顶层");

        var runsItem = menu.Items.OfType<MenuItem>()
            .Single(i => Text(i.Header).StartsWith("运行中的动作", StringComparison.Ordinal));
        Check(runsItem.IsEnabled, "没有运行时「运行中的动作」也能打开");

        var captureItem = menu.Items.OfType<MenuItem>().Single(i => Text(i.Header) == "截图");
        var sub = Texts(captureItem.Items);
        var expectedSub = new[]
        {
            "截图…", "延时截图…", "—",
            "采集历史…", "贴图管理…", "—",
            "图片编辑…", "切图…", "拼图…",
        };
        Check(sub.SequenceEqual(expectedSub), "「截图」二级菜单条目 / 顺序：" + string.Join(" | ", sub));
        Check(captureItem.Items.OfType<MenuItem>().All(i => i.Items.Count == 0), "子菜单里的都是叶子项");

        // ---- 自定义菜单：写一份 ui.json，确认顺序 / 失效引用 / 固定退出都按配置来 ----
        File.WriteAllText(Path.Combine(configRoot, "configs", "ui.json"), """
            {
              "TrayMenu": {
                "Items": [
                  { "Kind": "feature", "Ref": "ltools.guide" },
                  { "Kind": "feature", "Ref": "ltools.notARealFeature" },
                  { "Kind": "command", "Ref": "closeFloating" },
                  { "Kind": "separator" },
                  { "Kind": "feature", "Ref": "ltools.note" }
                ]
              }
            }
            """);
        var tray2 = Activator.CreateInstance(type, TrayAny, null,
            new object[] { (Action)(() => exitCalls++), (Action)(() => triggerCalls++) }, null)!;
        var menu2 = (ContextMenu)type.GetProperty("Menu", TrayAny)!.GetValue(tray2)!;
        var custom = Texts(menu2.Items).Select(StableTrayText).ToArray();
        Check(custom.SequenceEqual(new[]
            {
                "录制操作指南", "关闭所有悬浮项", "—", "打开速记", "—", "退出 LTools",
            }),
            "自定义菜单：顺序按 ui.json、失效引用被丢掉、退出仍在最后：" + string.Join(" | ", custom));

        // ---- 真鼠标：打开菜单 → 悬停父项 → 子菜单展开 → 移开（宽限）→ 收起 ----
        var menuFx = asm.GetType("LTools.Views.Controls.MenuFx")!;
        var openField = menuFx.GetField("HoverOpenMs", TrayAnyStatic)!;
        var closeField = menuFx.GetField("HoverCloseMs", TrayAnyStatic)!;
        int openDefault = (int)openField.GetValue(null)!;
        int closeDefault = (int)closeField.GetValue(null)!;
        Check(openDefault > 0 && openDefault <= 400,
            $"悬停展开留一小段停留（{openDefault}ms，不是一碰就弹）");
        Check(closeDefault > 0, $"移出后有收起宽限（{closeDefault}ms）");

        var work = SystemParameters.WorkArea;

        // 「移开」要落到**屏幕内**的角落：以前写死 (10, 1060)，本机工作区只有 816 高，
        // 指针被夹到任务栏上、菜单的处理路径就变了（这条用例因此在矮屏上一直红）。
        void MoveAway() => SetCursorPos((int)work.Left + 5, (int)(work.Top + work.Height) - 5);
        menu.Placement = PlacementMode.AbsolutePoint;
        menu.HorizontalOffset = work.Left + 60;
        menu.VerticalOffset = work.Top + 60;
        menu.IsOpen = true;
        PumpFor(200);
        Check(menu.IsOpen, "托盘菜单真的打开了");

        var container = (MenuItem?)menu.ItemContainerGenerator.ContainerFromItem(captureItem);
        Check(container != null && container.IsVisible, "「截图」父项拿到了可视容器");
        if (container != null)
        {
            var center = container.PointToScreen(
                new Point(container.ActualWidth / 2, container.ActualHeight / 2));
            int cx = (int)Math.Round(center.X), cy = (int)Math.Round(center.Y);
            Check(HoverUntil(cx, cy, () => captureItem.IsSubmenuOpen, 1500), "鼠标悬停「截图」→ 子菜单展开");

            var popup = (Popup?)container.Template?.FindName("PART_Popup", container);
            Check(popup != null && popup.IsOpen, "子菜单的 popup 真的打开了");

            var child = popup?.Child as UIElement;
            Check(child != null && child.IsVisible, "子菜单内容可见");

            // 指针进子菜单里的「截图…」：能拿到真实高亮，说明它不是一个空壳弹层
            var first = captureItem.Items.OfType<MenuItem>().First();
            var firstContainer = (MenuItem?)captureItem.ItemContainerGenerator.ContainerFromItem(first);
            if (firstContainer != null)
            {
                var p = firstContainer.PointToScreen(
                    new Point(firstContainer.ActualWidth / 2, firstContainer.ActualHeight / 2));
                Check(HoverUntil((int)Math.Round(p.X), (int)Math.Round(p.Y),
                    () => first.IsHighlighted, 2000), "指针进子菜单 → 「截图…」高亮");
            }

            // 移开整个菜单：**MenuCone 立刻把子菜单交还**（它盖过 MenuFx 的收起宽限——
            // 2026-11-26 的「预测锥」就是「斜穿不换项、明确移开才收」，`tests/MenuConeSmoke`
            // 的「横向离开菜单后子菜单收起」是同一件事）。以前这里断言「移开 220ms 仍展开」，
            // 是锥之前的口径，锥上线后它必红；宽限本身仍由上面的 `HoverCloseMs > 0` 守着。
            MoveAway();
            Check(WaitUntil(() => !captureItem.IsSubmenuOpen, 1500),
                "移开整个菜单 → 子菜单收起（锥交还，不等宽限）");

            // 再悬停回来：子菜单重新展开（指针在父项上时锥待命，不会再被交还）
            Check(HoverUntil(cx, cy, () => captureItem.IsSubmenuOpen, 1500), "再悬停 → 子菜单回来");
            MoveAway();
            WaitUntil(() => !captureItem.IsSubmenuOpen, 2000);
        }

        menu.IsOpen = false;
        PumpFor(120);
        Check(exitCalls == 0 && triggerCalls == 0, "只悬停不点击，没有任何回调被执行");

        // ---- 真右键接管路径（App 订阅 PreviewTrayContextMenuOpen 后调用 TrayMenu.OpenAtCursor）----
        // 按实时物理光标弹出：popup 物理矩形必须完整在当前显示器工作区内，且贴着光标（右下自动向左上翻转）。
        var openAtCursor = type.GetMethod("OpenAtCursor", TrayAny)!;
        var (workPx, _) = PrimaryWorkArea(asm);
        int cursorX = workPx.X + workPx.Width - 60;
        int cursorY = workPx.Y + workPx.Height - 60;
        SetCursorPos(cursorX, cursorY);
        PumpFor(80);

        openAtCursor.Invoke(tray, null);
        PumpFor(240);
        Check(menu.IsOpen, "托盘接管：OpenAtCursor 按物理光标打开菜单");
        if (menu.IsOpen)
        {
            IntPtr popupHwnd = PresentationSource.FromVisual(menu) is HwndSource src ? src.Handle : IntPtr.Zero;
            if (popupHwnd == IntPtr.Zero)
            {
                PumpFor(120);
                popupHwnd = PresentationSource.FromVisual(menu) is HwndSource retry ? retry.Handle : IntPtr.Zero;
            }
            Check(popupHwnd != IntPtr.Zero, "托盘接管：popup HWND 已创建");
            if (popupHwnd != IntPtr.Zero && GetWindowRect(popupHwnd, out WindowRect popupRect))
            {
                bool inside = popupRect.Left >= workPx.X && popupRect.Top >= workPx.Y
                              && popupRect.Right <= workPx.X + workPx.Width
                              && popupRect.Bottom <= workPx.Y + workPx.Height;
                GetCursorPos(out POINT cursor);
                bool nearCursor = cursor.X >= popupRect.Left - 4 && cursor.X <= popupRect.Right + 4
                                  && cursor.Y >= popupRect.Top - 4 && cursor.Y <= popupRect.Bottom + 4;
                Check(inside,
                    $"托盘接管：菜单物理矩形不越出工作区（{popupRect.Left},{popupRect.Top},{popupRect.Right},{popupRect.Bottom}）"
                    + $" work=({workPx.X},{workPx.Y},{workPx.X + workPx.Width},{workPx.Y + workPx.Height})");
                Check(nearCursor, $"托盘接管：菜单贴近物理光标（{cursor.X},{cursor.Y}）");
                bool nearTrayCorner = workPx.X + workPx.Width - popupRect.Right <= 4
                                      && workPx.Y + workPx.Height - popupRect.Bottom <= 4;
                Check(nearTrayCorner,
                    $"托盘接管：右下弹出向左上翻转贴工作区右下（右差 {workPx.X + workPx.Width - popupRect.Right} 下差 {workPx.Y + workPx.Height - popupRect.Bottom}）");
            }
            else
            {
                Check(false, "托盘接管：读不到 popup 物理矩形");
            }

            menu.IsOpen = false;
            PumpFor(150);
            Check(!menu.IsOpen, "托盘接管：菜单可以正常关闭");
        }

        SetCursorPos(960, 540);

        configPathSet.Invoke(null, new object[] { oldConfigPath });
        (tray as IDisposable)?.Dispose();
        (tray2 as IDisposable)?.Dispose();
    }

    /// <summary>
    /// 设置 →「托盘菜单」页：默认列表铺出来、标题绑定到界面、上移 / 删除会真的写回 ui.json。
    /// 添加功能 / 动作会开模态选择器，这里不点；选择器本身由其它段覆盖。
    /// </summary>
    private static void TrayUiSection()
    {
        var asm = typeof(LTools.Views.CapturePro.CaptureOverlayWindow).Assembly;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        string configRoot = Path.Combine(_outDir, "trayui-config");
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

            ForceForeground(settings);
            Pump(settings);

            var trayNav = FindAll<RadioButton>(settings)
                .FirstOrDefault(rb => rb.Tag is string tag && tag == "tray");
            Check(trayNav != null, "左栏有「托盘菜单」导航项");
            if (trayNav == null) return;

            trayNav.IsChecked = true;
            Pump(settings);

            var host = (ContentControl)(settings.FindName("Host_Tray")
                ?? throw new InvalidOperationException("找不到托盘菜单页宿主"));
            Check(host.Visibility == Visibility.Visible, "切到托盘菜单页：页面可见");
            Check(host.Content is LTools.Views.Controls.TrayMenuView, "托盘菜单页装的是 TrayMenuView");
            if (host.Content is not LTools.Views.Controls.TrayMenuView view) return;

            var list = (ItemsControl)(view.FindName("EntryList")
                ?? throw new InvalidOperationException("找不到托盘菜单列表"));
            var catalogType = asm.GetType("LTools.Features.Tray.TrayMenuCatalog")!;
            var defaults = (IList)catalogType.GetMethod("Defaults", TrayAnyStatic)!.Invoke(null, null)!;
            Check(list.Items.Count == defaults.Count,
                $"默认菜单条目数（{list.Items.Count} / {defaults.Count}）");
            Check(!list.Items.Cast<object>().Any(i => TitleOfRow(i) == "退出 LTools"),
                "「退出 LTools」不在这份可编辑列表里");

            list.UpdateLayout();
            Pump(settings);
            var firstContainer = list.ItemContainerGenerator.ContainerFromIndex(0) as DependencyObject;
            Check(firstContainer != null, "第一行生成了可视容器");
            Check(firstContainer != null && ContainsText(firstContainer, "打开速记"),
                "第一行标题绑定到界面");

            var emptyHint = (TextBlock)(view.FindName("EmptyHint")
                ?? throw new InvalidOperationException("找不到空列表提示"));
            Check(emptyHint.Visibility == Visibility.Collapsed, "有默认条目时不显示空提示");

            // 上移 / 下移：第一项下移后，列表与 ui.json 都以新顺序为准。
            var moveDown = view.GetType().GetMethod("MoveDown_Click", TrayAny)!;
            object first = list.Items[0]!;
            moveDown.Invoke(view, new object[] { new Button { Tag = first }, new RoutedEventArgs() });
            Pump(settings);
            Check(list.Items.Count == defaults.Count, "上移 / 下移不丢条目");
            Check(TitleOfRow(list.Items[0]!) == "打开超级面板"
                  && TitleOfRow(list.Items[1]!) == "打开速记",
                "下移后前两项顺序交换：" + TitleOfRow(list.Items[0]!) + " / " + TitleOfRow(list.Items[1]!));

            // 删除：删掉当前第一项，数量减一。
            var delete = view.GetType().GetMethod("Delete_Click", TrayAny)!;
            first = list.Items[0]!;
            delete.Invoke(view, new object[] { new Button { Tag = first }, new RoutedEventArgs() });
            Pump(settings);
            Check(list.Items.Count == defaults.Count - 1, "删除一行后数量减一");

            // 落盘的是 ui.json：换一个新窗口读同一份路径，顺序仍是改过的。
            var saved = asm.GetType("LTools.Config.ConfigBundle")!
                .GetMethod("ReadUi", TrayAnyStatic)!
                .Invoke(null, new object[] { configPath });
            var trayFile = saved?.GetType().GetProperty("TrayMenu")?.GetValue(saved);
            var savedItems = trayFile?.GetType().GetProperty("Items")?.GetValue(trayFile) as IList;
            Check(savedItems != null && savedItems.Count == defaults.Count - 1,
                "改动已经写进 ui.json");
            if (savedItems != null && savedItems.Count > 0)
            {
                string firstRef = (string)savedItems[0]!.GetType().GetProperty("Ref")!.GetValue(savedItems[0])!;
                Check(firstRef == "ltools.note", "落盘顺序跟着上移 / 删除：" + firstRef);
            }

            Save(RenderHi(settings), Path.Combine(_outDir, "tray-menu-settings.png"));
        }
        finally
        {
            if (settings != null)
            {
                settings.Close();
                PumpFor(80);
            }
            configPathSet.Invoke(null, new object[] { oldConfigPath });
        }
    }

    /// <summary>读列表行（TrayRow）的 Title，测试里不引用内部类型。</summary>
    private static string TitleOfRow(object row) =>
        (string?)row.GetType().GetProperty("Title")?.GetValue(row) ?? "";

    private static bool ContainsText(DependencyObject parent, string text)
    {
        if (parent is TextBlock tb && tb.Text == text) return true;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            if (ContainsText(VisualTreeHelper.GetChild(parent, i), text)) return true;
        }
        return false;
    }

    /// <summary>把跟着录制状态变的托盘标题归一成固定名字，顺序断言不依赖「现在录没录」。</summary>
    private static string StableTrayText(string text)
    {
        if (text.EndsWith("录制键鼠回放", StringComparison.Ordinal)) return "录制键鼠回放";
        if (text.EndsWith("录制操作指南", StringComparison.Ordinal)) return "录制操作指南";
        return text;
    }

    /// <summary>
    /// 把光标停在 <paramref name="x"/>, <paramref name="y"/> 上等 <paramref name="ok"/> 成立，
    /// 期间每 80ms 抖 1–2 像素。
    /// </summary>
    /// <remarks>
    /// 真人挪鼠标是连续的，这里一次 <c>SetCursorPos</c> 是瞬移：弹层刚打开那一拍若还没可命中，
    /// 那一次 <c>MouseEnter</c> 就落空了，而静止的光标不会再产生鼠标消息（实测偶发红）。
    /// 抖动只为了重新触发一次移动，位置始终在这个菜单项的矩形里。
    /// </remarks>
    private static bool HoverUntil(int x, int y, Func<bool> ok, int timeoutMs)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int step = 0;
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (ok()) return true;
            step++;
            SetCursorPos(x + (step % 2 == 0 ? 1 : -1), y + (step % 3 == 0 ? 1 : -1));
            PumpFor(80);
        }

        return ok();
    }

    /// <summary>菜单项标题的文字（托盘项是「状态点 + 文字」的 StackPanel，分隔符记作 —）。</summary>
    private static string Text(object? header) => header switch
    {
        string text => text,
        StackPanel row => string.Concat(row.Children.OfType<TextBlock>().Select(t => t.Text)),
        _ => "",
    };

    private static string[] Texts(ItemCollection items) => items.Cast<object>()
        .Select(item => item is Separator ? "—" : Text(((MenuItem)item).Header))
        .ToArray();

    /// <summary>去掉某些动态条目后，把连着的两条竖线并成一条（否则顺序断言会多一条分隔）。</summary>
    private static List<string> CollapseSeparators(IEnumerable<string> items)
    {
        var result = new List<string>();
        foreach (string item in items)
            if (item != "—" || result.Count == 0 || result[^1] != "—")
                result.Add(item);
        return result;
    }
}
