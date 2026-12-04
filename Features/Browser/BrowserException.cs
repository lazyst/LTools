namespace LTools.Features.Browser;

/// <summary>浏览器桥 / 扩展返回的错误；<see cref="Code"/> 对应 notfound / timeout / precondition。</summary>
internal sealed class BrowserException : Exception
{
    public BrowserException(string code, string message) : base(message) => Code = code;

    public BrowserException(string code, string message, Exception inner) : base(message, inner) =>
        Code = code;

    public string Code { get; }
}
