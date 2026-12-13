namespace LTools.Features.Script;

/// <summary>
/// 脚本里的 <c>lt</c>：按域寻址的动作单元门面。每个成员走 <see cref="LtInvoke.Run"/> →
/// 引擎的同一条管线，不新增执行路径。
/// </summary>
/// <remarks>
/// <para>
/// 这是脚本唯一的宿主入口：变量 <c>lt.Vars</c>、日志 <c>lt.Log</c>、失败 <c>lt.Fail</c>、
/// 停止 <c>lt.Stop</c>、缓存 <c>lt.Cache</c>、路径 <c>lt.Files.*</c>，其余是动作单元门面。
/// 其余能力仍可用 <c>lt.Actions.RunStep("单元键")</c>，两者是同一个键。
/// </para>
/// <para>普通权限宿主里 <c>lt.Actions.RunStep</c> / <c>lt.Actions.CallSub</c> 不可用，所以单元的
/// 门面成员会抛前置条件错误；纯函数成员（<c>lt.Text.MarkdownCell</c> / <c>lt.Files.ActionDir</c> /
/// <c>lt.Vars.*</c> / <c>lt.State.*</c>）照常能用。</para>
/// </remarks>
public sealed class LtRoot
{
    internal LtRoot(CSharpContext context)
    {
        Context = context;
        Invoke = new LtInvoke(context);
        Vars = context.Vars;
        Log = new LtLog(context);
        Stop = new LtStop(context);
        Cache = context.Cache;
        Selection = new LtSelection(Invoke);
        Clipboard = new LtClipboard(Invoke);
        Files = new LtFiles(Invoke);
        Ui = new LtUi(Invoke);
        Window = new LtWindow(Invoke);
        Apps = new LtApps(Invoke);
        Screen = new LtScreen(Invoke);
        Text = new LtText(Invoke);
        Notes = new LtNotes(Invoke);
        State = new LtState(Invoke);
        Data = new LtData(Invoke);
        Actions = new LtActions(Invoke);
    }

    internal CSharpContext Context { get; }

    internal LtInvoke Invoke { get; }

    /// <summary>与脚本变量表是同一个对象（不是包装）。</summary>
    public CSharpHost Vars { get; }

    public LtLog Log { get; }

    public LtStop Stop { get; }

    public ScriptCache Cache { get; }

    public LtSelection Selection { get; }

    public LtClipboard Clipboard { get; }

    public LtFiles Files { get; }

    public LtUi Ui { get; }

    public LtWindow Window { get; }

    public LtApps Apps { get; }

    public LtScreen Screen { get; }

    public LtText Text { get; }

    public LtNotes Notes { get; }

    public LtState State { get; }

    public LtData Data { get; }

    public LtActions Actions { get; }

    /// <summary>按失败性质抛错：<c>lt.Fail("notFound", "没找到")</c>（只认 ActionErrors.Keys）。</summary>
    [LtUnit(null, Summary = "按失败性质抛错（notFound / timeout / precondition / unknown）", Returns = "void")]
    public void Fail(string kind, string message) => Context.Fail(kind, message);
}
