using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;

namespace LTools.UnitConversion.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static string _tool = "";
    private static string _fixtures = "";

    private static string Old(string left, string right) => left + right;

    private static int Main(string[] args)
    {
        string cwd = Directory.GetCurrentDirectory();
        _tool = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(cwd, "tools", "unit-conversion", "bin", "Debug",
                "net10.0-windows10.0.19041.0", "LTools.UnitConversion.exe"));
        _fixtures = args.Length > 1
            ? Path.GetFullPath(args[1])
            : Path.GetFullPath(Path.Combine(cwd, "tools", "unit-conversion", "fixtures"));

        if (!File.Exists(_tool))
        {
            Console.Error.WriteLine("找不到转换工具：" + _tool);
            return 1;
        }
        if (!Directory.Exists(_fixtures))
        {
            Console.Error.WriteLine("找不到 fixtures：" + _fixtures);
            return 1;
        }

        try
        {
            TestMappingCatalogue();
            TestDryRun();
            TestSamplesFlag();
            TestConvertValidateIdempotentRollback();
            TestUnconvertible();
            TestCustomMapping();
            TestErrorExitCodes();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("测试异常：" + ex);
            _failed++;
        }

        Console.WriteLine($"unit-conversion tests: passed={_passed} failed={_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestMappingCatalogue()
    {
        string mappingPath = Path.Combine(_fixtures, "..", "mapping.json");
        JsonNode root = JsonNode.Parse(File.ReadAllText(mappingPath, Encoding.UTF8))!;
        JsonObject units = root["units"]!.AsObject();
        Check(units.Count == 25, "pilot 映射表正好 25 个旧单元");
        string[] oldKeys =
        {
            Old("ltools.note", "Read"), Old("ltools.note", "List"), Old("ltools.note", "Get"), Old("ltools.note", "Write"),
            Old("ltools.note", "Move"), Old("ltools.note", "Replace"), Old("ltools.note", "Delete"), Old("ltools.note", "Open"),
            Old("file.", "openFile"), Old("file.", "explorer"), Old("file.", "explorerPath"), Old("file.", "read"), Old("file.", "write"),
            Old("file.", "list"), Old("file.", "search"), Old("file.", "hash"), Old("file.", "select"), Old("file.", "selection"),
            Old("file.", "info"), Old("file.", "exists"), Old("file.", "operation"), Old("file.", "zip"), Old("path.", "parts"),
            Old("file.", "folderPath"), Old("file.", "tempPath"),
        };
        foreach (string key in oldKeys)
            Check(units.ContainsKey(key), "pilot 映射表包含旧 key：" + key);

        CheckMappingKeys(units[Old("file.", "list")]!.AsObject(), ["pattern", "recursive"], ["glob", "subfolders"]);
        CheckMappingKeys(units[Old("file.", "selection")]!.AsObject(), ["sort"], ["sortBy"]);
        CheckMappingKeys(units[Old("file.", "info")]!.AsObject(), ["isDirectory"], ["isFolder"]);
        CheckMappingKeys(units[Old("file.", "exists")]!.AsObject(), ["createTime", "isReadOnly", "isHidden"],
            ["created", "readOnly", "hidden"]);
        Check(units[Old("file.", "explorer")]!["operationMap"]!["show"]!.GetValue<string>() == "explorerShow",
            "explorer show -> explorerShow");
        Check(units[Old("file.", "explorer")]!["operationMap"]!["open"]!.GetValue<string>() == "explorerOpen",
            "explorer open -> explorerOpen");
        Check(units[Old("file.", "operation")]!["operationMap"]!["rename"]!.GetValue<string>() == "rename",
            "operation rename -> rename");
        Check(units[Old("file.", "zip")]!["operationMap"]!["unzip"]!.GetValue<string>() == "unzip",
            "zip unzip -> unzip");
        Check(units[Old("path.", "parts")]!["operationMap"]!["combine"]!.GetValue<string>() == "combine",
            "path parts combine -> combine");
        foreach (var pair in units)
        {
            JsonObject entry = pair.Value!.AsObject();
            Check(entry["defaults"] is JsonObject, pair.Key + " 含 defaults 字段");
            Check(entry["paramMap"] is JsonObject, pair.Key + " 含 paramMap 字段");
            Check(entry["outputMap"] is JsonObject, pair.Key + " 含 outputMap 字段");
            Check(entry["manual"] is JsonValue, pair.Key + " 含 manual 字段");
            Check(entry["unconvertible"] is JsonValue, pair.Key + " 含 unconvertible 字段");
        }

        // 自定义映射 fixture 覆盖 manual / unconvertible / defaults / coerce 分支。
        JsonNode custom = JsonNode.Parse(
            File.ReadAllText(Path.Combine(_fixtures, "custom-mapping.json"), Encoding.UTF8))!;
        JsonObject customUnits = custom["units"]!.AsObject();
        Check(customUnits["legacy.manual"]!["manual"]!.GetValue<string>().Length > 0, "custom manual 字段");
        Check(customUnits["legacy.unconvertible"]!["unconvertible"]!.GetValue<string>().Length > 0,
            "custom unconvertible 字段");
        Check(customUnits["legacy.read"]!["defaults"] is JsonObject, "custom defaults 字段");
        Check(customUnits["legacy.coerce"]!["paramMap"]!["max"] is JsonObject, "custom coerce 字段");
    }

    private static void CheckMappingKeys(JsonObject entry, string[] oldKeys, string[] newKeys)
    {
        JsonObject map = entry["paramMap"] is JsonObject param && oldKeys.Any(k => param.ContainsKey(k))
            ? param
            : entry["outputMap"]!.AsObject();
        for (int i = 0; i < oldKeys.Length; i++)
        {
            JsonNode? value = map[oldKeys[i]];
            string? actual = value?.GetValue<string>() ??
                             value?.AsObject()["key"]?.GetValue<string>();
            Check(actual == newKeys[i], $"{entry["to"]!["unit"]}#{entry["to"]!["operation"]} {oldKeys[i]} -> {newKeys[i]}");
        }
    }

    private static void TestDryRun()
    {
        string root = CopyFixture("convertible");
        var before = Snapshot(root);
        ToolRun run = RunTool($"--root \"{root}\" --dry-run");
        Check(run.ExitCode == 0, "dry-run 全部可转换退出码 0");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["mode"]!.GetValue<string>() == "dry-run", "报告 mode=dry-run");
        Check(report["scanned"]!.GetValue<int>() == 36, "dry-run scanned=36");
        Check(report["converted"]!.GetValue<int>() == 36, "dry-run converted=36");
        Check(report["unchanged"]!.GetValue<int>() == 0, "dry-run unchanged=0");
        Check(ListCount(report, "manual") == 0, "dry-run manual=0");
        Check(ListCount(report, "skipped") == 0, "dry-run skipped=0");
        Check(ListCount(report, "issues") == 0, "dry-run issues=0");
        Check(report["backupDir"] == null, "dry-run 不建备份");
        Check(!Directory.Exists(Path.Combine(root, "backups")), "dry-run 不创建 backups 目录");
        var after = Snapshot(root);
        Check(EqualSnapshots(before, after), "dry-run 不改动任何文件");

        var steps = report["files"]!.AsArray()
            .SelectMany(file => file!["steps"]!.AsArray())
            .Select(step => step!["from"]!.GetValue<string>() + "->" + step!["to"]!.GetValue<string>())
            .ToList();
        Check(steps.Contains(Old("file.", "list") + "->file#list"), "dry-run 报告 list 映射");
        Check(steps.Contains(Old("file.", "exists") + "->file#info"), "dry-run 报告 exists 映射");
        Check(steps.Contains(Old("file.", "explorer") + "->file#explorerShow"), "dry-run 报告默认 show 映射");
        Check(steps.Contains(Old("file.", "explorer") + "->file#explorerOpen"), "dry-run 报告 open 映射");
        Check(steps.Contains(Old("file.", "operation") + "->file#copy"), "dry-run 报告默认 copy 映射");
        Check(steps.Contains(Old("file.", "operation") + "->file#rename"), "dry-run 报告 rename 映射");
        Check(steps.Contains(Old("file.", "zip") + "->file#unzip"), "dry-run 报告 unzip 映射");
        Check(steps.Contains(Old("path.", "parts") + "->path#combine"), "dry-run 报告 combine 映射");
        Check(report["files"]!.AsArray().Any(f =>
            f!["file"]!.GetValue<string>() == "packages/action.ltact" &&
            f["status"]!.GetValue<string>() == "would-convert"), "dry-run 覆盖 .ltact");
        Check(report["files"]!.AsArray().Any(f =>
            f!["file"]!.GetValue<string>() == "packages/group.ltag" &&
            f["status"]!.GetValue<string>() == "would-convert"), "dry-run 覆盖 .ltag");
        Check(report["files"]!.AsArray().Any(f =>
            f!["file"]!.GetValue<string>() == "staging/01JCONVERTDRAFT00000000001/program.json"),
            "dry-run 覆盖 staging");
        Check(report["files"]!.AsArray().Any(f =>
            f!["file"]!.GetValue<string>() == "subactions/subold.json"), "dry-run 覆盖 subactions");
        Check(report["files"]!.AsArray().All(f =>
            !f!["file"]!.GetValue<string>().StartsWith("docs/", StringComparison.Ordinal) &&
            f["file"]!.GetValue<string>() != "LTools.example.json"), "默认不扫描仓库样例");
    }

    private static void TestSamplesFlag()
    {
        string root = CopyFixture("convertible");
        ToolRun run = RunTool($"--root \"{root}\" --dry-run --include-samples --report \"{Path.Combine(root, "..", "samples-report.json")}\"");
        Check(run.ExitCode == 0, "--include-samples 退出码 0");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["scanned"]!.GetValue<int>() == 38, "--include-samples 多扫 2 个样例步骤");
        Check(File.Exists(Path.Combine(root, "..", "samples-report.json")), "--report 写出报告文件");
    }

    private static void TestConvertValidateIdempotentRollback()
    {
        string fixture = Path.Combine(_fixtures, "convertible");
        string root = CopyFixture("convertible");
        var before = Snapshot(root);
        ToolRun run = RunTool($"--root \"{root}\" --yes");
        Check(run.ExitCode == 0, "真实转换退出码 0");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["mode"]!.GetValue<string>() == "convert", "真实转换 mode=convert");
        Check(report["converted"]!.GetValue<int>() == 36, "真实转换 converted=36");
        string backupRel = report["backupDir"]?.GetValue<string>() ?? "";
        Check(backupRel.StartsWith("backups/unit-conversion/", StringComparison.Ordinal),
            "备份路径在 backups/unit-conversion/<时间戳>");
        string backupDir = Path.Combine(root, backupRel.Replace('/', Path.DirectorySeparatorChar));
        Check(File.Exists(Path.Combine(backupDir, "manifest.json")), "备份含 manifest.json");
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(backupDir, "manifest.json"), Encoding.UTF8))!;
        Check(manifest["files"]!.AsArray().Count == 5, "备份清单含本次改写的 5 个文件");
        foreach (JsonNode? item in manifest["files"]!.AsArray())
        {
            string rel = item!["path"]!.GetValue<string>();
            string source = Path.Combine(fixture, rel.Replace('/', Path.DirectorySeparatorChar));
            string backupFile = Path.Combine(backupDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Check(File.Exists(backupFile), "备份文件存在：" + rel);
            Check(HashFile(source) == HashFile(backupFile), "备份哈希等于原件：" + rel);
        }
        Check(File.Exists(Path.Combine(root, "unit-conversion-report.json")), "默认报告写入 root");

        // 动作 JSON：所有 25 个旧 key 都消失，参数/输出按映射改名。
        string actionPath = Path.Combine(root, "actions", "01JCONVERTACTION0000000001", "action.json");
        string actionText = File.ReadAllText(actionPath, Encoding.UTF8);
        ActionDto action = JsonSerializer.Deserialize<ActionDto>(actionText, ConfigBundle.Options)!;
        Check(action.Program != null, "转换后的动作可反序列化");
        string[] oldKeys = { Old("ltools.note", "Read"), Old("ltools.note", "List"), Old("file.", "openFile"), Old("file.", "explorer"), Old("file.", "read"), Old("file.", "list"), Old("file.", "info"), Old("file.", "exists"), Old("file.", "operation"), Old("file.", "zip"), Old("path.", "parts"), Old("file.", "folderPath"), Old("file.", "tempPath") };
        foreach (string old in oldKeys)
            Check(!actionText.Contains("\"" + old + "\"", StringComparison.Ordinal), "转换后无旧 key：" + old);
        Step listStep = action.Program!.Steps[14];
        Check(listStep.Unit == "file" && listStep.In["operation"].Literal.AsText() == "list", "list -> file#list");
        Check(listStep.In.ContainsKey("glob") && listStep.In.ContainsKey("subfolders"), "list glob/subfolders");
        Check(!listStep.In.ContainsKey("pattern") && !listStep.In.ContainsKey("recursive"), "list 去掉旧键");
        Check(action.Program.Steps[9].In["operation"].Literal.AsText() == "explorerShow", "explorer 默认 -> explorerShow");
        Check(action.Program.Steps[10].In["operation"].Literal.AsText() == "explorerOpen", "explorer open -> explorerOpen");
        Check(action.Program.Steps[18].In.ContainsKey("sortBy") && !action.Program.Steps[18].In.ContainsKey("sort"),
            "selection sort -> sortBy");
        Check(action.Program.Steps[19].Out.ContainsKey("isFolder") && !action.Program.Steps[19].Out.ContainsKey("isDirectory"),
            "info out isDirectory -> isFolder");
        Check(action.Program.Steps[20].Out.ContainsKey("created") && action.Program.Steps[20].Out.ContainsKey("readOnly") &&
              action.Program.Steps[20].Out.ContainsKey("hidden"), "exists 输出规范名");
        Check(action.Program.Steps[21].In["operation"].Literal.AsText() == "copy", "operation 默认 -> copy");
        Check(action.Program.Steps[22].In["operation"].Literal.AsText() == "rename", "operation rename");
        Check(action.Program.Steps[23].In["operation"].Literal.AsText() == "unzip", "zip unzip");
        Check(action.Program.Steps[24].Unit == "path" && action.Program.Steps[24].In["operation"].Literal.AsText() == "combine",
            "path parts combine -> path#combine");
        Check(action.Program.Steps[25].Unit == "path" && action.Program.Steps[25].In["operation"].Literal.AsText() == "folder",
            "folderPath -> path#folder");
        Check(action.Program.Steps[26].Unit == "path" && action.Program.Steps[26].In["operation"].Literal.AsText() == "tempPath",
            "tempPath -> path#tempPath");
        Check(action.Program.SubActions[0].Steps[0].Unit == "file" &&
              action.Program.SubActions[0].Steps[0].In["operation"].Literal.AsText() == "read",
            "动作内子动作一并转换");

        // 重新计算 ProgramText 往返与校验。
        string text = ProgramText.Write(action.Program);
        Check(ProgramText.TryParse(text, out ActionProgram roundtrip, out string? parseError),
            "ProgramText 可解析：" + parseError);
        Check(ProgramText.Write(roundtrip) == text, "ProgramText 往返一致");
        ActionValidationResult validation = ActionValidator.Validate(action.Program);
        Check(validation.Ok, "转换后 ActionValidator 无 error：" +
                             string.Join(" | ", validation.Issues.Where(i => i.Severity == IssueSeverity.error).Select(i => i.Message)));

        // 公共子动作。
        string subPath = Path.Combine(root, "subactions", "subold.json");
        SubActionDef sub = JsonSerializer.Deserialize<SubActionDef>(
            File.ReadAllText(subPath, Encoding.UTF8), SubActionStore.JsonOptions)!;
        Check(sub.Steps[0].Unit == "file" && sub.Steps[0].In["operation"].Literal.AsText() == "read",
            "公共子动作转换");
        string stepText = StepText.Write(sub.Steps);
        Check(StepText.TryParse(stepText, out List<Step> subRoundtrip, out string? subError),
            "StepText 可解析：" + subError);
        Check(StepText.Write(subRoundtrip) == stepText, "StepText 往返一致");
        Check(ActionValidator.ValidateSubAction(sub).Ok, "转换后子动作校验通过");

        // 草稿。
        string draftPath = Path.Combine(root, "staging", "01JCONVERTDRAFT00000000001", "program.json");
        ActionProgram draft = JsonSerializer.Deserialize<ActionProgram>(
            File.ReadAllText(draftPath, Encoding.UTF8), DraftStore.Json)!;
        Check(draft.Steps[0].Unit == "ltools.note" && draft.Steps[0].In["operation"].Literal.AsText() == "read",
            "草稿 note read 转换");
        Check(draft.Steps[1].Unit == "path" && draft.Steps[1].In["operation"].Literal.AsText() == "parse",
            "草稿 path parts 默认 -> parse");
        Check(ProgramText.TryParse(ProgramText.Write(draft), out _, out _), "草稿 ProgramText 往返可解析");

        // 动作包。
        using (ZipArchive zip = ZipFile.OpenRead(Path.Combine(root, "packages", "action.ltact")))
        {
            ZipArchiveEntry entry = zip.GetEntry("action.json")!;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            ActionDto packaged = JsonSerializer.Deserialize<ActionDto>(reader.ReadToEnd(), ConfigBundle.Options)!;
            Check(packaged.Program!.Steps[0].Unit == "file" &&
                  packaged.Program.Steps[0].In["operation"].Literal.AsText() == "read",
                ".ltact 动作转换");
            ZipArchiveEntry subEntry = zip.GetEntry("subactions/d0/subaction.json")!;
            using var subReader = new StreamReader(subEntry.Open(), Encoding.UTF8);
            SubActionDef packagedSub = JsonSerializer.Deserialize<SubActionDef>(
                subReader.ReadToEnd(), SubActionStore.JsonOptions)!;
            Check(packagedSub.Steps[0].Unit == "path", ".ltact 子动作转换");
            Check(zip.GetEntry("manifest.json") != null, ".ltact 保留 manifest");
        }
        using (ZipArchive zip = ZipFile.OpenRead(Path.Combine(root, "packages", "group.ltag")))
        {
            ZipArchiveEntry entry = zip.GetEntry("actions/a0/action.json")!;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            ActionDto packaged = JsonSerializer.Deserialize<ActionDto>(reader.ReadToEnd(), ConfigBundle.Options)!;
            Check(packaged.Program!.Steps[0].Unit == "path" &&
                  packaged.Program.Steps[0].In["operation"].Literal.AsText() == "folder",
                ".ltag 动作转换 1");
            Check(packaged.Program.Steps[1].Unit == "file" &&
                  packaged.Program.Steps[1].In["operation"].Literal.AsText() == "mkdir",
                ".ltag 动作转换 2");
        }

        // 幂等。
        ToolRun again = RunTool($"--root \"{root}\" --yes");
        Check(again.ExitCode == 0, "二次运行退出码 0");
        JsonNode reportAgain = ParseReport(again.Stdout);
        Check(reportAgain["converted"]!.GetValue<int>() == 0, "二次运行 converted=0");
        Check(reportAgain["unchanged"]!.GetValue<int>() == 36, "二次运行 unchanged=36");
        Check(reportAgain["backupDir"] == null, "二次运行不产生新备份");
        Check(Directory.GetDirectories(Path.Combine(root, "backups", "unit-conversion")).Length == 1,
            "二次运行备份目录仍为 1 个");

        // 回滚。
        ToolRun rollback = RunTool($"--rollback \"{backupDir}\"");
        Check(rollback.ExitCode == 0, "rollback 退出码 0");
        var afterRollback = Snapshot(root, ignore: ["unit-conversion-report.json", "backups/"]);
        Check(EqualSnapshots(before, afterRollback), "rollback 后文件与转换前一致");
    }

    private static void TestUnconvertible()
    {
        string root = CopyFixture("unconvertible");
        string reportPath = Path.Combine(root, "..", "unconvertible-report.json");
        ToolRun dry = RunTool($"--root \"{root}\" --dry-run --report \"{reportPath}\"");
        Check(dry.ExitCode == 2, "unconvertible dry-run 退出码 2");
        JsonNode report = ParseReport(dry.Stdout);
        Check(report["scanned"]!.GetValue<int>() == 4, "unconvertible scanned=4");
        Check(report["converted"]!.GetValue<int>() == 2, "unconvertible converted=2");
        Check(report["unchanged"]!.GetValue<int>() == 2, "unconvertible unchanged=2");
        Check(ListCount(report, "manual") == 1 &&
              report["manual"]![0]!["unit"]!.GetValue<string>() == Old("file.", "operation") &&
              report["manual"]![0]!["path"]!.GetValue<string>() == "steps/0", "动态 operation 进 manual");
        Check(ListCount(report, "skipped") == 1 &&
              report["skipped"]![0]!["unit"]!.GetValue<string>() == "my.custom", "未知旧 key 进 skipped");
        Check(ListCount(report, "issues") == 1 &&
              report["issues"]![0]!["kind"]!.GetValue<string>() == "unknown_param" &&
              report["issues"]![0]!["path"]!.GetValue<string>() == "steps/2/in/bogus", "未知参数进 issues");
        Check(File.Exists(reportPath), "dry-run --report 写出外部报告");
        Check(!Directory.Exists(Path.Combine(root, "backups")), "dry-run 不建备份");

        ToolRun real = RunTool($"--root \"{root}\" --yes --report \"{Path.Combine(root, "..", "unconvertible-real-report.json")}\"");
        Check(real.ExitCode == 2, "unconvertible 真实转换退出码 2");
        JsonNode realReport = ParseReport(real.Stdout);
        string backupRel = realReport["backupDir"]?.GetValue<string>() ?? "";
        Check(backupRel.Length > 0 && Directory.Exists(Path.Combine(root, backupRel)), "退出码 2 仍备份已改文件");
        string actionText = File.ReadAllText(
            Path.Combine(root, "actions", "01JMANUALACTION00000000001", "action.json"), Encoding.UTF8);
        Check(actionText.Contains("\"unit\": \"ltools.note\"", StringComparison.Ordinal) ||
              actionText.Contains("\"unit\":\"ltools.note\"", StringComparison.Ordinal), "可转换步骤照常转换");
        Check(actionText.Contains(Old("file.", "operation"), StringComparison.Ordinal), "动态 operation 步骤保留待人工");
        Check(actionText.Contains("my.custom", StringComparison.Ordinal), "未知旧 key 步骤保留");
    }

    private static void TestCustomMapping()
    {
        string root = CopyFixture("custom-root");
        string mapping = Path.Combine(_fixtures, "custom-mapping.json");
        string reportPath = Path.Combine(root, "..", "custom-report.json");
        ToolRun run = RunTool($"--root \"{root}\" --mapping \"{mapping}\" --yes --report \"{reportPath}\"");
        Check(run.ExitCode == 2, "custom mapping manual 退出码 2");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["converted"]!.GetValue<int>() == 2, "custom mapping converted=2");
        Check(ListCount(report, "manual") == 2, "custom mapping manual=2");
        var manualUnits = report["manual"]!.AsArray().Select(m => m!["unit"]!.GetValue<string>()).ToHashSet();
        Check(manualUnits.Contains("legacy.manual") && manualUnits.Contains("legacy.unconvertible"),
            "mapping manual / unconvertible 都进报告");
        string actionText = File.ReadAllText(
            Path.Combine(root, "actions", "01JCUSTOMACTION000000000001", "action.json"), Encoding.UTF8);
        ActionDto action = JsonSerializer.Deserialize<ActionDto>(actionText, ConfigBundle.Options)!;
        Step read = action.Program!.Steps[0];
        Check(read.Unit == "file" && read.In["operation"].Literal.AsText() == "read", "custom legacy.read 转换");
        Check(read.In.ContainsKey("encoding") && read.In["encoding"].Literal.AsText() == "gbk",
            "defaults 补充 encoding=gbk");
        Step list = action.Program.Steps[1];
        Check(list.Unit == "file" && list.In["operation"].Literal.AsText() == "list", "custom legacy.coerce 转换");
        Check(list.In["limit"].Kind == StepArgKind.literal && list.In["limit"].Literal.Kind == ValueKind.number &&
              Math.Abs(list.In["limit"].Literal.AsNumber() - 15) < 0.0001, "coerce max -> limit(number 15)");
        Check(list.In["include"].Literal.AsText() == "files", "coerce hiddenFlag -> include(text)");
        Check(action.Program.Steps[2].Unit == "legacy.manual" && action.Program.Steps[3].Unit == "legacy.unconvertible",
            "manual / unconvertible 步骤保留原样");
    }

    private static void TestErrorExitCodes()
    {
        ToolRun missingRoot = RunTool("--dry-run");
        Check(missingRoot.ExitCode == 1, "缺少 --root 退出码 1");
        string noRoot = Path.Combine(Path.GetTempPath(), "ltools-no-such-" + Guid.NewGuid().ToString("N"));
        ToolRun badRoot = RunTool($"--root \"{noRoot}\" --dry-run");
        Check(badRoot.ExitCode == 1, "root 不存在退出码 1");
        string convertibleRoot = CopyFixture("convertible");
        string noMapping = Path.Combine(_fixtures, "no-such-mapping.json");
        ToolRun badMapping = RunTool($"--root \"{convertibleRoot}\" --mapping \"{noMapping}\" --dry-run");
        Check(badMapping.ExitCode == 1, "mapping 不存在退出码 1");
        string noBackup = Path.Combine(_fixtures, "no-such-backup");
        ToolRun badRollback = RunTool($"--rollback \"{noBackup}\"");
        Check(badRollback.ExitCode == 1, "rollback 不存在退出码 1");

        // 映射表自检：目标操作必须存在。
        string invalidMapping = Path.Combine(Path.GetTempPath(), "ltools-invalid-mapping-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(invalidMapping, """
        {
          "schemaVersion": 1,
          "sourceVersion": "invalid",
          "targetVersion": "161",
          "units": {
            "legacy.invalid": {
              "to": { "unit": "file", "operation": "noSuchOperation" },
              "inputs": ["path"],
              "outputs": ["text"],
              "paramMap": {},
              "outputMap": {},
              "defaults": {}
            }
          }
        }
        """, Encoding.UTF8);
        ToolRun invalid = RunTool($"--root \"{CopyFixture("convertible")}\" --mapping \"{invalidMapping}\" --dry-run");
        Check(invalid.ExitCode == 1, "映射表目标操作不存在退出码 1");
        File.Delete(invalidMapping);
    }

    private sealed record ToolRun(int ExitCode, string Stdout, string Stderr);

    private static ToolRun RunTool(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _tool,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        using Process process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new ToolRun(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static JsonNode ParseReport(string stdout)
    {
        int start = stdout.IndexOf('{');
        if (start < 0) throw new InvalidOperationException("工具没有输出 JSON：" + stdout);
        return JsonNode.Parse(stdout[start..]) ?? throw new InvalidOperationException("报告为空");
    }

    private static int ListCount(JsonNode report, string name) =>
        report[name] is JsonArray array ? array.Count : 0;

    private static string CopyFixture(string name)
    {
        string source = Path.Combine(_fixtures, name);
        string target = Path.Combine(Path.GetTempPath(), "opencode", "unit-conversion-tests",
            Guid.NewGuid().ToString("N"));
        CopyDirectory(source, target);
        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static Dictionary<string, string> Snapshot(string root, string[]? ignore = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (ignore != null && ignore.Any(prefix =>
                    rel.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                continue;
            result[rel] = HashFile(file);
        }
        return result;
    }

    private static bool EqualSnapshots(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var pair in a)
            if (!b.TryGetValue(pair.Key, out string? hash) || hash != pair.Value)
                return false;
        return true;
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void Check(bool condition, string label)
    {
        if (condition)
        {
            _passed++;
            return;
        }
        _failed++;
        Console.Error.WriteLine("FAIL: " + label);
    }
}
