using System;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 速记的**宿主侧**：<c>速记/</c> 的写者，也是速记窗口的宿主进程。
/// </summary>
/// <remarks>
/// 直接复用 <see cref="NoteActions"/>（唯一的写实现）与 <see cref="QuickNote.TryOpen"/>，
/// 在链路线程上跑（文件 IO，不占 UI 线程）。打开窗口投到 UI 线程。
/// 失败原因原样回给执行器，由它变成这一步的错误——不在这里静默吞掉。
/// </remarks>
internal static class NoteHost
{
    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request)
    {
        return request.Method switch
        {
            NoteMethods.Write => Task.FromResult(HandleWrite(request)),
            NoteMethods.Open => Task.FromResult(HandleOpen(request)),
            NoteMethods.Edit => Task.FromResult(HandleEdit(request)),
            _ => null,
        };
    }

    private static LinkMessage HandleWrite(LinkMessage request)
    {
        NoteWriteRequest? req = request.Read<NoteWriteRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");

        try
        {
            VarValue result = NoteActions.Write(req);
            AppLog.Info("Note", $"替主程序写入速记：{result.File}");
            NotifyNoteWindow(result.File);
            return LinkMessage.Response(request,
                new NoteWriteReply(true, result.Title, result.Time, result.File, null));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Note", $"替主程序写速记失败：{ex.Message}");
            return LinkMessage.Response(request,
                new NoteWriteReply(false, null, null, null, ex.Message));
        }
    }

    private static LinkMessage HandleOpen(LinkMessage request)
    {
        NoteOpenRequest? req = request.Read<NoteOpenRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");

        try
        {
            string target = (req.Target ?? "").Trim();
            string category = req.Category ?? "";
            if (target.Length > 0 && NoteActions.Resolve(target, category) == null)
            {
                return LinkMessage.Response(request,
                    new NoteOpenReply(false, "找不到速记：" + target, null, null, NotFound: true));
            }

            bool ok = false;
            string? error = null, title = null, path = null;
            if (!Ui.Available)
                return LinkMessage.Response(request,
                    new NoteOpenReply(false, "界面线程还没准备好，稍后再试", null, null));
            // 窗口在 UI 线程；TryOpen 里会 Show，必须投过去再等。
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Ui.Post(() =>
            {
                try { ok = QuickNote.TryOpen(target, category, out error, out title, out path); }
                catch (Exception ex) { error = ex.Message; }
                finally { done.TrySetResult(true); }
            });
            if (!done.Task.Wait(30_000)) error = "打开速记超时";
            if (!ok && error == null) error = "打开速记失败";
            if (ok) AppLog.Info("Note", $"打开速记：{path}");
            return LinkMessage.Response(request, new NoteOpenReply(ok, error, title, path));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Note", $"打开速记失败：{ex.Message}");
            return LinkMessage.Response(request, new NoteOpenReply(false, ex.Message, null, null));
        }
    }

    private static LinkMessage HandleEdit(LinkMessage request)
    {
        NoteEditRequest? req = request.Read<NoteEditRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");

        try
        {
            string op = (req.Op ?? "").Trim().ToLowerInvariant();
            string target = (req.Target ?? "").Trim();
            VarValue result = op switch
            {
                "move" => NoteActions.Move(target, req.Title ?? "", req.Category ?? ""),
                "replace" => NoteActions.Replace(target, req.Body ?? ""),
                "delete" => NoteActions.Delete(target),
                _ => throw new ActionException("不认识的速记操作：" + op),
            };
            string? category = string.IsNullOrEmpty(result.File)
                ? null
                : NoteActions.Resolve(result.File)?.Category;
            AppLog.Info("Note", $"速记 {op}：{result.File}");
            NotifyNoteWindow(result.File);
            return LinkMessage.Response(request, new NoteEditReply(
                true, null, result.Title, result.File, category, result.Time, op == "delete"));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Note", $"速记 {req.Op} 失败：{ex.Message}");
            return LinkMessage.Response(request,
                new NoteEditReply(false, ex.Message, null, null, null, null, false,
                    ActionErrors.KindOf(ex) == ActionErrorKind.notFound));
        }
    }

    /// <summary>
    /// 落盘之后通知已打开的速记窗口（走 <see cref="QuickNote.NotesChanged"/>）：投到 UI 线程，不等。
    /// 窗口没开、界面线程还没准备好时什么也不做——下次打开自然读到磁盘上的版本。
    /// </summary>
    private static void NotifyNoteWindow(string? path)
    {
        if (!Ui.Available) return;
        Ui.Post(() =>
        {
            try { QuickNote.NotesChanged(path); }
            catch (Exception ex) { CrashLog.Write("速记窗口通知失败", ex); }
        });
    }
}
