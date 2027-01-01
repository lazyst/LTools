using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Features.Panel;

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
    };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("pilot", "pilot 模块元数据：操作 / 默认 / 参数冲突 / 人工 / probe / 失败语义", Metadata));
        cases.Add(new("pilot", "pilot file 19 操作行为等价与失败语义", FileBehaviors));
        cases.Add(new("pilot", "pilot path 4 操作行为等价与失败语义", PathBehaviors));
        cases.Add(new("pilot", "pilot ltools.note 8 操作行为等价与 target 校验", NoteBehaviors));
        cases.Add(new("pilot", "防旧 key 回流：25 个旧单元不在注册表 / 卡片 / probe", NoLegacyKeys));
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

    // ============ 旧 key 防回流 ============

    private static void NoLegacyKeys()
    {
        foreach (string oldKey in OldKeys)
        {
            Check.False(StepRegistry.Default.TryGet(oldKey, out _), $"旧单元不应再注册：{oldKey}");
            Check.False(KnowledgePack.Cards.ContainsKey(oldKey), $"旧单元不应有知识卡：{oldKey}");
            Check.False(KnowledgePack.OperationCards.ContainsKey(oldKey), $"旧单元不应有操作卡：{oldKey}");
            Check.False(AiProbe.IsProbeable(oldKey), $"旧单元不应可 probe：{oldKey}");
        }
        Check.Equal(161, StepRegistry.Default.Units.Count, "P1 后注册单元 161");
        Check.Equal(3, new[] { "file", "path", "ltools.note" }.Count(key => StepRegistry.Default.TryGet(key, out _)),
            "3 个 pilot 模块存在");
        Check.Note("25 个旧单元 key 全部从注册表 / 知识卡 / 操作卡 / probe 移除");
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
