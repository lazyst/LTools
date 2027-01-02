using System.Diagnostics;
using System.IO;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Apps;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>app#kill</c>：杀完读回真实状态（<c>docs/action-units.md</c> 建议 7）。
/// </summary>
/// <remarks>
/// 以前 <c>Kill</c> 外面套 <c>catch { }</c>，杀不掉也报成功。这里拿一份**自己名字的 PING 副本**
/// 当靶子（名字唯一，不会误伤别的进程；<c>CreateNoWindow</c> 不闪黑框）：
/// 杀完断言它真的没了，再杀一次断言「没有可杀的」也不算失败。
/// </remarks>
internal static class ProcessSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("process", "app#kill 真的结束进程", KillReallyEndsProcess));
        cases.Add(new("process", "app#kill 说明了读回语义", KillDeclaration));
        cases.Add(new("process", "app 按 pid 精确 count / kill", PidPrecise));
        cases.Add(new("process", "app#list 过滤 / 排序 / 条数 / 字段", ProcessListFields));
        cases.Add(new("process", "app#launch 前台窗口：启动进程 > 目标 exe 新窗口 > 任意新窗口（shell）> 已有窗口", LaunchWindowPriority));
        cases.Add(new("process", "app#launch 前台窗口：跳过自身 / 隐藏 / 隐身 / 附属 / 无类名 / shell 窗口", LaunchWindowFilters));
        cases.Add(new("process", "app#launch 前台守卫：用户切到无关窗口 / 任务栏时停止等待", LaunchForegroundGuardTests));
        cases.Add(new("process", "app#launch 规范目标：完整 exe / 裸文件名 / shell 目标", LaunchTargetParse));
    }

    private static void KillReallyEndsProcess()
    {
        string name = "ltools-selftest-kill-" + Guid.NewGuid().ToString("N")[..8];
        string copy = Path.Combine(Path.GetTempPath(), name + ".exe");
        string source = Path.Combine(Environment.SystemDirectory, "PING.EXE");

        if (!File.Exists(source))
        {
            Check.Note("找不到 PING.EXE，跳过真实进程用例");
            Check.True(true, "跳过");
            return;
        }

        try
        {
            File.Copy(source, copy, overwrite: true);

            using (Process started = Process.Start(new ProcessStartInfo
                   {
                       FileName = copy,
                       Arguments = "-n 60 127.0.0.1",
                       CreateNoWindow = true,
                       UseShellExecute = false,
                   }) ?? throw new ActionException("测试进程起不来"))
            {
                // Process.Start 返回时可能还没登记进进程表，先等它出现。
                long deadline = Environment.TickCount64 + 5000;
                while (Count(name) == 0 && Environment.TickCount64 < deadline) Thread.Sleep(50);

                Check.Equal(1, Count(name), "靶子进程应已启动");

                var registry = TestRegistry.Create(new AppModuleUnit());
                var program = new ActionProgram { Name = "结束进程" };
                program.Variables.Add(Var("count", ValueKind.number));
                program.Variables.Add(Var("found", ValueKind.@bool));
                program.Steps.Add(Step.Of("app").WithText("name", name)
                    .WithText("operation", "kill")
                    .Output("count", "count").Output("found", "found"));

                ActionRunResult killed = new ActionEngine(registry).Run(program);

                Check.True(killed.Ok, "结束进程该成功：" + killed.Error);
                Check.Equal(1d, killed.Variables["count"].AsNumber(), "杀之前匹配到 1 个");
                Check.Equal(true, killed.Variables["found"].AsBool(), "杀之前确实有它");
                Check.Equal(0, Count(name), "读回：进程真的没了");

                // 再杀一次：已经没有可杀的，不该报错（幂等）。
                ActionRunResult again = new ActionEngine(registry).Run(program);

                Check.True(again.Ok, "没进程可杀时不该失败：" + again.Error);
                Check.Equal(0d, again.Variables["count"].AsNumber(), "第二次匹配到 0 个");
                Check.Equal(false, again.Variables["found"].AsBool(), "found = false");
            }
        }
        finally
        {
            foreach (Process leftover in Process.GetProcessesByName(name))
            {
                try { leftover.Kill(entireProcessTree: true); } catch { /* 已经没了 */ }
                leftover.Dispose();
            }

            try { File.Delete(copy); } catch { /* 文件还被占着就留给系统清 */ }
        }
    }

    private static void PidPrecise()
    {
        string name = "ltools-selftest-pid-" + Guid.NewGuid().ToString("N")[..8];
        string copy = Path.Combine(Path.GetTempPath(), name + ".exe");
        string source = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        if (!File.Exists(source))
        {
            Check.Note("找不到 PING.EXE，跳过按 pid 的用例");
            return;
        }

        try
        {
            File.Copy(source, copy, overwrite: true);
            using Process started = Process.Start(new ProcessStartInfo
            {
                FileName = copy,
                Arguments = "-n 60 127.0.0.1",
                CreateNoWindow = true,
                UseShellExecute = false,
            }) ?? throw new ActionException("测试进程起不来");

            long deadline = Environment.TickCount64 + 5000;
            while (Count(name) == 0 && Environment.TickCount64 < deadline) Thread.Sleep(50);
            Check.Equal(1, Count(name), "靶子进程应已启动");

            int pid = started.Id;
            var registry = TestRegistry.Create(new AppModuleUnit());
            var program = new ActionProgram { Name = "按 pid" };
            program.Variables.Add(Var("count", ValueKind.number));
            program.Variables.Add(Var("found", ValueKind.@bool));
            Step step = Step.Of("app")
                .WithText("pid", pid.ToString())
                .WithText("operation", "count")
                .Output("count", "count").Output("found", "found");
            program.Steps.Add(step);

            ActionRunResult counted = new ActionEngine(registry).Run(program);
            Check.True(counted.Ok, "按 pid 查应成功：" + counted.Error);
            Check.Equal(1d, counted.Variables["count"].AsNumber(), "pid 精确命中 1 个");
            Check.Equal(true, counted.Variables["found"].AsBool(), "found = true");

            step.In["operation"] = StepArg.FromText("kill");
            ActionRunResult killed = new ActionEngine(registry).Run(program);
            Check.True(killed.Ok, "按 pid 杀应成功：" + killed.Error);
            Check.Equal(0, Count(name), "进程真的没了");

            // 同一 pid 再查：0 个、不报错（kill 幂等）。
            step.In["operation"] = StepArg.FromText("count");
            ActionRunResult again = new ActionEngine(registry).Run(program);
            Check.True(again.Ok, "进程已退出时 count 应成功：" + again.Error);
            Check.Equal(0d, again.Variables["count"].AsNumber(), "已退出 = 0 个");
        }
        finally
        {
            foreach (Process leftover in Process.GetProcessesByName(name))
            {
                try { leftover.Kill(entireProcessTree: true); } catch { /* 已经没了 */ }
                leftover.Dispose();
            }

            try { File.Delete(copy); } catch { /* 留着给系统清 */ }
        }
    }

    private static void ProcessListFields()
    {
        string self = Process.GetCurrentProcess().ProcessName;
        var program = new ActionProgram { Name = "进程列表" };
        program.Variables.Add(Var("list", ValueKind.@object));
        program.Steps.Add(Step.Of("app").WithText("operation", "list")
            .WithText("filter", self)
            .WithText("sort", "mem")
            .WithText("limit", "5")
            .Output("list", "list"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(new AppModuleUnit())).Run(program);
        Check.True(result.Ok, "进程列表应成功：" + result.Error);

        Value list = result.Variables["list"];
        Check.Equal(ValueKind.@object, list.Kind, "list 是对象");
        Value items = list.Members["items"];
        Check.Equal(ValueKind.list, items.Kind, "items 是列表");
        Check.True(items.Items.Count >= 1, "至少能找到当前进程");
        Check.True(items.Items.Count <= 5, "limit 限制条数");
        Check.Equal((double)items.Items.Count, list.Members["count"].AsNumber(), "count 与 items 一致");
        Check.True(list.Members["total"].AsNumber() >= items.Items.Count, "total 是过滤后的总数");

        foreach (Value item in items.Items)
        {
            // 过滤词匹配名称 / 路径 / 标题 / PID 四者之一（浏览器标题里带「LTools」也会命中）。
            string name = item.Members["name"].AsText();
            string path = item.Members["path"].AsText();
            string title = item.Members["title"].AsText();
            string pid = item.Members["pid"].AsNumber().ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool matched = name.Contains(self, StringComparison.OrdinalIgnoreCase)
                           || path.Contains(self, StringComparison.OrdinalIgnoreCase)
                           || title.Contains(self, StringComparison.OrdinalIgnoreCase)
                           || pid.Contains(self, StringComparison.Ordinal);
            Check.True(matched, $"每项都过了过滤词（名称 / 路径 / 标题 / PID）：{name}");
            foreach (string key in new[] { "pid", "name", "mem", "memBytes", "path", "title", "started", "threads", "handles" })
                Check.True(item.Members.ContainsKey(key), $"每项应带 {key}");
        }

        double previous = double.MaxValue;
        foreach (Value item in items.Items)
        {
            double mem = item.Members["mem"].AsNumber();
            Check.True(mem <= previous, "sort=mem 按内存从大到小");
            previous = mem;
        }
    }

    private static void LaunchWindowPriority()
    {
        const string exe = @"C:\Apps\Demo\Demo.exe";
        var existing = new HashSet<long> { 1, 2 };
        LaunchTargetInfo target = LaunchTargetInfo.FromTarget(exe);

        // 启动进程自己的新窗口压过别的目标 exe 窗口（哪怕它在 z 序里更靠后）。
        var windows = new List<LaunchWindowCandidate>
        {
            Candidate(1, 111, exe, "Window"),       // 已有目标窗口
            Candidate(10, 555, exe, "Window"),      // 别的新进程但是同 exe
            Candidate(11, 900, exe, "Window"),      // 这次启动的进程
        };
        Check.Equal(11L, LaunchWindowPicker.Pick(windows, Facts(900, target, existing)),
            "启动进程自己的新窗口最优先");

        // 启动进程自己没窗口时，同 exe 的新窗口次优先。
        windows = new List<LaunchWindowCandidate>
        {
            Candidate(1, 111, exe, "Window"),
            Candidate(10, 555, exe, "Window"),
            Candidate(12, 901, @"C:\Other\other.exe", "Window"),
        };
        Check.Equal(10L, LaunchWindowPicker.Pick(windows, Facts(900, target, existing)),
            "目标 exe 的新窗口次优先");

        // shell 目标没有可对上的 exe：取任意新窗口。
        LaunchTargetInfo shell = LaunchTargetInfo.FromTarget(@"shell:AppsFolder\Calc!App");
        windows = new List<LaunchWindowCandidate>
        {
            Candidate(1, 111, @"C:\Other\other.exe", "Window"),
            Candidate(20, 555, @"C:\Windows\System32\ApplicationFrameHost.exe", "ApplicationFrameWindow"),
        };
        Check.Equal(20L, LaunchWindowPicker.Pick(windows,
                new LaunchWindowFacts(0, shell, existing, AllowAnyNew: true, AllowExisting: false)),
            "shell 目标取任意新窗口");
        Check.Equal(0L, LaunchWindowPicker.Pick(windows,
                new LaunchWindowFacts(0, shell, existing, AllowAnyNew: false, AllowExisting: false)),
            "不开任意新窗口时 shell 目标不误命中");

        // shell 的任意新窗口按 z 序取第一个：无关新窗（更新 / 通知）先出现会被选中——
        // 无法可靠区分，风险写在 docs/params.md；用户切走由前台守卫拦住。
        windows = new List<LaunchWindowCandidate>
        {
            Candidate(40, 555, @"C:\Updater\Updater.exe", "UpdateDialog"),
            Candidate(41, 666, @"C:\Windows\System32\ApplicationFrameHost.exe", "ApplicationFrameWindow"),
        };
        Check.Equal(40L, LaunchWindowPicker.Pick(windows,
                new LaunchWindowFacts(0, shell, existing, AllowAnyNew: true, AllowExisting: false)),
            "shell 任意新窗口取第一个（无关新窗先出现会被选中，已知边界）");

        // 已有窗口兜底只在允许时生效；新同 exe 窗口仍然优先。
        windows = new List<LaunchWindowCandidate>
        {
            Candidate(1, 111, exe, "Window"),
            Candidate(10, 555, exe, "Window"),
        };
        Check.Equal(10L, LaunchWindowPicker.Pick(windows,
                new LaunchWindowFacts(900, target, existing, AllowAnyNew: false, AllowExisting: true)),
            "新同 exe 窗口优先于已有窗口兜底");
        windows = new List<LaunchWindowCandidate> { Candidate(1, 111, exe, "Window") };
        Check.Equal(1L, LaunchWindowPicker.Pick(windows,
                new LaunchWindowFacts(900, target, existing, AllowAnyNew: false, AllowExisting: true)),
            "单实例转交时允许落到已有目标窗口");
        Check.Equal(0L, LaunchWindowPicker.Pick(windows, Facts(900, target, existing)),
            "未到兜底时机不碰已有窗口");

        // 裸文件名目标按文件名匹配（notepad.exe 实际由系统目录启动）。
        LaunchTargetInfo bare = LaunchTargetInfo.FromTarget("notepad.exe");
        windows = new List<LaunchWindowCandidate>
        {
            Candidate(30, 500, @"C:\Windows\System32\notepad.exe", "Notepad"),
        };
        Check.Equal(30L, LaunchWindowPicker.Pick(windows, Facts(900, bare, existing)),
            "裸文件名按 exe 文件名命中");
    }

    private static void LaunchWindowFilters()
    {
        LaunchTargetInfo target = LaunchTargetInfo.FromTarget(@"C:\Apps\Demo\Demo.exe");
        var facts = Facts(900, target, new HashSet<long>());
        var windows = new List<LaunchWindowCandidate>
        {
            Candidate(20, 900, @"C:\Apps\Demo\Demo.exe", "Window", visible: false),
            Candidate(21, 900, @"C:\Apps\Demo\Demo.exe", "Window", cloaked: true),
            Candidate(22, 900, @"C:\Apps\Demo\Demo.exe", "Window", owned: true),
            Candidate(23, 900, @"C:\Apps\Demo\Demo.exe", "Window", own: true),
            Candidate(24, 900, @"C:\Apps\Demo\Demo.exe", "Shell_TrayWnd"),
            Candidate(25, 900, @"C:\Apps\Demo\Demo.exe", ""),
            Candidate(26, 555, @"C:\Apps\Demo\Demo.exe", "Window"),
        };
        Check.Equal(26L, LaunchWindowPicker.Pick(windows, facts),
            "隐藏 / 隐身 / 附属 / 自身 / shell / 无类名都跳过，留下有效窗口");

        var onlyBad = windows.Take(windows.Count - 1).ToList();
        Check.Equal(0L, LaunchWindowPicker.Pick(onlyBad, facts), "全是无效窗口时返回 0");

        // 目标完整路径时，同名但别的目录的 exe 不算目标。
        var sameNameOtherDir = new List<LaunchWindowCandidate>
        {
            Candidate(27, 555, @"D:\Portable\Demo.exe", "Window"),
        };
        Check.Equal(0L, LaunchWindowPicker.Pick(sameNameOtherDir, facts),
            "完整路径目标不认同名不同目录的 exe");
    }

    private static void LaunchForegroundGuardTests()
    {
        var initial = new LaunchForegroundFrame(10, IsShell: false, IsOwn: false, IsTarget: false);

        Check.True(LaunchForegroundGuard.AllowsActivation(initial, initial),
            "仍是启动前那个前台：允许");
        Check.True(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(20, IsShell: false, IsOwn: false, IsTarget: true)),
            "当前前台已是本次目标窗口：允许");
        Check.True(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(21, IsShell: false, IsOwn: true, IsTarget: false)),
            "当前前台是本产品自己的窗口：允许");
        Check.True(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(0, IsShell: false, IsOwn: false, IsTarget: false)),
            "当前没有前台窗口：允许");

        Check.False(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(22, IsShell: false, IsOwn: false, IsTarget: false)),
            "用户切到别的程序窗口：停止等待");
        Check.False(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(23, IsShell: true, IsOwn: false, IsTarget: false)),
            "初始不是 shell，用户点了任务栏 / 开始菜单：停止等待");
        Check.False(LaunchForegroundGuard.AllowsActivation(
                new LaunchForegroundFrame(0, IsShell: false, IsOwn: false, IsTarget: false),
                new LaunchForegroundFrame(24, IsShell: false, IsOwn: false, IsTarget: false)),
            "启动前没有前台，期间出现无关窗口：停止等待");

        var shellInitial = new LaunchForegroundFrame(30, IsShell: true, IsOwn: false, IsTarget: false);
        Check.True(LaunchForegroundGuard.AllowsActivation(shellInitial,
                new LaunchForegroundFrame(31, IsShell: true, IsOwn: false, IsTarget: false)),
            "桌面 / 任务栏到另一个 shell 窗口的过渡：允许");
        Check.True(LaunchForegroundGuard.AllowsActivation(initial,
                new LaunchForegroundFrame(32, IsShell: true, IsOwn: false, IsTarget: true)),
            "目标本身是 shell 类窗口：仍按目标允许");
    }

    private static void LaunchTargetParse()
    {
        LaunchTargetInfo full = LaunchTargetInfo.FromTarget(@" C:\Apps\Demo\Demo.exe ");
        Check.Equal(@"C:\Apps\Demo\Demo.exe", full.ExePath, "完整路径保留");
        Check.Equal("Demo.exe", full.ExeName, "完整路径同时给文件名");
        Check.False(full.ShellTarget, "exe 不是 shell 目标");

        LaunchTargetInfo bare = LaunchTargetInfo.FromTarget("notepad.exe");
        Check.Equal(null, bare.ExePath, "裸文件名没有绝对路径");
        Check.Equal("notepad.exe", bare.ExeName, "裸文件名保留文件名");
        Check.False(bare.ShellTarget, "裸文件名不是 shell 目标");

        LaunchTargetInfo shell = LaunchTargetInfo.FromTarget(@"shell:AppsFolder\Calc!App");
        Check.Equal(null, shell.ExePath, "shell 目标没有 exe 路径");
        Check.True(string.IsNullOrEmpty(shell.ExeName), "shell 目标没有 exe 名");
        Check.True(shell.ShellTarget, "shell: 前缀识别为 shell 目标");
    }

    private static LaunchWindowFacts Facts(uint pid, LaunchTargetInfo target, HashSet<long> existing) =>
        new(pid, target, existing, AllowAnyNew: false, AllowExisting: false);

    private static LaunchWindowCandidate Candidate(long handle, uint pid, string path, string cls,
        bool visible = true, bool cloaked = false, bool owned = false, bool own = false) =>
        new(handle, pid, path, Path.GetFileName(path), cls, visible, cloaked, owned, own);

    private static void KillDeclaration()
    {
        UnitSpec spec = StepRegistry.Default.Get("app").Spec;
        OperationSpec kill = spec.Operation("kill")!;

        Check.True(kill.Description.Contains("退出"),
            "说明要写清「结束时等它真的退出」：" + kill.Description);

        string count = spec.Outputs.Single(o => o.Key == "count").Description ?? "";
        Check.True(count.Contains("结束"),
            "count 的说明要写清结束时是「发出结束请求之前的数量」：" + count);
    }

    private static int Count(string name)
    {
        Process[] list = Process.GetProcessesByName(name);
        try { return list.Length; }
        finally { foreach (Process process in list) process.Dispose(); }
    }

    private static VariableDef Var(string key, ValueKind kind, Value? value = null) =>
        new() { Key = key, Type = kind, Default = value };
}
