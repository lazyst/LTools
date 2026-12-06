using System;
using System.Threading.Tasks;
using LTools.Core.Api;

namespace LTools.Core.Link;

/// <summary>本地接口的**宿主侧**：设置页只经这里查状态 / 存配置 / 重置令牌。</summary>
internal static class ApiBridge
{
    private const int WriteTimeoutMs = 5_000;
    private const int StatusTimeoutMs = 1_500;

    private static LinkServer? _link;

    public static void Attach(LinkServer server) => _link = server;

    public static async Task<ApiState?> StatusAsync(int timeoutMs = StatusTimeoutMs)
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected) return null;

        try
        {
            LinkMessage reply = await link.RequestAsync(ApiMethods.Status, timeoutMs: timeoutMs)
                .ConfigureAwait(false);
            return reply.Ok ? reply.Read<ApiState>() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static ApiState? Apply(ApiApplyRequest request, out string? error) =>
        Request(ApiMethods.Apply, request, out error)?.Read<ApiState>();

    public static async Task<(ApiState? State, string? Error)> ApplyAsync(ApiApplyRequest request)
    {
        var (reply, error) = await RequestAsync(ApiMethods.Apply, request).ConfigureAwait(false);
        return (reply?.Read<ApiState>(), error);
    }

    public static ApiState? ResetToken(out string? error) =>
        Request(ApiMethods.ResetToken, null, out error)?.Read<ApiState>();

    public static async Task<(ApiState? State, string? Error)> ResetTokenAsync()
    {
        var (reply, error) = await RequestAsync(ApiMethods.ResetToken, null).ConfigureAwait(false);
        return (reply?.Read<ApiState>(), error);
    }

    private static LinkMessage? Request(string method, object? payload, out string? error)
    {
        var (reply, message) = RequestAsync(method, payload).GetAwaiter().GetResult();
        error = message;
        return reply;
    }

    private static async Task<(LinkMessage? Reply, string? Error)> RequestAsync(string method, object? payload)
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
            return (null, "主程序没连上");

        try
        {
            LinkMessage reply = await link.RequestAsync(method, payload, timeoutMs: WriteTimeoutMs)
                .ConfigureAwait(false);
            return reply.Ok ? (reply, null) : (null, reply.Error ?? "主程序拒绝了这次改动");
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }
}
