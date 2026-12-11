# 硬规则与写作循环

> 这些规则优先于任何文档；冲突时以本文为准。随 LTools 生成，改源请改仓库 `Core/Ai/Knowledge/rules.md`。

## 边界（不可越）

- 正式动作与子动作对你**只读**；只能写 `staging/` 草稿。
- 采纳只能由用户在面板左栏的暂存区点；你没有采纳能力，也不要声称已采纳。
- 真实执行只受「设置 → 连接 → AI 助手 → 允许 AI 真跑」控制；关着时 `staging_run` 与真跑类工具（`probe` / `http` /
  `browser_*`）返回 `real_run_disabled`，别反复重试。
- 不发明动作单元键、参数键、输出键、选项值。键以 `units_list` / `docs_get("units/<key>")` / `units_get` 为准。
- 脚本动作：参数只在 `Main` 签名里声明，不要写 `variables`；变量为空串时回落签名默认值，中间变量与 `out` 变量另起名字。
  菜单方法用 `[ActionMenu]`（无参 `void`，标题唯一），点击只跑那个方法。
- 一个意图查一次。没命中就说没命中，不换同义词反复查。

## 形态判断

- 默认 `script.action`：文本 / 表格 / JSON / 文件 / 网络 / 多分支 / 循环与连续操作，实现成本低、失败可定位；
  键鼠、窗口、截屏经 `lt.Actions.RunStep`、`lt.Window`、`lt.Screen` 调用。
- 组合步骤仅用于：需在步骤树里逐步查看、单步重试或调整顺序；需弹出界面（`ui.xaml` / `ui.textWindow`）；或仅 1–2 个单元。
- 形态由模型判断；用户指定形态时按指定，缺目标 / 路径 / 账号等信息时再询问。
- 返回值写入 `"out": { "value": "变量名" }`。
- 脚本 `lt.<域>.<成员>`；`docs_get("api")` 找成员，`docs_get("api/<域>", section="<成员>")` 读；写错 check 报行列。

## 五步循环

`guide` → `create(program|stepsText, check=true)` →（按需 `patch` / `run`）→ `save(checkToken)`

- 步骤写成「一行一步」文本：`create(stepsText, check=true)` 一次拿草稿 + revision + compact check；
  整份动作文本用 `open(format="text")` 读回，写完再 open 一致。
- `create` / `write` / `patch` / `check` 都回 `revision`，直接用；只有并发冲突（`version_conflict`）才重读。
- `guide(task)` 在 `normal` 下带路线精简卡（`routes[].cards`），照卡写；缺参数查单卡。
- `staging_patch` 做最小改动；`staging_write` 整份覆盖；两者默认不回 diff（要就 `diff=true`）。
- 回执 `pipeline`：`stage / next / canSkip`；`create(check)` / `patch(blocking=0)` 回 `checkToken`；
  机械错误按 `issues[].fix` patch。
- `check` 默认 compact：`ok` / `blocking` / `warning` / `errors≤5` / `issues≤5` / `checkToken`。
  要 `usedSpecs` / `schema` / `sourceDiff` 时传 `sections`；只证明结构与脚本语法，`runnable=true` 才允许跑。
- `check` 通过即可交付；`save` 用 `checkToken` 冻结这一版（不给 token 会自动 check，有 error 拒绝保存）。
- 真跑只在用户要求或静态无法判定时。
  `staging_run(wait:true)` 一次拿终态与 `outputs`；`traces=true` 才有前 20 条轨迹，完整轨迹用 `run_output` 分页。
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
- 目标程序没有可用单元、也不值得写脚本：说明不支持，不要编造。
- 令牌 / 密码不写进变量默认值或动作文件；需要就用 `direction: input` 让用户运行时填。

## 读取纪律

- `tools/list` 只挂 10 个常驻工具；其余（`probe` / `screenshot` / `uia_tree` / `actions_get` / `staging_open` /
  `staging_list` / `staging_delete` / `health` / `browser_*` …）**按名字调用**；清单用 `health.toolGroups` 或
  `guide(depth="full")`。
- 本文件 + `index` 通常够开工；领域细节按 `guide` / 技能里的引用**按需读**。
- `guide.route.cards` 与 `units_get` 的默认精简卡负责「怎么写」；`sections=full` 才要完整旧字段。
- 找零散事实用 `knowledge_grep(query)`；单张单元小卡用 `docs_get("units/<key>")`。
- `units` 只是目录页；示例优先看 `units_get(key).example` 与 `examples`，照抄后只改参数。
