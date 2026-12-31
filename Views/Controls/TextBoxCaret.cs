using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace LTools.Views.Controls;

/// <summary>
/// 全局输入框点击定位：点在文本视图（<c>TextBoxView</c>）之外的框内区域（Padding / 模板内边距 /
/// 滚动条之外的空白）时，仍按点击位置放置光标，而不是只聚焦、让光标停在原处。
/// </summary>
/// <remarks>
/// <para>
/// WPF 的 <c>TextBox</c> 把 <see cref="Control.Padding"/> 转给 <c>PART_ContentHost</c> 的
/// <c>ScrollViewer</c>，而 <c>TextBoxView</c> 只覆盖文字区；点在左右内边距上时鼠标事件根本到不了
/// <c>TextBoxView</c>，<c>TextBox</c> 自己的鼠标处理只聚焦、不更新 <c>CaretIndex</c>，光标就留在原来的
/// 位置（常见是从 0 = 开头）。这里在类处理器里用 <see cref="TextBox.GetCharacterIndexFromPoint"/>
/// 统一补上；文本视图内以及清除 × / 插入变量 / 滚动条等按钮区域不接管，保留原生选字、拖选与按钮行为。
/// </para>
/// <para>
/// 在两个 <c>App.OnStartup</c> 里各调一次（与 <see cref="EditContextMenu"/> 同一套全局约定）。
/// </para>
/// </remarks>
internal static class TextBoxCaret
{
    private static bool _registered;

    /// <summary>应用启动时调用一次（幂等；独立冒烟与产品走同一份）。</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown));
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox box || !box.IsEnabled) return;
        if (e.ChangedButton != MouseButton.Left || e.Handled) return;
        if (e.OriginalSource is not DependencyObject source) return;

        // 文本区内的点击交给 WPF：拖选、双击选词、Shift 扩选等原生行为都靠它。
        if (IsInsideTextBoxView(source, box)) return;
        // 清除 × / 插入变量 / 滚动条（含 Thumb / RepeatButton）保留自己的点击。
        if (FindAncestor<ButtonBase>(source, box) != null) return;
        if (FindAncestor<ScrollBar>(source, box) != null) return;
        if (FindAncestor<Thumb>(source, box) != null) return;

        Point point = e.GetPosition(box);
        int index = CaretIndexFromPoint(box, point);

        e.Handled = true;
        box.Focus();
        box.Select(index, 0);
        box.CaretIndex = index;
    }

    /// <summary>
    /// 把点击位置换成插入光标位置：<c>GetCharacterIndexFromPoint</c> 返回的是最近字符的下标
    /// （点在末尾空白处也停在最后一个字符上），还要按该字符的前后边界判断落在左半边还是右半边，
    /// 右半边 / 字符之后才放到它后面；换行符本身表示行尾，光标停在它前面。
    /// </summary>
    private static int CaretIndexFromPoint(TextBox box, Point point)
    {
        int index = box.GetCharacterIndexFromPoint(point, true);
        if (index < 0) return 0;

        string text = box.Text;
        if (index >= text.Length) return text.Length;
        if (text[index] is '\n' or '\r') return index;

        Rect start = box.GetRectFromCharacterIndex(index);
        if (start.IsEmpty) return index;
        Rect end = box.GetRectFromCharacterIndex(index, true);
        double left = start.X;
        double right = end.IsEmpty ? left : end.X;
        if (right < left) (left, right) = (right, left);
        return point.X >= (left + right) / 2 ? Math.Min(text.Length, index + 1) : index;
    }

    private static bool IsInsideTextBoxView(DependencyObject source, TextBox box)
    {
        for (DependencyObject? node = source; node != null && !ReferenceEquals(node, box); node = Parent(node))
        {
            if (node.GetType().Name == "TextBoxView") return true;
        }

        return false;
    }

    private static T? FindAncestor<T>(DependencyObject source, TextBox box) where T : DependencyObject
    {
        for (DependencyObject? node = source; node != null && !ReferenceEquals(node, box); node = Parent(node))
        {
            if (node is T match) return match;
        }

        return null;
    }

    private static DependencyObject? Parent(DependencyObject node)
    {
        if (node is Visual or Visual3D) return VisualTreeHelper.GetParent(node);
        if (node is FrameworkContentElement content) return content.Parent;
        return LogicalTreeHelper.GetParent(node);
    }
}
