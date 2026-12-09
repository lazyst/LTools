# 硬规则与写作循环

> 这些规则优先于任何文档；冲突时以本文为准。随 LTools 生成，改源请改仓库 `Core/Ai/Knowledge/rules.md`。

## 边界（不可越）

- 正式动作、动作内子动作、公共子动作对你**只读**；你只能写 `staging/` 草稿。
- 采纳只能由用户在面板左栏的暂存区点；你没有采纳能力，也不要声称已采纳。
- 真实执行只受「设置 → 连接 → AI 助手 → 允许 AI 真跑」控制；关着时 `staging_run` / `probe` / `http` /
  `browser_*` 返回 `real_run_disabled`，别反复重试。
- 不发明动作单元键、参数键、输出键、选项值。键以 `units_list` / `units_get` 为准。
- 脚本动作（`script.action`）：参数以 `Main` 签名为准（`[ActionParameter]`），别手写它的 input 变量；
  菜单方法用 `[ActionMenu]`（无参 `void`，标题唯一），点击只跑那个方法。
- 一个意图查一次。没命中就说没命中，不换同义词反复查。

## 五步循环

`units` → `create/open` → `patch` → `check` → `run` → `save`

- 写前先 `staging_open` 拿 `revision`；写操作带 `expectedRevision`，冲突（`version_conflict`）就重读再写。
- `staging_patch` 用 JSON Pointer 做最小改动；`staging_write` 整份覆盖，返回变更摘要与警告。
- `check` 先按注册表生成的 JSON Schema 校验原始 `program.json`（`schema.issues` 用 `/steps/0/in/键` 这类
  RFC 6901 指针），再跑语义校验；只证明结构与脚本语法，`runnable=true` 才允许跑。`checksUnavailable` 非空 = 有些检查没做。
- 运行/界面正确性必须真跑；真跑要 `AllowRealRun`，且会真的动键鼠、执行脚本。
- 不可逆步骤（提交 / 删除 / 发送 / 付款）放最后，用 `stopBeforePath` 先跑前半段。

## 失败怎么走

- 回执带 `code` / `hint` / `docs` / `retryable` / `stateUnknown`。先读 `hint`，再按 `docs` 读对应文档。
- `notFound` / `timeout` / `precondition` 是失败性质（见 `fields/failures`）：等待类超时通常是正常返回，命中类找不到才是失败。
- `stateUnknown=true`：写操作可能已经部分生效。先 `staging_open` 看 `revision`，再决定是否重试；**不盲重试**。
- `needs_human`：这一步要人等（拾取 / 选文件 / 输入框 / 确认 / 取点）。把它留给用户，不要硬等。
- `busy`：已有自动化在跑，不排队；等结束或 `run_stop`。
- `not_found`：按名字没找到。确认目标存在，别换同义词反复试。

## 什么时候停

- 需要真实屏幕 / 登录态 / 文件 / 管理员的步骤：先完成其余部分，再把缺口和需要的操作告诉用户。
- 目标程序没有可用的动作单元、也不值得写脚本：说明不支持，不要编造。
- 令牌 / 密码不写进变量默认值或动作文件；需要就用 `direction: input` 让用户运行时填。

## 读取纪律

- 本文件 + `index` 通常够开工；领域细节按 `guide` / 技能里的引用**按需读**。
- 单元卡片（`units_list`）负责「去哪找」；`units_get` 负责「怎么写」。不要整份读 `docs_get("units")`。
- 示例优先看 `units_get(key).example` 与 `examples`，照抄后只改参数。
