using System;
using System.Collections.Generic;
using System.Threading;
using LTools.Core;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 读取前台应用里当前选中的文本。
/// </summary>
/// <remarks>
/// <para>
/// 只有一条路径：占住注入闸 → 备份整份剪贴板 → 清空 → 模拟一次 <c>Ctrl+C</c> → 固定停 50ms →
/// 每 20ms 轮询（默认 300ms，可按 <c>timeoutMs</c> 放大到 5000ms）→ 把备份写回。
/// 与 CapsLock+Q 的取词是同一套时序。
/// </para>
/// <para>
/// 不再用 UI Automation 的 <c>TextPattern</c>：面板收起后「焦点元素」可能还挂在面板上，
/// Chromium / Electron 的文本模式时有时无，读不到就得再退一次，路径越长越不稳。
/// 也不再发 <c>WM_COPY</c>：Chromium / Electron / UWP / WinUI / 终端一律不认这条消息，
/// 只会白等一段超时，而同一个选区用模拟复制一次就能拿到。
/// </para>
/// </remarks>
internal static class SelectionCapture
{
    /// <summary>注入复制后固定停这么久再读：目标要先建立选区再写剪贴板，零间隔会复制到空内容。</summary>
    private const int CopySettleMs = 50;

    /// <summary>
    /// 复制键按下 / 抬起之间的间隔。Chromium 在成批注入时认不出这一批里的 Ctrl 修饰
    /// （实测复制到空内容），按键分开发、间隔 10ms 就好。
    /// </summary>
    private const int InjectGapMs = 10;

    /// <summary>一次注入固定花掉的时间：三处间隔。</summary>
    private const int InjectCostMs = InjectGapMs * 3;

    /// <summary>轮询剪贴板的间隔。</summary>
    private const int PollStepMs = 20;

    /// <summary>默认的轮询预算：CapsLock+Q 与单元默认值用这 300ms。</summary>
    private const int DefaultPollMs = 300;

    /// <summary>轮询预算与 <c>timeoutMs</c> 的上限：再大的入参也不为一段选区等更久。</summary>
    private const int MaxPollMs = 5000;

    /// <summary>默认预算：注入 + 固定停顿 + 满额轮询，与 CapsLock+Q 的 50ms / 300ms 一致。</summary>
    public const int DefaultTimeoutMs = InjectCostMs + CopySettleMs + DefaultPollMs;

    /// <summary>读取前台应用里选中的文本；动作单元、脚本 API 与 CapsLock+Q 都只调这里。</summary>
    /// <param name="timeoutMs">整段读取的预算；注入、固定停顿与轮询都从这里扣，夹到 0–5000。</param>
    public static SelectionReadResult Capture(int timeoutMs)
    {
        timeoutMs = Math.Clamp(timeoutMs, 0, MaxPollMs);

        // 注入前排除本产品自己的窗口：面板钉住 / 在脚本窗口点运行时前台是我们自己的控件，那份选区不是目标。
        // 判完就不再比对前台：弹窗、切窗、输入法候选窗都会换前台，把已经取到的文本丢掉没有意义。
        if (!ShouldSimulateCopy(Win32.GetForegroundWindow(), IsOurWindow))
            return new SelectionReadResult("", SelectionReadState.OwnWindow);

        bool cleared = false;
        ClipboardReadResult read;

        // 备份、清空、注入、读取、还原整段在闸内：清空若放在闸外，等闸的时间会把用户的剪贴板挂在空状态；
        // 还原若留在闸外，又会盖掉别的注入刚复制进去的内容。
        using (InputGate.Enter(InputKind.Clipboard))
        {
            read = WithClipboardBackup(() =>
            {
                // 清空失败说明剪贴板被别的程序占着：这时轮询读到的是用户原来的内容，不能当选区交出去。
                if (!NativeClipboard.Clear()) return "";
                cleared = true;

                InjectCopy();
                Thread.Sleep(CopySettleMs);
                return PollClipboard(PollBudget(timeoutMs));
            });
        }

        if (!cleared)
            return new SelectionReadResult("", SelectionReadState.ClipboardBusy);

        if (read.State == ClipboardBackupState.RestoreFailed)
            AppLog.Warn("SelectionCapture", "读取选中文本后没能把剪贴板还原，用户原来的内容已丢失");

        return new SelectionReadResult(read.Text, SelectionReadState.Captured);
    }

    /// <summary>能否对前台窗口模拟复制：没有前台 / 前台是本产品自己的窗口时都不注入。</summary>
    internal static bool ShouldSimulateCopy(IntPtr foreground, Func<IntPtr, bool> isOwnWindow)
    {
        if (foreground == IntPtr.Zero) return false;
        try { return !isOwnWindow(foreground); }
        catch { return false; }
    }

    /// <summary>
    /// 轮询预算：<paramref name="timeoutMs"/> 扣掉注入与停顿，最多 <see cref="MaxPollMs"/>。
    /// 入参原本就是整段预算，所以它放大时轮询真的跟着放大；写 1000 就等 920ms。
    /// </summary>
    internal static int PollBudget(int timeoutMs) =>
        Math.Clamp(timeoutMs - InjectCostMs - CopySettleMs, 0, MaxPollMs);

    /// <summary>模拟一次复制：Ctrl 按下、C 按下 / 抬起、Ctrl 抬起，按键之间留间隔。</summary>
    private static void InjectCopy()
    {
        InputHelper.Down((ushort)Win32.VkControl);
        Thread.Sleep(InjectGapMs);
        InputHelper.Down((ushort)'C');
        Thread.Sleep(InjectGapMs);
        InputHelper.Up((ushort)'C');
        Thread.Sleep(InjectGapMs);
        InputHelper.Up((ushort)Win32.VkControl);
    }

    /// <summary>轮询剪贴板等目标把选区写进来；预算用完返回空串。</summary>
    /// <remarks>
    /// 先读再睡：预算为 0（调用方只要一次机会）时也读一次，不会一次都不看就返回。
    /// </remarks>
    private static string PollClipboard(int budgetMs)
    {
        int waited = 0;
        while (true)
        {
            if (NativeClipboard.TryGetText(out string text) && text.Length > 0) return text;
            if (waited >= budgetMs) return "";

            int step = Math.Min(PollStepMs, budgetMs - waited);
            Thread.Sleep(step);
            waited += step;
        }
    }

    /// <summary>备份作用域这一轮实际走到哪一步。</summary>
    internal enum ClipboardBackupState
    {
        /// <summary>备份 → 读 → 还原都做完了。</summary>
        Restored,
        /// <summary>剪贴板被占用（内容读不出来），快照拿不到：读回调没执行，剪贴板也没动。</summary>
        Busy,
        /// <summary>读过、也尝试还原了，但备份没能写回去。</summary>
        RestoreFailed,
    }

    /// <summary>备份作用域的产出：读到的文本 + 这一轮走完到哪。</summary>
    internal readonly record struct ClipboardReadResult(string Text, ClipboardBackupState State);

    /// <summary>一轮取词的产出：Text 是选区文本，State 说明这一轮有没有真的跑。</summary>
    internal readonly record struct SelectionReadResult(string Text, SelectionReadState State);

    /// <summary>取词这一轮的结果状态。</summary>
    internal enum SelectionReadState
    {
        /// <summary>跑完一轮：<see cref="SelectionReadResult.Text"/> 是读回的选区文本，空串表示没有选中。</summary>
        Captured,
        /// <summary>剪贴板被占用（快照拿不到 / 清空失败）：没有注入，剪贴板原样未动。</summary>
        ClipboardBusy,
        /// <summary>前台是本产品自己的窗口：没有注入，剪贴板原样未动。</summary>
        OwnWindow,
    }

    /// <summary>备份整份剪贴板 → 跑一次读操作 → 无论如何还原用户原来的内容。</summary>
    /// <remarks>
    /// <para>
    /// 用 <see cref="NativeClipboard.Capture"/> / <see cref="NativeClipboard.Restore"/>：直接走 Win32，
    /// 不依赖 UI 线程的消息泵，文本 / HTML / RTF / 图片 / 文件列表都能原样放回（与粘贴前的备份是同一套）。
    /// 快照拿不到（剪贴板被占用）时<b>不清空</b>，直接放弃这次读取——宁可返回空串，也别把用户的东西弄丢。
    /// </para>
    /// <para>
    /// 「被占用」与「还原失败」不再都塌成空串：<see cref="ClipboardReadResult.State"/> 说出这一轮到底做没做、
    /// 有没有放回去；生产的读路径只取 <see cref="ClipboardReadResult.Text"/>（读不到就是空）。
    /// <paramref name="capture"/> / <paramref name="restore"/> 只给自测替换 Win32 那一层，生产不传。
    /// </para>
    /// </remarks>
    internal static ClipboardReadResult WithClipboardBackup(Func<string> read,
        Func<NativeClipboard.ClipboardSnapshot?>? capture = null,
        Func<NativeClipboard.ClipboardSnapshot, bool>? restore = null)
    {
        capture ??= NativeClipboard.Capture;
        restore ??= NativeClipboard.Restore;

        var backup = capture();
        if (backup == null) return new ClipboardReadResult("", ClipboardBackupState.Busy);

        string text = "";
        bool restored = false;
        try
        {
            text = read();
        }
        finally
        {
            // 读回调抛异常也照样还原：异常继续往上抛，这一轮的结果不返回。
            restored = restore(backup);
        }

        return new ClipboardReadResult(text,
            restored ? ClipboardBackupState.Restored : ClipboardBackupState.RestoreFailed);
    }

    private static bool IsOurWindow(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return IsOwnProcess(pid);
    }

    // —— 「是不是本产品的进程」 ——

    /// <summary>本产品自己的可执行文件名（窗口分别在这几个进程里）。</summary>
    private static readonly HashSet<string> OwnExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "LTools.exe", "UiHost.exe", "LTools.ScriptHost.exe", "LTools.BrowserHost.exe",
    };

    /// <summary>可执行文件名是不是本产品自己的（LTools.exe / UiHost.exe / LTools.ScriptHost.exe / LTools.BrowserHost.exe）。</summary>
    internal static bool IsOwnExeName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && OwnExeNames.Contains(fileName.Trim());

    /// <summary>
    /// 这个 pid 是不是本产品自己的进程：同安装目录下的 <see cref="OwnExeNames"/> 之一，或就是当前进程。
    /// </summary>
    /// <remarks>
    /// 窗口都在 UiHost / ScriptHost / BrowserHost 里，只比 <see cref="Environment.ProcessId"/>
    /// 认不出「这是我自己的窗口」；安装目录里别的工具进程也不算我们。
    /// </remarks>
    internal static bool IsOwnProcess(uint pid) => IsOwnProcess(pid, ProcessPathOf);

    /// <summary>可注入路径查询的版本（selftest 直接断言）：查不到 / 抛异常一律当「不是我们的」。</summary>
    internal static bool IsOwnProcess(uint pid, Func<uint, string?> exePathOf)
    {
        if (pid == 0) return false;
        if (pid == (uint)Environment.ProcessId) return true;   // 快路径：先不看路径

        string? path;
        try { path = exePathOf(pid); }
        catch { return false; }
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            if (!IsOwnExeName(Path.GetFileName(path))) return false;

            string self = Environment.ProcessPath ?? "";
            if (self.Length == 0) return false;

            return string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(self),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读进程的可执行文件路径；没有权限 / 进程已退出时返回 null。</summary>
    private static string? ProcessPathOf(uint pid) =>
        Win32.TryGetProcessPath(pid, out string path) ? path : null;
}
