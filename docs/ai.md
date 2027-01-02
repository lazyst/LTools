# 连接 · AI 助手（MCP）

一句话：**agent 能读正式动作库、写草稿、经 `staging_adopt`（先 `staging_save`）或用户点采纳写入正式动作、读写八个设置域（`settings / ui / hotkeys / panel / floating / macros / triggers / ai`）、在用户允许后执行正式动作或试运行、查询运行历史与审计；没有直接改正式动作内容的文本 / JSON 写工具，设置写入经域校验、失败不落盘。**

## 1. 配置

`ai/mcp.json`（`Core/Ai/AiSettings.cs`，不进 `configs/`）：

- `Enabled`（默认关）：打开后 AI 客户端才能连上；关掉 = 连不上。
- `AllowRealRun`（默认关）：关着时 `ltools_staging_run`、`ltools_actions_run`、`ltools_browser_inspect`、`ltools_browser_open`、
  `ltools_browser_tabs`、`ltools_probe`、`ltools_http` 都返回 `real_run_disabled`；打开后 agent 可在真实环境执行
  （正式动作 / 草稿试运行 / 键鼠 / 浏览器 / 只读执行 / HTTP 试探 / 命令 / 脚本）。
- `Port`（默认 18766，避开 Quicker 的 18765）。
- `Token`：`lt_` + 32 字节十六进制，首次读取自动生成；日志 / health 一律打码。
- 完整备份（`.ltbak` v2）的「AI 接入偏好」项默认勾选，只把偏好字段（`enabled` / `port` / `allowRealRun`）脱敏导出到包内 `ai/mcp.json`；令牌、`lastError`、知识包、审计与 `mcp-debug.log` 不进备份。单独导入该项时只替换偏好，保留本机令牌（缺失或读坏时生成新令牌）与本机知识包 / 审计，并按新开关 / 端口重启 MCP 服务（详见 [storage.md](storage.md)）。
- 只有这两个开关，没有「审批模式」：边界是「没有直接改正式动作内容的文本 / JSON 写工具；草稿经 `staging_adopt`（先 save；replace 需来源未改）或用户点采纳写入；设置写入经域校验、失败不落盘」，草稿可丢弃；真实执行必须由用户显式允许。
- 设置域读写（`settings / ui / hotkeys / panel / floating / macros / triggers / ai` 八域）与草稿采纳随 MCP 服务启用直接可用；暂无第三个权限开关。`AllowRealRun` 只把关真跑类工具，不拦配置读写与采纳（全量校验 + 来源哈希仍在）。写 `ai` 域也只能改 `enabled / port`，`allowRealRun / token` 只读（`token` 仅在设置页重置）。

## 2. 服务

- `Core/Ai/McpServer.cs`：Kestrel 只绑 `http://127.0.0.1:<port>`，Streamable HTTP、无状态；
  Host 校验 + Bearer 定长比较。默认关闭时 `Apply` / `Stop` 不进 `StopCore` / `StartCore`，不加载
  ASP.NET Core / Kestrel / MCP SDK；工具发现只在真正需要时扫 `AiTools` 一个类型。
  启用后服务从启动即监听（不拒连），首次 `initialize` / `tools/list` 时延与工具面保持原样。
- `Stop()` **不能在调用线程上等关停**（`StopAsync` 的续体会排回 Dispatcher，UI 线程会死锁）；
  只把关停排后台。`Apply()` 也由后台线程调，先有界等旧端口释放。
- stdio 桥：`UiHost.exe --mcp-stdio`（asInvoker）在 `OnStartup` 最前面分流，逐行转发 JSON-RPC；
  它不复制状态，所以必须先在设置里启用服务。`LTools.exe` 是 `requireAdministrator`，普通权限客户端
  用 `CreateProcess` 拉不起来，不能作为默认 stdio 入口。

## 3. 工具

43 个（`Core/Ai/AiTools.cs`），按用途分组；回执是**紧凑 JSON**（`WriteIndented=false`，同一份内容比缩进少 30–40% 字符），
统一带 `ok`，失败带 `{code, message, hint, docs, retryable, stateUnknown}`（需要时附 `issues[]` / `referencing[]` / `actionId` / `placed` 等）。

**工具面只有一层**：`tools/list` 列出全部 43 个工具，`tools/call` 按同一个集合的名字调用；没有「常驻 / 隐藏」之分，
也没有第二份工具名录。会话里用到的探索工具（`health` / `windows_list` / `process_list` / `uia_tree` / `screenshot` /
`ui_preview` / `probe`）与草稿维护工具（`staging_list` / `staging_delete` / `run_output` / `run_stop`）都直接可见。

**知识（先 guide）**：`ltools_guide`、`ltools_knowledge`、`ltools_units`。

**草稿 / 采纳**：`ltools_staging_list`、`ltools_staging_create`、`ltools_staging_read`、
`ltools_staging_write`、`ltools_staging_edit`、`ltools_staging_check`、`ltools_staging_save`、`ltools_staging_adopt`、
`ltools_staging_delete`、`ltools_staging_history`、`ltools_staging_restore`、`ltools_staging_diff`、
`ltools_staging_export`、`ltools_staging_adoption_preview`、`ltools_staging_run`、`ltools_run_output`、
`ltools_run_stop`。

**读正式库（只读）**：`ltools_actions_list`、`ltools_actions_get`（`view=summary` 给每步一行）、
`ltools_subactions_list`、`ltools_subactions_get`。

**正式执行与运行 / 审计查询**：`ltools_actions_run`、`ltools_runs_list`、`ltools_run_get`、`ltools_runs_history`、
`ltools_audit_query`；`ltools_run_stop` 同时停止正式动作运行与 AI 试运行。

**配置读写（八个设置域）**：`ltools_config_get(domain, path?)`、`ltools_config_patch(domain, ops, expectedRevision?, requestId?)`。
`domain` 取 `settings / ui / hotkeys / panel / floating / macros / triggers / ai`；动作组域（`configs/actiongroups.json`）不开放配置补丁读写，只由设置页 / 面板动作组入口、`ActionGroupStore` 与动作组包 `.ltag` 导出 / 导入管理（`.ltag` 同样不含 AI / 本地接口配置、令牌与审计）；按域读规范化 JSON 快照 / 子树并给 `revision`；补丁 1–100 项（`add / replace / remove / move`），路径为 JSON Pointer + 数组 `-` / `@id`；
新增对象省略 `id` 由服务端生成并回 `assigned`（`panel` 用场景 / 分组专用 Id 生成器）；`expectedRevision` 可做 CAS；校验失败整批不落盘并回 `invalid_config` + `issues[]`；
未知域 / 形状错误 `invalid_inputs`，坏配置文件 `config_invalid`。写后按域刷新运行期并回读 `revision`；写 `panel` / `settings / ui / floating / macros` 先回读校验再通知，写 `ai` 后台重启 MCP 服务，`enabled true→false` 时回执先返回并带 `warnings:[service_disabled]`。
只读字段回 `invalid_config`（`issues[].code=readonly_field`）；`settings.translation.apiKey`、`settings.share.token`、`ai.token` 读出为 `***`，把掩码（`***` / `…` / `•` / 全 `*` / 服务端掩码串）写回回 `secret_masked`，给真实新值或省略保留（整段替换 `translation / share` 时省略密钥字段也保留原值，显式 `remove` 才清空）；
`macros` 三热键按 `HotkeyChord` 校验（非法 `chord_invalid`），空串按 `MacroSettings.Load` 回落默认并 warning `hotkey_defaulted`，与启用绑定同键回 `reserved_hotkey`，录制 / 回放中回 `busy`；各域字段范围 / 枚举见 `skills/config` 与 `ConfigFieldRules`。

**探索 / 只读执行（部分需要 `AllowRealRun`）**：`ltools_health`、`ltools_screenshot`、`ltools_windows_list`、
`ltools_process_list`、`ltools_uia_tree`、`ltools_apps_search`、`ltools_browser_inspect`、`ltools_browser_open`、
`ltools_browser_tabs`、`ltools_probe`、`ltools_http`、`ltools_ui_preview`。

- `ltools_guide(task?, brief?)`：**先调它**。命中任务给 ≤2 条路线（`when / read{page, when} / units`）、形态
  `shape`（`script / steps / either`）、选择理由 `shapeWhy` 与 `ruleIds`（`rules.md` 的 4 个 id：
  `boundary / shape / ask / stop`）。新建默认 `script`（脚本动作），仅逐步查看 / 单步重试 / 调整顺序 / 弹界面 /
  1–2 个单元用 `steps`（组合动作）；改已有动作返回 `either`（保持原形态）与原因，`next` 改指
  `ltools_staging_list`（先读 `skills/edit` 并查暂存区同源草稿：有就原地改，没有才复制）；配置路线 `next` 指 `ltools_config_get`。`read.when` 不成立就不读；
  `read.page` 是这次要读的全部。没有路线命中时 `routes` 为空、`next` 指向 `units`，形态仍给默认脚本与理由。
  回执 ≤500 字符（命中 ≤600）；不复述技能正文、卡片与写作循环（分别用 `knowledge` / `units`）。
  `brief` 与默认同形。
- `ltools_knowledge(name?, query?, section?, regex?)`：`name` 读页（`rules / api / api/<域> / skills/<名> /
  fields/<名>`），`query` 全文检索；两者二选一。`skills/*` 与 `api` 始终整页；其余带 `##` 小节的页不给 `section`
  时回小节清单（`kind:outline`，`id / title / chars`），`section="<id>"` 只回那一节。
  检索按空白 / `|` / 逗号 / `、` 切词，任一命中即入选、命中词多的在前，最多 12 条；`regex=true` 时整串按正则。
  回 `{kind:search, count, total, hasMore, matches[{name,line,text}]}`。
  规则页的小节标题带 `{#id}`（如 `## 边界（不可越） {#boundary}`），`section` 用这个 id；标记不进正文。
  未知页 / 未知小节回 `unknown_doc` / `unknown_section`，并给最近 3 个名字。
- `ltools_units(query?, key?, keys?, produces?, consumes?, limit?, operation?)`：`query / produces / consumes`
  查索引（`query` 与 `knowledge` 一样按词切分，并命中操作键 / 中文名 / 说明 / 关键词；顶部 `categories` 是一行
  分类计数；默认 30 条，`key / summary / in / out`，带 `total / hasMore`；声明了 `Operations` 的模块单元行带
  `defaultOperation`，带 query / produces / consumes 的定向检索再带 `operations[]`（默认浏览页不带，避免多个
  模块行顶破 3,600 字符预算；操作细节用 `key + operation` 取操作卡），`requiresHuman` 取 `AnyRequiresHuman`），`key / keys`（≤20）取规格卡
  （`key / name / summary / inputs / outputs / body / condition / pitfalls / example / probeable /
  requiresHuman`，模块单元另带 `defaultOperation` 与 `operations` 摘要）；`key + operation`（或 `key="unit#op"`）
  取该操作的规格卡（`operation / label / kind / default / inputs / outputs / failures / keywords / probeable /
  requiresHuman / conditionalHuman / pitfalls / example`，只列该操作可见参数与输出，未知操作回 `unknown_operation`）。
  单卡 ≤1,300 字符，示例与坑放不下时按预算裁掉。索引 ≤3,600、五张卡 ≤5,000。
  别名与 `produces` / `consumes` 反查都在这里。
- `ltools_staging_create(title, description?, kind?, shape?, copyFromActionId?, copyFromSubActionId?, text?, check?, requestId?)`：
  建草稿，`text` 是整份动作文本（`shape=steps`）或脚本体（`shape=script`）；`shape` 参数说明写清两种形态，
  新建默认脚本动作；回执带 `shape` 与 `shapeWhy` 选择理由（复制已有动作时 `shapeWhy` 是「保持原形态」）；
  `check=true` 顺带做一次 compact check。省略 `shape` 的机械默认保持现状（空草稿建 steps），不当作形态偏好。
  复制来源后的 `next` 指向 `staging_read`（先读再改）；改已有动作要先 `staging_list(origin=all)` 复用同源草稿。
- `ltools_staging_read(draftId, lineStart?, lineCount?)`：按行读可编辑文本；没素材时不回 `files`。
- `ltools_staging_write(draftId, text, expectedRevision?, requestId?)` 整份替换（CAS）；
  `ltools_staging_edit(draftId, edits[], expectedRevision?, requestId?)` 按 `oldText` → `newText` 增量改
  （可带 `lineStart` / `replaceAll`），一批全成或全不落盘；失败回执 `applied` 为空、`revision` 不变。
- **文本是唯一编辑形态**：AI 只读、写这份文本；`program.json` 是落盘形态，由程序从文本生成，不手改。
  `staging_read` 读回的文本原样写回，再读一字不差。
- **`text` 一行一步**：`unit 参数=值 -> 输出=变量`，缩进表示子步骤；参数文本写 JSON 字符串，
  数字 / 布尔裸写，`${变量}` 是变量；属性写 `@note=` / `@disabled` / `@onFail=` / `@delay=` / `@retry=` /
  `@retryDelay=` / `@retryOn=`，显式写出即覆盖动作级默认。
  整份动作文本（`[action]` / `[variables]` / `[steps]` / `[sub 名字]`，变量一行一个 `var 键: 类型 = 默认值`；
  `[action]` 行尾 `stepDefaults={...}` 设动作级默认 `onFail` / `delayMs` / `retry` / `retryDelayMs`，无默认值不写；
  `resident=true` / `allowMultipleInstances=true` / `onRepeat=notify|ignore|action` / `onRepeatAction="动作Id"` 同在这一行，非默认才写）
  用 `staging_read` 读回，写回再读一字不差。
- 脚本动作：`staging_create(shape="script", text="…")` 建 `script.action` 草稿并写脚本体；
  草稿的脚本步骤带 `sourceFile`（相对草稿 `files/` 的字面量路径）时写进那个文件、回执带 `sourceFile`，
  路径越界 / 变量 / 含 `${…}` 都按 `invalid_inputs` 拒绝。`staging_check` 回 `shape`、`errors[]`（行 / 列 / blocking）
  与 `contracts[]`（源码用到的 `lt` 域 → `api/<域>`）。
- `staging_check` 默认 **compact**：`ok / runnable / blocking / warning / revision / shape / issues≤5`
  （问题带 `line` 与可回喂的 `fix.edits`；`checksUnavailable` 只列真正没查的项）。`detail=true` 追加
  `usedSpecs` / `specHash` / `schema` / `sourceDiff` / 全部 issues / `contracts` / `inputs`。
  第一遍仍按注册表生成的 **JSON Schema** 校验原始 `program.json`（类型 / 未知单元 / 未知参数 / 未知输出），
  再跑 `ActionValidator`；schema 指针是 RFC 6901（如 `/steps/0/in/nope`），同一处问题不重复报。
  `ActionValidator` 也校验图标 `icon`：`custom:<sha16>` 必须格式合法（16 位小写十六进制）且能在 `icons/` 找到对应 PNG，
  否则报 error（AI 草稿 / 手写 JSON 不能凭空引用）；其它未知键照旧渲染回退 `app`，`icon` 字符串读写原样透传。
  脚本里的字面量 `lt.Actions.RunStep("键")` 也静态扫：未知键 `error`，`flow./sub./script.` 与 `ui.xaml` `error`，
  带 body 的键 `warning`。
  `create / write / check` 的回执带 `needsHuman`（`path` / `label` / `unit`），先列出会等用户的步骤
  （含脚本里调 `lt.Ui.Ask` 这类单元）；只是提示，不影响 `ok` / `runnable`，没有就不写。
- **next / rules / 省略默认值**：`create / write / edit / check / save / run` 的回执只带一个
  `next: {tool, why}`（下一步调什么、为什么）。
  规则挂载是「页 + 小节」，每条 ≤400 字符：`create` → `rules#shape`，`write` → `skills/author#params`，
  `edit` → `skills/edit#minimal`，`check` → `skills/author#fix`，`run` → `skills/author#run`，
  `save` → `rules#boundary`，`config_patch` → `skills/config#patch`，`staging_adopt` → `skills/config#adopt`；
  `run` 的回执带 `stateUnknown` 时改挂 `rules#boundary` 第 3 句。正文只有一处来源；
  完整形态判据只在 `rules#shape`，`ServerInstructions` 切它的第 1 句，工具描述与回执只引用。
  机械错误（未知单元 / 未知参数 / 类型 / 枚举 / 缺必填）的 `issues[]` 带 `line` 与 `fix: {edits}`，
  `edits` 可原样回喂 `staging_edit`；需要人判断的语义错误不给 fix。
  读结果省略自然默认值：空 `files` / `issues` / `outputs` / `traces` 不写；`run` 没有输出 / 错误 / 轨迹时
  用 `note` 说明「本动作没有声明输出变量」这类事实，不留空对象让模型猜。
- `staging_list` 回 `id / kind / title / status / baseActionId / baseSubActionId …`，默认只列 `origin=mcp`
  （`origin=all` 才含用户草稿；改动作先查同源草稿用 `origin=all`，命中 `baseActionId` 或草稿本身就地复用）；
  `staging_delete(draftId, expectedRevision?, requestId?)` 可删任意草稿（agent / 用户、未保存 / 已保存 / 已采纳），
  可选 CAS 与幂等；仍被其他草稿调用的子动作草稿拒删 `referenced_draft` + `referencing:[{draftId,title}]`；
  已采纳的正式动作 / 子动作不受影响。
  `staging_create` 遇到同名未保存草稿或同源未采纳草稿回 `existingDraftId` + `next`（只提示，不阻止；
  同源提示的 `next` 指 `staging_read`）。
- `staging_adopt(draftId, mode?, expectedRevision?, groupId?, requestId?)`：**采纳草稿**（同 UI 采纳语义）。
  前置：草稿存在且 `program.json` 可读；已 `staging_save` 且保存后未改（否则 `draft_not_saved`）；`expectedRevision`
  可选 CAS（不符 `version_conflict`）；静态校验 + 素材审计有 error 回 `adopt_blocked` + `issues[]`（带 `path` /
  `message`，能机械修时带 `line` / `fix.edits`）；动作草稿引用的子动作草稿未采纳回 `pending_subaction_adopt`；
  `groupId` 先预检（不存在 `not_found`，零副作用）。`mode=new`（默认）：动作在 `PromotedActionId` 仍存在且与草稿
  「Program（Id 归一为 actionId）+ files」哈希一致时幂等复用（`reused=true`），未采纳 / 来源已删新建（`created=true`，
  `files` 为导入素材数），已采纳但内容已变按「另存为新动作」新建；子动作新建（`created=true`，沿用预留 Id）。
  `mode=replace`：动作 / 子动作覆盖来源（`replaced=true`，Id 不变），需 `BaseSourceHash` 与当前来源一致，
  否则 `source_changed`；子动作 replace 回 `callers[]`（≤8，`{kind,owner,where}`）+ `callerCount`。
  动作采纳 / 复用后若给 `groupId`，追加磁贴到该分组并回 `placed:{groupId,groupName,area,sceneId?,sceneName,index}`
  （已有不重复加）；子动作带 `groupId` 回 `invalid_inputs`；采纳已成功但落位写盘失败回 `internal_error` +
  `actionId` + `placed:false`（不回滚正式动作）。`requestId` 幂等；审计目标记 `draftId>actionId`。
- `staging_history / restore / diff / export`：最近 3 份保存快照、恢复、与 saved / 来源对比、导出审阅 zip。
- `staging_adoption_preview`：只读预检（缺素材 / 重复 Id / 需要人步骤 / 运行类步骤 / 脚本清单）；**不采纳**，
  采纳用 `staging_adopt`（需先保存）或用户点。
- `apps_search`：复用开始菜单 / 商店应用 / 桌面 / 注册表目录，给 `app` 的 `launch` 操作取 `target`；
  `target` 是规范启动目标（exe 绝对路径，或 `kind=package` 时的 `shell:AppsFolder\AUMID`），可直接填进 `app#launch`。
- `staging_run`：`source=workingCopy / saved`、`requestId`（幂等）、运行开始快照；
  `wait=true`（`timeoutMs` 夹到 1–120000）阻塞到终态并回 `state / elapsedMs / error / traceTotal / outputs`；
  超时只回当时的 `state` 与 `next`，不取消运行。窗口 / 菜单类动作不会自己结束，`wait` 等到的超时不是失败；
  回执 `finished=false`（含 `wait=false`）时 `next` 指向 `run_output`（看已完成步骤），并写明用 `run_stop`
  停下、不要用外部进程杀 `LTools.ScriptHost`；回执始终带 `runId`。
  完整轨迹用 `run_output` 分页：`view=traces / overview / events`（结果变量在 `staging_run.outputs`，分页游标回 `cursor`）。
  `run_stop` 停这次试运行（与停止热键同一条路径；同一工具也停正式运行），等运行收尾后回 `stopped` / `state` / `finished`。
  `wait=true` 已拿终态时回执直接给 `next`（workingCopy 且 state=ok → `staging_save`，saved → `run_output`，
  失败 → `staging_edit`），不用再补一次 `run_output`。
- `ltools_actions_run(actionId, inputs?, wait?, timeoutMs?, requestId?)`：**执行正式动作**（需 `AllowRealRun`）。
  先校验动作存在且非空、不是常驻动作（`resident_action`）、`inputs` 只接受动作声明的 `direction=input` 变量；
  经 `RunCoordinator` 走与本地接口相同的准入 / 排队 / 并发规则（来源 `mcp`），不是试运行、不独占输入。
  动作默认单实例：同动作已有顶层运行或已在队列时回 `busy`，文案说明是单实例动作并提示可在动作编辑器「运行」页勾选
  「允许动作并发多实例」；开启开关后按全局档位并发 / 排队。
  `wait=true` 阻塞到终态或超时（`timeoutMs` 夹到 1–120000），超时不取消；回执带 `kind=action`、`runId`、
  `actionId`、`state`（`queued / running / ok / failed / stopped / cancelled`）、`finished`、`steps`、`elapsedMs`、
  声明的 `outputs`、`error` / `stopReason` / `parentRunId`（有才写）；`requestId` 幂等复用 `runId`，不重复执行。
  未结束或超时时 `next` 指向 `ltools_run_get`；常驻动作与未知变量直接拒绝。
- `ltools_runs_list(limit?, activeOnly?, actionId?)`：**正式运行快照**（内存 `RunRegistry` 的活跃 + 最近结束），
  按开始时间倒序，可按动作 id 精确过滤；字段为 `runId / actionId / name / state / finished / source / steps / elapsedMs`，
  有则附 `parentRunId / resident / error`。只读。
- `ltools_run_get(runId)`：读一次运行的状态与输出；正式运行返回与 `actions_run` 同形的快照（含 `outputs`），
  AI 试运行返回 `kind=trial` 的摘要（轨迹仍用 `ltools_run_output` 分页）；找不到返回 `not_found`。只读。
- `ltools_runs_history(limit?, offset?, action?, status?, source?, runId?, stats?)`：查询持久化的
  `state/run-history.jsonl`（最多保留 500 条）。`action` 按动作名包含匹配，`status` 只认 `ok / failed / stopped`，
  `source` 接受来源键（`mcp / panel / api / …`）或中文名，`runId` 精确匹配；最新在前，`limit` 默认 20 上限 100，
  `offset` 分页；每行给 `time / runId / action / source / status / elapsedMs / steps` 与有则写的
  `step / path / unit / attempts / error`。`stats=true` 附 `summary`（ok / failed / stopped / averageMs /
  slowestMs 与失败步骤分布 `failures`）。只读。
- `ltools_audit_query(source?, limit?, offset?, query?, result?)`：查询审计日志。`source=mcp`（默认）读
  `ai/audit.log`（AI 工具调用：时间 / 工具 / 目标 / 结果 / 耗时），`api` 读 `api/audit.jsonl`（本地接口：
  时间 / op / 目标 / 结果 / 耗时 / 远端），`all` 合并按时间倒序；`query` 对所有字段模糊匹配，`result` 精确匹配
  （如 `ok / unauthorized / not_found`），`limit` 默认 20 上限 100，`offset` 分页。只返回元数据，不含令牌 /
  程序内容；只读。
- `ltools_screenshot` 与 `ltools_ui_preview` 会返回图片内容（文本 + 图片块）；`ltools_screenshot` 的回执带
  `bounds` 与 `thumbnail.scale`，agent 用「图片像素 ÷ scale + left/top」换算屏幕物理像素；
  `source=window` 走 `PrintWindow`（含边框 / 阴影，与 uia_tree 的 DWM 矩形不是同一口径）。
- `ltools_uia_tree` 给控件名与矩形（导航用）；可按 `title` / `exe` / `className` / `handle` 定位，
  `depth` 默认 12、`limit` 默认 300、4 秒预算；`exe` / `handle` 没命中直接 `not_found`。
- `ltools_browser_inspect` 是只读工具（需要 `AllowRealRun`）：不带 `locator` 给页面大纲（URL / 标题 /
  可交互元素 / 标题 / 地标 / 高频 class，每个元素带候选定位器与匹配数）；带 `locator` 看元素详情；
  再带 `fields` 批量取文本 / 属性。不点击、不滚动、不等待。
- `ltools_probe` 直接执行一个只读动作单元（`units(key)` 里 `probeable=true`）：给 agent 在写步骤前验证
  `file` 的 `read` 操作 / `data` 的纯操作 / `text#regex` / `window` 的 `find` 操作 / `screen#ocr` / `screen#findImage` 的真实行为。
- `ltools_http` 发一次真实请求（需要 `AllowRealRun`）：状态码 / 响应头 / 文本片段 / JSON。
- `ltools_health` 带环境与运行时状态、`knowledge`（版本 / 生成时间 / 单元 / 技能 / 卡片 / 文件数 / manifest）、浏览器会话；
  不重复工具目录（工具名单只在 `tools/list`），也不报预算数字。
- `ltools_actions_list` 的键鼠回放行带 `macro.events` / `durationMs` / `dataChars`；录制数据内联在动作里，
  要复用就 `actions_get` 找到那一步，用文件工具搬进草稿（或让用户重录）。

## 4. 知识包

`Core/Ai/KnowledgePack.cs` 把三类内容写进 `ai/knowledge/`：`Core/Ai/Knowledge/` 的嵌入源（`rules` / 12 篇技能 /
9 篇字段 / `units/cards.json`）、按注册表现算的 `api` 索引与 17 个域页。共 41 个文件。
工具名单不在这里：它只有 `tools/list` 一处。

原则是**一个语义一个家**：同一个问题只在一页有正文，其余页只指过去。入口只有 `guide`：没有路由页、
能力地图页与技能目录页，路由表只存在于 `AiToolHandlers.Knowledge.cs` 的 `Routes`。

```text
rules.md             边界 / 形态 / 问不问 / 何时停，4 节（≤900 字符）
skills/              12 篇技能页：author / edit / script / runtimes / browser / ui / desktop / flows / data / forms / server / config
fields/              9 篇字段页：conditions / binding / browser-locators / macro-data / special-values /
                     failures / http / json-path / screen-region
api.md               lt API 索引：17 个域 → 成员名 + 一句用途
api/<域>.md          17 个域页：一个成员一节（签名 / 参数 / 返回 / 单元 / 示例）
units/cards.json     94 张手写卡（其余按 UnitSpec 自动生成摘要 / 坑）；只由 units 工具现取，不进上下文
.version             程序集版本 + 单元数 + 全部生成内容的哈希
.manifest.json       每个文件的 SHA256 + 生成时间 + 单元 / 技能 / 卡片 / 文件数
```

41 = `rules` + 12 篇技能 + 9 篇字段 + `api` 索引 + 17 个域页 + `cards.json`；`.version` 与
`.manifest.json` 是元数据，不计入页数。

### 4.1 每页的职责与读法

`skills/*` 整篇读；`fields/*` 与 `api/<域>` 只读被指向的一节；一页超过 1,200 字符必须带 `##` 小节（自测守住）。

| 文件 | 职责 | 读法 |
| --- | --- | --- |
| `rules.md` | 边界、形态、问不问、何时停 | 不整页读：`save` 回执挂 `boundary`，`create` 回执挂 `shape`，`ServerInstructions` 切 `shape` 第 1 句；`guide.ruleIds` 只给 4 个 id，按 id 取一节 |
| `skills/author.md` | 从零写组合动作（步骤文本）：形态入口 / 开工 / 写入参数 / 写法 / 坑与修法 / 试跑 / 可直接写的单元 / 离开 | `guide.read.when` 成立才整篇读；读完就写 |
| `skills/edit.md` | 改已有动作 / 暂存区草稿：先查暂存区同源草稿（`baseActionId`）→ 原地 read/edit；没有才复制 → 最小改动 → 回归 | 改已有动作 / 改草稿时整篇读 |
| `skills/script.md` | 新建脚本动作（整个动作是一段 C#）：何时用 / 边界 / `Main` / 参数 / 返回 / 菜单 / `lt` 常用域 / 脚本步骤 | 有参数、返回值、菜单，或 `lt` 成员不在本页时整篇读 |
| `skills/runtimes.md` | Python / PowerShell / AHK / dotnet / 文件脚本与环境检查 | 用解释器或文件脚本时整篇读 |
| `skills/browser.md` | 浏览器：会话 / 白名单 / 错误 / 探索顺序 / 登录例 | 多步、登录态或定位器不稳时整篇读 |
| `skills/ui.md` | `ui.xaml`：形状 / 绑定 / 事件 / 组件与默认样式 / 模板 / 预览 / 安全（单页预算 3,600） | 有事件、组件或预览时整篇读 |
| `skills/desktop.md` | 窗口 / 控件 / 截图 / 取字 / 坐标 / 等待 | 坐标换算、UIA 策略或等待拿不准时整篇读 |
| `skills/flows.md` | 条件 / 循环 / 并行 / 步骤组 / 等待的选择与边界 | 并行、嵌套或跨动作时整篇读 |
| `skills/data.md` | 文本 / JSON / 列表 / 计算 / 类型转换 | 类型转换、JSON 嵌套或聚合超过两步时整篇读 |
| `skills/forms.md` | `ui.form`：字段 / 结果 / 分组 / 校验 | 多字段、分组或校验时整篇读 |
| `skills/server.md` | `server.http`：路由 / 口令 / 子动作输出 / 范围 | 路由带子动作时整篇读 |
| `skills/config.md` | 配置读写（八个设置域）与草稿采纳：补丁路径与 ops、各域校验 / 密钥掩码 / 警告、面板、热键、自动触发、`staging_adopt`（保存前置 / 模式 / 落位 / callers）/ `staging_delete`、离开 | 改设置 / 改面板 / 改自动触发 / 热键绑定 / 改预设组 / 改宏 / AI 接入 / 采纳或删除草稿时整篇读 |
| `fields/conditions.md` | 条件组形状与运算符 | 卡片的 `refs` 或回执指向时，按节读 |
| `fields/binding.md` | 脚本参数：`Main` 参数名、`direction`、`staging_run(inputs)`、空串覆盖默认值 | 脚本传参对不上时按节读；`skills/author#run` 指向它 |
| `fields/browser-locators.md` | 定位器语法与探索顺序 | 定位器不稳时按节读 |
| `fields/macro-data.md` | 键鼠录制数据的形状与边界 | 要搬录制数据时按节读 |
| `fields/special-values.md` | `0` / `-1` / 留空的语义 | 参数取值存疑时按节读 |
| `fields/failures.md` | 失败性质、等待类与命中类、`retryOn`、动作级默认与步骤覆盖 | 失败归因或重试时按节读 |
| `fields/http.md` | `web#request` / `web#download` 的参数与安全 | 写 HTTP 步骤时按节读 |
| `fields/json-path.md` | `data#json` 路径 | 整页读（无小节） |
| `fields/screen-region.md` | `region` 语义与物理像素 | 整页读（无小节） |
| `api.md` | 17 个域 → 成员名 + 一句用途 | 脚本用到 `lt` 而技能页没列的成员时整页读 |
| `api/<域>.md` | 单个域：一个成员一节 | 先看小节清单，再按 `section` 读单成员；域不确定时先读 `api` 索引 |
| `units/cards.json` | 94 张手写卡（别名 / 摘要 / 坑 / 引用 / 示例，其余按声明兜底） | 不进上下文；只由 `units` 工具现取 |

### 4.2 入口：`guide.read`

`guide(task?)` 回 `{version, shape, shapeWhy, routes[≤2], ruleIds[4], next[≤1]}`。每条路线是
`{when, read{page, when}, units}`：

- `read.when` 不成立就不读，直接 `staging_create`；成立就读 `read.page` 整篇，**这就是这次要读的全部**。
- 改已有动作的 `next` 是 `ltools_staging_list`：先读 `skills/edit` 并 `staging_list(origin=all)` 查同源草稿，
  有就 `staging_read` 后 `staging_edit` 原地改，没有才 `staging_create(copyFromActionId)`；配置路线（`skills/config`）的 `next` 是
  `ltools_config_get`；其余命中路线仍指 `staging_create`。
- `routes` 为空表示路线未命中：`units` 检索一次；没有就说没有，不换同义词。
- `shape` 是 `script / steps / either`，`shapeWhy` 是短理由，判定顺序：①用户显式指定形态或明确要求转换
  （如「改成脚本动作 / 改成组合动作」）按用户；②改已有 / 派生动作（编辑意图）保持原形态返回 `either`
  （除非第 ① 条明确转换）；③其余新建动作默认 `script`，逐步查看 / 单步重试 / 调整顺序 / 弹 `ui.xaml` 界面 /
  仅 1–2 个单元或界面路线命中 `steps`。未指定形态时不询问用户。
- `ruleIds` 是 `boundary / shape / ask / stop` 四个；要正文才按 id 读一节。
- `brief` 与默认同形：回执不带工具目录，工具名单只在 `tools/list`。

12 条路线各有一篇技能页（§4.1 的 12 行）；没有路线命中时靠 `units(query)` → `units(key)` 找单元。
配置路线也接「常驻动作 / 常驻运行」关键词（技能目录同步）：`skills/config` 写明「常驻动作」= 动作编辑器右栏「运行」页的
「常驻运行」开关（`resident=true`），不是另一类动作，固定单实例、可配值守 / 再次运行、试运行不受常驻。

### 4.3 取页、取节与未知页

- `knowledge(name)`：`rules` / `api` / `api/<域>` / `skills/<名>` / `fields/<名>`。
- `skills/*` 与 `api` 始终整页；其余页带 `##` 小节时，不给 `section` 只回清单（`kind:outline`，`id / title / chars`），
  `section="<id>"` 回那一节；没有小节的页整页回。
- `knowledge(query, regex?)`：检索现存页与卡片，按词切分（空白 / `|` / 逗号 / `、`），任一命中即入选，
  最多 12 条，命中行带相对路径与行号；`regex=true` 时整串按正则。
- 未知页 / 未知小节回 `unknown_doc` / `unknown_section`，并给最近 3 个名字；不设别名，旧页名直接消失。
- 单元规格不走知识页：`units(query)` 查索引（顶部一行分类计数），`units(key)` 取规格卡（单卡 ≤1,300 字符）。

### 4.4 规则：四节与回执挂载

`rules.md` 只有四节，正文只有这一处来源：

| 小节 | 正文 | 谁挂它 |
| --- | --- | --- |
| `boundary` | 设置经 `config_*` 读写、写前读 / 失败不落盘 / 保留键硬冲突；采纳用 `staging_adopt`（先 `staging_save`；`replace` 需来源未改）；正式动作内容无直接文本 / JSON 写工具；真跑受「允许 AI 真跑」控制，`real_run_disabled` 不重试；`stateUnknown` 先读回不重试（第 3 句） | `staging_save`；`ServerInstructions`（一句入口 + `shape` 第 1 句 + 本节切片，≤300 字符）；`staging_run` 的 `stateUnknown` 分支改挂第 3 句 |
| `shape` | 动作两种形态（脚本动作 / 组合动作）、新建默认脚本、改已有保持、组合线索与脚本边界、不问用户与交付理由 | `staging_create`；`ServerInstructions` 切第 1 句；`guide.ruleIds` 列出 id |
| `ask` | 缺目标、路径、账号、不可逆确认才问；形态、命名、默认值、实现方式不问 | `guide.ruleIds` 列出 id |
| `stop` | `check` 无 error 即交付；`runnable=true` 才跑；需要人的步骤列缺口结束 | `guide.ruleIds` 列出 id |

写作面回执各挂一条「页 + 小节」切片，每条 ≤400 字符，一张回执只挂一条：

| 工具 | 挂载 |
| --- | --- |
| `staging_create` | `rules#shape` |
| `staging_write` | `skills/author#params` |
| `staging_edit` | `skills/edit#minimal` |
| `staging_check` | `skills/author#fix` |
| `staging_run` | `skills/author#run`；回执带 `stateUnknown` 时改挂 `rules#boundary` 第 3 句（二选一） |
| `staging_save` | `rules#boundary` |
| `config_patch` | `skills/config#patch` |
| `staging_adopt` | `skills/config#adopt` |

### 4.5 生成、单一真源与自测

- 手写源在仓库 `Core/Ai/Knowledge/`；`api` / 域页按注册表现算。`Ensure` / `Regenerate` 按内容比对重写，
  **手改运行时文件会被恢复**；退役页（含旧的 `tools.md`）在每次生成时删除，留在磁盘上不会被当成现行规则。
- `--selftest --filter knowledge` 守住：41 个文件、目录 ≤150,000 字符、每页预算、`guide` 回执预算、规则挂载都能解析、
  首读面（`ServerInstructions` / 工具描述 / `guide`）含两种形态与默认脚本、`guide` / `staging_create` 带 `shapeWhy`、
  旧边界表述不再出现在知识页与工具描述、`staging_adopt` 描述含模式与保存前置、
  链接都指向存在的页、无孤儿页、字段目录与文件一一对应、每页读法行、无小节的长页、未知页给出 3 个候选、
  卡片覆盖全部已注册单元、每个 `example` 经 `ActionValidator`、别名与引用存在、manifest 哈希与磁盘一致。
- **暂存区复用（改已有动作）**：`guide` 改已有动作路线给 `skills/edit`（`read.when` 恒成立），`next` 指
  `ltools_staging_list`；`skills/edit` 开工先 `staging_list(origin="all")` 查同源草稿（`baseActionId=id` 或
  指定的 `draftId`），命中就 `staging_read` 后原地 `staging_edit`，目标本身是暂存区草稿也直接用它；没有才
  `staging_create(copyFromActionId=id)`。`staging_list` 回 `baseActionId` / `baseSubActionId`；复制来源的回执
  `next` 指 `staging_read`；重复复制同源草稿回 `existingDraftId` 提示。自测断言在 `KnowledgeSuite.StagedDraftReuse`，
  Golden 流程探针「改动作复用同源草稿」走 guide → staging_list → read → edit，同源草稿数不变。
- 详情仍按需 `units(key)`（`requiresHuman` / `probeable` / `condition.ops`（15 项比较方式）/ `condition.needsRight`
  来自同一份声明；`optionParams` / `specialValues` 这类字段不进卡，特殊值见 `fields/special-values`）。

**P4 收口后实测**（本机口径；`tests/AiGolden` 跑「P4 收口 实测」一轮）：

| 项 | 目标 | P4 收口后 |
| --- | ---: | ---: |
| 工具面 / 全暴露 | 43 / 43 | **43 / 43** |
| `tools/list`（仓库口径） | ≤13,000 token | **12,502 token**（50,842 字符 / 43 工具） |
| `ServerInstructions` | ≤300 字符 | **275 字符**（入口 + `rules#shape` 第 1 句 + `boundary`） |
| 知识页数 / 知识目录字符 | 41 / ≤150,000 | **41 / 125,216** |
| 手写正文（不含 `api` 与卡片） | ≤37,000 | **36,764**（`rules` + 12 技能 + 9 字段，LF） |
| `guide` 默认 / `brief` / 命中任务 | ≤500 / ≤500 / ≤600 | **225 / 225 / 435 字符**（形态探针：脚本 435、组合 389） |
| `rules.md` | ≤900 | **594 字符**（`rules#shape` 单条挂载 149） |
| `skills/author.md` / `skills/script.md` / `skills/edit.md` / `skills/config.md` / `skills/ui.md` | ≤3,400 / ≤2,600 / ≤1,400 / ≤3,000 / ≤3,600 | **3,234 / 2,597 / 1,397 / 3,000 / 3,597 字符** |
| `create` 空回执 / 带 `check` 回执 | ≤620 / ≤1,100 | **539 / 996 字符** |
| `units` 索引 / 单卡最大 / 五张 | 3,600 / 1,300 / 5,000 | **3,359 / 1,282 / 4,930 字符** |
| `knowledge(api)` / 大纲 / 单节 | — | **4,590 / 504 / 345 字符** |
| 冷启动第 14 条调用次数 / 知识字符 | ≤5 次 | **5 / 1,569**（guide + 索引 + 卡） |
| 15 条任务知识读取合计 | ≤7,600（形态优化；单任务 ≤4,000） | **7,562 字符**（每任务 368–1,569，第 14 条 1,569） |
| 脚本参数路径知识读取 | ≤6,300 | **3,779 字符**（guide + `skills/script` + `api/clipboard` 单节） |
| 干净 / 错误 check · 2 步文本 | 700 / 1,500 / 800 | **434 / 662 / 238 字符**（golden 探针；自测错误 check 748） |
| `--selftest` | 0 失败 | **1,204 用例**（Release 51,722 断言；0 失败） |
| `tests/AiGolden` | 15 / 15 + 形态 / 复用 / 配置采纳探针 | **15 / 15**（首次通过，真跑 `state=ok`，预算全 OK；形态探针 2 / 2、复用探针 1 / 1、配置 / 采纳探针 1 / 1，2,049 / 2,200 字符） |

15 条任务知识读取合计的原 P2 门槛是 6,508 字符（`shape` / `shapeWhy` 与形态说明之前）；形态优化后每条
`guide` 多出形态与理由约 60 字符，实测 7,508；本次改已有动作的 `next` 改指 `staging_list`，第 12 条
`guide` 多 54 字符，合计 7,562，仍在上限 **7,600** 内（余 38），保留布尔门禁与「单任务 ≤4,000」硬断言。

单卡不再落盘：`units/cards.json` 是唯一卡片数据源，`units(key)` 现取（`pitfalls / example` 放得下才附，
单卡 ≤1,300 字符）；检索仍覆盖 `units/cards.json`。技能正文用 `knowledge(name="skills/<名>")` 整页读。

`tools/list` 预算从 2,200 提到 11,000，再随 MCP 扩展提到 13,000：P0 起工具全暴露，隐藏工具对标准客户端不可达，只能全列。
现行 43 个工具（在 38 个基础上新增 5 个：正式动作执行 `ltools_actions_run`，运行查询 `ltools_runs_list` /
`ltools_run_get`，运行历史 `ltools_runs_history`，审计查询 `ltools_audit_query`）实测 12,502 token（50,842 字符），
仍在 13,000 内（余 498 token）；**参数说明不是可压项**——删 schema 等于让客户端不会调用，允许削减的只有与 `skills` 重复的描述正文。
后续再增工具或必须补的描述超出 13,000 时，再统一调整门禁与文档。

## 5. 草稿

`Core/Ai/DraftStore.cs`：`staging/<draftId>/`

```text
program.json   唯一内容真源（ActionProgram：名称 / 图标 / 说明 / 变量 / 步骤；由动作文本生成，AI 不手写）
draft.json     宿主状态（kind、来源动作 / 子动作、已采纳 Id、上次 revision）
files/         图片 / 脚本 / 文本数据 / 生成 DLL（图片 ≤ 16 MB、DLL ≤ 32 MB、其它单个 ≤ 4 MB，整夹 ≤ 64 MB）
```

- `draft.json.kind = action | subaction`。子动作草稿的 `program` 固定 `resident=false`、`restart=off`、
  `onRepeat=notify`、`onRepeatAction=""`、`subActions=[]`；
  变量用 `direction` 标 `input / output / local`。新建子动作草稿预留最终子动作 Id（草稿目录 Id 就是未来 Id），
  复制来源草稿保留源 Id，采纳为「新子动作」时改写自调用。
- 子动作草稿走 `SubActionDraftRunner`：`ValidateSubAction`（`flow.return` 合法、输入 / 输出方向、输出赋值、成环）
  + 草稿素材 + 脚本语法。试跑直接跑它的步骤并打开 `AllowReturn`；自己作为本地子动作加入测试程序，
  自调用命中草稿而不是正式库；输出按 `output` 变量过滤。
- **草稿可以调草稿**：动作草稿里的 `sub.run` 能指向子动作草稿（`draft.json.kind = subaction` 的那份）。
  解析顺序是 动作内 → 子动作草稿 → 正式库，同 id 时草稿优先；正式动作只看正式库。
  所以 `staging_check` 对这类步骤只给 warning（「引用的是暂存区里的子动作草稿」），
  但采纳动作草稿前必须先把被引用的子动作草稿采纳掉，否则 `DraftPromoter` 直接拒绝。
  删除还被草稿引用的子动作草稿也会被 `DraftStore.Delete` 拦住；设置页 / 面板批量删除草稿时，
  `DraftStore.PlanDelete` 先排好「调用方先删、被调子动作后删」，仍被未选中草稿引用的子动作草稿跳过并在结果里写明原因。

- `revision = sha256(规范化 program + 排序后的 files 内容哈希)`，**必须能从文件内容重算**：
  文本写回与直接改文件走同一条 CAS；AI 只走文本。
- `files/` 允许的扩展名只有 `DraftStore.AssetExtensions`（图片 + `.py/.js/.ps1/.sh/.bat/.cmd/.ahk` + `.cs/.csx` + `.dll` + 文本数据），
  其它类型（安装包 / 模型）直接拒；DLL 允许但单文件 ≤ 32 MB，脚本 / 文本单文件 ≤ 4 MB，图片 ≤ 16 MB，整个 `files/` ≤ 64 MB；
生成 / 上传的 DLL 在预检里标为可执行资产，采纳 / 导入前确认来源。
  `staging_check` / `staging_run` / 采纳前会重扫一遍：agent 拿绝对目录用自带 fs 直写也绕不过去。
- `staging_check` 默认同时预检 `script.*`（含 `files/` 里的脚本文件）的语法，不执行代码；
  默认回执是 compact（`ok / runnable / blocking / warning / revision / shape`，问题 ≤5、带 `line` 与 `fix`），
  要 `usedSpecs` / `schema` / `sourceDiff` / 全部 issues 用 `detail=true`；check 只证明结构与语法，不证明运行 / 界面正确。
- `staging_read(lineStart?, lineCount?)` 按行读可编辑文本；`staging_write(text)` 整份写、`staging_edit(edits)` 增量改
  （一批全成或全不落盘），两者都带 `expectedRevision` 与 `requestId` 幂等。
  回执的 `next` 给下一步，`issues[].fix.edits` 可原样回喂 `staging_edit`。
- `staging_history` 列最近 3 份保存快照；`staging_restore` 恢复（带 CAS）；`staging_diff` 与 saved / 来源对比；
  `staging_export` 导出 `program.json + files/` 的审阅 zip；`staging_adoption_preview` 只读预检
  （缺素材 / 重复 Id / 需要人步骤 / 运行类步骤 / 脚本）。**它们都不采纳**；采纳见下节。
- `staging_delete` 可删任意草稿（agent / 用户、未保存 / 已保存 / 已采纳），可选 `expectedRevision` CAS 与 `requestId`；
  仍被其他草稿调用的子动作草稿拒删 `referenced_draft`（回 `referencing:[{draftId,title}]`）；已采纳的正式库不受影响。
- 写操作遇连接中断：错误回执 `stateUnknown=true`，先 `staging_read` 看 revision 再决定是否重试；不盲重试。
- 动作单元 `ltools.stash` 的 `run` 操作能把一份草稿**内联**跑进正在运行的动作（不另起运行、不抢互斥，
  `ActionEngine.RunProgramInline`）；它与 `staging_run`（独立试运行）是两条路，别混。
- 工作目录：`workdir` 相对路径先认 `actions/<id>` / `staging/<id>`，再退 LTools 目录（`AppPaths.ResolveWorkdir`）。
  子动作的素材根是 `subactions/<id>/files/`；文件类单元要读它用保留变量 `__files` 拼绝对路径。
- 路径参数：绝对路径正斜杠 / 反斜杠都行，运行时统一成 Windows 形式并展开 `%环境变量%`。
  `folder` 参数（如 `file` 的 `select` 操作 `initialDir`）要的是文件夹；写成完整目标文件也能跑（会拆成父目录 + 文件名），
  `staging_check` 会给 warning。静态校验不执行系统对话框 / 文件 IO，所以它只能发现结构 / 类型问题；
  静态无法判定（坐标 / 选择器 / 文案 / 视觉）时再用 `staging_run(wait:true)` 真跑必要片段。
- 采纳动作（`ltools_staging_adopt`）：`DraftPromoter` 把 `files/*` 复制进 `actions/<id>/files/`，保留 `files/x.png`
  引用，内容相同的素材走硬链接。单步目标类形状且 `icon="target"` 的草稿（`app#launch` / `file#open` /
  `file#explorerOpen`）落成对应简单动作（写 `SimpleKind=launchApp/openFile/openFolder`，与暂存卡目标图标一致）；
  `replace` 从已有简单动作复制且仍保持该种类单步形状（图标可换 `custom:` / 内置）保留 `SimpleKind`，改为多步或其它
  形状则清空并把 `target` 映射为内置键、不留残留。前提是已 `staging_save` 且之后未改（否则 `draft_not_saved`）；
  校验 / 资产审计失败回 `adopt_blocked` + `issues[]`；`mode=new`（默认）在 `PromotedActionId` 仍存在且与草稿
  「Program（Id 归一为 actionId）+ files」内容哈希一致时幂等复用（`reused=true`，不新建、不重复 `files`），
  未采纳或来源已删新建（`created=true`），已采纳但内容已变按「另存为新动作」新建；`mode=replace` 需 `BaseActionId`
  有且 `BaseSourceHash` 与来源当前哈希一致（否则 `source_changed`），通过则整目录替换素材并更新动作，Id 不变
  （`replaced=true`）。给 `groupId` 时先预检分组
  （不存在 `not_found` 零副作用），采纳 / 复用后用共享 `PanelLibrary.AddTile` 追加磁贴并回
  `placed:{groupId,groupName,area,sceneId?,sceneName,index}`；采纳已成功但落位写盘失败回 `internal_error` +
  `actionId` + `placed:false`，不回滚正式动作。`requestId` 幂等；审计目标记 `draftId>actionId`。
- 采纳子动作：`SubActionAdoption` 新建时写 `subactions/<id>.json` + `subactions/<id>/files/`（`mode=new` → `created=true`）；
  覆盖来源（`mode=replace`）用 `BaseSourceHash` 做 CAS，先校验、再整目录换素材、最后写 JSON，成功回 `replaced=true`
  与 `callers[]`（`SubActionStore.FindReferences`，最多 8 条 `{kind,owner,where}`）+ `callerCount`；
  `BaseSubActionId` / `BaseSourceHash` 在每次采纳后更新为刚写入的版本；子动作草稿给 `groupId` 回 `invalid_inputs`。
- 保存不是采纳：`staging_save` 只冻结草稿版本（回执 `next` 指 `staging_run`）；采纳只由 `staging_adopt` 或用户在暂存区点。
  重复调 `staging_adopt(mode=new)` 且内容未变是幂等复用，不产生重复动作。

## 6. 真实执行

- **没有干跑**：`ltools_staging_run` 与 `ltools_actions_run` 直接作用在用户真实环境里；`AllowRealRun` 是唯一的硬开关。
  正式动作用 `ltools_actions_run`（走正常运行准入 / 队列与运行历史，来源记 `mcp`）；只有待写 / 待改的草稿才用
  `ltools_staging_run`（试运行独占输入、不写运行历史）。
- 含 `run.start` / `run.wait` / `run.stop` 的草稿**不能由 agent 试运行**（`run_in_trial_disabled`）：
  试运行整段独占输入，子运行会等父运行持有的输入闸而互锁。草稿可以保存，由用户手动运行。
- **读环境先探**：窗口 / 进程看 `ltools_windows_list` / `ltools_process_list`，控件看 `ltools_uia_tree`（可按 `exe` / `handle`），
  屏幕上的字 / 图 / 像素用 `ltools_probe`（`screen#ocr` / `screen#findImage` / `screen#findText` / `screen#pixel`），
  接口用 `ltools_http`。验证过的参数再写进草稿，别把探索步骤留在成品里。
- **探索不建临时动作**：看页面 / 找定位器 / 批量取字段用 `ltools_browser_open` + `ltools_browser_inspect`
  （必要时 `ltools_browser_tabs`）；草稿只放最终动作。
- `ltools_staging_run(draftId, startPath?, stopBeforePath?, inputs?, source?, requestId?, wait?, timeoutMs?)`：
  - `source=workingCopy`（默认，当前内容）/ `saved`（最近一次 save 的冻结版本）；回执带 `sourceRevision`
    与运行开始快照（program 名称 / 步数 / 时间）。
  - `requestId` 是幂等键：同一 requestId 重复调用返回同一个 runId，不重复执行（进程内）。
  - `startPath` 从某个顶层步骤开始，`stopBeforePath` 跑到该步之前正常收尾——先跑前半段，确认参数与分支，
    再去掉 / 修正不可逆步骤后整份跑（动作草稿、子动作草稿都适用）。嵌套路径会明确报错（前面的控制流会被跳过）。
  - `inputs` 是 JSON 对象，按变量名注入试运行（不填用声明里的默认值）。子动作草稿只接受 `input` 变量。
  - 子动作草稿允许 `flow.return`；结果变量在 `staging_run.outputs`（`wait=true` 直接回），轨迹里的 `outputs` 用 `ltools_run_output` 看。
  - 需要人操作的步骤在开跑前拦住：`needs_human`（拾取 / 选文件 / 输入框 / 确认框 / 表单 / 等按键，以及部分模式；
    脚本里调 `lt.Ui.Ask` 这类单元同样算）。
- `ltools_run_output(runId, cursor?, limit?, view?)`：`view=traces`（默认）/ `overview`（状态 / 步数 / 耗时）/
  `events`（每步状态与输出）；分页游标回 `cursor`。轨迹里的 `inputs` 是变量展开后的真实参数。
- 运行 / 审计查询：`ltools_runs_list` / `ltools_run_get` 读当前与最近正式运行（含 `outputs`），
  `ltools_runs_history` 读 `state/run-history.jsonl`（支持 action / status / source / runId 过滤与 `stats`），
  `ltools_audit_query` 读 MCP 与本地接口审计（`source=mcp|api|all`，`query` / `result` 过滤）。全部只读，不返回令牌或程序内容。
- 真实执行与面板 / 快捷键跑动作同一套保险（运行指示器 + 停止热键 + 结果提示），没有额外确认框。
- 目标文件先备份（或只对副本操作）；浏览器动作边操作边制作，用 `ltools_browser_inspect` 检查页面状态，
  不要靠固定延迟猜。
- 知识包（`skills/author#run` 与 `rules#boundary`）写的是同一套纪律：这是给 agent 的提醒，硬边界仍是 `AllowRealRun`
  与「正式动作内容只经采纳写入（无直接文本 / JSON 写工具）」。

## 7. 界面

- 「连接 → AI 助手」页在宿主，但不拥有 `ai/`：页面只经 `Features/McpControl`
  （`mcp.status` / `apply` / `resetToken` / `knowledge`），状态轮询要异步。
- 知识包卡片显示版本 / 生成时间 / 动作单元 / 技能 / 卡片 / 文件数，并提供「重新生成知识包」与「打开目录」；
  manifest 缺失时提示重新生成。
- 接入说明卡片顶部是 HTTP / stdio 两格下划线页签（左对齐，选中只靠 2px 下划线），切换时地址 / 命令、
  按钮文案与提示语一起换。正文只给连接方式（HTTP 地址 / 令牌，或 stdio 命令），不附工作顺序——
  `ServerInstructions` 与 `ltools_guide` 已经是入口；客户端 JSON 归「复制配置」。
- 审计表 `AuditGrid` 5 列（时间 / 工具 / 草稿 / 结果 / 耗时），表格内滚轮转交给页面。
- 暂存区在面板左栏，也在 设置 →「动作 → 暂存区」提供同一份草稿的列表页（见 [panel.md](panel.md) 第 9 节）。

## 8. 硬约束

- 正式动作 / 子动作内容没有直接文本 / JSON 写工具；要改就走草稿 → 采纳（用户点或 `ltools_staging_adopt`：
  先 `staging_save`；`new` 新建 / 复用 / 另存，`replace` 需 `BaseSourceHash` 一致；子动作 `replace` 回 `callers`）。
  设置域经 `config_get / config_patch` 读写（八域：`settings / ui / hotkeys / panel / floating / macros / triggers / ai`），
  仍须域校验、失败不落盘、写后刷新；密钥字段脱敏且拒绝掩码写回。
- 令牌 / 日志 / health 不泄露明文；不把 `Environment.ProcessPath`（宿主里是 `UiHost.exe`）当作 `LTools.exe`，
  stdio 命令用 `AiSettings.StdioExePath`。
- 正式执行仍受 `AllowRealRun` 把关：`ltools_actions_run` 拒绝常驻动作，只接受声明的 `input` 变量；正式动作内容仍无直接
  文本 / JSON 写入口。`ltools_runs_list / run_get / run_stop / runs_history / audit_query` 只读运行状态与审计元数据，
  不返回令牌或程序内容。
- `using ModelContextProtocol.Protocol` 里也有 `LogLevel`，日志 API 要写全限定名。
- 验证：`--selftest --filter knowledge`（卡片 / 示例 / 别名 / 体积 / manifest / 挂载 / 工具面）、`--filter config`（八域补丁引擎 / 域校验 / 面板级联 / 脱敏掩码 / 写后刷新 / `StagingAdoptSuite` 采纳与删除全状态矩阵）、`--filter mcp`（只读执行），
  以及 `tests/AiSmoke` 的写作闭环与配置 / 采纳冒烟（guide → units → create(text) → read → edit → check → save →
  history / diff / export / preview → restore → run 护栏 → config_get / config_patch → staging_adopt（new / 复用 / replace / 子动作 callers）→
  staging_delete（任意草稿与被引用拒删），含 revision 冲突与错误包形状）。真实 MCP 客户端再连一次走完
  「guide → units → create → edit → check → run → 采纳」。`tests/AiGolden` 15 / 15 与配置 / 采纳探针（≤2,200 字符）。
