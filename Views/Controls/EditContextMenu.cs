using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 全局输入框右键编辑菜单：把 WPF <see cref="TextBox"/> 的 Windows 原生编辑菜单统一换成应用自绘样式。
/// </summary>
/// <remarks>
/// <para>
/// 在两个 <c>App.OnStartup</c> 里与 <see cref="SmoothScroll"/> 一起注册一次。用类处理器监听
/// <see cref="FrameworkElement.LoadedEvent"/>：输入框加载时若 <see cref="FrameworkElement.ContextMenu"/>
/// 还空（<c>ReadLocalValue</c> 是 UnsetValue，不是显式 <c>{x:Null}</c>）就挂一份自己的菜单。
/// 已有自定义菜单的输入框（构造函数 / XAML 先设了 <c>ContextMenu</c>）原样不动；
/// 若元素自己在 <c>ContextMenuOpening</c> 里 <c>e.Handled = true</c>，WPF 不会弹菜单，也照样让位。
/// </para>
/// <para>
/// 命令全部绑 <see cref="ApplicationCommands"/>，菜单每次打开（<see cref="ContextMenu.Opened"/>）把
/// <c>CommandTarget</c> 指向 <c>PlacementTarget</c> 并让 <see cref="CommandManager"/> 重查 CanExecute：
/// 选框 / 只读框 / 空文本自然置灰。密码框（PasswordBox）不是 TextBox，不会挂上，也没有复制命令。
/// </para>
/// </remarks>
internal static class EditContextMenu
{
    private static bool _registered;

    /// <summary>应用启动时调用一次（两个 App.OnStartup）。</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnTextBoxLoaded));
    }

    private static void OnTextBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (box.ContextMenu != null) return;

        // 显式 ContextMenu="{x:Null}" 表示这个输入框不要菜单，别覆盖。
        object local = box.ReadLocalValue(FrameworkElement.ContextMenuProperty);
        if (!ReferenceEquals(local, DependencyProperty.UnsetValue)) return;

        ContextMenu menu = Create();
        menu.Closed += (_, _) =>
        {
            // 关掉菜单后焦点回到输入框（下一个 Input 周期），键盘继续可用。
            box.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (box.IsVisible && box.IsEnabled && !box.IsKeyboardFocusWithin) box.Focus();
            }), DispatcherPriority.Input);
        };
        box.ContextMenu = menu;

        // 右键不移动光标 / 不清选区：自己接管按下并开菜单，不让 TextBox 默认处理改 caret。
        box.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (!box.IsEnabled) return;
            e.Handled = true;
            box.Focus();
            menu.PlacementTarget = box;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            CommandManager.InvalidateRequerySuggested();
        };
    }

    /// <summary>建一份编辑菜单（每次新实例：ContextMenu 只能挂在一个元素上）。</summary>
    internal static ContextMenu Create()
    {
        var menu = new ContextMenu();
        var commandItems = new List<MenuItem>();

        void Add(string header, ICommand command, string gesture, string icon)
        {
            MenuItem item = MenuBuild.Item(header, icon: icon, gesture: gesture);
            item.Command = command;
            commandItems.Add(item);
            menu.Items.Add(item);
        }

        Add("撤销", ApplicationCommands.Undo, "Ctrl+Z", "undo");
        Add("重做", ApplicationCommands.Redo, "Ctrl+Y", "redo");
        MenuBuild.Separator(menu);
        Add("剪切", ApplicationCommands.Cut, "Ctrl+X", "cut");
        Add("复制", ApplicationCommands.Copy, "Ctrl+C", "copy");
        Add("粘贴", ApplicationCommands.Paste, "Ctrl+V", "paste");
        Add("删除", ApplicationCommands.Delete, "Del", "delete");
        MenuBuild.Separator(menu);
        Add("全选", ApplicationCommands.SelectAll, "Ctrl+A", "selectAll");

        menu.Opened += (_, _) =>
        {
            IInputElement? target = menu.PlacementTarget as IInputElement ?? Keyboard.FocusedElement;
            foreach (MenuItem item in commandItems) item.CommandTarget = target;
            CommandManager.InvalidateRequerySuggested();
        };

        return menu;
    }
}
