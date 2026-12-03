using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LTools.Core;
using LTools.Features.Guide;
using LTools.Native;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 全局键鼠录制器。录制期间 LTools 进入「透明模式」：钩子只观察、放行，
/// 跳过 CapsLock 修饰键 / 超级面板 / 边缘滚轮音量等所有自有行为，
/// 保证「录到的输入 = 目标应用实际收到的输入」。
/// </summary>
/// <remarks>
/// 线程模型（2026-11 阶段 2）：钩子回调跑在专用 <c>HookDispatcher</c> 线程，它调用
/// <see cref="IsRecording"/> / <see cref="HandleHotkey"/> / <see cref="ObserveKey"/> /
/// <see cref="ObserveMouse"/>；开始 / 停止仍可能由托盘、设置页、面板从主 UI 线程发起。
/// 所以录制状态与事件列表统一由 <see cref="Gate"/> 保护，所有 WPF 副作用、系统热键注册、
/// 生命周期事件一律经 <see cref="Ui.Post"/> 排回主 UI 线程（只排队、不等待）。
/// 录制热键是**全局**的：按一次开始录一个新宏，再按一次停止（见 <see cref="HandleHotkey"/>）。
/// </remarks>
internal static class MacroRecorder
{
    private static readonly List<MacroEvent> _events = new(8192);
    private static readonly Dictionary<ushort, uint> _downKeys = new();   // vk → 扩展键标志
    private static readonly HashSet<int> _downButtons = new();
    private static readonly Stopwatch _clock = new();
    /// <summary>钩子线程写事件、UI 线程起停并做快照：二者串行化，避免「停止时还在追加」。</summary>
    private static readonly object Gate = new();

    private static uint _startRaw;
    private static volatile int _lastEventMs;
    private static int _lastMoveMs = -1000;
    private static int _lastX;
    private static int _lastY;
    private static bool _haveMove;
    private static volatile bool _recording;
    // 钩子线程独占读（HandleCapsLock / ShouldHandleCapsLock），StartCore 在 Gate 内重置：volatile 保证跨线程可见。
    private static volatile bool _capsSwallowedDown;   // 录制中吞掉的 CapsLock 仍处于按下状态
    private static bool _stopScheduled;               // 达事件上限后只排一次 Stop（Gate 内读写）

    // 这次录制给谁：新建一个键鼠回放动作，还是填进编辑器里那一步（见 MacroRecordTarget）。
    // 编辑器用 ticket 认领结果：录制是进程内唯一的，窗口却可能不止一个。
    private static MacroRecordTarget _target = MacroRecordTarget.Action;
    private static string? _ticket;

    // —— 录制状态事件（供设置页 / 指示器同步）——
    // 由 Raise / RaiseRecorded 统一 Ui.Post 到主 UI 线程触发。
    public static event Action? RecordingStarted;
    public static event Action? RecordingStopped;

    /// <summary>
    /// 录制完成（UI 线程触发）：带整段数据。订阅方按 <see cref="MacroRecordResult.Target"/> 分工——
    /// 新建动作（<see cref="MacroRecordTarget.Action"/>）或填进编辑器那一步（<c>Step</c>）。
    /// </summary>
    public static event Action<MacroRecordResult>? Recorded;

    // 录制开始时的虚拟桌面矩形：回放换分辨率 / 换显示器布局时按比例缩放鼠标坐标。
    private static int _deskLeft, _deskTop, _deskWidth, _deskHeight;

    // 热键按下锁存：避免键盘自动重复反复触发；keyup 时即使修饰键已先松开也要吞掉。
    private static bool _recordHotkeyDown;

    public static bool IsRecording => _recording;

    /// <summary>键盘钩子是否需要接管 CapsLock：录制中，或录制的 CapsLock 仍按住（补吞 keyup）。</summary>
    public static bool ShouldHandleCapsLock => _recording || _capsSwallowedDown;

    /// <summary>录制期间吞掉 CapsLock；返回 false 表示该事件应原样放行。</summary>
    public static bool HandleCapsLock(bool isDown)
    {
        if (isDown)
        {
            _capsSwallowedDown = true;
            return true;
        }
        if (_capsSwallowedDown)
        {
            _capsSwallowedDown = false;
            return true;
        }
        return false;   // 录制开始前就按下的 CapsLock：它的 keyup 原样放行
    }

    /// <summary>当前录制的事件数（供指示器显示）。</summary>
    public static int EventCount { get { lock (Gate) return _events.Count; } }

    /// <summary>录制已进行的毫秒数（供指示器显示）。</summary>
    public static int ElapsedMs => _recording ? (int)_clock.ElapsedMilliseconds : _lastEventMs;

    /// <summary>切换录制（托盘入口）。</summary>
    public static void Toggle() => Toggle(0);

    /// <summary>切换录制；<paramref name="rawTime"/> 为钩子事件时间（0 = 取当前系统 tick）。</summary>
    public static void Toggle(uint rawTime)
    {
        if (_recording) Stop();
        else Start(rawTime);
    }

    /// <summary>开始录制。按用户要求：不弹任何提示、不倒计时，立即开始。</summary>
    public static void Start() => Start(0);

    /// <summary>开始录制；<paramref name="rawTime"/> 为热键事件的钩子时间（保留触发前的等待时长）。</summary>
    public static void Start(uint rawTime) => StartCore(rawTime, MacroRecordTarget.Action, null);

    /// <summary>
    /// 开始录制，结果交给编辑器里那一步（「录制 / 重新录制」）：<paramref name="ticket"/> 原样带回，
    /// 让发起的那一个编辑器认领数据；不新建动作。
    /// </summary>
    public static void StartForStep(string? ticket) => StartCore(0, MacroRecordTarget.Step, ticket);

    private static void StartCore(uint rawTime, MacroRecordTarget target, string? ticket)
    {
        if (_recording) return;

        // 拒绝原因要说清楚：热键 / 按钮都没反应时用户只能猜。
        // TrayService / ToastService 都是「任意线程可调、内部自派发」，钩子线程也能直接调。
        if (!MacroSettings.Enabled)
        {
            TrayService.Notify("键鼠回放已停用，无法录制（在设置 → 键鼠回放里打开）");
            return;
        }
        if (MacroPlayer.IsPlaying)
        {
            TrayService.Notify("键鼠回放正在运行，无法开始录制");
            return;
        }
        if (AutomationRunner.IsRunning)
        {
            TrayService.Notify("有动作正在运行，无法开始录制");
            return;
        }
        if (GuideRecorder.IsRecording)
        {
            TrayService.Notify("正在录制操作指南，无法开始录制键鼠回放");
            return;
        }

        lock (Gate)
        {
            // 与 UI 线程 / 钩子线程同时发起开始：只让一次生效。
            if (_recording) return;
            _events.Clear();
            _downKeys.Clear();
            _downButtons.Clear();
            _capsSwallowedDown = false;
            _target = target;
            _ticket = ticket;
            // 以热键事件的系统 tick 作为零点：录制开始后到第一个输入的停顿也会被回放。
            _startRaw = rawTime != 0 ? rawTime : unchecked((uint)Environment.TickCount);
            _lastEventMs = 0;
            _lastMoveMs = -1000;
            _lastX = _lastY = 0;
            _haveMove = false;
            _stopScheduled = false;
            _clock.Restart();
            _deskLeft = Win32.GetSystemMetrics(Win32.SmXVirtualscreen);
            _deskTop = Win32.GetSystemMetrics(Win32.SmYVirtualscreen);
            _deskWidth = Win32.GetSystemMetrics(Win32.SmCxVirtualscreen);
            _deskHeight = Win32.GetSystemMetrics(Win32.SmCyVirtualscreen);
            _recording = true;
        }

        // 兜底停止通道：系统级热键要碰 HwndSource，必须回 UI 线程注册。
        Ui.Post(MacroHotkey.Register);
        Trace($"start target={target}");
        AppLog.Info("Macro", target == MacroRecordTarget.Step
            ? "开始录制（填进编辑器那一步）"
            : "开始录制（新建键鼠回放动作）");

        // 创建窗口可能触发 WPF 首帧初始化，放到消息泵之后，避免占用钩子回调。
        // 同时清掉可能残留的右键长按手势状态：录制期间钩子透明，这些待处理状态
        // 若不清掉会在录制结束后误作用（例如吞掉下一次右键 up）。
        // 屏幕上的窗口（面板 / 设置 / 编辑器）由各自的 MacroRecording 订阅自己让开——
        // 它们在宿主进程里，这里够不着。
        Ui.Post(() =>
        {
            Hooks.MouseHook.CancelPendingGesture();
            RecordingIndicatorWindow.ShowIndicator();
        });

        Raise(RecordingStarted);
    }

    /// <summary>停止录制：补齐未释放的键/鼠标键，快照后交给订阅方（不弹命名框、不落文件）。</summary>
    /// <param name="force">跳过开录防抖（会话结束等必须收尾的场景）。</param>
    /// <remarks>
    /// 阶段 2：可能被 UI 线程（托盘 / 设置页）或钩子线程（录制热键 / 事件上限）同时调用。
    /// <see cref="Gate"/> 内只做「翻状态 + 补齐 + 拷快照」，与钩子线程的 ObserveKey/ObserveMouse
    /// 严格串行；日志、UI 副作用、生命周期事件全部移到锁外，且 WPF 副作用走
    /// <see cref="Ui.Post"/> 只排队不等待，绝不占用钩子回调。
    /// </remarks>
    public static void Stop(bool force = false)
    {
        if (!_recording) return;

        MacroData? snapshot = null;
        MacroRecordTarget target = MacroRecordTarget.Action;
        string? ticket = null;
        int elapsedMs, eventCount;
        bool debounced;

        lock (Gate)
        {
            if (!_recording) return;   // 双检：UI / 钩子同时发起停止，只让一次生效
            elapsedMs = (int)_clock.ElapsedMilliseconds;

            // 防抖：刚开录 600ms 内收到的「停止」一律忽略——最常见的原因是同一个点击被处理了两次
            // （按钮双击 / 鼠标抖动 / 热键与系统热键先后到达），表现为「一点录制就提示已停止」。
            debounced = !force && elapsedMs < 600;
            if (!debounced)
            {
                _recording = false;
                _clock.Stop();
                int closeAt = _lastEventMs;

                // 补齐仍按下的键与鼠标键，避免回放时 Ctrl / 左键卡住。
                foreach (var kv in _downKeys)
                    _events.Add(new MacroEvent { TimeMs = closeAt, Kind = MacroEventKind.KeyUp, Vk = kv.Key, Flags = kv.Value });
                _downKeys.Clear();
                foreach (var b in _downButtons)
                    _events.Add(new MacroEvent { TimeMs = closeAt, Kind = MacroEventKind.MouseUp, Data = b });
                _downButtons.Clear();

                eventCount = _events.Count;
                target = _target;
                ticket = _ticket;
                _target = MacroRecordTarget.Action;
                _ticket = null;

                if (eventCount > 0)
                {
                    snapshot = new MacroData
                    {
                        DurationMs = closeAt,
                        DesktopLeft = _deskLeft,
                        DesktopTop = _deskTop,
                        DesktopWidth = _deskWidth,
                        DesktopHeight = _deskHeight,
                        Events = new List<MacroEvent>(_events),
                    };
                }
            }
            else eventCount = _events.Count;
        }

        if (debounced)
        {
            Trace($"stop-ignored(debounce) elapsed={elapsedMs}\n{ShortStack()}");
            return;
        }

        // ↓ 锁外：日志 / UI 副作用 / 事件，都不占用钩子回调。
        Trace($"stop elapsed={elapsedMs} events={eventCount} force={force}\n{ShortStack()}");
        AppLog.Info("Macro", $"停止录制 · {elapsedMs} ms · {eventCount} 个事件");

        // 系统热键注销、指示器隐藏都是 WPF 副作用：统一排回 UI 线程。
        Ui.Post(MacroHotkey.Unregister);
        Ui.Post(RecordingIndicatorWindow.HideIndicator);
        Raise(RecordingStopped);   // Raise 内部 Ui.Post，订阅者一定在 UI 线程收到

        if (snapshot == null)
        {
            TrayService.Notify("录制已停止：没有录制到内容");
            return;
        }

        AppLog.Info("Macro", $"录制完成 · {snapshot.Events.Count} 个事件 · 时长 {snapshot.DurationMs} ms");
        RaiseRecorded(new MacroRecordResult(snapshot, target, ticket));
    }

    /// <summary>
    /// 钩子回调内调用：识别录制热键。命中返回 true（吞掉该键），未命中返回 false。
    /// 录制中是「停止」；没录制时是「开始录一段新的键鼠回放」。两条都只在 <see cref="MacroSettings.Enabled"/>
    /// 打开、且没有宏在回放 / 动作在运行时才认。
    /// </summary>
    public static bool HandleHotkey(ushort vk, bool isDown, bool isUp, uint rawTime)
    {
        bool canStop = _recording;
        bool canStart = !_recording && MacroSettings.Enabled
                        && !MacroPlayer.IsPlaying && !AutomationRunner.IsRunning
                        && !GuideRecorder.IsRecording;

        if (!canStop && !canStart)
        {
            // 不锁存：长按过热键后再开始录制，残留状态会让下一次录制热键失灵。
            if (isUp) _recordHotkeyDown = false;
            return false;
        }

        if (vk != MacroSettings.RecordHotkeyVk) return false;

        if (isDown)
        {
            if (!_recordHotkeyDown && MacroSettings.IsRecordChordDown(vk))
            {
                _recordHotkeyDown = true;
                // CapsLock 只是当修饰键用：抬起时别补一下 Esc 打进前台程序。
                if (MacroSettings.RecordHotkeyCapsLock) AppState.OtherKeyPressed = true;
                // 录制中 → 停止；否则新建一段录制。
                if (_recording) Stop();
                else StartCore(rawTime, MacroRecordTarget.Action, null);
            }
            return _recordHotkeyDown;   // 已锁存：吞掉自动重复
        }

        if (isUp && _recordHotkeyDown)
        {
            _recordHotkeyDown = false;
            return true;
        }

        return false;
    }

    /// <summary>钩子回调内调用：记录键盘事件（只追加内存，不做 IO / 序列化）。</summary>
    /// <remarks>整个方法在 <see cref="Gate"/> 内执行，与 UI 线程的 Stop 快照严格互斥。</remarks>
    public static void ObserveKey(ushort vk, bool down, uint rawTime, uint flags)
    {
        if (!_recording) return;
        lock (Gate)
        {
            if (!_recording) return;   // Stop 已翻状态：迟到的事件不进快照
            if (down)
            {
                _downKeys[vk] = flags & Win32.LlkhfExtended;
            }
            else if (!_downKeys.Remove(vk))
            {
                // 录制开始前就按下的键，丢弃它迟到的 keyup，避免宏以「无配对的抬起」开头。
                return;
            }

            Add(new MacroEvent
            {
                TimeMs = ToRelativeMs(rawTime),
                Kind = down ? MacroEventKind.KeyDown : MacroEventKind.KeyUp,
                Vk = vk,
                Flags = flags & Win32.LlkhfExtended,
            });
        }
    }

    /// <summary>钩子回调内调用：记录鼠标事件（只追加内存）。</summary>
    /// <remarks>
    /// 整个方法在 <see cref="Gate"/> 内执行；<c>AddButton</c> / <c>Add</c> / <c>ToRelativeMs</c>
    /// 都由本方法持锁调用，绝不在钩子回调里做 IO 或碰 WPF。
    /// </remarks>
    public static void ObserveMouse(int msg, int x, int y, int data, uint rawTime)
    {
        if (!_recording) return;
        lock (Gate)
        {
            if (!_recording) return;   // Stop 已翻状态：迟到的事件不进快照
            int t = ToRelativeMs(rawTime);

            switch (msg)
            {
                case Win32.WmMousemove:
                    if (!_haveMove)
                    {
                        _haveMove = true;
                        _lastMoveMs = t;
                        _lastX = x;
                        _lastY = y;
                        Add(new MacroEvent { TimeMs = t, Kind = MacroEventKind.MouseMove, X = x, Y = y });
                        break;
                    }
                    if (MacroSettings.MouseSampleMs > 0 && t - _lastMoveMs < MacroSettings.MouseSampleMs) return;
                    if (MacroSettings.MouseSamplePx > 0 &&
                        Math.Abs(x - _lastX) < MacroSettings.MouseSamplePx &&
                        Math.Abs(y - _lastY) < MacroSettings.MouseSamplePx) return;
                    _lastMoveMs = t;
                    _lastX = x;
                    _lastY = y;
                    Add(new MacroEvent { TimeMs = t, Kind = MacroEventKind.MouseMove, X = x, Y = y });
                    break;

                case Win32.WmLbuttondown: AddButton(t, MacroEventKind.MouseDown, 1); break;
                case Win32.WmLbuttonup: AddButton(t, MacroEventKind.MouseUp, 1); break;
                case Win32.WmRbuttondown: AddButton(t, MacroEventKind.MouseDown, 2); break;
                case Win32.WmRbuttonup: AddButton(t, MacroEventKind.MouseUp, 2); break;
                case Win32.WmMbuttondown: AddButton(t, MacroEventKind.MouseDown, 3); break;
                case Win32.WmMbuttonup: AddButton(t, MacroEventKind.MouseUp, 3); break;

                case Win32.WmXbuttondown:
                case Win32.WmXbuttonup:
                    int button = ((data >> 16) & 0xFFFF) == Win32.Xbutton1 ? 4 : 5;
                    AddButton(t, msg == Win32.WmXbuttondown ? MacroEventKind.MouseDown : MacroEventKind.MouseUp, button);
                    break;

                case Win32.WmMousewheel:
                case Win32.WmMousehwheel:
                    Add(new MacroEvent
                    {
                        TimeMs = t,
                        Kind = msg == Win32.WmMousewheel ? MacroEventKind.Wheel : MacroEventKind.HWheel,
                        Data = (short)((data >> 16) & 0xFFFF),
                    });
                    break;
            }
        }
    }

    /// <summary>调用方必须持有 <see cref="Gate"/>。</summary>
    private static void AddButton(int timeMs, MacroEventKind kind, int button)
    {
        if (kind == MacroEventKind.MouseDown)
        {
            _downButtons.Add(button);
        }
        else if (!_downButtons.Remove(button))
        {
            // 录制开始前就按下的鼠标键，丢弃迟到抬起。
            return;
        }

        Add(new MacroEvent { TimeMs = timeMs, Kind = kind, Data = button });
    }

    /// <summary>追加一条事件；调用方必须持有 <see cref="Gate"/>。</summary>
    private static void Add(MacroEvent e)
    {
        _lastEventMs = e.TimeMs;
        _events.Add(e);

        if (_events.Count >= MacroSettings.MaxEvents && !_stopScheduled)
        {
            // 达到上限自动停止：只排一次，且排到 UI 线程（此刻还在 Gate 内，Stop 不能重入抢锁）。
            // force 跳过开录防抖——这是容量保护，不是用户多点了一下。
            _stopScheduled = true;
            Ui.Post(() => Stop(force: true));
        }
    }

    /// <summary>
    /// 录制生命周期跟踪：写 <c>%TEMP%\LTools-macro.log</c>（后台线程写，绝不占用钩子回调）。
    /// 用于排查「刚开录就被停」「停不下来」这类只在真机输入下复现的问题。
    /// </summary>
    internal static void Trace(string what)
    {
        // 主日志（debug 级别）留一份，排查「刚开录就被停」时不必再去 %TEMP% 找单独文件。
        AppLog.Debug("Macro", what);
        Task.Run(() =>
        {
            try
            {
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LTools-macro.log");
                var fi = new System.IO.FileInfo(path);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                System.IO.File.AppendAllText(path, $"[{DateTime.Now:MM-dd HH:mm:ss.fff}] {what}\n");
            }
            catch
            {
                // 跟踪失败不影响录制。
            }
        });
    }

    /// <summary>调用栈前几帧（足够看出是谁停的，又不至于把日志刷爆）。</summary>
    private static string ShortStack()
    {
        var lines = Environment.StackTrace.Split('\n');
        return string.Join("\n", lines.Take(8)).TrimEnd();
    }

    /// <summary>
    /// 录制生命周期事件统一排回 UI 线程触发（订阅者是 WPF 控件 / 指示器 / 面板窗口）。
    /// 阶段 2 前它在「触发录制的那条线程」同步触发，钩子线程触发录制时会跨线程碰 WPF。
    /// </summary>
    private static void Raise(Action? evt)
    {
        if (evt == null) return;
        Ui.Post(() =>
        {
            foreach (Action h in evt.GetInvocationList())
            {
                try { h(); } catch (Exception ex) { CrashLog.Write("MacroRecorder.Event", ex); }
            }
        });
    }

    private static void RaiseRecorded(MacroRecordResult result)
    {
        var evt = Recorded;
        if (evt == null) return;
        Ui.Post(() =>
        {
            foreach (Action<MacroRecordResult> h in evt.GetInvocationList())
            {
                try { h(result); } catch (Exception ex) { CrashLog.Write("MacroRecorder.Recorded", ex); }
            }
        });
    }

    /// <summary>调用方必须持有 <see cref="Gate"/>（读 _startRaw，首次事件惰性定零点）。</summary>
    private static int ToRelativeMs(uint raw)
    {
        if (_startRaw == 0) _startRaw = raw;
        // uint 减法自动回绕，录制时长 < 49 天时结果正确。
        return (int)unchecked(raw - _startRaw);
    }
}


