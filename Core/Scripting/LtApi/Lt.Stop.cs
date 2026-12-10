namespace LTools.Features.Script;

/// <summary>本次运行的停止令牌：停止热键 / 超时都会取消它。</summary>
public sealed class LtStop
{
    private readonly CSharpContext _context;

    internal LtStop(CSharpContext context) => _context = context;

    /// <summary>协作式停止点；长循环里主动调用。</summary>
    [LtUnit(null, Summary = "协作式停止点（停止热键 / 超时会抛已停止）", Returns = "void")]
    public void Check() => _context.CheckStop();

    /// <summary>停止令牌；可读 <c>IsCancellationRequested</c> / 等 <c>WaitHandle</c>。</summary>
    [LtUnit(null, Summary = "本次运行的停止令牌 CancellationToken", Returns = "CancellationToken")]
    public CancellationToken Token => _context.Token;
}
