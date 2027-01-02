using System;
using System.IO;
using System.Text.Json.Serialization;

namespace LTools.Core.Apps;

/// <summary>应用怎么启动：直接跑 exe，还是交给 shell 打开一个包（UWP / 商店应用）。</summary>
public enum AppKind
{
    /// <summary><see cref="AppEntry.Target"/> 是 exe 的绝对路径。</summary>
    executable,

    /// <summary><see cref="AppEntry.Target"/> 是 AUMID（<c>包名!应用</c>）；规范启动目标见 <see cref="AppEntry.LaunchTarget"/>。</summary>
    package,
}

/// <summary>
/// 一个能启动的应用：显示名 + 启动目标。
/// </summary>
/// <remarks>
/// 这是缓存文件里的形状，也是选择器列表的数据源；名字相同、目标不同的条目各自一行
/// （例如 PowerShell 与 PowerShell (x86) 是两个 exe）。
/// <see cref="Compact"/> / <see cref="Initials"/> / <see cref="ExeName"/> 是搜索用的派生串，
/// 不落盘，读回来由 <see cref="AppCatalog.Prepare"/> 重新算。
/// </remarks>
public sealed class AppEntry
{
    public string Name { get; set; } = "";

    /// <summary>缓存 / 扫描原值：exe 绝对路径，或包的 AUMID。启动请统一取 <see cref="LaunchTarget"/>。</summary>
    public string Target { get; set; } = "";

    public AppKind Kind { get; set; }

    /// <summary>从哪收到的：<c>appsFolder</c> / <c>desktop</c> / <c>appPaths</c>（同目标去重时按这个挑名字）。</summary>
    public string Source { get; set; } = "";

    [JsonIgnore]
    public string Compact { get; set; } = "";

    [JsonIgnore]
    public string Initials { get; set; } = "";

    /// <summary>exe 文件名（不含扩展名、小写）；包应用为空。</summary>
    [JsonIgnore]
    public string ExeName { get; set; } = "";

    /// <summary>启动目标是不是 <c>shell:AppsFolder\…</c> 形式的包。</summary>
    [JsonIgnore]
    public bool IsPackage => Kind == AppKind.package;

    /// <summary>
    /// 规范启动目标，可直接交给 <c>app</c> 的 <c>launch</c> 操作：exe 绝对路径，
    /// 或商店 / 打包应用的 <c>shell:AppsFolder\AUMID</c>。选择器写回、AI 应用目录查询、
    /// 最近使用与去重键、图标查询都只认这一处派生结果。
    /// </summary>
    [JsonIgnore]
    public string LaunchTarget
    {
        get
        {
            string target = (Target ?? "").Trim();
            if (Kind != AppKind.package || target.Length == 0) return target;
            return @"shell:AppsFolder\" + target;
        }
    }

    /// <summary>界面上给这一行当副标题：文件名 + 目录（比一整条长路径先露出文件名）。</summary>
    [JsonIgnore]
    public string Detail
    {
        get
        {
            if (Kind == AppKind.package) return "商店 / 打包应用";
            try
            {
                string? dir = Path.GetDirectoryName(Target);
                return dir == null ? Target : $"{Path.GetFileName(Target)} · {dir}";
            }
            catch
            {
                return Target;
            }
        }
    }
}

/// <summary>扫描阶段收到的一条候选（还没去重 / 过滤 / 算搜索串）。</summary>
internal sealed record AppCandidate(string Name, string Target, string Source);
