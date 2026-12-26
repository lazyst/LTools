using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LTools.Core;

/// <summary>
/// 进程级 DPI 感知的最早设置点：<c>PerMonitorV2</c>。
/// </summary>
/// <remarks>
/// <para>
/// 入口程序集（<c>LTools.exe</c>、<c>UiHost.exe</c>）自己用模块初始化器调用
/// <see cref="EnsurePerMonitorV2"/>：模块初始化器在 Main 之前、WPF 加载之前运行，
/// 抢在 WPF 默认的 System DPI Aware 之前把进程设成 PerMonitorV2。
/// </para>
/// <para>
/// **只靠被引用程序集（LTools.dll）的模块初始化器不够**：<c>UiHost.exe</c> 的入口程序集是
/// <c>UiHost.dll</c>，加载 LTools.dll 时 WPF 往往已经把进程设成 System DPI Aware，
/// 再调 <c>SetProcessDpiAwarenessContext</c> 只会返回失败。所以 UiHost 工程里另有
/// <c>DpiBootstrap</c>（入口程序集级模块初始化器）。
/// </para>
/// <para>
/// Release 构建由各进程的 <c>app.manifest</c> 在进程创建时声明 PerMonitorV2，这里再调是幂等 no-op；
/// Debug 构建用 <c>-p:NoWin32Manifest=true</c> 剥掉清单时靠这里补设。
/// </para>
/// </remarks>
public static class DpiInitializer
{
    /// <summary>把当前进程设为 <c>PerMonitorV2</c>；进程已设置时无副作用（返回 false）。</summary>
    public static bool EnsurePerMonitorV2()
    {
        try
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (DPI_AWARENESS_CONTEXT)-4
            return SetProcessDpiAwarenessContext(new IntPtr(-4));
        }
        catch
        {
            // pre-1703 系统无此导出，静默：保持系统已有设置。
            return false;
        }
    }

    /// <summary>当前进程的 DPI 感知：0 = Unaware，1 = System，2 = PerMonitor；查询失败返回 -1。</summary>
    public static int ProcessAwareness()
    {
        try
        {
            return GetProcessDpiAwareness(GetCurrentProcess(), out int awareness) == 0 ? awareness : -1;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>LTools.exe（入口程序集就是本程序集）在 Main 前补设。</summary>
    [ModuleInitializer]
    internal static void SetPerMonitorV2() => EnsurePerMonitorV2();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("shcore.dll")]
    private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
