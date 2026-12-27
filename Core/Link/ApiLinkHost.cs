using System.Threading.Tasks;
using LTools.Core.Api;
using LTools.Core.Running;
using LTools.Features.Api;
using LTools.Features.Running;

namespace LTools.Core.Link;

/// <summary>
/// 本地接口的**执行器侧**：配置属主、服务本体、状态查询。
/// </summary>
/// <remarks>
/// 与 <see cref="ApiBridge"/> 配对。配置只走 <see cref="ApiSettings"/>；重启一律排后台
/// （<see cref="ApiHost.Apply"/> 会等旧实例释放端口，最多 8 秒，链路不能等）。
/// </remarks>
internal static class ApiLinkHost
{
    public static bool IsCommand(string method) =>
        method is ApiMethods.Status or ApiMethods.Apply or ApiMethods.ResetToken;

    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request) => request.Method switch
    {
        ApiMethods.Status => Task.FromResult(LinkMessage.Response(request, Status())),
        ApiMethods.Apply => Task.FromResult(Apply(request)),
        ApiMethods.ResetToken => Task.FromResult(LinkMessage.Response(request, ResetToken())),
        _ => null,
    };

    public static LinkMessage Handle(LinkMessage request) => request.Method switch
    {
        ApiMethods.Status => LinkMessage.Response(request, Status()),
        ApiMethods.Apply => Apply(request),
        ApiMethods.ResetToken => LinkMessage.Response(request, ResetToken()),
        _ => LinkMessage.Response(request, error: "未知的本地接口命令：" + request.Method),
    };

    public static ApiState Status()
    {
        ApiSettings settings = ApiSettings.Load();
        return new ApiState(
            settings.Enabled,
            settings.AllowExec,
            settings.Port,
            settings.Token,
            ApiHost.IsRunning,
            ApiHost.RunningPort,
            ApiHost.LastError ?? settings.LastError,
            RunRegistry.ActiveCount,
            RunQueue.Count);
    }

    public static ApiState Save(ApiApplyRequest request)
    {
        ApiSettings settings = ApiSettings.Load();
        settings.Enabled = request.Enabled;
        settings.AllowExec = request.AllowExec;
        settings.Port = ApiSettings.NormalizePort(request.Port);
        settings.LastError = null;
        settings.Save();

        Restart();
        return Status();
    }

    public static ApiState ResetToken()
    {
        ApiSettings settings = ApiSettings.Load();
        settings.ResetToken();
        Restart();
        return Status();
    }

    private static volatile Task _lastRestart = Task.CompletedTask;

    /// <summary>最近一次后台重启任务（自测 / 冒烟等它读完配置再还原测试文件）。</summary>
    internal static Task LastRestart => _lastRestart;

    /// <summary>配置被整份替换（导入备份 / 重新加载）后请求后台重启，与设置保存同一路径。</summary>
    internal static void RequestRestart() => Restart();

    private static void Restart() => _lastRestart = Task.Run(ApiHost.Apply);

    private static LinkMessage Apply(LinkMessage request)
    {
        ApiApplyRequest? req = request.Read<ApiApplyRequest>();
        return req == null
            ? LinkMessage.Response(request, error: "缺少参数")
            : LinkMessage.Response(request, Save(req));
    }
}
