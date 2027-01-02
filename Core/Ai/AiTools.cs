using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具面：设置域经配置工具读写（settings / ui / hotkeys / panel / floating / macros / triggers / ai）；
/// 正式动作 / 子动作内容只经草稿 → 采纳（用户点或 <c>ltools_staging_adopt</c>）写入，没有直接改内容的文本 / JSON 写工具。
/// </summary>
/// <remarks>
/// 工具名与参数说明是给外部 agent 看的契约；实现都在 <see cref="AiToolHandlers"/>。
/// 返回统一为 JSON 文本：成功带 <c>ok: true</c>，失败带 <c>ok: false</c> + <c>code</c> + <c>message</c>。
/// 配置写经属主 Store 校验后落盘，失败不写；采纳走同一份 <see cref="DraftPromoter"/> / <see cref="SubActionAdoption"/>。
/// </remarks>
[McpServerToolType]
public sealed class AiTools
{
    [McpServerTool(Name = "ltools_health"), Description(
        "检查 LTools 的 AI 接入状态：版本、是否启用、端口、草稿数、最近错误，以及环境信息" +
        "（操作系统 / 是否提权 / 每块屏幕的物理矩形与工作区与 DPI / 虚拟桌面 / 光标位置 / 前台窗口 / 常用目录 / 本机运行时 / 默认 OCR 引擎）。" +
        "allowRealRun 表示能不能在真实环境执行（真跑草稿 / 浏览器只读工具 / 只读执行 / HTTP 试探）；browser 是浏览器自动化状态（开关 / 默认浏览器 / 输入方式 / 站点白名单 / " +
        "已连接的会话与扩展版本）。写坐标类动作前先看 environment，别猜屏幕大小。不返回令牌。")]
    public static string Health() => AiToolHandlers.Call("ltools_health", null, AiToolHandlers.Health);

    [McpServerTool(Name = "ltools_guide"), Description(
        "先调：按任务给路线（≤2 条）、形态（script 脚本动作 / steps 组合动作）与选择理由 shapeWhy；" +
        "动作分脚本动作（整段 C#）与组合动作（步骤树），新建默认脚本，需逐步查看 / 单步重试 / 调整顺序 / 弹界面才用组合；" +
        "不询问用户。")]
    public static string Guide(
        [Description("可选：用户任务原文，用于路线与形态建议")] string? task = null,
        bool brief = false) =>
        AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(task, brief));

    [McpServerTool(Name = "ltools_knowledge"), Description(
        "读知识页 / 大纲 / 单节（name），或全文检索（query）；二选一。")]
    public static string Knowledge(
        string? name = null,
        string? query = null,
        [Description("只取一节（锚点，配 name）")] string? section = null,
        [Description("query 按正则")] bool regex = false) =>
        AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge(name, query, section, regex));

    [McpServerTool(Name = "ltools_config_get"), Description(
        "读一个设置域（settings / ui / hotkeys / panel / floating / macros / triggers / ai）的规范化 JSON 快照或子树（path 可选，JSON Pointer + @id）；" +
        "回执带 revision（写时可作 expectedRevision）。只读。")]
    public static string ConfigGet(
        [Description("设置域：settings / ui / hotkeys / panel / floating / macros / triggers / ai")] string domain,
        [Description("可选：JSON Pointer 路径；省略 = 整份域")] string? path = null) =>
        AiToolHandlers.Call("ltools_config_get", domain, () => AiToolHandlers.ConfigGet(domain, path));

    [McpServerTool(Name = "ltools_config_patch"), Description(
        "按域打补丁（域同 config_get）：ops 1–100 项 {op:add|replace|remove|move, path, value?, from?}；" +
        "路径同 config_get，新增对象省略 id 由服务端生成并回 assigned；" +
        "expectedRevision 可选 CAS，requestId 幂等；校验失败不落盘并回 issues[]。")]
    public static string ConfigPatch(
        [Description("设置域：同 config_get")] string domain,
        [Description("补丁数组：{op, path, value?, from?}")] JsonElement ops,
        [Description("可选：期望 revision（config_get 的返回值）")] string? expectedRevision = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_config_patch", domain,
            () => AiToolHandlers.ConfigPatch(domain, ops, expectedRevision, requestId));

    [McpServerTool(Name = "ltools_units"), Description(
        "查动作单元：query / produces / consumes 给索引（key / 摘要 / 类型；模块单元带 operations 键）；" +
        "key / keys 取规格卡；key + operation 取某操作的规格卡（只列该操作的参数与输出）。")]
    public static string Units(
        string? query = null,
        string? key = null,
        string[]? keys = null,
        string? produces = null,
        string? consumes = null,
        int limit = 30,
        [Description("可选：配合 key 取某个操作的规格卡（如 data + add）")] string? operation = null) =>
        AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units(query, key, keys, produces, consumes, limit, operation));

    [McpServerTool(Name = "ltools_screenshot"), Description(
        "截一张图，**图片会直接附在回执里**（你能看见），同时存成 png 并返回可写进「找图」「点击图片」" +
        "image 参数的路径。source = screen（整块虚拟桌面，默认）/ foreground（前台窗口）/ region（固定区域，" +
        "要 region = x,y,w,h，物理像素）/ window（指定句柄，配 window 参数，可截后台窗口）。传 draftId 就写进草稿 " +
        "files/（返回 files/xxx.png）；不传写进 cache/images/（返回文件名）。" +
        "window 截图走 PrintWindow，UWP / 硬件加速窗口可能白屏。")]
    public static CallToolResult Screenshot(
        [Description("可选：目标草稿 id；给了就写进它的 files/")] string? draftId = null,
        [Description("screen / foreground / region / window，默认 screen")] string? source = null,
        [Description("source = region 时的 x,y,w,h（虚拟桌面物理像素）")] string? region = null,
        [Description("source = window 时的窗口句柄（来自 ltools_windows_list）")] long window = 0,
        [Description("可选：文件名，默认 shot-时间戳.png")] string? name = null,
        [Description("附带回执的图片最大宽度，默认 1600；0 = 不缩（原图）")] int maxWidth = 1600) =>
        AiToolHandlers.Screenshot(draftId, source, region, window, name, maxWidth);

    [McpServerTool(Name = "ltools_uia_tree"), Description(
        "读一个窗口的 UI Automation 控件树快照（只读）：名称 / 控件类型 / automationId / 类名 / 屏幕矩形 / " +
        "是否启用，每个元素带 path 与 depth。可用 title / exe / className 定位，或直接给 handle；" +
        "只给 title / className 且没找到时退回前台窗口（note 说明），exe / handle 没命中直接报 not_found。" +
        "depth 默认 12（上限 12；想省 token 就调小，Chromium 类应用要 8–10 层才到真正的内容），" +
        "limit 默认 300（上限 1000）；被截断时 truncated = true，note 里写着是深度还是数量截的。" +
        "提权窗口要 LTools 也以管理员运行，否则读到的是空树（uia_unavailable）。")]
    public static string UiaTree(
        [Description("可选：窗口标题包含（不传 = 前台窗口）")] string? title = null,
        [Description("可选：进程名，如 notepad 或 notepad.exe；给了却没命中直接报 not_found")] string? exe = null,
        [Description("可选：窗口类名（精确）")] string? className = null,
        [Description("可选：窗口句柄（来自 ltools_windows_list）；给了就不按条件查找")] long handle = 0,
        [Description("往下几层，默认 12 = 上限（0 也是默认）")] int depth = 0,
        [Description("最多多少个元素，默认 300，上限 1000")] int limit = 0) =>
        AiToolHandlers.Call("ltools_uia_tree", null,
            () => AiToolHandlers.UiaTree(title, exe, className, handle, depth, limit));

    [McpServerTool(Name = "ltools_windows_list"), Description(
        "列出顶层窗口（只读，按 z 序）：标题 / 进程名 / 类名 / pid / 句柄 / 屏幕矩形 / 是否前台 / 是否最小化。" +
        "包含 LTools / UiHost 自己的窗口，按 exe 过滤目标。")]
    public static string WindowsList(
        [Description("可选：过滤词（标题 / 进程名 / 类名，包含匹配）")] string? query = null,
        [Description("可选：连隐藏窗口一起列，默认 false")] bool includeHidden = false,
        [Description("最多返回多少个，默认 120，上限 500")] int limit = 0,
        [Description("可选：逗号分隔字段，如 title,handle,bounds")] string? fields = null) =>
        AiToolHandlers.Call("ltools_windows_list", null,
            () => AiToolHandlers.WindowsList(query, includeHidden, limit, fields));

    [McpServerTool(Name = "ltools_process_list"), Description(
        "列出正在运行的进程（只读）：名称 / pid / 路径 / 主窗口标题。用来给 app 的 " +
        "进程与窗口动作取进程名；query 支持 notepad 或 notepad.exe。不返回命令行。")]
    public static string ProcessList(
        [Description("可选：进程名过滤（包含匹配）")] string? query = null,
        [Description("最多返回多少个，默认 80，上限 300")] int limit = 0,
        [Description("可选：逗号分隔字段，如 name,pid")] string? fields = null) =>
        AiToolHandlers.Call("ltools_process_list", null,
            () => AiToolHandlers.ProcessList(query, limit, fields));

    [McpServerTool(Name = "ltools_browser_inspect"), Description(
        "只读浏览器工具（需要「允许 AI 真跑」）：**探索页面优先用它，不要为看一眼建临时动作**。" +
        "不传 locator = 页面大纲（url / title / 可交互元素 / 标题 / 地标 / 高频 class），每个元素带候选 locator 与 matches；" +
        "传 locator = 元素详情；再传 fields = 批量按字段取文本 / 属性（{\"标题\":\".title\",\"链接\":\"a@href\"}）。" +
        "不点击、不滚动、不等待。tab 可选；session 留空 = 最近连接的会话。" +
        "limit = 0 时自动（大纲 60 个、单定位器 10 个），上限 200。")]
    public static string BrowserInspect(
        [Description("可选：网页元素定位器；留空 = 页面大纲")] string? locator = null,
        [Description("可选：字段映射 JSON 对象（需要 locator），如 {\"链接\":\"a@href\"}")] JsonElement? fields = null,
        [Description("可选：浏览器会话名（health.browser.sessions[].session）；留空 = 最近一个")] string? session = null,
        [Description("可选：目标标签页 id；留空 = 最近打开 / 切换的标签")] int? tab = null,
        [Description("最多返回多少项；0 = 自动（大纲 60 / 定位器 10）")] int limit = 0) =>
        AiToolHandlers.Call("ltools_browser_inspect", null,
            () => AiToolHandlers.BrowserInspect(session, locator, fields, tab, limit));

    [McpServerTool(Name = "ltools_browser_open"), Description(
        "直接打开 / 导航一个网页（需要「允许 AI 真跑」）：url、newTab、waitLoad、session、timeoutMs。" +
        "**探索用**：先把目标页打开（建议 newTab: true，别顶掉用户当前页），再用 browser_inspect 看结构。" +
        "返回 session 与 tab。")]
    public static string BrowserOpen(
        [Description("完整网址（http://、https://、file: 或 about:）")] string url,
        [Description("可选：在新标签页打开，默认 false = 当前标签导航")] bool newTab = false,
        [Description("可选：等页面加载完成，默认 true")] bool waitLoad = true,
        [Description("可选：浏览器会话名；留空 = 最近一个")] string? session = null,
        [Description("可选：加载超时毫秒，默认 15000")] int timeoutMs = 15000) =>
        AiToolHandlers.Call("ltools_browser_open", null,
            () => AiToolHandlers.BrowserOpen(session, url, newTab, waitLoad, timeoutMs));

    [McpServerTool(Name = "ltools_browser_tabs"), Description(
        "直接列出 / 激活 / 关闭浏览器标签页（需要「允许 AI 真跑」）：action = list / activate / close，" +
        "tab 可选（留空 = 最近打开 / 切换的标签）。**探索用**。")]
    public static string BrowserTabs(
        [Description("list / activate / close，默认 list")] string action = "list",
        [Description("可选：标签页 id（activate / close 用）")] int? tab = null,
        [Description("可选：浏览器会话名；留空 = 最近一个")] string? session = null) =>
        AiToolHandlers.Call("ltools_browser_tabs", null,
            () => AiToolHandlers.BrowserTabs(session, action, tab));

    [McpServerTool(Name = "ltools_probe"), Description(
        "只读执行一个 probeable 的动作单元（需「允许 AI 真跑」）：key + inputs 返回 outputs，写步骤前验行为。" +
        "不写文件、不注入、不发网络、不等人；inputs 按空变量作用域渲染（${x} 报未定义，$ 写 $$）；" +
        "draftId 只解析图片 files/ 相对路径。超时默认 20 秒；真跑期间 busy。")]
    public static string Probe(
        [Description("动作单元键，如 data / screen / file（模块单元另给 inputs.operation，如 add / read）")] string key,
        [Description("可选：参数 JSON 对象，键见 units(key) 的 inputs")] JsonElement? inputs = null,
        [Description("可选：草稿 id（只影响图片相对路径）")] string? draftId = null,
        [Description("可选：超时毫秒，默认 20000，上限 120000")] int timeoutMs = 0) =>
        AiToolHandlers.Call("ltools_probe", draftId, () => AiToolHandlers.Probe(key, inputs, draftId, timeoutMs));

    [McpServerTool(Name = "ltools_http"), Description(
        "发一次 HTTP 请求试探接口（需「允许 AI 真跑」）：回状态码 / 头 / 文本或 JSON，写 web 的 request / download 前确认登录态与形状。" +
        "headers 是 JSON 对象；只允许 http/https；maxChars / maxBytes 控大小（默认 4000 字符 / 256 KB）。")]
    public static string Http(
        [Description("完整 http(s) 地址")] string url,
        [Description("get / post / put / patch / delete，默认 get")] string? method = null,
        [Description("可选：请求头 JSON 对象，如 {\"Authorization\":\"Bearer …\"}")] JsonElement? headers = null,
        [Description("可选：请求体（GET 不带）")] string? body = null,
        [Description("可选：请求体类型，默认 application/json")] string? contentType = null,
        [Description("可选：响应文本最多多少字符，默认 4000，上限 20000")] int maxChars = 0,
        [Description("可选：响应体最多读多少字节，默认 262144，上限 4 MB")] int maxBytes = 0,
        [Description("可选：超时毫秒，默认 30000，上限 120000")] int timeoutMs = 0) =>
        AiToolHandlers.Call("ltools_http", null,
            () => AiToolHandlers.Http(url, method, headers, body, contentType, maxChars, maxBytes, timeoutMs));

    [McpServerTool(Name = "ltools_actions_list"), Description(
        "列出正式动作（只读）：id / 名称 / 图标 / 类型 / 步数；键鼠回放还带 macro.events / durationMs / dataChars。" +
        "改动作先 staging_list(origin=\"all\") 查同源草稿（baseActionId=id）：有就原地改，没有才 copyFromActionId。")]
    public static string ActionsList(
        [Description("可选：按名称 / Id 过滤")] string? query = null,
        [Description("最多返回多少条，默认 50")] int limit = 50,
        [Description("可选：逗号分隔字段，如 id,name,type")] string? fields = null) =>
        AiToolHandlers.Call("ltools_actions_list", null, () => AiToolHandlers.ActionsList(query, limit, fields));

    [McpServerTool(Name = "ltools_actions_get"), Description(
        "读正式动作文本 + 目录 + files/ 清单（只读）；view=summary 一行一步。改它先 staging_list 查同源草稿，有就原地改，没有才复制。")]
    public static string ActionsGet(
        [Description("动作 Id，如 a3")] string id,
        [Description("可选：full（默认）/ summary")] string? view = null) =>
        AiToolHandlers.Call("ltools_actions_get", id, () => AiToolHandlers.ActionsGet(id, view));

    [McpServerTool(Name = "ltools_subactions_list"), Description(
        "列出全局子动作（只读）：id / 名称 / 输入 / 输出 / 步数。动作里用 sub.run 调用，参数名 = 输入变量名。")]
    public static string SubActionsList(
        [Description("可选：按名称 / id / 变量名过滤")] string? query = null,
        [Description("最多返回多少条，默认 100")] int limit = 100,
        [Description("可选：逗号分隔字段，如 id,name,inputs")] string? fields = null) =>
        AiToolHandlers.Call("ltools_subactions_list", null, () => AiToolHandlers.SubActionsList(query, limit, fields));

    [McpServerTool(Name = "ltools_subactions_get"), Description(
        "读一个全局子动作的完整定义（变量方向 + 步骤）、输入 / 输出、files/ 清单与调用方（只读）。" +
        "用 sub.run 调用它，out 映射写回输出。要改它请 staging_create(kind=subaction, copyFromSubActionId:...)。")]
    public static string SubActionsGet(
        [Description("子动作 id（subactions/ 下的文件名）")] string id) =>
        AiToolHandlers.Call("ltools_subactions_get", id, () => AiToolHandlers.SubActionsGet(id));

    [McpServerTool(Name = "ltools_ui_preview"), Description(
        "把一段用户界面 XAML 离屏渲染成 PNG（**图片直接附在回执里**，你能看见），用来检查布局。" +
        "只读：不显示窗口、不创建会话、不执行事件。xaml 的根必须是 <Window>；data 可选，" +
        "是「窗口键 → 示例值」的 JSON 对象（没给的键用「示例文本」）。" +
        "事件属性写 lt:Att.Action=\"sub:名字\"，支持 close / close:键 / sub:子动作 / set:键=值。")]
    public static CallToolResult UiPreview(
        [Description("完整的 XAML（根节点 <Window>）")] string xaml,
        [Description("可选：窗口键 → 示例值（JSON 对象）")] JsonElement? data = null) =>
        AiToolHandlers.UiPreview(xaml, data);

    [McpServerTool(Name = "ltools_staging_list"), Description(
        "列草稿：id / kind / 标题 / 来源 / 更新时间 / 状态 / baseActionId / baseSubActionId（识别同源草稿）。" +
        "默认只列 agent 建的（origin=mcp）；origin=all 含用户草稿；改动作先查同源草稿。fields 可裁剪。")]
    public static string StagingList(
        [Description("逗号分隔字段")] string? fields = null,
        [Description("mcp（默认）或 all（含用户草稿；改动作查同源草稿用 all）")] string? origin = null) =>
        AiToolHandlers.Call("ltools_staging_list", null, () => AiToolHandlers.StagingList(fields, origin));

    [McpServerTool(Name = "ltools_staging_create"), Description(
        "新建草稿：shape=script 为脚本动作（text=整段 C#），shape=steps 为组合动作（text=步骤文本）；" +
        "新建默认脚本动作，形态按需求定，不询问用户，理由见 shapeWhy；check=true 顺带校验。" +
        "改已有动作先 staging_list 查同源草稿：有就原地改，没有才 copyFromActionId。")]
    public static string StagingCreate(
        string title,
        string? description = null,
        string? copyFromActionId = null,
        string? kind = null,
        string? copyFromSubActionId = null,
        [Description("script=脚本动作（整段 C#）/ steps=组合动作（步骤树）；新建默认脚本动作")] string? shape = null,
        [Description("整份内容：脚本动作为 C# 本体，组合动作为动作文本")] string? text = null,
        bool check = false,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_create", null,
            () => AiToolHandlers.StagingCreate(title, description, copyFromActionId, kind,
                copyFromSubActionId, shape, text, check, requestId));

    [McpServerTool(Name = "ltools_staging_read"), Description(
        "按行读草稿的可编辑文本（整份动作文本 / 脚本体）；不传 lineCount = 整份。")]
    public static string StagingRead(
        string draftId,
        int lineStart = 1,
        int lineCount = 0) =>
        AiToolHandlers.Call("ltools_staging_read", draftId,
            () => AiToolHandlers.StagingRead(draftId, lineStart, lineCount));

    [McpServerTool(Name = "ltools_staging_write"), Description(
        "整份替换草稿文本（CAS）；text 的含义由草稿形态定。")]
    public static string StagingWrite(
        string draftId,
        string text,
        string? expectedRevision = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_write", draftId,
            () => AiToolHandlers.StagingWrite(draftId, text, expectedRevision, requestId));

    [McpServerTool(Name = "ltools_staging_edit"), Description(
        "按行文本增量改（oldText / newText / lineStart? / replaceAll?）；一批全成或全不落盘。")]
    public static string StagingEdit(
        string draftId,
        JsonElement edits,
        string? expectedRevision = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_edit", draftId,
            () => AiToolHandlers.StagingEdit(draftId, edits, expectedRevision, requestId));

    [McpServerTool(Name = "ltools_staging_check"), Description(
        "静态校验；问题带 line 与可回喂 staging_edit 的 fix；detail 追加规格 / schema / 来源差异。")]
    public static string StagingCheck(
        string draftId,
        bool detail = false) =>
        AiToolHandlers.Call("ltools_staging_check", draftId,
            () => AiToolHandlers.StagingCheck(draftId, detail));

    [McpServerTool(Name = "ltools_staging_save"), Description(
        "校验并冻结保存（CAS，留 3 份）；保存总是先校验。")]
    public static string StagingSave(
        string draftId,
        string expectedRevision,
        string? summary = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_save", draftId,
            () => AiToolHandlers.StagingSave(draftId, expectedRevision, summary, requestId));

    [McpServerTool(Name = "ltools_staging_adopt"), Description(
        "采纳草稿（需先 staging_save 且之后未改）：动作 mode=new（默认：内容未变复用已采纳动作，否则新建 / 另存）或 " +
        "replace（覆盖来源，需 BaseSourceHash 与来源一致）；子动作 mode=new / replace；" +
        "groupId 仅动作草稿，采纳 / 复用后落位到面板分组；expectedRevision 可选 CAS，requestId 幂等。")]
    public static string StagingAdopt(
        [Description("草稿 id")] string draftId,
        [Description("new（默认：新建 / 复用）/ replace（覆盖来源）")] string? mode = null,
        [Description("可选：期望的草稿 revision")] string? expectedRevision = null,
        [Description("可选：采纳后落位的面板分组 id（仅动作草稿）")] string? groupId = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_adopt", draftId,
            () => AiToolHandlers.StagingAdopt(draftId, mode, expectedRevision, groupId, requestId));

    [McpServerTool(Name = "ltools_staging_delete"), Description(
        "删除任意草稿（agent / 用户、未保存 / 已保存 / 已采纳）；可选 expectedRevision CAS，requestId 幂等；" +
        "仍被其他草稿引用的子动作草稿拒删（referencing[]）；已采纳的正式动作 / 子动作不受影响。")]
    public static string StagingDelete(
        [Description("草稿 id")] string draftId,
        [Description("可选：期望的草稿 revision")] string? expectedRevision = null,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_staging_delete", draftId,
            () => AiToolHandlers.StagingDelete(draftId, expectedRevision, requestId));

    [McpServerTool(Name = "ltools_staging_history"), Description(
        "列草稿的历史快照（最近 3 份已保存版本）：快照名 / 保存时间 / revision / 摘要 / 是否当前保存版本。")]
    public static string StagingHistory(
        [Description("草稿 id")] string draftId) =>
        AiToolHandlers.Call("ltools_staging_history", draftId, () => AiToolHandlers.StagingHistory(draftId));

    [McpServerTool(Name = "ltools_staging_restore"), Description(
        "把某个历史快照恢复成当前工作副本（CAS：带 expectedRevision；文件也一起恢复）。" +
        "恢复不等于保存：要不要覆盖保存版本由你决定。")]
    public static string StagingRestore(
        [Description("草稿 id")] string draftId,
        [Description("快照名（staging_history 返回）")] string snapshot,
        [Description("可选：期望的当前 revision")] string? expectedRevision = null) =>
        AiToolHandlers.Call("ltools_staging_restore", draftId,
            () => AiToolHandlers.StagingRestore(draftId, snapshot, expectedRevision));

    [McpServerTool(Name = "ltools_staging_diff"), Description(
        "对比草稿当前内容与 saved（最近保存版本）/ source（复制来源正式动作 / 子动作）：" +
        "步骤与变量的增删改、名称变化。只读，不改草稿。")]
    public static string StagingDiff(
        [Description("草稿 id")] string draftId,
        [Description("可选：saved（默认）/ source")] string? against = null) =>
        AiToolHandlers.Call("ltools_staging_diff", draftId,
            () => AiToolHandlers.StagingDiff(draftId, against));

    [McpServerTool(Name = "ltools_staging_export"), Description(
        "把草稿导出成审阅用 zip（program.json + files/），返回路径与文件清单。只写草稿自己的目录，不动正式库。")]
    public static string StagingExport(
        [Description("草稿 id")] string draftId) =>
        AiToolHandlers.Call("ltools_staging_export", draftId, () => AiToolHandlers.StagingExport(draftId));

    [McpServerTool(Name = "ltools_staging_adoption_preview"), Description(
        "采纳前只读预检：缺素材、重复 Id、需要人步骤、含启动 / 停止运行的步骤、脚本清单。" +
        "它不会采纳；采纳用 ltools_staging_adopt（需先 staging_save）或用户点。")]
    public static string StagingAdoptionPreview(
        [Description("草稿 id")] string draftId) =>
        AiToolHandlers.Call("ltools_staging_adoption_preview", draftId,
            () => AiToolHandlers.StagingAdoptionPreview(draftId));

    [McpServerTool(Name = "ltools_apps_search"), Description(
        "按名字 / 拼音首字母搜索本机应用目录（开始菜单 / 商店应用 / 桌面 / 注册表），给 app 的 launch 操作取 target。" +
        "第一次可能触发后台扫描；结果带 name / target / kind / detail，target 可直接填进 app#launch（exe 绝对路径；" +
        "kind=package 时是 shell:AppsFolder\\AUMID），不要自己拼 AUMID。")]
    public static string AppsSearch(
        [Description("可选：名称 / 拼音首字母 / exe 名；留空 = 最近 / 全部")] string? query = null,
        [Description("最多返回多少条，默认 20，上限 100")] int limit = 20) =>
        AiToolHandlers.Call("ltools_apps_search", null, () => AiToolHandlers.AppsSearch(query, limit));

    [McpServerTool(Name = "ltools_staging_run"), Description(
        "真实试运行（需真跑开关）。wait=true 阻塞到终态或超时（timeoutMs）；窗口 / 菜单类动作不会自己结束，" +
        "只回 state=running 时用 run_output 看已完成步骤、run_stop 停下，别杀外部进程。")]
    public static string StagingRun(
        string draftId,
        string? startPath = null,
        string? stopBeforePath = null,
        JsonElement? inputs = null,
        string? source = null,
        string? requestId = null,
        bool wait = false,
        int timeoutMs = 30000) =>
        AiToolHandlers.Call("ltools_staging_run", draftId,
            () => AiToolHandlers.StagingRun(draftId, startPath, stopBeforePath, inputs, source,
                requestId, wait, timeoutMs));

    [McpServerTool(Name = "ltools_run_output"), Description(
        "读一次试运行的进度与轨迹；staging_run 只回 running 时先调它。view=traces / overview / events，" +
        "结果变量仍看 staging_run 的 outputs。")]
    public static string RunOutput(
        string runId,
        int cursor = 0,
        int limit = 200,
        string? view = null) =>
        AiToolHandlers.Call("ltools_run_output", null,
            () => AiToolHandlers.RunOutput(runId, cursor, limit, view));

    [McpServerTool(Name = "ltools_run_stop"), Description(
        "停止一次还在跑的运行（正式动作或 AI 试运行），等它收尾后回 state；窗口 / 菜单类动作不会自己结束，" +
        "用它停（停止热键不变），不要杀 LTools.ScriptHost。")]
    public static string RunStop(
        [Description("runId")] string runId) =>
        AiToolHandlers.Call("ltools_run_stop", null, () => AiToolHandlers.RunStop(runId));

    [McpServerTool(Name = "ltools_actions_run"), Description(
        "执行正式动作（需真跑开关）：按 actionId 与 inputs 走正常运行准入 / 队列；wait=true 阻塞到终态或超时；" +
        "常驻动作拒绝；返回 runId / state / outputs 摘要，完整轨迹看运行历史。")]
    public static string ActionsRun(
        [Description("正式动作 id（ltools_actions_list 的 id）")] string actionId,
        [Description("可选：输入变量 JSON 对象 {\"变量名\": 值}，只接受 direction=input 的变量")] JsonElement? inputs = null,
        [Description("是否阻塞到终态或超时，默认 false")] bool wait = false,
        [Description("wait=true 的等待毫秒数，默认 30000，范围 1–120000")] int timeoutMs = 30000,
        string? requestId = null) =>
        AiToolHandlers.Call("ltools_actions_run", actionId,
            () => AiToolHandlers.ActionsRun(actionId, inputs, wait, timeoutMs, requestId));

    [McpServerTool(Name = "ltools_runs_list"), Description(
        "列出正式动作的运行：默认活跃 + 最近结束，按开始时间倒序；可按 actionId 过滤；只读。")]
    public static string RunsList(
        [Description("最多返回多少条，默认 20，上限 200")] int limit = 20,
        [Description("只列还在进行的运行，默认 false")] bool activeOnly = false,
        [Description("可选：按动作 id 精确过滤")] string? actionId = null) =>
        AiToolHandlers.Call("ltools_runs_list", null,
            () => AiToolHandlers.RunsList(limit, activeOnly, actionId));

    [McpServerTool(Name = "ltools_run_get"), Description(
        "读一次运行的状态与输出（正式运行或 AI 试运行）；正式运行含 stopReason / error / outputs；只读。")]
    public static string RunGet(
        [Description("runId")] string runId) =>
        AiToolHandlers.Call("ltools_run_get", null, () => AiToolHandlers.RunGet(runId));

    [McpServerTool(Name = "ltools_runs_history"), Description(
        "查询运行历史（state/run-history.jsonl，最多最近 500 条）：按 action / status / source / runId 过滤；" +
        "最新在前，limit + offset 分页；stats=true 附统计与失败分布。只读。")]
    public static string RunsHistory(
        [Description("每页条数，默认 20，上限 100")] int limit = 20,
        [Description("跳过的条数，默认 0")] int offset = 0,
        [Description("可选：动作名包含")] string? action = null,
        [Description("可选：ok / failed / stopped")] string? status = null,
        [Description("可选：来源键或中文名（如 mcp / panel / api / 本地接口）")] string? source = null,
        [Description("可选：runId 精确匹配")] string? runId = null,
        [Description("是否附统计与失败步骤分布，默认 false")] bool stats = false) =>
        AiToolHandlers.Call("ltools_runs_history", null,
            () => AiToolHandlers.RunsHistory(limit, offset, action, status, source, runId, stats));

    [McpServerTool(Name = "ltools_audit_query"), Description(
        "查询审计日志：source=mcp 读 AI 工具审计（ai/audit.log），api 读本地接口审计（api/audit.jsonl），all 合并；" +
        "最新在前，query 模糊匹配、result 精确匹配，limit + offset 分页。只读。")]
    public static string AuditQuery(
        [Description("mcp / api / all，默认 mcp")] string? source = null,
        [Description("每页条数，默认 20，上限 100")] int limit = 20,
        [Description("跳过的条数，默认 0")] int offset = 0,
        [Description("可选：在时间 / 工具 / 目标 / 结果等字段中模糊匹配")] string? query = null,
        [Description("可选：结果精确匹配（如 ok / unauthorized / not_found）")] string? result = null) =>
        AiToolHandlers.Call("ltools_audit_query", null,
            () => AiToolHandlers.AuditQuery(source, limit, offset, query, result));
}

/// <summary>工具层的可预期错误：<see cref="Code"/> 直接进回执；配置校验问题可带字段级 <see cref="Issues"/>，附加字段进 <see cref="Extra"/>。</summary>
internal sealed class AiToolException : Exception
{
    public AiToolException(string code, string message,
        IReadOnlyList<LTools.Config.ConfigIssue>? issues = null, string? path = null,
        IReadOnlyDictionary<string, object?>? extra = null) : base(message)
    {
        Code = code;
        Issues = issues;
        Path = path;
        Extra = extra;
    }

    public string Code { get; }
    public IReadOnlyList<LTools.Config.ConfigIssue>? Issues { get; }
    public string? Path { get; }

    /// <summary>错误回包的附加字段（如 <c>referencing</c>、<c>actionId</c>、<c>placed:false</c>、<c>issues</c>）。</summary>
    public IReadOnlyDictionary<string, object?>? Extra { get; }
}
