# AI 接入（MCP）

一句话：**agent 能读正式动作库、写草稿、干跑；正式动作只归人改，采纳只能由用户在面板点。**

## 1. 配置

`ai/mcp.json`（`Core/Ai/AiSettings.cs`，不进 `configs/`）：

- `Enabled`（默认关）：打开后 AI 客户端才能连上；关掉 = 连不上。
- `AllowRealRun`（默认关）：关着时 `ltools_staging_run` 只接受 `dryRun: true`；打开后 agent 可真跑。
- `Port`（默认 18766，避开 Quicker 的 18765）。
- `Token`：`lt_` + 32 字节十六进制，首次读取自动生成；日志 / health 一律打码。
- 只有这两个开关，没有「审批模式」：边界是「AI 碰不到正式库」，草稿可丢弃；真跑必须由用户显式允许。

## 2. 服务

- `Core/Ai/McpServer.cs`：Kestrel 只绑 `http://127.0.0.1:<port>`，Streamable HTTP、无状态；
  Host 校验 + Bearer 定长比较。
- `Stop()` **不能在调用线程上等关停**（`StopAsync` 的续体会排回 Dispatcher，UI 线程会死锁）；
  只把关停排后台。`Apply()` 也由后台线程调，先有界等旧端口释放。
- stdio 桥：`UiHost.exe --mcp-stdio`（asInvoker）在 `OnStartup` 最前面分流，逐行转发 JSON-RPC；
  它不复制状态，所以必须先在设置里启用服务。`LTools.exe` 是 `requireAdministrator`，普通权限客户端
  用 `CreateProcess` 拉不起来，不能作为默认 stdio 入口。

## 3. 工具

22 个（`Core/Ai/AiTools.cs`）：

`ltools_health`、`ltools_docs_get`、`ltools_units_list`、`ltools_units_get`、`ltools_screenshot`、
`ltools_ui_preview`、
`ltools_uia_tree`、`ltools_actions_list`、`ltools_actions_get`、`ltools_subactions_list`、
`ltools_subactions_get`、`ltools_subactions_check`、`ltools_staging_list`、`ltools_staging_create`、
`ltools_staging_open`、`ltools_staging_write`、`ltools_staging_check`、`ltools_staging_save`、
`ltools_staging_delete`、`ltools_staging_run`、`ltools_run_output`、`ltools_run_stop`。

- 只读：动作 / 子动作 / 单元 / 文档 / 健康。
- 写：只写 `staging/`。
- `ltools_screenshot` 与 `ltools_ui_preview` 会返回图片内容（文本 + 图片块）；`ltools_screenshot` 的回执带
  `bounds` 与 `thumbnail.scale`，agent 用「图片像素 ÷ scale + left/top」换算屏幕物理像素；
  `ltools_ui_preview` 把用户界面 XAML 离屏渲染成 PNG（不显示窗口、不跑事件）。
- `ltools_uia_tree` 给控件名与矩形（导航用）；`depth` 默认 12、`limit` 默认 300、4 秒预算。
- `ltools_health` 带环境：OS / 是否提权 / 虚拟桌面 / 每块屏 `dpi` / 光标 / 数据目录 / 默认 OCR 引擎。

## 4. 知识包

`Core/Ai/KnowledgePack.cs` 写 `ai/knowledge/`：

- `units.md`：单元索引（键、名称、参数键 / 类型 / 必填 / 选项、输出键，以及 `干跑跳过`）。
- `format.md`：JSON 形状与工作流；`examples.md`：示例；`ui.md`：`ui.xaml` 用户界面写法与组件目录。
- `.version`：程序集版本 + 单元数 + `units.md` 哈希。首次启动按内容重写；`Regenerate` 强制恢复；**手改会被恢复**。
- 详情按需 `units_get`（`optionParams` / `enabledWhen` / `runsInDryRun` 来自同一份声明）。

## 5. 草稿

`Core/Ai/DraftStore.cs`：`staging/<draftId>/`

```text
program.json   唯一内容真源（ActionProgram：名称 / 图标 / 说明 / 变量 / 步骤）
draft.json     宿主状态（来源动作、已采纳动作 Id、上次 revision）
files/         图片 / 脚本 / 文本数据（图片 ≤ 16 MB，其它单个 ≤ 4 MB，整夹 ≤ 64 MB）
```

- `revision = sha256(规范化 program + 排序后的 files 内容哈希)`，**必须能从文件内容重算**：
  agent 用自己的 fs 工具改 `program.json` 与 `staging_write` 走同一条 CAS。
- `files/` 允许的扩展名只有 `DraftStore.AssetExtensions`（图片 + `.py/.js/.ps1/.sh/.bat/.cmd/.ahk` + 文本数据），
  其它类型（安装包 / dll / 模型）直接拒；脚本 / 文本单文件 ≤ 4 MB，图片 ≤ 16 MB，整个 `files/` ≤ 64 MB。
  `staging_check` / `staging_run` / 采纳前会重扫一遍：agent 拿绝对目录用自带 fs 直写也绕不过去。
- `staging_check` 默认同时预检 `script.*`（含 `files/` 里的脚本文件）的语法，不执行代码；
  `checkScripts=false` 只做结构 / 资产校验。
- 工作目录：`workdir` 相对路径先认 `actions/<id>` / `staging/<id>`，再退 LTools 目录（`AppPaths.ResolveWorkdir`）。
- 采纳：`DraftPromoter` 把 `files/*` 复制进 `actions/<id>/files/`，保留 `files/x.png` 引用，
  内容相同的素材走硬链接。**采纳动作只在面板点**（工具面没有 promote）。

## 6. 试运行与干跑

- `ltools_staging_run(dryRun: true)`：只解析参数 + 跑取值单元，不注入键鼠、不弹窗，轨迹记 `skipped`。
- `dryRun` **默认 true**；`inputs` 是 JSON 对象，按变量名注入试运行（不填用声明里的默认值）。
- 真跑需要用户在设置 → AI 接入打开「允许 AI 真跑」；没打开时 `dryRun: false` 直接返回 `real_run_disabled`。
- 真跑与面板 / 快捷键跑动作同一套保险（运行指示器 + 停止热键 + 结果提示），没有额外确认框。
- 跳过步骤的输出是空的，依赖它的步骤可能报错——那是预期，不传染跳过。

## 7. 界面

- 「AI 接入」页在宿主，但不拥有 `ai/`：页面只经 `Features/McpControl`
  （`mcp.status` / `apply` / `resetToken` / `knowledge`），状态轮询要异步。
- 「让 agent 帮你连接」只给连接方式（HTTP 地址 / 令牌，或 stdio 命令）；客户端 JSON 归「复制配置」。
- 审计表 `AuditGrid` 5 列（时间 / 工具 / 草稿 / 结果 / 耗时），表格内滚轮转交给页面。
- 暂存区在面板左栏（见 [panel.md](panel.md) 第 9 节），不在设置里。

## 8. 硬约束

- 新增工具不得提供「改正式动作」入口；要改就走草稿。
- 令牌 / 日志 / health 不泄露明文；不把 `Environment.ProcessPath`（宿主里是 `UiHost.exe`）当作 `LTools.exe`，
  stdio 命令用 `AiSettings.StdioExePath`。
- `using ModelContextProtocol.Protocol` 里也有 `LogLevel`，日志 API 要写全限定名。
- 验证：`--selftest --filter knowledge`，以及真实 MCP 客户端连一次走完「health → units → staging → 采纳」。
