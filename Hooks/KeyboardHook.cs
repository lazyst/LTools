using System.Runtime.InteropServices;
using LTools.Core;
using LTools.Core.Running;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.CapturePro;
using LTools.Features.Guide;
using LTools.Features.Running;
using LTools.Native;

namespace LTools.Hooks;

/// <summary>
/// 低级键盘钩子（WH_KEYBOARD_LL）。2026-11 阶段 2 起由 <see cref="HookDispatcher"/> 在专用 STA 线程
/// 安装并泵消息；回调里只做纯数据判定与同步吞 / 放，WPF 副作用经 <see cref="Ui.Post"/> 排回主 UI 线程。
/// </summary>
/// <remarks>
/// 回调返回非零值即吞掉该按键（阻止传递）。设计要点（与原 AHK 一致）：
/// - 忽略 <see cref="Win32.LlkhfInjected"/> 事件（防止自己 SendInput 的键触发递归）；
/// - CapsLock keydown/keyup 进入 <see cref="Core.CapsLockStateMachine"/>；
/// - 其他键在 CapsLock 按住期间分发到各功能模块（vim/剪贴板/符号跳转等）。
/// </remarks>
internal static class KeyboardHook
{
    private static IntPtr _handle = IntPtr.Zero;
    private static Win32.LowLevelKeyboardProc? _proc;
    // 防止委托被 GC 回收（SetWindowsHookEx 只存弱引用）
    private static GCHandle _procHandle;

    // 「关窗时还按着的键」：抬起时吞掉（见 SwallowPendingReleases）。0 = 没有。
    private static int _releaseVk;

    // 热键录入期间把 CapsLock 放行过：系统已经按物理按键切了大写灯，录入一结束要收回来。
    // 只有钩子线程读写，不用加锁。
    private static bool _capsPassedToCapture;

    /// <summary>
    /// 窗口 / 遮罩关掉时调用：这些键里**此刻物理上还按着**的那一个，抬起时吞掉。
    /// </summary>
    /// <remarks>
    /// Esc / Enter 在覆盖层里按下就把窗口关了，配对的那一下抬起会落到下面的程序上（对话框里
    /// 等于凭空按了一下回车）。只吞 up、不配对 down：下面那个窗口从没见过这次按下，不会卡键。
    /// 状态在当前线程立刻采样（窗口刚关、键还按着），再排到钩子线程；让钩子线程稍后再采样
    /// 会在用户手快时读成「已经松开」。
    /// </remarks>
    public static void SwallowPendingReleases(params int[] vks)
    {
        int pending = 0;
        foreach (int vk in vks)
        {
            if ((Win32.GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                pending = vk;
                break;
            }
        }
        ArmRelease(pending);
    }

    /// <summary>
    /// 直接指定「抬起要吞掉」的那个键（状态在别处已经采样过）。
    /// </summary>
    /// <remarks>
    /// 窗口在宿主、钩子在这里（<c>docs/architecture.md</c>）：宿主关窗那一刻用
    /// <see cref="Win32.GetAsyncKeyState"/> 采样，再经链路把键号送过来，由这里只做「上膛」。
    /// 别让它再采样一次——跨进程要几毫秒，手快的时候键已经抬起了。
    /// </remarks>
    public static void ArmRelease(int vk)
    {
        if (vk == 0) return;
        HookDispatcher.Post(() => _releaseVk = vk);
    }

    /// <summary>安装钩子。必须在 <see cref="HookDispatcher"/> 线程上调用。</summary>
    public static void Install()
    {
        if (_handle != IntPtr.Zero) return;
        _proc = HookCallback;
        _procHandle = GCHandle.Alloc(_proc);
        // 钩子重装 / 启动前按着的 CapsLock 收不到 down：从干净的物理态开始，
        // 由 MacroSettings.IsCapsLockHeld 的 GetAsyncKeyState 兜底。
        AppState.CapsLockPhysicallyDown = false;
        var hMod = Win32.GetModuleHandle(null);
        _handle = Win32.SetWindowsHookEx(Win32.WhKeyboardLl, _proc!, hMod, 0);
        if (_handle == IntPtr.Zero)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetWindowsHookEx(WH_KEYBOARD_LL) 失败");
        }
    }

    /// <summary>卸载钩子。</summary>
    public static void Uninstall()
    {
        AppState.CapsLockPhysicallyDown = false;
        if (_handle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_handle);
            _handle = IntPtr.Zero;
        }
        if (_procHandle.IsAllocated) _procHandle.Free();
        _proc = null;
    }

    /// <summary>预热回调 JIT：以非动作 nCode 调用一次（JIT 在方法首次调用时编译整个方法体），
    /// 把「首个真实键盘事件触发回调 JIT」的一次性停顿提前到无钩子阶段。
    /// nCode&lt;0 时回调直接放行，无副作用（CallNextHookEx 的 hhk 参数被系统忽略）。</summary>
    public static void WarmUp() => HookCallback(-1, IntPtr.Zero, IntPtr.Zero);

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == Win32.HcAction)
        {
            // 钩子回调内任何异常都不得外泄：外泄会中断 CallNextHookEx 链、致按键被吞/丢失，
            // 且可能让已吞键状态失衡（keydown 已标记吞、keyup 回调却因异常未执行）。记录后放行。
            try
            {
            var kb = Marshal.PtrToStructure<Win32.Kbdllhookstruct>(lParam);
            ushort vk = (ushort)kb.Vk;
            var msg = (int)wParam;
            bool isDown = msg == Win32.WmKeydown || msg == Win32.WmSyskeydown;
            bool isUp = msg == Win32.WmKeyup || msg == Win32.WmSyskeyup;

            // 「关窗那一下的抬起」：覆盖层 / 遮罩在 keydown 里就关了，配对 up 若放行会落到
            // 下面的程序上。只吞关窗那一刻按着的那一个键，只生效一次。
            // 放在注入过滤之前：测试注入的 up 与物理 up 走同一条路，否则这条改不了肉眼可见的问题。
            if (isUp && vk == _releaseVk)
            {
                _releaseVk = 0;
                return (IntPtr)1;
            }

            // 忽略注入事件（防递归）
            if ((kb.Flags & Win32.LlkhfInjected) != 0)
            {
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // CapsLock 的物理按下态：录制 / 独占运行会把 CapsLock 吞掉、状态机不更新，
            // 但停止热键的 capslock+ 前缀仍要认得出。只认物理事件（注入的在上面已过滤）。
            if (vk == Win32.VkCapital && (isDown || isUp))
                AppState.CapsLockPhysicallyDown = isDown;

            // 长截图期间：Esc / Enter / 空格归拼接流程（吞掉，别让页面自己响应），其余按键照常。
            if (ScrollCaptureHookState.HandleKey(vk, isDown, isUp)) return (IntPtr)1;

            // 按键抬起先清「已触发」锁存，必须排在下面所有分支之前：自动化运行 / 录入 / 录制
            // 这些分支会提前 return，keyup 就再也走不到热键分支，单键快捷键会「隔一次才触发」。
            if (isUp) HotkeyRegistry.KeyUp(vk);

            // 自动化 / 宏回放期间按配置的停止热键停止（热键注册失败时的兜底；成对吞掉 keydown / keyup）。
            // 放在录入拦截之前：即使正在录入热键，也保留这个安全出口。
            // 动作与宏共用一份吞键状态（StopKeyRouter），并发时不会再出现「一边吞了 down、另一边漏 up」。
            if (StopKeyRouter.HandleKey(vk, isDown, isUp)) return (IntPtr)1;

            // 「等待按键」（input.waitKey）：命中的键连同它的自动重复 / 抬起一起吞掉，
            // 其余按键照常放行（用户仍可在别的窗口打字）。放在 CapsLock 之前，让「等 CapsLock」也能命中。
            if (KeyWaiter.HandleKey(vk, isDown, isUp)) return (IntPtr)1;

            // 动作运行期间：除回退档「独占」外，LTools 照常可用（面板 / 热键 / 内置功能）。
            // 独占档与放开并发之前一模一样：整段让路，CapsLock 本体吞掉（别切灯），其余物理按键放行。
            ActionRunConfig run = AppState.ActionRun;
            int running = RunningActions.Count;
            if (running > 0 && !RunHookPolicy.HandlesHotkey(run, running))
            {
                if (isUp && AppState.SwallowedVks.Remove((int)vk)) return (IntPtr)1;
                if (vk == Win32.VkCapital)
                {
                    if (isDown) MarkSwallowed(vk);
                    return (IntPtr)1;
                }
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 热键录入期间：按键交给焦点对话框自己处理，LTools 的全局热键 / CapsLock 状态机让路，
            // 避免「录入 CapsLock+F2 时反而启动了宏录制」。
            // **CapsLock 也要放行**：录入框要把 CapsLock 当「capslock+」前缀记下来
            //（HotkeyEditDialog 一直是这么设计的）；以前在这里一律吞掉，结果「录不到 CapsLock」。
            // 放行会让系统按物理按键切一次灯，录入结束后由 ResyncLight 按当前设置收回来。
            if (HotkeyCapture.IsCapturing)
            {
                if (vk == Win32.VkCapital) _capsPassedToCapture = true;
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 录入已经把 CapsLock 放行过，现在结束了：系统灯 / 状态可能跟设置不一致，收一次。
            // 等下一个键事件即可（通常是配对的那下抬起）；最坏由 1 秒看门狗兜底。
            if (_capsPassedToCapture)
            {
                _capsPassedToCapture = false;
                CapsLockStateMachine.ResyncLight();
            }

            // 操作指南录制：与宏录制互斥。录制期间所有键只观察、原样放行（CapsLock 也放行——
            // 用户在操作别的程序），只有 Ctrl+Shift+F2 是停止键。必须排在宏录制热键**之前**，
            // 否则录指南时按 CapsLock+F2 会顺手开始录一个宏。
            if (GuideRecorder.HandleHotkey(vk, isDown, isUp))
                return (IntPtr)1;

            if (GuideRecorder.IsRecording)
            {
                GuideRecorder.ObserveKey(vk, isDown);
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 宏录制热键（注入事件已在上方过滤，不会自触发）。
            if (MacroRecorder.HandleHotkey(vk, isDown, isUp, kb.Time))
                return (IntPtr)1;

            // 录制时的键盘处理：
            // - 默认透明：CapsLock 不录入、不生效，其余键只观察后原样放行，跳过全部 LTools 键盘功能。
            // - 保留快捷键（设置里打开）：CapsLock 与已绑定热键照常工作，被 LTools 吃掉的键不录进宏；
            //   其余键仍然只观察放行。鼠标手势始终透明。
            // CapsLock 在透明模式下单独处理：录制中吞掉；若录制在按住时结束，随后的 keyup 也补吞，
            // 避免「down 被吞、up 放行」造成系统按键状态失衡。
            bool keepHotkeys = MacroRecorder.IsRecording
                               && MacroSettings.KeepHotkeysWhileRecording
                               && !InputGuard.Suspended;

            if (!keepHotkeys && vk == Win32.VkCapital && MacroRecorder.ShouldHandleCapsLock)
            {
                bool capsSwallow = MacroRecorder.HandleCapsLock(isDown);
                if (capsSwallow)
                {
                    if (isDown) MarkSwallowed(vk);
                    else AppState.SwallowedVks.Remove(vk);
                    return (IntPtr)1;
                }
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            if (MacroRecorder.IsRecording && !keepHotkeys)
            {
                MacroRecorder.ObserveKey(vk, isDown, kb.Time, kb.Flags);
                return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            if (keepHotkeys)
            {
                if (vk == Win32.VkCapital)
                {
                    // 不录 CapsLock；继续走下面的状态机，让它当修饰键（录制中不补 Esc）。
                }
                else if (isDown)
                {
                    if (HotkeyRegistry.Suspended)
                    {
                        AppState.OtherKeyPressed = true;
                    }
                    else
                    {
                        string? hotkeyAction = HotkeyRegistry.TryFire(vk);
                        if (hotkeyAction != null && BindingRef.Exists(hotkeyAction))
                        {
                            AppState.OtherKeyPressed = true;
                            MarkSwallowed(vk);
                            ActionExecutor.RunRef(hotkeyAction, 0, 0, RunSource.Hotkey);
                            return (IntPtr)1;
                        }

                        // 按住 CapsLock 的未绑定组合也按常态吞掉，不退化成单键，也不进录制。
                        if (CapsLockStateMachine.ShouldSwallowWhileHeld(vk, isDown: true))
                        {
                            AppState.OtherKeyPressed = true;
                            MarkSwallowed(vk);
                            return (IntPtr)1;
                        }
                    }

                    MacroRecorder.ObserveKey(vk, true, kb.Time, kb.Flags);
                    return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
                }
                else if (isUp)
                {
                    // 被 LTools 吃掉的键：配对 keyup 也吞掉，不录进宏。
                    if (AppState.SwallowedVks.Remove((int)vk)) return (IntPtr)1;
                    MacroRecorder.ObserveKey(vk, false, kb.Time, kb.Flags);
                    return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
                }
            }

            // 录屏面板快捷键（照上游 screenrecordingshortcutcontroller.cpp）：面板刻意不抢焦点
            // （WS_EX_NOACTIVATE），拿不到窗口键盘事件，所以由全局钩子投递；只在指针停在录屏条
            // （含它旁边的弹层）/ 空闲期区域框上时接管，命中就排回 UI 线程点对应的按钮。
            if (RecordShortcutRoute.Handle(vk, isDown, isUp)) return (IntPtr)1;

            // 贴图窗口快捷键（照上游 pin_to_screen_shortcuts/*）：贴图同样是 WS_EX_NOACTIVATE，
            // 作用范围 = 指针停在那张贴图上，命中就排回 UI 线程（复制 / 置顶 / 缩放 / 挪动…）。
            if (PinShortcutRoute.Handle(vk, isDown, isUp)) return (IntPtr)1;

            // 全屏画布开着时：全局快捷键整体挂起（工具字母键 / IME 打字要能落进画布），
            // 唯一例外是「打开 / 切换全屏画布」这一条——再按一次 = 切点击穿透。
            // 画布在宿主里，挂起状态与「例外哪一条」都由它推过来（InputGuard），
            // 所以这里**别看画布窗口在不在**（提权进程里根本没有那个窗口）。
            // 放在 Suspended 分支之前：命中即吞掉并投递，没命中就照常往下走（放行给画布窗口）。
            if (isDown && InputGuard.Suspended && InputGuard.OnlyRef is { } only &&
                HotkeyRegistry.TryFireOnly(vk, only))
            {
                MarkSwallowed(vk);
                GlobalCanvasSession.ToggleClickThrough();
                return (IntPtr)1;
            }

            // 全局快捷键（含 CapsLock 前缀）：命中就吞键并在后台线程跑动作。
            // 放在状态机之前：CapsLock+字母 不再走旧的 vim 分发，统一由「快捷键」配置决定。
            if (isDown)
            {
                if (HotkeyRegistry.Suspended)
                {
                    // 正在录入快捷键：按键全部交给录入框，只把 CapsLock 的「有其它键」标上，
                    // 免得 CapsLock 快速点一下就在录入框里发出一个 Esc。
                    if (vk != Win32.VkCapital) AppState.OtherKeyPressed = true;
                }
                else
                {
                    string? hotkeyAction = HotkeyRegistry.TryFire(vk);
                    if (hotkeyAction != null && BindingRef.Exists(hotkeyAction))
                    {
                        AppState.OtherKeyPressed = true;
                        MarkSwallowed(vk);
                        ActionExecutor.RunRef(hotkeyAction, 0, 0, RunSource.Hotkey);
                        return (IntPtr)1;
                    }
                }
            }

            // CapsLock 按住期间按了别的键 → 这次不算「轻按」，keyup 不发 Esc。
            // （没按住 CapsLock 的未绑定键照常传给前台，只是不再算单击。）
            if (isDown && vk != Win32.VkCapital && AppState.CapsLockIsDown)
                AppState.OtherKeyPressed = true;

            // CapsLock 当修饰键：按住时按下的其它键一律吞掉。绑定过的已经在上面 TryFire 命中时吞了；
            // 没绑定的也要吞，否则会退化成单独那个键（CapsLock+C 变成输入 c）。
            // 快捷键挂起时（录入 / 覆盖层让路）不吞，让焦点窗口正常收键。
            if (!HotkeyRegistry.Suspended && CapsLockStateMachine.ShouldSwallowWhileHeld(vk, isDown))
            {
                MarkSwallowed(vk);
                return (IntPtr)1;
            }

            // 分发到状态机（CapsLock 单击 Esc / Ctrl+CapsLock 切灯）。
            // 动作运行中轻按不补 Esc（那一下会打进目标程序），见 docs/runtime.md；
            // 录制中也不补（保留快捷键模式下 CapsLock 只是修饰键，别往目标程序打一个 Esc）。
            if (CapsLockStateMachine.TryHandle(vk, isDown, isUp,
                    !MacroRecorder.IsRecording && RunHookPolicy.CapsLockTapSendsEsc(running),
                    out bool swallow))
            {
                return swallow ? (IntPtr)1 : Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
            }

            // 动作面板打开期间：只拦 Esc（钩子路由，不依赖窗口焦点），其余按键全部放行，
            // 让搜索框正常输入 / 使用 IME；右键菜单或对话框打开时 Interacting 为 true，
            // 连 Esc 也交回 WPF / 对话框处理。这里读的是 UI 线程发布的纯数据镜像，不碰 WPF 窗口。
            if (isDown && HookMirror.Panel.Open && !HookMirror.Panel.Interacting)
            {
                if (SuperPanel.HandleKey(vk, isDown))
                {
                    AppState.OtherKeyPressed = true;
                    MarkSwallowed(vk);
                    return (IntPtr)1;
                }
            }

            // 已吞键的 keyup：一并吞掉，保持事件平衡（防止被吞的 keydown 配对走漏）
            if (isUp && AppState.SwallowedVks.Contains((int)vk))
            {
                AppState.SwallowedVks.Remove((int)vk);
                return (IntPtr)1;
            }
        }
        catch (System.Exception ex)
        {
            CrashLog.Write("KeyboardHook", ex);
        }
        }
        return Win32.CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    /// <summary>记录已吞键，使其 keyup 也被吞（保持事件平衡）。</summary>
    private static void MarkSwallowed(ushort vk)
    {
        int key = vk;
        if (!AppState.SwallowedVks.Contains(key))
            AppState.SwallowedVks.Add(key);
    }
}
