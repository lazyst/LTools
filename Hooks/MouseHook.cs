using System.Runtime.InteropServices;
using LTools.Core;
using LTools.Core.Link;
using LTools.Core.Running;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.Floating;
using LTools.Features.Guide;
using LTools.Features.Panel;
using LTools.Features.Running;
using LTools.Native;

namespace LTools.Hooks;

/// <summary>
/// 低级鼠标钩子（WH_MOUSE_LL）。2026-11 阶段 2 起由 <see cref="HookDispatcher"/> 在专用 STA 线程
/// 安装并泵消息，回调也在那条线程上同步派发（不再与 WPF 首帧渲染 / 切页重活抢同一条消息泵）。
/// 职责：
/// - 屏幕边缘滚轮 → 系统音量调节（<see cref="Volume"/>；开关与边见设置「通用」）
/// - 面板鼠标弹出：长按右键 / 按住右键移动 / 鼠标中键（总开关与分方式见设置「面板管理 → 常规 → 弹出方式」）
/// - 面板 / 悬浮窗 / 贴图的菜单的点外关闭
/// </summary>
/// <remarks>
/// <para>
/// 回调里**只做纯数据判定 + 同步吞 / 放**：面板 / 菜单状态一律读
/// <see cref="HookMirror"/> 的不可变镜像（UI 线程发布），绝不碰 WPF 窗口 / 菜单 / Popup；
/// 所有 UI 副作用走 <see cref="Ui.Post"/> 排回主 UI 线程，且只排队、不等待。
/// 吞键决策必须在回调内同步完成，不能异步等结果。
/// </para>
/// <para>
/// 窗口置顶（<see cref="WindowPin"/>）曾在这里有一条 <c>CapsLock+右键</c> 写死手势，
/// 2026-11 删除：同一个功能在内置功能目录里是 <c>common.windowPin</c>，绑快捷键 / 放面板即可。
/// </para>
/// <para>
/// 鼠标事件按来源分类（<see cref="ClassifyMouseOrigin"/>）：只忽略自身注入（<see cref="Win32.InjectionTag"/>）
/// 与带注入位且带非零未知 <c>dwExtraInfo</c> 的外部自动化注入；触控 / 笔、无标签注入（远程控制 / UU 的
/// <c>SendInput</c> 等）与已知真实输入值按用户鼠标处理，让远程 / 平板的右键长按、点外关闭、边缘滚轮与
/// 鼠标录制都能工作。键盘钩子仍按 <see cref="Win32.LlkhfInjected"/> 忽略注入，口径不同。
/// </para>
/// </remarks>
internal static class MouseHook
{
    private static IntPtr _handle = IntPtr.Zero;
    private static Win32.LowLevelKeyboardProc? _proc; // 签名与 LowLevelMouseProc 兼容
    private static GCHandle _procHandle;

    // —— 面板鼠标弹出：右键候选（长按 / 移动）与中键配对吞 up ——
    // 钩子线程没有 WPF Dispatcher 泵，不能用 DispatcherTimer；改用 System.Threading.Timer，
    // Tick 只往钩子线程排一条命令（回调与命令在同一线程串行，状态无需加锁）。
    private static System.Threading.Timer? _superPanelTimer;
    private static long _gestureToken;              // 手势代号：停表 / 新按下都换号，迟到计时命令按号丢弃
    private static RightPopupState _rightGesture;   // 右键弹出候选 / 已触发（吞配对 up）
    private static bool _rightCloseUpPending;       // 「右键点外关闭」吞掉 down 后置位：配套 up 也必须吞
    private static bool _rightPassUpPending;        // 「右键点外关面板 / 禁止弹出放行」把 down 放行后置位：配套 up 也原样放行
                                                    // （此时面板已关闭，不置位的话 up 会落到右键手势分支：被吞掉并再注入一次右键）
    private static bool _middlePopupSuppressUp;     // 中键 down 被弹出逻辑吞掉后置位：配对 up 也必须吞

    // 「左键点面板外面」要看**一对** down + up：按在外面、松手也在外面才算点了一下外面。
    // 拖放（从资源管理器按下去、松在面板里）不能关面板，所以按下时只记，抬起时才关。
    private static bool _panelCloseOnUp;

    // 按下右键那一刻光标下的顶层窗口：右键不激活后台窗口，前台可能还停在别的程序上，
    // 面板的上下文场景必须按这个句柄解析（照 Quicker）
    private static IntPtr _superPanelContextHwnd;

    // 「关窗时还按着的鼠标键」：抬起时吞掉（见 SwallowPendingReleases）。
    // 只吞 up、绝不配对任何 down——按键是在覆盖层里按下的，下面那个窗口从没见过它。
    private static bool _swallowLUp;
    private static bool _swallowRUp;
    private static bool _swallowMUp;
    /// <summary>上膛时刻（<see cref="Environment.TickCount64"/>）：抬起一直没来就别一直留着。</summary>
    private static long _swallowArmedTick;

    /// <summary>「点击窗口选取」遮罩显示期间：鼠标弹出手势（右键 / 中键）让路，鼠标事件原样交给遮罩。</summary>
    private static bool _windowPickerActive;

    /// <summary>低级鼠标事件来源（只看 <c>MSLLHOOKSTRUCT.flags</c> 与 <c>dwExtraInfo</c>）。</summary>
    internal enum MouseEventOrigin
    {
        /// <summary>真实用户输入：物理设备、触控 / 笔、远程无标签注入与已知真实输入值。</summary>
        User,
        /// <summary>本产品注入（<see cref="Win32.InjectionTag"/>）：防递归，不进任何手势 / 录制 / 状态机。</summary>
        SelfInjected,
        /// <summary>第三方自动化 / 手势软件注入：带注入位且带非零未知 <c>dwExtraInfo</c>，默认忽略。</summary>
        ForeignAutomationInjected,
    }

    // Windows 触控 / 笔模拟鼠标事件在 dwExtraInfo 里放的签名：高 8 位 0xFF515700，低 8 位是游标号。
    private const uint TouchPenSignatureMask = 0xFFFFFF00;
    private const uint TouchPenSignature = 0xFF515700;

    // 被忽略的外部自动化注入日志去重（钩子线程独占访问；最多记 8 种组合，避免刷屏）。
    private const int ForeignInjectLogLimit = 8;
    private static readonly long[] ForeignInjectLogKeys = new long[ForeignInjectLogLimit];
    private static int _foreignInjectLogCount;

    /// <summary>
    /// 鼠标事件来源分类（纯函数，自测直接断言）：只看事件字段，不看当前窗口 / 进程。
    /// </summary>
    /// <remarks>
    /// 顺序：自身标记 → 触控 / 笔签名 → 无标签（0）与已知真实输入值 → 带注入位的非零未知 tag（外部自动化）→ 其余按用户输入。
    /// 触控 / 笔与自身标记按 32 位值取低 32 位比较，兼容 x64 下符号扩展的 <c>0xFF5157xx</c>。
    /// 已知真实输入值（100 / 1129464880 / 1447969536）与 Quicker 同一组实测来源，常见于触控 / 驱动注入。
    /// </remarks>
    internal static MouseEventOrigin ClassifyMouseOrigin(uint flags, IntPtr extraInfo)
    {
        if (extraInfo == Win32.InjectionTag) return MouseEventOrigin.SelfInjected;
        uint tag = unchecked((uint)extraInfo.ToInt64());
        if ((tag & TouchPenSignatureMask) == TouchPenSignature) return MouseEventOrigin.User;
        if (tag == 0 || tag == 100 || tag == 1129464880 || tag == 1447969536)
            return MouseEventOrigin.User;
        if ((flags & (Win32.LlmhfInjected | Win32.LlmhfLowerIlInjected)) != 0)
            return MouseEventOrigin.ForeignAutomationInjected;
        return MouseEventOrigin.User;
    }

    private static void LogForeignInjectionOnce(int message, uint flags, IntPtr extraInfo)
    {
        uint tag = unchecked((uint)extraInfo.ToInt64());
        long key = ((long)(message & 0xFFFF) << 48) | ((long)(flags & 0xFFFF) << 32) | tag;
        for (int i = 0; i < _foreignInjectLogCount; i++)
            if (ForeignInjectLogKeys[i] == key) return;
        if (_foreignInjectLogCount >= ForeignInjectLogLimit) return;
        ForeignInjectLogKeys[_foreignInjectLogCount++] = key;
        AppLog.Info("MouseHook",
            $"忽略外部自动化注入的鼠标事件：message=0x{message:X4} flags=0x{flags:X2} extra=0x{tag:X8}（首次见到该组合）");
    }

    /// <summary>安装钩子。必须在 <see cref="HookDispatcher"/> 线程上调用。</summary>
    public static void Install()
    {
        if (_handle != IntPtr.Zero) return;
        _proc = HookCallback;
        _procHandle = GCHandle.Alloc(_proc);
        var hMod = Win32.GetModuleHandle(null);
        _handle = Win32.SetWindowsHookEx(Win32.WhMouseLl, _proc!, hMod, 0);
        if (_handle == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetWindowsHookEx(WH_MOUSE_LL) 失败");
    }

    /// <summary>卸载钩子。必须在安装它的同一条 <see cref="HookDispatcher"/> 线程上调用。</summary>
    public static void Uninstall()
    {
        if (_handle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_handle);
            _handle = IntPtr.Zero;
        }
        if (_procHandle.IsAllocated) _procHandle.Free();
        _proc = null;
    }

    /// <summary>预热回调 JIT：以非动作 nCode 调用一次（JIT 在方法首次调用时编译整个方法体）。</summary>
    public static void WarmUp() => HookCallback(-1, IntPtr.Zero, IntPtr.Zero);

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == Win32.HcAction)
        {
            // 钩子回调内任何异常都不得外泄（同 KeyboardHook）：外泄中断 CallNextHookEx 链，
            // 致鼠标事件被吞/丢失、弹出候选/点外关闭状态失衡。记录后放行。
            try
            {
            var ms = Marshal.PtrToStructure<Win32.Msllhookstruct>(lParam);

            // 量化诊断必须排在来源分类之前：探针就是注入事件，靠它量「消息到回调」的排队延迟。
            // 关闭时只有一次 volatile 读；归因按 ms.Time 落在哪个相位窗口（见 PerfProbe）。
            PerfProbe.OnHook(ms.Time);

            // 「关窗那一下的抬起」：覆盖层 / 遮罩在右键 down 里就关了，配对 up 若放行会落到
            // 下面的程序上（资源管理器直接弹出右键菜单）。只吞 up，且只吞关窗那一刻还按着的键。
            // 必须排在来源分类之前：测试注入的 up 与物理 up 走同一条路，否则这条改不了肉眼可见的问题。
            if (TakePendingRelease((int)wParam))
                return (IntPtr)1;

            // 长截图期间：滚轮照常给页面（页面自己滚），只把落**在目标窗口里**的真实滚轮观察一份，
            // 交给拼接流程触发抓帧。触控 / 笔、远程无标签注入也算真实滚轮；只排除自身注入与外部自动化注入。
            // 必须排在「点击窗口选取」之前，也必须排在入口的来源过滤之前：否则触控板 / 远程桌面的滚轮观察不到。
            if (ScrollCaptureHookState.Active)
            {
                if ((int)wParam == Win32.WmMousewheel
                    && ClassifyMouseOrigin(ms.Flags, ms.ExtraInfo) == MouseEventOrigin.User)
                {
                    int delta = (short)((ms.MouseData >> 16) & 0xFFFF);
                    ScrollCaptureHookState.ObserveWheel(ms.Pt.X, ms.Pt.Y, delta);
                }

                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 来源分类：只忽略自身注入（防自身还原 / 宏回放 / 脚本动作递归）与第三方自动化注入；
            // 触控 / 笔、远程无标签注入按真实用户输入继续走手势、点外关闭、边缘滚轮与录制。
            MouseEventOrigin origin = ClassifyMouseOrigin(ms.Flags, ms.ExtraInfo);
            if (origin != MouseEventOrigin.User)
            {
                if (origin == MouseEventOrigin.ForeignAutomationInjected)
                    LogForeignInjectionOnce((int)wParam, ms.Flags, ms.ExtraInfo);
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 录屏特效：录屏期间把滚轮方向喂给录制线程（「记录鼠标滚动」要它）。
            // 只入队、不吞键、不改任何 LTools 行为，所以放在所有分支之前也不会带回副作用。
            if ((int)wParam == Win32.WmMousewheel && RecordWheelFeed.Active)
                RecordWheelFeed.Push((short)((ms.MouseData >> 16) & 0xFFFF));

            // 「点击窗口选取」遮罩期间：所有鼠标事件原样放行（不吞、不注入、不启动弹出候选）。
            if (_windowPickerActive)
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);

            // 动作运行期间：只有回退档（独占）整段让路；其余档鼠标手势照常
            // ——面板鼠标弹出（长按右键 / 移动 / 中键）/ 边缘滚轮音量都要能用（见 docs/runtime.md）。
            if (!RunHookPolicy.MouseGesturesEnabled(AppState.ActionRun, RunningActions.Count))
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);

            // 操作指南录制：同样只观察并放行，跳过边缘滚轮音量 / 超级面板等全部 LTools 鼠标功能。
            // 点录制浮条自己的按钮不算一步（录制器按矩形排除）。
            if (GuideRecorder.IsRecording)
            {
                GuideRecorder.ObserveMouse((int)wParam, ms.Pt.X, ms.Pt.Y, (int)ms.MouseData);
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 录制透明模式：只观察并放行，跳过边缘滚轮音量 / 超级面板等全部 LTools 鼠标功能
            // ——保证「录到的鼠标事件 = 目标应用实际收到的」。
            if (MacroRecorder.IsRecording)
            {
                MacroRecorder.ObserveMouse((int)wParam, ms.Pt.X, ms.Pt.Y, (int)ms.MouseData, ms.Time);
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 面板 / 悬浮 / 贴图菜单的 UI 状态：只读一次不可变镜像，后面全部是纯整数比较。
            var panel = HookMirror.Panel;
            var floating = HookMirror.Float;
            var pin = HookMirror.Pin;

            switch ((int)wParam)
            {
                case Win32.WmMousewheel:
                    int delta = (short)((ms.MouseData >> 16) & 0xFFFF);
                    if (Volume.OnWheel(ms.Pt.X, ms.Pt.Y, delta))
                        return (IntPtr)1; // 吞掉滚轮
                    break;

                case Win32.WmMousemove:
                    // 按住右键移动：只在候选、移动方式开着且长按阈值之前做一次距离比较；
                    // 移动事件始终照常放行。
                    if (_rightGesture.Candidate && _rightGesture.DragArmed
                        && _rightGesture.Move(Environment.TickCount64, ms.Pt.X, ms.Pt.Y))
                    {
                        StopSuperPanelTimer();
                        IntPtr moveContext = _superPanelContextHwnd;
                        _superPanelContextHwnd = IntPtr.Zero;
                        Ui.Post(() => PanelLauncher.Show(moveContext));
                    }
                    break;

                case Win32.WmRbuttondown:
                case Win32.WmRbuttonup:
                    // 右键弹出已触发（长按到点 / 移动过阈值）：吞掉随后的 up 阻止原生菜单。
                    if (_rightGesture.Triggered && (int)wParam == Win32.WmRbuttonup)
                    {
                        _rightGesture.Up();
                        StopSuperPanelTimer();
                        return (IntPtr)1; // 吞掉 up（不注入）
                    }
                    // ⚠️ down/up 必须同进同出：若放行 down 却吞 up，目标窗口收不到配对的 up，
                    //    鼠标捕获不释放 → 右键永久「卡住」。
                    if ((int)wParam == Win32.WmRbuttonup)
                    {
                        if (_rightCloseUpPending)
                        {
                            _rightCloseUpPending = false;
                            return (IntPtr)1; // 吞掉配套 up（成对）
                        }
                        if (_rightPassUpPending)
                        {
                            _rightPassUpPending = false;
                            break; // 配对放行：down 已经交给下层，up 也必须原样交给它
                        }
                    }
                    if ((int)wParam == Win32.WmRbuttondown)
                    {
                        _rightCloseUpPending = false;   // 兜底：上个 up 若丢失，清残留避免误吞
                        _rightPassUpPending = false;
                        CancelSuperPanelGesture();      // 兜底：清掉上一次没等到 up 的候选 / 触发 / 计时

                        // 面板自己的右键菜单也算面板的一部分：点在菜单里交给菜单，
                        // 点在菜单外（面板外）就是「点外部」——关面板（菜单随之销毁），这一下右键放行。
                        bool overSuperMenu = panel.Open && HookMirror.PanelMenuContains(ms.Pt.X, ms.Pt.Y);
                        bool overSuper = panel.Open && !panel.Pinned && !panel.Modal && !overSuperMenu
                                         && !HookMirror.PanelContains(ms.Pt.X, ms.Pt.Y);
                        // 悬浮窗的右键菜单：popup 拿不到有效捕获，只能按镜像里的坐标关。
                        bool overFloatMenu = floating.MenuOpen
                                             && !HookMirror.FloatMenuContains(ms.Pt.X, ms.Pt.Y);

                        if (overSuper)
                        {
                            CancelSuperPanelGesture();
                            // 面板在宿主里：收起它是发 `panel.dismiss`（钉住时宿主不收），
                            // 本事件不吞（右键照常交给光标下窗口）。
                            PanelLauncher.Dismiss();
                            _rightPassUpPending = true;
                            break;
                        }

                        if (overFloatMenu)
                        {
                            Ui.Post(() => FloatingManager.CloseOpenMenu());
                            _rightCloseUpPending = true;
                            return (IntPtr)1; // 吞 down，并提前退出（不进右键手势分支）
                        }

                        // 右键点在悬浮菜单里面：交给菜单自己处理，别起弹出候选
                        if (floating.MenuOpen) break;

                        // 贴图菜单（贴图在宿主里）：这一下交给菜单 / 点到的窗口自己，别起弹出候选；
                        // 关不关由宿主按「点下面那个窗口是不是菜单」判，见 CapturePinManager.CloseMenuOnClick。
                        if (pin.MenuOpen)
                        {
                            LinkWorker.ReportPinMenuClick(ms.Pt.X, ms.Pt.Y);
                            break;
                        }

                        // 面板鼠标弹出（长按右键 / 按住右键移动）：总开关开、至少开一种右键方式、面板未打开
                        // 时整组吞掉 down/up（短按抬起还原一次原生右键）。
                        // 两种右键方式都关：整组原样放行，不吞、不注入。
                        // 面板开在宿主进程里，钩子这边靠宿主推来的状态（`panel.state`）判断。
                        if (!panel.Open && PanelPopupGesture.RightGestureEnabled(AppState.IsSuperPanelEnabled,
                                AppState.SuperPanelLongPressEnabled, AppState.SuperPanelRightDragEnabled))
                        {
                            var blocked = HookMirror.Blocked;
                            IntPtr cursorTop = IntPtr.Zero;
                            if (!blocked.IsEmpty)
                            {
                                cursorTop = Win32.TopLevelWindowAtCursor();
                                if (BlockedGesture.ShouldPassMouseGesture(blocked, cursorTop, Win32.GetForegroundWindow()))
                                {
                                    _rightPassUpPending = true;
                                    break;   // down 放行；配对 up 由开头 _rightPassUpPending 分支原样放行（不注入）
                                }
                            }
                            if (cursorTop == IntPtr.Zero) cursorTop = Win32.TopLevelWindowAtCursor();
                            if (RightPopupState.Begin(AppState.IsSuperPanelEnabled,
                                    AppState.SuperPanelLongPressEnabled, AppState.SuperPanelRightDragEnabled,
                                    AppState.SuperPanelRightDragThresholdPx, AppState.SuperPanelThresholdMs,
                                    Environment.TickCount64, ms.Pt.X, ms.Pt.Y, out _rightGesture)
                                == RightDownDecision.PassThrough)
                                break;
                            _superPanelContextHwnd = cursorTop;
                            // 无论长按开关开不开都要起阈值计时：长按关着时它负责关闭右键移动时间窗，
                            // 保证阈值后移动不再触发、up 仍走还原原生右键。
                            StartSuperPanelTimer();
                            return (IntPtr)1; // 吞 down（候选：等移动过阈值 / 长按到点 / 短按抬起还原）
                        }
                        break;
                    }

                    // 右键抬起：候选未触发就按短按还原原生右键；没进候选就原样放行。
                    if ((int)wParam == Win32.WmRbuttonup)
                    {
                        RightUpDecision rightUp = _rightGesture.Up();
                        if (rightUp == RightUpDecision.Swallow)
                            return (IntPtr)1;
                        if (rightUp == RightUpDecision.RestoreNative)
                        {
                            StopSuperPanelTimer();
                            _superPanelContextHwnd = IntPtr.Zero;
                            InjectRightClick();             // 还原原生右键菜单
                            return (IntPtr)1;
                        }
                    }
                    break;

                case Win32.WmMbuttondown:
                case Win32.WmMbuttonup:
                    if ((int)wParam == Win32.WmMbuttonup)
                    {
                        if (_middlePopupSuppressUp)
                        {
                            _middlePopupSuppressUp = false;
                            return (IntPtr)1; // 吞掉与 down 配对的 up
                        }
                        break;
                    }

                    _middlePopupSuppressUp = false;      // 兜底：上个 up 若丢失，清残留避免误吞
                    bool overOwnOverlay = PanelPopupGesture.AnyRectContains(floating.WindowRects, ms.Pt.X, ms.Pt.Y)
                                          || PanelPopupGesture.AnyRectContains(pin.WindowRects, ms.Pt.X, ms.Pt.Y);
                    bool overOwnMenu = floating.MenuOpen || pin.MenuOpen
                                       || HookMirror.FloatMenuContains(ms.Pt.X, ms.Pt.Y);
                    if (!PanelPopupGesture.MiddleBaseAllowed(AppState.IsSuperPanelEnabled,
                            AppState.SuperPanelMiddleClickEnabled, panel.Open, overOwnOverlay, overOwnMenu))
                        break;
                    {
                        var blocked = HookMirror.Blocked;
                        IntPtr cursorTop = Win32.TopLevelWindowAtCursor();
                        bool blockedHit = !blocked.IsEmpty
                            && BlockedGesture.ShouldPassMouseGesture(blocked, cursorTop, Win32.GetForegroundWindow());
                        if (!PanelPopupGesture.ShouldPopupOnMiddle(AppState.IsSuperPanelEnabled,
                                AppState.SuperPanelMiddleClickEnabled, panel.Open, overOwnOverlay, overOwnMenu, blockedHit))
                            break;
                        _middlePopupSuppressUp = true;
                        Ui.Post(() => PanelLauncher.Show(cursorTop));
                        return (IntPtr)1; // 吞 down 与配对 up
                    }

                case Win32.WmLbuttondown:
                    // 贴图菜单开着：把坐标交回宿主判「点在菜单里还是外面」（贴图的窗口在那边）。
                    // 这一支不吞键——点在菜单项上要照常点下去，点在外面要照常交给光标下那个窗口。
                    if (pin.MenuOpen)
                    {
                        LinkWorker.ReportPinMenuClick(ms.Pt.X, ms.Pt.Y);
                        break;
                    }
                    // 悬浮窗右键菜单开着：点菜单外就关掉，并把这一下放行给光标下窗口。
                    // 判定 + 关闭都在 UI 线程做（这一支不吞键，用真实 WPF 状态最准）。
                    if (floating.MenuOpen)
                    {
                        int fx = ms.Pt.X, fy = ms.Pt.Y;
                        Ui.Post(() => FloatingManager.CloseMenuIfOutside(fx, fy));
                        break;
                    }
                    // 超级面板：按下**外面**先记着，抬起来才关（`down + up 都在外面` 才算「点了一下外面」）。
                    // 不能按下就关：从资源管理器拖文件进面板是「按在资源管理器、松在面板里」，
                    // 按下那一拍关掉面板，拖放就永远落不进来。
                    _panelCloseOnUp = IsOutsidePanel(panel, ms.Pt.X, ms.Pt.Y);
                    break;

                case Win32.WmLbuttonup:
                    if (!_panelCloseOnUp) break;
                    _panelCloseOnUp = false;
                    // 抬起也必须在外面才算数：拖文件进面板时松手那一下正要把文件落进来。
                    if (IsOutsidePanel(panel, ms.Pt.X, ms.Pt.Y)) PanelLauncher.Dismiss();
                    break;
            }
            }
            catch (System.Exception ex)
            {
                CrashLog.Write("MouseHook", ex);
            }
        }
        return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    // —— 面板鼠标弹出：右键长按 / 移动 ——
    // 计时器是 System.Threading.Timer（线程池线程），Tick 只排一条命令回钩子线程；
    // 回调与命令在同一条线程串行执行，所以下面这些状态无需加锁 / volatile。

    /// <summary>右键 down 启动阈值计时（右键已吞、进入弹出候选）。</summary>
    private static void StartSuperPanelTimer()
    {
        int interval = PanelPopupGesture.ClampLongPressThresholdMs(AppState.SuperPanelThresholdMs);
        // 每次候选一个新计时器 + 新代号：上一轮已经排队的计时命令回来时按号丢弃。
        long token = ++_gestureToken;
        var old = _superPanelTimer;
        var t = new System.Threading.Timer(OnSuperPanelTimerTick, token,
            System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        _superPanelTimer = t;
        old?.Dispose();
        t.Change(interval, System.Threading.Timeout.Infinite);
    }

    private static void StopSuperPanelTimer()
    {
        _gestureToken++;
        var t = _superPanelTimer;
        _superPanelTimer = null;
        t?.Dispose();
    }

    /// <summary>停表并清掉右键候选 / 触发标记与上下文。</summary>
    private static void CancelSuperPanelGesture()
    {
        _rightGesture.Clear();
        StopSuperPanelTimer();
        _superPanelContextHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// 这个屏幕点算不算「面板外面」：不在面板矩形里、也不在它开着的右键菜单里。
    /// 面板钉住（`Pinned`）时一律不算——钉住就是「点外面也别关」。
    /// </summary>
    internal static bool IsOutsidePanel(HookMirror.PanelSnapshot panel, int x, int y) =>
        panel.Open && !panel.Pinned && !panel.Modal
        && !HookMirror.PanelContains(x, y)
        && !HookMirror.PanelMenuContains(x, y);

    /// <summary>
    /// 窗口 / 遮罩关掉时调用：**此刻物理上还按着**的鼠标键，抬起时吞掉。
    /// </summary>
    /// <remarks>
    /// 覆盖层、点选遮罩、屏幕选字的退出都是「右键按下就走」，窗口一关，配对的那一下抬起就落到
    /// 光标下面的程序上——资源管理器会直接弹右键菜单，编辑器会把光标挪过去。这里只吞 up，
    /// 不配对任何 down：按键是在遮罩里按下的，下面那个窗口从没见过它，不会因此卡住鼠标。
    /// 状态在**当前线程**立刻采样（<see cref="Win32.GetAsyncKeyState"/>，窗口刚关、键还按着），
    /// 再把结果排到钩子线程；反过来让钩子线程稍后再采样，用户手快就会读成「已经松开」而漏吞。
    /// </remarks>
    public static void SwallowPendingReleases()
    {
        SwallowReleases(IsDown(Win32.VkLbutton), IsDown(Win32.VkRbutton), IsDown(Win32.VkMbutton));
    }

    /// <summary>
    /// 直接指定哪几个键「抬起要吞掉」（状态在别处已经采样过）。
    /// </summary>
    /// <remarks>
    /// 遮罩在宿主、钩子在这里：宿主关窗那一刻采样，经链路送过来。别在这里重新采样——跨进程要几毫秒，
    /// 手快的时候键已经抬起了（同 <see cref="KeyboardHook.ArmRelease"/>）。
    /// </remarks>
    public static void SwallowReleases(bool left, bool right, bool middle)
    {
        if (!left && !right && !middle) return;

        HookDispatcher.Post(() =>
        {
            _swallowLUp |= left;
            _swallowRUp |= right;
            _swallowMUp |= middle;
            if (left || right || middle) _swallowArmedTick = Environment.TickCount64;
        });
    }

    /// <summary>上膛后多久还没等到抬起就作废（正常是几十到几百毫秒）。</summary>
    /// <remarks>
    /// 抬起要是永远没来（键在别的桌面 / 别处被吞、或者窗口关得不是时候），这几个标志会一直留着，
    /// 然后**吃掉后面某一次无关的点击**——那一下 up 被吞，目标窗口就以为键还按着，
    /// 表现成「点了没反应，得再点一次」。宁可不吞，也不能吞错。
    /// </remarks>
    private const long SwallowTimeoutMs = 1500;

    private static bool IsDown(int vk) => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>这次事件是不是「关窗那一下的抬起」；是就吞掉（只生效一次）。</summary>
    private static bool TakePendingRelease(int message)
    {
        // 上膛后迟迟没等到抬起：作废，别让它吃掉后面某一次无关的点击（见 SwallowTimeoutMs）。
        if ((_swallowLUp || _swallowRUp || _swallowMUp)
            && Environment.TickCount64 - _swallowArmedTick > SwallowTimeoutMs)
        {
            _swallowLUp = false;
            _swallowRUp = false;
            _swallowMUp = false;
            AppLog.Warn("MouseHook", "关窗那一下的抬起一直没来，丢弃上膛状态（避免吞错下一次点击）");
        }

        switch (message)
        {
            // 先看到 down = 上一次的 up 丢了（窗口被别的路径关掉等），清残留，别误吞下一次抬起
            case Win32.WmLbuttondown: _swallowLUp = false; return false;
            case Win32.WmRbuttondown: _swallowRUp = false; return false;
            case Win32.WmMbuttondown: _swallowMUp = false; _middlePopupSuppressUp = false; return false;

            case Win32.WmLbuttonup:
                if (!_swallowLUp) return false;
                _swallowLUp = false;
                AppLog.Info("MouseHook", "吞掉关窗那一下的左键抬起");
                return true;

            case Win32.WmRbuttonup:
                if (!_swallowRUp) return false;
                _swallowRUp = false;
                AppLog.Info("MouseHook", "吞掉关窗那一下的右键抬起");
                return true;

            case Win32.WmMbuttonup:
                if (!_swallowMUp) return false;
                _swallowMUp = false;
                AppLog.Info("MouseHook", "吞掉关窗那一下的中键抬起");
                return true;

            default:
                return false;
        }
    }

    /// <summary>清除面板鼠标弹出手势的待处理状态（进入让路 / 宏录制透明模式前调用，避免残留标志误吞后续 up）。</summary>
    /// <remarks>外部（UI 线程）调用：排到钩子线程执行，保证与回调串行。</remarks>
    public static void CancelPendingGesture() => HookDispatcher.Post(CancelPendingGestureCore);

    private static void CancelPendingGestureCore()
    {
        _rightGesture.Clear();
        StopSuperPanelTimer();
        _rightCloseUpPending = false;
        _rightPassUpPending = false;
        _middlePopupSuppressUp = false;
        _superPanelContextHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// 「点击窗口选取」遮罩显示 / 关闭时切换让路状态（见 <c>Views/WindowPickOverlay</c>）。
    /// 进入时顺手清掉可能残留的长按 / 待吞 up 标志，避免上一轮的 pending 误吞点选器的第一次右键。
    /// </summary>
    /// <remarks>外部（UI 线程）调用：排到钩子线程执行。</remarks>
    public static void SetWindowPickerActive(bool active)
        => HookDispatcher.Post(() => SetWindowPickerActiveCore(active));

    private static void SetWindowPickerActiveCore(bool active)
    {
        if (active)
        {
            _windowPickerActive = true;
            CancelPendingGestureCore();
        }
        else
        {
            // 让路期间整段右键状态机都没跑：退出时要把「让路之前」残留的半截手势一起清掉，
            // 否则下一次真实点击会吃到上一轮的 `Triggered` / `_rightPassUpPending` / `_middlePopupSuppressUp` 之类，
            // 表现成「退出点选器后第一下右键不对」。
            _windowPickerActive = false;
            CancelPendingGestureCore();
            _panelCloseOnUp = false;
        }
    }

    /// <summary>
    /// 阈值计时到点：排回钩子线程处理，和鼠标移动 / 抬起串行。
    /// 代号对不上（短按已收尾 / 新按下 / 刚被清理）直接丢弃，迟到的计时不会再弹面板。
    /// </summary>
    private static void OnSuperPanelTimerTick(object? state)
    {
        if (state is not long token) return;
        HookDispatcher.Post(() =>
        {
            if (token != _gestureToken) return;
            // 让路期间（点选遮罩 / 独占动作 / 操作指南录制 / 键鼠透明录制）到点的计时也不得弹面板。
            if (_windowPickerActive
                || !RunHookPolicy.MouseGesturesEnabled(AppState.ActionRun, RunningActions.Count)
                || GuideRecorder.IsRecording
                || MacroRecorder.IsRecording)
            {
                CancelSuperPanelGesture();
                return;
            }

            long now = Environment.TickCount64;
            if (_rightGesture.Candidate && !_rightGesture.Triggered && !_rightGesture.ThresholdReached
                && now < _rightGesture.DeadlineTick)
            {
                // 计时器提前到点：补足剩余时间，不换代号。
                _superPanelTimer?.Change(_rightGesture.DeadlineTick - now, System.Threading.Timeout.Infinite);
                return;
            }

            // 长按开着 -> 到点提交一次弹出；长按关着 -> 只关闭右键移动时间窗（候选留给 up 还原原生右键）。
            bool trigger = _rightGesture.ThresholdElapsed(now);
            StopSuperPanelTimer();
            if (!trigger) return;
            IntPtr context = _superPanelContextHwnd;
            _superPanelContextHwnd = IntPtr.Zero;
            Ui.Post(() => PanelLauncher.Show(context));
        });
    }

    /// <summary>注入一次右键 down+up（mouse_event），还原被吞掉的短按原生右键菜单。
    /// **必须在后台线程执行**——在 WH_MOUSE_LL 钩子回调内同步注入鼠标事件时，注入事件需经同一
    /// 钩子线程处理，而该线程正阻塞在回调里 → 互相等待，致系统鼠标卡死。注入事件带
    /// 注入事件带 <see cref="Win32.InjectionTag"/>（连同 <see cref="Win32.LlmhfInjected"/>），
    /// 被本钩子的来源分类当自身注入忽略，不会递归。</summary>
    private static void InjectRightClick()
    {
        var t = new Thread(() =>
        {
            try
            {
                Win32.mouse_event(Win32.MouseeventfRightdown, 0, 0, 0, Win32.InjectionTag);
                Win32.mouse_event(Win32.MouseeventfRightup, 0, 0, 0, Win32.InjectionTag);
            }
            catch { /* 静默降级 */ }
        }) { IsBackground = true };
        t.Start();
    }
}
