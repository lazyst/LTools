using System;
using System.IO;
using System.Linq;
using LTools.Core.Actions;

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
    }

    private static void PureUnits()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "units");
        Directory.CreateDirectory(root);
        string textFile = Path.Combine(root, "input.txt");
        File.WriteAllText(textFile, "hello");
        string writeFile = Path.Combine(root, "write.txt");
        if (File.Exists(writeFile)) File.Delete(writeFile);

        ActionRunResult cursor = Run("input.cursor");
        Check.True(cursor.Ok, "input.cursor 应能读光标：" + cursor.Error);

        ActionRunResult waitKey = Run("input.waitKey",
            ("keys", StepArg.FromText("a")), ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(waitKey.Ok, "input.waitKey 超时不该失败：" + waitKey.Error);
        Check.False(waitKey.Variables["found"].AsBool(), "input.waitKey 没按到 found=false");

        ActionRunResult json = Run("data.json",
            ("text", StepArg.FromText("{\"a\":{\"b\":2}}")), ("path", StepArg.FromText("a.b")));
        Check.True(json.Ok, "data.json 应成功：" + json.Error);
        Check.Equal(2d, json.Variables["value"].AsNumber(), "data.json 取值");

        ActionRunResult random = Run("data.random",
            ("operation", StepArg.FromText("number")), ("min", StepArg.FromNumber(1)),
            ("max", StepArg.FromNumber(2)));
        Check.True(random.Ok, "data.random 应成功：" + random.Error);

        ActionRunResult time = Run("data.time", ("format", StepArg.FromText("yyyy")));
        Check.True(time.Ok, "data.time 应成功：" + time.Error);
        Check.True(time.Variables["text"].AsText().Length == 4, "data.time 按格式输出");

        ActionRunResult state = Run("state.get", ("key", StepArg.FromText("selftest.missing." + Guid.NewGuid().ToString("N"))));
        Check.True(state.Ok, "state.get 没命中不该失败：" + state.Error);
        Check.False(state.Variables["found"].AsBool(), "state.get 没命中 found=false");

        ActionRunResult clear = Run("clipboard.clear");
        Check.True(clear.Ok, "clipboard.clear 应成功：" + clear.Error);

        // clipboard.history 在自测进程里读系统剪贴板历史会卡住（宿主 / 资源管理器负责），
        // 交给 tests/ 的真窗口冒烟；这里不跑它，避免把门禁拖死。

        ActionRunResult exists = Run("file.exists", ("path", StepArg.FromText(textFile)));
        Check.True(exists.Ok, "file.exists 应成功：" + exists.Error);
        Check.True(exists.Variables["exists"].AsBool(), "file.exists 命中");

        ActionRunResult explorer = Run("file.explorerPath");
        Check.True(explorer.Ok, "file.explorerPath 应成功（没开资源管理器 = found false）：" + explorer.Error);

        ActionRunResult folder = Run("file.folderPath", ("folder", StepArg.FromText("temp")));
        Check.True(folder.Ok, "file.folderPath 应成功：" + folder.Error);
        Check.True(folder.Variables["path"].AsText().Length > 0, "file.folderPath 有路径");

        ActionRunResult hash = Run("file.hash",
            ("path", StepArg.FromText(textFile)), ("algorithm", StepArg.FromText("sha256")));
        Check.True(hash.Ok, "file.hash 应成功：" + hash.Error);
        Check.True(hash.Variables["hash"].AsText().Length == 64, "file.hash 输出 sha256");

        ActionRunResult temp = Run("file.tempPath", ("ext", StepArg.FromText(".txt")));
        Check.True(temp.Ok, "file.tempPath 应成功：" + temp.Error);
        Check.True(temp.Variables["path"].AsText().EndsWith(".txt", StringComparison.OrdinalIgnoreCase),
            "file.tempPath 扩展名");

        ActionRunResult write = Run("file.write",
            ("path", StepArg.FromText(writeFile)), ("text", StepArg.FromText("written")));
        Check.True(write.Ok, "file.write 应成功：" + write.Error);
        Check.Equal("written", File.ReadAllText(writeFile), "file.write 落盘");
        File.Delete(writeFile);

        ActionRunResult parts = Run("path.parts",
            ("operation", StepArg.FromText("parse")), ("path", StepArg.FromText(textFile)));
        Check.True(parts.Ok, "path.parts 应成功：" + parts.Error);
        Check.Equal("input", parts.Variables["stem"].AsText(), "path.parts 去扩展名");

        ActionRunResult initials = Run("text.initials",
            ("text", StepArg.FromText("中华人民共和国")));
        Check.True(initials.Ok, "text.initials 应成功：" + initials.Error);
        Check.Equal("zhrmghg", initials.Variables["initials"].AsText(), "text.initials 取汉字拼音首字母");
        Check.Equal("jsq", Run("text.initials", ("text", StepArg.FromText("计算器")))
            .Variables["initials"].AsText(), "text.initials：计算器 → jsq");
        Check.Equal("dkChrome2", Run("text.initials", ("text", StepArg.FromText("打开 Chrome 2!")))
            .Variables["initials"].AsText(), "text.initials：ASCII 与数字原样保留、标点丢弃");

        ActionRunResult dict = Run("data.dict",
            ("text", StepArg.FromText("a=1\nname=表\nlink=x=y\n\n")));
        Check.True(dict.Ok, "data.dict 应成功：" + dict.Error);
        Value built = dict.Variables["value"];
        Check.Equal(ValueKind.@object, built.Kind, "data.dict 输出对象");
        Check.Equal("x=y", built.Members["link"].AsText(), "data.dict 值可以含 =");
        Check.Equal(3d, dict.Variables["count"].AsNumber(), "data.dict 计数去重");
        ActionRunResult encoded = Run("data.jsonEncode", ("value", StepArg.FromValue(built)));
        Check.Equal("{\"a\":\"1\",\"name\":\"表\",\"link\":\"x=y\"}", encoded.Variables["text"].AsText(),
            "data.dict 建出的对象能 JSON 序列化");

        ActionRunResult sound = Run("system.playSound",
            ("sound", StepArg.FromText(Path.Combine(root, "missing.wav"))));
        Check.False(sound.Ok, "system.playSound 文件不存在应失败");
        Check.Equal(ActionErrorKind.notFound, sound.ErrorKind, "system.playSound 文件不存在是 notFound");

        ActionRunResult capture = Run("screen.captureWindow",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.False(capture.Ok, "screen.captureWindow 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, capture.ErrorKind, "screen.captureWindow 找不到窗口是 notFound");

        ActionRunResult topmost = Run("window.topmost",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.False(topmost.Ok, "window.topmost 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, topmost.ErrorKind, "window.topmost 找不到窗口是 notFound");

        ActionRunResult find = Run("window.find", ("title", StepArg.FromText("绝对不存在的窗口-自测")));
        Check.True(find.Ok, "window.find 没命中不该失败：" + find.Error);
        Check.False(find.Variables["found"].AsBool(), "window.find 没命中 found=false");

        ActionRunResult foreground = Run("window.foreground");
        Check.True(foreground.Ok, "window.foreground 应成功：" + foreground.Error);

        ActionRunResult message = Run("window.message",
            ("title", StepArg.FromText("绝对不存在的窗口-自测")), ("operation", StepArg.FromText("send")));
        Check.False(message.Ok, "window.message 找不到窗口应失败");
        Check.Equal(ActionErrorKind.notFound, message.ErrorKind, "window.message 失败性质是 notFound");

        ActionRunResult pixel = Run("screen.pixel", ("x", StepArg.FromNumber(0)), ("y", StepArg.FromNumber(0)));
        Check.True(pixel.Ok || pixel.ErrorKind == ActionErrorKind.precondition,
            "screen.pixel 要么取到颜色、要么明确前置条件：" + pixel.Error);

        ActionRunResult change = Run("screen.waitChange",
            ("region", StepArg.FromText("rect")), ("rect", StepArg.FromText("0,0,2,2")),
            ("timeoutMs", StepArg.FromNumber(1)), ("intervalMs", StepArg.FromNumber(1)));
        Check.True(change.Ok || change.ErrorKind == ActionErrorKind.precondition,
            "screen.waitChange 超时不该失败：" + change.Error);

        string backup = Path.Combine(root, "unit-backup.ltbak");
        if (File.Exists(backup)) File.Delete(backup);
        ActionRunResult backupNow = Run("ltools.backupNow",
            ("path", StepArg.FromText(backup)), ("includeResources", StepArg.FromBool(false)),
            ("includeNotes", StepArg.FromBool(false)), ("overwrite", StepArg.FromBool(true)));
        Check.True(backupNow.Ok, "ltools.backupNow 应能备份到临时目录：" + backupNow.Error);
        Check.True(File.Exists(backup), "ltools.backupNow 应生成文件");
        if (File.Exists(backup)) File.Delete(backup);

        ActionRunResult select = Run("ui.select",
            ("options", StepArg.FromValue(Value.FromList([Value.FromText("a"), Value.FromText("b")]))),
            ("timeoutMs", StepArg.FromNumber(1)));
        Check.True(select.Ok, "ui.select 超时不该失败：" + select.Error);
        Check.False(select.Variables["found"].AsBool(), "ui.select 没作答 found=false");

        ActionRunResult print = Run("image.print",
            ("images", StepArg.FromValue(Value.FromList([Value.FromText(textFile)]))),
            ("printer", StepArg.FromText("绝对不存在的打印机-自测")));
        Check.False(print.Ok, "image.print 找不到打印机应失败");
        Check.Equal(ActionErrorKind.precondition, print.ErrorKind, "image.print 打印机不存在是 precondition");

        Check.Note("B3 已真实执行：input.cursor / input.waitKey / data.json / data.random / data.time / " +
                   "state.get / clipboard.clear / file.exists / file.explorerPath / " +
                   "file.folderPath / file.hash / file.tempPath / file.write / path.parts / " +
                   "text.initials / data.dict / system.playSound（缺文件）/ screen.captureWindow / " +
                   "window.topmost / window.find / " +
                   "window.foreground / window.message / screen.pixel / screen.waitChange / " +
                   "ltools.backupNow / ui.select / image.print（无效打印机 → precondition）；" +
                   "clipboard.history / screen.pickPoint 需要真剪贴板历史 / 覆盖层，未在门禁执行；" +
                   "screen.info 与真窗口的截图 / 置顶在 tests/WindowScreenSmoke 验证");
    }

    private static void HostUnits()
    {
        var cases = new (string Key, (string Key, StepArg Value)[] Args)[]
        {
            ("ltools.noteList", new[] { ("keyword", StepArg.FromText("")) }),
            ("ltools.noteGet", new[] { ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.noteRead", new[] { ("filter", StepArg.FromText("")) }),
            ("ltools.noteOpen", new[] { ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.noteMove", new[] { ("target", StepArg.FromText("自测不存在")), ("category", StepArg.FromText("收件箱")) }),
            ("ltools.noteReplace", new[] { ("target", StepArg.FromText("自测不存在")), ("body", StepArg.FromText("x")) }),
            ("ltools.noteDelete", new[] { ("target", StepArg.FromText("自测不存在")) }),
            ("ltools.noteWrite", new[]
            {
                ("mode", StepArg.FromText("append")), ("target", StepArg.FromText("自测不存在")),
                ("body", StepArg.FromText("自测")),
            }),
            ("ltools.panelOpen", Array.Empty<(string, StepArg)>()),
            ("ltools.panelClose", Array.Empty<(string, StepArg)>()),
            ("ltools.stashList", Array.Empty<(string, StepArg)>()),
            ("ltools.shareStatus", Array.Empty<(string, StepArg)>()),
            ("ltools.shareToggle", new[] { ("mode", StepArg.FromText("on")) }),
            ("ltools.shareSendFiles", new[]
            {
                ("paths", StepArg.FromValue(Value.FromList([Value.FromText("C:\\nonexistent.txt")]))),
            }),
            ("ltools.shareSendText", new[] { ("text", StepArg.FromText("自测")) }),
            ("ltools.shareList", Array.Empty<(string, StepArg)>()),
            ("ltools.shareRemove", new[]
            {
                ("side", StepArg.FromText("outgoing")), ("id", StepArg.FromText("missing")),
            }),
            ("ltools.shareWaitIncoming", new[]
            {
                ("timeoutMs", StepArg.FromNumber(1)), ("intervalMs", StepArg.FromNumber(1)),
            }),
            ("ltools.shareConfigure", new[] { ("inbound", StepArg.FromText("confirm")) }),
        };

        foreach (var (key, args) in cases)
        {
            ActionRunResult result = Run(key, args);
            switch (key)
            {
                case "ltools.noteList":
                case "ltools.noteGet":
                case "ltools.noteRead":
                    Check.True(result.Ok, $"{key} 读本地速记应成功：{result.Error}");
                    continue;
                case "ltools.noteMove":
                case "ltools.noteReplace":
                case "ltools.noteDelete":
                case "ltools.noteWrite":
                    Check.False(result.Ok, $"{key} 目标不存在应失败");
                    Check.Equal(ActionErrorKind.notFound, result.ErrorKind,
                        $"{key} 目标不存在应是 notFound（实际 {result.ErrorKind}）：{result.Error}");
                    continue;
                case "ltools.panelOpen":
                case "ltools.panelClose":
                case "ltools.stashList":
                    // 宿主没连上时这几个是「no-op 成功」（面板本来就没开 / 暂存区为空），
                    // 不是错误；真实宿主下的行为由 tests/PanelHostSmoke / StashAdoptSmoke 覆盖。
                    Check.True(result.Ok || result.ErrorKind == ActionErrorKind.precondition,
                        $"{key} 应成功或明确 precondition：{result.Error}");
                    continue;
                default:
                    Check.True(!result.Ok, $"{key} 在没有界面宿主时应失败");
                    Check.Equal(ActionErrorKind.precondition, result.ErrorKind,
                        $"{key} 的失败性质应是 precondition（实际 {result.ErrorKind}）：{result.Error}");
                    continue;
            }
        }

        Check.Note("B3 宿主单元已真实执行（无宿主 → precondition）：" +
                   string.Join(" / ", cases.Select(c => c.Key)));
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
