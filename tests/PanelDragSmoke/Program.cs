using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views.Controls;

namespace PanelDragSmoke;

/// <summary>
/// 面板拖放的冒烟：真开一扇 <c>SuperPanelWindow</c>，真鼠标把文件拖到磁贴网格上，
/// 拖动期间高频采样**虚线占位还挂不挂着**。
/// </summary>
/// <remarks>
/// <para>
/// 回归的是 2026-11-25 报的那个 bug：占位是 <c>IsHitTestVisible=false</c> 的，插到光标那一格时
/// 命中会穿到块容器上；旧实现靠 <c>InputHitTest</c> 找网格 → 判不出来 → 每个 <c>DragOver</c>
/// 都先把占位清掉再加回来，看起来就是「一直闪」。
/// </para>
/// <para>
/// 所以断言的是「拖停在网格上、光标来回抖的时候，占位始终在可视树里」（采样绝大多数挂着），
/// 而不是「拖完能建动作」——后者只证明能落，证明不了过程稳。
/// </para>
/// </remarks>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint Wheel = 0x0800;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;

    private static int _pass, _fail;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        string root = Path.Combine(Path.GetTempPath(), "ltools-paneldrag-" + Guid.NewGuid().ToString("N")[..8]);
        string configPath = Path.Combine(root, "LTools.json");
        Window? panel = null;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            // ---- ① 临时数据根：6 个动作塞进一个分组（和真面板长得一样）----
            Directory.CreateDirectory(root);
            Type store = Lt.GetType("LTools.Features.ConfigStore", true)!;
            Type panels = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;

            Call(store, "Initialize", configPath);

            var ids = new List<string>();
            for (int i = 1; i <= 6; i++)
            {
                var action = new ActionDto { Name = "冒烟动作 " + i, Icon = "app" };
                Call(store, "AddAction", action);
                ids.Add(action.Id);
            }
            Call(store, "Save");

            var config = (PanelConfig)Get(panels, "Current")!;
            config.Preferences.Width = 760;
            config.Preferences.Height = 560;
            config.Preferences.ShowGroupTitles = true;

            if (config.Global.Scenes.Count == 0) config.Global.Scenes.Add(new PanelSceneDto { Id = "s1", Name = "全局" });
            var group = config.Global.Scenes[0].Groups.FirstOrDefault();
            if (group == null)
            {
                group = new PanelGroupDto { Id = "g1", Name = "常用" };
                config.Global.Scenes[0].Groups.Add(group);
            }
            group.Actions.Clear();
            group.Actions.AddRange(ids);

            // 第二个（非默认）分组：右键它空白处新建动作必须落到它自己，不能回退到默认（第一个）分组。
            var secondGroup = new PanelGroupDto
            {
                Id = "g-right-click-second",
                Name = "第二组",
                Actions = new List<string> { ids[0] },
            };
            config.Global.Scenes[0].Groups.Add(secondGroup);
            Call(panels, "Save");

            // 动作组夹具：分组菜单「从动作组添加」/ 场景菜单「添加动作组到场景」用。
            Type actionGroupStore = Lt.GetType("LTools.Config.ActionGroupStore", true)!;
            Call(actionGroupStore, "Modify", configPath, (Action<ActionGroupFile>)(f =>
            {
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-smoke",
                    Name = "冒烟组",
                    ActionIds = new List<string> { ids[1], ids[2] },
                });
            }));

            // ---- ② 开面板 ----
            Type panelType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
            Type controllerType = Lt.GetType("LTools.Features.SuperPanel", true)!;

            // 预热 → 待命窗口；第一次唤起必须直接接上它（不再新建 / 重新加载 BAML）。
            controllerType.GetMethod("Prewarm", Any, Type.EmptyTypes)!.Invoke(null, null);
            Pump(null, 1500);
            object? parked = GetField(controllerType, "_parked");
            Check("预热留下待命窗口", parked != null);
            Check("待命窗口不可见", parked is Window { IsVisible: false });

            var showMethod = controllerType.GetMethod("Show", Any, Type.EmptyTypes)!;
            var firstOpen = System.Diagnostics.Stopwatch.StartNew();
            showMethod.Invoke(null, null);
            while (!(bool)Get(controllerType, "IsOpen")! && firstOpen.ElapsedMilliseconds < 3000)
                Pump(null, 5);
            firstOpen.Stop();
            Pump(null, 120);

            object? opened = GetField(controllerType, "_window");
            Check("第一次唤起复用预热窗口", ReferenceEquals(opened, parked));
            Check("第一次唤起已经打开", (bool)Get(controllerType, "IsOpen")!);
            Console.WriteLine($"TIMING first-open(adopt)={firstOpen.ElapsedMilliseconds}ms");
            Check("第一次唤起跟手（<150ms）", firstOpen.ElapsedMilliseconds < 150);

            Call(controllerType, "Close");
            Pump(null, 120);
            object? reparked = GetField(controllerType, "_parked");
            Check("收起后回到待命（不销毁窗口）", ReferenceEquals(reparked, parked));
            Check("收起后 IsOpen=false", !(bool)Get(controllerType, "IsOpen")!);
            Check("待命窗口隐藏", parked is Window { IsVisible: false });

            var warmCtor = System.Diagnostics.Stopwatch.StartNew();
            panel = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
            warmCtor.Stop();
            panel.WindowStartupLocation = WindowStartupLocation.Manual;
            var warmShow = System.Diagnostics.Stopwatch.StartNew();
            panel.Show();
            panel.Left = 520;
            panel.Top = 120;
            panel.Width = 760;
            panel.Height = 560;
            Pump(panel);
            warmShow.Stop();
            Console.WriteLine($"TIMING first ctor={warmCtor.ElapsedMilliseconds}ms show={warmShow.ElapsedMilliseconds}ms");

            Check("面板出来了", panel.IsVisible && panel.ActualWidth > 400);

            TileGridPanel? grid = FindGrid(panel);
            Check("磁贴网格里有 6 个磁贴", grid != null && Tiles(grid).Count == 6,
                grid == null ? "没找到网格" : Tiles(grid).Count.ToString());
            Check("② 分组末尾不再有「＋ 添加」磁贴",
                grid != null && grid.Children.OfType<Button>().Count() == 6,
                grid == null ? "没找到网格" : grid.Children.OfType<Button>().Count().ToString());
            if (grid == null) return Finish();

            // ---- ②b 运行角标：1 份圆点 / 多份数字 / 没在跑不亮；右键多出「停止运行」----
            Type runTileType = Lt.GetType("LTools.Core.Link.RunTileState", true)!;
            Array runs = Array.CreateInstance(runTileType, 2);
            runs.SetValue(Activator.CreateInstance(runTileType, ids[0], 1)!, 0);
            runs.SetValue(Activator.CreateInstance(runTileType, ids[1], 3)!, 1);
            panelType.GetMethod("ApplyRunState", Any)!.Invoke(panel, new object?[] { runs });

            Border? badgeOne = RunBadgeOf(panel, ids[0]);
            Border? badgeThree = RunBadgeOf(panel, ids[1]);
            Border? badgeIdle = RunBadgeOf(panel, ids[2]);
            Check("1 份运行：绿点亮着", badgeOne?.Visibility == Visibility.Visible);
            Check("1 份运行：不写数字", badgeOne != null && ((TextBlock)badgeOne.Child).Visibility == Visibility.Collapsed);
            Check("3 份运行：显示数字 3",
                badgeThree is { Visibility: Visibility.Visible }
                && ((TextBlock)badgeThree.Child).Visibility == Visibility.Visible
                && ((TextBlock)badgeThree.Child).Text == "3");
            Check("没在跑：角标不亮", badgeIdle == null || badgeIdle.Visibility == Visibility.Collapsed);

            Check("运行中：右键有「停止运行（3 份）」",
                MenuHeaders(panel, ids[1]).Any(h => h.StartsWith("停止运行", StringComparison.Ordinal) && h.Contains('3')));
            Check("没在跑：右键没有停止运行",
                !MenuHeaders(panel, ids[2]).Any(h => h.StartsWith("停止运行", StringComparison.Ordinal)));

            // 运行结束：角标跟着灭，不需要重建页面。
            Array emptyRuns = Array.CreateInstance(runTileType, 0);
            panelType.GetMethod("ApplyRunState", Any)!.Invoke(panel, new object?[] { emptyRuns });
            Check("运行结束：角标灭掉", RunBadgeOf(panel, ids[0])?.Visibility != Visibility.Visible);

            // ---- ②c 磁贴右键：复制级联（复制引用到 / 复制副本到 / 名称 / Id）与唤起方式两项 ----
            {
                var contextMenu = EnsureMenuOf(panel, TileButtonOf(panel, ids[2]));
                var items = contextMenu?.Items.OfType<MenuItem>()
                    .Where(item => item.Visibility == Visibility.Visible).ToList() ?? new List<MenuItem>();
                var copyRoot = items.FirstOrDefault(item => item.Header as string == "复制");
                var copyHeads = copyRoot?.Items.OfType<MenuItem>().Select(item => item.Header as string).ToList()
                    ?? new List<string?>();
                Check("②c 磁贴菜单有「复制」级联", copyRoot != null);
                Check("②c「复制」含原子复制 / 引用到 / 副本到 / 名称 / Id",
                    copyHeads.SequenceEqual(new[]
                    {
                        "复制引用", "复制为副本", "复制引用到", "复制副本到", "复制名称", "复制 Id",
                    }),
                    string.Join(" / ", copyHeads));
                Check("②c 磁贴菜单没有独立的复制项或粘贴项",
                    !items.Any(item => item.Header as string is "复制引用" or "复制为副本" or "复制名称" or "复制 Id" or "粘贴到")
                    && !items.Any(item => (item.Header as string ?? "").StartsWith("粘贴", StringComparison.Ordinal)));

                int bindAt = items.FindIndex(item => item.Header as string == "绑定热键");
                Check("②c 磁贴菜单有「绑定热键」", bindAt >= 0);
                if (bindAt >= 0)
                {
                    string Header(int at) => items[at].Header as string ?? "";
                    Check("②c「绑定热键」之后是「自动触发」", bindAt + 1 < items.Count && Header(bindAt + 1) == "自动触发",
                        bindAt + 1 < items.Count ? Header(bindAt + 1) : "（没有）");
                    Check("②c 之后是「悬浮此动作」（唤起方式连在一起）",
                        bindAt + 2 < items.Count && Header(bindAt + 2).StartsWith("悬浮", StringComparison.Ordinal),
                        bindAt + 2 < items.Count ? Header(bindAt + 2) : "（没有）");
                    Check("②c 动作菜单没有「在设置中管理」",
                        !items.Any(item => item.Header as string == "在设置中管理"));
                    Check("②c 两项的悬停说明写明是全局配置",
                        items.Where(item => item.Header as string is "绑定热键" or "自动触发")
                            .All(item => (item.ToolTip as string ?? "").Contains("全局", StringComparison.Ordinal)),
                        string.Join(" / ", items.Select(item => item.ToolTip as string ?? "(空)")));

                    // 面板只做「为这个动作建 / 改一条」：排序、启停、删除都在设置页。
                    var segment = items.Skip(bindAt).Take(2).Select(item => item.Header as string ?? "").ToList();
                    foreach (string word in new[] { "排序", "上移", "下移", "启用", "停用", "删除" })
                        Check($"②c 这一段没有「{word}」项",
                            segment.All(header => !header.Contains(word, StringComparison.Ordinal)),
                            string.Join(" / ", segment));
                }
            }

            // ---- ②d 分组悬浮 → 取消分组悬浮：磁贴右键菜单文字跟着真实悬浮状态 ----
            {
                Type floatingManager = Lt.GetType("LTools.Features.Floating.FloatingManager", true)!;
                Type floatingLibrary = Lt.GetType("LTools.Features.Floating.FloatingLibrary", true)!;
                var flItems = (System.Collections.IList)floatingLibrary.GetProperty("Items", Any)!
                    .GetValue(null)!;
                int floatBefore = flItems.Count;
                Call(floatingLibrary, "Initialize", configPath);

                ContextMenu? fMenu = EnsureMenuOf(panel, TileButtonOf(panel, ids[2]));
                string FloatHeader()
                {
                    if (fMenu == null) return "";
                    if (fMenu.PlacementTarget == null)
                        fMenu.PlacementTarget = TileButtonOf(panel, ids[2]);
                    fMenu.IsOpen = true;
                    Pump(panel, 80);
                    string header = fMenu.Items.OfType<MenuItem>()
                        .FirstOrDefault(i => (i.Tag as string) == "floatToggle")?.Header as string ?? "";
                    fMenu.IsOpen = false;
                    Pump(panel, 80);
                    return header;
                }

                string initial = FloatHeader();
                Check("②d 起始磁贴菜单显示悬浮此动作", initial == "悬浮此动作", initial);

                Call(floatingManager, "FloatGroup", group);
                Check("②d 分组悬浮建出悬浮项", flItems.Count == floatBefore + 1,
                    $"{floatBefore} → {flItems.Count}");
                string floated = FloatHeader();
                Check("②d 分组悬浮后磁贴菜单显示取消悬浮", floated == "取消悬浮", floated);

                string? floatId = null;
                foreach (object? entry in flItems)
                {
                    if (entry?.GetType().GetProperty("Members", Any)?.GetValue(entry)
                        is not System.Collections.IEnumerable members) continue;
                    foreach (object? member in members)
                    {
                        if (member?.GetType().GetProperty("ActionId", Any)?.GetValue(member) as string != ids[2])
                            continue;
                        floatId = entry.GetType().GetProperty("Id", Any)?.GetValue(entry) as string;
                    }
                }
                Check("②d 找到刚建的分组悬浮项", floatId != null, floatId ?? "（没有）");
                if (floatId != null) Call(floatingManager, "Close", floatId);

                Check("②d 取消分组悬浮后悬浮库不含该动作",
                    !(bool)Call(floatingLibrary, "IsFloating", ids[2])!, "仍标记为悬浮");
                string afterClose = FloatHeader();
                Check("②d 取消分组悬浮后磁贴菜单回到悬浮此动作",
                    afterClose == "悬浮此动作", afterClose);
                if (flItems.Count > floatBefore) Call(floatingManager, "CloseAll");

                // ---- ②e 悬浮分组右键「方向」全局记忆：切竖向 → 重载 → 另一分组也竖向；切回横向 → 重载仍横向 ----
                Type floatingMenus = Lt.GetType("LTools.Features.Floating.FloatingMenus", true)!;
                var otherGroup = new PanelGroupDto
                {
                    Id = "g-direction-other",
                    Name = "方向记忆另一组",
                    Actions = new List<string> { ids[1], ids[2] },
                };
                object? FindFloatItem()
                {
                    foreach (object? entry in flItems)
                    {
                        if (entry?.GetType().GetProperty("Members", Any)?.GetValue(entry)
                            is not System.Collections.IEnumerable members) continue;
                        foreach (object? member in members)
                        {
                            if (member?.GetType().GetProperty("ActionId", Any)?.GetValue(member) as string == ids[2])
                                return entry;
                        }
                    }
                    return null;
                }
                bool VerticalOf(object entry) =>
                    (bool)entry.GetType().GetProperty("Vertical", Any)!.GetValue(entry)!;
                string IdOf(object entry) =>
                    (string)entry.GetType().GetProperty("Id", Any)!.GetValue(entry)!;
                MenuItem? DirectionItem(object entry, string header)
                {
                    var menu = (ContextMenu)Call(floatingMenus, "Build", entry)!;
                    return menu.Items.OfType<MenuItem>()
                        .FirstOrDefault(m => (m.Header as string) == "方向")?
                        .Items.OfType<MenuItem>()
                        .FirstOrDefault(m => (m.Header as string) == header);
                }
                void Click(MenuItem item)
                {
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Pump(panel, 80);
                }
                string FloatGroupAgain(PanelGroupDto target)
                {
                    Call(floatingManager, "FloatGroup", target);
                    object entry = FindFloatItem()!;
                    return IdOf(entry);
                }

                string dirItem1 = FloatGroupAgain(group);
                object item1 = FindFloatItem()!;
                Check("②e 新悬浮分组默认横向", !VerticalOf(item1), "Vertical=true");
                MenuItem? horizontal1 = DirectionItem(item1, "横向一排");
                MenuItem? vertical1 = DirectionItem(item1, "竖向一列");
                Check("②e 方向菜单勾选与当前方向一致",
                    horizontal1?.IsChecked == true && vertical1?.IsChecked == false,
                    $"横={horizontal1?.IsChecked} 竖={vertical1?.IsChecked}");
                if (vertical1 != null) Click(vertical1);
                Check("②e 点竖向一列后分组变竖向", VerticalOf(item1), "仍是横向");
                MenuItem? checkedAfter = DirectionItem(item1, "竖向一列");
                Check("②e 切竖向后菜单重新勾选竖向", checkedAfter?.IsChecked == true,
                    $"竖={checkedAfter?.IsChecked}");

                Call(floatingManager, "Close", dirItem1);
                Call(floatingLibrary, "Initialize", configPath);
                string dirItem2 = FloatGroupAgain(otherGroup);
                object item2 = FindFloatItem()!;
                Check("②e 关闭并重载偏好后另一分组也按全局记忆竖向", VerticalOf(item2), "变成横向");
                MenuItem? horizontal2 = DirectionItem(item2, "横向一排");
                if (horizontal2 != null) Click(horizontal2);
                Check("②e 切回横向", !VerticalOf(item2), "仍是竖向");

                Call(floatingManager, "Close", dirItem2);
                Call(floatingLibrary, "Initialize", configPath);
                string dirItem3 = FloatGroupAgain(group);
                object item3 = FindFloatItem()!;
                Check("②e 横向记忆重载后任一悬浮分组为横向", !VerticalOf(item3), "变成竖向");
                Call(floatingManager, "Close", dirItem3);
            }

            // ---- ③ 真鼠标：源窗口 → 网格中间，停住并来回抖，期间采样占位 ----
            string file = Path.Combine(root, "拖我.txt");
            File.WriteAllText(file, "panel-drag");

            Button tile = Tiles(grid)[Math.Min(2, Tiles(grid).Count - 1)];
            Point to = tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2));

            FieldInfo holeField = panelType.GetField("_dropHole", Any)!;
            int samples = 0, attached = 0;
            bool sampling = false;

            var sampler = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(5) };
            sampler.Tick += (_, _) =>
            {
                if (!sampling) return;
                samples++;
                if (holeField.GetValue(panel) is FrameworkElement { Parent: not null }) attached++;
            };
            sampler.Start();

            int before = group.Actions.Count;
            DragDropEffects effect = DragOnce(file, to,
                onHold: () => sampling = true,
                onDone: () => sampling = false,
                panel);
            sampler.Stop();

            double ratio = samples == 0 ? 0 : (double)attached / samples;
            Check("拖动期间采到样本", samples >= 20, $"样本 {samples}");
            Check("拖停在网格上时占位一直挂着（不再一明一灭）", ratio >= 0.95,
                $"挂着 {attached}/{samples} = {ratio:P0}");
            Check("松手后文件落成动作", group.Actions.Count == before + 1,
                $"{before} → {group.Actions.Count}，源返回 {effect}");

            // ---- ④ 拖到面板上再拖走（不松手在面板上）：占位要收掉，动作不加 ----
            int afterDrop = group.Actions.Count;
            Point away = new(40, 300);
            DragOnce(file, to, onHold: null, onDone: null, panel, cancelTo: away);
            Pump(panel, 400);

            Check("拖走（不在面板上松手）不建动作", group.Actions.Count == afterDrop,
                $"{afterDrop} → {group.Actions.Count}");
            Check("拖走后占位收掉", holeField.GetValue(panel) == null,
                holeField.GetValue(panel) == null ? "" : "占位还在");

            // ---- ⑤ 钉住 = 工具盘（2026-11-26）：点动作 / 右键编辑都不收，只有主动关闭才关 ----
            // 让控制器认识这扇窗（正式链路里由 SuperPanel.Show 建窗）。
            Type controller = Lt.GetType("LTools.Features.SuperPanel", true)!;
            controller.GetField("_window", Any)!.SetValue(null, panel);

            panelType.GetMethod("SetPinned", Any)!.Invoke(panel, new object[] { true });
            Pump(panel);
            Check("钉住：进入工具盘态", (bool)Get(controller, "IsPinned")!);

            panelType.GetMethod("RequestEscape", Any)!.Invoke(panel, null);
            Pump(panel);
            Check("钉住：Esc 不收面板", panel.IsVisible && (bool)Get(controller, "IsOpen")!);

            Call(controller, "CloseAfterUse");   // 执行动作 / 草稿那一下
            Pump(panel);
            Check("钉住：用完即收不收面板", panel.IsVisible && (bool)Get(controller, "IsOpen")!);

            var aside = (IDisposable)Call(controller, "StepAside")!;   // 右键「编辑动作…」
            Pump(panel);
            Check("钉住：开编辑器前面板让开（隐藏但没关）",
                !panel.IsVisible && (bool)Get(controller, "IsOpen")!);
            aside.Dispose();
            Pump(panel);
            Check("钉住：编辑器关掉后自己回来", panel.IsVisible && (bool)Get(controller, "IsOpen")!);

            // 统一功能闸门：钉住不关面板，非模态编辑器拿面板当 Owner；关面板时摘 Owner / 取消置顶。
            Call(controller, "CloseForFeature");
            Pump(panel);
            Check("钉住：功能入口统一闸门不收面板", panel.IsVisible && (bool)Get(controller, "IsOpen")!);
            var featureOwner = (Window?)Call(controller, "TakeFeatureOwner");
            Check("钉住：二级窗口拿面板当 Owner", ReferenceEquals(featureOwner, panel));

            var adopted = new Window { ShowInTaskbar = false };
            bool adoptedOk = (bool)Call(controller, "AdoptWindow", adopted)!;
            Check("钉住：二级窗口挂到面板并跟随置顶",
                adoptedOk && ReferenceEquals(adopted.Owner, panel) && adopted.Topmost);
            Call(controller, "ReleaseAdoptedWindows");
            Check("关面板：二级窗口摘 Owner 并恢复非置顶",
                adopted.Owner == null && !adopted.Topmost);

            Call(controller, "HideForRecording");
            Pump(panel);
            Check("钉住：录制前临时隐藏不关面板", !panel.IsVisible && (bool)Get(controller, "IsOpen")!);
            Call(controller, "RestoreAfterRecording");
            Pump(panel);
            Check("钉住：录制结束恢复面板", panel.IsVisible && (bool)Get(controller, "IsOpen")!);

            panelType.GetMethod("SetPinned", Any)!.Invoke(panel, new object[] { false });
            Pump(panel);
            var aside2 = (IDisposable)Call(controller, "StepAside")!;
            Pump(panel);
            Check("未钉住：开编辑器前面板照旧关掉",
                !panel.IsVisible && !(bool)Get(controller, "IsOpen")!);
            aside2.Dispose();

            // 未钉住对照：统一功能闸门照旧先关面板，拿 Owner 返回 null。
            panel.Show();
            Pump(panel);
            controller.GetField("_window", Any)!.SetValue(null, panel);
            var ownerUnpinned = (Window?)Call(controller, "TakeFeatureOwner");
            Pump(panel);
            Check("未钉住：功能入口先关面板且不交 Owner",
                ownerUnpinned == null && !panel.IsVisible && !(bool)Get(controller, "IsOpen")!);

            // ---- ⑥ 真右键菜单：多级菜单往回走不能被关掉（2026-11-26 用户报）----
            panel = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
            panel.WindowStartupLocation = WindowStartupLocation.Manual;
            var warmShow2 = System.Diagnostics.Stopwatch.StartNew();
            panel.Show();
            // 靠左上摆：三级菜单要往右下展开，别让屏幕右边缘把 popup 夹住（鼠标会被夹到锥外）
            panel.Left = 60;
            panel.Top = 60;
            panel.Width = 700;
            panel.Height = 500;
            Pump(panel, 300);
            warmShow2.Stop();
            Console.WriteLine($"TIMING second show={warmShow2.ElapsedMilliseconds}ms");

            var groups = (Panel)panelType.GetField("GlobalGroups", Any)!.GetValue(panel)!;
            var block = groups.Children.OfType<StackPanel>().FirstOrDefault();
            var title = block?.Children.OfType<TextBlock>().FirstOrDefault();
            Check("⑥ 前置：面板有分组标题", title != null);
            if (title != null)
            {
                RClick(Center(title));
                Pump(panel, 400);

                var menu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(panel);
                Check("⑥ 右键弹出了分组菜单", menu is { IsOpen: true });
                if (menu is { IsOpen: true })
                {
                    // ⑧ 菜单结构：右键不再有「从文件 / 文件夹创建动作」，换成「新建简单动作 ▸」。
                    var simple = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "新建简单动作");
                    Check("⑧ 菜单里有「新建简单动作 ▸」", simple != null);
                    Check("⑧ 菜单里有「新建组合动作…」",
                        menu.Items.OfType<MenuItem>().Any(m => m.Header as string == "新建组合动作"));
                    Check("⑧ 菜单里没有「从文件创建动作…」",
                        !menu.Items.OfType<MenuItem>().Any(m => (m.Header as string)?.StartsWith("从文件") == true));
                    Check("⑧ 菜单里没有「从文件夹创建动作…」",
                        !menu.Items.OfType<MenuItem>().Any(m => (m.Header as string)?.StartsWith("从文件夹") == true));
                    Check("⑧ 分组菜单不再有钉住 / 面板设置 / 关闭面板",
                        !menu.Items.OfType<MenuItem>().Any(m => m.Header as string is "钉住面板" or "面板设置" or "关闭面板"),
                        string.Join(" / ", menu.Items.OfType<MenuItem>().Select(m => m.Header)));
                    Check("⑧ 分组菜单末项不是多余分隔线",
                        menu.Items.Count > 0 && menu.Items[^1] is not Separator);
                    Check("⑧ 分组菜单保留跨区域移动 / 合并三项",
                        new[] { "移动到场景", "合并到分组", "合并到场景" }
                            .All(h => menu.Items.OfType<MenuItem>().Any(m => m.Header as string == h)));
                    Check("⑧ 右键菜单不再用省略号",
                        menu.Items.OfType<MenuItem>().All(m => !(m.Header as string ?? "").EndsWith("…", StringComparison.Ordinal)));
                    var deleteGroup = menu.Items.OfType<MenuItem>()
                        .FirstOrDefault(m => (m.Header as string)?.StartsWith("删除", StringComparison.Ordinal) == true);
                    Check("⑧ 删除项用红色菜单样式",
                        deleteGroup?.Style == panel.TryFindResource("MenuItemDanger") as Style);
                    var pickGroup = menu.Items.OfType<MenuItem>()
                        .FirstOrDefault(m => (m.Header as string) == "从动作组添加");
                    Check("⑥ 分组菜单含「从动作组添加」子菜单", pickGroup != null);
                    Check("⑥「从动作组添加」列出动作组与数量",
                        pickGroup?.Items.OfType<MenuItem>()
                            .Any(i => (i.Header as string) == "冒烟组（2）") == true,
                        string.Join(" / ", pickGroup?.Items.OfType<MenuItem>()
                            .Select(i => i.Header) ?? Array.Empty<object?>()));

                    if (simple != null)
                    {
                        var names = simple.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
                        Check("⑧ 简单动作子菜单有七项", names.Count == 7, string.Join(" / ", names));
                        foreach (string expected in new[]
                                 { "打开文件", "打开文件夹", "启动程序", "打开网址", "键鼠回放", "运行命令", "模拟按键" })
                            Check($"⑧ 简单动作含「{expected}」", names.Contains(expected));
                    }

                    var top = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "常用功能");
                    var other = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "LTools 功能");
                    Check("⑥ 菜单里有「常用功能」子菜单", top != null);

                    // 「LTools 功能」不再一页平铺 29 项：按模块再分一层（2026-12-01）
                    Check("⑥ 菜单里有「LTools 功能」子菜单", other != null);
                    if (other != null)
                    {
                        var cats = other.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
                        Check("⑥「LTools 功能」按模块分七类",
                            string.Join(",", cats) == "面板与窗口,截图,贴图,图片工具,画布与历史,录制与指南,系统",
                            string.Join(" / ", cats));

                        int total = other.Items.OfType<MenuItem>().Sum(m => m.Items.Count);
                        Check("⑥ 七类合起来还是全部功能（34 项）", total == 34, total.ToString());

                        var shot = other.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "截图");
                        Check("⑥「截图」一类 10 项", shot?.Items.Count == 10, $"{(shot?.Items.Count ?? -1)}");
                        Check("⑥「截图」里第一条是「延时截图」",
                            shot?.Items.OfType<MenuItem>().FirstOrDefault()?.Header as string == "延时截图");
                    }
                    if (top != null)
                    {
                        MoveTo(Center(Rect(top)));
                        Pump(panel, 350);
                        Check("⑥ 悬停一级项展开二级", top.IsSubmenuOpen, $"top.sub={top.IsSubmenuOpen}");

                        var mid = top.Items.OfType<MenuItem>().FirstOrDefault();
                        Check("⑥ 二级有分类项", mid != null);
                        if (mid != null)
                        {
                            MoveTo(Center(Rect(mid)));
                            Pump(panel, 350);
                            Check("⑥ 悬停二级项展开三级", mid.IsSubmenuOpen && top.IsSubmenuOpen,
                                $"top.sub={top.IsSubmenuOpen} mid.sub={mid.IsSubmenuOpen}");

                            // 在三级菜单里停 700ms（> WPF 的 400ms + MenuFx 的 260ms）：
                            // 一级项的收起计时器到点时指针还在它的后代菜单里，整支不许被收。
                            if (mid.Template?.FindName("PART_Popup", mid) is Popup { Child: FrameworkElement three })
                            {
                                MoveTo(Center(Rect(three)));
                                Pump(panel, 700);
                                Check("⑥ 三级菜单里停 700ms：整支仍在",
                                    menu.IsOpen && top.IsSubmenuOpen && mid.IsSubmenuOpen,
                                    $"menu={menu.IsOpen} top.sub={top.IsSubmenuOpen} mid.sub={mid.IsSubmenuOpen}");
                            }

                            // 三级 → 二级（慢慢往回走）
                            if (mid.Template?.FindName("PART_Popup", mid) is Popup { Child: FrameworkElement leafPopup })
                            {
                                MoveTo(Center(Rect(leafPopup)));
                                Pump(panel, 250);
                                var leafRect = Rect(leafPopup);
                                var midRect = Rect(mid);
                                // 回程从**两边中心**走（不是左上角）：沿菜单的通道，别贴着菜单上边缘
                                Point from = Center(leafRect), toward = Center(midRect);
                                for (int i = 1; i <= 10; i++)
                                {
                                    MoveTo(new Point(
                                        from.X + (toward.X - from.X) * i / 10.0,
                                        from.Y + (toward.Y - from.Y) * i / 10.0));
                                    Pump(panel, 40);
                                }
                                Pump(panel, 350);
                                Check("⑥ 三级回二级：整份菜单仍在", menu.IsOpen, $"menu.IsOpen={menu.IsOpen}");
                                Check("⑥ 三级回二级：二级仍展开", mid.IsSubmenuOpen && top.IsSubmenuOpen,
                                    $"top.sub={top.IsSubmenuOpen} mid.sub={mid.IsSubmenuOpen}");

                                // 二级 → 一级（回到同一个父项）
                                var topRect = Rect(top);
                                from = Center(midRect);
                                toward = Center(topRect);
                                for (int i = 1; i <= 10; i++)
                                {
                                    MoveTo(new Point(
                                        from.X + (toward.X - from.X) * i / 10.0,
                                        from.Y + (toward.Y - from.Y) * i / 10.0));
                                    Pump(panel, 40);
                                }
                                Pump(panel, 400);
                                Check("⑥ 二级回一级：整份菜单仍在", menu.IsOpen, $"menu.IsOpen={menu.IsOpen}");
                                Check("⑥ 二级回一级：一级子菜单仍开", top.IsSubmenuOpen,
                                    $"top.sub={top.IsSubmenuOpen} mid.sub={mid.IsSubmenuOpen}");
                            }
                        }

                        // ⑦ 用户 2026-11-26 报的精确路径：指针停在二级「剪贴板」上（开着三级），
                        //    往根菜单里的「新建组合动作」斜着走（左下，会穿过二级菜单左边缘与两个 popup
                        //    之间的空隙），整个右键菜单不许关。
                        var clip = top.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "剪贴板");
                        var newAction = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "新建组合动作");
                        Check("⑦ 菜单里有「剪贴板」与「新建组合动作」", clip != null && newAction != null);
                        if (clip != null && newAction != null)
                        {
                            MoveTo(Center(Rect(top)));
                            Pump(panel, 350);
                            MoveTo(Center(Rect(clip)));
                            Pump(panel, 400);
                            Check("⑦ 前置：剪贴板的三级开着", clip.IsSubmenuOpen,
                                $"clip.sub={clip.IsSubmenuOpen} top.sub={top.IsSubmenuOpen}");

                            Point a = Center(Rect(clip)), b = Center(Rect(newAction));
                            for (int i = 1; i <= 14; i++)
                            {
                                MoveTo(new Point(a.X + (b.X - a.X) * i / 14.0,
                                                 a.Y + (b.Y - a.Y) * i / 14.0));
                                Pump(panel, 40);
                                if (!menu.IsOpen)
                                {
                                    Console.WriteLine($"]] closed at step {i}");
                                    break;
                                }
                            }
                            Pump(panel, 350);
                            Check("⑦ 剪贴板 → 新建组合动作：整份菜单仍在", menu.IsOpen,
                                $"menu.IsOpen={menu.IsOpen} top.sub={top.IsSubmenuOpen} clip.sub={clip.IsSubmenuOpen}");
                        }
                    }

                    menu.IsOpen = false;
                    Pump(panel, 150);
                }

                // ⑥c 从动作组添加：点动作组并入目标分组末尾（去重），动作组保持不变。
                var secondBlock = groups.Children.OfType<StackPanel>()
                    .FirstOrDefault(b => ReferenceEquals(b.Tag, secondGroup));
                var secondTitle = secondBlock?.Children.OfType<TextBlock>().FirstOrDefault();
                Check("⑥c 第二组标题可用于右键", secondTitle != null);
                if (secondTitle != null)
                {
                    RClick(Center(secondTitle));
                    Pump(panel, 400);
                    var secondMenu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(panel);
                    var pick = secondMenu?.Items.OfType<MenuItem>()
                        .FirstOrDefault(m => (m.Header as string) == "从动作组添加");
                    var leaf = pick?.Items.OfType<MenuItem>()
                        .FirstOrDefault(i => (i.Header as string) == "冒烟组（2）");
                    Check("⑥c 第二组右键含动作组入口", leaf != null);
                    if (leaf != null)
                    {
                        leaf.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        Pump(panel, 500);
                    }
                    if (secondMenu != null) secondMenu.IsOpen = false;
                    Pump(panel, 150);
                }
                Check("⑥c 从动作组添加并入第二组末尾且去重",
                    secondGroup.Actions.SequenceEqual(new[] { ids[0], ids[1], ids[2] }),
                    string.Join(",", secondGroup.Actions));
                var visibleToasts = Application.Current.Windows.OfType<Window>()
                    .Where(w => w.GetType().Name == "ToastWindow" && w.IsVisible)
                    .Select(w => (w.FindName("MessageText") as TextBlock)?.Text ?? "")
                    .ToList();
                Check("⑥c Toast 汇报并入数量与跳过数",
                    visibleToasts.Contains("已从动作组「冒烟组」并入 2 个动作，跳过重复 0 个"),
                    string.Join(" | ", visibleToasts));
                secondGroup.Actions.Clear();
                secondGroup.Actions.Add(ids[0]);
                Call(panels, "Save");
                panelType.GetMethod("RebuildAll", Any)?.Invoke(panel, null);
                Pump(panel, 250);

                // ⑥d 场景标签菜单「添加动作组到场景 ▸」：末尾新建同名分组并写入引用。
                var sceneMenu = (ContextMenu)panelType.GetMethod("BuildGlobalSceneMenu", Any)!
                    .Invoke(panel, new object?[] { config.Global.Scenes[0] })!;
                var addSceneRoot = sceneMenu.Items.OfType<MenuItem>()
                    .FirstOrDefault(m => (m.Header as string) == "添加动作组到场景");
                var addSceneLeaf = addSceneRoot?.Items.OfType<MenuItem>()
                    .FirstOrDefault(i => (i.Header as string) == "冒烟组（2）");
                Check("⑥d 场景标签菜单含「添加动作组到场景」与动作组", addSceneLeaf != null);
                if (addSceneLeaf != null)
                {
                    addSceneLeaf.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Pump(panel, 500);
                }
                PanelGroupDto? addedSceneGroup = config.Global.Scenes[0].Groups
                    .FirstOrDefault(g => g.Name == "冒烟组");
                Check("⑥d 添加到场景：末尾新建同名分组并写入 2 个动作",
                    addedSceneGroup != null && ReferenceEquals(config.Global.Scenes[0].Groups[^1], addedSceneGroup)
                    && addedSceneGroup.Actions.SequenceEqual(new[] { ids[1], ids[2] }),
                    addedSceneGroup == null ? "(没建组)" : string.Join(",", addedSceneGroup.Actions));
                var visibleToasts2 = Application.Current.Windows.OfType<Window>()
                    .Where(w => w.GetType().Name == "ToastWindow" && w.IsVisible)
                    .Select(w => (w.FindName("MessageText") as TextBlock)?.Text ?? "")
                    .ToList();
                string expectedAddToast =
                    $"已将动作组「冒烟组」添加到「{config.Global.Scenes[0].Name}」：新建分组「冒烟组」，添加 2 个动作";
                Check("⑥d Toast 汇报添加到场景",
                    visibleToasts2.Contains(expectedAddToast),
                    string.Join(" | ", visibleToasts2));
                config.Global.Scenes[0].Groups.RemoveAll(g => g.Name == "冒烟组");
                Call(panels, "Save");
                panelType.GetMethod("RebuildAll", Any)?.Invoke(panel, null);
                Pump(panel, 250);

                // 空白处菜单与标题栏空白：三项面板命令已移除；标题栏 / 左栏空白右键直接不弹空菜单。
                panelType.GetMethod("ShowZoneMenu", Any)!.Invoke(panel, new object?[] { true, null });
                Pump(panel, 220);
                var blankZoneMenu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(panel);
                Check("⑧ 空白处右键弹出区菜单", blankZoneMenu is { IsOpen: true });
                if (blankZoneMenu != null)
                {
                    Check("⑧ 空白处菜单不再有钉住 / 面板设置 / 关闭面板",
                        !blankZoneMenu.Items.OfType<MenuItem>().Any(m => m.Header as string is "钉住面板" or "面板设置" or "关闭面板"),
                        string.Join(" / ", blankZoneMenu.Items.OfType<MenuItem>().Select(m => m.Header)));
                    Check("⑧ 空白处菜单末项不是多余分隔线",
                        blankZoneMenu.Items.Count > 0 && blankZoneMenu.Items[^1] is not Separator);
                    Check("⑧ 空白处菜单不再有新建分组 / 在设置中管理",
                        !blankZoneMenu.Items.OfType<MenuItem>().Any(m => m.Header as string is "新建分组" or "在设置中管理"));
                    Check("⑧ 空白处菜单含「从动作组添加」",
                        blankZoneMenu.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "从动作组添加"));
                    blankZoneMenu.IsOpen = false;
                    Pump(panel, 180);
                }

                Point blankTitle = panel.PointToScreen(new Point(44 + 150, 18));
                RClick(blankTitle);
                Pump(panel, 260);
                var titleMenu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(panel);
                Check("⑧ 标题栏空白右键不弹空菜单", titleMenu == null,
                    titleMenu == null ? "" : "仍开着菜单");

                // ⑨ 点「编辑」：菜单必须真的收起来之后才让面板让开 / 开编辑器。
                //    真实鼠标点击时 WPF 先在 PreviewClick 里把 IsOpen 置 false，再抛 Click；
                //    那会儿 Popup 还在淡出，不能拿 IsOpen 当「已经收好」，
                //    否则面板先消失、右键菜单还留在屏幕上慢慢收（用户 2026-12-06 报）。
                var quick = (ContextMenu)panelType.GetMethod("NewTrackedMenu", Any)!.Invoke(panel, null)!;
                bool invoked = false;
                var order = new List<string>();
                panelType.GetMethod("AddMenuItem", Any)!.Invoke(panel, new object?[]
                    { quick, "编辑", (Action)(() => { invoked = true; order.Add("action"); }), false, null, null });
                quick.Closed += (_, _) => order.Add("closed");
                quick.PlacementTarget = panel;
                quick.IsOpen = true;
                Pump(panel, 150);
                Check("⑨ 测试菜单已打开", quick.IsOpen);
                if (quick.Items[0] is MenuItem quickItem)
                {
                    quick.IsOpen = false;   // 复现 WPF 真实顺序：Click 之前 IsOpen 已经 false
                    quickItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, quickItem));
                    Pump(panel, 400);
                    Check("⑨ 点菜单后菜单已关", !quick.IsOpen, $"menu.IsOpen={quick.IsOpen}");
                    Check("⑨ 菜单关掉后才执行命令", invoked);
                    Check("⑨ 执行顺序：菜单 Closed 先于命令",
                        order.SequenceEqual(new[] { "closed", "action" }),
                        string.Join(" → ", order));
                }
            }

            // ---- ⑫ 左栏「内置功能」页：列的是宿主侧会开窗口 / 一眼看出结果的那几组，点一行就打开 ----
            var featuresPane = (FrameworkElement)panelType.GetField("FeaturesPane", Any)!.GetValue(panel)!;
            var actionsPane = (FrameworkElement)panelType.GetField("ActionsPane", Any)!.GetValue(panel)!;
            var navFeatures = (Button)panelType.GetField("NavFeaturesBtn", Any)!.GetValue(panel)!;
            var featuresList = (Panel)panelType.GetField("FeaturesList", Any)!.GetValue(panel)!;

            string RowName(Button row) => ((Grid)row.Content).Children.OfType<StackPanel>().First()
                .Children.OfType<TextBlock>().First().Text;

            Check("⑫ 内置功能页默认是收起的", featuresPane.Visibility == Visibility.Collapsed);

            panelType.GetMethod("NavFeatures_Click", Any)!
                .Invoke(panel, new object?[] { navFeatures, new RoutedEventArgs() });
            Pump(panel, 250);

            var rows = featuresList.Children.OfType<Button>().ToList();
            Check("⑫ 点左栏「内置功能」切到第三页",
                featuresPane.Visibility == Visibility.Visible
                && actionsPane.Visibility == Visibility.Collapsed
                && navFeatures.Tag as string == "Selected",
                $"pane={featuresPane.Visibility} actions={actionsPane.Visibility} tag={navFeatures.Tag}");

            Check("⑫ 功能页 13 行入口", rows.Count == 13, rows.Count.ToString());
            Check("⑫ 顺序按页面清单（第一行是采集历史）", rows.Count > 0 && RowName(rows[0]) == "采集历史",
                rows.Count > 0 ? RowName(rows[0]) : "(空)");
            Check("⑫ 每行都写了名称与说明",
                rows.All(r => RowName(r).Length > 0
                    && ((Grid)r.Content).Children.OfType<StackPanel>().First().Children.OfType<TextBlock>().Count() == 2));
            Check("⑫ 功能页按分组插小标题",
                featuresList.Children.OfType<TextBlock>().Any(t => t.Text == "画布与历史")
                && featuresList.Children.OfType<TextBlock>().Any(t => t.Text == "图片工具")
                && featuresList.Children.OfType<TextBlock>().Any(t => t.Text == "录屏"));
            Check("⑫ 图片编辑 / 切图 / 拼图 / 录屏 都在页上",
                new[] { "图片编辑", "切图", "拼图", "录屏" }
                    .All(name => rows.Any(r => RowName(r) == name)),
                string.Join(",", rows.Select(RowName)));

            SaveShot(panel, Path.Combine(Path.GetTempPath(), "opencode", "panel-drag-smoke", "panel-features.png"));

            panelType.GetMethod("ShowActionsPage", Any)!.Invoke(panel, null);
            Pump(panel, 250);
            Check("⑫ 回动作面板：功能页收起、左栏选中态还回去",
                featuresPane.Visibility == Visibility.Collapsed
                && actionsPane.Visibility == Visibility.Visible
                && navFeatures.Tag == null);

            // ---- ⑨ 简单动作表单：七种预设都能建出完整表单（不弹模态）----
            Type simpleActions = Lt.GetType("LTools.Features.Panel.SimpleActions", true)!;
            Type dialogType = Lt.GetType("LTools.Views.SimpleActionDialog", true)!;
            var catalog = ((System.Collections.IEnumerable)simpleActions.GetField("Catalog", Any)!.GetValue(null)!)
                .Cast<object>().ToList();
            Check("⑨ 简单动作目录有七项", catalog.Count == 7, catalog.Count.ToString());
            foreach (object kind in catalog)
            {
                string name = (string)kind.GetType().GetProperty("Name")!.GetValue(kind)!;
                object dlg = dialogType.GetConstructors(Any).Single()
                    .Invoke(new object?[] { kind, null });
                var window = (Window)dlg;
                var form = window.FindName("FormHost") as StackPanel;
                var convert = window.FindName("ConvertBtn") as Button;
                Check($"⑨ 「{name}」表单建得出来", form is { Children.Count: >= 2 },
                    form == null ? "FormHost=null" : $"rows={form.Children.Count}");
                Check($"⑨ 「{name}」新建时不显示「转换为组合动作」",
                    convert is { Visibility: Visibility.Collapsed });
                Check($"⑨ 「{name}」标题是新建简单动作",
                    window.Title.StartsWith("新建简单动作", StringComparison.Ordinal), window.Title);
                window.Close();
            }

            // ⑨ 表单 → 结果：填了路径就能读出名称与参数（不弹模态，直接调 TryBuild）
            object openFile = catalog.Single(k =>
                (string)k.GetType().GetProperty("Name")!.GetValue(k)! == "打开文件");
            object openDialog = dialogType.GetConstructors(Any).Single()
                .Invoke(new object?[] { openFile, null });
            var openWindow = (Window)openDialog;
            var pathBox = (TextBox)openWindow.GetType().GetField("_text", Any)!.GetValue(openWindow)!;
            pathBox.Text = @"C:\Work\季度报表.xlsx";
            object? edit = openWindow.GetType().GetMethod("TryBuild", Any)!
                .Invoke(openWindow, new object?[] { true, false });
            Check("⑨ 打开文件：表单读得出结果", edit != null);
            if (edit != null)
            {
                Check("⑨ 打开文件：名称取文件名",
                    (string)edit.GetType().GetProperty("Name")!.GetValue(edit)! == "季度报表");
                var values = (Dictionary<string, string>)edit.GetType().GetProperty("Values")!.GetValue(edit)!;
                Check("⑨ 打开文件：path 读得回来",
                    values.TryGetValue("path", out string? path) && path == @"C:\Work\季度报表.xlsx",
                    values.TryGetValue("path", out string? pathValue) ? pathValue : "(没有 path)");
                Check("⑨ 打开文件：普通确定不转换",
                    (bool)edit.GetType().GetProperty("Convert")!.GetValue(edit)! == false);
            }
            openWindow.Close();

            // ⑨ 键鼠回放同样是简单动作：表单里是「数据行 + 回放参数」，读值原样带回
            {
                object replayKind = catalog.Single(k =>
                    (string)k.GetType().GetProperty("Name")!.GetValue(k)! == "键鼠回放");
                var macroData = new MacroData
                {
                    DurationMs = 1200,
                    DesktopWidth = 1920,
                    DesktopHeight = 1080,
                    Events = { new MacroEvent { TimeMs = 0, Kind = MacroEventKind.KeyDown, Vk = 0x41 } },
                };
                var macroProgram = new ActionProgram { Name = "录制 12-02 10:30" };
                macroProgram.Steps.Add(Step.Of("input.macro")
                    .WithText("data", macroData.Serialize())
                    .With("speed", StepArg.FromNumber(2))
                    .With("loops", StepArg.FromNumber(3))
                    .With("gapMs", StepArg.FromNumber(250))
                    .With("countdownMs", StepArg.FromNumber(500))
                    .WithText("content", "keyboard"));
                var macroAction = new ActionDto
                {
                    Id = "a-macro",
                    Name = "录制 12-02 10:30",
                    SimpleKind = "replayMacro",
                    Program = macroProgram,
                };

                object macroDialog = dialogType.GetConstructors(Any).Single()
                    .Invoke(new object?[] { replayKind, macroAction });
                var macroWindow = (Window)macroDialog;
                var macroForm = macroWindow.FindName("FormHost") as StackPanel;
                Check("⑨ 键鼠回放表单建得出来", macroForm is { Children.Count: >= 6 },
                    macroForm == null ? "FormHost=null" : $"rows={macroForm.Children.Count}");

                object? picker = macroWindow.GetType().GetField("_macroData", Any)!.GetValue(macroWindow);
                Check("⑨ 键鼠回放有数据行", picker != null);
                Check("⑨ 数据行读出录好的那段",
                    picker?.GetType().GetProperty("Data")?.GetValue(picker) as string == macroData.Serialize());

                object? macroEdit = macroWindow.GetType().GetMethod("TryBuild", Any)!
                    .Invoke(macroWindow, new object?[] { true, false });
                Check("⑨ 键鼠回放：读得出结果", macroEdit != null);
                if (macroEdit != null)
                {
                    var macroValues = (Dictionary<string, string>)macroEdit.GetType()
                        .GetProperty("Values")!.GetValue(macroEdit)!;
                    Check("⑨ 数据原样（含换行）", macroValues["data"] == macroData.Serialize());
                    Check("⑨ 回放参数原样", macroValues["speed"] == "2" && macroValues["loops"] == "3"
                        && macroValues["gapMs"] == "250" && macroValues["countdownMs"] == "500"
                        && macroValues["content"] == "keyboard");
                }
                macroWindow.Close();
            }

            // ⑩ 完整创建：表单结果 → AddSimple → 动作进分组 + 落盘（不经过模态框）
            if (edit != null)
            {
                Type ops = Lt.GetType("LTools.Features.Panel.PanelActionOps", true)!;
                var add = ops.GetMethods(Any).First(m => m.Name == "AddSimple"
                    && m.GetParameters().Length == 4
                    && m.GetParameters()[1].ParameterType == typeof(PanelGroupDto));
                int beforeCount = group.Actions.Count;
                ActionDto? created = (ActionDto?)add.Invoke(null,
                    new object?[] { null, group, openFile, edit });
                Check("⑩ 简单动作建得出来", created != null && created.SimpleKind == "openFile",
                    created?.SimpleKind ?? "null");
                if (created != null)
                {
                    Check("⑩ 动作进了分组", group.Actions.Count == beforeCount + 1 && group.Actions.Contains(created.Id));
                    Check("⑩ 动作体是一步「打开文件」",
                        created.Program is { Steps.Count: 1 } && created.Program.Steps[0].Unit == "file" &&
                        created.Program.Steps[0].In.TryGetValue("operation", out StepArg? op) &&
                        op.Literal.AsText() == "open");
                    string actionFile = Path.Combine(root, "actions", created.Id, "action.json");
                    Check("⑩ 动作落盘（actions/<id>/action.json）", File.Exists(actionFile), actionFile);
                }
            }

            // ⑩b 非默认分组空白处右键新建动作：按几何归属该分组，新动作进它、默认组不新增（回归 2026-12-27）
            {
                panelType.GetMethod("ShowActionsPage", Any)!.Invoke(panel, null);
                Pump(panel, 220);
                panel.Activate();
                Pump(panel, 80);

                var rightClickGlobalHost = (StackPanel)panel.FindName("GlobalGroups")!;
                StackPanel? secondBlock = rightClickGlobalHost.Children.OfType<StackPanel>()
                    .FirstOrDefault(b => (b.Tag as PanelGroupDto)?.Id == secondGroup.Id);
                TileGridPanel? secondGrid = secondBlock?.Children.OfType<TileGridPanel>().FirstOrDefault();
                Check("⑩b 第二个分组已渲染出网格", secondGrid != null && secondGrid.ActualWidth > 100,
                    secondGrid == null ? "没找到第二个分组网格" : $"{secondGrid.ActualWidth:F0}x{secondGrid.ActualHeight:F0}");
                if (secondGrid != null)
                {
                    // 选网格右侧空白（只有一个磁贴，右侧大片空白没有背景，旧 InputHitTest 会穿透到 ScrollViewer）。
                    Point local = new(secondGrid.ActualWidth - 16, Math.Min(28, secondGrid.ActualHeight / 2));
                    Point inPanel = secondGrid.TranslatePoint(local, panel);
                    object? hit = panelType.GetMethod("GroupAt", Any)!.Invoke(panel, new object[] { inPanel });
                    Check("⑩b 分组空白处 GroupAt 返回该分组（不是 null / 默认组）",
                        hit is PanelGroupDto resolved && resolved.Id == secondGroup.Id,
                        hit is PanelGroupDto g ? g.Id : "null");

                    int defaultBefore = group.Actions.Count;
                    int secondBefore = secondGroup.Actions.Count;
                    Point screen = panel.PointToScreen(inPanel);
                    RClick(screen);
                    Pump(panel, 320);
                    var zoneMenu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(panel);
                    Check("⑩b 第二组空白处右键弹出区菜单", zoneMenu is { IsOpen: true });
                    if (zoneMenu is { IsOpen: true })
                    {
                        var newActionItem = zoneMenu.Items.OfType<MenuItem>()
                            .FirstOrDefault(m => m.Header as string == "新建组合动作");
                        Check("⑩b 区菜单有「新建组合动作」", newActionItem != null);
                        newActionItem?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        Pump(panel, 350);

                        Type editorType = Lt.GetType("LTools.Views.ActionEditorWindow", true)!;
                        Window? editor = null;
                        for (int i = 0; i < 40 && editor == null; i++)
                        {
                            editor = Application.Current.Windows.OfType<Window>()
                                .FirstOrDefault(w => w.GetType() == editorType && w.IsVisible);
                            if (editor == null) Pump(panel, 50);
                        }
                        Check("⑩b 点新建后打开动作编辑器", editor != null);
                        if (editor != null)
                        {
                            var nameBox = (TextBox)editorType.GetField("NameBox", Any)!.GetValue(editor)!;
                            nameBox.Text = "第二组右键新建";
                            editor.UpdateLayout();
                            editorType.GetMethod("Ok_Click", Any)!.Invoke(editor, new object[] { editor, new RoutedEventArgs() });
                            Pump(panel, 380);
                        }

                        Type actionRegistryType = Lt.GetType("LTools.Features.ActionRegistry", true)!;
                        var allActions = ((System.Collections.IEnumerable)actionRegistryType
                                .GetProperty("All", Any)!.GetValue(null)!)
                            .Cast<ActionDto>().ToList();
                        ActionDto? created = allActions.FirstOrDefault(a => a.Name == "第二组右键新建");
                        Check("⑩b 新动作进了第二个分组", created != null && secondGroup.Actions.Contains(created.Id),
                            created == null ? "动作没建出来" : $"second={secondGroup.Actions.Count}");
                        Check("⑩b 默认分组没有新增动作", group.Actions.Count == defaultBefore
                            && (created == null || !group.Actions.Contains(created.Id)),
                            $"before={defaultBefore} after={group.Actions.Count}");
                        Check("⑩b 第二组只多了一个引用", secondGroup.Actions.Count == secondBefore + 1);

                        if (created != null)
                        {
                            PanelConfig? diskPanel = AppConfig.Load(configPath).Panel;
                            PanelGroupDto? diskSecond = diskPanel?.Global.Scenes
                                .SelectMany(s => s.Groups)
                                .FirstOrDefault(g => g.Id == secondGroup.Id);
                            PanelGroupDto? diskDefault = diskPanel?.Global.Scenes
                                .SelectMany(s => s.Groups)
                                .FirstOrDefault(g => g.Id == group.Id);
                            Check("⑩b 落盘后新动作在第二组、不在默认组",
                                diskSecond?.Actions.Contains(created.Id) == true
                                && diskDefault?.Actions.Contains(created.Id) != true);
                        }
                    }
                }
            }
            // ---- ⑪ 未配置提示：宿主里的面板（_preview 恒为 true）也必须显示 ----
            // 回归 2026-11-28 的 bug：BuildContext 原来写成 `!_preview && …`，面板只活在宿主里，
            // 于是「尚未为 X 添加专用设置」那条永远不显示，设置里「重新显示未配置提示」点了也没反应。
            var appRole = Lt.GetType("LTools.Core.AppRole", true)!;
            Call(appRole, "MarkUiHost");
            Check("⑪ 以宿主身份跑（面板 = 只读预览）", (bool)Get(appRole, "IsUiHost")!);

            var fgType = Lt.GetType("LTools.Native.ForegroundApp", true)!;
            object fg = fgType.GetConstructors(Any)[0].Invoke(new object?[]
            {
                IntPtr.Zero, @"C:\smoke\noscene.exe", "noscene.exe", "冒烟窗口", "SmokeWnd",
            });

            config.HintDismissed = false;
            Call(panels, "Save");

            Window OpenHintPanel()
            {
                var window = (Window)Activator.CreateInstance(panelType, Any, null,
                    new object?[] { fg, 0, 0 }, null)!;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Show();
                Pump(window);
                return window;
            }

            Window hintPanel = OpenHintPanel();
            var hintBar = (FrameworkElement?)hintPanel.FindName("ContextHintBar");
            var hintText = (TextBlock?)hintPanel.FindName("ContextHintText");
            Check("⑪ 未配置提示条显示出来", hintBar?.Visibility == Visibility.Visible,
                hintBar?.Visibility.ToString() ?? "null");
            Check("⑪ 文案带程序名", hintText?.Text == "尚未为“noscene”添加专用设置", hintText?.Text ?? "null");

            var dismiss = (Button?)hintPanel.FindName("HintDismissButton");
            dismiss!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(hintPanel);
            Check("⑪ 点关闭后立刻收起", hintBar!.Visibility == Visibility.Collapsed,
                hintBar.Visibility.ToString());
            Check("⑪ 关闭写进配置", config.HintDismissed);
            Check("⑪ 关闭落盘 panel.json",
                File.ReadAllText(Path.Combine(root, "configs", "panel.json")).Contains("\"HintDismissed\": true"));
            hintPanel.Close();
            Pump(null, 100);

            // 设置里「重新显示未配置提示」= 置回 false 再保存 → 下次开面板又能看到
            config.HintDismissed = false;
            Call(panels, "Save");
            Window reopened = OpenHintPanel();
            var barAgain = (FrameworkElement?)reopened.FindName("ContextHintBar");
            Check("⑪ 重置后重新打开又能看到", barAgain?.Visibility == Visibility.Visible,
                barAgain?.Visibility.ToString() ?? "null");

            // ---- ⑫ 新建动作后待命窗口必须重建（Current 引用不变、内容原地变了） ----
            // 回归 2026-12-05 的 bug：新建组合动作后 tile 不出现，重启才正常。
            TileGridPanel? gridBefore = FindGrid(reopened);
            int tilesBefore = gridBefore == null ? -1 : Tiles(gridBefore).Count;
            group.Actions.Add(ids[0]);   // 同一动作再放一颗磁贴：结构与 tile 数都要跟着变
            Call(panels, "Save");   // 只动内存内容：引用没换，版本号要换
            panelType.GetMethod("Adopt", Any)!.Invoke(reopened, new object?[] { fg, 0, 0 });
            Pump(reopened);
            TileGridPanel? gridAfter = FindGrid(reopened);
            Check("⑫ 新建动作后重建磁贴（不用重启）",
                gridAfter != null && Tiles(gridAfter).Count == tilesBefore + 1,
                gridAfter == null ? "没找到网格" : $"{tilesBefore} → {Tiles(gridAfter).Count}");

            // ---- ⑬ 换前台程序后「尚未为 X 添加专用设置」要跟着换 ----
            // 回归 2026-12-05 的 bug：只记启动后第一次唤起的进程，后续不再更新。
            object fg2 = fgType.GetConstructors(Any)[0].Invoke(new object?[]
            {
                IntPtr.Zero, @"C:\smoke\noscene2.exe", "noscene2.exe", "冒烟窗口2", "SmokeWnd2",
            });
            panelType.GetMethod("Adopt", Any)!.Invoke(reopened, new object?[] { fg2, 0, 0 });
            Pump(reopened);
            var bar2 = (FrameworkElement?)reopened.FindName("ContextHintBar");
            var text2 = (TextBlock?)reopened.FindName("ContextHintText");
            Check("⑬ 换程序后提示跟着换", bar2?.Visibility == Visibility.Visible
                && text2?.Text == "尚未为“noscene2”添加专用设置",
                text2?.Text ?? "null");

            // ---- ⑭ 分组末尾不再有「添加」格（只保留动作磁贴；添加入口走右键菜单 / 面板管理 / 拖入） ----
            TileGridPanel? reopenedGrid = FindGrid(reopened);
            Check("⑭ 分组末尾没有「添加」格",
                reopenedGrid != null
                && reopenedGrid.Children.OfType<Button>().All(b => b.Tag?.GetType().GetProperty("ActionId")?.GetValue(b.Tag) is string),
                reopenedGrid == null ? "没找到网格" : reopenedGrid.Children.OfType<Button>().Count().ToString());

            // ---- ⑮ 磁贴右键「绑定热键」/「自动触发」：真弹对话框，真写盘，真进匹配表 ----
            // 钩子忽略注入事件（键盘 / 鼠标都一样），所以「真按一次」验不了；这里断言绑定进了
            // HotkeyRegistry.Entries —— 键盘钩子就是按这份表逐条命中的，进了它就是按一下就生效。
            // 截图给的是真对话框（RenderTargetBitmap 画的这扇窗，不是拼图）。
            string shots = Path.Combine(Path.GetTempPath(), "opencode", "panel-entry-smoke");
            Type hotkeyDialogType = Lt.GetType("LTools.Views.HotkeyEditDialog", true)!;
            Type triggerDialogType = Lt.GetType("LTools.Views.TriggerRuleEditDialog", true)!;
            Type confirmDialogType = Lt.GetType("LTools.Views.ConfirmDialog", true)!;
            Type hotkeyOpsType = Lt.GetType("LTools.Features.HotkeyOps", true)!;
            string tileAction = ids[2];
            ContextMenu? entryMenu = EnsureMenuOf(reopened, TileButtonOf(reopened, tileAction));
            Check("⑮ 磁贴挂了右键菜单", entryMenu != null);

            // 面板先收起来：正式链路里 StepAside 会把面板让开，对话框才不被置顶面板挡住。
            reopened.Close();
            Pump(null, 120);

            if (entryMenu != null)
            {
                bool bound = OpenAndDrive(hotkeyDialogType, () => ClickMenuEntry(entryMenu, "绑定热键"),
                    dialog =>
                    {
                        var actionBox = (TextBox)dialog.FindName("ActionBox");
                        Check("⑮ 录入框预填了这块磁贴的动作", actionBox.Text == "冒烟动作 3", actionBox.Text);
                        Check("⑮ 新绑定没有预填组合键", ChordOf(hotkeyDialogType, dialog).Length == 0,
                            ChordOf(hotkeyDialogType, dialog));
                        SaveShot(dialog, Path.Combine(shots, "hotkey-dialog.png"));

                        FeedChord(hotkeyDialogType, dialog, Key.CapsLock, Key.H);
                        Check("⑮ 录到 CapsLock+H", ChordOf(hotkeyDialogType, dialog) == "capslock+h",
                            ChordOf(hotkeyDialogType, dialog));
                        ClickDialog(hotkeyDialogType, dialog, "Ok_Click");
                    });
                Check("⑮ 右键「绑定热键」弹出了录入框并点了确定", bound);

                var hotkeys = AppConfig.Load(configPath).Hotkeys!;
                var mine = hotkeys.Groups.FirstOrDefault(g => g.Name == "我的热键");
                Check("⑮ 新绑定落「我的热键」组（组不存在就建）", mine != null);
                Check("⑮ 组里只有这一条", mine?.Bindings.Count == 1, mine?.Bindings.Count.ToString());
                Check("⑮ 组合键与动作写对了",
                    mine?.Bindings.FirstOrDefault()?.Chord == "capslock+h"
                    && mine?.Bindings.FirstOrDefault()?.ActionId == tileAction,
                    mine?.Bindings.FirstOrDefault() is { } b ? b.Chord + " → " + b.ActionId : "(空)");
                Check("⑮ 绑定进了运行期匹配表（键盘钩子按这一份命中）",
                    LiveHotkeyCount(tileAction) == 1, LiveHotkeyCount(tileAction).ToString());

                // ⑯ 再绑一次：动作已有绑定 → 回填原来那条，改完条数不增。
                bool rebound = OpenAndDrive(hotkeyDialogType, () => ClickMenuEntry(entryMenu, "绑定热键"),
                    dialog =>
                    {
                        Check("⑯ 再绑一次：录入框回填原来那条",
                            ChordOf(hotkeyDialogType, dialog) == "capslock+h", ChordOf(hotkeyDialogType, dialog));
                        FeedChord(hotkeyDialogType, dialog, Key.CapsLock, Key.F9);
                        ClickDialog(hotkeyDialogType, dialog, "Ok_Click");
                    });
                Check("⑯ 改绑的对话框走完了", rebound);

                hotkeys = AppConfig.Load(configPath).Hotkeys!;
                int forAction = hotkeys.Groups.SelectMany(g => g.Bindings).Count(b => b.ActionId == tileAction);
                Check("⑯ 改的是原来那条（条数不增）", forAction == 1, forAction.ToString());
                Check("⑯ 组合键换成了新的",
                    hotkeys.Groups.SelectMany(g => g.Bindings).First(b => b.ActionId == tileAction).Chord
                    == "capslock+f9");

                // ⑰ 同键冲突：另一条绑定占住 CapsLock+F10，再给这个动作录同一个键 → 先确认，取消不写盘。
                hotkeyOpsType.GetMethod("Save", Any)!.Invoke(null, new object?[]
                {
                    configPath, new HotkeyBinding { Chord = "capslock+f10", ActionId = ids[3] }, null,
                });

                string? conflictText = null;
                bool conflictCancelled = false;
                bool conflictDriven = OpenAndDrive(hotkeyDialogType, () => ClickMenuEntry(entryMenu, "绑定热键"),
                    dialog =>
                    {
                        // 确认框是点「确定」之后才弹的第二层模态：先挂监看，再喂键点确定。
                        var guard = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background,
                            (_, _) => { }, Dispatcher.CurrentDispatcher);
                        DateTime guardDeadline = DateTime.UtcNow.AddMilliseconds(3000);
                        guard.Tick += (_, _) =>
                        {
                            Window? confirm = Application.Current.Windows.OfType<Window>()
                                .FirstOrDefault(w => w.GetType() == confirmDialogType && w.IsVisible);
                            if (confirm == null)
                            {
                                if (DateTime.UtcNow > guardDeadline) guard.Stop();
                                return;
                            }

                            guard.Stop();
                            conflictText = ((TextBlock)confirm.FindName("MessageText")).Text;
                            SaveShot(confirm, Path.Combine(shots, "conflict-confirm.png"));
                            ((Button)confirm.FindName("CancelBtn"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            conflictCancelled = true;
                        };
                        guard.Start();

                        FeedChord(hotkeyDialogType, dialog, Key.CapsLock, Key.F10);
                        ClickDialog(hotkeyDialogType, dialog, "Ok_Click");
                        guard.Stop();

                        Check("⑰ 冲突里选「取消」后录入框还开着", dialog.IsVisible);
                        ClickDialog(hotkeyDialogType, dialog, "Cancel_Click");
                    });

                Check("⑰ 同键冲突先弹确认框", conflictDriven && conflictCancelled);
                Check("⑰ 确认框写明被谁占用（冒烟动作 4）",
                    conflictText?.Contains("冒烟动作 4", StringComparison.Ordinal) == true, conflictText ?? "(没弹)");
                Check("⑰ 确认框问「仍然保存」",
                    conflictText?.Contains("仍然保存", StringComparison.Ordinal) == true, conflictText ?? "(没弹)");

                hotkeys = AppConfig.Load(configPath).Hotkeys!;
                int total = hotkeys.Groups.SelectMany(g => g.Bindings)
                    .Count(b => b.Chord is "capslock+f9" or "capslock+f10");
                Check("⑰ 取消后没有多出第三条（这条动作仍是 CapsLock+F9）", total == 2, total.ToString());
                Check("⑰ 取消后组合键没变",
                    hotkeys.Groups.SelectMany(g => g.Bindings).First(b => b.ActionId == tileAction).Chord
                    == "capslock+f9");

                // ⑱ 自动触发预填（2026-12-14 用户改主意）：前台真实记事本 → 进程条件已填 notepad.exe、
                //    事件固定「窗口切换」、其余字段留空；预填值可改，保存后写进 triggers.json。
                Type fgCaptureType = Lt.GetType("LTools.Native.ForegroundApp", true)!;
                object? CaptureForeground() => fgCaptureType.GetMethod("Capture", Any)!.Invoke(null, null);
                string ExeNameOf(object? app) => (string?)app?.GetType().GetProperty("ExeName")!.GetValue(app) ?? "";
                string ClassOf(object? app) => (string?)app?.GetType().GetProperty("ClassName")!.GetValue(app) ?? "";

                System.Diagnostics.Process? notepad = null;
                IntPtr notepadHwnd = IntPtr.Zero;
                try
                {
                    System.Diagnostics.Process.Start("notepad.exe");
                    DateTime wait = DateTime.UtcNow.AddSeconds(10);
                    while (notepad == null && DateTime.UtcNow < wait)
                    {
                        // Win11 的记事本是打包应用：启动器进程很快就退，窗口在另一个 notepad 进程上，
                        // 所以按进程名找那个「有主窗口」的，而不是盯着 Process.Start 返回的那个。
                        foreach (System.Diagnostics.Process candidate in
                                 System.Diagnostics.Process.GetProcessesByName("notepad"))
                        {
                            if (candidate.MainWindowHandle == IntPtr.Zero) { candidate.Dispose(); continue; }
                            notepad = candidate;
                            notepadHwnd = candidate.MainWindowHandle;
                            break;
                        }
                        if (notepad == null) Pump(null, 150);
                    }
                    Check("⑱ 记事本窗口建出来了", notepadHwnd != IntPtr.Zero, notepadHwnd.ToString("X"));

                    if (notepadHwnd != IntPtr.Zero)
                    {
                        Type windowActionType = Lt.GetType("LTools.Features.WindowAction", true)!;
                        windowActionType.GetMethod("ActivateNoWait", Any)!
                            .Invoke(null, new object?[] { notepadHwnd });
                        Pump(null, 400);

                        // 前台是否稳定：右键菜单本身会不会把前台挪走（探针菜单，不点任何项）。
                        object? beforeMenu = CaptureForeground();
                        var probeMenu = new ContextMenu
                        {
                            Placement = PlacementMode.AbsolutePoint,
                            HorizontalOffset = 240,
                            VerticalOffset = 240,
                        };
                        probeMenu.Items.Add(new MenuItem { Header = "探针" });
                        probeMenu.IsOpen = true;
                        Pump(null, 250);
                        object? duringMenu = CaptureForeground();
                        probeMenu.IsOpen = false;
                        Pump(null, 150);
                        object? afterMenu = CaptureForeground();
                        Console.WriteLine($"PROBE foreground before={ExeNameOf(beforeMenu)} "
                            + $"menuOpen={ExeNameOf(duringMenu)}({ClassOf(duringMenu)}) after={ExeNameOf(afterMenu)}");

                        // 唤起面板时记录的那份（正式链路由 SuperPanel.Adopt 写入）：菜单抢前台时用它兜底。
                        panelType.GetField("_foreground", Any)!.SetValue(reopened,
                            fgCaptureType.GetMethod("FromHandle", Any)!.Invoke(null, new object?[] { notepadHwnd }));

                        bool prefilled = OpenAndDrive(triggerDialogType, () => ClickMenuEntry(entryMenu, "自动触发"),
                            dialog =>
                            {
                                var actionBox = (TextBox)dialog.FindName("ActionBox");
                                var kindBox = (ComboBox)dialog.FindName("KindBox");
                                var eventTypeBox = (ComboBox)dialog.FindName("EventTypeBox");
                                var host = (StackPanel)dialog.FindName("ParamsHost");
                                TextBox? processBox = ParamBox(host, "进程名");
                                string title = ParamBox(host, "窗口标题")?.Text ?? "";
                                string className = ParamBox(host, "窗口类名")?.Text ?? "";

                                Check("⑱ 目标动作预填成这块磁贴的动作", actionBox.Text == "冒烟动作 3", actionBox.Text);
                                Check("⑱ 触发方式固定「事件」",
                                    (kindBox.SelectedItem as ComboBoxItem)?.Tag as string == "event",
                                    (kindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "(空)");
                                Check("⑱ 事件类型固定「窗口切换」",
                                    (eventTypeBox.SelectedItem as ComboBoxItem)?.Tag as string == "window.foreground",
                                    (eventTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "(空)");
                                Check("⑱ 进程条件 = 前台窗口的进程名",
                                    string.Equals(processBox?.Text, "notepad.exe", StringComparison.OrdinalIgnoreCase),
                                    processBox?.Text ?? "(没有这一行)");
                                Check("⑱ 预填值可改（不是只读展示）",
                                    processBox is { IsReadOnly: false, IsEnabled: true },
                                    processBox == null ? "(没有)" : $"ReadOnly={processBox.IsReadOnly} Enabled={processBox.IsEnabled}");
                                Check("⑱ 其余条件留空（窗口标题 / 窗口类名）", title == "" && className == "",
                                    (title.Length == 0 ? "(空)" : title) + " / " + (className.Length == 0 ? "(空)" : className));
                                Check("⑱ 说明留空", ((TextBox)dialog.FindName("NoteBox")).Text == "",
                                    ((TextBox)dialog.FindName("NoteBox")).Text);

                                Pump(dialog, 150);
                                SaveShot(dialog, Path.Combine(shots, "trigger-prefill-notepad.png"));
                                ClickDialog(triggerDialogType, dialog, "Ok_Click");
                            });
                        Check("⑱ 预填后直接能保存", prefilled);

                        var triggers = AppConfig.Load(configPath).Triggers!;
                        Check("⑱ 规则写进去了（1 条）", triggers.Rules.Count == 1, triggers.Rules.Count.ToString());
                        Check("⑱ 目标动作 = 磁贴的动作", triggers.Rules.FirstOrDefault()?.ActionRef == tileAction,
                            triggers.Rules.FirstOrDefault()?.ActionRef ?? "(空)");
                        Check("⑱ 落盘的进程条件 = notepad.exe",
                            string.Equals(triggers.Rules.FirstOrDefault()?.Params?.GetValueOrDefault("process"),
                                "notepad.exe", StringComparison.OrdinalIgnoreCase),
                            triggers.Rules.FirstOrDefault()?.Params?.GetValueOrDefault("process") ?? "(空)");
                        Check("⑱ 落盘的事件 = 窗口切换",
                            triggers.Rules.FirstOrDefault()?.EventType == "window.foreground",
                            triggers.Rules.FirstOrDefault()?.EventType ?? "(空)");
                    }
                }
                finally
                {
                    try { if (notepad is { HasExited: false }) notepad.Kill(); } catch { /* 已经退了 */ }
                    Pump(null, 200);
                }

                // ⑲ 前台是桌面（唤起面板时记的也是桌面）：不预填；没有条件保存被拒；手填一条能存。
                {
                    object desktopApp = fgCaptureType.GetConstructors(Any)[0].Invoke(new object?[]
                    {
                        IntPtr.Zero, @"C:\Windows\explorer.exe", "explorer.exe", "", "Progman",
                    });
                    panelType.GetField("_foreground", Any)!.SetValue(reopened, desktopApp);

                    // 实时前台做成不可用：自己的探针窗口拿前台（正式链路里是面板 / 菜单）。
                    Window ownProbe = new()
                    {
                        Width = 220,
                        Height = 120,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = 380,
                        Top = 420,
                    };
                    ownProbe.Show();
                    ownProbe.Activate();
                    Pump(ownProbe, 250);
                    object? liveNow = CaptureForeground();
                    Console.WriteLine($"PROBE desktop case foreground={ExeNameOf(liveNow)}({ClassOf(liveNow)})");

                    bool emptyDriven = OpenAndDrive(triggerDialogType, () => ClickMenuEntry(entryMenu, "自动触发"),
                        dialog =>
                        {
                            var eventTypeBox = (ComboBox)dialog.FindName("EventTypeBox");
                            var errorText = (TextBlock)dialog.FindName("ErrorText");
                            var host = (StackPanel)dialog.FindName("ParamsHost");
                            TextBox? processBox = ParamBox(host, "进程名");
                            string title = ParamBox(host, "窗口标题")?.Text ?? "";
                            string className = ParamBox(host, "窗口类名")?.Text ?? "";

                            Check("⑲ 桌面为前台：进程条件留空", (processBox?.Text ?? "") == "",
                                processBox?.Text ?? "(没有这一行)");
                            Check("⑲ 桌面为前台：窗口标题 / 类名也留空", title == "" && className == "",
                                (title.Length == 0 ? "(空)" : title) + " / " + (className.Length == 0 ? "(空)" : className));
                            Check("⑲ 事件仍固定「窗口切换」",
                                (eventTypeBox.SelectedItem as ComboBoxItem)?.Tag as string == "window.foreground",
                                (eventTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "(空)");

                            ClickDialog(triggerDialogType, dialog, "Ok_Click");
                            Check("⑲ 没有条件：保存被拒", errorText.Visibility == Visibility.Visible, errorText.Text);
                            Check("⑲ 保存被拒时对话框不关", dialog.IsVisible);
                            Pump(dialog, 120);
                            SaveShot(dialog, Path.Combine(shots, "trigger-prefill-empty.png"));

                            // 空值也能手填：填一条进程条件后保存成功（门槛在看条件，不在预填）。
                            if (processBox != null) processBox.Text = "chrome.exe";
                            ClickDialog(triggerDialogType, dialog, "Ok_Click");
                        });
                    Check("⑲ 手填一条窗口条件后保存成功", emptyDriven);

                    var triggers2 = AppConfig.Load(configPath).Triggers!;
                    Check("⑲ 第二条规则也落在同一个动作上",
                        triggers2.Rules.Count == 2 && triggers2.Rules[1].ActionRef == tileAction,
                        triggers2.Rules.Count.ToString());
                    Check("⑲ 手填的进程条件原样落盘",
                        triggers2.Rules.Count == 2
                        && triggers2.Rules[1].Params?.GetValueOrDefault("process") == "chrome.exe",
                        triggers2.Rules.ElementAtOrDefault(1)?.Params?.GetValueOrDefault("process") ?? "(空)");

                    ownProbe.Close();
                    Pump(null, 120);
                }
            }

            reopened.Close();
            Pump(null, 100);

            // ---- ⑳ P2：拖磁贴边缘自动滚动 + 同区跨场景悬停切换 / 标签落点（真窗口 + 真鼠标）----
            var dragIds = new List<string>();
            for (int i = 0; i < 72; i++)
            {
                var action = new ActionDto { Name = $"P2 拖拽动作 {i:00}", Icon = "app" };
                Call(store, "AddAction", action);
                dragIds.Add(action.Id);
            }
            Call(store, "Save");

            var run = (PanelConfig)Get(panels, "Current")!;
            run.Preferences.Width = 760;
            run.Preferences.Height = 620;
            run.Preferences.ShowGroupTitles = true;
            run.Preferences.CompactTiles = false;
            run.Global.Scenes.Clear();
            run.Context.Scenes.Clear();
            run.Context.Common.Clear();

            PanelGroupDto MakeGroup(string id, string name, IEnumerable<string> actions) =>
                new() { Id = id, Name = name, Actions = actions.ToList() };

            var sceneA = new PanelSceneDto
            {
                Id = "sA",
                Name = "场景甲",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    MakeGroup("gA1", "甲一", dragIds.Skip(0).Take(5)),
                    MakeGroup("gA2", "甲二", dragIds.Skip(5).Take(5)),
                    MakeGroup("gA3", "甲三", dragIds.Skip(10).Take(5)),
                    MakeGroup("gA4", "甲四", dragIds.Skip(15).Take(5)),
                    MakeGroup("gA5", "甲五", dragIds.Skip(20).Take(5)),
                },
            };
            var sceneB = new PanelSceneDto
            {
                Id = "sB",
                Name = "场景乙",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    MakeGroup("gB1", "乙一", dragIds.Skip(25).Take(5)),
                },
            };
            run.Global.Scenes.Add(sceneA);
            run.Global.Scenes.Add(sceneB);
            run.Global.ActiveSceneId = "sA";
            run.Context.Common.Add(MakeGroup("cm", "常用", new[] { dragIds[67] }));
            run.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "cA",
                Name = "上下文甲",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    MakeGroup("gc1", "上下文一", dragIds.Skip(32).Take(8)),
                    MakeGroup("gc2", "上下文二", dragIds.Skip(40).Take(16)),
                    MakeGroup("gc3", "上下文三", dragIds.Skip(56).Take(8)),
                },
            });
            run.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "cB",
                Name = "上下文乙",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    MakeGroup("gcB1", "上下文乙一", dragIds.Skip(64).Take(3)),
                },
            });
            Call(panels, "Save");

            Window p2 = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
            p2.WindowStartupLocation = WindowStartupLocation.Manual;
            p2.Show();
            p2.Left = 80;
            p2.Top = 40;
            p2.Width = 760;
            p2.Height = 620;
            p2.Activate();
            Pump(p2, 260);

            var scroll = (ScrollViewer)p2.FindName("GlobalScroll")!;
            var contextScroll = (ScrollViewer)p2.FindName("ContextScroll")!;
            var ghost = (Canvas)p2.FindName("GhostLayer")!;
            var tabs = (StackPanel)p2.FindName("GlobalSceneTabs")!;
            var contextTabs = (StackPanel)p2.FindName("ContextSceneTabs")!;
            var globalHost = (StackPanel)p2.FindName("GlobalGroups")!;
            var contextHost = (StackPanel)p2.FindName("ContextGroups")!;
            scroll.ScrollToTop();
            p2.UpdateLayout();
            Pump(p2, 160);
            Check("⑳ 前置：全局区内容可滚动", scroll.ScrollableHeight > 80,
                $"scrollable={scroll.ScrollableHeight:F0}");

            Button? P2ZoneTileOf(StackPanel host, string groupId, string actionId)
            {
                StackPanel? block = host.Children.OfType<StackPanel>()
                    .FirstOrDefault(b => b.Tag is PanelGroupDto g && g.Id == groupId);
                TileGridPanel? tg = block?.Children.OfType<TileGridPanel>().FirstOrDefault();
                return tg == null ? null : Tiles(tg).FirstOrDefault(b =>
                    b.Tag?.GetType().GetProperty("ActionId")?.GetValue(b.Tag) as string == actionId);
            }

            TileGridPanel? P2GridOf(StackPanel host, string groupId)
            {
                StackPanel? block = host.Children.OfType<StackPanel>()
                    .FirstOrDefault(b => b.Tag is PanelGroupDto g && g.Id == groupId);
                return block?.Children.OfType<TileGridPanel>().FirstOrDefault();
            }

            Button? P2TileOf(string groupId, string actionId) => P2ZoneTileOf(globalHost, groupId, actionId);

            PanelGroupDto? P2Group(string sceneId, string groupId) =>
                ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                    .FirstOrDefault(s => s.Id == sceneId)?.Groups.FirstOrDefault(g => g.Id == groupId);

            PanelGroupDto? P2AnyGroup(string groupId) =>
                ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                    .Concat(((PanelConfig)Get(panels, "Current")!).Context.Scenes)
                    .SelectMany(s => s.Groups)
                    .Concat(((PanelConfig)Get(panels, "Current")!).Context.Common)
                    .FirstOrDefault(g => g.Id == groupId);

            Button? TabOf(StackPanel host, string key) =>
                host.Children.OfType<Button>().FirstOrDefault(b => b.CommandParameter as string == key);

            object? P2Field(string name) => panelType.GetField(name, Any)?.GetValue(p2);

            // 拖到滚动区下边缘 → 自动滚动；横向移出停；到底停；再落到下方分组，落点正确。
            Button? autoSource = P2TileOf("gA1", dragIds[0]);
            Check("⑳ 自动滚动源磁贴在", autoSource != null);
            if (autoSource != null)
            {
                Point from = Center(Rect(autoSource));
                Rect sr = Rect(scroll);
                Point mid = new(sr.Left + sr.Width * 0.55, sr.Top + sr.Height * 0.35);
                Point edge = new(sr.Left + sr.Width * 0.55, sr.Bottom - 16);
                MoveTo(from);
                Pump(p2, 120);
                MouseDown(p2);
                MoveSteps(p2, from, mid, steps: 12);
                Check("⑳ 拖动已进入起拖（幽灵在场）", ghost.Children.Count > 0,
                    ghost.Children.Count.ToString());

                double beforeWheel = scroll.VerticalOffset;
                mouse_event(Wheel, 0, 0, unchecked((uint)-120), (IntPtr)0x1234ABCD);
                Pump(p2, 220);
                double afterWheel = scroll.VerticalOffset;
                Check("⑳ 拖动中滚轮仍可滚动当前区", afterWheel > beforeWheel + 10,
                    $"offset {beforeWheel:F1} → {afterWheel:F1}");

                // 方案 A 手感（真实计时）：快扫 <220ms 不滚；停留 >=220ms 激活；120ms 渐加速；离开/移出/到底即停。
                scroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 80);
                Type dragMath = Lt.GetType("LTools.Views.Controls.DragScrollMath", true)!;
                double TargetSpeedPerFrame(double distance) => (double)dragMath
                    .GetMethod("TargetSpeedPerFrame", Any)!.Invoke(null, new object[] { distance })!;
                TileGridPanel? HoleGrid()
                {
                    foreach (StackPanel blk in globalHost.Children.OfType<StackPanel>())
                    {
                        TileGridPanel? g = blk.Children.OfType<TileGridPanel>().FirstOrDefault();
                        if (g != null && g.Children.OfType<System.Windows.Shapes.Rectangle>().Any()) return g;
                    }
                    return null;
                }

                Point outside = new(sr.Left - 14, edge.Y);
                double dpiScale = VisualTreeHelper.GetDpi(p2).DpiScaleY;
                double edgeDistanceDip = Math.Max(0, (sr.Bottom - edge.Y) / dpiScale);
                double expectedSpeed = TargetSpeedPerFrame(edgeDistanceDip) / 16.0 * 1000.0;

                // 1) 快扫：进入下边缘 130ms（<220ms）就离开，取消且不滚任何像素。
                double baseOffset = scroll.VerticalOffset;
                MoveTo(edge);
                Pump(p2, 130);
                double quickHold = scroll.VerticalOffset - baseOffset;
                MoveTo(mid);
                Pump(p2, 240);
                Check("⑳ 边缘快扫（停留不足 220ms）离开后不滚",
                    Math.Abs(quickHold) < 0.2 && Math.Abs(scroll.VerticalOffset - baseOffset) < 0.2,
                    $"入边130ms={quickHold:F2} 离开后={scroll.VerticalOffset - baseOffset:F2}");

                // 2) 停留 140ms 仍未滚；满 220ms 后激活并开始向下滚（小步轮询记下首次滚动时刻）。
                double enterOffset = scroll.VerticalOffset;
                MoveTo(edge);
                Pump(p2, 140);
                double wait140 = scroll.VerticalOffset - enterOffset;
                Check("⑳ 停留 140ms 未到 220ms 不滚",
                    Math.Abs(wait140) < 0.05, $"delta={wait140:F2}");
                var firstWatch = System.Diagnostics.Stopwatch.StartNew();
                while (scroll.VerticalOffset <= enterOffset + 0.02 && firstWatch.ElapsedMilliseconds < 600)
                    Pump(p2, 8);
                firstWatch.Stop();
                double activationWait = 140 + firstWatch.Elapsed.TotalMilliseconds;
                Check("⑳ 停留约 220ms 后激活并开始向下滚动",
                    scroll.VerticalOffset > enterOffset + 0.02 && activationWait >= 180 && activationWait <= 450,
                    $"start≈{activationWait:F0}ms delta={scroll.VerticalOffset - enterOffset:F2}");

                // 3) 渐加速：首次滚动后的早段速度明显低于稳定目标速度；稳定段符合深度二次曲线口径。
                double ramp0 = scroll.VerticalOffset;
                var rampWatch = System.Diagnostics.Stopwatch.StartNew();
                Pump(p2, 40);
                rampWatch.Stop();
                double rampSpeed = (scroll.VerticalOffset - ramp0) /
                                   Math.Max(1.0, rampWatch.Elapsed.TotalMilliseconds) * 1000.0;
                Pump(p2, 160);
                double sus0 = scroll.VerticalOffset;
                var susWatch = System.Diagnostics.Stopwatch.StartNew();
                Pump(p2, 180);
                susWatch.Stop();
                double susSpeed = (scroll.VerticalOffset - sus0) /
                                  Math.Max(1.0, susWatch.Elapsed.TotalMilliseconds) * 1000.0;
                Check("⑳ 激活后 120ms 渐加速：早段速度明显低于稳定速度",
                    rampSpeed > 0 && susSpeed > rampSpeed * 1.25,
                    $"ramp={rampSpeed:F0}px/s sustain={susSpeed:F0}px/s");
                Check("⑳ 稳定段速度符合二次缓起 + 贴边限速口径",
                    Math.Abs(susSpeed - expectedSpeed) <= expectedSpeed * 0.45,
                    $"actual={susSpeed:F0}px/s expected≈{expectedSpeed:F0}px/s dist={edgeDistanceDip:F1}DIP");

                TileGridPanel? holeGrid = HoleGrid();
                var holeRect = (holeGrid?.Children.OfType<System.Windows.Shapes.Rectangle>().FirstOrDefault() is { } holeFx)
                    ? Rect(holeFx)
                    : System.Windows.Rect.Empty;
                Rect viewport = Rect(scroll);
                Check("⑳ 自动滚动中占位随落点更新并留在可见视口",
                    holeGrid != null && !holeRect.IsEmpty
                    && holeRect.Bottom > viewport.Top - 16 && holeRect.Top < viewport.Bottom + 16,
                    $"hole={(holeGrid != null ? "有" : "无")} rect={holeRect} viewport={viewport}");

                // 4) 横向移出滚动区立即停并清状态。
                MoveTo(outside);
                Pump(p2, 120);
                double stoppedOut = scroll.VerticalOffset;
                Pump(p2, 320);
                Check("⑳ 横向移出滚动区立即停",
                    Math.Abs(scroll.VerticalOffset - stoppedOut) < 1.0,
                    $"{stoppedOut:F1} → {scroll.VerticalOffset:F1}");

                // 5) 再次进入需重新停留 220ms；随后滚到底并立即停。
                double reenterOffset = scroll.VerticalOffset;
                MoveTo(edge);
                Pump(p2, 100);
                double reenterWait = scroll.VerticalOffset - reenterOffset;
                Check("⑳ 重新进入边缘 100ms 未到 220ms 不滚",
                    Math.Abs(reenterWait) < 0.05, $"delta={reenterWait:F2}");
                for (int i = 0; i < 35 && scroll.VerticalOffset < scroll.ScrollableHeight - 1; i++)
                    Pump(p2, 100);
                double atBottom = scroll.VerticalOffset;
                Check("⑳ 滚到底部", atBottom >= scroll.ScrollableHeight - 1.5,
                    $"{atBottom:F1}/{scroll.ScrollableHeight:F1}");
                Pump(p2, 260);
                Check("⑳ 到底后自动停", Math.Abs(scroll.VerticalOffset - atBottom) < 1.0,
                    $"{atBottom:F1} → {scroll.VerticalOffset:F1}");

                Button? dropTile = P2TileOf("gA5", dragIds[20]);
                Check("⑳ 到底后底部目标分组可见可落", dropTile != null);
                if (dropTile != null)
                {
                    Point drop = Center(Rect(dropTile));
                    MoveSteps(p2, edge, drop, steps: 10);
                    MouseUp(p2);
                    Pump(p2, 320);
                }
            }

            Check("⑳ 自动滚动后落到目标分组末尾",
                P2Group("sA", "gA5")?.Actions.Contains(dragIds[0]) == true
                && P2Group("sA", "gA1")?.Actions.Contains(dragIds[0]) == false,
                $"gA1=[{string.Join(",", P2Group("sA", "gA1")?.Actions ?? new List<string>())}] " +
                $"gA5=[{string.Join(",", P2Group("sA", "gA5")?.Actions ?? new List<string>())}]");

            // 同区跨场景：拖到全局场景标签停留约 0.65s 自动切换，幽灵不断；在标签上松手落到该场景第一组末尾。
            scroll.ScrollToTop();
            p2.UpdateLayout();
            Pump(p2, 160);
            Button? tabB = tabs.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "sB");
            Button? crossSource = P2TileOf("gA1", dragIds[1]);
            Check("⑳ 全局场景标签带场景键 / 源磁贴在", tabB != null && crossSource != null);
            if (tabB != null && crossSource != null)
            {
                Point from = Center(Rect(crossSource));
                Point row = Center(Rect(tabB));
                MoveTo(from);
                Pump(p2, 100);
                MouseDown(p2);
                MoveSteps(p2, from, row, steps: 20);
                double hoverOffset = scroll.VerticalOffset;
                Pump(p2, 280);
                Check("⑳ 悬停不到 650ms 不切场景",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sA",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId);
                Check("⑳ 悬停标签时滚动区不误滚",
                    Math.Abs(scroll.VerticalOffset - hoverOffset) < 0.5,
                    $"{hoverOffset:F1} → {scroll.VerticalOffset:F1}");
                Pump(p2, 480);
                Check("⑳ 悬停约 650ms 切到场景乙",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sB",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId);
                Check("⑳ 切场景后拖动幽灵仍在", ghost.Children.Count > 0, ghost.Children.Count.ToString());
                Check("⑳ 标签重建后仍带场景键",
                    tabs.Children.OfType<Button>().Any(b => b.CommandParameter as string == "sB"));

                // 指针仍在目标标签上直接松手：SceneDropTarget 落到新场景第一组末尾。
                MouseUp(p2);
                Pump(p2, 340);
                Check("⑳ 标签上松手落到目标场景第一组末尾",
                    P2Group("sB", "gB1")?.Actions.Count > 0
                    && P2Group("sB", "gB1")!.Actions[^1] == dragIds[1]
                    && P2Group("sA", "gA1")?.Actions.Contains(dragIds[1]) == false,
                    $"gB1=[{string.Join(",", P2Group("sB", "gB1")?.Actions ?? new List<string>())}]");
                Check("⑳ 松手后幽灵清理", ghost.Children.Count == 0, ghost.Children.Count.ToString());
            }

            // Esc 取消：不到 650ms 取消后不再切场景、不移动。
            Button? escSource = P2TileOf("gB1", dragIds[25]);
            Button? tabA = tabs.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "sA");
            Check("⑳ Esc 测试前置（场景乙源磁贴 / 场景甲标签）", escSource != null && tabA != null);
            if (escSource != null && tabA != null)
            {
                Point from = Center(Rect(escSource));
                Point row = Center(Rect(tabA));
                MoveTo(from);
                Pump(p2, 100);
                MouseDown(p2);
                MoveSteps(p2, from, row, steps: 16);
                Pump(p2, 180);
                RaiseEscape(p2);
                Pump(p2, 180);
                Pump(p2, 600);   // Esc 后即使继续停留也不应再切
                Check("⑳ Esc 取消不切场景",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sB",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId);
                Check("⑳ Esc 取消不移动磁贴",
                    P2Group("sB", "gB1")?.Actions.Contains(dragIds[25]) == true);
                Check("⑳ Esc 取消后幽灵清理", ghost.Children.Count == 0, ghost.Children.Count.ToString());
            }

            // ---- ㉑ P4：跨区域拖磁贴（全局 ↔ 上下文 / 通用）+ 交叉区标签悬停切换 / 直落 / 自动滚动目标容器 ----
            {
                var p4Config = (PanelConfig)Get(panels, "Current")!;
                p4Config.Global.ActiveSceneId = "sA";
                Call(panels, "Save");
                scroll.ScrollToTop();
                panelType.GetMethod("RebuildAll", Any)!.Invoke(p2, null);
                Pump(p2, 220);
                contextScroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 160);

                Check("㉑ 前置：上下文通用网格在", P2GridOf(contextHost, "cm") != null);

                // a) 全局磁贴拖到上下文当前分组（通用）网格：占位 / 让位 / 落位，源分组移除。
                Button? globalToContext = P2ZoneTileOf(globalHost, "gA1", dragIds[2]);
                TileGridPanel? commonGrid = P2GridOf(contextHost, "cm");
                Check("㉑ 前置：全局源磁贴 / 上下文通用网格在",
                    globalToContext != null && commonGrid != null);
                if (globalToContext != null && commonGrid != null)
                {
                    Point from = Center(Rect(globalToContext));
                    Rect gr = Rect(commonGrid);
                    Point drop = new(gr.Right - 8, gr.Top + gr.Height / 2);
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, drop, steps: 16);
                    Check("㉑ 拖到另一区网格时幽灵仍在", ghost.Children.Count > 0, ghost.Children.Count.ToString());
                    MouseUp(p2);
                    Pump(p2, 320);
                }
                Check("㉑ 全局 → 上下文当前分组末尾落位",
                    string.Join(",", P2AnyGroup("cm")?.Actions ?? new List<string>()) == $"{dragIds[67]},{dragIds[2]}"
                    && P2AnyGroup("gA1")?.Actions.Contains(dragIds[2]) == false,
                    $"cm=[{string.Join(",", P2AnyGroup("cm")?.Actions ?? new List<string>())}] " +
                    $"gA1=[{string.Join(",", P2AnyGroup("gA1")?.Actions ?? new List<string>())}]");

                // b) 上下文磁贴直接落到另一区激活标签：落到该全局场景第一组末尾。
                Button? contextBack = P2ZoneTileOf(contextHost, "cm", dragIds[2]);
                Button? activeGlobalTab = TabOf(tabs, "sA");
                Check("㉑ 前置：上下文回拖源磁贴 / 全局激活标签在",
                    contextBack != null && activeGlobalTab != null);
                if (contextBack != null && activeGlobalTab != null)
                {
                    Point from = Center(Rect(contextBack));
                    Point tab = Center(Rect(activeGlobalTab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, tab, steps: 14);
                    MouseUp(p2);
                    Pump(p2, 320);
                }
                Check("㉑ 上下文 → 另一区激活标签落到全局第一组末尾",
                    P2AnyGroup("cm")?.Actions.SequenceEqual(new[] { dragIds[67] }) == true
                    && P2AnyGroup("gA1")?.Actions.LastOrDefault() == dragIds[2],
                    $"cm=[{string.Join(",", P2AnyGroup("cm")?.Actions ?? new List<string>())}] " +
                    $"gA1=[{string.Join(",", P2AnyGroup("gA1")?.Actions ?? new List<string>())}]");

                // c) 全局磁贴悬停上下文非激活场景标签 650ms：高亮 + 进度条、切换后幽灵与捕获保持，继续拖入新场景分组。
                scroll.ScrollToTop();
                contextScroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 120);
                Button? hoverCrossSource = P2ZoneTileOf(globalHost, "gA1", dragIds[3]);
                Button? cATab = TabOf(contextTabs, "cA");
                Check("㉑ 前置：全局源磁贴 / 上下文甲标签在", hoverCrossSource != null && cATab != null);
                if (hoverCrossSource != null && cATab != null)
                {
                    Point from = Center(Rect(hoverCrossSource));
                    Point row = Center(Rect(cATab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, row, steps: 18);
                    Pump(p2, 180);
                    Button? hoveredTab = TabOf(contextTabs, "cA");
                    Border? progress = (hoveredTab?.Content as Grid)?.Children.OfType<Border>()
                        .FirstOrDefault(b => b.Tag as string == "SceneHoverProgress");
                    Check("㉑ 悬停交叉区场景标签未到 650ms 不切换",
                        P2Field("_contextSceneId") == null,
                        P2Field("_contextSceneId")?.ToString() ?? "common");
                    Check("㉑ 悬停交叉区场景标签底色高亮",
                        ReferenceEquals(hoveredTab?.Background, p2.TryFindResource("HoverBgBrush")),
                        hoveredTab?.Background?.ToString() ?? "null");
                    Check("㉑ 悬停交叉区场景标签显示 2px 进度条",
                        progress is { Visibility: Visibility.Visible });
                    Check("㉑ 悬停交叉区标签时幽灵与鼠标捕获不断",
                        ghost.Children.Count > 0 && ReferenceEquals(Mouse.Captured, p2),
                        $"ghost={ghost.Children.Count} captured={(ReferenceEquals(Mouse.Captured, p2) ? "panel" : Mouse.Captured?.GetType().Name ?? "null")}");

                    Pump(p2, 540);
                    Check("㉑ 悬停约 650ms 切换到上下文场景甲",
                        P2Field("_contextSceneId") as string == "cA",
                        P2Field("_contextSceneId")?.ToString() ?? "common");
                    Check("㉑ 切换重建后幽灵与鼠标捕获保持",
                        ghost.Children.Count > 0 && ReferenceEquals(Mouse.Captured, p2),
                        $"ghost={ghost.Children.Count} captured={(ReferenceEquals(Mouse.Captured, p2) ? "panel" : Mouse.Captured?.GetType().Name ?? "null")}");
                    Check("㉑ 切换后上下文标签重建且激活新场景",
                        TabOf(contextTabs, "cA") != null && TabOf(contextTabs, "common") != null);

                    TileGridPanel? gc1Grid = P2GridOf(contextHost, "gc1");
                    Check("㉑ 切换后目标分组网格可见", gc1Grid != null);
                    if (gc1Grid != null)
                    {
                        Rect gr = Rect(gc1Grid);
                        Point drop = new(gr.Right - 8, gr.Top + gr.Height / 2);
                        MoveSteps(p2, row, drop, steps: 16);
                        Pump(p2, 140);
                        MouseUp(p2);
                        Pump(p2, 320);
                    }
                }
                Check("㉑ 悬停切区后继续拖入新场景分组落位",
                    P2AnyGroup("gc1")?.Actions.Contains(dragIds[3]) == true
                    && P2AnyGroup("gA1")?.Actions.Contains(dragIds[3]) == false,
                    $"gc1=[{string.Join(",", P2AnyGroup("gc1")?.Actions ?? new List<string>())}]");

                // d) 全局磁贴直接落到另一区非激活场景标签：不等待切换，直接落该场景第一组末尾。
                scroll.ScrollToTop();
                contextScroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 120);
                Button? directSource = P2ZoneTileOf(globalHost, "gA1", dragIds[4]);
                Button? cBTab = TabOf(contextTabs, "cB");
                Check("㉑ 前置：直落源磁贴 / 上下文乙标签在", directSource != null && cBTab != null);
                if (directSource != null && cBTab != null)
                {
                    Point from = Center(Rect(directSource));
                    Point row = Center(Rect(cBTab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, row, steps: 14);
                    Pump(p2, 80);
                    MouseUp(p2);
                    Pump(p2, 320);
                }
                Check("㉑ 直接落到另一区非激活标签：目标第一组末尾且不切当前场景",
                    P2Field("_contextSceneId") as string == "cA"
                    && P2AnyGroup("gcB1")?.Actions.LastOrDefault() == dragIds[4]
                    && P2AnyGroup("gA1")?.Actions.Contains(dragIds[4]) == false,
                    $"active={P2Field("_contextSceneId")} gcB1=[{string.Join(",", P2AnyGroup("gcB1")?.Actions ?? new List<string>())}]");

                // e) 上下文磁贴悬停全局非激活标签 650ms：切换全局场景并继续拖入该场景分组（对称路径）。
                scroll.ScrollToTop();
                contextScroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 120);
                Button? contextHoverSource = P2ZoneTileOf(contextHost, "gc1", dragIds[32]);
                Button? sBTab = TabOf(tabs, "sB");
                Check("㉑ 前置：上下文源磁贴 / 全局场景乙标签在",
                    contextHoverSource != null && sBTab != null);
                if (contextHoverSource != null && sBTab != null)
                {
                    Point from = Center(Rect(contextHoverSource));
                    Point row = Center(Rect(sBTab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, row, steps: 18);
                    Pump(p2, 180);
                    Check("㉑ 上下文拖悬停全局标签未到 650ms 不切换",
                        ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sA",
                        ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId);
                    Pump(p2, 540);
                    Check("㉑ 上下文拖悬停约 650ms 切到全局场景乙",
                        ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sB",
                        ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId);
                    Check("㉑ 全局场景切换重建后幽灵与捕获保持",
                        ghost.Children.Count > 0 && ReferenceEquals(Mouse.Captured, p2),
                        $"ghost={ghost.Children.Count} captured={(ReferenceEquals(Mouse.Captured, p2) ? "panel" : Mouse.Captured?.GetType().Name ?? "null")}");

                    TileGridPanel? gB1Grid = P2GridOf(globalHost, "gB1");
                    Check("㉑ 切换全局场景后目标分组网格可见", gB1Grid != null);
                    if (gB1Grid != null)
                    {
                        Rect gr = Rect(gB1Grid);
                        Point drop = new(gr.Right - 8, gr.Top + gr.Height / 2);
                        MoveSteps(p2, row, drop, steps: 16);
                        Pump(p2, 140);
                        MouseUp(p2);
                        Pump(p2, 320);
                    }
                }
                Check("㉑ 上下文悬停切全局后拖入目标分组落位",
                    P2AnyGroup("gB1")?.Actions.Contains(dragIds[32]) == true
                    && P2AnyGroup("gc1")?.Actions.Contains(dragIds[32]) == false,
                    $"gB1=[{string.Join(",", P2AnyGroup("gB1")?.Actions ?? new List<string>())}]");

                // f) 全局源拖到上下文滚动区下边缘：自动滚动目标容器是 ContextScroll（不误滚 GlobalScroll）；Esc 即停。
                contextScroll.ScrollToTop();
                scroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 140);
                Check("㉑ 前置：上下文场景甲内容可滚动",
                    contextScroll.IsVisible && contextScroll.ScrollableHeight > 80,
                    $"scrollable={contextScroll.ScrollableHeight:F0}");
                Button? crossScrollSource = P2ZoneTileOf(globalHost, "gB1", dragIds[25]);
                Check("㉑ 跨区自动滚动源磁贴在", crossScrollSource != null);
                if (crossScrollSource != null)
                {
                    Point from = Center(Rect(crossScrollSource));
                    Rect ctxRect = Rect(contextScroll);
                    Point edge = new(ctxRect.Left + ctxRect.Width * 0.55, ctxRect.Bottom - 16);
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, edge, steps: 18);
                    double globalBefore = scroll.VerticalOffset;
                    double contextBefore = contextScroll.VerticalOffset;
                    Pump(p2, 520);
                    Check("㉑ 全局拖到上下文边缘自动滚动 ContextScroll",
                        contextScroll.VerticalOffset > contextBefore + 10,
                        $"{contextBefore:F1} → {contextScroll.VerticalOffset:F1}");
                    Check("㉑ 跨区自动滚动不误滚 GlobalScroll",
                        Math.Abs(scroll.VerticalOffset - globalBefore) < 0.5,
                        $"{globalBefore:F1} → {scroll.VerticalOffset:F1}");
                    RaiseEscape(p2);
                    Pump(p2, 180);
                    Check("㉑ 跨区拖动 Esc 取消不移动且清幽灵",
                        ghost.Children.Count == 0
                        && P2AnyGroup("gB1")?.Actions.Contains(dragIds[25]) == true);
                    double stopped = contextScroll.VerticalOffset;
                    Pump(p2, 320);
                    Check("㉑ 跨区 Esc 取消后自动滚动停止",
                        Math.Abs(contextScroll.VerticalOffset - stopped) < 1.0,
                        $"{stopped:F1} → {contextScroll.VerticalOffset:F1}");
                }

                // g) 上下文源拖到全局滚动区下边缘：切回长列表全局场景甲后，自动滚 GlobalScroll 且不误滚 ContextScroll。
                p4Config = (PanelConfig)Get(panels, "Current")!;
                p4Config.Global.ActiveSceneId = "sA";
                Call(panels, "Save");
                panelType.GetMethod("RebuildAll", Any)!.Invoke(p2, null);
                Pump(p2, 220);
                contextScroll.ScrollToTop();
                scroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 160);
                Button? reverseScrollSource = P2ZoneTileOf(contextHost, "gc1", dragIds[33]);
                Check("㉑ 反向跨区自动滚动源磁贴在", reverseScrollSource != null);
                if (reverseScrollSource != null)
                {
                    Point from = Center(Rect(reverseScrollSource));
                    Rect globalRect = Rect(scroll);
                    Point edge = new(globalRect.Left + globalRect.Width * 0.55, globalRect.Bottom - 16);
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, edge, steps: 18);
                    double contextBefore = contextScroll.VerticalOffset;
                    double globalBefore = scroll.VerticalOffset;
                    Pump(p2, 520);
                    Check("㉑ 上下文拖到全局边缘自动滚动 GlobalScroll",
                        scroll.VerticalOffset > globalBefore + 10,
                        $"{globalBefore:F1} → {scroll.VerticalOffset:F1}");
                    Check("㉑ 反向跨区自动滚动不误滚 ContextScroll",
                        Math.Abs(contextScroll.VerticalOffset - contextBefore) < 0.5,
                        $"{contextBefore:F1} → {contextScroll.VerticalOffset:F1}");
                    RaiseEscape(p2);
                    Pump(p2, 200);
                    Check("㉑ 反向跨区 Esc 取消不移动且清幽灵",
                        ghost.Children.Count == 0
                        && P2AnyGroup("gc1")?.Actions.Contains(dragIds[33]) == true);
                }

                // h) 源场景标签松手 no-op：上下文在自身场景标签、全局在自身场景标签松手都不移动。
                contextScroll.ScrollToTop();
                scroll.ScrollToTop();
                p2.UpdateLayout();
                Pump(p2, 140);
                Button? sameContextTile = P2ZoneTileOf(contextHost, "gc1", dragIds[34]);
                Button? sameContextTab = TabOf(contextTabs, "cA");
                Check("㉑ 前置：上下文源场景标签 no-op 前置",
                    sameContextTile != null && sameContextTab != null);
                if (sameContextTile != null && sameContextTab != null)
                {
                    Point from = Center(Rect(sameContextTile));
                    Point row = Center(Rect(sameContextTab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, row, steps: 14);
                    Pump(p2, 80);
                    MouseUp(p2);
                    Pump(p2, 280);
                }
                Check("㉑ 上下文拖到本区源场景标签松手 no-op",
                    P2AnyGroup("gc1")?.Actions.Contains(dragIds[34]) == true
                    && ghost.Children.Count == 0);

                Button? sameGlobalTile = P2ZoneTileOf(globalHost, "gA1", dragIds[2]);
                Button? sameGlobalTab = TabOf(tabs, "sA");
                Check("㉑ 前置：全局源场景标签 no-op 前置",
                    sameGlobalTile != null && sameGlobalTab != null);
                if (sameGlobalTile != null && sameGlobalTab != null)
                {
                    Point from = Center(Rect(sameGlobalTile));
                    Point row = Center(Rect(sameGlobalTab));
                    MoveTo(from);
                    Pump(p2, 100);
                    MouseDown(p2);
                    MoveSteps(p2, from, row, steps: 14);
                    Pump(p2, 80);
                    MouseUp(p2);
                    Pump(p2, 280);
                }
                Check("㉑ 全局拖到本区源场景标签松手 no-op",
                    P2AnyGroup("gA1")?.Actions.Contains(dragIds[2]) == true
                    && ghost.Children.Count == 0);
            }

            p2.Close();
            Pump(null, 140);

            Call(panels, "Initialize", configPath);
            var reread = (PanelConfig)Get(panels, "Current")!;
            var rereadA5 = reread.Global.Scenes.First(s => s.Id == "sA").Groups.First(g => g.Id == "gA5");
            var rereadB1 = reread.Global.Scenes.First(s => s.Id == "sB").Groups.First(g => g.Id == "gB1");
            var rereadA1 = reread.Global.Scenes.First(s => s.Id == "sA").Groups.First(g => g.Id == "gA1");
            var rereadCommon = reread.Context.Common.First(g => g.Id == "cm");
            var rereadGc1 = reread.Context.Scenes.First(s => s.Id == "cA").Groups.First(g => g.Id == "gc1");
            var rereadGcb1 = reread.Context.Scenes.First(s => s.Id == "cB").Groups.First(g => g.Id == "gcB1");
            Check("⑳ 重读 panel.json 后自动滚动落点仍在",
                rereadA5.Actions.Contains(dragIds[0]));
            Check("⑳ 重读 panel.json 后跨场景落点仍在",
                rereadB1.Actions.Contains(dragIds[1]));
            Check("⑳ 重读 panel.json 后活动全局场景切换（P4 最终停在场景甲）",
                reread.Global.ActiveSceneId == "sA", reread.Global.ActiveSceneId);
            Check("㉑ 重读后全局→上下文跨区落点一致",
                rereadCommon.Actions.SequenceEqual(new[] { dragIds[67] }),
                string.Join(",", rereadCommon.Actions));
            Check("㉑ 重读后跨区悬停切换+落点一致",
                rereadGc1.Actions.Contains(dragIds[3])
                && !rereadGc1.Actions.Contains(dragIds[32])
                && rereadGc1.Actions.Contains(dragIds[34]),
                string.Join(",", rereadGc1.Actions));
            Check("㉑ 重读后另一区标签直落落点一致",
                rereadGcb1.Actions.Contains(dragIds[4]),
                string.Join(",", rereadGcb1.Actions));
            Check("㉑ 重读后上下文→全局落点一致（激活标签回程与悬停切换落点）",
                rereadA1.Actions.Contains(dragIds[2])
                && !rereadA1.Actions.Contains(dragIds[3])
                && !rereadA1.Actions.Contains(dragIds[4])
                && rereadB1.Actions.Contains(dragIds[32]),
                $"gA1=[{string.Join(",", rereadA1.Actions)}] gB1=[{string.Join(",", rereadB1.Actions)}]");

            // ---- ㉒ 用户实测回归：空分组（上下文「通用·常用」为空 / 全局「新分组」为空）也能看到占位并落到位置 0 ----
            {
                var emptyCfg = (PanelConfig)Get(panels, "Current")!;
                emptyCfg.Context.Common.Clear();
                emptyCfg.Context.Common.Add(new PanelGroupDto { Id = "cmtEmpty", Name = "常用", Actions = new List<string>() });
                var emptyScene = emptyCfg.Global.Scenes.First(s => s.Id == "sA");
                emptyScene.Groups.Insert(1, new PanelGroupDto { Id = "gEmpty", Name = "新分组", Actions = new List<string>() });
                emptyCfg.Global.ActiveSceneId = "sA";
                Call(panels, "Save");

                Window p3 = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
                p3.WindowStartupLocation = WindowStartupLocation.Manual;
                p3.Show();
                p3.Left = 80;
                p3.Top = 40;
                p3.Width = 760;
                p3.Height = 620;
                p3.Activate();
                Pump(p3, 300);

                var p3GlobalScroll = (ScrollViewer)p3.FindName("GlobalScroll")!;
                var p3ContextScroll = (ScrollViewer)p3.FindName("ContextScroll")!;
                var p3GlobalHost = (StackPanel)p3.FindName("GlobalGroups")!;
                var p3ContextHost = (StackPanel)p3.FindName("ContextGroups")!;
                p3GlobalScroll.ScrollToTop();
                p3ContextScroll.ScrollToTop();
                p3.UpdateLayout();
                Pump(p3, 160);

                TileGridPanel? P3Grid(StackPanel host, string groupId)
                {
                    StackPanel? block = host.Children.OfType<StackPanel>()
                        .FirstOrDefault(b => b.Tag is PanelGroupDto g && g.Id == groupId);
                    return block?.Children.OfType<TileGridPanel>().FirstOrDefault();
                }

                Button? P3Tile(TileGridPanel grid, string actionId) =>
                    grid.Children.OfType<Button>().FirstOrDefault(b =>
                        b.Tag?.GetType().GetProperty("ActionId")?.GetValue(b.Tag) as string == actionId);

                TileGridPanel? emptyCommonGrid = P3Grid(p3ContextHost, "cmtEmpty");
                TileGridPanel? emptyGroupGrid = P3Grid(p3GlobalHost, "gEmpty");
                TileGridPanel? sourceGrid3 = P3Grid(p3GlobalHost, "gA2");
                Button? tileToContext = sourceGrid3 == null ? null : P3Tile(sourceGrid3, dragIds[6]);
                Button? tileToEmpty = sourceGrid3 == null ? null : P3Tile(sourceGrid3, dragIds[7]);
                Check("㉒ 前置：上下文空「常用」/ 全局空分组 / 源磁贴在",
                    emptyCommonGrid != null && emptyGroupGrid != null && tileToContext != null && tileToEmpty != null,
                    $"common={emptyCommonGrid != null} emptyGroup={emptyGroupGrid != null} " +
                    $"tileA={tileToContext != null} tileB={tileToEmpty != null}");

                if (emptyCommonGrid != null && emptyGroupGrid != null && tileToContext != null && tileToEmpty != null)
                {
                    // a) 全局磁贴拖到上下文大块空白（「常用」空分组没有网格高度）：按视口内最近分组归到空「常用」。
                    Point ctxFrom = Center(Rect(tileToContext));
                    Rect csr = Rect(p3ContextScroll);
                    Point ctxBlank = new(csr.Left + csr.Width * 0.55, csr.Top + 56);
                    MoveTo(ctxFrom);
                    Pump(p3, 100);
                    MouseDown(p3);
                    MoveSteps(p3, ctxFrom, ctxBlank, steps: 18);
                    Pump(p3, 180);
                    Check("㉒ 拖到上下文空分组区域：占位插入空「常用」网格",
                        emptyCommonGrid.Children.Count == 1,
                        $"commonChildren={emptyCommonGrid.Children.Count} gridRect={Rect(emptyCommonGrid)} target={ctxBlank}");
                    MouseUp(p3);
                    Pump(p3, 320);
                    var afterCtx = (PanelConfig)Get(panels, "Current")!;
                    var commonEmpty = afterCtx.Context.Common.First(g => g.Id == "cmtEmpty");
                    Check("㉒ 松手后动作落入上下文空「常用」位置 0",
                        commonEmpty.Actions.SequenceEqual(new[] { dragIds[6] })
                        && afterCtx.Global.Scenes.First(s => s.Id == "sA").Groups.First(g => g.Id == "gA2")
                            .Actions.Contains(dragIds[6]) == false,
                        $"cmtEmpty=[{string.Join(",", commonEmpty.Actions)}]");

                    // b) 全局磁贴拖到全局空分组「新分组」标题：空网格插入占位，松手落到位置 0。
                    p3GlobalScroll.ScrollToTop();
                    p3.UpdateLayout();
                    Pump(p3, 160);
                    TileGridPanel? emptyGroupGrid2 = P3Grid(p3GlobalHost, "gEmpty");
                    TileGridPanel? sourceGrid3b = P3Grid(p3GlobalHost, "gA2");
                    Button? tileToEmpty2 = sourceGrid3b == null ? null : P3Tile(sourceGrid3b, dragIds[7]);
                    Check("㉒ 前置：重建后空分组网格 / 源磁贴在", emptyGroupGrid2 != null && tileToEmpty2 != null);
                    if (emptyGroupGrid2 != null && tileToEmpty2 != null)
                    {
                        StackPanel emptyBlock = p3GlobalHost.Children.OfType<StackPanel>()
                            .First(b => b.Tag is PanelGroupDto g && g.Id == "gEmpty");
                        TextBlock emptyTitle = emptyBlock.Children.OfType<TextBlock>().First();
                        Point emptyFrom = Center(Rect(tileToEmpty2));
                        Point emptyTarget = Center(Rect(emptyTitle));
                        MoveTo(emptyFrom);
                        Pump(p3, 100);
                        MouseDown(p3);
                        MoveSteps(p3, emptyFrom, emptyTarget, steps: 16);
                        Pump(p3, 180);
                        Check("㉒ 拖到全局空分组标题：占位插入空「新分组」网格",
                            emptyGroupGrid2.Children.Count == 1,
                            $"emptyChildren={emptyGroupGrid2.Children.Count} titleRect={Rect(emptyTitle)} target={emptyTarget}");
                        MouseUp(p3);
                        Pump(p3, 320);
                        var afterEmpty = (PanelConfig)Get(panels, "Current")!;
                        var gEmpty = afterEmpty.Global.Scenes.First(s => s.Id == "sA").Groups.First(g => g.Id == "gEmpty");
                        Check("㉒ 松手后动作落入全局空分组位置 0",
                            gEmpty.Actions.SequenceEqual(new[] { dragIds[7] }),
                            $"gEmpty=[{string.Join(",", gEmpty.Actions)}]");
                    }
                }

                p3.Close();
                Pump(null, 140);
                Call(panels, "Initialize", configPath);
                var rereadEmpty = (PanelConfig)Get(panels, "Current")!;
                Check("㉒ 重读 panel.json 后空分组落盘一致",
                    rereadEmpty.Context.Common.First(g => g.Id == "cmtEmpty").Actions.SequenceEqual(new[] { dragIds[6] })
                    && rereadEmpty.Global.Scenes.First(s => s.Id == "sA")
                        .Groups.First(g => g.Id == "gEmpty").Actions.SequenceEqual(new[] { dragIds[7] }));
            }

            // ---- ㉓ 磁贴右键「删除动作」：确认框以面板为 Owner，面板不关不隐藏；取消保留 / 确认删除后原地刷新 ----
            {
                var delA = new ActionDto { Name = "冒烟删除动作 A", Icon = "app" };
                var delB = new ActionDto { Name = "冒烟删除动作 B", Icon = "app" };
                Call(store, "AddAction", delA);
                Call(store, "AddAction", delB);
                Call(store, "Save");

                var delCfg = (PanelConfig)Get(panels, "Current")!;
                delCfg.Global.Scenes.Clear();
                delCfg.Global.Scenes.Add(new PanelSceneDto
                {
                    Id = "delScene",
                    Name = "删除确认",
                    Groups = new List<PanelGroupDto>
                    {
                        new()
                        {
                            Id = "delGroup",
                            Name = "常用",
                            Actions = new List<string> { delA.Id, delB.Id },
                        },
                    },
                });
                delCfg.Global.ActiveSceneId = "delScene";
                delCfg.Context.Scenes.Clear();
                delCfg.Context.Common.Clear();
                delCfg.Context.Common.Add(new PanelGroupDto
                {
                    Id = "delCommon",
                    Name = "常用",
                    Actions = new List<string>(),
                });
                delCfg.Preferences.Width = 640;
                delCfg.Preferences.Height = 520;
                Call(panels, "Save");

                Type delConfirmType = Lt.GetType("LTools.Views.ConfirmDialog", true)!;
                Type hookMirrorType = Lt.GetType("LTools.Features.HookMirror", true)!;
                Type actionRegistryType = Lt.GetType("LTools.Features.ActionRegistry", true)!;
                object? FindAction(string actionId) =>
                    actionRegistryType.GetMethod("FindById", Any)!.Invoke(null, new object?[] { actionId });
                bool MirrorFlag(string field)
                {
                    object snap = hookMirrorType.GetProperty("Panel", Any)!.GetValue(null)!;
                    return (bool)snap.GetType().GetField(field, Any)!.GetValue(snap)!;
                }

                Type delAppRole = Lt.GetType("LTools.Core.AppRole", true)!;
                bool prevUiHost = (bool)Get(delAppRole, "IsUiHost")!;
                // 冒烟没有链路对端：删动作走本进程执行器分支，才能在真实面板里看到确认删除与原地刷新。
                delAppRole.GetProperty("IsUiHost", Any)!.SetValue(null, false);
                Window p4 = (Window)Activator.CreateInstance(panelType, Any, null,
                    new object?[] { null, 0, 0 }, null)!;
                p4.WindowStartupLocation = WindowStartupLocation.Manual;
                object? prevControllerWindow = controllerType.GetField("_window", Any)!.GetValue(null);
                try
                {
                    p4.Show();
                    p4.Left = 100;
                    p4.Top = 70;
                    p4.Width = 640;
                    p4.Height = 520;
                    p4.Activate();
                    Pump(p4, 300);
                    panelType.GetMethod("SetPinned", Any)!.Invoke(p4, new object[] { false });
                    controllerType.GetField("_window", Any)!.SetValue(null, p4);
                    Call(controllerType, "PublishMirror");
                    Pump(p4, 120);

                    bool ClickDeleteAndDrive(string actionId, string tag, Action<Window> inspect)
                    {
                        Button? tile = TileButtonOf(p4, actionId);
                        Check($"㉓ {tag} 前置：磁贴在", tile != null);
                        if (tile == null) return false;
                        RClick(Center(Rect(tile)));
                        Pump(p4, 380);
                        var menu = (ContextMenu?)panelType.GetField("_openMenu", Any)!.GetValue(p4);
                        bool menuOpen = menu is { IsOpen: true };
                        Check($"㉓ {tag} 右键弹出磁贴菜单", menuOpen,
                            menu == null ? "无菜单" : $"IsOpen={menu.IsOpen}");
                        if (!menuOpen) return false;

                        bool driven = OpenAndDrive(delConfirmType,
                            () => ClickMenuEntry(menu!, "删除动作"),
                            dialog =>
                            {
                                bool open = (bool)Get(controllerType, "IsOpen")!;
                                bool pinned = (bool)Get(controllerType, "IsPinned")!;
                                Check($"㉓ {tag} 确认框显示时面板仍可见且未关",
                                    p4.IsVisible && open,
                                    $"visible={p4.IsVisible} open={open} pinned={pinned}");
                                Check($"㉓ {tag} 确认框 Owner = 面板",
                                    ReferenceEquals(dialog.Owner, p4),
                                    dialog.Owner?.GetType().Name ?? "null");
                                Rect pr = Rect(p4), dr = Rect(dialog);
                                Point pc = Center(pr), dc = Center(dr);
                                Check($"㉓ {tag} 确认框跟随面板居中",
                                    Math.Abs(pc.X - dc.X) <= 44 && Math.Abs(pc.Y - dc.Y) <= 44,
                                    $"dialog=({dc.X:F0},{dc.Y:F0}) panel=({pc.X:F0},{pc.Y:F0})");
                                bool modal = MirrorFlag("Modal");
                                bool interacting = MirrorFlag("Interacting");
                                Check($"㉓ {tag} 确认框显示期间镜像标记 Modal / Interacting",
                                    modal && interacting, $"modal={modal} interacting={interacting}");
                                inspect(dialog);
                            });
                        Check($"㉓ {tag} 确认框已出现并关闭", driven);
                        Pump(p4, 220);
                        for (int i = 0; i < 20
                             && panelType.GetField("_openMenu", Any)!.GetValue(p4) != null; i++)
                            Pump(p4, 50);
                        return driven;
                    }

                    // 未钉住：取消保留动作与磁贴，面板始终可见。
                    ClickDeleteAndDrive(delA.Id, "未钉住·取消",
                        dialog => ClickDialog(delConfirmType, dialog, "Cancel_Click"));
                    Check("㉓ 未钉住取消后面板仍可见未关",
                        p4.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                    Check("㉓ 未钉住取消后动作仍在", FindAction(delA.Id) != null);
                    Check("㉓ 未钉住取消后磁贴仍在", TileButtonOf(p4, delA.Id) != null);
                    Check("㉓ 取消后镜像退出模态",
                        !MirrorFlag("Modal") && !MirrorFlag("Interacting"),
                        $"modal={MirrorFlag("Modal")} interacting={MirrorFlag("Interacting")}");

                    // 未钉住：确认删除 → 引用清掉、磁贴消失、面板仍可见。
                    ClickDeleteAndDrive(delA.Id, "未钉住·确认",
                        dialog => ClickDialog(delConfirmType, dialog, "Ok_Click"));
                    Check("㉓ 未钉住确认删除后动作已删除", FindAction(delA.Id) == null);
                    Check("㉓ 未钉住确认删除后磁贴已移除", TileButtonOf(p4, delA.Id) == null);
                    Check("㉓ 未钉住确认删除后面板仍可见未关",
                        p4.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                    var groupAfterA = ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                        .FirstOrDefault(s => s.Id == "delScene")?.Groups
                        .FirstOrDefault(g => g.Id == "delGroup");
                    Check("㉓ 未钉住确认删除后分组引用已清",
                        groupAfterA != null && !groupAfterA.Actions.Contains(delA.Id),
                        string.Join(",", groupAfterA?.Actions ?? new List<string>()));

                    // 钉住：同样以面板为 Owner，取消保留 / 确认删除后仍不关；删空分组也保留面板。
                    panelType.GetMethod("SetPinned", Any)!.Invoke(p4, new object[] { true });
                    Pump(p4, 140);
                    Check("㉓ 前置：面板已钉住", (bool)Get(controllerType, "IsPinned")!);

                    ClickDeleteAndDrive(delB.Id, "钉住·取消",
                        dialog => ClickDialog(delConfirmType, dialog, "Cancel_Click"));
                    Check("㉓ 钉住取消后面板仍可见未关",
                        p4.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                    Check("㉓ 钉住取消后动作与磁贴仍在",
                        FindAction(delB.Id) != null && TileButtonOf(p4, delB.Id) != null);

                    ClickDeleteAndDrive(delB.Id, "钉住·确认",
                        dialog => ClickDialog(delConfirmType, dialog, "Ok_Click"));
                    Check("㉓ 钉住确认删除后动作已删除", FindAction(delB.Id) == null);
                    Check("㉓ 钉住确认删除后磁贴已移除", TileButtonOf(p4, delB.Id) == null);
                    Check("㉓ 钉住确认删除后面板仍可见未关",
                        p4.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                    var groupAfterB = ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                        .FirstOrDefault(s => s.Id == "delScene")?.Groups
                        .FirstOrDefault(g => g.Id == "delGroup");
                    Check("㉓ 钉住确认删除后分组已空但场景保留",
                        groupAfterB != null && groupAfterB.Actions.Count == 0,
                        string.Join(",", groupAfterB?.Actions ?? new List<string>()));
                }
                finally
                {
                    controllerType.GetField("_window", Any)!.SetValue(null, prevControllerWindow);
                    try { Call(controllerType, "PublishMirror"); } catch { /* 仅清镜像 */ }
                    delAppRole.GetProperty("IsUiHost", Any)!.SetValue(null, prevUiHost);
                    try { p4.Close(); } catch { /* 已经关了 */ }
                    Pump(null, 180);
                }
            }
            // ---- ㉔ 场景标签拖动排序 / 场景右键改名 / 分组改名弹窗 ----
            {
                PanelGroupDto RGroup(string id, string name, params string[] actions) => new()
                {
                    Id = id,
                    Name = name,
                    Actions = actions.ToList(),
                };
                PanelSceneDto RScene(string id, string name, string? parent, bool enabled,
                    params PanelGroupDto[] groups) => new()
                {
                    Id = id,
                    Name = name,
                    Icon = "app",
                    Enabled = enabled,
                    ParentId = parent,
                    Groups = groups.ToList(),
                };

                var rCfg = (PanelConfig)Get(panels, "Current")!;
                rCfg.Global.Scenes.Clear();
                rCfg.Context.Scenes.Clear();
                rCfg.Context.Common.Clear();
                rCfg.Preferences.Width = 820;
                rCfg.Preferences.Height = 640;
                rCfg.Preferences.ShowGroupTitles = true;
                rCfg.Preferences.CompactTiles = false;
                rCfg.Global.Scenes.AddRange(new[]
                {
                    RScene("sg1", "全局甲", null, true,
                        RGroup("ggA", "分组A", ids[0]), RGroup("ggB", "分组B", ids[1])),
                    RScene("sg2", "全局乙", null, true, RGroup("ggC", "分组C", ids[2])),
                    RScene("sgOff", "停用全局", null, false, RGroup("ggD", "停用组")),
                    RScene("sg3", "全局丙", null, true, RGroup("ggE", "分组E", ids[3])),
                });
                rCfg.Global.ActiveSceneId = "sg1";
                rCfg.Context.Scenes.AddRange(new[]
                {
                    RScene("cr1", "上下文一", null, true,
                        RGroup("cgA", "上下文组A", ids[4]), RGroup("cgB", "上下文组B", ids[5])),
                    RScene("cc1", "窗口子场景", "cr1", true, RGroup("ccG", "子组")),
                    RScene("cr2", "上下文二", null, true, RGroup("cgC", "上下文组C", ids[0])),
                    RScene("crOff", "停用根", null, false, RGroup("cgOff", "停用根组")),
                    RScene("cr3", "上下文三", null, true, RGroup("cgD", "上下文组D", ids[1])),
                });
                rCfg.Context.Common.Add(RGroup("cCommon", "常用", ids[2]));
                Call(panels, "Save");

                Window rp = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
                rp.WindowStartupLocation = WindowStartupLocation.Manual;
                rp.Show();
                rp.Left = 90;
                rp.Top = 50;
                rp.Width = 820;
                rp.Height = 640;
                rp.Topmost = true;
                rp.Activate();
                Pump(rp, 320);

                var rGhost = (Canvas)rp.FindName("GhostLayer")!;
                var rGlobalTabs = (StackPanel)rp.FindName("GlobalSceneTabs")!;
                var rContextTabs = (StackPanel)rp.FindName("ContextSceneTabs")!;
                var rGlobalGroups = (StackPanel)rp.FindName("GlobalGroups")!;
                var rContextGroups = (StackPanel)rp.FindName("ContextGroups")!;
                var rGlobalRail = (StackPanel)rp.FindName("GlobalGroupRail")!;
                var rSearch = (TextBox)rp.FindName("SearchBox")!;

                Button? RTab(StackPanel host, string key) =>
                    host.Children.OfType<Button>().FirstOrDefault(b => b.CommandParameter as string == key);
                string RTabsOrder(StackPanel host) =>
                    string.Join(",", host.Children.OfType<Button>().Select(b => b.CommandParameter as string ?? ""));
                string RGlobalIds() => string.Join(",", ((PanelConfig)Get(panels, "Current")!)
                    .Global.Scenes.Select(s => s.Id));
                string RContextIds() => string.Join(",", ((PanelConfig)Get(panels, "Current")!)
                    .Context.Scenes.Select(s => s.Id));
                PanelSceneDto RSceneNow(string id) => ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                    .Concat(((PanelConfig)Get(panels, "Current")!).Context.Scenes).First(s => s.Id == id);
                void RClick(Button b)
                {
                    Point pt = Center(Rect(b));
                    MoveTo(pt);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MouseUp(rp);
                    Pump(rp, 190);
                }
                bool RWidthIndicator() => rGhost.Children.OfType<Border>()
                    .Any(b => b.Visibility == Visibility.Visible && Math.Abs(b.Width - 2) < 0.2 && b.Height > 10);

                // 分组锚点（Quicker 式）：手型光标、常态 / 当前 / 悬停长度平滑伸缩（180ms 缓出）。
                {
                    var railBars = rGlobalRail.Children.OfType<GroupAnchorBar>().ToList();
                    Button? railAdd = rGlobalRail.Children.OfType<Button>().LastOrDefault();
                    Border? RailInner(Button b)
                    {
                        b.ApplyTemplate();
                        return b.Template.FindName("bar", b) as Border;
                    }
                    Border? railBar0 = railBars.Count > 1 ? RailInner(railBars[0]) : null;
                    Border? railBar1 = railBars.Count > 1 ? RailInner(railBars[1]) : null;
                    Check("㉔ 分组锚点 / 加号使用手型光标",
                        railBars.Count == 2 && railBars.All(b => b.Cursor == Cursors.Hand)
                        && railAdd != null && railAdd.Cursor == Cursors.Hand,
                        $"bars={railBars.Count} barCursors={string.Join(",", railBars.Select(b => b.Cursor))} add={railAdd?.Cursor}");

                    Pump(rp, 240);
                    var primaryBrush = rp.TryFindResource("PrimaryBrush");
                    var secondaryBrush = rp.TryFindResource("SecondaryTextBrush");
                    var idleBrush = rp.TryFindResource("BorderStrongBrush");
                    Check("㉔ 分组锚点常态短 / 当前分组长且着色正确",
                        railBar0 != null && railBar1 != null
                        && Math.Abs(railBar0.Width - 16) < 0.5 && Math.Abs(railBar1.Width - 12) < 0.5
                        && Equals(railBar0.Background, primaryBrush)
                        && Equals(railBar1.Background, idleBrush),
                        $"active={railBar0?.Width:0.##}/{railBar0?.Background} idle={railBar1?.Width:0.##}/{railBar1?.Background}");

                    if (railBars.Count == 2)
                    {
                        var globalScroll = (ScrollViewer)rp.FindName("GlobalScroll")!;
                        MoveTo(Center(Rect(railBars[1])));
                        Pump(rp, 70);
                        double mid = railBar1?.Width ?? 0;
                        double preHoverOffset = globalScroll.VerticalOffset;
                        Check("㉔ 非当前锚点悬停先平滑拉长成深灰并只显示分组名 tooltip",
                            mid > 12.05 && mid < 19.95
                            && Equals(railBar1?.Background, secondaryBrush)
                            && Equals(railBars[1].ToolTip, "分组B"),
                            $"mid={mid:0.##} brush={railBar1?.Background} tip={railBars[1].ToolTip}");
                        Pump(rp, 260);
                        double hovered = railBar1?.Width ?? 0;
                        Check("㉔ 悬停定位直接切换分组：锚点保持拉长并变当前主色",
                            Math.Abs(hovered - 20) < 0.5
                            && Equals(railBar1?.Background, primaryBrush)
                            && preHoverOffset == 0 && globalScroll.VerticalOffset > 0,
                            $"end={hovered:0.##} brush={railBar1?.Background} offset={preHoverOffset:0.##}->{globalScroll.VerticalOffset:0.##}");

                        MoveTo(new Point(520, 500));
                        Pump(rp, 320);
                        Check("㉔ 分组锚点离开悬停平滑收回当前态长度",
                            railBar1 == null || Math.Abs(railBar1.Width - 16) < 0.5,
                            $"afterLeave={railBar1?.Width:0.##}");

                        globalScroll.ScrollToTop();
                        rp.UpdateLayout();
                        Pump(rp, 300);
                        Check("㉔ 滚回顶部分组锚点恢复常态 / 当前长度",
                            railBar0 != null && railBar1 != null
                            && Math.Abs(railBar0.Width - 16) < 0.5 && Math.Abs(railBar1.Width - 12) < 0.5,
                            $"topActive={railBar0?.Width:0.##} topIdle={railBar1?.Width:0.##}");

                        MoveTo(Center(Rect(railBars[0])));
                        Pump(rp, 280);
                        Check("㉔ 当前项悬停继续拉长并保持主色",
                            railBar0 != null && Math.Abs(railBar0.Width - 20) < 0.5
                            && Equals(railBar0.Background, primaryBrush),
                            $"activeHover={railBar0?.Width:0.##}/{railBar0?.Background}");
                        MoveTo(new Point(520, 500));
                        Pump(rp, 320);
                    }
                }

                Check("㉔ 全局 / 上下文标签隐藏停用场景且通用固定第一",
                    RTabsOrder(rGlobalTabs) == "sg1,sg2,sg3"
                    && RTabsOrder(rContextTabs) == "common,cr1,cr2,cr3",
                    RTabsOrder(rGlobalTabs) + " | " + RTabsOrder(rContextTabs));

                // 未拖动点击仍切场景。
                if (RTab(rGlobalTabs, "sg2") is { } sg2Click) RClick(sg2Click);
                Check("㉔ 未拖动点击全局标签照常切换场景",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sg2");
                if (RTab(rGlobalTabs, "sg1") is { } sg1Click) RClick(sg1Click);
                Check("㉔ 点击切回全局甲", ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sg1");

                // 全局标签 sg1 拖到 sg3 后：幽灵 + 半透明 + 2px 竖线 + 互斥 + 不触发 650ms 悬停切换。
                var rSg1Tab = RTab(rGlobalTabs, "sg1");
                var rSg3Tab = RTab(rGlobalTabs, "sg3");
                Check("㉔ 全局标签拖动前置", rSg1Tab != null && rSg3Tab != null);
                if (rSg1Tab != null && rSg3Tab != null)
                {
                    Point rdFrom = Center(Rect(rSg1Tab));
                    Rect rtr = Rect(rSg3Tab);
                    Point rdTo = new(rtr.Right - 3, rtr.Top + rtr.Height / 2);
                    MoveTo(rdFrom);
                    Pump(rp, 100);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 16);
                    Pump(rp, 120);
                    Check("㉔ 拖动全局标签显示 2px 竖向插入线", RWidthIndicator(),
                        string.Join(",", rGhost.Children.OfType<Border>().Select(b => $"{b.Width:F0}x{b.Height:F0}/{b.Visibility}")));
                    Check("㉔ 拖动中源标签半透明且幽灵在场",
                        rSg1Tab.Opacity < 0.9 && rGhost.Children.Count > 0,
                        $"opacity={rSg1Tab.Opacity:F2} ghost={rGhost.Children.Count}");
                    object tileDragObj = panelType.GetField("_globalDrag", Any)!.GetValue(rp)!;
                    var tileAllow = (Func<bool>)tileDragObj.GetType().GetProperty("AllowDrag", Any)!.GetValue(tileDragObj)!;
                    Check("㉔ 标签拖动期间磁贴禁止起拖（互斥）", !tileAllow());
                    Pump(rp, 720);
                    Check("㉔ 标签拖动期间不触发 650ms 悬停切场景",
                        ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sg1");
                    MouseUp(rp);
                    Pump(rp, 300);
                }
                Check("㉔ 全局标签重排：sg1 到 sg3 后且停用项保留",
                    RGlobalIds() == "sg2,sgOff,sg3,sg1", RGlobalIds());
                Check("㉔ 全局标签重排后可见标签顺序一致",
                    RTabsOrder(rGlobalTabs) == "sg2,sg3,sg1", RTabsOrder(rGlobalTabs));
                Check("㉔ 全局标签重排后活动场景保持 sg1",
                    ((PanelConfig)Get(panels, "Current")!).Global.ActiveSceneId == "sg1");
                Check("㉔ 标签拖动结束幽灵清理", rGhost.Children.Count == 0, rGhost.Children.Count.ToString());

                // Esc 取消全局标签拖动：不写盘、视觉恢复。
                var rEscSource = RTab(rGlobalTabs, "sg2");
                var rEscTarget = RTab(rGlobalTabs, "sg3");
                if (rEscSource != null && rEscTarget != null)
                {
                    Point rdFrom = Center(Rect(rEscSource));
                    Rect rtr = Rect(rEscTarget);
                    Point rdTo = new(rtr.Right - 3, rtr.Top + rtr.Height / 2);
                    MoveTo(rdFrom);
                    Pump(rp, 90);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 12);
                    Pump(rp, 100);
                    Check("㉔ Esc 前已在拖动且有指示线", RWidthIndicator());
                    RaiseEscape(rp);
                    Pump(rp, 170);
                    MouseUp(rp);
                    Pump(rp, 160);
                }
                Check("㉔ Esc 取消标签拖动不写模型",
                    RGlobalIds() == "sg2,sgOff,sg3,sg1" && RTabsOrder(rGlobalTabs) == "sg2,sg3,sg1",
                    RGlobalIds());
                Check("㉔ Esc 取消后幽灵清理", rGhost.Children.Count == 0);

                // 上下文根标签 cr1 拖到 cr2 后：只换根槽位、通用仍第一、停用根保留。
                var rCr1Tab = RTab(rContextTabs, "cr1");
                var rCr2Tab = RTab(rContextTabs, "cr2");
                Check("㉔ 上下文根标签拖动前置", rCr1Tab != null && rCr2Tab != null);
                if (rCr1Tab != null && rCr2Tab != null)
                {
                    Point rdFrom = Center(Rect(rCr1Tab));
                    Rect rtr = Rect(rCr2Tab);
                    Point rdTo = new(rtr.Right - 3, rtr.Top + rtr.Height / 2);
                    MoveTo(rdFrom);
                    Pump(rp, 90);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 14);
                    Pump(rp, 110);
                    Check("㉔ 拖动上下文根标签显示竖向指示线", RWidthIndicator());
                    MouseUp(rp);
                    Pump(rp, 300);
                }
                Check("㉔ 上下文根标签重排：只换根槽位、子场景与停用根归属不变",
                    RContextIds() == "cr2,cc1,cr1,crOff,cr3", RContextIds());
                Check("㉔ 上下文标签顺序：通用固定第一",
                    RTabsOrder(rContextTabs) == "common,cr2,cr1,cr3", RTabsOrder(rContextTabs));

                // 通用标签不可拖 / 不作目标。
                var rCommonTab = RTab(rContextTabs, "common");
                var rCr3Tab = RTab(rContextTabs, "cr3");
                if (rCommonTab != null && rCr3Tab != null)
                {
                    Point rdFrom = Center(Rect(rCommonTab));
                    Point rdTo = Center(Rect(rCr3Tab));
                    MoveTo(rdFrom);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 10);
                    Pump(rp, 100);
                    Check("㉔ 通用标签不可拖（无幽灵 / 无指示线）",
                        rGhost.Children.Count == 0 && !RWidthIndicator(),
                        $"ghost={rGhost.Children.Count}");
                    MouseUp(rp);
                    Pump(rp, 220);
                }
                Check("㉔ 拖动通用标签不改顺序",
                    RTabsOrder(rContextTabs) == "common,cr2,cr1,cr3");

                var rCr3Again = RTab(rContextTabs, "cr3");
                var rCommonAgain = RTab(rContextTabs, "common");
                if (rCr3Again != null && rCommonAgain != null)
                {
                    Point rdFrom = Center(Rect(rCr3Again));
                    Point rdTo = Center(Rect(rCommonAgain));
                    MoveTo(rdFrom);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 12);
                    Pump(rp, 110);
                    Check("㉔ 拖到通用标签上不显示落点",
                        !RWidthIndicator() && rGhost.Children.Count > 0);
                    MouseUp(rp);
                    Pump(rp, 250);
                }
                Check("㉔ 根标签拖到通用上 no-op",
                    RContextIds() == "cr2,cc1,cr1,crOff,cr3"
                    && RTabsOrder(rContextTabs) == "common,cr2,cr1,cr3");

                // 临时命中的窗口子场景标签：不参与重排、不作目标。
                panelType.GetField("_contextSceneId", Any)!.SetValue(rp, "cc1");
                panelType.GetMethod("RebuildAll", Any)!.Invoke(rp, null);
                Pump(rp, 240);
                string withChild = RTabsOrder(rContextTabs);
                Check("㉔ 临时窗口子场景标签出现在通用之后",
                    withChild.StartsWith("common,cc1,", StringComparison.Ordinal) && RTab(rContextTabs, "cc1") != null,
                    withChild);
                var rChildTab = RTab(rContextTabs, "cc1");
                if (rChildTab != null)
                {
                    Point rdFrom = Center(Rect(rChildTab));
                    Point rdTo = Center(Rect(RTab(rContextTabs, "cr2") ?? rCommonAgain!));
                    MoveTo(rdFrom);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 10);
                    Pump(rp, 100);
                    Check("㉔ 临时子场景标签不可拖", rGhost.Children.Count == 0 && !RWidthIndicator());
                    MouseUp(rp);
                    Pump(rp, 220);
                }
                var rRootTab2 = RTab(rContextTabs, "cr2");
                var rChildTab2 = RTab(rContextTabs, "cc1");
                if (rRootTab2 != null && rChildTab2 != null)
                {
                    Point rdFrom = Center(Rect(rRootTab2));
                    Point rdTo = Center(Rect(rChildTab2));
                    MoveTo(rdFrom);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 12);
                    Pump(rp, 110);
                    Check("㉔ 拖到临时子场景标签上不显示落点且不抢占",
                        !RWidthIndicator() && rGhost.Children.Count > 0);
                    MouseUp(rp);
                    Pump(rp, 240);
                }
                Check("㉔ 临时子场景 / 通用 / 根拖动 no-op",
                    RContextIds() == "cr2,cc1,cr1,crOff,cr3" && RTabsOrder(rContextTabs) == withChild);
                panelType.GetField("_contextSceneId", Any)!.SetValue(rp, null);
                panelType.GetMethod("RebuildAll", Any)!.Invoke(rp, null);
                Pump(rp, 240);
                Check("㉔ 回到通用后上下文标签恢复", RTabsOrder(rContextTabs) == "common,cr2,cr1,cr3");

                // 搜索态禁止标签拖动。
                rSearch.Text = "zz";
                panelType.GetMethod("ApplyPanelSearch", Any)!.Invoke(rp, null);
                Pump(rp, 180);
                var rSearchSource = RTab(rGlobalTabs, "sg2");
                var rSearchTarget = RTab(rGlobalTabs, "sg3");
                if (rSearchSource != null && rSearchTarget != null)
                {
                    Point rdFrom = Center(Rect(rSearchSource));
                    Rect rtr = Rect(rSearchTarget);
                    Point rdTo = new(rtr.Right - 3, rtr.Top + 10);
                    MoveTo(rdFrom);
                    Pump(rp, 80);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 12);
                    Pump(rp, 100);
                    Check("㉔ 搜索态不启动标签拖动", rGhost.Children.Count == 0 && !RWidthIndicator());
                    MouseUp(rp);
                    Pump(rp, 180);
                }
                rSearch.Text = "";
                panelType.GetMethod("ApplyPanelSearch", Any)!.Invoke(rp, null);
                Pump(rp, 220);
                Check("㉔ 搜索态后标签顺序不变", RGlobalIds() == "sg2,sgOff,sg3,sg1");

                // 磁贴拖动期间标签拖动也不可用（互斥反向）。
                var rTile = TileButtonOf(rp, ids[0]);
                Check("㉔ 磁贴互斥测试前置：当前全局场景有磁贴", rTile != null);
                if (rTile != null)
                {
                    Point rdFrom = Center(Rect(rTile));
                    Point rdTo = new(rdFrom.X + 36, rdFrom.Y + 30);
                    MoveTo(rdFrom);
                    Pump(rp, 90);
                    MouseDown(rp);
                    MoveSteps(rp, rdFrom, rdTo, steps: 10);
                    Pump(rp, 80);
                    object tileDragObj2 = panelType.GetField("_globalDrag", Any)!.GetValue(rp)!;
                    bool tileDragging = (bool)tileDragObj2.GetType().GetProperty("IsDragging", Any)!.GetValue(tileDragObj2)!;
                    object tabDragObj = panelType.GetField("_sceneTabDrag", Any)!.GetValue(rp)!;
                    var tabAllow = (Func<bool>)tabDragObj.GetType().GetProperty("AllowDrag", Any)!.GetValue(tabDragObj)!;
                    Check("㉔ 磁贴拖动期间标签拖动禁止起拖（互斥）",
                        tileDragging && !tabAllow(), $"tileDragging={tileDragging} tabAllow={tabAllow()}");
                    RaiseEscape(rp);
                    Pump(rp, 150);
                    MouseUp(rp);
                    Pump(rp, 150);
                }
                Check("㉔ 磁贴拖动取消后无残留", rGhost.Children.Count == 0);

                // 场景标签右键菜单：全局 / 上下文根有「修改场景名称」，通用没有。
                var rSg2Tab = RTab(rGlobalTabs, "sg2");
                var rCr2MenuTab = RTab(rContextTabs, "cr2");
                var rCommonMenuTab = RTab(rContextTabs, "common");
                ContextMenu? rSg2Menu = rSg2Tab == null ? null : EnsureMenuOf(rp, rSg2Tab);
                ContextMenu? rCr2Menu = rCr2MenuTab == null ? null : EnsureMenuOf(rp, rCr2MenuTab);
                ContextMenu? rCommonMenu = rCommonMenuTab == null ? null : EnsureMenuOf(rp, rCommonMenuTab);
                MenuItem? RItem(ContextMenu? menu, string header) =>
                    menu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == header);
                Check("㉔ 全局场景标签菜单含「修改场景名称」+ edit 图标",
                    RItem(rSg2Menu, "修改场景名称") is { Icon: not null });
                Check("㉔ 上下文场景标签菜单含「修改场景名称」+ edit 图标",
                    RItem(rCr2Menu, "修改场景名称") is { Icon: not null });
                Check("㉔ 通用标签菜单不含「修改场景名称」",
                    rCommonMenu != null && RItem(rCommonMenu, "修改场景名称") == null);

                // 面板 Owner / 模态镜像 / 空名校验 / trim 确认后标签立即更新。
                Type rInputType = Lt.GetType("LTools.Views.InputDialog", true)!;
                Type rHookMirrorType = Lt.GetType("LTools.Features.HookMirror", true)!;
                bool RMirrorFlag(string field)
                {
                    object snap = rHookMirrorType.GetProperty("Panel", Any)!.GetValue(null)!;
                    return (bool)snap.GetType().GetField(field, Any)!.GetValue(snap)!;
                }
                object? rPrevWindow = controllerType.GetField("_window", Any)!.GetValue(null);
                try
                {
                    controllerType.GetField("_window", Any)!.SetValue(rp, rp);
                    Call(controllerType, "PublishMirror");
                    Pump(rp, 100);

                    bool rDriven = rSg2Menu != null && OpenAndDrive(rInputType,
                        () => ClickMenuEntry(rSg2Menu, "修改场景名称"),
                        dialog =>
                        {
                            Check("㉔ 修改场景名称对话框显示时面板仍可见未关",
                                rp.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                            Check("㉔ 改名对话框 Owner = 面板并跟随置顶",
                                ReferenceEquals(dialog.Owner, rp) && dialog.Topmost == rp.Topmost,
                                $"owner={dialog.Owner?.GetType().Name ?? "null"} topmost={dialog.Topmost}/{rp.Topmost}");
                            Check("㉔ 改名对话框显示期间镜像 Modal / Interacting",
                                RMirrorFlag("Modal") && RMirrorFlag("Interacting"));
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            Check("㉔ 改名对话框预填当前名并全选聚焦",
                                db.Text == "全局乙" && db.IsKeyboardFocused
                                && db.SelectionLength == db.Text.Length && db.SelectionStart == 0,
                                $"text={db.Text} focused={db.IsKeyboardFocused} sel={db.SelectionLength}/{db.Text.Length}");

                            db.Text = "   ";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                            Pump(null, 90);
                            var err = (TextBlock)dialog.FindName("ErrorText")!;
                            Check("㉔ 空名校验：留在对话框提示且未改名",
                                dialog.IsVisible && err.Visibility == Visibility.Visible && err.Text.Length > 0
                                && RSceneNow("sg2").Name == "全局乙",
                                $"visible={dialog.IsVisible} err={err.Text}");

                            db.Text = "  新全局乙  ";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                        });
                    Check("㉔ 修改场景名称对话框完成并关闭", rDriven);
                    Pump(rp, 260);
                    var sg2Now = RTab(rGlobalTabs, "sg2");
                    Check("㉔ 确认后更新 scene.Name（trim）",
                        RSceneNow("sg2").Name == "新全局乙", RSceneNow("sg2").Name);
                    Check("㉔ 确认后全局标签名称 / tooltip 立即重建",
                        sg2Now != null && TabTextOf(sg2Now) == "新全局乙"
                        && (sg2Now.ToolTip as string) == "新全局乙",
                        $"text={TabTextOf(sg2Now)} tip={sg2Now?.ToolTip}");
                    SaveShot(rp, Path.Combine(Path.GetTempPath(), "opencode", "panel-drag-smoke", "rename-scene-panel.png"));

                    // 取消不改名、不写盘（重建标签后重新取当前按钮）。
                    var rSg3TabNow = RTab(rGlobalTabs, "sg3");
                    ContextMenu? rSg3Menu = rSg3TabNow == null ? null : EnsureMenuOf(rp, rSg3TabNow);
                    bool rCancelDriven = rSg3Menu != null && OpenAndDrive(rInputType,
                        () => ClickMenuEntry(rSg3Menu, "修改场景名称"),
                        dialog =>
                        {
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            db.Text = "不应保存";
                            dialog.Close();
                        });
                    Pump(rp, 220);
                    Check("㉔ 取消改名不写盘不改名",
                        rCancelDriven && RSceneNow("sg3").Name == "全局丙"
                        && TabTextOf(RTab(rGlobalTabs, "sg3")) == "全局丙",
                        RSceneNow("sg3").Name);

                    // 上下文根标签也能改名，tooltip 同步（前面重建过标签，重新取当前按钮 / 菜单）。
                    var rCr2TabNow = RTab(rContextTabs, "cr2");
                    ContextMenu? rCr2MenuNow = rCr2TabNow == null ? null : EnsureMenuOf(rp, rCr2TabNow);
                    bool rCtxDriven = rCr2MenuNow != null && OpenAndDrive(rInputType,
                        () => ClickMenuEntry(rCr2MenuNow, "修改场景名称"),
                        dialog =>
                        {
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            db.Text = "新上下文二";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                        });
                    Pump(rp, 240);
                    var rCr2Now = RTab(rContextTabs, "cr2");
                    Check("㉔ 上下文场景改名后标签名称 / tooltip 更新",
                        rCtxDriven && RSceneNow("cr2").Name == "新上下文二"
                        && rCr2Now != null && TabTextOf(rCr2Now) == "新上下文二"
                        && (rCr2Now.ToolTip as string ?? "").Contains("新上下文二", StringComparison.Ordinal),
                        $"{RSceneNow("cr2").Name} | {TabTextOf(rCr2Now)} | {rCr2Now?.ToolTip}");
                }
                finally
                {
                    controllerType.GetField("_window", Any)!.SetValue(rp, rPrevWindow);
                    try { Call(controllerType, "PublishMirror"); } catch { /* 仅清镜像 */ }
                }

                // ---- 分组改名弹窗：双击 / 右键同一入口；预填全选 / 校验 / 取消 / 确认 / 落盘 ----
                PanelGroupDto RGroupOf(string id) =>
                    ((PanelConfig)Get(panels, "Current")!).Global.Scenes
                        .Concat(((PanelConfig)Get(panels, "Current")!).Context.Scenes)
                        .SelectMany(s => s.Groups)
                        .Concat(((PanelConfig)Get(panels, "Current")!).Context.Common)
                        .First(g => g.Id == id);
                StackPanel? RBlock(StackPanel host, string groupId) =>
                    host.Children.OfType<StackPanel>().FirstOrDefault(b => b.Tag is PanelGroupDto g && g.Id == groupId);
                TextBlock? RTitle(StackPanel? block) =>
                    block?.Children.OfType<TextBlock>().FirstOrDefault();
                IEnumerable<TextBox> RDescendingTextBoxes(DependencyObject root)
                {
                    if (root is TextBox tb) yield return tb;
                    int count = VisualTreeHelper.GetChildrenCount(root);
                    for (int i = 0; i < count; i++)
                    {
                        foreach (TextBox nested in RDescendingTextBoxes(VisualTreeHelper.GetChild(root, i)))
                            yield return nested;
                    }
                }
                List<TextBox> RGroupTextBoxes() => new[] { rGlobalGroups, rContextGroups }
                    .SelectMany(RDescendingTextBoxes).ToList();
                List<TextBox> RInlineBoxes() => RGroupTextBoxes()
                    .Where(t => t.Tag as string == "GroupRename").ToList();
                void RDoubleClickAt(Point p)
                {
                    MoveTo(p);
                    Pump(rp, 80);
                    mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
                    Thread.Sleep(35);
                    mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
                    Thread.Sleep(55);
                    mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
                    Thread.Sleep(35);
                    mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
                    Pump(rp, 200);
                }

                object? rGroupPrevWindow = controllerType.GetField("_window", Any)!.GetValue(null);
                controllerType.GetField("_window", Any)!.SetValue(rp, rp);
                Call(controllerType, "PublishMirror");
                Pump(rp, 100);
                int rGroupNotify = 0;
                Action rGroupChanged = () => rGroupNotify++;
                EventInfo rGroupChangedEvent = Lt.GetType("LTools.Features.ConfigStore", true)!
                    .GetEvent("Changed", Any)!;
                MethodInfo rGroupChangedAdd = rGroupChangedEvent.GetAddMethod(true)!;
                MethodInfo rGroupChangedRemove = rGroupChangedEvent.GetRemoveMethod(true)!;
                Delegate rGroupHandler = rGroupChanged;
                rGroupChangedAdd.Invoke(null, new object?[] { rGroupHandler });
                try
                {
                    // 1) 真实双击全局分组标题 → 唯一 InputDialog（面板 Owner / 可见 / 模态镜像）
                    //    → 空名校验留框 → 输入带空格新名确定 → trim 写回并刷新标题。
                    rp.Activate();
                    Pump(rp, 120);
                    var rTitleA = RTitle(RBlock(rGlobalGroups, "ggA"));
                    Check("㉔ 双击改名前置：全局分组标题可见", rTitleA != null && rTitleA.IsVisible);
                    int rRevBefore = (int)Get(panels, "Revision")!;
                    bool rDrivenA = rTitleA != null && OpenAndDrive(rInputType,
                        () => RDoubleClickAt(Center(Rect(rTitleA))),
                        dialog =>
                        {
                            Check("㉔ 双击分组标题只弹一个 InputDialog（无旧行内框）",
                                Application.Current.Windows.OfType<Window>()
                                    .Count(w => w.GetType() == rInputType && w.IsVisible) == 1
                                && RInlineBoxes().Count == 0 && RGroupTextBoxes().Count == 0);
                            Check("㉔ 分组改名弹窗标题 / 提示与场景改名统一",
                                dialog.Title == "修改分组名称"
                                && ((TextBlock)dialog.FindName("PromptText")!).Text == "输入新的分组名称：",
                                $"{dialog.Title} | {((TextBlock)dialog.FindName("PromptText")!).Text}");
                            Check("㉔ 分组改名弹窗显示时面板仍可见未关",
                                rp.IsVisible && (bool)Get(controllerType, "IsOpen")!);
                            Check("㉔ 分组改名弹窗 Owner = 面板并跟随置顶",
                                ReferenceEquals(dialog.Owner, rp) && dialog.Topmost == rp.Topmost);
                            Check("㉔ 分组改名弹窗显示期间镜像 Modal / Interacting",
                                RMirrorFlag("Modal") && RMirrorFlag("Interacting"));
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            Check("㉔ 分组改名弹窗预填当前名并全选聚焦",
                                db.Text == "分组A" && db.IsKeyboardFocused
                                && db.SelectionLength == db.Text.Length && db.SelectionStart == 0,
                                $"text={db.Text} focused={db.IsKeyboardFocused} sel={db.SelectionLength}/{db.Text.Length}");

                            db.Text = "   ";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                            Pump(null, 90);
                            var err = (TextBlock)dialog.FindName("ErrorText")!;
                            Check("㉔ 分组空名校验：留在弹窗显示统一提示且不改名",
                                dialog.IsVisible && err.Visibility == Visibility.Visible
                                && err.Text == "分组名称不能为空。" && RGroupOf("ggA").Name == "分组A",
                                $"visible={dialog.IsVisible} err={err.Text}");

                            db.Text = "  分组甲改名  ";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                        });
                    Pump(rp, 280);
                    Check("㉔ 分组改名弹窗确认完成并关闭", rDrivenA);
                    var rTitleAAfter = RTitle(RBlock(rGlobalGroups, "ggA"));
                    Check("㉔ 确认分组改名：trim 写回 + 标题刷新 + 无旧行内框",
                        RGroupOf("ggA").Name == "分组甲改名"
                        && rTitleAAfter != null && rTitleAAfter.IsVisible
                        && rTitleAAfter.Text == "分组甲改名"
                        && RInlineBoxes().Count == 0 && RGroupTextBoxes().Count == 0,
                        $"{RGroupOf("ggA").Name} title={rTitleAAfter?.Text} boxes={RGroupTextBoxes().Count}");
                    Check("㉔ 确认分组改名：保存推进 Revision 并通知设置页",
                        (int)Get(panels, "Revision")! > rRevBefore && rGroupNotify >= 1,
                        $"rev={rRevBefore}->{(int)Get(panels, "Revision")!} notify={rGroupNotify}");
                    Check("㉔ 分组改名弹窗关闭后镜像 Modal 清空且面板模态计数归零",
                        !RMirrorFlag("Modal")
                        && (int)rp.GetType().GetField("_modalCount", Any)!.GetValue(rp)! == 0);

                    // 2) 取消不改：再次双击同一分组，输入内容后直接关窗（取消）。
                    int rRevCancel = (int)Get(panels, "Revision")!;
                    int rNotifyCancel = rGroupNotify;
                    var rTitleA2 = RTitle(RBlock(rGlobalGroups, "ggA"));
                    bool rCancelDriven = rTitleA2 != null && OpenAndDrive(rInputType,
                        () => RDoubleClickAt(Center(Rect(rTitleA2))),
                        dialog =>
                        {
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            Check("㉔ 再次双击分组标题弹窗预填已保存名称",
                                db.Text == "分组甲改名" && db.IsKeyboardFocused
                                && db.SelectionLength == db.Text.Length);
                            db.Text = "不应保存";
                            dialog.Close();
                        });
                    Pump(rp, 220);
                    Check("㉔ 取消分组改名：不改名不写盘不通知且无旧行内框",
                        rCancelDriven && RGroupOf("ggA").Name == "分组甲改名"
                        && (int)Get(panels, "Revision")! == rRevCancel && rGroupNotify == rNotifyCancel
                        && RInlineBoxes().Count == 0,
                        $"{RGroupOf("ggA").Name} rev={rRevCancel}->{(int)Get(panels, "Revision")!}");

                    // 3) 同名不写盘：输入同名（带首尾空格）确定，关闭但不保存、不通知。
                    int rRevSame = (int)Get(panels, "Revision")!;
                    int rNotifySame = rGroupNotify;
                    var rTitleSame = RTitle(RBlock(rGlobalGroups, "ggA"));
                    bool rSameDriven = rTitleSame != null && OpenAndDrive(rInputType,
                        () => RDoubleClickAt(Center(Rect(rTitleSame))),
                        dialog =>
                        {
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            db.Text = "  分组甲改名  ";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                        });
                    Pump(rp, 220);
                    Check("㉔ 同名分组改名不写盘不通知",
                        rSameDriven && RGroupOf("ggA").Name == "分组甲改名"
                        && (int)Get(panels, "Revision")! == rRevSame && rGroupNotify == rNotifySame,
                        $"rev={rRevSame}->{(int)Get(panels, "Revision")!} notify={rNotifySame}->{rGroupNotify}");

                    // 4) 通用分组双击同一入口（弹窗预填 / 取消不改）。
                    var rCommonTitle = RTitle(RBlock(rContextGroups, "cCommon"));
                    Check("㉔ 通用分组标题可见", rCommonTitle != null && rCommonTitle.IsVisible);
                    bool rCommonDriven = rCommonTitle != null && OpenAndDrive(rInputType,
                        () => RDoubleClickAt(Center(Rect(rCommonTitle))),
                        dialog =>
                        {
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            Check("㉔ 通用分组双击弹出同一弹窗并预填当前名",
                                db.Text == "常用" && db.IsKeyboardFocused
                                && db.SelectionLength == db.Text.Length
                                && RInlineBoxes().Count == 0,
                                $"text={db.Text} focused={db.IsKeyboardFocused}");
                            db.Text = "不应保存通用";
                            dialog.Close();
                        });
                    Pump(rp, 220);
                    Check("㉔ 通用分组取消不改名且无旧行内框",
                        rCommonDriven && RGroupOf("cCommon").Name == "常用" && RInlineBoxes().Count == 0,
                        RGroupOf("cCommon").Name);

                    // 5) 右键分组轨道「重命名分组」共用同一弹窗（第二组 = 分组B）。
                    var rRailButtons = rGlobalRail.Children.OfType<Button>().ToList();
                    var rRailBtn = rRailButtons.Skip(1).FirstOrDefault() ?? rRailButtons.FirstOrDefault();
                    ContextMenu? rGroupMenu = rRailBtn == null ? null : EnsureMenuOf(rp, rRailBtn);
                    MenuItem? rRenameGroupItem = RItem(rGroupMenu, "重命名分组");
                    Check("㉔ 分组菜单含重命名分组", rRenameGroupItem != null);
                    bool rMenuDriven = rGroupMenu != null && OpenAndDrive(rInputType,
                        () => ClickMenuEntry(rGroupMenu, "重命名分组"),
                        dialog =>
                        {
                            Check("㉔ 右键「重命名分组」弹出唯一 InputDialog 且面板可见",
                                Application.Current.Windows.OfType<Window>()
                                    .Count(w => w.GetType() == rInputType && w.IsVisible) == 1
                                && rp.IsVisible && RMirrorFlag("Modal") && RMirrorFlag("Interacting")
                                && RInlineBoxes().Count == 0);
                            Check("㉔ 右键分组改名弹窗 Owner / 置顶跟随面板",
                                ReferenceEquals(dialog.Owner, rp) && dialog.Topmost == rp.Topmost);
                            var db = (TextBox)dialog.FindName("ValueBox")!;
                            Check("㉔ 右键「重命名分组」预填当前名并全选聚焦",
                                db.Text == "分组B" && db.IsKeyboardFocused
                                && db.SelectionLength == db.Text.Length && db.SelectionStart == 0,
                                $"text={db.Text} focused={db.IsKeyboardFocused} sel={db.SelectionLength}/{db.Text.Length}");
                            db.Text = "分组B右键改名";
                            ClickDialog(rInputType, dialog, "Ok_Click");
                        });
                    Pump(rp, 260);
                    var rTitleBAfter = RTitle(RBlock(rGlobalGroups, "ggB"));
                    Check("㉔ 右键分组改名确认：标题刷新并落盘",
                        rMenuDriven && RGroupOf("ggB").Name == "分组B右键改名"
                        && rTitleBAfter != null && rTitleBAfter.Text == "分组B右键改名"
                        && RInlineBoxes().Count == 0,
                        $"{RGroupOf("ggB").Name} title={rTitleBAfter?.Text}");
                }
                finally
                {
                    rGroupChangedRemove.Invoke(null, new object?[] { rGroupHandler });
                    controllerType.GetField("_window", Any)!.SetValue(rp, rGroupPrevWindow);
                    try { Call(controllerType, "PublishMirror"); } catch { /* 仅清镜像 */ }
                }

                rp.Close();
                Pump(null, 160);
                Call(panels, "Initialize", configPath);
                var rDisk = (PanelConfig)Get(panels, "Current")!;
                Check("㉔ 重读 panel.json：场景标签排序 / 场景改名 / 分组改名全部落盘",
                    string.Join(",", rDisk.Global.Scenes.Select(s => s.Id)) == "sg2,sgOff,sg3,sg1"
                    && string.Join(",", rDisk.Context.Scenes.Select(s => s.Id)) == "cr2,cc1,cr1,crOff,cr3"
                    && rDisk.Global.Scenes.First(s => s.Id == "sg2").Name == "新全局乙"
                    && rDisk.Context.Scenes.First(s => s.Id == "cr2").Name == "新上下文二"
                    && rDisk.Global.Scenes.First(s => s.Id == "sg1").Groups.First(g => g.Id == "ggA").Name == "分组甲改名"
                    && rDisk.Global.Scenes.First(s => s.Id == "sg1").Groups.First(g => g.Id == "ggB").Name == "分组B右键改名",
                    string.Join(",", rDisk.Global.Scenes.Select(s => s.Id)) + " | " +
                    string.Join(",", rDisk.Context.Scenes.Select(s => s.Id)));
            }
        }
        catch (Exception ex)
        {
            Check("冒烟未抛异常", false, ex.ToString());
        }
        finally
        {
            try { panel?.Close(); } catch { /* 已经在关 */ }
            Pump(null, 200);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        return Finish();
    }

    // ============ 面板右键「绑定热键 / 自动触发」：真弹对话框（2026-12-14） ============

    /// <summary>点磁贴右键菜单里的一项（Click 会等菜单真收起来才执行命令）。</summary>
    private static void ClickMenuEntry(ContextMenu menu, string header)
    {
        menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == header)
            ?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    /// <summary>
    /// 执行 <paramref name="open"/> 并驱动它弹出的模态对话框。<c>ShowDialog</c> 自己跑消息循环，
    /// 只能用 DispatcherTimer 在循环里驱动（与 <c>CaptureOverlaySmoke</c> 的模态确认同一做法）；
    /// 超时 / 驱动失败就把对话框关掉，别把整条冒烟拖死。
    /// </summary>
    private static bool OpenAndDrive(Type dialogType, Action open, Action<Window> drive, int timeoutMs = 6000)
    {
        bool drove = false;
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        var driver = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background,
            (_, _) => { }, Dispatcher.CurrentDispatcher);
        driver.Tick += (_, _) =>
        {
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType() == dialogType && w.IsVisible);
            if (dialog == null)
            {
                if (DateTime.UtcNow > deadline) driver.Stop();
                return;
            }

            driver.Stop();
            drove = true;
            try
            {
                drive(dialog);
            }
            catch (Exception ex)
            {
                Check("驱动对话框未抛异常", false, ex.ToString());
                try { dialog.Close(); } catch { /* 已经关了 */ }
            }
        };

        driver.Start();
        open();
        while (!drove && DateTime.UtcNow < deadline) Pump(null, 40);
        driver.Stop();

        Window? stray = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType() == dialogType && w.IsVisible);
        if (stray != null)
        {
            try { stray.Close(); } catch { /* 已经关了 */ }
            Pump(null, 80);
        }

        return drove && stray == null;
    }

    /// <summary>录入框当前录到的 canonical 组合键。</summary>
    private static string ChordOf(Type dialogType, Window dialog) =>
        (string?)dialogType.GetField("_chord", Any)!.GetValue(dialog) ?? "";

    /// <summary>照 <c>HotkeyScopeSmoke</c> 的做法直接喂键盘事件（不经过钩子）：先按 CapsLock，再按主键。</summary>
    private static void FeedChord(Type dialogType, Window dialog, Key holdFirst, Key? main = null)
    {
        var begin = dialogType.GetMethod("BeginCapture", Any)!;
        var onKey = dialogType.GetMethod("OnChordKeyDown", Any)!;
        var box = (TextBox)dialog.FindName("ChordBox");

        PresentationSource? source = PresentationSource.FromVisual(dialog)
            ?? PresentationSource.FromVisual((Visual)dialog.Content);
        if (source == null) throw new InvalidOperationException("录入框没有 PresentationSource");

        begin.Invoke(dialog, null);
        onKey.Invoke(dialog, new object[] { box, ChordKeyArgs(holdFirst, source) });
        if (main is { } key) onKey.Invoke(dialog, new object[] { box, ChordKeyArgs(key, source) });
    }

    private static KeyEventArgs ChordKeyArgs(Key key, PresentationSource source) =>
        new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };

    /// <summary>点对话框里的「确定 / 取消」（方法名就是 XAML 里挂的那个）。</summary>
    private static void ClickDialog(Type dialogType, Window dialog, string method) =>
        dialogType.GetMethod(method, Any)!.Invoke(dialog, new object?[] { dialog, new RoutedEventArgs() });

    /// <summary>事件参数表里某一行的输入框（行是「标签 + 控件」；进程 / 标题 / 类名再包一层 Grid）。</summary>
    private static TextBox? ParamBox(StackPanel host, string label)
    {
        foreach (Grid row in host.Children.OfType<Grid>())
        {
            string text = row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
            if (text != label) continue;

            FrameworkElement? input = row.Children.OfType<FrameworkElement>().Skip(1).FirstOrDefault();
            return input as TextBox ?? FindDescendant<TextBox>(input);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? node) where T : DependencyObject
    {
        if (node == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(node, i);
            if (child is T hit) return hit;
            if (FindDescendant<T>(child) is { } deep) return deep;
        }
        return null;
    }

    /// <summary>运行期热键表里绑到这个动作的条目数（键盘钩子按这一份表命中）。</summary>
    private static int LiveHotkeyCount(string actionId)
    {
        Type registry = Lt.GetType("LTools.Core.HotkeyRegistry", true)!;
        object entries = registry.GetProperty("Entries", Any)!.GetValue(null)!;
        int count = 0;
        foreach (object entry in (System.Collections.IEnumerable)entries)
        {
            object binding = entry.GetType().GetProperty("Binding")!.GetValue(entry)!;
            if (string.Equals(binding.GetType().GetProperty("ActionId")!.GetValue(binding) as string,
                    actionId, StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    // ============ 拖放驱动（真鼠标，照 tests/ShareSmoke/DragSmoke 的 Drive） ============

    private static DragDropEffects DragOnce(string file, Point to, Action? onHold, Action? onDone,
                                            Window host, Point? cancelTo = null)
    {
        var source = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Left = 40,
            Top = 120,
            Width = 140,
            Height = 140,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
        };

        var handle = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
            CornerRadius = new CornerRadius(8),
        };

        source.Content = handle;
        source.Show();
        Pump(source);

        DragDropEffects effect = DragDropEffects.None;
        handle.MouseLeftButtonDown += (_, _) =>
        {
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, new[] { file });
            effect = DragDrop.DoDragDrop(handle, data, DragDropEffects.Copy);
        };

        Point from = new(source.Left + source.Width / 2, source.Top + source.Height / 2);
        var driver = new Thread(() => Drive(from, to, onHold, onDone, cancelTo)) { IsBackground = true };
        driver.SetApartmentState(ApartmentState.STA);
        driver.Start();

        Wait(driver, host);
        source.Close();
        Pump(host);
        return effect;
    }

    private static void Drive(Point from, Point to, Action? onHold, Action? onDone, Point? cancelTo)
    {
        SetCursorPos((int)from.X, (int)from.Y);
        Thread.Sleep(200);
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(250);

        for (int step = 1; step <= 24; step++)
        {
            double t = step / 24.0;
            SetCursorPos((int)(from.X + (to.X - from.X) * t), (int)(from.Y + (to.Y - from.Y) * t));
            Thread.Sleep(20);
        }

        Thread.Sleep(250);
        onHold?.Invoke();

        // 停在网格上左右抖：每次移动都会重算落点，占位只要被清掉一次就会看出来。
        for (int i = 0; i < 40; i++)
        {
            SetCursorPos((int)to.X + (i % 2 == 0 ? -5 : 5), (int)to.Y + (i % 4 < 2 ? -3 : 3));
            Thread.Sleep(12);
        }

        onDone?.Invoke();
        Thread.Sleep(120);

        if (cancelTo is { } away)
        {
            for (int step = 1; step <= 12; step++)
            {
                double t = step / 12.0;
                SetCursorPos((int)(to.X + (away.X - to.X) * t), (int)(to.Y + (away.Y - to.Y) * t));
                Thread.Sleep(20);
            }

            Thread.Sleep(200);
        }
        else
        {
            SetCursorPos((int)to.X, (int)to.Y);
            Thread.Sleep(100);
        }

        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(300);
    }

    private static void Wait(Thread driver, Window? host)
    {
        var frame = new DispatcherFrame();
        var pump = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background,
            (_, _) => { if (!driver.IsAlive) frame.Continue = false; }, host?.Dispatcher);
        var deadline = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, host?.Dispatcher);

        pump.Start();
        deadline.Start();
        Dispatcher.PushFrame(frame);
        pump.Stop();
        deadline.Stop();
    }

    // ============ 视觉树 ============

    private static TileGridPanel? FindGrid(DependencyObject root)
    {
        if (root is TileGridPanel grid && Tiles(grid).Count > 0) return grid;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindGrid(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    /// <summary>真磁贴（按 <c>PanelTileRef.ActionId</c> 找）。</summary>
    private static List<Button> Tiles(TileGridPanel grid) =>
        grid.Children.OfType<Button>()
            .Where(b => b.Tag?.GetType().GetProperty("ActionId")?.GetValue(b.Tag) is string && b.IsVisible)
            .ToList();

    /// <summary>某个动作的磁贴按钮（按 PanelTileRef.ActionId 找）。</summary>
    private static Button? TileButtonOf(Window panel, string actionId)
    {
        if (panel.GetType().GetField("_tiles", Any)?.GetValue(panel) is not System.Collections.IEnumerable tiles)
            return null;
        foreach (Button button in tiles)
        {
            object? tref = button.Tag;
            if (tref?.GetType().GetProperty("ActionId")?.GetValue(tref) is string id && id == actionId)
                return button;
        }
        return null;
    }

    /// <summary>图标右上角那颗运行角标（挂在图标 chip 的 Grid 里，递归找）。</summary>
    private static Border? RunBadgeOf(Window panel, string actionId)
    {
        if (TileButtonOf(panel, actionId)?.Content is not DependencyObject content) return null;
        return FindRunBadge(content);
    }

    private static Border? FindRunBadge(DependencyObject node)
    {
        if (node is Border { Tag: "runBadge" } badge) return badge;

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            if (FindRunBadge(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        }
        return null;
    }

    /// <summary>磁贴右键菜单里用户看得到的标题（隐藏项不算）。</summary>
    private static List<string> MenuHeaders(Window panel, string actionId)
    {
        var menu = EnsureMenuOf(panel, TileButtonOf(panel, actionId));
        return menu?.Items.OfType<MenuItem>()
            .Where(item => item.Visibility == Visibility.Visible)
            .Select(item => item.Header?.ToString() ?? "")
            .ToList() ?? new List<string>();
    }

    /// <summary>场景标签按钮里的可见名称（内容 = 竖条 + TextBlock 的 StackPanel）。</summary>
    private static string TabTextOf(Button? tab) =>
        tab?.Content is Grid grid && grid.Children.OfType<StackPanel>().FirstOrDefault() is { } row
            ? row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? ""
            : "";

    /// <summary>面板右键菜单惰性构建：测试直接问窗口要菜单（必要时建一次）。</summary>
    private static ContextMenu? EnsureMenuOf(Window panel, FrameworkElement? target)
    {
        if (target == null) return null;
        return (ContextMenu?)panel.GetType().GetMethod("EnsureMenu", Any)!.Invoke(panel, new object?[] { target });
    }

    private static void Pump(Window? window, int ms = 150)
    {
        Dispatcher dispatcher = window?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, dispatcher);
        stop.Start();
        Dispatcher.PushFrame(frame);
        stop.Stop();
    }

    /// <summary>把一个窗口画成 PNG（给人看，不做断言；失败只打一行）。</summary>
    private static void SaveShot(Window window, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var dpi = VisualTreeHelper.GetDpi(window);
            var bmp = new RenderTargetBitmap(
                (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);

            bmp.Render(window);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(path);
            encoder.Save(file);
            Console.WriteLine("截图：" + path);
        }
        catch (Exception ex)
        {
            Console.WriteLine("截图失败：" + ex.Message);
        }
    }

    // ============ 反射小工具 ============

    private static object? Call(Type type, string name, params object?[] args) =>
        Find(type, name, args.Length).Invoke(null, args);

    private static object? Get(Type type, string name) => type.GetProperty(name, Any)!.GetValue(null);

    private static object? GetField(Type type, string name) => type.GetField(name, Any)?.GetValue(null);

    private static MethodInfo Find(Type type, string name, int count) =>
        type.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count)
        ?? throw new MissingMethodException(type.Name + "." + name + "/" + count);

    private static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine($"结果：pass={_pass} fail={_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]")}");
    }

    // ============ Win32 ============

    private const uint RightDown = 0x0008;
    private const uint RightUp = 0x0010;

    /// <summary>移到屏幕物理像素点。`SetCursorPos` 自己会生成 WM_MOUSEMOVE，别再叠相对的 mouse_event
    /// （相对移动会走系统鼠标加速，多次调用累积出几十像素的偏移，冒烟会把指针甩到菜单外）。</summary>
    private static void MouseDown(Window win)
    {
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(win, 160);
    }

    private static void MouseUp(Window win)
    {
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(win, 220);
    }

    private static void MoveSteps(Window win, Point from, Point to, int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            MoveTo(new Point(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t));
            Pump(win, 24);
        }
        MoveTo(to);
        Pump(win, 90);
    }

    private static void RaiseEscape(Window win)
    {
        var source = PresentationSource.FromVisual(win)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        win.RaiseEvent(args);
    }

    private static void MoveTo(Point p) => SetCursorPos((int)Math.Round(p.X), (int)Math.Round(p.Y));

    private static void RClick(Point p)
    {
        SetCursorPos((int)Math.Round(p.X), (int)Math.Round(p.Y));
        Thread.Sleep(60);
        mouse_event(RightDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(40);
        mouse_event(RightUp, 0, 0, 0, (IntPtr)0x1234ABCD);
    }

    /// <summary>元素在屏幕上的物理像素矩形（<c>PointToScreen</c> 给物理像素，尺寸按 DPI 换算）。</summary>
    private static Rect Rect(FrameworkElement e)
    {
        try
        {
            var origin = e.PointToScreen(new Point(0, 0));
            var scale = VisualTreeHelper.GetDpi(e);
            return new Rect(origin,
                new Size(e.ActualWidth * scale.DpiScaleX, e.ActualHeight * scale.DpiScaleY));
        }
        catch
        {
            return System.Windows.Rect.Empty;
        }
    }

    private static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    private static Point Center(FrameworkElement e) => Center(Rect(e));

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
}
