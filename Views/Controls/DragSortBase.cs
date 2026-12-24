using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LTools.Views.Controls;

/// <summary>
/// 面板管理的两种拖动（磁贴 / 分组卡片）共用的输入会话：
/// 4px 起拖、幽灵跟随、鼠标捕获、Esc 取消、拖拽中滚轮 + 边缘自动滚动、结束统一清理。
/// 子类只负责自己的几何与落位 / 提交。
/// </summary>
internal abstract class DragSortBase
{
    private const double DragThreshold = 4;

    private readonly DragAutoScroll _autoScroll;
    private Point _origin;
    private bool _pending;
    private bool _dragging;
    private bool _finishing;

    protected Window Window { get; }
    protected Canvas Layer { get; }
    protected DragVisuals Visuals { get; }
    protected Point LastPoint { get; private set; }

    /// <summary>是否允许开始拖动（例如面板搜索中禁止拖动）。</summary>
    public Func<bool>? AllowDrag { get; set; }

    /// <summary>拖动结束（提交或取消）后调用；调用方应重建可视内容。</summary>
    public Action? Finished { get; set; }

    /// <summary>刚跨过阈值进入拖动（此时幽灵/占位已建好）；调用方用来隐藏不适合当落点的控件。</summary>
    public Action? DragBegan { get; set; }

    /// <summary>按指针位置解析当前要自动滚动 / 滚轮滚动的容器；返回 null 表示不启用。</summary>
    public Func<Point, ScrollViewer?>? AutoScrollHostAt { get; set; }

    /// <summary>自动滚动额外禁区（例如超级面板的场景标签条位于滚动容器上方但在边缘区内）：返回 false 时停止。</summary>
    public Func<Point, bool>? AutoScrollGuard { get; set; }

    public bool IsDragging => _dragging;
    public bool IsPending => _pending;
    public bool IsActive => _pending || _dragging;

    protected DragSortBase(Window window, Canvas layer)
    {
        Window = window;
        Layer = layer;
        Visuals = new DragVisuals(window, layer);
        _autoScroll = new DragAutoScroll(window, OnAutoScrolled);

        window.PreviewMouseMove += OnMouseMove;
        window.PreviewMouseLeftButtonUp += OnMouseUp;
        window.PreviewKeyDown += OnKeyDown;
        window.PreviewMouseWheel += OnMouseWheel;
    }

    /// <summary>按下鼠标后进入待起拖状态（不吞事件，未超过阈值时按钮照常 Click）。</summary>
    protected void Arm(Point origin)
    {
        _origin = origin;
        _pending = true;
        _dragging = false;
    }

    /// <summary>位移超过阈值：准备幽灵 / 占位，返回 false 表示这次不起拖。</summary>
    protected abstract bool TryStartDrag(Point p);

    /// <summary>指针移动 / 自动滚动 / 滚轮滚动后更新落点（窗口坐标）。</summary>
    protected abstract void UpdateDragCore(Point p);

    /// <summary>松手：验证并提交模型改动（取消时不会调用）。</summary>
    protected abstract void CommitDragCore();

    /// <summary>清理本次拖动的视觉 / 计时器 / 引用（提交与取消共用；此时基类状态已复位）。</summary>
    protected abstract void CleanupDragCore();

    /// <summary>未起拖就松开 / 移出时清掉子类的待拖引用。</summary>
    protected virtual void ClearPendingCore() { }

    /// <summary>指针在拖动中移动（未触发重算落点时也算）；子类可用来做跨场景悬停。</summary>
    protected virtual void OnPointerMoved(Point p) { }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsActive) return;

        // 拖动中左键已松开但还没收到 MouseUp：什么都不做，等 MouseUp。
        // （窗口持有鼠标捕获，松手事件一定会送到；在这里抢着提交会重入两次。）
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (!_dragging) ClearPending();
            return;
        }

        Point p = e.GetPosition(Window);
        if (!_dragging)
        {
            if (Math.Abs(p.X - _origin.X) < DragThreshold && Math.Abs(p.Y - _origin.Y) < DragThreshold)
                return;
            if (!TryStartDrag(p))
            {
                ClearPending();
                return;
            }

            _dragging = true;
            _pending = false;
            LastPoint = p;
            DragBegan?.Invoke();
            Window.CaptureMouse();
            Window.UpdateLayout();
            _autoScroll.Begin(AutoScrollHostAt, p, AutoScrollGuard);
        }
        else
        {
            LastPoint = p;
        }

        Visuals.MoveGhost(p);
        UpdateDragCore(p);
        OnPointerMoved(p);
        _autoScroll.Update(p);
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_dragging)
        {
            Commit();
            e.Handled = true;
        }
        else
        {
            ClearPending();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsActive) return;
        Cancel();
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_dragging) return;
        Point p = e.GetPosition(Window);
        LastPoint = p;
        _autoScroll.Update(p);
        if (!_autoScroll.HandleWheel(e.Delta)) return;
        Visuals.MoveGhost(p);
        UpdateDragCore(p);
        OnPointerMoved(p);
        e.Handled = true;
    }

    private void OnAutoScrolled()
    {
        if (!_dragging) return;
        Visuals.MoveGhost(LastPoint);
        UpdateDragCore(LastPoint);
    }

    private void Commit()
    {
        // 收敛保护：Cleanup 里的 ReleaseMouseCapture() 会同步派发挂起的 MouseMove，
        // 重入时不能再提交一次（否则会把后面那个磁贴也挪走）。
        if (_finishing) return;
        _finishing = true;
        try
        {
            CommitDragCore();
            Cleanup();
        }
        finally
        {
            _finishing = false;
        }
    }

    /// <summary>取消拖动（Esc）：不写模型，重建后源元素回到原位。</summary>
    public void Cancel()
    {
        if (!IsActive || _finishing) return;
        _finishing = true;
        try
        {
            Cleanup();
        }
        finally
        {
            _finishing = false;
        }
    }

    private void ClearPending()
    {
        _pending = false;
        ClearPendingCore();
    }

    private void Cleanup()
    {
        // 先落状态再放鼠标捕获：释放捕获会同步重入鼠标事件，那时 IsActive 必须已是 false。
        _pending = false;
        _dragging = false;
        _autoScroll.End();
        CleanupDragCore();
        Window.ReleaseMouseCapture();
        Visuals.End();
        Finished?.Invoke();   // 源元素可能已被摘掉，任何一次拖动结束都要重建
    }
}
