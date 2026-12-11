# LTools AI 入口（路由表）

> 先调 `ltools_guide(task)` 拿路线；按路线**只读需要的那一份**，别整份读。知识包由程序生成，改源请改仓库 `Core/Ai/Knowledge/`。

## 任务 → 先读什么

| 你想做 | 技能 | 还要读 | 首选单元 |
| --- | --- | --- | --- |
| 从零写一个动作 | `skills/author-action` | `rules` → `format` → 单元单卡 | `units_list` 挑 |
| 改用户已有动作 | `skills/edit-action` | `format` §4 | `actions_get(view=summary)` |
| 网页自动化 | `skills/browser` | `fields/browser-locators` | `browser.*` |
| 写用户界面 | `skills/ui-xaml` | `fields/ui-xaml` | `ui.xaml` |
| 写脚本（默认 C#，零依赖） | `skills/scripts` | `fields/script-api` → `api` → `format` §6 | `script.csharp` / `assembly` |
| 文本 / 表格 / 文件 / JSON / 多分支 | `skills/script-action` | `fields/script-api` → `api` | `script.action` |
| 整个动作写成一段 C# | `skills/script-action` | `fields/script-api` → `api` | `script.action` |
| 速记 / 共享 / 面板 / 暂存 / 备份 | — | `capabilities` | `ltools.*` |
| 图片 / 二维码 / 截图处理 | — | 单元单卡 | `image.*` / `screen.*` |
| 并行 / 后台运行 / 等另一个动作 | `skills/flows` | `fields/conditions` | `flow.parallel` / `run.start` / `run.wait` |
| 找窗口 / 控件 / 屏幕取字取图 | `skills/desktop-inspect` | 单元单卡 | `window.*` / `ui.uia` / `screen.*` |
| 条件 / 循环 / 并行 | — | `fields/conditions` | `flow.if` / `flow.forEach` / `flow.parallel` |
| 复杂参数（特殊值 / 键鼠数据） | — | `fields/special-values` / `fields/macro-data` | — |
| 失败性质 / 重试 | — | `fields/failures` | `retryOn` / `retry` |

## 单元怎么找

1. `units_list(query / produces / consumes)` 缩到几个候选（默认只回 `key / summary / in / out`）。
2. `docs_get("units/<key>")` 读单卡（≤1 KB：必填 / 输出 / 坑 / 示例）。
3. 缺参数再 `units_get(key)`（默认精简卡；`sections=full` 才要 `optionParams` / `specialValues` 等完整字段）。

能力地图（用户想要 → 首选 → 不要）见 `docs_get("capabilities")`。

## 五步循环

1. `guide(task)` 带路线与 1 张精简卡；缺参数按上面的顺序查。
2. `staging_create(title, stepsText|program|source, check=true)` 一次建草稿 + 写初稿 + 校验。
3. 微调 `staging_patch`；整份写 `staging_write`；`create / write / patch / check` 都回 `revision`。
4. `staging_check` 默认 compact（`ok` / `blocking` / `checkToken`），`runnable` 为真才交付。
5. 需要时 `staging_run(wait:true)`；最后 `staging_save(checkToken)`。

**写步骤优先一行一步**：`text.clipboard operation="read" -> text=raw`；整份动作文本
（`[action]` / `[variables]` / `[steps]`）用 `staging_open(format="text")` 读回，写回后再 open 一字不差。

## 知识文件

`rules`（硬规则）· `format`（摘要）/ `format-full`（完整字段与子动作）· `examples` ·
`browser` / `ui`（领域）· `capabilities`（能力地图）· `skills/<名>`（操作手册）· `fields/<名>`（复杂字段）·
单卡 `units/<分类>/<key>.md`（`docs_get("units/<key>")`）· 零散事实 `knowledge_grep(query)`。
`units` 只是目录页，不是全量索引。
