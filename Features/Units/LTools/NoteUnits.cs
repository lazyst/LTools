using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;

namespace LTools.Features.Units.Tools;

/// <summary>列出速记：分类 / 关键字 / 条数 → 标题、分类、时间、路径、摘要。</summary>
public sealed class NoteListUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteList",
        Name = "列出速记",
        Category = "LTools 功能",
        Icon = "note",
        Description = "按分类与关键字列出速记（新的在前）；只读，不改文件",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("category", "分类", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.noteCategory | PickerKind.clear,
                Description: "留空 = 全部分类"),
            new InputSpec("keyword", "关键字", ValueKind.text,
                Description: "匹配标题或正文（包含即可，忽略大小写）；留空 = 不筛",
                SpecialValues: SpecialValueList.Of(("不筛", "", null))),
            new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50),
                Description: "0 = 不限；默认 50"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "速记列表", ValueKind.list,
                Description: "每项 { title, category, time, path, snippet }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果，一般不需要"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
}

/// <summary>按标题或路径精确读一篇速记（比「读速记」只取最近一条更准）。</summary>
public sealed class NoteGetUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteGet",
        Name = "读指定速记",
        Category = "LTools 功能",
        Icon = "noteRead",
        Description = "按标题（忽略大小写）或文件路径读一篇；没找到时 found = false（不是错误）",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("target", "标题或路径", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.clear,
                Description: "标题（如「会议记录」）或速记文件路径；相对路径按数据根 / 速记目录找"),
            new InputSpec("category", "分类", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.noteCategory | PickerKind.clear,
                Description: "按标题找时的消歧；留空 = 全部分类"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "正文", ValueKind.text, "note", Description: "速记正文（Markdown 源码）"),
            new OutputSpec("title", "标题", ValueKind.text),
            new OutputSpec("category", "分类", ValueKind.text),
            new OutputSpec("time", "时间", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("snippet", "摘要", ValueKind.text),
            new OutputSpec("found", "找到", ValueKind.@bool),
            new OutputSpec("count", "匹配数量", ValueKind.number),
            new OutputSpec("value", "完整结果", ValueKind.@object),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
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
}

/// <summary>打开速记窗口并定位到某一篇（窗口在宿主）。</summary>
public sealed class NoteOpenUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteOpen",
        Name = "打开速记",
        Category = "LTools 功能",
        Icon = "note",
        Description = "打开速记窗口并定位到某篇（标题或路径）；目标留空 = 只打开窗口",
        Inputs = new[]
        {
            new InputSpec("target", "标题或路径", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.clear,
                Description: "留空只打开速记窗口",
                SpecialValues: SpecialValueList.Of(("只打开窗口", "", null))),
            new InputSpec("category", "分类", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.noteCategory | PickerKind.clear,
                Description: "按标题找时的消歧；留空 = 全部分类"),
        },
        Outputs = new[]
        {
            new OutputSpec("opened", "已打开", ValueKind.@bool),
            new OutputSpec("title", "标题", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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

/// <summary>改速记的标题 / 分类（附件与正文链接一起搬）。</summary>
public sealed class NoteMoveUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteMove",
        Name = "改速记",
        Category = "LTools 功能",
        Icon = "edit",
        Description = "改标题 / 换分类；留空的那一项保持原样，附件目录与正文链接一起搬",
        Inputs = new[]
        {
            new InputSpec("target", "标题或路径", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.clear),
            new InputSpec("title", "新标题", ValueKind.text,
                Description: "留空 = 不改标题",
                SpecialValues: SpecialValueList.Of(("不改标题", "", null))),
            new InputSpec("category", "新分类", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.noteCategory | PickerKind.clear,
                Description: "留空 = 不改分类；填「默认分类」可移回默认",
                SpecialValues: SpecialValueList.Of(("不改分类", "", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("title", "标题", ValueKind.text),
            new OutputSpec("category", "分类", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("time", "时间", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string target = args.Text("target");
        string title = args.Text("title");
        string category = args.Text("category");
        NoteEditReply? remote = NoteBridge.TryEdit(
            new NoteEditRequest("move", target, title, category, null), ctx.Token);

        string? newTitle, newPath, newTime;
        string? newCategory;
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
}

/// <summary>用新正文覆盖一篇速记（不改文件名与分类）。</summary>
public sealed class NoteReplaceUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteReplace",
        Name = "替换速记正文",
        Category = "LTools 功能",
        Icon = "edit",
        Description = "用新正文整篇替换一篇速记的正文；不改标题 / 分类 / 文件名；" +
                      "只想追加内容用 ltools.noteWrite 的 append",
        Inputs = new[]
        {
            new InputSpec("target", "标题或路径", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.clear,
                Description: "整篇替换这一篇；追加内容不要走这一步"),
            new InputSpec("body", "正文", ValueKind.text, InputEditor.multiline, Required: true),
        },
        Outputs = new[]
        {
            new OutputSpec("title", "标题", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("time", "时间", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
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
}

/// <summary>删除一篇速记（硬删，连同附件目录）。</summary>
public sealed class NoteDeleteUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.noteDelete",
        Name = "删除速记",
        Category = "LTools 功能",
        Icon = "delete",
        Description = "删除一篇速记（硬删，不进回收站；连同附件目录）",
        Inputs = new[]
        {
            new InputSpec("target", "标题或路径", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.clear),
        },
        Outputs = new[]
        {
            new OutputSpec("title", "标题", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("deleted", "已删除", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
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
}
