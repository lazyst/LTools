# 条件、循环与并行

> 读法：整篇 ≤1,700 字符；读完再动手，中途只查被指向那一节。
> 适用：when / 循环 / 并行 / 跨动作 ｜ 不适用：等目标 → `skills/desktop`。

## 何时用 / 不用

- 用：按条件选分支、重复固定次数、遍历列表、条件成立就继续。
- 用：几件事同时跑、后台启动另一个动作并等结果。
- 不用：等窗口 / 文字 / 网页元素，用对应单元 `timeoutMs`，不要 while + delay。

## 形态 {#shape}

- `flow.if`：`then`/`elif[]`/`else`；`flow.while` 条件成立就继续；`flow.forEach` 遍历列表；`flow.repeat` 固定次数。
- `flow.parallel`：每支 `branch "名字"`，独立子运行，父按 `wait`（all/any）与 `timeoutMs` 收尾。
- `flow.break`/`flow.continue` 跳出/跳过；`flow.return` 结束子动作。
- `flow.group`：纯可读分组（`title` 可选），子步骤放 `body`，不是循环、不分作用域。

## 开工

1. 条件写在步骤行：`left=… op="…" right=…`；多行用 `and`/`or`，一行只写一种，取反 `negate=true`。
2. 一元判断（`isEmpty`/`isTrue`/`found`）不写 `right`；`A 且(B 或 C)` 用嵌套 `flow.if`。
3. 循环体缩进两格；遍历输出 `item`/`index`；累积值在循环外先建。
4. 并行分支输出用 `out.父变量=分支变量`；两支写同一个父变量是 error。

## 参数模板

```text
flow.forEach items=${名单} -> item=当前项 index=下标
  ui.toast text=${当前项}
```

- 每轮间隔 `intervalMs`；最后一轮与跳出后都不再等。
- 无界循环有运行预算（最多 2 万轮）；能写上限就写上。

## 坑与修法 {#fix}

- 条件不是参数：`in.left`/`in.op`/`in.right` 已退役，写了不生效。
- 并行分支是独立子运行：分支里不能用 `break`/`continue`/`return`/`stop`。
- `run.start` 的入参是目标动作的 `direction: input` 变量名，写错会被忽略。
- `run.wait` 的 `done=false` 只表示没等到；输出在 `outputs` 对象里。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 写法

```text
[action] name="两支并行，最长等 5 秒"
[variables]
var state: text = ""
var title: text = ""
[steps]
flow.parallel wait="all" timeoutMs=5000 -> state=state
  branch "短任务"
    flow.delay ms=300
    ui.toast text="分支一完成"
  branch "取窗口"
    window.foreground -> title=title
ui.toast text="并行收尾：${state}；前台 ${title}"
```

## 试跑 {#run}

- `state=timeout` 表示到点停掉没跑完的分支，不算失败。
- 后台动作先 `run.start` 再 `run.wait(waitMs)`，读 `outputs`。

## 自检 / 停

- 循环有上限或可停；分支不写同一个父变量。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 等待目标出现 → `skills/desktop` / `skills/browser`；失败重试 → `fields/failures`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
