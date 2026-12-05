namespace LTools.Core.Actions;

/// <summary>
/// 引擎注入的保留变量名。用户不能在变量表里声明或赋值；引用不需要声明。
/// </summary>
internal static class ActionVariables
{
    /// <summary>
    /// 当前作用域的资源根：顶层是动作 / 草稿的 <c>files/</c>，公共子动作是自己的 <c>files/</c>。
    /// 文件类动作单元的参数可以先拼出绝对路径，例如 <c>${__files}/data.json</c>。
    /// </summary>
    public const string FilesDir = "__files";
}
