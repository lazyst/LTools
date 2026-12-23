using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 场景标签条的最右「＋」：hover / 键盘焦点 / 触摸暂留时淡入（120ms），点击才新建（250ms 去抖），
/// 拖动磁贴期间隐藏。滚轮横向滚动与 3px 细滚动条在 XAML / SmoothScroll 里，这里只管加号显隐与新建。
/// </summary>
public partial class SuperPanelWindow
{
    private readonly SceneAddState _globalAddState = new();
    private readonly SceneAddState _contextAddState = new();
    private bool _globalAddShown;
    private bool _contextAddShown;
    private long _globalAddTouchAt;
    private long _contextAddTouchAt;
    private DispatcherTimer? _sceneAddTouchTimer;

    private void InitSceneNav()
    {
        _sceneAddTouchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SceneAddState.TouchLatchMs) };
        _sceneAddTouchTimer.Tick += (_, _) =>
        {
            _sceneAddTouchTimer!.Stop();
            _globalAddTouchAt = 0;
            _contextAddTouchAt = 0;
            RefreshSceneAddAffordance();
        };

        WireSceneAdd(GlobalSceneTabsHost, GlobalSceneAddBtn, global: true);
        WireSceneAdd(ContextSceneTabsHost, ContextSceneAddBtn, global: false);
        RefreshSceneAddAffordance();
    }

    private void WireSceneAdd(Grid host, Button button, bool global)
    {
        host.MouseEnter += (_, _) => RefreshSceneAddAffordance();
        host.MouseLeave += (_, _) => RefreshSceneAddAffordance();
        host.GotKeyboardFocus += (_, _) => RefreshSceneAddAffordance();
        host.LostKeyboardFocus += (_, _) => RefreshSceneAddAffordance();
        host.PreviewTouchDown += (_, _) =>
        {
            if (global) _globalAddTouchAt = Environment.TickCount64;
            else _contextAddTouchAt = Environment.TickCount64;
            if (_sceneAddTouchTimer != null)
            {
                _sceneAddTouchTimer.Stop();
                _sceneAddTouchTimer.Start();
            }
            RefreshSceneAddAffordance();
        };
        button.Click += (_, _) => OnSceneAddClicked(global);
    }

    private void GlobalSceneAdd_Click(object sender, RoutedEventArgs e) => OnSceneAddClicked(global: true);

    private void ContextSceneAdd_Click(object sender, RoutedEventArgs e) => OnSceneAddClicked(global: false);

    private void OnSceneAddClicked(bool global)
    {
        SceneAddState state = global ? _globalAddState : _contextAddState;
        if (!state.TryCreate(Environment.TickCount64)) return;

        if (global)
        {
            NewGlobalSceneFromPanel();
            ScrollSceneTabsToEnd(GlobalSceneTabsScroll);
        }
        else
        {
            NewContextSceneFromPanel();
            ScrollSceneTabsToEnd(ContextSceneTabsScroll);
        }
    }

    private static void ScrollSceneTabsToEnd(ScrollViewer scroll)
    {
        // 重建标签后布局还没量完：等 Loaded 一拍再滚到最右，让刚建的新场景标签可见。
        scroll.Dispatcher.BeginInvoke(new Action(() =>
        {
            scroll.UpdateLayout();
            scroll.ScrollToHorizontalOffset(scroll.ScrollableWidth);
        }), DispatcherPriority.Loaded);
    }

    /// <summary>拖动磁贴开始时由 DragSortBase 回调：先把「＋」藏掉，别成了落点。</summary>
    private void HideSceneAddForDrag() => RefreshSceneAddAffordance();

    private void RefreshSceneAddAffordance()
    {
        bool dragging = _globalDrag?.IsDragging == true || _contextDrag?.IsDragging == true;
        long now = Environment.TickCount64;

        bool globalShow = SceneAddState.ShouldShow(
            GlobalSceneTabsHost.IsMouseOver,
            GlobalSceneTabsHost.IsKeyboardFocusWithin,
            SceneAddState.IsTouchLatched(_globalAddTouchAt, now),
            dragging);
        bool contextShow = SceneAddState.ShouldShow(
            ContextSceneTabsHost.IsMouseOver,
            ContextSceneTabsHost.IsKeyboardFocusWithin,
            SceneAddState.IsTouchLatched(_contextAddTouchAt, now),
            dragging);

        if (globalShow != _globalAddShown)
        {
            _globalAddShown = globalShow;
            ApplyAddVisibility(GlobalSceneAddBtn, globalShow);
        }
        if (contextShow != _contextAddShown)
        {
            _contextAddShown = contextShow;
            ApplyAddVisibility(ContextSceneAddBtn, contextShow);
        }
    }

    private static void ApplyAddVisibility(Button button, bool show)
    {
        button.IsHitTestVisible = show;
        if (!SystemParameters.ClientAreaAnimation)
        {
            button.BeginAnimation(UIElement.OpacityProperty, null);
            button.Opacity = show ? 1 : 0;
            return;
        }

        var fade = new DoubleAnimation
        {
            To = show ? 1 : 0,
            Duration = TimeSpan.FromMilliseconds(SceneAddState.FadeMs),
            FillBehavior = FillBehavior.HoldEnd,
        };
        button.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
