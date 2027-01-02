using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using LTools.Core;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 一次 <c>app#launch</c> 的规范目标：普通 exe（完整路径 / 裸文件名）或 <c>shell:</c> 目标。
/// </summary>
internal readonly record struct LaunchTargetInfo(string? ExePath, string? ExeName, bool ShellTarget)
{
    public static LaunchTargetInfo FromTarget(string target)
    {
        target = (target ?? "").Trim();
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return new LaunchTargetInfo(null, null, ShellTarget: true);

        string? path = null;
        string name = "";
        try
        {
            name = Path.GetFileName(target) ?? "";
            if (Path.IsPathFullyQualified(target)) path = Path.GetFullPath(target);
        }
        catch
        {
            name = target;
        }

        return new LaunchTargetInfo(path, name, ShellTarget: false);
    }
}

/// <summary>枚举到的一个顶层窗口快照（前台判定的纯输入，自测直接断言）。</summary>
internal readonly record struct LaunchWindowCandidate(
    long Handle,
    uint Pid,
    string ExePath,
    string ExeName,
    string ClassName,
    bool Visible,
    bool Cloaked,
    bool Owned,
    bool OwnProcess);

/// <summary>挑「刚启动的窗口」需要的事实。</summary>
internal readonly record struct LaunchWindowFacts(
    uint LaunchedPid,
    LaunchTargetInfo Target,
    IReadOnlySet<long> ExistingHandles,
    bool AllowAnyNew,
    bool AllowExisting);

/// <summary>某一刻的前台窗口事实（启动前 / 轮询中共用）。</summary>
internal readonly record struct LaunchForegroundFrame(
    long Handle,
    bool IsShell,
    bool IsOwn,
    bool IsTarget);

/// <summary>
/// 等待启动窗口期间「用户有没有切走」的纯判定。
/// </summary>
/// <remarks>
/// 允许激活的当前前台：与启动前是同一个窗口 / 没有前台窗口 / 本次目标的窗口 /
/// 本产品自己的窗口（面板 / 设置 / 提示等）/ 从 shell 桌面或空前台过渡到另一个 shell 窗口。
/// 其余（切到别的程序、点任务栏 / 开始菜单、点开别的窗口）一律停止等待，绝不把前台抢回来。
/// </remarks>
internal static class LaunchForegroundGuard
{
    public static bool AllowsActivation(LaunchForegroundFrame initial, LaunchForegroundFrame current)
    {
        if (current.Handle == initial.Handle) return true;
        if (current.Handle == 0) return true;
        if (current.IsTarget || current.IsOwn) return true;
        if (current.IsShell && (initial.Handle == 0 || initial.IsShell)) return true;
        return false;
    }
}

/// <summary>
/// 从 z 序窗口里挑这次启动该提到前台的窗口（纯函数）。
/// </summary>
/// <remarks>
/// 优先级：启动进程自己的新窗口 → 目标 exe 的新窗口（stub / 自重启也命中）→
/// 任意新窗口（只给 <c>shell:</c> 用，UWP 外壳窗口不在目标 exe 名下）→
/// 目标 exe 的已有窗口（单实例应用把参数转交给已开实例的兜底）。
/// 跳过本进程 / 隐藏 / DWM 隐身 / 有 Owner 的附属窗 / 桌面任务栏这类 shell 窗口。
/// </remarks>
internal static class LaunchWindowPicker
{
    public static long Pick(IEnumerable<LaunchWindowCandidate> candidates, LaunchWindowFacts facts)
    {
        long targetNew = 0;
        long anyNew = 0;
        long existing = 0;

        foreach (LaunchWindowCandidate candidate in candidates)
        {
            if (!candidate.Visible || candidate.Cloaked || candidate.Owned || candidate.OwnProcess) continue;
            if (string.IsNullOrWhiteSpace(candidate.ClassName) || ForegroundApp.IsShellClassName(candidate.ClassName)) continue;

            bool isNew = !facts.ExistingHandles.Contains(candidate.Handle);
            if (isNew)
            {
                if (facts.LaunchedPid != 0 && candidate.Pid == facts.LaunchedPid)
                    return candidate.Handle;

                if (targetNew == 0 && TargetMatches(candidate.ExePath, candidate.ExeName, facts.Target))
                    targetNew = candidate.Handle;

                if (anyNew == 0 && facts.AllowAnyNew)
                    anyNew = candidate.Handle;
            }
            else if (existing == 0 && facts.AllowExisting && TargetMatches(candidate.ExePath, candidate.ExeName, facts.Target))
            {
                existing = candidate.Handle;
            }
        }

        if (targetNew != 0) return targetNew;
        if (anyNew != 0) return anyNew;
        return existing;
    }

    public static bool TargetMatches(string? exePath, string? exeName, LaunchTargetInfo target)
    {
        if (!string.IsNullOrWhiteSpace(target.ExePath) && !string.IsNullOrWhiteSpace(exePath))
            return string.Equals(exePath, target.ExePath, StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(target.ExeName) && !string.IsNullOrWhiteSpace(exeName))
            return string.Equals(WindowFinder.NormalizeExe(exeName),
                WindowFinder.NormalizeExe(target.ExeName), StringComparison.OrdinalIgnoreCase);

        return false;
    }
}

/// <summary>
/// 启动应用后把它新出现的窗口提到前台。
/// </summary>
/// <remarks>
/// <para>
/// 背景：面板（UiHost）显示时不拿前台，点磁贴又把动作转给提权进程 LTools 执行；
/// LTools 从后台 <c>CreateProcess</c> 起应用时没有前台权限，新应用的首窗会被 Windows 前台锁压在后面。
/// 这里在启动前快照现有顶层窗口与当前前台，启动后用后台轮询找到新窗口，再走既有的
/// <see cref="WindowAction.TryActivateWindow"/>（<c>SetForegroundWindow</c> + <c>AttachThreadInput</c> 兜底）。
/// 只在后台线程等待，不阻塞 <c>app#launch</c> 返回 PID，也不改任何参数 / 输出语义。
/// </para>
/// <para>
/// 所有等待共用一条后台线程（批量启动不会一启动一个线程），每轮只枚举一次窗口；
/// 轮询间隔随等待时间放慢（40 → 80 → 120 → 200ms）。启动前记录的前台一旦被用户切到别的无关窗口，
/// 立刻停止等待不激活。单实例转交只在启动进程确实退出并过 500ms 宽限后，才允许落到已有目标窗口；
/// 进程存活到 6 秒超时也不会碰已有窗口。整个线程体兜异常并记日志，后台任务失败不影响启动结果。
/// </para>
/// <para>
/// 已知边界：<c>shell:</c> 目标的新窗口靠「启动前没有、启动后出现的任意顶层窗口」兜底，
/// 若等待期间恰好有无关的新窗口（更新提示 / 通知）先出现且用户没有切走，可能被当成目标激活；
/// 已有 UWP 旧窗口、启动器 stub 换成异名/异目录 exe、窗口归 conhost / 终端宿主的命令行程序
/// 都没有可靠句柄可对应，不保证置前。
/// </para>
/// </remarks>
internal static class LaunchForeground
{
    /// <summary>等待新窗口的上限（毫秒）。只在后台线程里等，不拖慢动作步骤。</summary>
    internal const int WaitMs = 6000;

    /// <summary>启动进程已退出（单实例转交）后，再等新窗口出现的宽限（毫秒）。</summary>
    internal const int ExistingGraceMs = 500;

    private static readonly object Gate = new();
    private static readonly List<Watch> Pending = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static Thread? _worker;

    /// <summary>在启动前调用：记下目标、此刻已有的顶层窗口与当前前台。</summary>
    public static Watch Begin(string target)
    {
        var info = LaunchTargetInfo.FromTarget(target);
        var existing = new HashSet<long>();
        long initialHandle = 0;
        bool initialShell = false;

        try
        {
            IntPtr fg = Win32.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                initialHandle = fg.ToInt64();
                initialShell = ForegroundApp.IsShellClassName(WindowFinder.GetClass(fg));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"记录启动前前台窗口失败：{ex.Message}");
        }

        try
        {
            Win32.EnumWindows((hwnd, _) =>
            {
                if (Win32.IsWindowVisible(hwnd)) existing.Add(hwnd.ToInt64());
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"记录启动前窗口快照失败：{ex.Message}");
        }

        return new Watch(info, existing,
            new LaunchForegroundFrame(initialHandle, initialShell, IsOwn: false, IsTarget: false));
    }

    internal sealed class Watch
    {
        internal LaunchTargetInfo Target { get; }
        internal HashSet<long> Existing { get; }
        internal LaunchForegroundFrame Initial { get; }
        internal uint LaunchedPid { get; set; }
        internal long StartedAt { get; set; }
        internal long Deadline { get; set; }
        internal long NextPollAt { get; set; }
        internal long NextExitCheck { get; set; }
        internal long ExitedAt { get; set; }
        internal bool ProcessGone { get; set; }
        internal bool Done { get; set; }

        internal Watch(LaunchTargetInfo target, HashSet<long> existing, LaunchForegroundFrame initial)
        {
            Target = target;
            Existing = existing;
            Initial = initial;
        }

        /// <summary>Process.Start 之后调用：登记后台等待并尽快返回。</summary>
        public void Launched(uint launchedPid)
        {
            try
            {
                // shell: 目标走 explorer，不把 explorer 自己的进程当目标应用。
                if (Target.ShellTarget) launchedPid = 0;
                long now = Environment.TickCount64;
                LaunchedPid = launchedPid;
                StartedAt = now;
                Deadline = now + WaitMs;
                NextPollAt = now;
                NextExitCheck = now + 150;
                ProcessGone = launchedPid == 0;
                // 非 shell 目标拿不到 PID（Process.Start 复用已有进程 / 进程瞬间退出）视为已退出，
                // 走单实例转交的「已退出 + 宽限期」兜底；shell 目标不走已有窗口匹配。
                ExitedAt = launchedPid == 0 && !Target.ShellTarget ? now : 0;
                Done = false;

                lock (Gate)
                {
                    Pending.Add(this);
                    if (_worker == null)
                    {
                        _worker = new Thread(WorkerLoop)
                        {
                            IsBackground = true,
                            Name = "LTools.LaunchForeground",
                        };
                        _worker.Start();
                    }
                }

                Wake.Set();
            }
            catch (Exception ex)
            {
                AppLog.Warn("App", $"启动后置前等待任务提交失败：{ex.Message}");
            }
        }
    }

    private sealed record Observation(ForegroundInfo Foreground, List<LaunchWindowCandidate> Windows);

    private readonly record struct ForegroundInfo(
        long Handle, uint Pid, string ClassName, string ExePath, string ExeName, bool IsShell, bool IsOwn);

    private static void WorkerLoop()
    {
        try
        {
            while (true)
            {
                List<Watch> due = new();
                long now = Environment.TickCount64;
                long waitMs = long.MaxValue;

                lock (Gate)
                {
                    Pending.RemoveAll(w => w.Done);
                    if (Pending.Count == 0)
                    {
                        _worker = null;
                        return;
                    }

                    foreach (Watch watch in Pending)
                    {
                        long remaining = watch.NextPollAt - now;
                        if (remaining <= 0) due.Add(watch);
                        else if (remaining < waitMs) waitMs = remaining;
                    }
                }

                if (due.Count == 0)
                {
                    Wake.WaitOne((int)Math.Clamp(waitMs, 1, 500));
                    continue;
                }

                Observation observation = ObserveWindows();
                foreach (Watch watch in due)
                {
                    try
                    {
                        if (ProcessWatch(watch, observation, now)) watch.Done = true;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("App", $"启动后置前轮询失败：{ex.Message}");
                        watch.Done = true;
                    }

                    if (!watch.Done) watch.NextPollAt = now + PollDelay(now - watch.StartedAt);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"启动后置前后台线程异常退出：{ex.Message}");
        }
        finally
        {
            lock (Gate)
            {
                // 只清自己：正常空队列退出时已在上面的 lock 里把 _worker 置空并 return，
                // 这段间新来的 Launched 可能已经起了新线程并登记了新的等待，不能误清。
                if (ReferenceEquals(_worker, Thread.CurrentThread))
                {
                    _worker = null;
                    Pending.Clear();
                }
            }
        }
    }

    private static int PollDelay(long elapsedMs) =>
        elapsedMs < 500 ? 40 : elapsedMs < 1500 ? 80 : elapsedMs < 3000 ? 120 : 200;

    private static bool ProcessWatch(Watch watch, Observation observation, long now)
    {
        if (!watch.ProcessGone && watch.LaunchedPid != 0 && now >= watch.NextExitCheck)
        {
            watch.NextExitCheck = now + 150;
            if (IsProcessGone(watch.LaunchedPid))
            {
                watch.ProcessGone = true;
                watch.ExitedAt = now;
            }
        }

        // 已有窗口兜底只认「启动进程已退出 + 宽限期」：仍存活的无窗口后台进程不能把同 exe 的旧窗口拉出来。
        bool allowExisting = watch.ProcessGone && watch.ExitedAt > 0
                             && now - watch.ExitedAt >= ExistingGraceMs;

        long picked = LaunchWindowPicker.Pick(observation.Windows, new LaunchWindowFacts(
            watch.LaunchedPid, watch.Target, watch.Existing,
            AllowAnyNew: watch.Target.ShellTarget, AllowExisting: allowExisting));

        ForegroundInfo fg = observation.Foreground;
        bool targetForeground = false;
        if (fg.Handle != 0)
        {
            if (watch.LaunchedPid != 0 && fg.Pid == watch.LaunchedPid) targetForeground = true;
            else if (picked != 0 && fg.Handle == picked) targetForeground = true;
            // 只把「启动后新出现」的目标 exe 窗口当目标：同 exe 的旧窗口（含用户切过去的旧实例）不算。
            else if (!watch.Existing.Contains(fg.Handle)
                     && LaunchWindowPicker.TargetMatches(fg.ExePath, fg.ExeName, watch.Target))
                targetForeground = true;
        }

        var current = new LaunchForegroundFrame(fg.Handle, fg.IsShell, fg.IsOwn, targetForeground);
        if (!LaunchForegroundGuard.AllowsActivation(watch.Initial, current))
            return true;

        if (picked != 0)
        {
            IntPtr handle = new IntPtr(picked);
            if (Win32.GetForegroundWindow() == handle) return true;
            if (Win32.IsWindow(handle) && WindowAction.TryActivateWindow(handle)) return true;
        }

        return now >= watch.Deadline;
    }

    private static bool IsProcessGone(uint pid)
    {
        if (pid == 0) return true;
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Observation ObserveWindows()
    {
        var windows = new List<LaunchWindowCandidate>();
        var paths = new Dictionary<uint, string>();
        uint self = (uint)Environment.ProcessId;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd)) return true;

            string className = WindowFinder.GetClass(hwnd);
            if (className.Length == 0 || ForegroundApp.IsShellClassName(className)) return true;
            if (WindowFinder.IsCloaked(hwnd)) return true;
            if (Win32.GetWindow(hwnd, Win32.GwOwner) != IntPtr.Zero) return true;

            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return true;

            string path = CachedProcessPath(pid, paths);
            string name = path.Length > 0 ? Path.GetFileName(path) : "";
            windows.Add(new LaunchWindowCandidate(
                hwnd.ToInt64(), pid, path, name, className,
                Visible: true, Cloaked: false, Owned: false, OwnProcess: IsOwnProcess(pid, path, self)));
            return true;
        }, IntPtr.Zero);

        IntPtr foreground = Win32.GetForegroundWindow();
        ForegroundInfo info = InspectForeground(foreground, paths, self);
        return new Observation(info, windows);
    }

    private static ForegroundInfo InspectForeground(IntPtr hwnd, Dictionary<uint, string> paths, uint self)
    {
        if (hwnd == IntPtr.Zero) return default;

        string className = WindowFinder.GetClass(hwnd);
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        string path = CachedProcessPath(pid, paths);
        string name = path.Length > 0 ? Path.GetFileName(path) : "";
        return new ForegroundInfo(
            hwnd.ToInt64(), pid, className, path, name,
            IsShell: ForegroundApp.IsShellClassName(className),
            IsOwn: IsOwnProcess(pid, path, self));
    }

    private static string CachedProcessPath(uint pid, Dictionary<uint, string> cache)
    {
        if (cache.TryGetValue(pid, out string? cached)) return cached;
        string path = Win32.TryGetProcessPath(pid, out string found) ? found : "";
        cache[pid] = path;
        return path;
    }

    private static bool IsOwnProcess(uint pid, string path, uint self)
    {
        if (pid == 0) return false;
        if (pid == self) return true;
        if (path.Length == 0) return false;

        string file = Path.GetFileName(path);
        bool knownExe = file.Equals("LTools.exe", StringComparison.OrdinalIgnoreCase)
                        || file.Equals("UiHost.exe", StringComparison.OrdinalIgnoreCase)
                        || file.Equals("LTools.ScriptHost.exe", StringComparison.OrdinalIgnoreCase)
                        || file.Equals("LTools.BrowserHost.exe", StringComparison.OrdinalIgnoreCase);
        if (!knownExe) return false;

        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return false;

        return string.Equals(
            dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            AppPaths.AppDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }
}
