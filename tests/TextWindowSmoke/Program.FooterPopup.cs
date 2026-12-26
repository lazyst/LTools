using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Views;
using LTools.Views.Controls;

namespace TextWindowSmoke;

/// <summary>
/// 真鼠标：底栏上的下拉 / 弹窗交互，做完之后正文与按钮必须还能点。
/// </summary>
internal static partial class Program
{
    private static void FooterPopupSection()
    {
        FormatComboThenOk();
        ContextMenuThenOk();
        ResetConfirmThenOk();
    }

    /// <summary>格式下拉：真点开、真选一项，再点正文、再点「确定」。</summary>
    private static void FormatComboThenOk()
    {
        var window = EditableWindow("冒烟 · 格式下拉后点底栏");
        var body = (SyntaxEditor)Field(window, "Body");
        var fmt = (ComboBox)Field(window, "FormatBox");
        var ok = (Button)Field(window, "OkBtn");

        ClickAt(CenterOf(fmt));
        Pump(300);
        Check("格式下拉：真点开", fmt.IsDropDownOpen, "IsDropDownOpen=" + fmt.IsDropDownOpen);

        if (fmt.IsDropDownOpen)
        {
            ComboBoxItem? target = null;
            for (int i = 0; i < fmt.Items.Count; i++)
            {
                if (fmt.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem item
                    && item.IsVisible && item.ActualHeight > 0)
                {
                    target = item;
                    break;
                }
            }

            Check("格式下拉：能拿到弹出项", target != null);
            if (target != null)
            {
                ClickAt(CenterOf(target));
                Pump(300);
            }
        }

        Check("格式下拉：选完已收起", !fmt.IsDropDownOpen);
        Check("格式下拉：选完鼠标没有被捕获", NoCapture(), "捕获在 " + DescribeCapture());

        ClickAt(CenterOf(body));
        Pump(200);
        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(120);
        Check("格式下拉之后：鼠标移到「确定」命中按钮", ok.IsMouseOver,
            "当前命中 " + Describe(Mouse.DirectlyOver) + "，捕获在 " + DescribeCapture());

        ClickAt(okPoint);
        Pump(250);
        Check("格式下拉之后：仍能点「确定」", !window.IsVisible || window.Confirmed);
        if (window.IsVisible) window.Close();
        Pump(120);
    }

    /// <summary>右键菜单：真右键开菜单、Esc 收起，之后再点正文 /「确定」。</summary>
    private static void ContextMenuThenOk()
    {
        var window = EditableWindow("冒烟 · 右键菜单后点底栏");
        var body = (SyntaxEditor)Field(window, "Body");
        var ok = (Button)Field(window, "OkBtn");

        Point bodyPoint = CenterOf(body);
        MoveTo(bodyPoint);
        Pump(40);
        RightClickAt(bodyPoint);
        Pump(300);

        PressKey(VirtualKey.Escape);
        Pump(250);
        Check("右键菜单收起后鼠标没有被捕获", NoCapture(), "捕获在 " + DescribeCapture());

        ClickAt(bodyPoint);
        Pump(200);

        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(120);
        Check("右键菜单之后：鼠标移到「确定」命中按钮", ok.IsMouseOver,
            "当前命中 " + Describe(Mouse.DirectlyOver) + "，捕获在 " + DescribeCapture());

        ClickAt(okPoint);
        Pump(250);
        Check("右键菜单之后：仍能点「确定」", !window.IsVisible || window.Confirmed);
        if (window.IsVisible) window.Close();
        Pump(120);
    }

    /// <summary>
    /// 「重置」会弹确认框：确认框关掉之后正文 /「确定」必须还能点。
    /// 确认框由测试自己关（<see cref="CloseConfirmSoon"/>），不留给桌面上的用户点。
    /// </summary>
    private static void ResetConfirmThenOk()
    {
        var window = EditableWindow("冒烟 · 重置确认后点底栏", text: "abc");
        var body = (SyntaxEditor)Field(window, "Body");
        var reset = (Button)Field(window, "ResetBtn");
        var ok = (Button)Field(window, "OkBtn");

        body.Text = "abcx";                      // 相当于用户敲了一个字
        Pump(200);
        Check("重置：改动后按钮可用", reset.IsEnabled);

        // 直接走按钮的处理函数（真点会弹模态框，得靠另一个线程关；这里不抢用户鼠标）。
        CloseConfirmSoon();
        typeof(TextViewWindow)
            .GetMethod("Reset_Click", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, new object?[] { reset, new RoutedEventArgs() });
        Pump(600);
        Check("重置：确认框出现了（测试自己关的）", _confirmSeen);
        Check("重置：确认框关掉后窗口仍是可用状态", window.IsEnabled, "WPF IsEnabled=false");
        Check("重置：确认框关掉后系统窗口仍是可用状态", OSWindowEnabled(window),
            "Win32 EnableWindow=false —— 鼠标消息不会再进来");
        Check("重置确认框关闭后鼠标没有被捕获", NoCapture(), "捕获在 " + DescribeCapture());
        Check("重置：取消后内容没被重置", window.Text == "abcx", "内容=" + window.Text);

        ClickAt(CenterOf(body));
        Pump(200);

        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(120);
        Check("重置确认之后：鼠标移到「确定」命中按钮", ok.IsMouseOver,
            "当前命中 " + Describe(Mouse.DirectlyOver) + "，捕获在 " + DescribeCapture());

        ClickAt(okPoint);
        Pump(250);
        Check("重置确认之后：仍能点「确定」", !window.IsVisible || window.Confirmed);
        if (window.IsVisible) window.Close();
        Pump(120);
    }

    private static bool _confirmSeen;

    /// <summary>排一个定时器：确认框一出现就点它的「取消」。测试绝不能把模态框留给用户。</summary>
    private static void CloseConfirmSoon()
    {
        _confirmSeen = false;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250),
            DispatcherPriority.Send, (_, _) =>
            {
                var dlg = Application.Current.Windows.OfType<ConfirmDialog>().FirstOrDefault();
                if (dlg == null) return;
                _confirmSeen = true;
                _closeConfirmTimer?.Stop();
                var cancel = (Button)dlg.FindName("CancelBtn");
                try { cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
                catch { dlg.Close(); }
            }, Dispatcher.CurrentDispatcher);
        timer.Start();
        _closeConfirmTimer = timer;
    }

    private static DispatcherTimer? _closeConfirmTimer;

    private static bool OSWindowEnabled(Window window) =>
        IsWindowEnabled(new System.Windows.Interop.WindowInteropHelper(window).Handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    private static TextViewWindow EditableWindow(string title, string text = "abcdefghij")
    {
        var window = new TextViewWindow(title, text, editable: true,
            monospace: false, wrap: true, activate: true);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 140;
        window.Top = 110;
        window.Width = 740;
        window.Height = 480;
        window.Show();
        Pump(260);
        BringToFront(window);
        return window;
    }

    private static bool NoCapture() => Mouse.Captured == null;

    private static string DescribeCapture() => Mouse.Captured == null
        ? "无"
        : Describe(Mouse.Captured as IInputElement);

    private static void RightClickAt(Point point)
    {
        mouse_event(MouseRightDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(40);
        mouse_event(MouseRightUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(120);
    }

    private static void PressKey(int vk)
    {
        keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
        keybd_event((byte)vk, 0, KeyUp, UIntPtr.Zero);
        Pump(80);
    }

    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint KeyUp = 0x0002;

    private static class VirtualKey
    {
        public const int Escape = 0x1B;
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
