using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器动作单元共用的输入声明，避免 8 个单元各写一遍。</summary>
internal static class BrowserInputs
{
    public static InputSpec Session() => new(
        "session", "浏览器会话", ValueKind.text,
        Pickers: PickerKind.variable | PickerKind.clear,
        Description: "留空 = 最近连接的浏览器；也可以填 browser.status 输出的 session",
        SpecialValues: SpecialValueList.Of(("最近连接的浏览器", "", "留空时用最近一个会话")));

    public static InputSpec Locator() => new(
        "locator", "网页元素", ValueKind.text, Required: true,
        Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
        Description: "css=.item / xpath=//button / text=登录 / text~=登录 / role=button[name=\"保存\"] / role=button[name~=\"保存\"] / testid=submit / label=用户名 / placeholder=请输入手机号；末尾可加 >> nth=2");

    public static InputSpec Index() => new(
        "index", "取第几个", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(0), Advanced: true,
        Description: "0 = 用 locator 里的 nth（多匹配时优先可见可操作）；1 = 精确第一个",
        SpecialValues: SpecialValueList.Of(
            ("用 locator 里的 nth", "0", "不覆盖 locator 末尾的 >> nth"),
            ("第一个", "1", null)));

    public static InputSpec Tab() => new(
        "tab", "标签页 id", ValueKind.text,
        Pickers: PickerKind.variable | PickerKind.clear,
        Description: "browser.open 返回的 tab；留空 = 最近打开 / 切换的标签，都没有才用窗口的活动标签",
        SpecialValues: SpecialValueList.Of(("最近打开的标签", "", null)));

    /// <summary>
    /// 「跟随新标签页」：点击 / 按键 / 脚本会开新标签页时，后续步骤跟不跟过去。
    /// 默认不跟：新标签页压在后台，你的页面和当前标签都不动。
    /// 跟随时，如果你正看着被点的页面，新标签会接上；动作在后台标签上跑时仍留在后台。
    /// </summary>
    public static InputSpec Follow() => new(
        "follow", "跟随新标签页", ValueKind.@bool, InputEditor.boolean,
        Default: Value.FromBool(false),
        Description: "这一步打开新标签页（target=_blank / window.open）时，后续步骤跟到新页面；"
                     + "你正看着被点的页面时，新标签会切到眼前，后台标签上的操作不会抢视图。"
                     + "不勾 = 留在当前标签，新标签页压回后台、你的页面不动");

    public static InputSpec Timeout(int defaultMs, string label = "最多等待毫秒") => new(
        "timeoutMs", label, ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(defaultMs),
        Description: "0 = 用单元默认值（元素类用设置里的默认超时）；-1 = 一直等（按停止热键结束）",
        SpecialValues: SpecialValueList.Of(
            ("用默认值", "0", "元素类用设置里的默认超时"),
            ("一直等", "-1", "按停止热键结束")));

    public static InputSpec Interval() => new(
        "intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(200), Advanced: true,
        Description: "两次查找之间隔多久（50–5000）");
}
