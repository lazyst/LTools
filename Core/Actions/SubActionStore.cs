using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;
using LTools.Core.Link;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.Actions;

/// <summary>子动作引用方是动作还是另一个公共子动作。</summary>
public enum SubActionOwnerKind
{
    action,
    subaction,
}

/// <summary>一个子动作被哪个动作 / 子动作的哪一步调用（删除 / 覆盖前给用户看的引用清单）。</summary>
public sealed record SubActionReference(string OwnerId, string OwnerName, string Where,
    SubActionOwnerKind Kind = SubActionOwnerKind.action);

/// <summary>子动作私有素材目录里的一个文件（相对 <c>files/</c> 的路径 + 字节数）。</summary>
public sealed record SubActionFile(string Name, long Bytes);

/// <summary>
/// 全局子动作库：一个定义文件 <c>subactions/&lt;id&gt;.json</c> + 自己的素材目录
/// <c>subactions/&lt;id&gt;/files/</c>。
/// </summary>
/// <remarks>
/// 文件名就是 id，元数据都在文件内（与 <c>guides/</c> 同一套约定）。
/// <b>一个定义 = 一个子动作</b>，没有嵌套；id 就是文件名，也是动作里 <c>sub.run</c> 的参数。
/// 素材属于子动作自己的作用域，运行时切换资源根，不借用调用方的 <c>files/</c>。
/// <para>
/// 整库在进程内缓存（<see cref="Invalidate"/>）：动作在循环里调上千次也只读一次盘。
/// 本类之外的改动（用户在资源管理器里改文件、导入备份）之后要调一次 <see cref="Invalidate"/>，
/// 设置页的「刷新」已经接了。
/// </para>
/// </remarks>
public static class SubActionStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>内容哈希用的紧凑格式：同一份定义不受缩进 / 手改空白影响。</summary>
    private static readonly JsonSerializerOptions HashOpt = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>全局子动作目录。</summary>
    public static string DirectoryPath => _directoryOverride ?? AppPaths.SubActionsDir;

    /// <summary>自测用：把整个子动作库临时换到另一个目录（调用方负责清理）。</summary>
    internal static IDisposable UseDirectoryForTests(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string full = Path.GetFullPath(directory);
        System.IO.Directory.CreateDirectory(full);
        _directoryOverride = full;
        Invalidate();
        return new DirectoryScope();
    }

    private sealed class DirectoryScope : IDisposable
    {
        public void Dispose()
        {
            _directoryOverride = null;
            Invalidate();
        }
    }

    private static string? _directoryOverride;

    /// <summary>新的子动作 id（就是文件名）：ULID，见 <c>Core/Ids.cs</c>。</summary>
    public static string NewId() => IdFactory.NewId(id => File.Exists(PathFor(id)));

    /// <summary>子动作是否存在（按文件判断，不吃缓存）。</summary>
    public static bool Exists(string id)
    {
        id = (id ?? "").Trim();
        return ActionStore.IsSafeId(id) && File.Exists(PathFor(id));
    }

    /// <summary>坏文件最多留几份（和配置的 <c>.bad-*</c> 一个规矩）。</summary>
    private const int KeepBadFiles = 3;

    private static readonly object Gate = new();
    private static Dictionary<string, SubActionDef>? _index;

    /// <summary>丢掉进程内缓存。外部改了 <c>subactions/</c>（资源管理器 / 导入备份）之后调用。</summary>
    public static void Invalidate()
    {
        lock (Gate) _index = null;
    }

    /// <summary>按 id 读取全局子动作（大小写不敏感）；不存在返回 null。</summary>
    public static SubActionDef? Load(string id)
    {
        id = (id ?? "").Trim();
        if (!ActionStore.IsSafeId(id)) return null;
        return Index().TryGetValue(id, out var def) ? def : null;
    }

    /// <summary>读取全部全局子动作（坏文件已隔离、跳过），按名称排序。</summary>
    public static IReadOnlyList<SubActionDef> LoadAll() =>
        Index().Values
            .OrderBy(d => d.Name, StringComparer.CurrentCulture)
            .ThenBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// 写入全局子动作（id 为空 / 含路径分隔符时报错）。先写 <c>.tmp</c> 再替换，写一半崩了不会毁掉旧文件。
    /// <paramref name="createNew"/> = true 时目标文件已存在直接报错，避免新生成的 Id 撞车静默覆盖。
    /// </summary>
    /// <param name="sourceFilesDir">
    /// 非空时把这份素材目录整体换成子动作自己的 <c>files/</c>；null = 只改定义，素材保持原样。
    /// 写入方是宿主时，目录路径必须宿主也读得到。
    /// </param>
    public static void Save(SubActionDef def, bool createNew = false, string? sourceFilesDir = null)
    {
        if (def == null) throw new ArgumentNullException(nameof(def));

        string id = (def.Id ?? "").Trim();
        if (id.Length == 0)
            throw new ActionException("全局子动作缺少 id");
        if (!ActionStore.IsSafeId(id))
            throw new ActionException($"子动作 id 不能当目录名：{id}");

        def.Id = id;

        // 宿主是 `subactions/` 的写者：落盘那一步转过去（宿主没起 / 出错才本地写）。
        if (SubActionBridge.TrySave(def, createNew, sourceFilesDir))
        {
            Invalidate();
            return;
        }

        lock (SaveLock(id))
            SaveLocal(def, createNew, sourceFilesDir);

        Invalidate();
    }

    private static void SaveLocal(SubActionDef def, bool createNew, string? sourceFilesDir)
    {
        string id = def.Id;
        string file = PathFor(id);
        string dir = DirFor(id);
        string files = FilesDir(id);

        if (createNew && (File.Exists(file) || System.IO.Directory.Exists(dir)))
            throw new ActionException($"子动作 id 已存在：{id}");

        if (sourceFilesDir == null)
        {
            AtomicFile.WriteAllText(file, JsonSerializer.Serialize(def, Opt), overwrite: !createNew);
            return;
        }

        string suffix = IdFactory.ShortId(4);
        string newFiles = Path.Combine(DirectoryPath, $".{id}.files-new-{suffix}");
        string oldFiles = Path.Combine(DirectoryPath, $".{id}.files-old-{suffix}");
        bool oldMoved = false;
        bool newMoved = false;
        bool committed = false;

        try
        {
            System.IO.Directory.CreateDirectory(DirectoryPath);
            System.IO.Directory.CreateDirectory(dir);
            CopyDirectory(sourceFilesDir, newFiles);

            if (System.IO.Directory.Exists(files))
            {
                System.IO.Directory.Move(files, oldFiles);
                oldMoved = true;
            }

            System.IO.Directory.Move(newFiles, files);
            newMoved = true;

            AtomicFile.WriteAllText(file, JsonSerializer.Serialize(def, Opt), overwrite: !createNew);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                try
                {
                    if (newMoved && System.IO.Directory.Exists(files))
                        System.IO.Directory.Delete(files, recursive: true);
                    if (oldMoved && System.IO.Directory.Exists(oldFiles))
                        System.IO.Directory.Move(oldFiles, files);
                }
                catch (Exception ex)
                {
                    AppLog.Error("SubAction", $"保存子动作 {id} 失败后恢复素材失败：{ex.Message}", ex);
                }

                try
                {
                    if (System.IO.Directory.Exists(newFiles))
                        System.IO.Directory.Delete(newFiles, recursive: true);
                }
                catch { /* 临时目录留着不影响加载 */ }
            }
            else
            {
                try
                {
                    if (System.IO.Directory.Exists(oldFiles))
                        System.IO.Directory.Delete(oldFiles, recursive: true);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("SubAction", $"保存子动作 {id} 后清理旧素材失败：{ex.Message}");
                }
            }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        System.IO.Directory.CreateDirectory(destination);
        if (!System.IO.Directory.Exists(source)) return;

        foreach (string file in System.IO.Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);

        foreach (string child in System.IO.Directory.EnumerateDirectories(source))
            CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
    }

    private static readonly Dictionary<string, object> SaveLocks = new(StringComparer.OrdinalIgnoreCase);

    private static object SaveLock(string id)
    {
        lock (SaveLocks)
            return SaveLocks.TryGetValue(id, out object? gate) ? gate : SaveLocks[id] = new object();
    }

    /// <summary>删除全局子动作；不存在时什么也不做。素材目录一起删（删不掉只记日志，定义先消失）。</summary>
    public static void Delete(string id)
    {
        id = (id ?? "").Trim();
        if (!ActionStore.IsSafeId(id)) return;

        // 写者是宿主：删文件也转过去（宿主没起 / 出错才本地删）。
        if (SubActionBridge.TryDelete(id))
        {
            Invalidate();
            return;
        }

        lock (SaveLock(id))
        {
            string file = PathFor(id);
            if (File.Exists(file)) File.Delete(file);

            string tmp = file + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);

            try
            {
                string dir = DirFor(id);
                if (System.IO.Directory.Exists(dir))
                    System.IO.Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("SubAction", $"删除子动作 {id} 的素材目录失败：{ex.Message}");
            }
        }

        Invalidate();
    }

    /// <summary>
    /// 内容修订号 = 定义 + <c>files/</c> 的 sha256（小写十六进制）；文件不存在 / 读不出来返回 null。
    /// </summary>
    /// <remarks>
    /// AI 写入 / 覆盖采纳用它做 CAS：<c>expectedRevision</c> 与当前值不一致就拒绝，要求先重读。
    /// 和草稿的 revision 一样是「从磁盘内容重算」，不依赖是谁写的；素材换了也算内容变了。
    /// </remarks>
    public static string? Revision(string id)
    {
        id = (id ?? "").Trim();
        if (!ActionStore.IsSafeId(id)) return null;

        string file = PathFor(id);
        if (!File.Exists(file)) return null;

        try
        {
            var def = JsonSerializer.Deserialize<SubActionDef>(File.ReadAllText(file, Encoding.UTF8), Opt);
            return def == null ? null : ContentHash(def, FilesDir(id));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 定义 + 素材的内容哈希：去掉 id（不同 id 的同内容可复用），文件按相对路径排序后逐个算字节。
    /// 导入去重和覆盖 CAS 共用；格式带版本前缀，改算法时能明确区分。
    /// </summary>
    public static string ContentHash(SubActionDef def, string? filesDir)
    {
        ArgumentNullException.ThrowIfNull(def);

        var clone = def.Clone();
        clone.Id = "";

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes("ltools-subaction-v1\n"));
        hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(clone, HashOpt)));
        AppendFiles(hash, filesDir);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void AppendFiles(IncrementalHash hash, string? filesDir)
    {
        if (string.IsNullOrWhiteSpace(filesDir) || !System.IO.Directory.Exists(filesDir)) return;

        var files = System.IO.Directory
            .EnumerateFiles(filesDir, "*", SearchOption.AllDirectories)
            .Select(file => (Full: file, Name: Path.GetRelativePath(filesDir, file).Replace('\\', '/')))
            .OrderBy(pair => pair.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(pair => pair.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var (full, name) in files)
        {
            byte[] bytes = File.ReadAllBytes(full);
            hash.AppendData(Encoding.UTF8.GetBytes($"\nfile:{name.ToLowerInvariant()}:{bytes.Length}\n"));
            hash.AppendData(bytes);
        }
    }

    /// <summary>
    /// 导入去重专用：与 id 无关的内容哈希。每个子动作引用都递归换成被引用子动作的同类哈希
    /// （成环处换成固定标记），所以同一份包重新导入时，即使环里的成员换了 id 也能认出来复用。
    /// </summary>
    /// <remarks>
    /// 和 <see cref="ContentHash"/> 分开：那个是「这份定义自己的内容 + 素材」，给覆盖 CAS 用；
    /// 这个会跟进依赖，只用来判断能不能复用，别拿它做修订号。
    /// </remarks>
    public static string ImportHash(SubActionDef def, string? filesDir,
        Func<string, (SubActionDef Def, string? FilesDir)?> resolve)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(resolve);

        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(def.Id)) path.Add(def.Id.Trim());
        return ImportHashCore(def, filesDir, resolve, path);
    }

    private static string ImportHashCore(SubActionDef def, string? filesDir,
        Func<string, (SubActionDef Def, string? FilesDir)?> resolve, HashSet<string> path)
    {
        var clone = def.Clone();
        clone.Id = "";

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, _) in SubActionRefs.Of(clone, filesDir))
            map.TryAdd(id, RefToken(id, resolve, path));

        // 这里只改内存里的副本、不算文件：ImportHash 在「导入预检」也要跑，别在预览时动用户文件。
        // 文件内容由 AppendFiles 参与哈希，引用闭包靠上面的扫描保证。
        if (map.Count > 0) SubActionRefRewriter.Apply(clone, map);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes("ltools-subaction-import-v1\n"));
        hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(clone, HashOpt)));
        AppendFiles(hash, filesDir);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string RefToken(string id,
        Func<string, (SubActionDef Def, string? FilesDir)?> resolve, HashSet<string> path)
    {
        if (path.Contains(id)) return "cycle";

        (SubActionDef Def, string? FilesDir)? target = resolve(id);
        if (target == null) return "missing:" + id.ToLowerInvariant();

        path.Add(id);
        try { return ImportHashCore(target.Value.Def, target.Value.FilesDir, resolve, path); }
        finally { path.Remove(id); }
    }

    /// <summary>从 JSON 文本解析子动作（与磁盘格式同一套选项，MCP 写入用）。</summary>
    public static SubActionDef Deserialize(string json) =>
        JsonSerializer.Deserialize<SubActionDef>(json, Opt)
        ?? throw new ActionException("子动作 JSON 解析结果为空");

    /// <summary>磁盘格式的序列化选项（MCP 解析 <c>JsonElement</c> 时共用，别另写一套命名规则）。</summary>
    internal static JsonSerializerOptions JsonOptions => Opt;

    /// <summary>
    /// 哪些动作在调这个子动作（按动作名 · 步骤位置）。删除前给用户看，
    /// 别只弹一句「调用它的动作之后会提示找不到子动作」。
    /// </summary>
    public static IReadOnlyList<SubActionReference> FindReferences(string id)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) return Array.Empty<SubActionReference>();
        return ReferenceIndex().TryGetValue(id, out var list) ? list : Array.Empty<SubActionReference>();
    }

    /// <summary>
    /// 全部动作的引用索引（子动作 id → 引用清单）。设置页列表一次算完所有行，
    /// 不用每个子动作都把动作库扫一遍。
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<SubActionReference>> ReferenceIndex()
    {
        var map = new Dictionary<string, List<SubActionReference>>(StringComparer.OrdinalIgnoreCase);

        foreach (var action in ActionRegistry.All)
        {
            var localIds = new HashSet<string>(
                action.Program?.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0)
                ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            string? filesRoot = ActionStore.ResourceRootFor(action.Id);
            foreach (var (target, where) in SubActionRefs.Of(action.Program, filesRoot))
            {
                if (localIds.Contains(target)) continue;   // 动作内 slug 优先，不是全局子动作
                if (!map.TryGetValue(target, out var list))
                    map[target] = list = new List<SubActionReference>();
                list.Add(new SubActionReference(action.Id, action.Name, where));
            }
        }

        foreach (SubActionDef owner in LoadAll())
        {
            foreach (var (target, where) in SubActionRefs.Of(owner, ResourceRootFor(owner.Id)))
            {
                if (string.Equals(target, owner.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!map.TryGetValue(target, out var list))
                    map[target] = list = new List<SubActionReference>();
                list.Add(new SubActionReference(owner.Id, owner.Name ?? owner.Id, where,
                    SubActionOwnerKind.subaction));
            }
        }

        return map.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<SubActionReference>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>被隔离的坏文件（<c>*.json.bad-时间戳</c>），设置页据此提示「有子动作没读出来」。</summary>
    public static IReadOnlyList<string> BrokenFiles()
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<string>();
            return Directory.GetFiles(DirectoryPath, "*.json.bad-*")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string PathFor(string id) =>
        Path.Combine(DirectoryPath, (id ?? "").Trim() + ".json");

    private static string DirFor(string id) =>
        Path.Combine(DirectoryPath, (id ?? "").Trim());

    /// <summary>子动作自己的素材目录（<c>subactions/&lt;id&gt;/files</c>）；id 非法时返回空串。</summary>
    public static string FilesDir(string id)
    {
        id = (id ?? "").Trim();
        if (!ActionStore.IsSafeId(id)) return "";
        return Path.Combine(DirFor(id), "files");
    }

    /// <summary>
    /// 子动作自己的资源根。**即使 files/ 还不存在也返回路径**：运行时相对路径要钉在组件里，
    /// 不能悄悄回落到调用方的 files/。id 非法时返回 null。
    /// </summary>
    public static string? ResourceRootFor(string id)
    {
        string dir = FilesDir(id);
        return dir.Length == 0 ? null : dir;
    }

    /// <summary>子动作 files/ 下的文件清单（相对路径用 /）。</summary>
    public static IReadOnlyList<SubActionFile> ListFiles(string id)
    {
        string dir = FilesDir(id);
        if (dir.Length == 0 || !System.IO.Directory.Exists(dir))
            return Array.Empty<SubActionFile>();

        var list = new List<SubActionFile>();
        foreach (string file in System.IO.Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                list.Add(new SubActionFile(
                    Path.GetRelativePath(dir, file).Replace('\\', '/'),
                    new FileInfo(file).Length));
            }
            catch { /* 单个文件读不到时跳过 */ }
        }

        return list.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ============ 索引 ============

    private static Dictionary<string, SubActionDef> Index()
    {
        lock (Gate)
        {
            _index ??= Build();
            return _index;
        }
    }

    private static Dictionary<string, SubActionDef> Build()
    {
        var map = new Dictionary<string, SubActionDef>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(DirectoryPath)) return map;

        // GetFiles 先取快照：坏文件会在遍历过程中被改名，边枚举边移动在 Windows 上会炸。
        foreach (string file in Directory.GetFiles(DirectoryPath))
        {
            if (!string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase)) continue;

            var def = ReadFile(file);
            if (def == null) continue;

            // 文件名就是 id：手改过 json 里的 id 时以文件名为准，否则保存会另建一个文件。
            string id = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrWhiteSpace(def.Id) &&
                !string.Equals(def.Id.Trim(), id, StringComparison.OrdinalIgnoreCase))
                AppLog.Warn("SubAction", $"子动作 {id}.json 里的 id 是「{def.Id}」，以文件名为准");

            def.Id = id;
            if (!map.TryAdd(id, def))
                AppLog.Warn("SubAction", $"子动作 id 重复：{id}（{Path.GetFileName(file)} 被忽略）");
        }

        return map;
    }

    private static SubActionDef? ReadFile(string file)
    {
        try
        {
            var def = JsonSerializer.Deserialize<SubActionDef>(File.ReadAllText(file, Encoding.UTF8), Opt);
            if (def == null) throw new JsonException("解析结果是 null");
            return def;
        }
        catch (Exception ex)
        {
            Isolate(file, ex);
            return null;
        }
    }

    /// <summary>坏文件改名成 <c>xxx.json.bad-时间戳</c>：不再参与加载，但内容还在，用户能找回。</summary>
    private static void Isolate(string file, Exception ex)
    {
        try
        {
            string bad = $"{file}.bad-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(file, bad, overwrite: true);
            AppLog.Warn("SubAction", $"子动作文件损坏，已隔离：{Path.GetFileName(bad)}（{ex.Message}）");
            PruneBadFiles();
        }
        catch (Exception moveError)
        {
            CrashLog.Write("SubActionStore.Isolate", moveError);
        }
    }

    private static void PruneBadFiles()
    {
        try
        {
            var bad = Directory.GetFiles(DirectoryPath, "*.json.bad-*")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (int i = KeepBadFiles; i < bad.Count; i++) File.Delete(bad[i]);
        }
        catch
        {
            // 清理失败不影响使用
        }
    }
}
