using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views.Controls;

namespace PanelManageDragSmoke;

/// <summary>
/// 面板管理拖动增强真窗口冒烟：分组重排 / 同组磁贴 / 滚轮 + 边缘自动滚动 / 左栏悬停跨场景落位 / 落盘与超级面板同步。
/// </summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint Wheel = 0x0800;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;

    private static int _pass, _fail;
    private static string _shotDir = "";

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        _shotDir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", "panel-manage-drag");
        Directory.CreateDirectory(_shotDir);

        string root = Path.Combine(Path.GetTempPath(), "ltools-panelmanagedrag-" + Guid.NewGuid().ToString("N")[..8]);
        string configPath = Path.Combine(root, "LTools.json");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            Directory.CreateDirectory(root);
            Type store = Lt.GetType("LTools.Features.ConfigStore", true)!;
            Type panels = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
            Call(store, "Initialize", configPath);

            var ids = new List<string>();
            for (int i = 0; i < 36; i++)
            {
                var action = new ActionDto { Name = $"拖拽动作 {i:00}", Icon = "app" };
                Call(store, "AddAction", action);
                ids.Add(action.Id);
            }
            Call(store, "Save");

            var config = (PanelConfig)Get(panels, "Current")!;
            config.Preferences.Width = 720;
            config.Preferences.Height = 600;
            config.Preferences.ShowGroupTitles = true;
            config.Global.Scenes.Clear();
            config.Context.Scenes.Clear();
            config.Context.Common.Clear();

            var scene1 = new PanelSceneDto
            {
                Id = "s1",
                Name = "场景一",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    Group("g1", "分组甲", ids.Skip(0).Take(4).ToArray()),
                    Group("g2", "分组乙", ids.Skip(4).Take(4).ToArray()),
                    Group("g3", "分组丙（长列表）", ids.Skip(8).Take(24).ToArray()),
                    Group("g4", "分组丁", ids.Skip(32).Take(1).ToArray()),
                },
            };
            var scene2 = new PanelSceneDto
            {
                Id = "s2",
                Name = "场景二",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    Group("g20", "目标分组", ids.Skip(33).Take(2).ToArray()),
                },
            };
            config.Global.Scenes.Add(scene1);
            config.Global.Scenes.Add(scene2);
            config.Global.ActiveSceneId = "s1";
            config.Context.Common.Add(Group("common1", "通用", new[] { ids[35] }));
            Call(panels, "Save");

            Type actionGroupStore = Lt.GetType("LTools.Config.ActionGroupStore", true)!;
            Call(actionGroupStore, "Modify", configPath, (Action<ActionGroupFile>)(f =>
            {
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-smoke",
                    Name = "拖拽组",
                    ActionIds = new List<string> { ids[0], ids[1] },
                });
            }));

            var view = new PanelManageView();
            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = view,
            };
            win.Show();
            win.Activate();
            Pump(win, 120);
            view.SelectScene("s1");
            view.Reload();
            win.UpdateLayout();
            Pump(win, 320);

            var scroll = (ScrollViewer)view.FindName("DetailScroll")!;
            var sceneList = (StackPanel)view.FindName("SceneList")!;
            var ghost = (Canvas)view.FindName("GhostLayer")!;

            Check("面板管理页打开且右侧详情可见", scroll.IsVisible && scroll.ActualHeight > 200,
                $"actual={scroll.ActualHeight:F0}");
            Check("初始分组顺序 g1,g2,g3,g4", CardOrder(view) == "g1,g2,g3,g4", CardOrder(view));
            Check("详情内容够长（可滚动）", scroll.ScrollableHeight > 60, $"scrollable={scroll.ScrollableHeight:F0}");
            SaveShot(win, Path.Combine(_shotDir, "00-panel-manage-initial.png"));

            // ============ ① 分组手柄拖动重排：g1 下移到 g2 后 ============
            var card1 = Card(view, "g1");
            var card2 = Card(view, "g2");
            var grip = card1 == null ? null : Descendants<Border>(card1)
                .FirstOrDefault(b => b.ToolTip is string tip && tip.Contains("拖动"));
            Check("分组卡片有拖动手柄（SizeAll 光标 + 提示）",
                grip != null && grip.Cursor == Cursors.SizeAll && grip.ToolTip is string tipText && tipText.Contains("拖动"),
                grip?.ToolTip?.ToString() ?? "未找到手柄");
            if (card1 != null && grip != null && card2 != null)
            {
                Point from = Center(Rect(grip));
                Rect g2Rect = Rect(card2);
                Point to = new(g2Rect.Left + g2Rect.Width / 2, g2Rect.Top + g2Rect.Height * 0.82);
                MoveTo(from);
                Pump(win, 120);
                MouseDown(win);
                MoveSteps(win, from, to, steps: 18);
                Pump(win, 180);
                bool indicator = ghost.Children.OfType<Border>()
                    .Any(b => b.Visibility == Visibility.Visible && Math.Abs(b.Height - 3) < 0.2);
                Check("拖动分组时显示插入指示线", indicator,
                    string.Join(",", ghost.Children.OfType<Border>().Select(b => $"{b.Height:F0}/{b.Visibility}")));
                Check("拖动中源分组卡片半透明", card1.Opacity < 0.9, card1.Opacity.ToString("F2"));
                SaveShot(win, Path.Combine(_shotDir, "01-group-drag-indicator.png"));
                MouseUp(win);
                Pump(win, 260);
            }

            Check("分组拖动后内存顺序 g2,g1,g3,g4", CurrentGroupOrder(panels, "s1") == "g2,g1,g3,g4",
                CurrentGroupOrder(panels, "s1"));
            Check("分组拖动后界面顺序 g2,g1,g3,g4", CardOrder(view) == "g2,g1,g3,g4", CardOrder(view));
            Check("分组顺序已立即写入 panel.json", DiskGroupOrder(configPath, "s1") == "g2,g1,g3,g4",
                DiskGroupOrder(configPath, "s1"));
            Check("落位后指示线已清理", !ghost.Children.OfType<Border>().Any(b => Math.Abs(b.Height - 3) < 0.2));

            // ============ ② 同组磁贴拖动重排：ids[0] 拖到 ids[2] 后面 ============
            var g1Card = Card(view, "g1");
            var sourceTile = g1Card == null ? null : Tile(g1Card, ids[0]);
            var ontoTile = g1Card == null ? null : Tile(g1Card, ids[2]);
            Check("g1 磁贴可见", sourceTile != null && ontoTile != null);
            if (sourceTile != null && ontoTile != null)
            {
                Point from = Center(Rect(sourceTile));
                Rect target = Rect(ontoTile);
                Point to = new(target.Left + target.Width * 0.78, target.Top + target.Height / 2);
                MoveTo(from);
                Pump(win, 120);
                MouseDown(win);
                MoveSteps(win, from, to, steps: 14);
                Pump(win, 120);
                MouseUp(win);
                Pump(win, 260);
            }
            Check("同组磁贴重排：a1 到 a3 后",
                CurrentGroupActions(panels, "s1", "g1") == $"{ids[1]},{ids[2]},{ids[0]},{ids[3]}",
                CurrentGroupActions(panels, "s1", "g1"));
            Check("同组重排不改分组顺序", CardOrder(view) == "g2,g1,g3,g4", CardOrder(view));

            // ============ ③ 拖动中滚轮滚动 + 下边缘自动滚动 + Esc 取消不写 ============
            scroll.ScrollToTop();
            win.UpdateLayout();
            Pump(win, 160);
            var g2Card = Card(view, "g2");
            var wheelSource = g2Card == null ? null : Tile(g2Card, ids[4]);
            Check("滚轮测试源磁贴可见", wheelSource != null);
            if (wheelSource != null)
            {
                Point from = Center(Rect(wheelSource));
                Rect detailRect = Rect(scroll);
                Point mid = new(detailRect.Left + detailRect.Width * 0.55, detailRect.Top + detailRect.Height * 0.42);
                MoveTo(from);
                Pump(win, 100);
                MouseDown(win);
                MoveSteps(win, from, mid, steps: 14);
                Pump(win, 120);

                double beforeWheel = scroll.VerticalOffset;
                MoveTo(mid);
                Pump(win, 60);
                mouse_event(Wheel, 0, 0, unchecked((uint)-120), (IntPtr)0x1234ABCD);
                Pump(win, 180);
                mouse_event(Wheel, 0, 0, unchecked((uint)-120), (IntPtr)0x1234ABCD);
                Pump(win, 200);
                double afterWheel = scroll.VerticalOffset;
                Check("拖动中滚轮滚动右侧容器", afterWheel > beforeWheel + 10, $"offset {beforeWheel:F1} -> {afterWheel:F1}");
                Check("滚轮滚动后幽灵仍在", ghost.Children.Count > 0, ghost.Children.Count.ToString());

                Point edge = new(detailRect.Left + detailRect.Width * 0.55, detailRect.Bottom - 18);
                MoveTo(edge);
                Pump(win, 100);
                double beforeAuto = scroll.VerticalOffset;
                Pump(win, 520);
                double afterAuto = scroll.VerticalOffset;
                Check("靠近下边缘自动向下滚动", afterAuto > beforeAuto + 10, $"offset {beforeAuto:F1} → {afterAuto:F1}");

                SaveShot(win, Path.Combine(_shotDir, "02-auto-scroll-dragging.png"));
                RaiseEscape(win);
                Pump(win, 180);
                Check("Esc 取消不写模型", CurrentGroupActions(panels, "s1", "g2") == $"{ids[4]},{ids[5]},{ids[6]},{ids[7]}",
                    CurrentGroupActions(panels, "s1", "g2"));
                Check("Esc 取消后幽灵已清理", ghost.Children.Count == 0, ghost.Children.Count.ToString());

                double stopped = scroll.VerticalOffset;
                Pump(win, 360);
                Check("Esc 取消后自动滚动计时器停止", Math.Abs(scroll.VerticalOffset - stopped) < 1.0,
                    $"{stopped:F1} → {scroll.VerticalOffset:F1}");
            }

            // ============ ④ 悬停左侧场景栏自动切换 + 跨场景落位 ============
            scroll.ScrollToTop();
            win.UpdateLayout();
            Pump(win, 160);
            var scene2Row = sceneList.Children.OfType<Button>().FirstOrDefault(b => b.CommandParameter as string == "s2");
            var crossSource = Card(view, "g2") is { } g2First ? Tile(g2First, ids[4]) : null;
            Check("悬停测试的场景行 / 源磁贴都在", scene2Row != null && crossSource != null);
            if (scene2Row != null && crossSource != null)
            {
                Point from = Center(Rect(crossSource));
                Point row = Center(Rect(scene2Row));
                MoveTo(from);
                Pump(win, 100);
                MouseDown(win);
                MoveSteps(win, from, row, steps: 20);
                Pump(win, 120);

                double hoverOffset = scroll.VerticalOffset;
                Check("悬停左侧场景栏不会触发右侧自动滚动", Math.Abs(scroll.VerticalOffset - hoverOffset) < 0.5,
                    $"{hoverOffset:F1} → {scroll.VerticalOffset:F1}");

                // 刚到 0.3s：还没到 0.65s 阈值，仍在原场景。
                Pump(win, 260);
                Check("悬停未到阈值不切换场景", SelectedKey(view) == "s1", SelectedKey(view));
                Check("悬停左侧时右侧详情未误滚动", Math.Abs(scroll.VerticalOffset - hoverOffset) < 0.5,
                    $"{hoverOffset:F1} → {scroll.VerticalOffset:F1}");

                Pump(win, 480);
                Check("悬停约 0.65s 后切到场景二", SelectedKey(view) == "s2", SelectedKey(view));
                Check("切换后右侧显示场景二的目标分组", CardOrder(view) == "g20", CardOrder(view));
                Check("切换后幽灵仍在（拖动未中断）", ghost.Children.Count > 0, ghost.Children.Count.ToString());
                SaveShot(win, Path.Combine(_shotDir, "03-scene-hover-switched.png"));

                var targetCard = Card(view, "g20");
                var targetGrid = targetCard == null ? null : Descendants<TileGridPanel>(targetCard).FirstOrDefault();
                Check("切换后目标分组网格可见", targetGrid != null);
                if (targetGrid != null)
                {
                    Rect gridRect = Rect(targetGrid);
                    Point drop = new(gridRect.Left + Math.Min(24, gridRect.Width * 0.08),
                        gridRect.Top + Math.Min(30, gridRect.Height * 0.5));
                    MoveSteps(win, row, drop, steps: 16);
                    Pump(win, 180);
                    MouseUp(win);
                    Pump(win, 320);
                }
            }

            Check("跨场景落盘：源分组移除了动作",
                CurrentGroupActions(panels, "s1", "g2") == $"{ids[5]},{ids[6]},{ids[7]}",
                CurrentGroupActions(panels, "s1", "g2"));
            Check("跨场景落盘：目标分组插入到开头",
                CurrentGroupActions(panels, "s2", "g20") == $"{ids[4]},{ids[33]},{ids[34]}",
                CurrentGroupActions(panels, "s2", "g20"));
            Check("跨场景落位后当前仍是场景二", SelectedKey(view) == "s2", SelectedKey(view));
            SaveShot(win, Path.Combine(_shotDir, "04-cross-scene-dropped.png"));

            // ============ ⑤ 重读配置 + 重新打开面板管理 + 超级面板顺序同步 ============
            win.Close();
            Pump(null, 120);

            Call(panels, "Reload");
            Check("从 panel.json 重读后分组顺序一致", CurrentGroupOrder(panels, "s1") == "g2,g1,g3,g4",
                CurrentGroupOrder(panels, "s1"));
            Check("从 panel.json 重读后跨场景移动仍在",
                CurrentGroupActions(panels, "s2", "g20") == $"{ids[4]},{ids[33]},{ids[34]}",
                CurrentGroupActions(panels, "s2", "g20"));

            var reopenView = new PanelManageView();
            var reopen = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = reopenView,
            };
            reopen.Show();
            Pump(reopen, 100);
            reopenView.SelectScene("s1");
            reopenView.Reload();
            reopen.UpdateLayout();
            Pump(reopen, 260);
            Check("重开面板管理分组顺序一致", CardOrder(reopenView) == "g2,g1,g3,g4", CardOrder(reopenView));
            reopen.Close();
            Pump(null, 100);

            Type panelType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
            var super = (Window)Activator.CreateInstance(panelType, Any, null, new object?[] { null, 0, 0 }, null)!;
            super.WindowStartupLocation = WindowStartupLocation.Manual;
            super.Left = 120;
            super.Top = 80;
            super.Width = 760;
            super.Height = 560;
            super.Show();
            Pump(super, 360);
            var globalGroups = (StackPanel)GetField(super, "GlobalGroups")!;
            string superOrder = string.Join(",", globalGroups.Children.OfType<StackPanel>()
                .Where(block => block.Tag is PanelGroupDto)
                .Select(block => ((PanelGroupDto)block.Tag).Id));
            Check("超级面板按新顺序显示分组", superOrder == "g2,g1,g3,g4", superOrder);
            SaveShot(super, Path.Combine(_shotDir, "05-superpanel-order.png"));
            super.Close();
            Pump(null, 120);

            // ============ ⑥ 设置页分组跨区域拖拽 + 菜单目标 + 跨区域合并 ============
            var crossView = new PanelManageView();
            var crossWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = crossView,
            };
            crossWin.Show();
            Pump(crossWin, 100);
            crossView.SelectScene("s1");
            crossView.Reload();
            crossWin.UpdateLayout();
            Pump(crossWin, 280);

            var crossCardG4 = Card(crossView, "g4");
            ContextMenu? g4Menu = crossCardG4?.ContextMenu;
            Check("设置分组右键菜单存在", g4Menu != null);
            List<MenuItem> transferRoots = g4Menu?.Items.OfType<MenuItem>()
                .Where(m => m.Header?.ToString() is "移动到场景" or "合并到分组" or "合并到场景")
                .ToList() ?? new List<MenuItem>();
            Check("设置分组菜单含移动到场景/合并到分组/合并到场景", transferRoots.Count == 3,
                string.Join(",", transferRoots.Select(m => m.Header)));
            MenuItem? moveRoot = transferRoots.FirstOrDefault(m => (string?)m.Header == "移动到场景");
            List<string> moveHeads = moveRoot?.Items.OfType<MenuItem>()
                .Where(m => (string?)m.Tag == "TargetSection")
                .Select(m => m.Header?.ToString() ?? "").ToList() ?? new List<string>();
            List<string> moveLeaves = moveRoot?.Items.OfType<MenuItem>()
                .Where(m => (string?)m.Tag != "TargetSection")
                .Select(m => m.Header?.ToString() ?? "").ToList() ?? new List<string>();
            Check("设置移动到场景子菜单按区域分组标题", moveHeads.Contains("全局场景") && moveHeads.Contains("通用"),
                string.Join(",", moveHeads));
            Check("设置移动到场景跨区域列目标且排除源场景",
                moveLeaves.Contains("场景二") && moveLeaves.Contains("通用") && !moveLeaves.Contains("场景一"),
                string.Join(" | ", moveLeaves));
            MenuItem? mergeGroupRoot = transferRoots.FirstOrDefault(m => (string?)m.Header == "合并到分组");
            List<string> mergeGroupLeaves = mergeGroupRoot?.Items.OfType<MenuItem>()
                .Where(m => (string?)m.Tag != "TargetSection")
                .Select(m => m.Header?.ToString() ?? "").ToList() ?? new List<string>();
            Check("设置合并到分组排除源分组并含跨区目标",
                mergeGroupLeaves.Any(h => h.StartsWith("通用 · ", StringComparison.Ordinal))
                && mergeGroupLeaves.Any(h => h.StartsWith("场景二 · ", StringComparison.Ordinal))
                && !mergeGroupLeaves.Any(h => h.StartsWith("场景一 · 分组丁", StringComparison.Ordinal)),
                string.Join(" | ", mergeGroupLeaves));

            MenuItem? pickGroupRoot = g4Menu?.Items.OfType<MenuItem>()
                .FirstOrDefault(m => (m.Header as string) == "从动作组添加");
            MenuItem? pickGroupLeaf = pickGroupRoot?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string) == "拖拽组（2）");
            Check("设置分组菜单含「从动作组添加」且列出动作组",
                pickGroupLeaf != null,
                string.Join(" / ", pickGroupRoot?.Items.OfType<MenuItem>()
                    .Select(i => i.Header) ?? Array.Empty<object?>()));
            pickGroupLeaf?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(crossWin, 350);
            var crossConfigNow = (PanelConfig)Get(panels, "Current")!;
            PanelGroupDto? g4MergeTarget = crossConfigNow.Global.Scenes
                .First(s => s.Id == "s1").Groups.FirstOrDefault(g => g.Id == "g4");
            var crossStatus = (TextBlock?)crossView.FindName("StatusText");
            Check("设置分组「从动作组添加」：并入末尾并提示",
                g4MergeTarget != null
                && g4MergeTarget.Actions.SequenceEqual(new[] { ids[32], ids[0], ids[1] })
                && crossStatus?.Text == "已从动作组「拖拽组」并入 2 个动作，跳过重复 0 个",
                (g4MergeTarget == null ? "" : string.Join(",", g4MergeTarget.Actions))
                + " / " + (crossStatus?.Text ?? ""));
            ActionGroupFile groupFileCheck = (ActionGroupFile)Call(actionGroupStore, "Read", configPath)!;
            Check("设置分组「从动作组添加」：动作组保持不变",
                groupFileCheck.Groups.Count == 1
                && groupFileCheck.Groups[0].ActionIds.SequenceEqual(new[] { ids[0], ids[1] }));
            if (g4MergeTarget != null)
            {
                g4MergeTarget.Actions.Clear();
                g4MergeTarget.Actions.Add(ids[32]);
                Call(panels, "Save");
                crossView.Reload();
                crossWin.UpdateLayout();
                Pump(crossWin, 250);
            }

            var crossSceneList = (StackPanel)crossView.FindName("SceneList")!;
            var crossGhost = (Canvas)crossView.FindName("GhostLayer")!;
            var crossScroll = (ScrollViewer)crossView.FindName("DetailScroll")!;

            // 拖分组 g2 到左侧场景二行：未到 0.65s 不切，到点切换后幽灵仍在，松手落到场景二末尾。
            var s2Row = crossSceneList.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "s2");
            var crossCardG2 = Card(crossView, "g2");
            var grip2 = crossCardG2 == null ? null : Descendants<Border>(crossCardG2)
                .FirstOrDefault(b => b.ToolTip is string tip && tip.Contains("拖动"));
            Check("设置分组跨场景拖拽前置（g2 卡片 / 手柄 / 场景二行）",
                crossCardG2 != null && grip2 != null && s2Row != null);
            if (crossCardG2 != null && grip2 != null && s2Row != null)
            {
                Point from = Center(Rect(grip2));
                Point row = Center(Rect(s2Row));
                MoveTo(from);
                Pump(crossWin, 120);
                MouseDown(crossWin);
                MoveSteps(crossWin, from, row, steps: 16);
                Pump(crossWin, 240);
                Check("拖分组悬停场景行未到 0.65s 不切换", SelectedKey(crossView) == "s1",
                    SelectedKey(crossView));
                Check("拖分组悬停中幽灵在场", crossGhost.Children.Count > 0, crossGhost.Children.Count.ToString());
                Pump(crossWin, 500);
                Check("拖分组悬停约 0.65s 切到场景二", SelectedKey(crossView) == "s2",
                    SelectedKey(crossView));
                Check("拖分组切场景后幽灵仍在", crossGhost.Children.Count > 0, crossGhost.Children.Count.ToString());
                SaveShot(crossWin, Path.Combine(_shotDir, "06-group-drag-hover-scene.png"));
                MouseUp(crossWin);   // 仍在场景二行上松手 → 落到场景二末尾
                Pump(crossWin, 320);
            }
            Check("拖分组到场景行：源场景移除 g2", CurrentGroupOrder(panels, "s1") == "g1,g3,g4",
                CurrentGroupOrder(panels, "s1"));
            Check("拖分组到场景行：目标场景末尾追加 g2", CurrentGroupOrder(panels, "s2") == "g20,g2",
                CurrentGroupOrder(panels, "s2"));
            Check("拖分组跨场景保留动作引用",
                CurrentGroupActions(panels, "s2", "g2") == $"{ids[5]},{ids[6]},{ids[7]}",
                CurrentGroupActions(panels, "s2", "g2"));
            Check("拖分组跨场景落位后当前场景为场景二", SelectedKey(crossView) == "s2", SelectedKey(crossView));
            SaveShot(crossWin, Path.Combine(_shotDir, "07-group-dropped-scene.png"));

            // 回到场景一，再把分组 g3 跨区域拖到左侧「通用」行。
            crossView.SelectScene("s1");
            crossView.Reload();
            crossWin.UpdateLayout();
            Pump(crossWin, 260);
            var commonRow = crossSceneList.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "common");
            var g3Card = Card(crossView, "g3");
            var grip3 = g3Card == null ? null : Descendants<Border>(g3Card)
                .FirstOrDefault(b => b.ToolTip is string tip && tip.Contains("拖动"));
            Check("设置分组跨区拖拽前置（g3 卡片 / 通用行）", g3Card != null && grip3 != null && commonRow != null);
            if (g3Card != null && grip3 != null && commonRow != null)
            {
                Point from = Center(Rect(grip3));
                Point row = Center(Rect(commonRow));
                MoveTo(from);
                Pump(crossWin, 120);
                MouseDown(crossWin);
                MoveSteps(crossWin, from, row, steps: 16);
                Pump(crossWin, 760);
                Check("拖分组悬停切换到通用区", SelectedKey(crossView) == "common", SelectedKey(crossView));
                Check("拖分组切到通用区后幽灵仍在", crossGhost.Children.Count > 0, crossGhost.Children.Count.ToString());
                MouseUp(crossWin);
                Pump(crossWin, 320);
            }
            Check("拖分组到通用行：通用末尾追加 g3", CommonGroupIds(panels) == "common1,g3",
                CommonGroupIds(panels));
            Check("拖分组到通用行：动作顺序与引用保留",
                CurrentGroupActionsInAny(panels, "g3") == string.Join(",", ids.Skip(8).Take(24)),
                CurrentGroupActionsInAny(panels, "g3"));
            Check("拖分组跨区后源场景一剩 g1,g4", CurrentGroupOrder(panels, "s1") == "g1,g4",
                CurrentGroupOrder(panels, "s1"));
            Check("拖分组跨区后无残留幽灵", crossGhost.Children.Count == 0, crossGhost.Children.Count.ToString());
            SaveShot(crossWin, Path.Combine(_shotDir, "08-group-dropped-common.png"));

            crossWin.Close();
            Pump(null, 120);
            Call(panels, "Reload");
            Check("重读配置后拖分组跨场景 / 跨区落盘一致",
                CurrentGroupOrder(panels, "s1") == "g1,g4"
                && CurrentGroupOrder(panels, "s2") == "g20,g2"
                && CommonGroupIds(panels) == "common1,g3",
                $"{CurrentGroupOrder(panels, "s1")} | {CurrentGroupOrder(panels, "s2")} | {CommonGroupIds(panels)}");

            // 菜单背后的数据操作：跨区域合并到分组 + 合并到场景（真实确认框与菜单点击见真窗口 harness）。
            var crossConfig = (PanelConfig)Get(panels, "Current")!;
            var onlyScene1 = crossConfig.Global.Scenes.First(s => s.Id == "s1");
            var scene2Now = crossConfig.Global.Scenes.First(s => s.Id == "s2");
            var g1Now = onlyScene1.Groups.First(g => g.Id == "g1");
            var common1Now = crossConfig.Context.Common.First(g => g.Id == "common1");
            object mergeGroupResult = Call(panels, "MergeGroupIntoGroup", g1Now, onlyScene1.Groups, common1Now)!;
            Check("跨区域合并到分组返回并入 4 / 跳过 0",
                Prop(mergeGroupResult, "Merged") is true
                && Prop(mergeGroupResult, "Added") is int mgAdded && mgAdded == 4
                && Prop(mergeGroupResult, "Skipped") is int mgSkipped && mgSkipped == 0,
                string.Join(",", common1Now.Actions));
            Check("合并到分组删除源分组并追加目标末尾",
                onlyScene1.Groups.Count == 1 && onlyScene1.Groups[0].Id == "g4"
                && common1Now.Actions.SequenceEqual(new[] { ids[35], ids[1], ids[2], ids[0], ids[3] }),
                $"{CommonGroupIds(panels)} | {string.Join(",", common1Now.Actions)}");

            var g3Now = crossConfig.Context.Common.First(g => g.Id == "g3");
            var g20Now = scene2Now.Groups.First(g => g.Id == "g20");
            object mergeSceneResult = Call(panels, "MergeGroupIntoScene", g3Now,
                crossConfig.Context.Common, scene2Now.Groups, "场景二")!;
            var expectedG3 = ids.Skip(8).Take(24).ToArray();
            Check("跨区域合并到场景返回并入 24 / 跳过 0",
                Prop(mergeSceneResult, "Merged") is true
                && Prop(mergeSceneResult, "Added") is int msAdded && msAdded == 24
                && Prop(mergeSceneResult, "Skipped") is int msSkipped && msSkipped == 0
                && Prop(mergeSceneResult, "TargetGroupName") as string == "目标分组",
                string.Join(",", g20Now.Actions.TakeLast(5)));
            Check("合并到场景并入目标首组末尾",
                g20Now.Actions.Count == 3 + 24
                && g20Now.Actions.Skip(3).SequenceEqual(expectedG3),
                $"count={g20Now.Actions.Count}");
            Check("合并到场景删除通用源分组且其它组保留",
                CommonGroupIds(panels) == "common1", CommonGroupIds(panels));

            Call(panels, "Reload");
            var reloaded = (PanelConfig)Get(panels, "Current")!;
            Check("重读后跨区域合并结果已落盘",
                CurrentGroupOrder(panels, "s1") == "g4"
                && CurrentGroupOrder(panels, "s2") == "g20,g2"
                && CommonGroupIds(panels) == "common1"
                && CurrentGroupActionsInAny(panels, "common1") == string.Join(",", new[] { ids[35], ids[1], ids[2], ids[0], ids[3] })
                && CurrentGroupActionsInAny(panels, "g20") == string.Join(",", new[] { ids[4], ids[33], ids[34] }.Concat(expectedG3)),
                $"{CurrentGroupOrder(panels, "s1")} | {CommonGroupIds(panels)}");
            _ = reloaded;
            _ = app;

            // ============ ⑦ 设置页磁贴跨区域拖动：直落左栏场景行 + 悬停跨区切换后落位 ============
            var tileView = new PanelManageView();
            var tileWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = tileView,
            };
            tileWin.Show();
            Pump(tileWin, 100);
            tileView.SelectScene("s1");
            tileView.Reload();
            tileWin.UpdateLayout();
            Pump(tileWin, 280);

            var tileSceneList = (StackPanel)tileView.FindName("SceneList")!;
            var tileGhost = (Canvas)tileView.FindName("GhostLayer")!;

            // 全局 s1 的磁贴直接拖到「通用」场景行松手：目标通用第一组末尾，源空组保留。
            var s1TileCard = Card(tileView, "g4");
            var globalTile = s1TileCard == null ? null : Tile(s1TileCard, ids[32]);
            var tileCommonRow = tileSceneList.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "common");
            Check("设置磁贴跨区直拖前置（g4 磁贴 / 通用行）", globalTile != null && tileCommonRow != null);
            if (globalTile != null && tileCommonRow != null)
            {
                Point from = Center(Rect(globalTile));
                Point row = Center(Rect(tileCommonRow));
                MoveTo(from);
                Pump(tileWin, 100);
                MouseDown(tileWin);
                MoveSteps(tileWin, from, row, steps: 10);
                MouseUp(tileWin);
                Pump(tileWin, 320);
            }
            Check("设置磁贴直落通用行：通用第一组末尾追加",
                CurrentGroupActionsInAny(panels, "common1") == $"{ids[35]},{ids[1]},{ids[2]},{ids[0]},{ids[3]},{ids[32]}",
                CurrentGroupActionsInAny(panels, "common1"));
            Check("设置磁贴直落通用行：源分组保留且为空、未强行切换左栏",
                CurrentGroupActions(panels, "s1", "g4") == "" && SelectedKey(tileView) == "s1",
                $"g4=[{CurrentGroupActions(panels, "s1", "g4")}] selected={SelectedKey(tileView)}");
            SaveShot(tileWin, Path.Combine(_shotDir, "09-tile-direct-cross-area.png"));

            // 通用区磁贴拖到全局场景二行停留 0.65s：切换右侧到场景二，幽灵不断，继续拖入目标分组。
            tileView.SelectScene("common");
            tileView.Reload();
            tileWin.UpdateLayout();
            Pump(tileWin, 260);
            var commonCard = Card(tileView, "common1");
            var commonTile = commonCard == null ? null : Tile(commonCard, ids[35]);
            var tileS2Row = tileSceneList.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == "s2");
            Check("设置磁贴跨区悬停前置（通用磁贴 / 场景二行）", commonTile != null && tileS2Row != null);
            if (commonTile != null && tileS2Row != null)
            {
                Point from = Center(Rect(commonTile));
                Point row = Center(Rect(tileS2Row));
                MoveTo(from);
                Pump(tileWin, 100);
                MouseDown(tileWin);
                MoveSteps(tileWin, from, row, steps: 16);
                Pump(tileWin, 220);
                Check("设置磁贴拖到另一区场景行未到 0.65s 不切换",
                    SelectedKey(tileView) == "common", SelectedKey(tileView));
                Pump(tileWin, 520);
                Check("设置磁贴悬停约 0.65s 切到全局场景二",
                    SelectedKey(tileView) == "s2", SelectedKey(tileView));
                Check("设置磁贴切换场景后幽灵仍在",
                    tileGhost.Children.Count > 0, tileGhost.Children.Count.ToString());

                var targetCard = Card(tileView, "g20");
                var targetGrid = targetCard == null ? null : Descendants<TileGridPanel>(targetCard).FirstOrDefault();
                Check("设置磁贴切换后目标场景网格可见", targetGrid != null);
                if (targetGrid != null)
                {
                    Rect gr = Rect(targetGrid);
                    Point drop = new(gr.Left + Math.Min(34, gr.Width * 0.12), gr.Top + Math.Min(34, gr.Height * 0.5));
                    MoveSteps(tileWin, row, drop, steps: 16);
                    Pump(tileWin, 140);
                    MouseUp(tileWin);
                    Pump(tileWin, 320);
                }
            }
            string[] g20After = CurrentGroupActions(panels, "s2", "g20").Split(',');
            Check("设置磁贴悬停跨区落位：场景二目标组含动作",
                g20After.Contains(ids[35]) && g20After.Length == 28,
                $"count={g20After.Length} actions=[{string.Join(",", g20After)}]");
            Check("设置磁贴悬停跨区落位：通用源分组移除该动作",
                CurrentGroupActionsInAny(panels, "common1") == $"{ids[1]},{ids[2]},{ids[0]},{ids[3]},{ids[32]}",
                CurrentGroupActionsInAny(panels, "common1"));
            SaveShot(tileWin, Path.Combine(_shotDir, "10-tile-hover-cross-area.png"));

            tileWin.Close();
            Pump(null, 120);
            Call(panels, "Reload");
            Check("重读配置后设置磁贴跨区域落盘一致",
                CurrentGroupActions(panels, "s1", "g4") == ""
                && CurrentGroupActionsInAny(panels, "common1") == $"{ids[1]},{ids[2]},{ids[0]},{ids[3]},{ids[32]}"
                && CurrentGroupActions(panels, "s2", "g20").Split(',').Contains(ids[35]),
                $"g4=[{CurrentGroupActions(panels, "s1", "g4")}] common1=[{CurrentGroupActionsInAny(panels, "common1")}] g20tail=[{CurrentGroupActions(panels, "s2", "g20").Split(',').LastOrDefault()}]");

            // ============ ⑧ 场景行拖动重排：全局 / 上下文根 / 同父兄弟 / 跨类别 no-op / 通用固定 / Esc 取消 ============
            PanelSceneDto MakeScene(string id, string name, string? parent = null, bool enabled = true) => new()
            {
                Id = id,
                Name = name,
                Icon = "app",
                Enabled = enabled,
                ParentId = parent,
                Groups = new List<PanelGroupDto> { Group(id + "g", "开始", Array.Empty<string>()) },
            };

            var sceneCfg = (PanelConfig)Get(panels, "Current")!;
            sceneCfg.Global.Scenes.Clear();
            sceneCfg.Context.Scenes.Clear();
            sceneCfg.Global.Scenes.AddRange(new[]
            {
                MakeScene("g1", "全局一"),
                MakeScene("g2", "全局二"),
                MakeScene("gOff", "停用全局", enabled: false),
                MakeScene("g3", "全局三"),
            });
            sceneCfg.Global.ActiveSceneId = "g1";
            sceneCfg.Context.Scenes.AddRange(new[]
            {
                MakeScene("r1", "根一"),
                MakeScene("c1", "子一", parent: "r1"),
                MakeScene("c2", "子二", parent: "r1"),
                MakeScene("r2", "根二"),
                MakeScene("c3", "子三", parent: "r2"),
            });
            Call(panels, "Save");

            var sceneView = new PanelManageView();
            var sceneWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = sceneView,
            };
            sceneWin.Show();
            sceneWin.Activate();
            Pump(sceneWin, 100);
            sceneView.SelectScene("g1");
            sceneView.Reload();
            sceneWin.UpdateLayout();
            Pump(sceneWin, 260);

            var sList = (StackPanel)sceneView.FindName("SceneList")!;
            var sGhost = (Canvas)sceneView.FindName("GhostLayer")!;
            var sStatus = (TextBlock)sceneView.FindName("StatusText")!;
            Button? SRow(string key) => sList.Children.OfType<Button>()
                .FirstOrDefault(b => b.CommandParameter as string == key);
            string SRowOrder() => string.Join(",", sList.Children.OfType<Button>()
                .Select(b => b.CommandParameter as string ?? ""));
            string SGlobalIds() => string.Join(",", ((PanelConfig)Get(panels, "Current")!)
                .Global.Scenes.Select(s => s.Id));
            string SContextIds() => string.Join(",", ((PanelConfig)Get(panels, "Current")!)
                .Context.Scenes.Select(s => s.Id));
            bool SIndicatorVisible() => sGhost.Children.OfType<Border>()
                .Any(b => b.Visibility == Visibility.Visible && Math.Abs(b.Height - 2) < 0.2);

            // 通用行固定：按住拖动不出幽灵、不改模型。
            var sCommonRow = SRow("common");
            Check("⑧ 设置页含停用全局行 / 上下文根与子行 / 通用行",
                SRow("gOff") != null && SRow("r1") != null && SRow("c1") != null && sCommonRow != null,
                SRowOrder());
            if (sCommonRow != null && SRow("g1") is { } g1ForCommon)
            {
                Point cf = Center(Rect(sCommonRow));
                Point ct = Center(Rect(g1ForCommon));
                MoveTo(cf);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, cf, ct, steps: 10);
                Pump(sceneWin, 90);
                Check("⑧ 通用行不可拖（无幽灵 / 无指示线）",
                    sGhost.Children.Count == 0 && !SIndicatorVisible(),
                    $"ghost={sGhost.Children.Count}");
                MouseUp(sceneWin);
                Pump(sceneWin, 220);
            }
            Check("⑧ 拖动通用行不改场景顺序", SGlobalIds() == "g1,g2,gOff,g3" && SContextIds() == "r1,c1,c2,r2,c3");

            // 全局行 g1 拖到 g2 后面：半透明源 + 2px 指示线 + 落盘 + 保持选中 / 详情 / 状态栏。
            var g1Row = SRow("g1");
            var g2Row = SRow("g2");
            Check("⑧ 全局场景行在", g1Row != null && g2Row != null);
            if (g1Row != null && g2Row != null)
            {
                Point from = Center(Rect(g1Row));
                Rect tr = Rect(g2Row);
                Point to = new(tr.Left + tr.Width / 2, tr.Top + tr.Height * 0.82);
                MoveTo(from);
                Pump(sceneWin, 100);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 14);
                Pump(sceneWin, 120);
                Check("⑧ 拖动全局场景行显示 2px 插入指示线", SIndicatorVisible(),
                    string.Join(",", sGhost.Children.OfType<Border>().Select(b => $"{b.Height:F0}/{b.Visibility}")));
                Check("⑧ 拖动中源场景行半透明", g1Row.Opacity < 0.9, g1Row.Opacity.ToString("F2"));
                SaveShot(sceneWin, Path.Combine(_shotDir, "11-scene-row-drag-indicator.png"));
                MouseUp(sceneWin);
                Pump(sceneWin, 300);
            }
            Check("⑧ 全局场景行重排：g1 到 g2 后且停用行保留",
                SGlobalIds() == "g2,g1,gOff,g3", SGlobalIds());
            Check("⑧ 全局场景行重排后 SceneList 顺序一致",
                SRowOrder().StartsWith("g2,g1,gOff,g3,", StringComparison.Ordinal), SRowOrder());
            Check("⑧ 全局场景行重排后仍选中原场景且详情保持",
                SelectedKey(sceneView) == "g1" && CardOrder(sceneView) == "g1g",
                $"selected={SelectedKey(sceneView)} detail={CardOrder(sceneView)}");
            Check("⑧ 全局场景行重排后状态栏提示", sStatus.Text == "场景顺序已保存", sStatus.Text);
            Check("⑧ 场景行拖动结束幽灵与指示线清理",
                sGhost.Children.Count == 0 && !SIndicatorVisible(), sGhost.Children.Count.ToString());

            // 未过阈值仍是点击选中。
            var g3Row = SRow("g3");
            if (g3Row != null)
            {
                Point p = Center(Rect(g3Row));
                MoveTo(p);
                Pump(sceneWin, 80);
                MouseDown(sceneWin);
                MouseUp(sceneWin);
                Pump(sceneWin, 200);
            }
            Check("⑧ 场景行未拖动仍点击选中", SelectedKey(sceneView) == "g3", SelectedKey(sceneView));
            sceneView.SelectScene("g1");
            sceneWin.UpdateLayout();
            Pump(sceneWin, 180);

            // 上下文根 r1 拖到 r2 后（子行不跟错父）。
            var r1Row = SRow("r1");
            var r2Row = SRow("r2");
            Check("⑧ 上下文根场景行在", r1Row != null && r2Row != null);
            if (r1Row != null && r2Row != null)
            {
                Point from = Center(Rect(r1Row));
                Rect tr = Rect(r2Row);
                Point to = new(tr.Left + tr.Width / 2, tr.Top + tr.Height * 0.82);
                MoveTo(from);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 14);
                Pump(sceneWin, 100);
                Check("⑧ 根场景拖动出现指示线", SIndicatorVisible());
                MouseUp(sceneWin);
                Pump(sceneWin, 280);
            }
            Check("⑧ 上下文根重排：只换根槽位、子场景归属不变",
                SContextIds() == "r2,c1,c2,r1,c3", SContextIds());
            Check("⑧ 上下文根重排后界面顺序按层级重建",
                SRowOrder() == "g2,g1,gOff,g3,common,r2,c3,r1,c1,c2", SRowOrder());

            // 同父兄弟 c1 拖到 c2 后。
            var c1Row = SRow("c1");
            var c2Row = SRow("c2");
            Check("⑧ 同父子场景行在", c1Row != null && c2Row != null);
            if (c1Row != null && c2Row != null)
            {
                Point from = Center(Rect(c1Row));
                Rect tr = Rect(c2Row);
                Point to = new(tr.Left + tr.Width / 2, tr.Top + tr.Height * 0.82);
                MoveTo(from);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 12);
                Pump(sceneWin, 100);
                MouseUp(sceneWin);
                Pump(sceneWin, 280);
            }
            Check("⑧ 同父兄弟重排：c1 到 c2 后",
                SContextIds() == "r2,c2,c1,r1,c3", SContextIds());
            Check("⑧ 同父兄弟重排后界面顺序一致",
                SRowOrder() == "g2,g1,gOff,g3,common,r2,c3,r1,c2,c1", SRowOrder());
            var ctxSceneC1 = ((PanelConfig)Get(panels, "Current")!).Context.Scenes.First(s => s.Id == "c1");
            var ctxSceneC2 = ((PanelConfig)Get(panels, "Current")!).Context.Scenes.First(s => s.Id == "c2");
            Check("⑧ 同父兄弟重排不改 ParentId",
                ctxSceneC1.ParentId == "r1" && ctxSceneC2.ParentId == "r1");

            // 跨类别：全局行拖到上下文根行上，不显示指示线，松手 no-op。
            var g2Again = SRow("g2");
            var r2Again = SRow("r2");
            if (g2Again != null && r2Again != null)
            {
                Point from = Center(Rect(g2Again));
                Point to = Center(Rect(r2Again));
                MoveTo(from);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 14);
                Pump(sceneWin, 120);
                Check("⑧ 跨类别拖动不显示可落指示线", !SIndicatorVisible() && sGhost.Children.Count > 0,
                    $"indicator={SIndicatorVisible()} ghost={sGhost.Children.Count}");
                MouseUp(sceneWin);
                Pump(sceneWin, 260);
            }
            Check("⑧ 全局 → 上下文跨类别拖动 no-op",
                SGlobalIds() == "g2,g1,gOff,g3" && SContextIds() == "r2,c2,c1,r1,c3",
                $"{SGlobalIds()} | {SContextIds()}");

            // 拖到通用行上：不作目标。
            var r2Again2 = SRow("r2");
            var commonAgain = SRow("common");
            if (r2Again2 != null && commonAgain != null)
            {
                Point from = Center(Rect(r2Again2));
                Point to = Center(Rect(commonAgain));
                MoveTo(from);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 14);
                Pump(sceneWin, 120);
                Check("⑧ 拖到通用行不显示落点", !SIndicatorVisible());
                MouseUp(sceneWin);
                Pump(sceneWin, 240);
            }
            Check("⑧ 拖到通用行 no-op", SContextIds() == "r2,c2,c1,r1,c3", SContextIds());

            // Esc 取消：不写模型、恢复视觉。
            var g2Esc = SRow("g2");
            var g1Esc = SRow("g1");
            if (g2Esc != null && g1Esc != null)
            {
                Point from = Center(Rect(g2Esc));
                Rect tr = Rect(g1Esc);
                Point to = new(tr.Left + tr.Width / 2, tr.Top + tr.Height * 0.82);
                MoveTo(from);
                Pump(sceneWin, 90);
                MouseDown(sceneWin);
                MoveSteps(sceneWin, from, to, steps: 12);
                Pump(sceneWin, 100);
                RaiseEscape(sceneWin);
                Pump(sceneWin, 200);
                MouseUp(sceneWin);
                Pump(sceneWin, 140);
            }
            Check("⑧ Esc 取消场景行拖动不写模型", SGlobalIds() == "g2,g1,gOff,g3", SGlobalIds());
            Check("⑧ Esc 取消后幽灵清理且源行不透明",
                sGhost.Children.Count == 0 && SRow("g2")?.Opacity == 1,
                $"ghost={sGhost.Children.Count}");

            sceneWin.Close();
            Pump(null, 130);
            Call(panels, "Reload");
            var rereadScenes = (PanelConfig)Get(panels, "Current")!;
            Check("⑧ 重读 panel.json 后场景顺序一致",
                string.Join(",", rereadScenes.Global.Scenes.Select(s => s.Id)) == "g2,g1,gOff,g3"
                && string.Join(",", rereadScenes.Context.Scenes.Select(s => s.Id)) == "r2,c2,c1,r1,c3",
                string.Join(",", rereadScenes.Global.Scenes.Select(s => s.Id)) + " | " +
                string.Join(",", rereadScenes.Context.Scenes.Select(s => s.Id)));

            var reopenSceneView = new PanelManageView();
            var reopenSceneWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = reopenSceneView,
            };
            reopenSceneWin.Show();
            Pump(reopenSceneWin, 80);
            reopenSceneView.SelectScene("g2");
            reopenSceneView.Reload();
            reopenSceneWin.UpdateLayout();
            Pump(reopenSceneWin, 260);
            var reopenList = (StackPanel)reopenSceneView.FindName("SceneList")!;
            string reopenOrder = string.Join(",", reopenList.Children.OfType<Button>()
                .Select(b => b.CommandParameter as string ?? ""));
            Check("⑧ 重开设置页场景行顺序一致",
                reopenOrder == "g2,g1,gOff,g3,common,r2,c3,r1,c2,c1", reopenOrder);
            reopenSceneWin.Close();
            Pump(null, 100);

        // ============ ⑨ 分组卡片改名弹窗：无行内输入框；铅笔 / 右键 / 双击同一弹窗 ============
        {
            Type inputType = Lt.GetType("LTools.Views.InputDialog", true)!;
            var renameCfg = (PanelConfig)Get(panels, "Current")!;
            renameCfg.Global.Scenes.Clear();
            renameCfg.Context.Scenes.Clear();
            renameCfg.Global.Scenes.Add(new PanelSceneDto
            {
                Id = "rs1",
                Name = "改分组场景",
                Icon = "app",
                Groups = new List<PanelGroupDto>
                {
                    Group("rg1", "改名前甲", new[] { ids[0] }),
                    Group("rg2", "改名前乙", new[] { ids[1] }),
                    Group("rg3", "改名前丙", new[] { ids[2] }),
                },
            });
            renameCfg.Global.ActiveSceneId = "rs1";
            Call(panels, "Save");

            var renameView = new PanelManageView();
            var renameWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = renameView,
            };
            renameWin.Show();
            renameWin.Activate();
            Pump(renameWin, 100);
            renameView.SelectScene("rs1");
            renameView.Reload();
            renameWin.UpdateLayout();
            Pump(renameWin, 280);

            var rStatus = (TextBlock)renameView.FindName("StatusText")!;
            var rGhost = (Canvas)renameView.FindName("GhostLayer")!;
            PanelGroupDto RGroup(string id) => ((PanelConfig)Get(panels, "Current")!)
                .Global.Scenes.SelectMany(s => s.Groups).First(g => g.Id == id);
            TextBlock? RNameText(Border? card, string text) =>
                card == null ? null : Descendants<TextBlock>(card).FirstOrDefault(t => t.Text == text);
            Button? RPencil(Border? card) => card == null ? null : Descendants<Button>(card)
                .FirstOrDefault(b => b.ToolTip is string tip && tip.Contains("重命名分组"));
            bool RNoInlineBoxes() => renViewCards().All(c => !Descendants<TextBox>(c).Any());
            List<Border> renViewCards() => ((StackPanel)renameView.FindName("DetailHost")!)
                .Children.OfType<Border>().Where(b => b.Tag is PanelGroupDto).ToList();

            Check("⑨ 分组卡片不再使用行内改名输入框（无 TextBox / 旧字段已删）",
                RNoInlineBoxes()
                && renameView.GetType().GetField("_groupNameBoxes", Any) == null,
                $"cards={renViewCards().Count} boxes={renViewCards().Sum(c => Descendants<TextBox>(c).Count())}");

            // 1) 铅笔点击 → 同一 InputDialog（预填全选 / 空名校验留框 / trim 确认写回并刷新）
            var rg1Card = Card(renameView, "rg1");
            var rg1Pencil = RPencil(rg1Card);
            Check("⑨ 分组卡片含铅笔重命名按钮", rg1Pencil != null);
            int revBefore = (int)Get(panels, "Revision")!;
            bool pencilDriven = rg1Pencil != null && OpenAndDrive(inputType,
                () => ClickAt(Center(Rect(rg1Pencil))),
                dialog =>
                {
                    Check("⑨ 铅笔打开唯一 InputDialog（标题 / 提示 / Owner）",
                        Application.Current.Windows.OfType<Window>()
                            .Count(w => w.GetType() == inputType && w.IsVisible) == 1
                        && dialog.Title == "修改分组名称"
                        && ((TextBlock)dialog.FindName("PromptText")!).Text == "输入新的分组名称："
                        && ReferenceEquals(dialog.Owner, renameWin) && dialog.Topmost == renameWin.Topmost,
                        $"{dialog.Title} owner={dialog.Owner?.GetType().Name ?? "null"}");
                    Check("⑨ 弹窗显示时设置页窗口保持可见",
                        renameWin.IsVisible && ReferenceEquals(dialog.Owner, renameWin));
                    var db = (TextBox)dialog.FindName("ValueBox")!;
                    Check("⑨ 分组改名弹窗预填当前名并全选聚焦",
                        db.Text == "改名前甲" && db.IsKeyboardFocused
                        && db.SelectionLength == db.Text.Length && db.SelectionStart == 0,
                        $"text={db.Text} focused={db.IsKeyboardFocused} sel={db.SelectionLength}/{db.Text.Length}");
                    Check("⑨ 弹窗打开期间卡片仍无行内输入框", RNoInlineBoxes());

                    db.Text = "   ";
                    ClickDialog(inputType, dialog, "Ok_Click");
                    Pump(null, 90);
                    var err = (TextBlock)dialog.FindName("ErrorText")!;
                    Check("⑨ 空名校验：留在弹窗显示统一提示且不改名",
                        dialog.IsVisible && err.Visibility == Visibility.Visible
                        && err.Text == "分组名称不能为空。" && RGroup("rg1").Name == "改名前甲",
                        $"visible={dialog.IsVisible} err={err.Text}");

                    db.Text = "  分组甲新名  ";
                    ClickDialog(inputType, dialog, "Ok_Click");
                });
            Pump(renameWin, 280);
            var rg1CardAfter = Card(renameView, "rg1");
            Check("⑨ 铅笔确认：trim 写回 + 卡片标题刷新 + 状态提示 + 无行内框",
                pencilDriven && RGroup("rg1").Name == "分组甲新名"
                && RNameText(rg1CardAfter, "分组甲新名") != null
                && rStatus.Text == "分组名已保存" && RNoInlineBoxes(),
                $"{RGroup("rg1").Name} status={rStatus.Text}");
            Check("⑨ 铅笔确认：保存推进 Revision 并保持当前选中",
                (int)Get(panels, "Revision")! > revBefore && SelectedKey(renameView) == "rs1",
                $"rev={revBefore}->{(int)Get(panels, "Revision")!} selected={SelectedKey(renameView)}");

            // 2) 右键菜单「重命名分组」→ 同一弹窗；取消不改名
            var rg2Card = Card(renameView, "rg2");
            var rg2Menu = rg2Card?.ContextMenu;
            Check("⑨ 分组卡片右键菜单含重命名分组",
                rg2Menu?.Items.OfType<MenuItem>().Any(i => i.Header as string == "重命名分组") == true);
            int revCancel = (int)Get(panels, "Revision")!;
            bool menuDriven = rg2Menu != null && OpenAndDrive(inputType,
                () => ClickMenuEntry(rg2Menu, "重命名分组"),
                dialog =>
                {
                    Check("⑨ 右键菜单打开同一 InputDialog 且 Owner = 设置窗口",
                        dialog.Title == "修改分组名称" && ReferenceEquals(dialog.Owner, renameWin)
                        && Application.Current.Windows.OfType<Window>()
                            .Count(w => w.GetType() == inputType && w.IsVisible) == 1);
                    var db = (TextBox)dialog.FindName("ValueBox")!;
                    Check("⑨ 右键分组改名弹窗预填当前名并全选聚焦",
                        db.Text == "改名前乙" && db.IsKeyboardFocused
                        && db.SelectionLength == db.Text.Length,
                        $"text={db.Text} focused={db.IsKeyboardFocused} sel={db.SelectionLength}/{db.Text.Length}");
                    db.Text = "不应保存";
                    dialog.Close();
                });
            Pump(renameWin, 240);
            Check("⑨ 右键改名取消：不改名不写盘且保持选中",
                menuDriven && RGroup("rg2").Name == "改名前乙"
                && (int)Get(panels, "Revision")! == revCancel
                && SelectedKey(renameView) == "rs1" && RNoInlineBoxes(),
                $"{RGroup("rg2").Name} rev={revCancel}->{(int)Get(panels, "Revision")!}");

            // 3) 双击分组名称 → 同一弹窗；单击名称不弹窗；双击不触发拖动
            var rg3Card = Card(renameView, "rg3");
            var rg3Name = RNameText(rg3Card, "改名前丙");
            Check("⑨ 分组名称以只读文本显示（非 TextBox）",
                rg3Name != null && rg3Card != null && !Descendants<TextBox>(rg3Card).Any());
            if (rg3Name != null)
            {
                ClickAt(Center(Rect(rg3Name)));
                Pump(renameWin, 200);
                Check("⑨ 单击分组名称不弹改名窗且不破坏选中",
                    !Application.Current.Windows.OfType<Window>()
                        .Any(w => w.GetType() == inputType && w.IsVisible)
                    && SelectedKey(renameView) == "rs1");
            }
            bool dblDriven = rg3Name != null && OpenAndDrive(inputType,
                () => DoubleClickAt(renameWin, Center(Rect(rg3Name))),
                dialog =>
                {
                    var db = (TextBox)dialog.FindName("ValueBox")!;
                    Check("⑨ 双击分组名称打开同一 InputDialog 并预填全选",
                        dialog.Title == "修改分组名称" && ReferenceEquals(dialog.Owner, renameWin)
                        && db.Text == "改名前丙" && db.IsKeyboardFocused
                        && db.SelectionLength == db.Text.Length,
                        $"text={db.Text} focused={db.IsKeyboardFocused}");
                    db.Text = "分组丙双击改名";
                    ClickDialog(inputType, dialog, "Ok_Click");
                });
            Pump(renameWin, 280);
            var rg3CardAfter = Card(renameView, "rg3");
            Check("⑨ 双击名称确认改名：刷新卡片 / 状态并落盘；不触发拖动",
                dblDriven && RGroup("rg3").Name == "分组丙双击改名"
                && RNameText(rg3CardAfter, "分组丙双击改名") != null
                && rStatus.Text == "分组名已保存" && RNoInlineBoxes()
                && rGhost.Children.Count == 0 && CardOrder(renameView) == "rg1,rg2,rg3",
                $"{RGroup("rg3").Name} cards={CardOrder(renameView)} ghost={rGhost.Children.Count}");
            SaveShot(renameWin, Path.Combine(_shotDir, "12-group-rename-cards.png"));

            // 4) 重读落盘 + 重开设置页确认名称保留且仍无行内框
            renameWin.Close();
            Pump(null, 140);
            Call(panels, "Reload");
            Check("⑨ 重读 panel.json：分组改名已落盘",
                RGroup("rg1").Name == "分组甲新名" && RGroup("rg2").Name == "改名前乙"
                && RGroup("rg3").Name == "分组丙双击改名",
                $"{RGroup("rg1").Name},{RGroup("rg2").Name},{RGroup("rg3").Name}");

            var reopenRenameView = new PanelManageView();
            var reopenRenameWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = reopenRenameView,
            };
            reopenRenameWin.Show();
            Pump(reopenRenameWin, 100);
            reopenRenameView.SelectScene("rs1");
            reopenRenameView.Reload();
            reopenRenameWin.UpdateLayout();
            Pump(reopenRenameWin, 260);
            var reopenCards = ((StackPanel)reopenRenameView.FindName("DetailHost")!)
                .Children.OfType<Border>().Where(b => b.Tag is PanelGroupDto).ToList();
            bool reopenHasNewNames = reopenCards.Any(c => Descendants<TextBlock>(c).Any(t => t.Text == "分组甲新名"))
                && reopenCards.Any(c => Descendants<TextBlock>(c).Any(t => t.Text == "分组丙双击改名"));
            Check("⑨ 重开设置页：新分组名保留且分组卡片无行内输入框",
                reopenHasNewNames && reopenCards.All(c => !Descendants<TextBox>(c).Any()),
                string.Join(",", reopenCards.Select(c => ((PanelGroupDto)c.Tag!).Name)));
            reopenRenameWin.Close();
            Pump(null, 120);
        }

        // ============ ⑩ 面板管理 → 常规 → 弹出方式：默认值 / 置灰 / 落盘 / 回填 ============
        {
            Type appStateType = Lt.GetType("LTools.Core.AppState", true)!;
            FieldInfo StateField(string name) => appStateType.GetField(name, Any)!;
            void SetState(string name, object value) => StateField(name).SetValue(null, value);
            object? GetState(string name) => StateField(name).GetValue(null);

            Type panelStoreType = Lt.GetType("LTools.Config.PanelStore", true)!;
            Call(panelStoreType, "Modify", configPath, (Action<PanelFile>)(p =>
            {
                p.SuperPanel.Enabled = true;
                p.SuperPanel.LongPressEnabled = true;
                p.SuperPanel.LongPressThresholdMs = 150;
                p.SuperPanel.RightDragEnabled = false;
                p.SuperPanel.RightDragThresholdPx = 10;
                p.SuperPanel.MiddleClickEnabled = false;
            }));
            SetState("IsSuperPanelEnabled", true);
            SetState("SuperPanelLongPressEnabled", true);
            SetState("SuperPanelThresholdMs", 150);
            SetState("SuperPanelRightDragEnabled", false);
            SetState("SuperPanelRightDragThresholdPx", 10);
            SetState("SuperPanelMiddleClickEnabled", false);

            SuperPanelConfig DiskSuper()
            {
                string file = Path.Combine(Path.GetDirectoryName(configPath)!, "configs", "panel.json");
                using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                var sp = doc.RootElement.GetProperty("SuperPanel");
                return new SuperPanelConfig
                {
                    Enabled = sp.GetProperty("Enabled").GetBoolean(),
                    LongPressEnabled = sp.GetProperty("LongPressEnabled").GetBoolean(),
                    LongPressThresholdMs = sp.GetProperty("LongPressThresholdMs").GetInt32(),
                    RightDragEnabled = sp.GetProperty("RightDragEnabled").GetBoolean(),
                    RightDragThresholdPx = sp.GetProperty("RightDragThresholdPx").GetInt32(),
                    MiddleClickEnabled = sp.GetProperty("MiddleClickEnabled").GetBoolean(),
                };
            }

            var genView = new PanelManageView();
            var genWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = genView,
            };
            genWin.Show();
            Pump(genWin, 100);
            genView.ShowPage("general");
            genView.Reload();
            genWin.UpdateLayout();
            Pump(genWin, 220);

            var enabledBox = (CheckBox)genView.FindName("EnabledBox")!;
            var longPressBox = (CheckBox)genView.FindName("LongPressEnabledBox")!;
            var rightDragBox = (CheckBox)genView.FindName("RightDragEnabledBox")!;
            var middleBox = (CheckBox)genView.FindName("MiddleClickEnabledBox")!;
            var thresholdRow = (Grid)genView.FindName("ThresholdRow")!;
            var thresholdSlider = (Slider)genView.FindName("ThresholdSlider")!;
            var thresholdText = (TextBlock)genView.FindName("ThresholdText")!;
            var dragRow = (Grid)genView.FindName("RightDragThresholdRow")!;
            var dragSlider = (Slider)genView.FindName("RightDragThresholdSlider")!;
            var dragText = (TextBlock)genView.FindName("RightDragThresholdText")!;
            var rightDragHint = (TextBlock?)genView.FindName("RightDragHint");
            var genStatus = (TextBlock)genView.FindName("StatusText")!;

            Check("⑩ 弹出方式分组控件齐全且文案为新口径",
                enabledBox.Content as string == "启用超级面板（鼠标弹出）"
                && longPressBox.Content as string == "长按右键"
                && rightDragBox.Content as string == "按住右键移动"
                && middleBox.Content as string == "鼠标中键",
                $"{enabledBox.Content} / {longPressBox.Content} / {rightDragBox.Content} / {middleBox.Content}");
            Check("⑩ 按住右键移动提示写明只在长按阈值前生效、到阈值后按长按开关",
                rightDragHint != null
                && rightDragHint.Text.Contains("长按阈值前")
                && rightDragHint.Text.Contains("到达长按阈值后移动不再触发")
                && rightDragHint.Text.Contains("长按右键"),
                rightDragHint?.Text ?? "(找不到 RightDragHint)");
            Check("⑩ 默认值：总开关开、长按开、移动与中键关、阈值 150ms / 10px",
                enabledBox.IsChecked == true && longPressBox.IsChecked == true
                && rightDragBox.IsChecked == false && middleBox.IsChecked == false
                && thresholdSlider.Minimum == 100 && thresholdSlider.Maximum == 800 && thresholdSlider.Value == 150
                && thresholdText.Text == "150 ms"
                && dragSlider.Minimum == 4 && dragSlider.Maximum == 24 && dragSlider.Value == 10
                && dragText.Text == "10 px",
                $"checked={enabledBox.IsChecked}/{longPressBox.IsChecked}/{rightDragBox.IsChecked}/{middleBox.IsChecked} " +
                $"values={thresholdSlider.Value}/{dragSlider.Value}");
            Check("⑩ 置灰：默认长按阈值行可调、移动阈值行置灰，三方式均可勾选",
                thresholdRow.IsEnabled && !dragRow.IsEnabled
                && longPressBox.IsEnabled && rightDragBox.IsEnabled && middleBox.IsEnabled);

            // 勾选即写盘 + 更新运行期 + 状态栏提示 + 对应阈值行解禁
            rightDragBox.IsChecked = true;
            Pump(genWin, 160);
            SuperPanelConfig afterDrag = DiskSuper();
            Check("⑩ 勾选按住右键移动：立即落盘 / 同步 AppState / 移动阈值行解禁 / 状态提示",
                afterDrag.RightDragEnabled && GetState("SuperPanelRightDragEnabled") is true
                && dragRow.IsEnabled && genStatus.Text == "已开启按住右键移动弹出",
                $"disk={afterDrag.RightDragEnabled} state={GetState("SuperPanelRightDragEnabled")} status={genStatus.Text}");

            longPressBox.IsChecked = false;
            Pump(genWin, 160);
            SuperPanelConfig afterLong = DiskSuper();
            Check("⑩ 取消长按右键：写盘 / 同步 / 长按阈值行置灰 / 状态提示",
                !afterLong.LongPressEnabled && GetState("SuperPanelLongPressEnabled") is false
                && !thresholdRow.IsEnabled && genStatus.Text == "已关闭长按右键弹出",
                $"disk={afterLong.LongPressEnabled} row={thresholdRow.IsEnabled} status={genStatus.Text}");

            middleBox.IsChecked = true;
            Pump(genWin, 160);
            SuperPanelConfig afterMiddle = DiskSuper();
            Check("⑩ 勾选鼠标中键：写盘 / 同步 / 状态提示",
                afterMiddle.MiddleClickEnabled && GetState("SuperPanelMiddleClickEnabled") is true
                && genStatus.Text == "已开启鼠标中键弹出",
                $"disk={afterMiddle.MiddleClickEnabled} status={genStatus.Text}");

            // 滑块 450ms 防抖保存，两个阈值互不覆盖
            dragSlider.Value = 18;
            Pump(genWin, 620);
            Check("⑩ 移动阈值滑块 450ms 防抖保存：18 px 落盘 / AppState / 文案 / 状态提示",
                DiskSuper().RightDragThresholdPx == 18 && GetState("SuperPanelRightDragThresholdPx") is 18
                && dragText.Text == "18 px" && genStatus.Text == "移动阈值已保存：18 px",
                $"disk={DiskSuper().RightDragThresholdPx} text={dragText.Text} status={genStatus.Text}");

            thresholdSlider.Value = 320;
            Pump(genWin, 620);
            Check("⑩ 长按阈值滑块保存：320 ms 落盘且不清掉移动阈值",
                DiskSuper().LongPressThresholdMs == 320 && DiskSuper().RightDragThresholdPx == 18
                && thresholdText.Text == "320 ms" && genStatus.Text == "长按阈值已保存：320 ms",
                $"long={DiskSuper().LongPressThresholdMs} drag={DiskSuper().RightDragThresholdPx} status={genStatus.Text}");

            // 总开关关：三方式与两个阈值行全部置灰
            enabledBox.IsChecked = false;
            Pump(genWin, 260);
            Check("⑩ 关闭总开关：三方式与两个阈值行全部置灰，AppState 关闭",
                GetState("IsSuperPanelEnabled") is false
                && !longPressBox.IsEnabled && !rightDragBox.IsEnabled && !middleBox.IsEnabled
                && !thresholdRow.IsEnabled && !dragRow.IsEnabled,
                $"checked={longPressBox.IsEnabled}/{rightDragBox.IsEnabled}/{middleBox.IsEnabled}");

            // 重开设置页：从 AppState 回填一致（总开关仍关，先恢复开再重开）
            enabledBox.IsChecked = true;
            genWin.Close();
            Pump(null, 120);
            bool diskEnabledBack = false;
            for (int i = 0; i < 30 && !diskEnabledBack; i++)
            {
                Pump(null, 80);
                diskEnabledBack = DiskSuper().Enabled;
            }
            Check("⑩ 重新开启总开关：AppState 立即恢复且后台写盘 Enabled=true",
                GetState("IsSuperPanelEnabled") is true && diskEnabledBack,
                $"state={GetState("IsSuperPanelEnabled")} disk={DiskSuper().Enabled}");

            var genReopenView = new PanelManageView();
            var genReopenWin = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 50,
                Top = 40,
                Width = 720,
                Height = 600,
                Background = Brushes.White,
                Content = genReopenView,
            };
            genReopenWin.Show();
            Pump(genReopenWin, 100);
            genReopenView.ShowPage("general");
            genReopenView.Reload();
            genReopenWin.UpdateLayout();
            Pump(genReopenWin, 180);
            var reLong = (CheckBox)genReopenView.FindName("LongPressEnabledBox")!;
            var reDrag = (CheckBox)genReopenView.FindName("RightDragEnabledBox")!;
            var reMiddle = (CheckBox)genReopenView.FindName("MiddleClickEnabledBox")!;
            var reLongSlider = (Slider)genReopenView.FindName("ThresholdSlider")!;
            var reDragSlider = (Slider)genReopenView.FindName("RightDragThresholdSlider")!;
            var reDragText = (TextBlock)genReopenView.FindName("RightDragThresholdText")!;
            Check("⑩ 重开设置页回填：开关状态与两个阈值一致",
                reLong.IsChecked == false && reDrag.IsChecked == true && reMiddle.IsChecked == true
                && reLongSlider.Value == 320 && reDragSlider.Value == 18 && reDragText.Text == "18 px",
                $"checked={reLong.IsChecked}/{reDrag.IsChecked}/{reMiddle.IsChecked} " +
                $"values={reLongSlider.Value}/{reDragSlider.Value}");
            genReopenWin.Close();
            Pump(null, 100);
        }
        }
        catch (Exception ex)
        {
            Check("未抛异常", false, ex.ToString());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"结果：pass={_pass} fail={_fail}");
        try
        {
            File.WriteAllText(Path.Combine(_shotDir, "smoke-result.txt"),
                $"pass={_pass} fail={_fail} at {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n", Encoding.UTF8);
        }
        catch { /* 证据写失败不影响退出码 */ }
        return _fail == 0 ? 0 : 1;
    }

    private static PanelGroupDto Group(string id, string name, string[] actions) =>
        new() { Id = id, Name = name, Actions = actions.ToList() };

    private static string CardOrder(PanelManageView view)
    {
        var host = (StackPanel)view.FindName("DetailHost")!;
        return string.Join(",", host.Children.OfType<Border>()
            .Where(b => b.Tag is PanelGroupDto)
            .Select(b => ((PanelGroupDto)b.Tag).Id));
    }

    private static Border? Card(PanelManageView view, string groupId)
    {
        var host = (StackPanel)view.FindName("DetailHost")!;
        return host.Children.OfType<Border>()
            .FirstOrDefault(b => b.Tag is PanelGroupDto g && g.Id == groupId);
    }

    private static Button? Tile(Border card, string actionId)
    {
        var grid = Descendants<TileGridPanel>(card).FirstOrDefault();
        if (grid == null) return null;
        foreach (var btn in grid.Children.OfType<Button>())
        {
            if (btn.Tag?.GetType().GetProperty("ActionId")?.GetValue(btn.Tag) as string == actionId)
                return btn;
        }
        return null;
    }

    private static string SelectedKey(PanelManageView view) =>
        (string)view.GetType().GetField("_selectedKey", Any)!.GetValue(view)!;

    private static string CurrentGroupOrder(Type panels, string sceneId)
    {
        var config = (PanelConfig)Get(panels, "Current")!;
        var scene = config.Global.Scenes.FirstOrDefault(s => s.Id == sceneId);
        return string.Join(",", scene?.Groups.Select(g => g.Id) ?? Array.Empty<string>());
    }

    private static string CurrentGroupActions(Type panels, string sceneId, string groupId)
    {
        var config = (PanelConfig)Get(panels, "Current")!;
        var scene = config.Global.Scenes.Concat(config.Context.Scenes).FirstOrDefault(s => s.Id == sceneId);
        var group = scene?.Groups.FirstOrDefault(g => g.Id == groupId);
        return string.Join(",", group?.Actions ?? new List<string>());
    }

    private static string CommonGroupIds(Type panels)
    {
        var config = (PanelConfig)Get(panels, "Current")!;
        return string.Join(",", config.Context.Common.Select(g => g.Id));
    }

    private static string CurrentGroupActionsInAny(Type panels, string groupId)
    {
        var config = (PanelConfig)Get(panels, "Current")!;
        foreach (var scene in config.Global.Scenes.Concat(config.Context.Scenes))
        {
            var group = scene.Groups.FirstOrDefault(g => g.Id == groupId);
            if (group != null) return string.Join(",", group.Actions);
        }
        var common = config.Context.Common.FirstOrDefault(g => g.Id == groupId);
        return common == null ? "" : string.Join(",", common.Actions);
    }

    private static object? Prop(object? instance, string name) =>
        instance?.GetType().GetProperty(name, Any)?.GetValue(instance);

    private static string DiskGroupOrder(string configPath, string sceneId)
    {
        string file = Path.Combine(Path.GetDirectoryName(configPath)!, "configs", "panel.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
        var scenes = doc.RootElement.GetProperty("Panel").GetProperty("Global").GetProperty("Scenes");
        foreach (var scene in scenes.EnumerateArray())
        {
            if (scene.GetProperty("Id").GetString() != sceneId) continue;
            return string.Join(",", scene.GetProperty("Groups").EnumerateArray()
                .Select(g => g.GetProperty("Id").GetString()));
        }
        return "";
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    // ============ 弹窗驱动 / 真鼠标 / 键盘 / 截图 / 泵 ============

    /// <summary>执行 <paramref name="open"/> 并驱动它弹出的模态对话框（与 PanelDragSmoke 同法）。</summary>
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
                Check("驱动分组改名弹窗未抛异常", false, ex.ToString());
                try { dialog.Close(); } catch { /* 已关 */ }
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
            try { stray.Close(); } catch { /* 已关 */ }
            Pump(null, 80);
        }
        return drove && stray == null;
    }

    private static void ClickDialog(Type dialogType, Window dialog, string method) =>
        dialogType.GetMethod(method, Any)!.Invoke(dialog, new object?[] { dialog, new RoutedEventArgs() });

    private static void ClickMenuEntry(ContextMenu menu, string header)
    {
        var item = menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == header)
            ?? throw new InvalidOperationException("菜单项不存在：" + header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static void ClickAt(Point p)
    {
        MoveTo(p);
        Thread.Sleep(60);
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(40);
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
    }

    private static void DoubleClickAt(Window win, Point p)
    {
        MoveTo(p);
        Pump(win, 80);
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(35);
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(55);
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(35);
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
    }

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

    private static void Pump(Window? window, int ms)
    {
        Dispatcher dispatcher = window?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, dispatcher);
        stop.Start();
        Dispatcher.PushFrame(frame);
        stop.Stop();
    }

    private static void SaveShot(Window window, string path)
    {
        try
        {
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

    // ============ 反射 / 断言 / Win32 ============

    private static object? Call(Type type, string name, params object?[] args) =>
        Find(type, name, args.Length).Invoke(null, args);

    private static object? Get(Type type, string name) => type.GetProperty(name, Any)!.GetValue(null);

    private static object? GetField(object instance, string name) =>
        instance.GetType().GetField(name, Any)?.GetValue(instance);

    private static MethodInfo Find(Type type, string name, int count) =>
        type.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count)
        ?? throw new MissingMethodException(type.Name + "." + name + "/" + count);

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]")}");
    }

    private static void MoveTo(Point p) => SetCursorPos((int)Math.Round(p.X), (int)Math.Round(p.Y));

    /// <summary>元素在屏幕上的物理像素矩形（PointToScreen 是物理像素，尺寸按 DPI 换算）。</summary>
    private static Rect Rect(FrameworkElement e)
    {
        try
        {
            var origin = e.PointToScreen(new Point(0, 0));
            var scale = VisualTreeHelper.GetDpi(e);
            return new Rect(origin, new Size(e.ActualWidth * scale.DpiScaleX, e.ActualHeight * scale.DpiScaleY));
        }
        catch
        {
            return System.Windows.Rect.Empty;
        }
    }

    private static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
}
