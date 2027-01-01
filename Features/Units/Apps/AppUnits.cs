using System.Diagnostics;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;

namespace LTools.Features.Units.Apps;

/// <summary>运行命令：按终端路由打开，或后台执行并捕获输出。</summary>
public sealed class RunCommandUnit : IStepUnit
{
    private static readonly string[] Terminals =
        { "direct", "pwsh7", "pwsh5", "cmd", "gitbash", "wslbash", "wt" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "app.runCommand",
        Name = "运行命令",
        Category = "窗口与程序",
        Icon = "terminal",
        Description = "执行命令行；捕获模式下返回 stdout / stderr / 退出码，不打开窗口",
        Inputs = new[]
        {
            new InputSpec("command", "命令", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "一行或多行命令，按所选终端执行；可写 ${变量}"),
            new InputSpec("terminal", "终端", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("direct"), Options: Terminals,
                Description: "用哪个 shell 执行（CMD / PowerShell / Git Bash / WSL）"),
            new InputSpec("capture", "捕获输出", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "勾上 = 后台执行并收下 stdout / stderr / 退出码；不勾 = 打开窗口直接跑"),
            new InputSpec("keepWindow", "保持窗口", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false), VisibleWhen: "capture == false",
                Description: "跑完不关窗口；捕获模式下没有窗口，这个选项不生效"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "命令的工作目录；留空 = LTools 目录",
                SpecialValues: SpecialValueList.Of(("LTools 目录", "", null))),
            new InputSpec("workdirBase", "解析基准", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: WorkdirBases.Options, Labels: WorkdirBases.Labels,
                Description: WorkdirBases.Description),
        },
        Outputs = new[]
        {
            new OutputSpec("stdout", "标准输出", ValueKind.text, "stdout", Description: "命令的标准输出；需要开启「捕获输出」，否则为空"),
            new OutputSpec("stderr", "错误输出", ValueKind.text, Description: "命令的错误输出；需要开启「捕获输出」，否则为空"),
            new OutputSpec("exit", "退出码", ValueKind.number, Description: "退出码，0 表示成功"),
            new OutputSpec("ok", "成功", ValueKind.@bool, Description: "退出码是否为 0"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        // 相对工作目录先认动作自己的目录：有 files/ 时是它的父目录，没有 files/ 也仍用 actions/<id>。
        string? resourceRoot = ctx.ResourceRoot;
        string? actionDir = string.IsNullOrEmpty(resourceRoot)
            ? ActionStore.ActionDirFor(ctx.State.Program.Id)
            : Path.GetDirectoryName(resourceRoot);

        var outcome = CommandRunner.Run(new CommandRequest
        {
            Command = args.Text("command"),
            Terminal = args.Text("terminal"),
            KeepWindow = args.Bool("keepWindow"),
            Workdir = args.Text("workdir"),
            Basis = AppPaths.WorkdirBaseOf(args.Text("workdirBase")),
            ActionDir = actionDir,
            Label = "运行命令",
            Capture = args.Bool("capture"),
        }, ProbeContext.Of(ctx));

        if (!outcome.Captured)
        {
            ctx.SetOutput("stdout", Value.FromText(""));
            ctx.SetOutput("stderr", Value.FromText(""));
            ctx.SetOutput("exit", Value.FromNumber(0));
            ctx.SetOutput("ok", Value.FromBool(true));
            ctx.SetOutput("value", UnitValues.CommandResult("", "", 0));
            return;
        }

        ctx.SetOutput("stdout", Value.FromText(outcome.Stdout));
        ctx.SetOutput("stderr", Value.FromText(outcome.Stderr));
        ctx.SetOutput("exit", Value.FromNumber(outcome.ExitCode));
        ctx.SetOutput("ok", Value.FromBool(outcome.ExitCode == 0));
        ctx.SetOutput("value", UnitValues.CommandResult(
            outcome.Stdout, outcome.Stderr, outcome.ExitCode));
    }
}

/// <summary>按进程名查询 / 结束进程。</summary>
public sealed class ProcessUnit : IStepUnit
{
    private static readonly string[] Operations = { "count", "exists", "list", "kill" };

    /// <summary>发出 Kill 之后等它真的退出多久（读回真实状态，别假装成功）。</summary>
    private const int KillVerifyMs = 3000;

    public UnitSpec Spec { get; } = new()
    {
        Key = "app.process",
        Name = "进程操作",
        Category = "窗口与程序",
        Icon = "process",
        Description = "按进程名（不含 .exe）或进程号（pid）查询数量 / 进程号，或结束进程（结束时等它真的退出，杀不掉就整步报错）",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("name", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "不含 .exe；给了「进程号」时忽略它"),
            new InputSpec("pid", "进程号", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "大于 0 = 只操作这一个进程（精确 count / kill），忽略进程名",
                SpecialValues: SpecialValueList.Of(("按进程名", "0", null))),
            new InputSpec("operation", "操作", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("count"), Options: Operations),
        },
        Outputs = new[]
        {
            new OutputSpec("count", "数量", ValueKind.number, "count",
                Description: "匹配到的进程数（结束时是发出结束请求之前的数量）"),
            new OutputSpec("found", "存在", ValueKind.@bool, Description: "是否至少找到一个匹配进程"),
            new OutputSpec("pids", "进程号", ValueKind.list, Description: "匹配进程的 PID 列表"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int pid = (int)Math.Round(args.TryGet("pid")?.AsNumber() ?? 0);
        string name = (args.TryGet("name")?.AsText() ?? "").Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        string op = args.Text("operation").Trim().ToLowerInvariant();
        Process[] processes;
        if (pid > 0)
        {
            // 精确 PID：名字只用于报错文案；进程已退出时按「0 个」处理（kill 是幂等的）。
            try
            {
                Process target = Process.GetProcessById(pid);
                try { name = target.ProcessName; }
                catch { /* 读不到名字不影响按 PID 操作 */ }
                processes = new[] { target };
            }
            catch (ArgumentException)
            {
                processes = Array.Empty<Process>();
            }
        }
        else
        {
            if (name.Length == 0)
                throw ActionErrors.Precondition("进程名为空：按名字操作时必填，或给一个大于 0 的「进程号」");
            processes = Process.GetProcessesByName(name);
        }

        try
        {
            var pids = processes.Select(PidOf).Where(id => id > 0).ToList();

            if (op == "kill")
            {
                // 同一个进程只报一次：key = 进程下标（PID 可能读不到，用下标更稳）。
                var failures = new Dictionary<int, string>();
                var killed = new bool[processes.Length];

                // 1. 逐个发 Kill：调用前就已经退出 = 目标已达成，不算失败。
                for (int i = 0; i < processes.Length; i++)
                {
                    try
                    {
                        if (processes[i].HasExited) continue;
                        processes[i].Kill(entireProcessTree: true);
                        killed[i] = true;
                    }
                    catch (Exception ex)
                    {
                        failures[i] = $"PID {PidOf(processes[i])}：{ex.Message}";
                    }
                }

                // 2. Kill 只是发出请求，不保证立刻退出：读回真实状态，别假装成功。
                //    没发出请求的（本来就已经退出 / 发请求就失败）不用等。
                long deadline = Environment.TickCount64 + KillVerifyMs;
                for (int i = 0; i < processes.Length; i++)
                {
                    if (!killed[i]) continue;

                    int targetPid = PidOf(processes[i]);
                    try
                    {
                        while (!processes[i].HasExited)
                        {
                            if (Environment.TickCount64 >= deadline)
                            {
                                failures[i] = $"PID {targetPid} 仍在运行（可能被保护，或需要更高权限）";
                                break;
                            }

                            if (!ctx.Wait(100))
                                throw new ActionAbortedException("已停止", userCancelled: true);
                        }
                    }
                    catch (ActionAbortedException) { throw; }
                    catch (Exception ex) { failures[i] = $"PID {targetPid}：{ex.Message}"; }
                }

                ctx.SetOutput("count", Value.FromNumber(processes.Length));
                ctx.SetOutput("found", Value.FromBool(processes.Length > 0));
                ctx.SetOutput("pids", Value.FromList(pids.Select(id => Value.FromNumber(id))));
                ctx.SetOutput("value", Result(name, processes.Length, pids));

                if (failures.Count > 0)
                {
                    List<string> reasons = failures.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList();
                    throw new ActionException(
                        $"结束进程「{name}」有 {reasons.Count} 个没成功：" +
                        string.Join("；", reasons.Take(3)) +
                        (reasons.Count > 3 ? " …" : ""));
                }

                return;
            }

            if (op is not ("count" or "exists" or "list"))
                throw new ActionException($"进程操作只能是 count / exists / list / kill（当前 {op}）");

            ctx.SetOutput("count", Value.FromNumber(processes.Length));
            ctx.SetOutput("found", Value.FromBool(processes.Length > 0));
            ctx.SetOutput("pids", Value.FromList(pids.Select(id => Value.FromNumber(id))));
            ctx.SetOutput("value", Result(name, processes.Length, pids));
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>取 PID；进程刚好退出时读不到 id，按 0（只影响展示，不影响判定）。</summary>
    private static int PidOf(Process process)
    {
        try { return process.Id; }
        catch { return 0; }
    }

    private static Value Result(string name, int count, List<int> pids) => Value.Object(
        ("text", Value.FromText(name)),
        ("count", Value.FromNumber(count)),
        ("number", Value.FromNumber(count)),
        ("found", Value.FromBool(count > 0)),
        ("pids", Value.FromList(pids.Select(id => Value.FromNumber(id)))));
}

/// <summary>
/// 列出本机进程（带内存 / 路径 / 标题 / 线程 / 句柄），按过滤词与排序给一段。
/// </summary>
/// <remarks>
/// P0 过渡期与 <c>app.process</c> 分开（那个是「按名字 / pid 精确 count / kill」，这个是「看一眼有什么、挑一个」）；
/// P1/P2 按新硬规则并入 <c>app</c> 模块的不同 operation（见 docs/action-units.md §0）。
/// </remarks>
public sealed class ProcessListUnit : IStepUnit
{
    private static readonly string[] Sorts = { "name", "mem", "pid", "started", "title" };

    private static readonly Dictionary<string, string> SortLabels = new(StringComparer.Ordinal)
    {
        ["name"] = "名称",
        ["mem"] = "内存（大到小）",
        ["pid"] = "进程号",
        ["started"] = "启动时间（早到晚）",
        ["title"] = "窗口标题",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "app.processList",
        Name = "进程列表",
        Category = "窗口与程序",
        Icon = "process",
        Description = "列出本机进程：pid / 名称 / 内存 / 路径 / 标题 / 启动时间 / 线程 / 句柄；可按过滤词与排序取前 N 个",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("filter", "过滤", ValueKind.text,
                Description: "名称 / 路径 / 标题里包含这段文字（不区分大小写）；留空 = 全部"),
            new InputSpec("sort", "排序", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("name"), Options: Sorts, Labels: SortLabels),
            new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(200),
                Description: "1–2000；默认 200"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "进程列表", ValueKind.@object, "processList",
                Description: "对象：{ items: [{ pid, name, mem, memBytes, path, title, started, threads, handles }], count, total }；" +
                             "mem 是 MB，memBytes 是原始字节"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string filter = (args.TryGet("filter")?.AsText() ?? "").Trim();
        string sort = (args.TryGet("sort")?.AsText() ?? "name").Trim().ToLowerInvariant();
        if (sort.Length == 0) sort = "name";
        if (!Sorts.Contains(sort, StringComparer.Ordinal))
            throw ActionErrors.Precondition(
                $"进程列表的排序只能是 {string.Join(" / ", Sorts)}（当前「{sort}」）");

        int limit = (int)Math.Clamp(Math.Round(args.TryGet("limit")?.AsNumber() ?? 200), 1, 2000);

        var rows = new List<Row>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                ctx.State.CheckBudget();

                var row = Row.Of(process);
                if (row == null) continue;
                if (filter.Length > 0
                    && !row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Pid.ToString().Contains(filter, StringComparison.Ordinal))
                    continue;

                rows.Add(row);
            }
        }

        IEnumerable<Row> ordered = sort switch
        {
            "mem" => rows.OrderByDescending(row => row.MemBytes).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            "pid" => rows.OrderBy(row => row.Pid),
            "started" => rows.OrderBy(row => row.Started ?? DateTime.MaxValue).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            "title" => rows.OrderBy(row => row.Title, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            _ => rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Pid),
        };

        var items = ordered.Take(limit).Select(row => (Value)Value.Object(
            ("pid", Value.FromNumber(row.Pid)),
            ("name", Value.FromText(row.Name)),
            ("mem", Value.FromNumber(row.Mem)),
            ("memBytes", Value.FromNumber(row.MemBytes)),
            ("path", Value.FromText(row.Path)),
            ("title", Value.FromText(row.Title)),
            ("started", Value.FromText(row.Started?.ToString("yyyy-MM-dd HH:mm:ss") ?? "")),
            ("threads", Value.FromNumber(row.Threads)),
            ("handles", Value.FromNumber(row.Handles)))).ToList();

        ctx.SetOutput("list", Value.Object(
            ("text", Value.FromText("")),
            ("count", Value.FromNumber(items.Count)),
            ("total", Value.FromNumber(rows.Count)),
            ("items", Value.FromList(items))));
    }

    private sealed record Row(
        int Pid, string Name, double Mem, long MemBytes, string Path, string Title,
        DateTime? Started, int Threads, int Handles)
    {
        public static Row? Of(Process process)
        {
            int pid;
            string name;
            try
            {
                pid = process.Id;
                name = process.ProcessName;
            }
            catch
            {
                return null;   // 刚好退出：跳过
            }

            string path = "";
            try { path = process.MainModule?.FileName ?? ""; }
            catch { /* 受保护 / 位数不同：路径拿不到就给空 */ }

            string title = "";
            try { title = process.MainWindowTitle; }
            catch { /* 同上 */ }

            DateTime? started = null;
            try { started = process.StartTime; }
            catch { /* 权限不足时读不到 */ }

            int threads = 0;
            try { threads = process.Threads.Count; }
            catch { /* 同上 */ }

            int handles = 0;
            try { handles = process.HandleCount; }
            catch { /* 同上 */ }

            long bytes = 0;
            try { bytes = process.WorkingSet64; }
            catch { /* 同上 */ }

            return new Row(pid, name, Math.Round(bytes / 1024d / 1024d, 1), bytes,
                path, title, started, threads, handles);
        }
    }
}
