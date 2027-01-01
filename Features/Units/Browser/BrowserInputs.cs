using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器模块（<c>browser</c>）共用的输入声明；按操作收起由派生 operation 驱动。</summary>
internal static class BrowserInputs
{
    private static readonly string[] OpenModes = { "auto", "foreground", "background" };

    private static readonly Dictionary<string, string> OpenModeLabels = new()
    {
        ["auto"] = "跟随设置",
        ["foreground"] = "前台（切过去）",
        ["background"] = "后台（不抢焦点）",
    };

    private static readonly string[] Conditions =
    {
        "exists", "visible", "hidden", "text", "url", "count",
    };

    private static readonly Dictionary<string, string> ConditionLabels = new()
    {
        ["exists"] = "元素出现",
        ["visible"] = "元素可见",
        ["hidden"] = "元素消失 / 不可见",
        ["text"] = "文本包含",
        ["url"] = "地址包含",
        ["count"] = "元素数量等于",
    };

    private static readonly string[] Positions = { "top", "center", "bottom" };

    private static readonly Dictionary<string, string> PositionLabels = new()
    {
        ["top"] = "顶部",
        ["center"] = "中间",
        ["bottom"] = "底部",
    };

    private static readonly string[] Worlds = { "MAIN", "ISOLATED" };

    private static readonly Dictionary<string, string> WorldLabels = new()
    {
        ["MAIN"] = "网页环境（MAIN）",
        ["ISOLATED"] = "扩展环境（ISOLATED）",
    };

    private static readonly string[] Targets = { "visible", "element", "full" };

    private static readonly Dictionary<string, string> TargetLabels = new()
    {
        ["visible"] = "当前视口",
        ["element"] = "网页元素",
        ["full"] = "整页（滚动拼接）",
    };

    private static readonly string[] Formats = { "png", "jpeg" };

    private static readonly Dictionary<string, string> FormatLabels = new()
    {
        ["png"] = "PNG",
        ["jpeg"] = "JPEG",
    };

    private static readonly string[] SameSites = { "unspecified", "lax", "strict", "no_restriction" };

    private static readonly Dictionary<string, string> SameSiteLabels = new()
    {
        ["unspecified"] = "不指定",
        ["lax"] = "Lax",
        ["strict"] = "Strict",
        ["no_restriction"] = "None",
    };

    /// <summary>网页元素定位器：多数元素操作必填；press / scroll / wait / screenshot / getHtml 可留空。</summary>
    public const string LocatorVisible =
        "operation in ('click','hover','focus','type','press','select','check','scroll','upload','download'," +
        "'getText','getValue','getAttribute','getCount','getHtml') || " +
        "operation == 'wait' && condition in ('exists','visible','hidden','text','count') || " +
        "operation == 'screenshot' && target == 'element'";

    /// <summary>比较值 / 下拉选项 / Cookie 值：只在需要它的操作与条件下出现。</summary>
    public const string ValueVisible =
        "operation in ('select','setCookie') || operation == 'wait' && condition in ('text','url','count')";

    public static InputSpec Session() => new(
        "session", "浏览器会话", ValueKind.text,
        Pickers: PickerKind.variable | PickerKind.clear,
        Description: "留空 = 最近连接的浏览器；也可以填 browser 的 status 操作输出的 session",
        SpecialValues: SpecialValueList.Of(("最近连接的浏览器", "", "留空时用最近一个会话")));

    public static InputSpec Locator() => new(
        "locator", "网页元素", ValueKind.text,
        VisibleWhen: LocatorVisible,
        Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
        Description: "css=.item / xpath=//button / text=登录 / text~=登录 / role=button[name=\"保存\"] / role=button[name~=\"保存\"] / testid=submit / label=用户名 / placeholder=请输入手机号；末尾可加 >> nth=2；按操作可留空");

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
        Description: "browser 的 open 操作返回的 tab；留空 = 最近打开 / 切换的标签，都没有才用窗口的活动标签",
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

    public static InputSpec Timeout() => new(
        "timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(0),
        Description: "0 = 用该操作默认值（元素类用设置里的默认超时）；-1 = 一直等（按停止热键结束）",
        SpecialValues: SpecialValueList.Of(
            ("用默认值", "0", "元素类用设置里的默认超时"),
            ("一直等", "-1", "按停止热键结束")));

    public static InputSpec Interval() => new(
        "intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
        Default: Value.FromNumber(200), Advanced: true,
        Description: "两次查找之间隔多久（50–5000）");

    public static IReadOnlyList<InputSpec> All() => new[]
    {
        Session(),
        new InputSpec("browser", "浏览器", ValueKind.text, InputEditor.text,
            Description: "chrome / edge / brave / vivaldi / chromium；留空 = 设置里的默认浏览器",
            SpecialValues: SpecialValueList.Of(("设置里的默认浏览器", "", null))),
        new InputSpec("profile", "Profile", ValueKind.text,
            Description: "扩展握手里的环境名；留空 = 不限",
            SpecialValues: SpecialValueList.Of(("不限（任意 Profile）", "", null))),
        new InputSpec("url", "网址", ValueKind.text, InputEditor.text,
            Description: "完整地址，要带 http:// 或 https://；也可以打开 file:// / about:；Cookie 操作留空 = 最近打开的标签"),
        new InputSpec("newTab", "新标签页", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "勾上 = 新标签打开；不勾 = 当前标签跳转"),
        new InputSpec("active", "前台 / 后台", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("auto"), Options: OpenModes, Labels: OpenModeLabels,
            Description: "后台 = 不切换正在看的标签、不抬窗口；跟随设置 = 用设置里的「打开网页默认后台」"),
        new InputSpec("waitLoad", "等加载完成", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "等到标签页 status = complete 再继续"),
        new InputSpec("bypassCache", "跳过缓存", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false)),
        Tab(),
        Locator(),
        Index(),
        Timeout(),
        Interval(),
        Follow(),
        new InputSpec("key", "按键", ValueKind.text, InputEditor.text, Required: true,
            Description: "Enter / Tab / Escape / Backspace / ArrowUp…；组合键写 Ctrl+A、Shift+Tab"),
        new InputSpec("text", "要填的文字", ValueKind.text, InputEditor.text,
            Description: "可以拼变量；留空 + 勾「先清空」= 清空输入框"),
        new InputSpec("clearFirst", "先清空", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "不勾 = 在现有内容后面追加"),
        new InputSpec("value", "值", ValueKind.text, InputEditor.text,
            VisibleWhen: ValueVisible,
            Description: "按操作解释：下拉选项（必填，先按 value 精确匹配，再按文字）/ 等待比较值 / Cookie 值"),
        new InputSpec("condition", "等什么", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("exists"), Options: Conditions, Labels: ConditionLabels,
            Description: "等待类超时只把 done 置 false，不中断动作；要用失败请配「失败时停止」"),
        new InputSpec("to", "滚到", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("center"), Options: Positions, Labels: PositionLabels,
            Description: "元素用块对齐；页面只用顶部 / 底部"),
        new InputSpec("checked", "勾上", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "不勾 = 取消选中"),
        new InputSpec("paths", "文件路径", ValueKind.text, InputEditor.multiline, Required: true,
            Description: "一行一个；可以写绝对路径或相对当前工作目录的路径"),
        new InputSpec("urlContains", "地址包含", ValueKind.text, InputEditor.text,
            Description: "留空 = 任意地址；如 /api/orders",
            SpecialValues: SpecialValueList.Of(("任意地址", "", null))),
        new InputSpec("status", "状态码", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0), Advanced: true,
            Description: "0 = 任意状态码；100–599",
            SpecialValues: SpecialValueList.Of(("任意状态码", "0", null))),
        new InputSpec("attribute", "属性名", ValueKind.text, InputEditor.text, Required: true,
            Description: "如 href / value / data-id；勾「JS 属性」时读 el[属性名]"),
        new InputSpec("property", "JS 属性", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false),
            Description: "不勾 = getAttribute；勾上 = 直接读 DOM 属性（如 checked、selectedIndex）"),
        new InputSpec("outer", "包含元素本身", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false),
            Description: "不勾 = innerHTML；勾上 = outerHTML"),
        new InputSpec("maxChars", "最多字符", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(200000), Advanced: true,
            Description: "默认 20 万，最多 400 万；超出会截断"),
        new InputSpec("code", "JavaScript", ValueKind.text, InputEditor.code, Required: true, Raw: true,
            Description: "最后一个表达式的结果会返回；可以用 Promise（等待解析）"),
        new InputSpec("world", "执行环境", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("MAIN"), Options: Worlds, Labels: WorldLabels,
            Description: "MAIN = 能访问网页自己的 JS 变量，但受页面 CSP；ISOLATED = 扩展隔离环境"),
        new InputSpec("awaitPromise", "等待 Promise", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "脚本返回 Promise 时等它解析完再继续"),
        new InputSpec("target", "截什么", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("visible"), Options: Targets, Labels: TargetLabels),
        new InputSpec("format", "格式", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("png"), Options: Formats, Labels: FormatLabels),
        new InputSpec("quality", "JPEG 质量", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(90), Advanced: true,
            Description: "1–100，只对 jpeg 有效"),
        new InputSpec("outputPath", "保存到", ValueKind.text, InputEditor.text,
            Description: "留空 = 数据根 browser/shots/；填目录则自动命名，填文件名则直接用它",
            SpecialValues: SpecialValueList.Of(("默认目录（自动命名）", "", null))),
        new InputSpec("name", "名称", ValueKind.text, InputEditor.text, Required: true,
            Description: "Cookie 名称"),
        new InputSpec("domain", "域", ValueKind.text, InputEditor.text, Advanced: true),
        new InputSpec("path", "路径", ValueKind.text, InputEditor.text, Advanced: true,
            Default: Value.FromText("/")),
        new InputSpec("sameSite", "SameSite", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("unspecified"), Options: SameSites, Labels: SameSiteLabels, Advanced: true),
        new InputSpec("secure", "Secure", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false), Advanced: true),
        new InputSpec("httpOnly", "HttpOnly", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false), Advanced: true),
        new InputSpec("expirationDays", "有效天数", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0), Advanced: true,
            Description: "0 = 会话 Cookie",
            SpecialValues: SpecialValueList.Of(("会话 Cookie", "0", "浏览器关闭即失效"))),
        new InputSpec("itemLocator", "每一项", ValueKind.text, Required: true,
            Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
            Description: "重复元素的选择器，如 css=.card / css=table tbody tr"),
        new InputSpec("fields", "字段映射", ValueKind.text, InputEditor.multiline, Required: true,
            Description: "JSON 文本（字符串）：提取列表时键 = 输出字段名、值 = 相对选择器（a@href 读属性）；填表时键 = 选择器、值 = 要填的内容",
            Language: CodeLanguage.json),
        new InputSpec("limit", "最多几条", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(100), Advanced: true,
            Description: "1–5000；默认 100"),
    };
}
