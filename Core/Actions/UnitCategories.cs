namespace LTools.Core.Actions;

/// <summary>
/// 动作单元的分类顺序（编辑器左栏 / 分类导航 / 知识包共用一份）。
/// </summary>
/// <remarks>
/// <para>
/// 动作单元自己的 <see cref="UnitSpec.Category"/> 只决定「属于哪一类」；「哪一类排前面」在这里统一决定。
/// 以前左栏用 <c>switch</c>、取值下拉按分类字符串的文化序排，同一个分类在两处位置不一样，
/// 新增分类还容易漏改一处——现在都走 <see cref="Rank"/>。
/// </para>
/// <para>
/// 分类名会显示在界面上（左栏标题、取值下拉的「分类 · 名称」），改动时同步
/// <c>README</c> / <c>docs/action-units.md</c> 的分类表；动作 JSON 里不存分类，旧动作不受影响。
/// </para>
/// </remarks>
internal static class UnitCategories
{
    /// <summary>
    /// 按「交互 → 逻辑 → 处理 → 环境 → 扩展」排：先键鼠与输入、流程控制与运行控制、界面交互，
    /// 再做文本与数据、文件与路径、屏幕与图片、窗口与系统、网络与浏览器，脚本与 LTools 功能最后。
    /// </summary>
    private static readonly string[] Order =
    {
        "键鼠与输入",
        "流程控制",
        "运行控制",
        "界面交互",
        "文本与数据",
        "文件与路径",
        "屏幕与图片",
        "窗口与系统",
        "网络与浏览器",
        "脚本",
        "LTools 功能",
    };

    /// <summary>分类总数（自检用：新分类加进 Order 后别让「是否在表里」的断言写死 10）。</summary>
    public static int Count => Order.Length;

    /// <summary>排序权重；不在表里的分类（含空）排最后，按名字稳定排序。</summary>
    public static int Rank(string? category)
    {
        if (string.IsNullOrEmpty(category)) return Order.Length;
        int index = Array.IndexOf(Order, category);
        return index < 0 ? Order.Length : index;
    }
}
