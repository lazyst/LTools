using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 超级面板一个区的分组轨道控制器：把锚点 / 加号的鼠标、键盘、触摸接到
/// <see cref="RailHoverState"/>，处理悬停滚动、加号去重与锚点拖拽重排的视觉与落位。
/// </summary>
internal sealed class GroupRailController
{
    private readonly Window _window;
    private readonly Canvas _layer;
    private readonly DispatcherTimer _timer;
    private readonly RailHoverState _state = new();

    private FrameworkElement? _railHost;
    private List<Button> _bars = new();
    private Button? _addButton;

    private bool _ownsMouse;
    private Border? _indicator;
    private Button? _dragSource;
    private bool _dropInside;
    private bool _dropValid;
    private GroupDropResult _drop;

    public Action<int>? ScrollToGroup { get; set; }
    public Action? CreateGroup { get; set; }
    public Func<int, int, bool>? MoveGroup { get; set; }
    public Func<bool>? IsBlocked { get; set; }

    public GroupRailController(Window window, Canvas layer)
    {
        _window = window;
        _layer = layer;
        _state.ScrollRequested = index => ScrollToGroup?.Invoke(index);
        _state.CreateGroupRequested = () => CreateGroup?.Invoke();

        _timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _timer.Tick += (_, _) => OnTimerTick();

        window.PreviewMouseMove += OnWindowMouseMove;
        window.PreviewMouseLeftButtonUp += OnWindowMouseUp;
        window.PreviewKeyDown += OnWindowKeyDown;
        window.LostMouseCapture += OnLostMouseCapture;
    }

    /// <summary>重建一个区的轨道后重新绑定按钮；250ms 重建后忽略假 MouseEnter。</summary>
    public void Bind(FrameworkElement railHost, List<Button> bars, Button addButton, long nowMs)
    {
        ClearDragVisuals();
        _railHost = railHost;
        _bars = bars;
        _addButton = addButton;
        _state.Reset(nowMs);
        _timer.Stop();

        for (int i = 0; i < bars.Count; i++)
        {
            int index = i;
            Button bar = bars[i];
            bar.MouseEnter += (_, _) => OnAnchorEnter(index);
            bar.MouseLeave += (_, _) => OnAnchorLeave(index);
            bar.PreviewMouseLeftButtonDown += (_, e) => OnAnchorDown(index, e);
            bar.PreviewKeyDown += (_, e) => OnRailKeyDown(e, () =>
            {
                if (Blocked()) return;
                _state.Activate(index, Now());
                ApplyVisuals();
                SyncTimer();
            });
            bar.Click += (_, _) => OnAnchorClick(index);
        }

        if (addButton != null)
        {
            addButton.MouseEnter += (_, _) => OnAddEnter();
            addButton.MouseLeave += (_, _) => OnAddLeave();
            addButton.PreviewMouseLeftButtonDown += OnAddDown;
            addButton.PreviewKeyDown += (_, e) => OnRailKeyDown(e, () =>
            {
                if (Blocked()) return;
                _state.ActivatePlus(Now());
                ApplyVisuals();
                SyncTimer();
            });
            addButton.Click += (_, _) => OnAddClick();
        }

        ApplyVisuals();
    }

    /// <summary>轨道被隐藏（搜索态 / 空分组）：停表、清悬停与引用。</summary>
    public void Detach(long nowMs)
    {
        if (_ownsMouse) CancelSession(nowMs);
        _state.Reset(nowMs);
        _timer.Stop();
        ClearDragVisuals();
        _railHost = null;
        _bars = new List<Button>();
        _addButton = null;
    }

    /// <summary>面板收起 / 切到别的页 / 拖动磁贴开始：取消轨道会话并进入重建宽限。</summary>
    public void CancelAll(long nowMs)
    {
        CancelSession(nowMs);
        _state.Reset(nowMs);
        _timer.Stop();
        ApplyVisuals();
    }

    private static long Now() => Environment.TickCount64;

    private void OnTimerTick()
    {
        _state.Tick(Now());
        ApplyVisuals();
        if (!_state.NeedsTick) _timer.Stop();
    }

    private void SyncTimer()
    {
        if (_state.NeedsTick)
        {
            if (!_timer.IsEnabled) _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private bool Blocked() => IsBlocked?.Invoke() == true;

    private void OnAnchorEnter(int index)
    {
        if (Blocked()) return;
        if (!_state.PointerEnter(index, Now())) return;
        ApplyVisuals();
        SyncTimer();
    }

    private void OnAnchorLeave(int index)
    {
        _state.PointerLeave(index, Now());
        ApplyVisuals();
        SyncTimer();
    }

    private void OnAnchorDown(int index, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Blocked()) return;
        long now = Now();

        if (IsTouch(e))
        {
            _state.TouchTap(index, now);
            ApplyVisuals();
            SyncTimer();
            e.Handled = true;
            return;
        }

        Point p = e.GetPosition(_window);
        bool handleVisible = _state.GripVisible && _state.IntentActive
                             && _state.IntentIndex == index && !_state.InLeaveGrace;
        _state.PointerDown(index, p, handleVisible, now);
        if (_window.CaptureMouse()) _ownsMouse = true;
        else
        {
            _state.EndDrag();
            _state.Reset(now);
        }

        ApplyVisuals();
        SyncTimer();
        e.Handled = true;
    }

    private void OnAnchorClick(int index)
    {
        if (Blocked()) return;
        if (_state.IsDragging || _state.HasPress || _state.HasPlusPress) return;
        _state.Activate(index, Now());
        ApplyVisuals();
        SyncTimer();
    }

    private void OnAddEnter()
    {
        if (Blocked()) return;
        if (!_state.PlusEnter(Now())) return;
        ApplyVisuals();
        SyncTimer();
    }

    private void OnAddLeave()
    {
        _state.PlusLeave(Now());
        ApplyVisuals();
        SyncTimer();
    }

    private void OnAddDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Blocked()) return;
        long now = Now();

        if (IsTouch(e))
        {
            _state.ActivatePlus(now);
            ApplyVisuals();
            SyncTimer();
            e.Handled = true;
            return;
        }

        _state.PlusDown(e.GetPosition(_window), now);
        if (_window.CaptureMouse()) _ownsMouse = true;
        else _state.Reset(now);
        ApplyVisuals();
        SyncTimer();
        e.Handled = true;
    }

    private void OnAddClick()
    {
        if (Blocked()) return;
        if (_state.IsDragging || _state.HasPress || _state.HasPlusPress) return;
        _state.ActivatePlus(Now());
        ApplyVisuals();
        SyncTimer();
    }

    private static bool IsTouch(MouseButtonEventArgs e) =>
        e.StylusDevice != null || e.Device is TouchDevice;

    private static void OnRailKeyDown(KeyEventArgs e, Action activate)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space) return;
        activate();
        e.Handled = true;
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (!_ownsMouse) return;
        if (e.LeftButton != MouseButtonState.Pressed) return;

        Point p = e.GetPosition(_window);
        if (_state.IsDragging)
        {
            UpdateRailDrag(p);
            e.Handled = true;
            return;
        }

        if (_state.HasPress)
        {
            if (_state.PointerDragMove(p))
            {
                BeginRailDrag();
                UpdateRailDrag(p);
            }
            e.Handled = true;
            return;
        }

        if (_state.HasPlusPress) e.Handled = true;
    }

    private void OnWindowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_ownsMouse || e.ChangedButton != MouseButton.Left) return;
        long now = Now();
        Point p = e.GetPosition(_window);

        if (_state.IsDragging)
        {
            int from = _state.DragIndex;
            if (_railHost != null && DragFx.BoundsInWindow(_railHost, _window) is { } host && host.Contains(p))
                UpdateRailDrag(p);
            else
            {
                _dropInside = false;
                _dropValid = false;
            }

            bool commit = _dropInside && _dropValid && _drop.Changed && from >= 0;
            int to = _drop.FinalIndex;

            _state.EndDrag();
            RestoreDragSource();
            ClearIndicator();
            ReleaseOwnedCapture();
            if (commit) MoveGroup?.Invoke(from, to);
            else _state.Reset(now);

            ApplyVisuals();
            SyncTimer();
            e.Handled = true;
            return;
        }

        if (_state.HasPress)
        {
            int index = _state.PressIndex;
            bool inside = index >= 0 && index < _bars.Count
                && DragFx.BoundsInWindow(_bars[index], _window) is { } rect && rect.Contains(p);
            ReleaseOwnedCapture();
            _state.PointerUp(p, inside, now);
            ApplyVisuals();
            SyncTimer();
            e.Handled = true;
            return;
        }

        if (_state.HasPlusPress)
        {
            bool inside = _addButton != null
                && DragFx.BoundsInWindow(_addButton, _window) is { } rect && rect.Contains(p);
            ReleaseOwnedCapture();
            _state.PlusUp(p, inside, now);
            ApplyVisuals();
            SyncTimer();
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (!_ownsMouse && !_state.IsDragging && !_state.HasPress && !_state.HasPlusPress) return;
        CancelSession(Now());
        e.Handled = true;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_ownsMouse) return;
        _ownsMouse = false;
        _state.EndDrag();
        RestoreDragSource();
        ClearIndicator();
        _state.Reset(Now());
        _timer.Stop();
        ApplyVisuals();
    }

    private void CancelSession(long nowMs)
    {
        bool had = _ownsMouse || _state.IsDragging || _state.HasPress || _state.HasPlusPress;
        _state.EndDrag();
        RestoreDragSource();
        ClearIndicator();
        ReleaseOwnedCapture();
        if (had) _state.Reset(nowMs);
        _timer.Stop();
        ApplyVisuals();
    }

    private void ReleaseOwnedCapture()
    {
        bool owned = _ownsMouse;
        _ownsMouse = false;
        if (owned && _window.IsMouseCaptured) _window.ReleaseMouseCapture();
    }

    private void BeginRailDrag()
    {
        int index = _state.DragIndex;
        if (index < 0 || index >= _bars.Count)
        {
            CancelSession(Now());
            return;
        }
        _dragSource = _bars[index];
        _dragSource.Opacity = 0.35;
        _dropInside = false;
        _dropValid = false;
        EnsureIndicator();
        ApplyVisuals();
    }

    private void UpdateRailDrag(Point p)
    {
        if (_railHost == null || _dragSource == null
            || DragFx.BoundsInWindow(_railHost, _window) is not { } host || !host.Contains(p))
        {
            _dropInside = false;
            _dropValid = false;
            HideIndicator();
            return;
        }

        _dropInside = true;
        var windowRects = new List<Rect>(_bars.Count);
        var layerRects = new List<Rect>(_bars.Count);
        foreach (Button bar in _bars)
        {
            if (DragFx.BoundsInWindow(bar, _window) is not { } wr
                || DragFx.BoundsIn(bar, _layer, _window) is not { } lr)
            {
                _dropValid = false;
                HideIndicator();
                return;
            }
            windowRects.Add(wr);
            layerRects.Add(lr);
        }

        if (windowRects.Count != _bars.Count || _state.DragIndex < 0 || _state.DragIndex >= windowRects.Count)
        {
            _dropValid = false;
            HideIndicator();
            return;
        }

        _drop = PanelDragLayout.GroupDrop(windowRects, _state.DragIndex, p);
        _dropValid = true;
        ShowIndicator(layerRects, _drop.Boundary);
    }

    private void EnsureIndicator()
    {
        if (_indicator != null) return;
        _indicator = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Background = Application.Current?.TryFindResource("PrimaryBrush") as Brush ?? Brushes.SteelBlue,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _layer.Children.Add(_indicator);
    }

    private void ShowIndicator(List<Rect> rects, int boundary)
    {
        if (_indicator == null || rects.Count == 0) return;

        double width = Math.Min(20, rects[0].Width);
        Rect anchor = boundary <= 0 ? rects[0]
            : boundary >= rects.Count ? rects[^1]
            : rects[boundary];
        double y;
        if (boundary <= 0)
            y = anchor.Top - 2;
        else if (boundary >= rects.Count)
            y = anchor.Bottom + 1;
        else
            y = (rects[boundary - 1].Bottom + anchor.Top) / 2 - 1;

        // 指示线统一按轨道中轴对齐；槽位固定 24×14，横向不随时间抖动。
        double centerX = rects[0].Left + rects[0].Width / 2;
        Canvas.SetLeft(_indicator, centerX - width / 2);
        Canvas.SetTop(_indicator, y);
        _indicator.Width = Math.Max(8, width);
        _indicator.Visibility = Visibility.Visible;
    }

    private void HideIndicator()
    {
        if (_indicator != null) _indicator.Visibility = Visibility.Collapsed;
    }

    private void RestoreDragSource()
    {
        if (_dragSource != null) _dragSource.Opacity = 1;
        _dragSource = null;
    }

    private void ClearIndicator()
    {
        if (_indicator != null)
        {
            _layer.Children.Remove(_indicator);
            _indicator = null;
        }
        _dropInside = false;
        _dropValid = false;
    }

    private void ClearDragVisuals()
    {
        RestoreDragSource();
        ClearIndicator();
    }

    private void ApplyVisuals()
    {
        bool dragging = _state.IsDragging;
        for (int i = 0; i < _bars.Count; i++)
        {
            bool grip = !dragging && _state.GripVisible && _state.GripIndex == i;
            RailVisual.SetIsGrip(_bars[i], grip);
        }
        if (_addButton != null)
            RailVisual.SetIsHot(_addButton, !dragging && _state.PlusHot);
    }
}
