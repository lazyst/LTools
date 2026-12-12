using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>截图、找字、找图、取像素、OCR。</summary>
public sealed class LtScreen
{
    private readonly LtInvoke _lt;

    internal LtScreen(LtInvoke lt) => _lt = lt;

    /// <summary>截图存成 png，返回文件路径；没取到图为空串。</summary>
    [LtUnit("screen.capture", Summary = "截图存成 png，返回文件路径", Returns = "string")]
    public string Capture(string mode = "screen", string? rect = null) =>
        _lt.Text(_lt.Run("screen.capture", ("mode", mode), ("rect", rect)), "file");

    /// <summary>截取指定窗口（被遮挡也能截），返回 png 路径。</summary>
    [LtUnit("screen.captureWindow", Summary = "截取指定窗口（被遮挡也能截），返回 png 路径", Returns = "string")]
    public string CaptureWindow(string? title = null, string? exe = null, string? className = null,
        string? target = null, int? delayMs = null) =>
        _lt.Text(_lt.Run("screen.captureWindow",
            ("title", title), ("exe", exe), ("class", className), ("target", target), ("delayMs", delayMs)), "path");

    /// <summary>在屏幕区域里找文字；没找到返回 null。</summary>
    [LtUnit("screen.findText", Summary = "在屏幕区域里找文字；没找到返回 null", Returns = "LtHit?")]
    public LtHit? FindText(string text, string? region = null, string? rect = null, bool all = false,
        int? timeoutMs = null)
    {
        IReadOnlyDictionary<string, Value> r = _lt.Run("screen.findText",
            ("text", text), ("region", region), ("rect", rect), ("all", all), ("timeoutMs", timeoutMs));
        if (!_lt.Flag(r, "found")) return null;

        Value list = _lt.Raw(r, "list");
        if (all && list.Kind == ValueKind.list && list.Items.Count > 0 &&
            list.Items[0].Kind == ValueKind.@object)
        {
            Value first = list.Items[0];
            return new LtHit(
                first.Members.TryGetValue("text", out Value? t) && t != null ? t.AsText() : _lt.Text(r, "text"),
                (int)Member(first, "x"), (int)Member(first, "y"),
                (int)Member(first, "w"), (int)Member(first, "h"));
        }

        return new LtHit(_lt.Text(r, "text"), (int)_lt.Number(r, "x"), (int)_lt.Number(r, "y"));
    }

    /// <summary>在屏幕区域里找模板图；没找到返回 null。</summary>
    [LtUnit("screen.findImage", Summary = "在屏幕区域里找模板图；没找到返回 null", Returns = "LtHit?")]
    public LtHit? FindImage(string image, string? region = null, string? rect = null, bool all = false,
        double? minScore = null, int? timeoutMs = null)
    {
        IReadOnlyDictionary<string, Value> r = _lt.Run("screen.findImage",
            ("image", image), ("region", region), ("rect", rect), ("all", all),
            ("minScore", minScore), ("timeoutMs", timeoutMs));
        if (!_lt.Flag(r, "found")) return null;

        Value list = _lt.Raw(r, "list");
        if (all && list.Kind == ValueKind.list && list.Items.Count > 0 &&
            list.Items[0].Kind == ValueKind.@object)
        {
            Value first = list.Items[0];
            return new LtHit("", (int)Member(first, "x"), (int)Member(first, "y"),
                (int)Member(first, "w"), (int)Member(first, "h"), Member(first, "score"));
        }

        return new LtHit("", (int)_lt.Number(r, "x"), (int)_lt.Number(r, "y"),
            0, 0, _lt.Number(r, "score"));
    }

    /// <summary>读屏幕某点的颜色（#RRGGBB）。</summary>
    [LtUnit("screen.pixel", Summary = "读屏幕某点的颜色（#RRGGBB）", Returns = "string")]
    public string Pixel(int x, int y) =>
        _lt.Text(_lt.Run("screen.pixel", ("x", x), ("y", y)), "color");

    /// <summary>识别一张图片里的文字。</summary>
    [LtUnit("screen.ocr", Summary = "识别一张图片里的文字", Returns = "string")]
    public string Ocr(string image, string? engine = null) =>
        _lt.Text(_lt.Run("screen.ocr", ("source", "image"), ("image", image), ("engine", engine)), "text");

    private static double Member(Value value, string key) =>
        value.Kind == ValueKind.@object &&
        value.Members.TryGetValue(key, out Value? member) && member != null
            ? member.AsNumber()
            : 0;
}
