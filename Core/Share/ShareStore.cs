using System.IO;
using System.Text;
using System.Text.Json;

namespace LTools.Core.Share;

/// <summary>
/// 共享区落盘：<c>items.json</c>（本机发送的清单）+ <c>files/</c>（剪贴板 / 截图落盘）
/// + <c>received.json</c>（接收的文件清单，记来源临时昵称）+ 接收目录（可换成别处，见 <see cref="UseInbox"/>）。
/// </summary>
/// <remarks>
/// <para>
/// **发送不复制文件**：清单只记绝对路径，大文件加进来是瞬间的，跨盘也一样。
/// 代价是原文件移动 / 删除 / 改名后那一项失效（界面标「已失效」，下载 404）。
/// </para>
/// <para>
/// **接收目录只暴露清单里的文件**：<c>received.json</c> 记 name / size / mtime / dir /
/// 来源 client + 临时昵称 / receivedAt；目录里的其它文件（自定义目录里原有的文件）对方看不到也列不出。
/// 清单第一次建立时会把默认 <c>inbox/</c> 里既有文件收成「未知连接端」（升级不丢已有接收文件）。
/// </para>
/// <para>
/// 读清单失败按空表继续（坏文件不挡程序启动）；写清单先写 <c>.tmp</c> 再替换。
/// 所有公开方法内部加锁，供 Kestrel 请求线程与 UI 线程共用。
/// </para>
/// </remarks>
internal sealed class ShareStore
{
    private static ShareStore? _default;

    /// <summary>数据根下的默认实例（窗口与服务共用）。</summary>
    public static ShareStore Default => _default ??= new ShareStore(AppPaths.ShareDir);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly Dictionary<string, string> Mimes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".svg"] = "image/svg+xml",
        [".txt"] = "text/plain; charset=utf-8",
        [".md"] = "text/markdown; charset=utf-8",
        [".json"] = "application/json",
        [".csv"] = "text/csv; charset=utf-8",
        [".pdf"] = "application/pdf",
        [".zip"] = "application/zip",
        [".7z"] = "application/x-7z-compressed",
        [".rar"] = "application/vnd.rar",
        [".mp4"] = "video/mp4",
        [".mkv"] = "video/x-matroska",
        [".mov"] = "video/quicktime",
        [".webm"] = "video/webm",
        [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav",
        [".flac"] = "audio/flac",
        [".m4a"] = "audio/mp4",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".exe"] = "application/octet-stream",
    };

    private readonly object _gate = new();
    private List<ShareItem>? _items;
    private List<ShareReceivedEntry>? _received;

    public ShareStore(string root)
    {
        Root = Path.GetFullPath(root);
        FilesDir = Path.Combine(Root, "files");
        InboxDir = DefaultInboxDir;
        ItemsPath = Path.Combine(Root, "items.json");
        ReceivedPath = Path.Combine(Root, "received.json");
    }

    public string Root { get; }
    public string ItemsPath { get; }
    public string ReceivedPath { get; }
    public string FilesDir { get; }

    /// <summary>默认接收目录：<c>&lt;数据根&gt;/share/inbox</c>。</summary>
    public string DefaultInboxDir => Path.Combine(Root, "inbox");

    /// <summary>接收的内容存哪（配置里可改，空 = 默认）。</summary>
    public string InboxDir { get; private set; }

    public string PartialDir => Path.Combine(InboxDir, ".partial");

    /// <summary>
    /// 换接收目录（<c>Share.InboxDir</c>）：空 = 回到默认；相对路径 / 非法路径退回默认。
    /// </summary>
    /// <remarks>
    /// 只列 / 暴露 <c>received.json</c> 里登记在当前目录下的文件；换到别处时，
    /// 那个目录里原有的其它文件既不会出现也下载不到。
    /// </remarks>
    public void UseInbox(string? dir)
    {
        InboxDir = DefaultInboxDir;
        if (string.IsNullOrWhiteSpace(dir)) return;

        try
        {
            InboxDir = Path.GetFullPath(dir.Trim());
        }
        catch
        {
            InboxDir = DefaultInboxDir;
        }
    }

    /// <summary>
    /// 这个目录能不能当接收目录（能不能建出来、能不能写）。能就返回 <c>null</c>，否则返回原因。
    /// </summary>
    /// <remarks>
    /// 选目录时先探一次，别等对方发文件过来才在浏览器上看到 500；探针是个临时小文件，写完就删。
    /// </remarks>
    public static string? CheckInboxDir(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);

            string probe = Path.Combine(dir, ".ltools-write-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public void EnsureLayout()
    {
        Directory.CreateDirectory(FilesDir);
        Directory.CreateDirectory(InboxDir);
    }

    /// <summary>只在真正开始接收分片时创建临时分片目录。</summary>
    public void EnsurePartialDir() => Directory.CreateDirectory(PartialDir);

    /// <summary>分片目录为空时删除它；不删接收目录本身，也不碰非空目录。</summary>
    public bool TryDeleteEmptyPartialDir() => TryDeleteEmptyDirectory(PartialDir);

    /// <summary>只删除空目录（非递归）；目录不存在、非空或删除失败都安静返回 false。</summary>
    public static bool TryDeleteEmptyDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            if (!Directory.Exists(dir)) return false;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return false;
            Directory.Delete(dir, recursive: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ============ 本机发送的清单 ============

    public IReadOnlyList<ShareItem> Items()
    {
        lock (_gate) return LoadLocked().ToList();
    }

    public ShareItem? Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_gate) return LoadLocked().FirstOrDefault(i => i.Id == id);
    }

    /// <summary>加一条（默认原地引用）。文件必须存在。</summary>
    public ShareItem AddPath(string path, bool copied = false)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("要共享的文件不存在", path);
        var info = new FileInfo(path);

        lock (_gate)
        {
            var items = LoadLocked();
            var item = new ShareItem
            {
                Id = NewItemId(items),
                Name = UniqueDisplayName(items, info.Name),
                Path = path,
                Size = info.Length,
                Mime = MimeFor(info.Name),
                AddedAt = DateTime.Now,
                Copied = copied,
            };
            items.Add(item);
            SaveLocked(items);
            return item;
        }
    }

    /// <summary>移除一条；<see cref="ShareItem.Copied"/> 时连文件一起删，否则不碰原文件。</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            var items = LoadLocked();
            int index = items.FindIndex(i => i.Id == id);
            if (index < 0) return false;

            var item = items[index];
            items.RemoveAt(index);
            SaveLocked(items);
            if (item.Copied) TryDelete(item.Path);
            return true;
        }
    }

    /// <summary>把一段文字写进 <c>files/</c> 并加清单（剪贴板文字、自己生成的文本）。</summary>
    public ShareItem AddText(string text, string? name = null)
    {
        EnsureLayout();
        string fileName = SafeName(name ?? $"文字 {Stamp()}.txt");
        if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) fileName += ".txt";
        string path = UniquePath(FilesDir, fileName);
        File.WriteAllText(path, text ?? "", new UTF8Encoding(false));
        return AddPath(path, copied: true);
    }

    // ============ 接收目录（清单即真相） ============

    /// <summary>
    /// 对方发来的文字：写进接收目录并记清单（**不进**本机发送的清单）。
    /// </summary>
    public string AddInboxText(string text, string? name = null, string? fromClientId = null, string? fromName = null)
    {
        lock (_gate)
        {
            EnsureLayout();
            string dirKey = ReceivedDirKey(InboxDir);
            string fileName = SafeName(name ?? $"文字 {Stamp()}.txt");
            if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) fileName += ".txt";
            string path = UniqueInboxPathLocked(fileName, dirKey, out _);

            File.WriteAllText(path, text ?? "", new UTF8Encoding(false));
            var info = new FileInfo(path);
            RecordReceivedLocked(fileName: Path.GetFileName(path), info.Length, info.LastWriteTime,
                dirKey, fromClientId, fromName, DateTime.Now);
            return path;
        }
    }

    /// <summary>
    /// 把一个收完的分片移进接收目录并记清单（重名自动加 <c> (2)</c>）。
    /// 返回落盘后的完整路径。
    /// </summary>
    public string CommitInboxFile(string partialPath, string name, string? fromClientId, string? fromName)
    {
        lock (_gate)
        {
            EnsureLayout();
            string dirKey = ReceivedDirKey(InboxDir);
            string path = UniqueInboxPathLocked(SafeName(name), dirKey, out string finalName);
            File.Move(partialPath, path);
            try
            {
                var info = new FileInfo(path);
                RecordReceivedLocked(finalName, info.Length, info.LastWriteTime, dirKey,
                    fromClientId, fromName, DateTime.Now);
            }
            catch
            {
                // 清单登记失败：尽量把文件移回 .part，不把未登记文件留在接收目录冒充完整文件。
                try
                {
                    if (File.Exists(path) && !File.Exists(partialPath))
                        File.Move(path, partialPath);
                }
                catch { /* 回滚失败交给上层返回失败；文件未登记，不会出现在清单 */ }
                throw;
            }
            return path;
        }
    }

    /// <summary>
    /// 「接收目录」下**清单里登记、且文件还在**的条目，按接收时间倒序。
    /// 目录里的其它文件不列出，也不能通过下载路由访问。
    /// </summary>
    public IReadOnlyList<ShareInboxFile> Inbox()
    {
        lock (_gate)
        {
            EnsureLayout();
            var received = LoadReceivedLocked();
            string dirKey = ReceivedDirKey(InboxDir);
            var result = new List<ShareInboxFile>();
            foreach (ShareReceivedEntry entry in received)
            {
                if (!IsPlainName(entry.Name)) continue;
                if (!DirEquals(entry.Dir, dirKey)) continue;
                string path = Path.Combine(InboxDir, entry.Name);
                if (!File.Exists(path)) continue;

                result.Add(new ShareInboxFile(
                    entry.Name, entry.Size, entry.Mtime, MimeFor(entry.Name),
                    string.IsNullOrWhiteSpace(entry.FromName) ? ShareOptions.FallbackPeerName : entry.FromName,
                    entry.FromClientId ?? "",
                    entry.ReceivedAt));
            }

            return result
                .OrderByDescending(f => f.ReceivedAt ?? f.Modified)
                .ThenByDescending(f => f.Modified)
                .ToList();
        }
    }

    /// <summary>当前目录的清单里有没有这个名字（下载边界用）。</summary>
    public bool HasInboxFile(string name)
    {
        if (!IsPlainName(name)) return false;
        lock (_gate)
        {
            string dirKey = ReceivedDirKey(InboxDir);
            return LoadReceivedLocked().Any(e => DirEquals(e.Dir, dirKey)
                && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>在接收目录里找一个不重名的位置（同时避开清单里已有的名字）。</summary>
    public string UniqueInboxPath(string name)
    {
        lock (_gate)
        {
            EnsureLayout();
            string dirKey = ReceivedDirKey(InboxDir);
            return UniqueInboxPathLocked(SafeName(name), dirKey, out _);
        }
    }

    /// <summary>只删清单里的文件（文件名不合法 / 不在清单里 / 文件不在都返回 false）。</summary>
    public bool RemoveInbox(string name)
    {
        if (!IsPlainName(name)) return false;
        lock (_gate)
        {
            EnsureLayout();
            string dirKey = ReceivedDirKey(InboxDir);
            var received = LoadReceivedLocked();
            int index = received.FindIndex(e => DirEquals(e.Dir, dirKey)
                && string.Equals(e.Name, name, StringComparison.Ordinal));
            if (index < 0) return false;

            string path = Path.Combine(InboxDir, received[index].Name);
            bool existed = File.Exists(path);
            try
            {
                if (existed) File.Delete(path);
            }
            catch
            {
                return false;
            }

            received.RemoveAt(index);
            SaveReceivedLocked(received);
            return existed;
        }
    }

    /// <summary>未完成分片用的临时文件路径。</summary>
    public string PartialPath(string uploadId) => Path.Combine(PartialDir, SafeName(uploadId) + ".part");

    // ============ 清单读写（内部） ============

    private sealed class ShareReceivedEntry
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public DateTime Mtime { get; set; }
        public string Dir { get; set; } = "";
        public string FromClientId { get; set; } = "";
        public string FromName { get; set; } = ShareOptions.FallbackPeerName;
        public DateTime ReceivedAt { get; set; }
    }

    private List<ShareReceivedEntry> LoadReceivedLocked()
    {
        if (_received != null) return _received;

        if (File.Exists(ReceivedPath))
        {
            try
            {
                _received = JsonSerializer.Deserialize<List<ShareReceivedEntry>>(
                    File.ReadAllText(ReceivedPath), Json) ?? new List<ShareReceivedEntry>();
            }
            catch
            {
                _received = new List<ShareReceivedEntry>();   // 坏了不暴露目录里的任何东西
            }
            return _received;
        }

        // 第一次建清单：只把默认 inbox/ 既有文件收成「未知连接端」（升级不丢已有接收文件）。
        // 自定义目录（配置里换过去的）第一次建清单时**不扫**：那目录里的原有文件不该暴露给浏览器。
        _received = new List<ShareReceivedEntry>();
        string defaultDirKey = ReceivedDirKey(DefaultInboxDir);
        try
        {
            if (Directory.Exists(DefaultInboxDir))
            {
                foreach (string path in Directory.EnumerateFiles(DefaultInboxDir))
                {
                    string fileName = Path.GetFileName(path);
                    if (!IsPlainName(fileName)) continue;
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    _received.Add(new ShareReceivedEntry
                    {
                        Name = fileName,
                        Size = info.Length,
                        Mtime = info.LastWriteTime,
                        Dir = defaultDirKey,
                        FromClientId = "",
                        FromName = ShareOptions.FallbackPeerName,
                        ReceivedAt = info.LastWriteTime,
                    });
                }
            }

            SaveReceivedLocked(_received);
        }
        catch
        {
            // 建清单失败按空表继续，不能挡住启动
        }

        return _received;
    }

    private void SaveReceivedLocked(List<ShareReceivedEntry> received)
    {
        Directory.CreateDirectory(Root);
        AtomicFile.WriteJson(ReceivedPath, received, Json);
    }

    private void RecordReceivedLocked(string fileName, long size, DateTime modified, string dirKey,
        string? fromClientId, string? fromName, DateTime receivedAt)
    {
        var received = LoadReceivedLocked();
        received.Add(new ShareReceivedEntry
        {
            Name = fileName,
            Size = size,
            Mtime = modified,
            Dir = dirKey,
            FromClientId = SharePeerRegistry.CleanClientId(fromClientId),
            FromName = ShareOptions.CleanDeviceName(fromName, ShareOptions.FallbackPeerName),
            ReceivedAt = receivedAt,
        });
        SaveReceivedLocked(received);
    }

    private string UniqueInboxPathLocked(string fileName, string dirKey, out string finalName)
    {
        var received = LoadReceivedLocked();
        var taken = new HashSet<string>(
            received.Where(e => DirEquals(e.Dir, dirKey)).Select(e => e.Name),
            StringComparer.OrdinalIgnoreCase);

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = fileName;
        for (int n = 2; File.Exists(Path.Combine(InboxDir, candidate))
                        || Directory.Exists(Path.Combine(InboxDir, candidate))
                        || taken.Contains(candidate); n++)
        {
            candidate = $"{stem} ({n}){ext}";
        }

        finalName = candidate;
        Directory.CreateDirectory(InboxDir);
        return Path.Combine(InboxDir, candidate);
    }

    private static string ReceivedDirKey(string dir)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        }
        catch
        {
            return dir.Trim();
        }
    }

    private static bool DirEquals(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ============ 纯函数 ============

    /// <summary>文件名清洗：去路径分隔符与非法字符、限长、避开 Windows 保留名。</summary>
    public static string SafeName(string? name)
    {
        string raw = Path.GetFileName((name ?? "").Trim());
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c < 32) continue;
            if ("<>:\"/\\|?*".IndexOf(c) >= 0) continue;
            sb.Append(c);
        }

        string s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length > 120) s = s[..120];
        if (s.Length == 0) s = "file";

        string stem = Path.GetFileNameWithoutExtension(s);
        if (ReservedNames.Contains(stem)) s = "_" + s;
        return s;
    }

    /// <summary>URL 里的名字只允许「纯文件名」——不能带目录、不能是 <c>..</c>。</summary>
    public static bool IsPlainName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name == Path.GetFileName(name)
        && name != "." && name != ".."
        && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0;

    public static string MimeFor(string? name)
    {
        string ext = Path.GetExtension(name ?? "");
        return Mimes.TryGetValue(ext, out string? mime) ? mime : "application/octet-stream";
    }

    /// <summary>文件大小的短写法（<c>1.2 MB</c>）：窗口的行摘要与接收确认共用。</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
    }

    public static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HHmm");

    /// <summary>在目录里给 <paramref name="fileName"/> 找一个不冲突的名字。</summary>
    public static string UniquePath(string dir, string fileName)
    {
        Directory.CreateDirectory(dir);
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = Path.Combine(dir, fileName);
        for (int n = 2; File.Exists(candidate) || Directory.Exists(candidate); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        return candidate;
    }

    // ============ 内部 ============

    private List<ShareItem> LoadLocked()
    {
        if (_items != null) return _items;
        try
        {
            if (File.Exists(ItemsPath))
                _items = JsonSerializer.Deserialize<List<ShareItem>>(File.ReadAllText(ItemsPath), Json);
        }
        catch
        {
            _items = null;   // 坏了按空表继续，不挡启动
        }
        return _items ??= new List<ShareItem>();
    }

    private void SaveLocked(List<ShareItem> items)
    {
        EnsureLayout();
        AtomicFile.WriteJson(ItemsPath, items, Json);
    }

    private static string NewItemId(List<ShareItem> items)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            string id = IdFactory.ShortId(4);
            if (items.All(i => i.Id != id)) return id;
        }
        return IdFactory.ShortId(6);
    }

    private static string UniqueDisplayName(List<ShareItem> items, string name)
    {
        string candidate = name;
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int n = 2; items.Any(i => string.Equals(i.Name, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{stem} ({n}){ext}";
        return candidate;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 被占用就留着，下次启动的孤儿清理会处理；不挡「移除」这个动作。
        }
    }
}
