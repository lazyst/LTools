using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using LTools.Core.Actions;

namespace LaunchForegroundSmoke;

/// <summary>
/// 真窗口冒烟：从后台进程（非前台）经 <c>app#launch</c> 启动应用后，
/// 新应用窗口必须真的成为系统前台（<see cref="GetForegroundWindow"/>）。
/// </summary>
/// <remarks>
/// 覆盖：普通窗口置前 / args·workdir / 动作不被等待阻塞 / 单实例已有窗口兜底 /
/// 冷启动 3.5s 仍在 6s 超时内被置前 / 用户等待期间切到挡板后不抢回 /
/// 无窗口后台进程存活到超时不误拉已有同 exe 窗口。
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length >= 3 && args[0] == "--blocker") return RunBlocker(args[1], args[2]);
        if (args.Length >= 3 && args[0] == "--target")
        {
            int delayMs = 0;
            if (args.Length >= 4) int.TryParse(args[3], out delayMs);
            return RunTarget(args[1], args[2], delayMs);
        }
        if (args.Length >= 2 && args[0] == "--submit")
        {
            // 模拟单实例应用：把参数转交给已开实例后立即退出，自己不开窗。
            File.WriteAllText(args[1], Environment.ProcessId.ToString());
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--idle")
        {
            // 模拟无窗口后台进程：写完标记后一直存活，留给等待超时验证。
            File.WriteAllText(args[1], Environment.ProcessId.ToString());
            Thread.Sleep(15_000);
            return 0;
        }

        return RunSmoke();
    }

    private static int RunSmoke()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-launch-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string workdir = Path.Combine(root, "work");
        Directory.CreateDirectory(workdir);

        string blockerReady = Path.Combine(root, "blocker.ready");
        string targetReady = Path.Combine(root, "target.ready");
        string slowReady = Path.Combine(root, "slow.ready");
        string switchedReady = Path.Combine(root, "switched.ready");
        string submitMarker = Path.Combine(root, "submit.marker");
        string idleMarker = Path.Combine(root, "idle.marker");
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string blockerTitle = "LaunchSmokeBlocker-" + suffix;
        string targetTitle = "LaunchSmokeTarget-" + suffix;
        string slowTitle = "LaunchSmokeSlow-" + suffix;
        string switchedTitle = "LaunchSmokeSwitched-" + suffix;
        string exe = Environment.ProcessPath!;
        int waitMs = ProductWaitMs();

        Process? blocker = null;
        var spawnedPids = new List<int>();
        try
        {
            string blockerArgs = $"--blocker \"{blockerReady}\" \"{blockerTitle}\"";
            bool mediumBlocker = TryStartWithShellToken(exe, blockerArgs, root, out int blockerPid);
            if (mediumBlocker)
            {
                try { blocker = Process.GetProcessById(blockerPid); } catch { /* 已退出 */ }
            }
            else
            {
                blocker = Process.Start(new ProcessStartInfo(exe, blockerArgs)
                {
                    UseShellExecute = false,
                    WorkingDirectory = root,
                });
                blockerPid = blocker?.Id ?? 0;
            }

            Check("挡板进程起得来", blockerPid != 0);
            Check("挡板是普通权限进程（产品里被提权的执行器隔着前台锁）",
                !mediumBlocker || ElevationOf((uint)blockerPid) == 0,
                mediumBlocker ? "ShellToken 启动" : "ShellToken 不可用，退回同权限启动");
            if (blockerPid == 0) return Finish();
            spawnedPids.Add(blockerPid);

            IntPtr blockerHwnd = WaitHwndFile(blockerReady, 10_000);
            Check("挡板窗口出来了", blockerHwnd != IntPtr.Zero);
            Check("挡板成为系统前台（模拟用户正在别的程序里）",
                ForceForeground(blockerHwnd) && GetForegroundWindow() == blockerHwnd,
                DescribeForeground());

            // —— ① 新应用：后台启动 → 新窗口成为前台 ——
            var sw = Stopwatch.StartNew();
            ActionRunResult launched = RunLaunch(exe,
                $"--target \"{targetReady}\" \"{targetTitle}\"", workdir);
            sw.Stop();
            Check("app#launch 执行成功", launched.Ok, launched.Error ?? "");
            int launchedPid = launched.Ok ? (int)Math.Round(launched.Variables["pid"].AsNumber()) : 0;
            Check("app#launch 返回 PID", launchedPid > 0, launched.Variables["pid"].AsText());
            Check("app#launch 不被等待窗口阻塞（后台线程置前）", sw.ElapsedMilliseconds < 2000,
                $"{sw.ElapsedMilliseconds} ms");

            TargetRecord? target = WaitTargetRecord(targetReady, 10_000);
            Check("目标窗口出来了", target != null, targetReady);
            if (target == null) return Finish();
            spawnedPids.Add(target.Pid);

            Check("目标 PID 与输出变量一致", target.Pid == launchedPid,
                $"record={target.Pid} pid={launchedPid}");
            Check("args 原样生效（窗口标题）", target.Title == targetTitle, $"title={target.Title}");
            Check("workdir 原样生效", SamePath(target.Cwd, workdir), $"cwd={target.Cwd} expected={workdir}");
            Check("启动后目标窗口成为系统前台", WaitForeground(target.Hwnd, waitMs + 1000),
                DescribeForeground());

            // —— ② 单实例转交：启动进程立即退出，已有同 exe 窗口被兜底提到前台 ——
            Check("再次让挡板当前台", ForceForeground(blockerHwnd) && GetForegroundWindow() == blockerHwnd,
                DescribeForeground());

            ActionRunResult submit = RunLaunch(exe, $"--submit \"{submitMarker}\"", workdir);
            Check("单实例转交式启动成功", submit.Ok, submit.Error ?? "");
            int submitPid = submit.Ok ? (int)Math.Round(submit.Variables["pid"].AsNumber()) : 0;
            if (submitPid > 0) spawnedPids.Add(submitPid);
            Check("已有目标窗口回到前台", WaitForeground(target.Hwnd, 4_500), DescribeForeground());

            // —— ③ 冷启动 3.5s：仍在 6s 等待上限内，不被 3s 旧阈值丢掉 ——
            Check("冷启动前让挡板当前台", ForceForeground(blockerHwnd) && GetForegroundWindow() == blockerHwnd,
                DescribeForeground());
            sw.Restart();
            ActionRunResult slowLaunch = RunLaunch(exe,
                $"--target \"{slowReady}\" \"{slowTitle}\" 3500", workdir);
            sw.Stop();
            Check("慢启动 app#launch 立即返回", slowLaunch.Ok && sw.ElapsedMilliseconds < 2000,
                $"{sw.ElapsedMilliseconds} ms · {slowLaunch.Error}");
            TargetRecord? slow = WaitTargetRecord(slowReady, waitMs + 3000);
            Check("3.5s 后慢启动窗口出来了", slow != null, slowReady);
            if (slow != null)
            {
                spawnedPids.Add(slow.Pid);
                Check("3.5s 慢启动窗口仍被置前（等待上限 > 3s）",
                    WaitForeground(slow.Hwnd, 3_000), DescribeForeground());
            }

            // —— ④ 用户切走：等待期间切到挡板，目标窗口出来后不得抢回 ——
            Check("切走前让已有目标窗口当前台",
                ForceForeground(target.Hwnd) && GetForegroundWindow() == target.Hwnd,
                DescribeForeground());

            ActionRunResult switchedLaunch = RunLaunch(exe,
                $"--target \"{switchedReady}\" \"{switchedTitle}\" 1200", workdir);
            Check("切走场景 app#launch 立即返回", switchedLaunch.Ok, switchedLaunch.Error ?? "");
            // 等后台线程先按「启动前的前台」正常轮询几次，再切到挡板，验证等待中途切走会停。
            Thread.Sleep(300);
            Check("用户切到挡板窗口（等待中途）",
                ForceForeground(blockerHwnd) && GetForegroundWindow() == blockerHwnd,
                DescribeForeground());

            TargetRecord? switched = WaitTargetRecord(switchedReady, waitMs + 3000);
            Check("切走后目标窗口仍出来了", switched != null, switchedReady);
            if (switched != null)
            {
                spawnedPids.Add(switched.Pid);
                Thread.Sleep(1000);
                IntPtr fg = GetForegroundWindow();
                Check("用户切走后目标窗口不抢回前台", fg == blockerHwnd && fg != switched.Hwnd,
                    DescribeForeground());
            }

            // —— ⑤ 无窗口后台进程存活到超时：不得把已有同 exe 窗口拉回前台 ——
            Check("无窗口后台启动前让挡板当前台",
                ForceForeground(blockerHwnd) && GetForegroundWindow() == blockerHwnd,
                DescribeForeground());

            ActionRunResult idle = RunLaunch(exe, $"--idle \"{idleMarker}\"", workdir);
            Check("无窗口后台 app#launch 成功", idle.Ok, idle.Error ?? "");
            int idlePid = idle.Ok ? (int)Math.Round(idle.Variables["pid"].AsNumber()) : 0;
            if (idlePid > 0) spawnedPids.Add(idlePid);
            Check("无窗口后台进程已启动", WaitFile(idleMarker, 4_000) && IsProcessAlive(idlePid),
                $"pid={idlePid}");

            // 等过完整等待上限 + 余量：进程仍活着，已有同 exe 窗口（target / slow / switched）不能顶掉挡板。
            var transitions = new List<string>();
            long waitStart = Environment.TickCount64;
            IntPtr lastFg = GetForegroundWindow();
            while (Environment.TickCount64 - waitStart < waitMs + 800)
            {
                Thread.Sleep(100);
                IntPtr nowFg = GetForegroundWindow();
                if (nowFg != lastFg)
                {
                    var sb2 = new StringBuilder(256);
                    if (nowFg != IntPtr.Zero) GetWindowText(nowFg, sb2, sb2.Capacity);
                    transitions.Add($"+{Environment.TickCount64 - waitStart}ms {nowFg}「{sb2}」");
                    lastFg = nowFg;
                }
            }
            Check("无窗口后台进程仍存活（进程存活到超时）", IsProcessAlive(idlePid), $"pid={idlePid}");
            Check("无窗口后台启动不误拉已有窗口（挡板仍是前台）",
                GetForegroundWindow() == blockerHwnd,
                DescribeForeground() + (transitions.Count > 0 ? " 变化: " + string.Join(" | ", transitions) : " 无变化"));
        }
        catch (Exception ex)
        {
            Check("冒烟未抛异常", false, ex.ToString());
        }
        finally
        {
            foreach (int pid in spawnedPids)
            {
                try
                {
                    using Process p = Process.GetProcessById(pid);
                    if (!p.HasExited) p.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 已经退出
                }
            }

            try { blocker?.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        return Finish();
    }

    private static int Finish()
    {
        Console.WriteLine(_fail == 0 ? $"通过 {_pass} 项" : $"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>读产品当前的后台等待上限，免得冒烟里另写一份数字漂移。</summary>
    private static int ProductWaitMs()
    {
        try
        {
            Type? type = typeof(StepRegistry).Assembly.GetType("LTools.Features.LaunchForeground");
            if (type?.GetField("WaitMs", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    ?.GetValue(null) is int value && value > 0)
                return value;
        }
        catch
        {
            // 退回默认
        }

        return 6000;
    }

    private static int RunBlocker(string readyFile, string title)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Startup += (_, _) =>
        {
            var window = new Window
            {
                Title = title,
                Width = 420,
                Height = 220,
                Left = 720,
                Top = 160,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
            };
            window.Content = "blocker";
            window.Show();
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            File.WriteAllText(readyFile, hwnd.ToInt64().ToString());
        };
        app.Run();
        return 0;
    }

    private static int RunTarget(string readyFile, string title, int delayMs)
    {
        if (delayMs > 0) Thread.Sleep(delayMs);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Startup += (_, _) =>
        {
            var window = new Window
            {
                Title = title,
                Width = 420,
                Height = 220,
                Left = 220,
                Top = 160,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = true,
            };
            window.Content = "target";
            window.Show();
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            File.WriteAllText(readyFile,
                $"{hwnd.ToInt64()}\n{Environment.ProcessId}\n{Environment.CurrentDirectory}\n{sb}");
        };
        app.Run();
        return 0;
    }

    private static ActionRunResult RunLaunch(string target, string args, string workdir)
    {
        IStepUnit unit = StepRegistry.Default.Get("app");
        Step step = Step.Of("app");
        step.In["operation"] = StepArg.FromText("launch");
        step.In["target"] = StepArg.FromText(target);
        step.In["args"] = StepArg.FromText(args);
        step.In["workdir"] = StepArg.FromText(workdir);
        foreach (OutputSpec output in unit.Spec.Outputs) step.Out[output.Key] = output.Key;

        var program = new ActionProgram { Name = "app launch smoke" };
        program.Steps.Add(step);
        return new ActionEngine().Run(program);
    }

    private sealed record TargetRecord(IntPtr Hwnd, int Pid, string Cwd, string Title);

    private static TargetRecord? WaitTargetRecord(string path, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (TryReadRecord(path, out TargetRecord? record)) return record;
            Thread.Sleep(50);
        }

        return null;
    }

    private static bool TryReadRecord(string path, out TargetRecord? record)
    {
        record = null;
        try
        {
            if (!File.Exists(path)) return false;
            string[] lines = File.ReadAllText(path).Split('\n');
            if (lines.Length < 4) return false;
            if (!long.TryParse(lines[0].Trim(), out long hwnd)) return false;
            if (!int.TryParse(lines[1].Trim(), out int pid)) return false;
            record = new TargetRecord(new IntPtr(hwnd), pid, lines[2].Trim(), lines[3].Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr WaitHwndFile(string path, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (File.Exists(path)
                    && long.TryParse(File.ReadAllText(path).Trim(), out long value)
                    && value != 0)
                    return new IntPtr(value);
            }
            catch
            {
                // 还没写完
            }
            Thread.Sleep(50);
        }

        return IntPtr.Zero;
    }

    private static bool WaitFile(string path, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(path)) return true;
            Thread.Sleep(50);
        }

        return File.Exists(path);
    }

    private static bool WaitForeground(IntPtr hwnd, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (GetForegroundWindow() == hwnd) return true;
            Thread.Sleep(40);
        }

        return GetForegroundWindow() == hwnd;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static bool ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        if (GetForegroundWindow() == hwnd) return true;

        uint self = GetCurrentThreadId();
        IntPtr foreground = GetForegroundWindow();
        uint fgThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
        uint targetThread = GetWindowThreadProcessId(hwnd, out _);
        bool attachedFg = false, attachedTarget = false;
        try
        {
            if (fgThread != 0 && fgThread != self) attachedFg = AttachThreadInput(self, fgThread, true);
            if (targetThread != 0 && targetThread != self && targetThread != fgThread)
                attachedTarget = AttachThreadInput(self, targetThread, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(self, targetThread, false);
            if (attachedFg) AttachThreadInput(self, fgThread, false);
        }

        return WaitForeground(hwnd, 1200);
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'),
                Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string DescribeForeground()
    {
        IntPtr fg = GetForegroundWindow();
        var sb = new StringBuilder(256);
        if (fg != IntPtr.Zero) GetWindowText(fg, sb, sb.Capacity);
        return $"前台 = {fg}「{sb}」";
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"PASS {name}");
        }
        else
        {
            _fail++;
            Console.WriteLine($"FAIL {name}{(string.IsNullOrEmpty(detail) ? "" : " · " + detail)}");
        }
    }

    /// <summary>走产品同一条普通权限启动路径（复制 Explorer 令牌）启动挡板；失败返回 false。</summary>
    private static bool TryStartWithShellToken(string exe, string arguments, string workdir, out int pid)
    {
        pid = 0;
        try
        {
            Type? type = typeof(StepRegistry).Assembly.GetType("LTools.Native.ShellToken");
            MethodInfo? start = type?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Start" && m.GetParameters().Length == 4);
            if (start == null) return false;

            object?[] call = { exe, arguments, workdir, null };
            if (start.Invoke(null, call) is not true) return false;
            object shellProcess = call[3]!;
            pid = (int)shellProcess.GetType().GetProperty("Pid")!.GetValue(shellProcess)!;
            type!.GetMethod("Close", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new[] { shellProcess });
            return pid > 0;
        }
        catch
        {
            pid = 0;
            return false;
        }
    }

    private static int ElevationOf(uint pid)
    {
        IntPtr process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (int)pid);
        if (process == IntPtr.Zero) return -1;
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out token)) return -1;
            return GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _)
                ? (elevated != 0 ? 1 : 0)
                : -1;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
            CloseHandle(process);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool on);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value,
        int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
