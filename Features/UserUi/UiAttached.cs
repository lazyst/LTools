using System.Windows;

namespace LTools.Features.UserUi;

/// <summary>
/// 用户 XAML 的附加属性：给元素挂一条事件脚本。
/// </summary>
/// <remarks>
/// 用法：<c>&lt;Button lt:Att.Action="sub:print"&gt;</c>。默认事件按控件类型推断
/// （按钮 = 点击、列表 = 选择变化、输入框 = 文本变化），要别的就在
/// <see cref="EventProperty"/> 里写事件名。
/// 动作 DSL 只有四种：<c>close</c>、<c>close:key</c>、<c>sub:slug</c>、<c>set:key=value</c>。
/// </remarks>
public static class Att
{
    public static readonly DependencyProperty ActionProperty = DependencyProperty.RegisterAttached(
        "Action", typeof(string), typeof(Att), new PropertyMetadata(""));

    public static readonly DependencyProperty EventProperty = DependencyProperty.RegisterAttached(
        "Event", typeof(string), typeof(Att), new PropertyMetadata(""));

    /// <summary>
    /// 连点合并窗口（毫秒，默认 0 = 每个事件都执行）。只对点击 / 双击 / 拖入 / 勾选生效：
    /// 窗口内同一控件的同一种事件只跑第一次，后面的丢掉——「删除」「提交」这类按钮防手抖。
    /// </summary>
    public static readonly DependencyProperty DebounceProperty = DependencyProperty.RegisterAttached(
        "Debounce", typeof(string), typeof(Att), new PropertyMetadata("0"));

    /// <summary>输入框占位文字：宿主挂接时转给 <c>TextBoxPlaceholder.Text</c>，只对 <TextBox> 生效。</summary>
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Att), new PropertyMetadata(""));

    /// <summary>按住这个元素可拖动所属窗口：只搬运窗口，不提供缩放 / 贴靠 / 双击最大化。</summary>
    public static readonly DependencyProperty DragMoveProperty = DependencyProperty.RegisterAttached(
        "DragMove", typeof(bool), typeof(Att), new PropertyMetadata(false));

    public static string GetAction(DependencyObject element) =>
        (string?)element?.GetValue(ActionProperty) ?? "";

    public static void SetAction(DependencyObject element, string value) =>
        element?.SetValue(ActionProperty, value ?? "");

    public static string GetEvent(DependencyObject element) =>
        (string?)element?.GetValue(EventProperty) ?? "";

    public static void SetEvent(DependencyObject element, string value) =>
        element?.SetValue(EventProperty, value ?? "");

    public static string GetDebounce(DependencyObject element) =>
        (string?)element?.GetValue(DebounceProperty) ?? "0";

    public static void SetDebounce(DependencyObject element, string value) =>
        element?.SetValue(DebounceProperty, value ?? "0");

    public static string GetPlaceholder(DependencyObject element) =>
        (string?)element?.GetValue(PlaceholderProperty) ?? "";

    public static void SetPlaceholder(DependencyObject element, string value) =>
        element?.SetValue(PlaceholderProperty, value ?? "");

    public static bool GetDragMove(DependencyObject element) =>
        element?.GetValue(DragMoveProperty) is true;

    public static void SetDragMove(DependencyObject element, bool value) =>
        element?.SetValue(DragMoveProperty, value);
}
