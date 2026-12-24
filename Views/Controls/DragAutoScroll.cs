using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 拖拽自动滚动 / 拖拽中滚轮的纯计算：边缘区、停留确认、二次缓起速度曲线、渐加速 ramp、步长限幅与滚轮步长。
/// 与 WPF 事件解耦，<c>--selftest</c> 直接断言。
/// </summary>
internal static class DragScrollMath
{
    /// <summary>靠近上 / 下边缘多少 DIP 开始计时停留确认。</summary>
    public const double EdgeZone = 32;

    /// <summary>激活后允许继续滚动的滞回余量（避免指针在边缘抖动时一开一停）。</summary>
    public const double Hysteresis = 10;

    /// <summary>指针进入边缘区后需停留多少毫秒才激活自动滚动。</summary>
    public const int ActivateDelayMs = 220;

    /// <summary>激活后从 0 渐加速到深度目标速度的时长（毫秒）。</summary>
    public const int RampMs = 120;

    /// <summary>贴边一帧（16ms）最大滚动距离（DIP）。</summary>
    public const double MaxStepPerFrame = 10;

    /// <summary>边缘区内侧（ratio=0）的最小速度比例：10 × 0.07 ≈ 0.7 DIP / 16ms。</summary>
    public const double MinSpeedFactor = 0.07;

    /// <summary>滚轮一格（120）对应的滚动距离（DIP）。</summary>
    public const double WheelPixelsPerNotch = 64;

    /// <summary>速度按 16ms 一帧归一化。</summary>
    public const double FrameMs = 16;

    public static double WheelDeltaToPixels(int wheelDelta) =>
        -(wheelDelta / 120.0) * WheelPixelsPerNotch;

    public static double ClampOffset(double offset, double delta, double scrollableHeight) =>
        Math.Clamp(offset + delta, 0, Math.Max(0, scrollableHeight));

    public static double StepForElapsed(double speedPerFrame, double elapsedMs) =>
        speedPerFrame * Math.Clamp(elapsedMs / FrameMs, 0, 3);

    /// <summary>深度比例：贴边 = 1，边缘区内侧 / 滞回带 = 0（clamp 0..1）。</summary>
    public static double DepthRatio(double distance) =>
        Math.Clamp(1 - distance / EdgeZone, 0, 1);

    /// <summary>二次缓起速度比例：MinSpeedFactor + (1 - MinSpeedFactor) × ratio²。</summary>
    public static double SpeedFactor(double distance)
    {
        double ratio = DepthRatio(distance);
        return MinSpeedFactor + (1 - MinSpeedFactor) * ratio * ratio;
    }

    /// <summary>按深度算出的无方向一帧目标速度（DIP / 16ms）。</summary>
    public static double TargetSpeedPerFrame(double distance) =>
        MaxStepPerFrame * SpeedFactor(distance);

    /// <summary>激活后渐加速比例：0ms → 0，120ms 及以后 → 1（单调、无超调）。</summary>
    public static double RampFactor(double elapsedMs) =>
        RampMs <= 0 ? 1 : Math.Clamp(elapsedMs / RampMs, 0, 1);
}

/// <summary>
/// 边缘自动滚动状态机（纯数据 + 注入时间戳）：
/// - 只有指针在容器横向范围内才算「靠近边缘」，左侧场景栏不触发右侧滚动；
/// - 指针进入上 / 下边缘区（<see cref="DragScrollMath.EdgeZone"/>）且容器可向该方向滚动时先进入等待；
///   连续停留满 <see cref="DragScrollMath.ActivateDelayMs"/> 才激活；等待期间离开边缘区 / 横向移出 / 切方向立即取消且速度为 0；
/// - 激活后按二次缓起速度曲线并以 <see cref="DragScrollMath.RampMs"/> 渐加速到当前深度目标速度；
///   同方向带 <see cref="DragScrollMath.Hysteresis"/> 滞回（滞回带里 ratio 按 0 算，不跳速），离开或到顶到底立即停并清状态；
/// - 反向切到另一侧边缘按新进入处理（重新计时 220ms）。
/// </summary>
internal sealed class EdgeScrollState
{
    private bool _activated;
    private long _enteredAtMs;

    /// <summary>-1 = 向上，+1 = 向下，0 = 未进入边缘 / 不滚。</summary>
    public int Direction { get; private set; }

    /// <summary>每 16ms 的带方向滚动距离（DIP）；等待中 / 未激活为 0。</summary>
    public double SpeedPerFrame { get; private set; }

    /// <summary>已进入边缘区正在停留确认（尚未激活）。</summary>
    public bool IsWaiting => Direction != 0 && !_activated;

    /// <summary>停留确认已通过（激活后含 ramp 起点，速度可能为 0）。</summary>
    public bool IsActive => Direction != 0 && _activated;

    /// <summary>仍在边缘会话里（等待或已激活），计时器需要继续跑。</summary>
    public bool IsEngaged => Direction != 0;

    public void Reset()
    {
        Direction = 0;
        SpeedPerFrame = 0;
        _activated = false;
        _enteredAtMs = 0;
    }

    /// <summary>按当前位置与时间戳刷新状态；<paramref name="nowMs"/> 来自 Environment.TickCount64 或测试注入。</summary>
    public void Update(Rect bounds, Point pointer, double scrollableHeight, double verticalOffset, long nowMs)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || scrollableHeight <= 0
            || pointer.X < bounds.Left || pointer.X > bounds.Right
            || pointer.Y < bounds.Top - DragScrollMath.EdgeZone
            || pointer.Y > bounds.Bottom + DragScrollMath.EdgeZone)
        {
            Reset();
            return;
        }

        double topDistance = pointer.Y - bounds.Top;
        double bottomDistance = bounds.Bottom - pointer.Y;
        bool top = topDistance <= bottomDistance;
        int want = top ? -1 : 1;
        double distance = Math.Max(0, top ? topDistance : bottomDistance);

        bool continuing = Direction == want;
        bool wasActive = continuing && _activated;
        double limit = DragScrollMath.EdgeZone + (wasActive ? DragScrollMath.Hysteresis : 0);
        if (distance > limit)
        {
            Reset();
            return;
        }

        bool canScroll = want < 0
            ? verticalOffset > 0.5
            : verticalOffset < scrollableHeight - 0.5;
        if (!canScroll)
        {
            Reset();
            return;
        }

        if (!continuing)
        {
            Direction = want;
            _activated = false;
            _enteredAtMs = nowMs;
            SpeedPerFrame = 0;
            return;
        }

        if (!_activated)
        {
            if (nowMs - _enteredAtMs < DragScrollMath.ActivateDelayMs)
            {
                SpeedPerFrame = 0;
                return;
            }
            _activated = true;
        }

        double rampElapsed = nowMs - (_enteredAtMs + DragScrollMath.ActivateDelayMs);
        double ramp = DragScrollMath.RampFactor(rampElapsed);
        SpeedPerFrame = DragScrollMath.TargetSpeedPerFrame(distance) * ramp * Direction;
    }
}

/// <summary>
/// 拖拽会话里的滚动容器控制：按指针动态选择容器（右侧详情或超级面板两区各自的滚动区）+ 边缘停留确认 / 渐加速自动滚动 +
/// 拖拽中的滚轮滚动。拖拽结束必须 <see cref="End"/>（停表、清状态、去掉引用）。
/// </summary>
internal sealed class DragAutoScroll
{
    private readonly Window _window;
    private readonly Action _onScrolled;
    private readonly DispatcherTimer _timer;
    private readonly EdgeScrollState _state = new();
    private Func<Point, ScrollViewer?>? _hostAt;
    private ScrollViewer? _host;
    private Func<Point, bool>? _allow;
    private Point _pointer;
    private long _lastTickMs;
    private bool _active;

    public DragAutoScroll(Window window, Action onScrolled)
    {
        _window = window;
        _onScrolled = onScrolled;
        _timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _timer.Tick += (_, _) => Tick();
    }

    public void Begin(Func<Point, ScrollViewer?>? hostAt, Point pointer, Func<Point, bool>? allow = null)
    {
        _hostAt = hostAt;
        _host = null;
        _allow = allow;
        _pointer = pointer;
        _state.Reset();
        StopTimer();
        _active = hostAt != null;
        if (_active) UpdateState(Environment.TickCount64);
    }

    public void Update(Point pointer)
    {
        if (!_active) return;
        _pointer = pointer;
        UpdateState(Environment.TickCount64);
    }

    public void End()
    {
        StopTimer();
        _state.Reset();
        _active = false;
        _hostAt = null;
        _host = null;
        _allow = null;
    }

    /// <summary>拖拽期间处理滚轮：按指针位置选容器并滚动；不在容器内 / 被禁用返回 false。</summary>
    public bool HandleWheel(int wheelDelta)
    {
        if (!_active || wheelDelta == 0) return false;
        ScrollViewer? host = _hostAt?.Invoke(_pointer);
        if (host == null || !ContainsPointer(host) || _allow?.Invoke(_pointer) == false) return false;

        double offset = host.VerticalOffset;
        double next = DragScrollMath.ClampOffset(
            offset, DragScrollMath.WheelDeltaToPixels(wheelDelta), host.ScrollableHeight);
        if (Math.Abs(next - offset) >= 0.01)
        {
            host.ScrollToVerticalOffset(next);
            host.UpdateLayout();
            _onScrolled();
        }
        UpdateState(Environment.TickCount64);
        return true;
    }

    private bool ContainsPointer(ScrollViewer host)
    {
        if (DragFx.BoundsInWindow(host, _window) is not { } bounds) return false;
        bounds.Inflate(1, 1);
        return bounds.Contains(_pointer);
    }

    private void UpdateState(long nowMs)
    {
        if (!_active) return;

        ScrollViewer? nextHost = _hostAt?.Invoke(_pointer);
        if (!ReferenceEquals(nextHost, _host))
        {
            _state.Reset();
            StopTimer();
            _host = nextHost;
        }

        if (_host == null || !_host.IsVisible || _host.ActualHeight <= 0
            || DragFx.BoundsInWindow(_host, _window) is not { } bounds
            || _allow?.Invoke(_pointer) == false)
        {
            _state.Reset();
            StopTimer();
            return;
        }

        _state.Update(bounds, _pointer, _host.ScrollableHeight, _host.VerticalOffset, nowMs);
        if (_state.IsEngaged) StartTimer(nowMs);
        else StopTimer();
    }

    private void StartTimer(long nowMs)
    {
        if (_timer.IsEnabled) return;
        _lastTickMs = nowMs;
        _timer.Start();
    }

    private void StopTimer()
    {
        _timer.Stop();
        _lastTickMs = 0;
    }

    private void Tick()
    {
        if (!_active || _host == null)
        {
            StopTimer();
            return;
        }

        long now = Environment.TickCount64;
        UpdateState(now);
        if (!_active || _host == null || !_state.IsEngaged) return;

        double elapsed = _lastTickMs == 0 ? DragScrollMath.FrameMs : Math.Clamp(now - _lastTickMs, 1, 48);
        _lastTickMs = now;
        if (!_state.IsActive || !_host.IsVisible) return;
        if (Math.Abs(_state.SpeedPerFrame) <= 0.0001) return;   // 刚激活：ramp 起点速度为 0

        double offset = _host.VerticalOffset;
        double next = DragScrollMath.ClampOffset(offset,
            DragScrollMath.StepForElapsed(_state.SpeedPerFrame, elapsed), _host.ScrollableHeight);
        if (Math.Abs(next - offset) >= 0.01)
        {
            _host.ScrollToVerticalOffset(next);
            _host.UpdateLayout();
            _onScrolled();
        }
        UpdateState(now);
    }
}
