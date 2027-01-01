> 检索别名：失败性质 · failures · retryOn · notFound · timeout · precondition · 重试
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，不顺着链接再读。

# 失败性质与重试（failures）

> 失败性质只在**语义明确**处标注，不按错误文字猜。动作单元抛 `ActionErrors.NotFound / Timeout / Precondition`，
> 其余普通失败 = `unknown`。性质不改变控制流，只决定 `retryOn` 要不要重试。

## 四类性质

| 性质 | 键 | 什么时候 | 典型单元 |
| --- | --- | --- | --- |
| 未找到 | `notFound` | 目标确实不存在：窗口 / 文字 / 模板图 / 文件 / 控件 / 网页元素 | window 的 find / uia、`screen#findImage`、`browser` 的 click 操作 |
| 超时 | `timeout` | 等到上限仍未满足（等待 / 轮询 / HTTP 超时） | window 的 wait / messageSend、`web#request`、`web#download`、`browser` 的 waitResponse 操作 |
| 前置条件 | `precondition` | 参数写错、缺依赖、系统不支持、状态不对 | 大多数单元的「参数非法」分支；`script.csharp` 的权限 / 线程组合、`web#download` 的非 404 状态码 |
| 未知 | `unknown` | 没分类的普通失败（默认） | 纯计算 / 未特别标注的运行错误 |

停止（`aborted`）不是失败：停止热键 / 预算耗尽，永不重试，不进 `retryOn`。

## 等待类 vs 命中类

- **等待类**（window 的 wait、`clipboard`、`keyboard` 的 `waitKey`、`browser` 的 wait 操作、`screen#waitChange`、`ui.xaml`）：等到上限只是
  `done = false` / `changed = false` / `found = false`，**不是失败**。要「没等到就停」自己写
  `flow.if` + `flow.stop`。
- **命中类**（`screen#findImage` / `screen#findText` / `input.imageClick` / `input.textClick`、`browser` 的定位类操作）：
  找不到即失败，性质 `notFound`；勾了「直到找到」等同 `timeoutMs = -1`，由停止热键结束。
- 等待上限三种写法：0 只做一次、-1 一直等（停止热键结束）、其余毫秒（上限 10 分钟）；见 `fields/special-values`。

## 重试怎么写

- 动作级默认 `stepDefaults`：`onFail` / `delayMs` / `retry` / `retryDelayMs`（默认 stop / 0 / 0 / 500）；步骤写同名键即覆盖，省略或 null = 跟随。`retryOn` 仅步骤。
- `retryOn` 留空 = 任何失败都重试；写了只重试匹配性质，只认 `notFound` / `timeout` / `precondition` / `unknown`，`aborted` 永不重试。
- `precondition` 重试没意义；`notFound` / `timeout` 才值得。失败性质跨脚本宿主保留。

## 回执与状态

- 回执带 `code` / `hint` / `docs` / `retryable` / `stateUnknown`；先读 `hint`，再按 `docs` 读页。
- `stateUnknown`：写操作可能已部分生效；先 `staging_check` 读回 `revision` / `issues`，不重试。
- `needs_human`：要人等（拾取 / 选文件 / 确认），留给用户。`busy`：已有自动化在跑，等结束或 `run_stop`。
