using System;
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
/// 超级面板拖动磁贴跨场景（同区）：悬停标签 650ms 切换、标签高亮 + 进度、切换后重置落点保持幽灵与捕获，
/// 直接在标签上松手经 <see cref="TileDragSort.SceneDropTarget"/> 落到目标场景第一组末尾。
/// 全局区只认全局标签，上下文区只认上下文标签（含「通用」）。
/// </summary>
public partial class SuperPanelWindow
{
    private SceneHoverDragSwitch? _globalSceneHover;
    private SceneHoverDragSwitch? _contextSceneHover;
    private string? _globalDragSourceSceneKey;
    private string? _contextDragSourceSceneKey;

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
        RebuildAll();
        RefreshSceneAddAffordance();
    }

    private void OnContextTileDragFinished()
    {
        _globalSceneHover?.Reset();
        _contextSceneHover?.Reset();
        _contextDragSourceSceneKey = null;
        RebuildAll();
        RefreshSceneAddAffordance();
    }

    private void CancelRailHovers()
    {
        long now = Environment.TickCount64;
        _globalRail?.CancelAll(now);
        _contextRail?.CancelAll(now);
    }

    private void OnGlobalSceneHoverTargetChanged(string? key) => ApplySceneHoverVisuals(global: true, key);

    private void OnContextSceneHoverTargetChanged(string? key) => ApplySceneHoverVisuals(global: false, key);

    private void OnGlobalSceneHoverSwitch(string key)
    {
        if (!_globalDrag.IsDragging)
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
        _globalDrag.ResetTargetAfterRebuild();
        if (_globalDrag.IsDragging && !ReferenceEquals(Mouse.Captured, this)) CaptureMouse();
        _globalSceneHover?.Reset();
        ApplySceneHoverVisuals(global: true, null);
        RefreshSceneAddAffordance();
    }

    private void OnContextSceneHoverSwitch(string key)
    {
        if (!_contextDrag.IsDragging)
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
        _contextDrag.ResetTargetAfterRebuild();
        if (_contextDrag.IsDragging && !ReferenceEquals(Mouse.Captured, this)) CaptureMouse();
        _contextSceneHover?.Reset();
        ApplySceneHoverVisuals(global: false, null);
        RefreshSceneAddAffordance();
    }

    private PanelGroupDto? FindSceneDropTarget(bool global, Point windowPoint)
    {
        StackPanel tabs = global ? GlobalSceneTabs : ContextSceneTabs;
        foreach (Button button in tabs.Children.OfType<Button>())
        {
            if (button.CommandParameter is not string key || key.Length == 0) continue;
            if (!ContainsPoint(button, windowPoint)) continue;

            if (global)
            {
                string source = _globalDragSourceSceneKey ?? PanelLibrary.ActiveGlobalScene()?.Id ?? "";
                if (string.Equals(key, source, StringComparison.Ordinal)) return null;
                PanelSceneDto? scene = PanelLibrary.Current.Global.Scenes
                    .FirstOrDefault(s => string.Equals(s.Id, key, StringComparison.Ordinal));
                return scene?.Groups.FirstOrDefault();
            }

            string contextSource = _contextDragSourceSceneKey ?? _contextSceneId ?? PanelManageView.CommonKey;
            if (string.Equals(key, contextSource, StringComparison.Ordinal)) return null;
            if (string.Equals(key, PanelManageView.CommonKey, StringComparison.Ordinal))
                return PanelLibrary.Current.Context.Common.FirstOrDefault();
            PanelSceneDto? contextScene = PanelLibrary.Current.Context.Scenes
                .FirstOrDefault(s => s.Enabled && string.Equals(s.Id, key, StringComparison.Ordinal));
            return contextScene?.Groups.FirstOrDefault();
        }
        return null;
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
