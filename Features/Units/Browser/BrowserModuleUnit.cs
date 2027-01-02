using System.Text;
using LTools.Core.Actions;

namespace LTools.Features.Units.Browser;

/// <summary>
/// 浏览器模块（<c>browser</c>）：连接 / 打开页面、标签页、网页元素操作与读取、等待、脚本、
/// 截图、上传下载、Cookie、拾取与批量提取 / 填表。
/// </summary>
public sealed partial class BrowserModuleUnit : IStepUnit, IValidatingUnit
{
    private static readonly ActionErrorKind[] BrowserFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"browser\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description, string example, bool human = false, string[]? keywords = null) => new(
        key, label, inputs, outputs, UnitKind.action, RequiresHuman: human, BrowserFailures,
        Probeable: false, keywords ?? new[] { label, key }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser",
        Name = "浏览器",
        Category = "网络与浏览器",
        Icon = "globe",
        Description = "控制已登录的浏览器：连接 / 打开页面、标签页、点击输入、读取、等待、脚本、截图、上传下载、Cookie、拾取与批量提取 / 填表",
        Kind = UnitKind.action,
        DefaultOperation = "status",
        Operations = new[]
        {
            Op("status", "浏览器状态", Array.Empty<string>(), new[] { "browsers", "count" },
                "列出已连接的浏览器扩展（浏览器 / profile / 版本）；没有时提示怎么安装扩展",
                Ex("status"), keywords: new[] { "浏览器状态", "status", "已连接浏览器" }),
            Op("attach", "连接浏览器", new[] { "browser", "profile", "timeoutMs" },
                new[] { "session", "browser", "version", "extension" },
                "连接一个已启用扩展的浏览器；后续步骤用返回的 session，留空则自动用最近一个",
                Ex("attach", ("browser", "\"chrome\"")),
                keywords: new[] { "连接浏览器", "attach", "会话" }),
            Op("open", "打开网页", new[] { "session", "url", "newTab", "active", "waitLoad", "timeoutMs" },
                new[] { "tab", "url", "title", "session" },
                "用用户已登录的浏览器打开网址；返回标签页 id 与最终地址。浏览器没有窗口时开一个新窗口。" +
                "可以设成后台打开：不切换你正在看的标签、不把窗口抬到前台",
                Ex("open", ("url", "\"https://example.com\""), ("newTab", "true")),
                keywords: new[] { "打开网页", "open", "navigate", "打开网址" }),
            Op("newWindow", "新建浏览器窗口", new[] { "session", "url", "waitLoad", "timeoutMs" },
                new[] { "tab", "url", "title", "windowId", "session" },
                "开一个新浏览器窗口并打开网址；返回新窗口里的标签页",
                Ex("newWindow", ("url", "\"https://example.com\"")),
                keywords: new[] { "新建浏览器窗口", "newWindow", "窗口" }),
            Op("close", "断开浏览器", new[] { "session" }, new[] { "closed" },
                "断开 LTools 与浏览器的连接；浏览器与标签页保持不动",
                Ex("close"), keywords: new[] { "断开浏览器", "close", "断开" }),
            Op("closeTab", "关闭标签页", new[] { "session", "tab", "timeoutMs" },
                new[] { "closed", "tab" },
                "关闭指定标签页；留空 = 最近打开 / 切换的标签（都没有才用活动标签）",
                Ex("closeTab", ("tab", "\"1\"")), keywords: new[] { "关闭标签页", "closeTab" }),
            Op("listTabs", "列出浏览器标签页", new[] { "session" }, new[] { "tabs", "count" },
                "列出所有窗口里的标签页（id / 标题 / 地址 / 是否活动）",
                Ex("listTabs"), keywords: new[] { "列出浏览器标签页", "listTabs", "标签页" }),
            Op("activateTab", "切换浏览器标签页", new[] { "session", "tab", "timeoutMs" },
                new[] { "tab", "url", "title", "status" },
                "激活指定标签页并把它所在窗口带到前台；留空 = 当前活动标签",
                Ex("activateTab", ("tab", "\"1\"")), keywords: new[] { "切换浏览器标签页", "activateTab" }),
            Op("reload", "刷新网页", new[] { "session", "tab", "bypassCache", "waitLoad", "timeoutMs" },
                new[] { "tab", "url", "title", "status" },
                "刷新指定标签页；可跳过缓存并等加载完成",
                Ex("reload", ("bypassCache", "true")), keywords: new[] { "刷新网页", "reload", "刷新" }),
            Op("back", "网页后退", new[] { "session", "tab", "waitLoad", "timeoutMs" },
                new[] { "tab", "url", "title", "status" },
                "让指定标签页后退一页；可等加载完成",
                Ex("back"), keywords: new[] { "网页后退", "back", "后退" }),
            Op("click", "点击网页元素",
                new[] { "session", "tab", "locator", "index", "timeoutMs", "intervalMs", "follow" },
                new[] { "found", "count", "x", "y", "tag", "text" },
                "按选择器找到网页元素并点击；找不到 / 不可见 / 被禁用就是这一步失败",
                Ex("click", ("locator", "\"css=#submit\"")),
                keywords: new[] { "点击网页元素", "click", "点网页" }),
            Op("hover", "悬停网页元素", new[] { "session", "tab", "locator", "timeoutMs", "intervalMs" },
                new[] { "found", "count", "tag", "text", "x", "y" },
                "把鼠标移到网页元素上，触发前端框架的悬停菜单 / 提示",
                Ex("hover", ("locator", "\"css=.menu\"")),
                keywords: new[] { "悬停网页元素", "hover", "悬停" }),
            Op("focus", "聚焦网页元素", new[] { "session", "tab", "locator", "timeoutMs", "intervalMs" },
                new[] { "focused", "tag", "count" },
                "把焦点放到输入框 / 按钮上，便于后续按键",
                Ex("focus", ("locator", "\"css=#user\"")),
                keywords: new[] { "聚焦网页元素", "focus", "聚焦" }),
            Op("type", "填写网页输入框",
                new[] { "session", "tab", "locator", "text", "clearFirst", "timeoutMs", "intervalMs" },
                new[] { "value", "tag", "count" },
                "按选择器找到输入框并填写；默认先清空，派发 input / change 让前端框架收到",
                Ex("type", ("locator", "\"css=#user\""), ("text", "\"demo\"")),
                keywords: new[] { "填写网页输入框", "type", "输入文本" }),
            Op("press", "网页按键",
                new[] { "session", "tab", "key", "locator", "timeoutMs", "intervalMs", "follow" },
                new[] { "key", "tag", "defaultPrevented" },
                "向网页发送一次按键（Enter / Tab / Escape / Ctrl+A 等）；可先定位元素，留空 = 当前焦点",
                Ex("press", ("key", "\"Enter\"")),
                keywords: new[] { "网页按键", "press", "按键" }),
            Op("select", "选择下拉选项",
                new[] { "session", "tab", "locator", "value", "timeoutMs", "intervalMs" },
                new[] { "value", "text", "index", "count" },
                "按 value 或显示文字选择 <select> 的选项，派发 input / change",
                Ex("select", ("locator", "\"css=#city\""), ("value", "\"sh\"")),
                keywords: new[] { "选择下拉选项", "select", "下拉" }),
            Op("check", "勾选网页控件",
                new[] { "session", "tab", "locator", "checked", "timeoutMs", "intervalMs" },
                new[] { "checked", "tag", "text", "count" },
                "勾上 / 取消复选框、单选按钮；派发 input / change",
                Ex("check", ("locator", "\"css=#agree\"")),
                keywords: new[] { "勾选网页控件", "check", "复选框" }),
            Op("scroll", "滚动网页",
                new[] { "session", "tab", "locator", "to", "timeoutMs", "intervalMs" },
                new[] { "scrolled", "x", "y", "tag" },
                "把网页滚到顶部 / 底部，或把指定元素滚到可见位置",
                Ex("scroll", ("to", "\"bottom\"")),
                keywords: new[] { "滚动网页", "scroll", "滚动" }),
            Op("upload", "上传网页文件",
                new[] { "session", "tab", "locator", "paths", "timeoutMs", "intervalMs" },
                new[] { "count", "names", "totalBytes" },
                "把本机文件写进 <input type=file> 并派发 change（不弹系统选择框）；单次总量最多 48 MB",
                Ex("upload", ("locator", "\"css=#file\""), ("paths", "\"files/a.txt\"")),
                keywords: new[] { "上传网页文件", "upload", "上传" }),
            Op("download", "下载网页文件",
                new[] { "session", "tab", "locator", "index", "timeoutMs", "intervalMs" },
                new[] { "path", "bytes", "id", "state", "url" },
                "点击会触发下载的链接 / 按钮，等浏览器落盘；输出文件路径与字节数",
                Ex("download", ("locator", "\"css=a.export\"")),
                keywords: new[] { "下载网页文件", "download", "下载" }),
            Op("wait", "等待网页状态",
                new[] { "session", "tab", "condition", "locator", "value", "timeoutMs", "intervalMs" },
                new[] { "done", "count", "text", "url", "elapsedMs", "lastReason" },
                "等元素出现 / 可见 / 隐藏、文本或地址包含、元素数量等于；超时不报错，输出 done = false",
                Ex("wait", ("condition", "\"visible\""), ("locator", "\"css=.result\"")),
                keywords: new[] { "等待网页状态", "wait", "等待元素" }),
            Op("waitResponse", "等待网页响应",
                new[] { "session", "urlContains", "status", "tab", "timeoutMs", "intervalMs" },
                new[] { "url", "status", "method", "type", "elapsedMs" },
                "等当前标签发出一个匹配地址 / 状态码的网络响应；超时按失败处理",
                Ex("waitResponse", ("urlContains", "\"/api/orders\"")),
                keywords: new[] { "等待网页响应", "waitResponse", "响应" }),
            Op("getText", "读取网页文本",
                new[] { "session", "tab", "locator", "index", "timeoutMs", "intervalMs" },
                new[] { "text", "values", "count" },
                "按选择器读取网页元素的可见文本；输出第一个值和全部值的列表",
                Ex("getText", ("locator", "\"css=.message\"")),
                keywords: new[] { "读取网页文本", "getText", "取文本" }),
            Op("getValue", "读取网页值", new[] { "session", "tab", "locator", "timeoutMs", "intervalMs" },
                new[] { "value", "count" },
                "读取输入框的 value / 复选框的选中状态 / 普通元素的可见文本",
                Ex("getValue", ("locator", "\"css=#user\"")),
                keywords: new[] { "读取网页值", "getValue", "读值" }),
            Op("getAttribute", "读取网页属性",
                new[] { "session", "tab", "locator", "attribute", "property", "timeoutMs", "intervalMs" },
                new[] { "value", "values", "count" },
                "读取网页元素的属性（attribute）或 JS 属性（property）；输出第一个值和全部值",
                Ex("getAttribute", ("locator", "\"css=a.next\""), ("attribute", "\"href\"")),
                keywords: new[] { "读取网页属性", "getAttribute", "属性" }),
            Op("getCount", "数网页元素", new[] { "session", "tab", "locator", "timeoutMs" },
                new[] { "count", "found" },
                "按选择器数网页元素匹配数量；找不到返回 0（不是失败）",
                Ex("getCount", ("locator", "\"css=.item\"")),
                keywords: new[] { "数网页元素", "getCount", "数量" }),
            Op("getHtml", "读取网页 HTML",
                new[] { "session", "tab", "locator", "outer", "maxChars", "timeoutMs", "intervalMs" },
                new[] { "html", "length", "truncated", "tag", "count" },
                "读取整页或指定元素的 innerHTML / outerHTML；超过上限会截断并标记",
                Ex("getHtml", ("locator", "\"css=#app\"")),
                keywords: new[] { "读取网页 HTML", "getHtml", "HTML" }),
            Op("script", "执行网页脚本",
                new[] { "session", "tab", "code", "world", "awaitPromise", "follow", "timeoutMs" },
                new[] { "result", "json" },
                "在网页里执行一段 JavaScript，返回字符串 / 数字 / 布尔 / 对象 / 数组；受页面 CSP 限制",
                Ex("script", ("code", "\"document.title\"")),
                keywords: new[] { "执行网页脚本", "script", "JavaScript" }),
            Op("screenshot", "网页截图",
                new[] { "session", "tab", "target", "locator", "format", "quality", "outputPath", "timeoutMs" },
                new[] { "path", "width", "height", "bytes", "target" },
                "截当前视口 / 指定元素 / 整页（滚动拼接）；保存为图片并输出路径",
                Ex("screenshot", ("target", "\"visible\"")),
                keywords: new[] { "网页截图", "screenshot", "截图" }),
            Op("pick", "拾取网页元素", new[] { "session", "tab", "timeoutMs" },
                new[] { "locator", "css", "matches", "tag", "text", "id", "className", "candidates" },
                "在网页上悬停高亮、点击选中一个元素，返回生成的定位器；Esc 取消",
                Ex("pick"), human: true, keywords: new[] { "拾取网页元素", "pick", "拾取" }),
            Op("getCookies", "读取网页 Cookie", new[] { "session", "url", "timeoutMs" },
                new[] { "cookies", "count", "url" },
                "读取指定网址（默认当前标签）的 Cookie；值按原样输出，注意别写进日志",
                Ex("getCookies"), keywords: new[] { "读取网页 Cookie", "getCookies", "Cookie" }),
            Op("setCookie", "写入网页 Cookie",
                new[]
                {
                    "session", "name", "value", "url", "domain", "path", "sameSite", "secure", "httpOnly",
                    "expirationDays", "timeoutMs",
                },
                new[] { "cookie", "name" },
                "设置一个 Cookie（URL 默认当前标签）；域名 / 路径 / SameSite 可留空",
                Ex("setCookie", ("name", "\"sid\""), ("value", "\"demo\"")),
                keywords: new[] { "写入网页 Cookie", "setCookie", "写 Cookie" }),
            Op("deleteCookies", "删除网页 Cookie", new[] { "session", "name", "url", "timeoutMs" },
                new[] { "removed", "name" },
                "按名称删除指定网址（默认当前标签）的 Cookie",
                Ex("deleteCookies", ("name", "\"sid\"")),
                keywords: new[] { "删除网页 Cookie", "deleteCookies", "删 Cookie" }),
            Op("extractList", "提取网页列表",
                new[] { "session", "tab", "itemLocator", "fields", "limit", "timeoutMs" },
                new[] { "items", "count", "total" },
                "按「一项」选择器找重复元素，再按字段映射批量取值；字段写成 JSON，如 {\"标题\":\".title\",\"链接\":\"a@href\"}",
                Ex("extractList", ("itemLocator", "\"css=.item\""), ("fields", "\"{\\\"title\\\":\\\".title\\\"}\"")),
                keywords: new[] { "提取网页列表", "extractList", "抓列表" }),
            Op("fillForm", "填写网页表单",
                new[] { "session", "tab", "fields", "timeoutMs" },
                new[] { "filled", "missing", "count" },
                "按 JSON 映射一次填多个字段；自动识别输入框 / 下拉 / 复选框，缺的字段会列在输出里",
                Ex("fillForm", ("fields", "\"{\\\"#name\\\":\\\"张三\\\"}\"")),
                keywords: new[] { "填写网页表单", "fillForm", "填表" }),
        },
        Inputs = BrowserInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("browsers", "已连接的浏览器", ValueKind.list, "browsers",
                Description: "每项含 browser / profile / session / version / extension / pid"),
            new OutputSpec("count", "数量", ValueKind.number,
                Description: "数量 / 匹配数 / 文件数 / 已填或提取条数"),
            new OutputSpec("session", "会话", ValueKind.text, "browserSession",
                Description: "传给后续浏览器步骤；留空时用最近一个"),
            new OutputSpec("browser", "浏览器", ValueKind.text, "browserName"),
            new OutputSpec("version", "浏览器桥版本", ValueKind.text),
            new OutputSpec("extension", "扩展版本", ValueKind.text),
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl",
                Description: "页面 / 响应 / 查询的地址"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
            new OutputSpec("windowId", "窗口", ValueKind.number, "windowId"),
            new OutputSpec("closed", "已关闭 / 已断开", ValueKind.@bool),
            new OutputSpec("tabs", "标签页列表", ValueKind.list, "tabs",
                Description: "每项含 id / windowId / active / url / title / status"),
            new OutputSpec("status", "状态", null,
                Description: "标签页加载状态（文本）或等待到的响应状态码（数字）"),
            new OutputSpec("found", "已找到 / 至少一个", ValueKind.@bool),
            new OutputSpec("x", "X", ValueKind.number, "clickX"),
            new OutputSpec("y", "Y", ValueKind.number, "clickY"),
            new OutputSpec("tag", "标签名", ValueKind.text,
                Description: "元素 / 焦点元素的标签名"),
            new OutputSpec("text", "文本", ValueKind.text, "pageText",
                Description: "元素文本 / 读取结果 / 选中文字"),
            new OutputSpec("focused", "已聚焦", ValueKind.@bool),
            new OutputSpec("value", "值", ValueKind.text, "pageValue",
                Description: "填完 / 选中 / 读取到的值"),
            new OutputSpec("key", "按键", ValueKind.text),
            new OutputSpec("defaultPrevented", "页面已拦截", ValueKind.@bool),
            new OutputSpec("values", "全部值", ValueKind.list),
            new OutputSpec("index", "序号", ValueKind.number),
            new OutputSpec("checked", "当前选中", ValueKind.@bool),
            new OutputSpec("scrolled", "已滚动", ValueKind.@bool),
            new OutputSpec("names", "文件名", ValueKind.list),
            new OutputSpec("totalBytes", "总字节", ValueKind.number),
            new OutputSpec("path", "文件路径", ValueKind.text, "shotPath"),
            new OutputSpec("bytes", "字节数", ValueKind.number),
            new OutputSpec("id", "id / 下载 id", null),
            new OutputSpec("state", "状态", ValueKind.text),
            new OutputSpec("done", "已达成", ValueKind.@bool, "waitDone"),
            new OutputSpec("elapsedMs", "等了多久", ValueKind.number),
            new OutputSpec("lastReason", "最后原因", ValueKind.text,
                Description: "没等到时最后一次没达成的原因（如不可见 / 被遮挡 / 没有找到元素）"),
            new OutputSpec("method", "方法", ValueKind.text),
            new OutputSpec("type", "资源类型", ValueKind.text),
            new OutputSpec("html", "HTML", ValueKind.text, "pageHtml"),
            new OutputSpec("length", "原始长度", ValueKind.number),
            new OutputSpec("truncated", "已截断", ValueKind.@bool),
            new OutputSpec("result", "结果", null, "scriptResult",
                Description: "脚本返回值（文本 / 数字 / 布尔 / 对象 / 数组）；对象 / 数组可直接 .成员 / [0] 取值"),
            new OutputSpec("json", "JSON", ValueKind.text,
                Description: "返回值的 JSON 文本；不可序列化时为空"),
            new OutputSpec("width", "宽", ValueKind.number),
            new OutputSpec("height", "高", ValueKind.number),
            new OutputSpec("target", "截取方式", ValueKind.text),
            new OutputSpec("locator", "定位器", ValueKind.text, "pickedLocator",
                Description: "直接填进其他网页步骤的「网页元素」"),
            new OutputSpec("css", "CSS 选择器", ValueKind.text),
            new OutputSpec("matches", "匹配数量", ValueKind.number),
            new OutputSpec("className", "class", ValueKind.text),
            new OutputSpec("candidates", "其他候选", ValueKind.list,
                Description: "可选的多套候选定位器（每项含 kind / locator / matches）"),
            new OutputSpec("cookies", "Cookie 列表", ValueKind.list, "cookies",
                Description: "每项含 name / value / domain / path / secure / httpOnly / sameSite / session / expirationDate"),
            new OutputSpec("cookie", "Cookie", ValueKind.@object, "cookie"),
            new OutputSpec("name", "名称", ValueKind.text),
            new OutputSpec("removed", "已删除", ValueKind.@bool),
            new OutputSpec("items", "提取结果", ValueKind.list, "extracted",
                Description: "每项是一个对象，键与字段映射一致"),
            new OutputSpec("total", "匹配总数", ValueKind.number),
            new OutputSpec("filled", "已填字段", ValueKind.list, "filledFields"),
            new OutputSpec("missing", "失败字段", ValueKind.list),
        },
    };

    // 旧单元里必填、合并成共享参数后由操作级校验补上的三组：url / locator / value。
    private static readonly Dictionary<string, string[]> RequiredByOperation =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["open"] = new[] { "url" },
            ["newWindow"] = new[] { "url" },
            ["click"] = new[] { "locator" },
            ["hover"] = new[] { "locator" },
            ["focus"] = new[] { "locator" },
            ["type"] = new[] { "locator" },
            ["select"] = new[] { "locator", "value" },
            ["check"] = new[] { "locator" },
            ["upload"] = new[] { "locator" },
            ["download"] = new[] { "locator" },
            ["getText"] = new[] { "locator" },
            ["getValue"] = new[] { "locator" },
            ["getAttribute"] = new[] { "locator" },
            ["getCount"] = new[] { "locator" },
        };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? literal = ProgramWalker.LiteralText(ctx.Step, "operation");
        if (literal == null) return;   // 缺省 / 变量操作交给运行时，默认 status 没有必填输入
        string op = literal.Trim();
        if (op.Length == 0) op = ctx.Spec.DefaultOperation ?? "";
        if (!RequiredByOperation.TryGetValue(op, out string[]? required)) return;

        foreach (string key in required)
        {
            InputSpec? input = ctx.Spec.Inputs.FirstOrDefault(item =>
                string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            string label = input?.Label ?? key;
            if (!ctx.Step.In.TryGetValue(key, out StepArg? arg))
                ctx.Error(key, $"缺少必填参数「{label}」");
            else if (arg.IsEmpty)
                ctx.Error(key, $"必填参数「{label}」还是空的");
        }
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "status": ExecuteStatus(ctx); break;
            case "attach": ExecuteAttach(ctx, args); break;
            case "open": ExecuteOpen(ctx, args); break;
            case "newWindow": ExecuteNewWindow(ctx, args); break;
            case "close": ExecuteClose(ctx, args); break;
            case "closeTab": ExecuteCloseTab(ctx, args); break;
            case "listTabs": ExecuteListTabs(ctx, args); break;
            case "activateTab": ExecuteActivateTab(ctx, args); break;
            case "reload": ExecuteReload(ctx, args); break;
            case "back": ExecuteBack(ctx, args); break;
            case "click": ExecuteClick(ctx, args); break;
            case "hover": ExecuteHover(ctx, args); break;
            case "focus": ExecuteFocus(ctx, args); break;
            case "type": ExecuteType(ctx, args); break;
            case "press": ExecutePress(ctx, args); break;
            case "select": ExecuteSelect(ctx, args); break;
            case "check": ExecuteCheck(ctx, args); break;
            case "scroll": ExecuteScroll(ctx, args); break;
            case "upload": ExecuteUpload(ctx, args); break;
            case "download": ExecuteDownload(ctx, args); break;
            case "wait": ExecuteWait(ctx, args); break;
            case "waitResponse": ExecuteWaitResponse(ctx, args); break;
            case "getText": ExecuteGetText(ctx, args); break;
            case "getValue": ExecuteGetValue(ctx, args); break;
            case "getAttribute": ExecuteGetAttribute(ctx, args); break;
            case "getCount": ExecuteGetCount(ctx, args); break;
            case "getHtml": ExecuteGetHtml(ctx, args); break;
            case "script": ExecuteScript(ctx, args); break;
            case "screenshot": ExecuteScreenshot(ctx, args); break;
            case "pick": ExecutePick(ctx, args); break;
            case "getCookies": ExecuteGetCookies(ctx, args); break;
            case "setCookie": ExecuteSetCookie(ctx, args); break;
            case "deleteCookies": ExecuteDeleteCookies(ctx, args); break;
            case "extractList": ExecuteExtractList(ctx, args); break;
            case "fillForm": ExecuteFillForm(ctx, args); break;
            default: throw new ActionException($"未知浏览器操作：{raw}");
        }
    }
}
