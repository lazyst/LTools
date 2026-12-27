using System.IO;
using System.Text.Json;

namespace LTools.Core.Share;

/// <summary>未完成接收的元数据（<c>.partial/&lt;id&gt;.json</c>），页面据此显示未完成项。</summary>
internal sealed class SharePartialMeta
{
    public string? Name { get; set; }
    public long Size { get; set; }
    public string? ClientId { get; set; }
    public string? FromName { get; set; }
}

/// <summary>磁盘上不属于可续传未完成传输的残留分片（无 meta / 无 part / 无主 meta / 坏 meta）。</summary>
internal sealed class ShareDiskResidual
{
    public string UploadId { get; init; } = "";
    public string Name { get; init; } = "";
    public long PartBytes { get; init; }
    public long TotalBytes { get; init; }
    public string FromName { get; init; } = "";
    public SharePartialMeta? Meta { get; init; }
    public string PartPath { get; init; } = "";
    public string MetaPath { get; init; } = "";
    public string PartialDir { get; init; } = "";
}

/// <summary>
/// `.partial/` 临时分片与元数据的统一读写口径：服务端协议与主机传输卡的磁盘残留扫描/删除共用。
/// </summary>
internal static class SharePartials
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static SharePartialMeta? ReadMeta(string partialDir, string id)
    {
        try
        {
            string path = Path.Combine(partialDir, id + ".json");
            return File.Exists(path)
                ? JsonSerializer.Deserialize<SharePartialMeta>(File.ReadAllText(path), Json)
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>删除一个未完成接收的 .part 与 .json（任一步失败都报告），并在目录为空时删掉 .partial。</summary>
    public static ShareFileCleanupResult DeleteFiles(string partPath, string metaPath, string partialDir)
    {
        var errors = new List<string>();
        DeleteOneFile(partPath, errors);
        DeleteOneFile(metaPath, errors);
        ShareStore.TryDeleteEmptyDirectory(partialDir);
        return errors.Count == 0
            ? ShareFileCleanupResult.Success
            : ShareFileCleanupResult.Failed(string.Join("；", errors));
    }

    /// <summary>
    /// 扫描 `.partial/` 里所有无法作为连接端「未完成传输」续传的残留分片：
    /// `.part` + 可读且带 ClientId 的 `.json` 属于可续传未完成项，不列为磁盘残留；
    /// 无 `.json` 的孤儿 `.part`、无 `.part` 的孤立 `.json`、无 ClientId 的旧 meta、坏 meta 均列为残留。
    /// </summary>
    public static IReadOnlyList<ShareDiskResidual> ScanResiduals(string partialDir)
    {
        var result = new List<ShareDiskResidual>();
        if (string.IsNullOrWhiteSpace(partialDir) || !Directory.Exists(partialDir)) return result;

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string path in Directory.EnumerateFiles(partialDir))
            {
                string name = Path.GetFileName(path);
                if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                {
                    string id = name[..^5];
                    if (id.Length > 0) ids.Add(id);
                }
                else if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    string id = name[..^5];
                    if (id.Length > 0) ids.Add(id);
                }
            }
        }
        catch
        {
            return result;
        }

        foreach (string id in ids.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            string partPath = Path.Combine(partialDir, id + ".part");
            string metaPath = Path.Combine(partialDir, id + ".json");
            bool hasPart = File.Exists(partPath);
            bool hasMeta = File.Exists(metaPath);
            SharePartialMeta? meta = hasMeta ? ReadMeta(partialDir, id) : null;
            // 与 GET /api/upload/pending 同口径：有 part 且 meta 可读带 ClientId 是连接端可续传未完成项。
            if (hasPart && meta != null && !string.IsNullOrEmpty(meta.ClientId)) continue;

            long partBytes = 0;
            if (hasPart)
            {
                try { partBytes = new FileInfo(partPath).Length; } catch { partBytes = 0; }
            }
            long total = meta != null && meta.Size > 0 ? meta.Size : 0;
            string name = meta != null && !string.IsNullOrWhiteSpace(meta.Name) ? meta.Name! : id;
            result.Add(new ShareDiskResidual
            {
                UploadId = id,
                Name = name,
                PartBytes = partBytes,
                TotalBytes = total,
                FromName = meta?.FromName ?? "",
                Meta = meta,
                PartPath = partPath,
                MetaPath = metaPath,
                PartialDir = partialDir,
            });
        }
        return result;
    }

    private static void DeleteOneFile(string path, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (FileNotFoundException)
        {
            // 已经不存在视为删除成功。
        }
        catch (DirectoryNotFoundException)
        {
            // 已经不存在视为删除成功。
        }
        catch (Exception ex)
        {
            errors.Add(Path.GetFileName(path) + "：" + ex.Message);
        }
    }
}
