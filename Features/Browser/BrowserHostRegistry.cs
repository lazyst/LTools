using System.Diagnostics;
using System.Text.Json.Nodes;
using LTools.Core;

namespace LTools.Features.Browser;

/// <summary>一个已启动的 BrowserHost（由浏览器通过 Native Messaging 拉起）。</summary>
internal sealed record BrowserHostInfo(
    int Pid,
    string Pipe,
    string Token,
    string Browser,
    string Profile,
    string HostVersion,
    string ExtensionVersion,
    long Started);

/// <summary>
/// 扫描数据根下 <c>browser/hosts/*.json</c>，找出还活着的 BrowserHost。
/// </summary>
internal static class BrowserHostRegistry
{
    public static IReadOnlyList<BrowserHostInfo> Scan() => Scan(null);

    /// <summary>扫描指定目录；<paramref name="dir"/> 为空时用当前数据根。</summary>
    public static IReadOnlyList<BrowserHostInfo> Scan(string? dir)
    {
        dir ??= AppPaths.BrowserHostsDir;
        if (!Directory.Exists(dir)) return Array.Empty<BrowserHostInfo>();

        var found = new List<BrowserHostInfo>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            BrowserHostInfo? info = Read(file);
            if (info == null) continue;

            if (!IsAlive(info.Pid))
            {
                TryDelete(file);
                continue;
            }

            found.Add(info);
        }

        return found
            .OrderByDescending(item => item.Started)
            .ToArray();
    }

    /// <summary>按默认浏览器挑一个；auto 取最近启动的。</summary>
    public static BrowserHostInfo? Pick(string? defaultBrowser, string? dir = null)
    {
        IReadOnlyList<BrowserHostInfo> hosts = Scan(dir);
        if (hosts.Count == 0) return null;

        string wanted = (defaultBrowser ?? "").Trim();
        if (wanted.Length == 0 || string.Equals(wanted, "auto", StringComparison.OrdinalIgnoreCase))
            return hosts[0];

        return hosts.FirstOrDefault(host =>
                   string.Equals(host.Browser, wanted, StringComparison.OrdinalIgnoreCase))
               ?? hosts[0];
    }

    private static BrowserHostInfo? Read(string file)
    {
        try
        {
            JsonNode? node = JsonNode.Parse(File.ReadAllText(file));
            if (node is not JsonObject item) return null;

            int pid = item["pid"]?.GetValue<int>() ?? 0;
            string pipe = item["pipe"]?.GetValue<string>() ?? "";
            string token = item["token"]?.GetValue<string>() ?? "";
            if (pid <= 0 || pipe.Length == 0 || token.Length == 0) return null;

            return new BrowserHostInfo(
                pid,
                pipe,
                token,
                item["browser"]?.GetValue<string>() ?? "chrome",
                item["profile"]?.GetValue<string>() ?? "default",
                item["version"]?.GetValue<string>() ?? "",
                item["extension"]?.GetValue<string>() ?? "",
                item["started"]?.GetValue<long>() ?? 0);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { /* 正被别的进程清理 */ }
    }
}
