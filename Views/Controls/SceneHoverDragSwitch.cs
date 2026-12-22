using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 拖动磁贴悬停左侧场景栏：指针在同一场景行停留约 0.65s 就请求切换场景。
/// 换行 / 离开立即重新计时；切完清空，避免鼠标不动时连切多个场景。
/// </summary>
internal sealed class SceneHoverDragSwitch
{
    private readonly Window _window;
    private readonly StackPanel _sceneList;
    private readonly DispatcherTimer _timer;
    private readonly SceneHoverState _state = new();
    private string? _target;

    /// <summary>指针当前悬停的场景键（离开 / 切换后为 null）；视图可用来高亮行 / 提示。</summary>
    public Action<string?>? TargetChanged { get; set; }

    /// <summary>停留时间到：请求切换到该场景键。</summary>
    public Action<string>? SwitchRequested { get; set; }

    /// <summary>当前选中的场景键：悬停在已选中行不算切换目标。</summary>
    public Func<string>? CurrentKey { get; set; }

    /// <summary>仍处于拖动中才允许触发切换（防松开鼠标与计时器同时到的竞态）。</summary>
    public Func<bool>? IsDragging { get; set; }

    public SceneHoverDragSwitch(Window window, StackPanel sceneList)
    {
        _window = window;
        _sceneList = sceneList;
        _timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher);
        _timer.Tick += (_, _) => OnTick();
    }

    /// <summary>拖拽中指针移动（窗口坐标）。</summary>
    public void Update(Point windowPoint)
    {
        if (IsDragging?.Invoke() == false)
        {
            Reset();
            return;
        }

        string? target = HitSceneKey(windowPoint);
        if (target != null && string.Equals(target, CurrentKey?.Invoke(), StringComparison.Ordinal))
            target = null;

        long now = Environment.TickCount64;
        if (!string.Equals(_target, target, StringComparison.Ordinal))
        {
            _target = target;
            _state.Reset();
            TargetChanged?.Invoke(target);
            if (target == null)
            {
                _timer.Stop();
                return;
            }

            _state.Observe(target, now, out _);   // 只记下起始时间；到点由计时器触发
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(SceneHoverState.SwitchDelayMs);
            _timer.Start();
            return;
        }

        if (target == null)
        {
            _state.Reset();
            _timer.Stop();
            return;
        }

        if (_state.Observe(target, now, out string? switchTo))
        {
            FireSwitch(switchTo!);
            return;
        }

        if (!_timer.IsEnabled)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _state.RemainingMs(now)));
            _timer.Start();
        }
    }

    /// <summary>结束悬停（拖拽结束 / 切场景 / 卸载）：停表、清目标并通知视图撤掉高亮。</summary>
    public void Reset()
    {
        _timer.Stop();
        _state.Reset();
        if (_target == null) return;
        _target = null;
        TargetChanged?.Invoke(null);
    }

    private void OnTick()
    {
        if (_target == null || IsDragging?.Invoke() == false)
        {
            Reset();
            return;
        }

        long now = Environment.TickCount64;
        if (_state.Observe(_target, now, out string? switchTo))
        {
            FireSwitch(switchTo!);
            return;
        }

        int remaining = _state.RemainingMs(now);
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, remaining));
        _timer.Start();
    }

    private void FireSwitch(string target)
    {
        _timer.Stop();
        _state.Reset();
        _target = null;
        TargetChanged?.Invoke(null);
        SwitchRequested?.Invoke(target);
    }

    private string? HitSceneKey(Point windowPoint)
    {
        foreach (UIElement child in _sceneList.Children)
        {
            if (child is not Button { IsVisible: true, CommandParameter: string key } button || key.Length == 0)
                continue;
            if (DragFx.BoundsInWindow(button, _window) is { } rect && rect.Contains(windowPoint))
                return key;
        }
        return null;
    }
}
