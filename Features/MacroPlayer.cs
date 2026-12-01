using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using LTools.Core;
using LTools.Native;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 宏回放器。按事件时间戳在后台线程逐条注入键盘 / 鼠标事件；
/// 回放期间按配置的停止热键（<see cref="MacroSettings.PlaybackStopHotkeyDisplay"/>，或键盘钩子兜底）可随时停止，
/// 结束时强制释放所有按下未松开的键与鼠标键。
/// </summary>
/// <remarks>
/// 线程模型：回放线程是普通后台线程，绝不在钩子回调里 Sleep / 注入。
/// 注入事件带 <c>LLKHF_INJECTED</c> / <c>LLMHF_INJECTED</c>，会被 LTools 自己的钩子忽略，
/// 因此回放不会再次触发 LTools 的 CapsLock 修饰键行为或录制，天然防递归。
/// </remarks>
internal static class MacroPlayer
{
    /// <summary>本类注入鼠标事件的 dwExtraInfo 标记（与钩子的 LLMHF_INJECTED 双保险）。</summary>
    private static readonly IntPtr InjectedTag = (IntPtr)0x1234ABCD;

    private static readonly ManualResetEventSlim _wake = new(false);
    private static volatile bool _stop;
    // 阶段 2：PlaySync 在动作后台线程写、KeyboardHook / MacroRecorder 从钩子线程读。
    // 不标 volatile（否则 Interlocked.Exchange(ref ...) 报 CS0420），读写一律走 Volatile / Interlocked：
    // 写 1 = Interlocked.Exchange，写 0 = Volatile.Write，读 = Volatile.Read。
    private static int _playing;

    public static bool IsPlaying => Volatile.Read(ref _playing) != 0;

    /// <summary>同步回放（供 <see cref="ActionExecutor"/> 在后台线程按步骤顺序调用）。</summary>
    public static void PlaySync(MacroData macro) => PlaySync(macro, MacroPlayback.Default);

    /// <summary>
    /// 同步回放并使用调用方给出的回放参数（供动作编辑器「试放」：界面上的速度 / 循环 /
    /// 倒计时可能尚未保存，不能从元数据读取）。仍会注册停止热键并支持中途停止。
    /// </summary>
    public static void PlaySync(MacroData macro, MacroPlayback options)
    {
        if (Interlocked.Exchange(ref _playing, 1) != 0)
            throw new InvalidOperationException("已有键鼠回放正在进行");

        _stop = false;
        _wake.Reset();

        var started = Stopwatch.StartNew();
        AppLog.Info("Macro",
            $"回放键鼠数据 · {macro.Events.Count} 个事件 · 循环 {(options.Loops < 0 ? "无限" : options.Loops.ToString())} · 速度 {options.Speed:0.##}x · 内容 {MacroPlaybackContents.Label(options.Content)}"
            + (options.GapMs > 0 ? $" · 间隔 {options.GapMs}ms" : ""));

        try
        {
            // 过滤后一条事件都不剩：明确失败，不假装放完了一遍（动作里跑就是这一步失败）。
            if (options.Content != MacroPlaybackContent.All &&
                MacroPlaybackContents.CountAccepted(macro.Events, options.Content) == 0)
            {
                throw new InvalidOperationException(
                    $"这段键鼠数据里没有{ContentWord(options.Content)}事件（回放内容 = {MacroPlaybackContents.Label(options.Content)}）");
            }

            RegisterStopHotkey(options);
            // 回放期间挂一条常驻提示（含停止热键），结束时收掉：用户随时知道「怎么停」。
            string suffix = options.Content == MacroPlaybackContent.All
                ? ""
                : $"（{MacroPlaybackContents.Label(options.Content)}）";
            ToastService.Show(
                options.Loops < 0
                    ? $"键鼠回放{suffix}无限循环中 · 按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止"
                    : $"键鼠回放{suffix}回放中 · 按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止",
                "键鼠回放", ToastService.LongMs, ToastKind.info, key: PlayKey);
            // 整段回放占住注入闸：两段宏交错会变成乱码；等待锁期间按停止热键照样能打断。
            using (LTools.Core.InputGate.Enter(LTools.Core.InputKind.Macro))
                PlayCore(macro, options);            AppLog.Info("Macro", $"回放结束 · {started.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            AppLog.Error("Macro", "回放键鼠数据失败", ex);
            Volatile.Write(ref _playing, 0);
            throw;
        }
        finally
        {
            MacroHotkey.UnregisterPlaybackStop();
            ToastService.Close(PlayKey);
        }
    }

    /// <summary>回放期间那条常驻提示的 key（结束时按它收掉）。</summary>
    private const string PlayKey = "macro:play";

    /// <summary>
    /// 回放开始前注册系统停止热键；被其他程序占用时不影响回放——
    /// 键盘钩子的 <see cref="StopKeyRouter"/> 仍会先一步吞掉该组合键并停止回放。
    /// 无限循环时额外提示一次，避免用户以为「按了没反应」。
    /// </summary>
    private static void RegisterStopHotkey(MacroPlayback options)
    {
        if (!MacroHotkey.RegisterPlaybackStop() && options.Loops < 0)
            ToastService.Show(
                $"系统热键 {MacroSettings.PlaybackStopHotkeyDisplay} 被其他程序占用；"
                + "LTools 键盘钩子仍会在按下该组合键时停止回放。",
                "键鼠回放", 6000, ToastKind.warning, key: "macro:play:hotkey");
    }

    /// <summary>请求停止回放；回放线程会在下一个等待点退出并释放按键。</summary>
    public static void Stop()
    {
        if (Volatile.Read(ref _playing) != 0) AppLog.Info("Macro", "收到停止回放请求");
        _stop = true;
        _wake.Set();
    }

    private static void PlayCore(MacroData macro, MacroPlayback options)
    {
        var keys = new Dictionary<ushort, bool>();
        var buttons = new HashSet<int>();
        var map = ScreenMap.For(macro);
        double speed = Math.Max(0.1, options.Speed);

        try
        {
            if (options.CountdownMs > 0)
                Countdown(options.CountdownMs);

            var sw = Stopwatch.StartNew();
            var events = macro.Events;
            bool infinite = options.Loops < 0;
            int loops = infinite ? int.MaxValue : Math.Clamp(options.Loops, 1, 99);

            for (int lap = 0; lap < loops && !_stop; lap++)
            {
                // 每一轮都从 0 重新计时（首轮沿用已运行的 Stopwatch，保持倒计时后的起点）。
                if (lap > 0) sw.Restart();

                foreach (var e in events)
                {
                    // 「回放内容」过滤：不注入的整类事件直接跳过；剩下的仍按原来的时间戳走，
                    // 所以节奏与整段时长都不变（跳过的事件不占时间轴，但也不会拖慢后面）。
                    if (!MacroPlaybackContents.Accepts(options.Content, e.Kind)) continue;

                    int target = (int)(e.TimeMs / speed);
                    if (!WaitUntil(sw, target)) break;

                    // Stop 可能在等待返回后、注入前到达。
                    if (_stop) break;
                    Inject(e, keys, buttons, map);
                }

                if (events.Count == 0) break;

                // 每轮之间补足录制时长里末尾的静默（DurationMs 可能大于最后一个事件的时间）。
                // 无限循环每轮都要补，保持节奏一致。
                if ((infinite || lap < loops - 1) && !WaitUntil(sw, (int)(macro.DurationMs / speed))) break;

                // 「循环间隔」：两轮之间再多等一会儿（真实时间，不跟着速度缩放）。
                if (options.GapMs > 0 && (infinite || lap < loops - 1) && !WaitMore(options.GapMs)) break;
            }
        }
        finally
        {
            // 无论正常结束、异常还是中途停止，都把按下的键 / 鼠标键释放掉。
            foreach (var kv in keys)
                InputHelper.UpEx(kv.Key, kv.Value);
            foreach (var b in buttons)
                MouseUp(b);

            Volatile.Write(ref _playing, 0);
            _wake.Reset();
        }
    }

    /// <summary>「回放内容」为空时的提示用词（键盘 / 鼠标）。</summary>
    private static string ContentWord(MacroPlaybackContent content)
        => content == MacroPlaybackContent.Mouse ? "鼠标" : "键盘";

    /// <summary>等到相对开始时间的 targetMs；可被 <see cref="Stop"/> 立即唤醒。</summary>
    private static bool WaitUntil(Stopwatch sw, int targetMs)
    {
        while (true)
        {
            if (_stop) return false;

            int remain = targetMs - (int)sw.ElapsedMilliseconds;
            if (remain <= 0) return true;

            // 大间隔用可中断等待；最后几毫秒自旋，避免 Thread.Sleep 的 ~15ms 粒度。
            if (remain > 4) _wake.Wait(remain - 3);
            else Thread.SpinWait(200);
        }
    }

    /// <summary>额外等一段真实时间（轮与轮之间的间隔）；可被 <see cref="Stop"/> 立即唤醒。</summary>
    private static bool WaitMore(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (_stop) return false;

            int remain = ms - (int)sw.ElapsedMilliseconds;
            if (remain <= 0) return true;

            if (remain > 4) _wake.Wait(remain - 3);
            else Thread.SpinWait(200);
        }
    }

    private static void Countdown(int totalMs)
    {
        int remaining = totalMs;
        while (remaining > 0 && !_stop)
        {
            string text = ((int)Math.Ceiling(remaining / 1000.0)).ToString();
            Application.Current?.Dispatcher.BeginInvoke(() => RecordingIndicatorWindow.ShowCountdown(text));

            int slice = Math.Min(200, remaining);
            _wake.Wait(slice);
            remaining -= slice;
        }
        Application.Current?.Dispatcher.BeginInvoke(() => RecordingIndicatorWindow.HideIndicator());
    }

    private static void Inject(MacroEvent e, Dictionary<ushort, bool> keys, HashSet<int> buttons, ScreenMap map)
    {
        bool extended = (e.Flags & Win32.LlkhfExtended) != 0;

        switch (e.Kind)
        {
            case MacroEventKind.KeyDown:
                InputHelper.DownEx(e.Vk, extended);
                keys[e.Vk] = extended;
                break;
            case MacroEventKind.KeyUp:
                InputHelper.UpEx(e.Vk, extended);
                keys.Remove(e.Vk);
                break;
            case MacroEventKind.MouseMove:
                map.MoveTo(e.X, e.Y, InjectedTag);
                break;
            case MacroEventKind.MouseDown:
                MouseDown(e.Data);
                buttons.Add(e.Data);
                break;
            case MacroEventKind.MouseUp:
                MouseUp(e.Data);
                buttons.Remove(e.Data);
                break;
            case MacroEventKind.Wheel:
                Win32.mouse_event(Win32.MouseeventfWheel, 0, 0, unchecked((uint)e.Data), InjectedTag);
                break;
            case MacroEventKind.HWheel:
                Win32.mouse_event(Win32.MouseeventfHwheel, 0, 0, unchecked((uint)e.Data), InjectedTag);
                break;
        }
    }

    /// <summary>
    /// 录制时与回放时的虚拟桌面坐标映射。分辨率 / 显示器布局变了就按比例缩放，
    /// 否则原样使用；没记录桌面尺寸的数据（0）按原坐标回放。
    /// </summary>
    private readonly struct ScreenMap
    {
        private readonly int _srcL, _srcT, _srcW, _srcH;
        private readonly int _dstL, _dstT, _dstW, _dstH;
        private readonly bool _scale;

        private ScreenMap(int srcL, int srcT, int srcW, int srcH,
                          int dstL, int dstT, int dstW, int dstH, bool scale)
        {
            _srcL = srcL; _srcT = srcT; _srcW = srcW; _srcH = srcH;
            _dstL = dstL; _dstT = dstT; _dstW = dstW; _dstH = dstH;
            _scale = scale;
        }

        public static ScreenMap For(MacroData macro)
        {
            int dstL = Win32.GetSystemMetrics(Win32.SmXVirtualscreen);
            int dstT = Win32.GetSystemMetrics(Win32.SmYVirtualscreen);
            int dstW = Win32.GetSystemMetrics(Win32.SmCxVirtualscreen);
            int dstH = Win32.GetSystemMetrics(Win32.SmCyVirtualscreen);

            int srcL = macro.DesktopLeft;
            int srcT = macro.DesktopTop;
            int srcW = macro.DesktopWidth;
            int srcH = macro.DesktopHeight;

            // 只在尺寸真的变了时缩放；左右 / 上下排列变化不影响绝对坐标。
            bool scale = srcW > 1 && srcH > 1 && dstW > 1 && dstH > 1 &&
                         (srcW != dstW || srcH != dstH);

            return new ScreenMap(srcL, srcT, srcW, srcH, dstL, dstT, dstW, dstH, scale);
        }

        public void MoveTo(int x, int y, IntPtr tag)
        {
            if (_scale)
            {
                x = _dstL + Map(x - _srcL, _dstW - 1, _srcW - 1);
                y = _dstT + Map(y - _srcT, _dstH - 1, _srcH - 1);
                x = Math.Clamp(x, _dstL, _dstL + _dstW - 1);
                y = Math.Clamp(y, _dstT, _dstT + _dstH - 1);
            }
            InputHelper.MoveAbsolute(x, y, _dstL, _dstT, _dstW, _dstH, tag);
        }

        private static int Map(int offset, int dstSpan, int srcSpan)
            => srcSpan <= 0 ? 0 : (int)Math.Round(offset * (double)dstSpan / srcSpan);
    }

    private static void MouseDown(int button)
    {
        switch (button)
        {
            case 1: Win32.mouse_event(Win32.MouseeventfLeftdown, 0, 0, 0, InjectedTag); break;
            case 2: Win32.mouse_event(Win32.MouseeventfRightdown, 0, 0, 0, InjectedTag); break;
            case 3: Win32.mouse_event(Win32.MouseeventfMiddledown, 0, 0, 0, InjectedTag); break;
            case 4: Win32.mouse_event(Win32.MouseeventfXdown, 0, 0, (uint)Win32.Xbutton1, InjectedTag); break;
            case 5: Win32.mouse_event(Win32.MouseeventfXdown, 0, 0, (uint)Win32.Xbutton2, InjectedTag); break;
        }
    }

    private static void MouseUp(int button)
    {
        switch (button)
        {
            case 1: Win32.mouse_event(Win32.MouseeventfLeftup, 0, 0, 0, InjectedTag); break;
            case 2: Win32.mouse_event(Win32.MouseeventfRightup, 0, 0, 0, InjectedTag); break;
            case 3: Win32.mouse_event(Win32.MouseeventfMiddleup, 0, 0, 0, InjectedTag); break;
            case 4: Win32.mouse_event(Win32.MouseeventfXup, 0, 0, (uint)Win32.Xbutton1, InjectedTag); break;
            case 5: Win32.mouse_event(Win32.MouseeventfXup, 0, 0, (uint)Win32.Xbutton2, InjectedTag); break;
        }
    }
}
