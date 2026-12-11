# 技能：从 0 写一个组合动作

> 目标：用最少往返写出一份 `check.runnable = true` 的草稿，并让用户能看懂、能改。

## 先问清楚（缺了再问，不要一次问一堆）

1. 触发方式与目标程序（窗口 / 网页 / 文件）。
2. 输入是什么、输出给谁看。
3. 有没有不可逆步骤（提交 / 删除 / 发送 / 付款），是否只对副本操作。

## 开工顺序

1. `ltools_guide(task)` 拿路线；`normal` 直接带 `routes[].cards`（路线要用的精简卡），读一张就能开工。
2. 卡里没有的参数：`units_list(query)` 找键 → `docs_get("units/<key>")` 单卡 → 缺参数再 `units_get(key)`；
   需要完整旧字段才 `sections=full`。
3. 需要真实取值（窗口 / 控件 / 屏幕 / 文件 / 接口）时用只读工具探一次，不要猜。
4. `staging_create(title, description, stepsText=…, check=true)` 一次建草稿 + 写初稿 + 校验（推荐）；
   或先建空草稿再 `staging_write(stepsText=…)`；只改一两处用 `staging_patch`。
5. `staging_check`（默认 compact，要 `usedSpecs` 传 `sections="specs"`）→ 修 error →
   需要时 `staging_run(wait:true)` → `staging_save(checkToken)`。

## 一行一步

步骤直接写文本，一行一步，缩进表示子步骤：

```text
text.clipboard operation="read" -> text=raw
text.process operation="trim" text=${raw} -> text=clean
flow.if left=${clean} op="isEmpty"
  flow.stop
```

- 参数文本写 JSON 字符串（`"a\nb"`），数字 / `true` / `false` 裸写，`${变量}` 是变量引用。
- 行尾属性：`@note="…"` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryOn=notFound,timeout`。
- 变量可以单独用 `variables`（JSON 数组）给，也可以写整份动作文本：

```text
[action] name="剪贴板去空格"
[variables]
var raw: text = ""
[steps]
text.clipboard operation="read" -> text=raw
```

- `staging_open(format="text")` 读回整份动作文本；写回再 check、再 open，应一字不差。

## 结构要点

- `variables` 先声明：`input` 让人运行时填，`local` 中间值，`output` 只在子动作里有意义。
- 参数只有两种写法：字面量（可含 `${变量}`）或 `{ "var": "变量" }`。整串只有一个 `${名}` 等价于 `{"var":"名"}`。
- 有条件 / 循环就写 `flow.if` / `flow.forEach` / `flow.while`；条件在 `when`，见 `fields/conditions`。
- 取值单元（`kind=pure`）也要单独一步，结果用 `out` 写进变量；参数里不能内联动作单元。
- 两张「等待」别混：步骤 `delayMs`、单元 `timeoutMs`、`flow.delay.ms`。
- 看步骤要不要给人看：要给人看、要单独重试 / 拖位置 → 组合动作；整段逻辑自己跑、不需要逐步看 → `script.action`。

## 写脚本的边界：三种写法怎么选

| 写法 | 什么时候选 | 什么时候别用 |
| --- | --- | --- |
| 普通组合动作 | 步骤能用现成单元拼；用户要看得见、能单独重试 | 一个动作只为包一层脚本 |
| 普通动作 + 一步 `script.csharp` | 主体是单元，只有一处要代码 | 整段流程都塞进这一步 |
| `script.action` | **文本 / 表格 / 文件 / JSON / 多分支**，或整个动作就是一段逻辑、要返回值或动作菜单 | 键鼠 / 窗口 / 浏览器这类用户要看步骤的流程 |

`program.resident` 是开关，不是第四种写法：要一直活着（监控 / 服务 / 事件循环）才开，且用户明确要求；
常驻 + 脚本时脚本 `timeoutMs = -1`。详见 `skills/script-action`。

整段逻辑优先 `script.action`（1 张卡开工）；单步补代码用 `script.csharp`，见 `skills/scripts`。
脚本放草稿 `files/`，动作里用 `app.runCommand`（`workdir: "files"`）；短脚本用 `script.*`。

## 自检清单

- 每个 `in` 的键都在 `units_get(key).inputs` 里；写死的选项值在 `options` 里。
- 每个 `out` 的键都在 `outputs` 里，且变量已声明（否则 `check` 给 warning）。
- `${变量}` 都已声明；图片 / 文件在 `files/` 里。
- 等待类单元的超时不报错，要当失败就用 `flow.if` 判 `done` / `found`。
- 不可逆步骤放在最后，并支持 `stopBeforePath` 分步跑。

## 交付

告诉用户草稿标题，请他去面板左栏的暂存区采纳。不要问「要不要采纳」，也不要声称已经采纳。
