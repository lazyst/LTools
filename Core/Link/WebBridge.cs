using System;
using System.Threading.Tasks;

namespace LTools.Core.Link;

/// <summary>
/// Web 应用的**宿主侧**：设置页 / 管理器只经这里查状态、改配置、管凭据。
/// </summary>
/// <remarks>
/// 与 <see cref="ApiBridge"/> 同一套路：宿主不直接读 <c>api/web.json</c>（物理写者是执行器），
/// 明文密码 / 令牌只在用户点「显示 / 复制」时走一次单次请求，日志里不出现。
/// </remarks>
internal static class WebBridge
{
    private const int WriteTimeoutMs = 5_000;
    private const int StatusTimeoutMs = 1_500;

    private static LinkServer? _link;

    public static void Attach(LinkServer server) => _link = server;

    /// <summary>原始请求：给 <see cref="LTools.Features.Web.WebControl"/> 统一读回执用。</summary>
    public static async Task<LinkMessage?> RawAsync(string method, object? payload,
        int timeoutMs = WriteTimeoutMs)
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected) return null;

        try
        {
            return await link.RequestAsync(method, payload, timeoutMs: timeoutMs).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>状态页每秒问一次：超时短，拿不到就当作「看不到」。</summary>
    public static Task<LinkMessage?> StatusRawAsync() =>
        RawAsync(WebMethods.Status, null, StatusTimeoutMs);
}
