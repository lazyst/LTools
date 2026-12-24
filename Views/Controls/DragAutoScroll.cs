using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 拖拽自动滚动 / 拖拽中滚轮的纯计算：边缘区触发、滞回、渐变、步长限幅与滚轮步长。
/// 与 WPF 事件解耦，<c>--selftest</c> 直接断言。
/// </summary>
internal static class DragScrollMath
{
    /// <summary>靠近上 / 下边缘多少 DIP 开始自动滚动。</summary>
    public const double EdgeZone = 56;

    /// <summary>已经触发后继续滚动的滞回余量（避免指针在边缘抖动时一开一停）。</summary>
    public const double Hysteresis = 10;

    /// <summary>一帧（16ms）最大滚动距离（DIP）。</summary>
    public const double MaxStepPerFrame = 18;

    /// <summary>刚进入边缘区的最小速度比例。</summary>
    public const double MinSpeedFactor = 0.12;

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
}

/// <summary>
/// 边缘自动滚动状态机（纯数据）：
/// - 只有指针在容器横向范围内才算「靠近边缘」，左侧场景栏不触发右侧滚动；
/// - 指针进入上 / 下边缘区后按距离逐级加速；已激活时带滞回，离开边缘或拖出容器就归零；
/// - 已经到顶 / 到底时速度归零（不空转）。
/// </summary>
internal sealed class EdgeScrollState
{
    /// <summary>-1 = 向上，+1 = 向下，0 = 不滚。</summary>
    public int Direction { get; private set; }

    /// <summary>每 16ms 的带方向滚动距离（DIP）；未激活为 0。</summary>
    public double SpeedPerFrame { get; private set; }

    public bool IsActive => Direction != 0 && Math.Abs(SpeedPerFrame) > 0.001;

    public void Reset()
    {
        Direction = 0;
        SpeedPerFrame = 0;
    }

    public void Update(Rect bounds, Point pointer, double scrollableHeight, double verticalOffset)
    {
        SpeedPerFrame = 0;
        if (bounds.Width <= 0 || bounds.Height <= 0 || scrollableHeight <= 0
            || pointer.X < bounds.Left || pointer.X > bounds.Right
            || pointer.Y < bounds.Top - DragScrollMath.EdgeZone
            || pointer.Y > bounds.Bottom + DragScrollMath.EdgeZone)
        {
            Direction = 0;
            return;
        }

        double topDistance = pointer.Y - bounds.Top;
        double bottomDistance = bounds.Bottom - pointer.Y;
        bool top = topDistance <= bottomDistance;
        int want = top ? -1 : 1;
        double distance = Math.Max(0, top ? topDistance : bottomDistance);

        bool continuing = Direction == want;
        double limit = DragScrollMath.EdgeZone + (continuing ? DragScrollMath.Hysteresis : 0);
        if (distance > limit)
        {
            Direction = 0;
            return;
        }

        bool canScroll = want < 0
            ? verticalOffset > 0.5
            : verticalOffset < scrollableHeight - 0.5;
        if (!canScroll)
        {
            Direction = 0;
            return;
        }

        Direction = want;
        double ratio = Math.Clamp((limit - distance) / limit, 0, 1);
        double factor = DragScrollMath.MinSpeedFactor +
                        (1 - DragScrollMath.MinSpeedFactor) * ratio;
        SpeedPerFrame = DragScrollMath.MaxStepPerFrame * factor * want;
    }
}

/// <summary>
/// 拖拽会话里的滚动容器控制：按指针动态选择容器（右侧详情或超级面板两区各自的滚动区）+ 边缘自动滚动计时器 +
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
        _timer.Stop();
        _lastTickMs = 0;
        _active = hostAt != null;
        if (_active) UpdateState();
    }

    public void Update(Point pointer)
    {
        if (!_active) return;
        _pointer = pointer;
        UpdateState();
    }

    public void End()
    {
        _timer.Stop();
        _state.Reset();
        _active = false;
        _hostAt = null;
        _host = null;
        _allow = null;
        _lastTickMs = 0;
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
        UpdateState();
        return true;
    }

    private bool ContainsPointer(ScrollViewer host)
    {
        if (DragFx.BoundsInWindow(host, _window) is not { } bounds) return false;
        bounds.Inflate(1, 1);
        return bounds.Contains(_pointer);
    }

    private void UpdateState()
    {
        if (!_active) return;

        ScrollViewer? nextHost = _hostAt?.Invoke(_pointer);
        if (!ReferenceEquals(nextHost, _host))
        {
            _state.Reset();
            _timer.Stop();
            _lastTickMs = 0;
            _host = nextHost;
        }

        if (_host == null || !_host.IsVisible || _host.ActualHeight <= 0
            || DragFx.BoundsInWindow(_host, _window) is not { } bounds
            || _allow?.Invoke(_pointer) == false)
        {
            _state.Reset();
            _timer.Stop();
            _lastTickMs = 0;
            return;
        }

        _state.Update(bounds, _pointer, _host.ScrollableHeight, _host.VerticalOffset);
        if (_state.IsActive) StartTimer();
        else
        {
            _timer.Stop();
            _lastTickMs = 0;
        }
    }

    private void StartTimer()
    {
        if (_timer.IsEnabled) return;
        _lastTickMs = Environment.TickCount64;
        _timer.Start();
    }

    private void Tick()
    {
        if (!_active || _host == null)
        {
            _timer.Stop();
            return;
        }

        long now = Environment.TickCount64;
        double elapsed = _lastTickMs == 0 ? DragScrollMath.FrameMs : Math.Clamp(now - _lastTickMs, 1, 48);
        _lastTickMs = now;
        if (!_state.IsActive || !_host.IsVisible)
        {
            _timer.Stop();
            UpdateState();
            return;
        }

        double offset = _host.VerticalOffset;
        double next = DragScrollMath.ClampOffset(offset,
            DragScrollMath.StepForElapsed(_state.SpeedPerFrame, elapsed), _host.ScrollableHeight);
        if (Math.Abs(next - offset) >= 0.01)
        {
            _host.ScrollToVerticalOffset(next);
            _host.UpdateLayout();
            _onScrolled();
        }
        UpdateState();
    }
}
