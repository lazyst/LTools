using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Patterns;
using FlaUI.UIA3;
using LTools.Core;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 读取前台应用里当前选中的文本。
/// </summary>
/// <remarks>
/// <para>
/// 优先走 UI Automation 的 TextPattern：只通过系统辅助功能接口询问控件「你选了什么」，
/// <b>不注入按键、不动剪贴板</b>，浏览器 / Office / Electron / WinUI / 标准 Win32 编辑框都支持。
/// </para>
/// <para>
/// 读不到时按顺序退：先给焦点窗口发 <c>WM_COPY</c>（标准「复制」消息，不模拟按键），短等；
/// 再退回 v2.3.x 的老路径——模拟一次 <c>Ctrl+C</c>。面板收起后 UIA 的焦点元素可能还挂在面板上，
/// Chromium 又不认 <c>WM_COPY</c>，只有模拟复制对这两类都有效。剪贴板用
/// <see cref="NativeClipboard.Capture"/> / <see cref="NativeClipboard.Restore"/> 快照与还原
/// （直接走 Win32，不依赖 UI 线程消息泵），读完一定还原用户原来的剪贴板内容。
/// </para>
/// </remarks>
internal static class SelectionCapture
{
    /// <summary>WM_COPY 只短等这么久：它认就立刻写剪贴板，不认（Chromium）再等也没用。</summary>
    private const int WmCopyBudgetMs = 200;
    /// <summary>读取选中文本；失败 / 无选中返回空串。</summary>
    /// <remarks>
    /// 顺序：UIA（不注入）→ <c>WM_COPY</c>（标准消息，不注入，短等）→ 模拟 <c>Ctrl+C</c>。
    /// 最后一步是 v2.3.x 的老路径：面板关闭后 UIA 的「焦点元素」可能还挂在面板上、
    /// Chromium 的 TextPattern 也时有时无，模拟复制对这两类都有效。
    /// </remarks>
    public static string Capture(int timeoutMs)
    {
        timeoutMs = Math.Clamp(timeoutMs, 100, 5000);

        string text = ReadWithUia();
        if (text.Length > 0) return text;

        // 标准「复制」消息：老式 Win32 编辑框认它，不必注入按键；Chromium 不认，别在这上面等满超时。
        text = ReadWithWmCopy(Math.Min(timeoutMs, WmCopyBudgetMs));
        return text.Length > 0 ? text : ReadWithCopyKey(timeoutMs);
    }

    // —— 首选：UI Automation（无按键、无剪贴板） ——

    /// <summary>复用 UIA 客户端（每次新建要重新初始化 COM，循环里反复读选区会明显变慢）。</summary>
    private static readonly Lazy<UIA3Automation> Automation = new(() => new UIA3Automation
    {
        // 目标应用无响应时不要让读取无限期挂住
        ConnectionTimeout = TimeSpan.FromMilliseconds(500),
        TransactionTimeout = TimeSpan.FromMilliseconds(800),
    });

    private static string ReadWithUia()
    {
        try
        {
            AutomationElement? element = Automation.Value.FocusedElement();

            // 同一棵祖先链的 pid 都一样，进程查一次即可（查路径比读 UIA 属性贵）。
            uint checkedPid = 0;
            bool checkedOwn = false;

            // 焦点元素本身不一定暴露 TextPattern（例如内层文本节点），向上找若干层
            for (int depth = 0; element != null && depth < 8; depth++)
            {
                uint pid = (uint)element.Properties.ProcessId.ValueOrDefault;
                if (pid != checkedPid)
                {
                    checkedPid = pid;
                    checkedOwn = IsOwnProcess(pid);
                }
                if (checkedOwn)
                    return "";   // 焦点在本产品的窗口里（LTools / UiHost / ScriptHost / BrowserHost）：不读自己的控件

                if (element.Patterns.Text.PatternOrDefault is { } pattern)
                {
                    string text = SelectionText(pattern);
                    if (text.Length > 0) return text;
                }
                element = SafeParent(element);
            }
        }
        catch
        {
            // UIA 不可用 / 目标无响应：交给 WM_COPY
        }
        return "";
    }

    private static string SelectionText(ITextPattern pattern)
    {
        var sb = new StringBuilder();
        foreach (var range in pattern.GetSelection())
        {
            string part = range.GetText(-1);
            if (part.Length > 0) sb.Append(part);
        }
        return sb.ToString();
    }

    private static AutomationElement? SafeParent(AutomationElement element)
    {
        try { return element.Parent; }
        catch { return null; }
    }

    // —— 兜底：WM_COPY / 模拟 Ctrl+C（都在读完把剪贴板原样还原） ——

    private static string ReadWithWmCopy(int timeoutMs)
    {
        var info = new Win32.Guithreadinfo { cbSize = Marshal.SizeOf<Win32.Guithreadinfo>() };
        if (!Win32.GetGUIThreadInfo(0, ref info) || info.hwndFocus == IntPtr.Zero) return "";
        if (IsOurWindow(info.hwndFocus)) return "";

        return WithClipboardBackup(() =>
        {
            NativeClipboard.Clear();
            Win32.SendMessageTimeout(info.hwndFocus, Win32.WmCopy, IntPtr.Zero, IntPtr.Zero,
                Win32.SmtoAbortIfHung, 300, out _);
            return PollClipboard(timeoutMs, settleMs: 60);
        });
    }

    /// <summary>
    /// 老路径：对前台窗口模拟一次 <c>Ctrl+C</c>，读剪贴板后还原。
    /// 前台是本产品自己的窗口时不注入（面板钉住 / 在脚本窗口点运行时返回空，别把自己的选区当目标）。
    /// </summary>
    private static string ReadWithCopyKey(int timeoutMs)
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        if (!ShouldSimulateCopy(foreground, IsOurWindow)) return "";

        return WithClipboardBackup(() =>
        {
            NativeClipboard.Clear();
            Thread.Sleep(30);   // 让清空生效，避免读到旧内容

            // 模拟按键属于注入：和别的键鼠 / 剪贴板操作互斥，停止热键也能把等待打断。
            using (InputGate.Enter(InputKind.Clipboard))
                InputHelper.Combo((ushort)Win32.VkControl, (ushort)'C');

            string text = PollClipboard(timeoutMs, settleMs: 80);

            // 读取期间前台被切走（用户点了别的窗口 / 系统弹窗）：这段文本未必是原来那个选区。
            // 宁可返回空，也不把别处的内容当选中文本交出去（Quicker 同样按「窗口切换」放弃）。
            if (Win32.GetForegroundWindow() != foreground) return "";
            return text;
        });
    }

    /// <summary>能否对前台窗口模拟复制：没有前台 / 前台是本产品自己的窗口时都不注入。</summary>
    internal static bool ShouldSimulateCopy(IntPtr foreground, Func<IntPtr, bool> isOwnWindow)
    {
        if (foreground == IntPtr.Zero) return false;
        try { return !isOwnWindow(foreground); }
        catch { return false; }
    }

    /// <summary>轮询剪贴板等目标把文本写进来；超时返回最后一次读到的内容（可能为空）。</summary>
    private static string PollClipboard(int timeoutMs, int settleMs)
    {
        int waited = 0;
        string text = "";
        while (waited < timeoutMs)
        {
            if (NativeClipboard.TryGetText(out text) && text.Length > 0) break;
            Thread.Sleep(20);
            waited += 20;
        }

        // 目标应用可能稍晚写剪贴板；给一点固定余量再还原，避免把还没读完的内容抢走。
        Thread.Sleep(settleMs);
        return text;
    }

    /// <summary>备份整份剪贴板 → 跑一次读操作 → 无论如何还原用户原来的内容。</summary>
    /// <remarks>
    /// 用 <see cref="NativeClipboard.Capture"/> / <see cref="NativeClipboard.Restore"/>：直接走 Win32，
    /// 不依赖 UI 线程的消息泵，文本 / HTML / RTF / 图片 / 文件列表都能原样放回（与粘贴前的备份是同一套）。
    /// 快照拿不到（剪贴板被占用）时<b>不清空</b>，直接放弃这次读取——宁可返回空串，也别把用户的东西弄丢。
    /// </remarks>
    internal static string WithClipboardBackup(Func<string> read)
    {
        var backup = NativeClipboard.Capture();
        if (backup == null) return "";

        try
        {
            return read();
        }
        finally
        {
            NativeClipboard.Restore(backup);
        }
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
            if (!OwnExeNames.Contains(Path.GetFileName(path))) return false;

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
