using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LTools.Core;
using LTools.Features.CapturePro;
using LTools.Features.CapturePro.Collage;
using LTools.Features.CapturePro.ImageEdit;
using LTools.Features.CapturePro.Split;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views.CapturePro;

/// <summary>
/// 贴图的右键菜单与分组 / 多选：菜单只在按下时现建（见 <see cref="Window_RightDown"/>）。
/// </summary>
public partial class CapturePinWindow
{
    // ============ 分组 / 多选 ============

    /// <summary>换分组（由 <see cref="CapturePinManager.MoveToGroup"/> 调；只管显示，藏 / 显在那边）。</summary>
    internal void SetGroup(string group)
    {
        _group = string.IsNullOrWhiteSpace(group) ? PinGroups.Default : group;
        RefreshBadges();
    }

    /// <summary>多选状态（由 <see cref="CapturePinManager"/> 调）。</summary>
    internal void SetSelected(bool on)
    {
        if (_selected == on) return;
        _selected = on;
        ApplyFrame();
        SyncShadow();          // 活动态的阴影色也跟着换
        RefreshBadges();
    }

    /// <summary>
    /// 左上角两枚徽标：已选 + 分组名（默认组不显示，免得每张都挂一行）。
    /// 缩略图方块里一律收起——83 DIP 的方块会被盖掉一半。
    /// </summary>
    private void RefreshBadges()
    {
        SelectionBadge.Visibility = _selected && !_thumb ? Visibility.Visible : Visibility.Collapsed;

        bool named = !_thumb && !PinGroups.Same(_group, PinGroups.Default);
        GroupBadgeText.Text = _group;
        GroupBadge.Visibility = named ? Visibility.Visible : Visibility.Collapsed;
    }

    // ============ 右键菜单 ============

    /// <summary>右键菜单现在是否开着（管理器 / 钩子的「点外关闭」要用）。</summary>
    internal bool IsMenuOpen => _menu is { IsOpen: true };

    /// <summary>
    /// 这一下点击（物理屏幕像素）是不是**真的**给了这张菜单：点在菜单窗口里，而且菜单就压在这个点上。
    /// </summary>
    internal bool MenuHoldsPoint(int screenX, int screenY) =>
        MenuGeometry.HoldsPoint(_menu, screenX, screenY);

    /// <summary>由钩子送回来的点击调：关掉菜单。</summary>
    internal void CloseMenuNow()
    {
        var menu = _menu;
        if (menu == null || !menu.IsOpen) return;

        try { menu.IsOpen = false; } catch (Exception) { /* 已经关了 */ }
    }

    /// <summary>
    /// 菜单在**按下时**装好：WPF 的菜单服务在 <c>ContextMenuOpening</c> 触发时已经取过菜单，
    /// 那里现赋的话第一次右键只会存下菜单、不弹出（与步骤列表同一个坑）。
    /// </summary>
    private void Window_RightDown(object sender, MouseButtonEventArgs e)
    {
        // 照上游 showContextMenu 的第一句：弹菜单前先退出收顶部（窗口回到手柄下方）。
        ExitHideToTop();
        RaiseToTop();
        PinStacking.Promote(this);
        ContextMenu = BuildMenu();
    }

    /// <summary>
    /// 在光标处弹出贴图右键菜单：收顶部那条手柄是独立窗口，没有自己的 <c>ContextMenu</c> 链路，
    /// 右键时由它调这里（照上游手柄把右键转给 <c>showContextMenu</c>）。
    /// </summary>
    internal void ShowPinMenuAtCursor()
    {
        var menu = BuildMenu();
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private ContextMenu BuildMenu()
    {
        _menu?.IsOpen = false;

        var menu = new ContextMenu { PlacementTarget = this };

        // 贴图是 WS_EX_NOACTIVATE：菜单 popup 拿不到「窗口之外」的鼠标捕获，WPF 自己的
        // 「点外部关闭」永远不触发（与悬浮窗 / 面板同一个坑）。菜单开 / 关推给执行器的鼠标钩子，
        // 由它把每一下按下的坐标送回来判，见 CapturePinManager 的「点外关闭」。
        // 子菜单是另一个 popup 窗口，但活不过根菜单：状态只按根菜单的开 / 关发，
        // 判断「点在菜单里」时 MenuGeometry.HoldsPoint 会把已展开的子菜单一起算进来。
        menu.Opened += (_, _) => CapturePinManager.MenuOpened();
        menu.Closed += (_, _) => CapturePinManager.MenuClosed();

        // 实时贴图：最上面一个「转成普通贴图」的出口，其余会破坏「跟着刷新」的项一律置灰
        if (_live)
        {
            var stop = new MenuItem { Header = "转为图像（停止实时）" };
            stop.Click += (_, _) => StopLive();
            menu.Items.Add(stop);
            menu.Items.Add(new Separator());
        }

        var copy = new MenuItem { Header = PinShortcuts.WithChord("复制图片", PinShortcutAction.Copy) };
        copy.Click += (_, _) => CopyImage();
        menu.Items.Add(copy);

        // 文字 / 色卡贴图另有「复制原文」：照上游 copyOriginalContent（复制的是原文本，不是渲染出来的图）
        if (_cardKind != PinContentKind.Image && _cardText.Length > 0)
        {
            var copyText = new MenuItem { Header = PinShortcuts.WithChord("复制原文", PinShortcutAction.CopyOriginal) };
            copyText.Click += (_, _) => NativeClipboard.SetText(_cardText);
            menu.Items.Add(copyText);
        }

        var save = new MenuItem { Header = PinShortcuts.WithChord("另存为…", PinShortcutAction.SaveAs) };
        save.Click += (_, _) =>
        {
            string blocked = PinTranslationImageBlockReason();
            if (blocked.Length > 0)
            {
                ToastService.Show(blocked, "贴图翻译", 3200, ToastKind.warning, key: "pin-translate");
                return;
            }

            CaptureSave.TrySave(null, ComposeContent());
        };
        menu.Items.Add(save);

        // 标注这张贴图：覆盖层开在它上面，标完换回内容（菜单必须先收起，ShowDialog 挂在开着
        // 的 Popup 上会让菜单看不见也点不动）
        var annotate = new MenuItem { Header = PinShortcuts.WithChord("标注…", PinShortcutAction.Annotate), IsEnabled = !_live };
        annotate.Click += (_, _) =>
        {
            _menu?.IsOpen = false;
            Dispatcher.BeginInvoke(new Action(AnnotateContent),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.Items.Add(annotate);

        // 在图片编辑窗里打开这张贴图（内容取自贴图历史的 png；实时贴图没有静态图，置灰）
        var edit = new MenuItem
        {
            Header = "在编辑器中打开…",
            IsEnabled = !_live && PinId.Length > 0 && _cardKind == PinContentKind.Image,
        };
        edit.Click += (_, _) =>
        {
            _menu?.IsOpen = false;
            string id = PinId;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ImageEditSession.OpenPinned(id))
                    ToastService.Show("这张贴图没有可编辑的图片文件", "图片编辑", 2200, ToastKind.warning);
            }), System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.Items.Add(edit);

        // 把这张贴图丢进切图窗（与「在编辑器中打开」同一口径：内容取自当前显示的图）
        var split = new MenuItem
        {
            Header = "切图…",
            IsEnabled = !_live && _cardKind == PinContentKind.Image,
        };
        split.Click += (_, _) =>
        {
            _menu?.IsOpen = false;
            var content = _content;
            Dispatcher.BeginInvoke(new Action(() => SplitSession.OpenImage(content, "贴图")),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.Items.Add(split);

        // 把这张贴图加进拼接（与「切图…」同一口径：内容取自当前显示的图）
        var collage = new MenuItem
        {
            Header = "拼接图像…",
            IsEnabled = !_live && _cardKind == PinContentKind.Image,
        };
        collage.Click += (_, _) =>
        {
            _menu?.IsOpen = false;
            var content = _content;
            Dispatcher.BeginInvoke(new Action(() => CollageSession.OpenImage(content, "贴图")),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.Items.Add(collage);

        // 显示文字：在贴图上跑一次 OCR，把文字按原行框铺回原图（照上游
        // show_text_recognition_results）。尺寸过大 / 识别中不给点，也不假装有结果。
        // 勾选看文字层是否真的开着（OcrActive），不看识别缓存是否就绪（缓存 Ready 但已关时不勾）。
        // 贴图不抢焦点、Ctrl+C 走不到这里，所以「复制所选 / 复制全文」就摆在这份菜单里。
        PinOcrPhase ocrPhase = OcrPhase;
        PinOcr.MenuState ocrMenu = PinOcr.Menu(ocrPhase, OcrActive);
        var ocr = new MenuItem
        {
            Header = PinShortcuts.WithChord(ocrMenu.Label, PinShortcutAction.Ocr),
            IsCheckable = ocrPhase != PinOcrPhase.TooLarge,
            IsChecked = ocrMenu.Checked,
            IsEnabled = !_live && ocrMenu.Enabled,
            ToolTip = "按原图行框把识别出的文字铺回去（原图作底）；双击一行可直接复制，勾上时再点一次退出",
        };
        ocr.Click += (_, _) => ToggleOcrMode();
        menu.Items.Add(ocr);

        if (OcrActive)
        {
            bool translationView = IsPinTranslationViewing;
            var copySelection = new MenuItem
            {
                Header = translationView ? "复制所选译文" : PinOcr.CopySelectionLabel,
                IsEnabled = translationView
                    ? PinTranslationHasSelection
                    : _ocrModel is { HasSelection: true },
            };
            copySelection.Click += (_, _) => CopyOcrSelection();
            menu.Items.Add(copySelection);

            var copyAll = new MenuItem
            {
                Header = translationView ? "复制全部译文" : PinOcr.CopyAllLabel,
                IsEnabled = translationView
                    ? _translatedLines != null && _translatedLines.Any(line => line.Length > 0)
                    : _ocrText.Length > 0,
            };
            copyAll.Click += (_, _) => CopyOcrAll();
            menu.Items.Add(copyAll);
        }

        AddTranslationMenu(menu);
        AddLoadMenu(menu);

        var zoom = MenuFx.Submenu(menu, "缩放");
        zoom.IsEnabled = !_live;
        zoom.Items.Add(new MenuItem { Header = $"当前 {PinMath.ZoomPercent(_zoom)}%", IsEnabled = false });
        zoom.Items.Add(new Separator());

        double fitZoom = PinMath.FitZoom(new Size(_baseWidth, _baseHeight), CurrentWorkArea().Size);
        var fit = new MenuItem { Header = "适应窗口" };
        fit.Click += (_, _) => SetZoom(fitZoom);
        zoom.Items.Add(fit);

        AddZoom(zoom, "100%", 1);
        AddZoom(zoom, "50%", 0.5);
        AddZoom(zoom, "200%", 2);
        AddZoom(zoom, "400%", 4);

        var opacity = MenuFx.Submenu(menu, "不透明度");
        AddOpacity(opacity, "100%", 1);
        AddOpacity(opacity, "80%", 0.8);
        AddOpacity(opacity, "60%", 0.6);
        AddOpacity(opacity, "40%", 0.4);

        menu.Items.Add(new Separator());

        AddGroupMenu(menu);
        AddBatchMenu(menu);

        menu.Items.Add(new Separator());

        var pin = new MenuItem { Header = PinShortcuts.WithChord("置顶", PinShortcutAction.AlwaysOnTop), IsCheckable = true, IsChecked = Topmost };
        pin.Click += (_, _) =>
        {
            Topmost = !Topmost;
            RaiseToTop();
            _ctBar?.SetTopmost(Topmost);   // 穿透控件是同级窗口，置顶态要跟贴图一致
        };
        menu.Items.Add(pin);

        // 点击穿透：开着一张点不到的图时，旁边会浮出「不透明度 / 移动 / 退出」三个控件
        // （见 CapturePinWindow.ClickThrough.cs）。实时贴图不参加——它跟着源窗口刷新，
        // 点不到就没法转回普通贴图了。
        var clickThrough = new MenuItem
        {
            Header = PinShortcuts.WithChord("点击穿透", PinShortcutAction.ClickThrough),
            IsCheckable = true,
            IsChecked = _clickThrough,
            IsEnabled = !_live,
        };
        clickThrough.Click += (_, _) => SetClickThrough(!_clickThrough);
        menu.Items.Add(clickThrough);

        var locked = new MenuItem { Header = PinShortcuts.WithChord("锁定位置", PinShortcutAction.Lock), IsCheckable = true, IsChecked = _locked };
        locked.Click += (_, _) => SetLocked(!_locked);
        menu.Items.Add(locked);

        // 边框 / 阴影：每张贴图自己的状态（照上游 PinnedWindowRecord.showBorder / showShadow），
        // 存进贴图历史，贴回时保持原样；实时贴图不画边框（内容每拍都在换）。
        var border = new MenuItem
        {
            Header = PinShortcuts.WithChord("显示边框", PinShortcutAction.ShowBorder),
            IsCheckable = true,
            IsChecked = !_live && _showBorder,
            IsEnabled = !_live,
        };
        border.Click += (_, _) => SetShowBorder(!_showBorder);
        menu.Items.Add(border);

        var shadow = new MenuItem { Header = PinShortcuts.WithChord("显示阴影", PinShortcutAction.ShowShadow), IsCheckable = true, IsChecked = _showShadow };
        shadow.Click += (_, _) => SetShowShadow(!_showShadow);
        menu.Items.Add(shadow);

        // 局部显示：长截图钉在屏幕上比屏幕还大时用——取景框固定，拖着看
        var viewport = new MenuItem
        {
            Header = "局部显示",
            IsCheckable = true,
            IsChecked = _viewport,
            IsEnabled = !_live,
        };
        viewport.Click += (_, _) => SetViewport(!_viewport);
        menu.Items.Add(viewport);

        // 缩略图模式：缩成一个小方块让开路（与局部显示互斥，双击方块可还原）
        var thumb = new MenuItem
        {
            Header = PinShortcuts.WithChord("缩略图模式", PinShortcutAction.Thumbnail),
            IsCheckable = true,
            IsChecked = _thumb,
            IsEnabled = !_live,
        };
        thumb.Click += (_, _) => SetThumbnail(!_thumb);
        menu.Items.Add(thumb);

        // 收到屏幕顶部：只留一条手柄，鼠标靠近再展开（照上游 hide_to_top）
        var hideTop = new MenuItem
        {
            Header = PinShortcuts.WithChord("收到屏幕顶部", PinShortcutAction.HideToTop),
            IsCheckable = true,
            IsChecked = HideToTopActive,
            IsEnabled = !_live,
        };
        hideTop.Click += (_, _) => ToggleHideToTop();
        menu.Items.Add(hideTop);

        // 成组移动：只有一张时没有「组」，置灰（开关本身记着，等第二张贴上来才生效）
        var group = new MenuItem
        {
            Header = "成组移动",
            IsCheckable = true,
            IsChecked = CapturePinManager.GroupMove,
            IsEnabled = CapturePinManager.Count > 1,
        };
        group.Click += (_, _) => CapturePinManager.GroupMove = !CapturePinManager.GroupMove;
        menu.Items.Add(group);

        menu.Items.Add(new Separator());

        var manager = new MenuItem { Header = "贴图管理…" };
        manager.Click += (_, _) => PinManagerWindow.Toggle();
        menu.Items.Add(manager);

        var textStyle = new MenuItem { Header = "文字样式…" };
        textStyle.Click += (_, _) =>
        {
            _menu?.IsOpen = false;      // 模态框不能挂在开着的 popup 上
            Dispatcher.BeginInvoke(new Action(() => PinTextStyleWindow.Show(this)),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.Items.Add(textStyle);

        var close = new MenuItem { Header = PinShortcuts.WithChord("关闭", PinShortcutAction.Close) };
        close.Click += (_, _) => RequestUserClose();
        menu.Items.Add(close);

        var closeAll = new MenuItem { Header = "关闭全部贴图" };
        closeAll.Click += (_, _) => CapturePinManager.CloseAll();
        menu.Items.Add(closeAll);

        _menu = menu;
        return menu;
    }

    private void AddZoom(ItemsControl parent, string header, double zoom)
    {
        var item = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = Math.Abs(_zoom - zoom) < 0.0005,
        };
        item.Click += (_, _) => SetZoom(zoom);
        parent.Items.Add(item);
    }

    /// <summary>
    /// 「分组」子菜单：先「移到」（勾的是这张图现在的组），再「只看」（勾的是当前的过滤），
    /// 中间夹「新建分组并移入…」（建完直接挪过去，省一步）。
    /// </summary>
    private void AddGroupMenu(ContextMenu menu)
    {
        var root = MenuFx.Submenu(menu, "分组");
        root.IsEnabled = !_live;               // 实时贴图换组 = 藏起来，等于把「跟着看」关掉了

        // 分组只是「显隐开关 + 组内叠放顺序」，不是一整套可以整体贴回 / 收起的东西：
        // 最后一张关掉后组名会从这份菜单消失（记录里还留着），要贴回来走贴图管理或恢复上一张。
        root.ToolTip = "分组 = 显隐开关（只看某组）+ 组内叠放顺序；关掉最后一张贴图，这个组名会消失，"
            + "贴回来用「贴图管理 → 批量贴到屏幕」或快捷键「恢复上一张关闭的贴图」（默认 Ctrl+F3）";

        foreach (var name in CapturePinManager.Groups)
        {
            string target = name;
            var item = new MenuItem
            {
                Header = $"移到「{name}」",
                IsCheckable = true,
                IsChecked = PinGroups.Same(target, _group),
            };
            item.Click += (_, _) => MoveToGroup(target);
            root.Items.Add(item);
        }

        var create = new MenuItem { Header = "新建分组并移入…" };
        create.Click += (_, _) =>
        {
            _menu?.IsOpen = false;      // 模态输入框不能挂在开着的 popup 上
            Dispatcher.BeginInvoke(new Action(NewGroupAndMove),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        root.Items.Add(create);

        root.Items.Add(new Separator());

        var all = new MenuItem
        {
            Header = "显示全部分组",
            IsCheckable = true,
            IsChecked = CapturePinManager.ActiveGroup == null,
        };
        all.Click += (_, _) => CapturePinManager.SetActiveGroup(null);
        root.Items.Add(all);

        foreach (var name in CapturePinManager.Groups)
        {
            string target = name;
            var item = new MenuItem
            {
                Header = $"只看「{name}」",
                IsCheckable = true,
                IsChecked = PinGroups.Same(target, CapturePinManager.ActiveGroup),
            };
            item.Click += (_, _) => CapturePinManager.SetActiveGroup(target);
            root.Items.Add(item);
        }
    }

    /// <summary>挪到某个分组；挪出当前正看着的组会当场藏起来，给一句 toast 免得像「贴图丢了」。</summary>
    private void MoveToGroup(string group)
    {
        CapturePinManager.MoveToGroup(this, group);
        if (!IsVisible && CapturePinManager.ActiveGroup != null)
            ToastService.Show($"已移到「{_group}」，当前只看「{CapturePinManager.ActiveGroup}」",
                "贴图分组", 2600, ToastKind.info, key: "pin-group");
    }

    /// <summary>弹输入框建一个新分组并把这张图挪进去（贴图是 Topmost 且不抢焦点，框必须自己置顶）。</summary>
    private void NewGroupAndMove()
    {
        var (ok, value) = InputDialog.Show(null, "新建分组",
            $"分组名（最多 {PinGroups.MaxName} 字）", "", topmost: true);
        if (!ok) return;

        string? name = CapturePinManager.CreateGroup(value);
        if (name == null)
        {
            ToastService.Show("分组名不能为空", "贴图分组", 2400, ToastKind.warning);
            return;
        }

        MoveToGroup(name);
    }

    /// <summary>
    /// 「批量」子菜单：全选 / 取消 / 关闭 / 另存 / 锁定 / 缩略图，全部作用在多选上。
    /// 一张没选时后四项置灰；贴图不抢焦点、收不到键盘，所以底部留一句「Ctrl+单击」的提示。
    /// </summary>
    private void AddBatchMenu(ContextMenu menu)
    {
        int count = CapturePinManager.Selected.Count;
        var root = MenuFx.Submenu(menu, count > 0 ? $"批量（已选 {count} 张）" : "批量");

        var all = new MenuItem { Header = "全选", IsEnabled = CapturePinManager.Visible.Count > 0 };
        all.Click += (_, _) => CapturePinManager.SelectAll();
        root.Items.Add(all);

        var none = new MenuItem { Header = "取消选择", IsEnabled = count > 0 };
        none.Click += (_, _) => CapturePinManager.ClearSelection();
        root.Items.Add(none);

        root.Items.Add(new Separator());

        var close = new MenuItem
        {
            Header = count > 0 ? $"关闭所选（{count} 张）" : "关闭所选",
            IsEnabled = count > 0,
        };
        close.Click += (_, _) => CapturePinManager.CloseSelected();
        root.Items.Add(close);

        // 另存要弹文件夹选择，先收起菜单（模态框挂在开着的 popup 上会点不动）
        var save = new MenuItem { Header = "另存所选…", IsEnabled = count > 0 };
        save.Click += (_, _) =>
        {
            var images = CapturePinManager.Selected.Select(p => p.Image).ToArray();
            _menu?.IsOpen = false;
            Dispatcher.BeginInvoke(new Action(() => CaptureSave.TrySaveMany(null, images)),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        root.Items.Add(save);

        // 复制为文件：剪贴板里放文件列表（照上游 copyPinnedWindowFiles → ClipboardFileCache）
        var copyFiles = new MenuItem { Header = "复制所选为文件", IsEnabled = count > 0 };
        copyFiles.Click += (_, _) =>
        {
            var images = CapturePinManager.Selected.Select(p => p.Image).ToArray();
            int copied = PinCopyCache.Copy(images);
            if (copied == 0)
            {
                ToastService.Show("复制文件失败", "贴图", 3600, ToastKind.warning, key: "pin-copy-files");
            }
        };
        root.Items.Add(copyFiles);

        bool allLocked = count > 0 && CapturePinManager.Selected.All(p => p.Locked);
        var locked = new MenuItem
        {
            Header = allLocked ? "解锁所选" : "锁定所选",
            IsEnabled = count > 0,
        };
        locked.Click += (_, _) => CapturePinManager.SetSelectedLocked(!allLocked);
        root.Items.Add(locked);

        bool allThumb = count > 0 && CapturePinManager.Selected.All(p => p.Thumbnail);
        var thumb = new MenuItem
        {
            Header = allThumb ? "还原所选" : "缩略图所选",
            IsEnabled = count > 0,
        };
        thumb.Click += (_, _) => CapturePinManager.SetSelectedThumbnail(!allThumb);
        root.Items.Add(thumb);

        bool allHideTop = count > 0 && CapturePinManager.Selected.All(p => p.HideToTopActive);
        var hideTop = new MenuItem
        {
            Header = allHideTop ? "展开所选" : "收顶部所选",
            IsEnabled = count > 0,
        };
        hideTop.Click += (_, _) => CapturePinManager.SetSelectedHideToTop(!allHideTop);
        root.Items.Add(hideTop);

        root.Items.Add(new Separator());
        root.Items.Add(new MenuItem { Header = "按住 Ctrl 再单击可多选", IsEnabled = false });
    }

    private void AddOpacity(ItemsControl parent, string header, double opacity)
    {
        var item = new MenuItem { Header = header };
        // 菜单改的是**用户不透明度**；穿透态下生效的是它自己那份（见 ApplyEffectiveOpacity）
        item.Click += (_, _) => SetOpacityPercent((int)Math.Round(opacity * 100));
        parent.Items.Add(item);
    }

    /// <summary>锁定：不拖动、不缩放，边框亮起来告诉用户「这是锁住的」。</summary>
    public void SetLocked(bool locked)
    {
        if (locked) ExitHideToTop();          // 锁定要看得见整块贴图；收顶部状态先退出
        _locked = locked;
        ApplyFrame();
        SyncShadow();                          // 锁定的阴影色（locked_shadow_color）也要立刻换
        if (locked && (_dragging || _panning || _maybeSelect))
        {
            _dragging = false;
            _panning = false;
            _maybeSelect = false;
            EndShake(true);
            FlushReflowAfterDrag();
            CapturePinManager.EndMove();
            try { ReleaseMouseCapture(); } catch { /* 未捕获 */ }
        }
        _ctBar?.SetLocked(locked);
        ApplyCursor();
    }

    private void AddTranslationMenu(ContextMenu menu)
    {
        PinTranslationMenuState state = _translationState.Menu();
        var root = MenuFx.Submenu(menu, "翻译");
        root.IsEnabled = !_live;
        root.ToolTip = "识别贴图上的文字并翻译；译文用原图回填 + 源版面排版，可划选复制、原文 / 译文切换";

        string status = state.StatusText;
        if (_translationTarget.Length > 0 && _translationState.HasSession)
            status += " · 目标 " + TranslationLanguages.LabelOf(_translationTarget);
        root.Items.Add(new MenuItem { Header = status, IsEnabled = false });
        root.Items.Add(new Separator());

        bool canStart = _translationSession != null || OcrCanRecognize;
        var primary = new MenuItem
        {
            Header = PinShortcuts.WithChord(state.PrimaryLabel, PinShortcutAction.Translate),
            IsEnabled = !_live && canStart && state.PrimaryEnabled,
        };
        primary.Click += (_, _) => TogglePinTranslation();
        root.Items.Add(primary);

        if (state.ShowTranslationVisible)
        {
            var showTranslation = new MenuItem
            {
                Header = "显示译文",
                IsCheckable = true,
                IsChecked = state.ShowTranslationChecked,
                IsEnabled = !_live,
                ToolTip = "切到译文层（再点一次切回原文文字层）；切回原文保留翻译结果与进行中的会话",
            };
            showTranslation.Click += (_, _) => TogglePinTranslationView();
            root.Items.Add(showTranslation);
        }

        if (state.RestartVisible)
        {
            var restart = new MenuItem
            {
                Header = "重新翻译",
                IsEnabled = !_live,
                ToolTip = "丢弃当前译文重新请求（配置 / 源文本没变时命中缓存，不重复发请求）",
            };
            restart.Click += (_, _) => RestartPinTranslation();
            root.Items.Add(restart);
        }
    }

    private void CopyImage()
    {
        string blocked = PinTranslationImageBlockReason();
        if (blocked.Length > 0)
        {
            ToastService.Show(blocked, "贴图翻译", 3200, ToastKind.warning, key: "pin-translate");
            return;
        }
        // 走统一的「截图输出」：勾了「复制贴图时自动保存」就顺带存一份，
        // 勾了「复制图片文件到剪贴板」就把那个文件也放进去（贴图没有抓图时的窗口名，模板里 {AN}/{WN} 回落 Unknown）。
        // 落位按**当前窗口矩形**（可能被缩放过）+ 贴图自带的外观写进元数据，
        // 这样「复制贴图 → 贴剪贴板」能贴回现在这个位置，圆角 / 阴影 / 棋盘格也一起回来（照上游）。
        var capture = new ClipboardCapture(PhysicalArea(), _appearance,
            _checkerboard || _appearance.HasShape);
        if (!CaptureSave.CopyImage(ComposeContent(), ExportSettings.ScenarioCopyPinned, default, capture))
            ToastService.Show("复制贴图失败", "贴图", ToastService.LongMs, ToastKind.error);
    }
}
