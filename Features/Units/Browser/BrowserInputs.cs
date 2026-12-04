using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器动作单元共用的输入声明，避免 8 个单元各写一遍。</summary>
internal static class BrowserInputs
{
    public static InputSpec Session() => new(
        "session", "浏览器会话", ValueKind.text,
        Pickers: PickerKind.variable | PickerKind.clear,
        Description: "留空 = 最近连接的浏览器；也可以填 browser.status 输出的 session");

    public static InputSpec Locator() => new(
        "locator", "网页元素", ValueKind.text, Required: true,
        Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
        Description: "css=.item / xpath=//button / text=登录 / text~=登录 / role=button[name=\"保存\"] / testid=submit；末尾可加 >> nth=2");

    public static InputSpec Index() => new(
        "index", "取第几个", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(0), Advanced: true,
        Description: "0 = 用 locator 里的 nth；1 = 第一个");

    public static InputSpec Tab() => new(
        "tab", "标签页 id", ValueKind.text,
        Pickers: PickerKind.variable | PickerKind.clear,
        Description: "browser.open 返回的 tab；留空 = 当前活动标签");

    public static InputSpec Timeout(int defaultMs, string label = "最多等待毫秒") => new(
        "timeoutMs", label, ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(defaultMs),
        Description: "0 = 用单元默认值（元素类用设置里的默认超时）；-1 = 一直等（按停止热键结束）");

    public static InputSpec Interval() => new(
        "intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(200), Advanced: true,
        Description: "两次查找之间隔多久（50–5000）");
}
