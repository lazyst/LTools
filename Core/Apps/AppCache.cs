using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LTools.Core.Apps;

/// <summary>
/// 应用目录的磁盘缓存（<c>cache/apps.json</c>）：只为了「打开选择器不用每次等扫描」。
/// 丢了不影响功能，下次重扫；格式变了就换 <see cref="Version"/> 让旧缓存自然失效。
/// </summary>
internal static class AppCache
{
    private const int Version = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false,
    };

    /// <summary>读缓存；没有 / 版本不对 / 读坏了都返回 null（不抛）。</summary>
    public static (IReadOnlyList<AppEntry> Apps, DateTime ScannedAtUtc)? Read(string? path = null)
    {
        try
        {
            path ??= FilePath;
            if (!File.Exists(path)) return null;

            AppCacheFile? file = JsonSerializer.Deserialize<AppCacheFile>(File.ReadAllText(path), Options);
            if (file == null || file.Version != Version || file.Apps == null || file.Apps.Count == 0)
                return null;

            foreach (AppEntry entry in file.Apps) AppCatalog.Prepare(entry);
            return (file.Apps, file.ScannedAtUtc);
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"读应用缓存失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>写缓存（先写临时文件再换名，读的时候不会读到半截 JSON）。</summary>
    public static void Write(IReadOnlyList<AppEntry> apps, string? path = null)
    {
        try
        {
            path ??= FilePath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var file = new AppCacheFile
            {
                Version = Version,
                ScannedAtUtc = DateTime.UtcNow,
                Apps = new List<AppEntry>(apps),
            };

            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(file, Options));
            File.Move(temp, path, true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"写应用缓存失败：{ex.Message}");
        }
    }

    private static string FilePath => Path.Combine(AppPaths.CacheDir, "apps.json");
}

internal sealed class AppCacheFile
{
    public int Version { get; set; }
    public DateTime ScannedAtUtc { get; set; }
    public List<AppEntry> Apps { get; set; } = new();
}
