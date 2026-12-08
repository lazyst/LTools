# 技能：条件、循环与并行

> 检索别名：如果 · 条件循环 · 遍历 · 并行 · when · flow.parallel · break · continue

## 何时用

- 要按一个 / 多个条件选分支：`flow.if`（`then` / `elif[]` / `else`）。
- 要重复固定次数 / 遍历列表 / 条件成立就继续：`flow.repeat` / `flow.forEach` / `flow.while`。
- 要几件事同时跑、最后一起收：`flow.parallel`（每支一个子运行）。
- 要从循环里跳出 / 跳过本轮：`flow.break` / `flow.continue`；结束子动作用 `flow.return`。

## Checklist

1. 条件写在步骤字段 `when`，不是 `in`；形状 `{ "match": "all|any", "rows": [ ... ] }`。
2. 二元比较才写 `right`（`equals` / `contains` / `greater` …）；一元判断（`isEmpty` / `found`）不写。
3. 多行 = AND；`A 且 (B 或 C)` 用嵌套 `flow.if`，不要硬拼一行。
4. 循环体放 `body`；遍历列表用 `item` / `index` 输出，累积值先声明。
5. 每轮间隔写 `intervalMs`；最后一轮与「跳出」后都不再等。
6. 并行分支里不能用 `break` / `continue` / `return` / `stop`；两支写同一个父变量是错误。
7. 分支输出用 `out` 映射回父变量；`run.wait` 等子运行用 `flow.parallel` 的 `in.wait`（`all` / `any`）。
8. 无界循环有运行预算（最多 2 万轮）；能写上限就写上。

## 硬规则

- 条件不是参数：`in.left` / `in.op` / `in.right` 已退役，写了不生效。
- 停止热键打断循环：每轮走 `ctx.Wait` / `EnterIteration`；跑长任务别用纯 CPU 死循环。
- 循环里的变量作用域是同一个；`item` 每轮覆盖，累积值要在循环外先建。
- 并行分支是独立子运行：父被停会一起停，父正常结束它们继续（按 `wait` 决定等多久）。

## 参数模板

```json
{ "tool": "ltools_staging_patch", "arguments": { "draftId": "<id>", "patch": [
  { "op": "add", "path": "/steps/-", "value": {
    "unit": "flow.forEach",
    "in": { "items": { "var": "名单" } },
    "out": { "item": "当前项", "index": "下标" },
    "body": [ { "unit": "ui.toast", "in": { "text": "${当前项}" } } ]
  } }
] } }
```

## Not for

- 不是用来做「等待目标出现」的：用 `window.wait` / `browser.wait` / `screen.waitChange`，别用 `flow.while` + delay。
- 不是用来起后台服务的：常驻用 `program.resident` + 脚本 / `server.http`。
- 不是子动作：复用一段流程用 `sub.run`，不要把同一段复制到每个分支。
