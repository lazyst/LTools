using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;

namespace LTools.Features.Units.Apps;

/// <summary>
/// 程序模块（<c>app</c>）：启动程序、运行命令、输出日志、查询 / 结束进程、列出进程。
/// </summary>
public sealed partial class AppModuleUnit : IStepUnit
{
    private const int KillVerifyMs = 3000;

    private static readonly ActionErrorKind[] AppFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        UnitKind kind, bool probeable, string description, string example, params string[] keywords) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false, AppFailures, probeable,
        keywords.Length > 0 ? keywords : new[] { label, key }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "app",
        Name = "程序",
        Category = "窗口与系统",
        Icon = "app",
        Description = "启动程序、运行命令并捕获输出、输出动作日志，按进程名 / 进程号查询或结束进程，列出本机进程",
        Kind = UnitKind.action,
        DefaultOperation = "list",
        Operations = new[]
        {
            Op("launch", "启动程序", new[] { "target", "args", "workdir", "workdirBase" },
                new[] { "pid", "started", "value" },
                UnitKind.action, false,
                "启动可执行文件或 shell: 目标（商店 / 打包应用用 shell:AppsFolder\\AUMID，回收站等 shell: 命名空间目标交给 explorer）；exe 相对路径按「工作目录」和「解析基准」定位，返回进程号",
                "{\"name\":\"启动记事本\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"launch\",\"target\":\"notepad.exe\"}}]}",
                "启动程序", "launch", "打开应用"),
            Op("runCommand", "运行命令",
                new[] { "command", "terminal", "capture", "keepWindow", "workdir", "workdirBase" },
                new[] { "stdout", "stderr", "exit", "ok", "value" },
                UnitKind.action, false,
                "执行命令行；捕获模式下返回 stdout / stderr / 退出码，不打开窗口；不捕获时按终端打开窗口",
                "{\"name\":\"运行命令\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"runCommand\",\"command\":\"echo hi\",\"capture\":true}}]}",
                "运行命令", "runCommand", "命令行", "终端"),
            Op("log", "输出日志", new[] { "level", "text", "source" },
                new[] { "file" },
                UnitKind.action, false,
                "往 logs/action-日期.log 写一行（始终写），同时进运行日志；输出日志文件路径",
                "{\"name\":\"写日志\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"log\",\"text\":\"开始处理\"}}]}",
                "输出日志", "log", "写日志", "日志"),
            Op("count", "进程数量", new[] { "name", "pid" },
                new[] { "count", "found", "pids", "value" },
                UnitKind.pure, true,
                "按进程名（不含 .exe）或进程号（pid）查询匹配的进程数量与 PID；结束时也会给出这一组结果",
                "{\"name\":\"统计记事本进程\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"count\",\"name\":\"notepad\"}}]}",
                "进程数量", "count", "进程", "查询进程"),
            Op("exists", "进程是否存在", new[] { "name", "pid" },
                new[] { "count", "found", "pids", "value" },
                UnitKind.pure, true,
                "按进程名（不含 .exe）或进程号（pid）判断进程是否存在，返回数量与 PID",
                "{\"name\":\"记事本是否运行\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"exists\",\"name\":\"notepad\"}}]}",
                "进程是否存在", "exists", "进程", "运行中"),
            Op("list", "进程列表", new[] { "name", "pid", "filter", "sort", "limit" },
                new[] { "count", "found", "pids", "value", "list" },
                UnitKind.pure, true,
                "name / pid 精确匹配时返回匹配进程的数量与 PID，并同样生成 list；都留空时按 filter 与 sort 列出本机进程（pid / 名称 / 内存 / 路径 / 标题 / 启动时间 / 线程 / 句柄），最多前 N 个",
                "{\"name\":\"列出记事本进程\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"list\",\"filter\":\"notepad\",\"sort\":\"mem\",\"limit\":5}}]}",
                "进程列表", "list", "列进程", "进程"),
            Op("kill", "结束进程", new[] { "name", "pid" },
                new[] { "count", "found", "pids", "value" },
                UnitKind.action, false,
                "按进程名（含子进程）或进程号结束进程；结束后等它真的退出（读回真实状态，杀不掉就整步报错，幂等）",
                "{\"name\":\"结束记事本\",\"steps\":[{\"unit\":\"app\",\"in\":{\"operation\":\"kill\",\"name\":\"notepad\"}}]}",
                "结束进程", "kill", "杀进程", "关闭进程"),
        },
        Inputs = AppInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("pid", "进程号", ValueKind.number, "pid", Description: "新进程的 ID；拿不到句柄时为 0"),
            new OutputSpec("started", "已启动", ValueKind.@bool, Description: "是否成功启动"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
            new OutputSpec("stdout", "标准输出", ValueKind.text, "stdout", Description: "命令的标准输出；需要开启「捕获输出」，否则为空"),
            new OutputSpec("stderr", "错误输出", ValueKind.text, Description: "命令的错误输出；需要开启「捕获输出」，否则为空"),
            new OutputSpec("exit", "退出码", ValueKind.number, Description: "退出码，0 表示成功"),
            new OutputSpec("ok", "成功", ValueKind.@bool, Description: "退出码是否为 0"),
            new OutputSpec("file", "日志文件", ValueKind.text, "logFile",
                Description: "今天这份动作日志的路径（logs/action-yyyyMMdd.log）"),
            new OutputSpec("count", "数量", ValueKind.number,
                Description: "匹配到的进程数 / 列出的进程数（结束时是发出结束请求之前的数量）"),
            new OutputSpec("found", "存在", ValueKind.@bool, Description: "是否至少找到一个匹配进程"),
            new OutputSpec("pids", "进程号", ValueKind.list, Description: "匹配进程的 PID 列表"),
            new OutputSpec("list", "进程列表", ValueKind.@object, "processList",
                Description: "对象：{ text, count, total, items: [{ pid, name, mem, memBytes, path, title, started, threads, handles }] }；" +
                             "mem 是 MB，memBytes 是原始字节"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "launch": ExecuteLaunch(ctx, args); break;
            case "runCommand": ExecuteRunCommand(ctx, args); break;
            case "log": ExecuteLog(ctx, args); break;
            case "count":
            case "exists": ExecuteProcessQuery(ctx, args); break;
            case "list": ExecuteProcessList(ctx, args); break;
            case "kill": ExecuteKill(ctx, args); break;
            default: throw new ActionException($"未知程序操作：{raw}");
        }
    }

    // ============ 启动程序 ============

    private static void ExecuteLaunch(StepContext ctx, StepArgs args)
    {
        string target = args.Text("target").Trim();
        if (target.Length == 0) throw new ActionException("启动程序缺少「程序」");

        // 商店 / 打包应用：shell:AppsFolder\<AUMID> 交给 explorer 激活。
        // 提权进程直接 CreateProcess 起不来商店应用，explorer 会转发给当前用户的 shell。
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            LaunchForeground.Watch watch = LaunchForeground.Begin(target);
            Process.Start(ProcessLauncher.BuildShell(target));
            watch.Launched(0);
            ctx.SetOutput("pid", Value.FromNumber(0));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", LaunchResult(0));
            return;
        }

        // 相对工作目录先认动作自己的目录（与「运行命令」同一条规则）：草稿里写 files，采纳后还是 files。
        string? resourceRoot = ctx.ResourceRoot;
        string? actionDir = string.IsNullOrEmpty(resourceRoot)
            ? ActionStore.ActionDirFor(ctx.State.Program.Id)
            : Path.GetDirectoryName(resourceRoot);
        string workdir = AppPaths.ResolveWorkdir(args.Text("workdir"), actionDir,
            AppPaths.WorkdirBaseOf(args.Text("workdirBase")));
        // CreateProcess 解析相对 exe 用的是父进程 CWD，不是 WorkingDirectory；
        // 先解析成绝对路径，避免开机自启（CWD=System32）时找不到 resources\foo.exe。
        target = AppPaths.ResolveTarget(target, workdir);

        LaunchForeground.Watch launchWatch = LaunchForeground.Begin(target);
        var process = Process.Start(ProcessLauncher.Build(target, args.Text("args"), workdir));
        if (process == null)
        {
            // 复用了已有进程 / 没有新进程：启动本身成功。
            launchWatch.Launched(0);
            ctx.SetOutput("pid", Value.FromNumber(0));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", LaunchResult(0));
            return;
        }

        try
        {
            int pid = 0;
            try { pid = process.Id; } catch { /* 进程可能瞬间退出 */ }
            launchWatch.Launched(pid > 0 ? (uint)pid : 0);

            ctx.SetOutput("pid", Value.FromNumber(pid));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", LaunchResult(pid));
        }
        finally
        {
            process.Dispose();
        }
    }

    private static Value LaunchResult(int pid) => Value.Object(
        ("text", Value.FromText(pid.ToString(CultureInfo.InvariantCulture))),
        ("number", Value.FromNumber(pid)),
        ("pid", Value.FromNumber(pid)),
        ("found", Value.FromBool(true)));

    // ============ 运行命令 ============

    private static void ExecuteRunCommand(StepContext ctx, StepArgs args)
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

    // ============ 输出日志 ============

    private static void ExecuteLog(StepContext ctx, StepArgs args)
    {
        ctx.EnterIteration();
        string level = args.Text("level").Trim().ToLowerInvariant();
        string text = args.Text("text");
        string source = args.Text("source").Trim();
        if (source.Length == 0) source = ctx.State.Program.Name;

        string path;
        try
        {
            path = AppendLog(source, level, text, ctx);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"写日志失败：{ex.Message}", ex);
        }

        // 运行日志跟随设置里的级别；动作日志文件已经无条件写过了。
        switch (level)
        {
            case "error": AppLog.Error(source, text); break;
            case "warn": AppLog.Warn(source, text); break;
            case "debug": AppLog.Debug(source, text); break;
            default: AppLog.Info(source, text); break;
        }

        ctx.SetOutput("file", Value.FromText(path));
    }

    private static string AppendLog(string source, string level, string text, StepContext ctx)
    {
        string dir = AppPaths.LogsDir;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"action-{DateTime.Now:yyyyMMdd}.log");

        string tag = level switch
        {
            "error" => "ERROR",
            "warn" => "WARN ",
            "debug" => "DEBUG",
            _ => "INFO ",
        };

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string run = AppLog.CurrentRunId is { Length: > 0 } id ? $"[{id}] " : "";
        var sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(run)
          .Append('[').Append(tag).Append("] [")
          .Append(source).Append("] ").AppendLine(lines[0]);
        for (int i = 1; i < lines.Length; i++)
        {
            ctx.EnterIteration();
            sb.Append("    ").AppendLine(lines[i]);
        }

        // 单个文件到上限就滚动（.1、.2 顺延），否则「循环里写日志」能把 logs 撑到几个 GB。
        LogFiles.Roll(path);

        File.AppendAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    // ============ 进程查询 / 结束 ============

    private static void ExecuteProcessQuery(StepContext ctx, StepArgs args)
    {
        Process[] processes = FindExactProcesses(args, out string name);
        try
        {
            var pids = processes.Select(PidOf).Where(id => id > 0).ToList();
            ctx.SetOutput("count", Value.FromNumber(processes.Length));
            ctx.SetOutput("found", Value.FromBool(processes.Length > 0));
            ctx.SetOutput("pids", Value.FromList(pids.Select(id => Value.FromNumber(id))));
            ctx.SetOutput("value", ExactResult(name, processes.Length, pids));
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static void ExecuteKill(StepContext ctx, StepArgs args)
    {
        Process[] processes = FindExactProcesses(args, out string name);
        try
        {
            var pids = processes.Select(PidOf).Where(id => id > 0).ToList();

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
            ctx.SetOutput("value", ExactResult(name, processes.Length, pids));

            if (failures.Count > 0)
            {
                List<string> reasons = failures.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList();
                throw new ActionException(
                    $"结束进程「{name}」有 {reasons.Count} 个没成功：" +
                    string.Join("；", reasons.Take(3)) +
                    (reasons.Count > 3 ? " …" : ""));
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static Process[] FindExactProcesses(StepArgs args, out string name)
    {
        int pid = (int)Math.Round(args.TryGet("pid")?.AsNumber() ?? 0);
        name = (args.TryGet("name")?.AsText() ?? "").Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        if (pid > 0)
        {
            // 精确 PID：名字只用于报错文案；进程已退出时按「0 个」处理（kill 是幂等的）。
            try
            {
                Process target = Process.GetProcessById(pid);
                try { name = target.ProcessName; }
                catch { /* 读不到名字不影响按 PID 操作 */ }
                return new[] { target };
            }
            catch (ArgumentException)
            {
                return Array.Empty<Process>();
            }
        }

        if (name.Length == 0)
            throw ActionErrors.Precondition("进程名为空：按名字操作时必填，或给一个大于 0 的「进程号」");
        return Process.GetProcessesByName(name);
    }

    private static void ExecuteProcessList(StepContext ctx, StepArgs args)
    {
        string name = (args.TryGet("name")?.AsText() ?? "").Trim();
        int pid = (int)Math.Round(args.TryGet("pid")?.AsNumber() ?? 0);
        bool exactMode = pid > 0 || name.Length > 0;
        if (exactMode)
        {
            ExecuteExactList(ctx, args);
            return;
        }

        string filter = (args.TryGet("filter")?.AsText() ?? "").Trim();
        string sort = (args.TryGet("sort")?.AsText() ?? "name").Trim().ToLowerInvariant();
        if (sort.Length == 0) sort = "name";
        if (!Sorts.Contains(sort, StringComparer.Ordinal))
            throw ActionErrors.Precondition(
                $"进程列表的排序只能是 {string.Join(" / ", Sorts)}（当前「{sort}」）");

        int limit = (int)Math.Clamp(Math.Round(args.TryGet("limit")?.AsNumber() ?? 200), 1, 2000);

        var rows = new List<ProcessRow>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                ctx.State.CheckBudget();

                var row = ProcessRow.Of(process);
                if (row == null) continue;
                if (filter.Length > 0
                    && !row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.Pid.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.Ordinal))
                    continue;

                rows.Add(row);
            }
        }

        List<ProcessRow> ordered = OrderRows(rows, sort);
        List<Value> items = ordered.Take(limit).Select(ProcessRowValue).ToList();
        List<int> listedPids = ordered.Take(limit).Select(row => row.Pid).ToList();

        ctx.SetOutput("list", Value.Object(
            ("text", Value.FromText("")),
            ("count", Value.FromNumber(items.Count)),
            ("total", Value.FromNumber(rows.Count)),
            ("items", Value.FromList(items))));
        ctx.SetOutput("count", Value.FromNumber(items.Count));
        ctx.SetOutput("found", Value.FromBool(items.Count > 0));
        ctx.SetOutput("pids", Value.FromList(listedPids.Select(id => Value.FromNumber(id))));
        ctx.SetOutput("value", ExactResult("", items.Count, listedPids));
    }

    private static void ExecuteExactList(StepContext ctx, StepArgs args)
    {
        string sort = (args.TryGet("sort")?.AsText() ?? "name").Trim().ToLowerInvariant();
        if (sort.Length == 0) sort = "name";
        if (!Sorts.Contains(sort, StringComparer.Ordinal))
            throw ActionErrors.Precondition(
                $"进程列表的排序只能是 {string.Join(" / ", Sorts)}（当前「{sort}」）");
        int limit = (int)Math.Clamp(Math.Round(args.TryGet("limit")?.AsNumber() ?? 200), 1, 2000);

        Process[] processes = FindExactProcesses(args, out string name);
        try
        {
            var pids = processes.Select(PidOf).Where(id => id > 0).ToList();
            List<ProcessRow> rows = processes.Select(ProcessRow.Of).Where(row => row != null).Select(row => row!).ToList();
            List<ProcessRow> ordered = OrderRows(rows, sort);
            List<Value> items = ordered.Take(limit).Select(ProcessRowValue).ToList();

            ctx.SetOutput("count", Value.FromNumber(processes.Length));
            ctx.SetOutput("found", Value.FromBool(processes.Length > 0));
            ctx.SetOutput("pids", Value.FromList(pids.Select(id => Value.FromNumber(id))));
            ctx.SetOutput("value", ExactResult(name, processes.Length, pids));
            ctx.SetOutput("list", Value.Object(
                ("text", Value.FromText("")),
                ("count", Value.FromNumber(items.Count)),
                ("total", Value.FromNumber(rows.Count)),
                ("items", Value.FromList(items))));
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static readonly string[] Sorts = { "name", "mem", "pid", "started", "title" };

    private static List<ProcessRow> OrderRows(List<ProcessRow> rows, string sort)
    {
        IEnumerable<ProcessRow> ordered = sort switch
        {
            "mem" => rows.OrderByDescending(row => row.MemBytes).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            "pid" => rows.OrderBy(row => row.Pid),
            "started" => rows.OrderBy(row => row.Started ?? DateTime.MaxValue).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            "title" => rows.OrderBy(row => row.Title, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            _ => rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Pid),
        };
        return ordered.ToList();
    }

    private static Value ProcessRowValue(ProcessRow row) => Value.Object(
        ("pid", Value.FromNumber(row.Pid)),
        ("name", Value.FromText(row.Name)),
        ("mem", Value.FromNumber(row.Mem)),
        ("memBytes", Value.FromNumber(row.MemBytes)),
        ("path", Value.FromText(row.Path)),
        ("title", Value.FromText(row.Title)),
        ("started", Value.FromText(row.Started?.ToString("yyyy-MM-dd HH:mm:ss") ?? "")),
        ("threads", Value.FromNumber(row.Threads)),
        ("handles", Value.FromNumber(row.Handles)));

    private static int PidOf(Process process)
    {
        try { return process.Id; }
        catch { return 0; }
    }

    private static Value ExactResult(string name, int count, List<int> pids) => Value.Object(
        ("text", Value.FromText(name)),
        ("count", Value.FromNumber(count)),
        ("number", Value.FromNumber(count)),
        ("found", Value.FromBool(count > 0)),
        ("pids", Value.FromList(pids.Select(id => Value.FromNumber(id)))));

    private sealed record ProcessRow(
        int Pid, string Name, double Mem, long MemBytes, string Path, string Title,
        DateTime? Started, int Threads, int Handles)
    {
        public static ProcessRow? Of(Process process)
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

            return new ProcessRow(pid, name, Math.Round(bytes / 1024d / 1024d, 1), bytes,
                path, title, started, threads, handles);
        }
    }
}
