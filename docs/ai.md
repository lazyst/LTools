# 连接 · AI 助手（MCP）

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

39 个（`Core/Ai/AiTools.cs`），按用途分组；回执是**紧凑 JSON**（`WriteIndented=false`，同一份内容比缩进少 30–40% 字符），
统一带 `ok`，失败带 `{code, message, hint, docs, retryable, stateUnknown}`。

**工具面分两层**：`tools/list` 只列 11 个常驻工具（`guide` / `knowledge_grep` / `staging_create` /
`staging_write` / `staging_patch` / `staging_check` / `staging_run` / `staging_save` / `units_list` /
`units_get` / `docs_get`，约 2,200 token 以内）；其余工具仍在全量表里，按名字可直接调用，目录在
`health.toolGroups` 与 `guide(depth="full")`（`staging_list` / `staging_delete` 也从这里按名调用，不另设
`tool_search`）。

**知识（先 guide）**：`ltools_guide`、`ltools_skill_list`、`ltools_skill_load`、`ltools_docs_get`、
`ltools_knowledge_grep`、`ltools_units_list`、`ltools_units_get`。

**草稿（唯一写入口）**：`ltools_staging_list`、`ltools_staging_create`、`ltools_staging_open`、
`ltools_staging_write`、`ltools_staging_patch`、`ltools_staging_check`、`ltools_staging_save`、
`ltools_staging_delete`、`ltools_staging_history`、`ltools_staging_restore`、`ltools_staging_diff`、
`ltools_staging_export`、`ltools_staging_adoption_preview`、`ltools_staging_run`、`ltools_run_output`、
`ltools_run_stop`。

**读正式库（只读）**：`ltools_actions_list`、`ltools_actions_get`（`view=summary` 给每步一行）、
`ltools_subactions_list`、`ltools_subactions_get`。

**探索 / 只读执行（部分需要 `AllowRealRun`）**：`ltools_health`、`ltools_screenshot`、`ltools_windows_list`、
`ltools_process_list`、`ltools_uia_tree`、`ltools_apps_search`、`ltools_browser_inspect`、`ltools_browser_open`、
`ltools_browser_tabs`、`ltools_probe`、`ltools_http`、`ltools_ui_preview`。

- `ltools_guide(task?, depth?)`：**先调它**。`normal` 给命中路线的 1 张精简卡（`routes[].cards`）；
  命中技能时不再给 `docSlice`，只有整条任务都没命中技能才给前 16 行文档。没命中具体任务时只回一张
  「路由 + 技能」表，能力地图用 `docs_get("capabilities")`。默认（`normal`）回执 ≤2,000 字符，`brief` 更小；
  `full` 只多路由全表、脚本模板与工具目录，不再附 `index` / `capabilityMap` / `rules` 知识正文
  （按需用 `docs_get("index")` / `docs_get("rules")` 读）。
- `ltools_skill_list` / `ltools_skill_load`：11 个技能（作者 / 改动作 / 浏览器 / 界面 / 脚本 / 脚本动作 / 桌面取参 /
  流程 / 文本数据 / 表单 / 本机服务）；未知技能返回可用清单。技能 ≤8 KB、≤120 行，不再要求「固定五节」。
- `ltools_units_list`：默认 30 条紧凑行（`key / summary / in / out`；为空时省略 `in` / `out`，可试跑 / 等人只在为真时出现）；
  `limit` / `offset` / `total` / `hasMore` / `fields`，`brief=false` 才给 `name / category / required / kind / description / keyParams / aliases`。
  默认回执 ≤3,200 字符，带 `query` ≤4,000。
- `ltools_units_get`：**默认精简卡**（`key / name / category / summary / oneLine / inputs / outputs / body / condition` +
  `docs` 单卡指针，单卡 ≤1,300 字符；参数多时省略 `label`，0 / false / 空文本这类天然默认也省略）；
  `sections=full` 仍回全部旧字段（`hint / visibleWhen / optionParams / specialValues / aliases / knowledgeRefs / pitfalls / example / subActions`）；
  `keys` 一次取 ≤20 张（五张 ≤5,000）。
- `ltools_docs_get(name?, names?, offset?, limit?, section?)`：参数名是 `name`（不是 `path`）；可用 `index / rules / format`（摘要）/
  `format-full`（完整格式）/ `capabilities`（能力地图）/ `units`（目录页）/ `api`（索引）/ `api/<域> / skills/<名> / fields/<名> / units/<key>`；
  `names` 一次读 ≤5 份，`offset/limit` 按行切片（0 基，`limit=0` 读到末尾），越界 `offset` 回 `precondition` 与可用范围。
  **不做整页返回的兼容模式**：带 `##` 小节的页不带 `section` 时只回页首 + 小节清单（`id / title / chars`）；
  取一节用 `section="<id>"`，锚点写在清单里（标题去掉编号、转小写、空白换 `-`）。`api`（本身就是索引页）/
  `format` / `format-full` / `units` / `units/<key>` 始终整页。未知小节回 `unknown_section` 并列出可用锚点。
- `ltools_knowledge_grep(query, path?, limit?, regex?)`：对知识根做只读字面量 / 正则检索，回 `{name, line, text}`（默认 20 条、上限 50）。
- `ltools_staging_patch`：JSON Pointer 的 `set / add / remove / move`，带 `expectedRevision`；
  回新 revision、`changed` 与即时 `blocking / warning`（默认不回 `diff`，要就 `diff=true`）。
  `blocking=0` 时同时回 `checkToken`，可直接拿去 `staging_save`；`blocking>0` 只给 `issues`（含 `fix`）。
  只想改一处时比整份 `staging_write` 省很多。
- `ltools_staging_create(title, description?, copyFromActionId?, kind?, copyFromSubActionId?, shape?, program?, source?, stepsText?, variables?, check?)`：
  建草稿时可一次给初稿（`program` / `source` / `stepsText` 三选一，`variables` 配 `stepsText`）；
  `check=true` 直接回 `check`（compact，含 `checkToken`），不再多跑一次 check。
- 脚本动作：`staging_create(shape="script", source=…)` 建一个 `script.action` 草稿并写源码；
  `staging_check` 回 `shape`、`errors[]`（行 / 列 / blocking）与 `contracts[]`（源码用到的 `lt` 域 → `api/<域>`），
  写错 `lt.<域>.<成员>` 在检查阶段就报。也可以先建空脚本草稿，再 `staging_write(source)`。
- `staging_write` 支持 `program` / `source` / `stepsText`；默认不回 `diff`（要就 `diff=true`），
  未知键仍以 `warnings` 报。
- **`source` 与 `sourceFile`**：草稿的脚本步骤本来就带 `sourceFile`（相对草稿 `files/` 的字面量路径）时，
  `staging_create(source)` / `staging_write(source)` 把新源码写进**那个文件**、保留 `sourceFile`、删掉内联
  `source`（文件优先，与运行时一致），回执带 `sourceFile`，revision 把文件内容算进去。
  没有 `sourceFile` 时仍写内联 `source`——默认不落盘。路径必须落在草稿 `files/` 内：绝对路径 / 盘符 / `..` /
  链接逃逸都按 `invalid_inputs` 拒绝，单文件与整夹上限同 `files/`。`sourceFile` 是变量 / 含 `${…}` 时写不进去，
  回执会说清要改成字面量或删掉它用内联。
- **`stepsText` 一行一步**：`unit 参数=值 -> 输出=变量`，缩进表示子步骤；参数文本写 JSON 字符串，
  数字 / 布尔裸写，`${变量}` 是变量；属性写 `@note=` / `@disabled` / `@onFail=` / `@delay=` / `@retry=` / `@retryOn=`。
  整份动作文本用 `staging_open(format="text")` 读回（`[action]` / `[variables]` / `[steps]` / `[sub 名字]`，
  变量一行一个 `var 键: 类型 = 默认值`），写回再 check、再 open 一字不差。
- `staging_check` 默认 **compact**：`ok / runnable / blocking / warning / errors≤5 / issues≤5 / checkToken`
  （`revision` / `shape` 一起回；`checksUnavailable` 只列真正没查的项，动作草稿固定的 `runtimeBehavior` 不再占字节）。`sections` 按需追加 `specs`（`usedSpecs` / `specHash`）、
  `schema`、`sourceDiff`、`issues`（全部）、`contracts`、`inputs`；`sections=full` 回旧的完整形状。
  第一遍仍按注册表生成的 **JSON Schema** 校验原始 `program.json`（类型 / 未知单元 / 未知参数 / 未知输出），
  再跑 `ActionValidator`；schema 指针是 RFC 6901（如 `/steps/0/in/nope`），同一处问题不重复报。
  脚本里的字面量 `lt.Actions.RunStep("键")` 也静态扫：未知键 `error`，`flow./sub./script.` 或带 body 的键 `warning`。
- **pipeline / fix**：`create / write / patch / check / save / run` 的回执带
  `pipeline: {stage, next, canSkip}`（stage = `draft / written / checked / saved / running`；next = 下一步工具 / 动作；
  canSkip 是这版内容已经不必再走的步骤）。机械错误（未知单元 / 未知参数 / 类型 / 枚举 / 缺必填）的
  `issues[]` 带 `fix: {pointer, op, value? | options?}`，指针是 RFC 6901，候选值只列真实存在的（≤5），
  可直接拼成 `staging_patch`；需要人判断的语义错误不给 fix。
- `staging_history / restore / diff / export`：最近 3 份保存快照、恢复、与 saved / 来源对比、导出审阅 zip。
- `staging_adoption_preview`：只读预检（缺素材 / 重复 Id / 需要人步骤 / 运行类步骤 / 脚本清单）；**不采纳**。
- `apps_search`：复用开始菜单 / 商店应用 / 桌面 / 注册表目录，给 `app.launch` 取 `target`。
- `staging_run`：`source=workingCopy / saved`、`expectedRevision`、`requestId`（幂等）、运行开始快照；
  `wait=true`（`timeoutMs` 夹到 1–120000）阻塞到终态并回 `state / elapsedMs / error / traceTotal / outputs`，
  一次调用就知道跑没跑通；`traces=true` 才附前 20 条轨迹（完整轨迹仍用 `run_output` 分页），
  超时只回当前状态，不取消运行。`run_output` 只做分页 / 事件：`view=traces / overview / events`（结果变量在 `staging_run.outputs`）。
  `wait=true` 已拿终态时回执直接给 `pipeline.next`（workingCopy → `save`，saved → `run_output`），不用再补一次 `run_output`。
- `ltools_screenshot` 与 `ltools_ui_preview` 会返回图片内容（文本 + 图片块）；`ltools_screenshot` 的回执带
  `bounds` 与 `thumbnail.scale`，agent 用「图片像素 ÷ scale + left/top」换算屏幕物理像素；
  `source=window` 走 `PrintWindow`（含边框 / 阴影，与 uia_tree 的 DWM 矩形不是同一口径）。
- `ltools_uia_tree` 给控件名与矩形（导航用）；可按 `title` / `exe` / `className` / `handle` 定位，
  `depth` 默认 12、`limit` 默认 300、4 秒预算；`exe` / `handle` 没命中直接 `not_found`。
- `ltools_browser_inspect` 是只读工具（需要 `AllowRealRun`）：不带 `locator` 给页面大纲（URL / 标题 /
  可交互元素 / 标题 / 地标 / 高频 class，每个元素带候选定位器与匹配数）；带 `locator` 看元素详情；
  再带 `fields` 批量取文本 / 属性。不点击、不滚动、不等待。
- `ltools_probe` 直接执行一个只读动作单元（`units_get` 里 `probeable=true`）：给 agent 在写步骤前验证
  `file.read` / `data.*` / `text.regex` / `window.find` / `screen.ocr` / `screen.findImage` 的真实行为。
- `ltools_http` 发一次真实请求（需要 `AllowRealRun`）：状态码 / 响应头 / 文本片段 / JSON。
- `ltools_health` 带环境、`knowledge`（版本 / 生成时间 / 单元 / 技能 / 卡片 / manifest）、`toolGroups` 与 `limits`。
- `ltools_actions_list` 的键鼠回放行带 `macro.events` / `durationMs` / `dataChars`；录制数据内联在动作里，
  要复用就 `actions_get` 找到那一步，用文件工具搬进草稿（或让用户重录）。

## 4. 知识包

`Core/Ai/KnowledgePack.cs` 把仓库 `Core/Ai/Knowledge/` 的嵌入资源组装到 `ai/knowledge/`：

```text
index.md          任务路由（≤3,000 字符；能力地图已移出）
rules.md          硬规则 / 写作循环 / 停止条件（≤3,000 字符）
format.md         格式摘要（≤4,000 字符；日常读这份）
format-full.md    完整格式（类型表 / 全部字段 / 子动作 / 脚本细节，按需）
capabilities.md   能力地图（用户想要 → 首选 → 不要）
units.md          单元目录（只列分类与找法，≤1,500 字符；不内嵌全部单元）
examples.md       完整示例
api.md            lt API 索引：域 → 成员名 + 一句用途（整页）
api/<域>.md       16 个域页：一个成员一节（签名 / 参数 / 返回 / 单元 / 示例）
browser.md / ui.md 现有领域文档
docs/script.md / docs/script-actions.md / docs/action-units.md  三篇长文档（内嵌，docs_get 的 script / script-actions / action-units）
skills/           11 个技能（作者 / 改动作 / 浏览器 / 界面 / 脚本 / 脚本动作 / 桌面取参 / 流程 / 文本数据 / 表单 / 本机服务，每个 ≤8 KB、≤120 行）
fields/           12 篇参数级文档：conditions / browser-locators / ui-xaml / macro-data / special-values / failures /
                  http / json-path / screen-region / ui-form / server-http / script-api（≤1,000 字符，指到 api）
units/cards.json  精选卡片：别名 / 摘要 / 坑 / knowledgeRefs / example；未手写的单元按 UnitSpec 自动生成摘要与坑
units/<分类>/<key>.md  一台单元一份小卡（≤1 KB，`docs_get("units/<key>")` / `knowledge_grep` 用）
.version          程序集版本 + 单元数 + 全部生成内容的哈希
.manifest.json    每个知识文件的 SHA256 + 生成时间 + 单元 / 技能 / 卡片数（fileCount = 164 单卡 + 52 份文档 / 清单）
```

- **读取顺序**：`guide(task)` →（命中路线）技能 / `routes[].cards` → `units_list` 找键 → `docs_get("units/<key>")`
  单卡 → 缺参数 `units_get(key)`。只有 `format` 摘要不够时才 `docs_get("format-full")`；`units` 只是目录页。
  脚本：`docs_get("api")` 找成员 → `docs_get("api/<域>")` 看小节清单 → `docs_get("api/<域>", section="<成员>")`。
- 单一真源：手写源在仓库，运行时由 `Ensure` / `Regenerate` 按内容重写；**手改运行时文件会被恢复**。
- 自测守住：卡片覆盖全部已注册单元；每个 `example` 经注册表与 `ActionValidator`；别名与 knowledgeRefs
  指向存在项；index / rules / format / units 目录 / guide 默认 / units_list 默认体积预算；紧凑回执 ≥30%；manifest 哈希与磁盘一致。
- 详情仍按需 `units_get`（`optionParams` / `enabledWhen` / `requiresHuman` / `probeable` / `specialValues`
  来自同一份声明；条件类单元还带 `condition.ops` / `condition.needsRight`）。

**P3 后实测**（同一轮本机口径；前值取计划基线）：

| 项 | P3 前 | P3 后 |
| --- | ---: | ---: |
| `index` | 3,717 | 2,384 字符 |
| `rules` | 2,815 | 2,857 字符 |
| `format` | 14,573 | 3,218 字符（摘要；`format-full` 16,173 按需） |
| `units` | 21,149 | 563 字符（目录页） |
| `capabilities` | 在 `index` 里 | 1,343 字符 |
| `guide` 默认 `normal` | 3,662 | 1,620 字符（`brief` 1,545；任务命中 ≤1,663） |
| `units_list` 默认 | 4,572 | 2,861 字符（30 条 `key / summary / in / out`） |
| 精简卡 | 最大 1,198 | 最大 1,293 字符（带 `docs` 指针） |
| `tools/list` | 2,162 token | 2,158 token（10 个常驻） |

**P5 后实测**（token 3+4，同一轮本机口径；前值取 token 1+2）：

| 项 | P5 前 | P5 后 |
| --- | ---: | ---: |
| `tools/list` | 2,170 token（10 个） | 2,162 token（11 个，含常驻 `knowledge_grep`；单条约 +103 token，其余描述压缩抵消） |
| `guide` 默认 `normal` | 1,748 | 1,748 字符 |
| `guide(brief)` | 1,065 | 1,065 字符 |
| `guide(normal, 任务)` | 1,702 | 1,702 字符 |
| `guide(full, 任务)` | 7,777 | 4,234 字符（键只剩 `version / task / loop / routes / skills / shapeHint / next / shape / script / toolGroups`） |
| 干净 check | 328 | 312 字符 |
| 错误 check | 510 | 494 字符 |
| 2 步 StepText | 282 | 282 字符 |
| 冷启动 `guide → units_list → docs_get` | 2,737 | 2,737 字符 |

**改法 5 后实测**（`docs_get` 按小节切片 + lt API 索引；同一轮本机口径）：

| 项 | 改前 | 改后 |
| --- | ---: | ---: |
| `docs_get("api")` 回执 | 1,487 字符 | 3,197 字符（索引列出全部 16 域成员） |
| `docs_get("api/window")` 整页 | 1,448 字符 | 571 字符（页首 + 6 个小节） |
| `docs_get("api/window", section="find")` | — | 444 字符 |
| `fields/script-api` 回执 | 3,567 字符 | 859 字符（只留入口） |
| 典型脚本任务读取（guide + skill + api 单节） | 7,980–9,428 字符 | 4,792 字符 |
| `tools/list` | 2,162 token | 2,177 token（11 个常驻） |
| `rules` | 2,977 字符 | 3,000 字符 |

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
- **草稿可以调草稿**：动作草稿里的 `sub.run` 能指向子动作草稿（`draft.json.kind = subaction` 的那份）。
  解析顺序是 动作内 → 子动作草稿 → 正式库，同 id 时草稿优先；正式动作只看正式库。
  所以 `staging_check` 对这类步骤只给 warning（「引用的是暂存区里的子动作草稿」），
  但采纳动作草稿前必须先把被引用的子动作草稿采纳掉，否则 `DraftPromoter` 直接拒绝。
  删除还被草稿引用的子动作草稿也会被 `DraftStore.Delete` 拦住。

- `revision = sha256(规范化 program + 排序后的 files 内容哈希)`，**必须能从文件内容重算**：
  agent 用自己的 fs 工具改 `program.json` 与 `staging_write` 走同一条 CAS。
- `files/` 允许的扩展名只有 `DraftStore.AssetExtensions`（图片 + `.py/.js/.ps1/.sh/.bat/.cmd/.ahk` + `.cs/.csx` + `.dll` + 文本数据），
  其它类型（安装包 / 模型）直接拒；DLL 允许但单文件 ≤ 32 MB，脚本 / 文本单文件 ≤ 4 MB，图片 ≤ 16 MB，整个 `files/` ≤ 64 MB；
生成 / 上传的 DLL 在预检里标为可执行资产，采纳 / 导入前确认来源。
  `staging_check` / `staging_run` / 采纳前会重扫一遍：agent 拿绝对目录用自带 fs 直写也绕不过去。
- `staging_check` 默认同时预检 `script.*`（含 `files/` 里的脚本文件）的语法，不执行代码；
  `checkScripts=false` 只做结构 / 资产校验。默认回执是 compact（`runnable` / `blocking` / `warning` / `checkToken`），
  要 `checksUnavailable` / 完整 issues / `usedSpecs` / `schema` / `sourceDiff` 用 `sections`；check 只证明结构与语法，不证明运行 / 界面正确。
- `staging_open(sections=steps,variables,files)` 只回需要的块；`format=text` 回整份动作文本（一行一步）。
- `staging_patch` 用 JSON Pointer 做最小改动（`set / add / remove / move`），带 `expectedRevision`；
  回 `changed` / 即时 `blocking` / `warning`（`diff=true` 才回差异）。`blocking=0` 的回执同时带 `checkToken`，
  `staging_save` 用它就不再重复 check；不带 token 仍自动 check 守门。`staging_write` 整份写也回未知键 `warnings`；
  两者都支持 `requestId` 幂等。回执的 `pipeline` 说明当前阶段与下一步，`issues[].fix` 给可 patch 的指针。
- `staging_history` 列最近 3 份保存快照；`staging_restore` 恢复（带 CAS）；`staging_diff` 与 saved / 来源对比；
  `staging_export` 导出 `program.json + files/` 的审阅 zip；`staging_adoption_preview` 只读预检
  （缺素材 / 重复 Id / 需要人步骤 / 运行类步骤 / 脚本）。**它们都不采纳**。
- 写操作遇连接中断：错误回执 `stateUnknown=true`，先 `staging_open` 看 revision 再决定是否重试；不盲重试。
- 动作单元 `ltools.stashRun` 能把一份草稿**内联**跑进正在运行的动作（不另起运行、不抢互斥，
  `ActionEngine.RunProgramInline`）；它与 `staging_run`（独立试运行）是两条路，别混。
- 工作目录：`workdir` 相对路径先认 `actions/<id>` / `staging/<id>`，再退 LTools 目录（`AppPaths.ResolveWorkdir`）。
  子动作的素材根是 `subactions/<id>/files/`；文件类单元要读它用保留变量 `__files` 拼绝对路径。
- 路径参数：绝对路径正斜杠 / 反斜杠都行，运行时统一成 Windows 形式并展开 `%环境变量%`。
  `folder` 参数（如 `file.select.initialDir`）要的是文件夹；写成完整目标文件也能跑（会拆成父目录 + 文件名），
  `staging_check` 会给 warning。静态校验不执行系统对话框 / 文件 IO，所以它只能发现结构 / 类型问题；
  静态无法判定（坐标 / 选择器 / 文案 / 视觉）时再用 `staging_run(wait:true)` 真跑必要片段。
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
- `ltools_staging_run(draftId, startPath?, stopBeforePath?, expectedRevision?, inputs?, source?, requestId?)`：
  - `source=workingCopy`（默认，当前内容）/ `saved`（最近一次 save 的冻结版本）；回执带 `sourceRevision`
    与运行开始快照（program 名称 / 步数 / 时间）。
  - `requestId` 是幂等键：同一 requestId 重复调用返回同一个 runId，不重复执行（进程内）。
  - `startPath` 从某个顶层步骤开始，`stopBeforePath` 跑到该步之前正常收尾——先跑前半段，确认参数与分支，
    再去掉 / 修正不可逆步骤后整份跑（动作草稿、子动作草稿都适用）。嵌套路径会明确报错（前面的控制流会被跳过）。
  - `inputs` 是 JSON 对象，按变量名注入试运行（不填用声明里的默认值）。子动作草稿只接受 `input` 变量。
  - 子动作草稿允许 `flow.return`；跑完在 `ltools_run_output.outputs` 回读 `output` 变量。
  - 需要人操作的步骤在开跑前拦住：`needs_human`（拾取 / 选文件 / 输入框 / 确认框 / 取点，以及部分模式）。
- `ltools_run_output(runId, cursor?, limit?, view?)`：`view=traces`（默认）/ `overview`（状态 / 步数 / 耗时）/
  `events`（每步状态）/ `value`（每步输出与最终 outputs）。轨迹里的 `inputs` 是变量展开后的真实参数。
- 真实执行与面板 / 快捷键跑动作同一套保险（运行指示器 + 停止热键 + 结果提示），没有额外确认框。- 目标文件先备份（或只对副本操作）；浏览器动作边操作边制作，用 `ltools_browser_inspect` 检查页面状态，
  不要靠固定延迟猜。
- 知识包（`format.md` 第 6、7 节）写的是同一套纪律：这是给 agent 的提醒，硬边界仍是 `AllowRealRun`
  与「正式动作只读」。

## 7. 界面

- 「连接 → AI 助手」页在宿主，但不拥有 `ai/`：页面只经 `Features/McpControl`
  （`mcp.status` / `apply` / `resetToken` / `knowledge`），状态轮询要异步。
- 知识包卡片显示版本 / 生成时间 / 动作单元 / 技能 / 卡片数，并提供「重新生成知识包」与「打开目录」；
  manifest 缺失时提示重新生成。
- 「让 agent 帮你连接」只给连接方式（HTTP 地址 / 令牌，或 stdio 命令）；客户端 JSON 归「复制配置」。
  提示词不再重复工具顺序——`ServerInstructions` 与 `ltools_guide` 已经是入口。
- 审计表 `AuditGrid` 5 列（时间 / 工具 / 草稿 / 结果 / 耗时），表格内滚轮转交给页面。
- 暂存区在面板左栏（见 [panel.md](panel.md) 第 9 节），不在设置里。

## 8. 硬约束

- 新增工具不得提供「改正式动作 / 正式子动作」入口；要改就走草稿，采纳只能由用户点。
- 令牌 / 日志 / health 不泄露明文；不把 `Environment.ProcessPath`（宿主里是 `UiHost.exe`）当作 `LTools.exe`，
  stdio 命令用 `AiSettings.StdioExePath`。
- `using ModelContextProtocol.Protocol` 里也有 `LogLevel`，日志 API 要写全限定名。
- 验证：`--selftest --filter knowledge`（卡片 / 示例 / 别名 / 体积 / manifest）、`--filter mcp`（只读执行），
  以及 `tests/AiSmoke` 的写作闭环冒烟（guide → units → create → patch → check → save → history / diff /
  export / preview → restore → run 护栏，含 revision 冲突与错误包形状）。真实 MCP 客户端再连一次走完
  「guide → units → create → patch → check → run → 采纳」。
