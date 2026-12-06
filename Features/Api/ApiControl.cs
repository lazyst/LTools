using System;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Api;
using LTools.Core.Link;

namespace LTools.Features.Api;

/// <summary>「本地接口」设置卡片的唯一入口：宿主走链路，执行器直接调本地。</summary>
internal static class ApiControl
{
    public static Task<ApiState?> StatusAsync() =>
        AppRole.IsUiHost ? ApiBridge.StatusAsync() : Task.FromResult<ApiState?>(ApiLinkHost.Status());

    public static async Task<(ApiState? State, string? Error)> ApplyAsync(ApiApplyRequest request)
    {
        if (AppRole.IsUiHost) return await ApiBridge.ApplyAsync(request).ConfigureAwait(false);

        try { return (await Task.Run(() => ApiLinkHost.Save(request)).ConfigureAwait(false), null); }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public static async Task<(ApiState? State, string? Error)> ResetTokenAsync()
    {
        if (AppRole.IsUiHost) return await ApiBridge.ResetTokenAsync().ConfigureAwait(false);

        try { return (await Task.Run(ApiLinkHost.ResetToken).ConfigureAwait(false), null); }
        catch (Exception ex) { return (null, ex.Message); }
    }
}
