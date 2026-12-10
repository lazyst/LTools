namespace LTools.Features.Script;

/// <summary>
/// 脚本里的 <c>lt</c>：按域寻址的动作单元门面。每个成员走 <see cref="LtInvoke.Run"/> →
/// <c>ctx.RunUnit</c> 的同一条管线，不新增执行路径。
/// </summary>
/// <remarks>
/// <para>只做 10 域约 55 个高频成员；其余能力仍用 <c>ctx.RunUnit("单元键")</c>，两者是同一个键。</para>
/// <para>普通权限宿主里 <c>ctx.RunUnit</c> 不可用，所以 <c>lt</c> 的单元成员会抛前置条件错误；
/// 纯函数成员（<c>lt.Text.MarkdownCell</c> / <c>lt.Files.ActionDataDir</c> / <c>lt.State.*</c>）照常能用。</para>
/// </remarks>
public sealed class LtRoot
{
    internal LtRoot(CSharpContext context)
    {
        Invoke = new LtInvoke(context);
        Selection = new LtSelection(Invoke);
        Clipboard = new LtClipboard(Invoke);
        Files = new LtFiles(Invoke);
        Ui = new LtUi(Invoke);
        Window = new LtWindow(Invoke);
        Apps = new LtApps(Invoke);
        Screen = new LtScreen(Invoke);
        Text = new LtText(Invoke);
        State = new LtState(Invoke);
        Actions = new LtActions(Invoke);
    }

    /// <summary>与 globals 里的 <c>ctx</c> 是同一个对象。</summary>
    public CSharpContext Context => Invoke.Context;

    internal LtInvoke Invoke { get; }

    public LtSelection Selection { get; }

    public LtClipboard Clipboard { get; }

    public LtFiles Files { get; }

    public LtUi Ui { get; }

    public LtWindow Window { get; }

    public LtApps Apps { get; }

    public LtScreen Screen { get; }

    public LtText Text { get; }

    public LtState State { get; }

    public LtActions Actions { get; }
}
