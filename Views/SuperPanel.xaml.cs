using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 动作面板窗口（设计见 <c>docs/panel.md</c>）。
/// 上下双区：全局区（可切换场景）+ 上下文区（唤起瞬间按前台窗口解析）。
/// </summary>
/// <remarks>
/// <para>
/// **用完即收**：执行动作、打开设置、新建 / 编辑 / 复制等入口未钉住时先关面板；需要打开的模态面板用
/// `StepAside` 隐藏让开，不把隐藏的面板当 Owner（隐藏 Owner 会让模态框出现时闪黑块，还会挡住鼠标弹出手势）。
/// 磁贴右键「删除动作」与删除分组 / 场景等面板内确认框不同：以本面板为 Owner 原地弹出，面板保持可见（不关不隐藏）。
/// </para>
/// <para>
/// 搜索框是普通 <see cref="TextBox"/>：打开即聚焦，正常 IME 输入。全局钩子只拦 Esc，
/// 数字键不再选格（见 <see cref="Features.SuperPanel.HandleKey"/>）。
/// </para>
/// </remarks>
public partial class SuperPanelWindow : Window
{
    private int _invokeX;
    private int _invokeY;
    private bool _placementPending;
    private bool _confirmQueued;
    private bool _userSizing;
    private bool _applyingGeometry;
    // 用户偏好的逻辑尺寸（DIP）。DPI / 显示变化时按它现算物理尺寸，不让系统夹取后的临时
    // Width/Height 覆盖；关窗落盘也写这组值。
    private double _preferredWidthDip;
    private double _preferredHeightDip;
    private ForegroundApp? _foreground;
    private PanelResolveResult _resolved;

    /// <summary>上下文区当前显示的场景 Id；null = 通用。仅本次会话有效，不落盘。</summary>
    private string? _contextSceneId;

    private readonly List<Button> _tiles = new();

    // 运行角标：动作 Id → 当前份数；按钮 → 右上角那颗绿点（重建磁贴时一起重挂）。
    private readonly Dictionary<string, int> _runCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<Button, Border> _runBadges = new();
    private int _selected = -1;
    private bool _pinned;
    private int _interactCount;
    private int _modalCount;
    private ContextMenu? _openMenu;

    /// <summary>面板主区停在哪一页（左栏三个入口）。只在窗口关闭时落盘，切页不落盘。</summary>
    private PanelPage _page = PanelPage.Actions;

    /// <summary>左栏三个入口对应的页。</summary>
    private enum PanelPage
    {
        Actions,
        Stash,
        Features,
    }

    /// <summary>
    /// 只读预览（普通权限宿主）：配置写不了、编辑器 / 设置 / 暂存区都在主程序里，所以本窗口
    /// 只显示动作网格 + 搜索；右键菜单、建动作、改分组、暂存区入口全部关掉；磁贴点击经
    /// <see cref="ActionExecutor"/> 转给主程序执行（见 <c>PanelHostBridge</c>）。
    /// </summary>
    private readonly bool _preview = AppRole.IsUiHost;

    // 空白处左键拖动窗口（照 Quicker：不只顶栏可以拖）
    private Point _blankDragStart;
    private bool _blankDragArmed;

    // 拖动排序（两个区各一个：互不跨区移动）
    private readonly TileDragSort _globalDrag;
    private readonly TileDragSort _contextDrag;
    private readonly SceneTabDragSort _sceneTabDrag;
    private readonly SearchDebounce _searchDebounce;

    // 上下两区高度比例（0.15~0.85），关闭时记忆
    private double _globalRatio;

    // 分组导航（只是滚动锚点）：每区的导航条按钮 + 每个分组块的引用，用于滚动与高亮同步
    private readonly List<GroupAnchorBar> _globalRailBars = new();
    private readonly List<GroupAnchorBar> _contextRailBars = new();
    private readonly List<FrameworkElement> _globalAnchors = new();
    private readonly List<FrameworkElement> _contextAnchors = new();

    // 每区末尾的一块留白：让最后一个分组也能滚到视图顶部（否则内容装得下时滚不动）
    private Border? _globalPad;
    private Border? _contextPad;

    /// <summary>供 <see cref="Features.SuperPanel"/> 判断是否有菜单 / 对话框正打开。</summary>
    internal int InteractCount => _interactCount + _modalCount;

    /// <summary>面板上是否正开着以本面板为 Owner 的模态确认框。</summary>
    internal int ModalCount => _modalCount;

    /// <summary>面板内模态框显示期间：钩子镜像标记 <c>Modal</c> / <c>Interacting</c>，点确认框不算点外部。</summary>
    internal IDisposable BeginModal()
    {
        _modalCount++;
        Features.SuperPanel.PublishMirror();
        return new ModalScope(this);
    }

    private sealed class ModalScope : IDisposable
    {
        private SuperPanelWindow? _owner;
        public ModalScope(SuperPanelWindow owner) => _owner = owner;

        public void Dispose()
        {
            SuperPanelWindow? owner = _owner;
            if (owner == null) return;
            _owner = null;
            if (owner._modalCount > 0) owner._modalCount--;
            Features.SuperPanel.PublishMirror();
        }
    }

    /// <summary>是否已钉住（点外部不关闭）。</summary>
    internal bool IsPinned => _pinned;

    /// <summary>面板显示时不激活（目标程序要继续拿着键盘焦点与选区）；输入 / 菜单要用时再激活。</summary>
    private bool _noActivate;

    /// <summary>这次激活是「用户点了输入框 / 菜单」触发的：别在 Activated 里再把焦点抢到搜索框。</summary>
    private bool _activatingForInput;

    /// <summary>
    /// 面板显示时不激活。所有入口（鼠标 / 键盘 / 托盘 / 动作单元）都走这条：目标程序（QQ 这类）
    /// 一旦被重新激活就会把键盘焦点挪进输入框，消息列表里的选区看着还在，模拟 <c>Ctrl+C</c>
    /// 却只复制空输入框。面板不拿前台就没有这一步。
    /// </summary>
    /// <remarks>要在 <see cref="Adopt"/> 之前调：Adopt 会按这个标志把 <see cref="Window.ShowActivated"/> 复位。</remarks>
    internal void PrepareNoActivate()
    {
        _noActivate = true;
        ShowActivated = false;
        ApplyNoActivate(true);
    }

    /// <summary>把 <c>WS_EX_NOACTIVATE</c> 加上 / 去掉（窗口句柄还没建就等 SourceInitialized 再补）。</summary>
    private void ApplyNoActivate(bool noActivate)
    {
        IntPtr hwnd = IntPtr.Zero;
        try { hwnd = new WindowInteropHelper(this).Handle; } catch { /* 还没建窗 */ }
        if (hwnd == IntPtr.Zero) return;

        try
        {
            long style = Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
            long next = noActivate ? (style | Win32.WsExNoactivate) : (style & ~(long)Win32.WsExNoactivate);
            if (next != style) Win32.SetWindowLongPtr(hwnd, Win32.GwlExstyle, new IntPtr(next));
        }
        catch { /* 窗口正在关 / 句柄无效：不影响显示 */ }
    }

    /// <summary>用户要点输入框 / 开菜单了：这次真的拿前台，键盘才有地方去。</summary>
    internal void ActivateForInput()
    {
        if (!_noActivate) return;
        _noActivate = false;
        ShowActivated = true;
        ApplyNoActivate(false);
        _activatingForInput = true;
        try { Activate(); } catch { /* 前台锁拒绝：输入框点不到就再点一次 */ }
        // Activated 之后焦点归用户点的那一处；别让 FocusSearch 把搜索框抢过来。
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _activatingForInput = false));
    }

    /// <summary>
    /// 仅用于启动预热：Load 时不按光标定位，而是停在屏幕外，避免不可见窗口（Opacity=0）
    /// 挡住用户点击。预热窗口随后立即关闭，不参与真实面板状态。
    /// </summary>
    internal bool PrewarmOnly { get; set; }

    // 磁贴内容的「已建指纹」：配置对象、活动全局场景、上下文场景、提示条、搜索词。
    // 待命窗口被重新接上时，这几样都没变就不用再走一遍 RebuildAll（大面板要几十毫秒）。
    private PanelConfig? _builtConfig;
    private string? _builtActiveSceneId;
    private string? _builtSceneId;
    private bool _builtHint;
    private string _builtQuery = "";
    private int _builtRevision = -1;
    private string _builtForeground = "";
    private bool _dirty = true;

    internal SuperPanelWindow(ForegroundApp? foreground, int invokeX, int invokeY)
    {
        InitializeComponent();
        _searchDebounce = new SearchDebounce(150, ApplyPanelSearch);
        Closed += (_, _) =>
        {
            _searchDebounce.Cancel();
            DisplayWatcher.Changed -= OnDisplayChanged;
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelTransientInteractions(); };
        DpiChanged += (_, _) => OnDisplayChanged();
        DisplayWatcher.Changed += OnDisplayChanged;
        _foreground = foreground;
        _invokeX = invokeX;
        _invokeY = invokeY;

        var panel = PanelLibrary.Current;
        _resolved = PanelSceneResolver.Resolve(panel, foreground);
        _contextSceneId = _resolved.Scene?.Id;
        ApplyPreferences();

        // 只读预览（宿主）：暂存区页照样能看，但卡片背后的写操作要经 panel.op 转给主程序。
        StashView.PreviewMode = _preview;

        _globalDrag = new TileDragSort(this, GhostLayer, GlobalGroups, ContextGroups)
        {
            AllowDrag = CanStartTileDrag,
            GhostBody = TileGhostBody,
            DragBegan = OnGlobalTileDragBegan,
            Finished = OnGlobalTileDragFinished,
            AutoScrollHostAt = ResolveDragAutoScrollHost,
            AutoScrollGuard = p => !IsOverSceneTabs(p),
            SceneDropTarget = p => FindSceneDropTarget(sourceGlobal: true, p),
            PointerMoved = OnTileDragPointerMoved,
        };
        _contextDrag = new TileDragSort(this, GhostLayer, ContextGroups, GlobalGroups)
        {
            AllowDrag = CanStartTileDrag,
            GhostBody = TileGhostBody,
            DragBegan = OnContextTileDragBegan,
            Finished = OnContextTileDragFinished,
            AutoScrollHostAt = ResolveDragAutoScrollHost,
            AutoScrollGuard = p => !IsOverSceneTabs(p),
            SceneDropTarget = p => FindSceneDropTarget(sourceGlobal: false, p),
            PointerMoved = OnTileDragPointerMoved,
        };
        _sceneTabDrag = new SceneTabDragSort(this, GhostLayer, GlobalSceneTabs, ContextSceneTabs,
            GlobalSceneTabsScroll, ContextSceneTabsScroll)
        {
            AllowDrag = () => string.IsNullOrEmpty(SearchBox.Text?.Trim())
                              && !_globalDrag.IsActive && !_contextDrag.IsActive
                              && _openMenu == null,
            DragBegan = OnSceneTabDragBegan,
            Finished = OnSceneTabDragFinished,
        };

        _globalRail = new GroupRailController(this, GhostLayer)
        {
            IsBlocked = () => _globalDrag.IsActive || _contextDrag.IsActive || _sceneTabDrag.IsActive,
            ScrollToGroup = index => ScrollToGroup(GlobalScroll, GlobalGroups, _globalAnchors, index),
            CreateGroup = () => AddGroupToZone(global: true),
            MoveGroup = (from, to) => MoveRailGroup(global: true, from, to),
        };
        _contextRail = new GroupRailController(this, GhostLayer)
        {
            IsBlocked = () => _globalDrag.IsActive || _contextDrag.IsActive || _sceneTabDrag.IsActive,
            ScrollToGroup = index => ScrollToGroup(ContextScroll, ContextGroups, _contextAnchors, index),
            CreateGroup = () => AddGroupToZone(global: false),
            MoveGroup = (from, to) => MoveRailGroup(global: false, from, to),
        };

        _globalSceneHover = new SceneHoverDragSwitch(this, GlobalSceneTabs)
        {
            CurrentKey = () => PanelLibrary.ActiveGlobalScene()?.Id ?? "",
            IsDragging = () => _globalDrag.IsDragging || _contextDrag.IsDragging,
            TargetChanged = OnGlobalSceneHoverTargetChanged,
            SwitchRequested = OnGlobalSceneHoverSwitch,
        };
        _contextSceneHover = new SceneHoverDragSwitch(this, ContextSceneTabs)
        {
            CurrentKey = () => _contextSceneId ?? PanelManageView.CommonKey,
            IsDragging = () => _globalDrag.IsDragging || _contextDrag.IsDragging,
            TargetChanged = OnContextSceneHoverTargetChanged,
            SwitchRequested = OnContextSceneHoverSwitch,
        };

        ConfigureRailHost(GlobalRailHost, GlobalRailScroll);
        ConfigureRailHost(ContextRailHost, ContextRailScroll);

        InitSceneNav();

        // 分组导航只是滚动锚点：滚动时同步高亮（视口顶部所在的分组）
        GlobalScroll.ScrollChanged += (_, _) =>
            SyncRail(GlobalScroll, GlobalGroups, _globalRailBars, _globalAnchors);
        ContextScroll.ScrollChanged += (_, _) =>
            SyncRail(ContextScroll, ContextGroups, _contextRailBars, _contextAnchors);

        // 视口变大 / 变小（拖分割条、改面板高度）后，重算末尾留白
        GlobalScroll.SizeChanged += (_, _) =>
            UpdateZonePad(GlobalScroll, GlobalGroups, _globalAnchors, _globalPad);
        ContextScroll.SizeChanged += (_, _) =>
            UpdateZonePad(ContextScroll, ContextGroups, _contextAnchors, _contextPad);

        try
        {
            var icon = App.LoadIconSource();
            if (icon != null) LogoImage.Source = icon;
            else LogoFallback.Visibility = Visibility.Visible;
        }
        catch { LogoFallback.Visibility = Visibility.Visible; }

        SetPinned(false);   // 内部会推面板镜像（构造期 _window 尚未赋值 → Empty，Show 后再推有效快照）
        RebuildAll();

        // 暂存区页（照 Quicker：AI 写好的草稿在面板左栏；设置 → 动作 → 暂存区是同一份的列表视图）
        StashView.ItemsChanged += UpdateStashRail;
        StashView.RefreshCount();   // 预热只为左栏计数；卡片等真正切到暂存区页再建，不挂在待命窗口上

        Loaded += (_, _) =>
        {
            if (PrewarmOnly)
            {
                // 预热窗口在屏幕外渲染：用户看不见，也别让它压在光标上挡住点击。
                Left = -32000;
                Top = -32000;
            }
            else
            {
                PlaceAtCursor(_invokeX, _invokeY);
            }
            // 按上次停留的页恢复（暂存区的搜索框收起、列表刷新都在 ApplyPageMode 里）
            ApplyPageMode();
        };
        Activated += (_, _) =>
        {
            // 菜单（含子菜单）开着时焦点归菜单：抢到搜索框会让 ContextMenu 的
            // IsKeyboardFocusWithin 变 false，WPF 随即把整份菜单关掉（2026-11-26 用户报
            // 「从二级往根菜单移，整个右键菜单关闭」，焦点就是这么丢的）。
            if (_openMenu is { IsOpen: true }) return;
            FocusSearch();
        };

        PreviewMouseLeftButtonDown += OnWindowMouseDown;
        PreviewMouseMove += OnWindowMouseMove;
        PreviewMouseLeftButtonUp += (_, _) => _blankDragArmed = false;
        PreviewMouseDown += OnWindowPreviewMouseDown;
        ContextMenuOpening += OnWindowContextMenuOpening;
        SourceInitialized += (_, _) =>
        {
            if (_noActivate) ApplyNoActivate(true);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) HwndSource.FromHwnd(hwnd)?.AddHook(PanelWndProc);
        };
    }

    // 用户手动拖边框调整大小时只记下这次尺寸（按实时显示器缩放折回 DIP）；
    // DPI 变化时系统夹取写回 Width/Height 不是用户意图，不能覆盖偏好尺寸。
    private const int WmSizing = 0x0214;
    private const int WmExitSizeMove = 0x0232;

    private IntPtr PanelWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSizing)
        {
            _userSizing = true;
        }
        else if (msg == WmExitSizeMove && _userSizing)
        {
            _userSizing = false;
            CaptureUserSize();
        }
        return IntPtr.Zero;
    }

    private void CaptureUserSize()
    {
        if (!IsVisible || PrewarmOnly) return;
        if (WindowPlacement.PhysicalRect(this) is not Int32Rect box) return;
        ScreenGeometry? screen = Screens.At(box.X + box.Width / 2, box.Y + box.Height / 2);
        if (screen == null) return;

        // 按实时显示器比例把物理宽高折回 DIP；不一致的 WPF DpiScale 不参与。
        _preferredWidthDip = Math.Max(MinWidth, box.Width / screen.Scale);
        _preferredHeightDip = Math.Max(MinHeight, box.Height / screen.Scale);
    }

    /// <summary>鼠标唤起的面板被点到输入框：先激活，否则键盘输入还留在目标程序里。</summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_noActivate) return;
        if (IsTextInput(e.OriginalSource as DependencyObject)) ActivateForInput();
    }

    /// <summary>点在文本输入类控件里（搜索框 / 暂存区输入框 / 下拉框）。只认这几种，点磁贴不激活。</summary>
    private static bool IsTextInput(DependencyObject? node)
    {
        for (DependencyObject? d = node; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is TextBox or PasswordBox or ComboBox) return true;
        }
        return false;
    }

    /// <summary>
    /// 空白处左键拖动窗口（照 Quicker）：磁贴 / 按钮 / 输入框 / 滚动条 / 分割条仍归自己处理。
    /// </summary>
    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (!_blankDragArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _blankDragArmed = false; return; }

        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _blankDragStart.X) < 4 && Math.Abs(p.Y - _blankDragStart.Y) < 4) return;

        _blankDragArmed = false;
        try { DragMove(); }
        catch (InvalidOperationException) { /* 鼠标已抬起 */ }
    }

    /// <summary>右键：有自己菜单的控件交给控件；只有上下两区的空白弹区菜单，标题栏 / 左栏空白不弹空菜单。</summary>
    private void OnWindowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 菜单要键盘（方向键 / 子菜单），先把这次唤起的面板激活；只是点磁贴跑动作时不会走到这。
        ActivateForInput();

        var src = e.OriginalSource as DependencyObject;
        bool hasOwnMenu = FindContextMenuOwner(src) != null;
        bool interactive = IsInteractive(src);
        bool inGlobal = GlobalScroll.IsMouseOver || GlobalGroups.IsMouseOver || GlobalSceneTabsHost.IsMouseOver;
        bool inContext = ContextScroll.IsMouseOver || ContextGroups.IsMouseOver || ContextSceneTabsHost.IsMouseOver;

        PanelWindowMenuKind kind = PanelWindowMenuPolicy.Resolve(hasOwnMenu, interactive, inGlobal, inContext);
        if (hasOwnMenu) return;   // 磁贴 / 场景标签 / 分组导航条自己的菜单
        if (interactive) return;  // 输入框 / 滚动条 / 分割条等，别抢原生行为

        if (kind == PanelWindowMenuKind.GlobalZone)
        {
            ShowZoneMenu(global: true, GroupAt(Mouse.GetPosition(this)));
            e.Handled = true;
        }
        else if (kind == PanelWindowMenuKind.ContextZone)
        {
            ShowZoneMenu(global: false, GroupAt(Mouse.GetPosition(this)));
            e.Handled = true;
        }
        else
        {
            // 标题栏 / 左栏空白：没有面板命令项，直接不弹空菜单，也别让 WPF 补原生菜单。
            e.Handled = true;
        }
    }

    /// <summary>沿视觉树找第一个带 ContextMenu 的元素（有就交给它自己弹）。</summary>
    private static ContextMenu? FindContextMenuOwner(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is FrameworkElement fe && fe.ContextMenu != null) return fe.ContextMenu;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>
    /// 光标下的分组（分组块 / 磁贴网格的 Tag 是 group）。
    /// </summary>
    /// <remarks>
    /// 分组块与 <see cref="TileGridPanel"/> 没有背景，空白格子上 WPF 命中测试会直接穿到
    /// <see cref="ScrollViewer"/>，只靠 <see cref="InputHitTest"/> 会把分组内空白误判成「不在任何分组」，
    /// 随后区菜单回退到默认（第一个）分组。命中不到 Tag 时按分组块在视口里的纵向区间归属：
    /// 从该组标题到下一组标题之前都算这一组，最后一组延伸到视口底部。
    /// </remarks>
    private PanelGroupDto? GroupAt(Point pos)
    {
        if (InputHitTest(pos) is DependencyObject d)
        {
            while (d != null)
            {
                if (d is FrameworkElement fe && fe.Tag is PanelGroupDto g) return g;
                d = VisualTreeHelper.GetParent(d);
            }
        }
        return GroupAtGeometry(pos);
    }

    private PanelGroupDto? GroupAtGeometry(Point pos) =>
        GroupAtInZone(GlobalGroups, GlobalScroll, pos)
        ?? GroupAtInZone(ContextGroups, ContextScroll, pos);

    private PanelGroupDto? GroupAtInZone(StackPanel host, ScrollViewer scroll, Point pos)
    {
        if (!scroll.IsVisible || scroll.ActualWidth <= 0 || scroll.ActualHeight <= 0) return null;

        Point origin = scroll.TranslatePoint(new Point(0, 0), this);
        var viewport = new Rect(origin, new Size(scroll.ActualWidth, scroll.ActualHeight));
        if (!viewport.Contains(pos)) return null;

        var blocks = new List<(PanelGroupDto Group, double Top)>();
        foreach (FrameworkElement block in host.Children.OfType<FrameworkElement>())
        {
            if (block.Tag is not PanelGroupDto g || !block.IsVisible) continue;
            double top = block.TranslatePoint(new Point(0, 0), this).Y;
            blocks.Add((g, top));
        }
        if (blocks.Count == 0) return null;

        for (int i = 0; i < blocks.Count; i++)
        {
            double top = blocks[i].Top;
            double end = i + 1 < blocks.Count ? blocks[i + 1].Top : viewport.Bottom;
            if (pos.Y >= top - 0.5 && pos.Y < end) return blocks[i].Group;
        }

        return pos.Y < blocks[0].Top ? blocks[0].Group : blocks[^1].Group;
    }

    // ============ 未配置提示 ============

    private void CreateSceneForForeground_Click(object sender, RoutedEventArgs e)
    {
        var fg = _foreground;
        if (fg == null) return;

        Features.SuperPanel.CloseForFeature();
        var scene = PanelLibrary.CreateContextScene(fg.ExeName, fg.ExeName, fg.ExePath);
        ConfigHelper.OpenPanelScene(scene.Id);
    }

    private void DismissHint_Click(object sender, RoutedEventArgs e)
    {
        PanelLibrary.Current.HintDismissed = true;
        PanelLibrary.Save();
        ContextHintBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 待命窗口内容按当前配置补齐：配置加载完 / 动作清单变了之后调用，把重建放在隐藏期间做，
    /// 不留给第一次唤起（内容没变就什么都不做）。
    /// </summary>
    internal void RebuildIfStale()
    {
        if (_dirty || ContentChanged()) RebuildAll();
    }

    /// <summary>配置被外部改写后重建内容（宿主收到 <c>actions.changed</c> 时调；只重建，不动窗口几何）。</summary>
    internal void RefreshFromConfig()
    {
        // 待命窗口（隐藏）先只记脏：下次 Adopt 再重建，别在后台上白算几十毫秒。
        if (!IsVisible) { _dirty = true; return; }
        RebuildAll();
        // 暂存区的增删（含从设置页 / 提权侧转发过来的操作）落盘后刷新卡片与计数；签名没变时不重建。
        if (StashView.IsActive) StashView.Reload(force: false);
        else StashView.RefreshCount();   // 停在动作页 / 内置功能页时左栏计数也要跟上（不建卡片）
    }

    /// <summary>
    /// 把「待命」的窗口接上这一次唤起：重新解析上下文、按偏好复位页面与几何、重建磁贴并定位。
    /// </summary>
    /// <remarks>
    /// 与「新建一个窗口」等价，只是跳过了 BAML / 模板 / 字体 / 首次渲染的冷启动开销。
    /// 由 <see cref="Features.SuperPanel"/> 在 UI 线程调用，调用方随后 <c>Show()</c>。
    /// </remarks>
    internal void Adopt(ForegroundApp? foreground, int invokeX, int invokeY)
    {
        PrewarmOnly = false;
        _foreground = foreground;
        _invokeX = invokeX;
        _invokeY = invokeY;
        _searchDebounce.Cancel();

        var panel = PanelLibrary.Current;
        _resolved = PanelSceneResolver.Resolve(panel, foreground);
        _contextSceneId = _resolved.Scene?.Id;
        ApplyPreferences();

        // 一次性交互状态复位成「刚建出来」的样子：
        _selected = -1;
        _blankDragArmed = false;
        _interactCount = 0;
        _modalCount = 0;
        SetPinned(false);
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = string.Empty;
        _searchDebounce.Cancel();   // 清空搜索框引起的那次防抖不用再跑，重建与否交给下面的内容指纹

        // 预热时为了不闪、不抢焦点临时改过的窗口属性，这里全部还原；
        // 显示本身也不激活：所有入口都靠 PrepareNoActivate 标出的「不拿前台」。
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;

        // 内容没变（同一份配置、同一场景、同一个空搜索词）就直接复用预热时建好的磁贴。
        if (_dirty || ContentChanged()) RebuildAll();

        if (StashView.IsActive) StashView.Reload(force: false);
        else StashView.RefreshCount();   // 面板停在动作页时左栏的草稿数也要是最新的
        PlaceAtCursor(invokeX, invokeY);
        ApplyPageMode();
    }

    /// <summary>
    /// 运行表更新：记住每个动作的份数，并把已建好的磁贴右上角绿点同步一次（不重建页面）。
    /// 下次 <see cref="RebuildAll"/> 会按这份份数把角标重新挂上。
    /// </summary>
    internal void ApplyRunState(IReadOnlyList<RunTileState>? runs)
    {
        _runCounts.Clear();
        if (runs != null)
        {
            foreach (RunTileState run in runs)
            {
                if (string.IsNullOrEmpty(run.ActionId) || run.Count <= 0) continue;
                _runCounts[run.ActionId] = RunCountOf(run.ActionId) + run.Count;
            }
        }

        foreach ((Button button, Border badge) in _runBadges)
        {
            if (button.Tag is not PanelTileRef tile) continue;

            UpdateRunBadge(badge, RunCountOf(tile.ActionId));
            // 右键菜单里「停止运行」的可见性也要跟着运行表走：菜单是建磁贴时缓存的，
            // 常驻动作往往在面板预热之后才开跑，不在这一刻同步就只能等下次重建。
            if (button.ContextMenu is { } menu) SyncStopRunItem(menu, tile.ActionId);
        }
    }

    /// <summary>这个动作当前有几份在跑（普通 + 常驻合并；没在跑 = 0）。</summary>
    private int RunCountOf(string? actionId) =>
        !string.IsNullOrEmpty(actionId) && _runCounts.TryGetValue(actionId, out int count) ? count : 0;

    /// <summary>把当前内容指纹记下来（每次 <see cref="RebuildAll"/> 末尾调用）。</summary>
    private void CaptureContent()
    {
        _builtConfig = PanelLibrary.Current;
        _builtActiveSceneId = _builtConfig.Global.ActiveSceneId;
        _builtSceneId = _resolved.Scene?.Id;
        _builtHint = _resolved.ShowHint;
        _builtQuery = SearchBox.Text?.Trim() ?? "";
        _builtRevision = PanelLibrary.Revision;
        _builtForeground = ForegroundKey(_foreground);
        _dirty = false;
    }

    /// <summary>距上次建磁贴之后，决定内容的那几样有没有变。</summary>
    private bool ContentChanged()
    {
        var cfg = PanelLibrary.Current;
        return !ReferenceEquals(_builtConfig, cfg)
               || !string.Equals(_builtActiveSceneId, cfg.Global.ActiveSceneId, StringComparison.Ordinal)
               || !string.Equals(_builtSceneId, _resolved.Scene?.Id, StringComparison.Ordinal)
               || _builtHint != _resolved.ShowHint
               || !string.Equals(_builtQuery, SearchBox.Text?.Trim() ?? "", StringComparison.Ordinal)
               // 分组里的动作是原地增删的：引用不变、Revision 会变（新建动作后待命窗口必须重建）
               || _builtRevision != PanelLibrary.Revision
               // 「尚未为 X 添加专用设置」用的是唤起时的前台进程：换了程序、没换场景也要重写文案
               || !string.Equals(_builtForeground, ForegroundKey(_foreground), StringComparison.Ordinal);
    }

    private static string ForegroundKey(ForegroundApp? foreground) =>
        foreground == null
            ? ""
            : string.IsNullOrEmpty(foreground.ExePath)
                ? foreground.ExeName ?? ""
                : foreground.ExePath;

    /// <summary>
    /// 收起并待命：像关窗一样保存偏好、收掉菜单 / 拖放残留，然后只 <c>Hide</c> 不销毁。
    /// 视觉树留给下一次 <see cref="Adopt"/> 直接复用。
    /// </summary>
    internal void Park()
    {
        CleanupSession();
        try { Hide(); } catch { /* 已经关了 */ }
    }

    /// <summary>按面板偏好还原尺寸、上下区比例与上次停留的页（新建与复用两条路径共用）。</summary>
    private void ApplyPreferences()
    {
        var prefs = PanelLibrary.Current.Preferences;
        _preferredWidthDip = prefs.Width;
        _preferredHeightDip = prefs.Height;
        Width = _preferredWidthDip;
        Height = _preferredHeightDip;

        _globalRatio = Math.Clamp(prefs.GlobalRatio, 0.15, 0.85);
        ApplySplitRatio();

        // 上次停留的页（动作面板 / 暂存区 / 内置功能）：别每次打开都回到动作面板。
        // XAML 默认是动作面板，其余页在 Loaded 里再切（此时窗口还没显示，切了不闪）。
        _page = prefs.LastPage?.ToLowerInvariant() switch
        {
            "stash" => PanelPage.Stash,
            "features" => PanelPage.Features,
            _ => PanelPage.Actions,
        };
    }

    /// <summary>一次会话收尾：停搜索防抖、清拖放占位、关菜单、保存偏好。关窗与待命共用。</summary>
    private void CleanupSession()
    {
        _searchDebounce.Cancel();
        CancelTransientInteractions();
        ClearDropHole();
        if (_openMenu is { IsOpen: true }) _openMenu.IsOpen = false;
        _openMenu = null;
        StashView.SetActive(false);
        SavePreferences();
    }

    /// <summary>收起 / 隐藏 / 关窗前停掉一切拖动与轨道悬停，别让计时器在后台继续跑。</summary>
    private void CancelTransientInteractions()
    {
        if (_globalDrag.IsActive) _globalDrag.Cancel();
        if (_contextDrag.IsActive) _contextDrag.Cancel();
        if (_sceneTabDrag.IsActive) _sceneTabDrag.Cancel();
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        long now = Environment.TickCount64;
        _globalRail?.CancelAll(now);
        _contextRail?.CancelAll(now);
    }

    /// <summary>把窗口大小、上下区比例、停留页记进面板偏好（跟窗口一起关掉时也要记）。</summary>
    private void SavePreferences()
    {
        var prefs = PanelLibrary.Current.Preferences;
        double w = _preferredWidthDip > 0 ? _preferredWidthDip : Width;
        double h = _preferredHeightDip > 0 ? _preferredHeightDip : Height;

        bool dirty = false;
        if (w >= 340 && h >= 320 && (Math.Abs(prefs.Width - w) > 0.5 || Math.Abs(prefs.Height - h) > 0.5))
        {
            prefs.Width = w;
            prefs.Height = h;
            dirty = true;
        }
        if (Math.Abs(prefs.GlobalRatio - _globalRatio) > 0.001)
        {
            prefs.GlobalRatio = _globalRatio;
            dirty = true;
        }

        string page = _page switch
        {
            PanelPage.Stash => "stash",
            PanelPage.Features => "features",
            _ => "actions",
        };
        if (!string.Equals(prefs.LastPage, page, StringComparison.OrdinalIgnoreCase))
        {
            prefs.LastPage = page;
            dirty = true;
        }
        if (dirty) PanelLibrary.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        // 拖放占位 / 它的延后清除计时器不能跟着窗口留下；偏好也要落盘。
        CleanupSession();
        base.OnClosed(e);
    }

    // ============ 双区高度 ============

    /// <summary>按比例设置上下两区高度（分割条拖动后调用）。</summary>
    private void ApplySplitRatio()
    {
        GlobalRow.Height = new GridLength(_globalRatio, GridUnitType.Star);
        ContextRow.Height = new GridLength(1 - _globalRatio, GridUnitType.Star);
    }

    /// <summary>
    /// 分割条拖动：不交给 GridSplitter 写死像素，而是换算成比例写回星号行，
    /// 这样窗口缩放时两区仍按比例伸缩（比例记入 Preferences.GlobalRatio）。
    /// </summary>
    private void PaneSplitter_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double total = GlobalRow.ActualHeight + ContextRow.ActualHeight;
        if (total <= 0) return;

        double min = Math.Max(96, total * 0.15);
        double max = Math.Min(total - 96, total * 0.85);
        if (max < min) { e.Handled = true; return; }

        double proposed = Math.Clamp(GlobalRow.ActualHeight + e.VerticalChange, min, max);
        double ratio = proposed / total;
        if (Math.Abs(ratio - _globalRatio) > 0.0001)
        {
            _globalRatio = ratio;
            ApplySplitRatio();
        }
        e.Handled = true;
    }

    // ============ 定位 ============

    /// <summary>
    /// 以光标为中心展开（鼠标落在面板正中）；越界时整体平移到目标显示器工作区内。
    /// 几何按**唤起光标所在显示器**实时查询（物理像素 + 该屏有效 DPI），不信任隐藏待命窗口的旧 DPI 变换。
    /// </summary>
    private void PlaceAtCursor(int px, int py)
    {
        if (!TryPanelPhysicalRect(px, py, out Int32Rect rect, out ScreenGeometry screen)) return;

        // 先写一份目标显示器比例的 DIP 初值（首次 Show 尽量落在光标附近）；
        // Show 之后由 ConfirmPlacement 用物理矩形钉死，旧 HwndSource 比例不参与最终位置。
        Left = rect.X / screen.Scale;
        Top = rect.Y / screen.Scale;
        _placementPending = true;
    }

    private bool TryPanelPhysicalRect(int px, int py, out Int32Rect rect, out ScreenGeometry screen)
    {
        rect = default;
        screen = null!;

        ScreenGeometry? target = Screens.At(px, py);
        if (target == null) return false;

        double w = _preferredWidthDip > 0 ? _preferredWidthDip : Width;
        double h = _preferredHeightDip > 0 ? _preferredHeightDip : Height;
        if (double.IsNaN(w) || w <= 0) w = 560;
        if (double.IsNaN(h) || h <= 0) h = 620;

        rect = ScreenPlacement.PlacePanelAtCursor(target.WorkBounds, target.Scale, px, py, w, h);
        screen = target;
        return true;
    }

    /// <summary>
    /// Show 之后调用：把面板按目标显示器的物理工作区钉在光标处；再延后一帧吸收首次
    /// <c>WM_DPICHANGED</c>（幂等，不改变 DIP 尺寸）。
    /// </summary>
    internal void ConfirmPlacement()
    {
        if (PrewarmOnly) return;
        ApplyPendingPlacement();
        QueueGeometryCheck();
    }

    private void QueueGeometryCheck()
    {
        if (_confirmQueued) return;
        _confirmQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _confirmQueued = false;
            if (!IsVisible || PrewarmOnly) return;
            if (_placementPending) ApplyPendingPlacement();
            else ClampToWorkArea();
        }));
    }

    private void ApplyPendingPlacement()
    {
        if (!TryPanelPhysicalRect(_invokeX, _invokeY, out Int32Rect rect, out ScreenGeometry target)) return;
        ApplyPhysicalWithDpi(rect, target.Scale);
        _placementPending = false;
    }

    private void ApplyPhysicalWithDpi(Int32Rect rect, double scale)
    {
        _applyingGeometry = true;
        try
        {
            WindowPlacement.SyncDpi(this, scale, rect);
            WindowPlacement.ApplyPhysical(this, rect);
        }
        finally
        {
            _applyingGeometry = false;
        }
    }

    /// <summary>
    /// 显示期间 DPI / 显示设置变化：按偏好 DIP × 当前显示器实时缩放重算尺寸（过大时压进工作区），
    /// 保留用户位置并整块夹回当前显示器工作区；不被系统在 DPI 切换时夹取出的临时宽高带偏。
    /// </summary>
    internal void ClampToWorkArea()
    {
        if (!IsVisible || PrewarmOnly || _placementPending || _applyingGeometry) return;
        Int32Rect? current = WindowPlacement.PhysicalRect(this);
        if (current is not { } box) return;

        ScreenGeometry? screen = Screens.At(box.X + box.Width / 2, box.Y + box.Height / 2);
        if (screen == null) return;

        double w = _preferredWidthDip > 0 ? _preferredWidthDip : Width;
        double h = _preferredHeightDip > 0 ? _preferredHeightDip : Height;
        if (double.IsNaN(w) || w <= 0) w = 560;
        if (double.IsNaN(h) || h <= 0) h = 620;

        Int32Rect rect = ScreenPlacement.SizePanelKeepingPosition(
            screen.WorkBounds, screen.Scale, box.X, box.Y, w, h);
        ApplyPhysicalWithDpi(rect, screen.Scale);
    }

    private void OnDisplayChanged()
    {
        // 唤起待确认期间由 ConfirmPlacement 统一钉位；其余（拖动后 DPI 变化 / 广播）按实时缩放恢复尺寸并夹取。
        if (_placementPending || _applyingGeometry) return;
        ClampToWorkArea();
        QueueGeometryCheck();
    }

}
