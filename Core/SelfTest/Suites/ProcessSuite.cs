using System.Diagnostics;
using System.IO;
using LTools.Core.Actions;
using LTools.Features.Units.Apps;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>app.process</c> 的 <c>kill</c>：杀完读回真实状态（<c>docs/action-units.md</c> 建议 7）。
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
        cases.Add(new("process", "app.process kill 真的结束进程", KillReallyEndsProcess));
        cases.Add(new("process", "app.process 的 kill 说明了读回语义", KillDeclaration));
        cases.Add(new("process", "app.process 按 pid 精确 count / kill", PidPrecise));
        cases.Add(new("process", "app.processList 过滤 / 排序 / 条数 / 字段", ProcessListFields));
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

                var registry = TestRegistry.Create(new ProcessUnit());
                var program = new ActionProgram { Name = "结束进程" };
                program.Variables.Add(Var("count", ValueKind.number));
                program.Variables.Add(Var("found", ValueKind.@bool));
                program.Steps.Add(Step.Of("app.process").WithText("name", name)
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
            var registry = TestRegistry.Create(new ProcessUnit());
            var program = new ActionProgram { Name = "按 pid" };
            program.Variables.Add(Var("count", ValueKind.number));
            program.Variables.Add(Var("found", ValueKind.@bool));
            Step step = Step.Of("app.process")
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
        program.Steps.Add(Step.Of("app.processList")
            .WithText("filter", self)
            .WithText("sort", "mem")
            .WithText("limit", "5")
            .Output("list", "list"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(new ProcessListUnit())).Run(program);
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

    private static void KillDeclaration()
    {
        UnitSpec spec = StepRegistry.Default.Get("app.process").Spec;

        Check.True(spec.Description.Contains("退出"),
            "说明要写清「结束时等它真的退出」：" + spec.Description);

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
