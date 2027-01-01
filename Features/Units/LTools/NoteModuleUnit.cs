using System.Globalization;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;

namespace LTools.Features.Units.Tools;

/// <summary>
/// 速记模块（<c>ltools.note</c>）：读 / 列 / 取 / 写 / 改 / 替换 / 删 / 打开；
/// 与速记窗口同一个目录与宿主桥（NoteBridge / NoteActions）。
/// </summary>
public sealed class NoteModuleUnit : IStepUnit, IValidatingUnit
{
    private static readonly string[] Modes = { "create", "append" };

    private static readonly Dictionary<string, string> ModeLabels = new()
    {
        ["create"] = "新建一条（不用 target）",
        ["append"] = "追加到已有（按 target 选目标）",
    };

    private static readonly ActionErrorKind[] NoteFailures =
    {
        ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.unknown,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description, UnitKind kind, bool probe = false, string[]? keywords = null,
        string? example = null) => new(
        key, label, inputs, outputs, kind, false, NoteFailures, probe,
        keywords ?? new[] { label }, description, example);

    private static readonly string[] ReadOutputs =
        { "text", "snippet", "title", "time", "path", "found", "count", "value" };
    private static readonly string[] GetOutputs =
        { "text", "title", "category", "time", "path", "snippet", "found", "count", "value" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.note",
        Name = "速记",
        Category = "LTools 功能",
        Icon = "note",
        Description = "读 / 列 / 取 / 写 / 改 / 替换 / 删除 / 打开速记；读时分类与关键字都留空取最近修改的一篇，" +
                      "追加内容用 write 的 mode=append（不要读全文再整篇替换）",
        Kind = UnitKind.action,
        DefaultOperation = "read",
        Operations = new[]
        {
            Op("read", "读速记", new[] { "category", "filter" }, ReadOutputs,
                "读一篇速记的正文；分类与关键字都留空时取全部速记里最近修改的一篇；没有匹配时 found = false",
                UnitKind.pure, probe: true, keywords: new[] { "读速记", "noteRead", "最近修改" }),
            Op("list", "列出速记", new[] { "category", "keyword", "limit" }, new[] { "list", "count", "value" },
                "按分类与关键字列出速记（新的在前）；只读，不改文件",
                UnitKind.pure, keywords: new[] { "列速记", "noteList" }),
            Op("get", "读指定速记", new[] { "target", "category" }, GetOutputs,
                "按标题（忽略大小写）或文件路径读一篇；没找到时 found = false（不是错误）",
                UnitKind.pure, keywords: new[] { "读指定速记", "noteGet", "按标题" }),
            Op("write", "写速记", new[] { "body", "mode", "title", "target", "category", "stamp", "images" },
                new[] { "title", "time", "path", "value" },
                "把正文按 Markdown 源码存进速记；标题留空时取正文第一行，分类留空 = 默认分类；" +
                "可把图片一起存成附件，或用 mode=append 追加到 target 指定的那一篇",
                UnitKind.action, keywords: new[] { "写速记", "noteWrite", "append" }),
            Op("move", "改速记", new[] { "target", "title", "category" }, new[] { "title", "category", "path", "time" },
                "改标题 / 换分类；留空的那一项保持原样，附件目录与正文链接一起搬",
                UnitKind.action, keywords: new[] { "改速记", "noteMove", "改名" }),
            Op("replace", "替换速记正文", new[] { "target", "body" }, new[] { "title", "path", "time" },
                "用新正文整篇替换一篇速记的正文；不改标题 / 分类 / 文件名；" +
                "只想追加内容用 ltools.note 的 write（mode=append）",
                UnitKind.action, keywords: new[] { "替换速记", "noteReplace", "append" }),
            Op("delete", "删除速记", new[] { "target" }, new[] { "title", "path", "deleted" },
                "删除一篇速记（硬删，不进回收站；连同附件目录）",
                UnitKind.action, keywords: new[] { "删除速记", "noteDelete" }),
            Op("open", "打开速记", new[] { "target", "category" }, new[] { "opened", "title", "path" },
                "打开速记窗口并定位到某篇（标题或路径）；目标留空 = 只打开窗口",
                UnitKind.action, keywords: new[] { "打开速记", "noteOpen" }),
        },
        Inputs = new[]
        {
            new InputSpec("category", "分类", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.noteCategory | PickerKind.clear,
                Description: "留空 = 全部分类；读速记时与关键字都留空 = 最近修改的一篇"),
            new InputSpec("filter", "关键字", ValueKind.text,
                Description: "匹配标题或正文（包含即可，忽略大小写）；留空 = 该分类里最近修改的一篇；" +
                             "与分类都留空 = 全部速记里最近修改的一篇",
                SpecialValues: SpecialValueList.Of(("最近修改的一条", "", null))),
            new InputSpec("keyword", "关键字", ValueKind.text,
                Description: "匹配标题或正文（包含即可，忽略大小写）；留空 = 不筛",
                SpecialValues: SpecialValueList.Of(("不筛", "", null))),
            new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50),
                Description: "0 = 不限；默认 50"),
            new InputSpec("target", "标题或路径", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.clear,
                VisibleWhen: "operation in ('get','move','replace','delete','open') || mode == 'append'",
                Description: "标题（如「会议记录」）或速记文件路径（相对路径按数据根算）；" +
                             "追加目标要反复记进同一篇就填它，不要读全文再整篇替换；" +
                             "追加时留空 = 同分类下最近修改的一条，没有就新建一条；open 留空 = 只打开窗口",
                SpecialValues: SpecialValueList.Of(("同分类最近一条 / 只开窗口", "", null))),
            new InputSpec("body", "正文", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("create"), Options: Modes, Labels: ModeLabels,
                Description: "写速记：新建一条或用 append 追加到已有（按 target 选目标）"),
            new InputSpec("title", "标题", ValueKind.text,
                Description: "留空则取正文第一行；追加时沿用目标速记的标题；改速记时留空 = 不改标题",
                SpecialValues: SpecialValueList.Of(("不改 / 正文第一行", "", null))),
            new InputSpec("stamp", "时间标题", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true), VisibleWhen: "mode == 'append'",
                Description: "追加时先写一行「## 年-月-日 时:分」；关掉就只是把正文接在后面"),
            new InputSpec("images", "图片", ValueKind.list, InputEditor.multiline,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.image | PickerKind.clear,
                Description: "每行一个图片路径（可以填 ${截图.file}）：复制进这条速记的 <笔记名>.files/，" +
                             "正文里的原路径换成相对链接，正文里没出现的补在末尾"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "正文", ValueKind.text, "note"),
            new OutputSpec("snippet", "摘要", ValueKind.text),
            new OutputSpec("title", "标题", ValueKind.text, "noteTitle"),
            new OutputSpec("category", "分类", ValueKind.text),
            new OutputSpec("time", "时间", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("found", "找到", ValueKind.@bool),
            new OutputSpec("count", "匹配数量", ValueKind.number),
            new OutputSpec("value", "完整结果", ValueKind.@object),
            new OutputSpec("list", "速记列表", ValueKind.list),
            new OutputSpec("deleted", "已删除", ValueKind.@bool),
            new OutputSpec("opened", "已打开", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "read": Read(ctx, args); break;
            case "list": ListNotes(ctx, args); break;
            case "get": Get(ctx, args); break;
            case "write": Write(ctx, args); break;
            case "move": Move(ctx, args); break;
            case "replace": Replace(ctx, args); break;
            case "delete": Delete(ctx, args); break;
            case "open": Open(ctx, args); break;
            default: throw new ActionException($"未知速记操作：{op}");
        }
    }

    private static readonly HashSet<string> TargetRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "get", "move", "replace", "delete",
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? literal = ProgramWalker.LiteralText(ctx.Step, "operation");
        string op = (literal ?? ctx.Spec.DefaultOperation ?? "").Trim();
        if (literal != null && !TargetRequired.Contains(op)) return;
        if (literal == null) return;   // 变量操作判不了，按运行时处理

        if (!ctx.Step.In.TryGetValue("target", out StepArg? arg))
            ctx.Error("target", "缺少必填参数「标题或路径」");
        else if (arg.IsEmpty)
            ctx.Error("target", "必填参数「标题或路径」还是空的");
    }

    private static void RequireTarget(StepArgs args)
    {
        string target = args.Text("target").Trim();
        if (target.Length == 0) throw new ActionException("「速记」缺少必填参数「标题或路径」");
    }

    // ============ read ============

    private static void Read(StepContext ctx, StepArgs args)
    {
        var probe = new Probe
        {
            Kind = ProbeKind.note,
            NoteCategory = args.Text("category"),
            Text = args.Text("filter"),
        };

        var value = ProbeContext.Evaluate(ctx, legacy => NoteActions.Read(probe, legacy));
        string text = UnitValues.Member(value, "text")?.AsText() ?? "";
        string snippet = UnitValues.Member(value, "snippet")?.AsText() ?? "";
        string title = UnitValues.Member(value, "title")?.AsText() ?? "";
        string time = UnitValues.Member(value, "time")?.AsText() ?? "";
        string path = UnitValues.Member(value, "file")?.AsText() ?? "";
        bool found = UnitValues.Member(value, "found")?.AsBool() ?? false;
        int count = (int)Number(value, "number");

        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("snippet", Value.FromText(snippet));
        ctx.SetOutput("title", Value.FromText(title));
        ctx.SetOutput("time", Value.FromText(time));
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(text)),
            ("snippet", Value.FromText(snippet)),
            ("title", Value.FromText(title)),
            ("time", Value.FromText(time)),
            ("path", Value.FromText(path)),
            ("file", Value.FromText(path)),
            ("found", Value.FromBool(found)),
            ("count", Value.FromNumber(count)),
            ("number", Value.FromNumber(count))));
    }

    private static double Number(Value value, string name)
    {
        var member = UnitValues.Member(value, name);
        if (member == null) return 0;
        try { return member.AsNumber(); }
        catch (ActionException) { return 0; }
    }

    // ============ list ============

    private static void ListNotes(StepContext ctx, StepArgs args)
    {
        int limit = (int)Math.Clamp(args.Number("limit"), 0, 1000);
        IReadOnlyList<NoteActions.NoteSummary> rows =
            NoteActions.ListNotes(args.Text("category"), args.Text("keyword"), limit);

        Value list = Value.FromList(rows.Select(row => Value.Object(
            ("title", Value.FromText(row.Entry.Title)),
            ("category", Value.FromText(row.Entry.Category)),
            ("time", Value.FromText(row.Entry.Mtime.ToString(NoteActions.TimeFormat, CultureInfo.InvariantCulture))),
            ("path", Value.FromText(row.Entry.Path)),
            ("snippet", Value.FromText(row.Snippet)))));

        ctx.SetOutput("list", list);
        ctx.SetOutput("count", Value.FromNumber(rows.Count));
        ctx.SetOutput("value", Value.Object(
            ("list", list),
            ("count", Value.FromNumber(rows.Count))));
    }

    // ============ get ============

    private static void Get(StepContext ctx, StepArgs args)
    {
        RequireTarget(args);
        NoteEntry? entry = NoteActions.Resolve(args.Text("target"), args.Text("category"));
        bool found = entry != null;
        string text = entry?.Body ?? "";
        string title = entry?.Title ?? "";
        string category = entry?.Category ?? "";
        string time = entry?.Mtime.ToString(NoteActions.TimeFormat, CultureInfo.InvariantCulture) ?? "";
        string path = entry?.Path ?? "";
        string snippet = entry == null ? "" : NoteActions.Snippet(entry.Path);

        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("title", Value.FromText(title));
        ctx.SetOutput("category", Value.FromText(category));
        ctx.SetOutput("time", Value.FromText(time));
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("snippet", Value.FromText(snippet));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("count", Value.FromNumber(found ? 1 : 0));
        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(text)),
            ("title", Value.FromText(title)),
            ("category", Value.FromText(category)),
            ("time", Value.FromText(time)),
            ("path", Value.FromText(path)),
            ("file", Value.FromText(path)),
            ("snippet", Value.FromText(snippet)),
            ("found", Value.FromBool(found)),
            ("count", Value.FromNumber(found ? 1 : 0))));
    }

    // ============ write ============

    private static void Write(StepContext ctx, StepArgs args)
    {
        string body = args.Text("body");
        if (string.IsNullOrWhiteSpace(body)) throw new ActionException("写速记缺少正文");

        string[]? images = null;
        if (args.TryGet("images") is { } imageValue)
        {
            var paths = imageValue.AsList()
                .Select(v => v.AsText().Trim())
                .Where(p => p.Length > 0)
                .ToArray();
            if (paths.Length > 0) images = paths;
        }

        var request = new NoteWriteRequest
        {
            Body = body,
            Title = args.Text("title"),
            Category = args.Text("category"),
            Append = string.Equals(args.Text("mode"), "append", StringComparison.OrdinalIgnoreCase),
            Target = args.Has("target") ? args.Text("target") : null,
            Stamp = args.Bool("stamp"),
            Images = images,
        };

        NoteWriteReply? remote = NoteBridge.TryWrite(request, ctx.Token);

        string title, time, file;
        if (remote != null)
        {
            title = remote.Title ?? "";
            time = remote.Time ?? "";
            file = remote.File ?? "";
        }
        else
        {
            VarValue result = NoteActions.Write(request);
            title = result.Title;
            time = result.Time;
            file = result.File;
        }

        ctx.SetOutput("title", Value.FromText(title));
        ctx.SetOutput("time", Value.FromText(time));
        ctx.SetOutput("path", Value.FromText(file));
        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(file)),
            ("path", Value.FromText(file)),
            ("file", Value.FromText(file)),
            ("title", Value.FromText(title)),
            ("time", Value.FromText(time)),
            ("found", Value.FromBool(true))));
    }

    // ============ move ============

    private static void Move(StepContext ctx, StepArgs args)
    {
        RequireTarget(args);
        string target = args.Text("target");
        string title = args.Text("title");
        string category = args.Text("category");
        NoteEditReply? remote = NoteBridge.TryEdit(
            new NoteEditRequest("move", target, title, category, null), ctx.Token);

        string? newTitle, newPath, newTime, newCategory;
        if (remote != null)
        {
            newTitle = remote.Title;
            newPath = remote.Path;
            newTime = remote.Time;
            newCategory = remote.Category;
        }
        else
        {
            VarValue local = NoteActions.Move(target, title, category);
            newTitle = local.Title;
            newPath = local.File;
            newTime = local.Time;
            newCategory = CategoryOf(local.File);
        }

        ctx.SetOutput("title", Value.FromText(newTitle ?? ""));
        ctx.SetOutput("category", Value.FromText(newCategory ?? ""));
        ctx.SetOutput("path", Value.FromText(newPath ?? ""));
        ctx.SetOutput("time", Value.FromText(newTime ?? ""));
    }

    private static string CategoryOf(string? path)
    {
        string dir = Path.GetDirectoryName(path ?? "") ?? "";
        return string.Equals(Path.GetFullPath(dir), Path.GetFullPath(AppPaths.NotesDir),
                             StringComparison.OrdinalIgnoreCase)
            ? ""
            : Path.GetFileName(dir);
    }

    // ============ replace ============

    private static void Replace(StepContext ctx, StepArgs args)
    {
        RequireTarget(args);
        string target = args.Text("target");
        string body = args.Text("body");
        NoteEditReply? remote = NoteBridge.TryEdit(
            new NoteEditRequest("replace", target, null, null, body), ctx.Token);

        string? title, path, time;
        if (remote != null)
        {
            title = remote.Title;
            path = remote.Path;
            time = remote.Time;
        }
        else
        {
            VarValue local = NoteActions.Replace(target, body);
            title = local.Title;
            path = local.File;
            time = local.Time;
        }

        ctx.SetOutput("title", Value.FromText(title ?? ""));
        ctx.SetOutput("path", Value.FromText(path ?? ""));
        ctx.SetOutput("time", Value.FromText(time ?? ""));
    }

    // ============ delete ============

    private static void Delete(StepContext ctx, StepArgs args)
    {
        RequireTarget(args);
        string target = args.Text("target");
        NoteEditReply? remote = NoteBridge.TryEdit(
            new NoteEditRequest("delete", target, null, null, null), ctx.Token);

        string? title, path;
        if (remote != null)
        {
            title = remote.Title;
            path = remote.Path;
        }
        else
        {
            VarValue local = NoteActions.Delete(target);
            title = local.Title;
            path = local.File;
        }

        ctx.SetOutput("title", Value.FromText(title ?? ""));
        ctx.SetOutput("path", Value.FromText(path ?? ""));
        ctx.SetOutput("deleted", Value.FromBool(true));
    }

    // ============ open ============

    private static void Open(StepContext ctx, StepArgs args)
    {
        NoteOpenReply reply = NoteBridge.TryOpen(
                new NoteOpenRequest(args.Text("target"), args.Text("category")), ctx.Token)
            ?? throw ActionErrors.Precondition("打开速记需要界面宿主在运行（设置 → 常规里可检查）");

        if (!reply.Ok)
        {
            if (reply.NotFound) throw ActionErrors.NotFound(reply.Error ?? "找不到速记");
            throw ActionErrors.Precondition(reply.Error ?? "打开速记失败");
        }

        ctx.SetOutput("opened", Value.FromBool(true));
        ctx.SetOutput("title", Value.FromText(reply.Title ?? ""));
        ctx.SetOutput("path", Value.FromText(reply.Path ?? ""));
    }
}
