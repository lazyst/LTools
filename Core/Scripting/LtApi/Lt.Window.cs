namespace LTools.Features.Script;

/// <summary>窗口查找、激活、前台、消息、等待、关闭。</summary>
public sealed class LtWindow
{
    private readonly LtInvoke _lt;

    internal LtWindow(LtInvoke lt) => _lt = lt;

    /// <summary>按标题 / 进程名 / 类名查找窗口（至少填一个）。</summary>
    [LtUnit("window", Operation = "find", Summary = "按标题 / 进程名 / 类名查找窗口", Returns = "LtWindowInfo")]
    public LtWindowInfo Find(string? title = null, string? exe = null, string? className = null)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("window",
            ("operation", "find"), ("title", title), ("exe", exe), ("class", className));
        return new LtWindowInfo(
            _lt.Text(r, "title"), _lt.Text(r, "exe"), _lt.Flag(r, "found"),
            _lt.Flag(r, "active"), (long)_lt.Number(r, "handle"));
    }

    /// <summary>把窗口切到前台（按标题 / 进程名 / 类名）。</summary>
    [LtUnit("window", Operation = "activate", Summary = "把窗口切到前台", Returns = "bool")]
    public bool Activate(string? title = null, string? exe = null, string? className = null)
    {
        _lt.Run("window", ("operation", "activate"),
            ("title", title), ("exe", exe), ("class", className));
        return true;
    }

    /// <summary>窗口样式：置顶 / 透明度 / 鼠标穿透（留空 = 不动，同一项只能有一个入口）。</summary>
    [LtUnit("window", Operation = "style", Summary = "置顶 / 透明度 / 鼠标穿透（留空 = 不动），返回读回的状态", Returns = "LtWindowStyle")]
    public LtWindowStyle Style(string? title = null, string? exe = null, string? className = null,
        bool? topmost = null, int? opacity = null, bool? clickThrough = null)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("window",
            ("operation", "style"),
            ("title", title), ("exe", exe), ("class", className),
            ("topmost", Switch(topmost)), ("opacity", opacity), ("clickThrough", Switch(clickThrough)));
        return new LtWindowStyle(
            _lt.Flag(r, "topmost"), (int)Math.Round(_lt.Number(r, "opacity")), _lt.Flag(r, "clickThrough"));
    }

    private static string? Switch(bool? value) => value switch
    {
        true => "on",
        false => "off",
        null => null,
    };

    /// <summary>读当前前台窗口。</summary>
    [LtUnit("window", Operation = "foreground", Summary = "读当前前台窗口的标题与进程名", Returns = "LtWindowInfo")]
    public LtWindowInfo Foreground()
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("window", ("operation", "foreground"));
        return new LtWindowInfo(
            _lt.Text(r, "title"), _lt.Text(r, "exe"), _lt.Flag(r, "found"),
            _lt.Flag(r, "found"), (long)_lt.Number(r, "handle"));
    }

    /// <summary>向窗口发 Windows 消息并等待返回（默认 WM_CLOSE）。</summary>
    [LtUnit("window", Operation = "messageSend", Summary = "向窗口发 Windows 消息并等待返回，默认 WM_CLOSE", Returns = "bool")]
    public bool SendMessage(string? title = null, string? className = null, string? message = null,
        string? wParam = null, string? lParam = null, int? timeoutMs = null) =>
        _lt.Flag(_lt.Run("window", ("operation", "messageSend"),
            ("title", title), ("class", className), ("message", message),
            ("wParam", wParam), ("lParam", lParam), ("timeoutMs", timeoutMs)), "sent");

    /// <summary>向窗口投递 Windows 消息，发完就返回。</summary>
    [LtUnit("window", Operation = "messagePost", Summary = "向窗口投递 Windows 消息（不等待）", Returns = "bool")]
    public bool PostMessage(string? title = null, string? className = null, string? message = null,
        string? wParam = null, string? lParam = null) =>
        _lt.Flag(_lt.Run("window", ("operation", "messagePost"),
            ("title", title), ("class", className), ("message", message),
            ("wParam", wParam), ("lParam", lParam)), "sent");

    /// <summary>等窗口出现 / 消失 / 成为前台 / 最小化 / 恢复。</summary>
    [LtUnit("window", Operation = "wait", Summary = "等窗口出现 / 消失 / 前台 / 最小化 / 恢复；超时 false", Returns = "bool")]
    public bool Wait(string? title = null, string condition = "appear", int? timeoutMs = null,
        string? exe = null, string? className = null) =>
        _lt.Flag(_lt.Run("window", ("operation", "wait"),
            ("condition", condition), ("title", title), ("exe", exe), ("class", className),
            ("timeoutMs", timeoutMs)), "done");

    /// <summary>关闭窗口（WM_CLOSE）。</summary>
    [LtUnit("window", Operation = "messageClose", Summary = "关闭窗口（WM_CLOSE）", Returns = "bool")]
    public bool Close(string? title = null, string? className = null) =>
        _lt.Flag(_lt.Run("window", ("operation", "messageClose"),
            ("title", title), ("class", className)), "sent");
}
