using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Native;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 动作面板控制器（设计见 <c>docs/panel.md</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 唤起时先记录光标坐标与**目标窗口**（键盘唤起 = 前台窗口；鼠标弹出 = 光标下的顶层窗口），
/// 再创建面板窗口——窗口一显示，前台就变成 LTools 自己，上下文场景必须在创建之前解析。
/// 目标命中「禁止弹出」列表时直接放弃。
/// </para>
/// <para>
/// 键盘路由只处理 Esc：面板打开时搜索框需要正常 IME 与数字输入，全局钩子不能吞可打印字符。
/// 面板内容、场景与动作引用都由 <see cref="PanelLibrary"/> 负责。
/// </para>
/// </remarks>
internal static class SuperPanel
{
    private const string LogSource = "SuperPanel";
    private static SuperPanelWindow? _window;
    private static SuperPanelWindow? _parked;
    private static int _invokeX, _invokeY;

    /// <summary>
    /// 唤起面板时记下的目标窗口：动作跑完收起面板后把前台还给它。
    /// Windows 只会随便挑「下一个」窗口（浏览器多窗口时经常挑错），动作就在别的窗口上取选区 / 注入。
    /// </summary>
    private static IntPtr _targetHwnd;
    private static bool _hiddenForRecording;
    private static bool _prewarmed;

    /// <summary>钉住时挂在面板上的二级窗口（设置 / 非模态编辑器）：关面板时摘掉 Owner 与置顶。</summary>
    private static readonly List<Window> AdoptedWindows = new();

    /// <summary>下一次建窗时直接停到暂存区（<see cref="ShowStash"/> 用；建好即复位）。</summary>
    private static bool _openOnStash;

    /// <summary>下一次建窗时停到指定页（<c>ltools.panel</c> 的 open 操作使用；建好即复位）。</summary>
    private static string? _openOnPage;

    /// <summary>
    /// 下一次建窗时停在动作页、把某个分组的块滚进视野（「采纳到场景」之后用；建好即复位）。
    /// 面板此刻已经关了，所以是「下次打开停在这里」，不在采纳的当口再弹一次窗。
    /// </summary>
    private static string? _openOnGroupId;

    static SuperPanel()
    {
        // 录制期间钩子透明，面板上的点击会被一起录进去：开始录制就关门 / 临时隐藏。
        // 事件是广播（热键 / 托盘发起的也算），可能来自链路线程或钩子线程，一律投到 UI 线程。
        // **别把这件事留在 <c>MacroRecorder</c> 里**：录制在执行器，面板在宿主，那边够不着这扇窗。
        MacroRecording.Started += () => Ui.Post(HideForRecording);
        MacroRecording.Stopped += () => Ui.Post(RestoreAfterRecording);
    }

    /// <summary>
    /// 启动后在 UI 线程空闲时预热一份面板窗口并**留着待命**：BAML / 模板 / 字体 / 图标 / 磁贴布局 /
    /// 首次 <c>Show()</c> 的渲染路径全部提前走一遍，第一次鼠标弹出唤起时直接接上这扇窗，
    /// 不再把冷启动的几百毫秒算在 150ms 延时之外。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只在宿主进程调用（面板在宿主里）。预热窗口在屏幕外（<c>Loaded</c> 里摆到 -32000）、不抢焦点；
    /// 它不参与 <see cref="_window"/> / <see cref="IsOpen"/>，收起后由 <see cref="Close"/> 重新停回待命位。
    /// </para>
    /// <para>
    /// 同一 UI 线程串行：预热排队期间用户先打开了面板，回调看到 <see cref="_window"/> 非空就跳过，
    /// 不会撞车。配置加载完之后可以再调一次：待命窗口还在就只补齐内容（隐藏期间重建），不再建窗。
    /// </para>
    /// </remarks>
    public static void Prewarm()
    {
        var app = Application.Current;
        if (app == null) return;

        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_window != null) return;   // 正开着：内容交给 Refresh() 管

            // 已经有待命窗口（启动早期先建好 BAML / 渲染路径）：配置加载完之后只补内容。
            if (_parked != null)
            {
                _parked.RebuildIfStale();
                return;
            }
            if (_prewarmed) return;
            _prewarmed = true;

            long started = Environment.TickCount64;
            try
            {
                // 按「此刻的前台」预解析上下文：用户通常就是在同一个程序上鼠标弹出面板，
                // 这样预热出来的磁贴/提示条跟真正唤起时一致，够用就直接复用（不必重建）。
                ForegroundApp? front = null;
                try { front = ForegroundApp.FromHandle(Win32.GetForegroundWindow()); } catch { /* 取不到按通用内容预热 */ }

                var warm = CreateWindow(front);
                warm.PrewarmOnly = true;
                warm.WindowStartupLocation = WindowStartupLocation.Manual;
                warm.ShowActivated = false;
                warm.ShowInTaskbar = false;
                warm.Topmost = false;

                // 先真显示一次（屏幕外、不激活），让 WPF 建 HWND、跑完布局与首帧渲染，再藏起来待命。
                warm.Show();
                warm.Hide();
                _parked = warm;
                AppLog.Info(LogSource, $"面板预热完成 · {Environment.TickCount64 - started} ms");
            }
            catch (Exception ex)
            {
                _prewarmed = false;   // 允许配置加载完后再试一次
                AppLog.Warn(LogSource, $"面板预热失败：{ex.Message}");
            }
        }));
    }

    /// <summary>
    /// 建一扇面板窗口并挂上控制器级事件（激活 / 关闭 / 按下时把悬浮项顶回最前）。
    /// 预热与真正唤起共用，保证待命窗口被接上之后行为与新窗口完全一致。
    /// </summary>
    private static SuperPanelWindow CreateWindow(ForegroundApp? foreground)
    {
        var win = new SuperPanelWindow(foreground, _invokeX, _invokeY);

        win.Closed += (_, _) =>
        {
            if (_window == win) _window = null;
            if (_parked == win) _parked = null;
            PublishMirror();
        };
        // 悬浮项要永远盖在面板前面（照 Quicker）：两边都是 Topmost，同一层里谁最后
        // SetWindowPos 谁在前，面板一显示 / 一激活就会把悬浮按钮盖住。面板每次激活都把
        // 悬浮项重新顶回去（悬浮窗是 WS_EX_NOACTIVATE，不会把焦点从面板抢走）。
        win.Activated += (_, _) => { FloatingManager.RaiseAllAbove(); PublishMirror(); };
        win.Deactivated += (_, _) => PublishMirror();
        // 在面板里按下鼠标时，Windows 会把面板提到 topmost 带的最前面——即使它已经是活动窗口
        // （这时不会再触发 Activated）。悬浮项要一直盖在面板上面，所以每次按下都顶一次；
        // 只改 z 序（SWP_NOACTIVATE），不会把焦点从面板抢走。
        win.PreviewMouseDown += (_, _) => FloatingManager.RaiseAllAbove();

        return win;
    }

    /// <summary>面板是否已打开。</summary>
    public static bool IsOpen => _window != null;

    /// <summary>唤起瞬间的光标 X（屏幕物理像素）。面板未打开时为 0。</summary>
    public static int InvokeX => _invokeX;

    /// <summary>唤起瞬间的光标 Y（屏幕物理像素）。面板未打开时为 0。</summary>
    public static int InvokeY => _invokeY;

    /// <summary>面板是否已钉住——钉住时点击外部不关闭（钩子那边读镜像里的 <c>Pinned</c>）。</summary>
    public static bool IsPinned => _window?.IsPinned == true;

    /// <summary>面板状态变了（宿主据此把整份状态推给提权进程的钩子）。</summary>
    internal static event Action? StateChanged;

    /// <summary>
    /// 把当前面板状态发布给钩子线程的纯数据镜像（阶段 2）。只能在主 UI 线程调用。
    /// 钩子线程不能碰 WPF 窗口 / 菜单，它读 <see cref="HookMirror.Panel"/> 做同步吞 / 放判定；
    /// 窗口矩形不进镜像（钩子自己按 HWND 调 GetWindowRect），所以拖动 / 缩放不必推送。
    /// 面板建窗、关闭、钉住、菜单开合、子菜单展开、交互计数变化、激活态变化都要调一次。
    /// </summary>
    internal static void PublishMirror()
    {
        var w = _window;
        if (w == null)
        {
            HookMirror.PublishPanel(HookMirror.PanelSnapshot.Empty);
            StateChanged?.Invoke();
            return;
        }
        IntPtr hwnd = IntPtr.Zero;
        try { hwnd = new WindowInteropHelper(w).Handle; }
        catch { /* 窗口刚建好还没句柄：按 0 处理，下次布局事件会补推 */ }
        HookMirror.PublishPanel(new HookMirror.PanelSnapshot
        {
            Open = true,
            Pinned = w.IsPinned,
            Interacting = w.InteractCount > 0,
            Modal = w.ModalCount > 0,
            Active = w.IsActive,
            Hwnd = hwnd,
            MenuRects = w.OpenMenuRects(),
        });
        StateChanged?.Invoke();
    }

    /// <summary>面板上是否开着可见的子对话框（<c>Owner = 面板</c>）。</summary>
    public static bool HasOpenDialog
    {
        get
        {
            var w = _window;
            if (w == null) return false;
            var windows = Application.Current?.Windows;
            if (windows == null) return false;
            foreach (Window x in windows)
                if (!ReferenceEquals(x, w) && ReferenceEquals(x.Owner, w) && x.IsVisible) return true;
            return false;
        }
    }

    /// <summary>
    /// 开始键鼠录制前让开屏幕。面板上有对话框时改为临时隐藏（关闭 Owner 会连带销毁对话框）。
    /// </summary>
    public static void HideForRecording()
    {
        var w = _window;
        if (w == null) return;
        // 没钉住照旧真关；钉住时只临时隐藏（录完 RestoreAfterRecording 放回来），不算关闭面板。
        if (!HasOpenDialog && !w.IsPinned)
        {
            Close();
            return;
        }
        if (_hiddenForRecording) return;
        _hiddenForRecording = true;
        try { w.Hide(); } catch { /* 隐藏失败不影响录制 */ }
    }

    /// <summary>录制结束：恢复被 <see cref="HideForRecording"/> 临时隐藏的面板。</summary>
    public static void RestoreAfterRecording()
    {
        if (!_hiddenForRecording) return;
        _hiddenForRecording = false;
        var w = _window;
        if (w == null) return;
        try { w.Show(); } catch { /* 恢复失败不影响编辑 */ }
        w.ClampToWorkArea();
        FloatingManager.RaiseAllAbove();
    }

    /// <summary>切换显示/关闭。</summary>
    public static void Toggle()
    {
        if (_window != null) { Close(); return; }
        Show();
    }

    /// <summary>
    /// 在光标处显示面板（键盘唤起：上下文按前台窗口解析）。
    /// </summary>
    public static void Show() => ShowCore(IntPtr.Zero, null, null);

    /// <summary>
    /// 显示面板并直接停在「暂存区」（内置功能 <c>ltools.stash</c> / 「在暂存区编辑」/ <c>panel.stash</c> 用）。
    /// </summary>
    public static void ShowStash()
    {
        var w = _window;
        if (w != null)
        {
            w.ShowStashPage();
            w.Activate();
            FloatingManager.RaiseAllAbove();
            return;
        }

        _openOnStash = true;
        Show();
    }

    /// <summary>
    /// 显示面板并停在指定页：<c>actions</c> / <c>stash</c> / <c>features</c>；空 = 按偏好。
    /// </summary>
    public static void ShowPage(string? page)
    {
        string target = (page ?? "").Trim().ToLowerInvariant();
        if (target is not ("actions" or "stash" or "features")) target = "";

        var w = _window;
        if (w != null)
        {
            ApplyPage(w, target);
            w.Activate();
            FloatingManager.RaiseAllAbove();
            return;
        }

        _openOnPage = target.Length == 0 ? null : target;
        Show();
    }

    private static void ApplyPage(SuperPanelWindow w, string page)
    {
        switch (page)
        {
            case "stash": w.ShowStashPage(); break;
            case "features": w.ShowFeaturesPage(); break;
            case "actions": w.ShowActionPage(null); break;
        }
    }

    /// <summary>
    /// 「采纳到场景」之后：下一次打开面板停在动作页，并把那个分组滚进视野。
    /// 面板已在的话当场切过去（不额外弹窗，调用方负责先关）。
    /// </summary>
    public static void OpenOnGroup(string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return;

        var w = _window;
        if (w != null)
        {
            w.ShowActionPage(groupId);
            return;
        }

        _openOnGroupId = groupId;
    }

    /// <summary>
    /// 在光标处显示面板。
    /// </summary>
    /// <param name="contextHwnd">
    /// 上下文窗口句柄。鼠标弹出唤起时传**光标下的顶层窗口**：鼠标弹出不会激活后台窗口，
    /// 此刻前台可能还停在别的程序上。照 Quicker：先把这个窗口激活（面板关掉后焦点回到它），
    /// 上下文也按它解析。传 <see cref="IntPtr.Zero"/> 时用当前前台窗口（键盘唤起 / CapsLock+T）。
    /// </param>
    public static void Show(IntPtr contextHwnd) => ShowCore(contextHwnd, null, null);

    /// <summary>
    /// 在指定屏幕物理坐标处显示面板（宿主收到 <c>panel.show</c> 时用它，位置按唤起瞬间的光标，
    /// 而不是宿主当前光标——用户可能已经挪开了）。
    /// </summary>
    public static void Show(IntPtr contextHwnd, int invokeX, int invokeY) => ShowCore(contextHwnd, invokeX, invokeY);

    private static void ShowCore(IntPtr contextHwnd, int? invokeX, int? invokeY)
    {
        if (_window != null) return;

        // 建窗是异步的：把「是否停到暂存区」摘进局部变量，别让后续 Show 影响这一次
        bool openOnStash = _openOnStash;
        string? openOnPage = _openOnPage;
        string? openOnGroup = _openOnGroupId;
        _openOnStash = false;
        _openOnPage = null;
        _openOnGroupId = null;

        // 唤起瞬间记录光标位置（windowPin.toggle 等内部命令依赖该坐标）
        if (invokeX.HasValue && invokeY.HasValue) { _invokeX = invokeX.Value; _invokeY = invokeY.Value; }
        else if (Win32.GetCursorPos(out var pt)) { _invokeX = pt.X; _invokeY = pt.Y; }
        else { _invokeX = 0; _invokeY = 0; }

        // 钩子回调里只取句柄（微秒级）；进程 / 标题 / 类名放到 UI 线程补全，
        // 避免 MainModule 在个别进程上阻塞低级钩子回调。
        IntPtr fgHwnd = Win32.GetForegroundWindow();
        IntPtr targetHwnd = contextHwnd;

        // 光标下正好是 LTools 自己的浮层（提示卡片 / 录制指示器）时，仍按前台程序算
        if (targetHwnd == IntPtr.Zero || ForegroundApp.IsOwnOverlay(targetHwnd))
            targetHwnd = fgHwnd;

        OnUi(() =>
        {
            if (_window != null) return;

            var foreground = ForegroundApp.FromHandle(targetHwnd);
            if (foreground == null && targetHwnd != fgHwnd)
                foreground = ForegroundApp.FromHandle(fgHwnd);   // 句柄已销毁：退回前台
            if (foreground != null && PanelLibrary.IsBlocked(foreground.ExeName, foreground.ExePath))
            {
                AppLog.Info(LogSource, $"目标程序在「禁止弹出」列表里：{foreground.ExeName}");
                return;
            }

            // 照 Quicker：长按在哪个窗口上，就先把那个窗口激活——面板关掉后焦点回到它，
            // 之后的动作也作用在它身上。短按不走这里（由注入的原生右键完成激活）；
            // 键盘唤起时它本来就在前台，不用切。桌面 / 任务栏不激活。
            if (contextHwnd != IntPtr.Zero && !ForegroundApp.IsShellWindow(targetHwnd))
                WindowAction.ActivateNoWait(targetHwnd);

            // 记住目标窗口：动作跑完 CloseAfterUse 收起面板时要把前台还给它。
            // 桌面 / 任务栏和 LTools 自己的窗口不记（没有可还的「目标程序」）。
            _targetHwnd = !ForegroundApp.IsShellWindow(targetHwnd) && !ForegroundApp.IsOwnWindow(targetHwnd)
                ? targetHwnd
                : IntPtr.Zero;

            // 预热好的那一扇先接上：省掉建窗 / BAML / 首次渲染，第一次唤起就和后续一样快。
            var win = _parked;
            _parked = null;

            // 所有入口（鼠标 / 键盘 / 托盘 / 动作单元）都**不拿前台**：目标程序继续拿着键盘焦点
            // 与选区，否则 QQ 这类应用在被重新激活时会把焦点交给输入框，取词就是空的。
            // 键盘入口不再「唤起即可打字」：要输入时点一下搜索框（ActivateForInput）再激活。
            // 一套语义优先——两条入口只有一条修复，用户主要用的那条会撞上另一条的坑。
            if (win != null)
            {
                win.PrepareNoActivate();   // 要在 Adopt 之前：Adopt 会复位 ShowActivated
                win.Adopt(foreground, _invokeX, _invokeY);
            }
            else
            {
                win = CreateWindow(foreground);
                win.PrepareNoActivate();
            }

            _window = win;
            _hiddenForRecording = false;
            win.ApplyRunState(PanelRunState.Current);

            win.Show();
            win.ConfirmPlacement();
            PublishMirror();   // 建窗后才有 HWND，这时推第一份镜像
            if (openOnStash) win.ShowStashPage();
            else if (openOnPage != null) ApplyPage(win, openOnPage);
            else if (openOnGroup != null) win.ShowActionPage(openOnGroup);
            FloatingManager.RaiseAllAbove();
        });
    }

    /// <summary>
    /// 把工作放到 UI 线程；已经在 UI 线程上就直接执行，省掉一次 Dispatcher 排队
    /// （宿主收到 <c>panel.show</c> 时本来就在 UI 线程，多排一次会晚一帧才见到窗口）。
    /// </summary>
    private static void OnUi(Action action)
    {
        var app = Application.Current;
        if (app == null) return;
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.BeginInvoke(action);
    }

    /// <summary>
    /// 运行表更新（宿主收到 <c>run.state</c> / 面板快照）：开着的面板只改对应磁贴的角标，
    /// 不重建页面；待命窗口也记一份，下一次唤起直接带上。
    /// </summary>
    public static void ApplyRunState()
    {
        var runs = PanelRunState.Current;
        _window?.ApplyRunState(runs);
        _parked?.ApplyRunState(runs);
    }

    /// <summary>
    /// 配置被外部改写后重建打开着的面板（宿主收到 <c>actions.changed</c> 时用；没开就什么都不做）。
    /// 待命窗口只标脏，等下一次 <see cref="SuperPanelWindow.Adopt"/> 再重建。
    /// </summary>
    public static void Refresh()
    {
        _window?.RefreshFromConfig();
        _parked?.RefreshFromConfig();
    }

    /// <summary>关闭面板（若已打开）。这是**真的收起来**：✕、CapsLock+T 走它。</summary>
    /// <remarks>
    /// 只 <c>Hide</c> 不销毁：窗口连同已渲染好的视觉树停回待命位，下次唤起直接 <c>Show</c>，
    /// 打开延迟从「新建窗口 + 首帧」降到一两毫秒。真的销毁只发生在进程退出（WPF 关窗）。
    /// </remarks>
    public static void Close()
    {
        var w = _window;
        if (w == null) return;
        ReleaseAdoptedWindows();
        _window = null;
        _hiddenForRecording = false;
        _targetHwnd = IntPtr.Zero;   // 主动收起：不替用户还焦点（下一次唤起会重新记）
        PublishMirror();   // 先撤镜像：钩子线程立刻知道面板已关，不必等窗口隐藏完

        try
        {
            w.Park();
            _parked = w;
        }
        catch
        {
            // 窗口已经不可用（真实关闭中）：别再留一份坏的待命窗口。
            if (ReferenceEquals(_parked, w)) _parked = null;
        }
    }

    /// <summary>
    /// 钉住时把面板当作二级窗口的 Owner：二级窗口跟着面板置顶（<c>docs/wpf.md</c> §3），
    /// 既不会被置顶面板挡住，也不会把面板压到它下面。没钉住 / 面板没开时什么都不做。
    /// 关面板时统一摘掉 Owner 并恢复非置顶。
    /// </summary>
    internal static bool AdoptWindow(Window window)
    {
        var panel = _window;
        if (panel == null || !panel.IsPinned || ReferenceEquals(window, panel)) return false;
        if (window.Owner != null && !ReferenceEquals(window.Owner, panel)) return false;

        try
        {
            if (window.Owner == null) window.Owner = panel;
            window.Topmost = true;
        }
        catch
        {
            return false;
        }

        if (!AdoptedWindows.Contains(window))
        {
            AdoptedWindows.Add(window);
            window.Closed += (_, _) => AdoptedWindows.Remove(window);
        }
        return true;
    }

    internal static void ReleaseAdoptedWindows()
    {
        if (AdoptedWindows.Count == 0) return;
        Window[] windows = AdoptedWindows.ToArray();
        AdoptedWindows.Clear();
        foreach (Window window in windows) ReleaseWindow(window);
    }

    /// <summary>解除一个被接管的窗口：摘掉面板 Owner、恢复非置顶，并递归处理它自己开的子窗口。</summary>
    private static void ReleaseWindow(Window window)
    {
        try
        {
            if (window.Owner is SuperPanelWindow) window.Owner = null;
            foreach (Window owned in window.OwnedWindows) ReleaseWindow(owned);
        }
        catch { /* 窗口已关 */ }
        try { window.Topmost = false; } catch { /* 窗口已关 */ }
    }

    /// <summary>
    /// 「用完即收」的判定：钉住时不收（纯函数，自测直接断言）。见 <see cref="CloseAfterUse"/>。
    /// </summary>
    internal static bool ShouldDismissAfterUse(bool pinned) => !pinned;

    /// <summary>
    /// 面板功能入口的统一「先收面板」闸门：未钉住照旧关掉；钉住时保全面板（不关、不移动）。
    /// 打开外部窗口前要先拿 Owner 用 <see cref="TakeFeatureOwner"/>。
    /// </summary>
    internal static void CloseForFeature()
    {
        if (ShouldDismissAfterUse(IsPinned)) Close();
    }

    /// <summary>
    /// 打开非模态二级窗口（动作编辑器 / 设置 / 对话框）前的统一入口：未钉住先关面板并返回
    /// <c>null</c>；钉住时保留面板并返回它当 Owner（配合 <see cref="AdoptWindow"/>）。
    /// </summary>
    internal static Window? TakeFeatureOwner()
    {
        var w = _window;
        if (!ShouldDismissAfterUse(w?.IsPinned == true)) return w;
        Close();
        return null;
    }

    /// <summary>
    /// 用完即收：跑完一个动作 / 草稿之后收起面板。
    /// **钉住时不收**——钉住就是把它当工具盘（用户要求：点动作、右键编辑都不该让它消失）。
    /// </summary>
    /// <remarks>
    /// 收起后把前台还给唤起时的目标窗口：Hide 之后 Windows 只会挑「下一个」窗口，
    /// 浏览器这类多窗口程序经常挑中另一个窗口，动作就会在错的窗口上取选区 / 注入。
    /// </remarks>
    internal static void CloseAfterUse()
    {
        if (!ShouldDismissAfterUse(IsPinned)) return;

        IntPtr target = _targetHwnd;
        _targetHwnd = IntPtr.Zero;
        Close();

        if (target != IntPtr.Zero && Win32.IsWindow(target))
            WindowAction.ActivateNoWait(target);
    }

    /// <summary>
    /// 打开外部窗口（编辑器 / 参数框 / 动作池 / 确认框）期间让开：钉住时只**隐藏**、不关，
    /// 用完 <see cref="IDisposable.Dispose"/> 再显示回来；没钉住就照旧先关掉。
    /// </summary>
    /// <remarks>
    /// 让开而不是留在屏幕上：面板是 Topmost，模态框会被它盖住、隐藏的 Owner 还会把对话框拍成黑块。
    /// 隐藏期间 <see cref="IsOpen"/> 仍为 true——钉住的面板从没被关掉，只是让开了。
    /// </remarks>
    internal static IDisposable StepAside()
    {
        var w = _window;
        if (w == null) return NoopScope.Instance;
        if (!IsPinned)
        {
            Close();
            return NoopScope.Instance;
        }
        try { w.Hide(); } catch { return NoopScope.Instance; }
        return new ReturnScope(w);
    }

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();
        public void Dispose() { }
    }

    private sealed class ReturnScope : IDisposable
    {
        private readonly SuperPanelWindow _win;
        public ReturnScope(SuperPanelWindow win) => _win = win;

        public void Dispose()
        {
            if (!ReferenceEquals(_window, _win)) return;   // 让开期间被关掉了（✕ / CapsLock+T）
            // 让开期间对话框可能改了面板结构（新建动作 / 删分组）：这里补一次，别把旧磁贴接回来
            try { _win.RebuildIfStale(); } catch { /* 内容没变 / 已关，按原样显示 */ }
            try { _win.Show(); }
            catch { return; }
            _win.ClampToWorkArea();
            _win.Activate();
            FloatingManager.RaiseAllAbove();
        }
    }

    /// <summary>
    /// 钩子键路由（不依赖窗口焦点）：Esc 关面板；其余按键放行（搜索框要正常输入）。
    /// 判定只读 <see cref="HookMirror.Panel"/> 纯数据镜像，同步返回是否吞键；
    /// 「关面板」单独排回 UI 线程 / 转给宿主，绝不等待。
    /// </summary>
    /// <remarks>
    /// 面板在宿主里时本进程没有那扇窗（<see cref="_window"/> 为 null），所以关它只能发
    /// <c>panel.close</c>——**别在这里写 <c>_window?.RequestEscape()</c> 就完事**，
    /// 那样宿主里的面板永远收不到 Esc（面板没抢到焦点时就是这样）。
    /// </remarks>
    /// <returns>true=已处理（吞掉该键）；false=不处理（交下层）。</returns>
    public static bool HandleKey(ushort vk, bool isDown)
    {
        var s = HookMirror.Panel;
        if (!s.Open || !isDown || s.Interacting) return false;
        // 钉住 = 工具盘：Esc 既不关面板，也不该继续被全局吞掉（前台窗口自己要用）。
        // 面板自己那一份由 <see cref="SuperPanelWindow.RequestEscape"/> 挡住。
        if (s.Pinned) return false;
        if (vk != Win32.VkEscape) return false;
        Ui.Post(() =>
        {
            if (_window is { } w) w.RequestEscape();
            else PanelLauncher.Dismiss();
        });
        return true;
    }

    /// <summary>删除动作引用：从所有面板分组里移除（由 <see cref="ConfigStore.RemoveAction"/> 调用）。</summary>
    public static void RemoveActionReferences(string id) => PanelLibrary.RemoveActionReferences(id);
}
