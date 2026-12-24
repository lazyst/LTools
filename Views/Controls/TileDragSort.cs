using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>面板磁贴引用（面板 / 面板管理共用）。</summary>
internal sealed class PanelTileRef
{
    public PanelGroupDto Group { get; init; } = null!;
    public int Index { get; init; }
    public required string ActionId { get; init; }
}

/// <summary>
/// 磁贴拖动排序（照 Quicker 面板）：位移超过 4px 才进入拖动；源磁贴变成虚线占位，
/// 快照幽灵居中跟随光标；光标移到哪个槽位就实时把占位插到那里，其余磁贴做 220ms 让位动画；
/// 松手提交（同组重排 / 跨组 / 跨场景 / 跨区域移动），Esc 取消并还原。
/// </summary>
/// <remarks>
/// <para>
/// 纯视觉重排：拖动期间只移动 <see cref="Panel.Children"/> 里的占位，不写模型；
/// 松手时按占位所在分组与位置调用 <see cref="PanelLibrary.MoveAction"/>，然后由调用方重建磁贴
/// （源磁贴拖动开始时就被摘掉，必须重建才能恢复）。
/// </para>
/// <para>
/// 输入会话（4px 阈值 / 捕获 / 滚轮 / 自动滚动 / Esc）来自 <see cref="DragSortBase"/>；
/// 面板管理页把右侧滚动容器交给 <see cref="DragSortBase.AutoScrollHostAt"/>，
/// 跨场景悬停切换由调用方订阅 <see cref="PointerMoved"/> 驱动。
/// 多个落点根容器（超级面板的全局区 + 上下文区）可同时传入：占位可插到任一区的磁贴网格。
/// </para>
/// </remarks>
internal sealed class TileDragSort : DragSortBase
{
    private const double DeadZone = 10;

    private readonly FrameworkElement[] _roots;

    private Button? _source;
    private PanelTileRef? _sourceRef;
    private PanelGroupDto? _sourceGroup;
    private int _sourceIndex;
    private double _holeWidth = 1;
    private double _holeHeight = 1;

    private Rectangle? _hole;
    private TileGridPanel? _holePanel;
    private bool _overNothing;

    /// <summary>
    /// 幽灵内容工厂：给磁贴生成「和原磁贴一样的内容」，幽灵直接用它而不是栅格化快照
    /// （个别环境下快照会得到空白图）。返回 null 时退回快照。
    /// </summary>
    public Func<PanelTileRef, FrameworkElement?>? GhostBody { get; set; }

    /// <summary>拖动中指针移动（窗口坐标）；面板管理页用它做左侧场景栏悬停切换。</summary>
    public Action<Point>? PointerMoved { get; set; }

    /// <summary>
    /// 指针落在场景标签 / 场景行上时的直接落点：返回 OnTarget=true 则直接按 Group 落到其末尾
    /// （Group 为 null / 源场景时 no-op 取消，不再使用旧占位）；返回 None 时按网格占位正常提交。
    /// 面板管理页与超级面板共用这一份判定。
    /// </summary>
    public Func<Point, SceneDropTargetResult>? SceneDropTarget { get; set; }

    public TileDragSort(Window window, Canvas layer, params FrameworkElement[] roots) : base(window, layer)
    {
        if (roots == null || roots.Length == 0)
            throw new ArgumentException("磁贴拖动至少需要一个落点根容器。", nameof(roots));
        _roots = roots.Where(r => r != null).ToArray();
        if (_roots.Length == 0)
            throw new ArgumentException("磁贴拖动至少需要一个落点根容器。", nameof(roots));
    }

    /// <summary>给一个可拖动磁贴挂上按下处理（不吞事件，未拖动时按钮照常触发 Click）。</summary>
    public void Attach(Button tile)
    {
        tile.PreviewMouseLeftButtonDown += OnTileMouseDown;
    }

    // ============ 输入 ============

    private void OnTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not Button tile || tile.Tag is not PanelTileRef r) return;
        if (AllowDrag?.Invoke() == false) return;
        if (IsActive) return;

        _source = tile;
        _sourceRef = r;
        _sourceGroup = r.Group;
        _sourceIndex = r.Index;
        Arm(e.GetPosition(Window));
        // 不设 Handled：按住没动时交给 Button 走 Click
    }

    // ============ 拖动 ============

    protected override bool TryStartDrag(Point p)
    {
        if (_source == null || _sourceRef == null || _sourceGroup == null) return false;
        var panel = VisualTree.FindAncestor<TileGridPanel>(_source);
        if (panel == null)
        {
            ClearPendingCore();
            return false;
        }

        // 快照必须在源磁贴还在可视树里、且未被摘掉之前做
        _holeWidth = Math.Max(1, _source.ActualWidth);
        _holeHeight = Math.Max(1, _source.ActualHeight);
        Visuals.ShowGhost(_source, p, GhostBody?.Invoke(_sourceRef));

        var hole = DragFx.CreateHole();
        hole.Width = _holeWidth;
        hole.Height = _holeHeight;

        int childIndex = panel.Children.IndexOf(_source);
        if (childIndex < 0)
        {
            Visuals.End();
            ClearPendingCore();
            return false;
        }

        panel.Children.Remove(_source);
        panel.Children.Insert(childIndex, hole);
        _hole = hole;
        _holePanel = panel;
        _overNothing = false;
        return true;
    }

    protected override void UpdateDragCore(Point p) => UpdateHole(p);

    protected override void OnPointerMoved(Point p) => PointerMoved?.Invoke(p);

    protected override void CommitDragCore()
    {
        if (_sourceGroup == null) return;

        // 直接落在场景标签 / 场景行上：不论是否还有旧占位，都以标签 / 场景行为准
        // （另一区标签 / 同区非源标签落第一组末尾；源场景或无效场景 no-op）。
        SceneDropTargetResult direct = SceneDropTarget?.Invoke(LastPoint) ?? SceneDropTargetResult.None;
        if (direct.OnTarget)
        {
            if (direct.Group == null || ReferenceEquals(direct.Group, _sourceGroup)) return;
            PanelLibrary.MoveAction(_sourceGroup, _sourceIndex, direct.Group, direct.Group.Actions.Count);
            return;
        }

        bool hasHole = !_overNothing && _hole != null
            && _holePanel?.Tag is PanelGroupDto
            && IsUnderRoots(_holePanel)
            && _holePanel.Children.Contains(_hole);
        if (!hasHole) return;

        var targetGroup = (PanelGroupDto)_holePanel!.Tag;
        int k = _holePanel.Children.IndexOf(_hole!);   // 源磁贴已被摘掉，k = 去掉源后的插入位置
        if (k < 0) return;

        // 同一分组内 k 已经是「去掉源后」的下标；MoveAction 对同组按「源还在列表」的插入语义换算。
        if (ReferenceEquals(targetGroup, _sourceGroup) && k == _sourceIndex) return;

        int to = ReferenceEquals(targetGroup, _sourceGroup)
            ? (k >= _sourceIndex ? k + 1 : k)
            : k;
        PanelLibrary.MoveAction(_sourceGroup, _sourceIndex, targetGroup, to);
    }

    protected override void CleanupDragCore()
    {
        RemoveHole();
        _overNothing = false;
        _source = null;
        _sourceRef = null;
        _sourceGroup = null;
    }

    protected override void ClearPendingCore()
    {
        _source = null;
        _sourceRef = null;
        _sourceGroup = null;
    }

    /// <summary>
    /// 右侧详情整表重建（例如拖动中悬停左侧场景自动切换）后调用：
    /// 旧占位已随旧详情一起摘掉，丢掉旧可视引用；下一次鼠标移动会按新场景的网格重新找槽位。
    /// </summary>
    public void ResetTargetAfterRebuild()
    {
        if (!IsActive) return;
        RemoveHole();
        _overNothing = false;
    }

    private void UpdateHole(Point p)
    {
        if (_hole == null || _holePanel == null
            || !IsUnderRoots(_holePanel)
            || !_holePanel.Children.Contains(_hole))
            RemoveHole();
        else if (IsInDeadZone(p))
            return;

        var target = FindPanel(p);
        if (target == null)
        {
            _overNothing = IsOutsideRoots(p);
            return;
        }

        _overNothing = false;
        int index = InsertIndexAt(target, p);
        if (_hole == null || _holePanel == null)
            InsertHole(target, index);
        else
            MoveHole(target, index);
    }

    private void InsertHole(TileGridPanel target, int index)
    {
        RemoveHole();
        var hole = DragFx.CreateHole();
        hole.Width = _holeWidth;
        hole.Height = _holeHeight;
        index = Math.Clamp(index, 0, target.Children.Count);
        target.Children.Insert(index, hole);
        _hole = hole;
        _holePanel = target;
        Window.UpdateLayout();
    }

    private void MoveHole(TileGridPanel target, int index)
    {
        if (_hole == null || _holePanel == null) return;
        if (ReferenceEquals(target, _holePanel) && index == _holePanel.Children.IndexOf(_hole)) return;

        var affected = new HashSet<TileGridPanel> { _holePanel, target };
        var old = DragFx.CapturePositions(affected.SelectMany(ActionTiles), Window);

        _holePanel.Children.Remove(_hole);
        index = Math.Clamp(index, 0, target.Children.Count);
        target.Children.Insert(index, _hole);

        var sizeTile = ActionTiles(target).FirstOrDefault();
        if (sizeTile != null)
        {
            _hole.Width = Math.Max(1, sizeTile.ActualWidth);
            _hole.Height = Math.Max(1, sizeTile.ActualHeight);
        }

        _holePanel = target;
        Window.UpdateLayout();
        DragFx.AnimateFrom(old, Window);
    }

    private void RemoveHole()
    {
        if (_hole != null && _hole.Parent is Panel parent)
            parent.Children.Remove(_hole);
        _hole = null;
        _holePanel = null;
    }

    private bool IsInDeadZone(Point p)
    {
        if (_hole == null) return false;
        var rect = DragFx.BoundsIn(_hole, Layer, Window);
        if (rect is not { } r) return false;
        // 光标还在源槽位附近 ±10px：不重排，避免抖动
        return p.X >= r.X - DeadZone && p.X <= r.Right + DeadZone
               && p.Y >= r.Y - DeadZone && p.Y <= r.Bottom + DeadZone;
    }

    // ============ 命中 / 槽位 ============

    private TileGridPanel? FindPanel(Point windowPoint)
    {
        var candidates = new List<PanelDropCandidate>();
        var panels = new List<TileGridPanel>();
        foreach (TileGridPanel panel in Panels())
        {
            if (!TryCandidate(panel, out PanelDropCandidate candidate)) continue;
            candidates.Add(candidate);
            panels.Add(panel);
        }

        int index = PanelDragTargets.PickDropGroup(windowPoint, candidates);
        return index >= 0 ? panels[index] : null;
    }

    /// <summary>
    /// 一个网格的落点几何：网格矩形（空分组高度 0 时为空）、向上最近的带 <see cref="PanelGroupDto"/> Tag 的分组块
    /// （面板里是分组块 StackPanel、设置页是分组卡片 Border），以及所在 ScrollViewer 视口。
    /// 网格与分组块都裁到视口：滚出视口的旧分组不能抢另一区的落点。
    /// </summary>
    private bool TryCandidate(TileGridPanel panel, out PanelDropCandidate candidate)
    {
        candidate = default;
        if (!panel.IsVisible || panel.ActualWidth <= 0) return false;
        if (ViewportOf(panel) is not { } zone) return false;

        Rect grid = BoundsClipped(panel, zone) ?? Rect.Empty;

        FrameworkElement blockElement = panel;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(panel); parent != null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is FrameworkElement { Tag: PanelGroupDto } blockParent)
            {
                blockElement = blockParent;
                break;
            }
        }

        Rect block = grid;
        if (!ReferenceEquals(blockElement, panel) && BoundsClipped(blockElement, zone) is { } blockRect)
            block = blockRect;
        if (grid.IsEmpty && block.IsEmpty) return false;

        candidate = new PanelDropCandidate(grid, block, zone);
        return true;
    }

    private Rect? ViewportOf(DependencyObject node)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(node); parent != null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer scroll)
                return DragFx.BoundsInWindow(scroll, Window);
        }
        return null;
    }

    private Rect? BoundsClipped(FrameworkElement element, Rect viewport)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return null;
        try
        {
            var topLeft = element.TransformToAncestor(Window).Transform(new Point(0, 0));
            var rect = new Rect(topLeft, element.RenderSize);
            rect.Intersect(viewport);
            return rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 ? null : rect;
        }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private bool IsUnderRoots(DependencyObject node)
    {
        foreach (var root in _roots)
            if (ReferenceEquals(root, node) || root.IsAncestorOf(node)) return true;
        return false;
    }

    private bool IsOutsideRoots(Point p)
    {
        foreach (var root in _roots)
        {
            if (!root.IsVisible) continue;
            try
            {
                var topLeft = root.TransformToAncestor(Window).Transform(new Point(0, 0));
                var r = new Rect(topLeft, root.RenderSize);
                r.Inflate(12, 12);
                if (r.Contains(p)) return false;
            }
            catch (InvalidOperationException) { /* 根容器已离开可视树：继续看其它根 */ }
            catch (ArgumentException) { }
        }
        return true;
    }

    private IEnumerable<TileGridPanel> Panels()
    {
        foreach (var root in _roots)
        {
            if (!root.IsVisible) continue;
            foreach (var p in Descendants<TileGridPanel>(root)) yield return p;
        }
    }

    private static IEnumerable<Button> ActionTiles(TileGridPanel panel)
        => panel.Children.OfType<Button>().Where(b => b.Tag is PanelTileRef);

    /// <summary>
    /// 光标在目标网格里的插入位置（0..动作磁贴数）。几何本身是 <see cref="TileLayout.InsertIndex"/> 的：
    /// 从资源管理器拖文件进来也用它，两条路必须落同一个下标。
    /// </summary>
    private int InsertIndexAt(TileGridPanel panel, Point windowPoint)
    {
        var tiles = ActionTiles(panel).ToList();
        if (tiles.Count == 0) return 0;

        var pt = Window.TranslatePoint(windowPoint, panel);
        var rects = new List<Rect>(tiles.Count);
        foreach (var t in tiles)
            rects.Add(t.TransformToAncestor(panel).TransformBounds(new Rect(t.RenderSize)));

        return TileLayout.InsertIndex(rects, pt);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var x in Descendants<T>(child)) yield return x;
        }
    }
}
