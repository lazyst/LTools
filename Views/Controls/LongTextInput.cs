namespace LTools.Views.Controls;

/// <summary>
/// 嵌入式长文本框（参数表单的多行 / 代码 / XAML 编辑器、步骤备注、动作说明、变量默认值）的统一最大高度（DIP）。
/// </summary>
/// <remarks>
/// <para>
/// 放在可滚动表单 / 抽屉里的长文本框都要有上限：超过上限后在框内滚动，短内容仍按内容与 <c>MinHeight</c> 紧凑显示。
/// 控件的 <c>MinHeight</c>、<c>MaxHeight</c> 分开给：只夹上限，不把短内容一刀切撑高。
/// </para>
/// <para>
/// 填充整块可用区域的长文本编辑器（脚本动作源码视图、独立脚本动作窗口、文本编辑器正文）不套这个上限，
/// 它们的外层行高已经夹住高度，框内同样是滚动。别在调用点另写魔数。
/// </para>
/// </remarks>
public static class LongTextInput
{
    /// <summary>统一最大高度；XAML 用 <c>{x:Static controls:LongTextInput.MaxHeight}</c>。</summary>
    public const double MaxHeight = 320;
}
