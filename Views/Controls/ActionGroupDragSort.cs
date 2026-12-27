using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LTools.Views.Controls;

/// <summary>
/// 动作组管理页的纵向拖动排序（左侧动作组列表 / 右侧成员列表共用）：
/// 只从行里的拖动柄（<c>Tag="DragGrip"</c>）起拖，4px 阈值、幽灵、主色插入线、Esc 取消由 <see cref="DragSortBase"/> 统一处理。
/// </summary>
internal sealed class ActionGroupDragSort : DragSortBase
{
    private readonly StackPanel _list;
    private readonly Func<int, int, bool> _move;

    private FrameworkElement? _source;
    private Border? _indicator;
    private List<FrameworkElement>? _rows;
    private int _fromIndex;
    private int _toIndex;
    private bool _hasDrop;

    /// <summary>本次拖动成功提交了模型改动（<see cref="Finished"/> 里据此刷新界面）。</summary>
    public bool LastCommitChanged { get; private set; }

    public ActionGroupDragSort(Window window, Canvas layer, StackPanel list, Func<int, int, bool> move)
        : base(window, layer)
    {
        _list = list;
        _move = move;
        _list.PreviewMouseLeftButtonDown += OnRowMouseDown;
    }

    private void OnRowMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        if (IsActive) return;
        if (AllowDrag?.Invoke() == false) return;

        FrameworkElement? row = FindRow(e.OriginalSource as DependencyObject);
        if (row == null || !HasGripSource(e.OriginalSource as DependencyObject, row)) return;

        _source = row;
        _hasDrop = false;
        _rows = null;
        _fromIndex = -1;
        _toIndex = -1;
        LastCommitChanged = false;
        Arm(e.GetPosition(Window));
    }

    protected override bool TryStartDrag(Point p)
    {
        if (_source == null || !_source.IsVisible || !_list.Children.Contains(_source)) return false;
        List<FrameworkElement> rows = VisibleRows();
        int from = rows.IndexOf(_source);
        if (from < 0 || rows.Count < 2) return false;

        _fromIndex = from;
        _rows = rows;
        Visuals.ShowGhost(_source, p);
        _source.Opacity = 0.35;
        UpdateIndicator(p);
        return true;
    }

    protected override void UpdateDragCore(Point p) => UpdateIndicator(p);

    protected override void CommitDragCore()
    {
        if (!_hasDrop || _rows == null || _fromIndex < 0) return;
        int from = _fromIndex;
        int to = _toIndex;
        if (from == to) return;
        if (_move(from, to))
        {
            LastCommitChanged = true;
        }
    }

    protected override void CleanupDragCore()
    {
        if (_source != null) _source.Opacity = 1;
        if (_indicator != null) Layer.Children.Remove(_indicator);
        _indicator = null;
        _source = null;
        _rows = null;
        _hasDrop = false;
    }

    protected override void ClearPendingCore()
    {
        _source = null;
        _rows = null;
        _hasDrop = false;
    }

    private void UpdateIndicator(Point p)
    {
        if (_rows == null || _source == null || _rows.Count == 0)
        {
            _hasDrop = false;
            HideIndicator();
            return;
        }

        var rects = new List<Rect>(_rows.Count);
        foreach (FrameworkElement row in _rows)
        {
            if (DragFx.BoundsInWindow(row, Window) is not { } rect)
            {
                _hasDrop = false;
                HideIndicator();
                return;
            }
            rects.Add(rect);
        }

        SceneOrderDrop drop = PanelDragLayout.SceneOrderDrop(rects, _fromIndex, p, horizontal: false);
        _toIndex = drop.FinalIndex;
        _hasDrop = drop.Changed;
        if (drop.Changed) ShowIndicator(drop.Boundary);
        else HideIndicator();
    }

    private List<FrameworkElement> VisibleRows()
    {
        var rows = new List<FrameworkElement>();
        foreach (UIElement child in _list.Children)
        {
            if (child is FrameworkElement { IsVisible: true } row && !string.IsNullOrEmpty(row.Tag as string))
                rows.Add(row);
        }
        return rows;
    }

    private FrameworkElement? FindRow(DependencyObject? source)
    {
        for (DependencyObject? node = source; node != null && !ReferenceEquals(node, _list);
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement row && _list.Children.Contains(row) && row.Tag is string key && key.Length > 0)
                return row;
        }
        return null;
    }

    private static bool HasGripSource(DependencyObject? source, FrameworkElement row)
    {
        for (DependencyObject? node = source; node != null && !ReferenceEquals(node, row);
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && string.Equals(element.Tag as string, "DragGrip", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void ShowIndicator(int boundary)
    {
        if (_rows == null || _rows.Count == 0) return;
        if (_indicator == null)
        {
            _indicator = new Border
            {
                Height = 2,
                CornerRadius = new CornerRadius(1),
                Background = Application.Current?.TryFindResource("PrimaryBrush") as Brush ?? Brushes.SteelBlue,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Layer.Children.Add(_indicator);
        }

        int anchorIndex = boundary <= 0 ? 0 : boundary >= _rows.Count ? _rows.Count - 1 : boundary;
        if (DragFx.BoundsIn(_rows[anchorIndex], Layer, Window) is not { } anchor)
        {
            HideIndicator();
            return;
        }

        double y;
        if (boundary <= 0)
        {
            y = anchor.Top - 2;
        }
        else if (boundary >= _rows.Count)
        {
            y = anchor.Bottom + 1;
        }
        else if (DragFx.BoundsIn(_rows[boundary - 1], Layer, Window) is { } previous)
        {
            y = (previous.Bottom + anchor.Top) / 2 - 1;
        }
        else
        {
            y = anchor.Top - 2;
        }

        Canvas.SetLeft(_indicator, anchor.Left);
        Canvas.SetTop(_indicator, y);
        _indicator.Width = Math.Max(1, anchor.Width);
        _indicator.Visibility = Visibility.Visible;
    }

    private void HideIndicator()
    {
        if (_indicator != null) _indicator.Visibility = Visibility.Collapsed;
    }
}
