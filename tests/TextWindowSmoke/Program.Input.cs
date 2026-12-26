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
/// 真鼠标输入：文本编辑器正文点到后还能不能点底栏；下拉框悬停最后一项会不会自己滚。
/// </summary>
internal static partial class Program
{
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    private static void InputSection()
    {
        TextFooterClicks();
        TextFooterAfterDrag();
        TextFooterFirstClickActivates();
        TypingThenFooter();
        ComboHoverDoesNotScroll();
    }

    /// <summary>
    /// 读写文本编辑器：点正文 → 鼠标变成编辑样式；再点底栏「确定」必须能点到。
    /// 用户报过：点过正文后底栏按钮全点不到，鼠标一直保持编辑样式（鼠标捕获没释放）。
    /// </summary>
    private static void TextFooterClicks()
    {
        var window = new TextViewWindow("冒烟 · 读写点击", "abc", editable: true,
            monospace: false, wrap: true, activate: true);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 120;
        window.Top = 100;
        window.Width = 720;
        window.Height = 480;
        window.Show();
        Pump(250);
        BringToFront(window);

        var body = (SyntaxEditor)Field(window, "Body");
        var ok = (Button)Field(window, "OkBtn");

        Point bodyPoint = CenterOf(body);
        ClickAt(bodyPoint);
        Pump(160);
        Check("点正文：编辑器拿到键盘焦点", body.EditorHasFocus);

        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(120);
        Check("鼠标移到「确定」上时命中按钮（不是被正文捕获）", ok.IsMouseOver,
            $"当前命中 {Describe(Mouse.DirectlyOver)}");

        ClickAt(okPoint);
        Pump(220);

        // 真点到了「确定」：窗口关闭，或者（模态调试路径下）Confirmed = true。
        Check("点过正文后仍能点到底栏「确定」", !window.IsVisible || window.Confirmed,
            window.IsVisible ? "窗口还开着，确定没点到" : "窗口已关闭");

        if (window.IsVisible) window.Close();
        Pump(120);
    }

    /// <summary>
    /// 从正文按下、拖到底栏再松开：AvalonEdit 的鼠标捕获要在 up 时释放，
    /// 之后的底栏点击不能被「半截拖动」吃掉。
    /// </summary>
    private static void TextFooterAfterDrag()
    {
        var window = new TextViewWindow("冒烟 · 拖动后点底栏", "abcdefghij", editable: true,
            monospace: false, wrap: true, activate: true);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 120;
        window.Top = 100;
        window.Width = 720;
        window.Height = 480;
        window.Show();
        Pump(250);
        BringToFront(window);

        var body = (SyntaxEditor)Field(window, "Body");
        var ok = (Button)Field(window, "OkBtn");

        Point bodyPoint = CenterOf(body);
        Point okPoint = CenterOf(ok);

        // 按住正文 → 一路移到「确定」上方 → 松开（不点）。
        MoveTo(bodyPoint);
        mouse_event(MouseLeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(60);
        for (int step = 1; step <= 8; step++)
        {
            SetCursorPos(
                (int)Math.Round(bodyPoint.X + (okPoint.X - bodyPoint.X) * step / 8.0),
                (int)Math.Round(bodyPoint.Y + (okPoint.Y - bodyPoint.Y) * step / 8.0));
            Pump(30);
        }
        mouse_event(MouseLeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(200);

        MoveTo(okPoint);
        Pump(100);
        Check("拖过正文后鼠标移到「确定」上命中按钮", ok.IsMouseOver,
            $"当前命中 {Describe(Mouse.DirectlyOver)}");

        ClickAt(okPoint);
        Pump(220);
        Check("从正文拖到底栏松开后，仍能点「确定」", !window.IsVisible || window.Confirmed,
            window.IsVisible ? "窗口还开着，确定没点到" : "窗口已关闭");

        if (window.IsVisible) window.Close();
        Pump(120);
    }

    /// <summary>
    /// 窗口还没激活时，第一次点正文 = 激活窗口那一下：Win32 的激活点击容易让
    /// AvalonEdit 只收到 down 收不到 up，随后鼠标捕获不放，底栏全点不到。
    /// </summary>
    private static void TextFooterFirstClickActivates()
    {
        var blocker = new Window
        {
            Title = "冒烟 · 前置窗口",
            Width = 260,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 40,
            Top = 40,
            Content = new TextBlock { Text = "前置窗口" },
        };
        blocker.Show();
        Pump(160);
        BringToFront(blocker);

        var window = new TextViewWindow("冒烟 · 首次点击激活", "abcdefghij", editable: true,
            monospace: false, wrap: true, activate: false);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 320;
        window.Top = 120;
        window.Width = 640;
        window.Height = 420;
        window.Show();
        Pump(220);
        // 同进程新窗口可能把 blocker 挤掉：显示后再把 blocker 点回激活态，模拟「文本编辑器不是前台」。
        blocker.Activate();
        Pump(160);
        Check("激活点击用例：文本编辑器先不是激活窗口", !window.IsActive,
            "IsActive=" + window.IsActive);

        var body = (SyntaxEditor)Field(window, "Body");
        var ok = (Button)Field(window, "OkBtn");

        ClickAt(CenterOf(body));
        Pump(220);
        Check("第一次点正文：窗口被激活、编辑器拿到焦点",
            window.IsActive && body.EditorHasFocus,
            $"IsActive={window.IsActive}，编辑器焦点={body.EditorHasFocus}");

        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(100);
        Check("激活点击后鼠标移到「确定」上命中按钮", ok.IsMouseOver,
            $"当前命中 {Describe(Mouse.DirectlyOver)}");

        ClickAt(okPoint);
        Pump(220);
        Check("激活点击后仍能点「确定」", !window.IsVisible || window.Confirmed,
            window.IsVisible ? "窗口还开着，确定没点到" : "窗口已关闭");

        if (window.IsVisible) window.Close();
        blocker.Close();
        Pump(120);
    }

    /// <summary>
    /// 在正文里打字之后再点底栏。AvalonEdit 默认「打字时隐藏鼠标指针」，走的是
    /// <c>System.Windows.Forms.Cursor</c>；发布包不带那个程序集，异常会打断鼠标输入管线，
    /// 表现就是「点过正文后光标一直 I 型、底栏第一下点不到」。这里同时守住选项与副作用。
    /// </summary>
    private static void TypingThenFooter()
    {
        var window = EditableWindow("冒烟 · 打字后点底栏", text: "");
        var body = (SyntaxEditor)Field(window, "Body");
        var ok = (Button)Field(window, "OkBtn");

        ClickAt(CenterOf(body));
        Pump(200);
        Check("打字前：正文拿到了键盘焦点", body.EditorHasFocus);

        object? editor = EditorOf(body);
        Check("语法编辑器关掉了「打字时隐藏鼠标指针」",
            editor != null && !HidesCursorWhileTyping(editor),
            "HideCursorWhileTyping 还是 true —— 会去调 System.Windows.Forms");

        TypeChar('a');
        Pump(300);
        Check("打字生效（内容变了）", body.Text == "a", "内容=" + body.Text);
        Check("打字没有把鼠标指针藏起来（没走 WinForms）",
            !IsMouseCursorHidden(editor),
            "isMouseCursorHidden=true：下一次鼠标移动会在输入管线里抛 FileNotFound");
        Check("打字后鼠标没有被正文捕获", NoCapture(), "捕获在 " + DescribeCapture());

        Point okPoint = CenterOf(ok);
        MoveTo(okPoint);
        Pump(140);
        Check("打字之后：鼠标移到「确定」命中按钮", ok.IsMouseOver,
            "当前命中 " + Describe(Mouse.DirectlyOver) + "，捕获在 " + DescribeCapture());

        ClickAt(okPoint);
        Pump(250);
        Check("打字之后：仍能点「确定」", !window.IsVisible || window.Confirmed);
        if (window.IsVisible) window.Close();
        Pump(120);
    }

    private static object? EditorOf(SyntaxEditor body) =>
        typeof(SyntaxEditor)
            .GetField("_editor", BindingFlags.NonPublic | BindingFlags.Instance)?
            .GetValue(body);

    private static bool HidesCursorWhileTyping(object? editor)
    {
        object? options = editor?.GetType().GetProperty("Options")?.GetValue(editor);
        return options?.GetType().GetProperty("HideCursorWhileTyping")?.GetValue(options) is true;
    }

    /// <summary>TextArea 的私有标志：它一为 true，下一次鼠标移动就会调 WinForms 恢复指针。</summary>
    private static bool IsMouseCursorHidden(object? editor)
    {
        object? textArea = editor?.GetType().GetProperty("TextArea")?.GetValue(editor);
        return textArea?.GetType()
                   .GetField("isMouseCursorHidden", BindingFlags.NonPublic | BindingFlags.Instance)?
                   .GetValue(textArea) is true;
    }

    private static void TypeChar(char c)
    {
        byte vk = (byte)char.ToUpperInvariant(c);   // 'A'..'Z' 就是 VK 0x41..0x5A
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        Pump(40);
        keybd_event(vk, 0, KeyUp, UIntPtr.Zero);
        Pump(40);
    }

    /// <summary>
    /// 下拉框悬停最后一项不应自己往下滚。用户要求：可见内容只跟鼠标滚轮走，不跟悬停走。
    /// </summary>
    private static void ComboHoverDoesNotScroll()
    {
        var combo = new ComboBox
        {
            Width = 240,
            MaxDropDownHeight = 240,
        };
        for (int i = 0; i < 40; i++) combo.Items.Add(new ComboBoxItem { Content = "选项 " + (i + 1) });
        combo.SelectedIndex = 0;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(combo);
        var window = new Window
        {
            Title = "冒烟 · 下拉框",
            Width = 360,
            Height = 240,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 500,
            Top = 120,
            Content = panel,
        };
        window.Show();
        Pump(180);
        BringToFront(window);

        combo.IsDropDownOpen = true;
        Pump(250);

        var popup = (Popup?)combo.Template?.FindName("PART_Popup", combo);
        var scroll = popup?.Child == null ? null : FindChild<ScrollViewer>(popup.Child);
        Check("下拉框真的打开了并且有滚动层", popup?.IsOpen == true && scroll != null);
        if (scroll == null)
        {
            window.Close();
            return;
        }

        // 找「可见的最后一项」：优先找底部被裁掉、只露出上半截的那一项——用户报的就是悬停它时
        // 列表自己往下顶。注意 CanContentScroll=true 时 ViewportHeight 的单位是**条目**，
        // 和条目像素坐标不能直接比；这里一律用 ScrollViewer 自己的实际高度（像素）判断「露没露出来」。
        double viewHeight = scroll.ActualHeight;
        ComboBoxItem? lastVisible = null;
        ComboBoxItem? partial = null;
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.ItemContainerGenerator.ContainerFromIndex(i) is not ComboBoxItem item) continue;
            double top = item.TransformToAncestor(scroll).Transform(new Point(0, 0)).Y;
            double bottom = top + item.ActualHeight;
            if (top >= -0.5 && top < viewHeight) lastVisible = item;
            if (top < viewHeight && bottom > viewHeight + 0.5)
            {
                partial = item;
                break;
            }
            if (top >= viewHeight) break;
        }

        Check("能定位到可见的最后一项", lastVisible != null);
        Check("列表底部有一项只露出一半（复现条件）", partial != null,
            $"视图高 {viewHeight:F0}，条目高 {lastVisible?.ActualHeight:F0}");
        if (lastVisible == null)
        {
            window.Close();
            return;
        }

        double before = scroll.VerticalOffset;
        // 鼠标落在露出那一半里（视口底边上方 2px），不是条目中心（中心可能在视口外）。
        Point lastPoint = partial != null
            ? scroll.PointToScreen(new Point(scroll.ActualWidth / 2, viewHeight - 2))
            : CenterOf(lastVisible);
        MoveTo(lastPoint);

        // 在最后一项里小幅抖动：真人悬停时指针不是完全静止的。
        for (int i = 0; i < 8; i++)
        {
            SetCursorPos((int)Math.Round(lastPoint.X) + (i % 2 == 0 ? 1 : -1), (int)Math.Round(lastPoint.Y));
            Pump(70);
        }

        double after = scroll.VerticalOffset;
        Check("悬停可见的最后一项不会自动下滚", Math.Abs(after - before) < 0.5,
            $"滚动偏移 {before:F1} → {after:F1}，命中 {Describe(Mouse.DirectlyOver)}");

        combo.IsDropDownOpen = false;
        Pump(100);
        window.Close();
        Pump(100);
    }

    private static void BringToFront(Window window)
    {
        try
        {
            var front = typeof(TextViewWindow).Assembly.GetType("LTools.Views.WindowFront")!;
            front.GetMethod("Bring", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, new object[] { window });
        }
        catch
        {
            window.Activate();
        }
        Pump(140);
    }

    private static Point CenterOf(FrameworkElement element) =>
        element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));

    private static void MoveTo(Point point)
    {
        SetCursorPos((int)Math.Round(point.X), (int)Math.Round(point.Y));
        Pump(40);
    }

    private static void ClickAt(Point point)
    {
        MoveTo(point);
        Pump(30);
        mouse_event(MouseLeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(30);
        mouse_event(MouseLeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        Pump(100);
    }

    private static string Describe(IInputElement? element) => element switch
    {
        null => "<null>",
        FrameworkElement fe when !string.IsNullOrEmpty(fe.Name) => fe.GetType().Name + "#" + fe.Name,
        _ => element.GetType().Name,
    };

    private static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        if (parent is T match) return match;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            if (FindChild<T>(VisualTreeHelper.GetChild(parent, i)) is T found) return found;
        }
        return null;
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
}
