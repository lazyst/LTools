using System.Windows.Threading;

namespace LTools.Features.Script;

internal readonly record struct ScriptThreadResult<T>(
    T? Value, Exception? Error, bool TimedOut, bool Cancelled, bool Abandoned = false);

/// <summary>
/// 在独立线程上跑脚本：STA 带 WPF Dispatcher，MTA 不带消息泵。
/// </summary>
/// <remarks>
/// <para>
/// 不能借主 UI 线程：动作在后台线程执行，WPF 窗口需要自己的消息泵；占住主线程会连带卡住
/// 托盘、面板和运行指示器。每条脚本一条临时线程，脚本返回后线程和窗口一起结束。
/// </para>
/// <para>
/// STA 线程上装了 <see cref="DispatcherSynchronizationContext"/>，脚本里的 <c>await</c> 会回到
/// 同一条 STA 线程，不会掉到线程池变成 MTA。
/// </para>
/// </remarks>
internal static class ScriptThread
{
    public static ScriptThreadResult<T> Run<T>(
        Func<Task<T>> work, int timeoutMs, CancellationToken token)
    {
        T? result = default;
        Exception? error = null;
        bool completed = false;

        // 不用 using：超时返回时脚本线程可能还活着（长 CPU 循环 / 卡在弹出窗口），
        // 它稍后仍会 Set / Dispose 这些事件；提前释放会让它在 Dispatcher 回调里抛
        // ObjectDisposedException，被当成未处理异常结束整个进程。
        var ready = new ManualResetEventSlim(false);
        var finished = new ManualResetEventSlim(false);
        Dispatcher? dispatcher = null;

        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(dispatcher));

            ready.Set();
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    result = await work();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    CloseWindows();
                    completed = true;
                    finished.Set();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }));

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "LTools script STA",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();

        try
        {
            try
            {
                bool done = finished.Wait(
                    timeoutMs > 0 ? timeoutMs : Timeout.Infinite, token);
                if (!done)
                {
                    Shutdown(dispatcher);
                    thread.Join(500);
                    return token.IsCancellationRequested
                        ? new ScriptThreadResult<T>(default, null, false, true)
                        : new ScriptThreadResult<T>(default, null, true, false);
                }
            }
            catch (OperationCanceledException)
            {
                Shutdown(dispatcher);
                thread.Join(500);
                return new ScriptThreadResult<T>(default, null, false, true);
            }

            thread.Join(2000);
            return completed
                ? new ScriptThreadResult<T>(result, error, false, false, Abandoned: thread.IsAlive)
                : new ScriptThreadResult<T>(default, error, true, false, Abandoned: thread.IsAlive);
        }
        finally
        {
            // 线程已经结束时才释放；还活着就交给 GC（它会在线程退出后自然回收）。
            if (!thread.IsAlive)
            {
                ready.Dispose();
                finished.Dispose();
            }
        }
    }

    private static void Shutdown(Dispatcher? dispatcher)
    {
        try
        {
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Background);
        }
        catch
        {
            // 线程已经退出 / Dispatcher 已关闭。
        }
    }

    /// <summary>关闭本线程上由 <see cref="System.Windows.Application"/> 管理的遗留窗口；无 Application 的窗口随线程退出销毁。</summary>
    private static void CloseWindows()
    {
        try
        {
            System.Windows.Application? app = System.Windows.Application.Current;
            if (app == null) return;
            foreach (System.Windows.Window window in app.Windows.Cast<System.Windows.Window>().ToArray())
            {
                try { window.Close(); }
                catch
                {
                    // 窗口已在关闭 / 句柄已释放。
                }
            }
        }
        catch
        {
            // 清理是尽力而为，不影响脚本结果。
        }
    }

    /// <summary>
    /// 在独立 MTA 线程上跑脚本：没有消息泵，<c>await</c> 续体会落在线程池（仍是 MTA）。
    /// </summary>
    public static ScriptThreadResult<T> RunMta<T>(
        Func<Task<T>> work, int timeoutMs, CancellationToken token)
    {
        T? result = default;
        Exception? error = null;
        bool completed = false;
        var finished = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                result = work().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                completed = true;
                finished.Set();
            }
        })
        {
            IsBackground = true,
            Name = "LTools script MTA",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();

        try
        {
            try
            {
                bool done = finished.Wait(
                    timeoutMs > 0 ? timeoutMs : Timeout.Infinite, token);
                if (!done)
                {
                    thread.Join(500);
                    return token.IsCancellationRequested
                        ? new ScriptThreadResult<T>(default, null, false, true)
                        : new ScriptThreadResult<T>(default, null, true, false);
                }
            }
            catch (OperationCanceledException)
            {
                thread.Join(500);
                return new ScriptThreadResult<T>(default, null, false, true);
            }

            thread.Join(2000);
            return completed
                ? new ScriptThreadResult<T>(result, error, false, false, Abandoned: thread.IsAlive)
                : new ScriptThreadResult<T>(default, error, true, false, Abandoned: thread.IsAlive);
        }
        finally
        {
            // 超时返回时线程可能还在跑，事件交给它自己 Set 完再回收。
            if (!thread.IsAlive) finished.Dispose();
        }
    }
}
