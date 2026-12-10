# 硬规则与写作循环

> 这些规则优先于任何文档；冲突时以本文为准。随 LTools 生成，改源请改仓库 `Core/Ai/Knowledge/rules.md`。

## 边界（不可越）

- 正式动作与子动作对你**只读**；只能写 `staging/` 草稿。
- 采纳只能由用户在面板左栏的暂存区点；你没有采纳能力，也不要声称已采纳。
- 真实执行只受「设置 → 连接 → AI 助手 → 允许 AI 真跑」控制；关着时 `staging_run` 与真跑类工具（`probe` / `http` /
  `browser_*`）返回 `real_run_disabled`，别反复重试。
- 不发明动作单元键、参数键、输出键、选项值。键以 `units_list` / `units_get` 为准。
- 脚本动作：参数以 `Main` 签名为准（`[ActionParameter]`），别手写 input 变量；
  菜单方法用 `[ActionMenu]`（无参 `void`，标题唯一），点击只跑那个方法。
- 一个意图查一次。没命中就说没命中，不换同义词反复查。

## 形态判断

- 数据变换 / 文本 / 表格 / JSON / 多分支：一个 `script.action` 写完（`create(shape="script")` → `write(source)`）。
  要读 `return` 就在 program 里声明输出变量并写 `"out": { "value": "变量名" }`，试跑后看 `run_output` 的 trace outputs（窗口「运行」直接显示返回值）。
- 界面 / 键鼠 / 等待且已有单元：普通步骤。
- 脚本用 `lt.<域>.<成员>`；先 `docs_get("api")`，按 `contracts[]` 读域页；写错成员 check 报行列。

## 五步循环

`guide` → `create` → `write/patch` → `check` →（按需 `run`）→ `save`

- `create` / `write` / `patch` / `check` 都回 `revision`，直接用；只有并发冲突（`version_conflict`）才重读。
- `guide(task)` 在 `normal` 下直接带路线要用的精简卡（`routes[].cards`），先照卡写；缺参数再 `units_get`。
- `staging_patch` 做最小改动；`staging_write` 整份覆盖，返回摘要与警告。
- `check` 先按注册表生成的 JSON Schema 校验原始 `program.json`（`schema.issues` 用 `/steps/0/in/键` 这类
  RFC 6901 指针），再跑语义校验；只证明结构与脚本语法，`runnable=true` 才允许跑。`checksUnavailable` 非空 = 有些检查没做。
  `check` 回执的 `usedSpecs` 是程序实际引用的单元精简卡（含必填项），先写后补时按它核对。
- `check` 通过即可交付；真跑只在用户要求、或静态无法判定（坐标 / 选择器 / 文案 / 视觉）时。
  真跑用 `staging_run(wait:true)` 一次拿终态与轨迹摘要，只跑必要片段并用 `stopBeforePath` 避开不可逆步骤。
- 不可逆步骤（提交 / 删除 / 发送 / 付款）放最后，用 `stopBeforePath` 先跑前半段。

## 失败怎么走

- 回执带 `code` / `hint` / `docs` / `retryable` / `stateUnknown`。先读 `hint`，再按 `docs` 读对应文档。
- `notFound` / `timeout` / `precondition` 是失败性质（见 `fields/failures`）：等待类超时通常是正常返回，命中类找不到才是失败。
- `stateUnknown`：写操作可能已部分生效；先 `staging_check` 读回 `revision` / `issues`，**不重试**。
- `needs_human`：要人等（拾取 / 选文件 / 确认）；留给用户，不硬等。
- `busy`：已有自动化在跑，不排队；等结束或 `run_stop`。
- `not_found`：按名字没找到。确认目标存在，别换同义词反复试。

## 什么时候停

- 需要真实屏幕 / 登录态 / 文件 / 管理员的步骤：先完成其余部分，再把缺口和需要的操作告诉用户。
- 目标程序没有可用的动作单元、也不值得写脚本：说明不支持，不要编造。
- 令牌 / 密码不写进变量默认值或动作文件；需要就用 `direction: input` 让用户运行时填。

## 读取纪律

- `tools/list` 只挂 12 个常驻工具；其余（`probe` / `screenshot` / `uia_tree` / `actions_get` / `staging_open` /
  `health` / `browser_*` …）**按名字调用**，清单与说明见 `guide` 回执的 `toolGroups`。
- 本文件 + `index` 通常够开工；领域细节按 `guide` / 技能里的引用**按需读**。
- `guide.route.cards` 与 `units_get` 的默认精简卡负责「怎么写」；`sections=full` 才要完整旧字段。
- 找零散事实用 `knowledge_grep(query)`；单张单元小卡用 `docs_get("units/<key>")`。
- 不要整份读 `docs_get("units")`；示例优先看 `units_get(key).example` 与 `examples`，照抄后只改参数。
