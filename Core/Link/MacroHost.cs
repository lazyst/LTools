using System;
using System.Threading;
using System.Threading.Tasks;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 键鼠回放的**执行器侧**：录制要钩子 / 键鼠注入，只能在提权进程里做。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="MacroBridge"/> 配对：宿主发命令，这里做，然后把录制生命周期**广播**回去
/// （<c>macro.started</c> / <c>stopped</c> / <c>recorded</c>）。
/// </para>
/// <para>
/// 广播不带 token 是刻意的：录制是进程内唯一的，谁发起的都一样，宿主那边只要有窗口藏着就显示回来。
/// 用热键开始的录制也走这条广播（<see cref="Start"/> 在 <c>App.OnStartup</c> 里调一次，
/// 不能只靠「第一次收到宏命令」时才挂事件——那时热键录制可能早就开始了）。
/// </para>
/// <para>
/// 只有目标是「编辑器里那一步」的录制才需要经链路把数据送回去；热键 / 托盘发起的那条在
/// <see cref="App"/> 里直接建动作，不绕一趟宿主。
/// </para>
/// </remarks>
internal static class MacroHost
{
    private static int _started;

    /// <summary>挂上录制广播（幂等；<c>App.OnStartup</c> 调一次）。</summary>
    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;

        MacroRecorder.RecordingStarted += () => Notify(MacroMethods.EventStarted);
        MacroRecorder.RecordingStopped += () => Notify(MacroMethods.EventStopped);

        MacroRecorder.Recorded += result =>
        {
            if (result.Target != MacroRecordTarget.Step) return;
            Notify(MacroMethods.EventRecorded,
                new MacroRecordedEvent(result.Data.Serialize(), result.Ticket));
        };
    }

    /// <summary>这两条方法名归这里处理（同步入口与异步链路共用一张名单）。</summary>
    public static bool IsCommand(string method) => method is MacroMethods.Record or MacroMethods.Stop;

    /// <summary>处理一条宏命令；不是这些方法时返回 null（调用方回「未知命令」）。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkChannel channel, LinkMessage request)
    {
        if (!IsCommand(request.Method)) return null;
        return Task.FromResult(Handle(request));
    }

    /// <summary>同步执行一条宏命令（自测 / 冒烟直接调它，不必起管道）。</summary>
    public static LinkMessage Handle(LinkMessage request) => request.Method switch
    {
        MacroMethods.Record => Record(request),
        MacroMethods.Stop => Stop(request),
        _ => LinkMessage.Response(request, error: "未知的键鼠回放命令：" + request.Method),
    };

    // ============ 录制 ============

    private static LinkMessage Record(LinkMessage request)
    {
        if (MacroRecorder.IsRecording)
            return LinkMessage.Response(request, new MacroRecordReply(false, "已经在录制了"));

        MacroRecordRequest? req = request.Read<MacroRecordRequest>();
        bool forStep = string.Equals(req?.Target, MacroRecordTargetText.Step, StringComparison.OrdinalIgnoreCase);

        // 被拒绝时 MacroRecorder 自己会弹提示（功能关了 / 正在回放 / 有动作在跑）：这里只回
        // 「没开始」，**不带原因**——宿主看到空原因就不再多弹一张卡片。
        if (forStep) MacroRecorder.StartForStep(req?.Ticket);
        else MacroRecorder.Start();

        return LinkMessage.Response(request, new MacroRecordReply(MacroRecorder.IsRecording, null));
    }

    private static LinkMessage Stop(LinkMessage request)
    {
        MacroRecorder.Stop(force: true);
        return LinkMessage.Response(request);
    }

    private static void Notify(string method, object? payload = null)
    {
        try { _ = LinkWorker.NotifyAsync(method, payload); }
        catch (Exception ex) { AppLog.Warn("Macro", $"通知宿主失败（{method}）：{ex.Message}"); }
    }
}

/// <summary>请求里 <c>Target</c> 的两个取值（与 <see cref="MacroRecordTarget"/> 一一对应）。</summary>
internal static class MacroRecordTargetText
{
    public const string Action = "action";
    public const string Step = "step";

    public static string Of(MacroRecordTarget target) =>
        target == MacroRecordTarget.Step ? Step : Action;
}
