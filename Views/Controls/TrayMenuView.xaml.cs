using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Tray;

namespace LTools.Views.Controls;

/// <summary>
/// 设置里的「托盘菜单」页：编辑右键菜单的条目与顺序。
/// </summary>
/// <remarks>
/// <para>
/// 只写 <c>configs/ui.json</c> 的 <c>TrayMenu</c>；<c>null</c> = 默认菜单。执行器收到宿主的
/// <c>config.changed</c> 后重建托盘菜单，所以这里改完立即生效，不用重启。
/// </para>
/// <para>
/// 「添加功能 / 动作…」直接复用 <see cref="ActionPoolPicker"/>：它本来就把内置功能与动作库放在
/// 同一份可搜索列表里，内置功能带参数时还会弹参数对话框。托盘命令与分隔线走各自的按钮。
/// </para>
/// </remarks>
public partial class TrayMenuView : UserControl
{
    private readonly ObservableCollection<TrayRow> _rows = new();
    private string? _signature;

    public TrayMenuView()
    {
        InitializeComponent();
        EntryList.ItemsSource = _rows;

        // 页面是惰性建的：第一次进来就加载；之后切回来重新读（别处 / 导入配置可能改过）。
        // 两个入口（Loaded / 重新可见）都走同一个延迟填充：先让页面出来，行在下一帧补上；
        // 排队期间反复触发只铺一遍（首次打开因此不再卡在两三百毫秒的建行上）。
        Loaded += (_, _) => { if (IsVisible) DeferredFill.AfterPaint(this, Reload); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) DeferredFill.AfterPaint(this, Reload); };
    }

    /// <summary>从 <c>ui.json</c> 重新读菜单并铺列表（切页 / 改完 / 恢复默认后调用）。</summary>
    public void Reload()
    {
        var items = TrayMenuCatalog.Normalize(UiStore.Read(ConfigStore.Anchor).TrayMenu?.Items);
        string signature = string.Join("|", items.Select(i => $"{i.Kind}:{i.Ref}"));
        if (signature == _signature) return;
        _signature = signature;

        _rows.Clear();
        for (int i = 0; i < items.Count; i++)
            _rows.Add(new TrayRow(items[i], i, items.Count));

        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<TrayMenuItemFile> CurrentItems() =>
        _rows.Select(row => new TrayMenuItemFile { Kind = row.Item.Kind, Ref = row.Item.Ref }).ToList();

    private void Save(IReadOnlyList<TrayMenuItemFile> items)
    {
        var normalized = TrayMenuCatalog.Normalize(items);
        UiStore.Modify(ConfigStore.Anchor, ui => ui.TrayMenu = new TrayMenuFile { Items = normalized });
        Reload();
    }

    private void AddFeature_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var picker = new ActionPoolPicker(owner, "添加到托盘菜单");
        if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.Result)) return;

        string reference = picker.Result!;
        var items = CurrentItems();
        items.Add(new TrayMenuItemFile
        {
            Kind = FeatureCatalog.IsFeatureRef(reference) ? TrayMenuKinds.Feature : TrayMenuKinds.Action,
            Ref = reference,
        });
        Save(items);
    }

    private void AddCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;

        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
        };

        foreach (var command in TrayMenuCatalog.Commands)
        {
            var item = new MenuItem
            {
                Header = command.Name,
                ToolTip = command.Description,
                Tag = command.Key,
            };
            item.Click += (_, _) =>
            {
                var items = CurrentItems();
                items.Add(new TrayMenuItemFile { Kind = TrayMenuKinds.Command, Ref = command.Key });
                Save(items);
            };
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void AddSeparator_Click(object sender, RoutedEventArgs e)
    {
        var items = CurrentItems();
        items.Add(new TrayMenuItemFile { Kind = TrayMenuKinds.Separator });
        Save(items);
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(sender, -1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(sender, +1);

    private void Move(object sender, int delta)
    {
        if ((sender as Button)?.Tag is not TrayRow row) return;
        int index = _rows.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _rows.Count) return;

        var items = CurrentItems();
        (items[index], items[target]) = (items[target], items[index]);
        Save(items);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not TrayRow row) return;
        int index = _rows.IndexOf(row);
        if (index < 0) return;

        var items = CurrentItems();
        items.RemoveAt(index);
        Save(items);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (!ConfirmDialog.Confirm(owner, "恢复默认托盘菜单",
                "把右键菜单恢复成默认条目？当前的增删与顺序会丢掉。", okText: "恢复默认"))
            return;

        UiStore.Modify(ConfigStore.Anchor, ui => ui.TrayMenu = null);
        Reload();
    }

    /// <summary>列表里的一行：标题 / 类型 / 图标来自 <see cref="TrayMenuCatalog"/>，只负责展示。</summary>
    internal sealed class TrayRow
    {
        public TrayRow(TrayMenuItemFile item, int index, int count)
        {
            Item = item;
            Title = TrayMenuCatalog.TitleOf(item);
            KindLabel = TrayMenuCatalog.KindLabelOf(item);
            string icon = TrayMenuCatalog.IconOf(item);
            Glyph = icon.Length > 0 ? IconCatalog.GetGlyph(icon) : "";
            CanMoveUp = index > 0;
            CanMoveDown = index < count - 1;
        }

        public TrayMenuItemFile Item { get; }
        public string Title { get; }
        public string KindLabel { get; }
        public string Glyph { get; }
        public bool HasIcon => Glyph.Length > 0;
        public bool CanMoveUp { get; }
        public bool CanMoveDown { get; }
    }
}
