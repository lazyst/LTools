using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>设置页分组拖动经过左侧场景行时的目标场景（键 / 展示名 / 分组列表）。</summary>
internal sealed record GroupSceneDropTarget(string SceneKey, string SceneName, List<PanelGroupDto> Groups);

/// <summary>
/// 面板管理页「拖动分组卡片」：拖手柄起拖，幽灵跟随，同场景内两卡之间画主色插入指示线，
/// 拖到左侧场景行上松手则把整个分组移到该场景 / 通用末尾（只做移动，不做拖拽合并）。
/// </summary>
/// <remarks>
/// 输入 / 捕获 / 自动滚动 / Esc 由 <see cref="DragSortBase"/> 统一处理；
/// 分组卡片仍留在可视树里（只降到半透明），落位提示由覆盖层的指示线负责。
/// 场景行悬停 650ms 切换由调用方订阅 <see cref="PointerMoved"/> 驱动。
/// </remarks>
internal sealed class GroupDragSort : DragSortBase
{
    private readonly FrameworkElement _root;

    private Border? _sourceCard;
    private PanelGroupDto? _sourceGroup;
    private List<PanelGroupDto>? _groups;
    private int _sourceIndex;
    private Border? _indicator;
    private GroupDropResult _drop;
    private bool _hasDrop;

    /// <summary>拖动中指针移动（窗口坐标）；面板管理页用它做左侧场景栏悬停切换。</summary>
    public Action<Point>? PointerMoved { get; set; }

    /// <summary>指针落在左侧场景行上时返回目标场景；松手按目标场景末尾移动。</summary>
    public Func<Point, GroupSceneDropTarget?>? SceneDropTarget { get; set; }

    /// <summary>跨场景 / 跨区域移动成功（分组名，目标场景名）；调用方用来写状态栏。</summary>
    public Action<string, string>? CrossSceneMoved { get; set; }

    public GroupDragSort(Window window, Canvas layer, FrameworkElement root) : base(window, layer)
    {
        _root = root;
    }

    /// <summary>在分组手柄上按下：记录源卡片 / 分组列表并进入待起拖状态。</summary>
    public void Begin(Border card, PanelGroupDto group, List<PanelGroupDto> groups, Point origin)
    {
        if (IsActive) return;
        if (!groups.Contains(group) || !ReferenceEquals(card.Tag, group)) return;

        _sourceCard = card;
        _sourceGroup = group;
        _groups = groups;
        _sourceIndex = groups.IndexOf(group);
        _hasDrop = false;
        _drop = default;
        Arm(origin);
    }

    protected override bool TryStartDrag(Point p)
    {
        if (_sourceCard == null || _sourceGroup == null || _groups == null) return false;
        if (_sourceIndex < 0 || _sourceIndex >= _groups.Count) return false;

        var cards = OrderedCards();
        if (cards == null || !ReferenceEquals(cards[_sourceIndex], _sourceCard)) return false;

        Visuals.ShowGhost(_sourceCard, p);
        _sourceCard.Opacity = 0.35;
        UpdateIndicator(p);
        return true;
    }

    protected override void UpdateDragCore(Point p) => UpdateIndicator(p);

    protected override void OnPointerMoved(Point p) => PointerMoved?.Invoke(p);

    protected override void CommitDragCore()
    {
        if (_groups == null || _sourceGroup == null) return;

        // 指针停在左侧场景行：跨场景 / 跨区域移动整个分组到目标列表末尾（同场景行忽略）。
        GroupSceneDropTarget? cross = SceneDropTarget?.Invoke(LastPoint);
        if (cross != null)
        {
            if (ReferenceEquals(cross.Groups, _groups)) return;
            PanelLibrary.GroupMoveResult result =
                PanelLibrary.MoveGroupToWithInfo(_sourceGroup, _groups, cross.Groups, cross.SceneName);
            if (result.Moved) CrossSceneMoved?.Invoke(result.GroupName, result.TargetSceneName);
            return;
        }

        if (!_hasDrop || !_drop.Changed) return;

        int from = _groups.IndexOf(_sourceGroup);
        if (from < 0) return;
        PanelLibrary.MoveGroup(_groups, from, _drop.FinalIndex);
    }

    /// <summary>
    /// 拖动中左侧场景悬停切换导致右侧详情整表重建后调用：丢掉旧插入指示线与旧落点，
    /// 源分组 / 幽灵 / 鼠标捕获保留；本次释放仍可按左侧场景行跨场景移动。
    /// </summary>
    public void ResetTargetAfterRebuild()
    {
        if (!IsActive) return;
        _hasDrop = false;
        _drop = default;
        HideIndicator();
    }

    protected override void CleanupDragCore()
    {
        if (_sourceCard != null) _sourceCard.Opacity = 1;
        if (_indicator != null) Layer.Children.Remove(_indicator);
        _indicator = null;
        _sourceCard = null;
        _sourceGroup = null;
        _groups = null;
        _hasDrop = false;
        _drop = default;
    }

    protected override void ClearPendingCore()
    {
        _sourceCard = null;
        _sourceGroup = null;
        _groups = null;
        _hasDrop = false;
        _drop = default;
    }

    private void UpdateIndicator(Point p)
    {
        if (_groups == null || _sourceCard == null) return;
        if (IsOutsideRoot(p))
        {
            _hasDrop = false;
            HideIndicator();
            return;
        }

        var cards = OrderedCards();
        if (cards == null || cards.Count != _groups.Count || _sourceIndex < 0 || _sourceIndex >= cards.Count)
        {
            _hasDrop = false;
            HideIndicator();
            return;
        }

        var rects = new List<Rect>(cards.Count);
        foreach (var card in cards)
        {
            if (DragFx.BoundsInWindow(card, Window) is not { } rect)
            {
                _hasDrop = false;
                HideIndicator();
                return;
            }
            rects.Add(rect);
        }

        _drop = PanelDragLayout.GroupDrop(rects, _sourceIndex, p);
        _hasDrop = true;
        ShowIndicator(cards, _drop.Boundary);
    }

    /// <summary>按 <see cref="_groups"/> 的顺序找当前可视树里的卡片；缺一张就返回 null（重建中途不起拖）。</summary>
    private List<Border>? OrderedCards()
    {
        if (_groups == null) return null;
        var map = new Dictionary<PanelGroupDto, Border>();
        foreach (var card in Descendants<Border>(_root))
        {
            if (card.Tag is PanelGroupDto group && card.IsVisible)
                map[group] = card;
        }

        var ordered = new List<Border>(_groups.Count);
        foreach (var group in _groups)
        {
            if (!map.TryGetValue(group, out var card)) return null;
            ordered.Add(card);
        }
        return ordered;
    }

    private void ShowIndicator(List<Border> cards, int boundary)
    {
        if (_indicator == null)
        {
            _indicator = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = Application.Current?.TryFindResource("PrimaryBrush") as Brush ?? Brushes.SteelBlue,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Layer.Children.Add(_indicator);
        }

        Border anchor = boundary <= 0 ? cards[0] : boundary >= cards.Count ? cards[^1] : cards[boundary];
        if (DragFx.BoundsIn(anchor, Layer, Window) is not { } rect)
        {
            HideIndicator();
            return;
        }

        double y;
        if (boundary <= 0)
            y = rect.Top - 4;
        else if (boundary >= cards.Count)
            y = rect.Bottom + 2;
        else if (DragFx.BoundsIn(cards[boundary - 1], Layer, Window) is { } previous)
            y = (previous.Bottom + rect.Top) / 2 - 1.5;
        else
            y = rect.Top - 4;

        Canvas.SetLeft(_indicator, rect.Left);
        Canvas.SetTop(_indicator, y);
        _indicator.Width = Math.Max(1, rect.Width);
        _indicator.Visibility = Visibility.Visible;
    }

    private void HideIndicator()
    {
        if (_indicator != null) _indicator.Visibility = Visibility.Collapsed;
    }

    private bool IsOutsideRoot(Point p)
    {
        try
        {
            var topLeft = _root.TransformToAncestor(Window).Transform(new Point(0, 0));
            var rect = new Rect(topLeft, _root.RenderSize);
            rect.Inflate(12, 12);
            return !rect.Contains(p);
        }
        catch (InvalidOperationException) { return true; }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
