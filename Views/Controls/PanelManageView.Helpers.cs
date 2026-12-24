using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>PanelManageView 的「辅助」部分。</summary>
public partial class PanelManageView : UserControl
{
    // ============ 辅助 ============

    /// <summary>
    /// 拖动实例只建一次：构造时窗口还没挂上，首次 Loaded / 首次建磁贴 / 首次按下分组手柄时补建。
    /// 三种拖动共用同一窗口输入会话与右侧滚动容器（自动滚动 + 滚轮）。
    /// </summary>
    private void EnsureTileDrag()
    {
        var win = Window.GetWindow(this);
        if (win == null) return;   // 还没挂到窗口上：等 Loaded / 下一次 Reload

        if (_tileDrag == null)
        {
            _tileDrag = new TileDragSort(win, GhostLayer, DetailHost)
            {
                GhostBody = tref => TileContent(tref.ActionId),
                AutoScrollHostAt = _ => DetailScroll,
                AllowDrag = () => _groupDrag?.IsActive != true && _sceneRowDrag?.IsActive != true,
                DragBegan = () => _tileDragSourceSceneKey = _selectedKey,
                PointerMoved = p => _sceneHover?.Update(p),
                SceneDropTarget = TileSceneDropAt,
                Finished = OnTileDragFinished,
            };
        }

        if (_groupDrag == null)
        {
            _groupDrag = new GroupDragSort(win, GhostLayer, DetailHost)
            {
                AutoScrollHostAt = _ => DetailScroll,
                PointerMoved = p => _sceneHover?.Update(p),
                SceneDropTarget = GroupSceneDropAt,
                CrossSceneMoved = OnGroupCrossSceneMoved,
                Finished = OnGroupDragFinished,
            };
        }

        if (_sceneRowDrag == null)
        {
            _sceneRowDrag = new SceneRowDragSort(win, GhostLayer, SceneList)
            {
                AllowDrag = () => _tileDrag?.IsActive != true && _groupDrag?.IsActive != true,
                DragBegan = () => _sceneHover?.Reset(),
                Moved = OnSceneRowDragMoved,
                Finished = OnSceneRowDragFinished,
            };
        }

        if (_sceneHover == null)
        {
            _sceneHover = new SceneHoverDragSwitch(win, SceneList)
            {
                CurrentKey = () => _selectedKey,
                IsDragging = () => _tileDrag?.IsDragging == true || _groupDrag?.IsDragging == true,
                TargetChanged = OnSceneHoverTargetChanged,
                SwitchRequested = OnSceneHoverSwitch,
            };
        }
    }

    /// <summary>磁贴拖动：与动作面板同一套（快照幽灵 + 虚线占位 + 实时让位 + Esc 取消）。</summary>
    private void AttachTileDrag(Button btn)
    {
        EnsureTileDrag();
        if (_tileDrag == null) return;   // 还没挂到窗口上：等下一次 Reload
        _tileDrag.Attach(btn);
    }

    /// <summary>分组手柄按下：进入分组拖动（松手落位时写回顺序并刷新）。</summary>
    private void BeginGroupDrag(Border card, PanelGroupDto group, List<PanelGroupDto> groups,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_tileDrag?.IsActive == true || _sceneRowDrag?.IsActive == true) return;
        EnsureTileDrag();
        var win = Window.GetWindow(this);
        if (win == null || _groupDrag == null) return;
        _groupDrag.Begin(card, group, groups, e.GetPosition(win));
        e.Handled = true;
    }

    private void OnTileDragFinished()
    {
        _sceneHover?.Reset();
        _tileDragSourceSceneKey = null;
        RefreshAll();
    }

    private void OnGroupDragFinished()
    {
        _sceneHover?.Reset();
        RefreshAll();
    }

    private void OnSceneRowDragMoved()
    {
        Features.SuperPanel.Refresh();
        SetStatus("场景顺序已保存", ok: true);
    }

    private void OnSceneRowDragFinished()
    {
        _sceneHover?.Reset();
        RefreshAll();
    }

    private void OnGroupCrossSceneMoved(string groupName, string sceneName)
    {
        Features.SuperPanel.Refresh();
        SetStatus($"已移动分组「{groupName}」到「{sceneName}」", ok: true);
    }

    /// <summary>磁贴拖动时指针落在左侧场景行：返回该行第一组（落到末尾）；源场景行 / 不在行上返回 no-op / None。</summary>
    private SceneDropTargetResult TileSceneDropAt(Point windowPoint)
    {
        var win = Window.GetWindow(this);
        if (win == null) return SceneDropTargetResult.None;
        foreach (UIElement child in SceneList.Children)
        {
            if (child is not Button { IsVisible: true, CommandParameter: string key } button || key.Length == 0)
                continue;
            if (DragFx.BoundsInWindow(button, win) is not { } rect || !rect.Contains(windowPoint)) continue;

            if (string.Equals(key, _tileDragSourceSceneKey, StringComparison.Ordinal))
                return SceneDropTargetResult.To(null);
            List<PanelGroupDto>? groups = key == CommonKey
                ? PanelLibrary.Current.Context.Common
                : PanelLibrary.FindScene(key)?.Groups;
            return SceneDropTargetResult.To(groups?.FirstOrDefault());
        }
        return SceneDropTargetResult.None;
    }

    /// <summary>拖动分组时指针落在左侧场景行：返回该行对应的场景 / 通用分组列表；不在行上返回 null。</summary>
    private GroupSceneDropTarget? GroupSceneDropAt(Point windowPoint)
    {
        var win = Window.GetWindow(this);
        if (win == null) return null;
        foreach (UIElement child in SceneList.Children)
        {
            if (child is not Button { IsVisible: true, CommandParameter: string key } button || key.Length == 0)
                continue;
            if (DragFx.BoundsInWindow(button, win) is not { } rect || !rect.Contains(windowPoint)) continue;

            string name = SceneDisplayName(key);
            if (name.Length == 0) return null;
            List<PanelGroupDto>? groups;
            if (key == CommonKey)
                groups = PanelLibrary.Current.Context.Common;
            else
                groups = PanelLibrary.FindScene(key)?.Groups;
            return groups == null ? null : new GroupSceneDropTarget(key, name, groups);
        }
        return null;
    }

    private void OnSceneHoverTargetChanged(string? key)
    {
        HighlightSceneRow(key);
        if (key == null)
        {
            if (_sceneHoverHintShown)
            {
                _sceneHoverHintShown = false;
                StatusText.Text = "";
            }
            return;
        }

        string name = SceneDisplayName(key);
        if (name.Length == 0) return;
        _sceneHoverHintShown = true;
        SetStatus($"停留片刻切换到场景「{name}」…", ok: true);
    }

    private void OnSceneHoverSwitch(string key)
    {
        bool tileDragging = _tileDrag?.IsDragging == true;
        bool groupDragging = _groupDrag?.IsDragging == true;
        if (!tileDragging && !groupDragging)
        {
            _sceneHover?.Reset();
            return;
        }
        if (string.IsNullOrEmpty(key) || string.Equals(key, _selectedKey, StringComparison.Ordinal)) return;

        string name = SceneDisplayName(key);
        if (name.Length == 0) return;

        _selectedKey = key;
        _rulesExpanded = false;
        _sceneHover?.Reset();
        BuildSceneList();
        RenderDetail();
        DetailScroll.UpdateLayout();
        if (tileDragging)
        {
            _tileDrag!.ResetTargetAfterRebuild();
            SetStatus($"已切换到场景「{name}」，移到右侧分组后松手落位", ok: true);
        }
        else
        {
            _groupDrag!.ResetTargetAfterRebuild();
            SetStatus($"已切换到场景「{name}」，仍在场景行上松手可把分组移到该场景末尾", ok: true);
        }
        _sceneHoverHintShown = false;
    }

    private static string SceneDisplayName(string key)
    {
        if (key == CommonKey) return "通用";
        return PanelLibrary.FindScene(key)?.Name ?? "";
    }

    /// <summary>悬停待切换的场景行：显式改 Background（捕获鼠标时 IsMouseOver 不会更新）。</summary>
    private void HighlightSceneRow(string? key)
    {
        foreach (var btn in SceneList.Children.OfType<Button>())
        {
            if (btn.CommandParameter is not string k) continue;
            bool selected = string.Equals(k, _selectedKey, StringComparison.Ordinal);
            bool hover = key != null && string.Equals(k, key, StringComparison.Ordinal) && !selected;
            btn.Background = selected
                ? (Brush)FindResource("BorderBrush")
                : hover
                    ? (Brush)FindResource("HoverBgBrush")
                    : Brushes.Transparent;
        }
    }

    private void RefreshAll()
    {
        BuildSceneList();
        RenderDetail();
    }

    private static string? NullIfEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = (double)FindResource("FontSizeHint"),
        Foreground = (Brush)FindResource("HintTextBrush"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 8),
    };

    private void SetStatus(string text, bool ok)
    {
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
    }
}
