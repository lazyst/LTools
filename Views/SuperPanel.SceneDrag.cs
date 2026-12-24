using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LTools.Config;
using LTools.Features.Panel;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 超级面板拖动磁贴跨区域（全局 ↔ 上下文 / 通用）：两区标签都可悬停 650ms 切换、标签高亮 + 2px 进度，
/// 切换重建后重置落点并保持幽灵与鼠标捕获；直接在任一区标签上松手经
/// <see cref="TileDragSort.SceneDropTarget"/> 落到目标场景第一组末尾（同区源场景标签 no-op）。
/// 自动滚动按指针所在滚动容器选择（GlobalScroll / ContextScroll），两区标签条都压住误触发。
/// </summary>
public partial class SuperPanelWindow
{
    private SceneHoverDragSwitch? _globalSceneHover;
    private SceneHoverDragSwitch? _contextSceneHover;
    private string? _globalDragSourceSceneKey;
    private string? _contextDragSourceSceneKey;

    private bool CanStartTileDrag() =>
        string.IsNullOrEmpty(SearchBox.Text?.Trim()) && !_sceneTabDrag.IsActive;

    private void OnGlobalTileDragBegan()
    {
        _globalDragSourceSceneKey = PanelLibrary.ActiveGlobalScene()?.Id ?? "";
        CancelRailHovers();
        RefreshSceneAddAffordance();
    }

    private void OnContextTileDragBegan()
    {
        _contextDragSourceSceneKey = _contextSceneId ?? PanelManageView.CommonKey;
        CancelRailHovers();
        RefreshSceneAddAffordance();
    }

    private void OnGlobalTileDragFinished()
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        _globalDragSourceSceneKey = null;
        _contextDragSourceSceneKey = null;
        RebuildAll();
        RefreshSceneAddAffordance();
    }

    private void OnContextTileDragFinished()
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        _contextDragSourceSceneKey = null;
        _globalDragSourceSceneKey = null;
        RebuildAll();
        RefreshSceneAddAffordance();
    }

    private void OnSceneTabDragBegan()
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        CancelRailHovers();
        RefreshSceneAddAffordance();
    }

    private void OnSceneTabDragFinished()
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        RefreshSceneTabsPreservingScroll();
    }

    /// <summary>
    /// 只重建两区场景标签（保留当前全局 / 上下文选择），恢复横向滚动位置；
    /// 场景换序 / 改名后调，不重建磁贴内容也不把标签条滚回最左。
    /// </summary>
    private void RefreshSceneTabsPreservingScroll()
    {
        double globalOffset = GlobalSceneTabsScroll.HorizontalOffset;
        double contextOffset = ContextSceneTabsScroll.HorizontalOffset;

        BuildSceneTabs();
        BuildContextTabs();

        GlobalSceneTabsScroll.UpdateLayout();
        ContextSceneTabsScroll.UpdateLayout();
        GlobalSceneTabsScroll.ScrollToHorizontalOffset(
            Math.Min(globalOffset, Math.Max(0, GlobalSceneTabsScroll.ScrollableWidth)));
        ContextSceneTabsScroll.ScrollToHorizontalOffset(
            Math.Min(contextOffset, Math.Max(0, ContextSceneTabsScroll.ScrollableWidth)));
        RefreshSceneAddAffordance();
        _builtRevision = PanelLibrary.Revision;
    }

    private void CancelRailHovers()
    {
        long now = Environment.TickCount64;
        _globalRail?.CancelAll(now);
        _contextRail?.CancelAll(now);
    }

    private TileDragSort? ActiveTileDrag() =>
        _globalDrag.IsDragging ? _globalDrag : _contextDrag.IsDragging ? _contextDrag : null;

    private void OnTileDragPointerMoved(Point p)
    {
        _globalSceneHover?.Update(p);
        _contextSceneHover?.Update(p);
    }

    /// <summary>两区场景标签条都算自动滚动禁区（悬停切换标签时别误滚内容）。</summary>
    private bool IsOverSceneTabs(Point p) =>
        ContainsPoint(GlobalSceneTabsHost, p) || ContainsPoint(ContextSceneTabsHost, p);

    /// <summary>按指针位置在 GlobalScroll / ContextScroll 中选当前目标容器；横向不在任何容器内返回 null。</summary>
    private ScrollViewer? ResolveDragAutoScrollHost(Point p)
    {
        var views = new List<ScrollViewer>(2);
        var rects = new List<Rect>(2);

        void Add(ScrollViewer scroll)
        {
            if (!scroll.IsVisible || scroll.ActualWidth <= 0 || scroll.ActualHeight <= 0) return;
            if (DragFx.BoundsInWindow(scroll, this) is not { } rect) return;
            views.Add(scroll);
            rects.Add(rect);
        }

        Add(GlobalScroll);
        Add(ContextScroll);
        int index = PanelDragTargets.PickAutoScrollHost(p, rects);
        return index >= 0 ? views[index] : null;
    }

    /// <summary>切换场景重建后：丢掉旧落点 / 占位，保持幽灵与鼠标捕获，可继续拖入新场景分组。</summary>
    private void ResetActiveDragAfterRebuild()
    {
        TileDragSort? active = ActiveTileDrag();
        if (active == null) return;
        active.ResetTargetAfterRebuild();
        if (!ReferenceEquals(Mouse.Captured, this)) CaptureMouse();
    }

    /// <summary>切场景后清掉两区悬停态并重刷切换区的标签视觉（进度条 / 高亮收起）。</summary>
    private void ClearSceneHoverVisuals(bool global)
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        ApplySceneHoverVisuals(global, null);
    }

    private void OnGlobalSceneHoverTargetChanged(string? key) => ApplySceneHoverVisuals(global: true, key);

    private void OnContextSceneHoverTargetChanged(string? key) => ApplySceneHoverVisuals(global: false, key);

    private void OnGlobalSceneHoverSwitch(string key)
    {
        if (ActiveTileDrag() == null)
        {
            _globalSceneHover?.Reset();
            return;
        }
        if (string.IsNullOrEmpty(key)) return;
        string current = PanelLibrary.ActiveGlobalScene()?.Id ?? "";
        if (string.Equals(key, current, StringComparison.Ordinal)) return;
        PanelSceneDto? scene = PanelLibrary.Current.Global.Scenes
            .FirstOrDefault(s => string.Equals(s.Id, key, StringComparison.Ordinal));
        if (scene == null) return;

        PanelLibrary.Current.Global.ActiveSceneId = scene.Id;
        PanelLibrary.Save();
        BuildSceneTabs();
        BuildGlobal();
        GlobalScroll.ScrollToTop();
        ResetActiveDragAfterRebuild();
        ClearSceneHoverVisuals(global: true);
        RefreshSceneAddAffordance();
    }

    private void OnContextSceneHoverSwitch(string key)
    {
        if (ActiveTileDrag() == null)
        {
            _contextSceneHover?.Reset();
            return;
        }
        if (string.IsNullOrEmpty(key)) return;
        string current = _contextSceneId ?? PanelManageView.CommonKey;
        if (string.Equals(key, current, StringComparison.Ordinal)) return;

        if (string.Equals(key, PanelManageView.CommonKey, StringComparison.Ordinal))
        {
            _contextSceneId = null;
        }
        else
        {
            PanelSceneDto? scene = PanelLibrary.Current.Context.Scenes
                .FirstOrDefault(s => s.Enabled && string.Equals(s.Id, key, StringComparison.Ordinal));
            if (scene == null) return;
            _contextSceneId = scene.Id;
        }

        BuildContext();
        ContextScroll.ScrollToTop();
        ResetActiveDragAfterRebuild();
        ClearSceneHoverVisuals(global: false);
        RefreshSceneAddAffordance();
    }

    /// <summary>
    /// 指针落在一个场景标签上时解析直接落点：同区源场景标签 no-op；同区其它标签 / 另一区任意标签
    /// （含另一区激活标签、上下文「通用」）落到该场景第一组末尾。没有命中标签返回 None。
    /// </summary>
    private SceneDropTargetResult FindSceneDropTarget(bool sourceGlobal, Point windowPoint)
    {
        foreach (StackPanel tabs in new[] { GlobalSceneTabs, ContextSceneTabs })
        {
            bool tabGlobal = ReferenceEquals(tabs, GlobalSceneTabs);
            foreach (Button button in tabs.Children.OfType<Button>())
            {
                if (button.CommandParameter is not string key || key.Length == 0) continue;
                if (!ContainsPoint(button, windowPoint)) continue;

                string sourceKey = sourceGlobal
                    ? _globalDragSourceSceneKey ?? PanelLibrary.ActiveGlobalScene()?.Id ?? ""
                    : _contextDragSourceSceneKey ?? _contextSceneId ?? PanelManageView.CommonKey;
                PanelConfig panel = PanelLibrary.Current;
                SceneLabelDropResult result = PanelDragTargets.ResolveSceneLabelDrop(
                    sourceGlobal, sourceKey, tabGlobal, key,
                    panel.Global.Scenes, panel.Context.Scenes, panel.Context.Common);
                return SceneDropTargetResult.To(result.TargetGroup);
            }
        }
        return SceneDropTargetResult.None;
    }

    /// <summary>拖拽悬停目标标签：底色高亮 + 底部 2px 主色进度（650ms 填满）；离开 / 切完撤掉。</summary>
    private void ApplySceneHoverVisuals(bool global, string? targetKey)
    {
        StackPanel tabs = global ? GlobalSceneTabs : ContextSceneTabs;
        string active = global
            ? PanelLibrary.ActiveGlobalScene()?.Id ?? ""
            : _contextSceneId ?? PanelManageView.CommonKey;

        foreach (Button button in tabs.Children.OfType<Button>())
        {
            if (button.CommandParameter is not string key || key.Length == 0) continue;

            bool isActive = string.Equals(key, active, StringComparison.Ordinal);
            bool isTarget = targetKey != null
                            && string.Equals(key, targetKey, StringComparison.Ordinal)
                            && !isActive;

            button.Background = isTarget
                ? Res("HoverBgBrush")
                : isActive ? Res("SurfaceAltBrush") : Brushes.Transparent;
            button.BorderBrush = isActive ? Res("BorderBrush") : Brushes.Transparent;
            button.BorderThickness = isActive ? new Thickness(1) : new Thickness(0);

            Border? progress = SceneTabProgressOf(button);
            if (progress == null) continue;

            if (progress.RenderTransform is ScaleTransform scale)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.ScaleX = isTarget && !SystemParameters.ClientAreaAnimation ? 1 : 0;
            }

            if (!isTarget)
            {
                progress.Visibility = Visibility.Collapsed;
                continue;
            }

            progress.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation && progress.RenderTransform is ScaleTransform activeScale)
            {
                var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(SceneHoverState.SwitchDelayMs))
                {
                    FillBehavior = FillBehavior.HoldEnd,
                };
                activeScale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            }
        }
    }

    private static Border? SceneTabProgressOf(Button button) =>
        button.Content is Grid grid
            ? grid.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == "SceneHoverProgress")
            : null;
}
