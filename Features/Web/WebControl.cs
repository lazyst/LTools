using System;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Link;

namespace LTools.Features.Web;

/// <summary>「Web 应用」设置卡片与管理器的唯一入口：宿主走链路，执行器直接调本地。</summary>
internal static class WebControl
{
    public static Task<(WebState? State, string? Error)> StatusAsync() =>
        CallAsync<WebState>(WebMethods.Status, null);

    public static Task<(WebState? State, string? Error)> ApplyAsync(WebApplyRequest request) =>
        CallAsync<WebState>(WebMethods.Apply, request);

    public static Task<(WebState? State, string? Error)> StopAsync(string key) =>
        CallAsync<WebState>(WebMethods.Stop, new WebKeyRequest(key));

    public static Task<(WebState? State, string? Error)> StopAllAsync() =>
        CallAsync<WebState>(WebMethods.StopAll, null);

    public static Task<(WebRevealReply? Reply, string? Error)> RevealTokenAsync(string key) =>
        CallAsync<WebRevealReply>(WebMethods.RevealToken, new WebKeyRequest(key));

    public static Task<(WebRevealReply? Reply, string? Error)> ResetTokenAsync(string key) =>
        CallAsync<WebRevealReply>(WebMethods.ResetToken, new WebKeyRequest(key));

    public static Task<(WebPasswordReply? Reply, string? Error)> SetPasswordAsync(string key, string? password) =>
        CallAsync<WebPasswordReply>(WebMethods.SetPassword, new WebSetPasswordRequest(key, password));

    public static Task<(WebUsersReply? Reply, string? Error)> UsersAsync(string key) =>
        CallAsync<WebUsersReply>(WebMethods.Users, new WebKeyRequest(key));

    public static Task<(WebUsersReply? Reply, string? Error)> AddUserAsync(string key, string name,
        string? password, string? role) =>
        CallAsync<WebUsersReply>(WebMethods.AddUser,
            new WebUserUpsertRequest(key, name, password, role, null));

    public static Task<(WebUsersReply? Reply, string? Error)> UpdateUserAsync(string key, string name,
        string? role, bool? disabled) =>
        CallAsync<WebUsersReply>(WebMethods.UpdateUser,
            new WebUserUpsertRequest(key, name, null, role, disabled));

    public static Task<(WebUsersReply? Reply, string? Error)> DeleteUserAsync(string key, string name) =>
        CallAsync<WebUsersReply>(WebMethods.DeleteUser,
            new WebUserUpsertRequest(key, name, null, null, null));

    public static Task<(WebUsersReply? Reply, string? Error)> ResetUserPasswordAsync(string key, string name) =>
        CallAsync<WebUsersReply>(WebMethods.ResetUserPassword,
            new WebUserUpsertRequest(key, name, null, null, null));

    /// <summary>宿主走链路，执行器直接调本地：返回「值 + 给人看的错误」。</summary>
    private static async Task<(T? Value, string? Error)> CallAsync<T>(string method, object? payload)
        where T : class
    {
        if (AppRole.IsUiHost)
        {
            LinkMessage? reply = await WebBridge.RawAsync(method, payload).ConfigureAwait(false);
            if (reply == null) return (null, "主程序没连上");
            return reply.Ok ? (reply.Read<T>(), null) : (null, reply.Error ?? "主程序拒绝了这次改动");
        }

        try
        {
            LinkMessage reply = WebLinkHost.Handle(LinkMessage.Request(1, method, payload));
            return reply.Ok ? (reply.Read<T>(), null) : (null, reply.Error ?? "命令失败");
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }
}
