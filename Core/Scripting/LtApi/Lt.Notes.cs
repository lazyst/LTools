using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>速记：列出、读、写、改、删（<c>ltools.note</c> 的各个操作）。</summary>
public sealed class LtNotes
{
    private readonly LtInvoke _lt;

    internal LtNotes(LtInvoke lt) => _lt = lt;

    /// <summary>按分类与关键字列出速记；新的在前，每项带标题 / 分类 / 时间 / 路径 / 摘要。</summary>
    /// <remarks>
    /// <paramref name="category"/> / <paramref name="keyword"/> 留空不筛；<paramref name="limit"/> 为
    /// <c>null</c> 时由单元默认值生效（50），<c>0</c> 表示不限。
    /// </remarks>
    [LtUnit("ltools.note", Operation = "list", Summary = "按分类与关键字列出速记（新的在前，带摘要与路径）", Returns = "IReadOnlyList<LtNoteSummary>")]
    public IReadOnlyList<LtNoteSummary> List(string? category = null, string? keyword = null, int? limit = null)
    {
        Value raw = _lt.Raw(_lt.Run("ltools.note",
            ("operation", "list"), ("category", category), ("keyword", keyword), ("limit", limit)), "list");

        var rows = new List<LtNoteSummary>();
        if (raw.Kind != ValueKind.list) return rows;
        foreach (Value item in raw.Items)
        {
            if (item.Kind != ValueKind.@object) continue;
            rows.Add(new LtNoteSummary(
                Member(item, "title").AsText(),
                Member(item, "category").AsText(),
                Member(item, "time").AsText(),
                Member(item, "path").AsText(),
                Member(item, "snippet").AsText()));
        }

        return rows;
    }

    /// <summary>按标题（忽略大小写）或文件路径读一篇速记；找不到时 <c>Found=false</c>，不报错。</summary>
    /// <remarks><paramref name="category"/> 只在按标题找时用于消歧；留空 = 全部分类。</remarks>
    [LtUnit("ltools.note", Operation = "get", Summary = "按标题或路径读一篇速记；找不到时 Found=false，不报错", Returns = "LtNoteContent")]
    public LtNoteContent Get(string target, string? category = null)
    {
        IReadOnlyDictionary<string, Value> r = _lt.Run("ltools.note",
            ("operation", "get"), ("target", target), ("category", category));
        return new LtNoteContent(
            _lt.Text(r, "text"),
            _lt.Text(r, "title"),
            _lt.Text(r, "category"),
            _lt.Text(r, "time"),
            _lt.Text(r, "path"),
            _lt.Text(r, "snippet"),
            _lt.Flag(r, "found"),
            (int)Math.Round(_lt.Number(r, "count")));
    }

    /// <summary>读最近修改的一篇速记正文；分类与关键字都留空时取全部速记里最近的一篇。</summary>
    /// <remarks>没有匹配时返回空串，不是错误；要判断有没有命中用 <see cref="Get"/>。</remarks>
    [LtUnit("ltools.note", Operation = "read", Summary = "读最近修改的一篇速记正文；没匹配时为空串", Returns = "string")]
    public string Read(string? category = null, string? filter = null) =>
        _lt.Text(_lt.Run("ltools.note", ("operation", "read"), ("category", category), ("filter", filter)), "text");

    /// <summary>写一条速记，返回文件路径；标题留空取正文第一行，分类留空用默认分类。</summary>
    /// <remarks>
    /// <paramref name="mode"/> 为 <c>"append"</c> 时追加到 <paramref name="target"/> 指定的那一篇
    /// （留空取同分类最近一条）；<paramref name="images"/> 每项一个图片路径，复制进这条速记的附件目录。
    /// <paramref name="stamp"/> 为 <c>null</c> 时由单元默认值生效（追加先写一行时间标题）。
    /// </remarks>
    [LtUnit("ltools.note", Operation = "write", Summary = "写一条速记（mode=append 追加到 target），返回文件路径", Returns = "string")]
    public string Write(
        string body,
        string? mode = null,
        string? title = null,
        string? target = null,
        string? category = null,
        bool? stamp = null,
        IEnumerable<string>? images = null) =>
        _lt.Text(_lt.Run("ltools.note",
            ("operation", "write"),
            ("body", body),
            ("mode", mode),
            ("title", title),
            ("target", target),
            ("category", category),
            ("stamp", stamp),
            ("images", images)), "path");

    /// <summary>改速记的标题 / 分类；留空的那一项保持原样，附件目录与正文链接一起搬。</summary>
    /// <remarks>返回新的文件路径。</remarks>
    [LtUnit("ltools.note", Operation = "move", Summary = "改速记的标题 / 分类（附件与正文链接一起搬），返回新路径", Returns = "string")]
    public string Move(string target, string? title = null, string? category = null) =>
        _lt.Text(_lt.Run("ltools.note",
            ("operation", "move"), ("target", target), ("title", title), ("category", category)), "path");

    /// <summary>用新正文整篇替换一篇速记；不改标题 / 分类 / 文件名，返回文件路径。</summary>
    /// <remarks>只想追加内容用 <see cref="Write"/> 的 <c>mode="append"</c>，不要整篇替换。</remarks>
    [LtUnit("ltools.note", Operation = "replace", Summary = "用新正文整篇替换一篇速记，返回文件路径；追加用 Write 的 append", Returns = "string")]
    public string Replace(string target, string body) =>
        _lt.Text(_lt.Run("ltools.note", ("operation", "replace"), ("target", target), ("body", body)), "path");

    /// <summary>硬删一篇速记（不进回收站，连同附件目录），返回是否已删除。</summary>
    [LtUnit("ltools.note", Operation = "delete", Summary = "硬删一篇速记（连同附件目录），返回是否已删除", Returns = "bool")]
    public bool Delete(string target) =>
        _lt.Flag(_lt.Run("ltools.note", ("operation", "delete"), ("target", target)), "deleted");

    /// <summary>打开速记窗口并定位到某篇；<paramref name="target"/> 留空只打开窗口。</summary>
    /// <remarks>需要界面宿主在运行；没连上按 <c>precondition</c> 失败。</remarks>
    [LtUnit("ltools.note", Operation = "open", Summary = "打开速记窗口并定位到某篇（target 留空只开窗口）；需要界面宿主", Returns = "bool")]
    public bool Open(string? target = null, string? category = null) =>
        _lt.Flag(_lt.Run("ltools.note",
            ("operation", "open"), ("target", target), ("category", category)), "opened");

    private static Value Member(Value value, string key) =>
        value.Members.TryGetValue(key, out Value? member) && member != null ? member : Value.Empty;
}
