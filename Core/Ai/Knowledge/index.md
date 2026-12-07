# LTools AI 入口（路由表）

> 先调 `ltools_guide(task)` 拿路线；按路线**只读需要的那一份**，别整份读。知识包由程序生成，改源请改仓库 `Core/Ai/Knowledge/`。

## 任务 → 先读什么

| 你想做 | 技能 | 还要读 | 首选单元 |
| --- | --- | --- | --- |
| 从零写一个动作 | `skills/author-action` | `rules` → `format` → 单元卡片 | 按能力地图挑 |
| 改用户已有动作 | `skills/edit-action` | `format` §4 | `actions_get(view=summary)` |
| 网页自动化 | `skills/browser` | `fields/browser-locators` | `browser.*` |
| 写用户界面 | `skills/ui-xaml` | `fields/ui-xaml` | `ui.xaml` |
| 写脚本（C# / Python / PS / AHK） | `skills/scripts` | `format` §6 | `script.*` / `app.runCommand` |
| 找窗口 / 控件 / 屏幕取字取图 | `skills/desktop-inspect` | 单元卡片 | `window.*` / `ui.uia` / `screen.*` |
| 条件 / 循环 / 并行 | — | `fields/conditions` | `flow.if` / `flow.forEach` / `flow.parallel` |
| 复杂参数（特殊值 / 键鼠数据） | — | `fields/special-values` / `fields/macro-data` | — |

## 能力地图（别绕远路）

| 用户想要 | 用 | 不要 |
| --- | --- | --- |
| 等窗口出现 / 消失 | `window.wait` | `flow.delay` 猜时间 |
| 等剪贴板结果 | `input.waitClipboard` | 循环读剪贴板 + delay |
| 找屏幕上的字 / 图 | `screen.findText` / `screen.findImage` | 像素循环 / 脚本 OCR |
| 点网页元素 | `browser.*` + 定位器 | `input.mouse` 猜坐标 |
| 点桌面控件 | `ui.uia`（Name / AutomationId） | 纯坐标点击 |
| 处理文本 | `text.process` / `text.regex` | 脚本手写正则 |
| 解析 JSON / 列表 | `data.json` / `data.list` | 脚本手写解析 |
| 弹表单收参数 | `ui.xaml` | 多个 `ui.input` 串联 |
| 启动程序 | `app.launch`（应用目录） | `app.runCommand` 拼路径 |
| 读文件当参数 | 草稿 `files/` + `__files` | 绝对路径写死 |

## 五步循环

1. `units_list` / `units_get` 确认键与参数（不要发明键）。
2. `staging_create` 建草稿（改已有动作传 `copyFromActionId`）。
3. `staging_patch` 增量写（或 `staging_write` 整份写）；写前 `staging_open` 拿 revision。
4. `staging_check`：`runnable` 为真才能跑；`checksUnavailable` 说明哪些检查没做。
5. `staging_run`（需要 AllowRealRun）→ `run_output` 看轨迹；最后 `staging_save`。

## 知识文件

`rules`（硬规则）· `format`（JSON 形状）· `examples`（完整例子）· `browser` / `ui`（领域）·
`skills/<名>`（操作手册）· `fields/<名>`（复杂字段）· 单元卡片走 `units_list` / `units_get`。
`docs_get("units")` 是全量索引，最后手段。
