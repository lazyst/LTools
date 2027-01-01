using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>动作组域：规范化、名称 / 复制规则、添加到场景与合并、解散 / 删除规划、引用清理、备份域与 .ltag 导出导入。</summary>
internal static class ActionGroupSuite
{
    private const string TestSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\">" +
        "<rect x=\"8\" y=\"8\" width=\"48\" height=\"48\" rx=\"10\" fill=\"#4D6BFE\"/>" +
        "<circle cx=\"32\" cy=\"32\" r=\"12\" fill=\"#FFFFFF\"/></svg>";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("actionGroups", "规范化：名称 trim / 重名编号 / Id 补齐 / 成员去重保序 / 空组保留", Normalize));
        cases.Add(new("actionGroups", "名称规则：空 / 超长 / 忽略大小写重名 / 复制副本命名", NameRules));
        cases.Add(new("actionGroups", "复制与引用清理：只摘动作引用、空组保留、悬空清理", CopyAndReferences));
        cases.Add(new("actionGroups", "场景联动：添加到场景（新建 / 同名并入 / 全重复 / 空组）", AddToScene));
        cases.Add(new("actionGroups", "场景联动：合并到面板分组（追加去重 / 保留目标 / 空组与全重复）", MergeIntoPanelGroup));
        cases.Add(new("actionGroups", "解散与删除规划：影响清单、条件文案、超过 8 条截断", DissolveAndDeletePlan));
        cases.Add(new("actionGroups", "写操作：新建校验 / 改名 / 说明 / 增删成员 / 排序 / 复制 / 解散", StoreOperations));
        cases.Add(new("actionGroups", "配置域：actiongroups.json 入库 / 8 域齐全判断 / 缺域列表", ConfigDomainFiles));
        cases.Add(new("actionGroups", "启动修复与引用索引：清悬空成员 + 引用位置含动作组", RepairAndReferenceIndex));
        cases.Add(new("actionGroups",
            "动作组包 .ltag：导出结构 / 排除敏感项 / 互斥与坏包拒绝 / 动态引用拒绝 / 往返重映射与同名副本",
            ExportImportRoundTrip));
        cases.Add(new("actionGroups", "动作组包 .ltag：失败整体回滚（动作入回收站、子动作 / 图标 / 内存 / 配置无残留）与批量汇总",
            ExportImportRollbackAndBatch));
    }

    private sealed record GroupFixture(
        string Anchor, string Archive, string IconSha, string IconRef,
        string Member1Id, string Member2Id, string DepId, string LocalId,
        string DynamicId, string MissingId, string SubAlphaId, string SubBetaId);

    private static GroupFixture BuildExportFixture(string root, string archive, string work)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(work);
        string anchor = Path.Combine(root, "LTools.json");

        IconFile icon = IconStore.Save(IconStore.PrepareImport(
            Encoding.UTF8.GetBytes(TestSvg), "rocket.svg"));
        string iconRef = IconStore.ReferenceOf(icon.Sha16);

        string betaFiles = Path.Combine(work, "beta-files");
        Directory.CreateDirectory(betaFiles);
        File.WriteAllText(Path.Combine(betaFiles, "b.txt"), "beta");
        string alphaFiles = Path.Combine(work, "alpha-files");
        Directory.CreateDirectory(alphaFiles);
        File.WriteAllText(Path.Combine(alphaFiles, "a.txt"), "alpha");

        const string subAlphaId = "sub-alpha-0001";
        const string subBetaId = "sub-beta-0001";
        var beta = new SubActionDef { Id = subBetaId, Name = "公共乙" };
        beta.Steps.Add(Step.Of("flow.set").WithText("name", "b").WithText("value", "1"));
        SubActionStore.Save(beta, createNew: true, sourceFilesDir: betaFiles);
        var alpha = new SubActionDef { Id = subAlphaId, Name = "公共甲" };
        alpha.Steps.Add(Step.Of("sub.run").WithText("subAction", subBetaId));
        SubActionStore.Save(alpha, createNew: true, sourceFilesDir: alphaFiles);

        const string member1Id = "act-member-000000000001";
        const string member2Id = "act-member-000000000002";
        const string depId = "act-dep-00000000000001";
        const string localId = "act-local-000000000001";
        const string dynamicId = "act-dynamic-0000000001";
        const string missingId = "act-missing-0000000001";

        var member1Program = new ActionProgram { Id = member1Id, Name = "成员甲", Icon = iconRef };
        member1Program.Steps.Add(Step.Of("run.start").WithText("action", "成员乙"));
        member1Program.Steps.Add(Step.Of("sub.run").WithText("subAction", subAlphaId));
        member1Program.Steps.Add(Step.Of("file")
            .WithText("operation", "open").WithText("path", "${__resources}/tool.exe"));
        var member1 = new ActionDto { Id = member1Id, Name = "成员甲", Icon = iconRef, Program = member1Program };

        var member2Program = new ActionProgram { Id = member2Id, Name = "成员乙", Icon = "app" };
        member2Program.Steps.Add(Step.Of("run.start").WithText("action", depId));
        var member2 = new ActionDto { Id = member2Id, Name = "成员乙", Icon = "app", Program = member2Program };

        var depProgram = new ActionProgram { Id = depId, Name = "外部依赖", Icon = "app" };
        depProgram.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));
        var dep = new ActionDto { Id = depId, Name = "外部依赖", Icon = "app", Program = depProgram };

        var local = new ActionDto
        {
            Id = localId, Name = "本机独有", Icon = "app",
            Program = new ActionProgram { Id = localId, Name = "本机独有", Icon = "app" },
        };
        var dynamicProgram = new ActionProgram { Id = dynamicId, Name = "动态启动", Icon = "app" };
        dynamicProgram.Steps.Add(Step.Of("run.start").WithVar("action", "target"));
        var dynamicAction = new ActionDto { Id = dynamicId, Name = "动态启动", Icon = "app", Program = dynamicProgram };
        var missingProgram = new ActionProgram { Id = missingId, Name = "缺失启动", Icon = "app" };
        missingProgram.Steps.Add(Step.Of("run.start").WithText("action", "根本没有这个动作"));
        var missingAction = new ActionDto { Id = missingId, Name = "缺失启动", Icon = "app", Program = missingProgram };

        ActionStore.SaveAll(anchor, new[] { member1, member2, dep, local, dynamicAction, missingAction });

        string m1Files = ActionStore.FilesDir(anchor, member1Id);
        Directory.CreateDirectory(m1Files);
        File.WriteAllText(Path.Combine(m1Files, "helper.txt"), "hello");
        File.WriteAllText(Path.Combine(m1Files, "run.ps1"), "Write-Host 'hi'");
        string depFiles = ActionStore.FilesDir(anchor, depId);
        Directory.CreateDirectory(depFiles);
        File.WriteAllText(Path.Combine(depFiles, "dep.txt"), "dep");

        ActionGroupStore.Modify(anchor, file =>
        {
            file.Groups.Add(new ActionGroupDto
            {
                Id = "g-export", Name = "截图工具", Description = "日常截图演示",
                ActionIds = { member1Id, member2Id },
            });
            file.Groups.Add(new ActionGroupDto
            {
                Id = "g-dynamic", Name = "动态组", ActionIds = { dynamicId },
            });
            file.Groups.Add(new ActionGroupDto
            {
                Id = "g-missing", Name = "缺失组", ActionIds = { missingId },
            });
            file.Groups.Add(new ActionGroupDto { Id = "g-empty", Name = "空组" });
        });

        // 现场敏感文件 / 令牌：.ltag 绝不能把它们打进去。
        Directory.CreateDirectory(Path.Combine(root, "ai"));
        Directory.CreateDirectory(Path.Combine(root, "state"));
        Directory.CreateDirectory(Path.Combine(root, "resources"));
        File.WriteAllText(Path.Combine(root, "ai", "mcp.json"), "{\"token\":\"SECRET_TOKEN_AI\"}");
        File.WriteAllText(Path.Combine(root, "state", "worker.token"), "SECRET_WORKER_TOKEN");
        File.WriteAllText(Path.Combine(root, "resources", "secret.txt"), "SECRET_RESOURCE");

        ConfigStore.Initialize(anchor);
        BackupService.ExportActionGroupAt(anchor, "g-export", archive);
        return new GroupFixture(anchor, archive, icon.Sha16, iconRef,
            member1Id, member2Id, depId, localId, dynamicId, missingId, subAlphaId, subBetaId);
    }

    private static string ReadZipText(ZipArchive zip, string entryName)
    {
        ZipArchiveEntry entry = zip.GetEntry(entryName)
            ?? throw new InvalidDataException("缺少 entry：" + entryName);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string text)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void CopyZipExcluding(string source, string dest, Func<string, bool> skip)
    {
        using ZipArchive from = ZipFile.OpenRead(source);
        using ZipArchive to = ZipFile.Open(dest, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in from.Entries)
        {
            if (skip(entry.FullName)) continue;
            ZipArchiveEntry copy = to.CreateEntry(entry.FullName);
            using Stream input = entry.Open();
            using Stream output = copy.Open();
            input.CopyTo(output);
        }
    }

    private static void ExportImportRoundTrip()
    {
        string outer = Path.Combine(Path.GetTempPath(),
            "ltools-actiongroups-ltag-" + Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(outer, "src");
        string dst = Path.Combine(outer, "dst");
        string archive = Path.Combine(outer, "截图工具.ltag");
        try
        {
            GroupFixture fixture;
            string srcAnchor;
            string ltactPath = Path.Combine(outer, "single.ltact");
            string ltbakPath = Path.Combine(outer, "full.ltbak");

            using (AppPaths.UseDataRootForTests(src))
            using (SubActionStore.UseDirectoryForTests(Path.Combine(src, "subactions")))
            using (IconStore.UseDirectoryForTests(Path.Combine(src, "icons")))
            {
                SubActionStore.Invalidate();
                fixture = BuildExportFixture(src, archive, Path.Combine(outer, "src-work"));
                srcAnchor = fixture.Anchor;

                Check.True(File.Exists(archive), "导出文件已生成");
                BackupService.ActionGroupExportPlan plan =
                    BackupService.InspectActionGroupExportAt(srcAnchor, "g-export");
                Check.Equal(2, plan.MemberCount, "导出预检：2 个成员动作");
                Check.Equal(1, plan.DependencyActionCount, "导出预检：1 个 run.start 依赖动作");
                Check.Equal(2, plan.SubActionCount, "导出预检：2 个公共子动作闭包");
                Check.Equal(1, plan.IconCount, "导出预检：1 个自定义图标");
                Check.True(plan.FileCount >= 10, "导出预检：统计文件数（" + plan.FileCount + "）");
                Check.True(plan.ResourceActionNames.Contains("成员甲"), "导出预检：识别资源引用动作");
                Check.Contains(ActionGroupText.DescribeExportConfirm(plan),
                    "导出包包含动作定义与素材，请确认里面没有不便分享的口令或路径。", "导出确认含信任提醒");
                Check.Contains(ActionGroupText.DescribeExportConfirm(plan),
                    "有 1 个动作引用了用户资源目录或绝对路径，这些文件不会随包带走，导入端需要自行提供",
                    "导出确认含资源引用提醒");

                using (ZipArchive zip = ZipFile.OpenRead(archive))
                {
                    var names = zip.Entries.Select(e => e.FullName).ToList();
                    Check.True(names.Contains("manifest.json") && names.Contains("group.json"),
                        "包内有 manifest.json 与 group.json");
                    Check.True(names.All(n => n == "manifest.json" || n == "group.json"
                        || n.StartsWith("actions/", StringComparison.Ordinal)
                        || n.StartsWith("subactions/", StringComparison.Ordinal)
                        || n.StartsWith("icons/", StringComparison.Ordinal)),
                        "包内只有动作 / 子动作 / 图标 / 清单目录：" + string.Join(",", names));
                    Check.False(names.Any(n => n.StartsWith("configs/", StringComparison.Ordinal)
                        || n.StartsWith("resources/", StringComparison.Ordinal)
                        || n.StartsWith("state/", StringComparison.Ordinal)
                        || n.StartsWith("ai/", StringComparison.Ordinal)
                        || n.Contains("hotkeys", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("triggers", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("panel.json", StringComparison.OrdinalIgnoreCase)),
                        "包内不含热键 / 触发 / 面板 / AI / state / resources 等敏感项");

                    string manifestText = ReadZipText(zip, "manifest.json");
                    Check.Contains(manifestText, "\"format\": \"ltools-action-group\"", "manifest 格式标识");
                    Check.Contains(manifestText, "\"formatVersion\": 1", "manifest 格式版本 v1");
                    Check.Contains(manifestText, "\"groupName\": \"截图工具\"", "manifest 带组名");
                    Check.Contains(manifestText, "\"role\": \"member\"", "manifest 标注成员角色");
                    Check.Contains(manifestText, "\"role\": \"dependency\"", "manifest 标注依赖动作角色");
                    Check.True(!manifestText.Contains("SECRET", StringComparison.Ordinal), "manifest 不含现场令牌");

                    string groupText = ReadZipText(zip, "group.json");
                    Check.Contains(groupText, "\"name\": \"截图工具\"", "group.json 带组名");
                    Check.Contains(groupText, "\"description\": \"日常截图演示\"", "group.json 带说明");
                    Check.Contains(groupText, "\"actions\"", "group.json 带成员 key 列表");

                    Check.True(zip.GetEntry("actions/a0/action.json") != null, "成员甲定义进包");
                    Check.True(zip.GetEntry("actions/a0/files/helper.txt") != null, "成员甲 files 进包");
                    Check.True(zip.GetEntry("actions/a0/files/run.ps1") != null, "成员甲脚本进包");
                    Check.True(zip.GetEntry("actions/a1/action.json") != null, "成员乙定义进包");
                    Check.True(zip.GetEntry("actions/a2/action.json") != null, "run.start 组外依赖动作进包");
                    Check.True(zip.GetEntry("actions/a2/files/dep.txt") != null, "依赖动作 files 进包");
                    Check.True(zip.GetEntry("subactions/d0/subaction.json") != null, "公共子动作甲进包");
                    Check.True(zip.GetEntry("subactions/d1/files/b.txt") != null, "传递子动作乙素材进包");
                    Check.True(zip.GetEntry($"icons/{fixture.IconSha}.png") != null
                               || names.Any(n => n.StartsWith("icons/", StringComparison.Ordinal) && n.EndsWith(fixture.IconSha + ".png", StringComparison.Ordinal)),
                        "自定义图标进包");

                    ActionDto packagedMember = JsonSerializer.Deserialize<ActionDto>(
                        ReadZipText(zip, "actions/a0/action.json"), ConfigBundle.Options)!;
                    string runStartTarget = packagedMember.Program!.Steps
                        .First(s => s.Unit == "run.start").In["action"].Literal.AsText();
                    Check.Equal(fixture.Member2Id, runStartTarget, "导出时 run.start 标题寻址归一成旧动作 Id");

                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (entry.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                        string text = ReadZipText(zip, entry.FullName);
                        Check.True(!text.Contains("SECRET_TOKEN", StringComparison.Ordinal)
                                   && !text.Contains("SECRET_WORKER_TOKEN", StringComparison.Ordinal)
                                   && !text.Contains("SECRET_RESOURCE", StringComparison.Ordinal),
                            "包内容不含现场令牌 / 资源：" + entry.FullName);
                    }
                }

                // 动态引用 / 缺失依赖 / 空组：导出前明确拒绝。
                InvalidDataException dynamicEx = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectActionGroupExportAt(srcAnchor, "g-dynamic"),
                    "run.start 变量目标导出拒绝");
                Check.Contains(dynamicEx.Message, "启动动作", "动态拒绝提示带步骤名");
                Check.Contains(dynamicEx.Message, "变量", "动态拒绝说明是变量");
                InvalidOperationException noSuch = Check.Throws<InvalidOperationException>(
                    () => BackupService.InspectActionGroupExportAt(srcAnchor, "no-such-group"),
                    "不存在的动作组不导出");
                Check.Contains(noSuch.Message, "动作组", "不存在的组给中文提示");

                // 直接导出 g-dynamic / g-missing / g-empty 应报错（Export 内部重新构建）。
                InvalidOperationException emptyEx = Check.Throws<InvalidOperationException>(
                    () => BackupService.InspectActionGroupExportAt(srcAnchor, "g-empty"),
                    "空动作组导出拒绝");
                Check.Equal("动作组为空，没有可导出的动作。", emptyEx.Message, "空组拒绝文案精确");
                InvalidDataException missingEx = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectActionGroupExportAt(srcAnchor, "g-missing"),
                    "run.start 缺失目标导出拒绝");
                Check.Contains(missingEx.Message, "不存在的动作", "缺失依赖提示");

                // 互斥格式拒绝。
                BackupService.ExportActionAt(srcAnchor, fixture.Member1Id, ltactPath);
                BackupService.Export(ltbakPath, BackupSelection.Of(BackupCatalog.Settings));
                InvalidDataException actSeesGroup = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectAction(archive), ".ltact 预检拒绝 .ltag");
                Check.Contains(actSeesGroup.Message, "动作组", "拒绝提示说明是动作组包");
                InvalidDataException bakSeesGroup = Check.Throws<InvalidDataException>(
                    () => BackupService.Inspect(archive), "完整备份预检拒绝 .ltag");
                Check.Contains(bakSeesGroup.Message, "动作组", "备份拒绝提示说明是动作组包");
                InvalidDataException groupSeesAct = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectActionGroup(ltactPath), "动作组预检拒绝 .ltact");
                Check.Contains(groupSeesAct.Message, "单个动作包", "拒绝提示说明是单动作包");
                InvalidDataException groupSeesBak = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectActionGroup(ltbakPath), "动作组预检拒绝 .ltbak");
                Check.Contains(groupSeesBak.Message, "完整备份", "拒绝提示说明是完整备份");

                // 版本 / 坏包拒绝。
                string v2 = Path.Combine(outer, "v2.ltag");
                using (ZipArchive zip = ZipFile.Open(v2, ZipArchiveMode.Create))
                    WriteZipText(zip, "manifest.json",
                        "{\"format\":\"ltools-action-group\",\"formatVersion\":2,\"groupName\":\"x\",\"actions\":[]}");
                InvalidDataException v2Ex = Check.Throws<InvalidDataException>(
                    () => BackupService.InspectActionGroup(v2), "动作组包 v2 被拒绝");
                Check.Contains(v2Ex.Message, "更新版本", "过新版本提示升级 LTools");
                string v0 = Path.Combine(outer, "v0.ltag");
                using (ZipArchive zip = ZipFile.Open(v0, ZipArchiveMode.Create))
                    WriteZipText(zip, "manifest.json",
                        "{\"format\":\"ltools-action-group\",\"formatVersion\":0,\"groupName\":\"x\",\"actions\":[]}");
                Check.Contains(Check.Throws<InvalidDataException>(
                        () => BackupService.InspectActionGroup(v0), "动作组包 v0 被拒绝").Message,
                    "过旧", "过旧版本提示重新导出");
                string notZip = Path.Combine(outer, "notzip.ltag");
                File.WriteAllText(notZip, "this is not a zip");
                Check.Contains(Check.Throws<InvalidDataException>(
                        () => BackupService.InspectActionGroup(notZip), "非 zip 的伪 .ltag 被拒绝").Message,
                    "无法解压", "坏包给中文解压错误");
                string noGroup = Path.Combine(outer, "nogroup.ltag");
                using (ZipArchive zip = ZipFile.Open(noGroup, ZipArchiveMode.Create))
                    WriteZipText(zip, "manifest.json",
                        "{\"format\":\"ltools-action-group\",\"formatVersion\":1,\"appVersion\":\"1\",\"createdAt\":\"x\",\"includes\":[\"group\",\"actions\"],\"groupName\":\"x\",\"actions\":[]}");
                Check.Contains(Check.Throws<InvalidDataException>(
                        () => BackupService.InspectActionGroup(noGroup), "缺 group.json 被拒绝").Message,
                    "缺少 group.json", "缺文件提示文件名");
                string badRole = Path.Combine(outer, "badrole.ltag");
                using (ZipArchive zip = ZipFile.Open(badRole, ZipArchiveMode.Create))
                {
                    WriteZipText(zip, "manifest.json",
                        "{\"format\":\"ltools-action-group\",\"formatVersion\":1,\"includes\":[\"group\",\"actions\"],\"actions\":[{\"key\":\"a0\",\"role\":\"weird\",\"name\":\"X\"}]}");
                    WriteZipText(zip, "group.json", "{\"name\":\"X\",\"description\":\"\",\"actions\":[\"a0\"]}");
                    WriteZipText(zip, "actions/a0/action.json",
                        "{\"Id\":\"old-a\",\"Name\":\"X\",\"Icon\":\"app\"}");
                }
                Check.Contains(Check.Throws<InvalidDataException>(
                        () => BackupService.InspectActionGroup(badRole), "非法角色被拒绝").Message,
                    "角色", "角色校验提示");
            }

            // ============ 全新数据根导入：新 Id / 新名字 / 子动作新建 / 图标安装 / run.start 重映射 ============
            using (AppPaths.UseDataRootForTests(dst))
            using (SubActionStore.UseDirectoryForTests(Path.Combine(dst, "subactions")))
            using (IconStore.UseDirectoryForTests(Path.Combine(dst, "icons")))
            {
                Directory.CreateDirectory(dst);
                SubActionStore.Invalidate();
                string dstAnchor = Path.Combine(dst, "LTools.json");
                ActionGroupStore.Modify(dstAnchor, _ => { });
                ConfigStore.Initialize(dstAnchor);

                BackupService.ActionGroupImportPreview preview =
                    BackupService.InspectActionGroupAt(dstAnchor, archive);
                BackupService.ActionGroupImportResult first;
                try
                {
                    Check.False(preview.SameNameExists, "全新数据根：没有同名动作组");
                    Check.Equal("截图工具", preview.TargetName, "无同名时保留原组名");
                    Check.Equal(2, preview.MemberActionCount, "预检：2 个成员动作");
                    Check.Equal(1, preview.DependencyActionCount, "预检：1 个依赖动作");
                    Check.Equal(2, preview.Dependencies.Count, "预检：2 个公共子动作");
                    Check.True(preview.Dependencies.All(d => !d.Reused), "全新数据根：公共子动作都要新建");
                    Check.Equal(1, preview.IconCount, "预检：1 个自定义图标");
                    Check.Equal(0, preview.MissingCustomIcons.Count, "包内带图标 → 无缺失图标");
                    Check.True(preview.ResourceActionNames.Contains("成员甲"), "预检：资源引用动作");
                    Check.True(preview.Actions.Any(a => a.ExecutableCount == 1
                        && a.ExecutableSummary.Contains(".ps1", StringComparison.Ordinal)),
                        "预检：统计动作素材里的可执行文件");
                    string previewText = ActionGroupText.DescribeImportPreview(preview);
                    Check.Contains(previewText, "包含：2 个动作（新建为独立动作；同名时自动加「副本」）", "预览摘要");
                    Check.Contains(previewText, "1 个依赖动作（由「启动动作」步骤引用）", "预览依赖动作");
                    Check.Contains(previewText, "2 个公共子动作", "预览公共子动作");
                    Check.Contains(previewText, "1 个自定义图标", "预览自定义图标");
                    Check.Contains(previewText, "以下动作含可执行文件，导入后可被运行", "预览可执行文件警告");
                    Check.Contains(previewText, "成员甲 —— 1 个 .ps1", "预览可执行文件明细");
                    Check.Contains(previewText, "「成员甲」引用了 resources/ 目录或绝对路径", "预览资源引用警告");
                    Check.Contains(previewText, "仅导入来源可信的动作组包。动作将按原有步骤运行。", "预览信任提示");

                    first = BackupService.ImportActionGroupFromPreviewAt(dstAnchor, preview);
                }
                finally
                {
                    BackupService.CleanupActionGroup(preview);
                }
                Check.False(Directory.Exists(preview.StagingDir), "导入后预检暂存目录已清理");

                Check.Equal("截图工具", first.GroupName, "导入组名保持原名");
                Check.False(first.RenamedDueToConflict, "无同名不算副本");
                Check.True(first.GroupId.Length > 0 && first.ActionCount == 2 && first.DependencyActionCount == 1,
                    "导入结果：新组 + 2 成员 + 1 依赖动作");
                Check.True(first.MemberActionIds.All(id => id != fixture.Member1Id && id != fixture.Member2Id),
                    "成员动作使用新 Id");
                Check.True(first.DependencyActionIds.Count == 1 && first.DependencyActionIds[0] != fixture.DepId,
                    "依赖动作使用新 Id");

                ActionGroupFile groups = ActionGroupStore.Read(dstAnchor);
                ActionGroupDto? newGroup = groups.Groups.FirstOrDefault(g => g.Id == first.GroupId);
                Check.True(newGroup != null && newGroup.Name == "截图工具" && newGroup.Description == "日常截图演示",
                    "新组说明保留");
                Check.True(newGroup != null && newGroup.ActionIds.SequenceEqual(first.MemberActionIds),
                    "新组成员顺序对应新动作 Id，依赖动作不进组");
                Check.False(groups.Groups.Any(g => g.Id == "g-export"), "不采用包内旧组 Id");

                string newM1 = first.MemberActionIds[0];
                string newM2 = first.MemberActionIds[1];
                string newDep = first.DependencyActionIds[0];
                ActionDto? m1 = ActionRegistry.FindById(newM1);
                ActionDto? m2 = ActionRegistry.FindById(newM2);
                ActionDto? dep = ActionRegistry.FindById(newDep);
                Check.True(m1 != null && m1.Name == "成员甲" && m2 != null && m2.Name == "成员乙"
                           && dep != null && dep.Name == "外部依赖", "新动作已登记进动作库且名字保持");
                Check.Equal(fixture.IconRef, m1?.Icon, "自定义图标引用保留");
                Check.Equal(fixture.IconRef, m1?.Program?.Icon, "动作体图标引用保留");
                Check.True(IconStore.Exists(fixture.IconSha), "自定义图标安装进新图标库");
                Check.True(File.Exists(ActionStore.ActionPath(dstAnchor, newM1)), "新动作 action.json 落盘");
                Check.Equal("hello", File.ReadAllText(Path.Combine(ActionStore.FilesDir(dstAnchor, newM1), "helper.txt")),
                    "动作私有 files 复制");
                Check.Equal("dep", File.ReadAllText(Path.Combine(ActionStore.FilesDir(dstAnchor, newDep), "dep.txt")),
                    "依赖动作 files 复制");

                string newRunTarget = m1!.Program!.Steps.First(s => s.Unit == "run.start")
                    .In["action"].Literal.AsText();
                Check.Equal(newM2, newRunTarget, "run.start 重映射到新成员 Id");
                string depRunTarget = m2!.Program!.Steps.First(s => s.Unit == "run.start")
                    .In["action"].Literal.AsText();
                Check.Equal(newDep, depRunTarget, "依赖动作之间的 run.start 也重映射");

                string newAlpha = m1.Program.Steps.First(s => s.Unit == "sub.run")
                    .In["subAction"].Literal.AsText();
                Check.True(newAlpha != fixture.SubAlphaId && SubActionStore.Load(newAlpha) != null,
                    "公共子动作新建并重映射");
                SubActionDef alphaDef = SubActionStore.Load(newAlpha)!;
                string newBeta = alphaDef.Steps[0].In["subAction"].Literal.AsText();
                Check.True(newBeta != fixture.SubBetaId && SubActionStore.Load(newBeta) != null,
                    "传递公共子动作新建并重映射");
                Check.Equal("alpha", File.ReadAllText(Path.Combine(SubActionStore.FilesDir(newAlpha), "a.txt")),
                    "公共子动作素材复制");
                Check.Equal("beta", File.ReadAllText(Path.Combine(SubActionStore.FilesDir(newBeta), "b.txt")),
                    "传递公共子动作素材复制");
                Check.Equal(2, first.CreatedSubActionIds.Count, "导入结果报告新建 2 个子动作");

                // ============ 同名再导入：副本命名 / 子动作复用 / 图标复用 / 不覆盖本机 ============
                BackupService.ActionGroupImportPreview again =
                    BackupService.InspectActionGroupAt(dstAnchor, archive);
                BackupService.ActionGroupImportResult second;
                try
                {
                    Check.True(again.SameNameExists, "同名组：预检标记同名");
                    Check.Equal("截图工具 副本", again.TargetName, "同名组：预览给出副本名");
                    Check.True(again.Dependencies.All(d => d.Reused), "同名再导入：公共子动作全部复用");
                    string sameText = ActionGroupText.DescribeImportPreview(again);
                    Check.Contains(sameText, "本机已有同名动作组，导入后将命名为「截图工具 副本」。", "预览同名副本提示");
                    Check.Contains(sameText, "2 个公共子动作，2 个本机已有，将复用", "预览公共子动作复用数");

                    second = BackupService.ImportActionGroupFromPreviewAt(dstAnchor, again);
                }
                finally
                {
                    BackupService.CleanupActionGroup(again);
                }

                Check.Equal("截图工具 副本", second.GroupName, "同名导入生成副本组名");
                Check.True(second.RenamedDueToConflict, "标记因同名改名");
                Check.True(second.GroupId != first.GroupId
                           && second.ActionIds.All(id => first.ActionIds.All(a => a != id)),
                    "同名导入：新组新动作 Id");
                Check.True(second.CreatedSubActionIds.Count == 0, "子动作同内容复用不新建");
                Check.Equal(2, SubActionStore.LoadAll().Count, "子动作库数量不变");
                Check.Equal(1, IconStore.List().Count, "图标同 hash 复用");
                ActionGroupFile afterSecond = ActionGroupStore.Read(dstAnchor);
                Check.Equal(2, afterSecond.Groups.Count, "本机保留两个动作组（原组 + 副本）");
                Check.True(afterSecond.Groups.Any(g => g.Id == first.GroupId && g.Name == "截图工具")
                           && afterSecond.Groups.Any(g => g.Id == second.GroupId && g.Name == "截图工具 副本"),
                    "原组未被覆盖");
                ActionDto? secondM1 = ActionRegistry.FindById(second.MemberActionIds[0]);
                Check.True(secondM1 != null && secondM1.Id != newM1 && secondM1.Name == "成员甲 副本",
                    "同名动作命名加「副本」");
                Check.Equal("成员甲 副本", ActionRegistry.FindById(second.MemberActionIds[0])?.Name, "同名动作名避重");
                ActionDto? secondDep = ActionRegistry.FindById(second.DependencyActionIds[0]);
                Check.True(secondDep != null && secondDep.Name == "外部依赖 副本", "依赖动作同名也加副本");
                Check.Equal(first.MemberActionIds[0], newM1, "第一次导入的动作名未被第二次覆盖");
                Check.Equal("成员甲", ActionRegistry.FindById(newM1)!.Name, "原动作名保持");

                // 去掉 icons/ 的包：在全新数据根（图标库为空）预检提示缺图标。
                string noIconRoot = Path.Combine(outer, "noicon");
                Directory.CreateDirectory(noIconRoot);
                using (AppPaths.UseDataRootForTests(noIconRoot))
                using (SubActionStore.UseDirectoryForTests(Path.Combine(noIconRoot, "subactions")))
                using (IconStore.UseDirectoryForTests(Path.Combine(noIconRoot, "icons")))
                {
                    SubActionStore.Invalidate();
                    string noIconAnchor = Path.Combine(noIconRoot, "LTools.json");
                    string stripped = Path.Combine(outer, "no-icon.ltag");
                    CopyZipExcluding(archive, stripped,
                        n => n.StartsWith("icons/", StringComparison.OrdinalIgnoreCase));
                    BackupService.ActionGroupImportPreview missingPreview =
                        BackupService.InspectActionGroupAt(noIconAnchor, stripped);
                    try
                    {
                        Check.Equal(1, missingPreview.MissingCustomIcons.Count, "缺图标包预检报缺图标");
                        Check.Contains(ActionGroupText.DescribeImportPreview(missingPreview),
                            "缺少自定义图标 1 个，导入后相关动作回退默认图标。", "预览缺图标提示");
                    }
                    finally
                    {
                        BackupService.CleanupActionGroup(missingPreview);
                    }
                }
            }
        }
        finally
        {
            try { if (Directory.Exists(outer)) Directory.Delete(outer, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void ExportImportRollbackAndBatch()
    {
        string outer = Path.Combine(Path.GetTempPath(),
            "ltools-actiongroups-ltag-rb-" + Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(outer, "src");
        string fail = Path.Combine(outer, "fail");
        string batch = Path.Combine(outer, "batch");
        string archive = Path.Combine(outer, "group.ltag");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            using (SubActionStore.UseDirectoryForTests(Path.Combine(src, "subactions")))
            using (IconStore.UseDirectoryForTests(Path.Combine(src, "icons")))
            {
                SubActionStore.Invalidate();
                BuildExportFixture(src, archive, Path.Combine(outer, "src-work"));
            }

            string badZip = Path.Combine(outer, "坏包.ltag");
            File.WriteAllText(badZip, "not a zip");

            // ============ 写动作组配置失败：整体回滚本次新建动作 / 子动作 / 图标 ============
            using (AppPaths.UseDataRootForTests(fail))
            using (SubActionStore.UseDirectoryForTests(Path.Combine(fail, "subactions")))
            using (IconStore.UseDirectoryForTests(Path.Combine(fail, "icons")))
            {
                Directory.CreateDirectory(fail);
                SubActionStore.Invalidate();
                string failAnchor = Path.Combine(fail, "LTools.json");
                const string localId = "act-preexisting-000001";
                var local = new ActionDto
                {
                    Id = localId, Name = "本机已有动作", Icon = "app",
                    Program = new ActionProgram { Id = localId, Name = "本机已有动作", Icon = "app" },
                };
                ActionStore.SaveAll(failAnchor, new[] { local });
                ActionGroupStore.Modify(failAnchor, file =>
                    file.Groups.Add(new ActionGroupDto { Id = "g-local", Name = "本机组", ActionIds = { localId } }));
                ConfigStore.Initialize(failAnchor);

                BackupService.ActionGroupImportPreview preview =
                    BackupService.InspectActionGroupAt(failAnchor, archive);
                Func<string, string, bool>? savedRemote = ConfigBundle.RemoteWriter;
                try
                {
                    // 模拟「动作已保存，写动作组配置这一步失败」：只有 actiongroups.json 的远程写失败。
                    ConfigBundle.RemoteWriter = (name, _) =>
                        string.Equals(name, "actiongroups.json", StringComparison.OrdinalIgnoreCase)
                            ? throw new IOException("模拟写盘失败")
                            : false;

                    InvalidOperationException rollbackEx = Check.Throws<InvalidOperationException>(
                        () => BackupService.ImportActionGroupFromPreviewAt(failAnchor, preview),
                        "写动作组配置失败抛出回滚异常");
                    Check.Contains(rollbackEx.Message, "导入失败，已回滚本次新建的动作。", "失败提示说明已回滚");
                    Check.Contains(rollbackEx.Message, "模拟写盘失败", "回滚提示保留原始原因");
                    Check.Equal(1, ActionRegistry.All.Count, "回滚后动作库内存只剩本机动作");
                    Check.True(ActionRegistry.FindById(localId) != null, "本机动作未受影响");
                    string actionsRoot = Path.Combine(fail, "actions");
                    string[] liveDirs = Directory.Exists(actionsRoot)
                        ? Directory.GetDirectories(actionsRoot).Select(p => Path.GetFileName(p) ?? "").ToArray()
                        : Array.Empty<string>();
                    Check.True(liveDirs.Length == 1 && liveDirs[0] == localId,
                        "回滚后 actions/ 只剩本机动作目录：" + string.Join(",", liveDirs));
                    string trashRoot = Path.Combine(fail, "trash");
                    Check.True(Directory.Exists(trashRoot)
                               && Directory.GetFiles(trashRoot, "action.json", SearchOption.AllDirectories).Length >= 3,
                        "已保存的新动作回滚时移入回收站");
                    Check.Equal(0, SubActionStore.LoadAll().Count, "回滚后公共子动作无残留");
                    ActionGroupFile failGroups = ActionGroupStore.Read(failAnchor);
                    Check.True(failGroups.Groups.Count == 1 && failGroups.Groups[0].Id == "g-local",
                        "回滚后动作组配置无新增组");
                    Check.Equal(0, IconStore.List().Count, "回滚后自定义图标无残留");
                }
                finally
                {
                    ConfigBundle.RemoteWriter = savedRemote;
                    BackupService.CleanupActionGroup(preview);
                }
            }

            // ============ 批量：一个好包 + 一个坏包，逐文件独立并汇总原因 ============
            using (AppPaths.UseDataRootForTests(batch))
            using (SubActionStore.UseDirectoryForTests(Path.Combine(batch, "subactions")))
            using (IconStore.UseDirectoryForTests(Path.Combine(batch, "icons")))
            {
                Directory.CreateDirectory(batch);
                SubActionStore.Invalidate();
                string batchAnchor = Path.Combine(batch, "LTools.json");
                ActionGroupStore.Modify(batchAnchor, _ => { });
                ConfigStore.Initialize(batchAnchor);

                List<BackupService.ActionGroupImportResult> imported =
                    ActionGroupImportService.ImportMany(new[] { archive, badZip }, out List<ActionGroupImportFailure> failures);
                Check.Equal(1, imported.Count, "批量导入：好包成功");
                Check.Equal(1, failures.Count, "批量导入：坏包单独失败");
                Check.Equal("坏包.ltag", failures[0].FileName, "批量失败记录文件名");
                Check.Contains(failures[0].Error, "无法解压", "批量失败记录中文原因");
                Check.Equal("截图工具", imported[0].GroupName, "批量成功结果返回新组");
                Check.Equal(1, ActionGroupStore.Read(batchAnchor).Groups.Count, "批量成功后动作组落盘 1 个");
                Check.True(ActionRegistry.FindById(imported[0].MemberActionIds[0]) != null,
                    "批量成功后动作已登记");

                string toast = ActionGroupText.DescribeDraggedImport(imported, failures);
                Check.Contains(toast, "已导入动作组「截图工具」；可在 设置 → 动作 → 动作组 里添加到场景",
                    "面板拖放导入 Toast 文案");
                Check.Contains(toast, "1 个文件导入失败", "批量汇总含失败数");
            }
        }
        finally
        {
            try { if (Directory.Exists(outer)) Directory.Delete(outer, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void Normalize()
    {
        var file = new ActionGroupFile
        {
            Groups = new List<ActionGroupDto>
            {
                new()
                {
                    Id = "g1", Name = "  截图工具  ", Description = "  说明  ",
                    ActionIds = new List<string> { "a", "b", "a", " ", "c", "b" },
                },
                new() { Id = "g1", Name = "截图工具", ActionIds = new List<string> { "x" } },
                new() { Id = "", Name = "   ", ActionIds = null! },
            },
        };
        ActionGroupRules.Normalize(file);
        Check.Equal(3, file.Groups.Count, "空组也保留");
        Check.Equal("截图工具", file.Groups[0].Name, "名称 trim");
        Check.Equal("说明", file.Groups[0].Description, "说明 trim");
        Check.Equal("a,b,c", string.Join(",", file.Groups[0].ActionIds), "成员去重且保留首次出现顺序");
        Check.True(file.Groups[1].Id.Length > 0 && file.Groups[1].Id != "g1", "重复 Id 补新 ULID");
        Check.Equal("截图工具 2", file.Groups[1].Name, "同名后者自动编号");
        Check.Equal("未命名动作组", file.Groups[2].Name, "空白名称回退未命名");
        Check.Equal(0, file.Groups[2].ActionIds.Count, "空成员列表保留为空");
        Check.True(file.Groups.All(g => g.Id.Length > 0), "空 Id 补齐");
        ActionGroupRules.Normalize(file);
        Check.Equal("截图工具 2", file.Groups[1].Name, "再次规范化保持幂等");
    }

    private static void NameRules()
    {
        var groups = new List<ActionGroupDto>
        {
            new() { Id = "g1", Name = "截图工具" },
            new() { Id = "g2", Name = "Demo" },
        };
        Check.Contains(ActionGroupRules.ValidateName("   ", groups) ?? "", "不能为空", "空名称校验");
        Check.Contains(ActionGroupRules.ValidateName(new string('a', 61), groups) ?? "", "60", "超长校验");
        Check.Contains(ActionGroupRules.ValidateName(" 截图工具 ", groups) ?? "", "同名", "trim 后重名校验");
        Check.Contains(ActionGroupRules.ValidateName("demo", groups) ?? "", "同名", "忽略大小写重名校验");
        Check.True(ActionGroupRules.ValidateName("截图工具", groups, "g1") == null, "改名时可保留自己的名字");
        Check.True(ActionGroupRules.ValidateName("新组", groups) == null, "新名称合法");
        Check.True(ActionGroupRules.ValidateDescription(new string('x', 501)) != null, "说明超长拒绝");

        Check.Equal("截图工具 副本",
            ActionGroupRules.UniqueName("截图工具", groups.Select(g => g.Name)), "副本命名");
        Check.Equal("Demo 副本 2",
            ActionGroupRules.UniqueName("Demo 副本", new[] { "截图工具", "Demo", "Demo 副本" }), "已有副本再编号");
        Check.Equal("新建动作组", ActionGroupRules.SuggestNewName(groups), "默认名未占用");
        groups.Add(new ActionGroupDto { Id = "g3", Name = "新建动作组" });
        groups.Add(new ActionGroupDto { Id = "g4", Name = "新建动作组 2" });
        Check.Equal("新建动作组 3", ActionGroupRules.SuggestNewName(groups), "默认名自动顺延");

        Check.Equal("a,b,c", string.Join(",", ActionGroupRules.DedupeIds(new[] { " a ", "b", "", "a", "c" })),
            "成员去重忽略空白");
    }

    private static void CopyAndReferences()
    {
        var source = new ActionGroupDto
        {
            Id = "g1", Name = "截图工具", Description = " 说明 ",
            ActionIds = new List<string> { "a", "b", "a" },
        };
        var existing = new List<ActionGroupDto> { source };
        ActionGroupDto copy = ActionGroupRules.CopyGroup(source, existing, "2026-01-01T00:00:00");
        Check.True(copy.Id != source.Id && copy.Id.Length > 0, "复制得到新 Id");
        Check.Equal("截图工具 副本", copy.Name, "复制名带副本");
        Check.Equal("a,b", string.Join(",", copy.ActionIds), "复制保留成员顺序并去重");
        Check.Equal("说明", copy.Description, "复制保留说明");
        existing.Add(copy);
        ActionGroupDto copy2 = ActionGroupRules.CopyGroup(source, existing);
        Check.Equal("截图工具 副本 2", copy2.Name, "第二份副本继续编号");

        var file = new ActionGroupFile
        {
            Groups =
            {
                new ActionGroupDto { Id = "g1", Name = "甲", ActionIds = { "a", "b" } },
                new ActionGroupDto { Id = "g2", Name = "乙", ActionIds = { "a" } },
            },
        };
        Check.True(ActionGroupRules.RemoveActionReferences(file, "a"), "摘除引用有改动");
        Check.Equal("b", string.Join(",", file.Groups[0].ActionIds), "从甲摘掉 a");
        Check.Equal(0, file.Groups[1].ActionIds.Count, "乙变空组但仍保留");
        Check.False(ActionGroupRules.RemoveActionReferences(file, "不存在"), "无引用不报改动");
        file.Groups[0].ActionIds.AddRange(new[] { "ghost", "c" });
        Check.True(ActionGroupRules.RemoveMissingActionReferences(file, new HashSet<string> { "b", "c" }),
            "清理悬空引用有改动");
        Check.Equal("b,c", string.Join(",", file.Groups[0].ActionIds), "只留真实动作");
        Check.Equal(2, file.Groups.Count, "空组保留");
        Check.False(ActionGroupRules.RemoveMissingActionReferences(file, new HashSet<string> { "b", "c" }),
            "已干净时不报改动");
        Check.Equal(1, ActionGroupRules.FindGroupsForAction(file, "b").Count, "能反查引用了动作的动作组");
    }

    private static void AddToScene()
    {
        List<PanelGroupDto> scene = new()
        {
            new PanelGroupDto { Id = "p1", Name = "开始", Actions = { "a", "b" } },
        };
        ActionGroupSceneAddPreview preview = ActionGroupRules.PreviewAddToScene(
            " 截图工具 ", new[] { "a", "c", "c" }, scene);
        Check.True(preview.WillCreateGroup && preview.Added == 2 && preview.Skipped == 0,
            "无同名分组 → 预览新建");
        Check.Equal("截图工具", preview.TargetGroupName, "新建分组用 trim 后的组名");

        ActionGroupSceneAddResult created = ActionGroupRules.ApplyAddToScene(
            "截图工具", new[] { "a", "c" }, scene, () => "new-id");
        Check.True(created.Applied && created.CreatedGroup && created.Added == 2, "新建同名分组并加入动作");
        Check.Equal("p1,new-id", string.Join(",", scene.Select(g => g.Id)), "新分组追加到场景末尾");
        Check.Equal("a,c", string.Join(",", scene[1].Actions), "按动作组顺序写入");
        Check.Equal("截图工具", scene[1].Name, "分组与动作组同名");

        ActionGroupSceneAddPreview mergePreview = ActionGroupRules.PreviewAddToScene(
            "截图工具", new[] { "c", "d", "d" }, scene);
        Check.True(!mergePreview.WillCreateGroup && mergePreview.Added == 1 && mergePreview.Skipped == 1,
            "同名分组预览并入并计数");
        Check.Equal("new-id", mergePreview.TargetGroupId, "预览指向已有同名分组");

        ActionGroupSceneAddResult merged = ActionGroupRules.ApplyAddToScene(
            "截图工具", new[] { "c", "d" }, scene, () => "never");
        Check.True(merged.Applied && !merged.CreatedGroup && merged.Added == 1 && merged.Skipped == 1,
            "并入已有同名分组末尾");
        Check.Equal("a,c,d", string.Join(",", scene[1].Actions), "追加去重且保留原顺序");
        Check.Equal(2, scene.Count, "没有新建第二个同名分组");

        ActionGroupSceneAddResult repeated = ActionGroupRules.ApplyAddToScene(
            "截图工具", new[] { "d", "a" }, scene, () => "never2");
        Check.True(!repeated.Applied && repeated.Added == 0 && repeated.Skipped == 2, "全重复不改动");
        Check.Equal("a,c,d", string.Join(",", scene[1].Actions), "全重复列表不变");

        ActionGroupSceneAddResult empty = ActionGroupRules.ApplyAddToScene(
            "空组", Array.Empty<string>(), scene, () => "never3");
        Check.True(empty.IsEmpty && !empty.Applied, "空组不创建空分组");
        Check.Equal(2, scene.Count, "空组不改场景");

        ActionGroupSceneAddPreview emptyPreview = ActionGroupRules.PreviewAddToScene(
            "空组", Array.Empty<string>(), scene);
        Check.True(emptyPreview.IsEmpty, "空组预览标记 IsEmpty");
    }

    private static void MergeIntoPanelGroup()
    {
        var target = new PanelGroupDto { Id = "t1", Name = "常用", Actions = { "x", "a" } };
        ActionGroupAppendCounts counts = ActionGroupRules.MergeIntoPanelGroup(
            new[] { "a", "b", "b", "c" }, target);
        Check.Equal(2, counts.Added, "合并新增 2 个");
        Check.Equal(1, counts.Skipped, "重复跳过 1 个");
        Check.Equal("x,a,b,c", string.Join(",", target.Actions), "追加到末尾且保留原有顺序");
        Check.Equal("t1", target.Id, "目标分组 Id 不变");
        Check.Equal("常用", target.Name, "目标分组名称不变");

        ActionGroupAppendCounts again = ActionGroupRules.MergeIntoPanelGroup(new[] { "c", "x" }, target);
        Check.True(again.Added == 0 && again.Skipped == 2, "全重复不新增");
        Check.Equal("x,a,b,c", string.Join(",", target.Actions), "全重复列表不变");

        ActionGroupAppendCounts empty = ActionGroupRules.MergeIntoPanelGroup(Array.Empty<string>(), target);
        Check.Equal(0, empty.Added + empty.Skipped, "空组 no-op");
    }

    private static void DissolveAndDeletePlan()
    {
        var file = new ActionGroupFile
        {
            Groups =
            {
                new ActionGroupDto { Id = "g1", Name = "保留", ActionIds = { "a" } },
                new ActionGroupDto { Id = "g2", Name = "解散", ActionIds = { "b" } },
            },
        };
        Check.True(ActionGroupRules.RemoveGroup(file, "g2"), "解散移除目标组");
        Check.Equal(1, file.Groups.Count, "其余组保留");
        Check.Equal("g1", file.Groups[0].Id, "保留组不动");
        Check.False(ActionGroupRules.RemoveGroup(file, "missing"), "不存在的组返回 false");

        var impacts = new Dictionary<string, ActionGroupDeleteRefs>(StringComparer.Ordinal)
        {
            ["a"] = new(new[] { "默认 · 开始" }, new[] { "演示" }, 2, 0, 0, 0),
            ["b"] = new(Array.Empty<string>(), Array.Empty<string>(), 0, 1, 1, 1),
            ["c"] = ActionGroupDeleteRefs.None,
        };
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a"] = "区域截图", ["b"] = "贴图到屏幕", ["c"] = "屏幕取色",
        };
        var group = new ActionGroupDto
        {
            Id = "g", Name = "截图工具",
            ActionIds = { "a", "missing", "b", "c", "a" },
        };
        ActionGroupDeletePlan plan = ActionGroupRules.BuildDeletePlan(group, names, id => impacts[id]);
        Check.Equal(3, plan.TotalToDelete, "只列实际存在的动作（去重）");
        Check.Equal(1, plan.MissingCount, "缺失动作计数跳过");
        Check.Equal("面板：默认 · 开始；动作组：演示；热键 2 条",
            plan.Actions[0].DescribeOtherReferences(), "引用描述含面板 / 动作组 / 热键");
        Check.Contains(plan.Actions[1].DescribeOtherReferences(), "自动触发 1 条", "含自动触发");
        Check.Contains(plan.Actions[1].DescribeOtherReferences(), "托盘菜单", "含托盘菜单");
        Check.Contains(plan.Actions[1].DescribeOtherReferences(), "悬浮项", "含悬浮项");
        Check.Equal("未被其它位置引用", plan.Actions[2].DescribeOtherReferences(), "无其它引用文案");

        string deleteText = ActionGroupText.DeleteConfirmMessage(plan);
        Check.Contains(deleteText, "将删除动作组「截图工具」及其组内 3 个动作。", "删除确认标题句");
        Check.Contains(deleteText, "区域截图 —— 面板：默认 · 开始", "影响清单逐动作列出");
        Check.Contains(deleteText, "另有 1 个引用的动作已不存在，将跳过。", "缺失动作说明");
        Check.Contains(deleteText, "动作将移入回收站（保留 30 天", "回收站说明");
        Check.Contains(deleteText, "解散动作组（保留动作）", "指向解散入口");
        Check.Equal("删除动作组及 3 个动作", ActionGroupText.DeleteOkText(plan.TotalToDelete), "删除按钮文案带数量");

        var emptyPlan = new ActionGroupDeletePlan("g", "空组", Array.Empty<ActionGroupDeleteImpact>(), 0);
        Check.Contains(ActionGroupText.DeleteConfirmMessage(emptyPlan), "该动作组当前没有动作。", "空组删除确认句");
        Check.Equal("删除动作组", ActionGroupText.DeleteOkText(0), "空组删除按钮文案");

        var many = new ActionGroupDto { Id = "m", Name = "很多", ActionIds = Enumerable.Range(0, 11).Select(i => "id" + i).ToList() };
        var manyNames = Enumerable.Range(0, 11).ToDictionary(i => "id" + i, i => "动作" + i);
        ActionGroupDeletePlan manyPlan = ActionGroupRules.BuildDeletePlan(many, manyNames, _ => ActionGroupDeleteRefs.None);
        string manyText = ActionGroupText.DeleteConfirmMessage(manyPlan);
        Check.Contains(manyText, "…还有 3 个动作", "超过 8 条折叠剩余数量");
        Check.Contains(manyText, "及其组内 11 个动作", "说明句仍写全部数量");

        string dissolve = ActionGroupText.DissolveMessage("截图工具", 3);
        Check.Contains(dissolve, "并移除它对 3 个动作的引用", "解散确认写明动作数");
        Check.Contains(dissolve, "组内动作保留在动作库", "解散确认说明保留动作");
        Check.Contains(dissolve, "无法恢复", "解散确认说明不可恢复");
        Check.Contains(ActionGroupText.DissolveMessage("空组", 0), "该动作组当前没有动作。", "解散空组条件句");

        // 结果文案条件句
        string added = ActionGroupText.DescribeAddToScene("截图工具", "默认",
            new ActionGroupSceneAddResult(true, "g", "截图工具", true, 3, 0, false));
        Check.Contains(added, "新建分组「截图工具」，添加 3 个动作", "新建结果文案");
        string merged = ActionGroupText.DescribeAddToScene("截图工具", "默认",
            new ActionGroupSceneAddResult(true, "g", "截图工具", false, 2, 1, false));
        Check.Contains(merged, "新增 2 个，跳过重复 1 个", "并入结果文案");
        string repeat = ActionGroupText.DescribeAddToScene("截图工具", "默认",
            new ActionGroupSceneAddResult(false, "g", "截图工具", false, 0, 3, false));
        Check.Contains(repeat, "已包含全部 3 个引用，未重复添加", "全重复结果文案");
        Check.Contains(ActionGroupText.DescribeAddToScene("空组", "默认",
            new ActionGroupSceneAddResult(false, "", "空组", false, 0, 0, true)), "为空", "空组结果文案");
        Check.Contains(ActionGroupText.DescribeMergeIntoPanelGroup("截图工具", "默认", "开始",
            false, new ActionGroupAppendCounts(2, 1)), "新增 2 个动作，跳过重复 1 个", "合并结果文案");
        Check.Contains(ActionGroupText.DescribeMergeIntoPanelGroup("截图工具", "默认", "开始",
            false, new ActionGroupAppendCounts(0, 3)), "全部引用，未新增", "合并全重复文案");
    }

    private static void StoreOperations()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-actiongroups-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            Directory.CreateDirectory(root);
            Check.Contains(ActionGroupOps.Create("   ", out _, anchor) ?? "", "不能为空", "新建空白名拒绝");
            string? firstError = ActionGroupOps.Create("截图工具", out ActionGroupDto? first, anchor);
            Check.True(firstError == null, "首次新建通过");
            Check.True(first != null && first.Id.Length > 0 && first.Name == "截图工具", "新建空组");
            Check.Contains(ActionGroupOps.Create(" 截图工具 ", out _, anchor) ?? "", "同名", "重复名拒绝");
            Check.Contains(ActionGroupOps.Create(new string('x', 61), out _, anchor) ?? "", "60", "超长名拒绝");

            string? error = ActionGroupOps.Create("文档处理", out ActionGroupDto? second, anchor);
            Check.True(error == null && second != null, "第二组新建成功");
            string firstId = first!.Id;
            string secondId = second!.Id;

            var added = ActionGroupOps.AddActions(firstId, new[] { "a", "b", "a", "c" }, anchor);
            Check.True(added.Added == 3 && added.Skipped == 0, "添加动作去重");
            var again = ActionGroupOps.AddActions(firstId, new[] { "b", "d" }, anchor);
            Check.True(again.Added == 1 && again.Skipped == 1, "再次添加跳过已有");
            Check.Equal("a,b,c,d", string.Join(",", ActionGroupRules.FindById(ActionGroupOps.Load(anchor), firstId)!.ActionIds),
                "成员保持加入顺序");

            Check.Equal(1, ActionGroupOps.RemoveActions(firstId, new[] { "b", "不存在" }, anchor), "移除 1 个引用");
            Check.Equal("a,c,d", string.Join(",", ActionGroupRules.FindById(ActionGroupOps.Load(anchor), firstId)!.ActionIds),
                "移除后其余保留");
            Check.True(ActionGroupOps.MoveMember(firstId, 0, 2, anchor), "组内移动");
            Check.Equal("c,d,a", string.Join(",", ActionGroupRules.FindById(ActionGroupOps.Load(anchor), firstId)!.ActionIds),
                "组内顺序更新");
            Check.True(ActionGroupOps.MoveGroup(0, 1, anchor), "动作组之间移动");
            Check.Equal("文档处理,截图工具",
                string.Join(",", ActionGroupOps.Load(anchor).Groups.Select(g => g.Name)), "动作组顺序更新");

            Check.Contains(ActionGroupOps.Rename(secondId, "截图工具", anchor) ?? "", "同名", "改名为已有名称拒绝");
            Check.True(ActionGroupOps.Rename(secondId, "文档", anchor) == null, "改名成功");
            Check.True(ActionGroupOps.SetDescription(firstId, " 日常截图 ", out bool changed, anchor) == null && changed,
                "说明保存");
            Check.True(ActionGroupOps.SetDescription(firstId, "日常截图", out bool unchanged, anchor) == null && !unchanged,
                "无变化不写盘");

            Check.True(ActionGroupOps.Copy(firstId, out string? copyError, anchor) != null && copyError == null,
                "复制动作组成功");
            ActionGroupDto copy = ActionGroupOps.Load(anchor).Groups.Last();
            Check.Equal("截图工具 副本", copy.Name, "复制名称按当前组名加副本");
            Check.Equal(3, copy.ActionIds.Count, "复制共享成员列表");
            Check.True(copy.ActionIds.SequenceEqual(ActionGroupRules.FindById(ActionGroupOps.Load(anchor), firstId)!.ActionIds),
                "复制保留成员顺序");

            Check.True(ActionGroupOps.Dissolve(copy.Id, out string dissolvedName, out int dissolvedCount, out string? dErr, anchor),
                "解散动作组");
            Check.Equal("截图工具 副本", dissolvedName, "解散返回组名");
            Check.Equal(3, dissolvedCount, "解散返回动作数");
            Check.True(dErr == null && ActionGroupRules.FindById(ActionGroupOps.Load(anchor), copy.Id) == null,
                "解散后组不存在，其它组不动");
            Check.Equal(2, ActionGroupOps.Load(anchor).Groups.Count, "其余动作组保留");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void ConfigDomainFiles()
    {
        Check.True(ConfigBundle.DomainFiles.Contains("actiongroups.json"), "DomainFiles 含 actiongroups.json");
        Check.Equal(8, ConfigBundle.DomainFiles.Length, "共 8 个域文件");
        Check.Equal(8, ConfigBundle.DomainPaths(Path.Combine(Path.GetTempPath(), "unused-ltools.json")).Count,
            "DomainPaths 列出 8 个文件");
        Check.True(ConfigBundle.IsDomainFile("actiongroups.json"), "白名单接受 actiongroups.json");
        Check.True((ConfigDomain.all & ConfigDomain.actiongroups) != 0, "ConfigDomain.all 含 actiongroups");
        Check.False(ConfigPatch.Domains.Contains("actiongroups"), "动作组域不开放给 MCP 配置补丁");
        Check.Throws<AiToolException>(() => ConfigPatch.Get("actiongroups", null), "配置补丁按不支持的域拒绝动作组");

        string root = Path.Combine(Path.GetTempPath(), "ltools-actiongroups-domain-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            Directory.CreateDirectory(root);
            SettingsStore.Modify(anchor, _ => { });
            UiStore.Modify(anchor, _ => { });
            HotkeyStore.Modify(anchor, _ => { });
            PanelStore.Modify(anchor, _ => { });
            FloatingStore.Modify(anchor, _ => { });
            MacroFileStore.Modify(anchor, _ => { });
            TriggerStore.Modify(anchor, _ => { });
            Check.True(ConfigBundle.IsFullySplit(anchor), "第一次写入按既有规则补齐 8 个域");
            File.Delete(Path.Combine(root, "configs", "actiongroups.json"));
            Check.False(ConfigBundle.IsFullySplit(anchor), "缺 actiongroups.json 时不算齐全");
            Check.True(ConfigBundle.MissingDomainFiles(anchor).Contains("actiongroups.json"), "缺域列表点名 actiongroups.json");

            ActionGroupStore.Modify(anchor, f => f.Groups.Add(new ActionGroupDto
            {
                Id = "ag1", Name = "截图工具", ActionIds = { "a", "b" },
            }));
            Check.True(File.Exists(Path.Combine(root, "configs", "actiongroups.json")), "写入 configs/actiongroups.json");
            Check.True(ConfigBundle.IsFullySplit(anchor), "8 个域齐全");
            Check.Equal(0, ConfigBundle.MissingDomainFiles(anchor).Count, "齐全时缺域列表为空");
            ActionGroupFile read = ActionGroupStore.ReadStrict(anchor);
            Check.Equal("截图工具", read.Groups[0].Name, "动作组严格读回");
            Check.Equal("a,b", string.Join(",", read.Groups[0].ActionIds), "成员顺序读回");
            string json = File.ReadAllText(Path.Combine(root, "configs", "actiongroups.json"));
            Check.Contains(json, "\"Groups\"", "磁盘字段为 PascalCase");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void RepairAndReferenceIndex()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-actiongroups-index-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            using (AppPaths.UseDataRootForTests(root))
            {
                Directory.CreateDirectory(Path.Combine(root, "configs"));
                var actions = new List<ActionDto>
                {
                    new() { Id = "act-a", Name = "区域截图", Icon = "app", Program = new ActionProgram { Id = "act-a", Name = "区域截图" } },
                    new() { Id = "act-b", Name = "贴图到屏幕", Icon = "app", Program = new ActionProgram { Id = "act-b", Name = "贴图到屏幕" } },
                };
                ActionStore.SaveAll(anchor, actions);
                PanelStore.Modify(anchor, p =>
                {
                    p.Panel = new PanelConfig();
                    p.Panel.Global.Scenes.Add(new PanelSceneDto
                    {
                        Id = "s1", Name = "默认", Icon = "app",
                        Groups = { new PanelGroupDto { Id = "pg1", Name = "开始", Actions = { "act-a" } } },
                    });
                });
                ActionGroupStore.Modify(anchor, f =>
                {
                    f.Groups.Add(new ActionGroupDto
                    {
                        Id = "ag1", Name = "截图工具", ActionIds = { "act-a", "ghost" },
                    });
                    f.Groups.Add(new ActionGroupDto
                    {
                        Id = "ag2", Name = "空组", ActionIds = { "ghost2" },
                    });
                });

                Check.True(ActionRemoval.RepairReferences(anchor), "启动修复清掉悬空成员");
                ActionGroupFile repaired = ActionGroupStore.Read(anchor);
                Check.Equal("act-a", string.Join(",", repaired.Groups[0].ActionIds), "真实动作保留");
                Check.Equal(0, repaired.Groups[1].ActionIds.Count, "全悬空的组变空但保留");
                Check.Equal(2, repaired.Groups.Count, "空组不被删除");

                ConfigStore.Initialize(anchor);
                ActionReferenceIndex.Invalidate();
                IReadOnlyList<ActionReferenceIndex.Option> options = ActionReferenceIndex.Options();
                Check.True(options.Any(o => o.Label == "动作组 · 截图工具"), "引用位置下拉含动作组选项");
                Check.True(options.Any(o => o.Label == "动作组 · 空组"), "空动作组也列出");
                IReadOnlyDictionary<string, string> labels = ActionReferenceIndex.DescribeAll();
                Check.Contains(labels.TryGetValue("act-a", out string? text) ? text : "", "动作组 · 截图工具",
                    "引用位置列显示动作组");
                Check.Equal("截图工具", ActionGroupOps.DescribeGroupsForAction("act-a", anchor),
                    "动作删除确认的动作组文案");
                Check.Equal("未加入", ActionGroupOps.DescribeGroupsForAction("act-b", anchor),
                    "未被动作组引用时的文案");

                // 删除动作组的影响清单读取面板 / 其它动作组引用
                ActionGroupDeletePlan? plan = ActionGroupOps.BuildDeletePlan("ag1", out string? planError, anchor);
                Check.True(plan != null && planError == null, "能生成删除影响清单");
                Check.Equal(1, plan!.Actions.Count, "清单只含实际存在的动作");
                Check.Contains(plan.Actions[0].DescribeOtherReferences(), "面板：全局 · 默认 · 开始", "清单含面板位置");

                // 删除单个动作：从所有动作组里摘掉该 Id，动作组本身保留
                Check.True(ActionRemoval.Remove("act-a"), "删除动作");
                ActionGroupFile afterRemove = ActionGroupStore.Read(anchor);
                Check.Equal(2, afterRemove.Groups.Count, "动作组不被删除");
                Check.Equal(0, afterRemove.Groups[0].ActionIds.Count, "被删动作从动作组摘掉");
                Check.True(ActionRegistry.FindById("act-a") == null, "动作已从动作库移除");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }
}
