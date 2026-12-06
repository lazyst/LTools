# AI 接入（MCP）

一句话：**agent 能读正式动作库、写草稿、在用户允许后真实执行；正式动作只归人改，采纳只能由用户在面板点。**

## 1. 配置

`ai/mcp.json`（`Core/Ai/AiSettings.cs`，不进 `configs/`）：

- `Enabled`（默认关）：打开后 AI 客户端才能连上；关掉 = 连不上。
- `AllowRealRun`（默认关）：关着时 `ltools_staging_run`、`ltools_browser_inspect`、`ltools_browser_open`、
  `ltools_browser_tabs`、`ltools_probe`、`ltools_http` 都返回 `real_run_disabled`；打开后 agent 可在真实环境执行
  （键鼠 / 浏览器 / 只读执行 / HTTP 试探 / 命令 / 脚本）。
- `Port`（默认 18766，避开 Quicker 的 18765）。
- `Token`：`lt_` + 32 字节十六进制，首次读取自动生成；日志 / health 一律打码。
- 只有这两个开关，没有「审批模式」：边界是「AI 碰不到正式库」，草稿可丢弃；真实执行必须由用户显式允许。

## 2. 服务

- `Core/Ai/McpServer.cs`：Kestrel 只绑 `http://127.0.0.1:<port>`，Streamable HTTP、无状态；
  Host 校验 + Bearer 定长比较。
- `Stop()` **不能在调用线程上等关停**（`StopAsync` 的续体会排回 Dispatcher，UI 线程会死锁）；
  只把关停排后台。`Apply()` 也由后台线程调，先有界等旧端口释放。
- stdio 桥：`UiHost.exe --mcp-stdio`（asInvoker）在 `OnStartup` 最前面分流，逐行转发 JSON-RPC；
  它不复制状态，所以必须先在设置里启用服务。`LTools.exe` 是 `requireAdministrator`，普通权限客户端
  用 `CreateProcess` 拉不起来，不能作为默认 stdio 入口。

## 3. 工具

28 个（`Core/Ai/AiTools.cs`）：

`ltools_health`、`ltools_docs_get`、`ltools_units_list`、`ltools_units_get`、`ltools_screenshot`、
`ltools_windows_list`、`ltools_process_list`、`ltools_uia_tree`、`ltools_browser_inspect`、`ltools_browser_open`、
`ltools_browser_tabs`、`ltools_probe`、`ltools_http`、`ltools_actions_list`、`ltools_actions_get`、
`ltools_subactions_list`、`ltools_subactions_get`、`ltools_ui_preview`、`ltools_staging_list`、
`ltools_staging_create`、`ltools_staging_open`、`ltools_staging_write`、`ltools_staging_check`、
`ltools_staging_save`、`ltools_staging_delete`、`ltools_staging_run`、`ltools_run_output`、`ltools_run_stop`。

- 只读 / 探索：动作 / 子动作 / 单元 / 文档 / 健康 / 窗口 / 进程 / 浏览器只读工具 / 打开页面 / 标签页。
- 只读执行 / 试探（需要 `AllowRealRun`）：`ltools_probe`、`ltools_http`。
- 写：只写 `staging/`。
- `ltools_screenshot` 与 `ltools_ui_preview` 会返回图片内容（文本 + 图片块）；`ltools_screenshot` 的回执带
  `bounds` 与 `thumbnail.scale`，agent 用「图片像素 ÷ scale + left/top」换算屏幕物理像素；
  `source=window` 走 `PrintWindow`（含边框 / 阴影，与 uia_tree 的 DWM 矩形不是同一口径）。
  `ltools_ui_preview` 把用户界面 XAML 离屏渲染成 PNG（不显示窗口、不跑事件）。
- `ltools_windows_list` 给顶层窗口（标题 / 进程 / 类名 / pid / 句柄 / 矩形 / 前台 / 最小化）；
  `ltools_process_list` 给进程（名称 / pid / 路径 / 主窗口标题）。它们是 `window.*` / `app.*` / `ui.uia` 的取参入口。
- `ltools_uia_tree` 给控件名与矩形（导航用）；可按 `title` / `exe` / `className` / `handle` 定位，
  `depth` 默认 12、`limit` 默认 300、4 秒预算；`exe` / `handle` 没命中直接 `not_found`。
- `ltools_browser_inspect` 是只读工具（需要 `AllowRealRun`）：不带 `locator` 给页面大纲（URL / 标题 /
  可交互元素 / 标题 / 地标 / 高频 class，每个元素带候选定位器与匹配数）；带 `locator` 看元素详情；
  再带 `fields` 批量取文本 / 属性。不点击、不滚动、不等待。
- `ltools_browser_open` / `ltools_browser_tabs` 直接打开页面、列 / 切 / 关标签页（同样需要 `AllowRealRun`）：
  **探索用**，不建草稿；真正写进动作仍用 `browser.open` / `browser.listTabs` 等单元。
- `ltools_probe` 直接执行一个只读动作单元（`units_get` 里 `probeable=true`）：给 agent 在写步骤前验证
  `file.read` / `data.*` / `text.regex` / `window.find` / `screen.ocr` / `screen.findImage` 的真实行为。
  `units_list` 的可试跑行也带 `probeable:true`，`units.md` 索引行标「可试跑」。
  只读白名单不按 `Kind` 批量放行（`app.process` / `screen.capture` / `text.encode` 都带副作用）。
- `ltools_http` 发一次真实请求（需要 `AllowRealRun`）：状态码 / 响应头 / 文本片段 / JSON，用来确认登录态与响应形状。
- `ltools_health` 带环境：OS / 是否提权 / 虚拟桌面 / 每块屏 `dpi` / 光标 / 前台窗口 / 数据目录 / 默认 OCR 引擎，
  以及 `allowRealRun` 与 `browser`（开关 / 默认浏览器 / 输入方式 / 白名单 / 已连接会话与扩展版本）。
- `ltools_actions_list` 的键鼠回放行带 `macro.events` / `durationMs` / `dataChars`；录制数据内联在动作里，
  要复用就 `actions_get` 找到那一步，用文件工具搬进草稿（或让用户重录）。

## 4. 知识包

`Core/Ai/KnowledgePack.cs` 写 `ai/knowledge/`：

- `units.md`：单元索引（键、名称、参数键 / 类型 / 必填 / 选项、输出键，以及 `需要人操作`）。
- `format.md`：JSON 形状与工作流；`examples.md`：示例；`browser.md`：网页自动化的定位器 / 会话 / 白名单 /
  错误性质 / 真实执行纪律；`ui.md`：`ui.xaml` 用户界面写法与组件目录。
- `.version`：程序集版本 + 单元数 + `units.md` 哈希。首次启动按内容重写；`Regenerate` 强制恢复；**手改会被恢复**。
- 详情按需 `units_get`（`optionParams` / `enabledWhen` / `requiresHuman` / `probeable` / `specialValues` 来自同一份声明；
  条件类单元还带 `condition.ops` / `condition.needsRight`）。`specialValues` 是 `0` / `-1` / 留空这类会换语义的取值，
  写参数时优先用它们声明的字面量，别自己猜。

## 5. 草稿

`Core/Ai/DraftStore.cs`：`staging/<draftId>/`

```text
program.json   唯一内容真源（ActionProgram：名称 / 图标 / 说明 / 变量 / 步骤）
draft.json     宿主状态（kind、来源动作 / 子动作、已采纳 Id、上次 revision）
files/         图片 / 脚本 / 文本数据 / 生成 DLL（图片 ≤ 16 MB、DLL ≤ 32 MB、其它单个 ≤ 4 MB，整夹 ≤ 64 MB）
```

- `draft.json.kind = action | subaction`。子动作草稿的 `program` 固定 `resident=false`、`subActions=[]`；
  变量用 `direction` 标 `input / output / local`。新建子动作草稿预留最终子动作 Id（草稿目录 Id 就是未来 Id），
  复制来源草稿保留源 Id，采纳为「新子动作」时改写自调用。
- 子动作草稿走 `SubActionDraftRunner`：`ValidateSubAction`（`flow.return` 合法、输入 / 输出方向、输出赋值、成环）
  + 草稿素材 + 脚本语法。试跑直接跑它的步骤并打开 `AllowReturn`；自己作为本地子动作加入测试程序，
  自调用命中草稿而不是正式库；输出按 `output` 变量过滤。

- `revision = sha256(规范化 program + 排序后的 files 内容哈希)`，**必须能从文件内容重算**：
  agent 用自己的 fs 工具改 `program.json` 与 `staging_write` 走同一条 CAS。
- `files/` 允许的扩展名只有 `DraftStore.AssetExtensions`（图片 + `.py/.js/.ps1/.sh/.bat/.cmd/.ahk` + `.cs/.csx` + `.dll` + 文本数据），
  其它类型（安装包 / 模型）直接拒；DLL 允许但单文件 ≤ 32 MB，脚本 / 文本单文件 ≤ 4 MB，图片 ≤ 16 MB，整个 `files/` ≤ 64 MB；
生成 / 上传的 DLL 在预检里标为可执行资产，采纳 / 导入前确认来源。
  `staging_check` / `staging_run` / 采纳前会重扫一遍：agent 拿绝对目录用自带 fs 直写也绕不过去。
- `staging_check` 默认同时预检 `script.*`（含 `files/` 里的脚本文件）的语法，不执行代码；
  `checkScripts=false` 只做结构 / 资产校验。
- 工作目录：`workdir` 相对路径先认 `actions/<id>` / `staging/<id>`，再退 LTools 目录（`AppPaths.ResolveWorkdir`）。
  子动作的素材根是 `subactions/<id>/files/`；文件类单元要读它用保留变量 `__files` 拼绝对路径。
- 路径参数：绝对路径正斜杠 / 反斜杠都行，运行时统一成 Windows 形式并展开 `%环境变量%`。
  `folder` 参数（如 `file.select.initialDir`）要的是文件夹；写成完整目标文件也能跑（会拆成父目录 + 文件名），
  `staging_check` 会给 warning。静态校验不执行系统对话框 / 文件 IO，所以它只能发现结构 / 类型问题，不能替代这一步的真跑。
- 采纳动作：`DraftPromoter` 把 `files/*` 复制进 `actions/<id>/files/`，保留 `files/x.png` 引用，
  内容相同的素材走硬链接。**采纳动作只在面板点**（工具面没有 promote）。
- 采纳子动作：`SubActionAdoption` 新建时写 `subactions/<id>.json` + `subactions/<id>/files/`；
  覆盖来源时用 `BaseSourceHash` 做 CAS，先校验、再整目录换素材、最后写 JSON。
  `BaseSubActionId` / `BaseSourceHash` 在每次采纳后更新为刚写入的版本。

## 6. 真实执行

- **没有干跑**：`ltools_staging_run` 直接作用在用户真实环境里；`AllowRealRun` 是唯一的硬开关。
- 含 `run.start` / `run.wait` / `run.stop` 的草稿**不能由 agent 试运行**（`run_in_trial_disabled`）：
  试运行整段独占输入，子运行会等父运行持有的输入闸而互锁。草稿可以保存，由用户手动运行。
- **读环境先探**：窗口 / 进程看 `ltools_windows_list` / `ltools_process_list`，控件看 `ltools_uia_tree`（可按 `exe` / `handle`），
  屏幕上的字 / 图 / 像素用 `ltools_probe`（`screen.ocr` / `screen.findImage` / `screen.findText` / `screen.pixel`），
  接口用 `ltools_http`。验证过的参数再写进草稿，别把探索步骤留在成品里。
- **探索不建临时动作**：看页面 / 找定位器 / 批量取字段用 `ltools_browser_open` + `ltools_browser_inspect`
  （必要时 `ltools_browser_tabs`）；草稿只放最终动作。
- `ltools_staging_run(draftId, startPath?, stopBeforePath?, inputs?)`：
  - `startPath` 从某个顶层步骤开始，`stopBeforePath` 跑到该步之前正常收尾——先跑前半段，确认参数与分支，
    再去掉 / 修正不可逆步骤后整份跑（动作草稿、子动作草稿都适用）。嵌套路径会明确报错（前面的控制流会被跳过）。
  - `inputs` 是 JSON 对象，按变量名注入试运行（不填用声明里的默认值）。子动作草稿只接受 `input` 变量。
  - 子动作草稿允许 `flow.return`；跑完在 `ltools_run_output.outputs` 回读 `output` 变量。
  - 需要人操作的步骤在开跑前拦住：`needs_human`（拾取 / 选文件 / 输入框 / 确认框 / 取点，以及部分模式）。
- 真实执行与面板 / 快捷键跑动作同一套保险（运行指示器 + 停止热键 + 结果提示），没有额外确认框。- 目标文件先备份（或只对副本操作）；浏览器动作边操作边制作，用 `ltools_browser_inspect` 检查页面状态，
  不要靠固定延迟猜。
- 知识包（`format.md` 第 6、7 节）写的是同一套纪律：这是给 agent 的提醒，硬边界仍是 `AllowRealRun`
  与「正式动作只读」。

## 7. 界面

- 「AI 接入」页在宿主，但不拥有 `ai/`：页面只经 `Features/McpControl`
  （`mcp.status` / `apply` / `resetToken` / `knowledge`），状态轮询要异步。
- 「让 agent 帮你连接」只给连接方式（HTTP 地址 / 令牌，或 stdio 命令）；客户端 JSON 归「复制配置」。
- 审计表 `AuditGrid` 5 列（时间 / 工具 / 草稿 / 结果 / 耗时），表格内滚轮转交给页面。
- 暂存区在面板左栏（见 [panel.md](panel.md) 第 9 节），不在设置里。

## 8. 硬约束

- 新增工具不得提供「改正式动作 / 正式子动作」入口；要改就走草稿，采纳只能由用户点。
- 令牌 / 日志 / health 不泄露明文；不把 `Environment.ProcessPath`（宿主里是 `UiHost.exe`）当作 `LTools.exe`，
  stdio 命令用 `AiSettings.StdioExePath`。
- `using ModelContextProtocol.Protocol` 里也有 `LogLevel`，日志 API 要写全限定名。
- 验证：`--selftest --filter knowledge` / `--filter mcp`，以及真实 MCP 客户端连一次走完「health → units → staging → 采纳」。
