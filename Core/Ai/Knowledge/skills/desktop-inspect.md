# 技能：桌面取参与验证（窗口 / 控件 / 屏幕）

> 写坐标、控件、找字找图的步骤前先拿真实参数。探索用只读工具，不要建临时动作。

## 窗口 / 进程

- `ltools_windows_list(query?)`：标题 / 进程名 / 类名 / pid / 句柄 / 矩形 / 前台 / 最小化。
- `ltools_process_list(query?)`：名称 / pid / 路径 / 主窗口标题。
- 用途：给 `window.*` / `app.*` / `ui.uia` / 截图取参数；句柄可直接传给 `uia_tree` / `screenshot(source=window)`。

## 控件

- `ltools_uia_tree(title? | exe? | className? | handle?, depth?, limit?)`：名称 / 控件类型 / automationId /
  类名 / 屏幕矩形 / 是否启用，每项带 `path` 与 `depth`。
- 找「按名字点」的目标：把 `name` 填进 `ui.uia`，或把 `bounds` 中心当 `input.mouse` 坐标。
- 提权窗口要 LTools 也以管理员运行，否则读到空树（`uia_unavailable`）。
- `exe` / `handle` 没命中直接 `not_found`，不会退回前台窗口。

## 屏幕

- `ltools_screenshot(draftId?, source, region, window, maxWidth)`：图片直接附在回执里；传 `draftId` 写进草稿
  `files/`（给「找图」「图片点击」用）。`source = screen / foreground / region(x,y,w,h) / window(句柄)`。
- 坐标换算：屏幕物理像素 = 图片像素 ÷ `thumbnail.scale` + `bounds.left/top`；多屏原点以
  `health.environment.virtualScreen` 为准（可能为负）。
- 取字 / 找图 / 取色前先用 `ltools_probe` 跑 `screen.ocr` / `screen.findText` / `screen.findImage` /
  `screen.pixel`（只读白名单单元，直接给真实输入输出）。
- 动作里：`screen.capture` 出 `file`，再 `screen.ocr` / `screen.findImage`；`screen.findText` 直接找字。
- `screen.capture(mode=interactive)` 需要人框选；`screen.pickPoint` 需要人点；MCP 真跑返回 `needs_human`。

## 等待与失败

- `window.wait` / `screen.findText(untilFound)` / `screen.findImage` 的超时**不报错**，看 `done` / `found`；
  要当失败就 `flow.if` + `flow.stop`。
- 命中类（点击 / 读文本 / 点图 / 点字）找不到才是失败。
- 点不动就是没找对：收窄标题 / 调 `minScore` / 换控件，不要用坐标偏移硬凑。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
