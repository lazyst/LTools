using System.IO;
using System.Runtime.InteropServices;

namespace LTools.ScriptHost;

/// <summary>
/// 普通权限脚本宿主：asInvoker，只做一件事——按父进程的请求编译并运行一段 C# 脚本，
/// 或者运行一个命令（script.dotnet 用）。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        // 进程入口第一件事：WPF（PresentationCore）加载前设为 PerMonitorV2（Debug 剥清单时也生效）。
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
        catch { /* pre-1703 系统无此导出，保持默认 */ }

        try
        {
            HostOptions? options = HostOptions.Parse(args);
            if (options == null) return 2;

            if (options.ParentPid is int parent) ParentWatchdog.Start(parent);
            int code;
            using (var connection = new HostConnection(options.Pipe))
                code = new HostRunner(connection, options.Token).Run();

            // 脚本可能留下前台线程；空闲退出 / shutdown 必须强制结束进程，不能卡在 CLR 等待线程上。
            Environment.Exit(code);
            return code;
        }
        catch (Exception ex)
        {
            // 宿主是 WinExe，没有控制台；启动/连接失败留一份现场，父进程侧的错误才有得查。
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "LTools");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "script-host-error.log"), ex.ToString());
            }
            catch
            {
                // 日志都写不出来就只能靠父进程的报错了。
            }

            return 1;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}

/// <summary>命令行参数：管道名与令牌由父进程生成。</summary>
internal sealed class HostOptions
{
    public required string Pipe { get; init; }

    public required string Token { get; init; }

    /// <summary>父进程 PID：Job Object 不可用时用它兜底，父进程没了就退出。</summary>
    public int? ParentPid { get; init; }

    public static HostOptions? Parse(string[] args)
    {
        string? pipe = null;
        string? token = null;
        int? parent = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pipe" when i + 1 < args.Length:
                    pipe = args[++i];
                    break;
                case "--token" when i + 1 < args.Length:
                    token = args[++i];
                    break;
                case "--parent" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int pid) && pid > 0) parent = pid;
                    break;
            }
        }

        return string.IsNullOrWhiteSpace(pipe) || string.IsNullOrWhiteSpace(token)
            ? null
            : new HostOptions { Pipe = pipe, Token = token, ParentPid = parent };
    }
}

/// <summary>
/// 父进程看门狗：Job Object 建不起来时（例如 LTools 已经在别的 Job 里），
/// 宿主仍要保证父进程退出后自己跟着退出，不能留下跑着脚本的孤儿。
/// </summary>
internal static class ParentWatchdog
{
    public static void Start(int parentPid)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(1_000);
                if (!IsAlive(parentPid)) Environment.Exit(0);
            }
        })
        {
            IsBackground = true,
            Name = "ScriptHost parent watchdog",
        };
        thread.Start();
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            // 拿不到状态（权限 / 进程正在退出）：先不当成死亡，避免误杀。
            return true;
        }
    }
}
