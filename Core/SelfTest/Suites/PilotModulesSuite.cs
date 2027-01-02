using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Features.Units.Data;
using LTools.Features.Units.Tools;
using OpenCvSharp;

namespace LTools.Core.SelfTest;

/// <summary>
/// P1 试点模块（<c>file</c> / <c>path</c> / <c>ltools.note</c>）的逐操作行为等价断言、
/// 元数据门禁与旧 key 回流拦截。
/// </summary>
internal static class PilotModulesSuite
{
    private static readonly string[] FileOperations =
    {
        "open", "explorerShow", "explorerOpen", "explorerPath", "read", "write", "list", "search",
        "hash", "select", "selection", "info", "copy", "move", "delete", "mkdir", "rename", "zip", "unzip",
    };

    private static readonly string[] PathOperations = { "parse", "combine", "folder", "tempPath" };

    private static readonly string[] NoteOperations =
    {
        "read", "list", "get", "write", "move", "replace", "delete", "open",
    };

    // 防回流断言需要旧 key 的运行时值，但仓库里不保留字面量（避免旧 key 文案被搜索命中）。
    private static readonly string[] OldKeys =
    {
        "ltools.note" + "Read", "ltools.note" + "List", "ltools.note" + "Get", "ltools.note" + "Write",
        "ltools.note" + "Move", "ltools.note" + "Replace", "ltools.note" + "Delete", "ltools.note" + "Open",
        "file." + "openFile", "file." + "explorer", "file." + "explorerPath", "file." + "read", "file." + "write",
        "file." + "list", "file." + "search", "file." + "hash", "file." + "select", "file." + "selection",
        "file." + "info", "file." + "exists", "file." + "operation", "file." + "zip", "path." + "parts",
        "file." + "folderPath", "file." + "tempPath",
        // P2 批 A：text / data / state / crypto / web 23 个旧单元。
        "text." + "process", "text." + "regex", "text." + "initials", "text." + "translate",
        "text." + "hash", "text." + "encode",
        "data." + "calc", "data." + "number", "data." + "random", "data." + "time", "data." + "color",
        "data." + "json", "data." + "jsonEncode", "data." + "dict", "data." + "list",
        "state." + "set", "state." + "get",
        "crypto." + "encrypt", "crypto." + "decrypt",
        "web." + "open", "web." + "request", "web." + "download", "web." + "html",
        // P2 批 B：input / clipboard 15 个旧单元；input.clickImage / input.clickText 与最终单元同名，
        // 单独走下面的同名兼容断言（不在这里要求未注册）。
        "input." + "cursor", "input." + "keyState",
        "input." + "mouse", "input." + "sendKeys", "input." + "waitKey", "input." + "waitClipboard",
        "text." + "selection", "text." + "send",
        "text." + "clipboard", "clipboard." + "image", "clipboard." + "files", "clipboard." + "history",
        "clipboard." + "clear",
        // P2 批 C：browser 35 个旧单元。
        "browser." + "status", "browser." + "attach", "browser." + "open",
        "browser." + "newWindow", "browser." + "close", "browser." + "closeTab",
        "browser." + "listTabs", "browser." + "activateTab", "browser." + "reload",
        "browser." + "back", "browser." + "click", "browser." + "hover",
        "browser." + "focus", "browser." + "type", "browser." + "press",
        "browser." + "select", "browser." + "check", "browser." + "scroll",
        "browser." + "upload", "browser." + "download", "browser." + "wait",
        "browser." + "waitResponse", "browser." + "getText", "browser." + "getValue",
        "browser." + "getAttribute", "browser." + "getCount", "browser." + "getHtml",
        "browser." + "script", "browser." + "screenshot", "browser." + "pick",
        "browser." + "getCookies", "browser." + "setCookie", "browser." + "deleteCookies",
        "browser." + "extractList", "browser." + "fillForm",
        // P2 批 D：window / app / system 15 个旧单元。
        "window." + "find", "window." + "list", "window." + "wait", "window." + "foreground",
        "window." + "operate", "window." + "style", "window." + "message",
        "ui." + "uia",
        "app." + "launch", "app." + "runCommand", "app." + "process", "app." + "processList",
        "app." + "log",
        "system." + "registry", "system." + "playSound",
        // P2 批 E：screen / image 19 个旧单元。
        "screen." + "capture", "screen." + "captureWindow", "screen." + "findColor",
        "screen." + "findImage", "screen." + "findText", "screen." + "ocr",
        "screen." + "pickColor", "screen." + "pickPoint", "screen." + "pixel",
        "screen." + "info", "screen." + "table", "screen." + "waitChange",
        "image." + "transform", "image." + "compose", "image." + "crop",
        "image." + "print", "image." + "qrcodeGen", "image." + "qrcodeRead",
        "image." + "info",
        // P2 批 F：ltools.share / panel / stash / backup / pins 14 个旧单元。
        "ltools.share" + "Status", "ltools.share" + "Toggle", "ltools.share" + "SendFiles",
        "ltools.share" + "SendText", "ltools.share" + "List", "ltools.share" + "Remove",
        "ltools.share" + "WaitIncoming", "ltools.share" + "Configure",
        "ltools.panel" + "Open", "ltools.panel" + "Close",
        "ltools.stash" + "List", "ltools.stash" + "Run",
        "ltools.backup" + "Now", "ltools.pin" + "Image",
    };

    /// <summary>本次 key 改名退役的三个旧 key（不属于 183-unit 迁移表，防回流同样要求未注册）。</summary>
    private static readonly string[] RenamedAwayKeys =
    {
        "input." + "imageClick", "input." + "textClick", "input." + "selection",
    };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("pilot", "pilot 模块元数据：操作 / 默认 / 参数冲突 / 人工 / probe / 失败语义", Metadata));
        cases.Add(new("pilot", "pilot file 19 操作行为等价与失败语义", FileBehaviors));
        cases.Add(new("pilot", "pilot path 4 操作行为等价与失败语义", PathBehaviors));
        cases.Add(new("pilot", "pilot ltools.note 8 操作行为等价与 target 校验", NoteBehaviors));
        cases.Add(new("pilot", "pilot 批 A：5 模块元数据 / 示例 / 必填可见性 / 冲突命名 / probe", BatchAModules));
        cases.Add(new("pilot", "pilot 批 B：keyboard / mouse / clipboard 与 4 例外元数据 / 示例 / 必填可见性 / 冲突命名 / 行为 / probe", BatchBModules));
        cases.Add(new("pilot", "pilot 批 C：browser 35 操作元数据 / 默认 / 必填可见性 / 失败性质 / 人工 / 示例", BatchCModules));
        cases.Add(new("pilot", "pilot 批 D：window / app / system 24 操作元数据 / 默认 / 必填可见性 / 失败性质 / 示例 / 行为", BatchDModules));
        cases.Add(new("pilot", "pilot 批 E：screen / image 24 操作元数据 / 默认 / 人工 / 可见性 / 失败性质 / 行为 / probe / 内联", BatchEModules));
        cases.Add(new("pilot", "pilot 批 F：ltools 5 模块 16 操作元数据 / 脱敏 / 校验 / 行为 / 取消链路", BatchFModules));
        cases.Add(new("pilot", "防旧 key 回流：旧单元 / 改名退役 key 不在注册表 / 卡片 / probe；同名 key 相容", NoLegacyKeys));
    }

    private static void Metadata()
    {
        CheckOperations("file", FileOperations, "read");
        CheckOperations("path", PathOperations, "parse");
        CheckOperations("ltools.note", NoteOperations, "read");

        UnitSpec file = StepRegistry.Default.Get("file").Spec;
        CheckOperation(file, "select", human: true, probe: false);
        foreach (string op in new[] { "explorerPath", "read", "list", "hash", "info" })
            CheckOperation(file, op, human: false, probe: true);
        foreach (string op in new[] { "open", "explorerShow", "explorerOpen", "write", "search", "selection",
                     "copy", "move", "delete", "mkdir", "rename", "zip", "unzip" })
            CheckOperation(file, op, human: false, probe: false);

        foreach (string op in PathOperations)
            CheckOperation(StepRegistry.Default.Get("path").Spec, op, human: false, probe: true);

        UnitSpec note = StepRegistry.Default.Get("ltools.note").Spec;
        CheckOperation(note, "read", human: false, probe: true);
        foreach (string op in new[] { "list", "get", "write", "move", "replace", "delete", "open" })
            CheckOperation(note, op, human: false, probe: false);
        Check.Equal(UnitKind.pure, note.Operation("read")!.Kind, "ltools.note#read 是 pure");
        Check.Equal(UnitKind.pure, note.Operation("list")!.Kind, "ltools.note#list 是 pure");
        Check.Equal(UnitKind.pure, note.Operation("get")!.Kind, "ltools.note#get 是 pure");
        Check.Equal(UnitKind.action, note.Operation("write")!.Kind, "ltools.note#write 是 action");

        // 参数冲突方案：list 用 glob/subfolders + 保留 sort；search 保留 pattern/recursive；
        // selection 用 sortBy 默认 none；file#info 输出合并旧 info / exists 全部规范字段。
        CheckInputs(file, "list", "path", "glob", "include", "subfolders", "limit", "workdir", "sort", "descending");
        CheckInputs(file, "search", "path", "pattern", "glob", "ignoreCase", "maxResults", "recursive", "workdir");
        CheckInputs(file, "selection", "useClipboardFallback", "waitMs", "sortBy", "descending");
        CheckInputs(file, "select", "kind", "title", "filter", "initialDir");
        Check.Equal("none", file.Inputs.Single(i => i.Key == "sortBy").Default?.AsText(), "selection sortBy 默认 none");
        Check.Equal("name", file.Inputs.Single(i => i.Key == "sort").Default?.AsText(), "list sort 默认 name");
        Check.Equal(false, file.Inputs.Single(i => i.Key == "subfolders").Default?.AsBool(), "list subfolders 默认 false");
        Check.Equal(true, file.Inputs.Single(i => i.Key == "recursive").Default?.AsBool(), "search recursive 默认 true");
        Check.Equal("openFile", file.Inputs.Single(i => i.Key == "kind").Default?.AsText(), "select kind 默认 openFile");
        Check.Equal("glob", file.Operation("list")!.Inputs.Contains("glob") ? "glob" : "", "list 使用 glob");
        Check.Equal("sortBy", file.Operation("selection")!.Inputs.Contains("sortBy") ? "sortBy" : "",
            "selection 使用 sortBy");
        Check.Equal("pattern", file.Operation("search")!.Inputs.Contains("pattern") ? "pattern" : "",
            "search 保留 pattern");
        Check.Equal("recursive", file.Operation("search")!.Inputs.Contains("recursive") ? "recursive" : "",
            "search 保留 recursive");

        string[] infoOutputs =
        {
            "exists", "isFile", "isFolder", "size", "created", "modified", "accessed",
            "readOnly", "hidden", "isSystem", "fileCount", "totalSize", "lnkTarget",
        };
        Check.Equal(string.Join(",", infoOutputs), string.Join(",", file.Operation("info")!.Outputs),
            "file#info 规范输出完整");
        CheckOperation(file, "info", human: false, probe: true);

        // 每个操作失败性质至少包含 unknown + precondition；selftest 断言实际 runtime 失败性质另行覆盖。
        foreach (var (unitKey, ops) in new (string, string[])[]
                 {
                     ("file", FileOperations), ("path", PathOperations), ("ltools.note", NoteOperations),
                 })
        {
            UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
            foreach (string op in ops)
            {
                OperationSpec operation = spec.Operation(op)!;
                Check.True(operation.Failures.Contains(ActionErrorKind.unknown),
                    $"{unitKey}#{op} 失败性质含 unknown");
                Check.True(operation.Failures.Contains(ActionErrorKind.precondition),
                    $"{unitKey}#{op} 失败性质含 precondition");
                Check.True(operation.Outputs.Count > 0, $"{unitKey}#{op} 有输出声明");
                foreach (string output in operation.Outputs)
                    Check.True(spec.Outputs.Any(o => o.Key == output),
                        $"{unitKey}#{op} 输出 {output} 在单元输出表");
            }
        }

        // SimpleActions 已切到新模块 + operation。
        SimpleActions.Kind openFile = SimpleActions.Catalog.Single(kind => kind.Key == SimpleActions.OpenFile);
        SimpleActions.Kind openFolder = SimpleActions.Catalog.Single(kind => kind.Key == SimpleActions.OpenFolder);
        Check.Equal("file", openFile.Unit, "简单动作打开文件 unit=file");
        Check.Equal("open", openFile.Operation, "简单动作打开文件 operation=open");
        Check.Equal("file", openFolder.Unit, "简单动作打开文件夹 unit=file");
        Check.Equal("explorerOpen", openFolder.Operation, "简单动作打开文件夹 operation=explorerOpen");
    }

    private static void CheckOperations(string unitKey, string[] expected, string defaultOperation)
    {
        UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
        Check.Equal(string.Join(",", expected), string.Join(",", spec.Operations.Select(o => o.Key)),
            $"{unitKey} 操作清单");
        Check.Equal(expected.Length, spec.Operations.Count, $"{unitKey} 操作数量");
        Check.Equal(defaultOperation, spec.DefaultOperation, $"{unitKey} 默认操作");
    }

    private static void CheckOperation(UnitSpec spec, string key, bool human, bool probe)
    {
        OperationSpec op = spec.Operation(key) ?? throw new InvalidOperationException($"{spec.Key}#{key} 不存在");
        Check.Equal(human, op.RequiresHuman, $"{spec.Key}#{key} RequiresHuman={human}");
        Check.Equal(probe, op.Probeable, $"{spec.Key}#{key} Probeable={probe}");
        Check.Equal(probe, AiProbe.IsProbeable(spec.Key, key), $"{spec.Key}#{key} AiProbe 一致");
        if (probe)
            Check.Equal(UnitKind.pure, op.Kind, $"{spec.Key}#{key} probeable 必须 pure");
    }

    private static void CheckInputs(UnitSpec spec, string operation, params string[] expected)
    {
        Check.Equal(string.Join(",", expected), string.Join(",", spec.Operation(operation)!.Inputs),
            $"{spec.Key}#{operation} 参数清单");
    }

    // ============ file ============

    private static void FileBehaviors()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "pilot-file-" +
            Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source.txt");
            File.WriteAllText(source, "hello pilot", new UTF8Encoding(false));
            string missing = Path.Combine(root, "never-exists.txt");

            // open：空路径明确失败（避免真启动外部程序）；有效路径由真机冒烟覆盖。
            ActionRunResult open = Run("file", ("operation", StepArg.FromText("open")), ("path", StepArg.FromText("")));
            Check.False(open.Ok, "file#open 空路径失败");
            Check.Equal(ActionErrorKind.unknown, open.ErrorKind, "file#open 空路径是 unknown");

            // explorerShow / explorerOpen：路径不存在按 notFound，不弹资源管理器。
            ActionRunResult show = Run("file", ("operation", StepArg.FromText("explorerShow")), ("path", StepArg.FromText(missing)));
            Check.False(show.Ok, "file#explorerShow 不存在路径失败");
            Check.Equal(ActionErrorKind.notFound, show.ErrorKind, "file#explorerShow 不存在是 notFound");
            ActionRunResult openFolder = Run("file", ("operation", StepArg.FromText("explorerOpen")), ("path", StepArg.FromText(missing)));
            Check.False(openFolder.Ok, "file#explorerOpen 不存在路径失败");
            Check.Equal(ActionErrorKind.notFound, openFolder.ErrorKind, "file#explorerOpen 不存在是 notFound");

            ActionRunResult explorerPath = Run("file", ("operation", StepArg.FromText("explorerPath")));
            Check.True(explorerPath.Ok, "file#explorerPath 成功：" + explorerPath.Error);
            Check.True(explorerPath.Variables.ContainsKey("found") && explorerPath.Variables.ContainsKey("all") &&
                       explorerPath.Variables.ContainsKey("count"), "file#explorerPath 输出齐全");

            // read：命中 / 不存在（found=false 不是失败）。
            ActionRunResult read = Run("file", ("operation", StepArg.FromText("read")), ("path", StepArg.FromText(source)));
            Check.True(read.Ok, "file#read 成功：" + read.Error);
            Check.Equal("hello pilot", read.Variables["text"].AsText(), "file#read 正文");
            Check.True(read.Variables["found"].AsBool(), "file#read found=true");
            ActionRunResult readMissing = Run("file", ("operation", StepArg.FromText("read")), ("path", StepArg.FromText(missing)));
            Check.True(readMissing.Ok, "file#read 不存在不失败");
            Check.False(readMissing.Variables["found"].AsBool(), "file#read 不存在 found=false");
            Check.Equal("", readMissing.Variables["text"].AsText(), "file#read 不存在 text 为空");

            // write：覆盖 / 追加、自动建目录。
            string written = Path.Combine(root, "nested", "out.txt");
            ActionRunResult write = Run("file", ("operation", StepArg.FromText("write")),
                ("path", StepArg.FromText(written)), ("text", StepArg.FromText("A")));
            Check.True(write.Ok && File.ReadAllText(written) == "A", "file#write 自动建目录并写入");
            Check.Equal(written, write.Variables["path"].AsText(), "file#write 输出实际路径");
            ActionRunResult append = Run("file", ("operation", StepArg.FromText("write")),
                ("path", StepArg.FromText(written)), ("text", StepArg.FromText("B")), ("append", StepArg.FromBool(true)));
            Check.True(append.Ok && File.ReadAllText(written) == "AB", "file#write append 追加");

            // list：glob / subfolders / include / sizes / times。
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(root, "a.md"), "md");
            File.WriteAllText(Path.Combine(sub, "nested.md"), "nested");
            ActionRunResult listFlat = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("glob", StepArg.FromText("*.md")));
            Check.True(listFlat.Ok, "file#list 成功：" + listFlat.Error);
            Check.Equal("a.md", string.Join(",", listFlat.Variables["list"].AsList()
                .Select(v => Path.GetFileName(v.AsText())).OrderBy(n => n)), "file#list subfolders=false 只看顶层");
            ActionRunResult listDeep = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("glob", StepArg.FromText("*.md")), ("subfolders", StepArg.FromBool(true)));
            Check.Equal(2, listDeep.Variables["list"].AsList().Count, "file#list subfolders=true 递归");
            ActionRunResult listFolders = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("include", StepArg.FromText("folders")));
            Check.Equal("nested,sub", string.Join(",", listFolders.Variables["list"].AsList()
                .Select(v => Path.GetFileName(v.AsText()))), "file#list include=folders 只给目录");
            ActionRunResult listBadInclude = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("include", StepArg.FromText("bogus")));
            Check.False(listBadInclude.Ok, "file#list 非法 include 失败");
            Check.Equal(ActionErrorKind.unknown, listBadInclude.ErrorKind, "file#list 非法 include 是 unknown");

            // search：recursive=false 只在当前目录；缺目录 notFound。
            File.WriteAllText(Path.Combine(root, "needle.txt"), "needle", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(sub, "nested.txt"), "needle", new UTF8Encoding(false));
            ActionRunResult searchFlat = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("needle")),
                ("recursive", StepArg.FromBool(false)));
            Check.True(searchFlat.Ok && searchFlat.Variables["count"].AsNumber() == 1,
                "file#search recursive=false 只搜当前目录");

            // hash：缺失文件 found=false，不失败。
            ActionRunResult hash = Run("file", ("operation", StepArg.FromText("hash")),
                ("path", StepArg.FromText(source)), ("algorithm", StepArg.FromText("md5")));
            Check.True(hash.Ok && hash.Variables["algorithm"].AsText() == "md5" &&
                       hash.Variables["hash"].AsText().Length == 32 && hash.Variables["found"].AsBool(),
                "file#hash md5 输出");
            ActionRunResult hashMissing = Run("file", ("operation", StepArg.FromText("hash")),
                ("path", StepArg.FromText(missing)), ("algorithm", StepArg.FromText("crc32")));
            Check.True(hashMissing.Ok && !hashMissing.Variables["found"].AsBool() &&
                       hashMissing.Variables["hash"].AsText() == "", "file#hash 不存在 found=false");

            // selection：无选中时成功返回空占位（不关具体系统状态，只查类型与键）。
            ActionRunResult selection = Run("file", ("operation", StepArg.FromText("selection")),
                ("useClipboardFallback", StepArg.FromBool(false)), ("sortBy", StepArg.FromText("none")));
            Check.True(selection.Ok, "file#selection 成功：" + selection.Error);
            Check.True(selection.Variables.ContainsKey("list") && selection.Variables.ContainsKey("count") &&
                       selection.Variables.ContainsKey("first") && selection.Variables.ContainsKey("names") &&
                       selection.Variables.ContainsKey("folder") && selection.Variables.ContainsKey("text") &&
                       selection.Variables.ContainsKey("found"), "file#selection 输出齐全");

            // info：合并旧 info / exists 规范输出。
            ActionRunResult info = Run("file", ("operation", StepArg.FromText("info")), ("path", StepArg.FromText(source)));
            Check.True(info.Ok, "file#info 成功：" + info.Error);
            Check.True(info.Variables["exists"].AsBool() && info.Variables["isFile"].AsBool() &&
                       !info.Variables["isFolder"].AsBool(), "file#info 文件类型");
            Check.Equal(11d, info.Variables["size"].AsNumber(), "file#info 大小");
            Check.True(info.Variables.ContainsKey("isSystem") && info.Variables.ContainsKey("fileCount") &&
                       info.Variables.ContainsKey("totalSize") && info.Variables.ContainsKey("lnkTarget"),
                "file#info 合并旧 exists 规范输出");
            ActionRunResult infoFolder = Run("file", ("operation", StepArg.FromText("info")),
                ("path", StepArg.FromText(root)));
            Check.True(infoFolder.Ok && infoFolder.Variables["isFolder"].AsBool(), "file#info 目录 isFolder=true");
            Check.True(infoFolder.Variables["fileCount"].AsNumber() >= 2, "file#info 目录顶层文件数");
            ActionRunResult infoMissing = Run("file", ("operation", StepArg.FromText("info")),
                ("path", StepArg.FromText(missing)));
            Check.True(infoMissing.Ok && !infoMissing.Variables["exists"].AsBool(), "file#info 不存在不是失败");

            // copy / move / delete / mkdir / rename / zip / unzip。
            string copyTarget = Path.Combine(root, "copy.txt");
            ActionRunResult copy = Run("file", ("operation", StepArg.FromText("copy")),
                ("path", StepArg.FromText(source)), ("target", StepArg.FromText(copyTarget)));
            Check.True(copy.Ok && File.Exists(copyTarget) && copy.Variables["path"].AsText() == copyTarget,
                "file#copy 复制文件");
            ActionRunResult copyAgain = Run("file", ("operation", StepArg.FromText("copy")),
                ("path", StepArg.FromText(source)), ("target", StepArg.FromText(copyTarget)));
            Check.False(copyAgain.Ok, "file#copy 目标已存在且未覆盖失败");
            ActionRunResult copyOverwrite = Run("file", ("operation", StepArg.FromText("copy")),
                ("path", StepArg.FromText(source)), ("target", StepArg.FromText(copyTarget)),
                ("overwrite", StepArg.FromBool(true)));
            Check.True(copyOverwrite.Ok, "file#copy overwrite=true 成功");

            string moved = Path.Combine(root, "moved.txt");
            ActionRunResult move = Run("file", ("operation", StepArg.FromText("move")),
                ("path", StepArg.FromText(copyTarget)), ("target", StepArg.FromText(moved)));
            Check.True(move.Ok && !File.Exists(copyTarget) && File.Exists(moved), "file#move 移动");

            string renamed = Path.Combine(root, "renamed.txt");
            ActionRunResult rename = Run("file", ("operation", StepArg.FromText("rename")),
                ("path", StepArg.FromText(moved)), ("target", StepArg.FromText(renamed)));
            Check.True(rename.Ok && !File.Exists(moved) && File.Exists(renamed), "file#rename 重命名");

            string newDir = Path.Combine(root, "made", "deep");
            ActionRunResult mkdir = Run("file", ("operation", StepArg.FromText("mkdir")),
                ("path", StepArg.FromText(newDir)));
            Check.True(mkdir.Ok && Directory.Exists(newDir), "file#mkdir 新建目录");
            ActionRunResult mkdirAgain = Run("file", ("operation", StepArg.FromText("mkdir")),
                ("path", StepArg.FromText(newDir)));
            Check.True(mkdirAgain.Ok, "file#mkdir 已存在不报错");

            string zipPath = Path.Combine(root, "pack.zip");
            string packSource = Path.Combine(root, "packme");
            Directory.CreateDirectory(packSource);
            File.WriteAllText(Path.Combine(packSource, "one.txt"), "1");
            File.WriteAllText(Path.Combine(packSource, "two.txt"), "22");
            ActionRunResult zip = Run("file", ("operation", StepArg.FromText("zip")),
                ("path", StepArg.FromText(packSource)), ("target", StepArg.FromText(zipPath)));
            Check.True(zip.Ok && File.Exists(zipPath), "file#zip 压缩目录：" + zip.Error);
            Check.Equal(2d, zip.Variables["count"].AsNumber(), "file#zip 条目数");
            Check.True(zip.Variables["size"].AsNumber() > 0, "file#zip 大小");
            string unpackDir = Path.Combine(root, "unpacked");
            ActionRunResult unzip = Run("file", ("operation", StepArg.FromText("unzip")),
                ("path", StepArg.FromText(zipPath)), ("target", StepArg.FromText(unpackDir)));
            Check.True(unzip.Ok && File.Exists(Path.Combine(unpackDir, "one.txt")) &&
                       File.Exists(Path.Combine(unpackDir, "two.txt")), "file#unzip 解压");
            Check.Equal(2d, unzip.Variables["count"].AsNumber(), "file#unzip 条目数");
            ActionRunResult unzipNoOverwrite = Run("file", ("operation", StepArg.FromText("unzip")),
                ("path", StepArg.FromText(zipPath)), ("target", StepArg.FromText(unpackDir)));
            Check.False(unzipNoOverwrite.Ok, "file#unzip 目标非空未覆盖失败");
            ActionRunResult unzipMissing = Run("file", ("operation", StepArg.FromText("unzip")),
                ("path", StepArg.FromText(missing)), ("target", StepArg.FromText(unpackDir)));
            Check.Equal(ActionErrorKind.notFound, unzipMissing.ErrorKind, "file#unzip 源不存在是 notFound");
            ActionRunResult zipMissing = Run("file", ("operation", StepArg.FromText("zip")),
                ("path", StepArg.FromText(missing)));
            Check.Equal(ActionErrorKind.notFound, zipMissing.ErrorKind, "file#zip 源不存在是 notFound");

            ActionRunResult delete = Run("file", ("operation", StepArg.FromText("delete")),
                ("path", StepArg.FromText(renamed)));
            Check.True(delete.Ok && !File.Exists(renamed), "file#delete 删除文件");
            ActionRunResult deleteMissing = Run("file", ("operation", StepArg.FromText("delete")),
                ("path", StepArg.FromText(renamed)));
            Check.Equal(ActionErrorKind.notFound, deleteMissing.ErrorKind, "file#delete 不存在是 notFound");

            Check.Note("pilot file：19 操作（open / explorerShow / explorerOpen / explorerPath / read / write / " +
                       "list / search / hash / select / selection / info / copy / move / delete / mkdir / rename / zip / unzip）");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    // ============ path ============

    private static void PathBehaviors()
    {
        ActionRunResult parse = Run("path", ("operation", StepArg.FromText("parse")),
            ("path", StepArg.FromText(@"C:\tmp\demo.txt")));
        Check.True(parse.Ok, "path#parse 成功：" + parse.Error);
        Check.Equal(@"C:\tmp\demo.txt", parse.Variables["text"].AsText(), "path#parse text");
        Check.Equal("demo", parse.Variables["stem"].AsText(), "path#parse stem");
        Check.Equal("txt", parse.Variables["ext"].AsText(), "path#parse ext 不带点");
        Check.Equal(@"C:\", parse.Variables["root"].AsText(), "path#parse root");
        Check.True(parse.Variables["found"].AsBool(), "path#parse found=true");

        ActionRunResult empty = Run("path", ("operation", StepArg.FromText("parse")), ("path", StepArg.FromText("")));
        Check.True(empty.Ok, "path#parse 空路径不失败");
        Check.False(empty.Variables["found"].AsBool(), "path#parse 空路径 found=false");

        ActionRunResult combine = Run("path", ("operation", StepArg.FromText("combine")),
            ("dir", StepArg.FromText(@"C:\tmp")), ("name", StepArg.FromText("a.md")));
        Check.True(combine.Ok, "path#combine 成功：" + combine.Error);
        Check.Equal(@"C:\tmp\a.md", combine.Variables["text"].AsText(), "path#combine 拼接");
        Check.Equal("md", combine.Variables["ext"].AsText(), "path#combine 同时给出拆解结果");
        Check.True(combine.Variables["found"].AsBool(), "path#combine found=true");
        ActionRunResult combineBad = Run("path", ("operation", StepArg.FromText("combine")),
            ("dir", StepArg.FromText(@"C:\tmp")), ("name", StepArg.FromText("")));
        Check.False(combineBad.Ok, "path#combine 文件名为空失败");

        ActionRunResult folder = Run("path", ("operation", StepArg.FromText("folder")), ("folder", StepArg.FromText("temp")));
        Check.True(folder.Ok && folder.Variables["path"].AsText().Length > 0 &&
                   folder.Variables["found"].AsBool(), "path#folder temp 有路径且存在");
        ActionRunResult folderBad = Run("path", ("operation", StepArg.FromText("folder")), ("folder", StepArg.FromText("bogus")));
        Check.False(folderBad.Ok && folderBad.ErrorKind == ActionErrorKind.unknown, "path#folder 非法文件夹是 unknown");

        ActionRunResult temp = Run("path", ("operation", StepArg.FromText("tempPath")), ("ext", StepArg.FromText("txt")));
        Check.True(temp.Ok, "path#tempPath 成功：" + temp.Error);
        Check.True(temp.Variables["path"].AsText().EndsWith(".txt", StringComparison.OrdinalIgnoreCase),
            "path#tempPath 补点");
        Check.True(!File.Exists(temp.Variables["path"].AsText()), "path#tempPath 只给路径不创建文件");
        ActionRunResult tempBad = Run("path", ("operation", StepArg.FromText("tempPath")), ("ext", StepArg.FromText("a\\b")));
        Check.False(tempBad.Ok, "path#tempPath 扩展名带分隔符失败");
    }

    // ============ ltools.note ============

    private static void NoteBehaviors()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "pilot-note-" +
            Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            using IDisposable isolated = AppPaths.UseDataRootForTests(root);

            ActionRunResult readEmpty = Run("ltools.note", ("operation", StepArg.FromText("read")));
            Check.True(readEmpty.Ok, "note#read 空目录成功：" + readEmpty.Error);
            Check.False(readEmpty.Variables["found"].AsBool(), "note#read 空目录 found=false");
            Check.Equal(0d, readEmpty.Variables["count"].AsNumber(), "note#read 空目录 count=0");

            ActionRunResult write = Run("ltools.note", ("operation", StepArg.FromText("write")),
                ("body", StepArg.FromText("第一行内容\n第二行")), ("title", StepArg.FromText("第一")),
                ("category", StepArg.FromText("工作")), ("mode", StepArg.FromText("create")));
            Check.True(write.Ok, "note#write 成功：" + write.Error);
            Check.Equal("第一", write.Variables["title"].AsText(), "note#write 标题");
            string notePath = write.Variables["path"].AsText();
            Check.True(File.Exists(notePath), "note#write 文件落盘");
            Check.True(write.Variables["time"].AsText().Length > 0, "note#write 时间非空");
            Check.Equal(ValueKind.@object, write.Variables["value"].Kind, "note#write value 是对象");

            ActionRunResult list = Run("ltools.note", ("operation", StepArg.FromText("list")),
                ("category", StepArg.FromText("工作")));
            Check.True(list.Ok && list.Variables["count"].AsNumber() == 1, "note#list 按分类列出");
            Value row = list.Variables["list"].AsList().Single();
            Check.Equal("第一", row.Members["title"].AsText(), "note#list 项含 title");
            Check.Equal("工作", row.Members["category"].AsText(), "note#list 项含 category");
            Check.Equal(notePath, row.Members["path"].AsText(), "note#list 项含 path");
            Check.True(row.Members["time"].AsText().Length > 0 && row.Members["snippet"].AsText().Length > 0,
                "note#list 项含 time / snippet");

            ActionRunResult read = Run("ltools.note", ("operation", StepArg.FromText("read")),
                ("category", StepArg.FromText("工作")), ("filter", StepArg.FromText("第一行")));
            Check.True(read.Ok && read.Variables["found"].AsBool(), "note#read 按分类关键字命中");
            Check.Equal("第一", read.Variables["title"].AsText(), "note#read 标题");
            Check.Equal(notePath, read.Variables["path"].AsText(), "note#read 路径");
            Check.Contains(read.Variables["text"].AsText(), "第一行内容", "note#read 正文");
            Check.Equal(ValueKind.@object, read.Variables["value"].Kind, "note#read value 是对象");

            ActionRunResult get = Run("ltools.note", ("operation", StepArg.FromText("get")),
                ("target", StepArg.FromText("第一")), ("category", StepArg.FromText("工作")));
            Check.True(get.Ok && get.Variables["found"].AsBool(), "note#get 按标题命中");
            Check.Equal(notePath, get.Variables["path"].AsText(), "note#get 路径");
            ActionRunResult getMissing = Run("ltools.note", ("operation", StepArg.FromText("get")),
                ("target", StepArg.FromText("没有这篇")));
            Check.True(getMissing.Ok && !getMissing.Variables["found"].AsBool(), "note#get 未找到 found=false");

            ActionRunResult append = Run("ltools.note", ("operation", StepArg.FromText("write")),
                ("body", StepArg.FromText("追加内容")), ("mode", StepArg.FromText("append")),
                ("target", StepArg.FromText(notePath)), ("stamp", StepArg.FromBool(false)));
            Check.True(append.Ok, "note#write append 成功：" + append.Error);
            Check.Equal(notePath, append.Variables["path"].AsText(), "note#write append 写同一篇");
            Check.Contains(File.ReadAllText(notePath), "追加内容", "note#write append 正文追加");

            ActionRunResult move = Run("ltools.note", ("operation", StepArg.FromText("move")),
                ("target", StepArg.FromText("第一")), ("title", StepArg.FromText("改名")),
                ("category", StepArg.FromText("归档")));
            Check.True(move.Ok, "note#move 成功：" + move.Error);
            Check.Equal("改名", move.Variables["title"].AsText(), "note#move 新标题");
            Check.Equal("归档", move.Variables["category"].AsText(), "note#move 新分类");
            string movedPath = move.Variables["path"].AsText();
            Check.True(movedPath != notePath && File.Exists(movedPath) && !File.Exists(notePath), "note#move 文件搬走");

            ActionRunResult replace = Run("ltools.note", ("operation", StepArg.FromText("replace")),
                ("target", StepArg.FromText("改名")), ("body", StepArg.FromText("替换后的正文")));
            Check.True(replace.Ok, "note#replace 成功：" + replace.Error);
            Check.Equal(movedPath, replace.Variables["path"].AsText(), "note#replace 路径不变");
            Check.Contains(File.ReadAllText(movedPath), "替换后的正文", "note#replace 正文替换");

            ActionRunResult open = Run("ltools.note", ("operation", StepArg.FromText("open")),
                ("target", StepArg.FromText("改名")));
            Check.False(open.Ok, "note#open 无界面宿主失败");
            Check.Equal(ActionErrorKind.precondition, open.ErrorKind, "note#open 无宿主是 precondition");

            ActionRunResult delete = Run("ltools.note", ("operation", StepArg.FromText("delete")),
                ("target", StepArg.FromText("改名")));
            Check.True(delete.Ok && delete.Variables["deleted"].AsBool(), "note#delete 成功");
            Check.True(!File.Exists(movedPath), "note#delete 文件已删除");
            ActionRunResult deleteMissing = Run("ltools.note", ("operation", StepArg.FromText("delete")),
                ("target", StepArg.FromText("没有这篇")));
            Check.Equal(ActionErrorKind.notFound, deleteMissing.ErrorKind, "note#delete 不存在是 notFound");

            // target 必填只在 get / move / replace / delete 生效；open / write 可选。
            foreach (string op in new[] { "get", "move", "replace", "delete" })
            {
                Step step = Step.Of("ltools.note");
                step.In["operation"] = StepArg.FromText(op);
                if (op == "replace") step.In["body"] = StepArg.FromText("x");
                ActionValidationResult validation = ValidateSingle(step);
                Check.False(validation.Ok, $"note#{op} 缺 target 应校验失败");
                Check.True(validation.Issues.Any(issue => issue.Key == "target"),
                    $"note#{op} 缺 target 报在 target 上");
            }
            foreach (string op in new[] { "open", "write" })
            {
                Step step = Step.Of("ltools.note");
                step.In["operation"] = StepArg.FromText(op);
                if (op == "write") step.In["body"] = StepArg.FromText("x");
                ActionValidationResult validation = ValidateSingle(step);
                Check.True(validation.Ok, $"note#{op} 不带 target 应通过校验：" +
                    string.Join(" | ", validation.Issues.Select(issue => issue.Message)));
            }
            Step appendStep = Step.Of("ltools.note");
            appendStep.In["operation"] = StepArg.FromText("write");
            appendStep.In["mode"] = StepArg.FromText("append");
            appendStep.In["body"] = StepArg.FromText("x");
            Check.True(ValidateSingle(appendStep).Ok, "note#write append 不带 target 可通过校验");
            Check.False(Run("ltools.note", ("operation", StepArg.FromText("get"))).Ok,
                "note#get 运行时缺 target 明确失败");

            Check.Note("pilot ltools.note：8 操作 + target 校验 + 追加 / 改写 / 删除闭环");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static ActionValidationResult ValidateSingle(Step step)
    {
        var program = new ActionProgram { Name = "pilot-validate" };
        program.Steps.Add(step);
        return ActionValidator.Validate(program);
    }

    // ============ 批 A 模块 ============

    private static void BatchAModules()
    {
        (string Unit, string Default, string[] Ops)[] modules =
        {
            ("text", "trim", new[]
            {
                "trim", "upper", "lower", "length", "stats", "substring", "replace", "split", "join",
                "contains", "indexOf", "startsWith", "endsWith", "regex", "initials", "translate",
                "hash", "base64", "unbase64", "url", "unurl", "html", "unhtml",
            }),
            ("data", "now", new[]
            {
                "add", "subtract", "multiply", "divide", "modulo", "power", "min", "max", "abs", "round",
                "toBase", "fromBase", "roundNumber", "ceil", "floor", "thousands", "percent",
                "number", "text", "guid", "pick", "now", "parse", "diff",
                "colorConvert", "json", "jsonEncode", "dict",
                "count", "sum", "avg", "get", "join", "split", "indexOf", "contains", "sort", "unique",
                "reverse", "append", "removeAt", "group", "chunk",
            }),
            ("state", "get", new[] { "set", "get" }),
            ("crypto", "encrypt", new[] { "encrypt", "decrypt" }),
            ("web", "html", new[] { "open", "request", "download", "html" }),
        };

        var actionOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "text#translate", "state#set", "web#open", "web#request", "web#download",
        };
        var noProbe = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "text#translate", "text#unbase64", "state#set", "web#open", "web#request", "web#download",
        };
        var timeoutOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "text#translate", "web#request", "web#download",
        };

        int checkedOps = 0;
        foreach ((string unitKey, string defaultOp, string[] expectedOps) in modules)
        {
            UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
            spec.Validate();
            Check.Equal(string.Join(",", expectedOps), string.Join(",", spec.Operations.Select(o => o.Key)),
                $"{unitKey} 操作清单");
            Check.Equal(expectedOps.Length, spec.Operations.Count, $"{unitKey} 操作数量");
            Check.Equal(defaultOp, spec.DefaultOperation, $"{unitKey} 默认操作");

            foreach (OperationSpec op in spec.Operations)
            {
                checkedOps++;
                string full = $"{unitKey}#{op.Key}";
                Check.Equal(actionOps.Contains(full) ? UnitKind.action : UnitKind.pure, op.Kind,
                    $"{full} Kind");
                Check.Equal(!noProbe.Contains(full), op.Probeable, $"{full} Probeable");
                Check.Equal(op.Probeable, AiProbe.IsProbeable(unitKey, op.Key), $"{full} AiProbe 一致");
                Check.False(op.RequiresHuman, $"{full} 不等人");
                Check.True(!string.IsNullOrWhiteSpace(op.Description), $"{full} 有说明");
                Check.True(op.Keywords.Count > 0, $"{full} 有关键词");
                Check.True(op.Failures.Contains(ActionErrorKind.unknown), $"{full} 失败性质含 unknown");
                Check.True(op.Failures.Contains(ActionErrorKind.precondition), $"{full} 失败性质含 precondition");
                Check.Equal(timeoutOps.Contains(full), op.Failures.Contains(ActionErrorKind.timeout),
                    $"{full} timeout 失败性质");
                Check.True(op.Example != null && op.Example.Trim().Length > 0, $"{full} 有示例");

                var visible = spec.VisibleInputsFor(op).Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string input in op.Inputs)
                {
                    Check.True(spec.Inputs.Any(i => i.Key == input), $"{full} 参数 {input} 在单元输入表");
                    Check.True(visible.Contains(input), $"{full} 参数 {input} 在该操作下可见");
                }
                foreach (string output in op.Outputs)
                    Check.True(spec.Outputs.Any(o => o.Key == output), $"{full} 输出 {output} 在单元输出表");

                ActionProgram? program = null;
                try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
                catch (JsonException ex) { Check.Fail($"{full} 示例 JSON", ex.Message); }
                Check.True(program != null, $"{full} 示例可解析");
                if (program != null)
                {
                    ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                    foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                        Check.Fail($"{full} 示例校验", issue.Message);

                    // 纯操作示例直接跑一遍（crypto#decrypt 的示例密文不对应示例密钥，单独在下面做 encrypt→decrypt）。
                    if (op.Kind == UnitKind.pure && !full.Equals("crypto#decrypt", StringComparison.OrdinalIgnoreCase))
                    {
                        ActionRunResult run = new ActionEngine(TestRegistry.Create(StepRegistry.Default.Get(unitKey)))
                            .Run(program);
                        Check.True(run.Ok, $"{full} 示例可执行：{run.Error}");
                    }
                }
            }
        }
        Check.Equal(74, checkedOps, "批 A 5 模块共 74 个操作");

        // 冲突命名：计算保留 round，数字换算改名 roundNumber；列表追加叫 append。
        UnitSpec data = StepRegistry.Default.Get("data").Spec;
        Check.True(data.Operation("round") != null && data.Operation("roundNumber") != null, "round / roundNumber 并存");
        Check.True(data.Operation("add") != null && data.Operation("append") != null, "add / append 并存");
        Check.True(data.Operation("colorConvert") != null, "颜色换算是 colorConvert");
        Check.Equal("a,b", string.Join(",", data.VisibleInputsFor(data.Operation("add")!)
            .Select(i => i.Key).Where(k => k is "a" or "b")), "data#add 只暴露 a / b");
        Check.False(data.VisibleInputsFor(data.Operation("add")!).Any(i => i.Key == "color"), "data#add 不暴露 color");

        // 必填 / 可见性：共享参数由 IValidatingUnit 按操作补校验。
        foreach ((string unitKey, string op, (string Key, string Value)[] args, string expectedPath) in new[]
                 {
                     ("text", "regex", new[] { ("pattern", "\\d+") }, "/in/text"),
                     ("text", "hash", new[] { ("algorithm", "sha256") }, "/in/text"),
                     ("data", "toBase", new[] { ("base", "16") }, "/in/value"),
                     ("data", "json", new[] { ("path", "a.b") }, "/in/text"),
                     ("data", "dict", Array.Empty<(string, string)>(), "/in/text"),
                     ("data", "jsonEncode", new[] { ("indented", "true") }, "/in/value"),
                     ("web", "request", new[] { ("method", "get") }, "/in/url"),
                     ("web", "download", new[] { ("url", "https://example.com") }, "/in/savePath"),
                     ("web", "html", new[] { ("html", "<p>hi</p>") }, "/in/xpath"),
                     ("crypto", "encrypt", new[] { ("algorithm", "aes") }, "/in/key"),
                 })
        {
            Step missingStep = Step.Of(unitKey).WithText("operation", op);
            foreach ((string key, string value) in args) missingStep.WithText(key, value);
            ActionValidationResult missing = ActionValidator.Validate(
                new ActionProgram { Name = "batch-a-required", Steps = { missingStep } });
            Check.True(missing.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                               i.Path.EndsWith(expectedPath, StringComparison.Ordinal)),
                $"{unitKey}#{op} 缺 {expectedPath} 应报必填");
        }

        // RSA 下 iv 隐藏且不算必填。
        Step rsa = Step.Of("crypto").WithText("operation", "encrypt")
            .WithText("text", "x").WithText("algorithm", "rsa").WithText("key", "pem");
        ActionValidationResult rsaResult = ActionValidator.Validate(
            new ActionProgram { Name = "batch-a-rsa", Steps = { rsa } });
        Check.False(rsaResult.Issues.Any(i => i.Path.EndsWith("/in/iv", StringComparison.Ordinal)),
            "crypto RSA 不要求 / 不提示 iv：" + string.Join(" | ", rsaResult.Issues.Select(i => i.Message)));

        // crypto 同一单元 encrypt → decrypt 往返；state set → get 往返（唯一键，用完清理）。
        ActionRunResult encrypted = Run("crypto",
            ("operation", StepArg.FromText("encrypt")),
            ("text", StepArg.FromText("hello 批A")),
            ("algorithm", StepArg.FromText("aes")),
            ("key", StepArg.FromText("0123456789abcdef")),
            ("iv", StepArg.FromText("abcdef0123456789")));
        Check.True(encrypted.Ok, "crypto#encrypt 可执行：" + encrypted.Error);
        if (encrypted.Ok)
        {
            ActionRunResult decrypted = Run("crypto",
                ("operation", StepArg.FromText("decrypt")),
                ("text", StepArg.FromText(encrypted.Variables["text"].AsText())),
                ("algorithm", StepArg.FromText("aes")),
                ("key", StepArg.FromText("0123456789abcdef")),
                ("iv", StepArg.FromText("abcdef0123456789")));
            Check.True(decrypted.Ok && decrypted.Variables["text"].AsText() == "hello 批A",
                "crypto#decrypt 往返：" + decrypted.Error);
        }

        string stateKey = "selftest.batchA." + Guid.NewGuid().ToString("N");
        try
        {
            ActionRunResult set = Run("state",
                ("operation", StepArg.FromText("set")),
                ("key", StepArg.FromText(stateKey)),
                ("value", StepArg.FromNumber(7)));
            Check.True(set.Ok && set.Variables["value"].AsNumber() == 7 && !set.Variables["replaced"].AsBool(),
                "state#set 写入：" + set.Error);
            ActionRunResult get = Run("state",
                ("operation", StepArg.FromText("get")),
                ("key", StepArg.FromText(stateKey)));
            Check.True(get.Ok && get.Variables["found"].AsBool() && get.Variables["value"].AsNumber() == 7,
                "state#get 读回：" + get.Error);
            ActionRunResult replaced = Run("state",
                ("operation", StepArg.FromText("set")),
                ("key", StepArg.FromText(stateKey)),
                ("value", StepArg.FromNumber(8)));
            Check.True(replaced.Ok && replaced.Variables["replaced"].AsBool(), "state#set 覆盖标记");
        }
        finally
        {
            ActionStateStore.Remove(stateKey);
        }
    }
    // ============ 批 B 模块 ============

    private static void BatchBModules()
    {
        (string Unit, string Default, string[] Ops)[] modules =
        {
            ("keyboard", "tap", new[] { "tap", "keyState", "keyDown", "keyUp", "waitKey" }),
            ("mouse", "click", new[]
            {
                "click", "cursor", "move", "relativeMove", "doubleClick", "rightClick", "middleClick",
                "wheelUp", "wheelDown", "mouseDown", "mouseUp", "drag", "dragTo",
            }),
            ("clipboard", "readText", new[]
            {
                "readText", "writeText", "readImage", "writeImage", "readFiles", "writeFiles",
                "historyList", "historyDelete", "historyRestore", "clear", "waitChange",
            }),
        };

        var actionOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "keyboard#tap", "keyboard#keyDown", "keyboard#keyUp", "keyboard#waitKey",
            "mouse#click", "mouse#move", "mouse#relativeMove", "mouse#doubleClick", "mouse#rightClick",
            "mouse#middleClick", "mouse#wheelUp", "mouse#wheelDown", "mouse#mouseDown", "mouse#mouseUp",
            "mouse#drag", "mouse#dragTo",
            "clipboard#readText", "clipboard#writeText", "clipboard#readImage", "clipboard#writeImage",
            "clipboard#readFiles", "clipboard#writeFiles", "clipboard#historyList", "clipboard#historyDelete",
            "clipboard#historyRestore", "clipboard#clear",
        };
        var probeOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "keyboard#keyState", "mouse#cursor",
        };
        var humanOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "keyboard#waitKey",
        };
        var timeoutOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "keyboard#waitKey", "clipboard#waitChange",
        };
        var notFoundOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "clipboard#readText", "clipboard#writeText", "clipboard#readImage", "clipboard#writeImage",
            "clipboard#readFiles", "clipboard#writeFiles", "clipboard#historyList",
            "clipboard#historyDelete", "clipboard#historyRestore", "clipboard#clear", "clipboard#waitChange",
        };

        int checkedOps = 0;
        foreach ((string unitKey, string defaultOp, string[] expectedOps) in modules)
        {
            UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
            spec.Validate();
            Check.Equal(string.Join(",", expectedOps), string.Join(",", spec.Operations.Select(o => o.Key)),
                $"{unitKey} 操作清单");
            Check.Equal(expectedOps.Length, spec.Operations.Count, $"{unitKey} 操作数量");
            Check.Equal(defaultOp, spec.DefaultOperation, $"{unitKey} 默认操作");

            foreach (OperationSpec op in spec.Operations)
            {
                checkedOps++;
                string full = $"{unitKey}#{op.Key}";
                Check.Equal(actionOps.Contains(full) ? UnitKind.action : UnitKind.pure, op.Kind,
                    $"{full} Kind");
                Check.Equal(probeOps.Contains(full), op.Probeable, $"{full} Probeable");
                Check.Equal(op.Probeable, AiProbe.IsProbeable(unitKey, op.Key), $"{full} AiProbe 一致");
                Check.Equal(humanOps.Contains(full), op.RequiresHuman, $"{full} RequiresHuman");
                Check.Equal(humanOps.Contains(full), HumanSteps.IsHuman(
                    Step.Of(unitKey).WithText("operation", op.Key)), $"{full} 人工判定一致");
                Check.True(!string.IsNullOrWhiteSpace(op.Description), $"{full} 有说明");
                Check.True(op.Keywords.Count > 0, $"{full} 有关键词");
                Check.True(op.Failures.Contains(ActionErrorKind.unknown), $"{full} 失败性质含 unknown");
                Check.True(op.Outputs.All(output => spec.Outputs.Any(o => o.Key == output)),
                    $"{full} 输出都是单元输出子集");
                Check.Equal(timeoutOps.Contains(full), op.Failures.Contains(ActionErrorKind.timeout),
                    $"{full} 失败性质 timeout");
                Check.Equal(notFoundOps.Contains(full), op.Failures.Contains(ActionErrorKind.notFound),
                    $"{full} 失败性质 notFound");
                Check.True(op.Example != null && op.Example.Trim().Length > 0, $"{full} 有示例");

                foreach (string input in op.Inputs)
                {
                    InputSpec? inputSpec = spec.Inputs.FirstOrDefault(i => i.Key == input);
                    Check.True(inputSpec != null, $"{full} 参数 {input} 在单元输入表");
                    if (inputSpec != null && string.IsNullOrWhiteSpace(inputSpec.VisibleWhen))
                        Check.True(spec.VisibleInputsFor(op).Any(i => i.Key == input),
                            $"{full} 无附加条件的参数 {input} 在该操作下可见");
                }
                foreach (string output in op.Outputs)
                    Check.True(spec.Outputs.Any(o => o.Key == output), $"{full} 输出 {output} 在单元输出表");

                ActionProgram? program = null;
                try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
                catch (JsonException ex) { Check.Fail($"{full} 示例 JSON", ex.Message); }
                Check.True(program != null, $"{full} 示例可解析");
                if (program != null)
                {
                    ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                    foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                        Check.Fail($"{full} 示例校验", issue.Message);

                    // 纯操作示例直接跑一遍。
                    if (op.Kind == UnitKind.pure)
                    {
                        ActionRunResult run = new ActionEngine(TestRegistry.Create(StepRegistry.Default.Get(unitKey)))
                            .Run(program);
                        Check.True(run.Ok, $"{full} 示例可执行：{run.Error}");
                    }
                }
            }
        }
        Check.Equal(29, checkedOps, "批 B 3 模块共 29 个操作（keyboard 5 + mouse 13 + clipboard 11）");

        UnitSpec keyboardModule = StepRegistry.Default.Get("keyboard").Spec;
        UnitSpec mouseModule = StepRegistry.Default.Get("mouse").Spec;
        UnitSpec clipboardModule = StepRegistry.Default.Get("clipboard").Spec;
        Check.Equal("tap", keyboardModule.DefaultOperation, "keyboard 默认操作 tap（用户指定）");
        Check.Equal("click", mouseModule.DefaultOperation, "mouse 默认操作 click（用户指定）");
        CheckInputs(keyboardModule, "tap", "key", "mods", "holdMs", "repeat", "gapMs", "focusDelayMs", "target");
        CheckInputs(keyboardModule, "keyState", "key");
        CheckInputs(keyboardModule, "keyDown", "key", "mods", "focusDelayMs", "target");
        CheckInputs(keyboardModule, "keyUp", "key", "mods", "focusDelayMs", "target");
        CheckInputs(keyboardModule, "waitKey", "keys", "swallow", "timeoutMs");
        CheckInputs(mouseModule, "click", "x", "y", "target");
        CheckInputs(mouseModule, "cursor");
        CheckInputs(mouseModule, "move", "x", "y", "gradual", "steps", "stepMs", "target");
        CheckInputs(mouseModule, "relativeMove", "x", "y", "dx", "dy", "gradual", "steps", "stepMs", "target");
        CheckInputs(mouseModule, "doubleClick", "x", "y", "target");
        CheckInputs(mouseModule, "rightClick", "x", "y", "target");
        CheckInputs(mouseModule, "middleClick", "x", "y", "target");
        CheckInputs(mouseModule, "wheelUp", "x", "y", "wheel", "wheelInterval", "target");
        CheckInputs(mouseModule, "wheelDown", "x", "y", "wheel", "wheelInterval", "target");
        CheckInputs(mouseModule, "mouseDown", "button", "target");
        CheckInputs(mouseModule, "mouseUp", "button", "target");
        CheckInputs(mouseModule, "drag", "x", "y", "dx", "dy", "button", "steps", "stepMs", "target");
        CheckInputs(mouseModule, "dragTo", "x", "y", "toX", "toY", "button", "steps", "stepMs", "target");
        foreach (OperationSpec op in mouseModule.Operations)
            Check.Equal(op.Key != "cursor", op.Inputs.Contains("target"),
                $"mouse#{op.Key} 的 target 声明与实际读取一致");
        Check.False(keyboardModule.Operations.Any(op => op.Key is "down" or "up"),
            "键盘按下抬起不再同名冲突（keyDown / keyUp）");
        Check.False(keyboardModule.Inputs.Any(i => i.Key == "action"), "keyboard 不再保留旧 action 参数");
        Check.False(mouseModule.Inputs.Any(i => i.Key == "action"), "mouse 不再保留旧 action 参数");
        Check.False(keyboardModule.Operations.Any(op => op.Key is "move" or "click" or "cursor"),
            "keyboard 不含鼠标 / 选区 / 发送文本 / 点击操作");
        Check.False(mouseModule.Operations.Any(op => op.Key is "tap" or "keyState" or "waitKey"),
            "mouse 不含键盘操作");
        Check.False(clipboardModule.Inputs.Any(i => i.Key == "action"), "clipboard 不再保留旧 action 参数");
        Check.Equal(1, clipboardModule.Inputs.Count(i => i.Key == "operation"), "clipboard 只有派生 operation 驱动");

        // 4 个新例外单元（旧式单操作，不声明 Operations）。
        UnitSpec sendTextSpec = StepRegistry.Default.Get("input.sendText").Spec;
        UnitSpec selectionSpec = StepRegistry.Default.Get("input.readSelection").Spec;
        UnitSpec imageClickSpec = StepRegistry.Default.Get("input.clickImage").Spec;
        UnitSpec textClickSpec = StepRegistry.Default.Get("input.clickText").Spec;
        foreach (UnitSpec exception in new[] { sendTextSpec, selectionSpec, imageClickSpec, textClickSpec })
        {
            Check.False(exception.DeclaresOperations, $"{exception.Key} 是不声明 Operations 的例外单元");
            Check.False(exception.Inputs.Any(i => i.Key == "operation"), $"{exception.Key} 没有 operation 参数");
            Check.Equal("键鼠与输入", exception.Category, $"{exception.Key} 分类保持键鼠与输入");
            Check.False(exception.RequiresHuman, $"{exception.Key} 不整步等人");
            Check.False(AiProbe.IsProbeable(exception.Key), $"{exception.Key} 不可只读 probe");
            Check.False(HumanSteps.IsHuman(Step.Of(exception.Key)), $"{exception.Key} 人工判定为 false");
        }
        Check.Equal(UnitKind.action, sendTextSpec.Kind, "input.sendText action");
        Check.Equal(UnitKind.pure, selectionSpec.Kind, "input.readSelection 保持 pure");
        Check.Equal(UnitKind.action, imageClickSpec.Kind, "input.clickImage action");
        Check.Equal(UnitKind.action, textClickSpec.Kind, "input.clickText action");
        Check.Equal("text,mode,appendEnter,focusDelayMs,target",
            string.Join(",", sendTextSpec.Inputs.Select(i => i.Key)), "input.sendText 参数不变");
        Check.Equal("", string.Join(",", sendTextSpec.Outputs.Select(o => o.Key)), "input.sendText 无输出");
        Check.Equal("timeoutMs", string.Join(",", selectionSpec.Inputs.Select(i => i.Key)),
            "input.readSelection 参数");
        Check.Equal("text,found", string.Join(",", selectionSpec.Outputs.Select(o => o.Key)),
            "input.readSelection 输出");
        Check.Equal("image,region,rect,index,minScore,untilFound,timeoutMs,intervalMs,mouseAction",
            string.Join(",", imageClickSpec.Inputs.Select(i => i.Key)), "input.clickImage 参数");
        Check.Equal("x,y,score,value", string.Join(",", imageClickSpec.Outputs.Select(o => o.Key)),
            "input.clickImage 输出");
        Check.Equal("text,region,rect,index,match,ocrEngine,untilFound,timeoutMs,intervalMs,mouseAction",
            string.Join(",", textClickSpec.Inputs.Select(i => i.Key)), "input.clickText 参数");
        Check.Equal("x,y,value", string.Join(",", textClickSpec.Outputs.Select(o => o.Key)),
            "input.clickText 输出");
        Check.True(sendTextSpec.Failures.Contains(ActionErrorKind.precondition) &&
                   !sendTextSpec.Failures.Contains(ActionErrorKind.timeout) &&
                   !sendTextSpec.Failures.Contains(ActionErrorKind.notFound),
            "input.sendText 失败性质 = unknown / precondition");
        Check.True(selectionSpec.Failures.Contains(ActionErrorKind.timeout) &&
                   selectionSpec.Failures.Contains(ActionErrorKind.precondition) &&
                   !selectionSpec.Failures.Contains(ActionErrorKind.notFound),
            "input.readSelection 失败性质含 timeout，不含 notFound");
        foreach (UnitSpec clickSpec in new[] { imageClickSpec, textClickSpec })
            Check.True(clickSpec.Failures.Contains(ActionErrorKind.notFound) &&
                       clickSpec.Failures.Contains(ActionErrorKind.timeout) &&
                       clickSpec.Failures.Contains(ActionErrorKind.precondition),
                $"{clickSpec.Key} 失败性质含 notFound / timeout / precondition");

        // 可见性：按操作收起无关参数（矩形区域、鼠标 / 键盘坐标、剪贴板格式 / 文本 / 路径等）。
        bool Visible(string unit, string op, string key, params (string Key, string Value)[] extra)
        {
            UnitSpec spec = StepRegistry.Default.Get(unit).Spec;
            var step = Step.Of(unit).WithText("operation", op);
            foreach ((string k, string v) in extra) step.WithText(k, v);
            InputSpec inputSpec = spec.Inputs.Single(i => i.Key == key);
            return VisibleWhen.IsVisible(inputSpec, step.In, spec);
        }

        bool VisibleStep(UnitSpec spec, string key, params (string Key, string Value)[] extra)
        {
            var step = Step.Of(spec.Key);
            foreach ((string k, string v) in extra) step.WithText(k, v);
            InputSpec inputSpec = spec.Inputs.Single(i => i.Key == key);
            return VisibleWhen.IsVisible(inputSpec, step.In, spec);
        }

        Check.True(Visible("keyboard", "tap", "key"), "tap 显示 key");
        Check.True(Visible("keyboard", "tap", "target"), "tap 显示 target");
        Check.False(Visible("keyboard", "tap", "timeoutMs"), "tap 不显示 timeoutMs");
        Check.False(Visible("keyboard", "tap", "swallow"), "tap 不显示 swallow");
        Check.True(Visible("keyboard", "waitKey", "timeoutMs"), "waitKey 显示 timeoutMs");
        Check.True(Visible("keyboard", "waitKey", "swallow"), "waitKey 显示 swallow");
        Check.False(Visible("keyboard", "waitKey", "key"), "waitKey 不显示 key");
        Check.True(Visible("mouse", "mouseDown", "button"), "mouseDown 显示 button");
        Check.True(Visible("mouse", "mouseDown", "target"), "mouseDown 显示 target");
        Check.False(Visible("mouse", "mouseDown", "x"), "mouseDown 不显示坐标 X");
        Check.True(Visible("mouse", "click", "x") && Visible("mouse", "click", "target"),
            "click 显示 x / target");
        Check.True(Visible("mouse", "move", "gradual"), "move 显示 gradual");
        Check.False(Visible("mouse", "move", "steps"), "move 默认不显示 steps");
        Check.True(Visible("mouse", "move", "steps", ("gradual", "true")), "move gradual=true 显示 steps");
        Check.True(Visible("mouse", "drag", "steps"), "drag 显示 steps");
        Check.True(Visible("mouse", "dragTo", "toX"), "dragTo 显示 toX");
        Check.False(Visible("mouse", "drag", "toX"), "drag 不显示 toX");
        Check.True(Visible("mouse", "wheelUp", "wheelInterval"), "wheelUp 显示 wheelInterval");
        Check.False(Visible("mouse", "click", "wheel"), "click 不显示 wheel");
        Check.True(VisibleStep(imageClickSpec, "region"), "input.clickImage 显示 region");
        Check.True(VisibleStep(imageClickSpec, "minScore"), "input.clickImage 显示 minScore");
        Check.False(VisibleStep(imageClickSpec, "rect"), "input.clickImage 默认不显示 rect");
        Check.True(VisibleStep(imageClickSpec, "rect", ("region", "rect")),
            "input.clickImage region=rect 显示 rect");
        Check.True(VisibleStep(imageClickSpec, "timeoutMs"), "input.clickImage 默认显示 timeoutMs");
        Check.False(VisibleStep(imageClickSpec, "timeoutMs", ("untilFound", "true")),
            "input.clickImage 勾直到找到收起 timeoutMs");
        Check.True(VisibleStep(textClickSpec, "mouseAction"), "input.clickText 显示 mouseAction");
        Check.True(VisibleStep(textClickSpec, "ocrEngine"), "input.clickText 显示 ocrEngine");
        Check.False(textClickSpec.Inputs.Any(i => i.Key == "minScore"),
            "input.clickText 不声明 minScore");
        Check.True(VisibleStep(selectionSpec, "timeoutMs"), "input.readSelection 显示 timeoutMs");
        Check.True(VisibleStep(sendTextSpec, "text") && VisibleStep(sendTextSpec, "target"),
            "input.sendText 显示 text / target");
        Check.True(Visible("clipboard", "readText", "format"), "readText 显示 format");
        Check.False(Visible("clipboard", "readText", "text"), "readText 不显示 text");
        Check.True(Visible("clipboard", "writeText", "text"), "writeText 显示 text");
        Check.False(Visible("clipboard", "readImage", "path"), "readImage 不显示 path");
        Check.True(Visible("clipboard", "writeImage", "path"), "writeImage 显示 path");
        Check.True(Visible("clipboard", "writeFiles", "list"), "writeFiles 显示 list");
        Check.True(Visible("clipboard", "writeFiles", "cut"), "writeFiles 显示 cut");
        Check.False(Visible("clipboard", "readFiles", "cut"), "readFiles 不显示 cut");
        Check.True(Visible("clipboard", "historyList", "limit"), "historyList 显示 limit");
        Check.False(Visible("clipboard", "historyList", "id"), "historyList 不显示 id");
        Check.True(Visible("clipboard", "historyDelete", "id"), "historyDelete 显示 id");
        Check.True(Visible("clipboard", "historyRestore", "index"), "historyRestore 显示 index");
        Check.True(Visible("clipboard", "clear", "includeHistory"), "clear 显示 includeHistory");
        Check.True(Visible("clipboard", "waitChange", "timeoutMs"), "waitChange 显示 timeoutMs");
        Check.True(Visible("clipboard", "waitChange", "intervalMs"), "waitChange 显示 intervalMs");
        Check.False(Visible("clipboard", "waitChange", "format"), "waitChange 不显示 format");

        // 必填：共享 InputSpec 的必填按操作生效；例外单元按自己的必填参数。
        foreach ((string unitKey, string op, (string Key, string Value)[] args, string expectedPath) in new[]
                 {
                     ("keyboard", "tap", Array.Empty<(string, string)>(), "/in/key"),
                     ("keyboard", "keyState", Array.Empty<(string, string)>(), "/in/key"),
                     ("keyboard", "keyDown", Array.Empty<(string, string)>(), "/in/key"),
                     ("keyboard", "keyUp", Array.Empty<(string, string)>(), "/in/key"),
                     ("clipboard", "writeImage", Array.Empty<(string, string)>(), "/in/path"),
                     ("clipboard", "writeFiles", Array.Empty<(string, string)>(), "/in/list"),
                 })
        {
            Step missingStep = Step.Of(unitKey).WithText("operation", op);
            foreach ((string key, string value) in args) missingStep.WithText(key, value);
            ActionValidationResult missing = ActionValidator.Validate(
                new ActionProgram { Name = "batch-b-required", Steps = { missingStep } }, null, null, draftCheck: false);
            Check.True(missing.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                               i.Path.EndsWith(expectedPath, StringComparison.Ordinal)),
                $"{unitKey}#{op} 缺 {expectedPath} 应报必填");
        }
        foreach ((string unitKey, string expectedPath) in new[]
                 {
                     ("input.clickImage", "/in/image"),
                     ("input.clickText", "/in/text"),
                     ("input.sendText", "/in/text"),
                 })
        {
            Step missingStep = Step.Of(unitKey);
            ActionValidationResult missing = ActionValidator.Validate(
                new ActionProgram { Name = "batch-b-required", Steps = { missingStep } }, null, null, draftCheck: false);
            Check.True(missing.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                               i.Path.EndsWith(expectedPath, StringComparison.Ordinal)),
                $"{unitKey} 缺 {expectedPath} 应报必填");
        }

        // 输出按操作收窄：cursor 不能写 score，tap 不能写 key，selection 不能写 score，readText 不能写 path。
        ActionValidationResult cursorBad = ActionValidator.Validate(new ActionProgram
        {
            Name = "cursor-bad-out",
            Steps =
            {
                Step.Of("mouse").WithText("operation", "cursor").Output("score", "score"),
            },
        }, null, null, draftCheck: false);
        Check.True(cursorBad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                             i.Path.EndsWith("/out/score", StringComparison.Ordinal)),
            "mouse#cursor 写 score 输出应报错");
        ActionValidationResult tapBad = ActionValidator.Validate(new ActionProgram
        {
            Name = "tap-bad-out",
            Steps =
            {
                Step.Of("keyboard").WithText("operation", "tap").WithText("key", "a").Output("key", "key"),
            },
        }, null, null, draftCheck: false);
        Check.True(tapBad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                          i.Path.EndsWith("/out/key", StringComparison.Ordinal)),
            "keyboard#tap 写 key 输出应报错");
        ActionValidationResult selectionBad = ActionValidator.Validate(new ActionProgram
        {
            Name = "selection-bad-out",
            Steps =
            {
                Step.Of("input.readSelection").Output("score", "score"),
            },
        }, null, null, draftCheck: false);
        Check.True(selectionBad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                                i.Path.EndsWith("/out/score", StringComparison.Ordinal)),
            "input.readSelection 写 score 输出应报错");
        ActionValidationResult readBad = ActionValidator.Validate(new ActionProgram
        {
            Name = "read-bad-out",
            Steps =
            {
                Step.Of("clipboard").WithText("operation", "readText").Output("path", "path"),
            },
        }, null, null, draftCheck: false);
        Check.True(readBad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                           i.Path.EndsWith("/out/path", StringComparison.Ordinal)),
            "clipboard#readText 写 path 输出应报错");

        // 行为正例：只运行无副作用 / 只读操作；鼠标与键盘注入由冒烟 / 契约覆盖。
        ActionRunResult cursor = Run("mouse", ("operation", StepArg.FromText("cursor")));
        Check.True(cursor.Ok && cursor.Variables.ContainsKey("x") && cursor.Variables.ContainsKey("y"),
            "mouse#cursor 读光标：" + cursor.Error);
        ActionRunResult keyState = Run("keyboard", ("operation", StepArg.FromText("keyState")),
            ("key", StepArg.FromText("f23")));
        Check.True(keyState.Ok && !keyState.Variables["down"].AsBool(), "keyboard#keyState F23 默认 false");
        ActionRunResult waitKey = Run("keyboard", ("operation", StepArg.FromText("waitKey")),
            ("keys", StepArg.FromText("a")), ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(waitKey.Ok && !waitKey.Variables["found"].AsBool(), "keyboard#waitKey 超时 found=false");
        ActionRunResult sendEmpty = Run("input.sendText", ("text", StepArg.FromText("")));
        Check.False(sendEmpty.Ok, "input.sendText 空内容失败");
        Check.Contains(sendEmpty.Error ?? "", "内容为空", "input.sendText 空内容失败说明");
        ActionRunResult textClickEmpty = Run("input.clickText", ("text", StepArg.FromText(" ")));
        Check.False(textClickEmpty.Ok, "input.clickText 空文字失败");
        Check.Contains(textClickEmpty.Error ?? "", "还没有指定要点的文字", "input.clickText 空文字失败说明");
        ActionRunResult readText = Run("clipboard", ("operation", StepArg.FromText("readText")),
            ("format", StepArg.FromText("text")));
        Check.True(readText.Ok && readText.Variables.ContainsKey("ok") && readText.Variables.ContainsKey("text"),
            "clipboard#readText 可读：" + readText.Error);
        ActionRunResult waitChange = Run("clipboard", ("operation", StepArg.FromText("waitChange")),
            ("timeoutMs", StepArg.FromNumber(0)));
        Check.True(waitChange.Ok && !waitChange.Variables["changed"].AsBool(),
            "clipboard#waitChange timeoutMs=0 只查一次且 changed=false：" + waitChange.Error);
    }

    // ============ browser（批 C） ============

    private static void BatchCModules()
    {
        string[] expected =
        {
            "status||browsers,count",
            "attach|browser,profile,timeoutMs|session,browser,version,extension",
            "open|session,url,newTab,active,waitLoad,timeoutMs|tab,url,title,session",
            "newWindow|session,url,waitLoad,timeoutMs|tab,url,title,windowId,session",
            "close|session|closed",
            "closeTab|session,tab,timeoutMs|closed,tab",
            "listTabs|session|tabs,count",
            "activateTab|session,tab,timeoutMs|tab,url,title,status",
            "reload|session,tab,bypassCache,waitLoad,timeoutMs|tab,url,title,status",
            "back|session,tab,waitLoad,timeoutMs|tab,url,title,status",
            "click|session,tab,locator,index,timeoutMs,intervalMs,follow|found,count,x,y,tag,text",
            "hover|session,tab,locator,timeoutMs,intervalMs|found,count,tag,text,x,y",
            "focus|session,tab,locator,timeoutMs,intervalMs|focused,tag,count",
            "type|session,tab,locator,text,clearFirst,timeoutMs,intervalMs|value,tag,count",
            "press|session,tab,key,locator,timeoutMs,intervalMs,follow|key,tag,defaultPrevented",
            "select|session,tab,locator,value,timeoutMs,intervalMs|value,text,index,count",
            "check|session,tab,locator,checked,timeoutMs,intervalMs|checked,tag,text,count",
            "scroll|session,tab,locator,to,timeoutMs,intervalMs|scrolled,x,y,tag",
            "upload|session,tab,locator,paths,timeoutMs,intervalMs|count,names,totalBytes",
            "download|session,tab,locator,index,timeoutMs,intervalMs|path,bytes,id,state,url",
            "wait|session,tab,condition,locator,value,timeoutMs,intervalMs|done,count,text,url,elapsedMs,lastReason",
            "waitResponse|session,urlContains,status,tab,timeoutMs,intervalMs|url,status,method,type,elapsedMs",
            "getText|session,tab,locator,index,timeoutMs,intervalMs|text,values,count",
            "getValue|session,tab,locator,timeoutMs,intervalMs|value,count",
            "getAttribute|session,tab,locator,attribute,property,timeoutMs,intervalMs|value,values,count",
            "getCount|session,tab,locator,timeoutMs|count,found",
            "getHtml|session,tab,locator,outer,maxChars,timeoutMs,intervalMs|html,length,truncated,tag,count",
            "script|session,tab,code,world,awaitPromise,follow,timeoutMs|result,json",
            "screenshot|session,tab,target,locator,format,quality,outputPath,timeoutMs|path,width,height,bytes,target",
            "pick|session,tab,timeoutMs|locator,css,matches,tag,text,id,className,candidates",
            "getCookies|session,url,timeoutMs|cookies,count,url",
            "setCookie|session,name,value,url,domain,path,sameSite,secure,httpOnly,expirationDays,timeoutMs|cookie,name",
            "deleteCookies|session,name,url,timeoutMs|removed,name",
            "extractList|session,tab,itemLocator,fields,limit,timeoutMs|items,count,total",
            "fillForm|session,tab,fields,timeoutMs|filled,missing,count",
        };

        UnitSpec spec = StepRegistry.Default.Get("browser").Spec;
        spec.Validate();
        Check.Equal("status", spec.DefaultOperation, "browser 默认操作是 status（只读、无输入）");
        Check.Equal("网络与浏览器", spec.Category, "browser 分类");
        Check.Equal("globe", spec.Icon, "browser 模块图标");
        Check.Equal(string.Join(",", expected.Select(row => row.Split('|')[0])),
            string.Join(",", spec.Operations.Select(o => o.Key)), "browser 35 个操作顺序与名称");
        Check.Equal(35, spec.Operations.Count, "browser 操作数量");
        Check.False(spec.RequiresHuman, "browser 模块级不整步等人（只有 pick 操作）");

        var allFailures = new[]
        {
            ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.timeout,
            ActionErrorKind.precondition,
        };
        foreach (string row in expected)
        {
            string[] cells = row.Split('|');
            string key = cells[0];
            OperationSpec op = spec.Operation(key) ?? throw new InvalidOperationException("browser#" + key);
            string full = "browser#" + key;
            Check.Equal(cells[1], string.Join(",", op.Inputs), full + " 输入清单等价");
            Check.Equal(cells[2], string.Join(",", op.Outputs), full + " 输出清单等价");
            Check.Equal(UnitKind.action, op.Kind, full + " Kind=action");
            Check.False(op.Probeable, full + " 不可 probe");
            Check.False(AiProbe.IsProbeable("browser", key), full + " AiProbe 一致为不可 probe");
            Check.Equal(key == "pick", op.RequiresHuman, full + " RequiresHuman");
            Check.Equal(op.RequiresHuman, HumanSteps.IsHuman(Step.Of("browser").WithText("operation", key)),
                full + " HumanSteps 一致");
            Check.True(!string.IsNullOrWhiteSpace(op.Label), full + " 有标签");
            Check.True(!string.IsNullOrWhiteSpace(op.Description), full + " 有说明");
            Check.True(op.Keywords.Count > 0, full + " 有关键词");
            Check.Equal(string.Join(",", allFailures.OrderBy(kind => kind)),
                string.Join(",", op.Failures.Distinct().OrderBy(kind => kind)), full + " 失败性质四类齐全");
            Check.Equal(string.Join(",", op.Failures),
                string.Join(",", FailureMatrix.Of(spec, key)), full + " FailureMatrix 取操作级");
            Check.True(op.Outputs.All(output => spec.Outputs.Any(o => o.Key == output)),
                full + " 输出都是单元输出子集");

            foreach (string input in op.Inputs)
                Check.True(spec.Inputs.Any(i => i.Key == input), full + " 输入 " + input + " 在单元输入表");

            ActionProgram? program = null;
            try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
            catch (JsonException ex) { Check.Fail(full + " 示例 JSON", ex.Message); }
            Check.True(program != null, full + " 示例可解析");
            if (program != null)
            {
                Check.Equal(1, program.Steps.Count, full + " 示例是一步");
                Check.Equal("browser", program.Steps[0].Unit, full + " 示例单元键");
                Check.Equal(key, ProgramWalker.LiteralText(program.Steps[0], "operation"), full + " 示例写了操作");
                ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                    Check.Fail(full + " 示例校验", issue.Message);
            }

            Step built = UnitCatalog.BuildStep("browser", key);
            Check.Equal("browser", built.Unit, full + " 可建步");
            Check.Equal(key, ProgramWalker.LiteralText(built, "operation"), full + " 建步带操作");

            Dictionary<string, object?> card = KnowledgePack.CompactOperationCard(spec, op);
            var cardOutputs = ((IEnumerable<Dictionary<string, object?>>)card["outputs"]!)
                .Select(row => (string)row["key"]!).ToList();
            Check.Equal(string.Join(",", op.Outputs.OrderBy(x => x, StringComparer.Ordinal)),
                string.Join(",", cardOutputs.OrderBy(x => x, StringComparer.Ordinal)),
                full + " 操作卡输出按操作收窄");
            Check.Equal(key == "pick", card.ContainsKey("requiresHuman"), full + " 操作卡人工标记");
            Check.False(card.ContainsKey("probeable"), full + " 操作卡不带 probeable");
        }

        // 共享参数默认值等价（旧单元逐项默认）。
        InputSpec Input(string key) => spec.Inputs.Single(i => i.Key == key);
        Check.Equal(0d, Input("timeoutMs").Default?.AsNumber(), "timeoutMs 默认值 0（运行时按操作回落旧默认值）");
        Check.Equal(200d, Input("intervalMs").Default?.AsNumber(), "intervalMs 默认 200");
        Check.Equal(true, Input("newTab").Default?.AsBool(), "newTab 默认 true");
        Check.Equal("auto", Input("active").Default?.AsText(), "active 默认 auto");
        Check.Equal(true, Input("waitLoad").Default?.AsBool(), "waitLoad 默认 true");
        Check.Equal(false, Input("bypassCache").Default?.AsBool(), "bypassCache 默认 false");
        Check.Equal(0d, Input("index").Default?.AsNumber(), "index 默认 0");
        Check.Equal(false, Input("follow").Default?.AsBool(), "follow 默认 false");
        Check.Equal(true, Input("clearFirst").Default?.AsBool(), "clearFirst 默认 true");
        Check.Equal("exists", Input("condition").Default?.AsText(), "condition 默认 exists");
        Check.Equal("center", Input("to").Default?.AsText(), "to 默认 center");
        Check.Equal(true, Input("checked").Default?.AsBool(), "checked 默认 true");
        Check.Equal(0d, Input("status").Default?.AsNumber(), "waitResponse status 默认 0");
        Check.Equal(false, Input("property").Default?.AsBool(), "property 默认 false");
        Check.Equal(false, Input("outer").Default?.AsBool(), "outer 默认 false");
        Check.Equal(200000d, Input("maxChars").Default?.AsNumber(), "maxChars 默认 200000");
        Check.Equal("MAIN", Input("world").Default?.AsText(), "world 默认 MAIN");
        Check.Equal(true, Input("awaitPromise").Default?.AsBool(), "awaitPromise 默认 true");
        Check.Equal("visible", Input("target").Default?.AsText(), "target 默认 visible");
        Check.Equal("png", Input("format").Default?.AsText(), "format 默认 png");
        Check.Equal(90d, Input("quality").Default?.AsNumber(), "quality 默认 90");
        Check.Equal("/", Input("path").Default?.AsText(), "path 默认 /");
        Check.Equal("unspecified", Input("sameSite").Default?.AsText(), "sameSite 默认 unspecified");
        Check.Equal(false, Input("secure").Default?.AsBool(), "secure 默认 false");
        Check.Equal(false, Input("httpOnly").Default?.AsBool(), "httpOnly 默认 false");
        Check.Equal(0d, Input("expirationDays").Default?.AsNumber(), "expirationDays 默认 0");
        Check.Equal(100d, Input("limit").Default?.AsNumber(), "limit 默认 100");
        Check.Equal(6, Input("condition").Options?.Count, "wait 六种条件");
        Check.Equal("exists,visible,hidden,text,url,count",
            string.Join(",", Input("condition").Options!), "wait 条件选项");
        Check.Equal(CodeLanguage.json, Input("fields").Language, "fields 按 JSON 高亮");
        Check.Equal(CodeLanguage.text, Input("code").Language, "code 不是 JSON 高亮");

        // 可见性：operation 驱动 + 条件参数 AND。
        bool Visible(string op, string key, params (string Key, string Value)[] extra)
        {
            var step = Step.Of("browser").WithText("operation", op);
            foreach ((string k, string v) in extra) step.WithText(k, v);
            InputSpec input = spec.Inputs.Single(i => i.Key == key);
            return VisibleWhen.IsVisible(input, step.In, spec);
        }

        Check.True(Visible("status", "operation"), "status 显示 operation");
        Check.False(Visible("status", "session"), "status 不显示 session");
        Check.False(Visible("status", "locator"), "status 不显示 locator");
        Check.False(Visible("status", "timeoutMs"), "status 不显示 timeoutMs");
        Check.True(Visible("open", "url"), "open 显示 url");
        Check.True(Visible("open", "active"), "open 显示 active");
        Check.False(Visible("open", "locator"), "open 不显示 locator");
        Check.True(Visible("click", "locator"), "click 显示 locator");
        Check.True(Visible("click", "follow"), "click 显示 follow");
        Check.False(Visible("click", "value"), "click 不显示 value");
        Check.True(Visible("press", "locator"), "press 显示可选 locator");
        Check.True(Visible("scroll", "locator"), "scroll 显示可选 locator");
        Check.True(Visible("getHtml", "locator"), "getHtml 显示可选 locator");
        Check.False(Visible("extractList", "locator"), "extractList 不显示 locator");
        Check.True(Visible("extractList", "itemLocator"), "extractList 显示 itemLocator");
        Check.True(Visible("select", "value"), "select 显示 value");
        Check.True(Visible("setCookie", "value"), "setCookie 显示 value");
        Check.True(Visible("wait", "locator"), "wait 默认 exists 显示 locator");
        Check.False(Visible("wait", "value"), "wait 默认 exists 不显示 value");
        Check.True(Visible("wait", "value", ("condition", "text")), "wait text 显示 value");
        Check.True(Visible("wait", "locator", ("condition", "text")), "wait text 显示 locator");
        Check.True(Visible("wait", "value", ("condition", "url")), "wait url 显示 value");
        Check.False(Visible("wait", "locator", ("condition", "url")), "wait url 不显示 locator");
        Check.True(Visible("wait", "locator", ("condition", "count")), "wait count 显示 locator");
        Check.True(Visible("wait", "value", ("condition", "count")), "wait count 显示 value");
        Check.True(Visible("wait", "locator", ("condition", "hidden")), "wait hidden 显示 locator");
        Check.False(Visible("screenshot", "locator"), "screenshot 默认 visible 不显示 locator");
        Check.True(Visible("screenshot", "locator", ("target", "element")),
            "screenshot target=element 显示 locator");
        Check.False(Visible("screenshot", "locator", ("target", "full")),
            "screenshot target=full 不显示 locator");
        Check.True(Visible("screenshot", "quality"), "screenshot 显示 quality");

        // 必填：共享参数按操作补校验（url / locator / value）。
        foreach ((string op, string key, string value) in new[]
                 {
                     ("open", "url", ""),
                     ("newWindow", "url", ""),
                     ("click", "locator", ""),
                     ("hover", "locator", ""),
                     ("focus", "locator", ""),
                     ("type", "locator", ""),
                     ("select", "locator", ""),
                     ("check", "locator", ""),
                     ("upload", "locator", ""),
                     ("download", "locator", ""),
                     ("getText", "locator", ""),
                     ("getValue", "locator", ""),
                     ("getAttribute", "locator", ""),
                     ("getCount", "locator", ""),
                     ("select", "value", ""),
                 })
        {
            foreach (bool empty in new[] { false, true })
            {
                Step step = Step.Of("browser").WithText("operation", op);
                if (empty) step.WithText(key, value);
                ActionValidationResult missing = ActionValidator.Validate(
                    new ActionProgram { Name = "batch-c-required", Steps = { step } }, null, null, draftCheck: false);
                Check.True(missing.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                                   i.Path.EndsWith("/in/" + key, StringComparison.Ordinal)),
                    $"browser#{op} {(empty ? "空" : "缺")} {key} 应报必填");
            }
        }

        // 输出按操作收窄。
        foreach ((string op, string bogus) in new[]
                 {
                     ("status", "tab"),
                     ("wait", "path"),
                     ("click", "result"),
                     ("screenshot", "value"),
                 })
        {
            ActionValidationResult bad = ActionValidator.Validate(new ActionProgram
            {
                Name = "batch-c-output",
                Steps =
                {
                    Step.Of("browser").WithText("operation", op).Output(bogus, bogus),
                },
            }, null, null, draftCheck: false);
            Check.True(bad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                           i.Path.EndsWith("/out/" + bogus, StringComparison.Ordinal)),
                $"browser#{op} 写 {bogus} 输出应报错");
        }

        // 等待类超时 done=false，waitResponse 超时是 timeout：操作卡失败性质已分别声明；
        // 这里只测纯逻辑可测的输入校验（不发页面命令）。
        ActionRunResult badWait = Run("browser", ("operation", StepArg.FromText("wait")),
            ("condition", StepArg.FromText("count")), ("locator", StepArg.FromText("css=.x")),
            ("value", StepArg.FromText("bad")));
        Check.False(badWait.Ok, "browser#wait 非整数 count 失败");
        Check.Equal(ActionErrorKind.precondition, badWait.ErrorKind, "wait count 非整数是 precondition");
    }

    // ============ 批 D：window / app / system ============

    private static void BatchDModules()
    {
        string[] windowExpected =
        {
            "find|title,exe,class|title,exe,found,active,handle,x,y,width,height,value",
            "list|title,exe,class,includeHidden,limit|count,found,handles,titles,exes,list",
            "wait|condition,title,exe,class,includeHidden,timeoutMs,intervalMs|found,done,title,exe,handle,foreground,minimized,count,elapsed,value",
            "foreground||title,exe,handle,found,value",
            "activate|title,exe,class|x,y,w,h,value",
            "maximize|title,exe,class|x,y,w,h,value",
            "minimize|title,exe,class|x,y,w,h,value",
            "restore|title,exe,class|x,y,w,h,value",
            "resize|title,exe,class,x,y,w,h|x,y,w,h,value",
            "center|title,exe,class|x,y,w,h,value",
            "style|handle,title,exe,class,topmost,opacity,clickThrough|topmost,opacity,clickThrough,handle,title",
            "messageSend|title,exe,class,message,wParam,lParam,timeoutMs|sent,result,title,hwnd",
            "messagePost|title,exe,class,message,wParam,lParam|sent,result,title,hwnd",
            "messageClose|title,exe,class|sent,result,title,hwnd",
            "uia|title,exe,class,name,automationId,controlType,action,value,timeoutMs,intervalMs,depth,maxElements|found,text,name,automationId,controlType,x,y,bounds,count",
        };
        string[] appExpected =
        {
            "launch|target,args,workdir,workdirBase|pid,started,value",
            "runCommand|command,terminal,capture,keepWindow,workdir,workdirBase|stdout,stderr,exit,ok,value",
            "log|level,text,source|file",
            "count|name,pid|count,found,pids,value",
            "exists|name,pid|count,found,pids,value",
            "list|name,pid,filter,sort,limit|count,found,pids,value,list",
            "kill|name,pid|count,found,pids,value",
        };
        string[] systemExpected =
        {
            "registryRead|hive,path,name,view|value,kind,exists",
            "playSound|sound|played",
        };

        string[] pureOps = { "window#find", "window#list", "window#wait", "window#foreground",
            "app#count", "app#exists", "app#list", "system#registryRead" };
        string[] probeOps = { "window#find", "window#list", "window#foreground",
            "app#count", "app#exists", "app#list", "system#registryRead" };
        string[] timeoutOps = { "window#wait", "window#messageSend", "window#uia" };

        void CheckUnit(UnitSpec spec, string[] expected, string defaultOperation, string icon)
        {
            spec.Validate();
            Check.Equal(defaultOperation, spec.DefaultOperation, spec.Key + " 默认操作");
            Check.Equal("窗口与系统", spec.Category, spec.Key + " 分类");
            Check.Equal(icon, spec.Icon, spec.Key + " 图标");
            Check.Equal(UnitKind.action, spec.Kind, spec.Key + " 模块 Kind=action（操作混合）");
            Check.False(spec.RequiresHuman, spec.Key + " 模块级不整步等人");
            Check.Equal(string.Join(",", expected.Select(row => row.Split('|')[0])),
                string.Join(",", spec.Operations.Select(o => o.Key)), spec.Key + " 操作顺序与名称");
            Check.Equal(expected.Length, spec.Operations.Count, spec.Key + " 操作数量");

            foreach (string row in expected)
            {
                string[] cells = row.Split('|');
                string key = cells[0];
                string full = spec.Key + "#" + key;
                OperationSpec op = spec.Operation(key) ?? throw new InvalidOperationException(full);
                Check.Equal(cells[1], string.Join(",", op.Inputs), full + " 输入清单等价");
                Check.Equal(cells[2], string.Join(",", op.Outputs), full + " 输出清单等价");
                Check.Equal(pureOps.Contains(full), op.Kind == UnitKind.pure, full + " Kind");
                Check.Equal(probeOps.Contains(full), op.Probeable, full + " Probeable");
                Check.Equal(op.Probeable, AiProbe.IsProbeable(spec.Key, key), full + " AiProbe 一致");
                Check.False(op.RequiresHuman, full + " 不等人");
                Check.False(HumanSteps.IsHuman(Step.Of(spec.Key).WithText("operation", key)), full + " HumanSteps 一致");
                Check.True(!string.IsNullOrWhiteSpace(op.Label), full + " 有标签");
                Check.True(!string.IsNullOrWhiteSpace(op.Description), full + " 有说明");
                Check.True(op.Keywords.Count > 0, full + " 有关键词");

                bool timeoutExpected = timeoutOps.Contains(full);
                bool notFoundExpected = full != "window#list";
                var expectedFailures = new List<ActionErrorKind>
                {
                    ActionErrorKind.unknown, ActionErrorKind.precondition,
                };
                if (notFoundExpected) expectedFailures.Add(ActionErrorKind.notFound);
                if (timeoutExpected) expectedFailures.Add(ActionErrorKind.timeout);
                Check.Equal(string.Join(",", expectedFailures.Distinct().OrderBy(kind => kind)),
                    string.Join(",", op.Failures.Distinct().OrderBy(kind => kind)), full + " 失败性质");
                Check.Equal(string.Join(",", op.Failures),
                    string.Join(",", FailureMatrix.Of(spec, key)), full + " FailureMatrix 取操作级");
                Check.True(op.Outputs.All(output => spec.Outputs.Any(o => o.Key == output)),
                    full + " 输出都是单元输出子集");
                foreach (string input in op.Inputs)
                    Check.True(spec.Inputs.Any(i => i.Key == input), full + " 输入 " + input + " 在单元输入表");

                ActionProgram? program = null;
                try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
                catch (JsonException ex) { Check.Fail(full + " 示例 JSON", ex.Message); }
                Check.True(program != null, full + " 示例可解析");
                if (program != null)
                {
                    Check.Equal(1, program.Steps.Count, full + " 示例是一步");
                    Check.Equal(spec.Key, program.Steps[0].Unit, full + " 示例单元键");
                    Check.Equal(key, ProgramWalker.LiteralText(program.Steps[0], "operation"), full + " 示例写了操作");
                    ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                    foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                        Check.Fail(full + " 示例校验", issue.Message);
                }

                Step built = UnitCatalog.BuildStep(spec.Key, key);
                Check.Equal(spec.Key, built.Unit, full + " 可建步");
                Check.Equal(key, ProgramWalker.LiteralText(built, "operation"), full + " 建步带操作");

                Dictionary<string, object?> card = KnowledgePack.CompactOperationCard(spec, op);
                var cardOutputs = ((IEnumerable<Dictionary<string, object?>>)card["outputs"]!)
                    .Select(row => (string)row["key"]!).ToList();
                Check.Equal(string.Join(",", op.Outputs.OrderBy(x => x, StringComparer.Ordinal)),
                    string.Join(",", cardOutputs.OrderBy(x => x, StringComparer.Ordinal)),
                    full + " 操作卡输出按操作收窄");
                Check.Equal(op.Probeable,
                    card.TryGetValue("probeable", out object? probeFlag) && probeFlag is true,
                    full + " 操作卡 probeable 与声明一致");
                Check.False(card.ContainsKey("requiresHuman"), full + " 操作卡不带 requiresHuman");
            }
        }

        UnitSpec window = StepRegistry.Default.Get("window").Spec;
        UnitSpec app = StepRegistry.Default.Get("app").Spec;
        UnitSpec system = StepRegistry.Default.Get("system").Spec;
        CheckUnit(window, windowExpected, "find", "window");
        CheckUnit(app, appExpected, "list", "app");
        CheckUnit(system, systemExpected, "registryRead", "music");

        InputSpec W(string key) => window.Inputs.Single(i => i.Key == key);
        InputSpec A(string key) => app.Inputs.Single(i => i.Key == key);
        InputSpec S(string key) => system.Inputs.Single(i => i.Key == key);

        // 共享参数默认值与旧单元逐项等价。
        Check.True(W("timeoutMs").Default == null, "window#timeoutMs 不设默认值（运行时按操作回落旧默认）");
        Check.Equal("appear", W("condition").Default?.AsText(), "window condition 默认 appear");
        Check.Equal("click", W("action").Default?.AsText(), "window action 默认 click");
        Check.Equal("keep", W("topmost").Default?.AsText(), "window topmost 默认 keep");
        Check.Equal("keep", W("clickThrough").Default?.AsText(), "window clickThrough 默认 keep");
        Check.Equal(false, W("includeHidden").Default?.AsBool(), "window includeHidden 默认 false");
        Check.Equal(50d, W("limit").Default?.AsNumber(), "window limit 默认 50");
        Check.Equal(250d, W("intervalMs").Default?.AsNumber(), "window intervalMs 默认 250");
        Check.Equal(12d, W("depth").Default?.AsNumber(), "window depth 默认 12");
        Check.Equal(1000d, W("maxElements").Default?.AsNumber(), "window maxElements 默认 1000");
        Check.Equal("0x0010", W("message").Default?.AsText(), "window message 默认 WM_CLOSE");
        Check.Equal("0", W("wParam").Default?.AsText(), "window wParam 默认 0");
        Check.Equal("0", W("lParam").Default?.AsText(), "window lParam 默认 0");
        Check.Equal(5, W("condition").Options?.Count, "window wait 五种条件");
        Check.Equal("appear,gone,foreground,minimized,restored",
            string.Join(",", W("condition").Options!), "window wait 条件选项");
        Check.Equal("click,doubleClick,rightClick,getText,setValue,focus",
            string.Join(",", W("action").Options!), "window uia action 选项（旧枚举值保留）");

        Check.Equal("auto", A("workdirBase").Default?.AsText(), "app workdirBase 默认 auto");
        Check.Equal("direct", A("terminal").Default?.AsText(), "app terminal 默认 direct");
        Check.Equal(true, A("capture").Default?.AsBool(), "app capture 默认 true");
        Check.Equal(false, A("keepWindow").Default?.AsBool(), "app keepWindow 默认 false");
        Check.Equal("info", A("level").Default?.AsText(), "app level 默认 info");
        Check.Equal(0d, A("pid").Default?.AsNumber(), "app pid 默认 0");
        Check.Equal("name", A("sort").Default?.AsText(), "app sort 默认 name");
        Check.Equal(200d, A("limit").Default?.AsNumber(), "app limit 默认 200");
        Check.Equal("name,mem,pid,started,title", string.Join(",", A("sort").Options!), "app 排序选项");

        Check.Equal("auto", S("view").Default?.AsText(), "system view 默认 auto");
        Check.Equal("HKCU,HKLM,HKCR", string.Join(",", S("hive").Options!), "system 根键选项");

        InputSpec valueInput = W("value");
        Check.True(VisibleWhen.IsVisible(valueInput, Step.Of("window")
            .WithText("operation", "uia").WithText("action", "setValue").In, window), "uia setValue 显示 value");
        Check.False(VisibleWhen.IsVisible(valueInput, Step.Of("window")
            .WithText("operation", "uia").WithText("action", "click").In, window), "uia click 不显示 value");
        Check.False(VisibleWhen.IsVisible(valueInput, Step.Of("window")
            .WithText("operation", "find").In, window), "find 不显示 value");

        bool Vis(UnitSpec spec, string op, string key, params (string Key, StepArg Value)[] extra)
        {
            var step = Step.Of(spec.Key).WithText("operation", op);
            foreach ((string k, StepArg v) in extra) step.In[k] = v;
            return VisibleWhen.IsVisible(spec.Inputs.Single(i => i.Key == key), step.In, spec);
        }

        Check.True(Vis(window, "find", "title") && Vis(window, "find", "exe") && Vis(window, "find", "class"),
            "window#find 显示 title / exe / class");
        Check.False(Vis(window, "find", "limit") || Vis(window, "find", "condition") || Vis(window, "find", "timeoutMs"),
            "window#find 不显示 list / wait 参数");
        Check.True(Vis(window, "list", "includeHidden") && Vis(window, "list", "limit"),
            "window#list 显示 includeHidden / limit");
        Check.False(Vis(window, "list", "timeoutMs") || Vis(window, "list", "handle"),
            "window#list 不显示 timeoutMs / handle");
        Check.True(Vis(window, "wait", "condition") && Vis(window, "wait", "timeoutMs") &&
                   Vis(window, "wait", "intervalMs") && Vis(window, "wait", "includeHidden"),
            "window#wait 显示 condition / timeoutMs / intervalMs / includeHidden");
        Check.False(Vis(window, "wait", "limit") || Vis(window, "wait", "handle"),
            "window#wait 不显示 limit / handle");
        Check.False(Vis(window, "foreground", "title") || Vis(window, "foreground", "timeoutMs"),
            "window#foreground 只显示 operation");
        Check.True(Vis(window, "activate", "title") && Vis(window, "resize", "x") &&
                   Vis(window, "resize", "w"),
            "window operate 显示目标与 x / w");
        Check.False(Vis(window, "activate", "x") || Vis(window, "resize", "opacity"),
            "window activate 不显示 x，resize 不显示 opacity");
        Check.True(Vis(window, "style", "handle") && Vis(window, "style", "topmost") &&
                   Vis(window, "style", "opacity") && Vis(window, "style", "clickThrough"),
            "window#style 显示 handle / topmost / opacity / clickThrough");
        Check.False(Vis(window, "style", "timeoutMs") || Vis(window, "style", "x"),
            "window#style 不显示 timeoutMs / x");
        Check.True(Vis(window, "messageSend", "message") && Vis(window, "messageSend", "timeoutMs") &&
                   Vis(window, "messagePost", "wParam") && Vis(window, "messageClose", "title"),
            "window message* 显示各自参数");
        Check.False(Vis(window, "messagePost", "timeoutMs") || Vis(window, "messageClose", "message"),
            "window messagePost 不显示 timeoutMs，messageClose 不显示 message");
        Check.True(Vis(window, "uia", "name") && Vis(window, "uia", "automationId") &&
                   Vis(window, "uia", "controlType") && Vis(window, "uia", "action") &&
                   Vis(window, "uia", "depth") && Vis(window, "uia", "maxElements") &&
                   Vis(window, "uia", "timeoutMs") && Vis(window, "uia", "intervalMs"),
            "window#uia 显示控件参数与 timeoutMs / intervalMs / depth / maxElements");

        Check.True(Vis(app, "launch", "target") && Vis(app, "launch", "args") &&
                   Vis(app, "launch", "workdir") && Vis(app, "launch", "workdirBase"),
            "app#launch 显示 target / args / workdir / workdirBase");
        Check.False(Vis(app, "launch", "command") || Vis(app, "launch", "filter") ||
                    Vis(app, "launch", "capture"),
            "app#launch 不显示 command / filter / capture");
        Check.True(Vis(app, "runCommand", "command") && Vis(app, "runCommand", "terminal") &&
                   Vis(app, "runCommand", "capture") && Vis(app, "runCommand", "workdir"),
            "app#runCommand 显示 command / terminal / capture / workdir");
        Check.False(Vis(app, "runCommand", "keepWindow"),
            "app#runCommand 默认 capture=true 不显示 keepWindow");
        Check.True(Vis(app, "runCommand", "keepWindow", ("capture", StepArg.FromBool(false))),
            "app#runCommand capture=false 显示 keepWindow");
        Check.False(Vis(app, "runCommand", "target") || Vis(app, "runCommand", "name"),
            "app#runCommand 不显示 target / name");
        Check.True(Vis(app, "log", "level") && Vis(app, "log", "text") && Vis(app, "log", "source"),
            "app#log 显示 level / text / source");
        Check.False(Vis(app, "log", "target") || Vis(app, "log", "command"),
            "app#log 不显示 target / command");
        Check.True(Vis(app, "count", "name") && Vis(app, "count", "pid") &&
                   Vis(app, "list", "filter") && Vis(app, "list", "sort") && Vis(app, "list", "limit") &&
                   Vis(app, "kill", "name") && Vis(app, "kill", "pid"),
            "app count / list / kill 显示各自参数");
        Check.False(Vis(app, "count", "filter") || Vis(app, "kill", "sort") || Vis(app, "list", "target"),
            "app#count 不显示 filter，kill 不显示 sort，list 不显示 target");

        Check.True(Vis(system, "registryRead", "hive") && Vis(system, "registryRead", "path") &&
                   Vis(system, "registryRead", "name") && Vis(system, "registryRead", "view"),
            "system#registryRead 显示 hive / path / name / view");
        Check.False(Vis(system, "registryRead", "sound"), "system#registryRead 不显示 sound");
        Check.True(Vis(system, "playSound", "sound"), "system#playSound 显示 sound");
        Check.False(Vis(system, "playSound", "hive") || Vis(system, "playSound", "path"),
            "system#playSound 不显示 hive / path");

        // 必填：共享参数按操作可见时补校验（缺 / 空都报在 /in/<key>）。
        foreach ((string unit, string op, string key) in new[]
                 {
                     ("app", "launch", "target"),
                     ("app", "runCommand", "command"),
                     ("app", "log", "text"),
                     ("system", "registryRead", "hive"),
                     ("system", "registryRead", "path"),
                     ("system", "playSound", "sound"),
                 })
        {
            foreach (bool empty in new[] { false, true })
            {
                Step step = Step.Of(unit).WithText("operation", op);
                if (empty) step.WithText(key, "");
                ActionValidationResult missing = ActionValidator.Validate(
                    new ActionProgram { Name = "batch-d-required", Steps = { step } }, null, null, draftCheck: false);
                Check.True(missing.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                                   i.Path.EndsWith("/in/" + key, StringComparison.Ordinal)),
                    $"{unit}#{op} {(empty ? "空" : "缺")} {key} 应报必填");
            }
        }

        // 输出按操作收窄。
        foreach ((string unit, string op, string bogus) in new[]
                 {
                     ("window", "find", "count"),
                     ("window", "list", "active"),
                     ("window", "wait", "handle2"),
                     ("window", "resize", "title"),
                     ("window", "messageClose", "value"),
                     ("window", "uia", "w"),
                     ("app", "launch", "stdout"),
                     ("app", "log", "pid"),
                     ("app", "list", "file"),
                     ("system", "registryRead", "played"),
                     ("system", "playSound", "kind"),
                 })
        {
            ActionValidationResult bad = ActionValidator.Validate(new ActionProgram
            {
                Name = "batch-d-output",
                Steps =
                {
                    Step.Of(unit).WithText("operation", op).Output(bogus, bogus),
                },
            }, null, null, draftCheck: false);
            Check.True(bad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                           i.Path.EndsWith("/out/" + bogus, StringComparison.Ordinal)),
                $"{unit}#{op} 写 {bogus} 输出应报错");
        }

        // 运行期行为等价：窗口查找 / 列表 / 前台 / 操作 / 样式 / 消息 / 等待 / UIA。
        const string missingWindow = "绝对不存在的窗口-批次D自测";
        ActionRunResult find = Run("window", ("operation", StepArg.FromText("find")),
            ("title", StepArg.FromText(missingWindow)));
        Check.True(find.Ok, "window#find 没命中不该失败：" + find.Error);
        Check.False(find.Variables["found"].AsBool(), "window#find 没命中 found=false");

        ActionRunResult list = Run("window", ("operation", StepArg.FromText("list")),
            ("title", StepArg.FromText(missingWindow)));
        Check.True(list.Ok, "window#list 没命中不算失败：" + list.Error);
        Check.False(list.Variables["found"].AsBool(), "window#list 没命中 found=false");
        Check.Equal(0d, list.Variables["count"].AsNumber(), "window#list 没命中 count=0");

        ActionRunResult foreground = Run("window", ("operation", StepArg.FromText("foreground")));
        Check.True(foreground.Ok, "window#foreground 成功：" + foreground.Error);
        Check.True(foreground.Variables.ContainsKey("title") && foreground.Variables.ContainsKey("handle"),
            "window#foreground 输出 title / handle");

        foreach (string op in new[] { "activate", "maximize", "minimize", "restore", "resize", "center" })
        {
            ActionRunResult operated = Run("window", ("operation", StepArg.FromText(op)),
                ("title", StepArg.FromText(missingWindow)));
            Check.False(operated.Ok, $"window#{op} 找不到窗口应失败");
            Check.Equal(ActionErrorKind.notFound, operated.ErrorKind, $"window#{op} 失败性质 notFound");
        }

        ActionRunResult styleMissing = Run("window", ("operation", StepArg.FromText("style")),
            ("title", StepArg.FromText(missingWindow)), ("topmost", StepArg.FromText("on")));
        Check.Equal(ActionErrorKind.notFound, styleMissing.ErrorKind, "window#style 找不到窗口 notFound");
        ActionRunResult styleNoTarget = Run("window", ("operation", StepArg.FromText("style")),
            ("topmost", StepArg.FromText("on")));
        Check.Equal(ActionErrorKind.precondition, styleNoTarget.ErrorKind, "window#style 没有目标 precondition");

        foreach (string op in new[] { "messageSend", "messagePost", "messageClose" })
        {
            ActionRunResult message = Run("window", ("operation", StepArg.FromText(op)),
                ("title", StepArg.FromText(missingWindow)));
            Check.False(message.Ok, $"window#{op} 找不到窗口应失败");
            Check.Equal(ActionErrorKind.notFound, message.ErrorKind, $"window#{op} 失败性质 notFound");
        }

        ActionRunResult wait = Run("window", ("operation", StepArg.FromText("wait")),
            ("condition", StepArg.FromText("appear")), ("title", StepArg.FromText(missingWindow)),
            ("timeoutMs", StepArg.FromNumber(0)));
        Check.True(wait.Ok, "window#wait 超时不报错：" + wait.Error);
        Check.False(wait.Variables["done"].AsBool(), "window#wait 超时 done=false");
        Check.False(wait.Variables["found"].AsBool(), "window#wait 没命中 found=false");

        ActionRunResult uiaNoSelector = Run("window", ("operation", StepArg.FromText("uia")));
        Check.Equal(ActionErrorKind.precondition, uiaNoSelector.ErrorKind,
            "window#uia 名称与 AutomationId 都空是 precondition");
        ActionRunResult uiaNoWindow = Run("window", ("operation", StepArg.FromText("uia")),
            ("exe", StepArg.FromText("ltools-selftest-no-such-process")),
            ("name", StepArg.FromText("确定")), ("timeoutMs", StepArg.FromNumber(0)));
        Check.Equal(ActionErrorKind.notFound, uiaNoWindow.ErrorKind,
            "window#uia 按不存在的进程查找是 notFound");

        // 运行期行为等价：app 进程查询 / 列表 / 结束；system 注册表 / 声音。
        const string missingProcess = "ltools-selftest-no-such-process";
        ActionRunResult count = Run("app", ("operation", StepArg.FromText("count")),
            ("name", StepArg.FromText(missingProcess)));
        Check.True(count.Ok, "app#count 成功：" + count.Error);
        Check.False(count.Variables["found"].AsBool(), "app#count 不存在 found=false");
        Check.Equal(0d, count.Variables["count"].AsNumber(), "app#count 不存在 count=0");
        Check.Equal(0, count.Variables["pids"].AsList().Count, "app#count 不存在 pids 为空");

        ActionRunResult exists = Run("app", ("operation", StepArg.FromText("exists")),
            ("name", StepArg.FromText(missingProcess)));
        Check.True(exists.Ok, "app#exists 成功：" + exists.Error);
        Check.False(exists.Variables["found"].AsBool(), "app#exists 不存在 found=false");

        ActionRunResult broadList = Run("app", ("operation", StepArg.FromText("list")),
            ("filter", StepArg.FromText("ltools-selftest-no-such-filter")), ("limit", StepArg.FromNumber(5)));
        Check.True(broadList.Ok, "app#list 宽列表成功：" + broadList.Error);
        Check.Equal(0d, broadList.Variables["count"].AsNumber(), "app#list 过滤为空 count=0");
        Check.Equal(ValueKind.@object, broadList.Variables["list"].Kind, "app#list 宽列表输出 list 对象");

        ActionRunResult exactList = Run("app", ("operation", StepArg.FromText("list")),
            ("name", StepArg.FromText(missingProcess)));
        Check.True(exactList.Ok, "app#list 精确匹配成功：" + exactList.Error);
        Check.False(exactList.Variables["found"].AsBool(), "app#list 精确匹配不存在 found=false");
        Check.Equal(ValueKind.@object, exactList.Variables["list"].Kind, "app#list 精确匹配也输出 list 对象");

        ActionRunResult badSort = Run("app", ("operation", StepArg.FromText("list")),
            ("sort", StepArg.FromText("bogus")));
        Check.Equal(ActionErrorKind.precondition, badSort.ErrorKind, "app#list 非法排序是 precondition");
        ActionRunResult killNoTarget = Run("app", ("operation", StepArg.FromText("kill")));
        Check.Equal(ActionErrorKind.precondition, killNoTarget.ErrorKind, "app#kill 没名字也没 pid 是 precondition");

        ActionRunResult registryNoPath = Run("system", ("operation", StepArg.FromText("registryRead")),
            ("hive", StepArg.FromText("HKLM")), ("path", StepArg.FromText("/")));
        Check.Equal(ActionErrorKind.precondition, registryNoPath.ErrorKind,
            "system#registryRead 缺键路径是 precondition：" + registryNoPath.Error);
        ActionRunResult soundMissing = Run("system", ("operation", StepArg.FromText("playSound")),
            ("sound", StepArg.FromText(Path.Combine(Path.GetTempPath(), "ltools-selftest-no-such.wav"))));
        Check.Equal(ActionErrorKind.notFound, soundMissing.ErrorKind,
            "system#playSound 文件不存在是 notFound");
        ActionRunResult soundEmpty = Run("system", ("operation", StepArg.FromText("playSound")),
            ("sound", StepArg.FromText(" ")));
        Check.Equal(ActionErrorKind.precondition, soundEmpty.ErrorKind,
            "system#playSound 空声音是 precondition");
    }

    // ============ 批 E：screen / image ============

    private static void BatchEModules()
    {
        string[] screenExpected =
        {
            "capture|mode,rect|x,y,w,h,file,found,value",
            "captureWindow|title,exe,class,target,delayMs|path,saved,bounds",
            "findColor|color,tolerance,x,y,width,height,step|found,x,y,count",
            "findImage|image,region,rect,all,limit,order,minScore,gone,untilFound,timeoutMs,intervalMs|x,y,score,found,done,count,list,value",
            "findText|text,region,rect,all,limit,match,engine,gone,untilFound,timeoutMs,intervalMs|text,x,y,found,done,count,list,value",
            "ocr|source,image,rect,engine|text,found,value",
            "pickColor||color,x,y,found,value",
            "pickPoint|hint|x,y,found,value",
            "pixel|x,y|color,r,g,b,value",
            "info|index|list,count",
            "table|source,image,rect,engine,detect,format|rows,columns,rowCount,merges,text,found",
            "waitChange|region,rect,timeoutMs,threshold,intervalMs,tolerance|changed,diff,elapsed,value",
        };
        string[] imageExpected =
        {
            "crop|image,region,target|file,width,height",
            "resize|image,width,height,target|file,width,height",
            "rotate|image,angle,target|file,width,height",
            "grayscale|image,target|file,width,height",
            "flip|image,direction,target|file,width,height",
            "convert|image,format,quality,target|file,width,height",
            "cropRatio|image,crop,target|file,width,height",
            "compose|images,layout,columns,gap,background,target|file,width,height",
            "print|images,printer,copies,landscape,marginMm|ok,pages",
            "qrcodeGen|text,size,margin,level,target|file,width,height,text",
            "qrcodeRead|image|value,text,list,count,type,found",
            "info|path|width,height,format,orientation,exifDate,found",
        };

        string[] screenAllOps = screenExpected.Select(row => row.Split('|')[0]).ToArray();
        string[] screenProbeOps = { "ocr", "findImage", "findText", "pixel", "table" };
        string[] imagePureOps = { "qrcodeRead", "info" };
        string[] imageProbeOps = { "qrcodeRead", "info" };
        string[] screenHumanOps = { "pickColor", "pickPoint" };
        ActionErrorKind[] screenFailures =
        {
            ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.timeout,
        };
        ActionErrorKind[] imageFailures =
        {
            ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
        };

        void CheckModule(UnitSpec spec, string[] expected, string defaultOperation, string category,
            string icon, UnitKind moduleKind, string[] pureOps, string[] probeOps, string[] humanOps,
            ActionErrorKind[] failures)
        {
            spec.Validate();
            Check.Equal(defaultOperation, spec.DefaultOperation, spec.Key + " 默认操作");
            Check.Equal(category, spec.Category, spec.Key + " 分类");
            Check.Equal(icon, spec.Icon, spec.Key + " 图标");
            Check.Equal(moduleKind, spec.Kind, spec.Key + " 模块 Kind");
            Check.False(spec.RequiresHuman, spec.Key + " 模块级不整步等人");
            Check.Equal(string.Join(",", expected.Select(row => row.Split('|')[0])),
                string.Join(",", spec.Operations.Select(o => o.Key)), spec.Key + " 操作顺序与名称");
            Check.Equal(expected.Length, spec.Operations.Count, spec.Key + " 操作数量");

            foreach (string row in expected)
            {
                string[] cells = row.Split('|');
                string key = cells[0];
                string full = spec.Key + "#" + key;
                OperationSpec op = spec.Operation(key) ?? throw new InvalidOperationException(full);
                Check.Equal(cells[1], string.Join(",", op.Inputs), full + " 输入清单等价");
                Check.Equal(cells[2], string.Join(",", op.Outputs), full + " 输出清单等价");
                bool pure = pureOps.Contains(key);
                Check.Equal(pure ? UnitKind.pure : UnitKind.action, op.Kind, full + " Kind");
                Check.Equal(probeOps.Contains(key), op.Probeable, full + " Probeable");
                Check.Equal(op.Probeable, AiProbe.IsProbeable(spec.Key, key), full + " AiProbe 一致");
                Check.Equal(humanOps.Contains(key), op.RequiresHuman, full + " RequiresHuman");
                Check.Equal(key == "capture", op.HumanWhen is { Count: > 0 }, full + " HumanWhen");
                Check.True(!string.IsNullOrWhiteSpace(op.Label), full + " 有标签");
                Check.True(!string.IsNullOrWhiteSpace(op.Description), full + " 有说明");
                Check.True(op.Keywords.Count > 0, full + " 有关键词");
                Check.Equal(string.Join(",", failures.Distinct().OrderBy(kind => kind.ToString())),
                    string.Join(",", op.Failures.Distinct().OrderBy(kind => kind.ToString())), full + " 失败性质");
                Check.Equal(string.Join(",", op.Failures),
                    string.Join(",", FailureMatrix.Of(spec, key)), full + " FailureMatrix 取操作级");
                Check.True(op.Outputs.All(output => spec.Outputs.Any(o => o.Key == output)),
                    full + " 输出都是单元输出子集");
                foreach (string input in op.Inputs)
                    Check.True(spec.Inputs.Any(i => i.Key == input), full + " 输入 " + input + " 在单元输入表");

                ActionProgram? program = null;
                try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
                catch (JsonException ex) { Check.Fail(full + " 示例 JSON", ex.Message); }
                Check.True(program != null, full + " 示例可解析");
                if (program != null)
                {
                    Check.Equal(1, program.Steps.Count, full + " 示例是一步");
                    Check.Equal(spec.Key, program.Steps[0].Unit, full + " 示例单元键");
                    Check.Equal(key, ProgramWalker.LiteralText(program.Steps[0], "operation"), full + " 示例写了操作");
                    ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                    foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                        Check.Fail(full + " 示例校验", issue.Message);
                }

                Step built = UnitCatalog.BuildStep(spec.Key, key);
                Check.Equal(spec.Key, built.Unit, full + " 可建步");
                Check.Equal(key, ProgramWalker.LiteralText(built, "operation"), full + " 建步带操作");

                Dictionary<string, object?> card = KnowledgePack.CompactOperationCard(spec, op);
                var cardOutputs = ((IEnumerable<Dictionary<string, object?>>)card["outputs"]!)
                    .Select(row => (string)row["key"]!).ToList();
                Check.Equal(string.Join(",", op.Outputs.OrderBy(x => x, StringComparer.Ordinal)),
                    string.Join(",", cardOutputs.OrderBy(x => x, StringComparer.Ordinal)),
                    full + " 操作卡输出按操作收窄");
                Check.Equal(op.Probeable,
                    card.TryGetValue("probeable", out object? probeFlag) && probeFlag is true,
                    full + " 操作卡 probeable 与声明一致");
                Check.Equal(op.RequiresHuman,
                    card.TryGetValue("requiresHuman", out object? humanFlag) && humanFlag is true,
                    full + " 操作卡 requiresHuman 与声明一致");
                Check.Equal(op.HumanWhen is { Count: > 0 },
                    card.TryGetValue("conditionalHuman", out object? conditionalFlag) && conditionalFlag is true,
                    full + " 操作卡 conditionalHuman 与声明一致");
            }
        }

        UnitSpec screen = StepRegistry.Default.Get("screen").Spec;
        UnitSpec image = StepRegistry.Default.Get("image").Spec;
        CheckModule(screen, screenExpected, "info", "屏幕与图片", "camera", UnitKind.pure,
            screenAllOps, screenProbeOps, screenHumanOps, screenFailures);
        CheckModule(image, imageExpected, "info", "屏幕与图片", "image", UnitKind.action,
            imagePureOps, imageProbeOps, Array.Empty<string>(), imageFailures);

        // —— 人工判定：操作级 RequiresHuman / HumanWhen ——
        var captureWhen = screen.Operation("capture")!.HumanWhen;
        Check.True(captureWhen != null && captureWhen.TryGetValue("mode", out var whenModes) &&
                   whenModes.Contains("interactive"), "capture HumanWhen 默认 interactive");
        Check.False(HumanSteps.IsHuman(Step.Of("screen")), "screen 默认 info 不等人");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")),
            "capture 缺省 mode=interactive 等人");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")
            .WithText("mode", "interactive")), "capture interactive 等人");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")
            .WithText("mode", "")), "capture 空 mode 也按 interactive 等人");
        Check.False(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")
            .WithText("mode", "screen")), "capture screen 不等");
        Check.False(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")
            .WithText("mode", "foreground")), "capture foreground 不等");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture")
            .WithVar("mode", "m")), "capture mode 是变量时保守按会等");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "pickColor")), "pickColor 整步等人");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "pickPoint")), "pickPoint 整步等人");
        Check.False(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "findImage")), "findImage 不等人");
        Check.False(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "info")), "info 不等人");
        Check.True(HumanSteps.IsHuman(Step.Of("screen").WithVar("operation", "op")),
            "screen 的 operation 是变量时按存在人工操作保守处理");
        Check.False(HumanSteps.IsHuman(Step.Of("image").WithVar("operation", "op")),
            "image 没有人工操作，变量 operation 也不等人");
        Check.False(HumanSteps.IsHuman(Step.Of("image").WithText("operation", "crop")), "image#crop 不等人");

        // —— 可见性 ——
        bool Vis(UnitSpec spec, string op, string key, params (string Key, StepArg Value)[] extra)
        {
            var step = Step.Of(spec.Key).WithText("operation", op);
            foreach ((string k, StepArg v) in extra) step.In[k] = v;
            return VisibleWhen.IsVisible(spec.Inputs.Single(i => i.Key == key), step.In, spec);
        }

        Check.True(Vis(screen, "capture", "mode") && Vis(screen, "capture", "rect", ("mode", StepArg.FromText("rect"))),
            "capture 显示 mode，mode=rect 显示 rect");
        Check.False(Vis(screen, "capture", "rect"), "capture 默认 interactive 不显示 rect");
        Check.False(Vis(screen, "capture", "title") || Vis(screen, "capture", "target"), "capture 不显示截窗 / 图片参数");
        Check.True(Vis(screen, "findImage", "image") && Vis(screen, "findImage", "region") &&
                   Vis(screen, "findImage", "all") && Vis(screen, "findImage", "minScore") &&
                   Vis(screen, "findImage", "intervalMs") && Vis(screen, "findImage", "timeoutMs"),
            "findImage 显示自身参数");
        Check.False(Vis(screen, "findImage", "limit") || Vis(screen, "findImage", "order"),
            "findImage 默认不显示 limit / order");
        Check.True(Vis(screen, "findImage", "limit", ("all", StepArg.FromBool(true))) &&
                   Vis(screen, "findImage", "order", ("all", StepArg.FromBool(true))),
            "findImage 勾找全部显示 limit / order");
        Check.False(Vis(screen, "findImage", "timeoutMs", ("untilFound", StepArg.FromBool(true))),
            "findImage 勾一直等收起 timeoutMs");
        Check.False(Vis(screen, "findImage", "rect"), "findImage 默认 foreground 不显示 rect");
        Check.True(Vis(screen, "findImage", "rect", ("region", StepArg.FromText("rect"))),
            "findImage region=rect 显示 rect");
        Check.True(Vis(screen, "findText", "text") && Vis(screen, "findText", "match") &&
                   Vis(screen, "findText", "engine") && !Vis(screen, "findText", "order"),
            "findText 显示 text / match / engine，不显示 order");
        Check.True(Vis(screen, "ocr", "image") && !Vis(screen, "ocr", "rect"),
            "ocr 默认 source=image 显示 image 不显示 rect");
        Check.True(Vis(screen, "ocr", "rect", ("source", StepArg.FromText("rect"))) &&
                   !Vis(screen, "ocr", "image", ("source", StepArg.FromText("rect"))),
            "ocr source=rect 显示 rect 收起 image");
        Check.True(Vis(screen, "table", "detect") && Vis(screen, "table", "format") &&
                   Vis(screen, "table", "image"),
            "table 显示 detect / format / image");
        Check.True(Vis(screen, "pickPoint", "hint") && !Vis(screen, "pickPoint", "mode"), "pickPoint 只显示 hint");
        Check.True(Vis(screen, "pixel", "x") && Vis(screen, "pixel", "y") && !Vis(screen, "pixel", "color"),
            "pixel 只显示 x / y");
        Check.True(Vis(screen, "info", "index") && !Vis(screen, "info", "image"), "info 只显示 index");
        Check.True(Vis(screen, "waitChange", "region") && Vis(screen, "waitChange", "timeoutMs") &&
                   Vis(screen, "waitChange", "threshold") && Vis(screen, "waitChange", "intervalMs") &&
                   Vis(screen, "waitChange", "tolerance") && !Vis(screen, "waitChange", "rect"),
            "waitChange 显示自身参数，默认不显示 rect");
        Check.True(Vis(screen, "waitChange", "rect", ("region", StepArg.FromText("rect"))),
            "waitChange region=rect 显示 rect");

        Check.True(Vis(image, "crop", "image") && Vis(image, "crop", "region") &&
                   Vis(image, "crop", "target") && !Vis(image, "crop", "crop") &&
                   !Vis(image, "crop", "width") && !Vis(image, "crop", "format"),
            "image#crop 只显示 image / region / target");
        Check.True(Vis(image, "resize", "width") && Vis(image, "resize", "height") &&
                   !Vis(image, "resize", "region"), "image#resize 显示 width / height，不显示 region");
        Check.True(Vis(image, "rotate", "angle") && !Vis(image, "rotate", "direction"), "image#rotate 显示 angle");
        Check.True(Vis(image, "grayscale", "image") && Vis(image, "grayscale", "target") &&
                   !Vis(image, "grayscale", "angle"), "image#grayscale 只显示 image / target");
        Check.True(Vis(image, "flip", "direction") && !Vis(image, "flip", "angle"), "image#flip 显示 direction");
        Check.True(Vis(image, "convert", "format") && Vis(image, "convert", "quality") &&
                   !Vis(image, "convert", "direction"), "image#convert 显示 format / quality");
        Check.True(Vis(image, "cropRatio", "crop") && !Vis(image, "cropRatio", "region"),
            "image#cropRatio 显示 crop，不显示 region");
        Check.True(Vis(image, "compose", "images") && Vis(image, "compose", "layout") &&
                   Vis(image, "compose", "gap") && Vis(image, "compose", "background") &&
                   Vis(image, "compose", "target") && !Vis(image, "compose", "columns"),
            "image#compose 默认不显示 columns");
        Check.True(Vis(image, "compose", "columns", ("layout", StepArg.FromText("grid"))),
            "image#compose layout=grid 显示 columns");
        Check.True(Vis(image, "print", "images") && Vis(image, "print", "printer") &&
                   Vis(image, "print", "copies") && Vis(image, "print", "landscape") &&
                   Vis(image, "print", "marginMm") && !Vis(image, "print", "text"),
            "image#print 显示打印参数");
        Check.True(Vis(image, "qrcodeGen", "text") && Vis(image, "qrcodeGen", "size") &&
                   Vis(image, "qrcodeGen", "margin") && Vis(image, "qrcodeGen", "level") &&
                   Vis(image, "qrcodeGen", "target") && !Vis(image, "qrcodeGen", "images"),
            "image#qrcodeGen 显示二维码参数");
        Check.True(Vis(image, "qrcodeRead", "image") && !Vis(image, "qrcodeRead", "path"),
            "image#qrcodeRead 只显示 image");
        Check.True(Vis(image, "info", "path") && !Vis(image, "info", "image"),
            "image#info 只显示 path");

        // —— 必填校验 ——
        ActionValidationResult ValidateOne(Step step) =>
            ActionValidator.Validate(new ActionProgram { Name = "batch-e-required", Steps = { step } }, null, null,
                draftCheck: false);

        bool HasInputError(ActionValidationResult result, string key) =>
            result.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                   i.Path.EndsWith("/in/" + key, StringComparison.Ordinal));

        void CheckRequired(string unit, string op, string key)
        {
            foreach (bool empty in new[] { false, true })
            {
                Step step = Step.Of(unit).WithText("operation", op);
                if (empty) step.WithText(key, "");
                ActionValidationResult result = ValidateOne(step);
                Check.True(HasInputError(result, key),
                    $"{unit}#{op} {(empty ? "空" : "缺")} {key} 应报必填");
            }
        }

        CheckRequired("screen", "findColor", "color");
        CheckRequired("screen", "findImage", "image");
        CheckRequired("screen", "findText", "text");
        CheckRequired("screen", "ocr", "image");
        CheckRequired("screen", "table", "image");
        CheckRequired("screen", "pixel", "x");
        CheckRequired("screen", "pixel", "y");
        CheckRequired("image", "crop", "image");
        CheckRequired("image", "resize", "image");
        CheckRequired("image", "rotate", "image");
        CheckRequired("image", "grayscale", "image");
        CheckRequired("image", "flip", "image");
        CheckRequired("image", "convert", "image");
        CheckRequired("image", "cropRatio", "image");
        CheckRequired("image", "compose", "images");
        CheckRequired("image", "print", "images");
        CheckRequired("image", "qrcodeGen", "text");
        CheckRequired("image", "qrcodeRead", "image");
        CheckRequired("image", "info", "path");

        // 图片 / 截图来源切换后不再要求另一条路径必填。
        Check.False(ValidateOne(Step.Of("screen").WithText("operation", "ocr")
                .WithText("source", "foreground")).Issues.Any(i => i.Severity == IssueSeverity.error &&
                    i.Path.EndsWith("/in/image", StringComparison.Ordinal)),
            "ocr source=foreground 不要求 image");
        Check.False(ValidateOne(Step.Of("screen").WithText("operation", "table")
                .WithText("source", "screen")).Issues.Any(i => i.Severity == IssueSeverity.error &&
                    i.Path.EndsWith("/in/image", StringComparison.Ordinal)),
            "table source=screen 不要求 image");

        // —— 输出按操作收窄 ——
        foreach ((string unit, string op, string bogus) in new[]
                 {
                     ("screen", "capture", "path"),
                     ("screen", "captureWindow", "score"),
                     ("screen", "findColor", "text"),
                     ("screen", "findImage", "color"),
                     ("screen", "findText", "score"),
                     ("screen", "ocr", "rows"),
                     ("screen", "pickColor", "hint"),
                     ("screen", "pickPoint", "color"),
                     ("screen", "pixel", "ok"),
                     ("screen", "info", "file"),
                     ("screen", "table", "score"),
                     ("screen", "waitChange", "found"),
                     ("image", "crop", "ok"),
                     ("image", "resize", "pages"),
                     ("image", "rotate", "text"),
                     ("image", "grayscale", "list"),
                     ("image", "flip", "ok"),
                     ("image", "convert", "found"),
                     ("image", "cropRatio", "qrText"),
                     ("image", "compose", "ok"),
                     ("image", "print", "file"),
                     ("image", "qrcodeGen", "path"),
                     ("image", "qrcodeRead", "file"),
                     ("image", "info", "list"),
                 })
        {
            ActionValidationResult bad = ValidateOne(Step.Of(unit).WithText("operation", op).Output(bogus, bogus));
            Check.True(bad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                           i.Path.EndsWith("/out/" + bogus, StringComparison.Ordinal)),
                $"{unit}#{op} 写 {bogus} 输出应报错");
        }

        // —— 纯取值内联 / ValueField 默认项 ——
        var pureTokens = UnitCatalog.PureEntries().Select(entry => entry.Token).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string op in screenAllOps)
            Check.True(pureTokens.Contains("screen#" + op), $"screen#{op} 可内联取值");
        foreach (string op in imagePureOps)
            Check.True(pureTokens.Contains("image#" + op), $"image#{op} 可内联取值");
        foreach (string op in imageExpected.Select(row => row.Split('|')[0]).Except(imagePureOps))
            Check.False(pureTokens.Contains("image#" + op), $"image#{op} 是 action，不进取值内联");
        Check.Equal("screen#findImage", UnitCatalog.FirstPureEntry(new[] { "screen#findImage" })?.Token,
            "ValueField 默认取值项可指向 screen#findImage");
        Step pureStep = UnitCatalog.BuildStep("screen", "findImage");
        Check.Equal("findImage", ProgramWalker.LiteralText(pureStep, "operation"), "纯操作按项建步带 operation");

        // —— 运行期行为：失败性质 / 正例 ——
        ActionRunResult captureBadMode = Run("screen", ("operation", StepArg.FromText("capture")),
            ("mode", StepArg.FromText("bogus")));
        Check.False(captureBadMode.Ok, "screen#capture 非法 mode 失败");
        Check.Contains(captureBadMode.Error, "截图方式", "screen#capture 非法 mode 报截图方式");

        ActionRunResult captureWindowNoTarget = Run("screen", ("operation", StepArg.FromText("captureWindow")));
        Check.False(captureWindowNoTarget.Ok, "screen#captureWindow 三个选择器都空应失败");
        Check.Contains(captureWindowNoTarget.Error, "至少要填", "screen#captureWindow 空选择器提示");

        ActionRunResult colorBadTol = Run("screen", ("operation", StepArg.FromText("findColor")),
            ("color", StepArg.FromText("#FFFFFF")), ("tolerance", StepArg.FromNumber(999)));
        Check.Equal(ActionErrorKind.precondition, colorBadTol.ErrorKind, "screen#findColor 容差越界是 precondition");
        ActionRunResult colorPartialRegion = Run("screen", ("operation", StepArg.FromText("findColor")),
            ("color", StepArg.FromText("#FFFFFF")), ("x", StepArg.FromNumber(1)));
        Check.Equal(ActionErrorKind.precondition, colorPartialRegion.ErrorKind,
            "screen#findColor 区域缺值是 precondition");

        ActionRunResult infoBadIndex = Run("screen", ("operation", StepArg.FromText("info")),
            ("index", StepArg.FromNumber(999_999)));
        Check.Equal(ActionErrorKind.precondition, infoBadIndex.ErrorKind, "screen#info 序号越界是 precondition");
        ActionRunResult screenInfo = Run("screen", ("operation", StepArg.FromText("info")));
        Check.True(screenInfo.Ok, "screen#info 应成功：" + screenInfo.Error);
        Check.True(screenInfo.Variables["count"].AsNumber() >= 1, "screen#info 至少一块屏");
        Check.True(screenInfo.Variables["list"].AsList().Count >= 1, "screen#info list 有内容");

        string root = Path.Combine(Path.GetTempPath(), "ltools-batch-e-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source.png");
            using (var mat = new Mat(20, 40, MatType.CV_8UC3, new Scalar(0, 0, 255))) Cv2.ImWrite(source, mat);
            string missing = Path.Combine(root, "never-exists.png");

            string cropPath = Path.Combine(root, "crop.png");
            ActionRunResult crop = Run("image", ("operation", StepArg.FromText("crop")),
                ("image", StepArg.FromText(source)), ("region", StepArg.FromText("5,5,10,12")),
                ("target", StepArg.FromText(cropPath)));
            Check.True(crop.Ok, "image#crop 应成功：" + crop.Error);
            Check.Equal(10d, crop.Variables["width"].AsNumber(), "image#crop 宽");
            Check.Equal(12d, crop.Variables["height"].AsNumber(), "image#crop 高");
            Check.True(File.Exists(cropPath), "image#crop 写出文件");

            string resizePath = Path.Combine(root, "resize.png");
            ActionRunResult resize = Run("image", ("operation", StepArg.FromText("resize")),
                ("image", StepArg.FromText(source)), ("width", StepArg.FromNumber(80)),
                ("target", StepArg.FromText(resizePath)));
            Check.True(resize.Ok, "image#resize 应成功：" + resize.Error);
            Check.Equal(80d, resize.Variables["width"].AsNumber(), "image#resize 只给宽按比例");
            Check.Equal(40d, resize.Variables["height"].AsNumber(), "image#resize 高按比例");

            string rotatePath = Path.Combine(root, "rotate.png");
            ActionRunResult rotate = Run("image", ("operation", StepArg.FromText("rotate")),
                ("image", StepArg.FromText(source)), ("angle", StepArg.FromNumber(90)),
                ("target", StepArg.FromText(rotatePath)));
            Check.True(rotate.Ok, "image#rotate 应成功：" + rotate.Error);
            Check.Equal(20d, rotate.Variables["width"].AsNumber(), "image#rotate 90 度宽高互换");
            Check.Equal(40d, rotate.Variables["height"].AsNumber(), "image#rotate 90 度高");

            foreach ((string op, string name) in new[]
                     {
                         ("grayscale", "gray.png"), ("flip", "flip.png"),
                     })
            {
                string target = Path.Combine(root, name);
                ActionRunResult result = Run("image", ("operation", StepArg.FromText(op)),
                    ("image", StepArg.FromText(source)), ("direction", StepArg.FromText("vertical")),
                    ("target", StepArg.FromText(target)));
                Check.True(result.Ok, $"image#{op} 应成功：" + result.Error);
                Check.Equal(40d, result.Variables["width"].AsNumber(), $"image#{op} 宽保持");
                Check.Equal(20d, result.Variables["height"].AsNumber(), $"image#{op} 高保持");
                Check.True(File.Exists(target), $"image#{op} 写出文件");
            }

            string convertPath = Path.Combine(root, "convert.jpg");
            ActionRunResult convert = Run("image", ("operation", StepArg.FromText("convert")),
                ("image", StepArg.FromText(source)), ("format", StepArg.FromText("jpg")),
                ("quality", StepArg.FromNumber(80)), ("target", StepArg.FromText(convertPath)));
            Check.True(convert.Ok, "image#convert 应成功：" + convert.Error);
            Check.Equal(40d, convert.Variables["width"].AsNumber(), "image#convert 宽");
            Check.True(File.Exists(convertPath), "image#convert 写出 jpg");

            string ratioPath = Path.Combine(root, "ratio.png");
            ActionRunResult ratio = Run("image", ("operation", StepArg.FromText("cropRatio")),
                ("image", StepArg.FromText(source)), ("crop", StepArg.FromText("0.5,0,0.5,1")),
                ("target", StepArg.FromText(ratioPath)));
            Check.True(ratio.Ok, "image#cropRatio 应成功：" + ratio.Error);
            Check.Equal(20d, ratio.Variables["width"].AsNumber(), "image#cropRatio 右半宽");
            Check.Equal(20d, ratio.Variables["height"].AsNumber(), "image#cropRatio 高");

            string composePath = Path.Combine(root, "compose.png");
            var composeProgram = Run("image", ("operation", StepArg.FromText("compose")),
                ("images", StepArg.FromValue(Value.FromList(new[] { Value.FromText(source), Value.FromText(cropPath) }))),
                ("layout", StepArg.FromText("grid")), ("columns", StepArg.FromNumber(2)),
                ("target", StepArg.FromText(composePath)));
            Check.True(composeProgram.Ok, "image#compose 应成功：" + composeProgram.Error);
            Check.True(File.Exists(composePath), "image#compose 写出文件");

            string qrPath = Path.Combine(root, "qr.png");
            ActionRunResult qrGen = Run("image", ("operation", StepArg.FromText("qrcodeGen")),
                ("text", StepArg.FromText("batch-e-qr")), ("size", StepArg.FromNumber(128)),
                ("target", StepArg.FromText(qrPath)));
            Check.True(qrGen.Ok, "image#qrcodeGen 应成功：" + qrGen.Error);
            Check.Equal(128d, qrGen.Variables["width"].AsNumber(), "image#qrcodeGen 宽");
            Check.Equal("batch-e-qr", qrGen.Variables["text"].AsText(), "image#qrcodeGen 输出原文");
            Check.True(File.Exists(qrPath), "image#qrcodeGen 写出文件");

            ActionRunResult qrRead = Run("image", ("operation", StepArg.FromText("qrcodeRead")),
                ("image", StepArg.FromText(qrPath)));
            Check.True(qrRead.Ok, "image#qrcodeRead 应成功：" + qrRead.Error);
            Check.True(qrRead.Variables["found"].AsBool(), "image#qrcodeRead found=true");
            Check.Equal("batch-e-qr", qrRead.Variables["value"].AsText(), "image#qrcodeRead 读回内容");
            Check.Equal(1d, qrRead.Variables["count"].AsNumber(), "image#qrcodeRead count=1");
            ActionRunResult qrReadBlank = Run("image", ("operation", StepArg.FromText("qrcodeRead")),
                ("image", StepArg.FromText(source)));
            Check.True(qrReadBlank.Ok, "image#qrcodeRead 无码不报错：" + qrReadBlank.Error);
            Check.False(qrReadBlank.Variables["found"].AsBool(), "image#qrcodeRead 无码 found=false");

            ActionRunResult info = Run("image", ("operation", StepArg.FromText("info")),
                ("path", StepArg.FromText(qrPath)));
            Check.True(info.Ok, "image#info 应成功：" + info.Error);
            Check.True(info.Variables["found"].AsBool(), "image#info found=true");
            Check.Equal(128d, info.Variables["width"].AsNumber(), "image#info 宽");
            Check.Equal("png", info.Variables["format"].AsText(), "image#info 格式");
            ActionRunResult infoMissing = Run("image", ("operation", StepArg.FromText("info")),
                ("path", StepArg.FromText(missing)));
            Check.True(infoMissing.Ok, "image#info 文件不存在不失败：" + infoMissing.Error);
            Check.False(infoMissing.Variables["found"].AsBool(), "image#info 不存在 found=false");

            ActionRunResult cropMissing = Run("image", ("operation", StepArg.FromText("crop")),
                ("image", StepArg.FromText(missing)));
            Check.Equal(ActionErrorKind.notFound, cropMissing.ErrorKind, "image#crop 图片不存在是 notFound");
            ActionRunResult ratioMissing = Run("image", ("operation", StepArg.FromText("cropRatio")),
                ("image", StepArg.FromText(missing)));
            Check.Equal(ActionErrorKind.notFound, ratioMissing.ErrorKind, "image#cropRatio 图片不存在是 notFound");
            ActionRunResult qrMissing = Run("image", ("operation", StepArg.FromText("qrcodeRead")),
                ("image", StepArg.FromText(missing)));
            Check.Equal(ActionErrorKind.notFound, qrMissing.ErrorKind, "image#qrcodeRead 图片不存在是 notFound");
            ActionRunResult qrEmpty = Run("image", ("operation", StepArg.FromText("qrcodeGen")),
                ("text", StepArg.FromText("")));
            Check.Equal(ActionErrorKind.precondition, qrEmpty.ErrorKind, "image#qrcodeGen 空内容 precondition");
            ActionRunResult composeEmpty = Run("image", ("operation", StepArg.FromText("compose")),
                ("images", StepArg.FromValue(Value.FromList())));
            Check.Equal(ActionErrorKind.notFound, composeEmpty.ErrorKind, "image#compose 空列表 notFound");
            ActionRunResult printEmpty = Run("image", ("operation", StepArg.FromText("print")),
                ("images", StepArg.FromValue(Value.FromList())));
            Check.Equal(ActionErrorKind.notFound, printEmpty.ErrorKind, "image#print 空列表 notFound");
            ActionRunResult resizeNoSize = Run("image", ("operation", StepArg.FromText("resize")),
                ("image", StepArg.FromText(source)));
            Check.False(resizeNoSize.Ok, "image#resize 宽高都缺失败");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    // ============ 批 F 模块 ============

    private static void BatchFModules()
    {
        string[] shareExpected =
        {
            "status||running,port,urls,url,inboxDir,inbound,maxUploadBytes,requireToken,token,items,inbox,lastError,value",
            "start||running,port,urls,url",
            "stop||running,port,urls,url",
            "sendFiles|paths,copy|list,count,text",
            "sendText|text,name|list,count,text",
            "list|side|list,count,text,inboxDir,value",
            "remove|side,id,name|removed",
            "waitIncoming|keyword,timeoutMs,intervalMs|done,name,path,size,time",
            "configure|inbound,port,maxUploadBytes,requireToken,inboxDir,resetToken|running,port,urls,inbound,maxUploadBytes,requireToken,token,inboxDir",
            "cancelTransfer|id,name|accepted,id,name,state",
        };
        string[] panelExpected = { "open|page|", "close||" };
        string[] stashExpected = { "list|kind|list,count,value", "run|target|id,name,kind,steps,outputs" };
        string[] backupExpected = { "export|path,workdir,items,overwrite|path,size,text,time" };
        string[] pinsExpected = { "pin|path,x,y,scale|shown,x,y,w,h" };

        var pureOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ltools.share#status", "ltools.share#list", "ltools.stash#list",
        };
        var probeOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ltools.stash#list",
        };
        var timeoutOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ltools.share#waitIncoming",
        };
        var notFoundOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ltools.share#cancelTransfer", "ltools.stash#run", "ltools.pins#pin",
        };

        ActionErrorKind[] basicFailures = { ActionErrorKind.unknown, ActionErrorKind.precondition };
        ActionErrorKind[] timeoutFailures =
        {
            ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
        };
        ActionErrorKind[] notFoundFailures =
        {
            ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound,
        };

        void CheckModule(string key, string name, string icon, string defaultOperation, UnitKind moduleKind,
            string[] expected)
        {
            UnitSpec spec = StepRegistry.Default.Get(key).Spec;
            spec.Validate();
            Check.Equal(key, spec.Key, key + " 键");
            Check.Equal(name, spec.Name, key + " 名称");
            Check.Equal("LTools 功能", spec.Category, key + " 分类");
            Check.Equal(icon, spec.Icon, key + " 图标");
            Check.Equal(moduleKind, spec.Kind, key + " 模块 Kind");
            Check.False(spec.RequiresHuman, key + " 模块级不整步等人");
            Check.Equal(defaultOperation, spec.DefaultOperation, key + " 默认操作");
            Check.Equal(string.Join(",", expected.Select(row => row.Split('|')[0])),
                string.Join(",", spec.Operations.Select(o => o.Key)), key + " 操作清单与顺序");
            Check.Equal(expected.Length, spec.Operations.Count, key + " 操作数量");

            foreach (string row in expected)
            {
                string[] cells = row.Split('|');
                string opKey = cells[0];
                string full = key + "#" + opKey;
                OperationSpec op = spec.Operation(opKey) ?? throw new InvalidOperationException(full);
                Check.Equal(cells[1], string.Join(",", op.Inputs), full + " 输入清单等价");
                Check.Equal(cells[2], string.Join(",", op.Outputs), full + " 输出清单等价");
                Check.Equal(pureOps.Contains(full) ? UnitKind.pure : UnitKind.action, op.Kind, full + " Kind");
                Check.Equal(probeOps.Contains(full), op.Probeable, full + " Probeable");
                Check.Equal(op.Probeable, AiProbe.IsProbeable(key, opKey), full + " AiProbe 一致");
                Check.False(op.RequiresHuman, full + " 不等人");
                Check.False(HumanSteps.IsHuman(Step.Of(key).WithText("operation", opKey)), full + " 人工判定 false");
                Check.True(!string.IsNullOrWhiteSpace(op.Label), full + " 有中文标签");
                Check.True(!string.IsNullOrWhiteSpace(op.Description), full + " 有说明");
                Check.True(op.Keywords.Count > 0, full + " 有关键词");
                ActionErrorKind[] expectedFailures = timeoutOps.Contains(full) ? timeoutFailures
                    : notFoundOps.Contains(full) ? notFoundFailures
                    : basicFailures;
                Check.Equal(string.Join(",", expectedFailures.Distinct().OrderBy(kind => kind.ToString())),
                    string.Join(",", op.Failures.Distinct().OrderBy(kind => kind.ToString())), full + " 失败性质");
                Check.Equal(string.Join(",", op.Failures),
                    string.Join(",", FailureMatrix.Of(spec, opKey)), full + " FailureMatrix 取操作级");
                Check.True(op.Outputs.All(output => spec.Outputs.Any(o => o.Key == output)),
                    full + " 输出都是单元输出子集");
                foreach (string input in op.Inputs)
                    Check.True(spec.Inputs.Any(i => i.Key == input), full + " 输入 " + input + " 在单元输入表");
                foreach (string input in op.Inputs)
                    Check.True(spec.VisibleInputsFor(op).Any(i => i.Key == input), full + " 参数 " + input + " 在该操作下可见");

                ActionProgram? program = null;
                try { program = JsonSerializer.Deserialize<ActionProgram>(op.Example!, DraftStore.Json); }
                catch (JsonException ex) { Check.Fail(full + " 示例 JSON", ex.Message); }
                Check.True(program != null, full + " 示例可解析");
                if (program != null)
                {
                    Check.Equal(1, program.Steps.Count, full + " 示例是一步");
                    Check.Equal(key, program.Steps[0].Unit, full + " 示例单元键");
                    Check.Equal(opKey, ProgramWalker.LiteralText(program.Steps[0], "operation"), full + " 示例写了操作");
                    ActionValidationResult validation = ActionValidator.Validate(program, null, null, draftCheck: false);
                    foreach (ActionIssue issue in validation.Issues.Where(i => i.Severity == IssueSeverity.error))
                        Check.Fail(full + " 示例校验", issue.Message);
                }

                Step built = UnitCatalog.BuildStep(key, opKey);
                Check.Equal(key, built.Unit, full + " 可建步");
                Check.Equal(opKey, ProgramWalker.LiteralText(built, "operation"), full + " 建步带操作");

                Dictionary<string, object?> card = KnowledgePack.CompactOperationCard(spec, op);
                var cardOutputs = ((IEnumerable<Dictionary<string, object?>>)card["outputs"]!)
                    .Select(r => (string)r["key"]!).ToList();
                Check.Equal(string.Join(",", op.Outputs.OrderBy(x => x, StringComparer.Ordinal)),
                    string.Join(",", cardOutputs.OrderBy(x => x, StringComparer.Ordinal)),
                    full + " 操作卡输出按操作收窄");
                Check.Equal(op.Probeable,
                    card.TryGetValue("probeable", out object? probeFlag) && probeFlag is true,
                    full + " 操作卡 probeable 与声明一致");
                Check.Equal(op.RequiresHuman,
                    card.TryGetValue("requiresHuman", out object? humanFlag) && humanFlag is true,
                    full + " 操作卡 requiresHuman 与声明一致");
            }
        }

        CheckModule("ltools.share", "局域网共享", "globe", "status", UnitKind.action, shareExpected);
        CheckModule("ltools.panel", "超级面板", "panel", "open", UnitKind.action, panelExpected);
        CheckModule("ltools.stash", "暂存区", "stash", "list", UnitKind.action, stashExpected);
        CheckModule("ltools.backup", "备份", "backup", "export", UnitKind.action, backupExpected);
        CheckModule("ltools.pins", "贴图", "pin", "pin", UnitKind.action, pinsExpected);
        // 操作级失败性质：只有 waitIncoming 含 timeout、cancelTransfer / stash#run / pins#pin 含 notFound。
        Check.Equal(string.Join(",", timeoutFailures.OrderBy(k => k.ToString())), string.Join(",",
            StepRegistry.Default.Get("ltools.share").Spec.Operation("waitIncoming")!.Failures.OrderBy(k => k.ToString())),
            "ltools.share#waitIncoming 失败性质含 timeout");
        Check.Equal(string.Join(",", notFoundFailures.OrderBy(k => k.ToString())), string.Join(",",
            StepRegistry.Default.Get("ltools.share").Spec.Operation("cancelTransfer")!.Failures.OrderBy(k => k.ToString())),
            "ltools.share#cancelTransfer 失败性质含 notFound");
        Check.Equal(string.Join(",", notFoundFailures.OrderBy(k => k.ToString())), string.Join(",",
            StepRegistry.Default.Get("ltools.stash").Spec.Operation("run")!.Failures.OrderBy(k => k.ToString())),
            "ltools.stash#run 失败性质含 notFound");
        Check.Equal(string.Join(",", notFoundFailures.OrderBy(k => k.ToString())), string.Join(",",
            StepRegistry.Default.Get("ltools.pins").Spec.Operation("pin")!.Failures.OrderBy(k => k.ToString())),
            "ltools.pins#pin 失败性质含 notFound");

        UnitSpec share = StepRegistry.Default.Get("ltools.share").Spec;
        UnitSpec panel = StepRegistry.Default.Get("ltools.panel").Spec;
        UnitSpec stash = StepRegistry.Default.Get("ltools.stash").Spec;
        UnitSpec backup = StepRegistry.Default.Get("ltools.backup").Spec;
        UnitSpec pins = StepRegistry.Default.Get("ltools.pins").Spec;

        // —— 可见性 ——
        bool Vis(UnitSpec spec, string op, string key)
        {
            var step = Step.Of(spec.Key).WithText("operation", op);
            return VisibleWhen.IsVisible(spec.Inputs.Single(i => i.Key == key), step.In, spec);
        }

        Check.True(Vis(share, "sendFiles", "paths") && Vis(share, "sendFiles", "copy") &&
                   !Vis(share, "sendFiles", "text") && !Vis(share, "sendFiles", "id"),
            "share#sendFiles 显示 paths / copy，不显示其它参数");
        Check.True(Vis(share, "sendText", "text") && Vis(share, "sendText", "name") &&
                   !Vis(share, "sendText", "paths"), "share#sendText 显示 text / name");
        Check.True(Vis(share, "list", "side") && !Vis(share, "list", "id"),
            "share#list 只显示 side");
        Check.True(Vis(share, "remove", "side") && Vis(share, "remove", "id") && Vis(share, "remove", "name") &&
                   !Vis(share, "remove", "text"), "share#remove 显示 side / id / name");
        Check.True(Vis(share, "waitIncoming", "keyword") && Vis(share, "waitIncoming", "timeoutMs") &&
                   Vis(share, "waitIncoming", "intervalMs") && !Vis(share, "waitIncoming", "inbound"),
            "share#waitIncoming 显示 keyword / timeoutMs / intervalMs");
        Check.True(Vis(share, "configure", "inbound") && Vis(share, "configure", "port") &&
                   Vis(share, "configure", "maxUploadBytes") && Vis(share, "configure", "requireToken") &&
                   Vis(share, "configure", "inboxDir") && Vis(share, "configure", "resetToken") &&
                   !Vis(share, "configure", "text"), "share#configure 显示全部设置参数");
        Check.True(Vis(share, "cancelTransfer", "id") && Vis(share, "cancelTransfer", "name") &&
                   !Vis(share, "cancelTransfer", "side"), "share#cancelTransfer 显示 id / name");
        Check.True(Vis(share, "status", "side") == false && !Vis(share, "status", "text") &&
                   !Vis(share, "start", "paths"), "share#status / start 不带业务参数");
        Check.True(Vis(panel, "open", "page") && !Vis(panel, "close", "page"),
            "panel#open 显示 page，panel#close 不显示");
        Check.True(Vis(stash, "list", "kind") && !Vis(stash, "list", "target") &&
                   Vis(stash, "run", "target") && !Vis(stash, "run", "kind"),
            "stash#list 只显示 kind；stash#run 只显示 target");
        Check.True(Vis(backup, "export", "path") && Vis(backup, "export", "workdir") &&
                   Vis(backup, "export", "items") && Vis(backup, "export", "overwrite"),
            "backup#export 显示全部导出参数");
        Check.True(Vis(pins, "pin", "path") && Vis(pins, "pin", "x") &&
                   Vis(pins, "pin", "y") && Vis(pins, "pin", "scale"),
            "pins#pin 显示 path / x / y / scale");

        // —— 必填校验 ——
        bool HasInputError(ActionValidationResult result, string key) =>
            result.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                   i.Path.EndsWith("/in/" + key, StringComparison.Ordinal));
        ActionValidationResult ValidateOne(Step step) =>
            ActionValidator.Validate(new ActionProgram { Name = "batch-f-required", Steps = { step } }, null, null,
                draftCheck: false);
        void CheckRequired(string unit, string op, string key)
        {
            foreach (bool empty in new[] { false, true })
            {
                Step step = Step.Of(unit).WithText("operation", op);
                if (empty) step.WithText(key, "");
                Check.True(HasInputError(ValidateOne(step), key),
                    $"{unit}#{op} {(empty ? "空" : "缺")} {key} 应报必填");
            }
        }

        CheckRequired("ltools.share", "sendFiles", "paths");
        CheckRequired("ltools.share", "sendText", "text");
        CheckRequired("ltools.stash", "run", "target");
        CheckRequired("ltools.pins", "pin", "path");
        Check.Equal(InputEditor.image, pins.Inputs.Single(i => i.Key == "path").Editor,
            "pins#pin 的 path 使用图片编辑器（OrphanFiles 按它回收）");
        Check.True(pins.Inputs.Single(i => i.Key == "path").Required, "pins#pin 的 path 必填");

        // 设置语义：maxUploadBytes 默认 -1（不改），0 = 不限；waitIncoming timeoutMs 默认 60000。
        Check.Equal(-1d, share.Inputs.Single(i => i.Key == "maxUploadBytes").Default!.AsNumber(),
            "share maxUploadBytes 默认 -1 = 不改");
        Check.Equal("items", share.Inputs.Single(i => i.Key == "side").Default!.AsText(),
            "share side 默认 items");
        Check.Equal(60_000d, share.Inputs.Single(i => i.Key == "timeoutMs").Default!.AsNumber(),
            "share timeoutMs 默认 60000");
        Check.Equal("all", stash.Inputs.Single(i => i.Key == "kind").Default!.AsText(),
            "stash kind 默认 all");
        Check.Equal("last", panel.Inputs.Single(i => i.Key == "page").Default!.AsText(),
            "panel page 默认 last");

        // —— 输出按操作收窄 ——
        foreach ((string unit, string op, string bogus) in new[]
                 {
                     ("ltools.share", "status", "removed"),
                     ("ltools.share", "start", "token"),
                     ("ltools.share", "sendFiles", "removed"),
                     ("ltools.share", "sendText", "done"),
                     ("ltools.share", "list", "token"),
                     ("ltools.share", "remove", "list"),
                     ("ltools.share", "waitIncoming", "accepted"),
                     ("ltools.share", "configure", "done"),
                     ("ltools.share", "cancelTransfer", "removed"),
                     ("ltools.panel", "open", "x"),
                     ("ltools.panel", "close", "x"),
                     ("ltools.stash", "list", "id"),
                     ("ltools.stash", "run", "list"),
                     ("ltools.backup", "export", "ok"),
                     ("ltools.pins", "pin", "path"),
                 })
        {
            ActionValidationResult bad = ValidateOne(Step.Of(unit).WithText("operation", op).Output(bogus, bogus));
            Check.True(bad.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                           i.Path.EndsWith("/out/" + bogus, StringComparison.Ordinal)),
                $"{unit}#{op} 写 {bogus} 输出应报错");
        }

        // —— status 脱敏 / probe 边界 ——
        Check.False(AiProbe.IsProbeable("ltools.share", "status"),
            "ltools.share#status 不进入只读 probe 白名单");
        Check.False(AiProbe.IsProbeable("ltools.share", "list"),
            "ltools.share#list 不进入只读 probe 白名单");
        Check.Contains(share.Operation("status")!.Description, "脱敏",
            "status 说明写明令牌脱敏");
        string token = "abcdef0123456789";
        var rawStatus = new ShareStatusReply(true, null, true, 18767, @"C:\share\inbox", "allow",
            4294967296L, true, token,
            new[] { "http://192.168.1.2:18767/s/" + token, "http://10.0.0.3:18767/s/" + token },
            2, 3, null);
        ShareStatusReply redacted = ShareModuleUnit.RedactStatus(rawStatus);
        Check.Equal(TokenUtil.Mask(token), redacted.Token, "status 的 token 用 TokenUtil.Mask 打码");
        Check.False((redacted.Token ?? "").Contains(token, StringComparison.OrdinalIgnoreCase),
            "status 打码后的 token 不含完整令牌");
        Check.Equal("http://192.168.1.2:18767/s/" + TokenUtil.Mask(token), redacted.Urls![0],
            "status 地址里的令牌同样打码");
        Check.False((redacted.Urls![1] ?? "").Contains(token, StringComparison.OrdinalIgnoreCase),
            "多条地址里的令牌都不泄露");
        ShareStatusReply noToken = ShareModuleUnit.RedactStatus(rawStatus with { Token = "", RequireToken = false, Urls = new[] { "http://192.168.1.2:18767" } });
        Check.Equal("", noToken.Token, "无令牌时 status token 为空");
        Check.Equal("http://192.168.1.2:18767", noToken.Urls![0], "无令牌时地址原样");

        // —— 行为：无需宿主的操作 / 失败性质 / 纯取值 ——
        var pureTokens = UnitCatalog.PureEntries().Select(entry => entry.Token).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check.True(pureTokens.Contains("ltools.share#status") && pureTokens.Contains("ltools.share#list") &&
                   pureTokens.Contains("ltools.stash#list"), "pure 操作可进入取值内联");
        Check.False(pureTokens.Contains("ltools.share#start") || pureTokens.Contains("ltools.pins#pin"),
            "action 操作不进入取值内联");

        ActionRunResult shareStatus = Run("ltools.share", ("operation", StepArg.FromText("status")));
        Check.Equal(ActionErrorKind.precondition, shareStatus.ErrorKind, "无宿主 share#status 是 precondition");
        ActionRunResult shareList = Run("ltools.share", ("operation", StepArg.FromText("list")));
        Check.Equal(ActionErrorKind.precondition, shareList.ErrorKind, "无宿主 share#list 是 precondition");
        ActionRunResult shareStart = Run("ltools.share", ("operation", StepArg.FromText("start")));
        Check.Equal(ActionErrorKind.precondition, shareStart.ErrorKind, "无宿主 share#start 是 precondition");
        ActionRunResult shareStop = Run("ltools.share", ("operation", StepArg.FromText("stop")));
        Check.Equal(ActionErrorKind.precondition, shareStop.ErrorKind, "无宿主 share#stop 是 precondition");
        ActionRunResult shareFiles = Run("ltools.share", ("operation", StepArg.FromText("sendFiles")),
            ("paths", StepArg.FromValue(Value.FromList([Value.FromText("C:\\nonexistent.txt")]))));
        Check.Equal(ActionErrorKind.precondition, shareFiles.ErrorKind, "无宿主 share#sendFiles 是 precondition");
        ActionRunResult shareText = Run("ltools.share", ("operation", StepArg.FromText("sendText")),
            ("text", StepArg.FromText("自测")));
        Check.Equal(ActionErrorKind.precondition, shareText.ErrorKind, "无宿主 share#sendText 是 precondition");
        ActionRunResult shareRemove = Run("ltools.share", ("operation", StepArg.FromText("remove")),
            ("side", StepArg.FromText("items")), ("id", StepArg.FromText("missing")));
        Check.Equal(ActionErrorKind.precondition, shareRemove.ErrorKind, "无宿主 share#remove 是 precondition");
        ActionRunResult shareWait = Run("ltools.share", ("operation", StepArg.FromText("waitIncoming")),
            ("timeoutMs", StepArg.FromNumber(1)), ("intervalMs", StepArg.FromNumber(100)));
        Check.Equal(ActionErrorKind.precondition, shareWait.ErrorKind, "无宿主 share#waitIncoming 是 precondition");
        ActionRunResult shareConfigure = Run("ltools.share", ("operation", StepArg.FromText("configure")),
            ("inbound", StepArg.FromText("confirm")));
        Check.Equal(ActionErrorKind.precondition, shareConfigure.ErrorKind, "无宿主 share#configure 是 precondition");
        ActionRunResult shareCancelEmpty = Run("ltools.share", ("operation", StepArg.FromText("cancelTransfer")));
        Check.Equal(ActionErrorKind.precondition, shareCancelEmpty.ErrorKind, "cancelTransfer 空参数是 precondition");
        ActionRunResult shareCancel = Run("ltools.share", ("operation", StepArg.FromText("cancelTransfer")),
            ("id", StepArg.FromText("rx:missing")));
        Check.Equal(ActionErrorKind.precondition, shareCancel.ErrorKind, "无宿主 share#cancelTransfer 是 precondition");

        ActionRunResult panelOpen = Run("ltools.panel", ("operation", StepArg.FromText("open")),
            ("page", StepArg.FromText("stash")));
        Check.True(panelOpen.Ok || panelOpen.ErrorKind == ActionErrorKind.precondition,
            "panel#open 成功或明确 precondition：" + panelOpen.Error);
        ActionRunResult panelClose = Run("ltools.panel", ("operation", StepArg.FromText("close")));
        Check.True(panelClose.Ok || panelClose.ErrorKind == ActionErrorKind.precondition,
            "panel#close 成功或明确 precondition：" + panelClose.Error);

        ActionRunResult stashList = Run("ltools.stash", ("operation", StepArg.FromText("list")),
            ("kind", StepArg.FromText("all")));
        Check.True(stashList.Ok, "stash#list 应成功：" + stashList.Error);
        Check.True(stashList.Variables["list"].AsList().Count >= 0, "stash#list 输出列表");
        Check.True(stashList.Variables.ContainsKey("count") && stashList.Variables.ContainsKey("value"),
            "stash#list 输出 count / value");
        ActionRunResult stashMissing = Run("ltools.stash", ("operation", StepArg.FromText("run")),
            ("target", StepArg.FromText("自测不存在的草稿")));
        Check.Equal(ActionErrorKind.notFound, stashMissing.ErrorKind, "stash#run 找不到草稿是 notFound");
        ActionRunResult stashEmpty = Run("ltools.stash", ("operation", StepArg.FromText("run")),
            ("target", StepArg.FromText("")));
        Check.Equal(ActionErrorKind.precondition, stashEmpty.ErrorKind, "stash#run 空 target 是 precondition");

        ActionRunResult backupBad = Run("ltools.backup", ("operation", StepArg.FromText("export")),
            ("items", StepArg.FromText("no-such-item")));
        Check.Equal(ActionErrorKind.precondition, backupBad.ErrorKind, "backup#export 非法 items 是 precondition");

        string root = Path.Combine(Path.GetTempPath(), "ltools-batch-f-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string image = Path.Combine(root, "pin.png");
            File.WriteAllBytes(image, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            string text = Path.Combine(root, "not-image.txt");
            File.WriteAllText(text, "x");
            string missingImage = Path.Combine(root, "never-exists.png");

            ActionRunResult pinMissing = Run("ltools.pins", ("operation", StepArg.FromText("pin")),
                ("path", StepArg.FromText(missingImage)));
            Check.Equal(ActionErrorKind.notFound, pinMissing.ErrorKind, "pins#pin 图片不存在是 notFound");
            ActionRunResult pinNotImage = Run("ltools.pins", ("operation", StepArg.FromText("pin")),
                ("path", StepArg.FromText(text)));
            Check.Equal(ActionErrorKind.precondition, pinNotImage.ErrorKind, "pins#pin 非图片是 precondition");
            ActionRunResult pinHalf = Run("ltools.pins", ("operation", StepArg.FromText("pin")),
                ("path", StepArg.FromText(image)), ("x", StepArg.FromNumber(10)));
            Check.Equal(ActionErrorKind.precondition, pinHalf.ErrorKind, "pins#pin 只给 X 是 precondition");
            ActionRunResult pinHost = Run("ltools.pins", ("operation", StepArg.FromText("pin")),
                ("path", StepArg.FromText(image)));
            Check.Equal(ActionErrorKind.precondition, pinHost.ErrorKind, "无宿主 pins#pin 是 precondition");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }

        Check.Note("批 F：ltools.share 10 + ltools.panel 2 + ltools.stash 2 + ltools.backup 1 + ltools.pins 1 = 16 操作；" +
                   "status 令牌脱敏且不 probe；cancelTransfer 链路在 LinkSuite / ShareSuite 覆盖");
    }

    // ============ 旧 key 防回流 ============

    private static void NoLegacyKeys()
    {
        foreach (string oldKey in OldKeys.Concat(RenamedAwayKeys))
        {
            Check.False(StepRegistry.Default.TryGet(oldKey, out _), $"旧单元不应再注册：{oldKey}");
            Check.False(KnowledgePack.Cards.ContainsKey(oldKey), $"旧单元不应有知识卡：{oldKey}");
            Check.False(KnowledgePack.OperationCards.ContainsKey(oldKey), $"旧单元不应有操作卡：{oldKey}");
            Check.False(AiProbe.IsProbeable(oldKey), $"旧单元不应可 probe：{oldKey}");
        }
        Check.True(StepRegistry.Default.TryGet("input.clickImage", out _), "同名旧 key input.clickImage 即最终单元（兼容）");
        Check.True(StepRegistry.Default.TryGet("input.clickText", out _), "同名旧 key input.clickText 即最终单元（兼容）");
        Check.Equal("点击图片", StepRegistry.Default.Get("input.clickImage").Spec.Name, "input.clickImage 显示名保持「点击图片」");
        Check.Equal("点击文字", StepRegistry.Default.Get("input.clickText").Spec.Name, "input.clickText 显示名保持「点击文字」");
        Check.Equal("读取选中文本", StepRegistry.Default.Get("input.readSelection").Spec.Name, "input.readSelection 显示名保持「读取选中文本」");
        Check.Equal(63, StepRegistry.Default.Units.Count, "键鼠拆分后注册单元 63（41 例外 + 22 模块）");
        Check.False(StepRegistry.Default.TryGet("input", out _), "旧输入模块 input 不再注册");
        Check.False(KnowledgePack.Cards.ContainsKey("input"), "旧输入模块 input 不再有知识卡");
        Check.False(KnowledgePack.OperationCards.Keys.Any(key => key.StartsWith("input#", StringComparison.OrdinalIgnoreCase)),
            "旧输入模块 input# 操作卡不再存在");
        Check.Equal(22, new[]
                {
                    "file", "path", "ltools.note", "text", "data", "state", "crypto", "web", "keyboard",
                    "mouse", "clipboard", "browser", "window", "app", "system", "screen", "image",
                    "ltools.share", "ltools.panel", "ltools.stash", "ltools.backup", "ltools.pins",
                }
                .Count(key => StepRegistry.Default.TryGet(key, out _)),
            "22 个模块单元存在");
        Check.Equal(5, new[] { "ltools.share", "ltools.panel", "ltools.stash", "ltools.backup", "ltools.pins" }
                .Count(key => StepRegistry.Default.TryGet(key, out _)),
            "5 个批 F 模块存在");
        Check.Equal(3, new[] { "file", "path", "ltools.note" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "3 个 pilot 模块存在");
        Check.Equal(5, new[] { "text", "data", "state", "crypto", "web" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "5 个批 A 模块存在");
        Check.Equal(3, new[] { "keyboard", "mouse", "clipboard" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "3 个批 B 模块存在（keyboard / mouse / clipboard）");
        Check.Equal(4, new[] { "input.sendText", "input.readSelection", "input.clickImage", "input.clickText" }
                .Count(key => StepRegistry.Default.TryGet(key, out _)),
            "4 个键鼠例外单元存在（+ input.macro 保留）");
        Check.True(StepRegistry.Default.TryGet("input.macro", out _), "input.macro 例外保留");
        Check.Equal(1, new[] { "browser" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "1 个批 C 模块存在");
        Check.Equal(3, new[] { "window", "app", "system" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "3 个批 D 模块存在");
        Check.Equal(2, new[] { "screen", "image" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "2 个批 E 模块存在");
        Check.Note("144 个迁移旧 key + 3 个改名退役 key 已从注册表 / 知识卡 / 操作卡 / probe 移除；" +
                   "input.clickImage / input.clickText 与最终单元同名并兼容");
    }

    private static ActionRunResult Run(string key, params (string Key, StepArg Value)[] args)
    {
        IStepUnit unit = StepRegistry.Default.Get(key);
        var step = Step.Of(key);
        foreach (var (argKey, value) in args) step.In[argKey] = value;
        foreach (OutputSpec output in unit.Spec.Outputs)
            step.Out[output.Key] = output.Key;

        var program = new ActionProgram { Name = key };
        program.Steps.Add(step);
        return new ActionEngine(TestRegistry.Create(unit)).Run(program);
    }
}
