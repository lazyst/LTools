> 检索别名：失败性质 · failures · retryOn · notFound · timeout · precondition · 重试

# 失败性质与重试（failures）

> 失败性质只在**语义明确**处标注，不按错误文字猜。动作单元抛 `ActionErrors.NotFound / Timeout / Precondition`，
> 其余普通失败 = `unknown`。性质不改变控制流，只决定 `retryOn` 要不要重试。

## 四类性质

| 性质 | 键 | 什么时候 | 典型单元 |
| --- | --- | --- | --- |
| 未找到 | `notFound` | 目标确实不存在：窗口 / 文字 / 模板图 / 文件 / 控件 / 网页元素 | `window.find`、`screen.findText`、`screen.findImage`、`ui.uia`、`file.read`、`browser.click` |
| 超时 | `timeout` | 等到上限仍未满足（等待 / 轮询 / HTTP 超时） | `window.wait`（失败语义见下）、`web.request`、`web.download`、`browser.waitResponse` |
| 前置条件 | `precondition` | 参数写错、缺依赖、系统不支持、状态不对 | 大多数单元的「参数非法」分支；`script.csharp` 的权限 / 线程组合、`web.download` 的非 404 状态码 |
| 未知 | `unknown` | 没分类的普通失败（默认） | 纯计算 / 未特别标注的运行错误 |

停止（`aborted`）不是失败：用户按停止热键 / 预算耗尽，永不重试，也不会进 `retryOn`。

## 等待类 vs 命中类

- **等待类**（`window.wait`、`input.waitClipboard`、`browser.wait`、`screen.waitChange`、`ui.xaml`）：等到上限只是
  `done = false` / `changed = false` / `found = false`，**不是失败**。要「没等到就停」自己写
  `flow.if` + `flow.stop`。
- **命中类**（`screen.findImage` / `screen.findText` / `input.clickImage` / `input.clickText`、`browser.*` 定位）：
  找不到就是这一步失败，性质 `notFound`；勾了「直到找到」等同 `timeoutMs = -1`，由停止热键结束。
- 等待上限统一三种写法：`0` = 只做一次、`-1` = 一直等（按停止热键结束）、其余毫秒（上限 10 分钟）。
  见 `fields/special-values`。

## 重试怎么写

- 步骤字段 `retry`（次数，默认 0）+ `retryDelayMs`（默认 500）+ `retryOn`（逗号分隔的性质键）。
- `retryOn` 留空 = 任何失败都重试；写了就只重试匹配的性质。只认
  `notFound` / `timeout` / `precondition` / `unknown`，`aborted` 永远不在里面。
- 参数写错（`precondition`）重试没有意义；找图 / 等窗口（`notFound` / `timeout`）重试才有意义。
- 失败性质会跨普通权限脚本宿主保留：脚本里抛 `ActionErrors.NotFound`，动作层看到的仍是 `notFound`。

## 单元怎么标

- 在 `UnitSpec.Failures` 上声明这个单元**可能抛**的性质（见 `docs/action-units.md`）；
  等待类单元把超时写进 `Failures` 但运行时不抛——「等不到 = 正常返回」由输出说明。
- `declaration` 自测会遍历全部单元：每个单元至少声明一类性质（含 `unknown`），带 `timeoutMs` 的单元必须声明
  `timeout`，`RequiresHuman` 的单元不能声明 `aborted`。
