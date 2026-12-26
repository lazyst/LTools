using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Features.Browser;

namespace LTools.BrowserHost;

/// <summary>
/// Native Messaging host：浏览器启动它，它再开一条命名管道给 LTools。
/// </summary>
/// <remarks>
/// <para>
/// 方向是固定的一条：扩展 → Host（stdin）→ 管道 → LTools；LTools → 管道 → Host（stdout）→ 扩展。
/// Host 只做转发与发现文件，不解析业务命令；<c>auth</c> 是唯一在 Host 内处理的帧。
/// </para>
/// <para>
/// 生命周期跟着扩展的 native port：stdin 读到 EOF（浏览器关闭 / 扩展停用 / 扩展重载）就退出。
/// 管道可以重连（LTools 重启后重新接上），发现文件在退出时删除。
/// </para>
/// </remarks>
internal static class Program
{
    private static async Task<int> Main()
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        var io = new HostIo(stdout);

        JsonNode? first;
        try
        {
            first = await BrowserFrames.ReadAsync(stdin, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log("读取握手失败：" + ex.Message);
            return 2;
        }

        if (first is not JsonObject hello || hello["method"]?.GetValue<string>() != "hello")
        {
            Log("第一帧不是 hello，退出");
            return 2;
        }

        string browser = Text(hello, "browser", "chrome");
        string profile = Text(hello, "profile", "default");
        string extension = Text(hello, "version", "");

        string dataRoot = ResolveDataRoot();
        using var host = new BridgeHost(dataRoot, browser, profile, extension, io);
        host.Start();

        try
        {
            while (true)
            {
                JsonNode? frame = await BrowserFrames.ReadAsync(stdin, CancellationToken.None);
                if (frame == null) break;
                host.ForwardFromExtension(frame);
            }
        }
        catch (Exception ex)
        {
            Log("转发扩展消息失败：" + ex.Message);
        }

        host.Stop();
        return 0;
    }

    private static string Text(JsonObject node, string key, string fallback) =>
        node["params"]?[key]?.GetValue<string>() is { Length: > 0 } value ? value : fallback;

    /// <summary>
    /// 数据根：安装器把 LTools 的数据根写进 exe 同目录的 <c>browser-host.json</c>；
    /// 没有就按 <see cref="AppPaths.DataRoot"/> 的布局规则解析（发布布局 = app/ 的上级；开发 / 调试 = exe 目录）。
    /// </summary>
    private static string ResolveDataRoot()
    {
        string exeDir = AppContext.BaseDirectory;
        try
        {
            string config = Path.Combine(exeDir, BrowserProtocol.HostConfigFile);
            if (File.Exists(config))
            {
                string? root = JsonNode.Parse(File.ReadAllText(config))?["dataRoot"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(root)) return root;
            }
        }
        catch
        {
            // 坏配置按没有处理，别让 Host 起不来。
        }

        return AppPaths.DataRoot;
    }

    private static void Log(string message)
    {
        try { Console.Error.WriteLine("[LTools.BrowserHost] " + message); } catch { /* 没有 stderr */ }
    }
}
