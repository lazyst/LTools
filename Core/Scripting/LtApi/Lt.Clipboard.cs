namespace LTools.Features.Script;

/// <summary>系统剪贴板：文本 / 图片 / 文件列表。</summary>
public sealed class LtClipboard
{
    private readonly LtInvoke _lt;

    internal LtClipboard(LtInvoke lt) => _lt = lt;

    /// <summary>读剪贴板文本（text / html / rtf）。</summary>
    [LtUnit("clipboard", Operation = "readText", Summary = "读剪贴板文本；format = text / html / rtf", Returns = "string")]
    public string GetText(string? format = null) =>
        _lt.Text(_lt.Run("clipboard", ("operation", "readText"), ("format", format)), "text");

    /// <summary>写剪贴板文本（text / html / rtf）。</summary>
    [LtUnit("clipboard", Operation = "writeText", Summary = "写剪贴板文本；format = text / html / rtf", Returns = "bool")]
    public bool SetText(string text, string? format = null) =>
        _lt.Flag(_lt.Run("clipboard", ("operation", "writeText"), ("format", format), ("text", text)), "ok");

    /// <summary>把剪贴板里的图片存成 png，返回路径；没有图片时为空串。</summary>
    [LtUnit("clipboard", Operation = "readImage", Summary = "把剪贴板里的图片存成 png，返回路径", Returns = "string")]
    public string GetImage() =>
        _lt.Text(_lt.Run("clipboard", ("operation", "readImage")), "path");

    /// <summary>把 png 文件放进剪贴板。</summary>
    [LtUnit("clipboard", Operation = "writeImage", Summary = "把 png 文件放进剪贴板", Returns = "bool")]
    public bool SetImage(string path) =>
        _lt.Flag(_lt.Run("clipboard", ("operation", "writeImage"), ("path", path)), "found");

    /// <summary>读剪贴板里的文件 / 文件夹路径。</summary>
    [LtUnit("clipboard", Operation = "readFiles", Summary = "读剪贴板里的文件 / 文件夹路径", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> GetFiles() =>
        _lt.Items(_lt.Run("clipboard", ("operation", "readFiles")), "list");

    /// <summary>把文件 / 文件夹路径放进剪贴板；<paramref name="cut"/> = 粘贴时移动。</summary>
    [LtUnit("clipboard", Operation = "writeFiles", Summary = "把文件 / 文件夹路径放进剪贴板", Returns = "bool")]
    public bool SetFiles(IEnumerable<string> files, bool cut = false) =>
        _lt.Flag(_lt.Run("clipboard", ("operation", "writeFiles"), ("list", files), ("cut", cut)), "found");
}
