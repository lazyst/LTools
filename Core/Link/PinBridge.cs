using System;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Core.Link;

/// <summary>
/// 贴图的**执行器侧**：把「把这张图贴到屏幕上」转给普通权限宿主。
/// </summary>
/// <remarks>
/// 贴图窗口归宿主（见 <c>docs/architecture.md</c>）：执行器不解码、不建窗口，只把已解析好的
/// 绝对路径、可选落点与缩放送过去，拿回窗口的实际矩形。没连上返回 <c>null</c>，
/// 由调用方报前置条件——不在这里另建一套本地窗口。
/// </remarks>
internal static class PinBridge
{
    /// <summary>解码大图 + 建窗口可能要几秒；超时按失败报，不无限挂着。</summary>
    private const int TimeoutMs = 30_000;

    /// <summary>
    /// 贴一张图；<c>null</c> = 宿主没连上 / 对端异常。<paramref name="x"/> / <paramref name="y"/>
    /// 都为 <c>null</c> = 居中；<paramref name="scale"/> 为 <c>null</c> = 窗口默认（原尺寸，装不下再缩小）。
    /// </summary>
    public static PinImageReply? TryPin(string path, int? x, int? y, double? scale, CancellationToken token)
    {
        if (!LinkWorker.IsConnected) return null;

        try
        {
            LinkMessage reply = LinkWorker
                .RequestAsync(LinkMethods.PinImage, new PinImageRequest(path, x, y, scale), TimeoutMs, token)
                .GetAwaiter().GetResult();

            if (!reply.Ok || reply.Read<PinImageReply>() is not { } result)
            {
                AppLog.Warn("Pin", $"宿主没能贴图：{reply.Error}");
                return null;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Pin", $"贴图请求失败：{ex.Message}");
            return null;
        }
    }
}
