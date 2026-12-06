using System;
using System.Collections.Generic;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Link;
using LTools.Core.Running;
using LTools.Features.Api;
using LTools.Features.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 本地接口的纯逻辑：令牌形状 / 比较 / 打码、端口归一、限流窗口、链路命令、SSE 事件名。
/// 真 Kestrel 收发靠 <c>tests/ApiSmoke</c>。
/// </summary>
internal static class ApiSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("api", "接口令牌：生成 / 定长比较 / 打码", Tokens));
        cases.Add(new("api", "接口端口归一到 1024–65535，且不撞 MCP", Ports));
        cases.Add(new("api", "接口限流：窗口内限额 / 跨窗口恢复 / 按来源分开", RateLimits));
        cases.Add(new("api", "接口链路命令：三条各有归属", LinkCommands));
        cases.Add(new("api", "SSE 事件名按运行状态映射", EventNames));
    }

    private static void Tokens()
    {
        string one = ApiSettings.NewToken();
        string two = ApiSettings.NewToken();

        Check.True(one.StartsWith("la_", StringComparison.Ordinal), "接口令牌带 la_ 前缀");
        Check.Equal(3 + 64, one.Length, "令牌 = 前缀 + 32 字节十六进制");
        Check.True(one != two, "每次生成都不同");
        Check.True(ApiSettings.TokenEquals(one, one), "同一个令牌比较相等");
        Check.False(ApiSettings.TokenEquals(two, one), "不同令牌比较不等");
        Check.False(ApiSettings.TokenEquals(one[..^1], one), "少一位不算相等（定长比较不靠前缀）");
        Check.False(ApiSettings.TokenEquals(null, one), "没带令牌一律不等");
        Check.False(ApiSettings.TokenEquals("", one), "空令牌一律不等");
        Check.False(ApiSettings.TokenEquals("", ""), "双方都空也不算相等");

        string masked = TokenUtil.Mask(one);
        Check.True(masked != one, "打码后不是原令牌");
        Check.False(masked.Contains(one, StringComparison.Ordinal), "打码结果里找不到完整令牌");
        Check.True(masked.Contains('…'), "打码用省略号");
        Check.Equal(one[..6], masked[..6], "保留前 6 位方便对号");
        Check.Equal("", TokenUtil.Mask(null), "没有令牌就打码成空串");

        var state = new ApiState(true, false, ApiSettings.DefaultPort, one, true, 18767, null, 2, 1);
        Check.Equal(masked, state.MaskedToken, "状态回执里的令牌也是打码形态");
        Check.Equal(2, state.RunningCount, "状态回执带运行数");
        Check.Equal(1, state.QueuedCount, "状态回执带排队数");
    }

    private static void Ports()
    {
        Check.Equal(18767, ApiSettings.DefaultPort, "默认端口 18767");
        Check.True(ApiSettings.DefaultPort != AiSettings.DefaultPort, "与 MCP 端口分开，两个服务能同时开");
        Check.Equal(ApiSettings.DefaultPort, ApiSettings.NormalizePort(0), "0 归到默认");
        Check.Equal(ApiSettings.DefaultPort, ApiSettings.NormalizePort(1023), "1023 太低");
        Check.Equal(1024, ApiSettings.NormalizePort(1024), "1024 是下限");
        Check.Equal(18767, ApiSettings.NormalizePort(18767), "正常端口原样");
        Check.Equal(65535, ApiSettings.NormalizePort(65535), "65535 是上限");
        Check.Equal(ApiSettings.DefaultPort, ApiSettings.NormalizePort(65536), "65536 越界");
        Check.Equal(ApiSettings.DefaultPort, ApiSettings.NormalizePort(-1), "负数越界");
    }

    private static void RateLimits()
    {
        var limiter = new ApiRateLimiter(limit: 3, windowMs: 10_000);

        Check.True(limiter.TryAcquire("127.0.0.1", 0), "窗口内第 1 次");
        Check.True(limiter.TryAcquire("127.0.0.1", 100), "窗口内第 2 次");
        Check.True(limiter.TryAcquire("127.0.0.1", 200), "窗口内第 3 次");
        Check.False(limiter.TryAcquire("127.0.0.1", 300), "第 4 次超额");
        Check.False(limiter.TryAcquire("127.0.0.1", 9_999), "窗口没走完还是超额");

        Check.True(limiter.TryAcquire("::1", 300), "另一个来源有自己的窗口");
        Check.True(limiter.TryAcquire("::1", 300), "另一个来源的第 2 次");
        Check.True(limiter.TryAcquire("::1", 301), "另一个来源的第 3 次");
        Check.False(limiter.TryAcquire("::1", 302), "另一个来源也有同样的限额");

        Check.True(limiter.TryAcquire("127.0.0.1", 10_000), "跨窗口恢复");
        Check.True(limiter.TryAcquire("127.0.0.1", 10_001), "新窗口第 2 次");
        Check.True(limiter.TryAcquire("127.0.0.1", 10_002), "新窗口第 3 次");
        Check.False(limiter.TryAcquire("127.0.0.1", 10_003), "新窗口第 4 次再超额");

        Check.Equal(6, limiter.RetryAfterSeconds("127.0.0.1", 14_000), "Retry-After 按窗口剩余秒数向上取整");
        Check.Equal(1, limiter.RetryAfterSeconds("unknown", 0), "没记录的来源至少回 1 秒");
    }

    private static void LinkCommands()
    {
        Check.Equal("api.status", ApiMethods.Status, "看状态的方法名");
        Check.Equal("api.apply", ApiMethods.Apply, "存配置的方法名");
        Check.Equal("api.resetToken", ApiMethods.ResetToken, "重置令牌的方法名");

        Check.True(ApiLinkHost.IsCommand(ApiMethods.Status), "状态命令归 ApiLinkHost");
        Check.True(ApiLinkHost.IsCommand(ApiMethods.Apply), "保存命令归 ApiLinkHost");
        Check.True(ApiLinkHost.IsCommand(ApiMethods.ResetToken), "重置命令归 ApiLinkHost");
        Check.False(ApiLinkHost.IsCommand("mcp.status"), "MCP 的命令不接");
        Check.False(ApiLinkHost.IsCommand("api.unknown"), "不认识的方法不接");

        ApiApplyRequest? request = LinkMessage.Request(1, ApiMethods.Apply,
                new ApiApplyRequest(Enabled: true, AllowExec: false, Port: 18767))
            .Read<ApiApplyRequest>();
        Check.True(request is { Enabled: true, AllowExec: false, Port: 18767 }, "保存请求往返");
    }

    private static void EventNames()
    {
        Check.Equal("queued", ApiHost.EventName(Snapshot(RunStatus.queued)), "排队 → queued");
        Check.Equal("started", ApiHost.EventName(Snapshot(RunStatus.running)), "开跑 → started");
        Check.Equal("finished", ApiHost.EventName(Snapshot(RunStatus.done)), "跑完 → finished");
        Check.Equal("finished", ApiHost.EventName(Snapshot(RunStatus.failed)), "失败 → finished");
        Check.Equal("finished", ApiHost.EventName(Snapshot(RunStatus.stopped)), "用户停止 → finished");
        Check.Equal("cancelled", ApiHost.EventName(Snapshot(RunStatus.cancelled)), "没开跑就取消 → cancelled");
    }

    private static RunSnapshot Snapshot(RunStatus status) => new(
        "run-1", "a1", "动作", null, status, RunStopReason.user, RunSource.Panel, true, 0, 0, false, false, null, 0, 0);
}

