using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;
using LTools.Core.Actions;
using LTools.Features.Units.Files;
using LTools.Native;

namespace LTools.Features.Units.Clipboard;

/// <summary>
/// 剪贴板模块（单段模块名 <c>clipboard</c>）：文字 / 图片 / 文件列表 / 历史记录 / 清空 / 等待变化。
/// </summary>
public sealed class ClipboardModuleUnit : IStepUnit
{
    private static readonly string[] Formats = { "text", "html", "rtf" };

    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound,
    };

    private static readonly ActionErrorKind[] WaitFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.timeout, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"clipboard\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs, UnitKind kind,
        string description, ActionErrorKind[]? failures = null, bool probe = false,
        string[]? keywords = null, string? example = null) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false,
        failures ?? BasicFailures, probe, keywords ?? new[] { label }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "clipboard",
        Name = "剪贴板",
        Category = "键鼠与输入",
        Icon = "clipboard",
        Description = "读写剪贴板文字 / 图片 / 文件列表，管理 Windows 剪贴板历史，清空剪贴板与等待剪贴板变化",
        Kind = UnitKind.action,
        DefaultOperation = "readText",
        Operations = new[]
        {
            Op("readText", "读剪贴板文字", new[] { "format" }, new[] { "text", "ok", "value" },
                UnitKind.action, "读取剪贴板文字（纯文本 / HTML / RTF）；读不到不是错误，看 ok",
                keywords: new[] { "读剪贴板", "剪贴板文字", "clipboard text" },
                example: Ex("readText")),
            Op("writeText", "写剪贴板文字", new[] { "format", "text" }, new[] { "text", "ok", "value" },
                UnitKind.action, "把文本写进剪贴板（纯文本 / HTML / RTF）",
                keywords: new[] { "写剪贴板", "复制文本", "clipboard write" },
                example: Ex("writeText", ("text", "\"结果：hello\""))),
            Op("readImage", "读剪贴板图片", Array.Empty<string>(), new[] { "path", "width", "height", "found" },
                UnitKind.action, "把剪贴板里的图片存成 png，输出文件路径与尺寸",
                keywords: new[] { "剪贴板图片", "clipboard image", "图片进剪贴板" },
                example: Ex("readImage")),
            Op("writeImage", "写剪贴板图片", new[] { "path" }, new[] { "path", "width", "height", "found" },
                UnitKind.action, "把 png 图片文件放进剪贴板",
                keywords: new[] { "写剪贴板图片", "clipboard image" },
                example: Ex("writeImage", ("path", "\"files/pic.png\""))),
            Op("readFiles", "读剪贴板文件", Array.Empty<string>(),
                new[] { "list", "count", "first", "names", "text", "cut", "found" },
                UnitKind.action, "读取剪贴板里复制的文件 / 文件夹路径",
                keywords: new[] { "剪贴板文件", "clipboard files", "复制文件路径" },
                example: Ex("readFiles")),
            Op("writeFiles", "写剪贴板文件", new[] { "list", "cut" },
                new[] { "list", "count", "first", "names", "text", "cut", "found" },
                UnitKind.action, "把文件 / 文件夹路径放进剪贴板（可剪切）；路径必须存在",
                keywords: new[] { "写剪贴板文件", "复制文件路径" },
                example: Ex("writeFiles", ("list", "[\"a.txt\"]"))),
            Op("historyList", "列剪贴板历史", new[] { "limit" },
                new[] { "items", "texts", "ids", "count", "first", "deleted", "found" },
                UnitKind.action, "读取 Windows 剪贴板历史（Win+V）的最近记录",
                keywords: new[] { "剪贴板历史", "clipboard history" },
                example: Ex("historyList", ("limit", "5"))),
            Op("historyDelete", "删剪贴板历史", new[] { "id" },
                new[] { "items", "texts", "ids", "count", "first", "deleted", "found" },
                UnitKind.action, "删掉剪贴板历史中的一条；id 留空 = 删最新一条",
                keywords: new[] { "删剪贴板历史", "clipboard history delete" },
                example: Ex("historyDelete", ("id", "\"\""))),
            Op("historyRestore", "还原剪贴板历史", new[] { "index" },
                new[] { "items", "texts", "ids", "count", "first", "text", "deleted", "found" },
                UnitKind.action, "把剪贴板历史中的某一条文本写回剪贴板",
                keywords: new[] { "还原剪贴板历史", "clipboard history restore" },
                example: Ex("historyRestore", ("index", "0"))),
            Op("clear", "清空剪贴板", new[] { "includeHistory" }, new[] { "cleared", "count" },
                UnitKind.action, "清空当前剪贴板内容；可一并清掉 Windows 剪贴板历史（Win+V）",
                keywords: new[] { "清空剪贴板", "clear clipboard" },
                example: Ex("clear")),
            Op("waitChange", "等待剪贴板变化", new[] { "timeoutMs", "intervalMs" },
                new[] { "changed", "text", "elapsed", "found" },
                UnitKind.pure,
                "等剪贴板内容变化；超时返回 changed = false，不是失败",
                failures: WaitFailures,
                keywords: new[] { "等剪贴板", "wait clipboard", "剪贴板变化" },
                example: Ex("waitChange", ("timeoutMs", "0"))),
        },
        Inputs = new[]
        {
            new InputSpec("format", "格式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("text"), Options: Formats,
                Description: "读写剪贴板文字时的格式：纯文本 / HTML / RTF"),
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline,
                Description: "要写进剪贴板的文字；HTML 写片段即可，RTF 写完整的 {\\rtf1…}"),
            new InputSpec("path", "图片文件", ValueKind.text, InputEditor.image, Required: true,
                Description: "要写进剪贴板的 png 图片；读取时不用填"),
            new InputSpec("list", "文件列表", ValueKind.list, Required: true,
                Description: "要放进剪贴板的文件 / 文件夹路径；用列表变量或每行一个，路径必须存在"),
            new InputSpec("cut", "剪切", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "开启后资源管理器里粘贴是「移动」；关掉是「复制」"),
            new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(25),
                Description: "系统默认只留 25 条；填 0 = 能读多少读多少",
                SpecialValues: SpecialValueList.Of(("能读多少读多少", "0", null))),
            new InputSpec("id", "记录 ID", ValueKind.text,
                Description: "从「记录 ID」输出里挑一条；留空 = 删最新一条",
                SpecialValues: SpecialValueList.Of(("最新一条", "", null))),
            new InputSpec("index", "序号", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "还原第几条：0 = 最新一条，1 = 上一条，按「记录列表」的顺序数",
                SpecialValues: SpecialValueList.Of(("最新一条", "0", null))),
            new InputSpec("includeHistory", "连历史一起清", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "关 = 只清当前剪贴板；开 = 连 Win+V 历史一起清（不可恢复）"),
            new InputSpec("timeoutMs", "最多等", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(10_000),
                Description: "最多等多久（毫秒）：0 = 只查一次；-1 = 一直等到变化（按停止热键结束）；最多 10 分钟",
                SpecialValues: SpecialValueList.Of(
                    ("只查一次", "0", null),
                    ("一直等", "-1", "按停止热键结束"))),
            new InputSpec("intervalMs", "检查间隔", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(250), Advanced: true,
                Description: "多久读一次剪贴板（毫秒），最短 20"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "文本", ValueKind.text, "text",
                Description: "剪贴板文字 / 历史还原的文本 / 等待到的新内容"),
            new OutputSpec("ok", "成功", ValueKind.@bool, Description: "剪贴板文字读取 / 写入是否成功"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "剪贴板文字的整步结果（含 text / format / found），一般不需要"),
            new OutputSpec("path", "图片文件", ValueKind.text, "clipImage",
                Description: "剪贴板图片存出的 png 路径，或写进剪贴板的图片路径"),
            new OutputSpec("width", "宽", ValueKind.number, Description: "图片宽度（像素）"),
            new OutputSpec("height", "高", ValueKind.number, Description: "图片高度（像素）"),
            new OutputSpec("list", "文件列表", ValueKind.list, "files",
                Description: "完整路径列表，可直接给「遍历列表」"),
            new OutputSpec("count", "数量 / 条数", ValueKind.number,
                Description: "文件路径个数 / 历史条数 / 清掉的历史条数"),
            new OutputSpec("first", "第一个 / 最新一条", ValueKind.text,
                Description: "文件列表首个路径 / 历史最新一条全文"),
            new OutputSpec("names", "文件名列表", ValueKind.list, Description: "只有文件名（不含目录）"),
            new OutputSpec("cut", "是剪切", ValueKind.@bool, Description: "剪贴板里的是「剪切」而不是「复制」"),
            new OutputSpec("items", "记录列表", ValueKind.list,
                Description: "每条一行：「[文本] 开头几个字」/「[图片]」/「[文件]」，最新在前"),
            new OutputSpec("texts", "全文列表", ValueKind.list,
                Description: "与「记录列表」同序的完整文本；图片 / 文件条目是空串"),
            new OutputSpec("ids", "记录 ID", ValueKind.list,
                Description: "与「记录列表」同序的系统 id，删除时填它"),
            new OutputSpec("deleted", "已删除", ValueKind.@bool,
                Description: "这次是否真的删掉了一条（找不到 / 历史为空 = 假，不算错误）"),
            new OutputSpec("cleared", "已清空", ValueKind.@bool,
                Description: "当前剪贴板是否清空成功（被别的程序占用时可能失败）"),
            new OutputSpec("found", "找到 / 等到了", ValueKind.@bool,
                Description: "是否有图片 / 文件 / 历史记录，或等待是否等到变化"),
            new OutputSpec("changed", "变化了", ValueKind.@bool, "clipChanged",
                Description: "超时前剪贴板内容是否变了（超时为假）"),
            new OutputSpec("elapsed", "等了多久", ValueKind.number, "waitElapsed",
                Description: "从开始等到变化（或超时）的毫秒数"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string operation = args.Text("operation").Trim();
        switch (operation)
        {
            case "readText":
            case "writeText":
                ExecuteText(ctx, args, operation);
                return;
            case "readImage":
            case "writeImage":
                ExecuteImage(ctx, args, operation);
                return;
            case "readFiles":
            case "writeFiles":
                ExecuteFiles(ctx, args, operation);
                return;
            case "historyList":
            case "historyDelete":
            case "historyRestore":
                ExecuteHistory(ctx, args, operation);
                return;
            case "clear":
                ExecuteClear(ctx, args);
                return;
            case "waitChange":
                ExecuteWaitChange(ctx, args);
                return;
            default:
                throw new ActionException($"未知剪贴板操作：{operation}");
        }
    }

    // ============ 文字 ============

    private static void ExecuteText(StepContext ctx, StepArgs args, string operation)
    {
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard);

        string format = TextArg(args, "format").Trim().ToLowerInvariant();
        if (format.Length == 0) format = "text";
        if (Array.IndexOf(Formats, format) < 0)
            throw new ActionException($"剪贴板格式只能是 text / html / rtf（当前 {format}）");

        if (operation == "writeText")
        {
            string text = TextArg(args, "text");
            bool ok = format switch
            {
                "html" => NativeClipboard.SetHtml(text),
                "rtf" => NativeClipboard.SetRtf(text),
                _ => NativeClipboard.SetText(text),
            };

            if (!ok)
                throw new ActionException("写入剪贴板失败（可能被其他程序占用）");

            ctx.SetOutput("text", Value.FromText(text));
            ctx.SetOutput("ok", Value.FromBool(true));
            ctx.SetOutput("value", Value.Object(
                ("text", Value.FromText(text)),
                ("format", Value.FromText(format)),
                ("found", Value.FromBool(true))));
            return;
        }

        bool read;
        string clipboard = "";
        switch (format)
        {
            case "html":
                read = NativeClipboard.TryGetHtml(out clipboard);
                break;
            case "rtf":
                read = NativeClipboard.TryGetRtf(out clipboard);
                break;
            default:
                read = NativeClipboard.TryGetText(out clipboard);
                break;
        }

        ctx.SetOutput("text", Value.FromText(clipboard));
        ctx.SetOutput("ok", Value.FromBool(read));
        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(clipboard)),
            ("format", Value.FromText(format)),
            ("found", Value.FromBool(read))));
    }

    // ============ 图片 ============

    private static void ExecuteImage(StepContext ctx, StepArgs args, string operation)
    {
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard);

        if (operation == "writeImage")
        {
            string path = ImageLibrary.Resolve(TextArg(args, "path"), ctx.ResourceRoot);
            if (path.Length == 0) throw new ActionException("没有指定图片文件");
            if (!File.Exists(path)) throw new ActionException($"图片文件不存在：{path}");

            BitmapSource frame;
            try
            {
                using var stream = File.OpenRead(path);
                frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                frame.Freeze();
            }
            catch (Exception ex)
            {
                throw new ActionException($"读不出图片（{Path.GetFileName(path)}）：{ex.Message}", ex);
            }

            if (!NativeClipboard.SetImage(frame))
                throw new ActionException("写入剪贴板失败（可能被其他程序占用）");

            WriteImageOutputs(ctx, path, frame.PixelWidth, frame.PixelHeight, true);
            return;
        }

        if (!NativeClipboard.TryGetImage(out BitmapSource? image) || image == null)
        {
            WriteImageOutputs(ctx, "", 0, 0, false);
            return;
        }

        string file = ImageLibrary.SaveGenerated(image);
        WriteImageOutputs(ctx, file, image.PixelWidth, image.PixelHeight, true);
    }

    private static void WriteImageOutputs(StepContext ctx, string path, int width, int height, bool found)
    {
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("width", Value.FromNumber(width));
        ctx.SetOutput("height", Value.FromNumber(height));
        ctx.SetOutput("found", Value.FromBool(found));
    }

    // ============ 文件列表 ============

    private static void ExecuteFiles(StepContext ctx, StepArgs args, string operation)
    {
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard);

        if (operation == "writeFiles")
        {
            var paths = (args.Has("list") ? args.List("list") : Array.Empty<Value>())
                .Select(item => item.AsText().Trim())
                .Where(path => path.Length > 0)
                .ToList();

            if (paths.Count == 0)
                throw new ActionException("要放进剪贴板的文件列表是空的");

            foreach (string path in paths)
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                    throw new ActionException($"要放进剪贴板的路径不存在：{path}");
            }

            bool cut = BoolArg(args, "cut", false);
            if (!NativeClipboard.SetFileList(paths, cut))
                throw new ActionException("写入剪贴板失败（可能被其他程序占用）");

            WriteFileOutputs(ctx, paths, cut);
            return;
        }

        bool ok = NativeClipboard.TryGetFileList(out List<string> files, out bool isCut);
        WriteFileOutputs(ctx, ok ? files : new List<string>(), isCut);
    }

    private static void WriteFileOutputs(StepContext ctx, IReadOnlyList<string> paths, bool cut)
    {
        PathListOutput.Write(ctx, paths);
        ctx.SetOutput("cut", Value.FromBool(cut));
    }

    // ============ 历史 ============

    private static void ExecuteHistory(StepContext ctx, StepArgs args, string operation)
    {
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard);

        if (operation == "historyDelete")
        {
            bool deleted = ClipboardHistory.Delete(TextArg(args, "id"), out string? deleteError);
            if (deleteError != null) throw new ActionException(deleteError);

            // 删完再读一遍：输出始终是「操作之后的历史状态」，用户能直接用新的一条。
            var remaining = ClipboardHistory.List(0, out string? readError);
            if (readError != null) throw new ActionException(readError);

            WriteHistoryOutputs(ctx, remaining, deleted);
            return;
        }

        if (operation == "historyRestore")
        {
            int index = (int)Math.Round(Num(args, "index", 0));
            if (index < 0) throw new ActionException($"「序号」不能是负数（当前 {index}）");

            var entries = ReadHistory(args, ctx);
            if (index >= entries.Count)
                throw ActionErrors.Precondition(
                    $"剪贴板历史只有 {entries.Count} 条，没有第 {index} 条（序号从 0 数）");

            ClipboardHistoryEntry entry = entries[index];
            if (entry.Text.Length == 0)
                throw ActionErrors.Precondition("这一条不是文本（图片 / 文件 / 链接），不能写回剪贴板");

            if (!NativeClipboard.SetText(entry.Text))
                throw new ActionException("写入剪贴板失败（可能被其他程序占用）");

            WriteHistoryOutputs(ctx, entries, deleted: false);
            ctx.SetOutput("text", Value.FromText(entry.Text));
            return;
        }

        WriteHistoryOutputs(ctx, ReadHistory(args, ctx), deleted: false);
    }

    /// <summary>按「最多条数」读历史；读失败直接报错（原因由 Native 层给出）。</summary>
    private static IReadOnlyList<ClipboardHistoryEntry> ReadHistory(StepArgs args, StepContext ctx)
    {
        int limit = (int)Math.Round(Num(args, "limit", 25));
        if (limit < 0) throw new ActionException($"「最多条数」不能是负数（当前 {limit}）");

        var entries = ClipboardHistory.List(limit, out string? error);
        if (error != null) throw new ActionException(error);

        ctx.EnterIteration();
        return entries;
    }

    private static void WriteHistoryOutputs(
        StepContext ctx, IReadOnlyList<ClipboardHistoryEntry> entries, bool deleted)
    {
        ctx.SetOutput("items", Value.FromList(entries.Select(e => Value.FromText(Preview(e)))));
        ctx.SetOutput("texts", Value.FromList(entries.Select(e => Value.FromText(e.Text))));
        ctx.SetOutput("ids", Value.FromList(entries.Select(e => Value.FromText(e.Id))));
        ctx.SetOutput("count", Value.FromNumber(entries.Count));
        ctx.SetOutput("first", Value.FromText(entries.Count > 0 ? entries[0].Text : ""));
        ctx.SetOutput("deleted", Value.FromBool(deleted));
        ctx.SetOutput("found", Value.FromBool(entries.Count > 0));
    }

    /// <summary>一条记录的预览：类型标记 + 开头几十个字（图片 / 文件没有文本）。</summary>
    private static string Preview(ClipboardHistoryEntry entry)
    {
        string kind = entry.Kind switch
        {
            "text" => "文本",
            "image" => "图片",
            "files" => "文件",
            "link" => "链接",
            _ => "其它",
        };

        string text = entry.Text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length > 40) text = text[..40] + "…";
        return text.Length > 0 ? $"[{kind}] {text}" : $"[{kind}]";
    }

    // ============ 清空 / 等待变化 ============

    private static void ExecuteClear(StepContext ctx, StepArgs args)
    {
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard);

        bool cleared = NativeClipboard.Clear();
        int count = 0;

        if (BoolArg(args, "includeHistory", false))
        {
            var before = ClipboardHistory.List(0, out string? readError);
            if (readError != null) throw new ActionException(readError);
            count = before.Count;

            if (!ClipboardHistory.Clear(out string? clearError))
                throw new ActionException(clearError ?? "清空剪贴板历史失败");
        }

        ctx.SetOutput("cleared", Value.FromBool(cleared));
        ctx.SetOutput("count", Value.FromNumber(count));
    }

    private static void ExecuteWaitChange(StepContext ctx, StepArgs args)
    {
        long started = Environment.TickCount64;
        int timeout = Timeouts.Normalize(Num(args, "timeoutMs", 10_000));
        long limit = Timeouts.Loop(timeout);
        int interval = (int)Math.Clamp(Num(args, "intervalMs", 250), 20, 60_000);

        // 基线 = 等待开始那一刻的剪贴板文本；之后每次读到不一样就算变化。
        string baseline = ReadClipboard();

        while (true)
        {
            ctx.EnterIteration();
            string current = ReadClipboard();
            bool changed = Changed(baseline, current);
            long elapsed = Environment.TickCount64 - started;

            // 每轮都写输出：超时那一轮写的是「没变化」，配「失败继续」和「如果」都能直接看。
            ctx.SetOutput("changed", Value.FromBool(changed));
            ctx.SetOutput("text", Value.FromText(changed ? current : ""));
            ctx.SetOutput("elapsed", Value.FromNumber(elapsed));
            ctx.SetOutput("found", Value.FromBool(changed));

            if (changed) return;
            // 超时只是 changed = false，不抛错：要不要当失败由调用方用「如果」决定。
            if (elapsed >= limit) return;

            int slice = (int)Math.Min(interval, Math.Max(1, limit - elapsed));
            if (!ctx.Wait(slice)) throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    /// <summary>纯判定：自检直调，不用伪造剪贴板。</summary>
    internal static bool Changed(string baseline, string current) =>
        !string.Equals(baseline ?? "", current ?? "", StringComparison.Ordinal);

    private static string ReadClipboard()
    {
        // 只占「读一次」这一小段：等待剪贴板变化可能持续十几秒，整段占闸会把别的运行挡死。
        using (LTools.Core.InputGate.Enter(LTools.Core.InputKind.Clipboard))
            return NativeClipboard.TryGetText(out string text) ? text : "";
    }

    // ============ 参数小工具 ============

    private static string TextArg(StepArgs args, string key)
    {
        Value? value = args.TryGet(key);
        return value == null ? "" : value.AsText();
    }

    private static bool BoolArg(StepArgs args, string key, bool fallback)
    {
        Value? value = args.TryGet(key);
        if (value == null) return fallback;
        if (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0) return fallback;
        return value.AsBool();
    }

    private static double Num(StepArgs args, string key, double fallback = 0)
    {
        Value? value = args.TryGet(key);
        if (value == null || (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0))
            return fallback;
        return value.AsNumber();
    }
}
