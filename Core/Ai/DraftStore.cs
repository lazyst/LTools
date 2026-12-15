using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.Ai;

/// <summary>草稿的宿主状态（存在 <c>staging/&lt;id&gt;/draft.json</c>，agent 不要改它）。</summary>
internal sealed class DraftMeta
{
    /// <summary>26 位小写 ULID，同时是目录名（见 <c>Core/Ids.cs</c>）。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示标题（可以随时被 staging_write 里的 program.name 覆盖）。</summary>
    public string? Title { get; set; }

    public string CreatedAt { get; set; } = "";

    public string UpdatedAt { get; set; } = "";

    /// <summary>最近一次 <see cref="DraftStore.Save"/> 冻结的 revision；null = 还没保存过。</summary>
    public string? SavedRevision { get; set; }

    /// <summary>保存版本号，只在 save / reset 时自增。</summary>
    public int EditVersion { get; set; }

    /// <summary>最近一次保存的 history 目录名（reset 用它回滚）。</summary>
    public string? SavedSnapshot { get; set; }

    /// <summary>草稿类型；老草稿没有这个字段时按动作草稿读。</summary>
    public DraftKind Kind { get; set; }

    /// <summary>复制来源的正式动作 Id。</summary>
    public string? BaseActionId { get; set; }

    /// <summary>复制来源的公共子动作 Id。</summary>
    public string? BaseSubActionId { get; set; }

    /// <summary>复制时来源的内容哈希（覆盖采纳 / 覆盖动作用它判断用户是否改过）。</summary>
    public string? BaseSourceHash { get; set; }

    /// <summary>来源：<c>mcp</c> / <c>user</c>（只用于展示）。</summary>
    public string Origin { get; set; } = "mcp";

    /// <summary>最近一次保存时 agent / 用户写的摘要。</summary>
    public string? Summary { get; set; }

    /// <summary>采纳后的正式动作 Id（允许再次采纳，用最新值覆盖）。</summary>
    public string? PromotedActionId { get; set; }

    /// <summary>采纳后的公共子动作 Id。</summary>
    public string? PromotedSubActionId { get; set; }

    public string? PromotedAt { get; set; }

    /// <summary>草稿此刻的状态：已采纳 / 已保存 / 草稿。</summary>
    [JsonIgnore]
    public DraftStatus Status => PromotedActionId is { Length: > 0 } || PromotedSubActionId is { Length: > 0 }
        ? DraftStatus.promoted
        : SavedRevision is { Length: > 0 }
            ? DraftStatus.saved
            : DraftStatus.draft;
}

/// <summary>草稿状态（列表徽标用）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum DraftStatus
{
    draft,
    saved,
    promoted,
}

/// <summary>草稿类型：动作 / 公共子动作。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum DraftKind
{
    action,
    subaction,
}

/// <summary>草稿里一个资源文件的描述。</summary>
internal sealed record DraftFile(string Name, long Bytes);

/// <summary>一次读取的完整草稿：宿主状态 + 工作副本 + 文件清单 + 当前内容修订号。</summary>
internal sealed class DraftSnapshot
{
    public required DraftMeta Meta { get; init; }

    public ActionProgram? Program { get; init; }

    /// <summary>当前 <c>program.json</c> + <c>files/</c> 的内容哈希；读不出来时为 null。</summary>
    public string? Revision { get; init; }

    public string Directory { get; init; } = "";

    public IReadOnlyList<DraftFile> Files { get; init; } = Array.Empty<DraftFile>();

    /// <summary>program.json 无法解析时的错误文本。</summary>
    public string? Error { get; init; }
}

/// <summary>revision 不匹配（agent 手里的版本过期）。</summary>
internal sealed class DraftConflictException : Exception
{
    public DraftConflictException(string message) : base(message) { }
}

/// <summary>
/// 暂存区：AI 写出来的动作草稿。目录布局见 <c>docs/ai.md</c>。
/// </summary>
/// <remarks>
/// <para>
/// 草稿不进 <c>LTools.json</c>，一个草稿一个目录：
/// <code>
/// staging/&lt;draftId&gt;/
///   draft.json      宿主状态（本类维护，agent 不要改）
///   program.json    工作副本：ActionProgram（agent 改这个）
///   files/          草稿资源（图片 / 脚本 / 文本数据 / 生成 DLL）
///   history/&lt;时间戳-rev&gt;/program.json + files/  最近 3 份已保存版本
/// </code>
/// </para>
/// <para>
/// <b>revision 必须能从文件内容重算</b>：agent 既可以用 MCP 的写工具，也可以用自己的 fs 工具直接改
/// <c>program.json</c>；只要保存 / 检查时重新算一遍，两种通道的结果一致。CAS 只比较内容哈希，
/// 不依赖任何内存计数。
/// </para>
/// <para>本类不碰 WPF，可在后台线程调用；唯一需要串行的是同一草稿的写操作（用按草稿的锁兜住）。</para>
/// </remarks>
internal static class DraftStore
{
    /// <summary>草稿根目录（数据根下）。</summary>
    public static string Root => _rootOverride ?? AppPaths.StagingDir;

    private static string? _rootOverride;

    /// <summary>自测用：把整个暂存区临时换到另一个目录（调用方负责清理）。</summary>
    internal static IDisposable UseDirectoryForTests(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string full = Path.GetFullPath(directory);
        System.IO.Directory.CreateDirectory(full);

        string? previous = _rootOverride;
        _rootOverride = full;
        DraftSubActions.StagingRoot = full;
        DraftSubActionIndex.Invalidate();
        return new RootScope(previous);
    }

    private sealed class RootScope(string? previous) : IDisposable
    {
        public void Dispose()
        {
            _rootOverride = previous;
            DraftSubActions.StagingRoot = previous ?? AppPaths.StagingDir;
            DraftSubActionIndex.Invalidate();
        }
    }

    /// <summary>与 <c>LTools.json</c> 一致的 JSON 选项：缩进、中文不转义、枚举字符串。</summary>
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// <c>files/</c> 能放哪些文件：图片（模板图 / 截图）+ 脚本 + 文本 / 数据 + 生成 DLL。
    /// 脚本必须允许——「动作目录就是工作区」时它就住在 <c>files/</c> 里，采纳 / 导出 / 备份都整目录带走。
    /// </summary>
    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // 图片
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp",
        // 脚本
        ".py", ".js", ".mjs", ".cjs", ".ps1", ".sh", ".bat", ".cmd", ".ahk", ".vbs", ".lua", ".rb", ".pl",
        ".cs", ".csx", ".csproj", ".sln", ".props", ".targets",
        // 生成物（script.assembly）：可执行资产，单独限大小并在校验里提示
        ".dll",
        // 文本 / 数据
        ".json", ".csv", ".tsv", ".txt", ".md", ".xml", ".yaml", ".yml", ".ini", ".toml", ".sql",
        ".html", ".htm", ".css", ".log",
    };

    /// <summary>单个脚本 / 数据文件的上限（4 MB）：别把模型或安装包塞进来。</summary>
    public const long MaxAssetBytes = 4 * 1024 * 1024;

    /// <summary>单张图片的上限（16 MB）：4K 截图全分辨率 PNG 经常超过 4 MB。</summary>
    public const long MaxImageBytes = 16 * 1024 * 1024;

    /// <summary>单个生成 DLL 的上限（32 MB）：依赖多时比普通素材大，但也不能当仓库用。</summary>
    public const long MaxAssemblyBytes = 32 * 1024 * 1024;

    /// <summary>一个草稿 <c>files/</c> 的总量上限（64 MB）。</summary>
    public const long MaxDraftAssetBytes = 64 * 1024 * 1024;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp",
    };

    private static bool IsImageAsset(string extension) => ImageExtensions.Contains(extension);

    private static long MaxBytesFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".dll" => MaxAssemblyBytes,
        _ => IsImageAsset(extension) ? MaxImageBytes : MaxAssetBytes,
    };

    /// <summary>同一草稿的写操作串行化（MCP 回调线程与设置页可能同时动）。</summary>
    private static readonly Dictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    private static readonly object LocksGate = new();

    // ============ 路径 ============

    public static string DirectoryOf(string id) => Path.Combine(Root, NormalizeId(id));

    public static string ProgramPath(string id) => Path.Combine(DirectoryOf(id), "program.json");

    public static string MetaPath(string id) => Path.Combine(DirectoryOf(id), "draft.json");

    public static string FilesDir(string id) => Path.Combine(DirectoryOf(id), "files");

    public static string HistoryDir(string id) => Path.Combine(DirectoryOf(id), "history");

    /// <summary>确保草稿根目录存在。</summary>
    public static void EnsureRoot()
    {
        try { System.IO.Directory.CreateDirectory(Root); }
        catch (Exception ex) { AppLog.Warn("Ai", $"创建暂存区目录失败：{ex.Message}"); }
    }

    // ============ 查询 ============

    /// <summary>全部草稿（按更新时间倒序；坏目录跳过）。</summary>
    public static IReadOnlyList<DraftMeta> List()
    {
        DraftSubActionIndex.Attach();
        if (!System.IO.Directory.Exists(Root)) return Array.Empty<DraftMeta>();

        var list = new List<DraftMeta>();
        foreach (string dir in System.IO.Directory.EnumerateDirectories(Root))
        {
            // 不做向后兼容：旧 12 位 hex 草稿目录不是新格式，不进暂存区列表。
            if (!IsValidId(Path.GetFileName(dir))) continue;
            string metaPath = Path.Combine(dir, "draft.json");
            if (!File.Exists(metaPath)) continue;
            try
            {
                var meta = JsonSerializer.Deserialize<DraftMeta>(File.ReadAllText(metaPath, Encoding.UTF8), Json);
                if (meta == null) continue;
                if (string.IsNullOrWhiteSpace(meta.Id)) meta.Id = Path.GetFileName(dir);
                list.Add(meta);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Ai", $"草稿元数据损坏，已跳过：{Path.GetFileName(dir)}（{ex.Message}）");
            }
        }

        return list
            .OrderByDescending(m => m.UpdatedAt, StringComparer.Ordinal)
            .ThenByDescending(m => m.CreatedAt, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>按 id 读宿主状态；不存在 / 损坏时返回 null。</summary>
    public static DraftMeta? Find(string id)
    {
        if (!IsValidId(id)) return null;
        string metaPath = MetaPath(id);
        if (!File.Exists(metaPath)) return null;
        try
        {
            var meta = JsonSerializer.Deserialize<DraftMeta>(File.ReadAllText(metaPath, Encoding.UTF8), Json);
            if (meta == null) return null;
            if (string.IsNullOrWhiteSpace(meta.Id)) meta.Id = NormalizeId(id);
            return meta;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读整份草稿（宿主状态 + program + 文件清单 + 当前 revision）。</summary>
    public static DraftSnapshot Read(string id)
    {
        DraftSubActionIndex.Attach();
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");

        ActionProgram? program = null;
        string? error = null;
        string programPath = ProgramPath(id);
        if (File.Exists(programPath))
        {
            try
            {
                program = JsonSerializer.Deserialize<ActionProgram>(File.ReadAllText(programPath, Encoding.UTF8), Json);
                if (program == null) error = "program.json 内容为空";
            }
            catch (Exception ex)
            {
                error = "program.json 解析失败：" + ex.Message;
            }
        }
        else
        {
            error = "program.json 不存在";
        }

        return new DraftSnapshot
        {
            Meta = meta,
            Program = program,
            Error = error,
            Revision = error == null ? ComputeRevision(id) : null,
            Directory = Path.GetFullPath(DirectoryOf(id)),
            Files = ListFiles(id),
        };
    }

    /// <summary>草稿 <c>files/</c> 下的文件清单（相对路径用 /）。</summary>
    public static IReadOnlyList<DraftFile> ListFiles(string id)
    {
        string filesDir = FilesDir(id);
        if (!System.IO.Directory.Exists(filesDir)) return Array.Empty<DraftFile>();

        var list = new List<DraftFile>();
        foreach (string file in System.IO.Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                list.Add(new DraftFile(RelativeOf(filesDir, file), new FileInfo(file).Length));
            }
            catch { /* 单个文件读不到时跳过 */ }
        }

        return list.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ============ 新建 / 删除 ============

    /// <summary>
    /// 新建草稿。给了 <paramref name="copyFromActionId"/> 时复制那个正式动作的 Program
    /// （正式动作只读，复制之后才可改）。
    /// </summary>
    public static DraftMeta Create(string title, string? description = null, string? copyFromActionId = null,
        string origin = "mcp")
    {
        EnsureRoot();

        title = (title ?? "").Trim();
        if (title.Length == 0) throw new ActionException("草稿标题不能为空");

        ActionDto? source = null;
        if (!string.IsNullOrWhiteSpace(copyFromActionId))
        {
            source = ActionRegistry.FindById(copyFromActionId.Trim())
                ?? throw new ActionException($"要复制的动作不存在：{copyFromActionId}");
            if (MacroAction.IsMacro(source))
                throw new ActionException("键鼠回放动作不能复制成动作草稿：它的数据在宏步骤里，先转成组合动作再编辑");
        }

        ActionProgram program;
        if (source != null)
        {
            program = source.Program?.Clone()
                ?? throw new ActionException($"动作 {source.Id} 没有可编辑的动作体");
            if (string.IsNullOrWhiteSpace(program.Name)) program.Name = source.Name;
        }
        else
        {
            program = new ActionProgram { Name = title };
        }

        if (string.IsNullOrWhiteSpace(program.Name)) program.Name = title;
        if (!string.IsNullOrWhiteSpace(description) && string.IsNullOrWhiteSpace(program.Description))
            program.Description = description.Trim();

        string id = NewId();
        string dir = DirectoryOf(id);
        bool committed = false;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            System.IO.Directory.CreateDirectory(FilesDir(id));

            // 改已有动作时连它的 files/ 一起复制：草稿检查（draftCheck）要求图片在草稿 files/ 里，
            // 只复制 program 会让所有带模板图 / 脚本的动作一创建就校验失败。
            // 必须是真复制，不能硬链接：草稿里改脚本 / 图片不能反过来改到正式动作。
            if (source != null)
            {
                string? sourceFiles = ActionStore.ResourceRootFor(source.Id);
                if (!string.IsNullOrEmpty(sourceFiles) && System.IO.Directory.Exists(sourceFiles))
                    CopyDir(sourceFiles, FilesDir(id));
            }

            string now = Now();
            var meta = new DraftMeta
            {
                Id = id,
                Title = title,
                CreatedAt = now,
                UpdatedAt = now,
                BaseActionId = source?.Id,
                // 来源哈希要含 files：只在 program 没变、但用户换了模板图 / 脚本时，覆盖也必须拦住。
                BaseSourceHash = source != null ? HashContent(program, FilesDir(id)) : null,
                Origin = origin,
            };

            // 先写工作副本，最后写 draft.json：列表只认有 draft.json 的完整草稿。
            WriteJson(ProgramPath(id), program, createNew: true);
            WriteJson(MetaPath(id), meta, createNew: true);
            committed = true;

            AppLog.Info("Ai", $"新建草稿 {id}：{title}{(source != null ? $"（复制自 {source.Id}）" : "")}");
            return meta;
        }
        finally
        {
            if (!committed)
            {
                try { System.IO.Directory.Delete(dir, recursive: true); }
                catch { /* 回滚失败也别掩盖原始异常 */ }
            }
        }
    }

    /// <summary>
    /// 新建公共子动作草稿。新草稿预留最终子动作 id（草稿目录 id = 未来 id），
    /// 复制来源时 program.Id 保持源 id，采纳为「新子动作」时再改写自调用。
    /// </summary>
    public static DraftMeta CreateSubAction(string title, string? description = null,
        string? copyFromSubActionId = null, string origin = "mcp")
    {
        EnsureRoot();

        title = (title ?? "").Trim();
        if (title.Length == 0) throw new ActionException("草稿标题不能为空");

        SubActionDef? source = null;
        if (!string.IsNullOrWhiteSpace(copyFromSubActionId))
            source = SubActionStore.Load(copyFromSubActionId.Trim())
                ?? throw new ActionException($"要复制的公共子动作不存在：{copyFromSubActionId}");

        string id;
        do { id = NewId(); }
        while (SubActionStore.Exists(id));

        string programId = source?.Id ?? id;
        ActionProgram program = source != null
            ? SubActionDraft.ToProgram(source, programId)
            : new ActionProgram { Id = programId, Name = title };
        if (string.IsNullOrWhiteSpace(program.Name)) program.Name = title;
        if (!string.IsNullOrWhiteSpace(description) && string.IsNullOrWhiteSpace(program.Description))
            program.Description = description.Trim();
        SubActionDraft.Normalize(program, programId);

        string dir = DirectoryOf(id);
        bool committed = false;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            System.IO.Directory.CreateDirectory(FilesDir(id));

            string? sourceFiles = source == null ? null : SubActionStore.ResourceRootFor(source.Id);
            if (!string.IsNullOrWhiteSpace(sourceFiles) && System.IO.Directory.Exists(sourceFiles))
                CopyDir(sourceFiles, FilesDir(id));

            string now = Now();
            var meta = new DraftMeta
            {
                Id = id,
                Title = title,
                CreatedAt = now,
                UpdatedAt = now,
                Kind = DraftKind.subaction,
                BaseSubActionId = source?.Id,
                BaseSourceHash = source == null
                    ? null
                    : SubActionStore.ContentHash(source, sourceFiles),
                Origin = origin,
            };

            WriteJson(ProgramPath(id), program, createNew: true);
            WriteJson(MetaPath(id), meta, createNew: true);
            committed = true;

            AppLog.Info("Ai", $"新建子动作草稿 {id}：{title}" +
                              (source != null ? $"（复制自 {source.Id}）" : ""));
            DraftSubActionIndex.Invalidate();
            return meta;
        }
        finally
        {
            if (!committed)
            {
                try { System.IO.Directory.Delete(dir, recursive: true); }
                catch { /* 回滚失败也别掩盖原始异常 */ }
            }
        }
    }

    /// <summary>
    /// 删掉草稿目录（不可恢复）。调用方负责人工确认。
    /// </summary>
    /// <param name="force">
    /// 跳过「还有别的草稿在调用这个子动作」的检查（清空暂存区之类的批量删除用）。
    /// </param>
    public static void Delete(string id, bool force = false)
    {
        id = NormalizeId(id);
        string dir = DirectoryOf(id);
        if (!System.IO.Directory.Exists(dir)) return;

        if (!force && Find(id) is { Kind: DraftKind.subaction } meta)
        {
            string key = SubActionIdOf(meta);
            var users = ReferencingDraftRefs(key, exceptId: id);
            if (users.Count > 0) throw new ActionException(DescribeReferencingDrafts(users));
        }

        lock (LockOf(id))
        {
            System.IO.Directory.Delete(dir, recursive: true);
        }
        DraftSubActionIndex.Invalidate();
        AppLog.Info("Ai", $"删除草稿 {id}");
    }

    /// <summary>
    /// 批量删除草稿：先按依赖顺序排好（调用方先删、被调子动作后删），再逐条走
    /// <see cref="Delete"/> 的同一道守卫；被拦住或删失败的记进结果，不静默丢。
    /// </summary>
    public static BatchDeleteOutcome DeleteMany(IEnumerable<string> ids)
    {
        BatchDeletePlan plan = PlanDelete(ids);
        var outcome = new BatchDeleteOutcome();

        foreach (string id in plan.Ordered)
        {
            string name = DisplayNameOf(id);
            try
            {
                Delete(id);
                outcome.RecordSuccess();
            }
            catch (Exception ex)
            {
                outcome.RecordFailure(name, ex.Message);
            }
        }

        foreach ((string id, string reason) in plan.Blocked)
            outcome.RecordFailure(DisplayNameOf(id), reason);

        return outcome;
    }

    /// <summary>
    /// 只读预演一次批量删除：不碰磁盘，算出哪些能按什么顺序删、哪些会被引用守卫拦住。
    /// 宿主里（设置页在 UiHost）靠它先排好单条删除转发顺序并提前拿到失败原因。
    /// </summary>
    public static BatchDeletePlan PlanDelete(IEnumerable<string> ids)
    {
        var plan = new BatchDeletePlan();
        var input = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in ids)
        {
            string id = NormalizeId(raw);
            if (!IsValidId(id) || !seen.Add(id)) continue;
            input.Add(id);
        }

        var metas = new Dictionary<string, DraftMeta?>(StringComparer.Ordinal);
        var dependencies = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string id in input)
        {
            DraftMeta? meta = Find(id);
            metas[id] = meta;
            if (meta is { Kind: DraftKind.subaction })
            {
                string key = SubActionIdOf(meta);
                dependencies[id] = ReferencingDraftRefs(key, exceptId: id)
                    .Select(u => u.Id)
                    .ToList();
            }
        }

        var remaining = new HashSet<string>(input, StringComparer.Ordinal);
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        bool progressed = true;
        while (remaining.Count > 0 && progressed)
        {
            progressed = false;
            foreach (string id in input)
            {
                if (!remaining.Contains(id)) continue;
                DraftMeta? meta = metas[id];
                bool ready = meta == null || meta.Kind != DraftKind.subaction
                             || dependencies[id].All(deleted.Contains);
                if (!ready) continue;

                plan.Ordered.Add(id);
                remaining.Remove(id);
                deleted.Add(id);
                progressed = true;
            }
        }

        foreach (string id in input)
        {
            if (!remaining.Contains(id)) continue;
            DraftMeta? meta = metas[id];
            string reason = meta is { Kind: DraftKind.subaction }
                ? DescribeReferencingDrafts(ReferencingDraftRefs(SubActionIdOf(meta), exceptId: id))
                : "这个草稿已被删除或无法读取";
            plan.Blocked.Add((id, reason));
        }

        return plan;
    }

    private static string DisplayNameOf(string id)
    {
        DraftMeta? meta = Find(id);
        return !string.IsNullOrWhiteSpace(meta?.Title) ? meta!.Title! : id;
    }

    private static string DescribeReferencingDrafts(IReadOnlyList<(string Id, string Name)> users) =>
        $"还有 {users.Count} 份草稿在调用这个子动作（{string.Join("、", users.Take(3).Select(u => u.Name))}" +
        (users.Count > 3 ? " 等" : "") + "）：先把它们改掉再删。";

    /// <summary>
    /// 哪些草稿在调用这个子动作（<c>sub.run</c> / <c>tickAction</c> / <c>ui.xaml</c> 的 <c>sub:</c>）。
    /// 只看字面量 id，变量拼出来的到运行期才知道。
    /// </summary>
    internal static List<(string Id, string Name)> ReferencingDraftRefs(string subActionId, string? exceptId = null)
    {
        var names = new List<(string Id, string Name)>();
        string key = (subActionId ?? "").Trim();
        if (key.Length == 0) return names;

        foreach (DraftMeta meta in List())
        {
            if (string.Equals(meta.Id, exceptId, StringComparison.OrdinalIgnoreCase)) continue;

            ActionProgram? program;
            try { program = Read(meta.Id).Program; }
            catch { continue; }
            if (program == null) continue;

            // 界面可能放在草稿自己的 xamlFile 里：按草稿的资源根把文件也扫一遍。
            if (SubActionRefs.Of(program, FilesDir(meta.Id))
                .Any(r => string.Equals((r.Id ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase)))
            {
                names.Add((meta.Id, string.IsNullOrWhiteSpace(meta.Title) ? meta.Id : meta.Title!));
            }
        }

        return names;
    }

    /// <summary>
    /// 哪些草稿在调用这个子动作（显示名列表，给单条删除的报错文案用）。
    /// </summary>
    internal static List<string> ReferencingDrafts(string subActionId, string? exceptId = null) =>
        ReferencingDraftRefs(subActionId, exceptId).Select(u => u.Name).ToList();

    // ============ 工作副本写入 ============

    /// <summary>
    /// 整份写入 <c>program.json</c>（CAS）。返回写入后的 revision。
    /// <paramref name="expectedRevision"/> 为 null 时不校验（新建后第一次写）。
    /// </summary>
    public static string WriteProgram(string id, ActionProgram program, string? expectedRevision = null)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");

        if (meta.Kind == DraftKind.subaction)
            SubActionDraft.Normalize(program, SubActionIdOf(meta));

        lock (LockOf(id))
        {
            string? current = ComputeRevision(id);
            RequireRevision(id, current, expectedRevision);

            WriteJson(ProgramPath(id), program);

            if (!string.IsNullOrWhiteSpace(program.Name))
                meta.Title = program.Name.Trim();
            meta.UpdatedAt = Now();

            string? revision = ComputeRevision(id);
            WriteJson(MetaPath(id), meta);
            DraftSubActionIndex.Invalidate();
            return revision ?? "";
        }
    }

    /// <summary>
    /// 一次写 <c>files/</c> 里的一个文件与 <c>program.json</c>（同一把草稿锁、同一份 CAS）。
    /// </summary>
    /// <remarks>
    /// 「源码写进 <c>sourceFile</c>」必须是一步：先写 program 再写文件会留下「引用在、内容是旧的」的草稿，
    /// 先写文件再单独写 program 又会让 CAS 把刚写的文件算成冲突。文件写失败时 program.json 不动。
    /// revision 在两次写完之后重算，files/ 的内容照样算进去。
    /// </remarks>
    public static string WriteProgramAndFile(string id, ActionProgram program, string relativePath,
        byte[] content, string? expectedRevision = null)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));
        if (content == null) throw new ArgumentNullException(nameof(content));
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");

        if (meta.Kind == DraftKind.subaction)
            SubActionDraft.Normalize(program, SubActionIdOf(meta));

        lock (LockOf(id))
        {
            string? current = ComputeRevision(id);
            RequireRevision(id, current, expectedRevision);

            WriteFile(id, relativePath, content);

            WriteJson(ProgramPath(id), program);

            // WriteFile 已经更新过 meta；这里重新读一次，Title / UpdatedAt 都按最终状态写。
            meta = Find(id) ?? meta;
            if (!string.IsNullOrWhiteSpace(program.Name))
                meta.Title = program.Name.Trim();
            meta.UpdatedAt = Now();

            string? revision = ComputeRevision(id);
            WriteJson(MetaPath(id), meta);
            DraftSubActionIndex.Invalidate();
            return revision ?? "";
        }
    }

    /// <summary>
    /// 冻结当前内容为「已保存版本」（CAS），并在 history 里留一份快照。
    /// </summary>
    public static DraftMeta Save(string id, string? expectedRevision = null, string? summary = null)
    {
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");

        lock (LockOf(id))
        {
            string? current = ComputeRevision(id)
                ?? throw new ActionException("草稿内容不完整，无法保存（先修好 program.json）");
            RequireRevision(id, current, expectedRevision);

            string snapshot = $"{DateTime.Now:yyyyMMdd-HHmmss}-{current[..12]}";
            Snapshot(id, snapshot);

            meta.SavedRevision = current;
            meta.SavedSnapshot = snapshot;
            meta.EditVersion++;
            meta.UpdatedAt = Now();
            if (!string.IsNullOrWhiteSpace(summary)) meta.Summary = summary.Trim();

            PruneHistory(id);
            WriteJson(MetaPath(id), meta);
            AppLog.Info("Ai", $"保存草稿 {id}：rev {current[..12]}（第 {meta.EditVersion} 版）");
            return meta;
        }
    }

    /// <summary>回到最近一次保存的版本（没有保存过时报错）。</summary>
    public static DraftMeta Reset(string id)
    {
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");

        lock (LockOf(id))
        {
            if (string.IsNullOrWhiteSpace(meta.SavedSnapshot))
                throw new ActionException("这个草稿还没有保存过版本，无法还原");

            string snapshotDir = Path.Combine(HistoryDir(id), meta.SavedSnapshot);
            if (!System.IO.Directory.Exists(snapshotDir))
                throw new ActionException($"保存版本的快照已丢失：{meta.SavedSnapshot}");

            string programPath = Path.Combine(snapshotDir, "program.json");
            if (!File.Exists(programPath))
                throw new ActionException($"保存版本的快照已丢失：{meta.SavedSnapshot}/program.json");

            File.Copy(programPath, ProgramPath(id), overwrite: true);

            string filesDir = FilesDir(id);
            if (System.IO.Directory.Exists(filesDir)) System.IO.Directory.Delete(filesDir, recursive: true);
            string snapshotFiles = Path.Combine(snapshotDir, "files");
            if (System.IO.Directory.Exists(snapshotFiles)) CopyDir(snapshotFiles, filesDir);
            else System.IO.Directory.CreateDirectory(filesDir);

            meta.UpdatedAt = Now();
            WriteJson(MetaPath(id), meta);
            DraftSubActionIndex.Invalidate();
            AppLog.Info("Ai", $"草稿 {id} 已还原到第 {meta.EditVersion} 版");
            return meta;
        }
    }

    /// <summary>记下采纳结果（草稿本身保留，允许再次采纳）。</summary>
    public static void MarkPromoted(string id, string actionId)
    {
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");
        meta.PromotedActionId = actionId;
        meta.PromotedAt = Now();
        meta.UpdatedAt = Now();
        WriteJson(MetaPath(id), meta);
    }

    /// <summary>记下子动作草稿采纳到了哪个正式子动作，并把来源 / 哈希推进到刚写入的版本。</summary>
    public static void MarkSubActionAdopted(string id, string subActionId, string? sourceHash)
    {
        id = NormalizeId(id);
        var meta = Find(id) ?? throw new ActionException($"草稿不存在：{id}");
        meta.PromotedSubActionId = subActionId;
        meta.BaseSubActionId = subActionId;
        if (!string.IsNullOrWhiteSpace(sourceHash)) meta.BaseSourceHash = sourceHash;
        meta.PromotedAt = Now();
        meta.UpdatedAt = Now();
        WriteJson(MetaPath(id), meta);
        DraftSubActionIndex.Invalidate();
    }

    /// <summary>子动作草稿写回 / 试跑 / 采纳时使用的子动作 id：复制来源优先，其次预留的草稿 id。</summary>
    public static string SubActionIdOf(DraftMeta meta) =>
        !string.IsNullOrWhiteSpace(meta.BaseSubActionId) ? meta.BaseSubActionId!.Trim() : meta.Id;

    // ============ 草稿文件（files/） ============

    /// <summary>读草稿文件（相对 <c>files/</c> 的路径）。</summary>
    public static byte[] ReadFile(string id, string relativePath)
    {
        string full = ResolveDraftFile(id, relativePath, mustExist: true);
        return File.ReadAllBytes(full);
    }

    /// <summary>写草稿文件（图片 / 脚本 / 文本数据 / 生成 DLL；单文件与总量有上限）。返回写后的绝对路径。</summary>
    public static string WriteFile(string id, string relativePath, byte[] content)
    {
        if (content == null) throw new ArgumentNullException(nameof(content));
        id = NormalizeId(id);
        if (Find(id) == null) throw new ActionException($"草稿不存在：{id}");

        string full = ResolveDraftFile(id, relativePath, mustExist: false);
        string ext = Path.GetExtension(full);
        if (!AssetExtensions.Contains(ext))
            throw new ActionException(
                $"草稿 files/ 只接受图片 / 脚本 / 文本数据 / 生成 DLL（{string.Join(" ", AssetExtensions)}），收到「{ext}」");
        if (content.LongLength > MaxBytesFor(ext))
            throw new ActionException(
                $"草稿文件太大（{content.LongLength / 1024 / 1024} MB）：该类型上限 {MaxBytesFor(ext) / 1024 / 1024} MB");

        lock (LockOf(id))
        {
            long others = ListFiles(id)
                .Where(f => !string.Equals(f.Name, RelativeOf(FilesDir(id), full), StringComparison.OrdinalIgnoreCase))
                .Sum(f => f.Bytes);
            if (others + content.LongLength > MaxDraftAssetBytes)
                throw new ActionException(
                    $"草稿 files/ 总量会超过 {MaxDraftAssetBytes / 1024 / 1024} MB：清理不用的素材，或把大文件放到动作目录外");

            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);

            var meta = Find(id);
            if (meta != null)
            {
                meta.UpdatedAt = Now();
                WriteJson(MetaPath(id), meta);
            }
        }
        return full;
    }

    /// <summary>删草稿文件；不存在时什么也不做。</summary>
    public static bool DeleteFile(string id, string relativePath)
    {
        string full = ResolveDraftFile(id, relativePath, mustExist: false);
        if (!File.Exists(full)) return false;

        lock (LockOf(id))
        {
            File.Delete(full);
            var meta = Find(id);
            if (meta != null)
            {
                meta.UpdatedAt = Now();
                WriteJson(MetaPath(id), meta);
            }
        }
        return true;
    }

    /// <summary>
    /// 草稿资产审计：文件类型 / 单文件大小 / 草稿总量。check / run / promote 共用。
    /// </summary>
    /// <remarks>
    /// 通过 MCP 写文件会当场拒绝；但草稿目录本身可写，agent 用自己的 fs 直接写就能绕过，
    /// 所以检查 / 采纳前必须再扫一遍。否则一个几 GB 的文件或安装包会被原样复制进正式动作。
    /// </remarks>
    public static IReadOnlyList<ActionIssue> ValidateAssets(string id)
    {
        var issues = new List<ActionIssue>();
        long total = 0;

        foreach (DraftFile file in ListFiles(id))
        {
            total += file.Bytes;
            string ext = Path.GetExtension(file.Name);
            if (!AssetExtensions.Contains(ext))
            {
                issues.Add(new ActionIssue($"/files/{file.Name}", "草稿文件", "", file.Name,
                    $"不允许的文件类型「{ext}」；只接受图片 / 脚本 / 文本数据 / 生成 DLL", IssueSeverity.error));
                continue;
            }

            if (file.Bytes > MaxBytesFor(ext))
            {
                issues.Add(new ActionIssue($"/files/{file.Name}", "草稿文件", "", file.Name,
                    $"文件太大（{file.Bytes / 1024 / 1024} MB）：该类型上限 {MaxBytesFor(ext) / 1024 / 1024} MB",
                    IssueSeverity.error));
            }

            if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new ActionIssue($"/files/{file.Name}", "草稿文件", "", file.Name,
                    "DLL 是可执行资产：采纳 / 导入前确认它来自可信来源", IssueSeverity.warning));
            }
        }

        if (total > MaxDraftAssetBytes)
        {
            issues.Add(new ActionIssue("/files", "草稿文件", "", "files",
                $"files/ 总量 {total / 1024 / 1024} MB，超过上限 {MaxDraftAssetBytes / 1024 / 1024} MB",
                IssueSeverity.error));
        }

        return issues;
    }

    /// <summary>把相对 <c>files/</c> 的路径解析成绝对路径（拒绝越界路径）。</summary>
    public static string ResolveDraftFile(string id, string relativePath, bool mustExist)
    {
        id = NormalizeId(id);
        string rel = NormalizeRelative(relativePath);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(FilesDir(id)));
        string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));

        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ActionException($"草稿文件路径越界：{relativePath}");

        EnsureNoLinkEscape(root, full, relativePath);

        if (mustExist && !File.Exists(full))
            throw new ActionException($"草稿文件不存在：{relativePath}");

        return full;
    }

    /// <summary>
    /// files/ 里的目录联接 / 符号链接能把「相对路径」指到根外，只比较字面路径拦不住。
    /// 逐段看已存在的路径：任何一段的真身落在根外就拒绝；还没存在的段按普通目录 / 文件新建。
    /// </summary>
    private static void EnsureNoLinkEscape(string root, string full, string relativePath)
    {
        string current = root;
        string rest = Path.GetRelativePath(root, full);
        foreach (string part in rest.Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = System.IO.Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            if (!info.Exists) return;
            if (info.LinkTarget == null) continue;

            string? target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            if (target == null)
                throw new ActionException($"草稿文件路径越界（链接无法解析）：{relativePath}");

            string resolved = Path.GetFullPath(target);
            if (!string.Equals(resolved, root, StringComparison.OrdinalIgnoreCase)
                && !resolved.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ActionException($"草稿文件路径越界（链接指向 files/ 之外）：{relativePath}");

            current = resolved;
        }
    }

    // ============ revision ============

    /// <summary>
    /// 从文件内容重算 revision：<c>sha256(规范化 program.json + 排序后的 files 清单与内容哈希)</c>。
    /// program.json 无法解析时返回 null。
    /// </summary>
    public static string? ComputeRevision(string id)
    {
        id = NormalizeId(id);
        string programPath = ProgramPath(id);
        if (!File.Exists(programPath)) return null;

        ActionProgram? program;
        try
        {
            program = JsonSerializer.Deserialize<ActionProgram>(File.ReadAllText(programPath, Encoding.UTF8), Json);
            if (program == null) return null;
        }
        catch
        {
            return null;
        }

        return HashContent(program, FilesDir(id));
    }

    /// <summary>
    /// 动作内容哈希：<c>sha256(规范化 program + 排序后的 files 清单与内容哈希)</c>。
    /// 草稿 revision 与「来源动作是否被改过」共用同一套，避免一个含文件、一个不含文件。
    /// </summary>
    public static string HashContent(ActionProgram program, string? filesDir)
    {
        ArgumentNullException.ThrowIfNull(program);

        byte[] canonical = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(program, Json));
        using var sha = SHA256.Create();
        HashSegment(sha, "program.json", canonical);

        if (!string.IsNullOrWhiteSpace(filesDir) && System.IO.Directory.Exists(filesDir))
        {
            var names = System.IO.Directory
                .EnumerateFiles(filesDir, "*", SearchOption.AllDirectories)
                .Select(f => RelativeOf(filesDir, f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (string name in names)
            {
                string full = Path.Combine(filesDir, name.Replace('/', Path.DirectorySeparatorChar));
                using var stream = File.OpenRead(full);
                byte[] hash = SHA256.HashData(stream);
                HashSegment(sha, name.ToLowerInvariant(), hash);
            }
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    /// <summary>正式动作的内容哈希（含动作自己的 <c>files/</c>）。</summary>
    public static string HashActionContent(string actionId, ActionProgram program) =>
        HashContent(program, ActionStore.ResourceRootFor(actionId));

    /// <summary>一个 Program 的内容哈希（promote 判断来源动作是否被用户改过）。</summary>
    public static string HashProgram(ActionProgram program)
    {
        byte[] canonical = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(program, Json));
        return Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
    }

    // ============ 内部 ============

    private static object LockOf(string id)
    {
        lock (LocksGate)
        {
            if (!Locks.TryGetValue(id, out var gate))
                Locks[id] = gate = new object();
            return gate;
        }
    }

    private static void RequireRevision(string id, string? current, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return;
        if (current == null)
            throw new DraftConflictException($"草稿 {id} 还没有可用的内容，先重新读取再写");
        if (!string.Equals(expected.Trim(), current, StringComparison.OrdinalIgnoreCase))
            throw new DraftConflictException(
                $"草稿 {id} 的内容已被改动（当前 revision {current[..12]}，期望 {expected.Trim()[..Math.Min(12, expected.Trim().Length)]}）。先重新读取，再基于最新内容修改");
    }

    private static void Snapshot(string id, string name)
    {
        string dir = Path.Combine(HistoryDir(id), name);
        if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, recursive: true);
        System.IO.Directory.CreateDirectory(dir);

        File.Copy(ProgramPath(id), Path.Combine(dir, "program.json"), overwrite: true);
        string filesDir = FilesDir(id);
        if (System.IO.Directory.Exists(filesDir))
            CopyDir(filesDir, Path.Combine(dir, "files"));
    }

    /// <summary>history 只留最近 3 份（与 <c>.bak-*</c> 的既有约定一致）。</summary>
    private static void PruneHistory(string id, int keep = 3)
    {
        string dir = HistoryDir(id);
        if (!System.IO.Directory.Exists(dir)) return;

        foreach (string old in System.IO.Directory.EnumerateDirectories(dir)
                     .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                     .Skip(keep))
        {
            try { System.IO.Directory.Delete(old, recursive: true); }
            catch { /* 被占用时留着，下次再清 */ }
        }
    }

    private static void WriteJson<T>(string path, T value, bool createNew = false) =>
        AtomicFile.WriteJson(path, value, Json, overwrite: !createNew);

    private static void HashSegment(SHA256 sha, string name, byte[] content)
    {
        byte[] head = Encoding.UTF8.GetBytes($"{name}\0{content.Length}\0");
        sha.TransformBlock(head, 0, head.Length, null, 0);
        sha.TransformBlock(content, 0, content.Length, null, 0);
    }

    private static void CopyDir(string src, string dest)
    {
        System.IO.Directory.CreateDirectory(dest);
        foreach (string file in System.IO.Directory.EnumerateFiles(src))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in System.IO.Directory.EnumerateDirectories(src))
            CopyDir(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    private static string RelativeOf(string root, string file) =>
        Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');

    private static string NormalizeRelative(string? path)
    {
        string raw = (path ?? "").Trim();
        if (raw.Length == 0)
            throw new ActionException("草稿文件路径为空");
        if (Path.IsPathRooted(raw))
            throw new ActionException($"草稿文件路径不能是绝对路径：{path}");

        string rel = raw.Replace('\\', '/');
        while (rel.StartsWith("./", StringComparison.Ordinal)) rel = rel[2..];
        rel = rel.Trim('/');

        if (rel.Length == 0)
            throw new ActionException("草稿文件路径为空");
        if (rel.Contains(':'))
            throw new ActionException($"草稿文件路径不能是绝对路径：{path}");
        if (rel.Split('/').Any(part => part == ".." || part == "." || part.Length == 0))
            throw new ActionException($"草稿文件路径不合法：{path}");
        return rel;
    }

    /// <summary>新草稿 Id：ULID（不做向后兼容，不再用 12 位 hex）。</summary>
    public static string NewId() => IdFactory.NewId(id => System.IO.Directory.Exists(DirectoryOf(id)));

    /// <summary>id 只认 26 位小写 ULID（目录名，绝不能带路径字符）。</summary>
    public static bool IsValidId(string? id) => IdFactory.IsValid(id);

    private static string NormalizeId(string? id)
    {
        string value = (id ?? "").Trim().ToLowerInvariant();
        if (!IsValidId(value)) throw new ActionException($"草稿 id 不合法：{id}");
        return value;
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
}
