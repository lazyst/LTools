namespace LTools.Features.Script;

/// <summary>运行日志：写 <c>AppLog</c> 的 <c>Script</c> 分类，并转发给本次运行的日志回调。</summary>
public sealed class LtLog
{
    private readonly CSharpContext _context;

    internal LtLog(CSharpContext context) => _context = context;

    [LtUnit(null, Summary = "写一条 info 日志", Returns = "void")]
    public void Info(string text) => _context.Log(text);

    [LtUnit(null, Summary = "写一条 warn 日志", Returns = "void")]
    public void Warn(string text) => _context.Warn(text);

    [LtUnit(null, Summary = "写一条 error 日志", Returns = "void")]
    public void Error(string text) => _context.Error(text);
}
