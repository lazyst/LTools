namespace LTools.Features.Script;

/// <summary>
/// 按脚本内容推断「权限 / 线程」：在用户没显式填的时候自动选对，显式填错时交给校验器拦。
/// </summary>
/// <remarks>
/// 判据刻意保守：只认明确的 UI / COM 关键字，避免把普通字符串误判成 UI。
/// 规则见 <c>docs/script.md</c> 的「权限 × 线程」矩阵。
/// </remarks>
internal static class ScriptInference
{
    /// <summary>代码是否要开窗口（WPF / WinForms）：这类脚本必须在普通权限的 UI 线程跑。</summary>
    public static bool UsesUi(string code) =>
        Contains(code, "System.Windows")
        || Contains(code, "PresentationFramework")
        || Contains(code, "System.Windows.Forms")
        || Contains(code, "new Window(")
        || Contains(code, "new Form(");

    /// <summary>代码是否要附着已运行的 COM 实例：优先 STA（Office 多数接口对公寓有硬要求）。</summary>
    public static bool UsesCom(string code) => Contains(code, "GetActiveObject");

    /// <summary>没显式填权限 / 线程时的建议组合。</summary>
    public static (string Permission, string Thread) Suggest(string code)
    {
        if (UsesUi(code)) return ("normal", "ui");
        if (UsesCom(code)) return ("normal", "sta");
        return ("inherit", "background");
    }

    /// <summary>
    /// 校验期「实际会用的权限 / 线程」：没填就按源码推断，和运行期是同一套规则；
    /// 填了但绑定变量时返回空串（静态判断不了，交给运行期）。
    /// </summary>
    /// <remarks>
    /// 没填不等于 <c>inherit</c>：<see cref="CSharpScriptUnit"/> / <see cref="ScriptActionUnit"/>
    /// 运行期都会走 <see cref="Suggest"/>，校验若按默认值判，会把能跑的脚本拦下来。
    /// </remarks>
    public static (string Permission, string Thread) Effective(
        string code, bool permissionSet, string? permission, bool threadSet, string? thread)
    {
        (string suggestedPermission, string suggestedThread) = Suggest(code);
        string effectivePermission = permission ?? (permissionSet ? "" : suggestedPermission);
        string effectiveThread = thread
            ?? (threadSet ? "" : effectivePermission == "normal" ? suggestedThread : "background");
        return (effectivePermission, effectiveThread);
    }

    /// <summary>
    /// 背景线程 / 继承模式下出现 <c>await</c> 又调 <c>ctx.Call</c> / <c>ctx.RunUnit</c>：
    /// 续体可能落到线程池，运行期会报 precondition，静态先给一句提醒。
    /// </summary>
    public static bool AwaitCrossesContext(string code) =>
        Contains(code, "await")
        && (Contains(code, "ctx.Call") || Contains(code, "ctx.RunUnit")
            || Contains(code, "ctx.CallAsync") || Contains(code, "ctx.RunSpAsync"));

    private static bool Contains(string? code, string text) =>
        !string.IsNullOrEmpty(code) && code.Contains(text, StringComparison.Ordinal);
}
