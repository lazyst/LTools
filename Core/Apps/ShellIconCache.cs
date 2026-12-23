using System;
using System.IO;

namespace LTools.Core.Apps;

/// <summary>shell 图标请求的对象类型：普通文件 / 目录 / 打包应用（shell:AppsFolder\…）。</summary>
internal enum ShellIconKind
{
    file,
    folder,
    package,
}

/// <summary>
/// 一次 shell 图标提取请求。缓存键由 <see cref="ShellIconCache"/> 统一生成：
/// 文件 = 规范化路径 + 类型 + mtime + size + 请求尺寸；目录 / 打包应用 = 路径 + 类型 + 尺寸（会话级）。
/// </summary>
internal readonly record struct ShellIconQuery(
    string CacheKey,
    string Target,
    ShellIconKind Kind,
    int Size,
    bool Exists);

/// <summary>
/// shell 图标缓存的纯逻辑：查询构造与缓存键计算（可自测，不碰 WPF / shell）。
/// 真正提取由 <c>Views/AppIcons</c> 的后台 STA 队列执行。
/// </summary>
internal static class ShellIconCache
{
    /// <summary>动作磁贴 / 简单动作预览请求的高分辨率尺寸。</summary>
    public const int ActionSize = 256;

    /// <summary>应用选择器列表请求的尺寸（足够 32–48px 行，控制缓存内存）。</summary>
    public const int ListSize = 64;

    public static ShellIconQuery ForAppEntry(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsPackage)
            return ForShellItem(@"shell:AppsFolder\" + (entry.Target ?? "").Trim(), ListSize);

        string target = (entry.Target ?? "").Trim();
        return ForExistingFile(target, ListSize)
               ?? new ShellIconQuery(MissingFileKey(target, ListSize), target, ShellIconKind.file, ListSize, false);
    }

    /// <summary>已存在文件的请求；路径不存在 / 不可读返回 null。</summary>
    public static ShellIconQuery? ForExistingFile(string path, int size)
    {
        try
        {
            string full = NormalizePath(path);
            if (full.Length == 0) return null;
            var info = new FileInfo(full);
            info.Refresh();
            if (!info.Exists) return null;
            return new ShellIconQuery(
                FileKey(full, info.LastWriteTimeUtc.Ticks, info.Length, size),
                full,
                ShellIconKind.file,
                size,
                true);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>已存在目录的请求；路径不存在 / 不可读返回 null。</summary>
    public static ShellIconQuery? ForFolder(string path, int size)
    {
        try
        {
            string full = NormalizePath(path);
            if (full.Length == 0 || !Directory.Exists(full)) return null;
            return new ShellIconQuery(FolderKey(full, size), full, ShellIconKind.folder, size, true);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>shell 命名空间项（如 <c>shell:AppsFolder\包名!应用</c>）的会话级请求。</summary>
    public static ShellIconQuery ForShellItem(string shellPath, int size)
    {
        string target = (shellPath ?? "").Trim();
        return new ShellIconQuery(PackageKey(target, size), target, ShellIconKind.package, size, true);
    }

    /// <summary>文件缓存键：路径 + 类型 + 修改时间 + 大小 + 请求尺寸；文件更新后 key 自动变化。</summary>
    public static string FileKey(string path, long mtimeUtcTicks, long length, int size) =>
        $"file|{NormalizePath(path).ToUpperInvariant()}|{mtimeUtcTicks}|{length}|{size}";

    /// <summary>目录缓存键：目录不做文件级负缓存，按路径 + 请求尺寸（会话级）。</summary>
    public static string FolderKey(string path, int size) =>
        $"folder|{NormalizePath(path).ToUpperInvariant()}|{size}";

    /// <summary>打包应用 / shell 命名空间缓存键：按 shell 路径 + 请求尺寸（会话级）。</summary>
    public static string PackageKey(string shellPath, int size) =>
        $"package|{(shellPath ?? "").Trim().ToUpperInvariant()}|{size}";

    /// <summary>不存在文件的负缓存键（让失败也按路径 / 尺寸记住，避免每次都排进 shell 队列）。</summary>
    public static string MissingFileKey(string path, int size) =>
        $"file-missing|{(path ?? "").Trim().Trim('"').Replace('/', '\\').ToUpperInvariant()}|{size}";

    /// <summary>路径规范形式：绝对路径、去末尾分隔符（盘符根保留）、盘符大写。不统一大小写，显示仍用原值。</summary>
    public static string NormalizePath(string path)
    {
        string raw = (path ?? "").Trim().Trim('"');
        if (raw.Length == 0) return "";
        try
        {
            string full = Path.GetFullPath(raw);
            if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
                full = char.ToUpperInvariant(full[0]) + full[1..];

            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }
        catch
        {
            return raw;
        }
    }
}
