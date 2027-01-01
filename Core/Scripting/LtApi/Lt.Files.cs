using System.IO;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>文件读写、目录、动作自己的数据目录。</summary>
public sealed class LtFiles
{
    private readonly LtInvoke _lt;

    internal LtFiles(LtInvoke lt) => _lt = lt;

    /// <summary>本次运行专用临时目录；运行结束由宿主清理。</summary>
    [LtUnit(null, Summary = "本次运行专用临时目录（结束由宿主清理）", Returns = "string")]
    public string TempDir => _lt.Context.TempDir;

    /// <summary>
    /// 当前作用域的资源根：动作 / 草稿的 <c>files/</c>，公共子动作是自己的 <c>files/</c>；
    /// 没有资源根时为空串。
    /// </summary>
    [LtUnit(null, Summary = "当前作用域的资源根（动作 / 草稿的 files/）；没有时为空串", Returns = "string")]
    public string ActionDir => _lt.Context.FilesDir ?? "";

    /// <summary>LTools 数据根。</summary>
    [LtUnit(null, Summary = "LTools 数据根目录", Returns = "string")]
    public string DataRoot => _lt.Context.DataRoot;

    /// <summary>读文本文件；不存在时返回空串。</summary>
    [LtUnit("file", Operation = "read", Summary = "读文本文件；不存在时返回空串", Returns = "string")]
    public string ReadText(string path, string? encoding = null) =>
        _lt.Text(_lt.Run("file", ("operation", "read"), ("path", path), ("encoding", encoding)), "text");

    /// <summary>写文本文件；目录不存在会自动建。</summary>
    [LtUnit("file", Operation = "write", Summary = "写文本文件；目录不存在会自动建", Returns = "bool")]
    public bool WriteText(string path, string text, bool append = false) =>
        _lt.Flag(_lt.Run("file", ("operation", "write"), ("path", path), ("text", text), ("append", append)), "ok");

    /// <summary>按行追加（每行后补换行）。</summary>
    [LtUnit("file", Operation = "write", Summary = "按行追加到文本文件（每行后补换行）", Returns = "bool")]
    public bool AppendLines(string path, IEnumerable<string> lines) =>
        _lt.Flag(_lt.Run("file",
            ("operation", "write"),
            ("path", path),
            ("text", string.Join("\n", lines ?? Array.Empty<string>()) + "\n"),
            ("append", true)), "ok");

    /// <summary>路径是否存在。</summary>
    [LtUnit("file", Operation = "info", Summary = "路径是否存在", Returns = "bool")]
    public bool Exists(string path) =>
        _lt.Flag(_lt.Run("file", ("operation", "info"), ("path", path)), "exists");

    /// <summary>列出目录里的文件 / 子目录。</summary>
    [LtUnit("file", Operation = "list", Summary = "按通配符列出目录内容", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> List(string path, string? pattern = null, bool recursive = false,
        int? limit = null, string? include = null) =>
        _lt.Items(_lt.Run("file",
            ("operation", "list"),
            ("path", path),
            ("glob", pattern),
            ("subfolders", recursive),
            ("limit", limit),
            ("include", include)), "list");

    /// <summary>取单个文件或目录的事实；路径不存在时 <c>Exists=false</c>，不报错。</summary>
    [LtUnit("file", Operation = "info", Summary = "取单个文件或目录的大小 / 时间 / 只读 / 隐藏；不存在时 Exists=false", Returns = "LtFileInfo")]
    public LtFileInfo Info(string path, string? workdir = null)
    {
        IReadOnlyDictionary<string, Value> r = _lt.Run("file",
            ("operation", "info"), ("path", path), ("workdir", workdir));
        return new LtFileInfo(
            _lt.Flag(r, "exists"),
            _lt.Flag(r, "isFolder"),
            (long)_lt.Number(r, "size"),
            _lt.Text(r, "created"),
            _lt.Text(r, "modified"),
            _lt.Text(r, "accessed"),
            _lt.Flag(r, "readOnly"),
            _lt.Flag(r, "hidden"));
    }

    /// <summary>按字面内容搜目录里的文本文件；每条命中给文件、行号与该行内容。</summary>
    /// <remarks>
    /// <paramref name="glob"/> 留空 = 全部文件；<paramref name="ignoreCase"/> / <paramref name="maxResults"/> /
    /// <paramref name="recursive"/> 为 <c>null</c> 时由单元默认值生效（区分大小写 / 200 条 / 连子目录）。
    /// 二进制与读不了的文件跳过，不进结果。
    /// </remarks>
    [LtUnit("file", Operation = "search", Summary = "按字面内容搜目录里的文本文件，返回文件 / 行号 / 该行内容", Returns = "IReadOnlyList<LtSearchHit>")]
    public IReadOnlyList<LtSearchHit> Search(string path, string pattern, string? glob = null,
        bool? ignoreCase = null, int? maxResults = null, bool? recursive = null)
    {
        Value raw = _lt.Raw(_lt.Run("file",
            ("operation", "search"),
            ("path", path),
            ("pattern", pattern),
            ("glob", glob),
            ("ignoreCase", ignoreCase),
            ("maxResults", maxResults),
            ("recursive", recursive)), "list");

        var result = new List<LtSearchHit>();
        if (raw.Kind != ValueKind.list) return result;
        foreach (Value item in raw.Items)
        {
            if (item.Kind != ValueKind.@object) continue;
            result.Add(new LtSearchHit(
                Member(item, "file").AsText(),
                (int)Math.Round(Member(item, "line").AsNumber()),
                Member(item, "text").AsText()));
        }

        return result;
    }

    private static Value Member(Value value, string key) =>
        value.Members.TryGetValue(key, out Value? member) && member != null ? member : Value.Empty;

    /// <summary>生成一个还没被占用的临时文件路径（不创建文件）。</summary>
    [LtUnit("path", Operation = "tempPath", Summary = "生成一个临时文件路径（不创建文件）", Returns = "string")]
    public string TempPath(string? ext = null) =>
        _lt.Text(_lt.Run("path", ("operation", "tempPath"), ("ext", ext)), "path");

    /// <summary>
    /// 算文件的哈希（md5 / sha1 / sha256 / crc32），返回小写十六进制；文件不存在或读不到时为空串。
    /// </summary>
    /// <remarks>流式读取，大文件也能算；<paramref name="workdir"/> 只用于解析相对路径。</remarks>
    [LtUnit("file", Operation = "hash", Summary = "算文件的 md5 / sha1 / sha256 / crc32，返回小写十六进制；读不到时为空串", Returns = "string")]
    public string Hash(string path, string? algorithm = null, string? workdir = null) =>
        _lt.Text(_lt.Run("file",
            ("operation", "hash"), ("path", path), ("algorithm", algorithm), ("workdir", workdir)), "hash");

    /// <summary>
    /// 动作自己的数据目录（<c>files/data</c>），缺失即建；可选子目录名。
    /// 跟着动作一起导出 / 备份 / 复制，不用用户手拼路径。
    /// </summary>
    /// <remarks>
    /// 动作还没有 <c>files/</c> 时**按需把它建出来**，不会落到运行结束就清的临时目录
    /// （见 <see cref="CSharpContext.EnsureFilesDir"/>）；只有没有动作作用域（自测 / 纯执行）
    /// 才退回 <see cref="CSharpContext.TempDir"/>。
    /// </remarks>
    [LtUnit(null, Summary = "动作自己的数据目录（files/data，缺失即建；动作没有 files/ 时按需建出）", Returns = "string")]
    public string ActionDataDir(string? name = null)
    {
        string root = _lt.Context.EnsureFilesDir() ?? _lt.Context.TempDir;
        string dir = Path.Combine(root, "data");
        string child = (name ?? "").Trim();
        if (child.Length > 0)
        {
            if (child.IndexOfAny(new[] { '\\', '/' }) >= 0 || child is "." or "..")
                throw ActionErrors.Precondition($"数据目录名不能带路径分隔符：{child}");
            dir = Path.Combine(dir, child);
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>复制文件或目录。</summary>
    [LtUnit("file", Operation = "copy", Summary = "复制文件或目录", Returns = "string")]
    public string Copy(string path, string target, bool overwrite = false) =>
        _lt.Text(_lt.Run("file",
            ("operation", "copy"), ("path", path), ("target", target), ("overwrite", overwrite)), "path");

    /// <summary>移动 / 重命名文件或目录。</summary>
    [LtUnit("file", Operation = "move", Summary = "移动 / 重命名文件或目录", Returns = "string")]
    public string Move(string path, string target, bool overwrite = false) =>
        _lt.Text(_lt.Run("file",
            ("operation", "move"), ("path", path), ("target", target), ("overwrite", overwrite)), "path");

    /// <summary>删除文件或目录（目录递归删除）。</summary>
    [LtUnit("file", Operation = "delete", Summary = "删除文件或目录（目录递归删除）", Returns = "string")]
    public string Delete(string path) =>
        _lt.Text(_lt.Run("file", ("operation", "delete"), ("path", path)), "path");

    /// <summary>新建目录（已存在不报错）。</summary>
    [LtUnit("file", Operation = "mkdir", Summary = "新建目录（已存在不报错）", Returns = "string")]
    public string MakeDir(string path) =>
        _lt.Text(_lt.Run("file", ("operation", "mkdir"), ("path", path)), "path");
}
