# 硬规则与写作循环

> 优先于任何文档；冲突时以本文为准。改源请改仓库 `Core/Ai/Knowledge/rules.md`。

## 边界（不可越） {#boundary}

- 正式动作与子动作对你**只读**；只能写 `staging/` 草稿。
- 采纳只能由用户在面板左栏的暂存区点；你没有采纳能力，也不要声称已采纳。
- 真实执行只受「设置 → 连接 → AI 助手 → 允许 AI 真跑」控制；关着时真跑类工具返回 `real_run_disabled`，别重试。
- 不发明动作单元键、参数键、输出键、选项值；键以 `units` 索引与 `units(key)` 规格卡为准。
- 一个意图查一次。没命中就说没命中，不换同义词反复查。

## 形态判断 {#shape}

- 默认 `script.action`：文本 / 数据 / 文件 / 网络 / 循环用代码实现；键鼠、窗口、截屏调 `lt.*` 单元。
- 组合步骤仅用于：要在步骤树里逐步查看、单步重试或调整顺序；要弹界面（`ui.xaml` / `ui.textWindow`）；或仅 1–2 个单元。
- 形态由模型判断；用户指定时按指定，缺目标 / 路径 / 账号时再问。
- 组合步骤的返回值写 `-> value=变量名`（变量用 `direction: output`）；脚本形态用 `return`。

## 五步循环 {#loop}

`guide` → `create(text, check=true)` →（按需 `read` / `edit` / `run`）→ `save`

- `text` 是整份动作文本（`[action]` / `[variables]` / `[steps]` / `[sub 名字]`）或脚本体；AI 没有 JSON 写入口，落盘的 `program.json` 不用你写。
- `create` / `write` / `edit` / `check` 都回 `revision`，直接用；只有 `version_conflict` 才重读。
- 参数查 `units(key)` 规格卡；卡里的 `example` 给的是那几步与参数，按文本写法落成一行一步，只改参数。
- 回执的 `next` 只有一件：下一步调什么、为什么。机械错误按 `issues[].fix.edits` 原样喂 `staging_edit`。
- 要 `usedSpecs` / `schema` / `sourceDiff` 时给 `detail=true`。

## 参数写法 {#params}

- 参数写在那一步：`unit 参数=值`；键以 `units(key).inputs` 为准，别发明。
- 可见参数省略即取默认值；隐藏参数（被其它参数挡住的）照原样保留，别省。
- 未知参数是 error，按 `fix.edits` 删；脚本动作的参数只在 `Main` 签名里声明，不写 `variables`。

## 增量改 {#edit}

- 改一处用 `staging_edit(edits)`：`oldText` 取行原文（缩进算内容），一批全成或全不落盘。
- 整篇重写只在新建或大改时用 `staging_write`。
- `applied[].lineStart` 是实际改到的行；失败回执 `applied` 为空、`revision` 未变。

## 按诊断修 {#fix}

- 先看 `blocking` / `warning` 与 `issues[]`；每条带 `line`、`path` 与 `fix.edits`。
- 机械错误（未知单元 / 未知参数 / 类型 / 枚举 / 缺必填）把 `fix.edits` 原样喂 `staging_edit`，别整篇重写。
- 需要人判断的语义错误没有 `fix`：按 `hint` 改那一行。

## 真跑 {#run}

- 真跑只在用户要求或静态无法判定时；`staging_run(wait=true)` 一次拿终态、`outputs` 与 `traceTotal`。
- 跑通即停；不要再补一次 `check` 或 `run_output`。
- 不可逆步骤（提交 / 删除 / 发送 / 付款）放最后，用 `stopBeforePath` 先跑前半段。

## 保存与采纳 {#adopt}

- `save` 只冻结这一版草稿，不是采纳；采纳只能由用户在面板点。
- 保存前自动校验，有 error 拒绝保存；保存后 `savedRevision` 是这一版的 revision。

## 什么时候停 {#stop}

- 需要真实屏幕 / 登录态 / 文件 / 管理员的步骤：先完成其余部分，再把缺口和需要的操作告诉用户。
- 目标程序没有可用单元、也不值得写脚本：说明不支持，不要编造。
- 令牌 / 密码不写进变量默认值或动作文件；需要就用 `direction: input` 让用户运行时填。
- 校验通过即可交付；`runnable=true` 才允许跑。

## 失败怎么走 {#failure}

- 回执带 `code` / `hint` / `docs` / `retryable` / `stateUnknown`。先读 `hint`，再按 `docs` 读对应文档。
- 失败性质（`notFound` / `timeout` / `precondition`）见 `fields/failures`：等待类超时是正常返回，命中类找不到才是失败。
- `stateUnknown`：写操作可能已部分生效；先 `staging_check` 读回 `revision` / `issues`，不重试。
- `needs_human`：要人等（拾取 / 选文件 / 确认）；留给用户，不硬等。
- `busy`：已有自动化在跑，不排队；等结束或 `run_stop`。

## 读取纪律 {#reading}

- `tools/list` 只挂 10 个常驻工具；其余（`probe` / `screenshot` / `uia_tree` / `actions_get` / `staging_*` 维护 / `health` / `browser_*`）按名字调用；清单见 `guide.more`。
- 本文件 + `index` 通常够开工；领域细节按 `guide` / 技能里的引用按需读。
- `units(key)` 的规格卡负责「怎么写」（参数 / 坑 / 示例）；`units` 目录页只列分类。
- 脚本 API：`knowledge(name="api")` 找成员，`api/<域>` 读参数与示例；写错 check 报行列。
- 找零散事实用 `knowledge(query=…)`；示例优先看 `units(key).example` 与 `examples`。
