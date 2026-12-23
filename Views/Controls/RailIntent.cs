using System;
using System.Windows;

namespace LTools.Views.Controls;

/// <summary>分组轨道按钮的视觉状态（XAML 触发器用）：竖点手柄 / 加号悬停底。</summary>
public static class RailVisual
{
    public static readonly DependencyProperty IsGripProperty = DependencyProperty.RegisterAttached(
        "IsGrip", typeof(bool), typeof(RailVisual), new FrameworkPropertyMetadata(false));

    public static bool GetIsGrip(DependencyObject d) => (bool)d.GetValue(IsGripProperty);

    public static void SetIsGrip(DependencyObject d, bool value) => d.SetValue(IsGripProperty, value);

    public static readonly DependencyProperty IsHotProperty = DependencyProperty.RegisterAttached(
        "IsHot", typeof(bool), typeof(RailVisual), new FrameworkPropertyMetadata(false));

    public static bool GetIsHot(DependencyObject d) => (bool)d.GetValue(IsHotProperty);

    public static void SetIsHot(DependencyObject d, bool value) => d.SetValue(IsHotProperty, value);
}

/// <summary>
/// 超级面板左缘分组轨道的防误触状态机（纯逻辑，<c>--selftest</c> 直接断言）：
/// 悬停停留 200ms 才生效（一次停留只请求一次滚动）、快速划过无副作用、离开 120ms 宽限收回手柄、
/// 只有已过 intent 且手柄可见后按下再移动 ≥5px 才起拖、加号点击 250ms 去抖且悬停不建组、
/// 重建后 250ms 忽略假 MouseEnter。
/// </summary>
internal sealed class RailHoverState
{
    public const int HoverIntentMs = 200;
    public const int DragStartPx = 5;
    public const int LeaveGraceMs = 120;
    public const int PlusDebounceMs = 250;
    public const int RailRebuildGuardMs = 250;

    /// <summary>悬停意图达成：请求把对应分组滚到顶（每次停留只发一次）。</summary>
    public Action<int>? ScrollRequested { get; set; }

    /// <summary>按下后越过拖动阈值：开始拖动对应分组锚点。</summary>
    public Action<int>? DragStarted { get; set; }

    /// <summary>加号点击（通过去抖）：请求新建分组。</summary>
    public Action? CreateGroupRequested { get; set; }

    private long _ignoreUntilMs;

    private int _pendingIndex = -1;
    private long _enterAtMs;
    private bool _intentActive;
    private int _intentIndex = -1;
    private bool _gripVisible;
    private bool _leaveGrace;
    private long _leaveGraceUntilMs;

    private bool _pressActive;
    private int _pressIndex = -1;
    private Point _pressOrigin;
    private bool _pressEligible;

    private bool _dragging;
    private int _dragIndex = -1;

    private bool _plusPending;
    private long _plusEnterAtMs;
    private bool _plusHot;
    private bool _plusPressActive;
    private long _lastPlusClickMs = long.MinValue / 2;

    public bool IntentActive => _intentActive;
    public int IntentIndex => _intentIndex;
    public bool GripVisible => _gripVisible;
    public int GripIndex => _gripVisible ? _intentIndex : -1;
    public bool InLeaveGrace => _leaveGrace;
    public int PendingIndex => _pendingIndex;
    public bool PlusHot => _plusHot;
    public bool HasPress => _pressActive;
    public int PressIndex => _pressIndex;
    public bool HasPlusPress => _plusPressActive;
    public bool IsDragging => _dragging;
    public int DragIndex => _dragIndex;

    /// <summary>还有需要按帧驱动的状态（悬停计时 / 离开宽限 / 加号悬停计时）。</summary>
    public bool NeedsTick => _pendingIndex >= 0 || _leaveGrace || _plusPending;

    /// <summary>重建 / 收起：停掉一切临时状态，并在接下来 250ms 内忽略假 MouseEnter。保留加号去抖时间。</summary>
    public void Reset(long nowMs)
    {
        _pendingIndex = -1;
        _enterAtMs = 0;
        _intentActive = false;
        _intentIndex = -1;
        _gripVisible = false;
        _leaveGrace = false;
        _leaveGraceUntilMs = 0;
        _pressActive = false;
        _pressIndex = -1;
        _pressEligible = false;
        _dragging = false;
        _dragIndex = -1;
        _plusPending = false;
        _plusEnterAtMs = 0;
        _plusHot = false;
        _plusPressActive = false;
        _ignoreUntilMs = nowMs + RailRebuildGuardMs;
    }

    /// <summary>指针进入第 <paramref name="anchorIndex"/> 个锚点：只开始计时，不滚动、不显示手柄。</summary>
    public bool PointerEnter(int anchorIndex, long nowMs)
    {
        if (anchorIndex < 0 || _dragging || _pressActive || _plusPressActive) return false;
        if (nowMs < _ignoreUntilMs) return false;

        _plusPending = false;
        _plusHot = false;

        if (_intentActive && _intentIndex == anchorIndex && !_leaveGrace)
            return false;

        if (_leaveGrace || (_intentActive && _intentIndex != anchorIndex))
        {
            _leaveGrace = false;
            _leaveGraceUntilMs = 0;
            _gripVisible = false;
            _intentActive = false;
            _intentIndex = -1;
        }

        if (_pendingIndex == anchorIndex) return true;
        _pendingIndex = anchorIndex;
        _enterAtMs = nowMs;
        return true;
    }

    /// <summary>指针离开锚点：未到 intent 直接取消；已达 intent 进入 120ms 手柄宽限。</summary>
    public void PointerLeave(int anchorIndex, long nowMs)
    {
        if (anchorIndex < 0 || _dragging || _pressActive || _plusPressActive) return;

        if (_pendingIndex == anchorIndex)
        {
            _pendingIndex = -1;
            _enterAtMs = 0;
            return;
        }

        if (_intentActive && _intentIndex == anchorIndex)
        {
            _pendingIndex = -1;
            _leaveGrace = true;
            _leaveGraceUntilMs = nowMs + LeaveGraceMs;
        }
    }

    /// <summary>推进计时：到点发一次滚动 / 显示手柄 / 加号 hover 底；离开宽限到期只收手柄。</summary>
    public bool Tick(long nowMs)
    {
        bool changed = false;

        if (_pendingIndex >= 0 && nowMs - _enterAtMs >= HoverIntentMs)
        {
            int index = _pendingIndex;
            _pendingIndex = -1;
            _enterAtMs = 0;
            _intentActive = true;
            _intentIndex = index;
            _gripVisible = true;
            _leaveGrace = false;
            changed = true;
            ScrollRequested?.Invoke(index);
        }

        if (_leaveGrace && nowMs >= _leaveGraceUntilMs)
        {
            _leaveGrace = false;
            _leaveGraceUntilMs = 0;
            _gripVisible = false;
            _intentActive = false;
            _intentIndex = -1;
            changed = true;
        }

        if (_plusPending && nowMs - _plusEnterAtMs >= HoverIntentMs)
        {
            _plusPending = false;
            _plusHot = true;
            changed = true;
        }

        return changed;
    }

    /// <summary>在锚点上按下：记录按下点；未过 intent 按下时即使移动也不允许起拖。</summary>
    public void PointerDown(int anchorIndex, Point point, bool handleVisible, long nowMs)
    {
        if (_dragging || _plusPressActive) return;

        _plusPending = false;
        _plusHot = false;
        _pendingIndex = -1;
        _enterAtMs = 0;
        _leaveGrace = false;
        _leaveGraceUntilMs = 0;

        if (!handleVisible && _gripVisible)
        {
            _gripVisible = false;
            _intentActive = false;
            _intentIndex = -1;
        }

        _pressActive = true;
        _pressIndex = anchorIndex;
        _pressOrigin = point;
        _pressEligible = handleVisible && _intentActive && _intentIndex == anchorIndex && _gripVisible;
    }

    /// <summary>按住后移动：仅当按下时已过 intent 且手柄可见，累计位移 ≥5px 才起拖一次。</summary>
    public bool PointerDragMove(Point point)
    {
        if (!_pressActive || !_pressEligible || _dragging) return false;

        double dx = point.X - _pressOrigin.X;
        double dy = point.Y - _pressOrigin.Y;
        if (dx * dx + dy * dy < DragStartPx * DragStartPx) return false;

        _dragging = true;
        _dragIndex = _pressIndex;
        _pressActive = false;
        _pressIndex = -1;
        _pressEligible = false;
        _pendingIndex = -1;
        _plusPending = false;
        _plusHot = false;
        DragStarted?.Invoke(_dragIndex);
        return true;
    }

    /// <summary>未形成拖动的松手：在锚点内按点击立即滚动（不等 200ms），移出锚点则取消。</summary>
    public bool PointerUp(Point point, bool inside, long nowMs)
    {
        if (_dragging || !_pressActive) return false;

        int index = _pressIndex;
        _pressActive = false;
        _pressIndex = -1;
        _pressEligible = false;
        if (!inside || index < 0) return false;

        ScrollRequested?.Invoke(index);
        return true;
    }

    /// <summary>拖动结束（提交或取消）：清掉拖动标记（是否重建 guard 由调用方 Reset 决定）。</summary>
    public void EndDrag()
    {
        _dragging = false;
        _dragIndex = -1;
        _pressActive = false;
        _pressIndex = -1;
        _pressEligible = false;
    }

    /// <summary>键盘 / 触摸 / 点击直达：不等 hover-intent，立即请求滚动。</summary>
    public void Activate(int anchorIndex, long nowMs)
    {
        if (anchorIndex < 0 || _dragging) return;
        _pendingIndex = -1;
        _enterAtMs = 0;
        _plusPending = false;
        _plusHot = false;
        ScrollRequested?.Invoke(anchorIndex);
    }

    /// <summary>触摸点按立即滚动（与键盘 / 点击同一口径，不进拖拽）。</summary>
    public void TouchTap(int anchorIndex, long nowMs) => Activate(anchorIndex, nowMs);

    /// <summary>加号悬停开始：只计时，不建组。</summary>
    public bool PlusEnter(long nowMs)
    {
        if (_dragging || _pressActive || nowMs < _ignoreUntilMs) return false;
        _plusPending = true;
        _plusEnterAtMs = nowMs;
        _plusHot = false;
        return true;
    }

    /// <summary>加号离开：hover 底收起；悬停计时取消。</summary>
    public void PlusLeave(long nowMs)
    {
        _plusPending = false;
        _plusEnterAtMs = 0;
        _plusHot = false;
    }

    public void PlusDown(Point point, long nowMs)
    {
        if (_dragging || _pressActive) return;
        _pendingIndex = -1;
        _enterAtMs = 0;
        _plusPending = false;
        _plusHot = false;
        _plusPressActive = true;
    }

    /// <summary>加号松开：同一命中框内才响应，250ms 去抖内只建一个；移出加号不建。</summary>
    public bool PlusUp(Point point, bool inside, long nowMs)
    {
        if (!_plusPressActive) return false;
        _plusPressActive = false;
        if (!inside) return false;
        return TryFirePlus(nowMs);
    }

    /// <summary>键盘 / 触摸点按加号：立即（仍受 250ms 去抖约束），不等待悬停。</summary>
    public bool ActivatePlus(long nowMs)
    {
        if (_dragging) return false;
        _plusPending = false;
        _plusPressActive = false;
        _plusHot = false;
        return TryFirePlus(nowMs);
    }

    private bool TryFirePlus(long nowMs)
    {
        if (nowMs - _lastPlusClickMs < PlusDebounceMs) return false;
        _lastPlusClickMs = nowMs;
        CreateGroupRequested?.Invoke();
        return true;
    }
}
