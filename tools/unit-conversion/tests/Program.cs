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
            TestExternalSubActions();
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
        Check(units.Count == 146, "映射表覆盖 P1 25 个 + 批 A 23 个 + 批 B 15 个 + 批 C 35 个 + 批 D 15 个 + 批 E 19 个 + 批 F 14 个旧单元");
        Check(root["targetVersion"]!.GetValue<string>() == "63-unit", "targetVersion 更新为 63-unit");
        Check(root["sourceVersion"]!.GetValue<string>() == "183-unit", "sourceVersion 保持 183-unit");
        string[] oldKeys =
        {
            Old("ltools.note", "Read"), Old("ltools.note", "List"), Old("ltools.note", "Get"), Old("ltools.note", "Write"),
            Old("ltools.note", "Move"), Old("ltools.note", "Replace"), Old("ltools.note", "Delete"), Old("ltools.note", "Open"),
            Old("file.", "openFile"), Old("file.", "explorer"), Old("file.", "explorerPath"), Old("file.", "read"), Old("file.", "write"),
            Old("file.", "list"), Old("file.", "search"), Old("file.", "hash"), Old("file.", "select"), Old("file.", "selection"),
            Old("file.", "info"), Old("file.", "exists"), Old("file.", "operation"), Old("file.", "zip"), Old("path.", "parts"),
            Old("file.", "folderPath"), Old("file.", "tempPath"),
            Old("text.", "process"), Old("text.", "regex"), Old("text.", "initials"), Old("text.", "translate"),
            Old("text.", "hash"), Old("text.", "encode"),
            Old("data.", "calc"), Old("data.", "number"), Old("data.", "random"), Old("data.", "time"),
            Old("data.", "color"), Old("data.", "json"), Old("data.", "jsonEncode"), Old("data.", "dict"),
            Old("data.", "list"), Old("state.", "set"), Old("state.", "get"),
            Old("crypto.", "encrypt"), Old("crypto.", "decrypt"),
            Old("web.", "open"), Old("web.", "request"), Old("web.", "download"), Old("web.", "html"),
            Old("input.", "clickImage"), Old("input.", "clickText"), Old("input.", "cursor"), Old("input.", "keyState"),
            Old("input.", "mouse"), Old("input.", "sendKeys"), Old("input.", "waitKey"), Old("input.", "waitClipboard"),
            Old("text.", "selection"), Old("text.", "send"), Old("text.", "clipboard"),
            Old("clipboard.", "image"), Old("clipboard.", "files"), Old("clipboard.", "history"),
            Old("clipboard.", "clear"),
            Old("browser.", "status"), Old("browser.", "attach"), Old("browser.", "open"),
            Old("browser.", "newWindow"), Old("browser.", "close"), Old("browser.", "closeTab"),
            Old("browser.", "listTabs"), Old("browser.", "activateTab"), Old("browser.", "reload"),
            Old("browser.", "back"), Old("browser.", "click"), Old("browser.", "hover"),
            Old("browser.", "focus"), Old("browser.", "type"), Old("browser.", "press"),
            Old("browser.", "select"), Old("browser.", "check"), Old("browser.", "scroll"),
            Old("browser.", "upload"), Old("browser.", "download"), Old("browser.", "wait"),
            Old("browser.", "waitResponse"), Old("browser.", "getText"), Old("browser.", "getValue"),
            Old("browser.", "getAttribute"), Old("browser.", "getCount"), Old("browser.", "getHtml"),
            Old("browser.", "script"), Old("browser.", "screenshot"), Old("browser.", "pick"),
            Old("browser.", "getCookies"), Old("browser.", "setCookie"), Old("browser.", "deleteCookies"),
            Old("browser.", "extractList"), Old("browser.", "fillForm"),
            Old("window.", "find"), Old("window.", "list"), Old("window.", "wait"),
            Old("window.", "foreground"), Old("window.", "operate"), Old("window.", "style"),
            Old("window.", "message"), Old("ui.", "uia"),
            Old("app.", "launch"), Old("app.", "runCommand"), Old("app.", "process"),
            Old("app.", "processList"), Old("app.", "log"),
            Old("system.", "registry"), Old("system.", "playSound"),
            Old("screen.", "capture"), Old("screen.", "captureWindow"), Old("screen.", "findColor"),
            Old("screen.", "findImage"), Old("screen.", "findText"), Old("screen.", "ocr"),
            Old("screen.", "pickColor"), Old("screen.", "pickPoint"), Old("screen.", "pixel"),
            Old("screen.", "info"), Old("screen.", "table"), Old("screen.", "waitChange"),
            Old("image.", "transform"), Old("image.", "compose"), Old("image.", "crop"),
            Old("image.", "print"), Old("image.", "qrcodeGen"), Old("image.", "qrcodeRead"),
            Old("image.", "info"),
            Old("ltools.share", "Status"), Old("ltools.share", "Toggle"), Old("ltools.share", "SendFiles"),
            Old("ltools.share", "SendText"), Old("ltools.share", "List"), Old("ltools.share", "Remove"),
            Old("ltools.share", "WaitIncoming"), Old("ltools.share", "Configure"),
            Old("ltools.panel", "Open"), Old("ltools.panel", "Close"),
            Old("ltools.stash", "List"), Old("ltools.stash", "Run"),
            Old("ltools.backup", "Now"), Old("ltools.pin", "Image"),
        };
        foreach (string key in oldKeys)
            Check(units.ContainsKey(key), "映射表包含旧 key：" + key);

        // 批 A 操作改名冲突与默认操作。
        Check(units[Old("data.number", "")]!["operationMap"]!["round"]!.GetValue<string>() == "roundNumber",
            "data.number round -> roundNumber");
        Check(units[Old("data.", "list")]!["operationMap"]!["add"]!.GetValue<string>() == "append",
            "data.list add -> append");
        Check(units[Old("data.", "calc")]!["operationMap"]!["round"]!.GetValue<string>() == "round",
            "data.calc round 保持 round");
        Check(units[Old("data.", "calc")]!["oldDefaultOperation"]!.GetValue<string>() == "add",
            "data.calc 缺省 add");
        Check(units[Old("text.", "process")]!["oldDefaultOperation"]!.GetValue<string>() == "trim",
            "text.process 缺省 trim");
        Check(units[Old("text.", "encode")]!["oldDefaultOperation"]!.GetValue<string>() == "base64",
            "text.encode 缺省 base64");
        Check(units[Old("data.", "time")]!["oldDefaultOperation"]!.GetValue<string>() == "now",
            "data.time 缺省 now");
        Check(units[Old("data.", "list")]!["oldDefaultOperation"]!.GetValue<string>() == "count",
            "data.list 缺省 count");
        Check(units[Old("data.", "color")]!["to"]!["operation"]!.GetValue<string>() == "colorConvert",
            "data.color -> colorConvert");

        // 批 B 操作改名冲突、默认操作与旧驱动参数名。
        Check(units[Old("input.", "mouse")]!["operationMap"]!["down"]!.GetValue<string>() == "mouseDown",
            "鼠标旧单元 down -> mouseDown");
        Check(units[Old("input.", "mouse")]!["operationMap"]!["up"]!.GetValue<string>() == "mouseUp",
            "鼠标旧单元 up -> mouseUp");
        Check(units[Old("input.", "mouse")]!["oldDefaultOperation"]!.GetValue<string>() == "click",
            "鼠标旧单元缺省 click");
        Check(units[Old("input.", "sendKeys")]!["oldOperationParam"]!.GetValue<string>() == "action",
            "模拟按键旧单元驱动参数名 action");
        Check(units[Old("input.", "sendKeys")]!["operationMap"]!["down"]!.GetValue<string>() == "keyDown",
            "模拟按键旧单元 down -> keyDown");
        Check(units[Old("input.", "sendKeys")]!["operationMap"]!["up"]!.GetValue<string>() == "keyUp",
            "模拟按键旧单元 up -> keyUp");
        Check(units[Old("input.", "sendKeys")]!["oldDefaultOperation"]!.GetValue<string>() == "tap",
            "模拟按键旧单元缺省 tap");
        Check(units[Old("text.", "clipboard")]!["operationMap"]!["write"]!.GetValue<string>() == "writeText",
            "剪贴板文字旧单元 write -> writeText");
        Check(units[Old("clipboard.", "image")]!["operationMap"]!["read"]!.GetValue<string>() == "readImage",
            "剪贴板图片旧单元 read -> readImage");
        Check(units[Old("clipboard.", "files")]!["operationMap"]!["write"]!.GetValue<string>() == "writeFiles",
            "剪贴板文件旧单元 write -> writeFiles");
        Check(units[Old("clipboard.", "history")]!["operationMap"]!["restore"]!.GetValue<string>() == "historyRestore",
            "剪贴板历史旧单元 restore -> historyRestore");

        // 批 C：browser 35 个旧单元一对一映射到 browser 模块操作。
        foreach (string op in new[]
                 {
                     "status", "attach", "open", "newWindow", "close", "closeTab", "listTabs", "activateTab",
                     "reload", "back", "click", "hover", "focus", "type", "press", "select", "check", "scroll",
                     "upload", "download", "wait", "waitResponse", "getText", "getValue", "getAttribute",
                     "getCount", "getHtml", "script", "screenshot", "pick", "getCookies", "setCookie",
                     "deleteCookies", "extractList", "fillForm",
                 })
        {
            Check(units[Old("browser.", op)]!["to"]!["unit"]!.GetValue<string>() == "browser" &&
                  units[Old("browser.", op)]!["to"]!["operation"]!.GetValue<string>() == op,
                "浏览器旧单元 -> browser#" + op);
        }
        Check(units[Old("browser.", "wait")]!["inputs"]!.AsArray().Any(i => i!.GetValue<string>() == "condition"),
            "wait 旧输入快照含非驱动条件 condition");
        Check(units[Old("browser.", "screenshot")]!["outputs"]!.AsArray().Any(o => o!.GetValue<string>() == "target"),
            "screenshot 旧输出快照保留 target");
        Check(units[Old("input.", "waitClipboard")]!["to"]!["unit"]!.GetValue<string>() == "clipboard" &&
              units[Old("input.", "waitClipboard")]!["to"]!["operation"]!.GetValue<string>() == "waitChange",
            "等待剪贴板旧单元 -> clipboard#waitChange");
        Check(units[Old("input.", "clickImage")]!["to"]!["unit"]!.GetValue<string>() == Old("input.", "clickImage") &&
              units[Old("input.", "clickImage")]!["to"]!["operation"]!.GetValue<string>() == "" &&
              units[Old("input.", "clickImage")]!["paramMap"]!.AsObject().Count == 0 &&
              units[Old("input.", "clickImage")]!["outputMap"]!.AsObject().Count == 0,
            "同名 key input.clickImage 保留映射但目标同名（identity 兼容）");
        Check(units[Old("input.", "clickText")]!["to"]!["unit"]!.GetValue<string>() == Old("input.", "clickText") &&
              units[Old("input.", "clickText")]!["to"]!["operation"]!.GetValue<string>() == "" &&
              units[Old("input.", "clickText")]!["paramMap"]!.AsObject().Count == 0 &&
              units[Old("input.", "clickText")]!["outputMap"]!.AsObject().Count == 0,
            "同名 key input.clickText 保留映射但目标同名（identity 兼容）");
        Check(units[Old("input.", "cursor")]!["to"]!["unit"]!.GetValue<string>() == "mouse" &&
              units[Old("input.", "cursor")]!["to"]!["operation"]!.GetValue<string>() == "cursor",
            "光标旧单元 -> mouse#cursor");
        Check(units[Old("input.", "keyState")]!["to"]!["unit"]!.GetValue<string>() == "keyboard" &&
              units[Old("input.", "keyState")]!["to"]!["operation"]!.GetValue<string>() == "keyState",
            "按键状态旧单元 -> keyboard#keyState");
        Check(units[Old("input.", "mouse")]!["to"]!["unit"]!.GetValue<string>() == "mouse" &&
              units[Old("input.", "mouse")]!["to"]!["operation"]!.GetValue<string>() == "click",
            "鼠标旧单元 -> mouse#click");
        Check(units[Old("input.", "sendKeys")]!["to"]!["unit"]!.GetValue<string>() == "keyboard" &&
              units[Old("input.", "sendKeys")]!["to"]!["operation"]!.GetValue<string>() == "tap",
            "模拟按键旧单元 -> keyboard#tap");
        Check(units[Old("input.", "waitKey")]!["to"]!["unit"]!.GetValue<string>() == "keyboard" &&
              units[Old("input.", "waitKey")]!["to"]!["operation"]!.GetValue<string>() == "waitKey",
            "等待按键旧单元 -> keyboard#waitKey");
        Check(units[Old("text.", "selection")]!["to"]!["unit"]!.GetValue<string>() == "input.readSelection" &&
              units[Old("text.", "selection")]!["to"]!["operation"]!.GetValue<string>() == "",
            "选中文本旧单元 -> input.readSelection（无 operation）");
        Check(units[Old("text.", "send")]!["to"]!["unit"]!.GetValue<string>() == "input.sendText" &&
              units[Old("text.", "send")]!["to"]!["operation"]!.GetValue<string>() == "",
            "发送文本旧单元 -> input.sendText（无 operation）");
        Check(!units.Any(pair => pair.Value!["to"]!["unit"]!.GetValue<string>() == "input"),
            "映射目标不残留旧 input 模块");

        // 批 D：window / app / system 15 个旧单元映射、平铺操作与参数改名。
        foreach (string op in new[] { "find", "list", "wait", "foreground", "style" })
        {
            Check(units[Old("window.", op)]!["to"]!["unit"]!.GetValue<string>() == "window" &&
                  units[Old("window.", op)]!["to"]!["operation"]!.GetValue<string>() == op,
                "window 旧单元 -> window#" + op);
        }
        Check(units[Old("window.", "operate")]!["to"]!["operation"]!.GetValue<string>() == "activate" &&
              units[Old("window.", "operate")]!["operationMap"]!["resize"]!.GetValue<string>() == "resize" &&
              units[Old("window.", "operate")]!["oldDefaultOperation"]!.GetValue<string>() == "activate",
            "window.operate 平铺到 activate/resize 等操作，缺省 activate");
        Check(units[Old("window.", "message")]!["to"]!["operation"]!.GetValue<string>() == "messageSend" &&
              units[Old("window.", "message")]!["operationMap"]!["send"]!.GetValue<string>() == "messageSend" &&
              units[Old("window.", "message")]!["operationMap"]!["post"]!.GetValue<string>() == "messagePost" &&
              units[Old("window.", "message")]!["operationMap"]!["close"]!.GetValue<string>() == "messageClose" &&
              units[Old("window.", "message")]!["oldDefaultOperation"]!.GetValue<string>() == "send",
            "window.message 平铺到 messageSend/Post/Close，缺省 send");
        Check(units[Old("ui.", "uia")]!["to"]!["unit"]!.GetValue<string>() == "window" &&
              units[Old("ui.", "uia")]!["to"]!["operation"]!.GetValue<string>() == "uia" &&
              units[Old("ui.", "uia")]!["paramMap"]!["className"]!.GetValue<string>() == "class" &&
              units[Old("ui.", "uia")]!["paramMap"]!["limit"]!.GetValue<string>() == "maxElements",
            "ui.uia -> window#uia，className->class / limit->maxElements");
        foreach (string op in new[] { "launch", "runCommand", "log" })
        {
            Check(units[Old("app.", op)]!["to"]!["unit"]!.GetValue<string>() == "app" &&
                  units[Old("app.", op)]!["to"]!["operation"]!.GetValue<string>() == op,
                "app 旧单元 -> app#" + op);
        }
        Check(units[Old("app.", "processList")]!["to"]!["unit"]!.GetValue<string>() == "app" &&
              units[Old("app.", "processList")]!["to"]!["operation"]!.GetValue<string>() == "list",
            "app.processList -> app#list");
        Check(units[Old("app.", "process")]!["to"]!["operation"]!.GetValue<string>() == "count" &&
              units[Old("app.", "process")]!["operationMap"]!["exists"]!.GetValue<string>() == "exists" &&
              units[Old("app.", "process")]!["operationMap"]!["list"]!.GetValue<string>() == "list" &&
              units[Old("app.", "process")]!["operationMap"]!["kill"]!.GetValue<string>() == "kill" &&
              units[Old("app.", "process")]!["oldDefaultOperation"]!.GetValue<string>() == "count",
            "app.process 平铺到 count/exists/list/kill，缺省 count");
        Check(units[Old("system.", "registry")]!["to"]!["unit"]!.GetValue<string>() == "system" &&
              units[Old("system.", "registry")]!["to"]!["operation"]!.GetValue<string>() == "registryRead",
            "system.registry -> system#registryRead");
        Check(units[Old("system.", "playSound")]!["to"]!["unit"]!.GetValue<string>() == "system" &&
              units[Old("system.", "playSound")]!["to"]!["operation"]!.GetValue<string>() == "playSound",
            "system.playSound -> system#playSound");

        // 批 E：screen 12 个旧单元一对一映射；image 7 个旧单元平铺 / 改名。
        foreach (string op in new[]
                 {
                     "capture", "captureWindow", "findColor", "findImage", "findText", "ocr",
                     "pickColor", "pickPoint", "pixel", "info", "table", "waitChange",
                 })
        {
            Check(units[Old("screen.", op)]!["to"]!["unit"]!.GetValue<string>() == "screen" &&
                  units[Old("screen.", op)]!["to"]!["operation"]!.GetValue<string>() == op,
                "screen 旧单元 -> screen#" + op);
        }
        Check(units[Old("image.", "transform")]!["to"]!["unit"]!.GetValue<string>() == "image" &&
              units[Old("image.", "transform")]!["to"]!["operation"]!.GetValue<string>() == "crop" &&
              units[Old("image.", "transform")]!["operationMap"]!["crop"]!.GetValue<string>() == "crop" &&
              units[Old("image.", "transform")]!["operationMap"]!["resize"]!.GetValue<string>() == "resize" &&
              units[Old("image.", "transform")]!["operationMap"]!["convert"]!.GetValue<string>() == "convert" &&
              units[Old("image.", "transform")]!["oldDefaultOperation"]!.GetValue<string>() == "crop",
            "image.transform 平铺到 crop/resize/rotate/grayscale/flip/convert，缺省 crop");
        Check(units[Old("image.", "crop")]!["to"]!["unit"]!.GetValue<string>() == "image" &&
              units[Old("image.", "crop")]!["to"]!["operation"]!.GetValue<string>() == "cropRatio",
            "image.crop 归一化裁剪改名 image#cropRatio");
        foreach (string op in new[] { "compose", "print", "qrcodeGen", "qrcodeRead", "info" })
        {
            Check(units[Old("image.", op)]!["to"]!["unit"]!.GetValue<string>() == "image" &&
                  units[Old("image.", op)]!["to"]!["operation"]!.GetValue<string>() == op,
                "image 旧单元 -> image#" + op);
        }

        // 批 F：ltools 共享 / 面板 / 暂存区 / 备份 / 贴图 14 个旧单元映射。
        foreach (string op in new[]
                 {
                     "Status", "SendFiles", "SendText", "List", "Remove", "WaitIncoming", "Configure",
                 })
        {
            string targetOp = char.ToLowerInvariant(op[0]) + op[1..];
            Check(units[Old("ltools.share", op)]!["to"]!["unit"]!.GetValue<string>() == "ltools.share" &&
                  units[Old("ltools.share", op)]!["to"]!["operation"]!.GetValue<string>() == targetOp,
                "ltools.share" + op + " -> ltools.share#" + targetOp);
        }
        Check(units[Old("ltools.share", "Toggle")]!["to"]!["unit"]!.GetValue<string>() == "ltools.share" &&
              units[Old("ltools.share", "Toggle")]!["to"]!["operation"]!.GetValue<string>() == "start" &&
              units[Old("ltools.share", "Toggle")]!["oldOperationParam"]!.GetValue<string>() == "mode" &&
              units[Old("ltools.share", "Toggle")]!["operationMap"]!["on"]!.GetValue<string>() == "start" &&
              units[Old("ltools.share", "Toggle")]!["operationMap"]!["off"]!.GetValue<string>() == "stop" &&
              units[Old("ltools.share", "Toggle")]!["oldDefaultOperation"]!.GetValue<string>() == "toggle",
            "ltools.shareToggle 用 mode=on/off 平铺到 start/stop，旧默认 toggle 留待 manual");
        Check(units[Old("ltools.panel", "Open")]!["to"]!["unit"]!.GetValue<string>() == "ltools.panel" &&
              units[Old("ltools.panel", "Open")]!["to"]!["operation"]!.GetValue<string>() == "open" &&
              units[Old("ltools.panel", "Open")]!["inputs"]!.AsArray().Any(i => i!.GetValue<string>() == "page"),
            "ltools.panelOpen -> ltools.panel#open（保留 page）");
        Check(units[Old("ltools.panel", "Close")]!["to"]!["unit"]!.GetValue<string>() == "ltools.panel" &&
              units[Old("ltools.panel", "Close")]!["to"]!["operation"]!.GetValue<string>() == "close",
            "ltools.panelClose -> ltools.panel#close");
        Check(units[Old("ltools.stash", "List")]!["to"]!["unit"]!.GetValue<string>() == "ltools.stash" &&
              units[Old("ltools.stash", "List")]!["to"]!["operation"]!.GetValue<string>() == "list" &&
              units[Old("ltools.stash", "List")]!["inputs"]!.AsArray().Any(i => i!.GetValue<string>() == "kind"),
            "ltools.stashList -> ltools.stash#list（保留 kind）");
        Check(units[Old("ltools.stash", "Run")]!["to"]!["unit"]!.GetValue<string>() == "ltools.stash" &&
              units[Old("ltools.stash", "Run")]!["to"]!["operation"]!.GetValue<string>() == "run",
            "ltools.stashRun -> ltools.stash#run");
        Check(units[Old("ltools.backup", "Now")]!["to"]!["unit"]!.GetValue<string>() == "ltools.backup" &&
              units[Old("ltools.backup", "Now")]!["to"]!["operation"]!.GetValue<string>() == "export",
            "ltools.backupNow -> ltools.backup#export");
        Check(units[Old("ltools.pin", "Image")]!["to"]!["unit"]!.GetValue<string>() == "ltools.pins" &&
              units[Old("ltools.pin", "Image")]!["to"]!["operation"]!.GetValue<string>() == "pin",
            "ltools.pinImage -> ltools.pins#pin");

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

    private static bool HasFillFields(Step step) =>
        step.In.ContainsKey("fields") && step.In["fields"].Literal.AsText().Contains("#name", StringComparison.Ordinal);

    private static void TestDryRun()
    {
        string root = CopyFixture("convertible");
        var before = Snapshot(root);
        ToolRun run = RunTool($"--root \"{root}\" --dry-run");
        Check(run.ExitCode == 0, "dry-run 全部可转换退出码 0");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["mode"]!.GetValue<string>() == "dry-run", "报告 mode=dry-run");
        Check(report["scanned"]!.GetValue<int>() == 166, "dry-run scanned=166");
        Check(report["converted"]!.GetValue<int>() == 164, "dry-run converted=164（2 个同名 key 按 unchanged）");
        Check(report["unchanged"]!.GetValue<int>() == 2, "dry-run unchanged=2（input.clickImage / input.clickText）");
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
        Check(steps.Contains(Old("text.", "process") + "->text#trim"), "dry-run 报告 text.process 默认 trim");
        Check(steps.Contains(Old("text.", "encode") + "->text#base64"), "dry-run 报告 text.encode 默认 base64");
        Check(steps.Contains(Old("data.", "number") + "->data#roundNumber"), "dry-run 报告 data.number round -> roundNumber");
        Check(steps.Contains(Old("data.", "list") + "->data#append"), "dry-run 报告 data.list add -> append");
        Check(steps.Contains(Old("data.", "calc") + "->data#round"), "dry-run 报告 data.calc round");
        Check(steps.Contains(Old("data.", "time") + "->data#parse"), "dry-run 报告 data.time parse");
        Check(steps.Contains(Old("state.", "set") + "->state#set"), "dry-run 报告 state.set");
        Check(steps.Contains(Old("crypto.", "encrypt") + "->crypto#encrypt"), "dry-run 报告 crypto.encrypt");
        Check(steps.Contains(Old("web.", "request") + "->web#request"), "dry-run 报告 web.request");
        Check(steps.Contains(Old("web.", "html") + "->web#html"), "dry-run 报告 web.html");
        Check(steps.Contains(Old("input.", "mouse") + "->mouse#mouseDown"), "dry-run 报告鼠标旧单元 down -> mouseDown");
        Check(steps.Contains(Old("input.", "sendKeys") + "->keyboard#keyDown"),
            "dry-run 报告模拟按键旧单元 action=down -> keyDown");
        Check(steps.Contains(Old("input.", "waitClipboard") + "->clipboard#waitChange"),
            "dry-run 报告等待剪贴板旧单元 -> clipboard#waitChange");
        Check(steps.Contains(Old("clipboard.", "history") + "->clipboard#historyRestore"),
            "dry-run 报告剪贴板历史旧单元 restore -> historyRestore");
        Check(steps.Contains(Old("text.", "selection") + "->input.readSelection"), "dry-run 报告选中文本旧单元");
        Check(steps.Contains(Old("text.", "send") + "->input.sendText"), "dry-run 报告发送文本旧单元");
        Check(!steps.Any(s => s.StartsWith(Old("input.", "clickImage") + "->", StringComparison.Ordinal)),
            "dry-run 同名 key input.clickImage 按 unchanged，不进转换步骤");
        Check(!steps.Any(s => s.StartsWith(Old("input.", "clickText") + "->", StringComparison.Ordinal)),
            "dry-run 同名 key input.clickText 按 unchanged，不进转换步骤");
        Check(steps.Contains(Old("browser.", "open") + "->browser#open"), "dry-run 报告 browser.open");
        Check(steps.Contains(Old("browser.", "wait") + "->browser#wait"), "dry-run 报告 browser.wait");
        Check(steps.Contains(Old("browser.", "screenshot") + "->browser#screenshot"), "dry-run 报告 browser.screenshot");
        Check(steps.Contains(Old("browser.", "fillForm") + "->browser#fillForm"), "dry-run 报告 browser.fillForm");
        Check(steps.Contains(Old("window.", "operate") + "->window#resize"), "dry-run 报告 window.operate 平铺 resize");
        Check(steps.Contains(Old("window.", "message") + "->window#messagePost"), "dry-run 报告 window.message post");
        Check(steps.Contains(Old("ui.", "uia") + "->window#uia"), "dry-run 报告 ui.uia -> window#uia");
        Check(steps.Contains(Old("app.", "processList") + "->app#list"), "dry-run 报告 app.processList -> app#list");
        Check(steps.Contains(Old("app.", "process") + "->app#exists"), "dry-run 报告 app.process 平铺 exists");
        Check(steps.Contains(Old("app.", "log") + "->app#log"), "dry-run 报告 app.log -> app#log");
        Check(steps.Contains(Old("system.", "registry") + "->system#registryRead"),
            "dry-run 报告 system.registry -> system#registryRead");
        Check(steps.Contains(Old("screen.", "capture") + "->screen#capture"), "dry-run 报告 screen.capture");
        Check(steps.Contains(Old("screen.", "waitChange") + "->screen#waitChange"), "dry-run 报告 screen.waitChange");
        Check(steps.Contains(Old("image.", "transform") + "->image#resize"), "dry-run 报告 image.transform resize");
        Check(steps.Contains(Old("image.", "crop") + "->image#cropRatio"), "dry-run 报告 image.crop -> cropRatio");
        Check(steps.Contains(Old("image.", "qrcodeGen") + "->image#qrcodeGen"), "dry-run 报告 image.qrcodeGen");
        Check(steps.Contains(Old("image.", "info") + "->image#info"), "dry-run 报告 image.info");
        Check(steps.Contains(Old("ltools.share", "Status") + "->ltools.share#status"),
            "dry-run 报告 ltools.shareStatus -> ltools.share#status");
        Check(steps.Contains(Old("ltools.share", "Toggle") + "->ltools.share#start") &&
              steps.Contains(Old("ltools.share", "Toggle") + "->ltools.share#stop"),
            "dry-run 报告 shareToggle 字面量 on/off -> start/stop");
        Check(steps.Contains(Old("ltools.share", "WaitIncoming") + "->ltools.share#waitIncoming"),
            "dry-run 报告 ltools.shareWaitIncoming");
        Check(steps.Contains(Old("ltools.panel", "Open") + "->ltools.panel#open") &&
              steps.Contains(Old("ltools.panel", "Close") + "->ltools.panel#close"),
            "dry-run 报告 panelOpen / panelClose");
        Check(steps.Contains(Old("ltools.stash", "List") + "->ltools.stash#list") &&
              steps.Contains(Old("ltools.stash", "Run") + "->ltools.stash#run"),
            "dry-run 报告 stashList / stashRun");
        Check(steps.Contains(Old("ltools.backup", "Now") + "->ltools.backup#export"),
            "dry-run 报告 backupNow -> backup#export");
        Check(steps.Contains(Old("ltools.pin", "Image") + "->ltools.pins#pin"),
            "dry-run 报告 pinImage -> pins#pin");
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

    private static void TestExternalSubActions()
    {
        const string actionRel = "actions/01JEXTSUBACTION0000000001/action.json";
        string root = CopyFixture("external-subactions");
        var before = Snapshot(root);
        ToolRun dry = RunTool($"--root \"{root}\" --dry-run");
        Check(dry.ExitCode == 0, "外部子动作 dry-run 退出码 0");
        JsonNode report = ParseReport(dry.Stdout);
        Check(ListCount(report, "issues") == 0, "外部子动作 dry-run 无 validation_error");
        Check(ListCount(report, "manual") == 0, "外部子动作 dry-run 无 manual");
        Check(EqualSnapshots(before, Snapshot(root)) && !Directory.Exists(Path.Combine(root, "backups")),
            "外部子动作 dry-run 不写目标根");

        // --root 指向单个动作目录时按 <数据根>/actions/<id> 结构回到数据根解析子动作。
        string actionDir = Path.Combine(root, "actions", "01JEXTSUBACTION0000000001");
        ToolRun actionDry = RunTool($"--root \"{actionDir}\" --dry-run");
        Check(actionDry.ExitCode == 0 && ListCount(ParseReport(actionDry.Stdout), "issues") == 0,
            "单个动作目录按父级数据根解析外部子动作");
        Check(EqualSnapshots(before, Snapshot(root)), "单个动作目录 dry-run 不写目标根");

        ToolRun real = RunTool($"--root \"{root}\" --yes");
        Check(real.ExitCode == 0, "外部子动作真实转换退出码 0");
        JsonNode realReport = ParseReport(real.Stdout);
        Check(ListCount(realReport, "issues") == 0 && ListCount(realReport, "manual") == 0,
            "外部子动作真实转换无 validation_error");
        Check(realReport["converted"]!.GetValue<int>() == 1, "外部子动作夹具只转换 1 个旧步骤");
        string actionText = File.ReadAllText(Path.Combine(root, actionRel), Encoding.UTF8);
        Check(actionText.Contains("\"unit\": \"file\"", StringComparison.Ordinal) &&
              actionText.Contains("\"operation\": \"read\"", StringComparison.Ordinal),
            "外部子动作夹具转换后旧 file.read 变成 file#read");
        string subText = File.ReadAllText(Path.Combine(root, "subactions", "extsub1.json"), Encoding.UTF8);
        Check(subText.Contains("\"subAction\": \"extsub2\"", StringComparison.Ordinal),
            "外部子动作定义保持不变");

        // 反例：目标 root 确实没有该子动作时必须继续报错，不能把校验放水。
        string missingRoot = CopyFixture("external-subactions");
        File.Delete(Path.Combine(missingRoot, "subactions", "extsub1.json"));
        var missingBefore = Snapshot(missingRoot);
        ToolRun missing = RunTool($"--root \"{missingRoot}\" --dry-run");
        Check(missing.ExitCode == 2, "缺外部子动作时 dry-run 退出码 2");
        JsonNode missingReport = ParseReport(missing.Stdout);
        Check(missingReport["issues"]!.AsArray().Any(i =>
                  i!["kind"]!.GetValue<string>() == "validation_error" &&
                  i["path"]!.GetValue<string>() == "steps/1/in/subAction" &&
                  i["message"]!.GetValue<string>().Contains("找不到子动作：extsub1", StringComparison.Ordinal)),
            "目标 root 缺少外部子动作仍报 validation_error");
        Check(EqualSnapshots(missingBefore, Snapshot(missingRoot)) &&
              !Directory.Exists(Path.Combine(missingRoot, "backups")),
            "缺外部子动作 dry-run 也不写目标根");
    }

    private static void TestSamplesFlag()
    {
        string root = CopyFixture("convertible");
        ToolRun run = RunTool($"--root \"{root}\" --dry-run --include-samples --report \"{Path.Combine(root, "..", "samples-report.json")}\"");
        Check(run.ExitCode == 0, "--include-samples 退出码 0");
        JsonNode report = ParseReport(run.Stdout);
        Check(report["scanned"]!.GetValue<int>() == 168, "--include-samples 多扫 2 个样例步骤");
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
        Check(report["converted"]!.GetValue<int>() == 164, "真实转换 converted=164（2 个同名 key 按 unchanged）");
        Check(report["unchanged"]!.GetValue<int>() == 2, "真实转换 unchanged=2（input.clickImage / input.clickText）");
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
        string[] oldKeys = { Old("ltools.note", "Read"), Old("ltools.note", "List"), Old("file.", "openFile"), Old("file.", "explorer"), Old("file.", "read"), Old("file.", "list"), Old("file.", "info"), Old("file.", "exists"), Old("file.", "operation"), Old("file.", "zip"), Old("path.", "parts"), Old("file.", "folderPath"), Old("file.", "tempPath"),
            Old("input.", "cursor"), Old("input.", "keyState"),
            Old("input.", "mouse"), Old("input.", "sendKeys"), Old("input.", "waitKey"), Old("input.", "waitClipboard"),
            Old("text.", "selection"), Old("text.", "send"), Old("text.", "clipboard"),
            Old("clipboard.", "image"), Old("clipboard.", "files"), Old("clipboard.", "history"), Old("clipboard.", "clear"),
            Old("browser.", "status"), Old("browser.", "attach"), Old("browser.", "open"),
            Old("browser.", "newWindow"), Old("browser.", "close"), Old("browser.", "closeTab"),
            Old("browser.", "listTabs"), Old("browser.", "activateTab"), Old("browser.", "reload"),
            Old("browser.", "back"), Old("browser.", "click"), Old("browser.", "hover"),
            Old("browser.", "focus"), Old("browser.", "type"), Old("browser.", "press"),
            Old("browser.", "select"), Old("browser.", "check"), Old("browser.", "scroll"),
            Old("browser.", "upload"), Old("browser.", "download"), Old("browser.", "wait"),
            Old("browser.", "waitResponse"), Old("browser.", "getText"), Old("browser.", "getValue"),
            Old("browser.", "getAttribute"), Old("browser.", "getCount"), Old("browser.", "getHtml"),
            Old("browser.", "script"), Old("browser.", "screenshot"), Old("browser.", "pick"),
            Old("browser.", "getCookies"), Old("browser.", "setCookie"), Old("browser.", "deleteCookies"),
            Old("browser.", "extractList"), Old("browser.", "fillForm"),
            Old("window.", "find"), Old("window.", "list"), Old("window.", "wait"),
            Old("window.", "foreground"), Old("window.", "operate"), Old("window.", "style"),
            Old("window.", "message"), Old("ui.", "uia"),
            Old("app.", "launch"), Old("app.", "runCommand"), Old("app.", "process"),
            Old("app.", "processList"), Old("app.", "log"),
            Old("system.", "registry"), Old("system.", "playSound"),
            Old("screen.", "capture"), Old("screen.", "captureWindow"), Old("screen.", "findColor"),
            Old("screen.", "findImage"), Old("screen.", "findText"), Old("screen.", "ocr"),
            Old("screen.", "pickColor"), Old("screen.", "pickPoint"), Old("screen.", "pixel"),
            Old("screen.", "info"), Old("screen.", "table"), Old("screen.", "waitChange"),
            Old("image.", "transform"), Old("image.", "compose"), Old("image.", "crop"),
            Old("image.", "print"), Old("image.", "qrcodeGen"), Old("image.", "qrcodeRead"),
            Old("image.", "info"),
            Old("ltools.share", "Status"), Old("ltools.share", "Toggle"), Old("ltools.share", "SendFiles"),
            Old("ltools.share", "SendText"), Old("ltools.share", "List"), Old("ltools.share", "Remove"),
            Old("ltools.share", "WaitIncoming"), Old("ltools.share", "Configure"),
            Old("ltools.panel", "Open"), Old("ltools.panel", "Close"),
            Old("ltools.stash", "List"), Old("ltools.stash", "Run"),
            Old("ltools.backup", "Now"), Old("ltools.pin", "Image") };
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

        // 批 A：23 个旧单元全部转换；冲突操作改名生效，参数与输出保持。
        Step step27 = action.Program!.Steps[27];
        Check(step27.Unit == "text" && step27.In["operation"].Literal.AsText() == "trim",
            "text.process 默认 -> text#trim");
        Step step28 = action.Program!.Steps[28];
        Check(step28.Unit == "text" && step28.In["operation"].Literal.AsText() == "replace" &&
              step28.In.ContainsKey("find") && step28.In.ContainsKey("replace") &&
              step28.In.ContainsKey("ignoreCase") && step28.In.ContainsKey("wholeWord"),
            "text.process replace 参数保留");
        Step step29 = action.Program!.Steps[29];
        Check(step29.Unit == "text" && step29.In["operation"].Literal.AsText() == "regex" &&
              step29.Out.ContainsKey("list") && step29.Out.ContainsKey("result"),
            "text.regex -> text#regex 输出保留");
        Check(action.Program.Steps[30].Unit == "text" &&
              action.Program.Steps[30].In["operation"].Literal.AsText() == "initials", "text.initials -> text#initials");
        Check(action.Program.Steps[31].Unit == "text" &&
              action.Program.Steps[31].In["operation"].Literal.AsText() == "translate", "text.translate -> text#translate");
        Check(action.Program.Steps[32].Unit == "text" &&
              action.Program.Steps[32].In["operation"].Literal.AsText() == "hash" &&
              action.Program.Steps[32].In.ContainsKey("hmacKey"), "text.hash 参数保留");
        Check(action.Program.Steps[33].Unit == "text" &&
              action.Program.Steps[33].In["operation"].Literal.AsText() == "base64", "text.encode 默认 -> base64");
        Check(action.Program.Steps[34].Unit == "text" &&
              action.Program.Steps[34].In["operation"].Literal.AsText() == "url", "text.encode url");
        Check(action.Program.Steps[35].Unit == "data" &&
              action.Program.Steps[35].In["operation"].Literal.AsText() == "add", "data.calc 默认 -> data#add");
        Check(action.Program.Steps[36].Unit == "data" &&
              action.Program.Steps[36].In["operation"].Literal.AsText() == "round", "data.calc round -> data#round");
        Check(action.Program.Steps[37].Unit == "data" &&
              action.Program.Steps[37].In["operation"].Literal.AsText() == "roundNumber" &&
              action.Program.Steps[37].In.ContainsKey("rounding"), "data.number round -> roundNumber");
        Check(action.Program.Steps[38].Unit == "data" &&
              action.Program.Steps[38].In["operation"].Literal.AsText() == "toBase" &&
              action.Program.Steps[38].In.ContainsKey("base"), "data.number toBase");
        Check(action.Program.Steps[39].Unit == "data" &&
              action.Program.Steps[39].In["operation"].Literal.AsText() == "pick", "data.random pick");
        Check(action.Program.Steps[40].Unit == "data" &&
              action.Program.Steps[40].In["operation"].Literal.AsText() == "guid", "data.random guid");
        Check(action.Program.Steps[41].Unit == "data" &&
              action.Program.Steps[41].In["operation"].Literal.AsText() == "parse" &&
              action.Program.Steps[41].Out.ContainsKey("year"), "data.time parse");
        Check(action.Program.Steps[42].Unit == "data" &&
              action.Program.Steps[42].In["operation"].Literal.AsText() == "diff" &&
              action.Program.Steps[42].Out.ContainsKey("diffMs"), "data.time diff");
        Check(action.Program.Steps[43].Unit == "data" &&
              action.Program.Steps[43].In["operation"].Literal.AsText() == "colorConvert" &&
              action.Program.Steps[43].Out.ContainsKey("alpha"), "data.color -> colorConvert");
        Check(action.Program.Steps[44].Unit == "data" &&
              action.Program.Steps[44].In["operation"].Literal.AsText() == "json" &&
              action.Program.Steps[44].Out.ContainsKey("found"), "data.json -> data#json");
        Check(action.Program.Steps[45].Unit == "data" &&
              action.Program.Steps[45].In["operation"].Literal.AsText() == "jsonEncode" &&
              action.Program.Steps[45].In.ContainsKey("indented"), "data.jsonEncode");
        Check(action.Program.Steps[46].Unit == "data" &&
              action.Program.Steps[46].In["operation"].Literal.AsText() == "dict", "data.dict");
        Check(action.Program.Steps[47].Unit == "data" &&
              action.Program.Steps[47].In["operation"].Literal.AsText() == "append" &&
              action.Program.Steps[47].Out.ContainsKey("list"), "data.list add -> append");
        Check(action.Program.Steps[48].Unit == "data" &&
              action.Program.Steps[48].In["operation"].Literal.AsText() == "sum", "data.list sum");
        Check(action.Program.Steps[49].Unit == "data" &&
              action.Program.Steps[49].In["operation"].Literal.AsText() == "group" &&
              action.Program.Steps[49].Out.ContainsKey("lists"), "data.list group");
        Check(action.Program.Steps[50].Unit == "state" &&
              action.Program.Steps[50].In["operation"].Literal.AsText() == "set", "state.set -> state#set");
        Check(action.Program.Steps[51].Unit == "state" &&
              action.Program.Steps[51].In["operation"].Literal.AsText() == "get", "state.get -> state#get");
        Check(action.Program.Steps[52].Unit == "crypto" &&
              action.Program.Steps[52].In["operation"].Literal.AsText() == "encrypt" &&
              action.Program.Steps[52].In.ContainsKey("iv"), "crypto.encrypt");
        Check(action.Program.Steps[53].Unit == "crypto" &&
              action.Program.Steps[53].In["operation"].Literal.AsText() == "decrypt", "crypto.decrypt");
        Check(action.Program.Steps[54].Unit == "web" &&
              action.Program.Steps[54].In["operation"].Literal.AsText() == "open", "web.open -> web#open");
        Check(action.Program.Steps[55].Unit == "web" &&
              action.Program.Steps[55].In["operation"].Literal.AsText() == "request" &&
              action.Program.Steps[55].In.ContainsKey("cookies") &&
              action.Program.Steps[55].Out.ContainsKey("setCookies"), "web.request 参数与输出保留");
        Check(action.Program.Steps[56].Unit == "web" &&
              action.Program.Steps[56].In["operation"].Literal.AsText() == "download" &&
              action.Program.Steps[56].In.ContainsKey("savePath") &&
              action.Program.Steps[56].Out.ContainsKey("md5"), "web.download 参数与输出保留");
        Check(action.Program.Steps[57].Unit == "web" &&
              action.Program.Steps[57].In["operation"].Literal.AsText() == "html" &&
              action.Program.Steps[57].Out.ContainsKey("found"), "web.html -> web#html");

        // 批 B：15 个旧单元全部转换；冲突命名、旧驱动参数名与剪贴板改名生效。
        Step step58 = action.Program.Steps[58];
        Check(step58.Unit == "input.clickImage" && !step58.In.ContainsKey("operation") &&
              step58.In.ContainsKey("image") && step58.Out.ContainsKey("score") &&
              step58.Out.ContainsKey("value"), "同名 key input.clickImage 原样保留（无 operation）");
        Step step59 = action.Program.Steps[59];
        Check(step59.Unit == "input.clickText" && !step59.In.ContainsKey("operation") &&
              step59.In["match"].Literal.AsText() == "exact" && step59.Out.ContainsKey("x"),
            "同名 key input.clickText 原样保留（无 operation）");
        Step step60 = action.Program.Steps[60];
        Check(step60.Unit == "mouse" && step60.In["operation"].Literal.AsText() == "cursor" &&
              step60.In.Count == 1 && step60.Out.ContainsKey("value"), "光标旧单元 -> mouse#cursor");
        Step step61 = action.Program.Steps[61];
        Check(step61.Unit == "keyboard" && step61.In["operation"].Literal.AsText() == "keyState" &&
              step61.In["key"].Literal.AsText() == "a" && step61.Out.ContainsKey("down"),
            "按键状态旧单元 -> keyboard#keyState");
        Step step62 = action.Program.Steps[62];
        Check(step62.Unit == "mouse" && step62.In["operation"].Literal.AsText() == "mouseDown" &&
              !step62.In.ContainsKey("down") && step62.In["button"].Literal.AsText() == "left",
            "鼠标旧单元 operation=down -> mouse#mouseDown");
        Step step63 = action.Program.Steps[63];
        Check(step63.Unit == "keyboard" && step63.In["operation"].Literal.AsText() == "keyDown" &&
              !step63.In.ContainsKey("action") && step63.In["key"].Literal.AsText() == "a" &&
              step63.In["mods"].Literal.AsText() == "ctrl", "模拟按键旧单元 action=down -> keyboard#keyDown");
        Step step64 = action.Program.Steps[64];
        Check(step64.Unit == "keyboard" && step64.In["operation"].Literal.AsText() == "waitKey" &&
              step64.In["keys"].Literal.AsText() == "esc" && step64.Out.ContainsKey("key"),
            "等待按键旧单元 -> keyboard#waitKey");
        Step step65 = action.Program.Steps[65];
        Check(step65.Unit == "clipboard" && step65.In["operation"].Literal.AsText() == "waitChange" &&
              step65.Out.ContainsKey("changed") && step65.Out.ContainsKey("elapsed") &&
              step65.Out.ContainsKey("found"), "等待剪贴板旧单元 -> clipboard#waitChange");
        Step step66 = action.Program.Steps[66];
        Check(step66.Unit == "input.readSelection" && !step66.In.ContainsKey("operation") &&
              step66.In["timeoutMs"].Literal.AsNumber() == 300,
            "选中文本旧单元 -> input.readSelection（无 operation）");
        Step step67 = action.Program.Steps[67];
        Check(step67.Unit == "input.sendText" && !step67.In.ContainsKey("operation") &&
              step67.In["text"].Literal.AsText() == "hello" && step67.In.ContainsKey("mode"),
            "发送文本旧单元 -> input.sendText（无 operation）");
        Step step68 = action.Program.Steps[68];
        Check(step68.Unit == "clipboard" && step68.In["operation"].Literal.AsText() == "writeText" &&
              step68.In["text"].Literal.AsText() == "hi" && step68.Out.ContainsKey("ok"),
            "剪贴板文字旧单元 operation=write -> clipboard#writeText");
        Step step69 = action.Program.Steps[69];
        Check(step69.Unit == "clipboard" && step69.In["operation"].Literal.AsText() == "readImage" &&
              step69.Out.ContainsKey("path") && step69.Out.ContainsKey("width") &&
              step69.Out.ContainsKey("found"), "剪贴板图片旧单元 operation=read -> clipboard#readImage");
        Step step70 = action.Program.Steps[70];
        Check(step70.Unit == "clipboard" && step70.In["operation"].Literal.AsText() == "writeFiles" &&
              step70.In.ContainsKey("list") && step70.In["cut"].Literal.AsBool() &&
              step70.Out.ContainsKey("names"), "剪贴板文件旧单元 operation=write -> clipboard#writeFiles");
        Step step71 = action.Program.Steps[71];
        Check(step71.Unit == "clipboard" && step71.In["operation"].Literal.AsText() == "historyRestore" &&
              step71.In["index"].Literal.AsNumber() == 0 && step71.Out.ContainsKey("text") &&
              step71.Out.ContainsKey("deleted"), "剪贴板历史旧单元 operation=restore -> clipboard#historyRestore");
        Step step72 = action.Program.Steps[72];
        Check(step72.Unit == "clipboard" && step72.In["operation"].Literal.AsText() == "clear" &&
              step72.In["includeHistory"].Literal.AsBool() && step72.Out.ContainsKey("cleared"),
            "清空剪贴板旧单元 -> clipboard#clear");
        Check(action.Program.SubActions[0].Steps[0].Unit == "file" &&
              action.Program.SubActions[0].Steps[0].In["operation"].Literal.AsText() == "read",
            "动作内子动作一并转换");

        // 批 C：35 个旧浏览器单元全部转换；共享参数名 / 输出保持，操作值落到 operation。
        string[] browserOps =
        {
            "status", "attach", "open", "newWindow", "close", "closeTab", "listTabs", "activateTab",
            "reload", "back", "click", "hover", "focus", "type", "press", "select", "check", "scroll",
            "upload", "download", "wait", "waitResponse", "getText", "getValue", "getAttribute", "getCount",
            "getHtml", "script", "screenshot", "pick", "getCookies", "setCookie", "deleteCookies",
            "extractList", "fillForm",
        };
        for (int i = 0; i < browserOps.Length; i++)
        {
            Step step = action.Program.Steps[73 + i];
            Check(step.Unit == "browser" && step.In["operation"].Literal.AsText() == browserOps[i],
                "浏览器旧单元 -> browser#" + browserOps[i]);
        }
        Step openStep = action.Program.Steps[75];
        Check(openStep.In["url"].Literal.AsText() == "https://example.com" &&
              openStep.In["newTab"].Literal.AsBool() && openStep.Out["tab"] == "brTab",
            "browser.open 参数与输出保留");
        Step clickStep = action.Program.Steps[83];
        Check(clickStep.In["locator"].Literal.AsText() == "css=#go" &&
              clickStep.In["index"].Literal.AsNumber() == 0 &&
              clickStep.In["follow"].Literal.AsBool() == false &&
              clickStep.Out.ContainsKey("found"), "browser.click 共享参数与输出保留");
        Step selectStep = action.Program.Steps[88];
        Check(selectStep.In["locator"].Literal.AsText() == "css=#city" &&
              selectStep.In["value"].Literal.AsText() == "sh" &&
              selectStep.Out.ContainsKey("index"), "browser.select 必填 value 与输出 index 保留");
        Step waitStep = action.Program.Steps[93];
        Check(waitStep.In["condition"].Literal.AsText() == "visible" &&
              waitStep.In["locator"].Literal.AsText() == "css=.result" &&
              waitStep.In.ContainsKey("value") && waitStep.Out.ContainsKey("lastReason"),
            "browser.wait condition 仍是非驱动普通参数，输出 lastReason 保留");
        Step scriptStep = action.Program.Steps[100];
        Check(scriptStep.In["code"].Literal.AsText() == "document.title" &&
              scriptStep.In["world"].Literal.AsText() == "MAIN" &&
              scriptStep.In["awaitPromise"].Literal.AsBool() && scriptStep.Out.ContainsKey("result"),
            "browser.script 参数与输出保留");
        Step pickStep = action.Program.Steps[102];
        Check(pickStep.In["timeoutMs"].Literal.AsNumber() == 60000 &&
              pickStep.Out.ContainsKey("locator") && pickStep.Out.ContainsKey("css"),
            "browser.pick 参数与输出保留");
        Step setCookieStep = action.Program.Steps[104];
        Check(setCookieStep.In["name"].Literal.AsText() == "sid" &&
              setCookieStep.In["path"].Literal.AsText() == "/" &&
              setCookieStep.Out.ContainsKey("cookie"), "browser.setCookie 参数与输出保留");
        Step fillStep = action.Program.Steps[107];
        Check(HasFillFields(fillStep) && fillStep.Out.ContainsKey("missing"), "browser.fillForm JSON 字段与输出保留");

        // 批 D：15 个旧单元转换；平铺操作、旧驱动参数与参数改名生效。
        Step wFind = action.Program.Steps[108];
        Check(wFind.Unit == "window" && wFind.In["operation"].Literal.AsText() == "find" &&
              wFind.In["title"].Literal.AsText() == "记事本" && wFind.Out.ContainsKey("found") &&
              wFind.Out.ContainsKey("handle"), "window.find -> window#find");
        Step wList = action.Program.Steps[109];
        Check(wList.Unit == "window" && wList.In["operation"].Literal.AsText() == "list" &&
              wList.In["includeHidden"].Literal.AsBool() == false &&
              wList.In["limit"].Literal.AsNumber() == 10 && wList.Out.ContainsKey("list"),
            "window.list -> window#list（limit 保持原名）");
        Step wWait = action.Program.Steps[110];
        Check(wWait.Unit == "window" && wWait.In["operation"].Literal.AsText() == "wait" &&
              wWait.In["condition"].Literal.AsText() == "appear" && wWait.Out.ContainsKey("done"),
            "window.wait -> window#wait（condition 保留）");
        Step wForeground = action.Program.Steps[111];
        Check(wForeground.Unit == "window" && wForeground.In["operation"].Literal.AsText() == "foreground" &&
              wForeground.In.Count == 1 && wForeground.Out.ContainsKey("title"),
            "window.foreground -> window#foreground");
        Step wResize = action.Program.Steps[112];
        Check(wResize.Unit == "window" && wResize.In["operation"].Literal.AsText() == "resize" &&
              wResize.In["x"].Literal.AsNumber() == 100 && wResize.In["w"].Literal.AsNumber() == 800 &&
              wResize.Out.ContainsKey("w") && wResize.Out.ContainsKey("h"),
            "window.operate resize -> window#resize");
        Step wStyle = action.Program.Steps[113];
        Check(wStyle.Unit == "window" && wStyle.In["operation"].Literal.AsText() == "style" &&
              wStyle.In["handle"].Literal.AsNumber() == 123 && wStyle.Out.ContainsKey("topmost"),
            "window.style -> window#style");
        Step wMessage = action.Program.Steps[114];
        Check(wMessage.Unit == "window" && wMessage.In["operation"].Literal.AsText() == "messagePost" &&
              !wMessage.In.ContainsKey("post") && wMessage.In["message"].Literal.AsText() == "0x0010" &&
              wMessage.Out.ContainsKey("sent"), "window.message post -> window#messagePost");
        Step uia = action.Program.Steps[115];
        Check(uia.Unit == "window" && uia.In["operation"].Literal.AsText() == "uia" &&
              uia.In["class"].Literal.AsText() == "Notepad" &&
              uia.In["maxElements"].Literal.AsNumber() == 200 &&
              !uia.In.ContainsKey("className") && !uia.In.ContainsKey("limit") &&
              uia.In["action"].Literal.AsText() == "click" && uia.Out.ContainsKey("found"),
            "ui.uia -> window#uia（className->class / limit->maxElements）");
        Step launch = action.Program.Steps[116];
        Check(launch.Unit == "app" && launch.In["operation"].Literal.AsText() == "launch" &&
              launch.In["target"].Literal.AsText() == "notepad.exe" && launch.Out.ContainsKey("pid"),
            "app.launch -> app#launch");
        Step runCommand = action.Program.Steps[117];
        Check(runCommand.Unit == "app" && runCommand.In["operation"].Literal.AsText() == "runCommand" &&
              runCommand.In["capture"].Literal.AsBool() && runCommand.Out.ContainsKey("stdout"),
            "app.runCommand -> app#runCommand");
        Step proc = action.Program.Steps[118];
        Check(proc.Unit == "app" && proc.In["operation"].Literal.AsText() == "exists" &&
              proc.In["name"].Literal.AsText() == "notepad" && proc.Out.ContainsKey("found"),
            "app.process exists -> app#exists");
        Step procList = action.Program.Steps[119];
        Check(procList.Unit == "app" && procList.In["operation"].Literal.AsText() == "list" &&
              procList.In["filter"].Literal.AsText() == "note" && procList.In["sort"].Literal.AsText() == "mem" &&
              procList.Out.ContainsKey("list"), "app.processList -> app#list");
        Step log = action.Program.Steps[120];
        Check(log.Unit == "app" && log.In["operation"].Literal.AsText() == "log" &&
              log.In["level"].Literal.AsText() == "info" && log.Out.ContainsKey("file"),
            "app.log -> app#log");
        Step registry = action.Program.Steps[121];
        Check(registry.Unit == "system" && registry.In["operation"].Literal.AsText() == "registryRead" &&
              registry.In["hive"].Literal.AsText() == "HKLM" && registry.Out.ContainsKey("value"),
            "system.registry -> system#registryRead");
        Step sound = action.Program.Steps[122];
        Check(sound.Unit == "system" && sound.In["operation"].Literal.AsText() == "playSound" &&
              sound.In["sound"].Literal.AsText() == "beep" && sound.Out.ContainsKey("played"),
            "system.playSound -> system#playSound");

        // 批 E：screen 12 个与 image 7 个旧单元转换；image.transform 平铺、image.crop 改名 cropRatio。
        string[] screenOps =
        {
            "capture", "captureWindow", "findColor", "findImage", "findText", "ocr",
            "pickColor", "pickPoint", "pixel", "info", "table", "waitChange",
        };
        for (int i = 0; i < screenOps.Length; i++)
        {
            Step step = action.Program.Steps[123 + i];
            Check(step.Unit == "screen" && step.In["operation"].Literal.AsText() == screenOps[i],
                "屏幕旧单元 -> screen#" + screenOps[i]);
        }
        Step sCapture = action.Program.Steps[123];
        Check(sCapture.In["mode"].Literal.AsText() == "rect" &&
              sCapture.In["rect"].Literal.AsText() == "0,0,100,100" &&
              sCapture.Out.ContainsKey("file") && sCapture.Out.ContainsKey("x") &&
              sCapture.Out.ContainsKey("found"), "screen.capture 参数与输出保留");
        Step sFindColor = action.Program.Steps[125];
        Check(sFindColor.In["color"].Literal.AsText() == "#FF00FF" &&
              sFindColor.In["tolerance"].Literal.AsNumber() == 4 &&
              sFindColor.In["width"].Literal.AsNumber() == 32 &&
              sFindColor.In["step"].Literal.AsNumber() == 2 &&
              sFindColor.Out.ContainsKey("count"), "screen.findColor 参数与输出保留");
        Step sFindImage = action.Program.Steps[126];
        Check(sFindImage.In["image"].Literal.AsText() == "files/button.png" &&
              sFindImage.In["all"].Literal.AsBool() &&
              sFindImage.In["order"].Literal.AsText() == "score" &&
              sFindImage.Out.ContainsKey("score") && sFindImage.Out.ContainsKey("done") &&
              sFindImage.Out.ContainsKey("list"), "screen.findImage 参数与输出保留");
        Step sFindText = action.Program.Steps[127];
        Check(sFindText.In["text"].Literal.AsText() == "确定" &&
              sFindText.In["match"].Literal.AsText() == "exact" &&
              sFindText.Out.ContainsKey("text") && sFindText.Out.ContainsKey("done"),
            "screen.findText 参数与输出保留");
        Step sTable = action.Program.Steps[133];
        Check(sTable.In["detect"].Literal.AsText() == "auto" &&
              sTable.In["format"].Literal.AsText() == "tsv" &&
              sTable.Out.ContainsKey("rows") && sTable.Out.ContainsKey("rowCount"),
            "screen.table 参数与输出保留");
        Step sWait = action.Program.Steps[134];
        Check(sWait.In["threshold"].Literal.AsNumber() == 2 &&
              sWait.In["tolerance"].Literal.AsNumber() == 10 &&
              sWait.Out.ContainsKey("changed") && sWait.Out.ContainsKey("value"),
            "screen.waitChange 参数与输出保留");

        Step iTransform = action.Program.Steps[135];
        Check(iTransform.Unit == "image" && iTransform.In["operation"].Literal.AsText() == "resize" &&
              iTransform.In["image"].Literal.AsText() == "files/photo.png" &&
              iTransform.In["width"].Literal.AsNumber() == 800 &&
              !iTransform.In.ContainsKey("crop") &&
              iTransform.Out.ContainsKey("file") && iTransform.Out.ContainsKey("width"),
            "image.transform resize -> image#resize");
        Step iCompose = action.Program.Steps[136];
        Check(iCompose.Unit == "image" && iCompose.In["operation"].Literal.AsText() == "compose" &&
              iCompose.In["layout"].Literal.AsText() == "grid" &&
              iCompose.In["columns"].Literal.AsNumber() == 2 &&
              iCompose.Out.ContainsKey("height"), "image.compose -> image#compose");
        Step iCrop = action.Program.Steps[137];
        Check(iCrop.Unit == "image" && iCrop.In["operation"].Literal.AsText() == "cropRatio" &&
              iCrop.In["crop"].Literal.AsText() == "0.1,0.1,0.8,0.8" &&
              iCrop.Out.ContainsKey("file"), "image.crop -> image#cropRatio（crop 参数保留）");
        Step iPrint = action.Program.Steps[138];
        Check(iPrint.Unit == "image" && iPrint.In["operation"].Literal.AsText() == "print" &&
              iPrint.In["copies"].Literal.AsNumber() == 2 && iPrint.In["landscape"].Literal.AsBool() &&
              iPrint.Out.ContainsKey("ok") && iPrint.Out.ContainsKey("pages"), "image.print -> image#print");
        Step iQrGen = action.Program.Steps[139];
        Check(iQrGen.Unit == "image" && iQrGen.In["operation"].Literal.AsText() == "qrcodeGen" &&
              iQrGen.In["size"].Literal.AsNumber() == 320 &&
              iQrGen.Out.ContainsKey("text") && iQrGen.Out.ContainsKey("file"), "image.qrcodeGen -> image#qrcodeGen");
        Step iQrRead = action.Program.Steps[140];
        Check(iQrRead.Unit == "image" && iQrRead.In["operation"].Literal.AsText() == "qrcodeRead" &&
              iQrRead.In["image"].Literal.AsText() == "files/qr.png" &&
              iQrRead.Out.ContainsKey("type") && iQrRead.Out.ContainsKey("found"),
            "image.qrcodeRead -> image#qrcodeRead");
        Step iInfo = action.Program.Steps[141];
        Check(iInfo.Unit == "image" && iInfo.In["operation"].Literal.AsText() == "info" &&
              iInfo.In["path"].Literal.AsText() == "files/photo.png" &&
              iInfo.Out.ContainsKey("orientation") && iInfo.Out.ContainsKey("found"),
            "image.info -> image#info");

        // 批 F：ltools 共享 / 面板 / 暂存区 / 备份 / 贴图。
        Step fStatus = action.Program.Steps[142];
        Check(fStatus.Unit == "ltools.share" && fStatus.In["operation"].Literal.AsText() == "status" &&
              fStatus.In.Count == 1 && fStatus.Out.ContainsKey("token") && fStatus.Out.ContainsKey("value"),
            "ltools.shareStatus -> ltools.share#status");
        Step fStart = action.Program.Steps[143];
        Check(fStart.Unit == "ltools.share" && fStart.In["operation"].Literal.AsText() == "start" &&
              !fStart.In.ContainsKey("mode"), "shareToggle mode=on -> ltools.share#start（消费 mode）");
        Step fStop = action.Program.Steps[144];
        Check(fStop.Unit == "ltools.share" && fStop.In["operation"].Literal.AsText() == "stop" &&
              !fStop.In.ContainsKey("mode"), "shareToggle mode=off -> ltools.share#stop（消费 mode）");
        Step fFiles = action.Program.Steps[145];
        Check(fFiles.Unit == "ltools.share" && fFiles.In["operation"].Literal.AsText() == "sendFiles" &&
              fFiles.In.ContainsKey("paths") && fFiles.In["copy"].Literal.AsBool() &&
              fFiles.Out.ContainsKey("text"), "ltools.shareSendFiles -> ltools.share#sendFiles");
        Step fText = action.Program.Steps[146];
        Check(fText.Unit == "ltools.share" && fText.In["operation"].Literal.AsText() == "sendText" &&
              fText.In["text"].Literal.AsText() == "共享文本" && fText.In["name"].Literal.AsText() == "note.txt",
            "ltools.shareSendText -> ltools.share#sendText");
        Step fList = action.Program.Steps[147];
        Check(fList.Unit == "ltools.share" && fList.In["operation"].Literal.AsText() == "list" &&
              fList.In["side"].Literal.AsText() == "inbox" && fList.Out.ContainsKey("inboxDir") &&
              fList.Out.ContainsKey("value"), "ltools.shareList -> ltools.share#list（保留 side）");
        Step fRemove = action.Program.Steps[148];
        Check(fRemove.Unit == "ltools.share" && fRemove.In["operation"].Literal.AsText() == "remove" &&
              fRemove.In["side"].Literal.AsText() == "items" && fRemove.In["id"].Literal.AsText() == "abcd1234" &&
              fRemove.Out.ContainsKey("removed"), "ltools.shareRemove -> ltools.share#remove");
        Step fWait = action.Program.Steps[149];
        Check(fWait.Unit == "ltools.share" && fWait.In["operation"].Literal.AsText() == "waitIncoming" &&
              fWait.In["keyword"].Literal.AsText() == ".png" && fWait.In["timeoutMs"].Literal.AsNumber() == 5000 &&
              fWait.Out.ContainsKey("done"), "ltools.shareWaitIncoming -> ltools.share#waitIncoming");
        Step fConfigure = action.Program.Steps[150];
        Check(fConfigure.Unit == "ltools.share" &&
              fConfigure.In["operation"].Literal.AsText() == "configure" &&
              fConfigure.In["inbound"].Literal.AsText() == "confirm" &&
              fConfigure.In["maxUploadBytes"].Literal.AsNumber() == 0 &&
              fConfigure.In["resetToken"].Literal.AsBool() &&
              fConfigure.Out.ContainsKey("token") && fConfigure.Out.ContainsKey("inboxDir"),
            "ltools.shareConfigure -> ltools.share#configure");
        Step fPanelOpen = action.Program.Steps[151];
        Check(fPanelOpen.Unit == "ltools.panel" && fPanelOpen.In["operation"].Literal.AsText() == "open" &&
              fPanelOpen.In["page"].Literal.AsText() == "stash",
            "ltools.panelOpen -> ltools.panel#open（保留 page）");
        Step fPanelClose = action.Program.Steps[152];
        Check(fPanelClose.Unit == "ltools.panel" && fPanelClose.In["operation"].Literal.AsText() == "close" &&
              fPanelClose.In.Count == 1, "ltools.panelClose -> ltools.panel#close");
        Step fStashList = action.Program.Steps[153];
        Check(fStashList.Unit == "ltools.stash" && fStashList.In["operation"].Literal.AsText() == "list" &&
              fStashList.In["kind"].Literal.AsText() == "action" && fStashList.Out.ContainsKey("value"),
            "ltools.stashList -> ltools.stash#list（保留 kind）");
        Step fStashRun = action.Program.Steps[154];
        Check(fStashRun.Unit == "ltools.stash" && fStashRun.In["operation"].Literal.AsText() == "run" &&
              fStashRun.In["target"].Literal.AsText() == "draft-id" && fStashRun.Out.ContainsKey("outputs"),
            "ltools.stashRun -> ltools.stash#run");
        Step fBackup = action.Program.Steps[155];
        Check(fBackup.Unit == "ltools.backup" && fBackup.In["operation"].Literal.AsText() == "export" &&
              fBackup.In["items"].Literal.AsText() == "core,settings" &&
              fBackup.In["overwrite"].Literal.AsBool() && fBackup.Out.ContainsKey("text"),
            "ltools.backupNow -> ltools.backup#export");
        Step fPin = action.Program.Steps[156];
        Check(fPin.Unit == "ltools.pins" && fPin.In["operation"].Literal.AsText() == "pin" &&
              fPin.In["path"].Literal.AsText() == "files/pin.png" &&
              fPin.In["x"].Literal.AsNumber() == 100 && fPin.Out.ContainsKey("shown"),
            "ltools.pinImage -> ltools.pins#pin");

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
        Check(reportAgain["unchanged"]!.GetValue<int>() == 166, "二次运行 unchanged=166");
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
        Check(report["scanned"]!.GetValue<int>() == 10, "unconvertible scanned=10");
        Check(report["converted"]!.GetValue<int>() == 3, "unconvertible converted=3");
        Check(report["unchanged"]!.GetValue<int>() == 7, "unconvertible unchanged=7");
        Check(ListCount(report, "manual") == 6 &&
              report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("file.", "operation") &&
                                                    m!["path"]!.GetValue<string>() == "steps/0") &&
              report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("data.", "calc") &&
                                                    m!["path"]!.GetValue<string>() == "steps/4") &&
              report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("input.", "sendKeys") &&
                                                    m!["path"]!.GetValue<string>() == "steps/5"),
            "动态 operation / action 进 manual（pilot + 批 A + 批 B）");
        Check(report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("ltools.share", "Toggle") &&
                                                    m!["path"]!.GetValue<string>() == "steps/7" &&
                                                    m!["issue"]!.GetValue<string>().Contains("变量", StringComparison.Ordinal)) &&
              report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("ltools.share", "Toggle") &&
                                                    m!["path"]!.GetValue<string>() == "steps/8" &&
                                                    m!["issue"]!.GetValue<string>().Contains("toggle", StringComparison.Ordinal)) &&
              report["manual"]!.AsArray().Any(m => m!["unit"]!.GetValue<string>() == Old("ltools.share", "Toggle") &&
                                                    m!["path"]!.GetValue<string>() == "steps/9" &&
                                                    m!["issue"]!.GetValue<string>().Contains("toggle", StringComparison.Ordinal)),
            "shareToggle 变量 / mode=toggle / 省略 mode 都进 manual");
        Check(ListCount(report, "skipped") == 1 &&
              report["skipped"]![0]!["unit"]!.GetValue<string>() == "my.custom", "未知旧 key 进 skipped");
        Check(ListCount(report, "issues") == 2 &&
              report["issues"]!.AsArray().Any(i => i!["kind"]!.GetValue<string>() == "unknown_param" &&
                                                     i["path"]!.GetValue<string>() == "steps/2/in/bogus") &&
              report["issues"]!.AsArray().Any(i => i!["kind"]!.GetValue<string>() == "unknown_param" &&
                                                     i["path"]!.GetValue<string>() == "steps/6/in/bogus"),
            "未知参数进 issues（pilot + 批 C browser）");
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
        Check(actionText.Contains(Old("file.", "operation"), StringComparison.Ordinal) &&
              actionText.Contains(Old("data.", "calc"), StringComparison.Ordinal) &&
              actionText.Contains(Old("input.", "sendKeys"), StringComparison.Ordinal) &&
              actionText.Contains(Old("ltools.share", "Toggle"), StringComparison.Ordinal),
            "动态 operation / action / shareToggle 待人工步骤保留");
        Check(!actionText.Contains("\"" + Old("browser.", "click") + "\"", StringComparison.Ordinal) &&
              actionText.Contains("\"browser\"", StringComparison.Ordinal),
            "browser 步骤照常转换（未知参数记 issues 不挡转换）");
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

        // 多对一输出合并必须被映射表自检拒绝（不允许把两个旧输出并进同一个新输出）。
        string mergeMapping = Path.Combine(Path.GetTempPath(), "ltools-merge-mapping-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(mergeMapping, """
        {
          "schemaVersion": 1,
          "sourceVersion": "invalid",
          "targetVersion": "143",
          "units": {
            "legacy.merge": {
              "to": { "unit": "path", "operation": "parse" },
              "inputs": ["path"],
              "outputs": ["dir", "name"],
              "paramMap": {},
              "outputMap": { "dir": "text", "name": "text" },
              "defaults": {}
            }
          }
        }
        """, new UTF8Encoding(false));
        ToolRun merge = RunTool($"--root \"{CopyFixture("convertible")}\" --mapping \"{mergeMapping}\" --dry-run");
        Check(merge.ExitCode == 1 && merge.Stderr.Contains("多对一", StringComparison.Ordinal),
            "输出多对一合并被拒绝（退出码 1）");
        File.Delete(mergeMapping);

        // oldOperationParam 必须出现在旧 inputs 快照里。
        string opParamMapping = Path.Combine(Path.GetTempPath(), "ltools-oldop-mapping-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(opParamMapping, """
        {
          "schemaVersion": 1,
          "sourceVersion": "invalid",
          "targetVersion": "130",
          "units": {
            "legacy.send": {
              "to": { "unit": "keyboard", "operation": "tap" },
              "operationMap": { "tap": "tap" },
              "oldDefaultOperation": "tap",
              "oldOperationParam": "action",
              "inputs": ["key"],
              "outputs": [],
              "paramMap": {},
              "outputMap": {},
              "defaults": {}
            }
          }
        }
        """, new UTF8Encoding(false));
        ToolRun opParam = RunTool($"--root \"{CopyFixture("convertible")}\" --mapping \"{opParamMapping}\" --dry-run");
        Check(opParam.ExitCode == 1 && opParam.Stderr.Contains("oldOperationParam", StringComparison.Ordinal),
            "oldOperationParam 不在 inputs 快照被拒绝（退出码 1）");
        File.Delete(opParamMapping);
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
