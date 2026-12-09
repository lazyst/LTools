using System;
using System.IO;
using System.Linq;
using LTools.Core.Storage;

namespace LTools.Core.SelfTest;

/// <summary>
/// 回收站（<c>trash/</c>）的列表分类与文件操作：哪些进列表、哪些能恢复、彻底删除 / 清空的边界。
/// </summary>
/// <remarks>
/// 真窗口 / 真链路（设置页 → 执行器）靠 <c>tests/TrashSmoke</c>；这里只跑临时目录里的文件逻辑。
/// </remarks>
internal static class TrashSuite
{
    private const string Batch1 = "20260101-010101";
    private const string Batch2 = "20260102-020202";

    private const string ActionId = "01j0trashselftestaction0";
    private const string Action2Id = "01j0trashselftestaction1";
    private const string ShellId = "01j0trashselftestshell00";
    private const string GuideId = "01j0trashselftestguide00";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("trash", "列表：五类 + 聚合行 + 新批次在前 + 剩余天数", ListClassify));
        cases.Add(new("trash", "恢复：动作 / 操作指南回到原目录，批次空了就收掉", RestoreMovesBack));
        cases.Add(new("trash", "恢复：目标已存在 / 空壳不能恢复", RestoreRefuses));
        cases.Add(new("trash", "路径：批次名或相对路径带 .. / 绝对路径一律拒绝", UnsafePaths));
        cases.Add(new("trash", "删除：单项 / 聚合整组 / 最后一项删完收掉批次", DeleteAndCleanup));
        cases.Add(new("trash", "清空：所有批次清掉，trash 根保留", EmptyAll));
        cases.Add(new("trash", "过期：30 天边界按批次写入时间算", PruneOldBatches));
    }

    // ============ 断言 ============

    private static void ListClassify()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);
            DateTime now = new(2026, 1, 10, 12, 0, 0);
            SetBatchTime(root, Batch1, now.AddDays(-29.2));
            SetBatchTime(root, Batch2, now.AddDays(-1));

            var entries = TrashStore.List(anchor, null, now);
            Check.Equal(8, entries.Count, "两个批次共 8 项（动作 / 指南 / 速记夹 / 孤儿图 / 空壳 / 速记图 / 其它 + 第二批动作）");

            // 新批次在前；同批次内按种类（动作 → 指南 → 速记附件 → 孤儿图 → 空壳 → 速记图片 → 其它）
            Check.Equal(Batch2, entries[0].Batch, "新的批次排在最前");
            Check.Equal(Action2Id, entries[0].RelativePath, "第二批动作在批次根下");
            Check.Equal("第二批动作", entries[0].Title, "动作名从 action.json 读出来");

            Check.Equal(TrashEntryKind.Action, entries[1].Kind, "有 action.json 的是动作");
            Check.Equal("被删的截图", entries[1].Title, "动作标题");
            Check.True(entries[1].CanRestore, "动作可以恢复");

            Check.Equal(TrashEntryKind.Guide, entries[2].Kind, "guides/<id> 是操作指南");
            Check.Equal("录的操作指南", entries[2].Title, "指南标题从 guide.json 读出来");
            Check.True(entries[2].CanRestore, "操作指南可以恢复");

            Check.Equal(TrashEntryKind.NoteFiles, entries[3].Kind, "note-files/<名字>.files 是速记附件");
            Check.Equal("会议.files", entries[3].Title, "附件夹保留原名字");
            Check.False(entries[3].CanRestore, "速记附件不给恢复");

            Check.Equal(TrashEntryKind.OrphanFiles, entries[4].Kind, "orphans/<id> 是孤儿图");
            Check.Contains(entries[4].Title, "孤儿图");
            Check.False(entries[4].CanRestore, "孤儿图不给恢复");

            Check.Equal(TrashEntryKind.EmptyShell, entries[5].Kind, "没有 action.json 的目录是空壳");
            Check.False(entries[5].CanRestore, "空壳不给恢复");

            Check.Equal(TrashEntryKind.NoteImages, entries[6].Kind, "note-images 合成一行");
            Check.Equal("速记图片（2 张）", entries[6].Title, "聚合行写清张数");
            Check.Equal(2, entries[6].FileCount, "聚合行统计文件数");
            Check.Equal(25L, entries[6].SizeBytes, "聚合行体积 = 两张图之和");

            Check.Equal(TrashEntryKind.Other, entries[7].Kind, "批次根下的零散文件归「其它」");
            Check.Equal("readme.txt", entries[7].Title, "其它项用文件名");

            Check.Equal(29, entries[0].RemainingDays, "昨天的批次还剩 29 天");
            Check.Equal(1, entries[1].RemainingDays, "差一点 30 天的批次只剩 1 天");
        }
        finally { Cleanup(root); }
    }

    private static void RestoreMovesBack()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            bool ok = TrashStore.Restore(anchor, Batch1, ActionId, out TrashRestoreKind kind, out string? error);
            Check.True(ok, "恢复动作：" + (error ?? "成功"));
            Check.Equal(TrashRestoreKind.Action, kind, "恢复出来的是动作");
            Check.True(File.Exists(Path.Combine(root, "actions", ActionId, "action.json")),
                "动作目录回到 actions/<id>/");
            Check.True(File.Exists(Path.Combine(root, "actions", ActionId, "files", "a.png")),
                "模板图跟着回去");
            Check.False(Directory.Exists(Path.Combine(root, "trash", Batch1, ActionId)),
                "回收站里不再有这一项");
            Check.True(Directory.Exists(Path.Combine(root, "trash", Batch1)),
                "批次里还有别的项，批次本身留着");

            ok = TrashStore.Restore(anchor, Batch1, "guides/" + GuideId, out kind, out error);
            Check.True(ok, "恢复操作指南：" + (error ?? "成功"));
            Check.Equal(TrashRestoreKind.Guide, kind, "恢复出来的是操作指南");
            Check.True(File.Exists(Path.Combine(root, "guides", GuideId, "guide.json")),
                "操作指南目录回到 guides/<id>/");
        }
        finally { Cleanup(root); }
    }

    private static void RestoreRefuses()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            // 目标目录已存在：拒绝，且两边都不动。
            string existing = Path.Combine(root, "actions", ActionId);
            Directory.CreateDirectory(existing);
            File.WriteAllText(Path.Combine(existing, "action.json"), "{}");

            bool ok = TrashStore.Restore(anchor, Batch1, ActionId, out _, out string? error);
            Check.False(ok, "动作目录已存在时拒绝恢复");
            Check.Contains(error, "已经有这个动作的目录");
            Check.True(File.Exists(Path.Combine(root, "trash", Batch1, ActionId, "action.json")),
                "拒绝后回收站里的那一项原样留着");

            // 空壳没有 action.json，不能恢复。
            ok = TrashStore.Restore(anchor, Batch1, ShellId, out _, out error);
            Check.False(ok, "空壳不能恢复");
            Check.Contains(error, "只有删掉的动作和操作指南可以移回去");

            // 指南目标已存在同样拒绝。
            Directory.CreateDirectory(Path.Combine(root, "guides", GuideId));
            ok = TrashStore.Restore(anchor, Batch1, "guides/" + GuideId, out _, out error);
            Check.False(ok, "指南目录已存在时拒绝恢复");
            Check.Contains(error, "已经有这份指南的目录");
        }
        finally { Cleanup(root); }
    }

    private static void UnsafePaths()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            Check.False(TrashStore.Restore(anchor, "..", ActionId, out _, out string? error1), "批次名 .. 被拒绝");
            Check.Contains(error1, "批次名不合法");

            Check.False(TrashStore.Delete(anchor, Batch1, "../actions", out string? error2), "相对路径越界被拒绝");
            Check.Contains(error2, "路径不合法");

            Check.False(TrashStore.Delete(anchor, Batch1, Path.Combine(root, "actions"), out string? error3),
                "绝对路径被拒绝");
            Check.Contains(error3, "路径不合法");

            Check.True(Directory.Exists(Path.Combine(root, "trash", Batch1, ActionId)),
                "被拒绝的操作没有动回收站里的东西");
            Check.False(Directory.Exists(Path.Combine(root, "actions", ActionId)),
                "被拒绝的操作没有往 actions/ 里放东西");
        }
        finally { Cleanup(root); }
    }

    private static void DeleteAndCleanup()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            // 聚合行：note-images 整组删。
            Check.True(TrashStore.Delete(anchor, Batch1, "note-images", out string? error), "删掉速记图片聚合行：" + error);
            Check.False(Directory.Exists(Path.Combine(root, "trash", Batch1, "note-images")), "聚合目录整组删掉");

            // 零散文件也能删。
            Check.True(TrashStore.Delete(anchor, Batch1, "readme.txt", out error), "删掉零散文件：" + error);
            Check.False(File.Exists(Path.Combine(root, "trash", Batch1, "readme.txt")), "文件没了");

            // 再删一次已经不在了：明确报错，不静默成功。
            Check.False(TrashStore.Delete(anchor, Batch1, "readme.txt", out error), "重复删除报「不在了」");
            Check.Contains(error, "已经不在了");

            // 批次里的最后一项删完，批次目录一起收掉。
            Check.True(TrashStore.Delete(anchor, Batch2, Action2Id, out error), "删掉第二批唯一一项");
            Check.False(Directory.Exists(Path.Combine(root, "trash", Batch2)), "空批次目录收掉");
        }
        finally { Cleanup(root); }
    }

    private static void EmptyAll()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            (int batches, string? error) = TrashStore.Empty(anchor);
            Check.Equal(2, batches, "两个批次都清掉");
            Check.Equal(null, error, "没有失败");
            Check.True(Directory.Exists(Path.Combine(root, "trash")), "trash 根目录保留");
            Check.Equal(0, Directory.GetFileSystemEntries(Path.Combine(root, "trash")).Length,
                "回收站里一项不剩");
            Check.Equal(0, TrashStore.List(anchor).Count, "列表跟着空了");
            Check.Equal(0, TrashStore.Empty(anchor).Batches, "空回收站再清一次是 0");
        }
        finally { Cleanup(root); }
    }

    private static void PruneOldBatches()
    {
        string root = NewRoot();
        try
        {
            BuildFixture(root);
            string anchor = Anchor(root);

            Check.Equal(30, TrashStore.KeepDays, "保留期 30 天");

            SetBatchTime(root, Batch1, DateTime.Now.AddDays(-40));
            SetBatchTime(root, Batch2, DateTime.Now.AddDays(-1));
            ActionStore.PruneTrash(anchor);

            Check.False(Directory.Exists(Path.Combine(root, "trash", Batch1)), "超过 30 天的批次被清掉");
            Check.True(Directory.Exists(Path.Combine(root, "trash", Batch2)), "一天前的批次留着");

            DateTime now = DateTime.Now;
            var entries = TrashStore.List(anchor, null, now);
            Check.Equal(1, entries.Count, "只剩没过期的一项");
            Check.Equal(29, entries[0].RemainingDays, "剩余天数照旧按批次写入时间算");
        }
        finally { Cleanup(root); }
    }

    // ============ 夹具 ============

    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest-trash-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        return root;
    }

    private static string Anchor(string root) => Path.Combine(root, "LTools.json");

    private static void BuildFixture(string root)
    {
        string batch = Path.Combine(root, "trash", Batch1);

        string action = Path.Combine(batch, ActionId);
        WriteFile(Path.Combine(action, "action.json"),
            $"{{\"Id\":\"{ActionId}\",\"Name\":\"被删的截图\",\"Icon\":\"app\"}}");
        WriteFile(Path.Combine(action, "files", "a.png"), new string('a', 300));
        WriteFile(Path.Combine(action, "history", "20260101-010101-000-abc.json"), new string('b', 100));

        WriteFile(Path.Combine(batch, ShellId, "files", "b.png"), new string('c', 50));

        WriteFile(Path.Combine(batch, "guides", GuideId, "guide.json"),
            $"{{\"id\":\"{GuideId}\",\"title\":\"录的操作指南\"}}");
        WriteFile(Path.Combine(batch, "guides", GuideId, "images", "001.png"), new string('d', 70));

        WriteFile(Path.Combine(batch, "orphans", ActionId, "old.png"), new string('e', 30));
        WriteFile(Path.Combine(batch, "note-files", "会议.files", "c.png"), new string('f', 20));
        WriteFile(Path.Combine(batch, "note-images", "d.png"), new string('g', 10));
        WriteFile(Path.Combine(batch, "note-images", "e.png"), new string('h', 15));
        WriteFile(Path.Combine(batch, "readme.txt"), "z");

        WriteFile(Path.Combine(root, "trash", Batch2, Action2Id, "action.json"),
            $"{{\"Id\":\"{Action2Id}\",\"Name\":\"第二批动作\"}}");
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void SetBatchTime(string root, string batch, DateTime time) =>
        Directory.SetLastWriteTime(Path.Combine(root, "trash", batch), time);

    private static void Cleanup(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        catch { /* 临时目录清不掉不影响断言 */ }
    }
}
