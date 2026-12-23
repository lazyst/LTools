using System;
using System.Collections.Generic;
using System.Threading;
using LTools.Core.Actions;

namespace LTools.Core.Link;

/// <summary>
/// 交互类动作单元的**执行器侧**：把「要用户输入 / 选择 / 确认」转给普通权限宿主，宿主没连上就在本地弹。
/// </summary>
/// <remarks>
/// <para>
/// 动作在提权进程里跑（要注入、要 UIA、要脚本），但界面归宿主——所以弹窗这件事要过链路。
/// 返回 <c>null</c> 表示**没转交**（宿主没起 / 刚启动还没连上 / 对端出错），调用方照旧用本地窗口，
/// 这样「宿主挂了」只是体验降级，不会让动作卡死。
/// </para>
/// <para>
/// 方法都是阻塞的：调用它们的是动作的执行线程（本来就是同步的步骤单元），不是 UI 或钩子线程。
/// 停止热键通过 <see cref="CancellationToken"/> 打断等待，并让宿主把还开着的窗口关掉。
/// </para>
/// </remarks>
internal static class UiBridge
{
    /// <summary>要一段文本；<c>null</c> = 没转交（调用方本地弹）。</summary>
    public static UiInputReply? TryInput(string title, string prompt, string defaultValue, bool multiline,
        CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiInputRequest(dialogId, title, prompt, defaultValue, multiline);
        return Ask<UiInputReply>(UiMethods.Input, request, dialogId, timeoutMs: 0, token);
    }

    /// <summary>确认框 / 选择器；<c>null</c> = 没转交。</summary>
    public static UiChoiceReply? TryChoice(string title, string message,
        IReadOnlyList<string> options, IReadOnlyList<string> buttons, bool selectMode, int timeoutMs,
        CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiChoiceRequest(dialogId, title, message,
            new List<string>(options), new List<string>(buttons), selectMode, timeoutMs);
        return Ask<UiChoiceReply>(UiMethods.Choice, request, dialogId, timeoutMs, token);
    }

    /// <summary>多选；<c>null</c> = 没转交。</summary>
    public static UiChoiceManyReply? TryChoiceMany(string title, string message,
        IReadOnlyList<string> options, IReadOnlyList<string> prechecked, int timeoutMs,
        CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiChoiceManyRequest(dialogId, title, message,
            new List<string>(options), new List<string>(prechecked), timeoutMs);
        return Ask<UiChoiceManyReply>(UiMethods.ChoiceMany, request, dialogId, timeoutMs, token);
    }

    /// <summary>
    /// 文本编辑器；<c>null</c> = 没转交。<paramref name="waiting"/> = 这一步要等用户（读取 / 等关闭），
    /// 只有它会一直挂着——「显示后立刻继续」必须马上返回，不能把流程卡在窗口上。
    /// </summary>
    public static UiTextWindowReply? TryTextWindow(string mode, string key, string title, string text,
        bool append, bool wait, bool monospace, CancellationToken token,
        CodeLanguage language = CodeLanguage.text, string baseDirectory = "")
    {
        bool waiting = string.Equals(mode, "read", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(mode, "close", StringComparison.OrdinalIgnoreCase) && wait);

        string dialogId = NewDialogId();
        var request = new UiTextWindowRequest(dialogId, mode, key, title, text, append, wait, monospace,
            language.ToString(), baseDirectory);
        return Ask<UiTextWindowReply>(UiMethods.TextWindow, request, dialogId,
            timeoutMs: waiting ? 0 : 30_000, token);
    }

    /// <summary>选择文件 / 文件夹；<c>null</c> = 没转交（调用方本地弹）。</summary>
    public static UiSelectFileReply? TrySelectFile(string kind, string title, string filter, string initialDir,
        CancellationToken token)
    {
        var request = new UiSelectFileRequest(kind, title, filter, initialDir);

        // 系统文件框是模态的、关不掉：只能等用户自己处理（浏览几分钟很正常，别设短超时，
        // 超时会退回本地再弹一个，屏幕上就有两个框）。停止热键到这里只会放弃这一次运行。
        return Ask<UiSelectFileReply>(UiMethods.SelectFile, request, dialogId: "", timeoutMs: 0, token);
    }

    /// <summary>屏幕取点；<c>null</c> = 没转交（调用方本地弹遮罩）。</summary>
    public static UiPickPointReply? TryPickPoint(string hint, CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiPickPointRequest(dialogId, hint);

        // 遮罩是模态的（与文件框同一个限制）：等用户点完或按 Esc，别设短超时。
        return Ask<UiPickPointReply>(UiMethods.PickPoint, request, dialogId, timeoutMs: 0, token);
    }

    /// <summary>屏幕取色；与取点走同一个遮罩与同一条请求，只是带回色值。</summary>
    public static UiPickPointReply? TryPickColor(CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiPickPointRequest(dialogId, "", WantColor: true);

        // 模态遮罩：等用户点完或按 Esc（与取点同口径）。
        return Ask<UiPickPointReply>(UiMethods.PickPoint, request, dialogId, timeoutMs: 0, token);
    }

    /// <summary>声明式表单；<c>null</c> = 没转交（调用方本地弹）。</summary>
    public static UiFormReply? TryForm(string title, IReadOnlyList<UiFormField> fields, int timeoutMs,
        CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiFormRequest(dialogId, title, new List<UiFormField>(fields), timeoutMs);
        return Ask<UiFormReply>(UiMethods.Form, request, dialogId, timeoutMs, token);
    }

    /// <summary>
    /// 进度窗；<c>null</c> = 没转交（宿主没起，调用方回退成 shown = false）。
    /// 显示 / 更新都是**立刻返回**，不把流程卡在窗口上。
    /// </summary>
    public static bool? TryProgress(string mode, string key, string title, double value, string text,
        CancellationToken token)
    {
        string dialogId = NewDialogId();
        var request = new UiProgressRequest(dialogId, mode, key, title, value, text);
        UiProgressReply? reply = Ask<UiProgressReply>(UiMethods.Progress, request, dialogId,
            timeoutMs: 5000, token);
        return reply?.Shown;
    }

    private static string NewDialogId() => Guid.NewGuid().ToString("N");

    private static T? Ask<T>(string method, object request, string dialogId, int timeoutMs, CancellationToken token)
        where T : class
    {
        if (!LinkWorker.IsConnected) return null;

        // 「一直等」（timeoutMs = 0）也给链路一个够长的上限：真正的超时由宿主那侧算，
        // 这里只是防止对端消失后永远挂着（链路层把 0 当成 1ms，不能传 0）。
        int rpcTimeout = timeoutMs > 0 ? timeoutMs + 5000 : 12 * 60 * 60 * 1000;

        try
        {
            LinkMessage reply = LinkWorker.RequestAsync(method, request, rpcTimeout, token)
                .GetAwaiter().GetResult();

            if (!reply.Ok)
            {
                AppLog.Warn("Ui", $"宿主没能弹出交互窗口（{method}）：{reply.Error}，退回本地弹窗");
                Cancel(dialogId);
                return null;
            }

            return reply.Read<T>();
        }
        catch (OperationCanceledException)
        {
            // 停止热键：把宿主那个窗口关掉（它自己不知道流程已经停了），再按「已停止」抛出。
            Cancel(dialogId);
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (Exception ex) when (ex is not ActionAbortedException)
        {
            // 超时 / 对端异常：宿主可能已经把窗口开出来了，先让它收掉，再退回本地弹窗。
            AppLog.Warn("Ui", $"交互请求失败（{method}）：{ex.Message}，退回本地弹窗");
            Cancel(dialogId);
            return null;
        }
    }

    /// <summary>让宿主关掉还开着的交互窗口（幂等；没开就是 no-op）。</summary>
    private static void Cancel(string dialogId) =>
        _ = LinkWorker.NotifyAsync(UiMethods.Cancel, new UiCancelRequest(dialogId));
}
