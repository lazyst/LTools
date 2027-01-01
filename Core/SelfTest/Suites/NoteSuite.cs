using System.Text;
using System.Text.RegularExpressions;
using System.Reflection;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 速记数据层（<see cref="NoteRepository"/>）：<c>.md</c> 命名、标题 / 分类解析、同名避让、
/// 一次性 <c>.txt → .md</c> 迁移，以及「写速记」默认标题的 Markdown 记号剥离。
/// </summary>
/// <remarks>
/// 速记是用户资产：这些断言盯的是「文件别丢、别覆盖、别改名改歪」。
/// 全部跑在临时目录里，跑完删掉；不碰真实数据根。
/// </remarks>
internal static class NoteSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("note", "速记：保存命名与标题 / 分类解析", SaveAndParse));
        cases.Add(new("note", "速记：同名避让与改标题保留创建日", CollisionAndRename));
        cases.Add(new("note", "速记：列表按标题 / 正文搜索", Search));
        cases.Add(new("note", "速记：.txt → .md 一次性迁移", Migration));
        cases.Add(new("note", "速记：旧默认分类「未分类」改名成「默认分类」", LegacyDefaultCategoryRename));
        cases.Add(new("note", "速记：默认标题剥离 Markdown 记号", TitlePrefix));
        cases.Add(new("note", "速记：列表行摘要", Snippet));
        cases.Add(new("note", "速记：附件冗余清理（孤儿夹 / 没引用的图）", AttachmentGarbage));
        cases.Add(new("note", "速记：写速记带图片（复制进附件夹并改写正文）", WriteWithImages));
        cases.Add(new("note", "速记：写速记追加模式（时间标题 / 指定目标）", AppendLog));
        cases.Add(new("note", "速记：读速记带摘要", ReadCoreSnippet));
        cases.Add(new("note", "速记：置顶状态走 ui.json", TopmostPref));
        cases.Add(new("note", "速记：记住上次查看的分类（ui.json）", CategoryPref));
        cases.Add(new("note", "速记：动作单元的列 / 取 / 改 / 删", ListResolveEdit));
        cases.Add(new("note", "速记：追加到表格末尾不插空行", AppendTableTail));
        cases.Add(new("note", "速记：按标题「速记」记表格（建 → 追加 → 追加）", AppendRowLog));
        cases.Add(new("note", "速记：批量动作对象（右键一条 / 整组）", BatchTargets));
        cases.Add(new("note", "速记：批量移动分类与删除", BatchMoveAndDelete));
        cases.Add(new("note", "速记：打开速记的前台判定", ToggleFront));
        cases.Add(new("note", "速记：预览双击不再跳回源码", PreviewDoubleClickRemoved));
        cases.Add(new("note", "速记：保存按钮的脏标记状态机", SaveStateMachine));
    }

    private static void SaveAndParse()
    {
        WithRepo((repo, root) =>
        {
            var entry = new NoteEntry
            {
                Title = "第一条",
                Category = "收集箱",
                Body = "# 标题\n\n正文",
                Mtime = new DateTime(2026, 11, 20, 10, 30, 0),
            };
            string path = repo.Save(entry, null);

            Check.True(path.EndsWith(NoteRepository.Extension, StringComparison.Ordinal), "落盘是 .md：" + path);
            Check.True(Directory.Exists(Path.Combine(root, "收集箱")), "分类 = 一级子目录");
            Check.True(Regex.IsMatch(Path.GetFileName(path), @"^\d{4}-\d{2}-\d{2} 第一条\.md$"),
                "文件名 = 创建日 + 标题 + .md：" + Path.GetFileName(path));
            Check.Equal("# 标题\n\n正文", File.ReadAllText(path), "正文一字不差（UTF-8 无 BOM）");
            Check.Equal(new DateTime(2026, 11, 20, 10, 30, 0), File.GetLastWriteTime(path), "修改时间用传入的 Mtime");

            NoteEntry? loaded = repo.Load(path);
            Check.True(loaded != null, "Load 能读回来");
            Check.Equal("第一条", loaded?.Title, "标题从文件名解析");
            Check.Equal("收集箱", loaded?.Category, "分类从目录解析");

            Check.Equal("冒烟", NoteRepository.ParseTitleFromFileName("2026-11-22 冒烟.md"), "剥掉日期前缀");
            Check.Equal("", NoteRepository.ParseTitleFromFileName("2026-11-22_101010.md"), "无标题形式返回空");
            Check.Equal(1, repo.CountNotes("收集箱"), "分类计数只数 .md");
        });
    }

    private static void CollisionAndRename()
    {
        WithRepo((repo, root) =>
        {
            var first = new NoteEntry { Title = "重名", Category = "默认分类", Body = "A", Mtime = DateTime.Now };
            string pathA = repo.Save(first, null);

            var second = new NoteEntry { Title = "重名", Category = "默认分类", Body = "B", Mtime = DateTime.Now };
            string pathB = repo.Save(second, null);
            Check.True(pathB != pathA, "同名同日不覆盖：" + Path.GetFileName(pathB));
            Check.True(Path.GetFileName(pathB).Contains(" (2).md"), "第二份加 (2) 后缀：" + Path.GetFileName(pathB));
            Check.Equal("A", File.ReadAllText(pathA), "第一份内容没被动");

            // 改标题：日期前缀沿用旧文件名里的创建日，旧文件删除
            var renamed = new NoteEntry
            {
                Path = pathA,
                Title = "改过的名字",
                Category = "默认分类",
                Body = "A2",
                Mtime = DateTime.Now,
            };
            string pathC = repo.Save(renamed, pathA);
            Check.True(Path.GetFileName(pathC).EndsWith("改过的名字.md", StringComparison.Ordinal),
                "新文件名带新标题：" + Path.GetFileName(pathC));
            Check.Equal(Path.GetFileName(pathA)[..10], Path.GetFileName(pathC)[..10], "创建日前缀保持不变");
            Check.False(File.Exists(pathA), "旧文件已删除");
            Check.Equal("A2", File.ReadAllText(pathC), "正文写进新文件");

            // 空标题 → 时间戳文件名
            var blank = new NoteEntry { Title = "", Category = "默认分类", Body = "无标题", Mtime = DateTime.Now };
            string pathD = repo.Save(blank, null);
            Check.True(Regex.IsMatch(Path.GetFileName(pathD), @"^\d{4}-\d{2}-\d{2}_\d{6}\.md$"),
                "空标题用时间戳：" + Path.GetFileName(pathD));
            Check.Equal("", NoteRepository.ParseTitleFromFileName(Path.GetFileName(pathD)), "时间戳文件名没有标题");
        });
    }

    private static void Search()
    {
        WithRepo((repo, root) =>
        {
            repo.Save(new NoteEntry
            {
                Title = "会议记录", Category = "收集箱", Body = "讨论了 Markdown 迁移",
                Mtime = new DateTime(2026, 11, 20, 9, 0, 0),
            }, null);
            repo.Save(new NoteEntry
            {
                Title = "购物清单", Category = "收集箱", Body = "- 牛奶\n- 面包",
                Mtime = new DateTime(2026, 11, 21, 9, 0, 0),
            }, null);

            Check.Equal(2, repo.List(null, null).Count, "全部分类共两条");
            Check.Equal(1, repo.List(null, "购物").Count, "按标题命中");
            Check.Equal(1, repo.List(null, "牛奶").Count, "标题不命中时扫正文");
            Check.Equal(0, repo.List(null, "不存在的词").Count, "搜不到就是空");

            var all = repo.List(null, null);
            Check.Equal("购物清单", all[0].Title, "按修改时间倒序（最新在前）");
            Check.Equal("", all[0].Body, "列表只带标题 + mtime，不预读正文");
        });
    }

    private static void Migration()
    {
        WithRepo((repo, root) =>
        {
            string cat = Path.Combine(root, "默认分类");
            Directory.CreateDirectory(cat);
            string legacy = Path.Combine(cat, "2026-01-02 旧笔记.txt");
            File.WriteAllText(legacy, "# 旧\n\n正文", new UTF8Encoding(false));

            int failed = repo.MigrateTxtToMd();
            Check.Equal(0, failed, "没被占用时全部改名成功");

            string target = Path.Combine(cat, "2026-01-02 旧笔记.md");
            Check.True(File.Exists(target), "改名成 .md：" + Path.GetFileName(target));
            Check.False(File.Exists(legacy), "旧 .txt 不在了");
            Check.Equal("# 旧\n\n正文", File.ReadAllText(target), "内容一个字都不动");
            Check.Equal("旧笔记", repo.Load(target)?.Title, "标题仍从文件名解析");

            Check.Equal(0, repo.MigrateTxtToMd(), "再跑一次是空操作");
            Check.Equal(1, repo.List(null, null).Count, "迁移后列表能看到它");

            // 目标已存在：两份都要留着，不能覆盖
            File.WriteAllText(Path.Combine(cat, "撞名.txt"), "旧内容", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(cat, "撞名.md"), "新内容", new UTF8Encoding(false));
            repo.MigrateTxtToMd();
            Check.Equal("新内容", File.ReadAllText(Path.Combine(cat, "撞名.md")), "已有 .md 不被覆盖");
            Check.Equal("旧内容", File.ReadAllText(Path.Combine(cat, "撞名 (2).md")), "迁移过来的一份加 (2)");

            // .迁移备份 这类点前缀目录不碰
            string backup = Path.Combine(root, ".迁移备份");
            Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup, "留着.txt"), "备份", new UTF8Encoding(false));
            repo.MigrateTxtToMd();
            Check.True(File.Exists(Path.Combine(backup, "留着.txt")), "点前缀目录里的 .txt 不动");
        });
    }

    private static void LegacyDefaultCategoryRename()
    {
        WithRepo((repo, root) =>
        {
            string legacy = Path.Combine(root, "未分类");
            Directory.CreateDirectory(legacy);
            string note = Path.Combine(legacy, "2026-01-02 旧笔记.md");
            File.WriteAllText(note, "# 旧\n\n正文", new UTF8Encoding(false));
            string attach = Path.Combine(legacy, "2026-01-02 旧笔记.files");
            Directory.CreateDirectory(attach);
            File.WriteAllText(Path.Combine(attach, "a.png"), "x");

            repo.MigrateLegacyDefaultCategory();
            Check.False(Directory.Exists(legacy), "旧目录「未分类」已搬走");
            Check.True(File.Exists(Path.Combine(root, "默认分类", "2026-01-02 旧笔记.md")), "笔记跟着进「默认分类」");
            Check.True(File.Exists(Path.Combine(root, "默认分类", "2026-01-02 旧笔记.files", "a.png")), "附件夹一起搬");
            Check.Equal("旧笔记", repo.Load(Path.Combine(root, "默认分类", "2026-01-02 旧笔记.md"))?.Title, "标题不变");
            Check.Equal(1, repo.List("默认分类", null).Count, "默认分类能看到它");

            repo.MigrateLegacyDefaultCategory();
            Check.Equal(1, repo.List("默认分类", null).Count, "再跑一次是空操作");
        });
    }

    private static void TitlePrefix()
    {
        Check.Equal("标题", NoteActions.StripMarkdownPrefix("# 标题"), "# 标题");
        Check.Equal("标题", NoteActions.StripMarkdownPrefix("###### 标题"), "六级标题");
        Check.Equal("条目", NoteActions.StripMarkdownPrefix("- 条目"), "- 条目");
        Check.Equal("条目", NoteActions.StripMarkdownPrefix("1. 条目"), "1. 条目");
        Check.Equal("条目", NoteActions.StripMarkdownPrefix("12) 条目"), "12) 条目");
        Check.Equal("待办", NoteActions.StripMarkdownPrefix("- [ ] 待办"), "待办项");
        Check.Equal("已完成", NoteActions.StripMarkdownPrefix("- [x] 已完成"), "勾上的待办");
        Check.Equal("引用", NoteActions.StripMarkdownPrefix("> 引用"), "引用");
        Check.Equal("嵌套", NoteActions.StripMarkdownPrefix("> - 嵌套"), "引用里的列表项");
        Check.Equal("-5 度", NoteActions.StripMarkdownPrefix("-5 度"), "负号不是列表记号");
        Check.Equal("1.5 倍", NoteActions.StripMarkdownPrefix("1.5 倍"), "小数点不是有序列表");
        Check.Equal("普通一行", NoteActions.StripMarkdownPrefix("普通一行"), "没有记号原样返回");
        Check.Equal("#", NoteActions.StripMarkdownPrefix("#"), "全是记号时退回原行");

        Check.Equal("标题", NoteActions.FirstLine("\n# 标题\n正文"), "空行后取第一行有效内容");
        Check.Equal("待办", NoteActions.FirstLine("- [ ] 待办\n详情"), "第一行剥记号后当标题");
        Check.Equal(new string('长', 40), NoteActions.FirstLine(new string('长', 60)), "超长标题截到 40 字");
    }

    // —— 工具 ——

    private static void Snippet()
    {
        WithRepo((repo, root) =>
        {
            string path = repo.Save(new NoteEntry
            {
                Title = "标题",
                Category = "默认分类",
                Body = "# 标题\n\n第一段 **重点** 与 [链接](https://example.com)\n",
                Mtime = DateTime.Now,
            }, null);
            Check.Equal("第一段 重点 与 链接", repo.Snippet(path), "跳过与文件名重复的标题行，去掉行内记号");

            string bullet = repo.Save(new NoteEntry
            {
                Title = "二",
                Category = "默认分类",
                Body = "- 只有一个列表项\n",
                Mtime = DateTime.Now,
            }, null);
            Check.Equal("只有一个列表项", repo.Snippet(bullet), "列表记号去掉");

            string longLine = repo.Save(new NoteEntry
            {
                Title = "三",
                Category = "默认分类",
                Body = new string('长', 120),
                Mtime = DateTime.Now,
            }, null);
            Check.Equal(60, repo.Snippet(longLine).Length, "超长摘要截到 60 字");
        });
    }

    private static void AttachmentGarbage()
    {
        WithRepo((repo, root) =>
        {
            string notes = repo.Save(new NoteEntry
            {
                Title = "带图",
                Category = "默认分类",
                Body = "![a](<带图.files/a.png>)\n",
                Mtime = DateTime.Now,
            }, null);

            string dir = NoteRepository.AttachmentsDirFor(notes);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.png"), "x");      // 正文引用过 → 留
            File.WriteAllText(Path.Combine(dir, "b.png"), "y");      // 没引用 → 搬
            File.WriteAllText(Path.Combine(dir, "说明.txt"), "z");    // 非图片 → 不动

            // 没有同名速记的附件夹（相当于在资源管理器里把 .md 删了）
            string orphan = Path.Combine(Path.GetDirectoryName(notes)!, "已经删掉的笔记.files");
            Directory.CreateDirectory(orphan);
            File.WriteAllText(Path.Combine(orphan, "c.png"), "w");

            // 未保存笔记的草稿夹：另有 7 天清理，这里不许碰
            string draft = Path.Combine(root, ".draft-20260101-000000.files");
            Directory.CreateDirectory(draft);

            string trash = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!, "trash");
            try
            {
                var (abortedFolders, abortedFiles) = repo.CollectAttachmentGarbage(() => true);
                Check.Equal(0, abortedFolders + abortedFiles, "中止回调为真时什么都不搬");
                Check.True(Directory.Exists(orphan), "中止时孤儿附件夹还在");
                Check.True(File.Exists(Path.Combine(dir, "b.png")), "中止时未引用图片还在");

                var (folders, files) = repo.CollectAttachmentGarbage();
                Check.Equal(1, folders, "没有同名速记的附件夹搬走一个");
                Check.Equal(1, files, "正文里没引用的图片搬走一张");
                Check.True(File.Exists(Path.Combine(dir, "a.png")), "正文引用过的图留着");
                Check.False(File.Exists(Path.Combine(dir, "b.png")), "没引用的图搬走了");
                Check.True(File.Exists(Path.Combine(dir, "说明.txt")), "非图片文件一概不动");
                Check.False(Directory.Exists(orphan), "孤儿附件夹搬走了");
                Check.True(Directory.Exists(draft), "草稿附件夹不碰");
                Check.True(Directory.Exists(trash), "都搬进数据根同级的 trash（只搬不删）");
            }
            finally
            {
                try { if (Directory.Exists(trash)) Directory.Delete(trash, recursive: true); } catch { }
            }
        });
    }

    private static void TopmostPref()
    {
        var cfg = new AppConfig { QuickNoteTopmost = true };
        Check.True(ConfigBundle.ToUi(cfg).QuickNoteTopmost, "置顶状态写进 ui.json（ToUi 带着它）");
        Check.True(cfg.QuickNoteTopmost && !new AppConfig().QuickNoteTopmost, "默认不置顶，勾过才置顶");
    }

    private static void CategoryPref()
    {
        var cfg = new AppConfig { QuickNoteCategory = "工作" };
        Check.Equal("工作", ConfigBundle.ToUi(cfg).QuickNoteCategory, "上次分类写进 ui.json（ToUi 带着它）");
        Check.Equal("", new AppConfig().QuickNoteCategory, "默认（第一次打开）是空 = 全部");
        Check.Equal("", new UiStateFile().QuickNoteCategory, "ui.json 缺字段时为空 = 落到全部");
    }

    /// <summary>「写速记」带图片：复制进 <c>&lt;笔记名&gt;.files/</c>，正文里的运行期路径换成相对链接。</summary>
    private static void WriteWithImages()
    {
        WithRepo((repo, root) =>
        {
            string sourceDir = Path.Combine(Path.GetTempPath(), "ltools-selftest",
                "shots-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(sourceDir);
            string shot = Path.Combine(sourceDir, "shot.png");
            File.WriteAllText(shot, "png-bytes");

            try
            {
                var result = NoteActions.Write(new NoteWriteRequest
                {
                    Body = "看这张图：\n\n![](" + shot + ")\n",
                    Title = "带图速记",
                    Category = "收集箱",
                    Images = new[] { shot },
                }, root);

                string attachments = NoteRepository.AttachmentsDirFor(result.File);
                string copied = Path.Combine(attachments, "shot.png");
                string link = NoteRepository.AttachmentLink(copied);

                Check.True(File.Exists(copied), "图片复制进了 <笔记名>.files/");
                Check.Equal(Path.GetDirectoryName(result.File), Path.GetDirectoryName(attachments),
                    "附件夹和笔记同目录");

                string body = File.ReadAllText(result.File);
                Check.Contains(body, link, "正文里的原路径换成了相对链接");
                Check.NotContains(body, shot, "不再留着那个运行期路径（否则清缓存就断链）");
                Check.Equal("带图速记", result.Title, "标题照填");

                // 另一条笔记带同一张图：各存一份（附件夹跟着笔记走）
                var second = NoteActions.Write(new NoteWriteRequest
                {
                    Body = "另一条",
                    Title = "带图速记二",
                    Category = "收集箱",
                    Images = new[] { shot },
                }, root);
                Check.True(File.Exists(Path.Combine(NoteRepository.AttachmentsDirFor(second.File), "shot.png")),
                    "第二条速记也有自己的 shot.png");

                // 正文里没写这个路径：补一行图片，别静默丢掉
                var third = NoteActions.Write(new NoteWriteRequest
                {
                    Body = "只在末尾",
                    Title = "补在末尾",
                    Category = "收集箱",
                    Images = new[] { shot },
                }, root);
                string thirdLink = NoteRepository.AttachmentLink(
                    Path.Combine(NoteRepository.AttachmentsDirFor(third.File), "shot.png"));
                Check.Contains(File.ReadAllText(third.File), "![shot](" + thirdLink + ")",
                    "正文没提到就补在末尾");

                // 源文件不存在：明确报错（用户给了图却悄悄丢掉更难查）
                Check.Throws<ActionException>(() => NoteActions.Write(new NoteWriteRequest
                {
                    Body = "x",
                    Title = "缺图",
                    Images = new[] { Path.Combine(sourceDir, "nope.png") },
                }, root), "图片不存在时报前置条件错误");
            }
            finally
            {
                try { Directory.Delete(sourceDir, recursive: true); } catch { }
            }
        });
    }

    /// <summary>「写速记」追加：默认接同分类最近一条，<c>stamp</c> 决定要不要时间标题行。</summary>
    private static void AppendLog()
    {
        WithRepo((repo, root) =>
        {
            var first = NoteActions.Write(new NoteWriteRequest
            {
                Body = "# 工作日志\n\n第一条",
                Title = "工作日志",
                Category = "日志",
            }, root);

            var appended = NoteActions.Write(new NoteWriteRequest
            {
                Body = "第二条",
                Category = "日志",
                Append = true,
                Stamp = true,
            }, root);

            Check.Equal(first.File, appended.File, "追加到同分类最近一条，不新建文件");
            Check.Equal("工作日志", appended.Title, "沿用目标速记的标题");

            string body = File.ReadAllText(appended.File);
            Check.Contains(body, "第一条", "旧内容还在");
            Check.Contains(body, "第二条", "新内容接上了");
            Check.True(Regex.IsMatch(body, @"## \d{4}-\d{2}-\d{2} \d{2}:\d{2}\r?\n\r?\n第二条"),
                "时间标题行写在追加内容前面：" + body);
            Check.True(body.EndsWith("\n", StringComparison.Ordinal), "结尾留一个换行");

            var noStamp = NoteActions.Write(new NoteWriteRequest
            {
                Body = "第三条",
                Category = "日志",
                Append = true,
                Stamp = false,
            }, root);
            Check.Equal(first.File, noStamp.File, "关掉时间标题仍是同一条");
            Check.Equal(1, Regex.Matches(File.ReadAllText(noStamp.File), @"\n## \d").Count,
                "只有第一次那条时间标题（第二次关掉了）");

            var byPath = NoteActions.Write(new NoteWriteRequest
            {
                Body = "按路径追加",
                Append = true,
                Stamp = false,
                Target = first.File,
            }, root);
            Check.Equal(first.File, byPath.File, "按 target 追到指定文件（分类留空也行）");
            Check.Contains(File.ReadAllText(first.File), "按路径追加", "指到的那条真的多了内容");

            Check.Throws<ActionException>(() => NoteActions.Write(new NoteWriteRequest
            {
                Body = "x",
                Append = true,
                Target = Path.Combine(root, "没有这个.md"),
            }, root), "追加目标不存在时报未找到（别偷偷新建把日志写丢）");

            var fresh = NoteActions.Write(new NoteWriteRequest
            {
                Body = "第一次",
                Category = "新分类",
                Append = true,
            }, root);
            Check.Equal("第一次", fresh.Title, "该分类还没有速记时照新建（标题取正文第一行）");
            Check.Contains(File.ReadAllText(fresh.File), "第一次", "新建出来的内容正常");

            // 没有标题的旧笔记（文件名只有日期时间）：追加不该给它改名
            string untitled = repo.Save(new NoteEntry
            {
                Title = "",
                Category = "日志",
                Body = "旧内容\n",
                Mtime = DateTime.Now,
            }, null);
            var appendedUntitled = NoteActions.Write(new NoteWriteRequest
            {
                Body = "新内容",
                Append = true,
                Target = untitled,
                Stamp = false,
            }, root);
            Check.Equal(untitled, appendedUntitled.File, "追加到没有标题的速记也不改名");
            Check.Contains(File.ReadAllText(untitled), "新内容", "内容照样接上");
            Check.Equal(2, repo.CountNotes("日志"), "日志分类还是两条（改名会多出一条）");
        });
    }

    /// <summary>「读速记」除了正文也给摘要（与列表同一行），并暴露成 <c>.snippet</c>。</summary>
    private static void ReadCoreSnippet()
    {
        WithRepo((repo, root) =>
        {
            repo.Save(new NoteEntry
            {
                Title = "读书笔记",
                Category = "收集箱",
                Body = "# 读书笔记\n\n今天读了 **第一章**，很有意思\n",
                Mtime = DateTime.Now,
            }, null);

            var hit = NoteActions.ReadCore("收集箱", "", root);
            Check.True(hit.Flag == true, "按分类能读到");
            Check.Equal("读书笔记", hit.Title, "标题");
            Check.Contains(hit.Text, "第一章", "正文是 Markdown 源码");
            Check.Equal("今天读了 第一章，很有意思", hit.Snippet,
                "摘要 = 列表那一行（跳过与标题重复的 # 行、去掉 ** 记号）");
            Check.Equal("今天读了 第一章，很有意思", hit.Property("snippet"), "${速记.snippet} 取得到摘要");
            Check.Equal(1d, hit.Number ?? 0, "count = 1");

            var miss = NoteActions.ReadCore("收集箱", "不存在的关键词", root);
            Check.False(miss.Flag == true, "没匹配到 = found false（不是错误）");
            Check.Equal(0d, miss.Number ?? 0, "count = 0");
            Check.Equal("", miss.Snippet, "没匹配时摘要是空的");
        });
    }

    /// <summary>动作单元的「列出 / 取 / 改标题分类 / 替换正文 / 删」走同一份数据层。</summary>
    private static void ListResolveEdit()
    {
        WithRepo((repo, root) =>
        {
            string path = repo.Save(new NoteEntry
            {
                Title = "原稿",
                Category = "收集箱",
                Body = "旧正文",
                Mtime = new DateTime(2026, 11, 20, 9, 0, 0),
            }, null);

            // 给它一个附件夹，正文里按相对路径引用（改名后要一起搬）。
            string oldDir = NoteRepository.AttachmentsDirFor(path);
            Directory.CreateDirectory(oldDir);
            File.WriteAllText(Path.Combine(oldDir, "x.png"), "png");
            string oldStem = Path.GetFileNameWithoutExtension(path);
            repo.WriteExisting(path, "![x](" + oldStem + ".files/x.png)", DateTime.Now);

            var rows = NoteActions.ListNotes("收集箱", "", 10, root);
            Check.Equal(1, rows.Count, "按分类列出 1 条");
            Check.Equal("原稿", rows[0].Entry.Title, "列表带标题");

            NoteEntry? byTitle = NoteActions.Resolve("原稿", "", root);
            Check.Equal(path, byTitle?.Path, "按标题解析到同一文件");
            Check.True(NoteActions.Resolve("不存在的速记", "", root) == null, "找不到返回 null");

            string outside = Path.Combine(Path.GetTempPath(),
                "ltools-note-outside-" + Guid.NewGuid().ToString("N")[..8] + ".md");
            File.WriteAllText(outside, "不是速记");
            try
            {
                Check.True(NoteActions.Resolve(outside, "", root) == null,
                    "绝对路径只能落在速记目录里（别让改 / 删越界）");
            }
            finally
            {
                try { File.Delete(outside); } catch { /* 临时文件 */ }
            }

            VarValue moved = NoteActions.Move(path, "改名后", "归档", root);
            Check.Equal("改名后", moved.Title, "改标题");
            Check.True(moved.File != null && moved.File.Contains(Path.Combine("归档", "")), "换分类 = 换目录");
            Check.False(File.Exists(path), "旧文件已删（不是留两份）");
            Check.True(!Directory.Exists(oldDir), "旧附件夹已搬走");

            string newPath = moved.File!;
            string newDir = NoteRepository.AttachmentsDirFor(newPath);
            Check.True(Directory.Exists(newDir), "附件夹跟着改名");
            string newStem = Path.GetFileNameWithoutExtension(newPath);
            Check.Equal("![x](" + newStem + ".files/x.png)", File.ReadAllText(newPath),
                "正文里的附件相对链接一起改");

            VarValue replaced = NoteActions.Replace("改名后", "新正文", root);
            Check.Equal(newPath, replaced.File, "替换不改文件名");
            Check.Equal("新正文", File.ReadAllText(newPath), "正文整篇覆盖");
            Check.Equal(1, NoteActions.ListNotes("", "新正文", 0, root).Count, "按正文关键字能列出来");

            Check.Throws<ArgumentException>(() => repo.Save(new NoteEntry
            {
                Title = "坏分类",
                Category = "***",
                Body = "x",
                Mtime = DateTime.Now,
            }, null), "分类名清洗后为空不能落盘（否则文件落在速记根目录，列表看不到）");
            Check.Throws<ActionException>(() => NoteActions.Move("改名后", "", "***", root),
                "改分类时分类名无效要报错");
            Check.Throws<ActionException>(() => NoteActions.Move("改名后", "", @"..\逃出去", root),
                "分类不能带目录分隔符（别写到速记目录外面）");

            VarValue deleted = NoteActions.Delete("改名后", root);
            Check.True(deleted.Flag == true, "删除返回成功");
            Check.False(File.Exists(newPath), "删除后文件不在");
            Check.False(Directory.Exists(newDir), "删除连带附件夹");
            Check.True(NoteActions.Resolve("改名后", "", root) == null, "删完按标题找不到");
        });
    }

    /// <summary>
    /// 追加到表格末尾：旧正文以表格收尾、新内容又是表格行时不插空行（空行会把表断成两截），
    /// 表头只有一份、正文其它内容一字不动；普通正文仍按老行为空一行分段。
    /// </summary>
    private static void AppendTableTail()
    {
        const string prose = "把所选文本按表格记入同一篇速记。\n\n说明：每次运行一行。\n\n";
        const string header = "| 时间 | 内容 |\n| --- | --- |\n";
        const string first = prose + header + "| 09:00:00 | 甲 |\n";
        var now = new DateTime(2026, 12, 13, 9, 1, 0);

        string one = NoteActions.ComposeAppend(first, "| 09:01:00 | 乙 |", false, now);
        Check.True(one.StartsWith(first.TrimEnd(), StringComparison.Ordinal), "表格追加：旧正文一字不动（仍是前缀）");
        Check.Contains(one, "| 09:00:00 | 甲 |\n| 09:01:00 | 乙 |\n", "新行紧跟表尾，中间没有空行");
        Check.False(one.Contains("| 甲 |\n\n", StringComparison.Ordinal), "旧行后面没多出空行");
        Check.Equal(1, CountOccurrences(one, "| 时间 | 内容 |"), "表头只有一份");

        string two = NoteActions.ComposeAppend(one, "| 09:02:00 | 丙 |", false, now);
        Check.Contains(two, "| 09:01:00 | 乙 |\n| 09:02:00 | 丙 |\n", "第二次追加仍接在同一张表里");
        Check.Equal(1, CountOccurrences(two, "| 时间 | 内容 |"), "第二次追加不再补表头");

        // 边界：正文为空 → 不加空行
        Check.Equal("内容\n", NoteActions.ComposeAppend("", "内容", false, now), "空正文追加：不加空行");

        // 边界：正文末尾有多余空行 → 仍按表格收尾
        string padded = NoteActions.ComposeAppend(first + "\n\n\n", "| 09:03:00 | 丁 |", false, now);
        Check.Contains(padded, "| 甲 |\n| 09:03:00 | 丁 |\n", "末尾多余空行不影响表格续行");

        // 边界：正文末尾是分隔行（表头刚写完，还没有数据行）
        string headOnly = NoteActions.ComposeAppend(prose + header, "| 09:04:00 | 戊 |", false, now);
        Check.Contains(headOnly, "| --- | --- |\n| 09:04:00 | 戊 |\n", "末尾是分隔行时也接在表里");

        // 边界：只有一行竖线内容（没有分隔行）不算表格 → 照老行为空一行
        string notTable = NoteActions.ComposeAppend("说明\n| 只是一行 |\n", "| 09:05:00 | 己 |", false, now);
        Check.Contains(notTable, "| 只是一行 |\n\n| 09:05:00 | 己 |", "没有分隔行的竖线行不按表格续行");

        // 普通正文：仍空一行分段（别把普通追加也改了）
        Check.Equal("第一段\n\n第二段\n", NoteActions.ComposeAppend("第一段\n", "第二段", false, now),
            "非表格正文仍空一行分段");

        // 带时间标题时插不进表格：仍空行 + 标题（表格在标题前结束）
        string stamped = NoteActions.ComposeAppend(first, "| 09:06:00 | 庚 |", true, now);
        Check.Contains(stamped, "| 甲 |\n\n## 2026-12-13 09:01\n\n| 09:06:00 | 庚 |\n",
            "带时间标题时不续行");
    }

    /// <summary>
    /// 脚本口径：按标题「速记」找目标（同 <c>ltools.note</c> 的 get 操作），找不到就建一篇「表头 + 第一行」，
    /// 找到就只追加数据行。连跑三次后应该只有一张表、一份表头、行与行之间没有空行。
    /// </summary>
    private static void AppendRowLog()
    {
        WithRepo((repo, root) =>
        {
            const string header = "| 时间 | 内容 |\n| --- | --- |\n";
            string[] rows =
            {
                "| 09:00:00 | 甲 |",
                "| 09:01:00 | 乙 |",
                "| 09:02:00 | 丙 |",
            };

            foreach (string row in rows)
            {
                // 「按标题找目标」= ltools.note 的 get 操作：找不到 found = false（不是错误）
                NoteEntry? target = NoteActions.Resolve(repo, "速记", "", root);
                if (target == null)
                {
                    NoteActions.Write(new NoteWriteRequest
                    {
                        Body = header + row + "\n",
                        Title = "速记",
                        Category = NoteRepository.DefaultCategory,
                        Append = false,
                        Stamp = false,
                    }, root);
                    continue;
                }

                NoteActions.Write(new NoteWriteRequest
                {
                    Body = ScriptAddRow(target.Body, row, header),
                    Append = true,
                    Target = target.Path,
                    Stamp = false,
                }, root);
            }

            NoteEntry? entry = NoteActions.Resolve(repo, "速记", "", root)
                ?? throw new InvalidOperationException("三次运行后按标题找不到「速记」");
            string text = File.ReadAllText(entry.Path);

            Check.Equal(header + rows[0] + "\n" + rows[1] + "\n" + rows[2] + "\n", text,
                "三次运行后正文 = 一份表头 + 三行连续的数据行（其它内容一字不差）");
            Check.Equal(1, CountOccurrences(text, "| 时间 | 内容 |"), "表头只有一份（没有第二次补表头）");
            Check.False(text.Contains("| 甲 |\n\n", StringComparison.Ordinal), "行与行之间没有空行");
            Check.Equal(1, repo.CountNotes(NoteRepository.DefaultCategory), "只有一篇「速记」，没有多出文件");
            Check.Equal("速记", entry.Title, "标题仍是「速记」");
        });
    }

    /// <summary>
    /// 脚本里「追加一行」的正文：正文以表格收尾就只给这一行，否则补一份表头
    /// （表头补了也不会重复：下一次正文已是表格收尾）。
    /// </summary>
    private static string ScriptAddRow(string body, string row, string header)
        => ScriptEndsWithTable(body) ? row : header + row;

    /// <summary>与脚本里的判定同构：末尾连续一段竖线行至少两行，且第二行是分隔行。</summary>
    private static bool ScriptEndsWithTable(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        int end = lines.Length - 1;
        while (end >= 0 && lines[end].Trim().Length == 0) end--;
        int start = end;
        while (start >= 0 && lines[start].TrimStart().StartsWith('|')) start--;
        start++;
        return end - start + 1 >= 2 && ScriptIsDelimiterRow(lines[start + 1]);
    }

    private static bool ScriptIsDelimiterRow(string line)
    {
        line = line.Trim();
        if (line.Length < 3 || line[0] != '|' || line[^1] != '|' || line.IndexOf('-') < 0) return false;
        foreach (char c in line)
            if (c is not ('|' or '-' or ':' or ' ' or '\t')) return false;
        return true;
    }

    private static int CountOccurrences(string text, string part)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0) { count++; at += part.Length; }
        return count;
    }

    /// <summary>
    /// 右键批量：点在已选中的行上动整组；点在没选中的行上只动它；键盘菜单动已选。
    /// </summary>
    private static void BatchTargets()
    {
        string[] group = { @"速记\默认分类\a.md", @"速记\默认分类\b.md" };

        Check.Equal(2, NoteBatch.ResolveTargets(group, group[0]).Count, "右键点在已选行上 → 作用整组");
        Check.Equal(2, NoteBatch.ResolveTargets(group, null).Count, "键盘菜单（没有右键点）→ 作用已选");
        Check.Equal(2, NoteBatch.ResolveTargets(group, @"速记\默认分类\A.MD").Count,
            "路径比较忽略大小写（同一条算已选）");

        var single = NoteBatch.ResolveTargets(group, @"速记\默认分类\c.md");
        Check.Equal(1, single.Count, "右键点在没选中的行上 → 只作用这一条");
        Check.Equal("c.md", Path.GetFileName(single[0]), "作用的就是右键那一条");

        Check.Equal(0, NoteBatch.ResolveTargets(Array.Empty<string>(), null).Count,
            "没有选择、也没有右键点 → 什么也不作用");
        Check.Equal(1, NoteBatch.ResolveTargets(Array.Empty<string>(), group[0]).Count,
            "没有选择时右键一条 → 仍作用它");
    }

    /// <summary>批量移动分类与批量删除：走 <see cref="NoteActions"/> 的同一条写 / 删口径，附件夹一起搬 / 删。</summary>
    private static void BatchMoveAndDelete()
    {
        WithRepo((repo, root) =>
        {
            string a = repo.Save(new NoteEntry
            {
                Title = "甲", Category = "收集箱", Body = "甲正文", Mtime = DateTime.Now,
            }, null);
            string b = repo.Save(new NoteEntry
            {
                Title = "乙", Category = "收集箱", Body = "乙正文", Mtime = DateTime.Now,
            }, null);
            repo.Save(new NoteEntry
            {
                Title = "丙", Category = "收集箱", Body = "丙正文", Mtime = DateTime.Now,
            }, null);

            string attach = NoteRepository.AttachmentsDirFor(a);
            Directory.CreateDirectory(attach);
            File.WriteAllText(Path.Combine(attach, "a.png"), "png");
            repo.WriteExisting(a, "![a](<" + Path.GetFileNameWithoutExtension(a) + ".files/a.png>)",
                DateTime.Now);

            var movedA = NoteActions.Move(a, "", "归档", root);
            var movedB = NoteActions.Move(b, "", "归档", root);

            Check.Equal(2, repo.CountNotes("归档"), "两篇搬到目标分类");
            Check.Equal(1, repo.CountNotes("收集箱"), "原分类只剩没搬的那篇");
            Check.False(File.Exists(a), "甲的旧文件已删（不是留两份）");
            Check.False(File.Exists(b), "乙的旧文件已删");
            Check.Equal("归档", repo.Load(movedA.File!)?.Category, "甲的分类归属跟着目录变");
            Check.Equal("归档", repo.Load(movedB.File!)?.Category, "乙的分类归属跟着目录变");
            Check.True(File.Exists(Path.Combine(NoteRepository.AttachmentsDirFor(movedA.File!), "a.png")),
                "附件夹跟着搬到新分类");
            Check.False(Directory.Exists(attach), "旧附件夹已搬走");
            Check.Contains(File.ReadAllText(movedA.File!),
                Path.GetFileName(NoteRepository.AttachmentsDirFor(movedA.File!)),
                "正文里的附件相对链接改成新目录名");

            NoteActions.Delete(movedA.File!, root);
            NoteActions.Delete(movedB.File!, root);

            Check.Equal(0, repo.CountNotes("归档"), "两篇都删掉");
            Check.Equal(1, repo.CountNotes("收集箱"), "另一篇不受影响");
            Check.Equal(1, repo.List(null, null).Count, "全部分类只剩一篇");
            Check.False(File.Exists(movedA.File), "甲的文件不在了");
            Check.False(Directory.Exists(NoteRepository.AttachmentsDirFor(movedA.File!)),
                "删除连带附件夹");
        });
    }

    /// <summary>「打开速记」的前台判定：只认同一个前台窗口句柄，0 永远不算前台。</summary>
    private static void ToggleFront()
    {
        var hwnd = new IntPtr(0x1234);
        Check.True(WindowFront.IsForeground(hwnd, hwnd), "系统前台就是它 → 算在前台（触发时关闭）");
        Check.False(WindowFront.IsForeground(hwnd, new IntPtr(0x5678)),
            "前台是别的窗口 → 不在前台（被盖住 / 最小化 / 切走，触发时唤起）");
        Check.False(WindowFront.IsForeground(IntPtr.Zero, IntPtr.Zero), "窗口还没有句柄 → 不算前台");
    }

    /// <summary>
    /// 保存按钮与状态文案共用一个状态机（<see cref="NoteSaveState"/>）：逐条钉住三种状态下
    /// 按钮的样式、可点性与旁边那句文案；外部写入优先提示「磁盘已更新」。
    /// </summary>
    private static void SaveStateMachine()
    {
        var none = NoteSaveState.Status(false, false, false);
        Check.Equal(NoteSaveStatus.None, none, "新建还没输入：无保存状态");
        Check.Equal("", NoteSaveState.Text(none), "无状态：按钮旁不写字");
        Check.False(NoteSaveState.CanSave(none), "无状态：保存按钮不可点");
        Check.Equal("Btn", NoteSaveState.StyleKey(none), "无状态：次要按钮样式（不用主色抢眼）");

        var clean = NoteSaveState.Status(false, false, true);
        Check.Equal(NoteSaveStatus.Clean, clean, "保存后（清脏）：已保存");
        Check.Equal("已保存", NoteSaveState.Text(clean), "已保存：按钮旁写「已保存」");
        Check.False(NoteSaveState.CanSave(clean), "已保存：保存按钮不可点（没有死按钮）");
        Check.Equal("Btn", NoteSaveState.StyleKey(clean), "已保存：仍是次要按钮样式");

        var dirty = NoteSaveState.Status(true, false, true);
        Check.Equal(NoteSaveStatus.Dirty, dirty, "改过：未保存");
        Check.Equal("未保存", NoteSaveState.Text(dirty), "未保存：按钮旁写「未保存」");
        Check.True(NoteSaveState.CanSave(dirty), "未保存：保存按钮可点");
        Check.Equal("BtnPrimary", NoteSaveState.StyleKey(dirty), "未保存：主色实心按钮");
        Check.Equal("BtnPrimary", NoteSaveState.StyleKey(NoteSaveState.Status(true, false, false)),
            "新建后已输入：同样按主操作呈现");

        var stale = NoteSaveState.Status(true, true, true);
        Check.Equal(NoteSaveStatus.StaleOnDisk, stale, "有改动且磁盘被外部写过：磁盘已更新");
        Check.Equal("磁盘已更新", NoteSaveState.Text(stale), "外部写入：文案与「未保存」可区分");
        Check.True(NoteSaveState.CanSave(stale), "磁盘已更新仍有未保存改动：保存按钮可点");
        Check.Equal("BtnPrimary", NoteSaveState.StyleKey(stale), "磁盘已更新：仍是主色实心按钮");
    }

    /// <summary>预览里的双击已经交还给 RichTextBox 选词：窗口上不应再有跳回源码的处理器。</summary>
    private static void PreviewDoubleClickRemoved()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (string name in new[] { "PreviewBox_MouseDoubleClick", "TryJumpFromPreviewPoint", "JumpToLine" })
            Check.True(typeof(QuickNoteWindow).GetMethod(name, flags) == null,
                "速记预览不再挂「" + name + "」（双击交给文本选词）");
    }

    /// <summary>在临时数据根里跑一段，跑完整个删掉（速记是用户资产，自测不碰真实目录）。</summary>
    private static void WithRepo(Action<NoteRepository, string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "notes-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try { body(new NoteRepository(root), root); }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录，删不掉不影响断言 */ }
        }
    }
}
