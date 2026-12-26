using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LTools.Config;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Guide;
using LTools.Features.Tray;
using LTools.Views.Controls;

namespace LTools.Core;

/// <summary>
/// 托盘图标的右键菜单：条目、顺序、状态点列与标题刷新都只在这里写一份。
/// </summary>
/// <remarks>
/// <para>
/// 菜单内容来自 <c>configs/ui.json</c> 的 <c>TrayMenu</c>（见 <see cref="TrayMenuCatalog"/>），
/// 设置页「托盘菜单」负责编辑；<c>null</c> = 默认菜单。**「退出 LTools」固定最后、不可删**，
/// 防止用户把菜单删空后找不到退出入口。
/// </para>
/// <para>
/// 抽成独立类型是为了能被冒烟直接验证（<c>tests/CaptureOverlaySmoke</c> 的 <c>tray</c> 段会真把菜单
/// 打开、用真鼠标悬停「截图」父项），<see cref="App"/> 只负责把它挂到托盘图标上。
/// </para>
/// <para>
/// 两条既定做法：① 本项目 MenuItem 模板只呈现 Header、不呈现 Icon，状态点必须放进 Header 的
/// <c>StackPanel</c>，所有条目共用这一列（文字不因开关状态左右跳动）；② 截图相关的入口收在
/// 「截图」二级菜单里，父项走 <see cref="MenuFx.Submenu"/>（悬停停留 260ms 展开，点了立即展开）。
/// </para>
/// </remarks>
internal sealed partial class TrayMenu : IDisposable
{
    private const double StatusDotSize = 9;

    private static readonly Brush EnabledDotBrush = Frozen(0x16, 0xA3, 0x4A);
    private static readonly Brush PausedDotBrush = Frozen(0xEA, 0x58, 0x0C);

    private readonly Action _exit;
    private readonly Action _toggleTrigger;
    private readonly List<(Ellipse Dot, Func<bool> IsOn, Brush? OffBrush)> _dots = new();
    private readonly List<(MenuItem Item, Func<string> Get)> _dynamicTitles = new();

    /// <summary>配置变了但菜单正开着：等关了再重建，避免用户在菜单上点着点着条目被抽走。</summary>
    private bool _rebuildPending;

    /// <summary>菜单本体（<c>TaskbarIcon.ContextMenu</c> 用它）。</summary>
    internal ContextMenu Menu { get; }

    /// <param name="exit">「退出 LTools」（走 <see cref="App.ExitApplication"/>，要关钩子线程）。</param>
    /// <param name="toggleTrigger">「暂停 / 恢复自动触发」（写紧急禁用空文件）。</param>
    internal TrayMenu(Action exit, Action toggleTrigger)
    {
        _exit = exit;
        _toggleTrigger = toggleTrigger;

        Menu = new ContextMenu();
        Menu.Opened += (_, _) =>
        {
            if (_rebuildPending) Rebuild();
            Refresh();
            PositionContextMenuPhysical();
        };
        Menu.Closed += (_, _) =>
        {
            if (_rebuildPending) Rebuild();
            _placePending = false;
        };

        // 动作 / 配置变了（宿主写完 ui.json 会经链路触发执行器重读）：菜单标签与条目跟着刷新。
        ConfigStore.Changed += OnConfigChanged;
        Rebuild();
    }

    private void OnConfigChanged() => Ui.Post(() =>
    {
        if (Menu.IsOpen)
        {
            _rebuildPending = true;
            return;
        }

        Rebuild();
    });

    /// <summary>退出时摘掉配置变更订阅（菜单对象随 App 活到进程结束，这里只是不留下静态事件引用）。</summary>
    public void Dispose() => ConfigStore.Changed -= OnConfigChanged;

    /// <summary>
    /// 重新按磁盘配置解析条目。托盘在 `ConfigStore.Initialize` 之前就建好了（要尽早出图标），
    /// 那时动作清单还没加载；启动收尾时补这一下，菜单里引用的动作才不会在第一次解析时被当成失效。
    /// </summary>
    internal void Reload()
    {
        if (Menu.IsOpen)
        {
            _rebuildPending = true;
            return;
        }

        Rebuild();
        Refresh();
    }

    /// <summary>按当前配置重建条目（只在启动 / 配置变更 / 菜单关闭后调用，不在每次打开时白建）。</summary>
    private void Rebuild()
    {
        _rebuildPending = false;
        Menu.Items.Clear();
        _dots.Clear();
        _dynamicTitles.Clear();

        var items = LoadItems();
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case TrayMenuKinds.Separator:
                    Menu.Items.Add(new Separator());
                    break;
                case TrayMenuKinds.Command:
                    AddCommand(item.Ref);
                    break;
                case TrayMenuKinds.Action:
                    AddAction(item.Ref);
                    break;
                default:
                    AddFeature(item.Ref);
                    break;
            }
        }

        if (items.Count > 0) Menu.Items.Add(new Separator());
        Menu.Items.Add(NewItem("退出 LTools", _exit, icon: "power"));
    }

    private static List<TrayMenuItemFile> LoadItems()
    {
        try
        {
            return TrayMenuCatalog.Normalize(UiStore.Read(ConfigStore.Anchor).TrayMenu?.Items);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Tray", "读取托盘菜单配置失败，改用默认菜单：" + ex.Message);
            return TrayMenuCatalog.Defaults();
        }
    }

    private void AddFeature(string reference)
    {
        if (!FeatureCatalog.IsFeatureRef(reference)) return;

        string id = FeatureRef.IdOf(reference);
        Func<bool>? isOn = id == "ltools.capslock" ? () => AppState.CapsLockModifier : null;
        Func<string>? dynamicTitle = id switch
        {
            "ltools.record" => () => DynamicFeatureTitle(id, MacroRecorder.IsRecording)!,
            "ltools.guide" => () => DynamicFeatureTitle(id, GuideRecorder.IsRecording)!,
            _ => null,
        };

        Menu.Items.Add(NewItem(TrayMenuCatalog.FeatureTitle(reference),
            () => RunReference(reference), isOn, null, dynamicTitle,
            FeatureCatalog.Find(id)?.Icon));
    }

    private void AddAction(string actionId)
    {
        var action = ActionRegistry.FindById(actionId);
        if (action == null) return;
        Menu.Items.Add(NewItem(ActionRegistry.DisplayName(actionId), () => RunReference(actionId),
            icon: action.Icon));
    }

    private void AddCommand(string key)
    {
        var command = TrayMenuCatalog.FindCommand(key);
        if (command == null) return;

        switch (key)
        {
            case TrayMenuCatalog.Screenshot:
                AddScreenshotSubmenu(command.Name, command.Icon);
                break;

            case TrayMenuCatalog.Running:
                Menu.Items.Add(NewItem(command.Name + "…", () => Views.RunningActionsWindow.Toggle(),
                    dynamicHeader: RunningTitle, icon: command.Icon));
                break;

            case TrayMenuCatalog.CloseFloating:
                Menu.Items.Add(NewItem(command.Name, FloatingManager.CloseAll, icon: command.Icon));
                break;

            case TrayMenuCatalog.PauseTriggers:
                Menu.Items.Add(NewItem(command.Name, _toggleTrigger,
                    () => !TriggerService.EmergencyDisabled, PausedDotBrush, TriggerTitle, command.Icon));
                break;

            case TrayMenuCatalog.ToggleSuperPanel:
                Menu.Items.Add(NewItem(command.Name, Settings.ToggleSuperPanel,
                    () => AppState.IsSuperPanelEnabled, icon: command.Icon));
                break;
        }
    }

    /// <summary>
    /// 「截图」二级菜单：清单来自 <see cref="FeatureCatalog.CaptureMenuOrder"/>（与面板「内置功能」页
    /// 同一份目录），别在这里另写一遍名字与顺序——否则托盘有、面板没有的问题还会再长出来。
    /// </summary>
    private void AddScreenshotSubmenu(string title, string icon)
    {
        var capture = MenuBuild.Submenu(Menu, title, icon);
        foreach (string? id in FeatureCatalog.CaptureMenuOrder)
        {
            if (id == null)
            {
                capture.Items.Add(new Separator());
                continue;
            }

            string reference = id;
            capture.Items.Add(NewItem(FeatureCatalog.Name(reference) + "…",
                () => RunReference(reference),
                icon: FeatureCatalog.Find(FeatureRef.IdOf(reference))?.Icon));
        }
    }

    /// <summary>刷新状态点 + 会变的标题（打开菜单时、点完开关项后调用）。</summary>
    internal void Refresh()
    {
        RefreshDots();
        foreach (var (item, get) in _dynamicTitles) item.Header = get();
    }

    /// <summary>托盘图标的提示文字（有运行时就带上个数，照 Quicker 的托盘计数）。</summary>
    internal static string TooltipText()
    {
        int normal = Features.Running.RunningActions.SnapshotTopLevel().Count;
        int residents = Features.Running.ResidentActions.Count;
        int n = normal + residents;
        string watched = Features.Running.JobSupervisor.TraySuffix();
        string suffix = watched.Length == 0 ? "" : " · " + watched;

        if (n == 0) return suffix.Length == 0 ? "LTools" : "LTools" + suffix;
        return residents > 0
            ? $"LTools · 正在运行 {n} 个动作（{residents} 个常驻）{suffix}"
            : $"LTools · 正在运行 {n} 个动作{suffix}";
    }

    /// <summary>按各开关的当前状态刷新状态点。</summary>
    private void RefreshDots()
    {
        foreach (var (dot, isOn, off) in _dots)
            dot.Fill = isOn() ? EnabledDotBrush : (off ?? Brushes.Transparent);
    }

    private static string RunningTitle()
    {
        int n = Features.Running.RunningActions.SnapshotTopLevel().Count + Features.Running.ResidentActions.Count;
        return n > 0 ? $"运行中的动作…（{n}）" : "运行中的动作…";
    }

    private static string TriggerTitle() =>
        TriggerService.EmergencyDisabled ? "恢复自动触发" : "暂停自动触发（紧急禁用）";

    /// <summary>
    /// 录制类功能的动态标题：纯文字，不把 ■ / ● 写进 Header（图标槽已由 <see cref="NewItem"/> 放 feature 图标，
    /// 再塞字符会变成双点）。未知功能返回 null。
    /// </summary>
    internal static string? DynamicFeatureTitle(string id, bool recording) => id switch
    {
        "ltools.record" => recording ? "停止录制键鼠回放" : "开始录制键鼠回放",
        "ltools.guide" => recording ? "停止录制操作指南" : "开始录制操作指南",
        _ => null,
    };

    /// <summary>
    /// 托盘菜单项：状态点 / 图标进模板第一列（22px 固定图标槽），Header 保持纯文字。
    /// <paramref name="isOn"/> 非空即开关项：启用 → 绿点（SuccessColor #16A34A），
    /// 禁用 → 有 <paramref name="offBrush"/> 就显示它（如紧急禁用的橙点），否则透明但占位；
    /// 普通项用 <paramref name="icon"/> 画字形，没有也留空槽，所有文字起点一致。
    /// <paramref name="dynamicHeader"/> 非空时在 <see cref="Refresh"/> 里重算标题。
    /// </summary>
    private MenuItem NewItem(string header, Action onClick, Func<bool>? isOn = null,
        Brush? offBrush = null, Func<string>? dynamicHeader = null, string? icon = null)
    {
        var mi = new MenuItem { Header = dynamicHeader?.Invoke() ?? header };
        if (dynamicHeader != null)
            _dynamicTitles.Add((mi, dynamicHeader));

        if (isOn != null)
        {
            var dot = new Ellipse
            {
                Width = StatusDotSize,
                Height = StatusDotSize,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _dots.Add((dot, isOn, offBrush));
            mi.Icon = dot;
        }
        else if (!string.IsNullOrWhiteSpace(icon))
        {
            MenuIcons.Apply(mi, icon);
        }

        mi.Click += (_, _) =>
        {
            onClick();
            Refresh();
        };
        return mi;
    }

    /// <summary>
    /// 托盘里点功能 / 动作：把当前光标位置一起带进去（与悬浮工具条同一条路），
    /// 覆盖层按这个点所在显示器决定落点。菜单关掉之后才跑，覆盖层不会跟菜单抢前台。
    /// </summary>
    private static void RunReference(string reference)
    {
        int x = 0, y = 0;
        if (Native.Win32.GetCursorPos(out var point))
        {
            x = point.X;
            y = point.Y;
        }

        ActionExecutor.RunRef(reference, x, y, RunSource.Manual);
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
