# 技能：从 0 写一个组合动作

> 目标：用最少往返写出一份 `check.runnable = true` 的草稿，并让用户能看懂、能改。

## 先问清楚（缺了再问，不要一次问一堆）

1. 触发方式与目标程序（窗口 / 网页 / 文件）。
2. 输入是什么、输出给谁看。
3. 有没有不可逆步骤（提交 / 删除 / 发送 / 付款），是否只对副本操作。

## 开工顺序

1. `ltools_guide(task)` 拿路线；读 `rules`，按领域读技能。
2. `units_list(query / produces / consumes)` 把候选缩到 2–3 个，再 `units_get(key)` 看参数与 `example`。
3. 需要真实取值（窗口 / 控件 / 屏幕 / 文件 / 接口）时用只读工具探一次，不要猜。
4. `staging_create(title, description)`，然后 `staging_patch` 逐步写。
5. `staging_check` → 修 error → （可选）`staging_run` → `staging_save`。

## 结构要点

- `variables` 先声明：`input` 让人运行时填，`local` 中间值，`output` 只在子动作里有意义。
- 参数只有两种写法：字面量（可含 `${变量}`）或 `{ "var": "变量" }`。整串只有一个 `${名}` 等价于 `{"var":"名"}`。
- 有条件 / 循环就写 `flow.if` / `flow.forEach` / `flow.while`；条件在 `when`，见 `fields/conditions`。
- 取值单元（`kind=pure`）可以内联在参数里；有副作用的单元必须单独一步。
- 两张「等待」别混：步骤 `delayMs`、单元 `timeoutMs`、`flow.delay.ms`。
- 能用单元顺起来就别写脚本：面板里看得懂、能单独重试、能拖位置。

## 写脚本的边界：三种写法怎么选

| 写法 | 什么时候选 | 什么时候别用 |
| --- | --- | --- |
| 普通组合动作 | 步骤能用现成单元拼；用户要看得见、能单独重试 | 一个动作只为包一层脚本 |
| 普通动作 + 一步 `script.csharp` | 主体是单元，只有一处要代码 | 整段流程都塞进这一步 |
| `script.action` | 整个动作就是一段逻辑：复杂文本 / JSON / 文件、多分支循环、要返回值或动作菜单 | 键鼠 / 窗口 / 浏览器这类用户要看步骤的流程 |

`program.resident` 是开关，不是第四种写法：要一直活着（监控 / 服务 / 事件循环）才开，且用户明确要求；
常驻 + 脚本时脚本 `timeoutMs = -1`。详见 `skills/script-action`。

动作单元做不了的格式（Excel / PDF / 批量重命名 / 复杂解析）才写脚本，见 `skills/scripts`。
脚本放草稿 `files/`，动作里用 `app.runCommand`（`workdir: "files"`）；短脚本用 `script.*`。

## 自检清单

- 每个 `in` 的键都在 `units_get(key).inputs` 里；写死的选项值在 `options` 里。
- 每个 `out` 的键都在 `outputs` 里，且变量已声明（否则 `check` 给 warning）。
- `${变量}` 都已声明；图片 / 文件在 `files/` 里。
- 等待类单元的超时不报错，要当失败就用 `flow.if` 判 `done` / `found`。
- 不可逆步骤放在最后，并支持 `stopBeforePath` 分步跑。

## 交付

告诉用户草稿标题，请他去面板左栏的暂存区采纳。不要问「要不要采纳」，也不要声称已经采纳。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
