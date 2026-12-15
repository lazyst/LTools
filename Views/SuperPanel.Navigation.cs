using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 搜索 / 选中 / 窗口事件
/// </summary>
public partial class SuperPanelWindow
{
    // ============ 搜索 / 选中 ============

    private void FocusSearch()
    {
        // 面板显示时不拿前台：给非活动窗口里的控件设焦点会把它推成前台（目标程序就丢了选区）。
        // 用户点输入框 / 菜单触发的激活也不抢：焦点该留在点中的那一处。
        if (_noActivate || _activatingForInput) return;
        // 暂存区页没有搜索框：别把焦点塞给隐藏的 TextBox（Esc / 方向键仍由窗口处理）
        if (SearchHost.Visibility != Visibility.Visible) return;
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Signal();
    }

    /// <summary>
    /// 防抖落定后才重建面板：RebuildAll 会重造上下两区全部磁贴 / 分组 / 导航条，
    /// 每敲一键都跑会顶住鼠标（低级鼠标钩子与 UI 共用线程）。
    /// ↑↓ / Enter 在 <see cref="SearchBox_PreviewKeyDown"/> 里先 Flush，拿到的仍是最新结果。
    /// </summary>
    private void ApplyPanelSearch()
    {
        RebuildAll();
        GlobalScroll.ScrollToTop();
        ContextScroll.ScrollToTop();
        if (SearchBox.Text?.Length > 0 && _tiles.Count > 0) SelectTile(0);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up or Key.Enter) _searchDebounce.Flush();
        switch (e.Key)
        {
            case Key.Escape:
                RequestEscape();
                e.Handled = true;
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                ExecuteSelected();
                e.Handled = true;
                break;
            case Key.Tab:
                // 输入框里 Tab 让出焦点给磁贴，保持可键盘操作
                break;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { RequestEscape(); e.Handled = true; return; }
        // 暂存区 / 内置功能页没有可键盘选中的磁贴：别让方向键 / Enter 去碰被遮住的正式动作
        if (_page != PanelPage.Actions) return;
        // Ctrl+V：剪贴板里的文件 / 文件夹 → 动作。输入框里的粘贴不抢（那是普通文本粘贴）。
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0
            && e.OriginalSource is not TextBox)
        {
            if (PasteFilesFromClipboard()) e.Handled = true;
            return;
        }
        if (e.Key == Key.Down) { MoveSelection(1); e.Handled = true; return; }
        if (e.Key == Key.Up) { MoveSelection(-1); e.Handled = true; return; }
        if (e.Key == Key.Enter) { ExecuteSelected(); e.Handled = true; }
    }

    private void MoveSelection(int delta)
    {
        if (_tiles.Count == 0) return;
        int next = _selected < 0
            ? (delta > 0 ? 0 : _tiles.Count - 1)
            : Math.Clamp(_selected + delta, 0, _tiles.Count - 1);
        SelectTile(next);
    }

    private void SelectTile(int index)
    {
        if (index < 0 || index >= _tiles.Count) return;
        if (_selected >= 0 && _selected < _tiles.Count)
        {
            var old = _tiles[_selected];
            old.BorderBrush = Res("BorderBrush");
            old.BorderThickness = new Thickness(1);
        }
        _selected = index;
        var b = _tiles[index];
        b.BorderBrush = Res("PrimaryBrush");
        b.BorderThickness = new Thickness(2);
        try { b.BringIntoView(); } catch { /* 布局尚未完成时忽略 */ }
    }

    private void ExecuteSelected()
    {
        if (_selected < 0 || _selected >= _tiles.Count) return;
        if (_tiles[_selected].Tag is not PanelTileRef tref || tref.ActionId == null) return;
        ExecuteAction(tref.ActionId);
    }

    /// <summary>
    /// Esc：拖动中先取消；否则关面板。**钉住时不关**——钉住的面板只有主动关闭（✕ / 菜单 /
    /// CapsLock+T）才收，Esc 属于「顺手按一下」，交给前台窗口用。
    /// </summary>
    internal void RequestEscape()
    {
        if (_globalDrag.IsActive) { _globalDrag.Cancel(); return; }
        if (_contextDrag.IsActive) { _contextDrag.Cancel(); return; }
        if (_pinned) return;
        Features.SuperPanel.Close();
    }

    private void ExecuteAction(string id)
    {
        if (!BindingRef.Exists(id))
        {
            ToastService.Show(BindingRef.IsFeature(id) ? "功能不存在：" + id : "动作不存在：" + id);
            return;
        }
        // 用完即收；钉住时「工具盘」不消失，见 SuperPanel.CloseAfterUse。
        Features.SuperPanel.CloseAfterUse();
        ActionExecutor.RunRef(id, _invokeX, _invokeY, RunSource.Panel);
    }

    // ============ 磁贴拖动（实现见 Views/Controls/TileDragSort.cs） ============

    // ============ 窗口事件 ============

    /// <summary>左栏「动作面板」：回到双区磁贴页。</summary>
    private void NavActions_Click(object sender, RoutedEventArgs e)
    {
        ShowActionsPage();
        FocusSearch();
    }

    /// <summary>左栏「暂存区」：主区切成草稿卡片页（照 Quicker：暂存区是面板的一页）。</summary>
    private void NavStash_Click(object sender, RoutedEventArgs e) => ShowStashPage();

    /// <summary>左栏「内置功能」：主区切成功能清单页（会开窗口的那几条，点一行就打开）。</summary>
    private void NavFeatures_Click(object sender, RoutedEventArgs e) => ShowFeaturesPage();

    /// <summary>
    /// 左栏底部「截图」：收起面板，再按内置功能 <c>common.capture</c> 走一遍框选（默认范围 = 框选区域）。
    /// </summary>
    /// <remarks>
    /// 它是个**动作**不是一页，所以不参与 <see cref="ApplyPageMode"/> 的选中态；面板必须先关，
    /// 否则会被 <see cref="Features.CapturePro.CaptureSession"/> 的冻结画面截进去（它会再收起一遍自己的窗口，
    /// 但面板已经关了更省事，也不会在框选前闪一下）。
    /// </remarks>
    private void NavCapture_Click(object sender, RoutedEventArgs e)
    {
        Features.SuperPanel.CloseAfterUse();
        ActionExecutor.RunRef("common.capture", _invokeX, _invokeY, RunSource.Panel);
    }

    /// <summary>切到暂存区页（<see cref="Features.SuperPanel.ShowStash"/> 也从这里进来）。</summary>
    internal void ShowStashPage()
    {
        _page = PanelPage.Stash;
        ApplyPageMode();
    }

    /// <summary>切到内置功能页。</summary>
    internal void ShowFeaturesPage()
    {
        _page = PanelPage.Features;
        ApplyPageMode();
    }

    /// <summary>
    /// 切到动作页，并把某个分组的块滚进视野（「采纳到场景」之后用）。
    /// 面板刚建好 / 刚切页，布局还没落定，所以滚动的动作排到 Loaded 优先级。
    /// </summary>
    internal void ShowActionPage(string? groupId)
    {
        ShowActionsPage();
        if (string.IsNullOrWhiteSpace(groupId)) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            foreach (var child in GlobalGroups.Children.OfType<FrameworkElement>())
            {
                if (child.Tag is PanelGroupDto group && group.Id == groupId)
                {
                    child.BringIntoView();
                    return;
                }
            }
        }));
    }

    private void ShowActionsPage()
    {
        _page = PanelPage.Actions;
        ApplyPageMode();
    }

    private void ApplyPageMode()
    {
        ActionsPane.Visibility = _page == PanelPage.Actions ? Visibility.Visible : Visibility.Collapsed;
        StashView.Visibility = _page == PanelPage.Stash ? Visibility.Visible : Visibility.Collapsed;
        FeaturesPane.Visibility = _page == PanelPage.Features ? Visibility.Visible : Visibility.Collapsed;

        NavActionsBtn.Tag = _page == PanelPage.Actions ? "Selected" : null;
        NavStashBtn.Tag = _page == PanelPage.Stash ? "Selected" : null;
        NavFeaturesBtn.Tag = _page == PanelPage.Features ? "Selected" : null;

        // 搜索只搜正式动作：停在暂存区 / 内置功能页时把搜索框收起来，免得输进去什么也搜不到
        SearchHost.Visibility = _page == PanelPage.Actions ? Visibility.Visible : Visibility.Collapsed;

        StashView.SetActive(_page == PanelPage.Stash);

        switch (_page)
        {
            case PanelPage.Stash:
                StashView.Reload(force: true);
                break;
            case PanelPage.Features:
                BuildFeaturesPage();
                break;
            default:
                FocusSearch();
                break;
        }
    }

    // ============ 内置功能页 ============

    /// <summary>
    /// 从 <see cref="FeatureCatalog.FeaturesPageSections"/> 生成清单：每节一个小标题，一行一个入口。
    /// 每次进页重建（只有十来行，比维护"哪条变了"便宜）。
    /// </summary>
    private void BuildFeaturesPage()
    {
        FeaturesList.Children.Clear();

        FeaturesList.Children.Add(new TextBlock
        {
            Text = "点一行就打开。想把它放到磁贴 / 快捷键，用右键「添加」里的同一份目录。",
            FontSize = (double)FindResource("FontSizeHint"),
            Foreground = Res("HintTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 6),
        });

        foreach (var section in FeatureCatalog.FeaturesPageSections)
        {
            FeaturesList.Children.Add(new TextBlock
            {
                Text = section.Title,
                FontSize = (double)FindResource("FontSizeHint"),
                Foreground = Res("SecondaryTextBrush"),
                Margin = new Thickness(2, 8, 0, 2),
            });

            foreach (string id in section.Ids)
                if (FeatureCatalog.Find(id) is { } def) FeaturesList.Children.Add(FeatureRow(def));
        }
    }

    /// <summary>内置功能页的一行：图标 + 名字 + 一句说明；点了就收起面板再运行它。</summary>
    private Button FeatureRow(FeatureDef def)
    {
        var icon = new TextBlock
        {
            Text = IconCatalog.GetGlyph(def.Icon),
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            Foreground = Res("SecondaryTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        };

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = def.Name,
            FontSize = (double)FindResource("FontSizeBody"),
            Foreground = Res("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        texts.Children.Add(new TextBlock
        {
            Text = def.Description,
            FontSize = (double)FindResource("FontSizeHint"),
            Foreground = Res("HintTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var row = new Button
        {
            Style = (Style)FindResource("FeatureRowBtn"),
            Content = grid,
            ToolTip = def.Description,
        };
        AutomationProperties.SetName(row, def.Name);
        row.Click += (_, _) => OpenFeature(def);

        return row;
    }

    /// <summary>
    /// 点内置功能页的一行：和磁贴一样先用后收（钉住时留着），再交给 <see cref="FeatureRunner"/>。
    /// 停留页保持「内置功能」：下次打开面板还停在这里，接着点别的功能。
    /// </summary>
    private void OpenFeature(FeatureDef def)
    {
        Features.SuperPanel.CloseAfterUse();
        FeatureRunner.TryRun(def.DefaultReference, _invokeX, _invokeY);
    }

    /// <summary>左栏暂存区入口的提示带上草稿数（卡片数由 <see cref="StashPane"/> 报回来）。</summary>
    private void UpdateStashRail()
    {
        int count = StashView.Count;
        NavStashBtn.ToolTip = count == 0
            ? "暂存区：AI 写好的草稿停在这里（现在是空的）"
            : $"暂存区：{count} 份草稿（点开查看 / 试运行 / 采纳）";
        AutomationProperties.SetHelpText(NavStashBtn, count == 0 ? "空" : $"{count} 份草稿");
    }

    /// <summary>菜单交给面板窗口记账（钩子据此不关面板；悬浮项继续盖在上面）。</summary>
    internal void AttachMenu(ContextMenu menu) => TrackInteract(menu);

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // 搜索框 / 按钮自行处理，不拖窗口
        if (e.OriginalSource is DependencyObject d
            && (VisualTree.FindAncestor<Button>(d) != null || VisualTree.FindAncestor<TextBox>(d) != null)) return;
        try { DragMove(); }
        catch (InvalidOperationException) { /* 极快点击：按下时鼠标已抬起 */ }
        e.Handled = true;
    }

    private void Pin_Click(object sender, RoutedEventArgs e) => SetPinned(!_pinned);

    private void SetPinned(bool pinned)
    {
        _pinned = pinned;
        PinIcon.Text = pinned ? "\uE842" : "\uE840";
        PinBtn.Foreground = Res(pinned ? "PrimaryBrush" : "SecondaryTextBrush");
        PinBtn.ToolTip = pinned ? "取消钉住（当前：只有 ✕ / 这里 / CapsLock+T 才收）" : "钉住：点动作、右键编辑都不再收起面板";
        // 阶段 2：钉住态是钩子判 Esc / 点外关闭的依据，工具栏 Pin_Click 与右键菜单「钉住面板」
        // 都汇到这里，一处推送覆盖两个入口（构造期 _window 还没赋值会推 Empty，Show 后再推有效快照）。
        Features.SuperPanel.PublishMirror();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        Features.SuperPanel.CloseForFeature();

        // 和 CapsLock+\ / 托盘「设置」一致：打开设置，停在上次记住的导航页
        // （面板里的「面板设置…」才是显式跳到面板管理 → 场景）。
        // 钉住时面板保留；ConfigHelper 打开设置窗时把它挂成面板的 Owner（置顶跟随面板）。
        ConfigHelper.Open();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Features.SuperPanel.Close();
}
