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
/// 超级面板场景标签横向拖动排序：全局标签只和全局标签换序，上下文根标签只在根之间换序；
/// 通用标签固定第一不可拖不可作目标，临时命中的窗口子场景标签既不可拖也不作目标。
/// 视觉：源标签半透明 + 快照幽灵 + 2px 主色竖向插入线；Esc / 拖出标签条取消不写盘。
/// </summary>
internal sealed class SceneTabDragSort : DragSortBase
{
    private readonly StackPanel _globalTabs;
    private readonly StackPanel _contextTabs;
    private readonly ScrollViewer _globalScroll;
    private readonly ScrollViewer _contextScroll;

    private Button? _source;
    private PanelSceneDto? _sourceScene;
    private StackPanel? _tabs;
    private ScrollViewer? _scroll;
    private bool _global;
    private Border? _indicator;
    private SceneOrderDrop _drop;
    private bool _hasDrop;
    private List<PanelSceneDto>? _orderedScenes;

    /// <summary>一次有效重排已写模型 / 写盘（调用方按需刷新）。</summary>
    public Action? Moved { get; set; }

    public SceneTabDragSort(Window window, Canvas layer, StackPanel globalTabs, StackPanel contextTabs,
        ScrollViewer globalScroll, ScrollViewer contextScroll) : base(window, layer)
    {
        _globalTabs = globalTabs;
        _contextTabs = contextTabs;
        _globalScroll = globalScroll;
        _contextScroll = contextScroll;

        // 标签条每次重建都换新按钮：挂在外层 StackPanel 上，未起拖时按钮照常 Click 切场景。
        _globalTabs.PreviewMouseLeftButtonDown += OnTabMouseDown;
        _contextTabs.PreviewMouseLeftButtonDown += OnTabMouseDown;
    }

    private void OnTabMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        Button? tab = FindTabButton(e.OriginalSource as DependencyObject);
        if (tab == null) return;
        if (AllowDrag?.Invoke() == false) return;
        if (IsActive) return;

        StackPanel? host = _globalTabs.Children.Contains(tab) ? _globalTabs
            : _contextTabs.Children.Contains(tab) ? _contextTabs
            : null;
        if (host == null) return;
        bool global = ReferenceEquals(host, _globalTabs);

        string key = tab.CommandParameter as string ?? "";
        if (string.IsNullOrEmpty(key)) return;
        PanelSceneDto? scene = PanelLibrary.FindScene(key);
        if (!IsCompatible(scene, global)) return;

        _source = tab;
        _sourceScene = scene;
        _tabs = host;
        _scroll = global ? _globalScroll : _contextScroll;
        _global = global;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
        Arm(e.GetPosition(Window));
    }

    protected override bool TryStartDrag(Point p)
    {
        if (_source == null || _sourceScene == null || _tabs == null || _scroll == null) return false;
        if (!_source.IsVisible || !_tabs.Children.Contains(_source)) return false;
        if (!IsCompatible(_sourceScene, _global)) return false;

        var tabs = CompatibleTabs();
        if (tabs.Count == 0 || !tabs.Any(t => ReferenceEquals(t.Button, _source))) return false;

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
        _tabs = null;
        _scroll = null;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
    }

    protected override void ClearPendingCore()
    {
        _source = null;
        _sourceScene = null;
        _tabs = null;
        _scroll = null;
        _hasDrop = false;
        _drop = default;
        _orderedScenes = null;
    }

    private void UpdateIndicator(Point p)
    {
        if (_sourceScene == null || _tabs == null || _scroll == null || _source == null) return;

        if (DragFx.BoundsInWindow(_scroll, Window) is not { } zone)
        {
            ClearDrop();
            return;
        }
        zone.Inflate(0, 4);
        if (!zone.Contains(p))
        {
            ClearDrop();
            return;
        }

        // 指针停在通用标签 / 临时窗口子场景标签上不算落点（它们固定或不可重排）。
        Button? tabUnder = TabAt(p);
        if (tabUnder != null && !IsCompatible(SceneOfTab(tabUnder), _global))
        {
            ClearDrop();
            return;
        }

        var tabs = CompatibleTabs();
        int sourceIndex = tabs.FindIndex(t => ReferenceEquals(t.Scene, _sourceScene));
        if (sourceIndex < 0)
        {
            ClearDrop();
            return;
        }

        var rects = new List<Rect>(tabs.Count);
        foreach (var tab in tabs)
        {
            if (DragFx.BoundsInWindow(tab.Button, Window) is not { } rect)
            {
                ClearDrop();
                return;
            }
            rects.Add(rect);
        }

        _drop = PanelDragLayout.SceneOrderDrop(rects, sourceIndex, p, horizontal: true);
        _orderedScenes = tabs.Select(t => t.Scene).ToList();
        _hasDrop = _drop.Changed;
        if (_drop.Changed) ShowIndicator(tabs, _drop.Boundary);
        else HideIndicator();
    }

    private void ClearDrop()
    {
        _hasDrop = false;
        _orderedScenes = null;
        HideIndicator();
    }

    private List<(Button Button, PanelSceneDto Scene)> CompatibleTabs()
    {
        var result = new List<(Button, PanelSceneDto)>();
        if (_tabs == null) return result;
        foreach (UIElement child in _tabs.Children)
        {
            if (child is not Button { IsVisible: true } button) continue;
            PanelSceneDto? scene = SceneOfTab(button);
            if (IsCompatible(scene, _global)) result.Add((button, scene!));
        }
        return result;
    }

    private bool IsCompatible(PanelSceneDto? scene, bool global)
    {
        if (scene == null || !scene.Enabled) return false;
        if (global) return PanelLibrary.Current.Global.Scenes.Contains(scene);
        return PanelLibrary.Current.Context.Scenes.Contains(scene) && string.IsNullOrEmpty(scene.ParentId);
    }

    private static PanelSceneDto? SceneOfTab(Button tab)
    {
        string key = tab.CommandParameter as string ?? "";
        if (string.IsNullOrEmpty(key)) return null;
        return PanelLibrary.FindScene(key);
    }

    private Button? TabAt(Point windowPoint)
    {
        if (_tabs == null) return null;
        foreach (UIElement child in _tabs.Children)
        {
            if (child is not Button { IsVisible: true } button) continue;
            if (DragFx.BoundsInWindow(button, Window) is not { } rect) continue;
            rect.Inflate(2, 2);
            if (rect.Contains(windowPoint)) return button;
        }
        return null;
    }

    private Button? FindTabButton(DependencyObject? source)
    {
        for (DependencyObject? node = source; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Button button
                && (_globalTabs.Children.Contains(button) || _contextTabs.Children.Contains(button)))
                return button;
            if (ReferenceEquals(node, _globalTabs) || ReferenceEquals(node, _contextTabs)) break;
        }
        return null;
    }

    private void ShowIndicator(List<(Button Button, PanelSceneDto Scene)> tabs, int boundary)
    {
        if (_indicator == null)
        {
            _indicator = new Border
            {
                Width = 2,
                CornerRadius = new CornerRadius(1),
                Background = Application.Current?.TryFindResource("PrimaryBrush") as Brush ?? Brushes.SteelBlue,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Layer.Children.Add(_indicator);
        }

        int anchorIndex = boundary <= 0 ? 0 : boundary >= tabs.Count ? tabs.Count - 1 : boundary;
        if (DragFx.BoundsIn(tabs[anchorIndex].Button, Layer, Window) is not { } anchor)
        {
            HideIndicator();
            return;
        }

        double x;
        if (boundary <= 0)
        {
            x = anchor.Left - 2;
        }
        else if (boundary >= tabs.Count)
        {
            x = anchor.Right + 1;
        }
        else if (DragFx.BoundsIn(tabs[boundary - 1].Button, Layer, Window) is { } previous)
        {
            x = (previous.Right + anchor.Left) / 2 - 1;
        }
        else
        {
            x = anchor.Left - 2;
        }

        Canvas.SetLeft(_indicator, x);
        Canvas.SetTop(_indicator, anchor.Top);
        _indicator.Height = Math.Max(1, anchor.Height);
        _indicator.Visibility = Visibility.Visible;
    }

    private void HideIndicator()
    {
        if (_indicator != null) _indicator.Visibility = Visibility.Collapsed;
    }
}
