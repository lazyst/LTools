namespace LTools.Features.Script;

/// <summary>提示、确认、输入、选择、文本编辑器。</summary>
public sealed class LtUi
{
    private readonly LtInvoke _lt;

    internal LtUi(LtInvoke lt) => _lt = lt;

    /// <summary>显示一条不阻塞的提示。</summary>
    [LtUnit("ui.toast", Summary = "显示一条不阻塞的提示", Returns = "void")]
    public void Notify(string text, string? title = null, int? durationMs = null) =>
        _lt.Run("ui.toast", ("text", text), ("title", title), ("durationMs", durationMs));

    /// <summary>弹确认框；按的是第一个按钮时为 true，超时 / 关窗为 false。</summary>
    [LtUnit("ui.confirm", Summary = "弹确认框，第一个按钮算肯定；超时 / 关窗为 false", Returns = "bool")]
    public bool Confirm(string text, string? title = null, string? buttons = null, int? timeoutMs = null) =>
        _lt.Flag(_lt.Run("ui.confirm",
            ("text", text), ("title", title), ("buttons", buttons), ("timeoutMs", timeoutMs)), "confirmed");

    /// <summary>弹输入框；取消 / 超时为 null。</summary>
    [LtUnit("ui.input", Summary = "弹输入框要一段文本；取消 / 超时为 null", Returns = "string?")]
    public string? Ask(string prompt, string? title = null, string? defaultValue = null, bool multiline = false)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("ui.input",
            ("prompt", prompt), ("title", title), ("defaultValue", defaultValue), ("multiline", multiline));
        return _lt.Flag(r, "found") ? _lt.Text(r, "text") : null;
    }

    /// <summary>让用户从候选里选一项；取消 / 超时为 null。</summary>
    [LtUnit("ui.select", Summary = "让用户从候选里选一项；取消 / 超时为 null", Returns = "string?")]
    public string? Select(string title, IEnumerable<string> options, string? text = null, int? timeoutMs = null)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("ui.select",
            ("title", title), ("options", options), ("text", text), ("timeoutMs", timeoutMs));
        return _lt.Flag(r, "found") ? _lt.Text(r, "value") : null;
    }

    /// <summary>让用户从候选里勾选多项；取消 / 超时为 null（点了确定但一项没勾 = 空数组）。</summary>
    /// <remarks><paramref name="preselect"/> 对应单元的 <c>checked</c>：与候选逐字相同的项预先勾上。</remarks>
    [LtUnit("ui.selectMany", Summary = "让用户从候选里勾选多项；取消 / 超时为 null", Returns = "string[]?")]
    public IReadOnlyList<string>? SelectMany(string title, IEnumerable<string> options,
        IEnumerable<string>? preselect = null, string? text = null, int? timeoutMs = null)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("ui.selectMany",
            ("title", title), ("options", options), ("checked", preselect), ("text", text),
            ("timeoutMs", timeoutMs));
        return _lt.Flag(r, "found") ? _lt.Items(r, "values") : null;
    }

    /// <summary>在编辑器式窗口里显示文本；<paramref name="wait"/> = 等用户关窗。</summary>
    [LtUnit("ui.textWindow", Summary = "在编辑器式窗口里显示文本，可等用户关窗", Returns = "bool")]
    public bool ShowText(string text, string? title = null, bool wait = false, string? language = null) =>
        _lt.Flag(_lt.Run("ui.textWindow",
            ("mode", "show"), ("text", text), ("title", title), ("wait", wait), ("language", language)), "found");

    /// <summary>弹声明式表单；确定后返回字段值与 found，取消 / 超时 found = false 且 values 为空对象。</summary>
    [LtUnit("ui.form", Summary = "弹声明式表单收集多个字段；取消 / 超时为 found = false", Returns = "LtFormResult")]
    public LtFormResult Form(string fields, string? title = null, int? timeoutMs = null)
    {
        IReadOnlyDictionary<string, LTools.Core.Actions.Value> r = _lt.Run("ui.form",
            ("fields", fields), ("title", title), ("timeoutMs", timeoutMs));
        return new LtFormResult(_lt.Raw(r, "values"), _lt.Flag(r, "found"));
    }

    /// <summary>显示 / 更新 / 关闭一扇带百分比的进度窗；不阻塞后续步骤。</summary>
    [LtUnit("ui.progress", Summary = "显示进度窗，同一复用键就地更新，不阻塞后续步骤", Returns = "bool")]
    public bool Progress(string? mode = null, double? value = null, string? text = null,
        string? title = null, string? key = null) =>
        _lt.Flag(_lt.Run("ui.progress",
            ("mode", mode), ("value", value), ("text", text), ("title", title), ("key", key)), "shown");
}
