using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Config;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 面板左栏的「暂存区」页（照 Quicker：暂存区是面板里的一个页面）。
/// 设置「动作 · 暂存区」（<see cref="StashSettingsView"/>）是同一份草稿的列表视图。
/// </summary>
/// <remarks>
/// <para>
/// 卡片来自 <see cref="DraftStore"/>（AI / 用户写进 <c>staging/</c> 的草稿）。**单击卡片直接运行**（照 Quicker），
/// 右键菜单才是「在编辑器中打开 / 采纳为新动作 / 覆盖原动作 / 删除」等。**未钉住时会弹模态框 / 编辑器
/// 的操作先关面板**；钉住时面板保留（不算关闭），编辑器 / 确认框带置顶标记抬到面板上面。
/// 读草稿失败这类页内轻提示不关面板、也不拿面板当 Owner。
/// </para>
/// <para>
/// 刷新按「草稿元数据 + program.json / files 的写入时间」签名判断：agent 用自己的 fs 工具直接改文件时
/// 不会更新 <c>draft.json</c>，只靠元数据会看不到变化。面板可见时 1 秒轮询一次。
/// </para>
/// </remarks>
public sealed partial class StashPane : UserControl
{
    private const int MaxCards = 200;

    private readonly DispatcherTimer _timer;
    private string _signature = "";
    private bool _active;

    public StashPane()
    {
        InitializeComponent();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += (_, _) => Reload(force: false);

        // 右键空白处：暂存区自己的页面菜单（卡片有自己的菜单，离得更近，优先）
        ContextMenu = BuildPageMenu();

        Unloaded += (_, _) => SetActive(false);
    }

    /// <summary>草稿数变化（面板左栏提示 / 页头计数用）。</summary>
    internal event Action? ItemsChanged;

    /// <summary>
    /// 只读预览（宿主进程）：草稿照常列出来，但卡片背后的写操作（编辑器 / 试运行 / 采纳 / 删除）
    /// 一律经 <c>panel.op stash.*</c> 转给提权进程——草稿目录、编辑器、自动化都只归它。
    /// </summary>
    internal bool PreviewMode { get; set; }

    /// <summary>当前列出的草稿数。</summary>
    internal int Count { get; private set; }

    /// <summary>页面是否在前台（在暂存区页且可见）。</summary>
    internal bool IsActive => _active;

    /// <summary>只刷新草稿计数（不建卡片）：面板预热 / 左栏提示用，卡片等真正切到暂存区页再建。</summary>
    internal void RefreshCount()
    {
        IReadOnlyList<DraftMeta> metas = ListMetas();
        Count = metas.Count;
        CountText.Text = Count == 0 ? "" : $"（{Count}）";
        EmptyBox.Visibility = Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemsChanged?.Invoke();
    }

    private static IReadOnlyList<DraftMeta> ListMetas()
    {
        IReadOnlyList<DraftMeta> metas;
        try { metas = DraftStore.List(); }
        catch (Exception ex)
        {
            AppLog.Warn("Stash", "读暂存目录失败：" + ex.Message);
            metas = Array.Empty<DraftMeta>();
        }

        // 目录名不合法的（手抄 / 外部工具留下的）当坏数据跳过：否则签名 / 卡片一读就抛，整个面板打不开
        var invalid = metas.Where(m => !DraftStore.IsValidId(m.Id)).ToList();
        if (invalid.Count > 0)
        {
            AppLog.Warn("Stash", $"跳过 {invalid.Count} 个 id 不合法的暂存目录：{string.Join(", ", invalid.Select(m => m.Id))}");
            metas = metas.Where(m => DraftStore.IsValidId(m.Id)).ToList();
        }
        return metas;
    }

    /// <summary>页面是否在前台：决定是否轮询草稿目录。</summary>
    internal void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            Reload(force: false);
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    /// <summary>重建卡片（签名没变时直接返回，除非 <paramref name="force"/>）。</summary>
    internal void Reload(bool force)
    {
        IReadOnlyList<DraftMeta> metas = ListMetas();

        string signature = string.Join("\n", metas.Select(Signature));
        if (!force && signature == _signature) return;
        _signature = signature;

        var actionCards = new List<UIElement>();
        var subCards = new List<UIElement>();
        int shown = 0;
        foreach (var meta in metas)
        {
            if (shown >= MaxCards) break;
            ActionProgram? program = null;
            try { program = DraftStore.Read(meta.Id).Program; }
            catch { /* 坏草稿也列出来，至少能删掉 */ }
            UIElement card = BuildCard(meta, program);
            if (meta.Kind == DraftKind.subaction) subCards.Add(card);
            else actionCards.Add(card);
            shown++;
        }

        Fill(ActionGrid, actionCards);
        Fill(SubGrid, subCards);

        ActionHeader.Text = $"动作（{actionCards.Count}）";
        SubHeader.Text = $"子动作（{subCards.Count}）";
        ActionHeader.Visibility = actionCards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ActionGrid.Visibility = actionCards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SubHeader.Visibility = subCards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SubGrid.Visibility = subCards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        Count = metas.Count;
        CountText.Text = Count == 0 ? "" : $"（{Count}）";
        EmptyBox.Visibility = Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ItemsChanged?.Invoke();
    }

    private static void Fill(TileGridPanel grid, List<UIElement> cards)
    {
        grid.Children.Clear();
        foreach (UIElement card in cards) grid.Children.Add(card);
    }

    /// <summary>
    /// 刷新签名：元数据 + program.json / files 目录的写入时间（agent 直接改文件时 draft.json 不会变）。
    /// </summary>
    private static string Signature(DraftMeta meta)
    {
        string programPath = DraftStore.ProgramPath(meta.Id);
        long programTicks = File.Exists(programPath) ? File.GetLastWriteTimeUtc(programPath).Ticks : 0;
        string filesDir = DraftStore.FilesDir(meta.Id);
        long filesTicks = Directory.Exists(filesDir) ? Directory.GetLastWriteTimeUtc(filesDir).Ticks : 0;

        return $"{meta.Id}:{meta.Title}:{meta.UpdatedAt}:{meta.SavedRevision}:{meta.PromotedActionId}:" +
               $"{meta.Kind}:{meta.BaseSubActionId}:{meta.PromotedSubActionId}:" +
               $"{meta.Summary}:{programTicks}:{filesTicks}";
    }

    // ============ 卡片 ============

    private Button BuildCard(DraftMeta meta, ActionProgram? program)
    {
        string title = DisplayName(meta, program);
        int steps = program?.Steps.Count ?? 0;

        (string status, Brush statusBrush) = meta.Status switch
        {
            DraftStatus.promoted => ("已采纳", Res("SuccessBrush")),
            DraftStatus.saved => ("已保存", Res("SecondaryTextBrush")),
            _ => ("草稿", Res("HintTextBrush")),
        };

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        content.Children.Add(new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = Res("SurfaceAltBrush"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = IconCatalog.GetGlyph(program?.Icon ?? IconCatalog.Default),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 17,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Res("TextBrush"),
            },
        });

        content.Children.Add(new TextBlock
        {
            Text = title,
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 12,
            MaxWidth = 92,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Res("TextBrush"),
        });

        var statusPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
        };
        statusPanel.Children.Add(new TextBlock
        {
            Text = steps > 0
                ? $"{status} · {(meta.Kind == DraftKind.subaction ? "子动作 · " : "")}{steps} 步"
                : status,
            FontSize = 10,
            Foreground = statusBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 92,
        });
        content.Children.Add(statusPanel);

        var btn = new Button
        {
            Style = (Style)FindResource("TileBtn"),
            Height = 82,
            Margin = new Thickness(0),
            Content = content,
            Tag = meta.Id,
            ToolTip = BuildTooltip(meta, program, steps),
        };
        AutomationProperties.SetName(btn, title);
        // 照 Quicker：单击卡片直接运行（编辑在右键菜单里）
        btn.Click += (_, _) => RunDraft(meta.Id);
        btn.ContextMenu = BuildCardMenu(meta, program);
        return btn;
    }

    private static string DisplayName(DraftMeta meta, ActionProgram? program) =>
        StashOps.DisplayName(meta, program);

    private static string BuildTooltip(DraftMeta meta, ActionProgram? program, int steps)
    {
        var lines = new List<string> { DisplayName(meta, program) };

        var parts = new List<string> { meta.Origin == "user" ? "手动创建" : "AI 编写" };
        if (meta.Kind == DraftKind.subaction)
        {
            int inputs = program?.Variables.Count(v => v.Direction == VariableDirection.input) ?? 0;
            int outputs = program?.Variables.Count(v => v.Direction == VariableDirection.output) ?? 0;
            parts.Add($"公共子动作 · 输入 {inputs} / 输出 {outputs}");
        }
        if (steps > 0) parts.Add($"{steps} 步");
        if (!string.IsNullOrWhiteSpace(meta.BaseActionId)) parts.Add($"来源动作 {meta.BaseActionId}");
        if (!string.IsNullOrWhiteSpace(meta.BaseSubActionId))
            parts.Add($"来源子动作 {SubActionStore.Load(meta.BaseSubActionId!)?.Name ?? meta.BaseSubActionId}");
        parts.Add("更新 " + FormatTime(meta.UpdatedAt));
        lines.Add(string.Join(" · ", parts));

        if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedActionId))
            lines.Add($"已采纳 → {ActionRegistry.FindById(meta.PromotedActionId)?.Name ?? meta.PromotedActionId}");
        if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedSubActionId))
            lines.Add($"已采纳 → {SubActionStore.Load(meta.PromotedSubActionId!)?.Name ?? meta.PromotedSubActionId}");

        string summary = meta.Summary ?? program?.Description ?? "";
        if (!string.IsNullOrWhiteSpace(summary)) lines.Add(summary);

        lines.Add("单击运行 · 右键更多");
        return string.Join("\n", lines);
    }

    // ============ 菜单 ============

    private ContextMenu BuildCardMenu(DraftMeta meta, ActionProgram? program)
    {
        if (meta.Kind == DraftKind.subaction)
            return BuildSubActionCardMenu(meta, program);

        var menu = new ContextMenu();
        Track(menu);

        Add(menu, "在编辑器中打开", () => OpenDraft(meta.Id));
        Add(menu, "试运行", () => RunDraft(meta.Id));
        // 草稿名与它采纳后的动作同名（都取 program.Name），Id 是草稿目录名。
        Add(menu, "复制名称", () => ClipboardCopy.Text(DisplayName(meta, program), "StashPane.CopyName"));
        Add(menu, "复制 Id", () => ClipboardCopy.Text(meta.Id, "StashPane.CopyId"));
        menu.Items.Add(new Separator());

        // 三项平级：采纳（只进动作库）/ 采纳到场景（顺手放上板）/ 覆盖来源动作。
        // 已采纳过的一份，第一项变成「另存为新动作」——「采纳到场景」会复用那一份，不会多造副本。
        Add(menu, meta.Status == DraftStatus.promoted ? "另存为新动作" : "采纳",
            () => Promote(meta.Id, "new"));
        AddAdoptToScene(menu, meta);
        if (!string.IsNullOrWhiteSpace(meta.BaseActionId))
            Add(menu, $"覆盖「{SourceName(meta)}」", () => Promote(meta.Id, "replace"));

        menu.Items.Add(new Separator());
        Add(menu, "打开草稿目录", () => OpenPath(DraftStore.DirectoryOf(meta.Id)));
        Add(menu, "删除草稿", () => DeleteDraft(meta.Id));
        menu.Items.Add(new Separator());
        Add(menu, "刷新", () => Reload(force: true));

        menu.Placement = PlacementMode.MousePoint;
        return menu;
    }

    private ContextMenu BuildSubActionCardMenu(DraftMeta meta, ActionProgram? program)
    {
        var menu = new ContextMenu();
        Track(menu);

        Add(menu, "在编辑器中打开", () => OpenDraft(meta.Id));
        Add(menu, "试运行", () => RunDraft(meta.Id));
        Add(menu, "复制名称", () => ClipboardCopy.Text(DisplayName(meta, program), "StashPane.CopyName"));
        Add(menu, "复制 Id", () => ClipboardCopy.Text(meta.Id, "StashPane.CopyId"));
        menu.Items.Add(new Separator());

        Add(menu, !string.IsNullOrWhiteSpace(meta.PromotedSubActionId) ? "另存为新子动作" : "采纳为公共子动作",
            () => Promote(meta.Id, "new"));
        if (!string.IsNullOrWhiteSpace(meta.BaseSubActionId))
            Add(menu, $"覆盖「{SourceSubActionName(meta)}」", () => Promote(meta.Id, "replace"));

        menu.Items.Add(new Separator());
        Add(menu, "打开草稿目录", () => OpenPath(DraftStore.DirectoryOf(meta.Id)));
        Add(menu, "删除草稿", () => DeleteDraft(meta.Id));
        menu.Items.Add(new Separator());
        Add(menu, "刷新", () => Reload(force: true));

        menu.Placement = PlacementMode.MousePoint;
        return menu;
    }

    private static string SourceSubActionName(DraftMeta meta)
    {
        string id = meta.BaseSubActionId ?? "";
        return SubActionStore.Load(id)?.Name is { Length: > 0 } name ? name : id;
    }

    /// <summary>「覆盖「X」」里的 X：来源动作名（动作已删就用 Id）。</summary>
    private static string SourceName(DraftMeta meta)
    {
        string id = meta.BaseActionId ?? "";
        return ActionRegistry.FindById(id)?.Name ?? id;
    }

    /// <summary>
    /// 「采纳到场景」：全局 › 场景（可嵌套子场景）› 分组。
    /// **只列全局场景**——上下文场景换了窗口就看不见，会让人以为采纳失败；放进上下文请用磁贴右键的「粘贴到」。
    /// </summary>
    private void AddAdoptToScene(ContextMenu menu, DraftMeta meta)
    {
        var scenes = PanelLibrary.Current.Global.Scenes;
        if (scenes.Count == 0) return;

        var root = MenuFx.Submenu(menu, "采纳到场景");
        int added = 0;
        foreach (var scene in scenes.Where(s => s.ParentId == null))
            added += AppendSceneGroups(root, scene, scenes, meta.Id);

        if (added == 0) menu.Items.Remove(root);
    }

    /// <summary>把一个场景（以及它的子场景）的分组挂到 <paramref name="parent"/> 下；返回加了几个分组项。</summary>
    private int AppendSceneGroups(ItemsControl parent, PanelSceneDto scene,
        IReadOnlyList<PanelSceneDto> all, string draftId)
    {
        var children = all.Where(s => s.ParentId == scene.Id).ToList();
        if (scene.Groups.Count == 0 && children.Count == 0) return 0;

        var node = MenuFx.Submenu(parent, scene.Name);
        int added = 0;
        foreach (var group in scene.Groups)
        {
            string groupId = group.Id;
            var item = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(group.Name) ? "开始" : group.Name,
                ToolTip = $"全局 · {scene.Name}",
            };
            item.Click += (_, _) => Dispatcher.InvokeAsync(() => AdoptToScene(draftId, groupId));
            node.Items.Add(item);
            added++;
        }

        foreach (var child in children) added += AppendSceneGroups(node, child, all, draftId);
        if (added == 0) parent.Items.Remove(node);
        return added;
    }

    private ContextMenu BuildPageMenu()
    {
        var menu = new ContextMenu();
        Track(menu);

        Add(menu, "刷新", () => Reload(force: true));
        Add(menu, "打开暂存目录", () => OpenPath(DraftStore.Root));
        menu.Items.Add(new Separator());
        Add(menu, "清空暂存区", ClearAll);
        Add(menu, "AI 接入设置", () =>
        {
            Features.SuperPanel.CloseForFeature();
            Features.ConfigHelper.OpenAi();
        });

        menu.Placement = PlacementMode.MousePoint;
        return menu;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload(force: true);

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = BuildPageMenu();
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>交给面板窗口记账：菜单打开时钩子不关面板、悬浮项继续盖在上面。</summary>
    private void Track(ContextMenu menu)
    {
        if (Window.GetWindow(this) is SuperPanelWindow panel) panel.AttachMenu(menu);
    }

    /// <summary>菜单项点击往往要弹模态框：推迟到菜单关掉之后的 Dispatcher 周期。</summary>
    private void Add(ContextMenu menu, string header, Action invoke)
    {
        var item = new MenuItem { Header = header };
        if (header.StartsWith("删除", StringComparison.Ordinal))
            item.Style = menu.TryFindResource("MenuItemDanger") as Style;
        item.Click += (_, _) => Dispatcher.InvokeAsync(invoke);
        menu.Items.Add(item);
    }

    // ============ 操作 ============

    private void OpenDraft(string id)
    {
        Features.SuperPanel.CloseForFeature();
        bool topmost = Features.SuperPanel.IsPinned;
        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashOpen, Id: id, Topmost: topmost));
            return;
        }

        StashOps.Open(id, topmost);
    }

    private void RunDraft(string id)
    {
        // 用完即收；钉住时「工具盘」不消失，见 SuperPanel.CloseAfterUse。
        Features.SuperPanel.CloseAfterUse();
        bool topmost = Features.SuperPanel.IsPinned;
        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashRun, Id: id, Topmost: topmost));
            return;
        }

        StashOps.Run(id, topmost);
    }

    private void Promote(string id, string mode)
    {
        // 覆盖原动作要弹差异确认框：未钉住先关面板；钉住时面板保留，确认框由 Topmost 标志抬到面板上面。
        Features.SuperPanel.CloseForFeature();
        bool topmost = Features.SuperPanel.IsPinned;

        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashPromote, Id: id, Kind: mode, Topmost: topmost));
            return;
        }

        StashOps.Promote(id, mode, topmost: topmost);
        Reload(force: true);
    }

    /// <summary>
    /// 「采纳到场景」：未钉住面板先收掉并记成「下次打开停在那个分组」；钉住时原地切到动作页对应分组。
    /// 已经采纳过的那一份由 <see cref="StashOps.Promote"/> 复用，不会多造一个同名动作。
    /// </summary>
    private void AdoptToScene(string id, string groupId)
    {
        Features.SuperPanel.CloseForFeature();
        Features.SuperPanel.OpenOnGroup(groupId);
        bool topmost = Features.SuperPanel.IsPinned;

        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashPromote, Id: id, Kind: "new",
                GroupId: groupId, Topmost: topmost));
            return;
        }

        StashOps.Promote(id, "new", groupId, topmost);
    }

    private void DeleteDraft(string id)
    {
        Features.SuperPanel.CloseForFeature();
        bool topmost = Features.SuperPanel.IsPinned;
        DraftMeta? meta = DraftStore.Find(id);
        if (meta == null) return;
        if (!AiUi.Confirm("删除草稿", StashOps.DeleteConfirmMessage(meta),
                danger: true, okText: "删除", topmost: topmost))
            return;

        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashDelete, Id: id, Topmost: topmost));
            return;
        }

        StashOps.Delete(id, topmost);
        Reload(force: true);
    }

    private void ClearAll()
    {
        Features.SuperPanel.CloseForFeature();
        bool topmost = Features.SuperPanel.IsPinned;
        if (PreviewMode)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashClear, Topmost: topmost));
            return;
        }

        StashOps.ClearAll(topmost);
        Reload(force: true);
    }

    // ============ 小工具 ============

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private static string FormatTime(string value)
    {
        if (DateTime.TryParse(value, out var time))
            return time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("MM-dd HH:mm");
        return value;
    }

    private static void OpenPath(string path)
    {
        // 打开外部资源管理器窗口：未钉住先收起面板（用户预期是「打开目录」后回到桌面）；钉住时保留面板。
        Features.SuperPanel.CloseForFeature();
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开失败：" + ex.Message, "暂存区", 3000, ToastKind.error);
        }
    }
}
