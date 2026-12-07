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

## 写脚本的边界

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
