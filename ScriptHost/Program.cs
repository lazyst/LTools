using System.IO;

namespace LTools.ScriptHost;

/// <summary>
/// 普通权限脚本宿主：asInvoker，只做一件事——按父进程的请求编译并运行一段 C# 脚本，
/// 或者运行一个命令（script.dotnet 用）。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            HostOptions? options = HostOptions.Parse(args);
            if (options == null) return 2;

            using var connection = new HostConnection(options.Pipe);
            return new HostRunner(connection, options.Token).Run();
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
}

/// <summary>命令行参数：管道名与令牌由父进程生成。</summary>
internal sealed class HostOptions
{
    public required string Pipe { get; init; }

    public required string Token { get; init; }

    public static HostOptions? Parse(string[] args)
    {
        string? pipe = null;
        string? token = null;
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
                case "--parent":
                    i++;
                    break;
            }
        }

        return string.IsNullOrWhiteSpace(pipe) || string.IsNullOrWhiteSpace(token)
            ? null
            : new HostOptions { Pipe = pipe, Token = token };
    }
}
