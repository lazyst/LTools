using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 设置页面板管理的「拖动场景行」：全局场景行 / 上下文根场景行 / 同一父场景的兄弟子场景行可互相重排；
/// 通用行固定不可拖，跨类别行不显示落点且松手 no-op。纵向 2px 主色插入线 + 源行半透明 + 幽灵。
/// </summary>
/// <remarks>
/// 输入 / 4px 阈值 / 捕获 / Esc 由 <see cref="DragSortBase"/> 统一处理；
/// 提交走 <see cref="PanelLibrary.MoveSceneToBoundary"/>（与超级面板场景标签拖动同一口径）。
/// </remarks>
internal sealed class SceneRowDragSort : DragSortBase
{
    private readonly StackPanel _list;

    private Button? _source;
    private PanelSceneDto? _sourceScene;
    private string? _category;
    private Border? _indicator;
    private SceneOrderDrop _drop;
    private bool _hasDrop;
    private List<PanelSceneDto>? _orderedScenes;

    /// <summary>一次有效重排已写盘 / 写模型（调用方提示状态栏并刷新超级面板）。</summary>
    public Action? Moved { get; set; }

    public SceneRowDragSort(Window window, Canvas layer, StackPanel list) : base(window, layer)
    {
        _list = list;
        // 场景行每次重建都会换新按钮：挂在列表上，永远能命中当前行，不用逐行订阅 / 退订。
        _list.PreviewMouseLeftButtonDown += OnRowMouseDown;
    }

    private void OnRowMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        Button? row = FindRowButton(e.OriginalSource as DependencyObject);
        if (row == null) return;
        if (AllowDrag?.Invoke() == false) return;
        if (IsActive) return;

        string key = row.CommandParameter as string ?? "";
        if (string.IsNullOrEmpty(key) || key == PanelManageView.CommonKey) return;
        PanelSceneDto? scene = PanelLibrary.FindScene(key);
        string? category = CategoryOf(scene);
        if (scene == null || category == null) return;

        _source = row;
        _sourceScene = scene;
        _category = category;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
        Arm(e.GetPosition(Window));
    }

    protected override bool TryStartDrag(Point p)
    {
        if (_source == null || _sourceScene == null || _category == null) return false;
        if (!_source.IsVisible || !_list.Children.Contains(_source)) return false;
        if (!string.Equals(CategoryOf(_sourceScene), _category, StringComparison.Ordinal)) return false;

        var rows = CompatibleRows();
        if (rows.Count == 0 || !rows.Any(r => ReferenceEquals(r.Button, _source))) return false;

        Visuals.ShowGhost(_source, p);
        _source.Opacity = 0.35;
        UpdateIndicator(p);
        return true;
    }

    protected override void UpdateDragCore(Point p) => UpdateIndicator(p);

    protected override void CommitDragCore()
    {
        if (!_hasDrop || _sourceScene == null || _orderedScenes == null) return;
        if (!PanelLibrary.MoveSceneToBoundary(_sourceScene, _orderedScenes, _drop.Boundary)) return;
        Moved?.Invoke();
    }

    protected override void CleanupDragCore()
    {
        if (_source != null) _source.Opacity = 1;
        if (_indicator != null) Layer.Children.Remove(_indicator);
        _indicator = null;
        _source = null;
        _sourceScene = null;
        _category = null;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
    }

    protected override void ClearPendingCore()
    {
        _source = null;
        _sourceScene = null;
        _category = null;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
    }

    private void UpdateIndicator(Point p)
    {
        if (_sourceScene == null || _category == null || _source == null) return;

        Button? rowUnder = RowAt(p);
        if (rowUnder == null || !string.Equals(CategoryOf(SceneOfRow(rowUnder)), _category, StringComparison.Ordinal))
        {
            _hasDrop = false;
            _orderedScenes = null;
            HideIndicator();
            return;
        }

        var rows = CompatibleRows();
        int sourceIndex = rows.FindIndex(r => ReferenceEquals(r.Scene, _sourceScene));
        if (sourceIndex < 0)
        {
            _hasDrop = false;
            _orderedScenes = null;
            HideIndicator();
            return;
        }

        var rects = new List<Rect>(rows.Count);
        foreach (var row in rows)
        {
            if (DragFx.BoundsInWindow(row.Button, Window) is not { } rect)
            {
                _hasDrop = false;
                _orderedScenes = null;
                HideIndicator();
                return;
            }
            rects.Add(rect);
        }

        _drop = PanelDragLayout.SceneOrderDrop(rects, sourceIndex, p, horizontal: false);
        _orderedScenes = rows.Select(r => r.Scene).ToList();
        _hasDrop = _drop.Changed;
        if (_drop.Changed) ShowIndicator(rows, _drop.Boundary);
        else HideIndicator();
    }

    private List<(Button Button, PanelSceneDto Scene)> CompatibleRows()
    {
        var result = new List<(Button, PanelSceneDto)>();
        if (_category == null) return result;
        foreach (UIElement child in _list.Children)
        {
            if (child is not Button { IsVisible: true } button) continue;
            PanelSceneDto? scene = SceneOfRow(button);
            if (scene != null && string.Equals(CategoryOf(scene), _category, StringComparison.Ordinal))
                result.Add((button, scene));
        }
        return result;
    }

    private Button? FindRowButton(DependencyObject? source)
    {
        for (DependencyObject? node = source; node != null && !ReferenceEquals(node, _list);
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is Button button && _list.Children.Contains(button)) return button;
        }
        return null;
    }

    private Button? RowAt(Point windowPoint)
    {
        foreach (UIElement child in _list.Children)
        {
            if (child is not Button { IsVisible: true } button) continue;
            if (DragFx.BoundsInWindow(button, Window) is not { } rect) continue;
            rect.Inflate(2, 2);
            if (rect.Contains(windowPoint)) return button;
        }
        return null;
    }

    private static PanelSceneDto? SceneOfRow(Button row)
    {
        string key = row.CommandParameter as string ?? "";
        if (string.IsNullOrEmpty(key) || key == PanelManageView.CommonKey) return null;
        return PanelLibrary.FindScene(key);
    }

    private static string? CategoryOf(PanelSceneDto? scene)
    {
        if (scene == null) return null;
        if (PanelLibrary.Current.Global.Scenes.Contains(scene)) return "global";
        if (!PanelLibrary.Current.Context.Scenes.Contains(scene)) return null;
        return string.IsNullOrEmpty(scene.ParentId) ? "root" : "child:" + scene.ParentId;
    }

    private void ShowIndicator(List<(Button Button, PanelSceneDto Scene)> rows, int boundary)
    {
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

        int anchorIndex = boundary <= 0 ? 0 : boundary >= rows.Count ? rows.Count - 1 : boundary;
        if (DragFx.BoundsIn(rows[anchorIndex].Button, Layer, Window) is not { } anchor)
        {
            HideIndicator();
            return;
        }

        double y;
        if (boundary <= 0)
        {
            y = anchor.Top - 2;
        }
        else if (boundary >= rows.Count)
        {
            y = anchor.Bottom + 1;
        }
        else if (DragFx.BoundsIn(rows[boundary - 1].Button, Layer, Window) is { } previous)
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
