namespace LTools.Features.Script;

/// <summary>前台应用里选中的文本 / 资源管理器里选中的文件。</summary>
public sealed class LtSelection
{
    private readonly LtInvoke _lt;

    internal LtSelection(LtInvoke lt) => _lt = lt;

    /// <summary>读取前台应用里当前选中的文本；没选中时是空串（外部应用与本产品自己的窗口都模拟 Ctrl+C 读取）。</summary>
    [LtUnit("input", Operation = "selection", Summary = "读取前台应用里选中的文本；没选中时为空串", Returns = "string")]
    public string GetText(int? timeoutMs = null) =>
        _lt.Text(_lt.Run("input", ("operation", "selection"), ("timeoutMs", timeoutMs)), "text");

    /// <summary>读取资源管理器 / 桌面里选中的文件与文件夹路径。</summary>
    [LtUnit("file", Operation = "selection", Summary = "读取资源管理器 / 桌面里选中的文件与文件夹路径", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> GetFiles() =>
        _lt.Items(_lt.Run("file", ("operation", "selection")), "list");
}
