using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 随包分发的「动作单元知识」：给外部 agent 按需检索的明文文件，而不是一次性塞进它看不到的系统提示词。
/// </summary>
/// <remarks>
/// <para>
/// 目录见 <c>docs/ai.md</c>：
/// <code>
/// ai/knowledge/
///   index.md      任务路由（能力地图已移到 capabilities.md）
///   rules.md      硬规则 / 五步循环 / 停止条件
///   format.md     动作 JSON 骨架与工作流（摘要，≤4,000 字符）
///   format-full.md 完整格式（类型表 / 全部字段 / 子动作 / 脚本细节，按需）
///   capabilities.md 能力地图（用户想要 → 首选 → 不要）
///   units.md      单元目录（只列分类与找法；单卡在 units/<分类>/<key>.md）
///   examples.md   完整示例 + 常用链路（内置常量）
///   browser.md    网页自动化：定位器、会话与标签页、白名单、错误性质、真实执行纪律（内置常量）
///   ui.md         ui.xaml 用户界面的写法与组件目录（内置常量）
///   skills/ fields/ docs/ api/
///   .version      生成版本（程序集版本 + 动作单元数 + 全部生成内容的哈希）
/// </code>
/// </para>
/// <para>
/// 全部文件都**按内容比对重写**（<see cref="Ensure"/>）：手改过的、旧版本留下的都会恢复成本程序内置的内容。
/// AI 面向的规则必须和当前二进制一致，留着旧规则只会让 agent 写出程序不再接受的步骤。
/// </para>
/// <para>
/// 动作单元目录不手写：<see cref="UnitSpec"/> 的 Input / Output / VisibleWhen / Options / OptionParams
/// 已经是机器可读的，这里只负责排版。新增动作单元时不需要改这个文件，启动后 <see cref="Ensure"/> 会自动刷新。
/// </para>
/// </remarks>
internal static class KnowledgePack
{
    public static string Dir => Path.Combine(AppPaths.AiDir, "knowledge");

    /// <summary>格式摘要（日常读这一份，≤4,000 字符）。</summary>
    public static string FormatPath => Path.Combine(Dir, "format.md");

    /// <summary>完整格式（按需；类型表 / 全部字段 / 子动作与脚本细节）。</summary>
    public static string FormatFullPath => Path.Combine(Dir, "format-full.md");

    /// <summary>单元目录（只列分类与找法，不内嵌全部单元）。</summary>
    public static string UnitsPath => Path.Combine(Dir, "units.md");

    /// <summary>能力地图（「用户想要 → 首选 → 不要」整表，从 index 移出）。</summary>
    public static string CapabilitiesPath => Path.Combine(Dir, "capabilities.md");

    public static string ExamplesPath => Path.Combine(Dir, "examples.md");

    /// <summary>用户界面（<c>ui.xaml</c>）的写法与组件目录。</summary>
    public static string UiPath => Path.Combine(Dir, "ui.md");

    /// <summary>网页自动化（<c>browser.*</c>）的定位器、会话、白名单与纪律。</summary>
    public static string BrowserPath => Path.Combine(Dir, "browser.md");

    /// <summary>任务路由 + 能力地图（入口）。</summary>
    public static string IndexPath => Path.Combine(Dir, "index.md");

    /// <summary>硬规则 / 五步循环 / 停止条件。</summary>
    public static string RulesPath => Path.Combine(Dir, "rules.md");

    public static string SkillsDir => Path.Combine(Dir, "skills");

    public static string FieldsDir => Path.Combine(Dir, "fields");

    public static string UnitsCardsDir => Path.Combine(Dir, "units");

    /// <summary>每份知识文件的哈希 + 生成时间 + 适用版本（自测据此查漂移）。</summary>
    public static string ManifestPath => Path.Combine(Dir, ".manifest.json");

    private static string VersionPath => Path.Combine(Dir, ".version");

    /// <summary>技能目录（文件名 → 何时读）。技能正文是人工维护的嵌入资源。</summary>
    internal static readonly (string Name, string Title, string When)[] SkillCatalog =
    {
        ("author-action", "从 0 写一个组合动作", "新建动作 / 组合流程"),
        ("edit-action", "改用户已有动作", "复制正式动作 → 草稿 → 最小改动 → 回归"),
        ("browser", "网页自动化", "browser.* / 定位器 / 会话 / 白名单"),
        ("ui-xaml", "用户界面（ui.xaml）", "表单 / 卡片 / 列表 / 预览"),
        ("scripts", "脚本（默认 script.csharp；Python / PS / AHK 按依赖挑）", "动作单元做不了的格式 / 写脚本"),
        ("script-action", "脚本动作（整个动作就是源码）", "Main 参数 / 返回值 / 动作级菜单"),
        ("desktop-inspect", "桌面取参与验证", "窗口 / 控件 / 截图 / 取点 / 找图"),
        ("flows", "条件、循环与并行", "when / 循环体 / 并行分支 / 失败重试"),
        ("data-text", "文本与数据", "正则 / JSON / 列表 / 计算 / 编码"),
        ("forms", "声明式表单与界面", "ui.form / ui.xaml / 收参数"),
        ("server", "本机 HTTP 服务", "server.http / 路由 / 口令 / 回落到静态文件"),
    };

    /// <summary>复杂字段文档（运行时文件名 → 何时读）。</summary>
    internal static readonly (string Name, string Title)[] FieldCatalog =
    {
        ("conditions", "条件组（when）"),
        ("browser-locators", "网页定位器"),
        ("ui-xaml", "ui.xaml 字段"),
        ("macro-data", "键鼠录制数据"),
        ("special-values", "特殊值（0 / -1 / 留空）"),
        ("failures", "失败性质与重试"),
        ("http", "HTTP 请求与下载"),
        ("json-path", "JSON 路径（data.json）"),
        ("screen-region", "屏幕区域（region）"),
        ("ui-form", "ui.form 表单"),
        ("server-http", "server.http 路由与口令"),
        ("script-api", "脚本 API（lt）"),
    };

    /// <summary>能力地图（用户想要 → 首选 → 不要）。<c>guide</c> 冷启动只给入口，整表由 <c>docs_get("capabilities")</c> 按需读。</summary>
    internal static readonly (string Want, string Use, string Avoid)[] CapabilityRows =
    {
        ("等窗口出现 / 消失", "window.wait", "flow.delay 猜时间"),
        ("等剪贴板结果", "input.waitClipboard", "循环读剪贴板 + delay"),
        ("找屏幕上的字 / 图", "screen.findText / screen.findImage", "像素循环 / 脚本 OCR"),
        ("点网页元素", "browser.* + 定位器", "input.mouse 猜坐标"),
        ("点桌面控件", "ui.uia（Name / AutomationId）", "纯坐标点击"),
        ("文本 / 表格 / JSON 的整段处理", "script.action（一段 C#）", "拆成一堆单元步骤绕来绕去"),
        ("处理文本", "text.process / text.regex", "脚本手写正则"),
        ("解析 JSON / 列表", "data.json / data.list", "脚本手写解析"),
        ("并行跑几件事", "flow.parallel（每支一个子运行）", "多个动作硬拼时间"),
        ("启动 / 等待 / 停止另一个动作", "run.start / run.wait / run.stop", "flow.delay 猜它跑完"),
        ("跨动作记状态", "state.get / state.set", "写临时文件"),
        ("加密 / 解密 / 哈希", "crypto.encrypt / crypto.decrypt / text.hash", "脚本手写算法"),
        ("生成 / 识别二维码", "image.qrcodeGen / image.qrcodeRead", "外部工具"),
        ("弹表单收参数", "ui.form（声明式）/ ui.xaml（自定义）", "多个 ui.input 串联"),
        ("本机 HTTP 接口", "server.http（默认 loopback + 口令）", "脚本裸开 HttpListener"),
        ("速记 / 分享 / 面板 / 暂存 / 备份", "ltools.note* / share* / panel* / stash* / backupNow", "自己写文件 / 模拟点界面"),
        ("启动程序", "app.launch（应用目录）", "app.runCommand 拼路径"),
        ("裁剪 / 缩放 / 拼图 / 打印", "image.transform / image.crop / image.compose / image.print", "脚本手写图像库"),
        ("查进程 / 关窗口 / 发窗口消息", "app.process / app.processList / window.message", "模拟点任务管理器"),
        ("读文件当参数", "草稿 files/ + __files", "绝对路径写死"),
    };

    /// <summary>docs/ 下接入 <c>docs_get</c> 的长文档（运行时键 → 仓库路径）。</summary>
    internal static readonly (string Name, string Relative)[] DocCatalog =
    {
        ("script", "docs/script.md"),
        ("script-actions", "docs/script-actions.md"),
        ("action-units", "docs/action-units.md"),
    };

    /// <summary>Ensure / Regenerate 的进程内串行锁：docs_get 可能并发，不能同时写五份文件。</summary>
    private static readonly object Gate = new();

    /// <summary>本进程是否已经成功核对过知识包（启动一次即可；手改在下次启动 / 重新生成时恢复）。</summary>
    private static bool _ensured;

    /// <summary>确保知识包存在且与当前程序一致。可在后台线程调用。</summary>
    /// <remarks>
    /// 以前只写缺失的文件：手改 / 旧版本留下的 <c>format.md</c>、<c>examples.md</c> 会一直生效，
    /// agent 照着过时的规则写动作，而程序已经不再接受那套写法。现在五份都按内容比对，
    /// **内置版本永远赢**；首次成功后本进程不再重复读文件，<c>Regenerate</c> 会强制重写。
    /// </remarks>
    public static void Ensure()
    {
        lock (Gate)
        {
            EnsureCore();
        }
    }

    private static void EnsureCore()
    {
        if (_ensured) return;

        try
        {
            WriteAll(force: false);
            _ensured = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Ai", $"生成动作单元知识失败：{ex.Message}");
        }
    }

    /// <summary>强制重写全部知识文件（设置页「重新生成」）。返回写入的动作单元数。</summary>
    public static int Regenerate()
    {
        lock (Gate)
        {
            WriteAll(force: true);
            _ensured = true;
            return StepRegistry.Default.Units.Count;
        }
    }

    /// <summary>写全部知识文件（目录 / 内置文档 / 技能 / 字段 / 单元卡片）与 manifest。</summary>
    private static void WriteAll(bool force)
    {
        System.IO.Directory.CreateDirectory(Dir);
        System.IO.Directory.CreateDirectory(SkillsDir);
        System.IO.Directory.CreateDirectory(FieldsDir);
        System.IO.Directory.CreateDirectory(UnitsCardsDir);
        System.IO.Directory.CreateDirectory(Path.Combine(Dir, "docs"));

        string units = BuildUnitsMarkdown();
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["units.md"] = units,
            ["format.md"] = FormatText,
            ["format-full.md"] = FormatFullText,
            ["capabilities.md"] = BuildCapabilitiesMarkdown(),
            ["examples.md"] = ExamplesText,
            ["browser.md"] = BrowserText,
            ["ui.md"] = UiText,
            ["api.md"] = BuildApiIndex(),
        };

        foreach (string domain in LTools.Features.Script.LtApiSurface.Domains)
            files["api/" + domain.ToLowerInvariant() + ".md"] = BuildApiDomain(domain);

        foreach (var item in KnowledgeFiles())
            files[item.Relative] = item.Content;

        // P2：一台单元一份小卡（units/<分类slug>/<key>.md），给 docs_get / grep 按需读。
        foreach (IStepUnit unit in StepRegistry.Default.Units)
            files[$"units/{UnitCategories.Slug(unit.Spec.Category)}/{unit.Spec.Key}.md"] = UnitMarkdown(unit.Spec);

        foreach (var pair in files)
        {
            string path = Path.Combine(Dir, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            if (force) AtomicFile.WriteAllText(path, pair.Value);
            else WriteIfDifferent(path, pair.Value);
        }

        RemoveStaleUnitMarkdown(files.Keys);

        string version = CurrentVersion(files);
        string previous = File.Exists(VersionPath) ? File.ReadAllText(VersionPath, Encoding.UTF8).Trim() : "";
        if (force || !string.Equals(previous, version, StringComparison.Ordinal))
            AtomicFile.WriteAllText(VersionPath, version);

        WriteManifest(version, files, force);
    }

    /// <summary>人工维护的嵌入资源（相对路径 → 运行时路径 → 正文）。</summary>
    private static IEnumerable<(string Relative, string Content)> KnowledgeFiles()
    {
        yield return ("index.md", LoadEmbedded("index.md"));
        yield return ("rules.md", LoadEmbedded("rules.md"));

        foreach ((string name, _, _) in SkillCatalog)
            yield return ($"skills/{name}.md", LoadEmbedded($"skills/{name}.md"));

        foreach ((string name, _) in FieldCatalog)
            yield return ($"fields/{name}.md", LoadEmbedded($"fields/{name}.md"));

        foreach ((string name, string relative) in DocCatalog)
            yield return ($"docs/{name}.md", LoadEmbedded(relative));

        yield return ("units/cards.json", LoadEmbedded("units/cards.json"));
    }

    /// <summary>读一份仓库内的嵌入知识源；资源名按 <c>LTools.Core.Ai.Knowledge.*</c> 解析。</summary>
    private static string LoadEmbedded(string relative)
    {
        Assembly assembly = typeof(KnowledgePack).Assembly;
        string normalized = relative.Replace('\\', '/');
        string exact = "LTools.Core.Ai.Knowledge." + normalized.Replace('/', '.');
        string? name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => string.Equals(n, exact, StringComparison.Ordinal))
            ?? assembly.GetManifestResourceNames().FirstOrDefault(n =>
                n.EndsWith("." + normalized.Replace('/', '.'), StringComparison.Ordinal));

        if (name == null)
            throw new FileNotFoundException($"内置知识源缺失：{relative}（检查 LTools.csproj 的 EmbeddedResource）");

        using Stream stream = assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"内置知识源读不到：{relative}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>删掉上一版生成、这一版已不存在的单元小卡（分类改名 / 单元删除时不留孤儿）。</summary>
    private static void RemoveStaleUnitMarkdown(IEnumerable<string> current)
    {
        if (!Directory.Exists(UnitsCardsDir)) return;
        var keep = current
            .Where(key => key.StartsWith("units/", StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string file in Directory.EnumerateFiles(UnitsCardsDir, "*.md", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Dir, file).Replace('\\', '/');
            if (keep.Contains(relative)) continue;
            try { File.Delete(file); } catch { /* 被占用就下次再清 */ }
        }
    }

    /// <summary>内容不同才写：避免每次启动都重写全部文件（也保住文件的修改时间）。</summary>
    private static void WriteIfDifferent(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (string.Equals(File.ReadAllText(path, Encoding.UTF8), content, StringComparison.Ordinal))
                    return;
            }
            catch (IOException)
            {
                // 读不了就照写（被占用 / 权限问题时下面那次写入会给出真正的错误）。
            }
        }

        AtomicFile.WriteAllText(path, content);
    }

    private static void WriteManifest(string version, IReadOnlyDictionary<string, string> files, bool force)
    {
        if (!force && Manifest() is { } existing && string.Equals(existing.Version, version, StringComparison.Ordinal))
        {
            bool same = existing.Files.Count == files.Count &&
                        files.All(pair => existing.Files.TryGetValue(pair.Key, out string? hash) &&
                                          string.Equals(hash, Hash(pair.Value), StringComparison.Ordinal));
            if (same) return;
        }

        var manifest = new
        {
            version,
            generatedAt = DateTime.UtcNow.ToString("o"),
            assembly = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0",
            unitCount = StepRegistry.Default.Units.Count,
            skillCount = SkillCatalog.Length,
            cardCount = Cards.Count,
            files = files.ToDictionary(pair => pair.Key, pair => Hash(pair.Value), StringComparer.Ordinal),
        };

        string json = System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        AtomicFile.WriteAllText(ManifestPath, json);
    }

    private static string Hash(string content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content)))
            .ToLowerInvariant();

    /// <summary>读 <c>.manifest.json</c>（设置页展示 / 自测查漂移）。</summary>
    internal static KnowledgeManifest? Manifest()
    {
        try
        {
            if (!File.Exists(ManifestPath)) return null;
            var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ManifestPath, Encoding.UTF8));
            using (doc)
            {
                var root = doc.RootElement;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                if (root.TryGetProperty("files", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var property in files.EnumerateObject())
                        map[property.Name] = property.Value.GetString() ?? "";

                return new KnowledgeManifest(
                    root.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "",
                    root.TryGetProperty("generatedAt", out var g) ? g.GetString() ?? "" : "",
                    root.TryGetProperty("unitCount", out var u) ? u.GetInt32() : 0,
                    root.TryGetProperty("skillCount", out var s) ? s.GetInt32() : 0,
                    root.TryGetProperty("cardCount", out var c) ? c.GetInt32() : 0,
                    map);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>知识包版本（<c>.version</c> 的内容；还没生成时返回空串）。</summary>
    public static string VersionText
    {
        get
        {
            try
            {
                return File.Exists(VersionPath) ? File.ReadAllText(VersionPath, Encoding.UTF8).Trim() : "";
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>一个二级小节：锚点、标题、正文（含标题行）、字符数。</summary>
    internal sealed record KnowledgeSection(string Id, string Title, string Content, int Chars);

    /// <summary>
    /// 按 <c>## </c> 切小节。锚点 = 标题去掉编号，转小写，空白换 <c>-</c>，只留字母 / 数字 / 汉字 / <c>-</c> / <c>_</c>。
    /// 重名时依次加 <c>-2</c> / <c>-3</c>。只认二级标题；<c>###</c> 属于上一节正文。
    /// </summary>
    internal static IReadOnlyList<KnowledgeSection> SectionsOf(string content)
    {
        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        var heads = new List<(int Line, string Title)>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("## ", StringComparison.Ordinal))
                heads.Add((i, lines[i][3..].Trim()));
        }

        var result = new List<KnowledgeSection>(heads.Count);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < heads.Count; i++)
        {
            int start = heads[i].Line;
            int end = i + 1 < heads.Count ? heads[i + 1].Line : lines.Length;
            string body = string.Join("\n", lines.Skip(start).Take(end - start)).TrimEnd('\n');
            string id = AnchorOf(heads[i].Title);
            if (used.TryGetValue(id, out int count))
            {
                count++;
                used[id] = count;
                id += "-" + count;
            }
            else
            {
                used[id] = 1;
            }

            result.Add(new KnowledgeSection(id, heads[i].Title, body, body.Length));
        }

        return result;
    }

    /// <summary>标题 → 锚点；<c>## 2.1 运行方式</c> → <c>运行方式</c>，<c>## Find</c> → <c>find</c>。</summary>
    internal static string AnchorOf(string title)
    {
        string text = Regex.Replace(title.Trim(), @"^\d+(?:\.\d+)*[.)、]?\s*", "").ToLowerInvariant();
        var sb = new StringBuilder(text.Length);
        bool dash = false;
        foreach (char ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                if (dash && sb.Length > 0) sb.Append('-');
                dash = false;
                sb.Append(ch);
            }
            else
            {
                dash = true;
            }
        }

        string anchor = sb.ToString().Trim('-');
        return anchor.Length == 0 ? "section" : anchor;
    }

    /// <summary>页首：第一个 <c>## </c> 之前的内容，压到 <paramref name="maxChars"/> 以内。</summary>
    internal static string HeadOf(string content, int maxChars = 600)
    {
        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        string head = string.Join("\n", lines.TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal)))
            .Trim();
        return head.Length <= maxChars ? head : head[..maxChars] + "…";
    }

    /// <summary>读一个知识文件（<c>index</c> / <c>rules</c> / <c>format</c> / <c>format-full</c> / <c>capabilities</c> / <c>units</c> / <c>examples</c> / <c>browser</c> / <c>ui</c> / <c>skills/名</c> / <c>fields/名</c> / <c>units/键</c>），不存在时先补齐。</summary>
    public static string Read(string name)
    {
        string key = (name ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0) key = "index";

        string path;
        if (key.StartsWith("skills/", StringComparison.Ordinal))
        {
            string skill = key["skills/".Length..];
            if (!SkillCatalog.Any(item => string.Equals(item.Name, skill, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"未知的技能：{skill}（可用 {string.Join(" / ", SkillCatalog.Select(item => item.Name))}）");
            path = Path.Combine(SkillsDir, skill + ".md");
        }
        else if (key.StartsWith("fields/", StringComparison.Ordinal))
        {
            string field = key["fields/".Length..];
            if (!FieldCatalog.Any(item => string.Equals(item.Name, field, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"未知的字段文档：{field}（可用 {string.Join(" / ", FieldCatalog.Select(item => item.Name))}）");
            path = Path.Combine(FieldsDir, field + ".md");
        }
        else if (key.StartsWith("docs/", StringComparison.Ordinal))
        {
            string doc = key["docs/".Length..];
            if (!DocCatalog.Any(item => string.Equals(item.Name, doc, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"未知的文档：{doc}（可用 {string.Join(" / ", DocCatalog.Select(item => item.Name))}）");
            path = Path.Combine(Dir, "docs", doc + ".md");
        }
        else if (key == "api")
        {
            path = Path.Combine(Dir, "api.md");
        }
        else if (key.StartsWith("api/", StringComparison.Ordinal))
        {
            string domain = key["api/".Length..].TrimEnd('/');
            if (!LTools.Features.Script.LtApiSurface.Domains
                    .Contains(domain, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    $"未知的 lt 域：{domain}（可用 {string.Join(" / ", LTools.Features.Script.LtApiSurface.Domains)}）");
            path = Path.Combine(Dir, "api", domain.ToLowerInvariant() + ".md");
        }
        else if (key.StartsWith("units/", StringComparison.Ordinal) && key != "units/cards")
        {
            string rest = key["units/".Length..].TrimEnd('/');
            if (rest.EndsWith(".md", StringComparison.Ordinal)) rest = rest[..^3];
            if (rest.Length == 0)
                throw new ArgumentException("单元小卡要写 units/<key> 或 units/<分类>/<key>");

            if (rest.Contains('/'))
            {
                path = Path.Combine(UnitsCardsDir, rest.Replace('/', Path.DirectorySeparatorChar) + ".md");
                if (!File.Exists(path))
                    throw new ArgumentException($"未知的单元小卡：{name}（用 units_get 取完整规格）");
            }
            else
            {
                path = Directory.Exists(UnitsCardsDir)
                    ? Directory.EnumerateFiles(UnitsCardsDir, rest + ".md", SearchOption.AllDirectories)
                        .FirstOrDefault() ?? ""
                    : "";
                if (path.Length == 0)
                    throw new ArgumentException($"未知的单元小卡：{name}（用 units_get 取完整规格）");
            }
        }
        else
        {
            path = key switch
            {
                "index" => IndexPath,
                "rules" => RulesPath,
                "format" => FormatPath,
                "format-full" => FormatFullPath,
                "capabilities" => CapabilitiesPath,
                "units" => UnitsPath,
                "examples" => ExamplesPath,
                "browser" => BrowserPath,
                "ui" => UiPath,
                "script" => Path.Combine(Dir, "docs", "script.md"),
                "script-actions" => Path.Combine(Dir, "docs", "script-actions.md"),
                "action-units" => Path.Combine(Dir, "docs", "action-units.md"),
                "units/cards" or "cards" => Path.Combine(UnitsCardsDir, "cards.json"),
                _ => throw new ArgumentException(
                    $"未知的知识文件：{name}（可用 index / rules / format / format-full / capabilities / units / examples / browser / ui / api / api/域 / script / script-actions / action-units / skills/名 / fields/名 / units/键）"),
            };
        }

        lock (Gate)
        {
            if (!_ensured || !File.Exists(path))
            {
                _ensured = false;
                EnsureCore();
            }

            return File.Exists(path)
                ? File.ReadAllText(path, Encoding.UTF8)
                : throw new FileNotFoundException($"知识文件不存在：{path}");
        }
    }

    // ============ units.md ============

    private static string CurrentVersion(IReadOnlyDictionary<string, string> files)
    {
        string assembly = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        // 直接哈希**全部生成内容**：动作单元参数 / 说明 / 技能 / 卡片 / 字段任何一处变了都要重写。
        var sb = new StringBuilder();
        foreach (var pair in files)
            sb.Append(pair.Key).Append('\n').Append(pair.Value).Append('\n');
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return $"{assembly}|{StepRegistry.Default.Units.Count}|{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    /// <summary>`api` 索引页：域 → 成员名 + 一句用途；整页返回，不分小节。</summary>
    private static string BuildApiIndex()
    {
        var md = new StringBuilder();
        md.AppendLine("# lt API 索引");
        md.AppendLine();
        md.AppendLine("脚本动作里写 `lt.<域>.<成员>(...)`；每个成员落到一个已注册动作单元，走动作步骤同一条管线。");
        md.AppendLine("找法：本页找域与成员 → `docs_get(\"api/<域>\")` 看小节清单 → " +
                      "`docs_get(\"api/<域>\", section=\"<成员>\")` 读参数、返回与示例。");
        md.AppendLine("写错域 / 成员 / 参数在检查（check）时带行列报 error。");
        foreach (string domain in LTools.Features.Script.LtApiSurface.Domains)
        {
            md.AppendLine();
            md.AppendLine($"## {domain}");
            md.AppendLine();
            foreach (LTools.Features.Script.LtMemberSpec member in LTools.Features.Script.LtApiSurface.Of(domain))
                md.AppendLine($"- `{member.Member}` — {OneLine(member.Summary)}");
        }

        return md.ToString();
    }

    /// <summary>单域页：一个成员一节（签名 / 参数 / 返回 / 单元 / 示例），按 section 取。</summary>
    private static string BuildApiDomain(string domain)
    {
        var members = LTools.Features.Script.LtApiSurface.Of(domain);
        var md = new StringBuilder();
        md.AppendLine($"# lt.{domain}");
        md.AppendLine();
        md.AppendLine("`lt` 是动作单元的按域门面，不新增执行路径；参数为 null 时用单元默认值。");
        md.AppendLine($"读单成员：`docs_get(\"api/{domain.ToLowerInvariant()}\", section=\"<成员>\")`。");
        foreach (LTools.Features.Script.LtMemberSpec member in members)
        {
            md.AppendLine();
            md.AppendLine($"## {member.Member}");
            md.AppendLine();
            if (member.Summary.Length > 0) md.AppendLine(OneLine(member.Summary));
            md.AppendLine($"- 签名：`{member.Signature}`");
            md.AppendLine("- 参数：" + (member.Parameters.Count == 0
                ? "无"
                : string.Join("、", member.Parameters.Select(ParameterLine))));
            md.AppendLine($"- 返回：`{member.Returns}`");
            md.AppendLine("- 单元：" + (member.Unit == null ? "纯函数" : $"`{member.Unit}`"));
            md.AppendLine($"- 示例：`{ExampleCall(domain, member)}`");
        }

        return md.ToString();
    }

    /// <summary>一句用途：压成单行，最长 80 字符。</summary>
    private static string OneLine(string text)
    {
        string line = string.Join(" ", (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .Trim();
        return line.Length <= 80 ? line : line[..80] + "…";
    }

    private static string ParameterLine(LTools.Features.Script.LtParamSpec parameter) =>
        $"`{parameter.Name}: {parameter.Type}`" + (parameter.Optional ? "（可选）" : "") +
        (parameter.Variadic ? "（可变）" : "");

    /// <summary>示例调用：按类型给占位值；参数多时保留全部，示例只用于看写法。</summary>
    private static string ExampleCall(string domain, LTools.Features.Script.LtMemberSpec member)
    {
        string root = domain == LTools.Features.Script.LtApiSurface.RootDomain ? "lt" : "lt." + domain;
        string args = string.Join(", ", member.Parameters.Select(ParameterValue));
        return $"{root}.{member.Member}({args})";
    }

    private static string ParameterValue(LTools.Features.Script.LtParamSpec parameter)
    {
        string type = parameter.Type;
        if (type.EndsWith("[]", StringComparison.Ordinal)) return "[]";
        return type switch
        {
            "string" or "string?" => "\"…\"",
            "bool" or "bool?" => "true",
            "int" or "int?" or "long" or "long?" or "short" or "short?" or "byte" or "byte?"
                or "double" or "double?" or "float" or "float?" or "decimal" or "decimal?" => "0",
            "object" or "object?" => "new { }",
            _ => "null",
        };
    }

    private static string BuildUnitsMarkdown()
    {
        var units = StepRegistry.Default.Units
            .OrderBy(u => UnitCategories.Rank(u.Spec.Category))
            .ThenBy(u => u.Spec.Category, StringComparer.Ordinal)
            .ToList();

        var md = new StringBuilder();
        md.AppendLine("# 动作单元目录");
        md.AppendLine();
        md.AppendLine("> 由 LTools 从 `StepRegistry` 自动生成，**不要手改**。这里只是目录，**不内嵌全部单元**。");
        md.AppendLine();
        md.AppendLine("- 找单元：`ltools_units_list(query / produces / consumes)`，默认只回 `key / summary / in / out`；");
        md.AppendLine("  `brief=false` 才给名称 / 分类 / 必填 / 说明。");
        md.AppendLine("- 读单卡：`docs_get(\"units/<key>\")`（≤1 KB：必填 / 输出 / 坑 / 示例）。");
        md.AppendLine("- 读参数：`ltools_units_get(key)` 默认精简卡；`sections=full` 才给 `optionParams` / `specialValues` 等完整字段。");
        md.AppendLine("- 反查类型：`produces` / `consumes` 取 `text / number / bool / list / object / any`。");
        md.AppendLine();
        md.AppendLine("## 分类");
        md.AppendLine();
        md.AppendLine(string.Join(" · ", units
            .GroupBy(u => u.Spec.Category)
            .Select(group => $"{group.Key} {group.Count()}")));
        return md.ToString();
    }

    /// <summary>能力地图整表（从 index 移出，按需 <c>docs_get("capabilities")</c>）。</summary>
    private static string BuildCapabilitiesMarkdown()
    {
        var md = new StringBuilder();
        md.AppendLine("# 能力地图");
        md.AppendLine();
        md.AppendLine("> 用户想要 → 首选 → 不要。先 `guide(task)`；这里是它没命中时的整表。单元键用 `units_list` / 单卡确认。");
        md.AppendLine();
        md.AppendLine("| 用户想要 | 用 | 不要 |");
        md.AppendLine("| --- | --- | --- |");
        foreach (var row in CapabilityRows)
            md.AppendLine($"| {row.Want} | {row.Use} | {row.Avoid} |");
        return md.ToString();
    }

    /// <summary>驱动键 = 声明了 <see cref="InputSpec.OptionParams"/> 的那个枚举参数（每个动作单元最多一个）。</summary>
    internal static InputSpec? OptionDriver(UnitSpec spec) =>
        spec.Inputs.FirstOrDefault(input => input.OptionParams is { Count: > 0 });

    /// <summary>
    /// 这个参数由驱动键的哪些选项值启用（空 = 不受选项参数管，任何选项下都可见）。
    /// <c>ltools_units_get</c> 与校验器消息共用这一条，别再各算一遍。
    /// </summary>
    internal static IReadOnlyList<string> EnabledOptions(InputSpec input, UnitSpec spec)
    {
        InputSpec? driver = OptionDriver(spec);
        if (driver?.OptionParams == null) return Array.Empty<string>();

        return driver.OptionParams
            .Where(pair => pair.Value.Any(key =>
                string.Equals(key, input.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => pair.Key)
            .ToList();
    }

    /// <summary>给 agent 看的类型名（`text` / `number` / `bool` / …）。界面上的中文名在 <see cref="ValueKindText"/>。</summary>
    internal static string MachineName(ValueKind? kind) => kind switch
    {
        ValueKind.text => "text",
        ValueKind.number => "number",
        ValueKind.@bool => "bool",
        ValueKind.list => "list",
        ValueKind.@object => "object",
        _ => "any",
    };

    // ============ 精简卡 / 单卡 md ============

    /// <summary>
    /// 精简卡：`units_get` 默认、`guide.route.cards`、`check.usedSpecs` 共用这一份。
    /// 只给「写这一步」要用的字段；`hint / visibleWhen / optionParams / specialValues` 等留给 `sections=full`。
    /// </summary>
    /// <param name="onlyInputs">只保留这些输入键；<c>null</c> = 全部。必填项总会保留。</param>
    internal static Dictionary<string, object?> CompactCard(UnitSpec spec, IReadOnlyCollection<string>? onlyInputs = null)
    {
        bool Keep(InputSpec input) =>
            onlyInputs == null || input.Required ||
            onlyInputs.Contains(input.Key, StringComparer.OrdinalIgnoreCase);

        // 参数特别多的单元（如 ui.uia）不重复给中文 label；紧凑卡先保证 ≤1,300 字符。
        bool labelled = spec.Inputs.Count <= 6;
        var inputs = spec.Inputs.Where(Keep).Select(input =>
        {
            var row = new Dictionary<string, object?>
            {
                ["key"] = input.Key,
                ["type"] = MachineName(input.Type),
                ["required"] = input.Required,
            };
            if (labelled) row["label"] = input.Label;
            if (input.Default is { } value && !IsNaturalDefault(value)) row["default"] = value;
            if (input.Options is { Count: > 0 }) row["options"] = input.Options;
            return row;
        }).ToList();

        Cards.TryGetValue(spec.Key, out UnitCard? known);
        string docs = "units/" + spec.Key;
        if (known is { KnowledgeRefs.Count: > 0 })
            docs += " · " + string.Join(" · ", known.KnowledgeRefs);

        var payload = new Dictionary<string, object?>
        {
            ["key"] = spec.Key,
            ["name"] = spec.Name,
            ["category"] = spec.Category,
            ["summary"] = Clip(known?.Summary ?? spec.Description, 120),
            ["oneLine"] = OneLine(spec),
            ["inputs"] = inputs,
            ["outputs"] = spec.Outputs.Select(output => CompactOutput(output)).ToList(),
            ["docs"] = docs,
        };
        if (AiProbe.IsProbeable(spec.Key)) payload["probeable"] = true;
        if (spec.RequiresHuman) payload["requiresHuman"] = true;
        if (spec.DynamicInputs) payload["dynamicInputs"] = true;
        if (spec.Body != BodyKind.none) payload["body"] = spec.Body.ToString();
        if (spec.Conditioned)
        {
            payload["condition"] = new Dictionary<string, object?>
            {
                ["ops"] = FlowUnits.Compare.Ops,
                ["needsRight"] = FlowUnits.Compare.BinaryOps,
            };
        }

        return payload;
    }

    /// <summary>一行签名：`key(必填, …) -> 前几个输出`。索引行、单卡 md、usedSpecs 共用；完整参数看 inputs。</summary>
    internal static string OneLine(UnitSpec spec)
    {
        var required = spec.Inputs.Where(input => input.Required).Select(input => input.Key + "!").ToList();
        string args = required.Count == 0 && spec.Conditioned ? "when" : string.Join(", ", required);
        if (spec.Inputs.Any(input => !input.Required)) args = args.Length == 0 ? "…" : args + ", …";
        string outs = spec.Outputs.Count == 0
            ? ""
            : " -> " + string.Join(", ", spec.Outputs.Take(3).Select(output => output.Key)) +
              (spec.Outputs.Count > 3 ? ", …" : "");
        return $"{spec.Key}({args}){outs}";
    }

    /// <summary>0 / false / 空文本是参数的天然默认，精简卡不重复写（要完整默认看 sections=full）。</summary>
    private static bool IsNaturalDefault(Value value) => value.Kind switch
    {
        ValueKind.number => value.NumberValue == 0,
        ValueKind.@bool => !value.BoolValue,
        ValueKind.text => value.AsText().Length == 0,
        _ => false,
    };

    /// <summary>精简输出：`key` + 非 text 类型（text 是默认，省字符）。</summary>
    private static Dictionary<string, object?> CompactOutput(OutputSpec output)
    {
        var row = new Dictionary<string, object?> { ["key"] = output.Key };
        string type = MachineName(output.Type);
        if (type is not ("text" or "any")) row["type"] = type;
        return row;
    }

    /// <summary>
    /// 单卡知识文件正文（`ai/knowledge/units/&lt;分类&gt;/&lt;key&gt;.md`，≤1 KB）。
    /// 有示例且放得下才附；放不下就省略，信息仍可从 `units_get` 取。
    /// </summary>
    internal static string UnitMarkdown(UnitSpec spec)
    {
        Cards.TryGetValue(spec.Key, out UnitCard? card);
        string summary = Clip(card?.Summary ?? spec.Description, 160);
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Key).Append('\n').Append('\n');
        sb.Append(spec.Name).Append(" · ").Append(spec.Category).Append('\n').Append('\n');
        sb.Append(OneLine(spec)).Append('\n').Append('\n');
        if (summary.Length > 0) sb.Append(summary).Append('\n').Append('\n');
        sb.Append("必填：").Append(RequiredText(spec)).Append('\n');
        sb.Append("输出：").Append(spec.Outputs.Count == 0
            ? "无"
            : string.Join(", ", spec.Outputs.Select(o => $"{o.Key}:{MachineName(o.Type)}"))).Append('\n');
        if (spec.RequiresHuman) sb.Append("等人：是（MCP 真跑会先拦住）").Append('\n');
        if (card is { Pitfalls.Count: > 0 })
        {
            sb.Append("坑：").Append(Clip(string.Join("；", card.Pitfalls.Take(3)), 260)).Append('\n');
        }

        string body = sb.ToString();
        if (card?.Example is not null)
        {
            string withExample = body + "\n```json\n" + card.Example.ToJsonString() + "\n```\n";
            if (Encoding.UTF8.GetByteCount(withExample.Replace("\n", "\r\n")) <= 1024) return withExample;
        }

        if (Encoding.UTF8.GetByteCount(body.Replace("\n", "\r\n")) <= 1024) return body;
        // 极端情况（超长名称 / 坑）：按字符截到 1 KB 以内，保证自检预算成立。
        while (body.Length > 64 && Encoding.UTF8.GetByteCount(body.Replace("\n", "\r\n")) > 1024)
            body = body[..(body.Length - 32)];
        return body;
    }

    private static string RequiredText(UnitSpec spec)
    {
        var required = spec.Inputs.Where(input => input.Required).Select(input => input.Key).ToList();
        return required.Count == 0 ? "无" : string.Join(", ", required);
    }

    private static string Clip(string? text, int max)
    {
        string value = (text ?? "").Trim().Replace('\n', ' ');
        return value.Length <= max ? value : value[..max] + "…";
    }

    // ============ 手写部分 ============

    /// <summary>手写的格式摘要（日常读这一份，≤4,000 字符）；完整字段在 <see cref="FormatFullText"/>。</summary>
    internal const string FormatText = """
# 动作格式（摘要）

> 先 `guide(task)`。本文只讲草稿 JSON 骨架与工作流；完整字段 / 类型表 / 子动作与脚本细节用 `docs_get("format-full")`，单元参数用 `docs_get("units/<key>")` 单卡或 `units_get(key)`。

## 1. 结构

```json
{"name":"动作","description":"一句话",
 "variables":[{"key":"who","type":"text","default":"世界","direction":"input"}],
 "steps":[{"unit":"ui.toast","in":{"text":"你好 ${who}"}}]}
```

- `variables[].type`：`text` / `number` / `bool` / `list` / `object`；`direction`：`input`（运行前问一次）/ `local`（默认）/ `output`（仅子动作）。
- 控制流也是步骤：`flow.if` 的分支在 `then` / `elif` / `else`，循环体在 `body`，并行在 `branches`；条件在步骤字段 `when`（`{match, rows:[{left, op, right, negate}]}`），不在 `in`。
- 步骤字段：`unit` / `in` / `out` / `note` / `disabled` / `onFail`（`stop` 默认、`continue`）/ `delayMs` / `retry` / `retryDelayMs`；`out` 的变量在这一步前会清成零值。
- `op`：`equals` / `notEquals` / `contains` / `notContains` / `startsWith` / `endsWith` / `regex` / `isEmpty` / `isNotEmpty` / `greater` / `less` / `greaterOrEqual` / `lessOrEqual` / `isTrue` / `isFalse` / `found` / `notFound` / `active` / `notActive`。

## 2. 一行一步（推荐）

`staging_create(title, stepsText, check=true)`，或 `staging_write(draftId, stepsText)`；子步骤缩进两级。

```text
text.clipboard operation="read" -> text=raw
text.process operation="trim" text=${raw} -> text=clean
flow.if left=${clean} op="isEmpty"
  flow.stop
```

- 参数写 JSON 字符串 / 数字 / `true` / `false`；`${变量}` 是变量引用。
- 行尾属性：`@note="…"` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryOn=notFound,timeout`。
- 整份动作文本（`[action]` / `[variables]` / `[steps]` / `[sub 名]`）用 `staging_open(format="text")` 读回，写回再 open 应一字不差。

## 3. 参数与类型

每个 `in` 值两种写法：字面量（可含 `${变量}`）或 `{"var":"变量"}`；整串只有一个 `${名}` 等于 `{"var":"名"}`。
`Raw:true` 的参数不解析 `${…}`：`script.*` / `browser.script` 的 `code`，`ui.xaml` 的 `xaml` / `data`。

目标类型转换：text→number 只认纯数字；text→bool 认 `true/false/1/0/yes/no/y/n/on/off`；text→list 按换行 / 逗号拆，`[…]` 当 JSON 数组。列表不能喂 number 参数（求和 / 平均用 `data.list`）；结构化互转只有 `data.json` / `data.jsonEncode`。

## 4. 工作流

1. `guide(task)` → 路线 / 技能 / 精简卡。
2. `units_list(query / produces / consumes)` 找键 → `docs_get("units/<key>")` 单卡 → 缺参数再 `units_get(key)`。
3. `staging_create(title, program|stepsText|source, check=true)` 建草稿 + 写 + 检；改已有动作传 `copyFromActionId`。
4. `staging_patch` 最小改动 / `staging_write` 整份写；都回 `revision`。
5. `staging_check` 默认 compact（`ok` / `blocking` / `warning` / `checkToken`）；`runnable=true` 才交付。
6. 需要真跑再 `staging_run(wait:true)`；最后 `staging_save(checkToken)` 冻结。

## 5. 校验器

error：未知单元 / 参数 / 选项值；可见必填缺失；写死类型不符；`${变量}` 未声明；`out` 键不存在；条件无效；脚本语法 / 素材超限。
warning：当前选项不支持的参数；列表输出写进 number / bool；`out` 写到未声明变量；文件夹参数写成文件路径。
位置是 `#3 · 满足时 › 第 1 个`。子动作另有 `flow.return` 作用域、输出未赋值、调用成环。

## 6. 文件与脚本

草稿 `files/` 放图片 / 脚本 / 文本数据（图片 ≤16 MB、DLL ≤32 MB、其它 ≤4 MB、整夹 ≤64 MB）；`files/x.png` 与裸 `x.png` 都先在这里找，别写绝对路径；`__files` 是当前作用域资源根。
默认 `script.action`（`create(shape="script", source=…)`）：文本 / 表格 / JSON / 文件 / 网络 / 循环与连续操作由代码实现；键鼠、窗口、截屏经 `lt.Actions.RunStep`、`lt.Window`、`lt.Screen` 调用。组合步骤仅用于需要逐步查看、单步重试、调整顺序、弹出界面，或流程仅 1–2 个单元组成。单步补代码用 `script.csharp`；需要解释器或第三方库时用 `script.python` / `powershell` / `ahk` / `dotnet`，先看 `health.environment.runtimes`。详见 `format-full` §6 与 `api` 索引。

## 7. 下一步

完整原始格式（类型表、全部字段、子动作）`docs_get("format-full")`；示例 `examples`；网页 `browser`；界面 `ui`；字段 `fields/<名>`；单元单卡 `docs_get("units/<key>")`。
""";

    /// <summary>手写的完整格式（按需读：<c>docs_get("format-full")</c>）。</summary>
    internal const string FormatFullText = """
# LTools 动作格式（完整）

> 随 LTools 分发，**每次启动按程序内置内容重写**（改规则请改仓库 `Core/Ai/Knowledge/`）。
> 动作只能经暂存区产出草稿，正式动作与全局子动作对你**只读**；采纳由用户在面板左栏的暂存区点。
> **先调 `ltools_guide(task)`**：它给任务路由（技能 / 文档 / 单元）。日常读 `format` 摘要；
> 本文是完整版（`format-full`），按需查字段、类型表与子动作。`examples`（完整例子）、`browser`（网页）、
> `ui`（XAML）、`fields/<名>` 按需读。

## 1. 结构

动作单元分 13 类：**键鼠与输入 / 流程 / 文本与数据 / 剪贴板 / 文件 / 网络 / 浏览器 / 窗口与程序 / 屏幕 / 图片 / 界面 / 脚本 / LTools 功能**；用 `units_list` 找键，`docs_get("units/<key>")` 读单卡（`units` 只是目录）。

容易忘的能力：`screen.table`（屏幕表格 → TSV / CSV）、`image.qrcodeGen` / `qrcodeRead`、`image.transform`（裁剪 / 缩放 / 转格式）、`input.macro`（键鼠回放）、`ui.xaml`（本机窗口界面，控件事件回动作内子动作）；`ui.textWindow`（结果窗；`language:"markdown"` 可切预览，`json` / `csharp` / `python` 等按语法高亮）、`ltools.note*`（速记）、`crypto.*` / `text.hash`、`app.runCommand` / `script.*`（脚本）。

```json
{
  "name": "动作名称",
  "description": "一句话说明",
  "variables": [
    { "key": "who", "type": "text", "default": "世界", "direction": "input" }
  ],
  "steps": [
    { "unit": "ui.toast", "in": { "text": "你好 ${who}" } }
  ]
}
```

- `variables[].type`：`text` / `number` / `bool` / `list` / `object`；`direction`：`input`（参数框：面板磁贴 / 热键 / 悬浮按钮运行前弹一次、记住填过的值）/ `local`（默认，不问）/ `output`（只在子动作里有意义，见第 8 节）。
- `steps` 是普通数组，控制流也是普通步骤：`flow.if` 的分支放 `then` / `elif` / `else`（`elif` 是数组，每项 `{"when": {...}, "steps": [...]}`，按顺序判定、第一个成立的执行），循环体放 `body`，并行放 `branches`（每项 `{"name": "...", "steps": [...], "out": {"分支变量": "父变量"}}`）。
- 并行分支：`flow.parallel` 的每一支在独立子运行里同时跑，父运行按 `in.wait`（`all` / `any`）和 `in.timeoutMs` 等收尾；分支里不能用 `flow.break` / `continue` / `return` / `stop`；两支写同一个父变量 = 校验错误。
- **条件是条件组，不是步骤参数**：`flow.if` / `flow.while` 用步骤字段 `when`，形状是 `{"match": "all|any", "rows": [{"left": ..., "op": "equals", "right": ..., "negate": false}]}`。`match` 省略 = `all`（全部满足 / 且），`any` = 任一满足（或）；一元判断（`isEmpty` / `isTrue` / `found` …）不写 `right`；`negate` 把这一行的结论取反。多行就是「数值范围」这类条件，`A 且 (B 或 C)` 请用嵌套的 `flow.if`。它们的 `in` 里没有 `left` / `op` / `right`。
  `op`：`equals` / `notEquals` / `contains` / `notContains` / `startsWith` / `endsWith` / `regex` / `isEmpty` / `isNotEmpty` / `greater` / `less` / `greaterOrEqual` / `lessOrEqual` / `isTrue` / `isFalse` / `found` / `notFound` / `active` / `notActive`；`units_get` 的 `condition` 也给同一份（`needsRight` = 要写 `right` 的那些）。
- 步骤字段：`unit` / `in` / `out` / `note` / `disabled` / `onFail`（`stop` 默认、`continue`）/ `delayMs`（成功后等多少毫秒）/ `retry` + `retryDelayMs`（失败后重试，默认 0 次 / 500 ms）；循环步骤另有 `intervalMs`（两轮之间等，`0` = 不等）。
- 「等待」有三种，别混：步骤 `delayMs`（这一步成功后等）、单元 `timeoutMs`（等目标出现）、`flow.delay.ms`（无条件等）。用户说「改等待」时先确认是哪一种。
- `out` 映射到的变量在这一步执行前会清成零值（`bool` false、`number` 0、`list` / `object` 空、`text` 空），所以「这次没写」读到的是空值，不是旧值；参数在清空之前求值，`${同名变量}` 当输入照常能读旧值。
- 变量可以先不声明：`out` / `flow.set` 运行时会创建它，只是变量表里看不到（`check` 给 warning）。声明了更清楚；只有 `direction: input` 的变量会进参数框。
- 常驻 / 值守：`resident=true` 时不设时长 / 步数 / 循环轮次上限。常驻动作可再设 `restart`：`off`（默认）/ `onFailure`（`failed` / `budget` / `startFailed` 后重启）/ `always`（除 `user` / `parent` / `supervisor` / `appExit` 外都重启，含成功与 `flowStop`），`restartBackoffMs` 500–60000（默认 1000，指数递增封顶 60 秒）。只有常驻能设；用户停止 / 退出不重启。

## 1.1 一行一步（推荐）

MCP 直接收文本，不必拼 JSON：`ltools_staging_create(title, stepsText, check=true)`，
或对已有草稿 `ltools_staging_write(draftId, stepsText, expectedRevision)`。

- 步骤一行一步：`unit 参数=值 -> 输出=变量`；子步骤缩进两级；`elif` / `else` / `branch` 与对应行对齐。
- 参数文本写 JSON 字符串（`"a\nb"`），数字 / `true` / `false` 裸写；`${变量}` 是变量引用；列表 / 对象写紧凑 JSON。
- 属性接在行尾：`@note="…"` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryDelay=800` / `@retryOn=notFound,timeout`。
- 变量可以单独给 `variables`（JSON 数组），也可以写进整份动作文本（`staging_open(format="text")` 的形状）：

```text
[action] name="剪贴板去空格"
[variables]
var raw: text = ""
var clean: text = ""
[steps]
text.clipboard operation="read" -> text=raw
text.process operation="trim" text=${raw} -> text=clean
text.clipboard operation="write" text=${clean}
```

- `staging_open(format="text")` 读回同一份文本；写回文本 → check → 再 open 应一字不差。
- JSON 仍然能用：`program`（整份）与 `variables`（变量数组）不会消失。

## 2. 参数两态

`in` 里的每个值只有两种写法：

```json
{ "text": "字面量，可含 ${变量}" }
{ "text": { "var": "变量名" } }
```

- 字面量可以是字符串 / 数字 / 布尔 / 数组 / 对象；文本里的 `${名}` 运行时求值，`$$` 是字面的 `$`。
- **整串只有一个 `${名}` 等价于 `{"var": "名"}`**：拿到变量本身，列表 / 对象不会被压成文本；夹在文本里（`"共 ${n} 项"`）才是拼接。路径可写 `a.b[0]`。
- **要先算一个值再当参数，就写成单独一步**（`"out": { "x": "foundX" }`），下一步 `{"var": "foundX"}` 引用。参数里不能内联动作单元。
- 例外：`Raw: true` 的参数原样传入、**不解析 `${…}`**：`script.*` 与 `browser.script` 的 `code`，以及 `ui.xaml` 的 `xaml` / `data`。

## 3. 类型转换

参数表里的「类型」是**目标类型**：绑定参数时按它转换一次，转不了才报类型错。别为了凑类型多写一步转换。

| 手上的值 → 参数要 | text | number | bool | list | object |
|---|---|---|---|---|---|
| text | 原样 | 纯数字才成（`12元` / `1,234` 失败） | true/false、1/0、yes/no/y/n/on/off；空 = false | 按换行 / 逗号拆；`[…]` = JSON 数组 | 不转 |
| number | `2.7` | 原样 | 非 0 = true | 不转 | 不转 |
| bool | `true` / `false` | 1 / 0 | 原样 | 不转 | 不转 |
| list | `[a, b]`（不是 JSON） | 不转 | 不转 | 原样 | 不转 |
| object | 有 `text` 成员就用它，否则 `{k=v}` | 有 `number` 成员就用它 | 有 `found` / `flag` 成员就用它 | 不转 | 原样 |

三条最常踩的：

- **列表不能喂数字参数**。一列数字求和 / 平均一步就有：`data.list(operation: "sum" / "avg")`；别的累加用 `flow.forEach` + `data.calc` 写回同一个变量（累加变量要先有值）。`flow.set` 的 `append` 是文本拼接，不能当累加器。
- **结构化互转只有两个单元**：`data.json`（JSON 文本 → 值）/ `data.jsonEncode`（值 → JSON 文本）；没有通用的「类型转换」单元。
- 要清洗货币符号 / 千分位，用 `text.regex` 只取数字部分，或 `script.csharp`。
- **对象 / 列表直接拼进文本参数会变成 `{k=v}` / `[a, b]`**（不是 JSON）：要传给 `web.request.body`、`app.runCommand` 或写文件，先 `data.jsonEncode` 成文本。
- **没有 CSV / 表格筛选单元**：`screen.table` 是屏幕 OCR，不是 CSV 读写；CSV 按条件筛行走脚本（`csv` 模块）或 `file.read` + 循环，别找不存在的 `data.csv`。

## 4. 工作流

0. `ltools_health`：先看 `environment` 与 `browser`。
   - 坐标：屏幕物理矩形与 `scale`、虚拟桌面、光标、**前台窗口**、常用目录；坐标一律**物理像素**，原点以 `environment.virtualScreen` 为准（多屏可能是负坐标），图片像素 → 屏幕物理像素 = 图片像素 ÷ `thumbnail.scale` + `bounds.left/top`。
   - 运行时：`runtimes` 里有没有 python / uv / node；只有真要写 Python / Node 才看（短脚本默认 `script.csharp`，零依赖）。
   - 浏览器：开关 / 默认浏览器 / 站点白名单 / 已连接会话与扩展版本；`sessions` 为空 = 没连扩展，先让用户安装 / 启用。
   - `allowRealRun=false` 时 `staging_run` / 浏览器只读工具 / `ltools_probe` / `ltools_http` 都会返回 `real_run_disabled`：先让用户在 设置 → 连接 → AI 助手 打开，别反复重试。
   **探索用只读工具，不要建临时动作**：
   - 窗口 / 进程：`ltools_windows_list` / `ltools_process_list` 拿标题 / exe / 类名 / 句柄 / pid。
   - 控件：`ltools_uia_tree`（可按 `exe` / `handle`；`exe` 没命中直接 `not_found`）。
   - 屏幕：`ltools_screenshot`（`source=window` 截后台窗口）；取字 / 找图 / 取色前先用 `ltools_probe` 跑 `screen.ocr` / `screen.findText` / `screen.findImage` / `screen.pixel`。
   - 数据 / 文件 / 文本：用 `ltools_probe` 跑一次真实输入输出（只对 `units_get.probeable=true` 的单元）。
   - 接口：`ltools_http` 确认登录态 / 请求头 / 响应形状；它返回响应头（含 `Set-Cookie`），可以自己调登录接口拿 token。它**不会自动带浏览器 Cookie**；要用浏览器登录态，先 `browser.getCookies`（动作步骤）或让用户给 token。动作里的 `web.request.headers` 是逐行「名字: 值」文本，`ltools_http.headers` 是 JSON 对象，抄回去要换形状。
   - 浏览器：`ltools_browser_open` 打开页面 → `ltools_browser_inspect`（不带 locator 看大纲，带 fields 批量取字段）。
   **别猜坐标、别猜参数。**
1. `ltools_units_list` / `ltools_units_get`：确认能力与参数，**不要臆造动作单元键**。列表可按类型反查（`produces` / `consumes`）；`units_get` 的 `optionParams` 说明「哪个选项要哪些参数」，**只填当前选项要用的**（别的填了不生效，`check` 给 warning）。
2. `ltools_staging_create(title, description?, copyFromActionId?, kind?, copyFromSubActionId?, shape?, program?, source?, stepsText?, variables?, check?)`：新草稿；**推荐一次给初稿**（`program` / `source` / `stepsText` 三选一，`check=true` 直接回 compact check 与 `checkToken`）。改用户已有动作先 `ltools_actions_list` 找 id、`ltools_actions_get` 看结构，再传 `copyFromActionId`（program 与那个动作的 `files/` 会一起复制成独立副本）。要写**公共子动作草稿**传 `kind="subaction"`；改已有子动作再传 `copyFromSubActionId`（定义与 `files/` 一起复制）。键鼠回放（`type=macro`）**不能** `copyFromActionId`（会报错）：要改就让用户重录 / 在编辑器里处理；数据内联在动作里，复用要 `actions_get` 找到那一步再搬进草稿。
3. `ltools_staging_open(draftId)`：需要看现有 `program` / `files` / 绝对目录 `directory` 时才读；`create` / `write` / `patch` / `check` 的回执都带 `revision`，不必为了拿 revision 先 open。`format="text"` 读整份动作文本（一行一步）。
4. 写草稿：`ltools_staging_write(draftId, program|source|stepsText, expectedRevision)` 整份写（`variables` 配 `stepsText`），或直接改 `<directory>/program.json` 与 `files/`（`revision` 从文件内容重算）。**草稿目录就是工作区**：形态按 `rules` 的形态判断（默认 `script.action`）；要独立脚本文件就放进 `files/`（见 6.1）。写的时候报 `version_conflict` = 内容被改过，先 `staging_open` 重读再写。
5. `ltools_staging_check(draftId, checkScripts?)`：默认 compact（`ok` / `blocking` / `warning` / `errors≤5` / `issues≤5` / `checkToken`）；`ok` 为真 = 没有 error。**warning 也要逐条看**（路径 / 选项组合 / 图片 / 未声明变量这类问题运行时才炸）；静态校验不执行系统对话框、文件 IO 或真跑。默认同时检查 `script.*` 的语法（`checkScripts=false` 只查结构）与 `files/` 的类型 / 大小。要 `usedSpecs` / `schema` / `sourceDiff` 时传 `sections`。
6. `ltools_staging_run(draftId, startPath?, stopBeforePath?, inputs?)`：**真实执行，没有干跑**——会真的动键鼠、执行草稿里的命令 / 脚本，需要用户在设置 → 连接 → AI 助手里打开「允许 AI 真跑」。开跑前先备份要改的目标，或只对副本操作；浏览器动作边操作边在真实页面上验证。先分步跑（动作草稿与子动作草稿都支持）：`startPath` 从某个**顶层**步骤开始（`/steps/N`），`stopBeforePath` 跑到不可逆步骤（提交 / 删除 / 发送 / 付款）之前停下，看轨迹确认前半段，再去掉（`disabled`）或修正不可逆步骤、整份跑。子动作草稿按真实子动作语义跑：允许 `flow.return`，`input` 变量用 `inputs` 传，结果在 `outputs` 里读（`wait=true` 直接回；`traces=true` 才有前 20 条轨迹，完整轨迹用 `run_output` 分页）。`needs_human` = 这一步要人等（拾取 / 选文件 / 输入框 / 确认框 / 取点），MCP 不会替你等，把它留给用户。
7. 写完就交给用户：告诉他草稿标题，去**超级面板左栏的暂存区**采纳（动作草稿才有「采纳到场景」；子动作草稿是「采纳为公共子动作 / 覆盖来源子动作」。**你没有采纳能力，也不用问他要不要采纳**）。`ltools_staging_save(draftId, expectedRevision, summary?, checkToken?)` 用 check 回的 `checkToken` 冻结版本；不给 token 会自动 check，有 error 拒绝保存。废弃 / 失败的草稿用 `ltools_staging_delete` 删掉，别留在暂存区。

## 5. 校验器拦什么

**error**（必须清零才能保存）：未知动作单元 / 未知参数；可见的必填缺失；写死的值类型不符；枚举值不在选项里；枚举 / 多选参数写了变量（要按条件选就写两个 `flow.if` 分支）；`${变量}` 未声明；`out` 的键不是该单元声明的输出键；条件运算符 / 正则无效；子动作 / 宏不存在；参数里内联了动作单元；引用的草稿图片不存在；脚本语法错误（`checkScripts=true`）；`files/` 文件类型 / 大小超过上限。

**warning**（不拦，值得改）：当前选项不支持的参数（运行按默认值，等于没写）；列表 / 对象输出写进 `number` / `bool` 变量；`out` 写到变量表里没有的变量；文件夹参数写成了文件路径（运行时会拆成父目录 + 文件名，但最好写清楚）。

位置一律是人话标签：`#3 · 满足时 › 第 1 个`（`#3` 是编辑器步骤列表里的扁平步号）。

子动作另有三条：`flow.return` 只能出现在子动作里；输出变量没被任何步骤赋值（warning）；子动作调用成环（error）。

## 6. 文件与脚本

草稿 `files/` 收**图片**（`.png .jpg .jpeg .bmp .gif .webp`）、**脚本**（`.py .js .ps1 .sh .bat .cmd .ahk .cs .dll …`）与**文本数据**（`.json .csv .txt .md .xml .yaml .ini .sql .html …`），单张图片 ≤ 16 MB、DLL ≤ 32 MB、其它单个文件 ≤ 4 MB、整个 ≤ 64 MB。动作草稿采纳后整目录进 `actions/<id>/files/`；子动作草稿采纳后进 `subactions/<id>/files/`。**运行时以当前作用域的 `files/` 为资源根**：`files/x.png` 与裸 `x.png` 都先在那里找，所以别写绝对路径。文件类单元要读组件素材时用保留变量 `__files` 拼绝对路径（如 `${__files}/data.json`）；公共子动作进入自己作用域后 `__files` 会切换，不会借用调用方的素材。

模板图用 `ltools_screenshot` 产：传 `draftId` 写进草稿 `files/`（返回 `files/shot-….png`），`source` = `screen` / `foreground` / `region`（后者要 `x,y,w,h`）/ `window`（配 `window` 句柄，可截后台窗口）；不传 `draftId` 写运行期 `cache/images/`。窗口图含边框 / 阴影，坐标换算用它的 `bounds`。**探索 / 做模板用 `ltools_screenshot`；动作里用 `screen.capture`**（输出 `file` 交给识字 / 找图）。`ltools_probe` 对 `file.read` / `file.list` 有护栏（8 MB / 200 条）；更大的数据写进草稿用脚本处理。

### 6.1 写脚本

默认 `script.action`（一段 C#，1 张卡开工）：文本 / 表格 / JSON / 文件 / 网络 / 循环与连续操作由代码实现；
键鼠、窗口、截屏经 `lt.Actions.RunStep`、`lt.Window`、`lt.Screen` 调用；
组合步骤仅用于需要逐步查看、单步重试、调整顺序、弹出界面，或流程仅 1–2 个单元组成；
单步补代码用 `script.csharp`；需要独立 `.py` / `.ps1` 文件时用文件脚本，**目录就是你的开发目录**。

**先挑运行时**（从零依赖到要本机环境，默认用前面的）：

| 单元 | 依赖 | 适合 |
| --- | --- | --- |
| `script.csharp` | 无（Roslyn + 普通权限宿主随 LTools 分发） | **默认**：解析 / 转换 / 调单元 / 调子动作 / 常驻 |
| `script.assembly` | 无（Roslyn 随包） | 编译 DLL 给后续脚本 `Assembly.LoadFrom` |
| `script.ahk` | 无（`runtime\autohotkey` 随包，不依赖本机安装） | 输入模拟、热键 / 窗口的语义化写法 |
| `script.powershell` | 系统自带（pwsh 7 优先，否则 Windows PowerShell 5.1） | 系统管理、现成的 PS 脚本 |
| `script.dotnet` | 本机 **.NET SDK** | 多文件工程、NuGet、要 `dotnet run --file` |
| `script.python` | 本机 **CPython** | 必须用第三方库（openpyxl / pandas / pdfplumber…） |

只有前面做不了、或者复杂度真的过高，才往下走；用最后三个之前先 `ltools_health.environment.runtimes` 确认解释器在，没装会按 `precondition` 失败。

只有要解释器或第三方库时，才走「文件脚本 + 运行命令」这条路：

1. 脚本放 `files/extract.py`；在 `<directory>` 里用你的 shell 跑通：`cd <directory> && python files/extract.py <参数>`。
2. 动作里用「运行命令」复现：`workdir: "files"`、`command: "python extract.py <参数>"`。相对工作目录先按动作自己的目录解析，草稿与采纳后是同一个位置。
3. 依赖别装进 `files/`（会随动作复制 / 备份 / 导出）：用 `uv run --with openpyxl extract.py …`，或在脚本头写 PEP 723 依赖块。
4. 「运行命令」勾 `capture: true` 才有 `stdout` / `stderr` / `exit` / `ok`；**非 0 退出不算这一步失败**，要当失败就加一步「如果 `ok` 为假」。
5. 调试完删掉临时文件，`files/` 里只留动作真正要用的东西。

短脚本默认 `script.csharp`（`lt.Actions.RunStep` / `lt.Actions.CallSub` 见下）。真要 Python 的库或 PowerShell 的系统命令，才换 `script.python` / `script.powershell`：`code` 是代码正文（不解析 `${变量}`），**不落文件**，报错行号就是写的那一行；变量用两个环境变量交换——`LTOOLS_VARS_IN` 是全部变量（JSON，只读），要写回就把 JSON 写到 `LTOOLS_VARS_OUT`（不写就什么都不变）。Python 优先用随脚本注入的 helper：`from ltools import vars as v`，`v.get("名")` / `v.set("名", 值)` / `v.list()` / `v.flush()`；类型按 JSON 保留，正常退出也会自动 flush。也可以直接 `json.load(open(os.environ["LTOOLS_VARS_IN"], encoding="utf-8"))` → `json.dump({...}, open(os.environ["LTOOLS_VARS_OUT"], "w", encoding="utf-8"))`。PowerShell：`Get-Content $env:LTOOLS_VARS_IN -Raw | ConvertFrom-Json` → `@{...} | ConvertTo-Json | Set-Content $env:LTOOLS_VARS_OUT -Encoding utf8`。退出码非 0 = 这一步失败。**要长期维护的大脚本仍然放 `files/`** 用「运行命令」跑（随动作备份 / 导出、能单独改）。

C# 脚本（`script.csharp`）里可以用 `lt.Actions.RunStep("单元键", new { 参数 = 值 })` 复用单个动作单元（返回输出字典，
`flow.*` / `sub.run` / `script.*` 和带 body 的单元不行），用 `lt.Actions.CallSub("子动作id", …)` 调子动作；
变量用 `lt.Vars`，状态用 `lt.State`，日志用 `lt.Log`。控制流直接写 C#。要让脚本跟着动作一直跑，把动作设成常驻
（`program.resident = true`）并把脚本超时设成 `-1`。

要把 C# 类库编译成 DLL 给后续脚本 `Assembly.LoadFrom`，用 `script.assembly`：只编译不执行，生成物默认落
`files/generated/assemblies`，支持 `#r`，不支持 NuGet / `#:package` / `#load`；输出 `path` / `name` / `types` / `cached`。
通用 JavaScript 没有独立单元：网页内 JS 用 `browser.script`，通用逻辑用 C# / 文件应用。

捕获输出按 UTF-8 → 系统 OEM 自动解码，中文不用自己转码；含空格的路径照常加引号。

## 7. 纪律

- **真实执行纪律**：没有干跑，`ltools_staging_run` 直接作用在用户的真实环境里。动手前先备份要改的文件，或者只对副本操作；浏览器动作边操作边制作，每一步都让真实页面验证过。不可逆步骤（提交 / 删除 / 发送 / 付款）放到最后，先用 `stopBeforePath` 分步跑到它之前。
- **失败性质**：`notFound`（找不到窗口 / 文字 / 图 / 文件）、`timeout`（等到上限）、`precondition`（参数 / 环境不满足）、`aborted`（停止）；`retryOn` 只认 `notFound` / `timeout` / `precondition` / `unknown`（`aborted` 不可重试）。命中类（点击 / 读文本 / 点图 / 点字）找不到才是失败。
- **等待类的超时不报错**，看各自的「等到了」输出：`browser.wait` 看 `done`；`window.wait` 看 `done`（`found` 是当前有没有窗口）；`screen.findImage` / `findText` 看 `found` / `done`；`input.waitClipboard` 看 `changed`；`input.waitKey` / `screen.waitChange` 看 `found` / `changed`。要当失败就配 `flow.if` + `flow.stop`。
- **token / 密码不要写进变量默认值或动作文件**：用 `direction: input` 让用户运行时填；`staging_run(inputs)` 与 `run_output` 会展开参数，试跑后别把敏感值留在草稿 / 轨迹里。
- **能停**：长循环 / 等待按停止热键可中断；MCP 用 `ltools_run_stop(runId)`；`ltools_probe` 默认 20 秒超时。
- 脚本 / shell 调试的前提：你的文件与 shell 和 LTools 在**同一台机器**；跨机客户端只能用 `staging_write` 与草稿 `files/`。
- 能力不够先写脚本，真做不了才说不支持；**不要臆造动作单元键**，也不要写配置文件或 `actions/` 目录。
- 能用动作单元顺起来的流程就别写脚本（面板里看得懂、能单独重试、能拖位置）。
- 动键鼠的步骤之间留等待（`flow.delay` 或单元自带的 `timeoutMs`）；点不动就是没找对，别用偏移硬凑。
- 桌面注入前确认目标窗口在前台：`input.mouse` / `input.sendKeys` / `text.send` 的 `target` 填标题片段会自动激活；`ui.uia` 不会，点之前先 `window.operate(activate)`。等控件出现用 `ui.uia` 的 `timeoutMs`（`-1` = 一直等），别先 `flow.delay` 猜。
- 用户动作只读；要改就 `copyFromActionId` 复制成草稿。

## 8. 子动作（函数）

子动作与动作同构（`variables` + `steps`），只多一个方向约定：

```json
{
  "id": "01j2k4m6p8q0r2s4t6v8w0x2y4",
  "name": "打招呼",
  "variables": [
    { "key": "who",  "type": "text", "default": "世界", "direction": "input" },
    { "key": "text", "type": "text", "default": "",     "direction": "output" }
  ],
  "steps": [
    { "unit": "flow.set", "in": { "name": "text", "value": "你好 ${who}" } }
  ]
}
```

- `id` 就是文件名（26 位小写 ULID，首字符 `0`–`7`）。**正式库仍然只读**；要写就 `ltools_staging_create(kind="subaction", copyFromSubActionId?)` 建草稿，写完交给用户采纳。
- `input` = 调用方按名字传值，`output` = 按 `out` 映射写回调用方。调用：`{"unit":"sub.run","in":{"subAction":"<id>","who":"LTools"},"out":{"text":"greeting"}}`——参数名就是输入变量名，先 `ltools_subactions_get(id)` 看签名。
- 子动作草稿的 `program` 仍是 ActionProgram：变量用 `direction` 标 `input` / `output` / `local`；固定 `resident=false`、`restart=off`、`subActions=[]`。`staging_write` 会强制归一化，写了也会被清掉。
- 试跑用 `ltools_staging_run`：`inputs` 只接受 `input` 变量；`startPath` / `stopBeforePath` 只支持顶层步骤；`flow.return` 正常结束；输出在 `run_output.outputs`。
- 子动作自己的素材写进草稿 `files/`，采纳后整目录进 `subactions/<id>/files/`；运行时就是它的资源根，`__files` 跟着切换。
- `flow.return` 结束子动作（已赋值的输出照常带回）；`break` / `continue` 不穿透到调用方。
- 你只能读正式库：`ltools_subactions_list` / `get` 拿签名、素材清单和调用方；**写、删、采纳由用户在暂存区 / 子动作库里做**。
- **草稿可以调草稿**：动作草稿里的 `sub.run` 可以指向子动作草稿（解析顺序：动作内 → 子动作草稿 → 正式库，同 id 草稿优先；正式动作只看正式库）。所以试运行能先跑通再让别人采纳；但采纳动作草稿前必须先把被引用的子动作草稿采纳掉，`ltools_staging_save` / 采纳会被 `DraftPromoter` 拒绝，提示里会列出是哪几个子动作。删除还被草稿引用的子动作草稿同样会被拦住。
""";

    /// <summary>手写的完整示例与常用链路（自测会拿它逐段校验）。</summary>
    internal const string ExamplesText = """
# 完整示例

> 随 LTools 分发，**每次启动按程序内置内容重写**。每段都可以直接当草稿的 `program.json`（`id` 由 LTools 管）。

## 1. 打开记事本写一句话

```json
{
  "name": "打开记事本写一句话",
  "description": "启动记事本，等窗口出来，输入一行文字并回车",
  "steps": [
    { "unit": "app.launch", "in": { "target": "notepad.exe" } },
    { "unit": "flow.delay", "in": { "ms": 800 } },
    { "unit": "text.send", "in": { "text": "Hello from LTools", "appendEnter": true } }
  ]
}
```

## 2. 截前台窗口 → 识字 → 提示

```json
{
  "name": "识别前台窗口文字",
  "description": "截前台窗口，识别其中的文字并提示",
  "variables": [
    { "key": "shot", "type": "text", "default": "" },
    { "key": "words", "type": "text", "default": "" }
  ],
  "steps": [
    { "unit": "screen.capture", "in": { "mode": "foreground" }, "out": { "file": "shot" } },
    { "unit": "screen.ocr", "in": { "image": { "var": "shot" } }, "out": { "text": "words" } },
    { "unit": "ui.toast", "in": { "title": "识别结果", "text": "${words}", "durationMs": 6000 } }
  ]
}
```

截图与识字是两步：`screen.capture` 出 png 文件的路径，`screen.ocr` 只读图片（图片来源用 `source` 选，默认 `image`）。

## 3. 剪贴板里的百分比求和（正则 + 循环累加）

```json
{
  "name": "百分比相加并写回剪贴板",
  "description": "读出剪贴板文本里的百分比数字相加，结果写回剪贴板",
  "variables": [
    { "key": "sum", "type": "number", "default": 0 },
    { "key": "raw", "type": "text", "default": "" },
    { "key": "nums", "type": "list", "default": [] },
    { "key": "n", "type": "text", "default": "" },
    { "key": "rounded", "type": "text", "default": "" }
  ],
  "steps": [
    { "unit": "text.clipboard", "in": { "operation": "read" }, "out": { "text": "raw" } },
    { "unit": "text.regex",
      "in": { "text": { "var": "raw" }, "pattern": "(-?\\d+(?:\\.\\d+)?)\\s*%", "group": 1 },
      "out": { "list": "nums" } },
    {
      "unit": "flow.forEach",
      "in": { "items": { "var": "nums" } },
      "out": { "item": "n" },
      "body": [
        { "unit": "data.calc",
          "in": { "operation": "add", "a": { "var": "sum" }, "b": { "var": "n" } },
          "out": { "number": "sum" } }
      ]
    },
    { "unit": "data.number",
      "in": { "value": { "var": "sum" }, "operation": "round", "digits": 1 },
      "out": { "text": "rounded" } },
    { "unit": "text.clipboard", "in": { "operation": "write", "text": "百分比合计：${rounded}%" } }
  ]
}
```

要点：`data.calc` 的 `a` / `b` 是数字参数，正则取出的 `2.7` 直接喂进去就行；`sum` 由变量默认值 0 开始；
`group: 1` 让正则只留数字部分。纯求和不用循环（`data.list(sum)` 一步就够），这里是为了演示循环里累加。

## 4. 脚本处理动作单元做不了的格式

`files/extract.py`（openpyxl）在草稿目录里先跑通，动作只负责选文件、跑脚本、看结果：

```json
{
  "name": "提取表格里的金额",
  "description": "选中一个 xlsx，把金额列在 3 与 6 之间的行另存为 *_out.xlsx",
  "variables": [
    { "key": "input",  "type": "text", "default": "" },
    { "key": "picked", "type": "bool", "default": false },
    { "key": "stdout", "type": "text", "default": "" },
    { "key": "stderr", "type": "text", "default": "" },
    { "key": "ok",     "type": "bool", "default": false }
  ],
  "steps": [
    {
      "unit": "file.select",
      "in": { "kind": "openFile", "filter": "Excel|*.xlsx", "title": "选要处理的表格" },
      "out": { "path": "input", "found": "picked" }
    },
    { "unit": "flow.if",
      "when": { "rows": [ { "left": { "var": "picked" }, "op": "isFalse" } ] },
      "then": [ { "unit": "flow.stop" } ] },
    {
      "unit": "app.runCommand",
      "in": { "command": "uv run --with openpyxl extract.py \"${input}\"", "workdir": "files", "capture": true },
      "out": { "stdout": "stdout", "stderr": "stderr", "ok": "ok" }
    },
    { "unit": "flow.if",
      "when": { "rows": [ { "left": { "var": "ok" }, "op": "isFalse" } ] },
      "then": [ { "unit": "ui.toast", "in": { "title": "脚本失败", "text": "${stderr}", "durationMs": 12000 } } ] },
    { "unit": "ui.toast", "in": { "text": "完成：${stdout}", "durationMs": 6000 } }
  ]
}
```

要点：`workdir: "files"` 在草稿与采纳后是同一个目录；`capture: true` 才有 `stdout` / `stderr` / `ok`；
非 0 退出**不算这一步失败**，所以用「如果 `ok` 为假」把 `stderr` 给用户看。

`file.select` 需要人操作：MCP 真跑会在它之前返回 `needs_human`。要让这段可试跑，把路径改成 `input` 变量（去掉 `file.select`），用 `staging_run(draftId, inputs: {"input": "…"})` 注入。
`initialDir` 是**文件夹**（正斜杠 / 反斜杠都行）；写完整目标文件也能跑（会拆成父目录 + 预填文件名），`check` 会给 warning。
静态校验只检查结构 / 类型，不会替你打开系统对话框验证路径。

## 5. 在真实网页上登录并读提示

完整 JSON 见 `docs_get("browser")` 第 8 节（同一份登录例子 + 抓列表）。要点：先 `ltools_browser_inspect` 确认定位器与匹配数；
`browser.open` 的输出 `session` 传给后续步骤（留空也行，会用最近一个会话）；
点登录后页面可能还在加载，后面用 `browser.getText` 的 `timeoutMs` 等目标元素，不要在两步之间硬写 `flow.delay` 猜时间。

## 6. 常用链路

| 想做的事 | 拼法 |
|---|---|
| 剪贴板一列数字求和 | `text.clipboard(read)` → `text.regex(group: 1)` → `data.list(sum)` → `text.clipboard(write)`；`sum` 的 `text` 输出就是格式化好的数字 |
| 求平均 | 同上换 `avg`；空列表是 0，要不要算失败按 `count` 判 |
| 网页正文 | `web.request`（结果在 `text`）→ `web.html(html: ${body}, xpath: "//p")` → `ui.toast` |
| 接口 JSON 取字段 | `web.request` 的 `json` 输出 → `${data.user.name}`（已是对象，不用再 `data.json`） |
| 值 → JSON 文本 | `data.jsonEncode(value)`，结果在 `text`；`indented: true` 给人看 |
| 目录里的文件逐个处理 | `file.list(path)`（`list` 是完整路径）→ `flow.forEach` → `file.read` / `path.parts` |
| 选中的文件 | `file.selection` → `first` 取第一个；没选中只是 `found = false`，不报错 |
| 等窗口 / 等文字 | `window.wait(title)` / `screen.findText(untilFound: true)`；`window.wait` 看 `done`（`found` 是当前有没有窗口），找字看 `found`；要不要算失败用「如果」判 |
| 数字格式化 | `data.number(operation: "round" / "thousands" / "percent", digits)` |
| 列表去重 / 排序 / 聚合 | `data.list(operation: "unique" / "sort" / "sum" / "avg")`；聚合结果在 `number`，格式化文本在 `text` |
| 两支同时跑 | `flow.parallel(wait: all / any, timeoutMs)`，每支一个 `branches[]`；`state=timeout` 不算失败 |
| 后台跑另一个动作 | `run.start(action)` → `run.wait(run, waitMs)` → 读 `outputs`；入参按目标动作的 input 变量名 |
| 记速记 / 发共享 | `ltools.noteWrite` → `ltools.shareSendText`（先 `ltools.shareStatus` / `shareToggle`） |
| 图片流水线 | `screen.capture` / `image.qrcodeGen` → `image.crop` / `image.transform` → `clipboard.image` 或 `image.print` |

## 7. 探索 → 动作（写步骤前先拿真实参数）

| 要确认的事 | 先跑只读工具 | 再写单元 |
|---|---|---|
| 窗口标题 / 进程 / 类名 | `ltools_windows_list` | `window.find` / `window.operate` / `ui.uia` |
| 控件 name / automationId / 矩形 | `ltools_uia_tree`（`exe` 或 `handle`） | `ui.uia`（name / automationId）或 `input.mouse`（bounds 中心） |
| 屏幕上的字 / 图 / 像素 | `ltools_screenshot` + `ltools_probe`（`screen.ocr` / `findText` / `findImage` / `pixel`） | `input.clickText` / `input.clickImage` / `screen.findText` |
| 文件内容 / JSON / 正则 / 时间格式 | `ltools_probe`（`file.read` / `data.json` / `text.regex` / `data.time`） | 对应单元 |
| 接口登录态 / 请求头 / 响应形状 | `ltools_http` | `web.request` / `web.download` |
| 网页结构 / 定位器 | `ltools_browser_open` + `ltools_browser_inspect` | `browser.*` |

## 8. 两支并行，最长等 5 秒

```json
{
  "name": "两支并行，最长等 5 秒",
  "variables": [
    { "key": "parallelState", "type": "text", "default": "" },
    { "key": "activeTitle", "type": "text", "default": "" }
  ],
  "steps": [
    { "unit": "flow.parallel",
      "in": { "wait": "all", "timeoutMs": 5000 },
      "out": { "state": "parallelState" },
      "branches": [
        { "name": "短任务", "steps": [
          { "unit": "flow.delay", "in": { "ms": 300 } },
          { "unit": "ui.toast", "in": { "text": "分支一完成" } }
        ] },
        { "name": "取窗口", "steps": [
          { "unit": "window.foreground", "out": { "title": "activeTitle" } }
        ] }
      ] },
    { "unit": "ui.toast", "in": { "text": "并行收尾：${parallelState}；前台 ${activeTitle}" } }
  ]
}
```

分支各自是独立子运行：分支里不能 `break` / `continue` / `return` / `stop`，也不能两支写同一个父变量。
`state=timeout` 表示到点停掉了没跑完的分支，不算失败。

## 9. 后台启动另一个动作并等结果

```json
{
  "name": "后台启动另一个动作并等结果",
  "variables": [
    { "key": "actionId", "type": "text", "default": "", "direction": "input" },
    { "key": "runId", "type": "text", "default": "" },
    { "key": "done", "type": "bool", "default": false },
    { "key": "state", "type": "text", "default": "" },
    { "key": "result", "type": "object", "default": {} }
  ],
  "steps": [
    { "unit": "run.start", "in": { "action": { "var": "actionId" } }, "out": { "runId": "runId" } },
    { "unit": "run.wait", "in": { "run": { "var": "runId" }, "waitMs": 60000 },
      "out": { "done": "done", "state": "state", "outputs": "result" } },
    { "unit": "flow.if",
      "when": { "rows": [ { "left": { "var": "done" }, "op": "isTrue" } ] },
      "then": [ { "unit": "ui.toast", "in": { "text": "后台完成：${state}" } } ],
      "else": [ { "unit": "ui.toast", "in": { "text": "还没完成（${state}），稍后再 run.wait" } } ] }
  ]
}
```

`run.start` 的入参就是目标动作的 `direction: input` 变量名，写错会被忽略（不是「未知参数」）。
`run.wait` 的 `done=false` 只表示没等到；目标动作的输出在 `outputs` 对象里。

## 10. 记一条速记并通知局域网共享

```json
{
  "name": "记一条速记并通知共享",
  "variables": [
    { "key": "notePath", "type": "text", "default": "" },
    { "key": "shareRunning", "type": "bool", "default": false }
  ],
  "steps": [
    { "unit": "ltools.noteWrite",
      "in": { "body": "自动化处理完成", "mode": "create", "title": "自动化结果", "stamp": true },
      "out": { "path": "notePath" } },
    { "unit": "ltools.shareStatus", "out": { "running": "shareRunning" } },
    { "unit": "flow.if",
      "when": { "rows": [ { "left": { "var": "shareRunning" }, "op": "isTrue" } ] },
      "then": [ { "unit": "ltools.shareSendText", "in": { "text": "完成，速记：${notePath}" } } ],
      "else": [ { "unit": "ui.toast", "in": { "text": "共享没开：先 ltools.shareToggle(mode=on)" } } ] }
  ]
}
```

速记是 LTools 自带能力，不要绕成 `file.write` 自己存文件；共享发文字也先看 `shareStatus`，
没开就提示用户，而不是整步失败。

> 这些只读工具不改页面 / 文件；`ltools_probe` 只跑白名单（索引里标「可试跑」的单元）。带副作用的单元写进草稿分步真跑。
""";

    /// <summary>网页自动化（<c>browser.*</c>）的定位器、会话、白名单与真实执行纪律。</summary>
    internal const string BrowserText = """
# 网页自动化（browser.*）

> 随 LTools 分发，**每次启动按程序内置内容重写**（改规则请改源码 `Core/Ai/KnowledgePack.cs`）。
> LTools 控制的是**用户正在用的** Chrome / Edge（已登录、已装扩展、已开的标签页），不是另起一个隔离浏览器。
> 没有干跑：`ltools_staging_run` 会真的操作网页，先读第 7 节。
> **看页面 / 找定位器用 `ltools_browser_open` + `ltools_browser_inspect`，不要为了看一眼建临时动作。**

## 1. 开跑之前

1. `ltools_health` 的 `browser` 段：`enabled`（设置里有没有允许动作控制浏览器）、`defaultBrowser`、
   `inputMode`、`allowedHosts`、`defaultTimeoutMs`，以及 `sessions`（每个已连接 Host 的 `session` /
   浏览器 / Profile / Host 版本 / 扩展版本）。`sessions` 为空 = 还没连上扩展，先让用户安装并启用扩展。
2. 探索页面（**不要建临时动作**）：
   - `ltools_browser_open(url, newTab?)` 打开 / 导航目标页（**探索时用 `newTab: true`**，别把用户当前页顶掉）；`ltools_browser_tabs(action)` 列 / 切 / 关标签页。
   - `ltools_browser_inspect()` 不带定位器：页面大纲（`url` / `title` / 可交互元素 / 标题 / 地标 / 高频 class），
     每个元素带候选 `locator` 与 `matches`；`ltools_browser_inspect(locator)` 看元素详情；
     `ltools_browser_inspect(locator, fields)` 批量取文本 / 属性（`{"链接":"a@href"}`）。
   - 不点击、不滚动、不等待；写 `browser.click` / `browser.type` / `browser.getText` 前先确认定位器与匹配数。
3. 只读工具与真跑都受「允许 AI 真跑」管：关着时返回 `real_run_disabled`。

## 2. 会话与标签页

- `browser.attach` 连接一个浏览器，输出 `session`；后续 `browser.*` 步骤的 `session` 留空 = 最近一个会话
  （没有就按默认浏览器自动挑一个还活着的 Host）。多浏览器 / 多 Profile 时把 `session` 显式传下去。
- `browser.open(url, newTab)` 输出 `tab` / `url` / `title` / `session`；`tab` 留空 = 最近打开 / 切换的标签（没有才用活动标签）。
- `browser.listTabs` 列标签页，`browser.activateTab(tab)` / `browser.closeTab(tab)` 切换 / 关闭，
  `browser.newWindow(url)` 新开窗口。`browser.close` 断开会话。
- 站点白名单由扩展按当前标签 URL 执行（`health.browser.allowedHosts`，`*` = 不限制）。
  `page.navigate` / 新标签页先查目标地址，加载后再查最终地址；白名单外按 `precondition` 失败。
  它只拦 LTools 发起的命令，不阻止页面自己跳转。

## 3. 定位器

```text
css=.order-row
xpath=//button[text()="保存"]
text=登录          # 精确匹配可见文字
text~=登录         # 包含
role=button[name="保存"]
testid=submit      # data-testid / data-test / data-qa
css=.row >> nth=2  # 第 2 个，从 1 开始
```

- 无前缀 = `css=`。步骤参数 `index` 覆盖定位器末尾的 `>> nth`（`0` = 不覆盖）。
- 每步重新定位，不跨步骤缓存元素；页面一变就以最新 DOM 为准。
- 默认取第 1 个匹配。**只读工具的 `count > 1` 就收窄定位器**（加 class / 父级 / `nth`），别假定第一个就是目标。
- `role=` 的名称取自可见文字 / `aria-label` / `aria-labelledby` / `title` / `alt` / `value` / `placeholder`。

## 4. 常见操作

| 想做的事 | 单元 |
| --- | --- |
| 打开 / 刷新 / 后退 | `browser.open` / `browser.reload` / `browser.back` |
| 点击 / 悬停 / 按键 | `browser.click` / `browser.hover` / `browser.press`（`locator` 可空 = 当前焦点） |
| 填输入框 | `browser.type`（`clearFirst` 默认 true） |
| 下拉 / 勾选 | `browser.select` / `browser.check` |
| 读文本 / 值 / 属性 / HTML | `browser.getText` / `browser.getValue` / `browser.getAttribute` / `browser.getHtml` |
| 数元素 / 抓列表 / 批量填表 | `browser.getCount` / `browser.extractList` / `browser.fillForm` |
| 等元素 / 等地址 / 等数量 | `browser.wait`（`exists` / `visible` / `hidden` / `text` / `url` / `count`） |
| 截图 / Cookie / 下载 / 等响应 | `browser.screenshot` / `browser.cookie*` / `browser.download` / `browser.waitResponse` |
| 注入脚本 | `browser.script`（`world` = `MAIN` / `ISOLATED`） |

`browser.extractList` / `browser.fillForm` 的 `fields` 是 **JSON 文本**（字符串）；`ltools_browser_inspect` 的 `fields` 是 **JSON 对象**。别把两种形状混用。

`a@href` 原样返回页面里的属性，可能是 `/item/1` 相对链接；要绝对地址用 `browser.script` 的 `new URL(href, location.href).href`，或自己拼 origin。

列表分页 / 无限滚动：`browser.scroll(to: "bottom")` + `browser.wait` / `browser.waitResponse` 等新条目；`browser.extractList` 只取当前 DOM，翻页要循环。

写操作（click / type / press / hover / select / check / scroll / 上传）在 LTools 侧进注入闸，停止热键能打断；
页面加载等待由扩展最多等 15 秒。真实输入走调试协议（`inputMode = auto` 优先），失败时 `auto` 会退回合成事件。

## 5. 错误性质与等待

- 找不到 / 不可见 / 被禁用 = `notfound`；等待超过 `timeoutMs` = `timeout`；
  扩展没连、页面不能注入（`chrome://`、扩展页等）、白名单拦截 = `precondition`。
- `browser.wait` 超时**不报错**：只把 `done` 置 false。要按失败处理就配 `flow.if` + `flow.stop`，
  或用命中类单元（`click` / `getText`）让它超时失败。
- 需要「等页面变成某个样子」时优先 `browser.wait` / `getText(timeoutMs)`，**不要**用固定 `flow.delay` 猜时间。

## 6. 需要人操作的步骤

这些会停下来等用户，MCP 真跑会在开跑前用 `needs_human` 拦住（`ltools_staging_run` 不会替你等）：

- `browser.pick`（网页元素拾取器，用户点选）、`file.select`、`ui.input`、`ui.confirm`、`ui.select`、
  `screen.pickPoint`；
- `ui.textWindow` 的 `read` 方式、以及 `show` 方式勾了 `wait`；
- `ui.xaml` 的 `wait` 方式、`screen.capture` 的 `interactive` 方式。

拾取器本身有三个入口（编辑器取值器 / 扩展面板 / 浏览器右键），都返回同一个定位器；
agent 自己不要去调 `browser.pick`，用 `ltools_browser_inspect` 探，或让用户拾取后把定位器给你。

## 7. 真实执行纪律

- **没有干跑**：`ltools_staging_run` 直接作用在用户的真实浏览器与真实页面上。
- **探索不建临时动作**：看页面 / 找定位器 / 批量取字段用 `ltools_browser_open` + `ltools_browser_inspect`
  （必要时 `ltools_browser_tabs`）；草稿只放最终动作，别拿 `staging_run` 当浏览器控制台。
- 开跑前先备份要改的目标（文件先备份 / 只对副本操作）；浏览器动作边操作边制作，每一步都让真实页面验证过。
- 分步真跑：`startPath` 从某一步开始，`stopBeforePath` 跑到不可逆步骤（提交 / 删除 / 发送 / 付款）之前停下，
  用 `ltools_run_output` 看轨迹确认前半段，再去掉 / 修正不可逆步骤、整份跑。
- 已有自动化在跑时返回 `busy`，不排队；先 `ltools_run_stop` 或等它结束。
- 需要用户确认的步骤留给用户，不要写进 MCP 真跑的范围里硬等。

## 8. 两个例子

> 探索示例：`ltools_browser_open` 打开页面 → `ltools_browser_inspect()` 看 `classes` 与元素 →
> 找到候选定位器后 `ltools_browser_inspect(locator, fields)` 批量取链接 / 文本 → 再把验证过的步骤写进草稿。

登录并读提示（先 `browser_inspect` 确认 `#user` / `#pass` / 按钮 / `.message`）：

```json
{
  "name": "登录示例站并读结果",
  "steps": [
    { "unit": "browser.open", "in": { "url": "https://example.com/login", "newTab": true },
      "out": { "session": "session" } },
    { "unit": "browser.type", "in": { "session": { "var": "session" }, "locator": "css=#user", "text": "demo" } },
    { "unit": "browser.type", "in": { "session": { "var": "session" }, "locator": "css=#pass", "text": "secret" } },
    { "unit": "browser.click", "in": { "session": { "var": "session" }, "locator": "role=button[name=\"登录\"]" } },
    { "unit": "browser.getText", "in": { "session": { "var": "session" }, "locator": "css=.message", "timeoutMs": 10000 },
      "out": { "text": "message" } },
    { "unit": "ui.toast", "in": { "title": "登录结果", "text": "${message}" } }
  ]
}
```

抓列表前 5 条（字段映射是 JSON 文本；`a@href` = 子元素 `a` 的 `href` 属性）：

```json
{
  "name": "抓取列表前 5 条",
  "variables": [
    { "key": "rows", "type": "list", "default": [] },
    { "key": "rowCount", "type": "number", "default": 0 }
  ],
  "steps": [
    { "unit": "browser.open", "in": { "url": "https://example.com/list", "newTab": true } },
    { "unit": "browser.wait", "in": { "condition": "visible", "locator": "css=table tbody tr", "timeoutMs": 10000 } },
    { "unit": "browser.extractList",
      "in": { "itemLocator": "css=table tbody tr",
              "fields": "{\"标题\":\".title\",\"链接\":\"a@href\"}", "limit": 5 },
      "out": { "items": "rows", "count": "rowCount" } },
    { "unit": "ui.textWindow", "in": { "mode": "show", "title": "抓取结果", "text": { "var": "rows" },
                                       "monospace": true } }
  ]
}
```
""";

    /// <summary>用户界面（<c>ui.xaml</c>）的写法、事件 DSL 与组件目录。</summary>
    internal const string UiText = """
# 用户界面（ui.xaml）

> 由 LTools 随程序分发。界面在普通权限宿主（`UiHost.exe`）里渲染，事件逻辑回到执行器执行。

## 1. 什么时候用

需要卡片、图片列表、预览、工具栏、拖拽排序这类「像应用一样」的窗口时，用 `ui.xaml`。
它不是网页，也不是 C# 窗体：写一段 WPF XAML，根必须是 `<Window>`，逻辑放进**动作内子动作**。

## 2. 最小例子

```json
{
  "unit": "ui.xaml",
  "in": {
    "xaml": "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:lt=\"clr-namespace:LTools.Features.UserUi;assembly=LTools\" Title=\"示例\" Width=\"420\" Height=\"260\"><StackPanel Margin=\"16\"><TextBlock Text=\"{Binding 标题}\"/><Button Content=\"打印\" lt:Att.Action=\"sub:print\"/></StackPanel></Window>",
    "data": { "标题": "title" },
    "mode": "wait"
  },
  "out": { "result": "uiResult", "closed": "closed" }
}
```

- `data`：窗口键 → 动作变量名。不写 = 动作里的变量按同名全部带进窗口。
- `mode`：`wait`（等关窗，默认）/ `show`（显示后继续）/ `close`（关掉同键窗口）。
- `key`：同一键只留一扇；默认动作 Id。
- 输出：`result` 是关窗时的整份窗口状态（对象），`closed` 是布尔。

## 3. 状态与绑定

窗口的 `DataContext` 是一个按键取值的对象，直接写 `{Binding 名字}`：

- 文本 / 数字 / 布尔 / 列表 / 对象都能绑；列表元素也是按键取值。
- 输入框建议 `Text="{Binding 标题, UpdateSourceTrigger=PropertyChanged}"`。
- 点击 / 选择前会把控件里的值写回状态；事件带着整份状态过来，所以子动作拿到的是屏幕上的最新值。
- 子动作输出新键会自动写回窗口（`ui.window.patch`）。

## 4. 事件

```xml
<Button Content="打印" lt:Att.Action="sub:print"/>
<Button Content="取消" lt:Att.Action="close"/>
<Button Content="关闭预览" lt:Att.Action="close:preview"/>
<Button Content="清空" lt:Att.Action="set:标题="/>
<ListBox ItemsSource="{Binding 图片}" DisplayMemberPath="name"
         lt:Att.Action="sub:pick"/>
```

- 默认事件按控件推断：按钮 = 点击、列表 = 选择变化、输入框 = 文本变化、滑块 = 值变化。
- 要别的写 `lt:Att.Event`：`doubleclick` / `selectionchanged` / `textchanged` / `checked` /
  `unchecked` / `valuechanged` / `loaded` / `keydown` / `keyup` / `drop` / `mousewheel`。
- DSL 一条属性只做一件事：`close`、`close:键`、`sub:子动作`、`set:键=值`。
- 事件发给子动作的额外输入（子动作声明了才收得到）：`uiControl` / `uiKind` / `uiValue` /
  `uiIndex` / `uiFiles`（拖入的文件路径）/ `uiKey`（键盘事件，如 `Ctrl+V`）。子动作的 `output` 变量合并回窗口状态。
- 事件发生时宿主会把**整份窗口状态**一起带来：输入框、`CropBox` 里用户改过的值，子动作直接就能读到。
- 拖入：给接收区域写 `lt:Att.Event="drop"`，子动作声明 `uiFiles` 就能拿到路径。
- 快捷键：给窗口写 `lt:Att.Event="keydown"`，子动作用 `uiKey` 判断，比如 `equals Ctrl+V`。
- 列表的选中项请绑到变量上（`SelectedIndex="{Binding 下标}"`）：补丁原地更新列表，选中靠这个绑定维持。
- 事件子动作失败会在宿主弹错误提示（带事件名与异常），不会静默。

## 5. 组件库（xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"）

| 组件 | 用途 |
|---|---|
| `<ui:Card Header="标题">` | 带标题的卡片 |
| `<ui:Toolbar>` | 横向工具栏 |
| `<ui:Badge Tone="neutral/info/success/warning/error">` | 胶囊徽标 |
| `<ui:EmptyState Title Description Glyph>` | 空状态 |
| `<ui:Segmented ItemsSource SelectedIndex>` | 分段控件 |
| `<ui:ImageList ItemsSource>` | 图片缩略图列表（元素用 `path` / `name`） |
| `<ui:ImagePreview Source>` | 等比预览一张图 |
| `<ui:CropBox Source Crop>` | 裁剪框（`Crop` 是 0–1 的 Rect） |
| `<ui:Icon Data / Glyph>` | 几何图形或字体图标 |
| `<ui:Field Header Hint>` | 表单字段 |

- 不带 `Style` 的 `<Button>` / `<TextBox>` / `<ListBox>` 已跟随 LTools 主题，别再手写配色。
- 工具条按钮写 `Style="{StaticResource LtToolbarButton}"`（等宽、带间距）；主按钮 `BtnPrimary`、次按钮 `BtnGhost`。

主题色直接写 `{DynamicResource TextBrush}` / `{DynamicResource SurfaceBrush}` /
`{DynamicResource BorderBrush}` / `{DynamicResource PrimaryBrush}` 等；宿主已合并主题字典。

## 6. 安全限制

- 根必须是 `<Window>`；不许 `x:Class`、`x:Code`、`x:Static`，不许任意 `clr-namespace`。
- 只放行 WPF 自带类型 + `LTools.Features.UserUi` / `LTools.UiKit`。
- 窗口非模态；停止热键会关窗并中止动作。等待期间不占 30 分钟运行上限、不报慢步骤，运行指示器也收起。

## 7. 预览

写完先用 `ltools_ui_preview(xaml, data?)` 离屏渲染成 PNG 看一眼；
它不显示窗口、不执行事件。模板 / 校验 / 导入导出在动作编辑器的 XAML 参数里。
""";

    // ============ 单元卡片 / 技能 / 清单 ============

    private static readonly Lazy<IReadOnlyDictionary<string, UnitCard>> _cards =
        new(BuildCards, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>精选单元卡片（示例 / 反例 / 知识引用）；没有卡片的单元按 UnitSpec 生成摘要。</summary>
    internal static IReadOnlyDictionary<string, UnitCard> Cards => _cards.Value;

    /// <summary>
    /// 卡片覆盖**全部已注册单元**：`cards.json` 只写精选的（带示例 / 别名 / 特殊坑），
    /// 其余按 <see cref="UnitSpec"/> 现生成摘要、坑与知识引用。新单元不需要手写卡片也有摘要。
    /// </summary>
    private static Dictionary<string, UnitCard> BuildCards()
    {
        Dictionary<string, UnitCard> curated = ParseCards(LoadEmbedded("units/cards.json"));
        var result = new Dictionary<string, UnitCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in curated) result[pair.Key] = pair.Value;

        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            if (result.TryGetValue(spec.Key, out UnitCard? existing))
            {
                var refs = existing.KnowledgeRefs
                    .Concat(AutoRefs(spec))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result[spec.Key] = existing with
                {
                    Summary = string.IsNullOrWhiteSpace(existing.Summary) ? SummaryOf(spec) : existing.Summary,
                    Pitfalls = existing.Pitfalls.Count > 0 ? existing.Pitfalls : AutoPitfalls(spec),
                    KnowledgeRefs = refs,
                };
                continue;
            }

            result[spec.Key] = new UnitCard(spec.Key, SummaryOf(spec), Array.Empty<string>(),
                AutoPitfalls(spec), AutoRefs(spec), null);
        }

        return result;
    }

    private static string SummaryOf(UnitSpec spec)
    {
        string name = spec.Name.Trim();
        string description = spec.Description.Trim();
        if (description.Length == 0) return name;
        return description.StartsWith(name, StringComparison.Ordinal) ? description : $"{name}：{description}";
    }

    /// <summary>按声明自动归纳的坑：等人、超时、子步骤、条件、动态入参。</summary>
    private static IReadOnlyList<string> AutoPitfalls(UnitSpec spec)
    {
        var pitfalls = new List<string>();
        if (spec.RequiresHuman)
            pitfalls.Add("整步需要人操作，AI 真跑会被 needs_human 拦住；写完后交给用户验证。");

        InputSpec? timeout = spec.Inputs.FirstOrDefault(input =>
            input.Key.Equals("timeoutMs", StringComparison.OrdinalIgnoreCase));
        if (timeout != null)
        {
            pitfalls.Add(spec.Key is "window.wait" or "browser.wait" or "screen.waitChange" or "input.waitClipboard"
                ? "等到上限是正常返回（done / found / changed = false），不是失败；要失败就自己 flow.if + flow.stop。"
                : "超时是失败（timeout）；命中类找不到是 notFound，只有 retryOn 匹配时才会重试。");
        }

        if (spec.Body == BodyKind.body)
            pitfalls.Add("循环体放 body；每轮走执行器的等待 / 迭代检查，停止热键能打断。");
        if (spec.Conditioned)
            pitfalls.Add("条件是步骤字段 when（条件组），不是 in 里的 left / op / right。");
        if (spec.DynamicInputs)
            pitfalls.Add("参数名来自调用目标（子动作输入变量 / 动作输入），写错不会报「未知参数」而是被忽略。");
        if (spec.Inputs.Any(input => input.Editor == InputEditor.enumList))
            pitfalls.Add("枚举值写英文键，以 units_get 的选项为准；不要自造中文值。");

        if (pitfalls.Count == 0)
            pitfalls.Add("参数键与选项以 units_get 为准，不要自造键；参数写错的性质是 precondition。");

        return pitfalls;
    }

    /// <summary>卡片默认引用的知识文件：按分类挑最相关的一份（文件必须真实存在）。</summary>
    private static IReadOnlyList<string> AutoRefs(UnitSpec spec)
    {
        string reference = spec.Category switch
        {
            "流程" => spec.Key == "flow.parallel" ? "fields/conditions" : "skills/author-action",
            "文本与数据" => "skills/data-text",
            "网络" or "图片" => "skills/author-action",
            "剪贴板" => "skills/desktop-inspect",
            "文件" or "脚本" => "skills/scripts",
            "浏览器" => "skills/browser",
            "窗口与程序" or "屏幕" or "键鼠与输入" or "LTools 功能" => "skills/desktop-inspect",
            "界面" => "skills/ui-xaml",
            _ => "index",
        };

        var refs = new List<string> { reference };
        if (spec.Key.StartsWith("browser.", StringComparison.OrdinalIgnoreCase))
            refs.Add("fields/browser-locators");
        if (spec.Key.StartsWith("web.", StringComparison.OrdinalIgnoreCase))
            refs.Add("fields/http");
        if (spec.Key is "data.json" or "data.jsonEncode")
            refs.Add("fields/json-path");
        if (spec.Key.StartsWith("screen.", StringComparison.OrdinalIgnoreCase))
            refs.Add("fields/screen-region");
        if (spec.Conditioned)
            refs.Add("fields/conditions");
        if (spec.Key == "ui.xaml")
            refs.Add("fields/ui-xaml");
        if (spec.Key == "ui.form")
            refs.Add("fields/ui-form");
        if (spec.Key == "server.http")
        {
            refs.Add("fields/server-http");
            refs.Add("fields/http");
        }
        if (spec.Key == "input.macro")
            refs.Add("fields/macro-data");
        if (spec.Inputs.Any(input => input.SpecialValues is { Count: > 0 }))
            refs.Add("fields/special-values");
        if (spec.Inputs.Any(input => input.Key.Equals("timeoutMs", StringComparison.OrdinalIgnoreCase)))
            refs.Add("fields/failures");

        return refs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>一份单元卡片：别处只读这里，别再手写第二份。</summary>
    internal sealed record UnitCard(
        string Key,
        string? Summary,
        IReadOnlyList<string> Aliases,
        IReadOnlyList<string> Pitfalls,
        IReadOnlyList<string> KnowledgeRefs,
        System.Text.Json.Nodes.JsonNode? Example);

    /// <summary>知识包清单（<c>.manifest.json</c>）。</summary>
    internal sealed record KnowledgeManifest(
        string Version,
        string GeneratedAt,
        int UnitCount,
        int SkillCount,
        int CardCount,
        IReadOnlyDictionary<string, string> Files);

    private static Dictionary<string, UnitCard> ParseCards(string json)
    {
        var result = new Dictionary<string, UnitCard>(StringComparer.OrdinalIgnoreCase);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("cards", out var cards) ||
            cards.ValueKind != System.Text.Json.JsonValueKind.Object)
            return result;

        foreach (var property in cards.EnumerateObject())
        {
            var card = property.Value;
            result[property.Name] = new UnitCard(
                property.Name,
                GetString(card, "summary"),
                GetStrings(card, "aliases"),
                GetStrings(card, "pitfalls"),
                GetStrings(card, "refs"),
                card.TryGetProperty("example", out var example)
                    ? System.Text.Json.Nodes.JsonNode.Parse(example.GetRawText())
                    : null);
        }

        return result;
    }

    private static string? GetString(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;

    private static IReadOnlyList<string> GetStrings(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(item => item.GetString() ?? "")
                .Where(text => text.Length > 0)
                .ToList()
            : Array.Empty<string>();

    /// <summary>技能清单（名称 / 标题 / 何时读 / 字节数）。</summary>
    internal static IEnumerable<(string Name, string Title, string When, int Bytes)> Skills() =>
        SkillCatalog.Select(item =>
        {
            string content = LoadEmbedded($"skills/{item.Name}.md");
            return (item.Name, item.Title, item.When, Encoding.UTF8.GetByteCount(content));
        });

    /// <summary>读一份技能正文；未知技能给出可用清单。</summary>
    internal static string Skill(string name)
    {
        string key = (name ?? "").Trim().ToLowerInvariant();
        if (!SkillCatalog.Any(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(
                $"未知的技能：{name}（可用 {string.Join(" / ", SkillCatalog.Select(item => item.Name))}）");
        return LoadEmbedded($"skills/{key}.md");
    }

    /// <summary>一份知识引用是否存在（技能 / 字段 / 顶层文档）。</summary>
    internal static bool KnowledgeRefExists(string reference)
    {
        string key = (reference ?? "").Trim().ToLowerInvariant();
        if (key.StartsWith("skills/", StringComparison.Ordinal))
            return SkillCatalog.Any(item => string.Equals(item.Name, key["skills/".Length..], StringComparison.OrdinalIgnoreCase));
        if (key.StartsWith("fields/", StringComparison.Ordinal))
            return FieldCatalog.Any(item => string.Equals(item.Name, key["fields/".Length..], StringComparison.OrdinalIgnoreCase));
        if (key.StartsWith("docs/", StringComparison.Ordinal))
            return DocCatalog.Any(item => string.Equals(item.Name, key["docs/".Length..], StringComparison.OrdinalIgnoreCase));
        if (key.StartsWith("api/", StringComparison.Ordinal))
            return LTools.Features.Script.LtApiSurface.Domains
                .Contains(key["api/".Length..], StringComparer.OrdinalIgnoreCase);
        return key is "index" or "rules" or "format" or "units" or "examples" or "browser" or "ui"
            or "api" or "script" or "script-actions" or "action-units" or "units/cards";
    }

    /// <summary>卡片里给这个单元写的别名（大小写不敏感）。</summary>
    internal static IReadOnlyList<string> AliasesOf(string key) =>
        Cards.TryGetValue(key, out UnitCard? card) ? card.Aliases : Array.Empty<string>();

    /// <summary>按别名找单元（给 <c>units_list(query)</c> 与未知单元的提示用）。</summary>
    internal static string? UnitOfAlias(string alias)
    {
        string text = (alias ?? "").Trim();
        if (text.Length == 0) return null;
        foreach (var pair in Cards)
        {
            if (pair.Value.Aliases.Any(item => string.Equals(item, text, StringComparison.OrdinalIgnoreCase)))
                return pair.Key;
        }

        return null;
    }
}
