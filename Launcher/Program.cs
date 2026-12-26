using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LTools.Launcher;

/// <summary>
/// 数据根根部的入口启动器：只负责拉起 <c>app\LTools.exe</c>，原样转发命令行参数并透传退出码。
/// 与主程序共用同一份 requireAdministrator 清单：外层已经提权，内层子进程不会再弹一次 UAC。
/// </summary>
internal static class Program
{
    private const string AppRelativeDir = "app";
    private const string MainExeName = "LTools.exe";
    private const int MissingAppExitCode = 2;
    private const int LaunchFailedExitCode = 1;
    private const uint MbIconError = 0x00000010;

    [STAThread]
    private static int Main(string[] args)
    {
        string appDir = Path.Combine(AppContext.BaseDirectory, AppRelativeDir);
        string mainExe = Path.Combine(appDir, MainExeName);
        if (!File.Exists(mainExe))
        {
            return Fail(
                $"找不到 LTools 主程序：\n{mainExe}\n\n" +
                $"请确认发布包解压完整：根部的 {MainExeName} 是启动器，{AppRelativeDir}\\ 目录里应有完整主程序。",
                MissingAppExitCode);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = mainExe,
            UseShellExecute = false,
            WorkingDirectory = appDir,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using Process? child = Process.Start(startInfo);
            if (child == null)
                return Fail($"无法启动 LTools 主程序：\n{mainExe}", LaunchFailedExitCode);

            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Exception ex)
        {
            return Fail($"无法启动 LTools 主程序：\n{mainExe}\n\n{ex.Message}", LaunchFailedExitCode);
        }
    }

    /// <summary>错误提示：标准错误被重定向时写到 stderr（脚本 / 自测可见），否则弹系统错误框。</summary>
    private static int Fail(string message, int exitCode)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                Console.Error.WriteLine(message);
                return exitCode;
            }
        }
        catch
        {
            // 没有标准错误句柄：落到下面的错误框。
        }

        MessageBoxW(IntPtr.Zero, message, "LTools", MbIconError);
        return exitCode;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
