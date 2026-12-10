using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具面：只有「读正式库（动作 / 子动作）」和「写草稿」，**没有一个能改正式动作或子动作的工具**。
/// </summary>
/// <remarks>
/// 工具名与参数说明是给外部 agent 看的契约；实现都在 <see cref="AiToolHandlers"/>。
/// 返回统一为 JSON 文本：成功带 <c>ok: true</c>，失败带 <c>ok: false</c> + <c>error</c> + <c>message</c>。
/// 采纳（草稿 → 正式动作）**只能由用户在面板里点**，这是「AI 碰不到正式库」这条规则唯一的出口。
/// </remarks>
[McpServerToolType]
public sealed class AiTools
{
    [McpServerTool(Name = "ltools_health"), Description(
        "检查 LTools 的 AI 接入状态：版本、是否启用、端口、草稿数、最近错误，以及环境信息" +
        "（操作系统 / 是否提权 / 每块屏幕的物理矩形与工作区与 DPI / 虚拟桌面 / 光标位置 / 前台窗口 / 常用目录 / 本机运行时 / 默认 OCR 引擎）。" +
        "allowRealRun 表示能不能在真实环境执行（真跑草稿 / 浏览器只读工具 / 只读执行 / HTTP 试探）；browser 是浏览器自动化状态（开关 / 默认浏览器 / 输入方式 / 站点白名单 / " +
        "已连接的会话与扩展版本）。写坐标类动作（鼠标操作、屏幕区域、截图、图片点击）前先看 environment，别猜屏幕大小；" +
        "写浏览器动作前先看 browser，没连扩展就会在第一步失败；要写脚本就先看 runtimes 里有没有 python / uv / node。不返回令牌。")]
    public static string Health() => AiToolHandlers.Call("ltools_health", null, AiToolHandlers.Health);

    [McpServerTool(Name = "ltools_docs_get"), Description(
        "读知识文件：index / rules / format / units / examples / api / api/<域> / skills/<名> / fields/<名> / units/<key>。" +
        "name 或 names（≤5）；offset/limit 按行切片。按需读。")]
    public static string DocsGet(
        [Description("知识文件名")] string? name = null,
        [Description("一次读多份（≤5）")] string[]? names = null,
        int offset = 0,
        int limit = 0) =>
        AiToolHandlers.Call("ltools_docs_get", null, () => AiToolHandlers.DocsGet(name, names, offset, limit));

    [McpServerTool(Name = "ltools_knowledge_grep"), Description(
        "在知识包里做只读检索（默认字面量，regex=true 按正则）：返回 name（相对路径）/ line（1 基）/ text。" +
        "用来找「哪份文档写了 staging_run」「哪些单元带 timeoutMs」这类零散事实，不用整份读。" +
        "path 可限定到子目录或文件（如 fields / skills/author-action.md）；limit 默认 20、上限 50。")]
    public static string KnowledgeGrep(
        [Description("检索词（字面量；regex=true 时是正则）")] string query,
        [Description("可选：限定相对路径，如 fields 或 units/script")] string? path = null,
        [Description("最多返回多少条，默认 20，上限 50")] int limit = 20,
        [Description("可选：把 query 当正则")] bool regex = false) =>
        AiToolHandlers.Call("ltools_knowledge_grep", null,
            () => AiToolHandlers.KnowledgeGrep(query, path, limit, regex));

    [McpServerTool(Name = "ltools_guide"), Description(
        "**先调它**：按任务给路线、形态（script / steps / either）、技能与下一步；depth=brief / normal / full。")]
    public static string Guide(
        [Description("任务关键词")] string? task = null,
        [Description("brief / normal / full")] string? depth = null) =>
        AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(task, depth));

    [McpServerTool(Name = "ltools_skill_list"), Description(
        "列出知识包里的技能（名称 / 标题 / 何时读 / 字节数）。技能是短小的操作手册；先看这里，再 skill_load 读需要的那个。")]
    public static string SkillList() =>
        AiToolHandlers.Call("ltools_skill_list", null, AiToolHandlers.SkillList);

    [McpServerTool(Name = "ltools_skill_load"), Description(
        "读一个技能正文（author-action / edit-action / browser / ui-xaml / scripts / desktop-inspect）。" +
        "未知技能返回可用清单。")]
    public static string SkillLoad(
        [Description("技能名，如 author-action")] string name) =>
        AiToolHandlers.Call("ltools_skill_load", null, () => AiToolHandlers.SkillLoad(name));

    [McpServerTool(Name = "ltools_units_list"), Description(
        "动作单元索引（默认 30 条：key / 名称 / 分类 / 摘要 / 必填 / 类型）。" +
        "query / produces / consumes 过滤；limit / offset 分页。先缩到候选再 units_get。")]
    public static string UnitsList(
        [Description("过滤词")] string? query = null,
        [Description("产得出这个类型")] string? produces = null,
        [Description("吃这个类型")] string? consumes = null,
        int limit = 30,
        int offset = 0,
        bool brief = true,
        string? fields = null) =>
        AiToolHandlers.Call("ltools_units_list", null,
            () => AiToolHandlers.UnitsList(query, produces, consumes, limit, offset, brief, fields));

    [McpServerTool(Name = "ltools_units_get"), Description(
        "取动作单元规格：默认精简卡；sections=full 才回完整字段，也可 inputs,outputs,example。keys ≤20。")]
    public static string UnitsGet(
        [Description("单元键或中文别名")] string? key = null,
        [Description("一次取多个（≤20）")] string[]? keys = null,
        [Description("compact / full / 组合")] string? sections = null) =>
        AiToolHandlers.Call("ltools_units_get", null, () => AiToolHandlers.UnitsGetBatch(key, keys, sections));

    [McpServerTool(Name = "ltools_screenshot"), Description(
        "截一张图，**图片会直接附在回执里**（你能看见），同时存成 png 并返回可写进「找图」「图片点击」" +
        "image 参数的路径。source = screen（整块虚拟桌面，默认）/ foreground（前台窗口）/ region（固定区域，" +
        "要 region = x,y,w,h，物理像素）/ window（指定句柄，配 window 参数，可截后台窗口）。传 draftId 就写进草稿 " +
        "files/（返回 files/xxx.png）；不传写进 cache/images/（返回文件名）。坐标换算：屏幕物理像素 = " +
        "图片像素 ÷ thumbnail.scale + bounds.left/top。window 截图走 PrintWindow，UWP / 硬件加速窗口可能白屏。")]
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
        "用它找「按名字点」的目标：把元素的 name 填进「文字点击」，或把 bounds 中心当「鼠标操作」的坐标。" +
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
        "用来给 window.* / ui.uia / 截图取参数；query 同时匹配标题 / 进程名 / 类名。句柄可直接传给 " +
        "ltools_uia_tree(handle) 或 ltools_screenshot(source=window)。包含 LTools / UiHost 自己的窗口，按 exe 过滤目标。")]
    public static string WindowsList(
        [Description("可选：过滤词（标题 / 进程名 / 类名，包含匹配）")] string? query = null,
        [Description("可选：连隐藏窗口一起列，默认 false")] bool includeHidden = false,
        [Description("最多返回多少个，默认 120，上限 500")] int limit = 0,
        [Description("可选：逗号分隔字段，如 title,handle,bounds")] string? fields = null) =>
        AiToolHandlers.Call("ltools_windows_list", null,
            () => AiToolHandlers.WindowsList(query, includeHidden, limit, fields));

    [McpServerTool(Name = "ltools_process_list"), Description(
        "列出正在运行的进程（只读）：名称 / pid / 路径 / 主窗口标题。用来给 app.launch / app.process / " +
        "窗口动作取进程名；query 支持 notepad 或 notepad.exe。不返回命令行。")]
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
        "**探索用**：先把目标页打开（建议 newTab: true，别顶掉用户当前页），再用 browser_inspect 看结构；" +
        "写进动作仍用 browser.open。返回 session 与 tab。")]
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
        "tab 可选（留空 = 最近打开 / 切换的标签）。**探索用**；写进动作仍用 browser.listTabs / activateTab / closeTab。")]
    public static string BrowserTabs(
        [Description("list / activate / close，默认 list")] string action = "list",
        [Description("可选：标签页 id（activate / close 用）")] int? tab = null,
        [Description("可选：浏览器会话名；留空 = 最近一个")] string? session = null) =>
        AiToolHandlers.Call("ltools_browser_tabs", null,
            () => AiToolHandlers.BrowserTabs(session, action, tab));

    [McpServerTool(Name = "ltools_probe"), Description(
        "直接执行一个只读动作单元（需要「允许 AI 真跑」）：key + inputs，返回该单元声明的 outputs。" +
        "写步骤前用它验证真实行为（file.read / text.regex / screen.ocr / screen.findImage / window.find …）。" +
        "只对 units_get 里 probeable=true 的单元开放；不写文件、不注入键鼠、不发网络、不等人。" +
        "inputs 是 JSON 字面量，但按空变量作用域渲染：写 ${x} 会报未定义变量，字面 $ 写 $$。" +
        "draftId 只影响图片解析（files/x.png）；读草稿文件仍要写绝对路径。超时默认 20 秒；真跑期间返回 busy。")]
    public static string Probe(
        [Description("动作单元键，如 data.calc / screen.ocr / file.read")] string key,
        [Description("可选：参数 JSON 对象，键见 units_get 的 inputs")] JsonElement? inputs = null,
        [Description("可选：草稿 id（只影响图片相对路径）")] string? draftId = null,
        [Description("可选：超时毫秒，默认 20000，上限 120000")] int timeoutMs = 0) =>
        AiToolHandlers.Call("ltools_probe", draftId, () => AiToolHandlers.Probe(key, inputs, draftId, timeoutMs));

    [McpServerTool(Name = "ltools_http"), Description(
        "发一次 HTTP 请求试探接口（需要「允许 AI 真跑」）：返回状态码 / 响应头 / 文本片段 / JSON。" +
        "写 web.request / web.download 之前用它确认登录态、请求头与响应形状。headers 是 JSON 对象；" +
        "只允许 http/https；maxChars / maxBytes 控制回执大小（默认 4000 字符 / 256 KB）。")]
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
        "列出用户的正式动作（只读）：id / 名称 / 图标 / 类型（action / macro）/ 步数；" +
        "键鼠回放还带 macro.events / durationMs / dataChars。改动作必须先 staging_create(copyFromActionId:...) 复制到暂存区。")]
    public static string ActionsList(
        [Description("可选：按名称 / Id 过滤")] string? query = null,
        [Description("最多返回多少条，默认 50")] int limit = 50,
        [Description("可选：逗号分隔字段，如 id,name,type")] string? fields = null) =>
        AiToolHandlers.Call("ltools_actions_list", null, () => AiToolHandlers.ActionsList(query, limit, fields));

    [McpServerTool(Name = "ltools_actions_get"), Description(
        "读一个正式动作：完整 ActionProgram + 动作目录（dir）+ files/ 文件清单（只读）。" +
        "view=summary 时只给每步一行（index / unit / 名称 / 关键参数摘要 / 有无子步骤），编辑前先看形状。" +
        "要修改请先复制到暂存区。")]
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
        "列草稿：kind / 标题 / 来源 / 更新时间 / 状态。fields 可裁剪。")]
    public static string StagingList(
        [Description("逗号分隔字段")] string? fields = null) =>
        AiToolHandlers.Call("ltools_staging_list", null, () => AiToolHandlers.StagingList(fields));

    [McpServerTool(Name = "ltools_staging_create"), Description(
        "新建草稿：kind=action / subaction；shape=script 建脚本动作（之后 write(source)）；" +
        "copyFromActionId / copyFromSubActionId 只读复制。正式库不会被改。")]
    public static string StagingCreate(
        [Description("标题")] string title,
        [Description("一句话说明")] string? description = null,
        [Description("复制来源动作")] string? copyFromActionId = null,
        [Description("action / subaction")] string? kind = null,
        [Description("复制来源子动作")] string? copyFromSubActionId = null,
        [Description("script / steps")] string? shape = null) =>
        AiToolHandlers.Call("ltools_staging_create", null,
            () => AiToolHandlers.StagingCreate(title, description, copyFromActionId, kind,
                copyFromSubActionId, shape));

    [McpServerTool(Name = "ltools_staging_open"), Description(
        "读草稿：kind、program、输入 / 输出、文件清单、revision、绝对目录。**素材直接写 <目录>/files/**" +
        "（图片 / 脚本 / 文本数据都行，脚本会随动作 / 子动作一起采纳 / 导出 / 备份），revision 从文件内容重算。" +
        "sections=steps,variables,files 时只回这些部分（省 token）；默认整份。" +
        "子动作草稿的 program 固定 resident=false、subActions=[]；变量用 direction 标 input/output/local。")]
    public static string StagingOpen(
        [Description("草稿 id")] string draftId,
        [Description("可选：逗号分隔，如 steps,variables,files")] string? sections = null) =>
        AiToolHandlers.Call("ltools_staging_open", draftId, () => AiToolHandlers.StagingOpen(draftId, sections));

    [McpServerTool(Name = "ltools_staging_write"), Description(
        "整份写 program.json（CAS：expectedRevision 不一致则拒绝）。脚本动作可只传 source。" +
        "返回 revision / shape / diff / warnings；只想改一两处用 staging_patch。")]
    public static string StagingWrite(
        [Description("草稿 id")] string draftId,
        [Description("完整 ActionProgram；传 source 时可省")] JsonElement? program = null,
        [Description("期望的 revision")] string? expectedRevision = null,
        [Description("脚本动作源码")] string? source = null) =>
        AiToolHandlers.Call("ltools_staging_write", draftId,
            () => AiToolHandlers.StagingWrite(draftId, program, expectedRevision, source));

    [McpServerTool(Name = "ltools_staging_patch"), Description(
        "JSON Pointer 增量改 program（op=set/add/remove/move，path 如 /steps/0/in/text，move 还要 from）；" +
        "带 expectedRevision 做 CAS。返回 revision / changed / 问题。")]
    public static string StagingPatch(
        [Description("草稿 id")] string draftId,
        [Description("操作数组")] JsonElement patch,
        [Description("期望的 revision")] string? expectedRevision = null) =>
        AiToolHandlers.Call("ltools_staging_patch", draftId,
            () => AiToolHandlers.StagingPatch(draftId, patch, expectedRevision));

    [McpServerTool(Name = "ltools_staging_check"), Description(
        "静态校验：ok / runnable / shape、errors[]（行 / 列 / blocking）、contracts[]（该读的 api/<域>）、" +
        "usedSpecs（实际引用的单元卡）。checkScripts=false 只查结构。error 清零才能运行 / 采纳。")]
    public static string StagingCheck(
        [Description("草稿 id")] string draftId,
        [Description("检查脚本语法，默认 true")] bool checkScripts = true) =>
        AiToolHandlers.Call("ltools_staging_check", draftId,
            () => AiToolHandlers.StagingCheck(draftId, checkScripts));

    [McpServerTool(Name = "ltools_staging_save"), Description(
        "冻结当前内容为已保存版本（CAS，留最近 3 份）。")]
    public static string StagingSave(
        [Description("草稿 id")] string draftId,
        [Description("当前 revision")] string expectedRevision,
        [Description("这次改了什么")] string? summary = null) =>
        AiToolHandlers.Call("ltools_staging_save", draftId,
            () => AiToolHandlers.StagingSave(draftId, expectedRevision, summary));

    [McpServerTool(Name = "ltools_staging_delete"), Description(
        "删除一个草稿。")]
    public static string StagingDelete(
        [Description("草稿 id")] string draftId) =>
        AiToolHandlers.Call("ltools_staging_delete", draftId, () => AiToolHandlers.StagingDelete(draftId));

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
        "它**不会采纳**；采纳仍只能由用户在面板暂存区点。")]
    public static string StagingAdoptionPreview(
        [Description("草稿 id")] string draftId) =>
        AiToolHandlers.Call("ltools_staging_adoption_preview", draftId,
            () => AiToolHandlers.StagingAdoptionPreview(draftId));

    [McpServerTool(Name = "ltools_apps_search"), Description(
        "按名字 / 拼音首字母搜索本机应用目录（开始菜单 / 商店应用 / 桌面 / 注册表），给 app.launch 取 target。" +
        "第一次可能触发后台扫描；结果带 name / target / kind / detail。")]
    public static string AppsSearch(
        [Description("可选：名称 / 拼音首字母 / exe 名；留空 = 最近 / 全部")] string? query = null,
        [Description("最多返回多少条，默认 20，上限 100")] int limit = 20) =>
        AiToolHandlers.Call("ltools_apps_search", null, () => AiToolHandlers.AppsSearch(query, limit));

    [McpServerTool(Name = "ltools_staging_run"), Description(
        "真实试运行草稿（会动键鼠 / 执行命令）；需用户开「允许 AI 真跑」，否则 real_run_disabled。" +
        "startPath 从顶层步骤开始（/steps/N），stopBeforePath 跑到该步前停下；" +
        "wait=true 阻塞到终态并回 state / error / traces（≤20）；requestId 幂等。")]
    public static string StagingRun(
        [Description("草稿 id")] string draftId,
        [Description("从 /steps/N 开始")] string? startPath = null,
        [Description("到 /steps/N 前停下")] string? stopBeforePath = null,
        [Description("期望的 revision")] string? expectedRevision = null,
        [Description("输入变量（JSON 对象）")] JsonElement? inputs = null,
        [Description("workingCopy / saved")] string? source = null,
        [Description("幂等键")] string? requestId = null,
        [Description("阻塞到终态")] bool wait = false,
        [Description("wait 上限毫秒")] int timeoutMs = 30000) =>
        AiToolHandlers.Call("ltools_staging_run", draftId,
            () => AiToolHandlers.StagingRun(draftId, startPath, stopBeforePath, expectedRevision, inputs, source,
                requestId, wait, timeoutMs));

    [McpServerTool(Name = "ltools_run_output"), Description(
        "按 cursor 分页读试运行轨迹与结果。view=traces（默认）/ overview / events / value；" +
        "next 是下一次的 cursor。每条 trace 的 inputs 是**变量展开后的参数**（排查坐标 / 文本为什么不对就看它）；" +
        "status = ok / failed / continued / aborted。子动作草稿的 output 变量在 outputs 里。" +
        "startPath / stopBeforePath 只支持顶层 /steps/N。")]
    public static string RunOutput(
        [Description("runId")] string runId,
        [Description("上次回执的 next，默认 0")] int cursor = 0,
        [Description("本次最多返回多少条，默认 200")] int limit = 200,
        [Description("可选：traces（默认）/ overview / events / value")] string? view = null) =>
        AiToolHandlers.Call("ltools_run_output", null,
            () => AiToolHandlers.RunOutput(runId, cursor, limit, view));

    [McpServerTool(Name = "ltools_run_stop"), Description("停止一次正在跑的试运行（停止热键不变）。")]
    public static string RunStop(
        [Description("runId")] string runId) =>
        AiToolHandlers.Call("ltools_run_stop", null, () => AiToolHandlers.RunStop(runId));
}

/// <summary>工具层的可预期错误：<see cref="Code"/> 直接进回执。</summary>
internal sealed class AiToolException : Exception
{
    public AiToolException(string code, string message) : base(message) => Code = code;

    public string Code { get; }
}
