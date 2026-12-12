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
    [LtUnit("file.read", Summary = "读文本文件；不存在时返回空串", Returns = "string")]
    public string ReadText(string path, string? encoding = null) =>
        _lt.Text(_lt.Run("file.read", ("path", path), ("encoding", encoding)), "text");

    /// <summary>写文本文件；目录不存在会自动建。</summary>
    [LtUnit("file.write", Summary = "写文本文件；目录不存在会自动建", Returns = "bool")]
    public bool WriteText(string path, string text, bool append = false) =>
        _lt.Flag(_lt.Run("file.write", ("path", path), ("text", text), ("append", append)), "ok");

    /// <summary>按行追加（每行后补换行）。</summary>
    [LtUnit("file.write", Summary = "按行追加到文本文件（每行后补换行）", Returns = "bool")]
    public bool AppendLines(string path, IEnumerable<string> lines) =>
        _lt.Flag(_lt.Run("file.write",
            ("path", path),
            ("text", string.Join("\n", lines ?? Array.Empty<string>()) + "\n"),
            ("append", true)), "ok");

    /// <summary>路径是否存在。</summary>
    [LtUnit("file.exists", Summary = "路径是否存在", Returns = "bool")]
    public bool Exists(string path) =>
        _lt.Flag(_lt.Run("file.exists", ("path", path)), "exists");

    /// <summary>列出目录里的文件 / 子目录。</summary>
    [LtUnit("file.list", Summary = "按通配符列出目录内容", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> List(string path, string? pattern = null, bool recursive = false,
        int? limit = null, string? include = null) =>
        _lt.Items(_lt.Run("file.list",
            ("path", path),
            ("pattern", pattern),
            ("recursive", recursive),
            ("limit", limit),
            ("include", include)), "list");

    /// <summary>生成一个还没被占用的临时文件路径（不创建文件）。</summary>
    [LtUnit("file.tempPath", Summary = "生成一个临时文件路径（不创建文件）", Returns = "string")]
    public string TempPath(string? ext = null) =>
        _lt.Text(_lt.Run("file.tempPath", ("ext", ext)), "path");

    /// <summary>
    /// 算文件的哈希（md5 / sha1 / sha256 / crc32），返回小写十六进制；文件不存在或读不到时为空串。
    /// </summary>
    /// <remarks>流式读取，大文件也能算；<paramref name="workdir"/> 只用于解析相对路径。</remarks>
    [LtUnit("file.hash", Summary = "算文件的 md5 / sha1 / sha256 / crc32，返回小写十六进制；读不到时为空串", Returns = "string")]
    public string Hash(string path, string? algorithm = null, string? workdir = null) =>
        _lt.Text(_lt.Run("file.hash",
            ("path", path), ("algorithm", algorithm), ("workdir", workdir)), "hash");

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
    [LtUnit("file.operation", Summary = "复制文件或目录", Returns = "string")]
    public string Copy(string path, string target, bool overwrite = false) =>
        _lt.Text(_lt.Run("file.operation",
            ("operation", "copy"), ("path", path), ("target", target), ("overwrite", overwrite)), "path");

    /// <summary>移动 / 重命名文件或目录。</summary>
    [LtUnit("file.operation", Summary = "移动 / 重命名文件或目录", Returns = "string")]
    public string Move(string path, string target, bool overwrite = false) =>
        _lt.Text(_lt.Run("file.operation",
            ("operation", "move"), ("path", path), ("target", target), ("overwrite", overwrite)), "path");

    /// <summary>删除文件或目录（目录递归删除）。</summary>
    [LtUnit("file.operation", Summary = "删除文件或目录（目录递归删除）", Returns = "string")]
    public string Delete(string path) =>
        _lt.Text(_lt.Run("file.operation", ("operation", "delete"), ("path", path)), "path");

    /// <summary>新建目录（已存在不报错）。</summary>
    [LtUnit("file.operation", Summary = "新建目录（已存在不报错）", Returns = "string")]
    public string MakeDir(string path) =>
        _lt.Text(_lt.Run("file.operation", ("operation", "mkdir"), ("path", path)), "path");
}
