using System;
using System.Runtime.InteropServices;

namespace LTools.Core;

/// <summary>
/// 运行结束 / 启动爆发之后的工作集回收（GC×2 + <c>EmptyWorkingSet</c>）。
/// </summary>
/// <remarks>
/// 单独放在 <c>Core</c> 里，**不要引用 Roslyn / ScriptCompiler**：以前非脚本路径也调
/// <c>ScriptCompiler.TrimAfterWork</c>，一次回收就把整条脚本编译层带进常驻进程。
/// </remarks>
internal static class MemoryTrim
{
    /// <summary>做一次有界 GC 并把工作集页交还系统；不会加载任何重库。</summary>
    public static void AfterWork()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        try { EmptyWorkingSet(new IntPtr(-1)); }
        catch (DllNotFoundException) { /* 没有 psapi 的受限环境不影响功能 */ }
        catch (EntryPointNotFoundException) { /* 同上 */ }
    }

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);
}
