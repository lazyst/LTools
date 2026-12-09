namespace LTools.Scripting;

/// <summary>
/// 脚本动作 <c>Main</c> 参数的界面信息（<c>[ActionParameter("文本", MultiLine = true)]</c>）。
/// </summary>
/// <remarks>
/// 只在写源码时用；解析器读的是语法树，这些属性本身不参与运行。
/// 不写这个属性时，参数名就是标题、类型决定控件、默认值决定默认值。
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false)]
public sealed class ActionParameterAttribute : Attribute
{
    public ActionParameterAttribute(string title = "") => Title = title;

    /// <summary>参数表单里显示的标题；空 = 用参数名。</summary>
    public string Title { get; }

    /// <summary>说明文字（输入框下方那一行）。</summary>
    public string Description { get; set; } = "";

    /// <summary>多行输入框。</summary>
    public bool MultiLine { get; set; }

    /// <summary>下拉选项，每行「标题|值」，如 <c>"大写|upper\n小写|lower"</c>（只用于 string）。</summary>
    public string Options { get; set; } = "";
}

/// <summary>
/// 动作级右键菜单项（<c>[ActionMenu("工具/重置计数")]</c>）：方法无参数、返回 <c>void</c>，
/// 点击只运行它，不运行 <c>Main</c>，也不弹参数表单。
/// </summary>
/// <remarks>标题里的 <c>/</c> 生成子菜单；只对「动作只有一个脚本步骤」的动作生效。</remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ActionMenuAttribute : Attribute
{
    public ActionMenuAttribute(string title = "") => Title = title;

    /// <summary>菜单标题；<c>/</c> 分隔子菜单，如 <c>"工具/重置计数"</c>。</summary>
    public string Title { get; }

    /// <summary>悬停提示。</summary>
    public string Description { get; set; } = "";

    /// <summary>内置图标名（可选，见 <c>IconCatalog</c>：delete / settings / refresh…）；不认识的保持纯文字。</summary>
    public string Icon { get; set; } = "";
}
