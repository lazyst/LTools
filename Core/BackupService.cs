using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.UserUi;

namespace LTools.Core;

/// <summary>
/// 配置备份（导出 / 导入 .ltbak）：一个 zip 同时打包 <c>configs/</c>（分域配置；旧备份是单文件
/// <c>LTools.json</c>）+ 动作目录 <c>actions/</c>（动作体与它自己的模板图）+ 用户资源目录
/// <c>resources/</c> + 速记目录 <c>速记/</c> + AI 暂存区 <c>staging/</c>。
/// 打包哪些目录由<b>目录白名单</b>（<see cref="BackupDomain"/>）决定，manifest 的 <c>includes</c>
/// 也只声明实际打进包里的域；<c>cache/</c>、<c>ai/</c>、<c>api/</c>、<c>logs/</c> 这类运行数据永远不进备份。
/// 导入为整体替换（仅替换备份包含的项），旧数据先改名为 <c>.bak-时间戳</c>；
/// 导入前由 <see cref="Inspect"/> 扫描可执行文件并列出引用 <c>resources</c> 的动作，
/// 交给调用方弹警告——导入备份等于可能以管理员权限运行外来脚本。
/// 另有 <see cref="ExportAction"/>：只打包一个动作目录（<c>.ltact</c>）。
/// 所有方法同步执行且阻塞，调用方应放在后台线程。
/// </summary>
internal static class BackupService
{
    /// <summary>备份文件扩展名（本质 zip）。</summary>
    public const string Extension = ".ltbak";

    /// <summary>单个动作导出的扩展名（本质 zip：manifest + action.json + files/）。</summary>
    public const string ActionExtension = ".ltact";

    /// <summary>导出体积超过该值时调用方应先确认。</summary>
    public const long ExportWarnBytes = 50 * 1024 * 1024;

    private const string FormatId = "ltools-backup";
    private const string ActionFormatId = "ltools-action";
    private const int FormatVersion = 1;

    /// <summary>单动作包格式版本：v2 起带 <c>dependencies</c> 与 <c>subactions/</c>；v3 起带自定义图标 <c>icons/</c>。</summary>
    private const int ActionFormatVersion = 3;

    /// <summary>视为可执行 / 可被动作以管理员权限运行的扩展名。</summary>
    private static readonly HashSet<string> ExecExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".com", ".scr", ".lnk", ".wsf", ".jar", ".dll",
    };

    // —— manifest ——
    private static readonly JsonSerializerOptions ManifestOpt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class Manifest
    {
        public string Format { get; set; } = "";
        public int FormatVersion { get; set; }
        public string AppVersion { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public List<string> Includes { get; set; } = new();

        /// <summary>单个动作导出（<see cref="ActionFormatId"/>）时的来源动作。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ActionId { get; set; }

        /// <summary>同上的动作名（导出时就近取，导入端不必再解析 action.json）。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ActionName { get; set; }

        /// <summary>单动作包里的公共子动作依赖（v2）；完整备份没有这一项。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ActionDependency>? Dependencies { get; set; }
    }

    private sealed class ActionDependency
    {
        public string Key { get; set; } = "";
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Revision { get; set; } = "";
        public int InputCount { get; set; }
        public int OutputCount { get; set; }
        public int FileCount { get; set; }
    }

    /// <summary>解压后包里的一个公共子动作依赖：清单声明 + 定义 + 它的素材目录。</summary>
    private sealed record PackagedDependency(ActionDependency Declared, SubActionDef Def, string FilesDir);

    /// <summary>
    /// 一个备份域 = 数据根下一个目录：manifest 键、zip 内目录名、源目录。
    /// </summary>
    /// <remarks>
    /// <b>目录白名单</b>：能进备份的目录只来自这张表（见 <see cref="BuildPlan"/>），
    /// 新增一类要备份的目录就在这里加一行——导出、体积估算、manifest 声明自动跟上，
    /// 不需要再改三处。表里没列的目录（<c>cache/</c>、<c>ai/</c>、<c>logs/</c>…）永远不进备份。
    /// </remarks>
    private sealed record BackupDomain(string Key, string Entry, string Dir);

    /// <summary>一次导出要打包的东西（配置单独处理：旧布局是单文件，新布局是 <c>configs/</c>）。</summary>
    private sealed class ExportPlan
    {
        public string ConfigDir { get; init; } = "";
        public List<BackupDomain> Domains { get; } = new();
    }

    /// <summary>备份清单信息（导入预检结果的一部分，供 UI 展示）。</summary>
    public sealed class BackupManifestInfo
    {
        public string AppVersion { get; init; } = "";
        public string CreatedAt { get; init; } = "";
        public List<string> Includes { get; init; } = new();
        public bool HasResources { get; init; }
        public bool HasNotes { get; init; }
        public bool HasStaging { get; init; }
        public bool HasActions { get; init; }
        public bool HasState { get; init; }

        /// <summary>备份里带了 <c>subactions/</c> 全局子动作库。</summary>
        public bool HasSubActions { get; init; }

        /// <summary>备份里带了 <c>icons/</c> 自定义图标库。</summary>
        public bool HasIcons { get; init; }
    }

    /// <summary>导入预检结果：解压到临时目录后的扫描信息；调用方确认后由 <see cref="Import"/> 执行替换。</summary>
    public sealed class ImportPreview
    {
        public string StagingDir { get; init; } = "";
        public BackupManifestInfo Manifest { get; init; } = new();
        public bool IncludeResources { get; init; }
        public bool IncludeNotes { get; init; }
        public bool IncludeStaging { get; init; }

        /// <summary>备份里带了 <c>state/</c> 跨动作状态。</summary>
        public bool IncludeState { get; init; }

        /// <summary>备份里带了 <c>configs/</c> 配置目录。</summary>
        public bool IncludeConfig { get; init; }

        /// <summary>备份里带了 <c>actions/</c> 动作目录。</summary>
        public bool IncludeActions { get; init; }

        /// <summary>备份里带了 <c>subactions/</c> 全局子动作库。</summary>
        public bool IncludeSubActions { get; init; }

        /// <summary>备份里带了 <c>icons/</c> 自定义图标库。</summary>
        public bool IncludeIcons { get; init; }
        public int ExecutableCount { get; init; }
        public List<string> ResourceActionRefs { get; init; } = new(); // "名称 — 片段"
        public long SizeBytes { get; init; }
    }

    // ============ 导出 ============

    /// <summary>估算将要打包的字节数（调用方用于体积提示）。</summary>
    public static long EstimateSize(bool includeResources, bool includeNotes)
    {
        var plan = BuildPlan(includeResources, includeNotes);
        long total = DirSize(plan.ConfigDir);
        foreach (var domain in plan.Domains) total += DirSize(domain.Dir);
        return total;
    }

    /// <summary>
    /// 按目录白名单决定这次打包什么：配置 / 动作总是带上；资源目录、速记按勾选；
    /// AI 暂存区存在就带上（用户感受不到这个选项）。
    /// </summary>
    private static ExportPlan BuildPlan(bool includeResources, bool includeNotes, string? iconsDir = null)
    {
        string cfgPath = ConfigLocator.FindPath();
        var plan = new ExportPlan { ConfigDir = ConfigBundle.ConfigDir(cfgPath) };

        if (ActionStore.HasStore(cfgPath))
            plan.Domains.Add(new BackupDomain("actions", "actions", ActionStore.Root(cfgPath)));
        if (includeResources)
            plan.Domains.Add(new BackupDomain("resources", "resources", AppPaths.ResourceDir));
        if (includeNotes)
            plan.Domains.Add(new BackupDomain("notes", "速记", AppPaths.NotesDir));
        // 操作指南：录制生成的图文步骤，图片也是用户资产（换机后正文里还指着它们）。
        if (Directory.Exists(AppPaths.GuidesDir))
            plan.Domains.Add(new BackupDomain("guides", "guides", AppPaths.GuidesDir));
        if (Directory.Exists(DraftStore.Root))
            plan.Domains.Add(new BackupDomain("staging", "staging", DraftStore.Root));
        if (Directory.Exists(AppPaths.StateDir))
            plan.Domains.Add(new BackupDomain("state", "state", AppPaths.StateDir));
        // 子动作库：动作里的 sub.run 只存 id，漏了这个目录换机后全部报「找不到子动作」。
        if (Directory.Exists(SubActionStore.DirectoryPath))
            plan.Domains.Add(new BackupDomain("subactions", "subactions", SubActionStore.DirectoryPath));
        // 采集历史：截图 / 识别的成品图与文字，属于用户资产。
        if (Directory.Exists(CaptureCatalog.Root))
            plan.Domains.Add(new BackupDomain("captures", "captures", CaptureCatalog.Root));
        // 贴图历史：贴到屏幕上的图与落点（管理页 / 历史恢复用），同属用户资产。
        if (Directory.Exists(PinStore.Root))
            plan.Domains.Add(new BackupDomain("pins", "pins", PinStore.Root));
        // 自定义图标库：动作里的 custom:<sha16> 引用它，属于用户资产；存在就总是随备份。
        string iconDir = iconsDir ?? AppPaths.IconsDir;
        if (Directory.Exists(iconDir))
            plan.Domains.Add(new BackupDomain("icons", "icons", iconDir));
        return plan;
    }

    /// <summary>自测用：确认备份计划会把存在的 <c>icons/</c> 域加入（不触碰真实数据根）。</summary>
    internal static bool PlanIncludesIcons(string iconsDir) =>
        BuildPlan(false, false, iconsDir).Domains.Any(d => d.Key == "icons");

    /// <summary>导出备份到 destPath；配置始终包含，资源目录 / 速记按参数决定。</summary>
    public static void Export(string destPath, bool includeResources, bool includeNotes)
    {
        // 配置总是打包 configs/；用户从未保存过配置时先按当前内存态补一份，否则备份里会缺配置。
        string cfgPath = ConfigLocator.FindPath();
        if (!ConfigBundle.IsFullySplit(cfgPath))
            ConfigBundle.SaveDomains(cfgPath, AppConfig.Load(cfgPath), ConfigDomain.all);

        var plan = BuildPlan(includeResources, includeNotes);
        WriteZip(destPath, zip =>
        {
            AddDir(zip, plan.ConfigDir, "configs");
            foreach (var domain in plan.Domains) AddDir(zip, domain.Dir, domain.Entry);

            AddText(zip, "manifest.json", BuildManifest(plan));
        });
    }

    /// <summary>
    /// 导出单个动作：<c>manifest.json</c> + <c>action.json</c> + <c>files/…</c>，
    /// 内容就是 <c>actions/&lt;id&gt;/</c> 这一份目录（动作体与它自己的模板图 / 脚本）。
    /// </summary>
    public static void ExportAction(string actionId, string destPath) =>
        ExportActionAt(ConfigLocator.FindPath(), actionId, destPath);

    /// <summary>同 <see cref="ExportAction"/>，但锚点由调用方给（自测 / 工具用临时目录）。</summary>
    internal static void ExportActionAt(string anchorPath, string actionId, string destPath)
    {
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException("动作 Id 不能为空", nameof(actionId));
        string cfgPath = anchorPath;
        string json = ActionStore.ActionPath(cfgPath, actionId);
        if (!File.Exists(json)) throw new FileNotFoundException("动作不存在", json);

        ActionDto? action = null;
        try
        {
            action = JsonSerializer.Deserialize<ActionDto>(
                File.ReadAllText(json, Encoding.UTF8), ConfigBundle.Options);
        }
        catch { /* 名字只用于 manifest 展示，读不出来不影响导出 */ }

        string name = action?.Name ?? "";
        var dependencies = CollectDependencies(action?.Program, ActionStore.FilesDir(cfgPath, actionId));
        var customIcons = CollectCustomIcons(action, dependencies);

        var manifest = new Manifest
        {
            Format = ActionFormatId,
            FormatVersion = ActionFormatVersion,
            AppVersion = AppVersion,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Includes = BuildActionIncludes(dependencies.Count > 0, customIcons.Count > 0),
            ActionId = actionId,
            ActionName = name,
            Dependencies = dependencies.Count == 0
                ? null
                : dependencies.Select((pair, index) => new ActionDependency
                {
                    Key = "d" + index,
                    Id = pair.Id,
                    Name = pair.Def.Name ?? pair.Id,
                    Revision = SubActionStore.Revision(pair.Id) ?? "",
                    InputCount = pair.Def.Variables.Count(v => v.Direction == VariableDirection.input),
                    OutputCount = pair.Def.Variables.Count(v => v.Direction == VariableDirection.output),
                    FileCount = SubActionStore.ListFiles(pair.Id).Count,
                }).ToList(),
        };

        WriteZip(destPath, zip =>
        {
            AddFile(zip, json, "action.json");
            AddDir(zip, ActionStore.FilesDir(cfgPath, actionId), "files");

            foreach (string sha16 in customIcons)
            {
                IconFile? file = IconStore.Find(sha16);
                if (file != null && File.Exists(file.Path))
                    AddFile(zip, file.Path, "icons/" + file.FileName);
            }

            for (int i = 0; i < dependencies.Count; i++)
            {
                string key = "d" + i;
                AddText(zip, $"subactions/{key}/subaction.json",
                    JsonSerializer.Serialize(dependencies[i].Def, SubActionStore.JsonOptions));
                AddDir(zip, SubActionStore.FilesDir(dependencies[i].Id), $"subactions/{key}/files");
            }

            AddText(zip, "manifest.json", JsonSerializer.Serialize(manifest, ManifestOpt));
        });
    }

    private static List<string> BuildActionIncludes(bool hasDependencies, bool hasIcons)
    {
        var includes = new List<string> { "action" };
        if (hasDependencies) includes.Add("subactions");
        if (hasIcons) includes.Add("icons");
        return includes;
    }

    /// <summary>收集单动作包里要携带的自定义图标 sha16（动作 / 动作体 / 本地子动作 / 公共子动作依赖）。</summary>
    private static List<string> CollectCustomIcons(ActionDto? action,
        IReadOnlyList<(string Id, SubActionDef Def)> dependencies)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? icon)
        {
            if (IconStore.TryParse(icon, out string sha16) && seen.Add(sha16))
                result.Add(sha16);
        }

        Add(action?.Icon);
        Add(action?.Program?.Icon);
        if (action?.Program != null)
            foreach (SubActionDef local in action.Program.SubActions)
                Add(local.Icon);
        foreach (var (_, def) in dependencies)
            Add(def.Icon);
        return result;
    }

    /// <summary>
    /// 收集动作依赖的公共子动作闭包（动作内子动作不算依赖）。动态引用无法重映射，直接拒绝导出。
    /// </summary>
    internal static List<(string Id, SubActionDef Def)> CollectDependencies(ActionProgram? program, string? resourceRoot = null)
    {
        var found = new List<(string Id, SubActionDef Def)>();
        if (program == null) return found;

        var localIds = new HashSet<string>(
            program.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        EnsureStaticReferences(program, resourceRoot);

        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<string>();
        void Enqueue(IEnumerable<(string Id, string Where)> references)
        {
            foreach (var (id, _) in references)
                if (!localIds.Contains(id) && queued.Add(id))
                    pending.Add(id);
        }

        Enqueue(SubActionRefs.Of(program, resourceRoot));

        for (int i = 0; i < pending.Count; i++)
        {
            string id = pending[i];
            SubActionDef def = SubActionStore.Load(id)
                ?? throw new InvalidDataException(
                    $"动作依赖的公共子动作不存在：{id}（先安装它，或把那段拆成动作内子动作）");

            found.Add((id, def));
            string root = SubActionStore.FilesDir(id);
            EnsureStaticReferences(def, root);
            Enqueue(SubActionRefs.Of(def, root));
        }

        return found;
    }

    /// <summary>导出前确认所有子动作引用都是字面量：变量拼出来的无法确认依赖，也无法在导入时改 id。</summary>
    private static void EnsureStaticReferences(ActionProgram program, string? resourceRoot)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);

        foreach (SubActionDef local in program.SubActions)
        {
            steps.Clear();
            ProgramWalker.CollectSteps(local.Steps, "/steps", $"子动作「{local.Name}」", 1, steps);
            foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);
        }
    }

    private static void EnsureStaticReferences(SubActionDef def, string? resourceRoot)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);
    }

    private static void EnsureStaticStep(Step step, string label, string? resourceRoot)
    {
        if (step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase))
        {
            if (step.In.ContainsKey("subAction") && ProgramWalker.LiteralText(step, "subAction") == null)
                throw new InvalidDataException(
                    $"「{label}」的 sub.run 子动作是变量，导出时无法确认依赖；请改成字面量 id 后再导出");
        }

        if (step.In.ContainsKey("tickAction") && ProgramWalker.LiteralText(step, "tickAction") == null)
            throw new InvalidDataException(
                $"「{label}」的定时子动作是变量，导出时无法确认依赖；请改成字面量后再导出");

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) return;
        if (step.In.TryGetValue("xaml", out StepArg? arg) && arg.Kind != StepArgKind.literal)
            throw new InvalidDataException(
                $"「{label}」的 XAML 是变量，导出时无法确认里面的子动作引用；请改成字面量后再导出");

        // 界面在文件里：文件里的引用同样要在导出时能改 id，所以文件必须能读、且内容是字面量。
        string? file = ProgramWalker.LiteralText(step, "xamlFile");
        string fileXaml = "";
        if (step.In.ContainsKey("xamlFile") && file == null)
            throw new InvalidDataException(
                $"「{label}」的 XAML 文件路径是变量，导出时无法确认里面的子动作引用；请改成字面量后再导出");

        if (!string.IsNullOrWhiteSpace(file))
        {
            fileXaml = UnitFile.TryRead(file, resourceRoot)
                ?? throw new InvalidDataException(
                    $"「{label}」的 XAML 文件读不出来（{file}），导出时无法确认里面的子动作引用");
        }

        string xaml = (arg?.Kind == StepArgKind.literal ? arg.Literal.AsText() : "") + "\n" + fileXaml;
        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            if (action.Contains("${", StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"「{label}」的 XAML 事件里有变量引用，导出时无法确认依赖；请改成字面量后再导出");
        }
    }

    // ============ 单动作导入（.ltact）============

    /// <summary>单动作导入的预检信息（<c>.ltact</c>）；确认后由 <see cref="ImportActionAt"/> 搬进动作库。</summary>
    public sealed class ActionImportPreview
    {
        public string StagingDir { get; init; } = "";
        public string Name { get; init; } = "";
        public string AppVersion { get; init; } = "";
        public int FileCount { get; init; }
        public int ExecutableCount { get; init; }
        public long SizeBytes { get; init; }

        /// <summary>包里的公共子动作依赖（v2）。</summary>
        public IReadOnlyList<ActionDependencyInfo> Dependencies { get; init; } = Array.Empty<ActionDependencyInfo>();

        /// <summary>动作引用了但包内 / 本机图标库都找不到的自定义图标引用（导入后会回退默认图标）。</summary>
        public IReadOnlyList<string> MissingCustomIcons { get; init; } = Array.Empty<string>();

        public int DependencyFileCount { get; init; }
        public int DependencyExecutableCount { get; init; }
    }

    /// <summary>预检里的一个公共子动作依赖。</summary>
    public sealed class ActionDependencyInfo
    {
        public string Name { get; init; } = "";
        public int InputCount { get; init; }
        public int OutputCount { get; init; }
        public int FileCount { get; init; }

        /// <summary>目标机已有同内容子动作，导入时直接复用，不会新建。</summary>
        public bool Reused { get; init; }
    }

    /// <summary>解压并校验一个单动作包；不改动动作库。失败抛 <see cref="InvalidDataException"/>。</summary>
    public static ActionImportPreview InspectAction(string srcPath)
    {
        if (!File.Exists(srcPath)) throw new FileNotFoundException("动作文件不存在", srcPath);

        string parent = Path.Combine(AppPaths.CacheDir, "transfers");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, "action-" + IdFactory.ShortId(4));
        try
        {
            // .NET 的 ExtractToDirectory 内置 zip-slip（路径越界）校验。
            ZipFile.ExtractToDirectory(srcPath, staging);

            string manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidDataException("不是有效的 LTools 动作：缺少 manifest.json");
            var manifest = JsonSerializer.Deserialize<Manifest>(
                File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
                ?? throw new InvalidDataException("动作清单解析失败");
            if (!string.Equals(manifest.Format, ActionFormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不是有效的 LTools 动作：格式标识不符");
            if (manifest.FormatVersion != ActionFormatVersion)
            {
                throw new InvalidDataException(manifest.FormatVersion > ActionFormatVersion
                    ? "动作文件来自更新版本，请升级 LTools 后再导入"
                    : "动作文件格式版本过旧（当前需要 v3，包含自定义图标文件），请用新版本重新导出");
            }

            string actionJson = Path.Combine(staging, "action.json");
            if (!File.Exists(actionJson))
                throw new InvalidDataException("不是有效的 LTools 动作：缺少 action.json");
            ActionDto dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(
                          File.ReadAllText(actionJson, Encoding.UTF8), ConfigBundle.Options)
                      ?? throw new InvalidDataException("action.json 是空的");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("action.json 解析失败：" + ex.Message, ex);
            }
            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new InvalidDataException("动作没有名字，无法导入");

            int files = 0, executables = 0;
            string filesDir = Path.Combine(staging, "files");
            if (Directory.Exists(filesDir))
            {
                foreach (string file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
                {
                    files++;
                    if (ExecExtensions.Contains(Path.GetExtension(file))) executables++;
                }
            }

            List<PackagedDependency> packages = LoadPackages(staging);
            var resolver = PackageResolver(packages);
            Dictionary<string, SubActionDef> stored = StoredImportHashes();
            Dictionary<string, string> packagedIcons = LoadPackagedIcons(staging);
            List<string> missingIcons = FindMissingCustomIcons(dto, packages, packagedIcons);

            var dependencies = new List<ActionDependencyInfo>();
            int dependencyFiles = 0, dependencyExecutables = 0;

            foreach (PackagedDependency package in packages)
            {
                int depFileCount = 0, depExecutables = 0;
                if (Directory.Exists(package.FilesDir))
                {
                    foreach (string file in Directory.EnumerateFiles(
                                 package.FilesDir, "*", SearchOption.AllDirectories))
                    {
                        depFileCount++;
                        if (ExecExtensions.Contains(Path.GetExtension(file))) depExecutables++;
                    }
                }

                string hash = SubActionStore.ImportHash(package.Def, package.FilesDir, resolver);
                dependencies.Add(new ActionDependencyInfo
                {
                    Name = string.IsNullOrWhiteSpace(package.Def.Name)
                        ? package.Declared.Id
                        : package.Def.Name,
                    InputCount = package.Def.Variables.Count(v => v.Direction == VariableDirection.input),
                    OutputCount = package.Def.Variables.Count(v => v.Direction == VariableDirection.output),
                    FileCount = depFileCount,
                    Reused = stored.ContainsKey(hash),
                });
                dependencyFiles += depFileCount;
                dependencyExecutables += depExecutables;
            }

            return new ActionImportPreview
            {
                StagingDir = staging,
                Name = dto.Name.Trim(),
                AppVersion = manifest.AppVersion,
                FileCount = files,
                ExecutableCount = executables,
                SizeBytes = DirSize(staging),
                Dependencies = dependencies,
                MissingCustomIcons = missingIcons,
                DependencyFileCount = dependencyFiles,
                DependencyExecutableCount = dependencyExecutables,
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    private static bool IsSafePackageKey(string? key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0 || key.Length > 40) return false;
        return key.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
    }

    /// <summary>
    /// 把预检解压出来的动作搬进动作库：换新 Id / 名字，<c>files/</c> 一起复制。
    /// </summary>
    /// <remarks>只写文件，不登记、不落盘；调用方随后走 <see cref="ConfigStore.AddAction"/> + <c>Save</c>。</remarks>
    public static ActionDto ImportActionAt(string anchorPath, ActionImportPreview preview,
        string actionId, string name) =>
        ImportActionAt(anchorPath, preview, actionId, name, out _);

    /// <summary>
    /// 同 <see cref="ImportActionAt(string, ActionImportPreview, string, string)"/>，
    /// 额外返回本次新建的公共子动作 Id（调用方 AddAction 失败时据此回滚）。
    /// </summary>
    public static ActionDto ImportActionAt(string anchorPath, ActionImportPreview preview,
        string actionId, string name, out IReadOnlyList<string> createdSubActionIds)
    {
        if (preview == null) throw new ArgumentNullException(nameof(preview));
        if (!ActionStore.IsSafeId(actionId))
            throw new ActionException("动作 Id 不能当目录名：" + actionId);
        if (string.IsNullOrWhiteSpace(name))
            throw new ActionException("动作名不能为空");

        string actionJson = Path.Combine(preview.StagingDir, "action.json");
        ActionDto dto = JsonSerializer.Deserialize<ActionDto>(
                            File.ReadAllText(actionJson, Encoding.UTF8), ConfigBundle.Options)
                        ?? throw new InvalidDataException("action.json 是空的");

        var created = new List<string>();
        try
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ImportDependencies(preview.StagingDir, map, created);

            // 先改导入的子动作之间的引用，再改动作；复用的子动作已经是目标机现状，不动。
            foreach (string id in created)
            {
                SubActionDef def = SubActionStore.Load(id)
                    ?? throw new InvalidDataException($"刚导入的子动作读不出来：{id}");
                string root = SubActionStore.FilesDir(id);
                if (SubActionRefRewriter.Apply(def, map, resourceRoot: root) > 0) SubActionStore.Save(def);
                VerifyRefs(def, root);
            }

            var localIds = new HashSet<string>(
                dto.Program?.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0)
                ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            if (dto.Program != null)
            {
                string actionFiles = Path.Combine(preview.StagingDir, "files");
                SubActionRefRewriter.Apply(dto.Program, map, localIds, actionFiles);
                VerifyRefs(dto.Program, localIds, actionFiles);
            }

            // 自定义图标：包内 icons/<file>.png 若本机没有同 hash 文件则复制进全局 icons/；缺文件则动作图标回退 app。
            Dictionary<string, string> packagedIcons = LoadPackagedIcons(preview.StagingDir);
            foreach (var (sha16, path) in packagedIcons)
                if (!IconStore.Exists(sha16))
                    IconStore.InstallPackaged(path, sha16, out _);

            dto.Id = actionId;
            dto.Name = name.Trim();
            dto.Icon = string.IsNullOrWhiteSpace(dto.Icon) ? IconCatalog.Default : dto.Icon;
            if (IconStore.IsCustomLike(dto.Icon)
                && (!IconStore.TryParse(dto.Icon, out string importedSha) || !IconStore.Exists(importedSha)))
            {
                AppLog.Warn("Import", $"动作包缺少自定义图标 {dto.Icon}，导入后回退默认图标");
                dto.Icon = IconCatalog.Default;
            }
            if (dto.Program != null)
            {
                dto.Program.Id = actionId;
                dto.Program.Name = dto.Name;
                dto.Program.Icon = dto.Icon;
            }

            // files/ 可能不存在（纯动作没有素材）；CopyFilesFrom 自带跨动作硬链接去重。
            string filesDir = Path.Combine(preview.StagingDir, "files");
            if (Directory.Exists(filesDir))
                ActionStore.CopyFilesFrom(anchorPath, actionId, filesDir);

            createdSubActionIds = created;
            return dto;
        }
        catch
        {
            RollbackImportedSubActions(created);
            throw;
        }
    }

    /// <summary>包内 <c>icons/</c> 里的规范化 PNG：按内容哈希建 <c>sha16 → 路径</c> 映射。</summary>
    private static Dictionary<string, string> LoadPackagedIcons(string staging)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string dir = Path.Combine(staging, "icons");
        if (!Directory.Exists(dir)) return map;
        foreach (string file in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (new FileInfo(file).Length > IconStore.MaxFileBytes * 2) continue;
                string sha16 = IconStore.Sha16OfContent(File.ReadAllBytes(file));
                map.TryAdd(sha16, file);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"读取动作包里的图标失败（{Path.GetFileName(file)}）：{ex.Message}");
            }
        }

        return map;
    }

    /// <summary>动作 / 动作内子动作 / 本地子动作 / 依赖引用的 custom: 中，本机和包内都找不到的那些。</summary>
    private static List<string> FindMissingCustomIcons(ActionDto dto, List<PackagedDependency> packages,
        Dictionary<string, string> packagedIcons)
    {
        var refs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? icon)
        {
            string value = (icon ?? "").Trim();
            if (!IconStore.IsCustomLike(value)) return;
            if (seen.Add(value)) refs.Add(value);
        }

        Add(dto.Icon);
        Add(dto.Program?.Icon);
        if (dto.Program != null)
            foreach (SubActionDef local in dto.Program.SubActions) Add(local.Icon);
        foreach (PackagedDependency package in packages) Add(package.Def.Icon);

        var missing = new List<string>();
        foreach (string reference in refs)
        {
            if (IconStore.TryParse(reference, out string sha16)
                && (packagedIcons.ContainsKey(sha16) || IconStore.Exists(sha16)))
                continue;
            missing.Add(reference);
        }

        return missing;
    }

    /// <summary>解析包里的公共子动作依赖：校验 key / id / 定义，读素材目录路径。</summary>
    private static List<PackagedDependency> LoadPackages(string staging)
    {
        string manifestPath = Path.Combine(staging, "manifest.json");
        var manifest = JsonSerializer.Deserialize<Manifest>(
            File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
            ?? throw new InvalidDataException("动作清单解析失败");

        var packages = new List<PackagedDependency>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ActionDependency declared in manifest.Dependencies ?? new List<ActionDependency>())
        {
            if (!IsSafePackageKey(declared.Key) || !seenKeys.Add(declared.Key))
                throw new InvalidDataException("动作包里的依赖 key 不合法或重复：" + declared.Key);
            if (string.IsNullOrWhiteSpace(declared.Id) || !seenIds.Add(declared.Id))
                throw new InvalidDataException("动作包里的依赖 id 不合法或重复：" + declared.Id);

            string dir = Path.Combine(staging, "subactions", declared.Key);
            string json = Path.Combine(dir, "subaction.json");
            if (!File.Exists(json))
                throw new InvalidDataException($"动作包缺少依赖文件：subactions/{declared.Key}/subaction.json");

            SubActionDef def;
            try
            {
                def = JsonSerializer.Deserialize<SubActionDef>(
                          File.ReadAllText(json, Encoding.UTF8), SubActionStore.JsonOptions)
                      ?? throw new InvalidDataException("subaction.json 是空的");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    $"依赖 {declared.Key} 的定义解析失败：{ex.Message}", ex);
            }

            packages.Add(new PackagedDependency(declared, def, Path.Combine(dir, "files")));
        }

        return packages;
    }

    /// <summary>包内 id 先在包里找，包外的落回本机子动作库；给导入哈希解析依赖用。</summary>
    private static Func<string, (SubActionDef Def, string? FilesDir)?> PackageResolver(
        List<PackagedDependency> packages)
    {
        var byOldId = new Dictionary<string, PackagedDependency>(StringComparer.OrdinalIgnoreCase);
        foreach (PackagedDependency package in packages) byOldId[package.Declared.Id] = package;

        return id =>
        {
            if (byOldId.TryGetValue(id, out PackagedDependency? local))
                return (local.Def, local.FilesDir);

            SubActionDef? stored = SubActionStore.Load(id);
            return stored == null ? null : (stored, SubActionStore.FilesDir(id));
        };
    }

    /// <summary>本机现有子动作按导入哈希建索引（一次算完，整包判断复用）。</summary>
    private static Dictionary<string, SubActionDef> StoredImportHashes()
    {
        var index = new Dictionary<string, SubActionDef>(StringComparer.OrdinalIgnoreCase);
        var resolve = StoreResolver();
        foreach (SubActionDef stored in SubActionStore.LoadAll())
        {
            try
            {
                index.TryAdd(
                    SubActionStore.ImportHash(stored, SubActionStore.FilesDir(stored.Id), resolve),
                    stored);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"计算子动作 {stored.Id} 的导入哈希失败：{ex.Message}");
            }
        }

        return index;
    }

    private static Func<string, (SubActionDef Def, string? FilesDir)?> StoreResolver() => id =>
    {
        SubActionDef? stored = SubActionStore.Load(id);
        return stored == null ? null : (stored, SubActionStore.FilesDir(id));
    };

    private static void ImportDependencies(string staging, Dictionary<string, string> map,
        List<string> created)
    {
        List<PackagedDependency> packages = LoadPackages(staging);
        if (packages.Count == 0) return;

        var resolver = PackageResolver(packages);
        Dictionary<string, SubActionDef> stored = StoredImportHashes();

        // 导入哈希与 id 无关：整包一次判断复用，环里的成员也能对上，不依赖拓扑顺序。
        foreach (PackagedDependency package in packages)
        {
            string hash = SubActionStore.ImportHash(package.Def, package.FilesDir, resolver);
            if (stored.TryGetValue(hash, out SubActionDef? existing))
                map[package.Declared.Id] = existing.Id;
        }

        // 剩下的是要新建的：先分配新 id，引用才能一次改到位。
        var pending = packages.Where(p => !map.ContainsKey(p.Declared.Id)).ToList();
        foreach (PackagedDependency package in pending)
        {
            string newId = SubActionStore.NewId();
            map[package.Declared.Id] = newId;
            created.Add(newId);
        }

        // 被调用方先落盘、调用方后落盘；环里的成员互指也能各自拿到最终 id。
        var names = new HashSet<string>(
            SubActionStore.LoadAll().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
        foreach (int index in DependencyOrder(pending))
        {
            PackagedDependency package = pending[index];
            SubActionDef def = package.Def.Clone();
            def.Id = map[package.Declared.Id];
            def.Name = CopyNaming.Unique(
                string.IsNullOrWhiteSpace(def.Name) ? package.Declared.Id : def.Name, names);
            names.Add(def.Name);

            SubActionRefRewriter.Apply(def, map, resourceRoot: package.FilesDir);
            SubActionStore.Save(def, createNew: true, sourceFilesDir: package.FilesDir);
        }
    }

    private static List<int> DependencyOrder(List<PackagedDependency> packages)
    {
        var byOldId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < packages.Count; i++) byOldId[packages[i].Declared.Id] = i;

        var order = new List<int>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void Visit(int index)
        {
            string oldId = packages[index].Declared.Id;
            if (state.TryGetValue(oldId, out int mark) && mark != 0) return;

            state[oldId] = 1;
            foreach (var (target, _) in SubActionRefs.Of(packages[index].Def, packages[index].FilesDir))
            {
                if (string.Equals(target, oldId, StringComparison.OrdinalIgnoreCase)) continue;
                if (byOldId.TryGetValue(target, out int child)) Visit(child);
            }
            state[oldId] = 2;
            order.Add(index);
        }

        for (int i = 0; i < packages.Count; i++) Visit(i);
        return order;
    }

    private static void VerifyRefs(ActionProgram program, ISet<string>? localIds, string? resourceRoot)
    {
        foreach (var (id, where) in SubActionRefs.Of(program, resourceRoot))
        {
            if (localIds != null && localIds.Contains(id)) continue;
            if (SubActionStore.Load(id) == null)
                throw new InvalidDataException($"动作包导入后仍找不到子动作：{id}（{where}）");
        }
    }

    private static void VerifyRefs(SubActionDef def, string? resourceRoot)
    {
        foreach (var (id, where) in SubActionRefs.Of(def, resourceRoot))
            if (SubActionStore.Load(id) == null)
                throw new InvalidDataException($"动作包导入后仍找不到子动作：{id}（{where}）");
    }

    /// <summary>回滚本次导入新建的公共子动作（复用的不动）。</summary>
    public static void RollbackImportedSubActions(IEnumerable<string> ids)
    {
        foreach (string id in ids)
        {
            try { SubActionStore.Delete(id); }
            catch (Exception ex) { AppLog.Warn("Import", $"回滚子动作 {id} 失败：{ex.Message}"); }
        }
        SubActionStore.Invalidate();
    }

    /// <summary>导入一个单动作包：新 Id + 可避重名的名字，文件写进当前动作库（执行器侧）。</summary>
    public static ActionDto ImportAction(string srcPath) => ImportAction(srcPath, out _);

    public static ActionDto ImportAction(string srcPath, out IReadOnlyList<string> createdSubActionIds)
    {
        ActionImportPreview preview = InspectAction(srcPath);
        try
        {
            string actionId = ActionRegistry.NextId();
            string name = CopyNaming.Unique(preview.Name,
                ActionRegistry.All.Select(a => a.Name));
            return ImportActionAt(ConfigStore.Anchor, preview, actionId, name, out createdSubActionIds);
        }
        finally
        {
            CleanupAction(preview);
        }
    }

    /// <summary>清掉单动作预检留下的临时目录（<see cref="InspectAction"/> 的 staging）。</summary>
    public static void CleanupAction(ActionImportPreview? preview)
    {
        if (preview == null) return;
        try
        {
            if (Directory.Exists(preview.StagingDir)) Directory.Delete(preview.StagingDir, true);
        }
        catch
        {
            // 文件可能仍被占用：留给系统临时目录清理。
        }
    }

    // ============ 导入：预检 ============
    /// <summary>解压并校验备份，返回安全扫描信息；不改动任何现有数据。失败抛 <see cref="InvalidDataException"/>。</summary>
    public static ImportPreview Inspect(string srcPath)
    {
        if (!File.Exists(srcPath)) throw new FileNotFoundException("备份文件不存在", srcPath);
        string staging = Path.Combine(Path.GetTempPath(), "ltools-import-" + IdFactory.ShortId(4));
        try
        {
            // .NET 的 ExtractToDirectory 内置 zip-slip（路径越界）校验，越界条目会抛异常
            ZipFile.ExtractToDirectory(srcPath, staging);

            string manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath)) throw new InvalidDataException("不是有效的 LTools 备份：缺少 manifest.json");
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
                ?? throw new InvalidDataException("manifest.json 解析失败");
            if (!string.Equals(manifest.Format, FormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不是有效的 LTools 备份：格式标识不符");
            if (manifest.FormatVersion != FormatVersion)
                throw new InvalidDataException(manifest.FormatVersion > FormatVersion
                    ? "备份来自更新版本，请升级 LTools 后再导入"
                    : "备份格式版本过旧，无法导入");

            // 配置：备份里是 staging/configs/*.json，读不出来 = 备份损坏。
            string cfgPath = Path.Combine(staging, "LTools.json");
            string stagedCfgDir = ConfigBundle.ConfigDir(cfgPath);
            bool hasConfigDir = Directory.Exists(stagedCfgDir);
            if (hasConfigDir)
            {
                var stagedCfg = AppConfig.Load(cfgPath);
                if (stagedCfg.LoadFailed)
                    throw new InvalidDataException("备份里的配置无法解析（或文件已损坏）");
            }

            // includes 以 manifest 为准：即使目录为空（zip 无文件条目），导入也要整体替换成空目录
            var includes = manifest.Includes ?? new List<string>();
            bool hasResources = includes.Contains("resources", StringComparer.OrdinalIgnoreCase);
            bool hasNotes = includes.Contains("notes", StringComparer.OrdinalIgnoreCase);
            bool hasStaging = includes.Contains("staging", StringComparer.OrdinalIgnoreCase);
            bool hasState = includes.Contains("state", StringComparer.OrdinalIgnoreCase);
            bool hasSubActions = includes.Contains("subactions", StringComparer.OrdinalIgnoreCase)
                                 || Directory.Exists(Path.Combine(staging, "subactions"));
            bool hasActions = includes.Contains("actions", StringComparer.OrdinalIgnoreCase)
                              || Directory.Exists(Path.Combine(staging, "actions"));
            bool hasIcons = includes.Contains("icons", StringComparer.OrdinalIgnoreCase)
                            || Directory.Exists(Path.Combine(staging, "icons"));

            var refs = new List<string>();
            int execCount = 0;
            if (hasConfigDir)
            {
                var cfg = AppConfig.Load(cfgPath);
                foreach (var a in cfg.Actions ?? new List<ActionDto>())
                {
                    foreach (string s in ActionReferences.ResourcePaths(a))
                    {
                        if (string.IsNullOrWhiteSpace(s)) continue;
                        if (s.Replace('\\', '/').Contains("resources", StringComparison.OrdinalIgnoreCase))
                            refs.Add($"{a.Name} — {Truncate(s, 60)}");
                    }
                }
            }
            // 可执行文件扫描：resources 与动作目录（actions/<id>/files 也可能放脚本）。
            foreach (string dirName in new[] { "resources", "actions" })
            {
                string scanDir = Path.Combine(staging, dirName);
                if (!Directory.Exists(scanDir)) continue;
                foreach (var f in Directory.EnumerateFiles(scanDir, "*", SearchOption.AllDirectories))
                    if (ExecExtensions.Contains(Path.GetExtension(f))) execCount++;
            }

            return new ImportPreview
            {
                StagingDir = staging,
                Manifest = new BackupManifestInfo
                {
                    AppVersion = manifest.AppVersion,
                    CreatedAt = manifest.CreatedAt,
                    Includes = includes,
                    HasResources = hasResources,
                    HasNotes = hasNotes,
                    HasStaging = hasStaging,
                    HasActions = hasActions,
                    HasState = hasState,
                    HasSubActions = hasSubActions,
                    HasIcons = hasIcons,
                },
                IncludeResources = hasResources,
                IncludeNotes = hasNotes,
                IncludeStaging = hasStaging,
                IncludeState = hasState,
                IncludeConfig = hasConfigDir,
                IncludeActions = hasActions,
                IncludeSubActions = hasSubActions,
                IncludeIcons = hasIcons,
                ExecutableCount = execCount,
                ResourceActionRefs = refs,
                SizeBytes = DirSize(staging),
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    // ============ 导入：执行替换 ============

    /// <summary>执行整体替换（仅替换备份包含的项）；完成后由 <see cref="Cleanup"/> 清理临时目录。失败抛出并回滚。</summary>
    public static void Import(ImportPreview preview)
    {
        if (preview == null) throw new ArgumentNullException(nameof(preview));
        string ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string cfgPath = ConfigLocator.FindPath();

        // (dest, backup, isDir)：失败时按反序回滚——删除已写入的 dest，把 backup 移回
        var restores = new List<(string dest, string? backup, bool isDir)>();
        try
        {
            // 1) 配置：整体替换 configs/
            string stagedConfigDir = ConfigBundle.ConfigDir(preview.StagingDir);
            string targetConfigDir = ConfigBundle.ConfigDir(cfgPath);

            if (preview.IncludeConfig && Directory.Exists(stagedConfigDir))
                ReplaceDir(stagedConfigDir, targetConfigDir, ts, restores);

            // 1.5) 动作目录（备份声明带了就整体替换；目录缺失 = 备份里是空的，替换为空目录）
            if (preview.IncludeActions)
            {
                string stagedActions = Path.Combine(preview.StagingDir, "actions");
                ReplaceDir(stagedActions, ActionStore.Root(cfgPath), ts, restores);
            }

            // 2) 资源目录（includes 以 manifest 为准；备份里目录缺失 = 备份是空目录，替换为空）
            if (preview.IncludeResources)
                ReplaceDir(Path.Combine(preview.StagingDir, "resources"), AppPaths.ResourceDir, ts, restores);

            // 3) 速记
            if (preview.IncludeNotes)
                ReplaceDir(Path.Combine(preview.StagingDir, "速记"), AppPaths.NotesDir, ts, restores);

            // 5) AI 暂存区草稿（含 history；排除 ai/ 里的令牌）
            if (preview.IncludeStaging)
                ReplaceDir(Path.Combine(preview.StagingDir, "staging"), DraftStore.Root, ts, restores);

            // 6) 跨动作状态（「存状态 / 读状态」动作单元写的那张表）
            if (preview.IncludeState)
                ReplaceDir(Path.Combine(preview.StagingDir, "state"), AppPaths.StateDir, ts, restores);

            // 7) 全局子动作库（动作里的 sub.run 只存 id，缺了就是一片「找不到子动作」）
            if (preview.IncludeSubActions)
            {
                ReplaceDir(Path.Combine(preview.StagingDir, "subactions"),
                    SubActionStore.DirectoryPath, ts, restores);
                SubActionStore.Invalidate();
            }

            // 8) 自定义图标库（custom:<sha16> 引用 icons/ 里的 PNG）
            if (preview.IncludeIcons)
            {
                ReplaceDir(Path.Combine(preview.StagingDir, "icons"), AppPaths.IconsDir, ts, restores);
                IconStore.Invalidate();
            }
        }
        catch
        {
            Rollback(restores);
            throw;
        }

        // 导入成功后再清理更早的残留备份：回滚还需要本次的 .bak，所以放在 try 之后。
        PruneOldBackups();
    }

    /// <summary>清理预检产生的临时目录（导入成功 / 失败 / 用户取消都应调用）。</summary>
    public static void Cleanup(ImportPreview? preview)
    {
        if (preview == null) return;
        try { if (Directory.Exists(preview.StagingDir)) Directory.Delete(preview.StagingDir, true); }
        catch { /* 清理失败忽略 */ }
    }

    // ============ 内部 ============

    private static string BuildManifest(ExportPlan plan)
    {
        var includes = new List<string> { "config" };
        foreach (var domain in plan.Domains) includes.Add(domain.Key);
        var m = new Manifest
        {
            Format = FormatId,
            FormatVersion = FormatVersion,
            AppVersion = AppVersion,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Includes = includes,
        };
        return JsonSerializer.Serialize(m, ManifestOpt);
    }

    private static string AppVersion =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// 先写 <c>.part-*</c> 临时文件，成功后再替换目标：导出到一半失败不会留下半个 zip。
    /// </summary>
    private static void WriteZip(string destPath, Action<ZipArchive> write)
    {
        string tmp = destPath + ".part-" + IdFactory.ShortId(4);
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create)) write(zip);
            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmp, destPath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    private static void AddFile(ZipArchive zip, string path, string entryName)
    {
        if (!File.Exists(path)) return;
        zip.CreateEntryFromFile(path, entryName);
    }

    private static void AddText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private static void AddDir(ZipArchive zip, string root, string entryRoot)
    {
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (ShouldSkip(Path.GetFileName(file))) continue;
            string rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            zip.CreateEntryFromFile(file, entryRoot + "/" + rel);
        }
    }

    /// <summary>跳过现场备份（.bak- / .bad-）与写了一半的 .tmp，避免把旧副本嵌进新备份。</summary>
    private static bool ShouldSkip(string name)
        => name.Contains(".bak-", StringComparison.OrdinalIgnoreCase)
           || name.Contains(".bad-", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static long DirSize(string root)
    {
        if (!Directory.Exists(root)) return 0;
        long total = 0;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            try { total += new FileInfo(f).Length; } catch { /* 忽略单个文件读取失败 */ }
        return total;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>替换目录：现有 dest 改名 .bak，再把 src 拷贝到 dest（用拷贝而非 Move，兼容跨卷）。
    /// src 不存在（空备份）时 dest 替换为空目录。</summary>
    private static void ReplaceDir(string src, string dest, string ts,
        List<(string dest, string? backup, bool isDir)> restores)
    {
        string? backup = null;
        if (Directory.Exists(dest))
        {
            backup = UniqueBackupPath(dest, ts);
            Directory.Move(dest, backup); // 同卷改名，原子
        }
        restores.Add((dest, backup, true));
        if (Directory.Exists(src)) CopyDir(src, dest);
        else Directory.CreateDirectory(dest);
    }

    /// <summary>
    /// 导入成功后的清理：每导入一次就多一份 <c>.bak-时间戳</c>（resources 可能有几十 MB），
    /// 按「被替换的原路径」分组只留最近 <paramref name="keep"/> 份，其余删除。
    /// </summary>
    private static void PruneOldBackups(int keep = 3)
    {
        try
        {
            var groups = new Dictionary<string, List<FileSystemInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in new DirectoryInfo(AppPaths.DataRoot).EnumerateFileSystemInfos())
            {
                int i = entry.Name.IndexOf(".bak-", StringComparison.OrdinalIgnoreCase);
                if (i <= 0) continue;
                string key = entry.Name[..i];
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<FileSystemInfo>();
                list.Add(entry);
            }

            foreach (var list in groups.Values)
            {
                // 名字里的时间戳是 yyyyMMdd-HHmmss，按名字倒序即「最新在前」
                foreach (var old in list.OrderByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase).Skip(keep))
                {
                    try
                    {
                        if (old is DirectoryInfo d) d.Delete(recursive: true);
                        else old.Delete();
                    }
                    catch { /* 被占用等：跳过 */ }
                }
            }
        }
        catch { /* 清理失败不影响导入结果 */ }
    }

    /// <summary>生成不与现有文件 / 目录冲突的 .bak-时间戳 路径。</summary>
    private static string UniqueBackupPath(string path, string ts)
    {
        string baseName = path + ".bak-" + ts;
        string candidate = baseName;
        int n = 0;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = baseName + "-" + (++n);
        return candidate;
    }

    private static void CopyDir(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyDir(d, Path.Combine(dest, Path.GetFileName(d)));
    }

    private static void Rollback(List<(string dest, string? backup, bool isDir)> restores)
    {
        for (int i = restores.Count - 1; i >= 0; i--)
        {
            var r = restores[i];
            try
            {
                if (r.isDir) { if (Directory.Exists(r.dest)) Directory.Delete(r.dest, true); }
                else if (File.Exists(r.dest)) File.Delete(r.dest);
                if (r.backup == null) continue;
                if (r.isDir && Directory.Exists(r.backup)) Directory.Move(r.backup, r.dest);
                else if (!r.isDir && File.Exists(r.backup)) File.Move(r.backup, r.dest);
            }
            catch { /* 回滚中单步失败不中断其余步骤 */ }
        }
    }
}
