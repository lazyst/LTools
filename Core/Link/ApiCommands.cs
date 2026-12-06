namespace LTools.Core.Link;

/// <summary>本地接口的设置页链路命令（宿主 → 执行器）。</summary>
internal static class ApiMethods
{
    public const string Status = "api.status";
    public const string Apply = "api.apply";
    public const string ResetToken = "api.resetToken";
}

/// <summary>保存本地接口开关 / 端口；令牌只能重置，不能直接写。</summary>
internal sealed record ApiApplyRequest(bool Enabled, bool AllowExec, int Port);
