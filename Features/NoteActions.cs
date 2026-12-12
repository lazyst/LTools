using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features;

/// <summary>
/// 速记动作 / 取值器的薄封装：写速记（v1 的 <c>quickNote</c> 动作 / 新动作单元的 <c>ltools.noteWrite</c>）与读速记（<see cref="ProbeKind.note"/>）。
/// 数据层复用 <see cref="NoteRepository"/>，目录与 CapsLock+N 的速记窗口完全一致（<see cref="AppPaths.NotesDir"/>）。
/// </summary>
/// <remarks>
/// 速记属于用户资产：正文里不再引用的图片会在每日维护时搬进 <c>trash/</c>（保留 30 天），
/// 非图片附件与正文本身永远不会被自动清理。
/// </remarks>
internal static class NoteActions
{
    /// <summary>结果里的时间格式（与速记列表一致，便于直接显示 / 比较）。</summary>
    public const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    /// <summary>
    /// 写一条速记。标题留空时取正文第一行，分类留空 = 默认分类。
    /// <paramref name="notesRoot"/> 只为自测留的口子（默认数据根的 <c>速记/</c>）。
    /// </summary>
    public static VarValue Write(NoteWriteRequest request, string? notesRoot = null)
    {
        // 「追加」是读-改-写：并发两个运行同时追加同一条笔记会丢一次。
        // 写入口只有这一处，整段串行即可（写速记本身很短，不值得按路径再分锁）。
        lock (WriteGate) return WriteCore(request, notesRoot);
    }

    private static readonly object WriteGate = new();

    /// <summary>
    /// 附件维护（后台线程）用：拿不到写锁 = 正有写速记在进行，这一轮先跳过。
    /// 写速记是「先落正文、再复制图片、最后把链接补回正文」，中间那一刻图片看起来没人引用，
    /// 维护这时候扫过去会把刚复制的图搬走。
    /// </summary>
    internal static bool TryEnterWrite() => Monitor.TryEnter(WriteGate);

    /// <summary>与 <see cref="TryEnterWrite"/> 配对；必须在同一线程释放。</summary>
    internal static void ExitWrite() => Monitor.Exit(WriteGate);

    private static VarValue WriteCore(NoteWriteRequest request, string? notesRoot)
    {
        string body = request.Body ?? "";
        if (string.IsNullOrWhiteSpace(body))
            throw new FlowException("写速记缺少正文");

        string root = string.IsNullOrWhiteSpace(notesRoot) ? AppPaths.NotesDir : notesRoot!;
        var repo = new NoteRepository(root);

        // 追加模式先找目标（给了路径就用它，否则取同分类最近修改的一条；都没有 = 照新建处理）
        NoteEntry? target = request.Append ? ResolveAppendTarget(repo, request, root) : null;

        // 追加时标题一律沿用目标（哪怕为空）：带标题重算文件名会把「无标题的旧笔记」改名
        string title = target != null ? target.Title : (request.Title ?? "").Trim();
        if (target == null && title.Length == 0) title = FirstLine(body);
        string category = target?.Category ?? (request.Category ?? "").Trim();

        DateTime now = DateTime.Now;
        string text = target == null ? body : ComposeAppend(target.Body, body, request.Stamp, now);

        var entry = new NoteEntry
        {
            Title = title,
            Category = category,
            Body = text,
            Mtime = now,
        };

        string path;
        if (target == null)
        {
            path = repo.Save(entry, null);
        }
        else
        {
            repo.WriteExisting(target.Path, text, now);
            path = target.Path;
        }

        // 图片：复制进 <笔记名>.files/，把正文里的原路径换成相对链接（没出现的就补在末尾）
        if (request.Images is { Count: > 0 })
        {
            string[] sources = request.Images
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToArray();
            if (sources.Length > 0)
            {
                var links = repo.ImportAttachments(path, sources);
                string embedded = EmbedImages(text, sources, links);
                if (!string.Equals(embedded, text, StringComparison.Ordinal))
                {
                    entry.Body = embedded;
                    if (target == null) path = repo.Save(entry, path); // 同一条：路径不变
                    else repo.WriteExisting(path, embedded, now);
                }
            }
        }

        string actualTitle = repo.Load(path)?.Title ?? title;

        return new VarValue
        {
            Text = path,
            File = path,
            Title = actualTitle,
            Time = entry.Mtime.ToString(TimeFormat, CultureInfo.InvariantCulture),
            Flag = true,
        };
    }

    /// <summary>
    /// 读速记：按分类 + 关键字（标题或正文包含，大小写不敏感）取最近修改的一条。
    /// 没有匹配不是错误——<c>found = false</c>、<c>count = 0</c>。
    /// </summary>
    public static VarValue Read(Probe probe, RunContext ctx)
    {
        string category = Template.Render(probe.NoteCategory ?? "", ctx).Trim();
        string keyword = Template.Render(probe.Text ?? "", ctx).Trim();
        return ReadCore(category, keyword, AppPaths.NotesDir);
    }

    /// <summary>
    /// <see cref="Read"/> 的实现（模板已渲染好）；<paramref name="notesRoot"/> 只为自测留口子。
    /// 顺带带上列表里那一行摘要（<see cref="NoteRepository.Snippet"/>）——正文可能很长，
    /// 「最近记了啥」只要一行时不必让调用方自己截。
    /// </summary>
    internal static VarValue ReadCore(string category, string keyword, string notesRoot)
    {
        var repo = new NoteRepository(notesRoot);
        var matches = repo.List(category.Length == 0 ? null : category,
                                keyword.Length == 0 ? null : keyword);

        if (matches.Count == 0)
            return new VarValue { Text = "", Flag = false, Number = 0 };

        var latest = matches[0];
        string body = repo.Load(latest.Path)?.Body ?? latest.Body;

        return new VarValue
        {
            Text = body,
            File = latest.Path,
            Title = latest.Title,
            Time = latest.Mtime.ToString(TimeFormat, CultureInfo.InvariantCulture),
            Snippet = repo.Snippet(latest.Path),
            Flag = true,
            Number = matches.Count,
        };
    }

    /// <summary>追加模式的目标：<c>target</c> 指向的文件，否则同分类下最近修改的一条；没有就返回 null（新建）。</summary>
    private static NoteEntry? ResolveAppendTarget(NoteRepository repo, NoteWriteRequest request, string notesRoot)
    {
        string target = (request.Target ?? "").Trim();
        if (target.Length > 0)
        {
            // 相对路径按数据根算（与配置里其它路径一个口径）
            string dataRoot = System.IO.Path.GetDirectoryName(
                System.IO.Path.GetFullPath(notesRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar)) ?? "";
            string path = System.IO.Path.IsPathRooted(target)
                ? target
                : System.IO.Path.Combine(dataRoot, target);
            if (!File.Exists(path))
                throw ActionErrors.NotFound("追加目标不存在：" + path);
            return repo.Load(path) ?? throw ActionErrors.NotFound("读不出追加目标：" + path);
        }

        string category = (request.Category ?? "").Trim();
        var matches = repo.List(category.Length == 0 ? NoteRepository.DefaultCategory : category, null);
        return matches.Count == 0 ? null : repo.Load(matches[0].Path);
    }

    /// <summary>
    /// 把新正文接在旧正文后面：两段之间空一行；<paramref name="stamp"/> 时先写一行
    /// <c>## yyyy-MM-dd HH:mm</c>（日志式速记一眼能看出这次是什么时候追加的）。
    /// 换行跟随旧正文（旧文件是 <c>\r\n</c> 就继续用 <c>\r\n</c>），不把一份文件混成两种行尾。
    /// </summary>
    /// <remarks>
    /// 旧正文以表格收尾、新内容又从表格行开始时只换行、不空行：空行会终止 Markdown 表格，
    /// 涨出来的那一行就落到表外，下一次追加还会再补一份表头。带时间标题时这条不适用——标题行
    /// 本身就得独占一段，插进表格里同样会把表断掉。
    /// </remarks>
    internal static string ComposeAppend(string existing, string addition, bool stamp, DateTime now)
    {
        string nl = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string kept = existing.TrimEnd();
        var sb = new StringBuilder(kept);
        if (sb.Length > 0)
        {
            bool continueTable = !stamp && EndsWithTable(kept) && StartsWithTableRow(addition);
            sb.Append(nl);
            if (!continueTable) sb.Append(nl);
        }
        if (stamp)
            sb.Append("## ").Append(now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
              .Append(nl).Append(nl);
        sb.Append(addition.TrimEnd()).Append(nl);
        return sb.ToString();
    }

    /// <summary>
    /// 正文是否以一张 Markdown 表格收尾：末尾连续一段 <c>|</c> 开头的行至少两行，
    /// 且这段的第二行是分隔行（<c>| --- | :---: |</c>）。只认行结构，不认表头文案。
    /// </summary>
    private static bool EndsWithTable(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        int end = lines.Length - 1;
        while (end >= 0 && lines[end].Trim().Length == 0) end--;
        int start = end;
        while (start >= 0 && lines[start].TrimStart().StartsWith('|')) start--;
        start++;
        return end - start + 1 >= 2 && IsTableDelimiterRow(lines[start + 1]);
    }

    /// <summary>表格分隔行：以 <c>|</c> 开头结尾，只由 <c>| - :</c> 与空白组成，且至少有一个 <c>-</c>。</summary>
    private static bool IsTableDelimiterRow(string line)
    {
        line = line.Trim();
        if (line.Length < 3 || line[0] != '|' || line[^1] != '|' || line.IndexOf('-') < 0) return false;
        foreach (char c in line)
            if (c is not ('|' or '-' or ':' or ' ' or '\t')) return false;
        return true;
    }

    /// <summary>新内容的第一行有效行是不是表格行（以 <c>|</c> 开头）。</summary>
    private static bool StartsWithTableRow(string addition) => addition.TrimStart().StartsWith('|');

    /// <summary>
    /// 正文里的图片：出现了原路径就原地换成相对链接（保留用户自己写的 alt / 尖括号），
    /// 一次都没出现就补一行 <c>![名字](链接)</c>（与速记窗口粘图后插入的形状一致）。
    /// </summary>
    internal static string EmbedImages(string body, IReadOnlyList<string> sources, IReadOnlyList<string> links)
    {
        string text = body;
        var appended = new StringBuilder();

        for (int i = 0; i < sources.Count && i < links.Count; i++)
        {
            string source = sources[i];
            string link = links[i];
            bool replaced = false;

            // 用户可能写的是原路径、正斜杠版、反斜杠版；路径大小写不敏感
            foreach (string candidate in new[]
                     {
                         source,
                         source.Replace('\\', '/'),
                         source.Replace('/', '\\'),
                     }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (candidate.Length == 0) continue;
                string pattern = Regex.Escape(candidate);
                if (!Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase)) continue;
                text = Regex.Replace(text, pattern, link.Replace("$", "$$"), RegexOptions.IgnoreCase);
                replaced = true;
                break;
            }

            if (replaced) continue;
            if (appended.Length == 0) appended.Append('\n');
            appended.Append("![").Append(System.IO.Path.GetFileNameWithoutExtension(source))
                    .Append("](").Append(link).Append(")\n");
        }

        return appended.Length == 0 ? text : text.TrimEnd() + "\n" + appended;
    }

    /// <summary>正文第一行有效内容（跳过开头空行、去掉 Markdown 记号，最多 40 字）作为默认标题。</summary>
    internal static string FirstLine(string body)
    {
        string first = "";
        foreach (string line in body.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            first = StripMarkdownPrefix(line);
            break;
        }
        return first.Length <= 40 ? first : first[..40];
    }

    /// <summary>
    /// 去掉行首的 Markdown 记号（<c># 标题</c> / <c>- 项</c> / <c>1. 项</c> / <c>&gt; 引用</c> / <c>- [ ] 待办</c>），
    /// 只取第一行当标题时用。记号后面必须跟着空白才算：<c>-5 度</c>、<c>1.5 倍</c> 原样保留。
    /// 整行都被去空时退回原行（别把标题弄成空串）。
    /// </summary>
    internal static string StripMarkdownPrefix(string line)
    {
        string original = line.Trim();
        string text = original;
        while (true)
        {
            string next = text.TrimStart();
            if (next.Length == 0) break;

            // 标题：1–6 个 #，后面必须跟空白（`#标题` 不算，但也不该误伤）
            int hashes = 0;
            while (hashes < next.Length && next[hashes] == '#') hashes++;
            if (hashes is > 0 and <= 6 && hashes < next.Length && char.IsWhiteSpace(next[hashes]))
            {
                text = next[(hashes + 1)..];
                continue;
            }

            // 引用
            if (next[0] == '>')
            {
                text = next[1..];
                continue;
            }

            // 待办：[ ] / [x]
            if (next.Length >= 3 && next[0] == '[' && next[2] == ']' && (next[1] == ' ' || next[1] is 'x' or 'X'))
            {
                text = next[3..];
                continue;
            }

            // 列表：- * + 或 1. 1)，后面必须跟空白
            int marker = 0;
            if (next[0] is '-' or '*' or '+')
            {
                marker = 1;
            }
            else
            {
                int digits = 0;
                while (digits < next.Length && char.IsAsciiDigit(next[digits])) digits++;
                if (digits > 0 && digits + 1 < next.Length && next[digits] is '.' or ')') marker = digits + 1;
            }
            if (marker > 0 && marker < next.Length && char.IsWhiteSpace(next[marker]))
            {
                text = next[(marker + 1)..];
                continue;
            }

            break;
        }

        string result = text.Trim();
        return result.Length == 0 ? original : result;
    }

    // ============ 列 / 取 / 改 / 删（速记窗口之外的动作单元用） ============

    /// <summary>列表里的一行：条目 + 摘要（与速记窗口同一条摘要口径）。</summary>
    public sealed record NoteSummary(NoteEntry Entry, string Snippet);

    /// <summary>按分类 + 关键字列速记，新的在前；<paramref name="limit"/> ≤ 0 = 不限。</summary>
    public static IReadOnlyList<NoteSummary> ListNotes(string category, string keyword, int limit,
                                                       string? notesRoot = null)
    {
        var repo = new NoteRepository(ResolveRoot(notesRoot));
        var rows = new List<NoteSummary>();
        foreach (NoteEntry entry in repo.List(
                     string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
                     string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim()))
        {
            rows.Add(new NoteSummary(entry, repo.Snippet(entry.Path)));
            if (limit > 0 && rows.Count >= limit) break;
        }
        return rows;
    }

    /// <summary>
    /// 把「路径或标题」解析成一条速记：绝对路径 / 带目录分隔符 / <c>.md</c> 后缀按文件找，
    /// 其余按标题（忽略大小写）找最近修改的一条。找不到返回 <c>null</c>。
    /// </summary>
    public static NoteEntry? Resolve(string target, string category = "", string? notesRoot = null)
        => Resolve(new NoteRepository(ResolveRoot(notesRoot)), target, category, ResolveRoot(notesRoot));

    internal static NoteEntry? Resolve(NoteRepository repo, string target, string category, string root)
    {
        target = (target ?? "").Trim();
        if (target.Length == 0) return null;

        // 绝对路径，或带目录 / 扩展名：先按文件找（相对路径按数据根或速记根各试一次）。
        if (Path.IsPathRooted(target))
            return File.Exists(target) && IsContainedNote(target, root) ? repo.Load(target) : null;

        if (target.Contains('\\') || target.Contains('/') ||
            target.EndsWith(NoteRepository.Extension, StringComparison.OrdinalIgnoreCase))
        {
            string dataRoot = Path.GetDirectoryName(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)) ?? root;
            foreach (string candidate in new[] { Path.Combine(root, target), Path.Combine(dataRoot, target) })
            {
                if (File.Exists(candidate) && IsContainedNote(candidate, root)) return repo.Load(candidate);
            }
        }

        var matches = repo.List(string.IsNullOrWhiteSpace(category) ? null : category.Trim(), null)
            .Where(e => string.Equals(e.Title.Trim(), target, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0) return null;
        return repo.Load(matches[0].Path) ?? matches[0];
    }

    /// <summary>
    /// 「路径」目标必须是速记目录里的 <c>.md</c>：分类目录下一层（或根下旧速记），
    /// 不能借绝对路径删 / 改速记目录外的文件（动作单元跑在提权进程里，这一步必须守住）。
    /// </summary>
    private static bool IsContainedNote(string path, string root)
    {
        if (!string.Equals(Path.GetExtension(path), NoteRepository.Extension, StringComparison.OrdinalIgnoreCase))
            return false;

        string full = Path.GetFullPath(path);
        string notes = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? dir = Path.GetDirectoryName(full);
        if (dir == null) return false;
        if (string.Equals(dir, notes, StringComparison.OrdinalIgnoreCase)) return true;   // 旧版散在根下
        string? parent = Path.GetDirectoryName(dir);
        if (!string.Equals(parent, notes, StringComparison.OrdinalIgnoreCase)) return false;
        return !Path.GetFileName(dir).EndsWith(".files", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>改标题 / 换分类；空标题 / 空分类表示沿用原来的。附件目录与正文里的相对链接一起搬。</summary>
    public static VarValue Move(string target, string newTitle, string newCategory, string? notesRoot = null)
    {
        lock (WriteGate)
        {
            string root = ResolveRoot(notesRoot);
            var repo = new NoteRepository(root);
            NoteEntry entry = Resolve(repo, target, "", root)
                ?? throw ActionErrors.NotFound("找不到要改的速记：" + target);

            string title = string.IsNullOrWhiteSpace(newTitle) ? entry.Title : newTitle.Trim();
            string category = string.IsNullOrWhiteSpace(newCategory) ? entry.Category : newCategory.Trim();
            if (!string.IsNullOrWhiteSpace(newCategory) && !NoteRepository.IsValidCategory(newCategory))
                throw ActionErrors.Precondition("分类名无效：" + newCategory.Trim());
            DateTime now = DateTime.Now;

            var updated = new NoteEntry
            {
                Title = title,
                Category = category,
                Body = entry.Body,
                Mtime = now,
            };
            string oldPath = entry.Path;
            string path = repo.Save(updated, oldPath);

            string body;
            try
            {
                body = MoveAttachments(oldPath, path, entry.Body);
            }
            catch (Exception ex)
            {
                // 改名已经落盘：附件搬不过去就撤销改名，别留下正文指向一个不存在的附件夹。
                try { repo.Save(entry, path); }
                catch (Exception restore)
                {
                    CrashLog.Write("速记撤销改名失败: " + path, restore);
                }
                throw new ActionException("附件目录搬不过去，已撤销改名：" + ex.Message, ex);
            }

            if (!string.Equals(body, entry.Body, StringComparison.Ordinal))
                repo.WriteExisting(path, body, now);

            return new VarValue
            {
                Text = path,
                File = path,
                Title = title,
                Time = now.ToString(TimeFormat, CultureInfo.InvariantCulture),
                Flag = true,
                Number = 1,
            };
        }
    }

    /// <summary>用新正文覆盖一篇速记（不改文件名与分类）。</summary>
    public static VarValue Replace(string target, string body, string? notesRoot = null)
    {
        lock (WriteGate)
        {
            string root = ResolveRoot(notesRoot);
            var repo = new NoteRepository(root);
            NoteEntry entry = Resolve(repo, target, "", root)
                ?? throw ActionErrors.NotFound("找不到要改的速记：" + target);

            DateTime now = DateTime.Now;
            repo.WriteExisting(entry.Path, body ?? "", now);
            return new VarValue
            {
                Text = body ?? "",
                File = entry.Path,
                Title = entry.Title,
                Time = now.ToString(TimeFormat, CultureInfo.InvariantCulture),
                Flag = true,
                Number = 1,
            };
        }
    }

    /// <summary>删除一篇速记（硬删，连同附件目录；不进 trash）。</summary>
    public static VarValue Delete(string target, string? notesRoot = null)
    {
        lock (WriteGate)
        {
            string root = ResolveRoot(notesRoot);
            var repo = new NoteRepository(root);
            NoteEntry entry = Resolve(repo, target, "", root)
                ?? throw ActionErrors.NotFound("找不到要删的速记：" + target);

            repo.Delete(entry.Path);
            return new VarValue
            {
                File = entry.Path,
                Title = entry.Title,
                Flag = true,
                Number = 1,
            };
        }
    }

    private static string ResolveRoot(string? notesRoot) =>
        string.IsNullOrWhiteSpace(notesRoot) ? AppPaths.NotesDir : notesRoot!;

    /// <summary>列表里那一行摘要（与速记窗口同一条口径）。</summary>
    public static string Snippet(string path, string? notesRoot = null) =>
        new NoteRepository(ResolveRoot(notesRoot)).Snippet(path);

    /// <summary>改名 / 换分类后把附件夹搬过去，并把正文里的相对链接改成新的目录名。</summary>
    internal static string MoveAttachments(string oldPath, string newPath, string body)
    {
        string oldDir = NoteRepository.AttachmentsDirFor(oldPath);
        if (!Directory.Exists(oldDir)) return body;

        string target = NoteRepository.AttachmentsDirFor(newPath);
        if (string.Equals(oldDir, target, StringComparison.OrdinalIgnoreCase)) return body;

        target = UniqueDirectory(target);
        try { Directory.Move(oldDir, target); }
        catch (Exception ex)
        {
            CrashLog.Write("速记附件目录迁移失败: " + oldDir, ex);
            throw new IOException("附件目录迁移失败：" + oldDir, ex);
        }

        return body.Replace(Path.GetFileName(oldDir) + "/", Path.GetFileName(target) + "/",
            StringComparison.Ordinal);
    }

    private static string UniqueDirectory(string path)
    {
        if (!Directory.Exists(path)) return path;
        for (int i = 2; i < 1000; i++)
        {
            string candidate = path + " (" + i + ")";
            if (!Directory.Exists(candidate)) return candidate;
        }
        return path;
    }
}

/// <summary>
/// 「写速记」的入参。动作单元把参数求值后装成它，不再为了复用这套实现去拼一个
/// <see cref="ActionDto"/>。
/// </summary>
internal sealed record NoteWriteRequest
{
    /// <summary>正文（支持 ${变量}，由调用方先求值）。</summary>
    public string? Body { get; init; }

    /// <summary>标题（留空则取正文第一行）。</summary>
    public string? Title { get; init; }

    /// <summary>分类（留空 = 默认分类；不存在时自动创建）。</summary>
    public string? Category { get; init; }

    /// <summary>true = 追加到已有速记（见 <see cref="Target"/>），false = 新建一条。</summary>
    public bool Append { get; init; }

    /// <summary>
    /// 追加目标（文件路径；相对路径按数据根算）。留空 = 取 <see cref="Category"/> 下最近修改的一条，
    /// 该分类里一条都没有时照新建处理。
    /// </summary>
    public string? Target { get; init; }

    /// <summary>追加时先写一行 <c>## yyyy-MM-dd HH:mm</c>（日志式速记默认要）。</summary>
    public bool Stamp { get; init; } = true;

    /// <summary>
    /// 图片（文件路径）：复制进这条速记的 <c>&lt;笔记名&gt;.files/</c>，正文里的原路径换成相对链接，
    /// 正文里没出现的补在末尾。用来把「截图」这类运行期图片存成速记资产。
    /// </summary>
    public IReadOnlyList<string>? Images { get; init; }
}
