using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.Units.Text;
using LTools.Features.Units.Ui;
using Microsoft.Win32;

namespace LTools.Core.SelfTest;

/// <summary>
/// B3：43 个从未以单元键出现在自测里的动作单元，逐个真实执行一次。
/// </summary>
/// <remarks>
/// 纯逻辑单元断言真实输出；<c>ltools.*</c> 驱动宿主的单元在没有界面宿主时断言明确的
/// <c>precondition</c>（不是 crash / 挂起）。需要真窗口 / 局域网的打印、取点、选择器在
/// <c>tests/</c> 冒烟里验证（见报告）。
/// </remarks>
internal static class UnitBehaviorSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("units", "B3 纯逻辑单元：真实执行并断言输出", PureUnits));
        cases.Add(new("units", "B3 宿主单元：没有宿主时明确 precondition", HostUnits));
        cases.Add(new("units", "text#regex 替换 / text 统计与替换开关", TextParams));
        cases.Add(new("units", "data#parse / diff 解析与求差（跨天 / 跨月 / 时区）", TimeParseAndDiff));
        cases.Add(new("units", "web#request 的 Cookie 收发（假服务端）", RequestCookies));
        cases.Add(new("units", "text#translate 的请求 / 解析 / 失败（假端点）", TranslateUnitFacts));
        cases.Add(new("units", "file#list 的大小 / 修改时间与排序", FileListSorts));
        cases.Add(new("units", "file#info 的文件 / 目录 / 不存在与只读", FileInfoFacts));
        cases.Add(new("units", "file#search 的行号 / 内容 / 跳过 / 截断", ContentSearch));
        cases.Add(new("units", "data#colorConvert 的 hex / RGB / HSL 与透明通道", ColorConversion));
        cases.Add(new("units", "system#registryRead 读值与 keyboard#keyState 按键状态", RegistryAndKeyState));
        cases.Add(new("units", "ui.progress 的 mode / 百分比与宿主回退", ProgressUnitFacts));
    }

    private static void PureUnits()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "units");
        Directory.CreateDirectory(root);
        string textFile = Path.Combine(root, "input.txt");
        File.WriteAllText(textFile, "hello");
        string writeFile = Path.Combine(root, "write.txt");
        if (File.Exists(writeFile)) File.Delete(writeFile);

        ActionRunResult cursor = Run("mouse", ("operation", StepArg.FromText("cursor")));
        Check.True(cursor.Ok, "mouse#cursor 应能读光标：" + cursor.Error);

        ActionRunResult waitKey = Run("keyboard", ("operation", StepArg.FromText("waitKey")),
            ("keys", StepArg.FromText("a")), ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(waitKey.Ok, "keyboard#waitKey 超时不该失败：" + waitKey.Error);
        Check.False(waitKey.Variables["found"].AsBool(), "keyboard#waitKey 没按到 found=false");

        ActionRunResult json = Run("data", ("operation", StepArg.FromText("json")),
            ("text", StepArg.FromText("{\"a\":{\"b\":2}}")), ("path", StepArg.FromText("a.b")));
        Check.True(json.Ok, "data#json 应成功：" + json.Error);
        Check.Equal(2d, json.Variables["value"].AsNumber(), "data#json 取值");

        ActionRunResult random = Run("data",
            ("operation", StepArg.FromText("number")), ("min", StepArg.FromNumber(1)),
            ("max", StepArg.FromNumber(2)));
        Check.True(random.Ok, "data#number 应成功：" + random.Error);

        ActionRunResult time = Run("data", ("operation", StepArg.FromText("now")), ("format", StepArg.FromText("yyyy")));
        Check.True(time.Ok, "data#now 应成功：" + time.Error);
        Check.True(time.Variables["text"].AsText().Length == 4, "data#now 按格式输出");

        ActionRunResult state = Run("state", ("operation", StepArg.FromText("get")), ("key", StepArg.FromText("selftest.missing." + Guid.NewGuid().ToString("N"))));
        Check.True(state.Ok, "state#get 没命中不该失败：" + state.Error);
        Check.False(state.Variables["found"].AsBool(), "state#get 没命中 found=false");

        ActionRunResult clear = Run("clipboard", ("operation", StepArg.FromText("clear")));
        Check.True(clear.Ok, "clipboard#clear 应成功：" + clear.Error);

        // 剪贴板历史在自测进程里读系统历史会卡住（宿主 / 资源管理器负责），
        // 交给 tests/ 的真窗口冒烟；这里不跑它，避免把门禁拖死。

        ActionRunResult exists = Run("file", ("operation", StepArg.FromText("info")),
            ("path", StepArg.FromText(textFile)));
        Check.True(exists.Ok, "file info 应成功：" + exists.Error);
        Check.True(exists.Variables["exists"].AsBool(), "file info 命中");
        Check.True(exists.Variables["isFile"].AsBool(), "file info 是文件");

        ActionRunResult explorer = Run("file", ("operation", StepArg.FromText("explorerPath")));
        Check.True(explorer.Ok, "file explorerPath 应成功（没开资源管理器 = found false）：" + explorer.Error);

        ActionRunResult folder = Run("path", ("operation", StepArg.FromText("folder")),
            ("folder", StepArg.FromText("temp")));
        Check.True(folder.Ok, "path folder 应成功：" + folder.Error);
        Check.True(folder.Variables["path"].AsText().Length > 0, "path folder 有路径");

        ActionRunResult hash = Run("file", ("operation", StepArg.FromText("hash")),
            ("path", StepArg.FromText(textFile)), ("algorithm", StepArg.FromText("sha256")));
        Check.True(hash.Ok, "file hash 应成功：" + hash.Error);
        Check.True(hash.Variables["hash"].AsText().Length == 64, "file hash 输出 sha256");

        ActionRunResult temp = Run("path", ("operation", StepArg.FromText("tempPath")),
            ("ext", StepArg.FromText(".txt")));
        Check.True(temp.Ok, "path tempPath 应成功：" + temp.Error);
        Check.True(temp.Variables["path"].AsText().EndsWith(".txt", StringComparison.OrdinalIgnoreCase),
            "path tempPath 扩展名");

        ActionRunResult write = Run("file", ("operation", StepArg.FromText("write")),
            ("path", StepArg.FromText(writeFile)), ("text", StepArg.FromText("written")));
        Check.True(write.Ok, "file write 应成功：" + write.Error);
        Check.Equal("written", File.ReadAllText(writeFile), "file write 落盘");
        File.Delete(writeFile);

        ActionRunResult parts = Run("path",
            ("operation", StepArg.FromText("parse")), ("path", StepArg.FromText(textFile)));
        Check.True(parts.Ok, "path parse 应成功：" + parts.Error);
        Check.Equal("input", parts.Variables["stem"].AsText(), "path parse 去扩展名");

        ActionRunResult initials = Run("text", ("operation", StepArg.FromText("initials")),
            ("text", StepArg.FromText("中华人民共和国")));
        Check.True(initials.Ok, "text#initials 应成功：" + initials.Error);
        Check.Equal("zhrmghg", initials.Variables["initials"].AsText(), "text#initials 取汉字拼音首字母");
        Check.Equal("jsq", Run("text", ("operation", StepArg.FromText("initials")), ("text", StepArg.FromText("计算器")))
            .Variables["initials"].AsText(), "text#initials：计算器 → jsq");
        Check.Equal("dkChrome2", Run("text", ("operation", StepArg.FromText("initials")), ("text", StepArg.FromText("打开 Chrome 2!")))
            .Variables["initials"].AsText(), "text#initials：ASCII 与数字原样保留、标点丢弃");

        ActionRunResult dict = Run("data", ("operation", StepArg.FromText("dict")),
            ("text", StepArg.FromText("a=1\nname=表\nlink=x=y\n\n")));
        Check.True(dict.Ok, "data#dict 应成功：" + dict.Error);
        Value built = dict.Variables["value"];
        Check.Equal(ValueKind.@object, built.Kind, "data#dict 输出对象");
        Check.Equal("x=y", built.Members["link"].AsText(), "data#dict 值可以含 =");
        Check.Equal(3d, dict.Variables["count"].AsNumber(), "data#dict 计数去重");
        ActionRunResult encoded = Run("data", ("operation", StepArg.FromText("jsonEncode")), ("value", StepArg.FromValue(built)));
        Check.Equal("{\"a\":\"1\",\"name\":\"表\",\"link\":\"x=y\"}", encoded.Variables["text"].AsText(),
            "data#dict 建出的对象能 JSON 序列化");

        ActionRunResult sound = RunOp("system", "playSound",
            ("sound", StepArg.FromText(Path.Combine(root, "missing.wav"))));
        Check.False(sound.Ok, "system#playSound 文件不存在应失败");
        Check.Equal(ActionErrorKind.notFound, sound.ErrorKind, "system#playSound 文件不存在是 notFound");

        ActionRunResult capture = Run("screen", ("operation", StepArg.FromText("captureWindow")),
            ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.False(capture.Ok, "screen#captureWindow 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, capture.ErrorKind, "screen#captureWindow 找不到窗口是 notFound");

        ActionRunResult style = RunOp("window", "style",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")), ("topmost", StepArg.FromText("on")));
        Check.False(style.Ok, "window#style 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, style.ErrorKind, "window#style 找不到窗口是 notFound");

        ActionRunResult noTarget = RunOp("window", "style", ("topmost", StepArg.FromText("on")));
        Check.False(noTarget.Ok, "window#style 没有句柄也没有匹配条件应失败");
        Check.Equal(ActionErrorKind.precondition, noTarget.ErrorKind, "window#style 没有目标是 precondition");

        ActionRunResult noSuchWindow = RunOp("window", "list",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.True(noSuchWindow.Ok, "window#list 一条都没枚举到不算失败：" + noSuchWindow.Error);
        Check.False(noSuchWindow.Variables["found"].AsBool(), "window#list 没命中 found=false");
        Check.Equal(0, noSuchWindow.Variables["count"].AsNumber(), "window#list 没命中 count=0");
        Check.Equal(0, noSuchWindow.Variables["handles"].AsList().Count, "window#list 没命中句柄列表为空");

        ActionRunResult find = RunOp("window", "find", ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.True(find.Ok, "window#find 没命中不该失败：" + find.Error);
        Check.False(find.Variables["found"].AsBool(), "window#find 没命中 found=false");

        ActionRunResult foreground = RunOp("window", "foreground");
        Check.True(foreground.Ok, "window#foreground 应成功：" + foreground.Error);

        ActionRunResult message = RunOp("window", "messageSend",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.False(message.Ok, "window#messageSend 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, message.ErrorKind, "window#messageSend 失败性质是 notFound");

        ActionRunResult pixel = Run("screen", ("operation", StepArg.FromText("pixel")),
            ("x", StepArg.FromNumber(0)), ("y", StepArg.FromNumber(0)));
        Check.True(pixel.Ok || pixel.ErrorKind == ActionErrorKind.precondition,
            "screen#pixel 要么取到颜色、要么明确前置条件：" + pixel.Error);

        ActionRunResult change = Run("screen", ("operation", StepArg.FromText("waitChange")),
            ("region", StepArg.FromText("rect")), ("rect", StepArg.FromText("0,0,2,2")),
            ("timeoutMs", StepArg.FromNumber(1)), ("intervalMs", StepArg.FromNumber(1)));
        Check.True(change.Ok || change.ErrorKind == ActionErrorKind.precondition,
            "screen#waitChange 超时不该失败：" + change.Error);

        string backup = Path.Combine(root, "unit-backup.ltbak");
        if (File.Exists(backup)) File.Delete(backup);
        ActionRunResult backupNow = Run("ltools.backup",
            ("operation", StepArg.FromText("export")),
            ("path", StepArg.FromText(backup)), ("items", StepArg.FromText("settings")),
            ("overwrite", StepArg.FromBool(true)));
        Check.True(backupNow.Ok, "ltools.backup#export 应能备份到临时目录：" + backupNow.Error);
        Check.True(File.Exists(backup), "ltools.backup#export 应生成文件");
        ActionRunResult backupBad = Run("ltools.backup",
            ("operation", StepArg.FromText("export")),
            ("path", StepArg.FromText(backup)), ("items", StepArg.FromText("no-such-item")),
            ("overwrite", StepArg.FromBool(true)));
        Check.Equal(ActionErrorKind.precondition, backupBad.ErrorKind,
            "ltools.backup#export 非法 items 是 precondition：" + backupBad.Error);
        if (File.Exists(backup)) File.Delete(backup);

        ActionRunResult select = Run("ui.select",
            ("options", StepArg.FromValue(Value.FromList([Value.FromText("a"), Value.FromText("b")]))),
            ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(select.Ok, "ui.select 超时不该失败：" + select.Error);
        Check.False(select.Variables["found"].AsBool(), "ui.select 没作答 found=false");

        // 多选：超时同样是 found=false；输出三个都写掉（空列表 + count=0），不会留下上一步的值。
        ActionRunResult selectMany = Run("ui.selectMany",
            ("options", StepArg.FromValue(Value.FromList(
                [Value.FromText("a"), Value.FromText("b"), Value.FromText("c")]))),
            ("checked", StepArg.FromValue(Value.FromList([Value.FromText("b")]))),
            ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(selectMany.Ok, "ui.selectMany 超时不该失败：" + selectMany.Error);
        Check.False(selectMany.Variables["found"].AsBool(), "ui.selectMany 没确认 found=false");
        Check.Equal(0, selectMany.Variables["count"].AsNumber(), "ui.selectMany 超时 count=0");
        Check.Equal(0, selectMany.Variables["values"].AsList().Count, "ui.selectMany 超时 values 为空");
        Check.Equal(0, selectMany.Variables["indexes"].AsList().Count, "ui.selectMany 超时 indexes 为空");

        ActionRunResult selectManyEmpty = Run("ui.selectMany",
            ("options", StepArg.FromValue(Value.FromList())), ("timeoutMs", StepArg.FromNumber(1)));
        Check.False(selectManyEmpty.Ok, "ui.selectMany 候选为空应失败");
        Check.Equal(ActionErrorKind.precondition, selectManyEmpty.ErrorKind,
            "ui.selectMany 候选为空是 precondition");

        ActionRunResult print = Run("image", ("operation", StepArg.FromText("print")),
            ("images", StepArg.FromValue(Value.FromList([Value.FromText(textFile)]))),
            ("printer", StepArg.FromText("绝对不存在的打印机-自测")));
        Check.False(print.Ok, "image#print 找不到打印机应失败");
        Check.Equal(ActionErrorKind.precondition, print.ErrorKind, "image#print 打印机不存在是 precondition");

        Check.Note("B3 已真实执行：mouse#cursor / keyboard#waitKey / data#json / data#number / data#now / " +
                   "state#get / clipboard#clear / file#info / file#explorerPath / " +
                   "path#folder / file#hash / path#tempPath / file#write / path#parse / " +
                   "text#initials / data#dict / system#playSound（缺文件）/ screen#captureWindow / " +
                   "window#style / window#list / window#find / " +
                   "window#foreground / window#messageSend / screen#pixel / screen#waitChange / " +
                   "ltools.backup#export / ui.select / ui.selectMany / image#print（无效打印机 → precondition）；" +
                   "clipboard#historyList / screen#pickPoint 需要真剪贴板历史 / 覆盖层，未在门禁执行；" +
                   "screen#info 与真窗口的截图 / 置顶在 tests/WindowScreenSmoke 验证");
    }

    private static void HostUnits()
    {
        // 贴图只验「没宿主时明确 precondition」：图必须是真存在的图片扩展名，才不会先报 notFound。
        string pinRoot = Path.Combine(Path.GetTempPath(), "ltools-selftest", "host-units");
        Directory.CreateDirectory(pinRoot);
        string pinPath = Path.Combine(pinRoot, "pin.png");
        File.WriteAllBytes(pinPath, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        var cases = new (string Key, (string Key, StepArg Value)[] Args)[]
        {
            ("ltools.note", new[] { ("operation", StepArg.FromText("list")), ("keyword", StepArg.FromText("")) }),
            ("ltools.note", new[] { ("operation", StepArg.FromText("get")), ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.note", new[] { ("operation", StepArg.FromText("read")), ("filter", StepArg.FromText("")) }),
            ("ltools.note", new[] { ("operation", StepArg.FromText("open")), ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.note", new[]
            {
                ("operation", StepArg.FromText("move")),
                ("target", StepArg.FromText("自测不存在")), ("category", StepArg.FromText("收件箱")),
            }),
            ("ltools.note", new[]
            {
                ("operation", StepArg.FromText("replace")),
                ("target", StepArg.FromText("自测不存在")), ("body", StepArg.FromText("x")),
            }),
            ("ltools.note", new[] { ("operation", StepArg.FromText("delete")), ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.note", new[]
            {
                ("operation", StepArg.FromText("write")),
                ("mode", StepArg.FromText("append")), ("target", StepArg.FromText("自测不存在")),
                ("body", StepArg.FromText("自测")),
            }),
            ("ltools.panel", new[] { ("operation", StepArg.FromText("open")), ("page", StepArg.FromText("last")) }),
            ("ltools.panel", new[] { ("operation", StepArg.FromText("close")) }),
            ("ltools.stash", new[] { ("operation", StepArg.FromText("list")) }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("status")) }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("start")) }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("stop")) }),
            ("ltools.share", new[]
            {
                ("operation", StepArg.FromText("sendFiles")),
                ("paths", StepArg.FromValue(Value.FromList([Value.FromText("C:\\nonexistent.txt")]))),
            }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("sendText")), ("text", StepArg.FromText("自测")) }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("list")) }),
            ("ltools.share", new[]
            {
                ("operation", StepArg.FromText("remove")),
                ("side", StepArg.FromText("outgoing")), ("id", StepArg.FromText("missing")),
            }),
            ("ltools.share", new[]
            {
                ("operation", StepArg.FromText("waitIncoming")),
                ("timeoutMs", StepArg.FromNumber(1)), ("intervalMs", StepArg.FromNumber(1)),
            }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("configure")), ("inbound", StepArg.FromText("confirm")) }),
            ("ltools.share", new[] { ("operation", StepArg.FromText("cancelTransfer")), ("id", StepArg.FromText("rx:missing")) }),
            ("ltools.pins", new[] { ("operation", StepArg.FromText("pin")), ("path", StepArg.FromText(pinPath)) }),
        };

        foreach (var (key, args) in cases)
        {
            ActionRunResult result = Run(key, args);
            string op = args.FirstOrDefault(pair => pair.Key == "operation").Value?.Literal.AsText() ?? "";
            switch (key)
            {
                case "ltools.note" when op is "list" or "get" or "read":
                    Check.True(result.Ok, $"{key} {op} 读本地速记应成功：{result.Error}");
                    continue;
                case "ltools.note" when op is "move" or "replace" or "delete" or "write":
                    Check.False(result.Ok, $"{key} {op} 目标不存在应失败");
                    Check.Equal(ActionErrorKind.notFound, result.ErrorKind,
                        $"{key} {op} 目标不存在应是 notFound（实际 {result.ErrorKind}）：{result.Error}");
                    continue;
                case "ltools.panel":
                case "ltools.stash" when op == "list":
                    // 宿主没连上时这几个是「no-op 成功」（面板本来就没开 / 暂存区为空），
                    // 不是错误；真实宿主下的行为由 tests/PanelHostSmoke / StashAdoptSmoke 覆盖。
                    Check.True(result.Ok || result.ErrorKind == ActionErrorKind.precondition,
                        $"{key} {op} 应成功或明确 precondition：{result.Error}");
                    continue;
                default:
                    Check.True(!result.Ok, $"{key} 在没有界面宿主时应失败");
                    Check.Equal(ActionErrorKind.precondition, result.ErrorKind,
                        $"{key} 的失败性质应是 precondition（实际 {result.ErrorKind}）：{result.Error}");
                    continue;
            }
        }

        Check.Note("B3 宿主单元已真实执行（无宿主 → precondition）：" +
                   string.Join(" / ", cases.Select(c => c.Key + ":" + (c.Args.FirstOrDefault(p => p.Key == "operation").Value?.Literal.AsText() ?? ""))));
    }

    /// <summary>正则替换（捕获组 / 无匹配 / 留空仍是提取）与文本统计、替换开关。</summary>
    private static void TextParams()
    {
        ActionRunResult replace = Run("text", ("operation", StepArg.FromText("regex")),
            ("text", StepArg.FromText("a1 b22")), ("pattern", StepArg.FromText(@"(\d+)")),
            ("replace", StepArg.FromText("[$1]")));
        Check.True(replace.Ok, "正则替换应成功：" + replace.Error);
        Check.Equal("a[1] b[22]", replace.Variables["result"].AsText(), "「替换为」里的 $1 引用捕获组");
        Check.Equal(2d, replace.Variables["count"].AsNumber(), "替换时命中个数照旧给出");

        ActionRunResult none = Run("text", ("operation", StepArg.FromText("regex")),
            ("text", StepArg.FromText("abc")), ("pattern", StepArg.FromText(@"\d")),
            ("replace", StepArg.FromText("x")));
        Check.True(none.Ok, "没有命中不该失败：" + none.Error);
        Check.Equal("abc", none.Variables["result"].AsText(), "没有命中时原样返回");
        Check.False(none.Variables["found"].AsBool(), "没有命中 found=false");

        ActionRunResult extract = Run("text", ("operation", StepArg.FromText("regex")),
            ("text", StepArg.FromText("a1b22")), ("pattern", StepArg.FromText(@"\d+")));
        Check.Equal("1", extract.Variables["text"].AsText(), "「替换为」留空仍是提取第一个");
        Check.Equal("", extract.Variables["result"].AsText(), "不替换时替换结果为空");

        // 统计：首尾空白先去掉；空行算行不算非空行；中文按字符数。
        ActionRunResult stats = Run("text",
            ("operation", StepArg.FromText("stats")),
            ("text", StepArg.FromText("  你好 世界\n\n 第二行 \n")));
        Check.True(stats.Ok, "统计应成功：" + stats.Error);
        Check.Equal(3d, stats.Variables["lines"].AsNumber(), "总共 3 行（末尾换行不多算）");
        Check.Equal(2d, stats.Variables["nonEmptyLines"].AsNumber(), "非空行 2 行");
        Check.Equal(3d, stats.Variables["words"].AsNumber(), "按空白切出 3 个词");
        Check.Equal(11d, stats.Variables["number"].AsNumber(), "字符按字符数算（中文不是按字节）");

        ActionRunResult empty = Run("text",
            ("operation", StepArg.FromText("stats")), ("text", StepArg.FromText("   ")));
        Check.Equal(0d, empty.Variables["lines"].AsNumber(), "全空白 = 0 行");
        Check.Equal(0d, empty.Variables["number"].AsNumber(), "全空白 = 0 字符");

        // 默认区分大小写：只换小写那个。
        ActionRunResult sensitive = Run("text",
            ("operation", StepArg.FromText("replace")), ("text", StepArg.FromText("Alpha alpha")),
            ("find", StepArg.FromText("alpha")), ("replace", StepArg.FromText("X")));
        Check.Equal("Alpha X", sensitive.Variables["text"].AsText(), "关着「忽略大小写」时只换一模一样的那处");

        ActionRunResult insensitive = Run("text",
            ("operation", StepArg.FromText("replace")), ("text", StepArg.FromText("Alpha alpha")),
            ("find", StepArg.FromText("alpha")), ("replace", StepArg.FromText("X")),
            ("ignoreCase", StepArg.FromBool(true)));
        Check.Equal("X X", insensitive.Variables["text"].AsText(), "开了「忽略大小写」两处都换");

        ActionRunResult partWord = Run("text",
            ("operation", StepArg.FromText("replace")), ("text", StepArg.FromText("cat scatter cat")),
            ("find", StepArg.FromText("cat")), ("replace", StepArg.FromText("dog")));
        Check.Equal("dog sdogter dog", partWord.Variables["text"].AsText(), "关着「整词匹配」时词中间的也换");

        ActionRunResult wholeWord = Run("text",
            ("operation", StepArg.FromText("replace")), ("text", StepArg.FromText("cat scatter cat")),
            ("find", StepArg.FromText("cat")), ("replace", StepArg.FromText("dog")),
            ("wholeWord", StepArg.FromBool(true)));
        Check.Equal("dog scatter dog", wholeWord.Variables["text"].AsText(), "开了「整词匹配」不碰词中间");
    }

    /// <summary>时间解析与求差：跨天 / 跨月 / 带时区偏移；非法格式是 precondition。</summary>
    private static void TimeParseAndDiff()
    {
        ActionRunResult parse = Run("data",
            ("operation", StepArg.FromText("parse")), ("text", StepArg.FromText("2026-12-13 10:00:00")));
        Check.True(parse.Ok, "解析时间应成功：" + parse.Error);
        Check.Equal("2026-12-13 10:00:00", parse.Variables["text"].AsText(), "解析后按同一格式输出");
        Check.Equal("2026-12-13", parse.Variables["date"].AsText(), "解析出日期");
        Check.Equal("10:00:00", parse.Variables["clock"].AsText(), "解析出时分秒");
        Check.Equal(DateTimeOffset.Parse("2026-12-13 10:00:00", CultureInfo.InvariantCulture)
                .ToUnixTimeMilliseconds(),
            parse.Variables["timestamp"].AsNumber(), "解析出 Unix 毫秒");
        Check.Equal(2026d, parse.Variables["year"].AsNumber(), "解析出年");
        Check.Equal(12d, parse.Variables["month"].AsNumber(), "解析出月");
        Check.Equal(13d, parse.Variables["day"].AsNumber(), "解析出日");
        Check.Equal(10d, parse.Variables["hour"].AsNumber(), "解析出时");
        Check.Equal(0d, parse.Variables["minute"].AsNumber(), "解析出分");
        Check.Equal(0d, parse.Variables["second"].AsNumber(), "解析出秒");

        // 固定时间 10:20:30：六个数字输出逐一核对（24 小时制、月 / 日 / 时 / 分 / 秒范围）。
        ActionRunResult fixedTime = Run("data",
            ("operation", StepArg.FromText("parse")), ("text", StepArg.FromText("2026-12-13 10:20:30")));
        Check.True(fixedTime.Ok, "解析固定时间应成功：" + fixedTime.Error);
        Check.Equal("2026-12-13 10:20:30", fixedTime.Variables["text"].AsText(), "固定时间文本不变");
        Check.Equal("2026-12-13", fixedTime.Variables["date"].AsText(), "固定时间日期不变");
        Check.Equal("10:20:30", fixedTime.Variables["clock"].AsText(), "固定时间时分秒不变");
        Check.Equal(2026d, fixedTime.Variables["year"].AsNumber(), "固定时间 year = 2026");
        Check.Equal(12d, fixedTime.Variables["month"].AsNumber(), "固定时间 month = 12");
        Check.Equal(13d, fixedTime.Variables["day"].AsNumber(), "固定时间 day = 13");
        Check.Equal(10d, fixedTime.Variables["hour"].AsNumber(), "固定时间 hour = 10");
        Check.Equal(20d, fixedTime.Variables["minute"].AsNumber(), "固定时间 minute = 20");
        Check.Equal(30d, fixedTime.Variables["second"].AsNumber(), "固定时间 second = 30");
        foreach (string key in new[] { "year", "month", "day", "hour", "minute", "second" })
            Check.Equal(ValueKind.number, fixedTime.Variables[key].Kind, $"{key} 是数字类型");

        // 声明：新增六个数字输出，原有六个输出的键与顺序不变，默认变量名就是键名。
        UnitSpec timeSpec = StepRegistry.Default.Get("data").Spec;
        Check.Equal("text,timestamp,date,clock,year,month,day,hour,minute,second",
            string.Join(",", timeSpec.Operation("now")!.Outputs),
            "data#now 输出声明顺序");
        Check.Equal("diffMs,diff", string.Join(",", timeSpec.Operation("diff")!.Outputs),
            "data#diff 输出收窄为 diffMs / diff");
        foreach (string key in new[] { "year", "month", "day", "hour", "minute", "second" })
        {
            OutputSpec output = timeSpec.Outputs.Single(item => item.Key == key);
            Check.Equal(ValueKind.number, output.Type, $"{key} 声明为数字输出");
            Check.Equal(key, OutputNaming.Suggest("data", output), $"{key} 默认变量名");
        }

        ActionRunResult crossMonth = Run("data",
            ("operation", StepArg.FromText("diff")),
            ("from", StepArg.FromText("2026-01-31 23:30:00")),
            ("to", StepArg.FromText("2026-02-01 00:30:00")));
        Check.True(crossMonth.Ok, "求差应成功：" + crossMonth.Error);
        Check.Equal(3_600_000d, crossMonth.Variables["diffMs"].AsNumber(), "跨月求差 1 小时");
        Check.Equal("1 小时", crossMonth.Variables["diff"].AsText(), "可读间隔");
        foreach (string key in new[] { "year", "month", "day", "hour", "minute", "second" })
            Check.Equal(0d, crossMonth.Variables[key].AsNumber(), $"求差不写 {key}（保持默认零值）");

        ActionRunResult crossDay = Run("data",
            ("operation", StepArg.FromText("diff")),
            ("from", StepArg.FromText("2026-12-13 10:00:00")),
            ("to", StepArg.FromText("2026-12-15 12:34:05")));
        Check.Equal(182_045_000d, crossDay.Variables["diffMs"].AsNumber(), "跨天求差的毫秒数");
        Check.Equal("2 天 2 小时 34 分 5 秒", crossDay.Variables["diff"].AsText(), "跨天可读间隔");
        foreach (string key in new[] { "year", "month", "day", "hour", "minute", "second" })
            Check.Equal(0d, crossDay.Variables[key].AsNumber(), $"跨天求差不写 {key}（保持默认零值）");

        // 带时区偏移：+08:00 的 10:00 与 +01:00 的 03:00 是同一时刻。
        ActionRunResult zoned = Run("data",
            ("operation", StepArg.FromText("diff")),
            ("format", StepArg.FromText("yyyy-MM-dd HH:mm:ss zzz")),
            ("from", StepArg.FromText("2026-12-13 10:00:00 +08:00")),
            ("to", StepArg.FromText("2026-12-13 03:00:00 +01:00")));
        Check.True(zoned.Ok, "带时区偏移应能解析：" + zoned.Error);
        Check.Equal(0d, zoned.Variables["diffMs"].AsNumber(), "同一时刻求差 = 0");
        Check.Equal("0 秒", zoned.Variables["diff"].AsText(), "可读间隔写 0 秒");

        ActionRunResult bad = Run("data",
            ("operation", StepArg.FromText("parse")), ("text", StepArg.FromText("2026/12/13")));
        Check.False(bad.Ok, "格式对不上应失败");
        Check.Equal(ActionErrorKind.precondition, bad.ErrorKind, "解析不了是 precondition");

        // 省略 operation 时走 data 的默认操作「现在」；六个数字输出都写出且范围合法。
        ActionRunResult now = Run("data", ("format", StepArg.FromText("yyyy")));
        Check.True(now.Ok, "省略操作仍是取当前时间：" + now.Error);
        Check.Equal(4, now.Variables["text"].AsText().Length, "按格式输出当前时间");
        foreach (string key in new[] { "timestamp", "year", "month", "day", "hour", "minute", "second" })
            Check.True(now.Variables.ContainsKey(key), $"现在写出 {key}");
        Check.True(now.Variables["year"].AsNumber() >= 2000 && now.Variables["year"].AsNumber() <= 9999,
            "现在的 year 在合理范围");
        Check.True(now.Variables["month"].AsNumber() >= 1 && now.Variables["month"].AsNumber() <= 12,
            "现在的 month 在 1–12");
        Check.True(now.Variables["day"].AsNumber() >= 1 && now.Variables["day"].AsNumber() <= 31,
            "现在的 day 在 1–31");
        Check.True(now.Variables["hour"].AsNumber() >= 0 && now.Variables["hour"].AsNumber() <= 23,
            "现在的 hour 在 0–23");
        Check.True(now.Variables["minute"].AsNumber() >= 0 && now.Variables["minute"].AsNumber() <= 59,
            "现在的 minute 在 0–59");
        Check.True(now.Variables["second"].AsNumber() >= 0 && now.Variables["second"].AsNumber() <= 59,
            "现在的 second 在 0–59");
        foreach (string key in new[] { "year", "month", "day", "hour", "minute", "second" })
            Check.Equal(ValueKind.number, now.Variables[key].Kind, $"现在的 {key} 是数字类型");
    }

    /// <summary>假服务端：请求要带 Cookie，响应的 Set-Cookie 要收得出来。</summary>
    private static void RequestCookies()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string seen = "";

        var server = new Thread(() =>
        {
            try
            {
                using TcpClient client = listener.AcceptTcpClient();
                using NetworkStream stream = client.GetStream();
                var buffer = new byte[8192];
                var received = new StringBuilder();
                while (!received.ToString().Contains("\r\n\r\n"))
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                seen = received.ToString();
                byte[] reply = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nSet-Cookie: sid=abc; Path=/\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
                stream.Write(reply, 0, reply.Length);
                stream.Flush();
            }
            catch
            {
                // 断言会按 seen 为空报出来，这里不抛。
            }
        })
        { IsBackground = true };
        server.Start();

        try
        {
            ActionRunResult result = Run("web", ("operation", StepArg.FromText("request")),
                ("url", StepArg.FromText($"http://127.0.0.1:{port}/hello")),
                ("cookies", StepArg.FromText("a=1; b=2")));
            Check.True(result.Ok, "带 Cookie 的请求应成功：" + result.Error);
            Check.Contains(seen, "Cookie: a=1; b=2", "请求要带上内部 Cookie 串");

            Value cookies = result.Variables["setCookies"];
            Check.Equal(1, cookies.Items.Count, "收出一条 Set-Cookie");
            Check.Contains(cookies.Items[0].AsText(), "sid=abc", "Set-Cookie 原样收出来");
        }
        finally
        {
            server.Join(5000);
            listener.Stop();
        }
    }

    /// <summary>
    /// <c>text#translate</c>：请求体带配置里的模型与目标语言、回包解析成 <c>text</c>，
    /// 以及未配置 / 超长 / 非 2xx / 解析不出 / 超时各自的失败性质。
    /// </summary>
    /// <remarks>
    /// 端点用本机 <see cref="TcpListener"/> 起的假 OpenAI 兼容服务（照 <see cref="RequestCookies"/> 的写法：
    /// <c>HttpListener</c> 在非管理员进程上要 URL ACL，门禁不能依赖这一点）。
    /// 配置写进临时目录，不碰本机正在用的 <c>configs/settings.json</c>。
    /// </remarks>
    private static void TranslateUnitFacts()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "translate-" +
            Guid.NewGuid().ToString("N")[..8]);
        string configPath = Path.Combine(root, "LTools.json");
        string oldConfigPath = ConfigStore.ConfigPath;
        try
        {
            // ① 没配：precondition，提示去设置里配。
            ConfigStore.UsePathOnly("");
            ActionRunResult unconfigured = Run("text", ("operation", StepArg.FromText("translate")),
                ("text", StepArg.FromText("Hello")), ("target", StepArg.FromText("auto")));
            Check.False(unconfigured.Ok, "没配端点时不能假装成功");
            Check.Equal(ActionErrorKind.precondition, unconfigured.ErrorKind, "没配端点是 precondition");
            Check.Contains(unconfigured.Error ?? "", "设置", "没配端点的提示指向设置");
            Check.Contains(unconfigured.Error ?? "", "连接", "没配端点的提示指到「连接」分组");
            Check.Contains(unconfigured.Error ?? "", "翻译配置", "没配端点的提示指到「翻译配置」页");
            Check.NotContains(unconfigured.Error ?? "", "文字识别", "没配端点的提示不再指旧位置");

            // ② 配上临时配置（模型 / 密钥 / 目标语言都写进去，供请求体断言）。
            Directory.CreateDirectory(Path.Combine(root, "configs"));
            ConfigStore.UsePathOnly(configPath);
            void Configure(string endpoint, string target, int timeoutMs) =>
                SettingsStore.Modify(configPath, settings => settings.Translation = new TranslationFile
                {
                    Endpoint = endpoint,
                    Model = "ltools-test",
                    ApiKey = "sk-test",
                    Target = target,
                    Source = TranslationLanguages.Auto,
                    TimeoutMs = timeoutMs,
                });

            Configure("http://127.0.0.1:9/v1", "zh-CN", 5000);
            ActionRunResult tooLong = Run("text", ("operation", StepArg.FromText("translate")),
                ("text", StepArg.FromText(new string('长', TextModuleUnit.MaxChars + 1))),
                ("target", StepArg.FromText("auto")));
            Check.False(tooLong.Ok, "超过上限不静默截断");
            Check.Equal(ActionErrorKind.precondition, tooLong.ErrorKind, "超长是 precondition");
            Check.Contains(tooLong.Error ?? "", TextModuleUnit.MaxChars.ToString(), "超长的提示写明上限");

            // ③ 真发一次：请求体带模型与目标语言，回包解析成 text（多行按行对齐）。
            var endpoint = new FakeHttpEndpoint(request => HttpReply(200, "OK",
                TranslateReply(request.Contains("苹果", StringComparison.Ordinal)
                    ? "[\"Apple\"]"
                    : "[\"你好\",\"世界\"]")));
            try
            {
                Configure(endpoint.Url, "zh-CN", 5000);
                ActionRunResult ok = Run("text", ("operation", StepArg.FromText("translate")),
                    ("text", StepArg.FromText("Hello\r\nWorld")), ("target", StepArg.FromText("auto")));
                Check.True(ok.Ok, "假端点回了译文就该成功：" + ok.Error);
                Check.Equal("你好\n世界", ok.Variables["text"].AsText(), "两行逐行接回，用 \\n 连接");

                string body = endpoint.LastRequest;
                Check.Contains(body, "\"model\":\"ltools-test\"", "请求体带配置里的模型");
                Check.Contains(body, "简体中文", "请求体带设置里的目标语言");
                Check.Contains(body, "Bearer sk-test", "请求头带配置里的密钥");

                // 单元自己的 target 覆盖设置里的目标语言。
                Configure(endpoint.Url, "zh-CN", 5000);
                ActionRunResult english = Run("text", ("operation", StepArg.FromText("translate")),
                    ("text", StepArg.FromText("苹果")), ("target", StepArg.FromText("en")));
                Check.True(english.Ok, "指定目标语言也该成功：" + english.Error);
                Check.Contains(endpoint.LastRequest, "English", "target=en 时请求体的目标语言是 English");

                // ④ 非 2xx：失败，message 带状态码（不贴整段响应）。
                endpoint.Respond = _ => HttpReply(401, "Unauthorized",
                    "{\"error\":{\"message\":\"invalid api key\"}}");
                ActionRunResult denied = Run("text", ("operation", StepArg.FromText("translate")),
                    ("text", StepArg.FromText("Hello")), ("target", StepArg.FromText("auto")));
                Check.False(denied.Ok, "401 不假装成功");
                Check.Contains(denied.Error ?? "", "401", "失败原因带状态码");
                Check.False((denied.Error ?? "").Contains('\n'), "失败原因不贴整段响应");

                // ⑤ 回包解析不出译文：失败，提示指向 choices。
                endpoint.Respond = _ => HttpReply(200, "OK", "{\"choices\":[]}");
                ActionRunResult empty = Run("text", ("operation", StepArg.FromText("translate")),
                    ("text", StepArg.FromText("Hello")), ("target", StepArg.FromText("auto")));
                Check.False(empty.Ok, "没有正文时失败");
                Check.Contains(empty.Error ?? "", "choices[0]", "解析失败的提示说清缺什么");

                // ⑥ 超时：按配置里的超时（1 秒）报 timeout，不挂到门禁超时。
                endpoint.Hang = true;
                Configure(endpoint.Url, "zh-CN", 1000);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                ActionRunResult slow = Run("text", ("operation", StepArg.FromText("translate")),
                    ("text", StepArg.FromText("Hello")), ("target", StepArg.FromText("auto")));
                watch.Stop();
                Check.False(slow.Ok, "端点不回话时失败");
                Check.Equal(ActionErrorKind.timeout, slow.ErrorKind, "超时按 timeout 报");
                Check.Contains(slow.Error ?? "", "超时", "超时的提示写明超时");
                Check.True(watch.ElapsedMilliseconds < 15_000,
                    $"超时按配置的 1 秒报，不该拖成 {watch.ElapsedMilliseconds} ms");
            }
            finally
            {
                endpoint.Dispose();
            }
        }
        finally
        {
            ConfigStore.UsePathOnly(oldConfigPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 文件可能还被占用 */ }
        }
    }

    /// <summary>OpenAI 兼容回包：正文是一条 JSON 数组字符串（与真实端点同形状）。</summary>
    private static string TranslateReply(string arrayJson) =>
        "{\"id\":\"x\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":" +
        System.Text.Json.JsonSerializer.Serialize(arrayJson) + "}}]}";

    private static string HttpReply(int status, string reason, string body) =>
        $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\n" +
        $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>本机假端点：每个请求交给 <see cref="Respond"/>；<see cref="Hang"/> 时只收不回。</summary>
    private sealed class FakeHttpEndpoint : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly object _gate = new();
        private string _lastRequest = "";

        public FakeHttpEndpoint(Func<string, string> respond)
        {
            Respond = respond;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1";
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public string Url { get; }

        public Func<string, string> Respond { get; set; }

        /// <summary>只收不回：让客户端按自己的超时失败。</summary>
        public bool Hang { get; set; }

        public string LastRequest
        {
            get { lock (_gate) return _lastRequest; }
        }

        private void Loop()
        {
            while (!_stop.IsSet)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    return;
                }

                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    string request = ReadRequest(stream);
                    lock (_gate) _lastRequest = request;

                    if (Hang)
                    {
                        _stop.Wait(30_000);
                        return;
                    }

                    byte[] reply = Encoding.UTF8.GetBytes(Respond(request));
                    try
                    {
                        stream.Write(reply, 0, reply.Length);
                        stream.Flush();
                    }
                    catch
                    {
                        // 断言会按回包报出来
                    }
                }
            }
        }

        /// <summary>读到请求头结束 + Content-Length 指定的正文（够断言模型与语言即可）。</summary>
        private static string ReadRequest(NetworkStream stream)
        {
            var head = new StringBuilder();
            var buffer = new byte[4096];
            while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) return head.ToString();
                head.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }

            string text = head.ToString();
            int length = 0;
            foreach (string line in text.Split("\r\n"))
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line["Content-Length:".Length..].Trim(), out length);

            int bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var body = new StringBuilder(text[bodyStart..]);
            while (Encoding.UTF8.GetByteCount(body.ToString()) < length)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                body.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }

            return text[..bodyStart] + body;
        }

        public void Dispose()
        {
            _stop.Set();
            try { _listener.Stop(); } catch { /* 已经停了 */ }
            _thread.Join(3000);
            _stop.Dispose();
        }
    }

    /// <summary>临时目录造三个大小 / 修改时间都不同的文件，三种排序各断言一次。</summary>
    private static void FileListSorts()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "file-list-" +
            Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            // 名称顺序 a / b / c；大小 10 / 30 / 20；修改时间 a 最新、b 最旧、c 居中。
            Write(root, "a.txt", 10, new DateTime(2026, 12, 15, 10, 0, 0));
            Write(root, "b.txt", 30, new DateTime(2026, 12, 13, 10, 0, 0));
            Write(root, "c.txt", 20, new DateTime(2026, 12, 14, 10, 0, 0));

            ActionRunResult byName = Run("file", ("operation", StepArg.FromText("list")), ("path", StepArg.FromText(root)));
            Check.True(byName.Ok, "file#list 应成功：" + byName.Error);
            Check.Equal("a.txt,b.txt,c.txt", Names(byName), "默认按名称升序（与以前一致）");

            ActionRunResult bySize = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("sort", StepArg.FromText("size")));
            Check.Equal("a.txt,c.txt,b.txt", Names(bySize), "按大小升序");
            Check.Equal("10,20,30", string.Join(",", bySize.Variables["sizes"].Items
                .Select(value => value.AsNumber().ToString("0"))), "大小与列表同序");

            ActionRunResult bySizeDesc = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("sort", StepArg.FromText("size")),
                ("descending", StepArg.FromBool(true)));
            Check.Equal("b.txt,c.txt,a.txt", Names(bySizeDesc), "按大小降序");

            ActionRunResult byTime = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("sort", StepArg.FromText("time")));
            Check.Equal("b.txt,c.txt,a.txt", Names(byTime), "按修改时间升序");
            Check.Equal("2026-12-13 10:00:00", byTime.Variables["times"].Items[0].AsText(),
                "修改时间写成 yyyy-MM-dd HH:mm:ss");

            ActionRunResult byTimeDesc = Run("file", ("operation", StepArg.FromText("list")),
                ("path", StepArg.FromText(root)), ("sort", StepArg.FromText("time")),
                ("descending", StepArg.FromBool(true)));
            Check.Equal("a.txt,c.txt,b.txt", Names(byTimeDesc), "按修改时间降序");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件可能还被占用 */ }
        }
    }

    /// <summary>文件 / 目录 / 不存在的路径各断言一次；只读属性设上后能读回。</summary>
    private static void FileInfoFacts()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "file-info-" +
            Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "known.txt");
        try
        {
            File.WriteAllText(file, new string('x', 11));
            File.SetLastWriteTime(file, new DateTime(2026, 12, 13, 10, 0, 0));

            ActionRunResult info = Run("file", ("operation", StepArg.FromText("info")), ("path", StepArg.FromText(file)));
            Check.True(info.Ok, "file#info 文件应成功：" + info.Error);
            Check.True(info.Variables["exists"].AsBool(), "file#info 存在的文件 exists=true");
            Check.False(info.Variables["isFolder"].AsBool(), "file#info 文件 isDirectory=false");
            Check.Equal(11d, info.Variables["size"].AsNumber(), "file#info 大小（字节）");
            Check.Equal("2026-12-13 10:00:00", info.Variables["modified"].AsText(),
                "file#info 修改时间与仓库口径一致");
            Check.True(info.Variables["created"].AsText().Length > 0 &&
                       info.Variables["accessed"].AsText().Length > 0, "file#info 创建 / 访问时间非空");

            File.SetAttributes(file, FileAttributes.ReadOnly);
            ActionRunResult readOnly = Run("file", ("operation", StepArg.FromText("info")), ("path", StepArg.FromText(file)));
            Check.True(readOnly.Ok && readOnly.Variables["readOnly"].AsBool(),
                "file#info 只读属性读回 true：" + readOnly.Error);

            ActionRunResult folder = Run("file", ("operation", StepArg.FromText("info")), ("path", StepArg.FromText(root)));
            Check.True(folder.Ok && folder.Variables["exists"].AsBool() &&
                       folder.Variables["isFolder"].AsBool(), "file#info 目录 isDirectory=true");
            Check.Equal(0d, folder.Variables["size"].AsNumber(), "file#info 目录大小给 0");

            string missing = Path.Combine(root, "no-such.txt");
            ActionRunResult none = Run("file", ("operation", StepArg.FromText("info")), ("path", StepArg.FromText(missing)));
            Check.True(none.Ok, "file#info 路径不存在不是失败：" + none.Error);
            Check.False(none.Variables["exists"].AsBool(), "file#info 不存在 exists=false");
            Check.False(none.Variables["isFolder"].AsBool(), "file#info 不存在 isDirectory=false");
            Check.Equal(0d, none.Variables["size"].AsNumber(), "file#info 不存在 size=0");
            Check.Equal("", none.Variables["modified"].AsText(), "file#info 不存在 modified 为空串");
            Check.Note("file#info：文件 / 目录 / 不存在 / 只读 四种断言");
        }
        finally
        {
            try
            {
                if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(root, recursive: true);
            }
            catch { /* 临时目录 */ }
        }
    }

    /// <summary>三个文本文件（含子目录）+ 一个二进制；断言命中行、跳过、忽略大小写与截断。</summary>
    private static void ContentSearch()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "file-search-" +
            Guid.NewGuid().ToString("N")[..8]);
        string sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "alpha\nneedle here\nomega",
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "b.txt"), "nothing to see", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(sub, "c.txt"), "x\nneedle deep", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "d.md"), "needle in markdown", new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(root, "binary.txt"),
                new byte[] { (byte)'n', (byte)'e', (byte)'e', (byte)'d', (byte)'l', (byte)'e', 0, 1, 2 });

            ActionRunResult found = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("needle")));
            Check.True(found.Ok, "file#search 应成功：" + found.Error);
            Check.Equal(3d, found.Variables["count"].AsNumber(), "递归默认开：a.txt / 子目录 c.txt / d.md 三条命中");
            Check.Equal(1d, found.Variables["skipped"].AsNumber(), "含 NUL 的二进制计入 skipped");
            Check.False(found.Variables["truncated"].AsBool(), "没触顶时 truncated=false");

            IReadOnlyList<Value> hits = found.Variables["list"].AsList();
            Check.Equal(3, hits.Count, "命中列表条数");
            if (hits.Count >= 2)
            {
                Value first = hits.First(item => Path.GetFileName(item.Members["file"].AsText()) == "a.txt");
                Check.Equal(2d, first.Members["line"].AsNumber(), "a.txt 的命中行号是 2");
                Check.Equal("needle here", first.Members["text"].AsText(), "命中行内容原样");
                Value nested = hits.First(item => Path.GetFileName(item.Members["file"].AsText()) == "c.txt");
                Check.Equal(2d, nested.Members["line"].AsNumber(), "子目录 c.txt 也被搜到，行号 2");
            }

            ActionRunResult glob = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("needle")),
                ("glob", StepArg.FromText("*.md")));
            Check.Equal(1d, glob.Variables["count"].AsNumber(), "glob 只搜 *.md");

            ActionRunResult upper = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("NEEDLE")),
                ("ignoreCase", StepArg.FromBool(true)));
            Check.Equal(3d, upper.Variables["count"].AsNumber(), "ignoreCase=true 命中同样 3 条");

            ActionRunResult limited = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("needle")),
                ("maxResults", StepArg.FromNumber(1)));
            Check.Equal(1d, limited.Variables["count"].AsNumber(), "maxResults=1 只回 1 条");
            Check.True(limited.Variables["truncated"].AsBool(), "触顶时 truncated=true");

            ActionRunResult none = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(root)), ("pattern", StepArg.FromText("absent")));
            Check.True(none.Ok && none.Variables["count"].AsNumber() == 0, "搜不到是空列表，不是失败");

            ActionRunResult missing = Run("file", ("operation", StepArg.FromText("search")),
                ("path", StepArg.FromText(Path.Combine(root, "no-such"))), ("pattern", StepArg.FromText("x")));
            Check.False(missing.Ok, "目录不存在应失败");
            Check.Equal(ActionErrorKind.notFound, missing.ErrorKind, "目录不存在是 notFound");
            Check.Note("file#search：行号 / 行内容 / 子目录 / glob / 忽略大小写 / 截断 / 二进制跳过");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>#FF8800 ↔ rgb ↔ hsl 往返；8 位透明通道与非法写法。</summary>
    private static void ColorConversion()
    {
        ActionRunResult hex = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("#FF8800")));
        Check.True(hex.Ok, "data#colorConvert 应成功：" + hex.Error);
        Check.Equal("#FF8800", hex.Variables["hex"].AsText(), "hex 统一成 #RRGGBB");
        Check.Equal(255d, hex.Variables["r"].AsNumber(), "r");
        Check.Equal(136d, hex.Variables["g"].AsNumber(), "g");
        Check.Equal(0d, hex.Variables["b"].AsNumber(), "b");
        Check.Equal(32d, hex.Variables["h"].AsNumber(), "h（度）");
        Check.Equal(100d, hex.Variables["s"].AsNumber(), "s（%）");
        Check.Equal(50d, hex.Variables["l"].AsNumber(), "l（%）");
        Check.Equal(255d, hex.Variables["alpha"].AsNumber(), "不带透明通道时 alpha=255");

        var (r, g, b) = FromHsl(hex.Variables["h"].AsNumber(), hex.Variables["s"].AsNumber(),
            hex.Variables["l"].AsNumber());
        Check.True(Math.Abs(r - 255) <= 1 && Math.Abs(g - 136) <= 1 && Math.Abs(b - 0) <= 1,
            $"HSL 转回 RGB 允许 ±1（{r},{g},{b}）");

        ActionRunResult rgb = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("rgb(255, 136, 0)")));
        Check.True(rgb.Ok && rgb.Variables["hex"].AsText() == "#FF8800", "rgb() 写法同一结果");

        ActionRunResult alpha = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("#FF880080")));
        Check.Equal("#FF8800", alpha.Variables["hex"].AsText(), "8 位 hex 的 RGB 部分");
        Check.Equal(128d, alpha.Variables["alpha"].AsNumber(), "8 位 hex 的 alpha=128");

        ActionRunResult bare = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("FF8800")));
        Check.Equal("#FF8800", bare.Variables["hex"].AsText(), "不带 # 也能读");

        ActionRunResult bad = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("#GG0000")));
        Check.False(bad.Ok, "非法颜色应失败");
        Check.Equal(ActionErrorKind.precondition, bad.ErrorKind, "非法颜色是 precondition");

        ActionRunResult badChannel = Run("data", ("operation", StepArg.FromText("colorConvert")), ("color", StepArg.FromText("rgb(300,0,0)")));
        Check.False(badChannel.Ok, "rgb 通道越界应失败");
        Check.Equal(ActionErrorKind.precondition, badChannel.ErrorKind, "通道越界是 precondition");
        Check.Note("data#colorConvert：#FF8800 / rgb() / 8 位 alpha / HSL 往返 / 非法写法");
    }

    /// <summary>测试侧的最小 HSL → RGB（只用来验证单元输出的 h / s / l 能还原）。</summary>
    /// <summary>
    /// 进度窗：mode 只认三取值、百分比按 0–100 收边；宿主没连上时回退成 shown=false（不抛、不自己开窗）。
    /// </summary>
    private static void ProgressUnitFacts()
    {
        Check.Equal("show", ProgressUnit.NormalizeMode(""), "省略 mode = show");
        Check.Equal("update", ProgressUnit.NormalizeMode(" UPDATE "), "mode 大小写 / 空白不敏感");
        Check.Equal("close", ProgressUnit.NormalizeMode("close"), "mode 三取值之一");
        bool invalid = false;
        try { ProgressUnit.NormalizeMode("cancel"); }
        catch (ActionException ex) { invalid = ex.Kind == ActionErrorKind.precondition; }
        Check.True(invalid, "未知 mode 应报 precondition");

        Check.Equal(0d, ProgressUnit.ClampPercent(-5), "value < 0 收到 0");
        Check.Equal(100d, ProgressUnit.ClampPercent(180), "value > 100 收到 100");
        Check.Equal(42.5d, ProgressUnit.ClampPercent(42.5), "范围内的值原样");
        Check.Equal(0d, ProgressUnit.ClampPercent(double.NaN), "非有限数当 0");

        UnitSpec spec = StepRegistry.Default.Get("ui.progress").Spec;
        Check.False(spec.RequiresHuman, "进度窗不需要人操作");
        Check.True(spec.Inputs.Single(input => input.Key == "mode").Options is { Count: 3 } modes &&
                   modes.Contains("show") && modes.Contains("update") && modes.Contains("close"),
            "mode 应恰好是 show / update / close");
        Check.Equal("shown", spec.Outputs.Single().Key, "输出只有 shown");

        // 没有宿主（自测进程不启动链路）：三种 mode 都照常返回 shown=false，不失败。
        foreach (string mode in new[] { "show", "update", "close" })
        {
            ActionRunResult result = Run("ui.progress",
                ("mode", StepArg.FromText(mode)), ("value", StepArg.FromNumber(30)),
                ("key", StepArg.FromText("selftest")));
            Check.True(result.Ok, $"宿主不可用时 {mode} 不应失败：" + result.Error);
            Check.False(result.Variables["shown"].AsBool(), $"宿主不可用时 {mode} 的 shown=false");
        }

        ActionRunResult bad = Run("ui.progress", ("mode", StepArg.FromText("cancel")));
        Check.False(bad.Ok, "未知 mode 应失败");
        Check.Equal(ActionErrorKind.precondition, bad.ErrorKind, "未知 mode 是 precondition");
    }

    private static (int R, int G, int B) FromHsl(double h, double s, double l)
    {
        double hue = ((h % 360) + 360) % 360 / 360;
        double saturation = s / 100, lightness = l / 100;
        double q = lightness < 0.5
            ? lightness * (1 + saturation)
            : lightness + saturation - lightness * saturation;
        double p = 2 * lightness - q;

        double Channel(double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        return ((int)Math.Round(Channel(hue + 1.0 / 3) * 255),
            (int)Math.Round(Channel(hue) * 255),
            (int)Math.Round(Channel(hue - 1.0 / 3) * 255));
    }

    /// <summary>
    /// <c>system#registryRead</c>：读本机必有的 ProductName、临时键的五种类型、默认值、缺值 / 缺键的 notFound。
    /// <c>keyboard#keyState</c>：未按下是 false，按住期间是 true（结束时一定抬起）。
    /// </summary>
    /// <remarks>
    /// 临时键建在 <c>HKCU\Software\LToolsSelftest</c>，跑完删掉；不碰用户数据根。
    /// 注册表读取本身是只读的，写临时键只是为了让五种类型都有真值可读。
    /// </remarks>
    private static void RegistryAndKeyState()
    {
        const string tempKey = @"Software\LToolsSelftest";
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(tempKey, writable: true))
            {
                key.SetValue("Dword", 42, RegistryValueKind.DWord);
                key.SetValue("Qword", 5_000_000_000L, RegistryValueKind.QWord);
                key.SetValue("Expand", @"%SystemRoot%\notepad.exe", RegistryValueKind.ExpandString);
                key.SetValue("Multi", new[] { "甲", "乙" }, RegistryValueKind.MultiString);
                key.SetValue("Binary", new byte[] { 0x01, 0xAB, 0xFF }, RegistryValueKind.Binary);
                key.SetValue("", "默认值", RegistryValueKind.String);
            }

            ActionRunResult product = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKLM")),
                ("path", StepArg.FromText(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")),
                ("name", StepArg.FromText("ProductName")));
            Check.True(product.Ok, "读 HKLM 的 ProductName 应成功：" + product.Error);
            Check.True(product.Ok && product.Variables["value"].AsText().Trim().Length > 0,
                "ProductName 应非空（实际「" + product.Variables["value"].AsText() + "」）");
            Check.Equal("string", product.Variables["kind"].AsText(), "ProductName 的类型是 string");

            ActionRunResult dword = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("Dword")));
            Check.True(dword.Ok, "读临时键的 DWORD 应成功：" + dword.Error);
            Check.Equal("42", dword.Variables["value"].AsText(), "DWORD 写十进制");
            Check.Equal("dword", dword.Variables["kind"].AsText(), "DWORD 类型名");

            ActionRunResult qword = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("Qword")), ("view", StepArg.FromText("64")));
            Check.True(qword.Ok, "读临时键的 QWORD 应成功：" + qword.Error);
            Check.Equal("5000000000", qword.Variables["value"].AsText(), "QWORD 写十进制");
            Check.Equal("qword", qword.Variables["kind"].AsText(), "QWORD 类型名");

            ActionRunResult expand = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("Expand")));
            Check.True(expand.Ok, "读临时键的可扩展字符串应成功：" + expand.Error);
            Check.Equal("expand", expand.Variables["kind"].AsText(), "可扩展字符串类型名");
            Check.Equal(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\notepad.exe"),
                expand.Variables["value"].AsText(), "expand 给展开后的文本");

            ActionRunResult multi = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("Multi")));
            Check.Equal("甲\n乙", multi.Variables["value"].AsText(), "多字符串按行用 \\n 连接");
            Check.Equal("multi", multi.Variables["kind"].AsText(), "多字符串类型名");

            ActionRunResult binary = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("Binary")));
            Check.Equal("01ABFF", binary.Variables["value"].AsText(), "二进制写连续大写十六进制");
            Check.Equal("binary", binary.Variables["kind"].AsText(), "二进制类型名");

            ActionRunResult fallback = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)));
            Check.True(fallback.Ok, "值名留空应读默认值：" + fallback.Error);
            Check.Equal("默认值", fallback.Variables["value"].AsText(), "默认值原样");

            ActionRunResult missingValue = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey)),
                ("name", StepArg.FromText("NoSuchValue")));
            Check.False(missingValue.Ok, "值不存在应失败");
            Check.Equal(ActionErrorKind.notFound, missingValue.ErrorKind, "值不存在是 notFound");

            ActionRunResult missingKey = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKCU")), ("path", StepArg.FromText(tempKey + @"\NoSuchKey")),
                ("name", StepArg.FromText("Dword")));
            Check.False(missingKey.Ok, "键不存在应失败");
            Check.Equal(ActionErrorKind.notFound, missingKey.ErrorKind, "键不存在是 notFound");

            ActionRunResult badHive = RunOp("system", "registryRead",
                ("hive", StepArg.FromText("HKXX")), ("path", StepArg.FromText(tempKey)));
            Check.Equal(ActionErrorKind.precondition, badHive.ErrorKind, "根键写错是 precondition");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(tempKey, throwOnMissingSubKey: false); }
            catch { /* 清理失败不改变断言结果 */ }
        }

        // —— keyboard#keyState：F23 在普通键盘上不会被物理按住，按下 / 抬起都由这里控制 ——
        ActionRunResult up = Run("keyboard", ("operation", StepArg.FromText("keyState")),
            ("key", StepArg.FromText("f23")));
        Check.True(up.Ok, "查未按下的 F23 应成功：" + up.Error);
        Check.False(up.Variables["down"].AsBool(), "未按下时 down=false");

        bool held = false;
        try
        {
            ActionRunResult down = Run("keyboard", ("operation", StepArg.FromText("keyDown")),
                ("key", StepArg.FromText("f23")));
            Check.True(down.Ok, "按下 F23 应成功：" + down.Error);
            held = down.Ok;
            Thread.Sleep(30);

            ActionRunResult state = Run("keyboard", ("operation", StepArg.FromText("keyState")),
                ("key", StepArg.FromText("f23")));
            Check.True(state.Ok, "按住期间查 F23 应成功：" + state.Error);
            Check.True(state.Variables["down"].AsBool(), "按住期间 down=true");
        }
        finally
        {
            if (held)
            {
                ActionRunResult release = Run("keyboard", ("operation", StepArg.FromText("keyUp")),
                    ("key", StepArg.FromText("f23")));
                Check.True(release.Ok, "抬起 F23 应成功：" + release.Error);
            }
        }

        ActionRunResult after = Run("keyboard", ("operation", StepArg.FromText("keyState")),
            ("key", StepArg.FromText("f23")));
        Check.False(after.Variables["down"].AsBool(), "抬起之后 down=false（不残留按键）");

        ActionRunResult unknown = Run("keyboard", ("operation", StepArg.FromText("keyState")),
            ("key", StepArg.FromText("no-such-key")));
        Check.Equal(ActionErrorKind.precondition, unknown.ErrorKind, "未知按键是 precondition");

        Check.Note("system#registryRead：HKLM ProductName / 临时键 dword·qword·expand·multi·binary / 默认值 / " +
                   "缺值·缺键 notFound；keyboard#keyState：F23 未按下 false、按住 true、抬起后 false");
    }

    private static void Write(string folder, string name, int bytes, DateTime modified)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, new string('x', bytes));
        File.SetLastWriteTime(path, modified);
    }

    private static string Names(ActionRunResult result) =>
        string.Join(",", result.Variables["list"].Items
            .Select(value => Path.GetFileName(value.AsText())));

    private static ActionRunResult RunOp(string key, string operation, params (string Key, StepArg Value)[] args)
    {
        var all = new (string Key, StepArg Value)[args.Length + 1];
        all[0] = ("operation", StepArg.FromText(operation));
        Array.Copy(args, 0, all, 1, args.Length);
        return Run(key, all);
    }

    private static ActionRunResult Run(string key, params (string Key, StepArg Value)[] args)
    {        IStepUnit unit = StepRegistry.Default.Get(key);
        var step = Step.Of(key);
        foreach (var (argKey, value) in args) step.In[argKey] = value;
        foreach (OutputSpec output in unit.Spec.Outputs)
            step.Out[output.Key] = output.Key;

        var program = new ActionProgram { Name = key };
        program.Steps.Add(step);
        return new ActionEngine(TestRegistry.Create(unit)).Run(program);
    }
}
