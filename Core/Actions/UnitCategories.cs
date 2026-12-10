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
/// <c>README</c> / <c>docs/actions.md</c> 的分类表；动作 JSON 里不存分类，旧动作不受影响。
/// </para>
/// </remarks>
internal static class UnitCategories
{
    /// <summary>
    /// 按「动手 → 判断 → 加工 → 取材」排：先键鼠输入，再流程控制与内容处理，
    /// 文件 / 网络 / 窗口 / 屏幕这类「用到才找」的往后放，屏幕之后是图片加工，脚本与内置功能最后。
    /// </summary>
    private static readonly string[] Order =
    {
        "键鼠与输入",
        "流程",
        "文本与数据",
        "剪贴板",
        "文件",
        "网络",
        "浏览器",
        "窗口与程序",
        "屏幕",
        "图片",
        "界面",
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

    /// <summary>
    /// 知识包目录名：分类 → 稳定 ASCII slug（<c>ai/knowledge/units/input/…</c>）。
    /// 分类名会随界面文案改，目录名不能跟着漂；新增分类时在这里补一行。
    /// </summary>
    private static readonly (string Category, string Slug)[] Slugs =
    {
        ("键鼠与输入", "input"),
        ("流程", "flow"),
        ("文本与数据", "text"),
        ("剪贴板", "clipboard"),
        ("文件", "file"),
        ("网络", "network"),
        ("浏览器", "browser"),
        ("窗口与程序", "window"),
        ("屏幕", "screen"),
        ("图片", "image"),
        ("界面", "ui"),
        ("脚本", "script"),
        ("LTools 功能", "ltools"),
    };

    /// <summary>分类目录 slug；未知分类归 <c>other</c>（不让它落在知识根上）。</summary>
    public static string Slug(string? category)
    {
        if (!string.IsNullOrEmpty(category))
        {
            foreach ((string name, string slug) in Slugs)
                if (string.Equals(name, category, StringComparison.Ordinal)) return slug;
        }

        return "other";
    }
}
