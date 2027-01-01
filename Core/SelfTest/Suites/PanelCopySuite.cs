using System;
using System.Collections.Generic;
using System.IO;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板的「复制引用到 / 复制副本到」里能纯逻辑化的部分：
/// 副本命名，以及「副本把 files/ 一起带走」。
/// </summary>
/// <remarks>
/// 真机行为（菜单项、复制到哪个分组、跨场景复制）靠仓库内的 <c>tests/PanelCopySmoke</c>。
/// </remarks>
internal static class PanelCopySuite
{
    /// <summary>自测用的源动作 Id：不用随机 ULID，失败信息里好认。</summary>
    private const string SourceId = "01j0panelselftestsource";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelCopy", "副本命名：X 副本 / X 副本 2 / 已有重名继续往后编", CopyNames));
        cases.Add(new("panelCopy", "副本命名：剥掉结尾的「副本 / 副本 N」再编号", CopyTrim));
        cases.Add(new("panelCopy", "导入命名：没重名保留原名，重名才加「副本」", UniqueNames));
        cases.Add(new("panelCopy", "剪贴板条目：引用 / 副本的菜单标题与说明", ClipLabels));
        cases.Add(new("panelCopy", "剪贴板状态：放进去 / 清空", ClipState));
        cases.Add(new("panelCopy", "复制副本到：新 Id + 新名字 + files/ 一起带走", DuplicateKeepsFiles));
        cases.Add(new("panelCopy", "编辑期资源根：没 files/ 也给路径；空壳目录进 trash", EditorRootAndShellSweep));
        cases.Add(new("panelCopy", "孤儿图：只搬一天前的未引用图，可中止（含贴图 path）", OrphanAgeAndAbort));
    }

    private static void CopyNames()
    {
        Check.Equal("截图 副本", CopyNaming.Next("截图"), "没有重名直接加「 副本」");

        Check.Equal("截图 副本 2", CopyNaming.Next("截图", new[] { "截图 副本" }), "已占用时编到 2");
        Check.Equal("截图 副本 3", CopyNaming.Next("截图", new[] { "截图 副本", "截图 副本 2" }), "接着编到 3");
        Check.Equal("截图 副本 2", CopyNaming.Next("截图", new[] { "截图 副本", "  截图 副本  " }), "重复项只算一个");
        Check.Equal("截图 副本", CopyNaming.Next("截图", new[] { "别的动作 副本" }), "不相干的名字不影响");

        // 复制一个副本：剥掉后缀再编号，不出「X 副本 副本」；源名字本身也算已占用
        Check.Equal("截图 副本 2", CopyNaming.Next("截图 副本"), "复制副本本身");
        Check.Equal("截图 副本", CopyNaming.Next("截图 副本 2", new[] { "截图 副本 2" }), "取第一个没被占用的后缀");
        Check.Equal("截图 副本 3", CopyNaming.Next("截图 副本 2", new[] { "截图 副本", "截图 副本 2" }),
            "副本 1、2 都被占时编到 3");

        Check.Equal("截图 副本 4", CopyNaming.Next("截图", new[] { "截图 副本", "截图 副本 2", "截图 副本 3" }),
            "1–3 都被占时编到 4");

        Check.Equal("未命名动作 副本", CopyNaming.Next("   "), "空名字也给个能看的名字");
    }

    private static void CopyTrim()
    {
        Check.Equal("截图", CopyNaming.Trim("截图"), "普通名字原样");
        Check.Equal("截图", CopyNaming.Trim("截图 副本"), "剥「 副本」");
        Check.Equal("截图", CopyNaming.Trim("截图 副本 2"), "剥「 副本 N」");
        Check.Equal("截图", CopyNaming.Trim("截图 副本 副本"), "连剥两层");
        Check.Equal("未命名动作", CopyNaming.Trim(""), "空串兜底");
        Check.Equal("A 副本 B", CopyNaming.Trim("A 副本 B"), "中间有「副本」不动");
        Check.Equal("A 副本 x", CopyNaming.Trim("A 副本 x"), "结尾不是数字的「副本 x」不动");
    }

    /// <summary>导入不是「复制」：本机没有同名动作时必须保留原名（用户导出 tt、删掉再导入还是 tt）。</summary>
    private static void UniqueNames()
    {
        Check.Equal("tt", CopyNaming.Unique("tt"), "没有重名：原名不动");
        Check.Equal("tt", CopyNaming.Unique("  tt  "), "原名的首尾空白去掉，但仍保留原词");
        Check.Equal("tt 副本", CopyNaming.Unique("tt", new[] { "tt" }), "重名才加「 副本」");
        Check.Equal("tt 副本 2", CopyNaming.Unique("tt", new[] { "tt", "TT 副本" }),
            "已有副本时往后编（大小写不敏感）");
        Check.Equal("tt 副本 2", CopyNaming.Unique("tt 副本", new[] { "tt 副本" }),
            "导入一个本身叫副本的动作：重名时剥后缀再编号");
        Check.Equal("未命名动作", CopyNaming.Unique("   "), "空名字兜底");
    }

    private static void ClipLabels()
    {
        var reference = new ActionClipEntry(ActionClipKind.Reference, "someactionid", "截图");
        Check.Equal("粘贴「截图」", reference.PasteLabel, "引用：粘贴标题");
        Check.Equal("引用「截图」", reference.Describe, "引用：说明");

        var copy = new ActionClipEntry(ActionClipKind.Copy, "someactionid", "截图");
        Check.Equal("粘贴「截图」的副本", copy.PasteLabel, "副本：粘贴标题");
        Check.Equal("「截图」的副本", copy.Describe, "副本：说明");

        // 内置功能带参数的整串引用照原样带着走，且认得出是功能
        var feature = new ActionClipEntry(ActionClipKind.Reference, "common.capture#quality=high", "截图");
        Check.True(feature.IsFeature, "内置功能引用要认出来（没有副本）");
        Check.False(reference.IsFeature, "动作 Id 不是内置功能");
    }

    private static void ClipState()
    {
        ActionClipboard.Clear();
        Check.False(ActionClipboard.Has, "一开始是空的");

        var entry = ActionClipboard.CopyReference("someactionid");
        Check.True(ActionClipboard.Has, "复制引用后有东西");
        Check.True(ReferenceEquals(entry, ActionClipboard.Entry), "拿到的就是那一项");
        Check.Equal(ActionClipKind.Reference, ActionClipboard.Entry!.Kind, "类型 = 引用");

        var copy = ActionClipboard.CopyCopy("someactionid");
        Check.Equal(ActionClipKind.Copy, copy.Kind, "换成副本后类型跟着变");
        Check.Equal(ActionClipKind.Copy, ActionClipboard.Entry!.Kind, "剪贴板里只剩最后复制的那一份");

        ActionClipboard.Clear();
        Check.False(ActionClipboard.Has, "清空后没有东西");
    }

    /// <summary>副本必须把 <c>files/</c> 一起搬走（只 Clone 动作 JSON 会让模板图 / 脚本全断链）。</summary>
    private static void DuplicateKeepsFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest-dup-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "configs", "LTools.json");
        var dto = new ActionDto { Id = SourceId, Name = "复制我", Icon = "app" };
        ActionRegistry.Register(dto);

        try
        {
            string files = ActionStore.FilesDir(anchor, SourceId);
            Directory.CreateDirectory(files);
            byte[] png = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
            File.WriteAllBytes(Path.Combine(files, "tpl.png"), png);
            Directory.CreateDirectory(Path.Combine(files, "sub"));
            File.WriteAllText(Path.Combine(files, "sub", "run.ahk"), "MsgBox 1");
            File.WriteAllBytes(Path.Combine(files, "generated.dll"), new byte[] { 0x4D, 0x5A, 9, 9 });

            var copy = ActionDuplicator.Duplicate(anchor, SourceId, Array.Empty<string>());
            Check.True(copy != null, "复制成功");
            if (copy == null) return;

            Check.Equal("复制我 副本", copy.Name, "名字加了「 副本」");
            Check.True(copy.Id != SourceId, "换了新 Id");
            Check.True(Directory.Exists(ActionStore.FilesDir(anchor, copy.Id)), "副本建了自己的 files/");
            Check.True(File.Exists(Path.Combine(ActionStore.FilesDir(anchor, copy.Id), "tpl.png")), "模板图跟着走");
            Check.True(File.Exists(Path.Combine(ActionStore.FilesDir(anchor, copy.Id), "sub", "run.ahk")),
                "子目录里的脚本也跟着走");
            Check.True(File.Exists(Path.Combine(ActionStore.FilesDir(anchor, copy.Id), "generated.dll")),
                "生成 DLL 也跟着走");
            Check.Equal(png.Length,
                new FileInfo(Path.Combine(ActionStore.FilesDir(anchor, copy.Id), "tpl.png")).Length,
                "模板图内容长度一致");

            // 源动作有自己的名字：不重名时就是「副本」，重名时继续往后编
            var again = ActionDuplicator.Duplicate(anchor, SourceId, new[] { "复制我 副本" });
            Check.Equal("复制我 副本 2", again?.Name, "已有副本时编到 2");

            // 源不存在：不造副本
            Check.True(ActionDuplicator.Duplicate(anchor, "01j0nosuchaction0000000000") == null, "源不存在返回 null");
        }
        catch (Exception ex)
        {
            Check.True(false, "复制副本到抛异常：" + ex.Message);
        }
        finally
        {
            ActionRegistry.Remove(SourceId);
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录，删不掉也无所谓 */ }
        }
    }

    /// <summary>
    /// 编辑器资源根与动作空壳清理：新建动作编辑期就能拿到 <c>files/</c> 路径（第一次写图才建目录），
    /// 只建了目录、没有 <c>action.json</c> 的残壳在启动时被移进 <c>trash/</c>，一天以内的不动。
    /// </summary>
    private static void EditorRootAndShellSweep()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-selftest-root-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "configs", "LTools.json");
        string previous = ActionStore.Anchor;
        const string ShellId = "01j0shellselfte000000000";
        const string FreshId = "01j0freshselfte000000000";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(anchor)!);
            ActionStore.Anchor = anchor;

            string expected = ActionStore.FilesDir(anchor, ShellId);
            Check.Equal(expected, ActionStore.EditorResourceRootFor(ShellId),
                "没有 files/ 时编辑器也拿到路径");
            Check.False(Directory.Exists(expected), "只给路径，不提前建目录");
            Check.True(ActionStore.ResourceRootFor(ShellId) == null,
                "运行期语义不变：没有 files/ 就 null");

            // 空壳：目录 + files/，没有 action.json，写时间拨到两天前 → 启动清理收进 trash。
            Directory.CreateDirectory(expected);
            Directory.SetLastWriteTime(expected, DateTime.Now.AddDays(-2));
            Directory.SetLastWriteTime(Path.GetDirectoryName(expected)!, DateTime.Now.AddDays(-2));

            ActionStore.SweepEmptyActionDirs(anchor);
            Check.False(Directory.Exists(ActionStore.ActionDir(anchor, ShellId)), "空壳目录被移走");
            Check.True(Directory.Exists(ActionStore.TrashDir(anchor)), "移进 trash，不是直接删");

            // 刚建的空壳可能正有编辑器在用（先建目录、后写 action.json）：保留。
            string fresh = ActionStore.FilesDir(anchor, FreshId);
            Directory.CreateDirectory(fresh);
            ActionStore.SweepEmptyActionDirs(anchor);
            Check.True(Directory.Exists(ActionStore.ActionDir(anchor, FreshId)), "一天以内的空壳保留");

            // 保存动作清单时（别的动作保存也会跑到这里）不能把编辑现场当「已删除」搬走。
            ActionStore.SaveAll(anchor, Array.Empty<ActionDto>());
            Check.True(Directory.Exists(ActionStore.ActionDir(anchor, FreshId)),
                "保存清单不搬没有 action.json 的目录");
        }
        catch (Exception ex)
        {
            Check.True(false, "编辑期资源根 / 空壳清理抛异常：" + ex.Message);
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>
    /// 运行期的孤儿图回收：只搬「至少一天没再改过」的未引用图，刚放进来的（编辑 / AI 采纳 /
    /// 运行期产物）先留着；中止回调为真时一张都不搬。
    /// </summary>
    private static void OrphanAgeAndAbort()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-selftest-root-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "configs", "LTools.json");
        string previous = ActionStore.Anchor;
        const string Id = "01j0orphanselftest00000000";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(anchor)!);
            ActionStore.Anchor = anchor;

            string files = ActionStore.FilesDir(anchor, Id);
            Directory.CreateDirectory(files);
            string used = Path.Combine(files, "used.png");
            string old = Path.Combine(files, "old.png");
            string fresh = Path.Combine(files, "fresh.png");
            File.WriteAllText(used, "x");
            File.WriteAllText(old, "y");
            File.WriteAllText(fresh, "z");
            DateTime twoDaysAgo = DateTime.Now.AddDays(-2);
            File.SetLastWriteTime(used, twoDaysAgo);
            File.SetLastWriteTime(old, twoDaysAgo);

            var step = new Step { Unit = "input" };
            step.In["operation"] = StepArg.FromText("clickImage");
            step.In["image"] = StepArg.FromText("files/used.png");
            var program = new ActionProgram { Id = Id, Name = "带图动作" };
            program.Steps.Add(step);
            var dto = new ActionDto { Id = Id, Name = "带图动作", Program = program };

            int moved = OrphanFiles.Collect(anchor, new[] { dto }, TimeSpan.FromDays(1));
            Check.Equal(1, moved, "只搬一天前的未引用图");
            Check.True(File.Exists(used), "动作体引用过的图留着");
            Check.False(File.Exists(old), "旧的未引用图搬进 trash");
            Check.True(File.Exists(fresh), "一天内刚放进去的图先留着");

            string pending = Path.Combine(files, "pending.png");
            File.WriteAllText(pending, "w");
            File.SetLastWriteTime(pending, twoDaysAgo);
            Check.Equal(0, OrphanFiles.Collect(anchor, new[] { dto }, TimeSpan.Zero, () => true),
                "中止回调为真时一张都不搬");
            Check.True(File.Exists(pending), "中止时文件还在");

            // 贴图（ltools.pins#pin 的 path）与模板图（image）同属图片引用：被引用时留着，去掉引用后可回收。
            string pinned = Path.Combine(files, "pinned.png");
            File.WriteAllText(pinned, "p");
            File.SetLastWriteTime(pinned, twoDaysAgo);
            var pinStep = new Step { Unit = "ltools.pins" };
            pinStep.In["operation"] = StepArg.FromText("pin");
            pinStep.In["path"] = StepArg.FromText("files/pinned.png");
            var pinProgram = new ActionProgram { Id = Id, Name = "贴图动作" };
            pinProgram.Steps.Add(pinStep);
            var pinDto = new ActionDto { Id = Id, Name = "贴图动作", Program = pinProgram };

            OrphanFiles.Collect(anchor, new[] { pinDto }, TimeSpan.FromDays(1));
            Check.True(File.Exists(pinned), "ltools.pins#pin 引用的图不被回收");

            var plainProgram = new ActionProgram { Id = Id, Name = "不再贴图" };
            plainProgram.Steps.Add(new Step
            {
                Unit = "input",
                In = { ["operation"] = StepArg.FromText("cursor") },
            });
            var plainDto = new ActionDto { Id = Id, Name = "不再贴图", Program = plainProgram };
            OrphanFiles.Collect(anchor, new[] { plainDto }, TimeSpan.FromDays(1));
            Check.False(File.Exists(pinned), "去掉 ltools.pins 引用后，图被回收");
        }
        catch (Exception ex)
        {
            Check.True(false, "孤儿图回收抛异常：" + ex.Message);
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }
}
