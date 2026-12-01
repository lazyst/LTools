using System;
using System.Threading;
using System.Threading.Tasks;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 键鼠回放的**宿主侧**：录制交给执行器（要钩子）。
/// </summary>
/// <remarks>
/// <para>
/// 只有宿主里的窗口会调；执行器自己走 <see cref="MacroRecorder"/>。失败一律给可显示的原因
/// （超时 / 没连上 / 执行器拒绝），调用方据此提示，别假装成功。
/// </para>
/// <para>
/// 录制 / 回放的通知是**广播**（见 <see cref="MacroMethods"/>）：录制是进程内唯一的，所以
/// <see cref="IsRecording"/> 既在「自己发起」时置位，也在收到 <c>macro.started</c> 时置位——
/// 用热键开始录制时，开着的编辑器一样要跟着让开。
/// </para>
/// </remarks>
internal static class MacroBridge
{
    /// <summary>开始 / 停止的答复只要「有没有真的开始」，给宽一点无所谓。</summary>
    private const int StartTimeoutMs = 3_000;

    private static LinkServer? _link;
    private static int _recording;
    private static int _stops;

    /// <summary>录制真的开始（自己发起的与热键发起的都算）。</summary>
    public static event Action? Started;

    /// <summary>录制结束（没录到内容也算结束）：藏起来的窗口可以回来了。</summary>
    public static event Action? Stopped;

    /// <summary>录完的数据（只对「编辑器那一步」的录制发出；带票号供编辑器认领）。</summary>
    public static event Action<MacroRecordResult>? Recorded;

    public static bool IsRecording => Volatile.Read(ref _recording) != 0;

    /// <summary>宿主启动链路服务端后挂上（与其它 Bridge 同一处）。</summary>
    public static void Attach(LinkServer server) => _link = server;

    /// <summary>开始录制，结果送回发起它的编辑器（<paramref name="ticket"/> 原样带回）。</summary>
    public static bool StartForStep(string ticket, out string? error)
    {
        error = null;

        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            error = "主程序没连上，没能开始录制";
            return false;
        }

        int stops = Volatile.Read(ref _stops);

        try
        {
            LinkMessage reply = link.RequestAsync(MacroMethods.Record,
                    new MacroRecordRequest(MacroRecordTargetText.Step, ticket), timeoutMs: StartTimeoutMs)
                .GetAwaiter().GetResult();

            MacroRecordReply? result = reply.Read<MacroRecordReply>();
            if (!reply.Ok || result is not { Started: true })
            {
                // 原因全是 null = 执行器那边已经提示过（功能关了 / 正在回放 / 有动作在跑），
                // 调用方看到空原因就别再弹第二张卡片。
                error = result?.Error ?? reply.Error;
                return false;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        // 事件可能比答复先到（执行器回完就广播）：只有这期间没停过才把本地状态置成录制中，
        // 否则会把刚收到的 `macro.stopped` 又翻回「正在录制」。
        if (Volatile.Read(ref _stops) == stops) Volatile.Write(ref _recording, 1);
        return true;
    }

    /// <summary>结束录制（关编辑器时兜底）；结束通知照常回来。</summary>
    public static void Stop()
    {
        LinkServer? link = _link;
        if (link == null || !link.IsConnected) return;
        _ = Task.Run(async () =>
        {
            try { await link.RequestAsync(MacroMethods.Stop, timeoutMs: StartTimeoutMs); }
            catch (Exception ex) { AppLog.Warn("Macro", "停止录制失败：" + ex.Message); }
        });
    }

    /// <summary>执行器发来的宏通知（录制）；不是这些方法时什么都不做。</summary>
    public static void OnEvent(LinkMessage message)
    {
        switch (message.Method)
        {
            case MacroMethods.EventStarted:
                Volatile.Write(ref _recording, 1);
                Started?.Invoke();
                break;

            case MacroMethods.EventStopped:
                Volatile.Write(ref _recording, 0);
                Interlocked.Increment(ref _stops);
                Stopped?.Invoke();
                break;

            case MacroMethods.EventRecorded:
                if (message.Read<MacroRecordedEvent>() is not { } recorded) break;
                if (MacroData.Parse(recorded.Data) is not { IsEmpty: false } data) break;
                Recorded?.Invoke(new MacroRecordResult(data, MacroRecordTarget.Step, recorded.Ticket));
                break;
        }
    }
}
