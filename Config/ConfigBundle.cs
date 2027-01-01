using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;
using LTools.Core.Running;
using LTools.Core.Share;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.CapturePro;

namespace LTools.Config;

/// <summary>
/// 配置分域读写（见 <c>docs/architecture.md</c> P1 / P2）：
/// 全局配置拆成 <c>configs/</c> 下的 7 个域文件，动作各自一个目录 <c>actions/&lt;id&gt;/</c>。
/// （目录名用复数的 <c>configs</c>：Windows 大小写不敏感，单数会撞上源码目录 <c>Config/</c>。）
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AppConfig"/> 仍是内存里的聚合视图，<see cref="AppConfig.Load"/> / <see cref="AppConfig.Save"/>
/// 转到这里：读 = 合并域文件 + 动作目录；写 = 逐域序列化，**内容没变就不碰磁盘**
/// （因此改导航页只会动 <c>ui.json</c>，改一个动作只重写它自己的 <c>action.json</c>）。
/// </para>
/// <para>
/// 首次启动：<c>configs/</c> 不存在时从同目录的 <c>LTools.example.json</c> 读种子，补齐七个域；
/// 第一次保存就把域文件与 <c>actions/</c> 动作目录一起写出来，之后各域各自读写。
/// </para>
/// <para>
/// 读取失败按域隔离：坏掉的那个文件备份成 <c>&lt;file&gt;.bad-时间戳</c>（每域只留 3 份）并用默认值顶上，
/// <see cref="AppConfig.LoadFailed"/> 置位；写配置前的 <see cref="AppConfig.LoadStrict"/> 仍然直接抛错，
/// 绝不拿默认值覆盖用户数据。
/// </para>
/// </remarks>
internal static class ConfigBundle
{
    /// <summary>分域格式的版本号（写入每个域文件；以后改结构就 +1 并同步读取逻辑）。</summary>
    public const int SchemaVersion = 4;

    /// <summary>读失败（含被占用 / 共享冲突）时的重试次数与间隔——开机自启瞬间配置常被 AV / 索引器短暂占用。</summary>
    private const int ReadRetries = 15;
    private const int ReadRetryDelayMs = 200;

    /// <summary>域文件的序列化选项（可读、不转义中文、枚举写字符串）。</summary>
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ============ 路径 ============

    /// <summary>配置目录：与锚点文件（旧 <c>LTools.json</c> 的位置）同级的 <c>configs/</c>。</summary>
    public static string ConfigDir(string anchorPath) => Path.Combine(BaseDir(anchorPath), "configs");

    /// <summary><c>configs/settings.json</c> 的完整路径（全局行为域；日志设置在这里面）。</summary>
    public static string SettingsPath(string a) => Path.Combine(ConfigDir(a), "settings.json");
    private static string UiPath(string a) => Path.Combine(ConfigDir(a), "ui.json");
    private static string HotkeysPath(string a) => Path.Combine(ConfigDir(a), "hotkeys.json");
    internal static string PanelPath(string a) => Path.Combine(ConfigDir(a), "panel.json");
    private static string FloatingPath(string a) => Path.Combine(ConfigDir(a), "floating.json");
    private static string MacrosPath(string a) => Path.Combine(ConfigDir(a), "macros.json");
    private static string TriggersPath(string a) => Path.Combine(ConfigDir(a), "triggers.json");
    internal static string ActionGroupsPath(string a) => Path.Combine(ConfigDir(a), "actiongroups.json");

    /// <summary>8 个域文件（顺序固定，便于诊断）。</summary>
    public static IReadOnlyList<string> DomainPaths(string anchorPath) => new[]
    {
        SettingsPath(anchorPath),
        UiPath(anchorPath),
        HotkeysPath(anchorPath),
        PanelPath(anchorPath),
        FloatingPath(anchorPath),
        MacrosPath(anchorPath),
        TriggersPath(anchorPath),
        ActionGroupsPath(anchorPath),
    };

    /// <summary>8 个域文件都在（首装 / 备份导入缺文件时用来决定是否整份补齐）。</summary>
    public static bool IsFullySplit(string anchorPath) => DomainPaths(anchorPath).All(File.Exists);

    /// <summary>当前锚点下缺哪些域文件（备份预检的中文提示用）。</summary>
    public static IReadOnlyList<string> MissingDomainFiles(string anchorPath) =>
        DomainPaths(anchorPath)
            .Where(p => !File.Exists(p))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();

    private static string BaseDir(string anchorPath)
    {
        string full = Path.GetFullPath(anchorPath);
        return Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
    }

    // ============ 读 ============

    /// <summary>合并读取；坏文件按域回退默认值并置 <see cref="AppConfig.LoadFailed"/>。</summary>
    public static AppConfig Load(string anchorPath) => LoadCore(anchorPath, strict: false);

    /// <summary>写配置前使用：**已存在**的域文件解析失败时抛出，不回退默认值。</summary>
    public static AppConfig LoadStrict(string anchorPath) => LoadCore(anchorPath, strict: true);

    private static AppConfig LoadCore(string anchorPath, bool strict)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = strict };
        var cfg = new AppConfig();

        var settings = Read<SettingsFile>(SettingsPath(anchorPath), ctx);
        if (settings == null) settings = ToSettings(ctx.GetSeed());
        cfg.CapsLockModifier = settings.CapsLockModifier;
        cfg.EdgeWheelVolume = settings.EdgeWheelVolume;
        cfg.EdgeWheelVolumeEdge = settings.EdgeWheelVolumeEdge;
        cfg.TerminalPaths = settings.TerminalPaths ?? new();
        cfg.RunNotice = settings.RunNotice;
        cfg.ShowRunIndicator = settings.ShowRunIndicator;
        cfg.Browser = settings.Browser ?? new BrowserConfig();
        cfg.ActionRun = (settings.ActionRun ?? new ActionRunFile()).ToConfig();
        cfg.ToastPosition = settings.ToastPosition;
        cfg.TrayDoubleClick = settings.TrayDoubleClick;
        cfg.PythonInterpreter = (settings.PythonInterpreter ?? "").Trim();
        cfg.Logging = settings.Logging ?? new LogConfig();
        cfg.Record = (settings.Record ?? new RecordOptions()).Normalized();
        cfg.Share = (settings.Share ?? new ShareOptions()).Normalized();
        cfg.Translation = settings.Translation ?? new TranslationFile();
        cfg.TextRecognition = settings.TextRecognition ?? new TextRecognitionFile();
        cfg.CaptureHistory = settings.CaptureHistory ?? new CaptureHistoryFile();
        cfg.PinnedHistory = settings.PinnedHistory ?? new PinnedHistoryFile();
        cfg.FloatingToolbar = settings.FloatingToolbar ?? new FloatingToolbarFile();
        cfg.PinText = settings.PinText ?? new PinTextFile();
        cfg.PinToScreen = settings.PinToScreen ?? new PinToScreenFile();
        cfg.Collage = settings.Collage ?? new CollageFile();
        cfg.QuickSearch = settings.QuickSearch ?? new QuickSearchFile();
        cfg.Screenshot = settings.Screenshot ?? new ScreenshotFile();
        cfg.CaptureShortcuts = settings.CaptureShortcuts ?? new CaptureShortcutsFile();
        cfg.Drawing = settings.Drawing ?? new DrawingFile();
        cfg.Export = settings.Export ?? new ExportFile();

        var ui = Read<UiStateFile>(UiPath(anchorPath), ctx);
        if (ui == null) ui = ToUi(ctx.GetSeed());
        cfg.LastNavPage = string.IsNullOrWhiteSpace(ui.LastNavPage) ? "actions" : ui.LastNavPage;
        cfg.NavExpandedGroups = ui.NavExpandedGroups;
        cfg.ToolboxCollapsedGroups = ui.ToolboxCollapsedGroups ?? new();
        cfg.ToolboxExpandedUnits = ui.ToolboxExpandedUnits ?? new();
        cfg.RecentActionIds = ui.RecentActionIds;
        cfg.FavoriteUnits = ui.FavoriteUnits ?? new();
        cfg.RecentUnits = ui.RecentUnits ?? new();
        cfg.EditorDrawerWidth = ui.EditorDrawerWidth;
        cfg.EditorLeftCollapsed = ui.EditorLeftCollapsed;
        cfg.EditorRightCollapsed = ui.EditorRightCollapsed;
        cfg.EditorRunPanelRatio = ui.EditorRunPanelRatio;
        cfg.EditorAutoSaveOnLeave = ui.EditorAutoSaveOnLeave;
        cfg.RecentApps = ui.RecentApps;
        cfg.ScriptEditorFontSize = ui.ScriptEditorFontSize;
        cfg.PinPageSize = ui.PinPageSize;
        cfg.CaptureHistoryPageSize = ui.CaptureHistoryPageSize;
        cfg.QuickNoteTopmost = ui.QuickNoteTopmost;
        cfg.QuickNoteCategory = ui.QuickNoteCategory ?? "";
        cfg.TextWindowTopmost = ui.TextWindowTopmost;
        cfg.TextWindowFontSize = ui.TextWindowFontSize;
        cfg.CaptureToolGroups = ui.CaptureToolGroups ?? new();
        cfg.CaptureToolHidden = ui.CaptureToolHidden ?? new();
        cfg.CaptureActionGroups = ui.CaptureActionGroups ?? new();
        cfg.CaptureActionHidden = ui.CaptureActionHidden ?? new();
        cfg.CaptureLastTool = ui.CaptureLastTool;
        cfg.CaptureStyles = ui.CaptureStyles ?? new();
        cfg.CaptureSelection = ui.CaptureSelection ?? new();
        cfg.TrayMenu = ui.TrayMenu;

        bool hasStore = ActionStore.HasStore(anchorPath);
        if (hasStore)
        {
            // actions/ 目录存在（含空）= 唯一来源；空目录表示用户把动作全删了。
            var (fromStore, failed) = ActionStore.LoadAll(anchorPath, ctx.Strict);
            cfg.Actions = fromStore;
            if (failed) ctx.Failed = true;
        }
        else
        {
            cfg.Actions = ctx.GetSeed().Actions ?? new();
        }

        var hotkeys = Read<HotkeyFile>(HotkeysPath(anchorPath), ctx) ?? ToHotkeys(ctx.GetSeed());
        cfg.Hotkeys = hotkeys;
        cfg.Hotkeys.Normalize();

        var panel = Read<PanelFile>(PanelPath(anchorPath), ctx);
        if (panel == null) panel = ToPanel(ctx.GetSeed());
        cfg.SuperPanel = panel.SuperPanel ?? new SuperPanelConfig();
        cfg.Panel = panel.Panel;

        var floating = Read<FloatingFile>(FloatingPath(anchorPath), ctx);
        if (floating == null) floating = ToFloating(ctx.GetSeed());
        cfg.Floating = floating.Floating;

        var macros = Read<MacroFile>(MacrosPath(anchorPath), ctx);
        if (macros == null) macros = ToMacros(ctx.GetSeed());
        cfg.Macros = macros.Macros ?? new MacroConfig();

        var triggers = Read<TriggersFile>(TriggersPath(anchorPath), ctx);
        if (triggers == null) triggers = ToTriggers(ctx.GetSeed());
        cfg.Triggers = triggers;
        cfg.Triggers.Normalize();

        var actionGroups = Read<ActionGroupFile>(ActionGroupsPath(anchorPath), ctx);
        if (actionGroups == null) actionGroups = ToActionGroups(ctx.GetSeed());
        cfg.ActionGroups = actionGroups;
        ActionGroupRules.Normalize(cfg.ActionGroups);

        cfg.LoadFailed = ctx.Failed;
        return cfg;
    }

    /// <summary>
    /// 只读 <c>configs/settings.json</c>（不读其它域、不扫 <c>actions/</c>）。
    /// 设置页切页回填「运行提示 / 日志设置」这类纯 settings 域控件时用：整份
    /// <see cref="AppConfig.Load"/> 会把动作目录也解析一遍，UI 线程与低级鼠标钩子共用，
    /// 每次切页都做会顿一下。缺文件时的回落与 <see cref="LoadCore"/> 一致。
    /// </summary>
    internal static SettingsFile ReadSettings(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = false };
        return Read<SettingsFile>(SettingsPath(anchorPath), ctx) ?? ToSettings(ctx.GetSeed());
    }

    /// <summary>
    /// 只读 <c>configs/ui.json</c>（不读其它域、不扫 <c>actions/</c>）。设置窗口构造时恢复
    /// <c>LastNavPage</c> / <c>NavExpandedGroups</c> 用：整份 <see cref="AppConfig.Load"/> 会把动作
    /// 目录也解析一遍，窗口还没 Show 出来就压在 UI 线程上。缺文件回落与 <see cref="LoadCore"/> 一致。
    /// </summary>
    internal static UiStateFile ReadUi(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = false };
        return Read<UiStateFile>(UiPath(anchorPath), ctx) ?? ToUi(ctx.GetSeed());
    }

    /// <summary>
    /// 只读 <c>configs/panel.json</c>（不读其它域、不扫 <c>actions/</c>）。
    /// 提权进程改了面板设置（托盘「启用鼠标弹出」）之后，宿主只同步那几个运行期开关用——
    /// 面板结构以宿主内存为准，**不能整份替换**（拖动 / 编辑中途会被打回去）。
    /// </summary>
    internal static PanelFile ReadPanel(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = false };
        return Read<PanelFile>(PanelPath(anchorPath), ctx) ?? ToPanel(ctx.GetSeed());
    }

    /// <summary>
    /// 只读 <c>configs/macros.json</c>（不读其它域、不扫 <c>actions/</c>）。
    /// 「热键 → 录制与停止热键」子页回填三个全局热键用：整份 <see cref="AppConfig.Load"/> 会顺带
    /// 解析一遍动作目录，而这一页只关心那几个字段。缺文件回落与 <see cref="LoadCore"/> 一致。
    /// </summary>
    internal static MacroFile ReadMacros(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = false };
        return Read<MacroFile>(MacrosPath(anchorPath), ctx) ?? ToMacros(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/hotkeys.json</c>：存在但坏掉直接抛，不备份、不拿默认值覆盖（MCP 配置读写用）。</summary>
    internal static HotkeyFile ReadHotkeysStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<HotkeyFile>(HotkeysPath(anchorPath), ctx) ?? ToHotkeys(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/triggers.json</c>：存在但坏掉直接抛，不备份、不拿默认值覆盖（MCP 配置读写用）。</summary>
    internal static TriggersFile ReadTriggersStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<TriggersFile>(TriggersPath(anchorPath), ctx) ?? ToTriggers(ctx.GetSeed());
    }

    /// <summary>只读 <c>configs/actiongroups.json</c>（不读其它域、不扫 <c>actions/</c>；动作组页面用）。</summary>
    internal static ActionGroupFile ReadActionGroups(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = false };
        ActionGroupFile file = Read<ActionGroupFile>(ActionGroupsPath(anchorPath), ctx) ?? new ActionGroupFile();
        ActionGroupRules.Normalize(file);
        return file;
    }

    /// <summary>严格只读 <c>configs/actiongroups.json</c>：存在但坏掉直接抛，不拿默认值覆盖。</summary>
    internal static ActionGroupFile ReadActionGroupsStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        ActionGroupFile file = Read<ActionGroupFile>(ActionGroupsPath(anchorPath), ctx) ?? new ActionGroupFile();
        ActionGroupRules.Normalize(file);
        return file;
    }

    /// <summary>严格只读 <c>configs/macros.json</c>：热键校验拿保留热键时用，坏文件不静默回默认。</summary>
    internal static MacroFile ReadMacrosStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<MacroFile>(MacrosPath(anchorPath), ctx) ?? ToMacros(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/settings.json</c>：存在但坏掉直接抛，不备份、不拿默认值覆盖（MCP 配置读写用）。</summary>
    internal static SettingsFile ReadSettingsStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<SettingsFile>(SettingsPath(anchorPath), ctx) ?? ToSettings(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/ui.json</c>：存在但坏掉直接抛（MCP 配置读写用）。</summary>
    internal static UiStateFile ReadUiStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<UiStateFile>(UiPath(anchorPath), ctx) ?? ToUi(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/panel.json</c>：存在但坏掉直接抛（MCP 配置读写用）。</summary>
    internal static PanelFile ReadPanelStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<PanelFile>(PanelPath(anchorPath), ctx) ?? ToPanel(ctx.GetSeed());
    }

    /// <summary>严格只读 <c>configs/floating.json</c>：存在但坏掉直接抛（MCP 配置读写用）。</summary>
    internal static FloatingFile ReadFloatingStrict(string anchorPath)
    {
        var ctx = new LoadContext { Anchor = anchorPath, Strict = true };
        return Read<FloatingFile>(FloatingPath(anchorPath), ctx) ?? ToFloating(ctx.GetSeed());
    }

    /// <summary>一次读取里的共享状态：严格模式、是否已回退过、惰性加载的种子。</summary>
    private sealed class LoadContext
    {
        public required string Anchor { get; init; }
        public required bool Strict { get; init; }
        public bool Failed { get; set; }

        private bool _seedLoaded;
        private AppConfig? _seed;

        /// <summary>
        /// 缺失域的回填来源：同目录示例 → 内置默认。只在真有域文件缺失时才读，
        /// 因此配置齐全之后启动不会再去碰示例文件。
        /// </summary>
        public AppConfig GetSeed()
        {
            if (_seedLoaded) return _seed ?? new AppConfig();
            _seedLoaded = true;
            _seed = LoadSeed(this);
            return _seed ?? new AppConfig();
        }
    }

    private static AppConfig LoadSeed(LoadContext ctx)
    {
        string? example = FindExample(ctx.Anchor);
        if (example != null)
        {
            try
            {
                return ReadWithRetry<AppConfig>(example) ?? new AppConfig();
            }
            catch (Exception ex)
            {
                if (ctx.Strict) throw new InvalidOperationException($"示例配置无法解析：{example}", ex);
                CrashLog.Write("ConfigExample", ex);
                ctx.Failed = true;
            }
        }
        return new AppConfig();
    }

    /// <summary>读一个域文件；不存在返回 null（调用方回填种子），坏文件在非严格模式下备份并置位失败。</summary>
    private static T? Read<T>(string path, LoadContext ctx) where T : class, new()
    {
        if (!File.Exists(path)) return null;
        try
        {
            return ReadWithRetry<T>(path);
        }
        catch (Exception ex)
        {
            if (ctx.Strict)
                throw new InvalidOperationException($"配置文件无法解析：{path}", ex);
            CrashLog.Write("Config." + Path.GetFileName(path), ex);
            TryBackupUnreadable(path);
            ctx.Failed = true;
            return null;
        }
    }

    /// <summary>读取并反序列化；对瞬时 IO 错误（被占用 / 共享冲突 / 权限）做固定间隔退避重试。</summary>
    private static T ReadWithRetry<T>(string path) where T : class, new()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Options) ?? new T();
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < ReadRetries)
            {
                Thread.Sleep(ReadRetryDelayMs);
            }
        }
    }

    /// <summary>瞬时 IO 错误：被占用 / 共享冲突 / 权限不足（区别于内容损坏的 JsonException）。</summary>
    private static bool IsTransient(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private static string? FindExample(string anchorPath)
    {
        string example = Path.Combine(BaseDir(anchorPath), "LTools.example.json");
        if (File.Exists(example)) return example;
        string besideExe = Path.Combine(AppContext.BaseDirectory, "LTools.example.json");
        return File.Exists(besideExe) ? besideExe : null;
    }

    // ============ 写 ============

    /// <summary>整份写回（备份恢复用）。日常单域修改走 <c>DomainStores</c>。</summary>
    public static void Save(string anchorPath, AppConfig cfg)
        => SaveDomains(anchorPath, cfg, ConfigDomain.all);

    /// <summary>
    /// 按域写回：只写 <paramref name="domains"/> 选中的文件，内容没变的文件不碰
    /// （保留 mtime，也让 diff / 备份更干净）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 七个域文件还不齐（首装 / 备份导入只带回一部分）时，这一次写入自动扩成整份：
    /// 否则只改一个界面开关会留下半个配置目录，缺的域永远补不上。
    /// </para>
    /// <para>
    /// 动作目录同理：<c>actions/</c> 不存在时至少写一次（把种子里的动作落成目录），
    /// 否则「只改了一个开关」永远不会建立权威目录。
    /// </para>
    /// </remarks>
    public static void SaveDomains(string anchorPath, AppConfig cfg, ConfigDomain domains)
    {
        Directory.CreateDirectory(ConfigDir(anchorPath));
        // 首装 / 有域文件缺失：这次写全，之后每次只碰被点的那个文件。
        if (!IsFullySplit(anchorPath)) domains = ConfigDomain.all;

        if (domains.HasFlag(ConfigDomain.settings)) WriteIfChanged(SettingsPath(anchorPath), ToSettings(cfg));
        if (domains.HasFlag(ConfigDomain.ui)) WriteIfChanged(UiPath(anchorPath), ToUi(cfg));
        if (domains.HasFlag(ConfigDomain.hotkeys)) WriteIfChanged(HotkeysPath(anchorPath), ToHotkeys(cfg));
        if (domains.HasFlag(ConfigDomain.panel)) WriteIfChanged(PanelPath(anchorPath), ToPanel(cfg));
        if (domains.HasFlag(ConfigDomain.floating)) WriteIfChanged(FloatingPath(anchorPath), ToFloating(cfg));
        if (domains.HasFlag(ConfigDomain.macros)) WriteIfChanged(MacrosPath(anchorPath), ToMacros(cfg));
        if (domains.HasFlag(ConfigDomain.triggers)) WriteIfChanged(TriggersPath(anchorPath), ToTriggers(cfg));
        if (domains.HasFlag(ConfigDomain.actiongroups)) WriteIfChanged(ActionGroupsPath(anchorPath), ToActionGroups(cfg));

        // 动作一个目录一个（内容没变的 action.json 不重写；清单里没有的目录移入 trash/）。
        if (domains.HasFlag(ConfigDomain.actions) || !ActionStore.HasStore(anchorPath))
            ActionStore.SaveAll(anchorPath, cfg.Actions ?? new List<ActionDto>());
    }

    // —— 单域写入（DomainStores 用） ——

    public static void WriteSettings(string anchorPath, SettingsFile file)
        => WriteDomain(SettingsPath(anchorPath), file);

    public static void WriteUi(string anchorPath, UiStateFile file)
        => WriteDomain(UiPath(anchorPath), file);

    public static void WriteHotkeys(string anchorPath, HotkeyFile file)
        => WriteDomain(HotkeysPath(anchorPath), file);

    public static void WritePanel(string anchorPath, PanelFile file)
        => WriteDomain(PanelPath(anchorPath), file);

    public static void WriteFloating(string anchorPath, FloatingFile file)
        => WriteDomain(FloatingPath(anchorPath), file);

    public static void WriteMacros(string anchorPath, MacroFile file)
        => WriteDomain(MacrosPath(anchorPath), file);

    public static void WriteTriggers(string anchorPath, TriggersFile file)
        => WriteDomain(TriggersPath(anchorPath), file);

    public static void WriteActionGroups(string anchorPath, ActionGroupFile file)
        => WriteDomain(ActionGroupsPath(anchorPath), file);

    private static void WriteDomain<T>(string path, T file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteIfChanged(path, file);
    }

    /// <summary>先写临时文件再整体替换，避免写到一半崩溃留下半个 JSON。</summary>
    private static void WriteIfChanged<T>(string path, T value)
    {
        string json = JsonSerializer.Serialize(value, Options);
        try
        {
            if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == json) return;
        }
        catch { /* 读不出来（被占用）就照常写 */ }

        // configs/*.json 的物理写者是普通权限宿主（M2-a）：先转给它落盘，
        // 转不出去（宿主没起 / 出错）才本地写——降级只影响「谁写」，不丢改动。
        Func<string, string, bool>? remote = RemoteWriter;
        if (remote != null && remote(Path.GetFileName(path), json)) return;

        WriteJson(path, json);

        // 本地写成功（宿主就是写者本人）：让挂着的人把「磁盘变了」告诉执行器。
        // 执行器自己写的那条路走上面 remote（宿主写、不通知）——那个改动就是它起的。
        LocalWriteListener?.Invoke(Path.GetFileName(path));
    }

    /// <summary>
    /// 本地写完之后的回调（**只有宿主挂**：<c>UiHost</c> 挂 <c>ConfigChangedBridge.Notify</c>）。
    /// </summary>
    /// <remarks>
    /// 用回调而不是直接调链路，是为了让 <c>Config/</c> 继续不认识 <c>Core/Link</c>
    /// （和上面的 <see cref="RemoteWriter"/> 同一个理由）。
    /// </remarks>
    internal static Action<string>? LocalWriteListener;

    /// <summary>
    /// 物理写入的转交口（**执行器 → 宿主**）：设了就把 JSON 交给宿主落盘。
    /// 由 <c>App.OnStartup</c> 挂上 <c>DataBridge.TryWriteConfig</c>；宿主进程不挂（它是写者本人）。
    /// </summary>
    internal static Func<string, string, bool>? RemoteWriter;

    /// <summary>8 个域文件名（转发与白名单共用；宿主只认这几个名字，绝不接受任意路径）。</summary>
    internal static readonly string[] DomainFiles =
    {
        "settings.json", "ui.json", "hotkeys.json", "panel.json",
        "floating.json", "macros.json", "triggers.json", "actiongroups.json",
    };

    /// <summary>这个名字是不是一个域文件（只认文件名、不许带路径）。</summary>
    internal static bool IsDomainFile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return false;
        return DomainFiles.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 按域名把 JSON 落到 <c>configs/&lt;name&gt;</c>（宿主替执行器写时用）。
    /// 名字不在白名单里直接拒绝——这条链路只该改配置，不该能写任意文件。
    /// </summary>
    internal static bool TryWriteDomainFile(string anchorPath, string? name, string? json)
    {
        if (json == null || !IsDomainFile(name)) return false;

        string file = DomainFiles.First(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
        WriteJson(Path.Combine(ConfigDir(anchorPath), file), json);
        return true;
    }

    /// <summary>JSON 落盘（临时文件 + 整体替换）：本地写与转发写共用这一份实现。</summary>
    private static void WriteJson(string path, string json) => AtomicFile.WriteAllText(path, json);

    // ============ 聚合 ↔ 域文件 ============

    internal static SettingsFile ToSettings(AppConfig cfg) => new()
    {
        CapsLockModifier = cfg.CapsLockModifier,
        EdgeWheelVolume = cfg.EdgeWheelVolume,
        EdgeWheelVolumeEdge = cfg.EdgeWheelVolumeEdge,
        TerminalPaths = cfg.TerminalPaths ?? new(),
        RunNotice = cfg.RunNotice,
        ShowRunIndicator = cfg.ShowRunIndicator,
        Browser = cfg.Browser ?? new BrowserConfig(),
        ActionRun = ActionRunFile.From(cfg.ActionRun ?? ActionRunConfig.Default),
        ToastPosition = cfg.ToastPosition,
        TrayDoubleClick = cfg.TrayDoubleClick,
        PythonInterpreter = cfg.PythonInterpreter,
        Logging = cfg.Logging ?? new LogConfig(),
        Record = cfg.Record ?? new RecordOptions(),
        Share = cfg.Share ?? new ShareOptions(),
        Translation = cfg.Translation ?? new TranslationFile(),
        TextRecognition = cfg.TextRecognition ?? new TextRecognitionFile(),
        CaptureHistory = cfg.CaptureHistory ?? new CaptureHistoryFile(),
        PinnedHistory = cfg.PinnedHistory ?? new PinnedHistoryFile(),
        FloatingToolbar = cfg.FloatingToolbar ?? new FloatingToolbarFile(),
        PinText = cfg.PinText ?? new PinTextFile(),
        PinToScreen = cfg.PinToScreen ?? new PinToScreenFile(),
        Collage = cfg.Collage ?? new CollageFile(),
        QuickSearch = cfg.QuickSearch ?? new QuickSearchFile(),
        Screenshot = cfg.Screenshot ?? new ScreenshotFile(),
        CaptureShortcuts = cfg.CaptureShortcuts ?? new CaptureShortcutsFile(),
        Drawing = cfg.Drawing ?? new DrawingFile(),
        Export = cfg.Export ?? new ExportFile(),
    };

    internal static UiStateFile ToUi(AppConfig cfg) => new()
    {
        LastNavPage = cfg.LastNavPage,
        NavExpandedGroups = cfg.NavExpandedGroups,
        ToolboxCollapsedGroups = cfg.ToolboxCollapsedGroups ?? new(),
        ToolboxExpandedUnits = cfg.ToolboxExpandedUnits ?? new(),
        RecentActionIds = cfg.RecentActionIds,
        FavoriteUnits = cfg.FavoriteUnits ?? new(),
        RecentUnits = cfg.RecentUnits ?? new(),
        EditorDrawerWidth = cfg.EditorDrawerWidth,
        EditorLeftCollapsed = cfg.EditorLeftCollapsed,
        EditorRightCollapsed = cfg.EditorRightCollapsed,
        EditorRunPanelRatio = cfg.EditorRunPanelRatio,
        EditorAutoSaveOnLeave = cfg.EditorAutoSaveOnLeave,
        RecentApps = cfg.RecentApps,
        ScriptEditorFontSize = cfg.ScriptEditorFontSize,
        PinPageSize = cfg.PinPageSize,
        CaptureHistoryPageSize = cfg.CaptureHistoryPageSize,
        QuickNoteTopmost = cfg.QuickNoteTopmost,
        QuickNoteCategory = cfg.QuickNoteCategory ?? "",
        TextWindowTopmost = cfg.TextWindowTopmost,
        TextWindowFontSize = cfg.TextWindowFontSize,
        CaptureToolGroups = cfg.CaptureToolGroups ?? new(),
        CaptureToolHidden = cfg.CaptureToolHidden ?? new(),
        CaptureActionGroups = cfg.CaptureActionGroups ?? new(),
        CaptureActionHidden = cfg.CaptureActionHidden ?? new(),
        CaptureLastTool = cfg.CaptureLastTool,
        CaptureStyles = cfg.CaptureStyles ?? new(),
        CaptureSelection = cfg.CaptureSelection ?? new(),
        TrayMenu = cfg.TrayMenu,
    };

    internal static HotkeyFile ToHotkeys(AppConfig cfg) => cfg.Hotkeys ?? new HotkeyFile();

    internal static PanelFile ToPanel(AppConfig cfg) => new()
    {
        SuperPanel = cfg.SuperPanel ?? new SuperPanelConfig(),
        Panel = cfg.Panel,
    };

    internal static FloatingFile ToFloating(AppConfig cfg) => new() { Floating = cfg.Floating };

    internal static MacroFile ToMacros(AppConfig cfg) => new() { Macros = cfg.Macros ?? new MacroConfig() };

    internal static TriggersFile ToTriggers(AppConfig cfg) => cfg.Triggers ?? new TriggersFile();

    internal static ActionGroupFile ToActionGroups(AppConfig cfg) => cfg.ActionGroups ?? new ActionGroupFile();

    // ============ 坏文件备份 ============

    /// <summary>把不可读 / 损坏的文件复制为 <c>.bad-时间戳</c>（复制而非改名：万一随后被覆盖，备份仍可恢复）。</summary>
    private static void TryBackupUnreadable(string path)
    {
        try
        {
            File.Copy(path, $"{path}.bad-{DateTime.Now:yyyyMMddHHmmss}", overwrite: false);
            PruneBrokenBackups(path);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>
    /// 只保留最近 <paramref name="keep"/> 份 <c>.bad-时间戳</c> 副本。
    /// 配置一直读不出来的话每次启动都会复制一份，不清就会越积越多。
    /// </summary>
    public static void PruneBrokenBackups(string path, int keep = 3)
    {
        try
        {
            string dir = Path.GetDirectoryName(path)!;
            string prefix = Path.GetFileName(path) + ".bad-";
            foreach (var old in Directory.GetFiles(dir, prefix + "*")
                                         .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                                         .Skip(keep))
            {
                try { File.Delete(old); } catch { /* 单个文件被占用时跳过 */ }
            }
        }
        catch { /* 清理失败不影响启动 */ }
    }

    /// <summary>启动时清理：每个域文件旁边的 <c>.bad-*</c> 只留最近几份。</summary>
    public static void PruneAllBrokenBackups(string anchorPath, int keep = 3)
    {
        foreach (string path in DomainPaths(anchorPath)) PruneBrokenBackups(path, keep);
    }
}
