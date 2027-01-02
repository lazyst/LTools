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
///   rules.md      边界 / 问不问 / 何时停
///   skills/       12 篇任务手册
///   fields/       9 篇参数级合同
///   api.md        脚本 API 索引；api/&lt;域&gt;.md 单域成员
///   units/cards.json 手写卡（运行时与自动生成合并）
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

    /// <summary>边界 / 问不问 / 何时停。</summary>
    public static string RulesPath => Path.Combine(Dir, "rules.md");

    public static string SkillsDir => Path.Combine(Dir, "skills");

    public static string FieldsDir => Path.Combine(Dir, "fields");

    public static string UnitsCardsDir => Path.Combine(Dir, "units");

    /// <summary>每份知识文件的哈希 + 生成时间 + 适用版本（自测据此查漂移）。</summary>
    public static string ManifestPath => Path.Combine(Dir, ".manifest.json");

    private static string VersionPath => Path.Combine(Dir, ".version");

    /// <summary>技能目录（文件名 → 标题 / 何时读）。技能正文是人工维护的嵌入资源。</summary>
    internal static readonly (string Name, string Title, string When)[] SkillCatalog =
    {
        ("author", "从 0 写组合动作（步骤文本、变量、子动作）", "新建组合动作 / 组合步骤"),
        ("script", "脚本动作（整个动作是一段 C#）", "新建脚本动作 / Main 参数 / 返回 / 动作菜单"),
        ("runtimes", "运行时与文件脚本", "Python / PowerShell / AHK / dotnet / 文件脚本"),
        ("edit", "改用户已有动作", "复制正式动作 → 草稿 → 最小改动 → 回归"),
        ("browser", "网页自动化", "browser / 定位器 / 会话 / 白名单"),
        ("ui", "用户界面（ui.xaml）", "卡片 / 列表 / 预览 / 事件"),
        ("desktop", "桌面取参与操作", "窗口 / 控件 / 截图 / 取字 / 坐标"),
        ("flows", "条件、循环与并行", "when / 循环体 / 并行分支 / 跨动作"),
        ("data", "文本与数据", "正则 / JSON / 列表 / 计算 / 类型转换"),
        ("forms", "声明式表单（ui.form）", "字段 / 结果 / 分组 / 校验"),
        ("server", "本机 HTTP 服务", "server.http / 路由 / 口令 / 子动作"),
        ("config", "配置读写（自动触发 / 热键）", "改设置 / 自动触发 / 热键绑定 / 预设组 / 常驻动作 / 常驻运行"),
    };

    /// <summary>复杂字段文档（运行时文件名 → 何时读）。</summary>
    internal static readonly (string Name, string Title)[] FieldCatalog =
    {
        ("conditions", "条件组（when）"),
    ("binding", "脚本参数绑定"),
        ("browser-locators", "网页定位器"),
        ("macro-data", "键鼠录制数据"),
        ("special-values", "特殊值（0 / -1 / 留空）"),
        ("failures", "失败性质与重试"),
        ("http", "HTTP 请求与下载"),
        ("json-path", "JSON 路径（data 的 json 操作）"),
        ("screen-region", "屏幕区域（region）"),
    };

    /// <summary>Ensure / Regenerate 的进程内串行锁：knowledge 可能并发，不能同时写多份文件。</summary>
    private static readonly object Gate = new();

    /// <summary>本进程是否已经成功核对过知识包（启动一次即可；手改在下次启动 / 重新生成时恢复）。</summary>
    private static bool _ensured;

    /// <summary>确保知识包存在且与当前程序一致。可在后台线程调用。</summary>
    /// <remarks>
    /// 旧版本留下的 <c>index.md</c> / <c>format-full.md</c> / <c>docs/</c> 会让 agent 照过时规则写动作。
    /// 全部页面按内容比对，**内置版本永远赢**；已退役的页在每次生成时删除。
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

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["api.md"] = BuildApiIndex(),
        };

        foreach (string domain in LTools.Features.Script.LtApiSurface.Domains)
            files["api/" + domain.ToLowerInvariant() + ".md"] = BuildApiDomain(domain);

        foreach (var item in KnowledgeFiles())
            files[item.Relative] = item.Content;

        // 单卡不再落盘：卡片由 units(key) 现取，单位数据源只有 units/cards.json。
        foreach (var pair in files)
        {
            string path = Path.Combine(Dir, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            if (force) AtomicFile.WriteAllText(path, pair.Value);
            else WriteIfDifferent(path, pair.Value);
        }

        RemoveStaleUnitMarkdown();
        RemoveRetiredPages();

        string version = CurrentVersion(files);
        string previous = File.Exists(VersionPath) ? File.ReadAllText(VersionPath, Encoding.UTF8).Trim() : "";
        if (force || !string.Equals(previous, version, StringComparison.Ordinal))
            AtomicFile.WriteAllText(VersionPath, version);

        WriteManifest(version, files, force);
    }

    /// <summary>人工维护的嵌入资源（相对路径 → 运行时路径 → 正文）。</summary>
    private static IEnumerable<(string Relative, string Content)> KnowledgeFiles()
    {
        yield return ("rules.md", LoadEmbedded("rules.md"));

        foreach ((string name, _, _) in SkillCatalog)
            yield return ($"skills/{name}.md", LoadEmbedded($"skills/{name}.md"));

        foreach ((string name, _) in FieldCatalog)
            yield return ($"fields/{name}.md", LoadEmbedded($"fields/{name}.md"));

        yield return ("units/cards.json", LoadEmbedded("units/cards.json"));
    }

    /// <summary>已退役的页：旧版本生成过，这一版不再生成；留在磁盘上会被 agent 当成现行规则。</summary>
    private static readonly string[] RetiredPages =
    {
        "index.md", "format.md", "format-full.md", "examples.md", "capabilities.md", "units.md", "skills.md",
        "browser.md", "ui.md", "tools.md",
        "docs/script.md", "docs/script-actions.md", "docs/action-units.md",
        "skills/author-action.md", "skills/edit-action.md", "skills/ui-xaml.md", "skills/scripts.md",
        "skills/script-action.md", "skills/desktop-inspect.md", "skills/data-text.md",
        "fields/ui-xaml.md", "fields/ui-form.md", "fields/server-http.md", "fields/script-api.md",
    };

    /// <summary>删掉退役页与空目录；删不掉就下次再清。</summary>
    private static void RemoveRetiredPages()
    {
        foreach (string relative in RetiredPages)
        {
            string path = Path.Combine(Dir, relative.Replace('/', Path.DirectorySeparatorChar));
            try { if (File.Exists(path)) File.Delete(path); } catch { /* 被占用就下次再清 */ }
        }

        string docs = Path.Combine(Dir, "docs");
        try { if (Directory.Exists(docs) && !Directory.EnumerateFileSystemEntries(docs).Any()) Directory.Delete(docs); }
        catch { /* 留给系统 */ }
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

    /// <summary>清掉旧版本生成、这一版已不存在的单元小卡（单卡已并入 <c>units</c> 工具，units/ 只留 cards.json）。</summary>
    private static void RemoveStaleUnitMarkdown()
    {
        if (!Directory.Exists(UnitsCardsDir)) return;
        foreach (string file in Directory.EnumerateFiles(UnitsCardsDir, "*.md", SearchOption.AllDirectories))
        {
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
    /// 按 <c>## </c> 切小节。锚点默认 = 标题去掉编号，转小写，空白换 <c>-</c>，只留字母 / 数字 / 汉字 / <c>-</c> / <c>_</c>。
    /// 标题末尾写 <c>{#id}</c> 时用它当锚点（<c>## 边界（不可越） {#boundary}</c> → <c>boundary</c>），
    /// 标记不进标题与正文。重名时依次加 <c>-2</c> / <c>-3</c>。只认二级标题；<c>###</c> 属于上一节正文。
    /// </summary>
    internal static IReadOnlyList<KnowledgeSection> SectionsOf(string content)
    {
        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        var heads = new List<(int Line, string Title, string? Id)>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal)) continue;
            string title = lines[i][3..].Trim();
            string? explicitId = null;
            Match marker = Regex.Match(title, @"\s*\{#([A-Za-z0-9_-]+)\}\s*$", RegexOptions.CultureInvariant);
            if (marker.Success)
            {
                explicitId = marker.Groups[1].Value;
                title = title[..marker.Index].TrimEnd();
            }
            heads.Add((i, title, explicitId));
        }

        var result = new List<KnowledgeSection>(heads.Count);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < heads.Count; i++)
        {
            int start = heads[i].Line;
            int end = i + 1 < heads.Count ? heads[i + 1].Line : lines.Length;
            string body = string.Join("\n", lines.Skip(start).Take(end - start)).TrimEnd('\n');
            // 标题行按去掉锚点标记后的写法重建，正文里不出现 {#id}。
            int newline = body.IndexOf('\n');
            body = "## " + heads[i].Title + (newline < 0 ? "" : body[newline..]);
            string id = heads[i].Id ?? AnchorOf(heads[i].Title);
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

    /// <summary>读一个知识文件（<c>rules</c> / <c>api</c> / <c>api/域</c> / <c>skills/名</c> / <c>fields/名</c>），不存在时先补齐。</summary>
    public static string Read(string name)
    {
        string key = (name ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0) key = "rules";

        string path;
        if (key.StartsWith("skills/", StringComparison.Ordinal))
        {
            string skill = key["skills/".Length..];
            if (!SkillCatalog.Any(item => string.Equals(item.Name, skill, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"未知的技能：{skill}。最近：{Nearest(skill, SkillCatalog.Select(item => "skills/" + item.Name))}。路线用 guide。");
            path = Path.Combine(SkillsDir, skill + ".md");
        }
        else if (key.StartsWith("fields/", StringComparison.Ordinal))
        {
            string field = key["fields/".Length..];
            if (!FieldCatalog.Any(item => string.Equals(item.Name, field, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"未知的字段文档：{field}。最近：{Nearest(field, FieldCatalog.Select(item => "fields/" + item.Name))}。路线用 guide。");
            path = Path.Combine(FieldsDir, field + ".md");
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
                    $"未知的 lt 域：{domain}。最近：{Nearest(domain, LTools.Features.Script.LtApiSurface.Domains.Select(item => "api/" + item))}。路线用 guide。");
            path = Path.Combine(Dir, "api", domain.ToLowerInvariant() + ".md");
        }
        else if (key.StartsWith("units/", StringComparison.Ordinal))
        {
            throw new ArgumentException($"单元规格用 ltools_units(key=\"...\") 取；知识文件没有 {name}。");
        }
        else
        {
            path = key switch
            {
                "rules" => RulesPath,
                _ => throw new ArgumentException(
                    $"未知的知识文件：{name}。最近：{Nearest(key, TopLevelNames)}。路线用 guide。"),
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

    // ============ 版本与哈希 ============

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
        md.AppendLine("找法：本页找域与成员 → `knowledge(name=\"api/<域>\")` 看小节清单 → " +
                      "`knowledge(name=\"api/<域>\", section=\"<成员>\")` 读参数、返回与示例。");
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
        md.AppendLine($"读单成员：`knowledge(name=\"api/{domain.ToLowerInvariant()}\", section=\"<成员>\")`。");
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

    /// <summary>驱动键 = 声明了 <see cref="InputSpec.OptionParams"/> 的那个枚举参数（每个动作单元最多一个）。</summary>
    internal static InputSpec? OptionDriver(UnitSpec spec) =>
        spec.Inputs.FirstOrDefault(input => input.OptionParams is { Count: > 0 });

    /// <summary>
    /// 这个参数由驱动键的哪些选项值启用（空 = 不受选项参数管，任何选项下都可见）。
    /// <c>ltools_units</c> 的规格卡与校验器消息共用这一条，别再各算一遍。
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

    // ============ 单元规格卡 ============

    /// <summary>
    /// 单元规格卡：<c>ltools_units(key / keys)</c> 与 <c>check.usedSpecs</c> 共用这一份。
    /// 只给「写这一步」要用的字段：参数 / 输出 / 坑 / 示例；超长示例或坑按预算裁掉，保证单卡 ≤1,300 字符。
    /// </summary>
    /// <param name="onlyInputs">只保留这些输入键；<c>null</c> = 全部。必填项总会保留。</param>
    internal static Dictionary<string, object?> CompactCard(UnitSpec spec, IReadOnlyCollection<string>? onlyInputs = null)
    {
        bool Keep(InputSpec input) =>
            onlyInputs == null || input.Required ||
            onlyInputs.Contains(input.Key, StringComparer.OrdinalIgnoreCase);

        // 参数特别多的模块（如 window）不重复给中文 label；紧凑卡先保证 ≤1,300 字符。
        bool labelled = spec.Inputs.Count <= 6;
        var inputs = spec.Inputs.Where(Keep).Select(input => CompactInput(input, labelled)).ToList();

        Cards.TryGetValue(spec.Key, out UnitCard? known);
        var payload = new Dictionary<string, object?>
        {
            ["key"] = spec.Key,
            ["name"] = spec.Name,
            ["summary"] = Clip(known?.Summary ?? spec.Description, 120),
            ["inputs"] = inputs,
            ["outputs"] = spec.Outputs.Select(output => CompactOutput(output)).ToList(),
        };
        if (spec.DeclaresOperations)
        {
            payload["defaultOperation"] = spec.DefaultOperation;
            payload["operations"] = spec.Operations.Select(operation => OperationSummaryRow(spec, operation)).ToList();
        }
        if (AiProbe.IsProbeable(spec.Key)) payload["probeable"] = true;
        if (spec.AnyRequiresHuman) payload["requiresHuman"] = true;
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

        if (known is { KnowledgeRefs.Count: > 0 })
            payload["refs"] = known.KnowledgeRefs.Take(2).ToList();
        if (known is { Pitfalls.Count: > 0 })
            payload["pitfalls"] = known.Pitfalls.Take(3).Select(pitfall => Clip(pitfall, 120)).ToList();

        // 模块单元概览卡放得下就保留示例：先占位，让 TrimModuleDetails 按剩余预算裁参数 / 输出。
        if (known?.Example is not null)
        {
            payload["example"] = known.Example;
            if (!spec.DeclaresOperations && CardChars(payload) > CardBudget) payload.Remove("example");
        }

        while (CardChars(payload) > CardBudget && payload.TryGetValue("pitfalls", out object? pitfalls) &&
               pitfalls is List<string> { Count: > 1 } list)
            list.RemoveAt(list.Count - 1);

        // 模块单元概览卡优先保住模块摘要 / 操作列表 / 示例 / 坑 / operation 驱动；参数与输出细节交给操作卡。
        TrimModuleDetails(payload, spec, keepRequired: onlyInputs != null);
        return payload;
    }

    private static void TrimModuleDetails(Dictionary<string, object?> payload, UnitSpec spec, bool keepRequired)
    {
        if (!spec.DeclaresOperations || CardChars(payload) <= CardBudget) return;

        if (payload.TryGetValue("inputs", out object? rawInputs) &&
            rawInputs is List<Dictionary<string, object?>> inputs)
        {
            for (int i = inputs.Count - 1; i >= 0 && inputs.Count > 1 && CardChars(payload) > CardBudget; i--)
            {
                if (string.Equals((string?)inputs[i]["key"], "operation", StringComparison.OrdinalIgnoreCase)) continue;
                if (keepRequired && inputs[i].TryGetValue("required", out object? required) && required is true) continue;
                inputs.RemoveAt(i);
            }
        }

        if (payload.TryGetValue("outputs", out object? rawOutputs) &&
            rawOutputs is List<Dictionary<string, object?>> outputs)
        {
            while (outputs.Count > 0 && CardChars(payload) > CardBudget)
                outputs.RemoveAt(outputs.Count - 1);
        }

        TrimOperationSummaries(payload, spec);

        // 示例最后兜底：操作特别多的模块仍放不下时才丢示例。
        if (CardChars(payload) > CardBudget) payload.Remove("example");
    }

    private static Dictionary<string, object?> CompactInput(InputSpec input, bool labelled)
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
    }

    /// <summary>单元概览卡里的操作行：key + 中文名 + 与单元默认不同的标记（不带输出集合，细节去操作卡）。</summary>
    private static Dictionary<string, object?> OperationSummaryRow(UnitSpec spec, OperationSpec operation)
    {
        var row = new Dictionary<string, object?>
        {
            ["key"] = operation.Key,
            ["label"] = operation.Label,
        };
        if (operation.Kind != spec.Kind) row["kind"] = operation.Kind.ToString();
        if (operation.RequiresHuman) row["requiresHuman"] = true;
        if (operation.HumanWhen is { Count: > 0 }) row["conditionalHuman"] = true;
        if (operation.Probeable) row["probeable"] = true;
        return row;
    }

    private static void TrimOperationSummaries(Dictionary<string, object?> payload, UnitSpec spec)
    {
        if (!spec.DeclaresOperations || CardChars(payload) <= CardBudget) return;
        if (!payload.TryGetValue("operations", out object? value) ||
            value is not List<Dictionary<string, object?>> rows) return;

        // 先去掉标记，只留 key / label；再按需去掉尾部操作的 label（仍保留 key，完整标签在操作卡），
        // 最后才截掉尾部操作（完整清单在操作卡）。
        foreach (Dictionary<string, object?> row in rows)
        {
            row.Remove("kind");
            row.Remove("requiresHuman");
            row.Remove("conditionalHuman");
            row.Remove("probeable");
            if (CardChars(payload) <= CardBudget) return;
        }

        for (int i = rows.Count - 1; i >= 0 && CardChars(payload) > CardBudget; i--)
            rows[i].Remove("label");
        if (CardChars(payload) <= CardBudget) return;

        // 仍超预算：丢掉尾部操作行。
        while (rows.Count > 1 && CardChars(payload) > CardBudget)
            rows.RemoveAt(rows.Count - 1);
    }

    /// <summary>
    /// 某个模块操作的规格卡（<c>ltools_units(key, operation=...)</c>）：
    /// 只列该操作可见的参数与它声明的输出，并带 Kind / 人工 / probe / 失败性质 / 关键词。
    /// 与单元卡共用同一 1,288 字符预算（回执另加 <c>ok</c> 括号）。
    /// </summary>
    internal static Dictionary<string, object?> CompactOperationCard(UnitSpec spec, OperationSpec operation,
        IReadOnlyCollection<string>? onlyInputs = null)
    {
        // operation 已是卡片顶层字段；不再在 inputs 里重复整张操作枚举（模块操作多时会顶破预算）。
        IReadOnlyList<InputSpec> visible = spec.VisibleInputsFor(operation)
            .Where(input => !string.Equals(input.Key, "operation", StringComparison.OrdinalIgnoreCase))
            .ToList();
        bool Keep(InputSpec input) =>
            onlyInputs == null || input.Required ||
            onlyInputs.Contains(input.Key, StringComparer.OrdinalIgnoreCase);
        bool labelled = visible.Count <= 6;
        var inputs = visible.Where(Keep).Select(input => CompactInput(input, labelled)).ToList();
        var outputs = spec.Outputs
            .Where(output => operation.Outputs.Contains(output.Key, StringComparer.OrdinalIgnoreCase))
            .Select(CompactOutput).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["key"] = spec.Key,
            ["operation"] = operation.Key,
            ["name"] = $"{spec.Name} · {operation.Label}",
            ["summary"] = Clip(operation.Description, 120),
            ["kind"] = operation.Kind.ToString(),
            ["default"] = operation.Is(spec.DefaultOperation),
            ["inputs"] = inputs,
            ["outputs"] = outputs,
            ["failures"] = operation.Failures
                .Select(kind => ActionErrors.KeyOf(kind))
                .Where(key => key != null)
                .ToList(),
        };
        if (operation.RequiresHuman) payload["requiresHuman"] = true;
        if (operation.HumanWhen is { Count: > 0 }) payload["conditionalHuman"] = true;
        if (operation.Probeable) payload["probeable"] = true;
        if (operation.Keywords.Count > 0)
            payload["keywords"] = operation.Keywords.Take(6).ToList();

        KnowledgePack.Cards.TryGetValue(spec.Key, out UnitCard? unitCard);
        if (unitCard is { KnowledgeRefs.Count: > 0 })
            payload["refs"] = unitCard.KnowledgeRefs.Take(2).ToList();
        if (unitCard is { Pitfalls.Count: > 0 })
            payload["pitfalls"] = AutoPitfalls(spec, operation).Take(2).Select(p => Clip(p, 120)).ToList();

        if (!string.IsNullOrWhiteSpace(operation.Example))
        {
            try
            {
                payload["example"] = System.Text.Json.Nodes.JsonNode.Parse(operation.Example!);
                if (CardChars(payload) > CardBudget) payload.Remove("example");
            }
            catch (System.Text.Json.JsonException)
            {
                // 声明里的示例格式不对不阻塞卡片；自测会单独断言示例可解析。
            }
        }

        while (CardChars(payload) > CardBudget &&
               payload.TryGetValue("pitfalls", out object? pitfalls) &&
               pitfalls is List<string> { Count: > 1 } list)
            list.RemoveAt(list.Count - 1);
        while (CardChars(payload) > CardBudget &&
               payload.TryGetValue("keywords", out object? keywords) &&
               keywords is List<string> { Count: > 1 } words)
            words.RemoveAt(words.Count - 1);

        // 仍超预算：先去掉知识页引用，再去掉剩下的关键词；参数 / 输出是操作卡的主体，不裁。
        if (CardChars(payload) > CardBudget) payload.Remove("refs");
        while (CardChars(payload) > CardBudget &&
               payload.TryGetValue("keywords", out object? keywords) &&
               keywords is List<string> { Count: > 0 } words)
            words.RemoveAt(words.Count - 1);

        return payload;
    }

    private static IEnumerable<string> AutoPitfalls(UnitSpec spec, OperationSpec operation)
    {
        if (operation.RequiresHuman)
            yield return "该操作整步需要人操作，AI 真跑会被 needs_human 拦住；写完后交给用户验证。";
        if (operation.HumanWhen is { Count: > 0 })
            yield return "条件型人工操作：参数命中指定值时等待用户；变量值判不了按会等处理。";
        if (operation.Kind == UnitKind.pure)
            yield return "该操作是 pure：可在参数 / 条件里内联取值。";
        yield return $"{spec.Key} 的「{operation.Label}」：只接受该操作列出的参数与输出，写错是 precondition。";
    }

    /// <summary>
    /// 单张卡片的字符预算：工具回执还会加 <c>ok</c> 等包装（实测 +16 字符），
    /// 因此内部收到 1272 以内，保证 <c>ltools_units</c> 实际回执 ≤1,288（页预算 1,300）。
    /// </summary>
    private const int CardBudget = 1272;

    private static int CardChars(Dictionary<string, object?> card) =>
        AiToolHandlers.RenderReceipt(card).Length;

    /// <summary>0 / false / 空文本是参数的天然默认，规格卡不重复写。</summary>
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

    private static string Clip(string? text, int max)
    {
        string value = (text ?? "").Trim().Replace('\n', ' ');
        return value.Length <= max ? value : value[..max] + "…";
    }

    // ============ 单元卡片 / 技能 / 清单 ============

    private static readonly Lazy<IReadOnlyDictionary<string, UnitCard>> _cards =
        new(BuildCards, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>精选单元卡片（示例 / 反例 / 知识引用）；没有卡片的单元按 UnitSpec 生成摘要。</summary>
    internal static IReadOnlyDictionary<string, UnitCard> Cards => _cards.Value;

    private static readonly Lazy<IReadOnlyDictionary<string, UnitCard>> _operationCards =
        new(BuildOperationCards, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>模块操作卡片，键 = <c>单元键#操作键</c>；旧式单元没有操作卡。</summary>
    internal static IReadOnlyDictionary<string, UnitCard> OperationCards => _operationCards.Value;

    /// <summary>操作卡片的复合键（<c>unit#operation</c>）。</summary>
    internal static string OperationCardKey(string unitKey, string operationKey) =>
        $"{unitKey.Trim()}#{operationKey.Trim()}";

    /// <summary>
    /// 卡片覆盖**全部已注册单元**：`cards.json` 只写精选的（带示例 / 别名 / 特殊坑），
    /// 其余按 <see cref="UnitSpec"/> 现生成摘要、坑与知识引用。新单元不需要手写卡片也有摘要。
    /// </summary>
    private static Dictionary<string, UnitCard> BuildCards()
    {
        Dictionary<string, UnitCard> curated = ParseCards(LoadEmbedded("units/cards.json"));
        var result = new Dictionary<string, UnitCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in curated)
            if (StepRegistry.Default.TryGet(pair.Key, out _))
                result[pair.Key] = pair.Value;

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

    /// <summary>
    /// 操作卡片覆盖全部已声明的 <see cref="OperationSpec"/>：摘要 / 坑 / 知识引用 / 示例由
    /// Operations 声明与单元卡派生；cards.json 里若已有 <c>unit#operation</c> 手写条目则覆盖摘要与坑。
    /// 旧式单元的卡片仍在 <see cref="Cards"/>，这里不重复。
    /// </summary>
    private static Dictionary<string, UnitCard> BuildOperationCards()
    {
        Dictionary<string, UnitCard> curated = ParseCards(LoadEmbedded("units/cards.json"));
        var result = new Dictionary<string, UnitCard>(StringComparer.OrdinalIgnoreCase);
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            if (!spec.DeclaresOperations) continue;
            Cards.TryGetValue(spec.Key, out UnitCard? unitCard);
            foreach (OperationSpec operation in spec.Operations)
            {
                string key = OperationCardKey(spec.Key, operation.Key);
                curated.TryGetValue(key, out UnitCard? own);
                var refs = (own?.KnowledgeRefs ?? Array.Empty<string>())
                    .Concat(unitCard?.KnowledgeRefs ?? Array.Empty<string>())
                    .Concat(AutoRefs(spec))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var pitfalls = own is { Pitfalls.Count: > 0 }
                    ? own.Pitfalls
                    : AutoPitfalls(spec, operation).ToList();
                var example = own?.Example;
                if (example == null && !string.IsNullOrWhiteSpace(operation.Example))
                {
                    try { example = System.Text.Json.Nodes.JsonNode.Parse(operation.Example!); }
                    catch (System.Text.Json.JsonException) { /* 示例坏格式由自测单独报 */ }
                }

                result[key] = new UnitCard(
                    key,
                    string.IsNullOrWhiteSpace(own?.Summary) ? operation.Description : own!.Summary,
                    own?.Aliases ?? Array.Empty<string>(),
                    pitfalls,
                    refs,
                    example);
            }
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
            pitfalls.Add(spec.Key switch
            {
                "window" =>
                    "等待窗口（wait）等到上限是正常返回（done = false），不是失败；发消息超时（messageSend）与控件找不到（uia）仍是 timeout / notFound。",
                "screen" or "clipboard" =>
                    "等到上限是正常返回（done / found / changed = false），不是失败；要失败就自己 flow.if + flow.stop。",
                "browser" =>
                    "等待类操作（wait）等到上限是正常返回（done = false），其余操作超时多为 timeout；要失败就自己 flow.if + flow.stop。",
                "keyboard" =>
                    "等待按键（waitKey）等到上限是正常返回（found = false），不是失败；tap / keyDown / keyUp 是注入类 action。",
                "input.readSelection" =>
                    "读取选中文本用 timeoutMs 作整段预算；没选中 / 超时返回 found = false，不是失败；会模拟 Ctrl+C 并还原剪贴板，不能只读 probe。",
                "input.clickImage" or "input.clickText" =>
                    "命中类：找不到是 notFound，超时是 timeout；会点击注入，不能只读 probe。",
                _ => "超时是失败（timeout）；命中类找不到是 notFound，只有 retryOn 匹配时才会重试。",
            });
        }

        if (spec.Body == BodyKind.body)
            pitfalls.Add("循环体放 body；每轮走执行器的等待 / 迭代检查，停止热键能打断。");
        if (spec.Body == BodyKind.group)
        {
            pitfalls.Add("步骤组默认是纯可读分组：子步骤放 body，按顺序原样执行；不是循环、不用等迭代，不分作用域也不改变控制流。");
            pitfalls.Add("开启 async 后组体在子运行里后台执行：本步立即继续、动作收尾等待汇合；变量拿快照不回写；组内不能用 break/continue/return/stop；试运行和非并发档拒绝。");
        }
        if (spec.Body == BodyKind.branches)
            pitfalls.Add("分支 out 写成父变量 = 分支变量（DSL out.父变量=分支变量）；同一父变量只能被一支写。");
        if (spec.Conditioned)
            pitfalls.Add("条件是步骤字段 when（条件组），不是 in 里的 left / op / right。");
        if (spec.DynamicInputs)
            pitfalls.Add("参数名来自调用目标（子动作输入变量 / 动作输入），写错不会报「未知参数」而是被忽略。");
        if (spec.Inputs.Any(input => input.Editor == InputEditor.enumList))
            pitfalls.Add("枚举值写英文键，以 units(key) 的 options 为准；不要自造中文值。");

        if (pitfalls.Count == 0)
            pitfalls.Add("参数键与选项以 units(key) 为准，不要自造键；参数写错的性质是 precondition。");

        return pitfalls;
    }

    /// <summary>卡片默认引用的知识文件：按单元前缀挑唯一一份任务手册（文件必须真实存在）。</summary>
    private static IReadOnlyList<string> AutoRefs(UnitSpec spec)
    {
        string reference =
            spec.Key == "browser" ? "skills/browser" :
            spec.Key.StartsWith("ui.", StringComparison.OrdinalIgnoreCase)
                ? (spec.Key == "ui.form" ? "skills/forms" : "skills/ui") :
            spec.Key is "window" or "app" or "system" or "screen" or "keyboard" or "mouse" ||
            spec.Key.StartsWith("input.", StringComparison.OrdinalIgnoreCase) ? "skills/desktop" :
            spec.Key.StartsWith("file.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("path.", StringComparison.OrdinalIgnoreCase) ? "skills/runtimes" :
            spec.Key.StartsWith("script.", StringComparison.OrdinalIgnoreCase)
                ? (spec.Key is "script.python" or "script.powershell" or "script.ahk" or "script.dotnet"
                    or "script.assembly" ? "skills/runtimes" : "skills/script") :
            spec.Key is "text" or "data" or "state" or "crypto" or "web" or "clipboard" ||
            spec.Key.StartsWith("text.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("data.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("web.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("crypto.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("clipboard.", StringComparison.OrdinalIgnoreCase) ? "skills/data" :
            spec.Key.StartsWith("flow.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key.StartsWith("run.", StringComparison.OrdinalIgnoreCase) ? "skills/flows" :
            spec.Key.StartsWith("server.", StringComparison.OrdinalIgnoreCase) ? "skills/server" :
            "skills/author";

        var refs = new List<string> { reference };
        if (spec.Key == "browser")
            refs.Add("fields/browser-locators");
        if (spec.Key == "web" || spec.Key.StartsWith("web.", StringComparison.OrdinalIgnoreCase) ||
            spec.Key == "server.http")
            refs.Add("fields/http");
        if (spec.Key == "data")
            refs.Add("fields/json-path");
        if (spec.Key.StartsWith("state", StringComparison.OrdinalIgnoreCase))
            refs.Add("skills/author");
        if (spec.Key == "screen")
            refs.Add("fields/screen-region");
        if (spec.Conditioned)
            refs.Add("fields/conditions");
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

    /// <summary>知识包顶层页名（不含 skills/ 与 fields/ 前缀的页）。</summary>
    private static readonly string[] TopLevelNames = { "rules", "api" };

    /// <summary>按编辑距离取最近的三个名字（未知页回执用；不设别名）。</summary>
    private static string Nearest(string key, IEnumerable<string> names) =>
        string.Join(" / ", names
            .Select(name => (Name: name, Distance: Distance(key, name)))
            .OrderBy(item => item.Distance)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .Take(3)
            .Select(item => item.Name));

    /// <summary>两个名字的编辑距离（Levenshtein，大小写不敏感）。</summary>
    private static int Distance(string left, string right)
    {
        left = (left ?? "").ToLowerInvariant();
        right = (right ?? "").ToLowerInvariant();
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;

        int[] previous = new int[right.Length + 1];
        int[] current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;

        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    /// <summary>一份知识引用是否存在（技能 / 字段 / api / 顶层页）。</summary>
    internal static bool KnowledgeRefExists(string reference)
    {
        string key = (reference ?? "").Trim().ToLowerInvariant();
        if (key.StartsWith("skills/", StringComparison.Ordinal))
            return SkillCatalog.Any(item => string.Equals(item.Name, key["skills/".Length..], StringComparison.OrdinalIgnoreCase));
        if (key.StartsWith("fields/", StringComparison.Ordinal))
            return FieldCatalog.Any(item => string.Equals(item.Name, key["fields/".Length..], StringComparison.OrdinalIgnoreCase));
        if (key.StartsWith("api/", StringComparison.Ordinal))
            return LTools.Features.Script.LtApiSurface.Domains
                .Contains(key["api/".Length..], StringComparer.OrdinalIgnoreCase);
        return TopLevelNames.Contains(key, StringComparer.Ordinal);
    }

    /// <summary>卡片里给这个单元写的别名（大小写不敏感）。</summary>
    internal static IReadOnlyList<string> AliasesOf(string key) =>
        Cards.TryGetValue(key, out UnitCard? card) ? card.Aliases : Array.Empty<string>();

    /// <summary>按别名找单元（给 <c>units(query)</c> 与未知单元的提示用）。</summary>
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
