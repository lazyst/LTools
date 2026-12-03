using System.Windows.Threading;

namespace LTools.Features.Script;

internal readonly record struct ScriptThreadResult<T>(
    T? Value, Exception? Error, bool TimedOut, bool Cancelled);

/// <summary>
/// 在独立 STA 线程上跑脚本，并给它一个真正的 WPF Dispatcher。
/// </summary>
/// <remarks>
/// <para>
/// 不能借主 UI 线程：动作在后台线程执行，WPF 窗口需要自己的消息泵；占住主线程会连带卡住
/// 托盘、面板和运行指示器。每条 UI 脚本一条临时 STA 线程，脚本返回后线程和窗口一起结束。
/// </para>
/// <para>
/// 线程上装了 <see cref="DispatcherSynchronizationContext"/>，脚本里的 <c>await</c> 会回到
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

        using var ready = new ManualResetEventSlim(false);
        using var finished = new ManualResetEventSlim(false);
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
            ? new ScriptThreadResult<T>(result, error, false, false)
            : new ScriptThreadResult<T>(default, error, true, false);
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
}
