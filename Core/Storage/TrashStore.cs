using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LTools.Config;
using LTools.Core;
using LTools.Features;

namespace LTools.Core.Storage;

/// <summary>回收站里一项的种类（只影响列表怎么显示；只有动作 / 指南能恢复）。</summary>
internal enum TrashEntryKind
{
    /// <summary>被删除的动作目录（有 <c>action.json</c>）。</summary>
    Action,

    /// <summary>被删除的操作指南目录（有 <c>guide.json</c>）。</summary>
    Guide,

    /// <summary>没有 <c>action.json</c> 的动作空壳（新建后没保存 / 崩溃残留）。</summary>
    EmptyShell,

    /// <summary>动作 <c>files/</c> 里清出来的孤儿图（一个动作一组）。</summary>
    OrphanFiles,

    /// <summary>速记里没有同名笔记的附件夹。</summary>
    NoteFiles,

    /// <summary>速记正文里已经没引用的图片（一个批次合成一行）。</summary>
    NoteImages,

    /// <summary>回收站里认不出归属的其它目录 / 文件。</summary>
    Other,
}

/// <summary>从回收站恢复出来的是什么；<see cref="None"/> = 没恢复成。</summary>
internal enum TrashRestoreKind
{
    None,
    Action,
    Guide,
}

/// <summary>
/// 回收站（<c>trash/</c>）里的一项。恢复 / 删除靠 <see cref="Batch"/> + <see cref="RelativePath"/>
/// 重新定位，不把绝对路径交给链路。
/// </summary>
internal sealed class TrashEntry
{
    /// <summary>删除批次目录名（<c>yyyyMMdd-HHmmss</c>）。</summary>
    public string Batch { get; init; } = "";

    public TrashEntryKind Kind { get; init; }

    /// <summary>批次目录内的相对路径（斜杠分隔）：<c>&lt;id&gt;</c> / <c>guides/&lt;id&gt;</c> / …</summary>
    public string RelativePath { get; init; } = "";

    /// <summary>列表显示名（动作名 / 指南标题；认不出来时用目录名）。</summary>
    public string Title { get; init; } = "";

    public long SizeBytes { get; init; }

    /// <summary>这一项有几个文件（聚合行用来显示「N 张」）。</summary>
    public int FileCount { get; init; }

    /// <summary>批次目录的最后写入时间（和 <see cref="ActionStore.PruneTrash"/> 判过期用同一个口径）。</summary>
    public DateTime DeletedAt { get; init; }

    /// <summary>距离 30 天保留期还剩几天（0 = 下次启动 / 每日维护就会清掉）。</summary>
    public int RemainingDays { get; init; }

    public bool CanRestore => Kind is TrashEntryKind.Action or TrashEntryKind.Guide;
}

/// <summary>
/// 回收站的列表与文件操作：<c>trash/&lt;时间戳&gt;/…</c> 里落着删除的动作、操作指南、
/// 孤儿图、速记附件、主动删除的自定义图标与空壳（见 <c>docs/storage.md</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 这里只管文件：列表给设置页读，恢复 / 彻底删除由执行器经链路做（<c>trash.restore</c> /
/// <c>trash.delete</c> / <c>trash.empty</c>，见 <see cref="LTools.Core.Link.TrashHost"/>）——
/// 动作目录的属主是执行器，恢复后它的内存清单必须立刻跟上，否则下一次整份落盘会把恢复的目录
/// 又搬回 trash。
/// </para>
/// <para>
/// 批次目录和里面的每一段名字都按 <see cref="ActionStore.IsSafeId"/> 校验；定位时再核对是否仍在
/// <c>trash/</c> 下面，绝不接受 <c>..</c> / 绝对路径。
/// </para>
/// </remarks>
internal static class TrashStore
{
    /// <summary>回收站保留天数（<see cref="ActionStore.PruneTrash"/> 用的也是这个值）。</summary>
    public const int KeepDays = 30;

    /// <summary>数据根下的 <c>trash/</c>。</summary>
    public static string Root(string anchorPath) => ActionStore.TrashDir(anchorPath);

    /// <summary>
    /// 列出回收站里的所有项（新的批次在前）。
    /// </summary>
    /// <param name="anchorPath">配置锚点（<c>&lt;数据根&gt;/LTools.json</c>）。</param>
    /// <param name="actionName">按动作 Id 取显示名（孤儿图用；拿不到就显示 Id 前 8 位）。</param>
    /// <param name="now">算剩余天数用的当前时间（自测传固定值）。</param>
    public static List<TrashEntry> List(string anchorPath, Func<string, string?>? actionName = null,
        DateTime? now = null)
    {
        var entries = new List<TrashEntry>();
        string root = Root(anchorPath);
        if (!Directory.Exists(root)) return entries;

        DateTime current = now ?? DateTime.Now;

        foreach (string batchDir in SafeDirectories(root))
        {
            string batch = Path.GetFileName(batchDir);
            if (!ActionStore.IsSafeId(batch)) continue;

            DateTime deletedAt = Directory.GetLastWriteTime(batchDir);
            int remaining = RemainingDays(deletedAt, current);

            TrashEntry Entry(TrashEntryKind kind, string relativePath, string title, long size, int files = 1) =>
                new()
                {
                    Batch = batch,
                    Kind = kind,
                    RelativePath = relativePath,
                    Title = title,
                    SizeBytes = size,
                    FileCount = files,
                    DeletedAt = deletedAt,
                    RemainingDays = remaining,
                };

            foreach (string dir in SafeDirectories(batchDir))
            {
                string name = Path.GetFileName(dir);
                if (!ActionStore.IsSafeId(name)) continue;

                // 四类「装箱」子目录：里面的每一项单独成行。
                if (name == "guides")
                {
                    foreach (string guideDir in SafeDirectories(dir))
                    {
                        string id = Path.GetFileName(guideDir);
                        if (!ActionStore.IsSafeId(id)) continue;

                        bool hasGuide = File.Exists(Path.Combine(guideDir, "guide.json"));
                        string title = hasGuide ? ReadGuideTitle(guideDir) : "";
                        entries.Add(Entry(hasGuide ? TrashEntryKind.Guide : TrashEntryKind.Other,
                            "guides/" + id, title.Length > 0 ? title : id, SizeOf(guideDir), CountFiles(guideDir)));
                    }
                    continue;
                }

                if (name == "orphans")
                {
                    foreach (string orphanDir in SafeDirectories(dir))
                    {
                        string id = Path.GetFileName(orphanDir);
                        if (!ActionStore.IsSafeId(id)) continue;

                        int files = CountFiles(orphanDir);
                        string owner = actionName?.Invoke(id) ?? "";
                        string name2 = owner.Length > 0 ? $"「{owner}」的孤儿图" : $"动作 {ShortId(id)} 的孤儿图";
                        entries.Add(Entry(TrashEntryKind.OrphanFiles, "orphans/" + id,
                            $"{name2}（{files} 个文件）", SizeOf(orphanDir), files));
                    }
                    continue;
                }

                if (name == "note-files")
                {
                    foreach (string noteDir in SafeDirectories(dir))
                    {
                        string folder = Path.GetFileName(noteDir);
                        if (!ActionStore.IsSafeId(folder)) continue;
                        entries.Add(Entry(TrashEntryKind.NoteFiles, "note-files/" + folder,
                            folder, SizeOf(noteDir), CountFiles(noteDir)));
                    }
                    continue;
                }

                if (name == "note-images")
                {
                    int files = CountFiles(dir);
                    if (files > 0)
                        entries.Add(Entry(TrashEntryKind.NoteImages, name,
                            $"速记图片（{files} 张）", SizeOf(dir), files));
                    continue;
                }

                if (name == "icons")
                {
                    foreach (string icon in SafeFiles(dir))
                    {
                        string file = Path.GetFileName(icon);
                        if (!ActionStore.IsSafeId(file)) continue;
                        entries.Add(Entry(TrashEntryKind.Other, "icons/" + file,
                            $"自定义图标 · {file}", SafeLength(icon)));
                    }
                    continue;
                }

                // 批次根下的目录：有 action.json = 删除的动作，否则是空壳。
                bool hasAction = File.Exists(Path.Combine(dir, "action.json"));
                string actionTitle = hasAction ? ReadActionName(dir) : "";
                entries.Add(Entry(hasAction ? TrashEntryKind.Action : TrashEntryKind.EmptyShell, name,
                    actionTitle.Length > 0 ? actionTitle : (hasAction ? name : $"空壳目录（{ShortId(name)}）"),
                    SizeOf(dir), CountFiles(dir)));
            }

            // 批次根下的零散文件（认不出归属的东西；只给看 + 删）。
            foreach (string file in SafeFiles(batchDir))
            {
                string name = Path.GetFileName(file);
                if (!ActionStore.IsSafeId(name)) continue;
                entries.Add(Entry(TrashEntryKind.Other, name, name, SafeLength(file)));
            }
        }

        entries.Sort((a, b) =>
        {
            int byBatch = string.CompareOrdinal(b.Batch, a.Batch);
            if (byBatch != 0) return byBatch;

            int byKind = KindRank(a.Kind).CompareTo(KindRank(b.Kind));
            if (byKind != 0) return byKind;

            return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        return entries;
    }

    /// <summary>这一项在磁盘上的绝对路径（认不出来返回空串）。</summary>
    public static string PathOf(string anchorPath, TrashEntry entry) =>
        TryResolve(Root(anchorPath), entry.Batch, entry.RelativePath, out string path, out _) ? path : "";

    /// <summary>
    /// 把一项移回去：动作 → <c>actions/&lt;id&gt;/</c>，操作指南 → <c>guides/&lt;id&gt;/</c>。
    /// 目标已存在 / 这一项不能恢复时返回 false 并说明原因。
    /// </summary>
    public static bool Restore(string anchorPath, string batch, string relativePath,
        out TrashRestoreKind kind, out string? error)
    {
        kind = TrashRestoreKind.None;
        error = null;

        string root = Root(anchorPath);
        if (!TryResolve(root, batch, relativePath, out string source, out error)) return false;
        if (!Directory.Exists(source))
        {
            error = "这一项已经不在了（可能刚被清理或恢复）";
            return false;
        }

        string[] parts = relativePath.Replace('\\', '/').Split('/');
        string id = parts[^1];
        if (!ActionStore.IsSafeId(id))
        {
            error = "这一项的名字不能当目录名，无法恢复";
            return false;
        }

        string actionFile = Path.Combine(source, "action.json");
        string guideFile = Path.Combine(source, "guide.json");

        if (parts.Length == 1 && File.Exists(actionFile))
        {
            string target = ActionStore.ActionDir(anchorPath, id);
            if (Directory.Exists(target))
            {
                error = $"action/ 里已经有这个动作的目录了（可能已经恢复过）：{id}";
                return false;
            }

            try
            {
                Directory.CreateDirectory(ActionStore.Root(anchorPath));
                Directory.Move(source, target);
            }
            catch (Exception ex)
            {
                error = "恢复动作失败：" + ex.Message;
                return false;
            }

            CleanupEmpty(Path.Combine(root, batch));
            kind = TrashRestoreKind.Action;
            AppLog.Info("Trash", $"从回收站恢复动作：{id}（{batch}）");
            return true;
        }

        if (parts.Length == 2 && parts[0] == "guides" && File.Exists(guideFile))
        {
            string guidesRoot = Path.Combine(ActionStore.BaseDir(anchorPath), "guides");
            string target = Path.Combine(guidesRoot, id);
            if (Directory.Exists(target))
            {
                error = $"guides/ 里已经有这份指南的目录了（可能已经恢复过）：{id}";
                return false;
            }

            try
            {
                Directory.CreateDirectory(guidesRoot);
                Directory.Move(source, target);
            }
            catch (Exception ex)
            {
                error = "恢复操作指南失败：" + ex.Message;
                return false;
            }

            CleanupEmpty(Path.Combine(root, batch));
            kind = TrashRestoreKind.Guide;
            AppLog.Info("Trash", $"从回收站恢复操作指南：{id}（{batch}）");
            return true;
        }

        error = "这一项不能恢复：只有删掉的动作和操作指南可以移回去";
        return false;
    }

    /// <summary>把一项从回收站彻底删掉（目录连文件 / 聚合行整组）。失败返回原因。</summary>
    public static bool Delete(string anchorPath, string batch, string relativePath, out string? error)
    {
        error = null;

        string root = Root(anchorPath);
        if (!TryResolve(root, batch, relativePath, out string target, out error)) return false;

        try
        {
            if (Directory.Exists(target)) Directory.Delete(target, true);
            else if (File.Exists(target)) File.Delete(target);
            else
            {
                error = "这一项已经不在了（可能刚被清理）";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = "彻底删除失败：" + ex.Message;
            return false;
        }

        CleanupEmpty(Path.Combine(root, batch));
        AppLog.Info("Trash", $"从回收站彻底删除：{relativePath}（{batch}）");
        return true;
    }

    /// <summary>清空回收站（只删 <c>trash/</c> 下的批次，根目录保留）。返回删掉的批次数量与第一条错误。</summary>
    public static (int Batches, string? Error) Empty(string anchorPath)
    {
        string root = Root(anchorPath);
        if (!Directory.Exists(root)) return (0, null);

        int batches = 0;
        string? error = null;

        foreach (string dir in SafeDirectories(root))
        {
            try
            {
                Directory.Delete(dir, true);
                batches++;
            }
            catch (Exception ex)
            {
                error ??= ex.Message;
                AppLog.Warn("Trash", $"清空回收站失败（{Path.GetFileName(dir)}）：{ex.Message}");
            }
        }

        foreach (string file in SafeFiles(root))
        {
            try { File.Delete(file); }
            catch (Exception ex)
            {
                error ??= ex.Message;
                AppLog.Warn("Trash", $"清空回收站失败（{Path.GetFileName(file)}）：{ex.Message}");
            }
        }

        if (batches > 0) AppLog.Info("Trash", $"已清空回收站（{batches} 个批次）");
        return (batches, error);
    }

    // ============ 内部 ============

    /// <summary>和 <see cref="ActionStore.PruneTrash"/> 同一个口径：按批次目录的写入时间算还剩几天。</summary>
    private static int RemainingDays(DateTime deletedAt, DateTime now)
    {
        double ageDays = (now - deletedAt).TotalDays;
        if (ageDays < 0) ageDays = 0;
        return Math.Max(0, KeepDays - (int)Math.Floor(ageDays));
    }

    /// <summary>批次 + 相对路径 → 绝对路径；不在 <c>trash/</c> 下面的一律拒绝。</summary>
    private static bool TryResolve(string root, string batch, string relativePath,
        out string path, out string? error)
    {
        path = "";
        error = null;

        if (!ActionStore.IsSafeId(batch))
        {
            error = "回收站批次名不合法";
            return false;
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            error = "缺少要操作的项目";
            return false;
        }

        string[] parts = relativePath.Replace('\\', '/').Split('/');
        if (parts.Length is 0 or > 3 || parts.Any(part => !ActionStore.IsSafeId(part)))
        {
            error = "回收站路径不合法";
            return false;
        }

        try
        {
            string rootFull = Path.GetFullPath(root);
            string candidate = Path.GetFullPath(Path.Combine(new[] { rootFull, batch }.Concat(parts).ToArray()));
            if (!candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                error = "回收站路径越界";
                return false;
            }
            path = candidate;
            return true;
        }
        catch (Exception ex)
        {
            error = "回收站路径不合法：" + ex.Message;
            return false;
        }
    }

    /// <summary>删完一项后顺手收掉空的装箱目录和空批次（列表里不再留空壳）。</summary>
    private static void CleanupEmpty(string batchDir)
    {
        try
        {
            foreach (string name in new[] { "guides", "orphans", "note-files", "note-images", "icons" })
            {
                string dir = Path.Combine(batchDir, name);
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }

            if (Directory.Exists(batchDir) && !Directory.EnumerateFileSystemEntries(batchDir).Any())
                Directory.Delete(batchDir);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"清理空回收目录失败（{batchDir}）：{ex.Message}");
        }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"读取回收站目录失败（{dir}）：{ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return Directory.GetFiles(dir); }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"读取回收站文件失败（{dir}）：{ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static long SizeOf(string path)
    {
        try
        {
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                total += SafeLength(file);
            return total;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"统计回收站体积失败（{path}）：{ex.Message}");
            return 0;
        }
    }

    private static long SafeLength(string file)
    {
        try { return new FileInfo(file).Length; }
        catch { return 0; }
    }

    private static int CountFiles(string dir)
    {
        try
        {
            int count = 0;
            foreach (string _ in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) count++;
            return count;
        }
        catch { return 0; }
    }

    private static string ReadActionName(string dir)
    {
        try
        {
            string file = Path.Combine(dir, "action.json");
            if (!File.Exists(file)) return "";
            var dto = JsonSerializer.Deserialize<ActionDto>(File.ReadAllText(file, Encoding.UTF8),
                ConfigBundle.Options);
            return dto?.Name?.Trim() ?? "";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"读取回收站里的动作名失败（{dir}）：{ex.Message}");
            return "";
        }
    }

    private static string ReadGuideTitle(string dir)
    {
        try
        {
            string file = Path.Combine(dir, "guide.json");
            if (!File.Exists(file)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            return doc.RootElement.TryGetProperty("title", out JsonElement title)
                   && title.ValueKind == JsonValueKind.String
                ? (title.GetString() ?? "").Trim()
                : "";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trash", $"读取回收站里的指南标题失败（{dir}）：{ex.Message}");
            return "";
        }
    }

    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];

    private static int KindRank(TrashEntryKind kind) => kind switch
    {
        TrashEntryKind.Action => 0,
        TrashEntryKind.Guide => 1,
        TrashEntryKind.NoteFiles => 2,
        TrashEntryKind.OrphanFiles => 3,
        TrashEntryKind.EmptyShell => 4,
        TrashEntryKind.NoteImages => 5,
        _ => 6,
    };
}
