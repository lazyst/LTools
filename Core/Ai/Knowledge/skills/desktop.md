# 桌面取参与操作

> 读法：整篇 ≤2,100 字符；读完再动手，中途只查被指向那一节。
> 适用：窗口 / 控件 / 截图 / 取字 / 坐标 / 等待 ｜ 不适用：网页 → `skills/browser`。

## 何时用 / 不用

- 用：按窗口标题操作、按控件名点击、截屏识字、找图、等窗口或文字。
- 不用：网页元素 → `skills/browser`；只处理文本 / 文件 → `skills/data` / `skills/runtimes`。
- 探索用只读工具，不建临时动作。

## 开工

1. `ltools_windows_list(query?)` / `ltools_process_list(query?)`：标题 / 进程 / 类名 / pid / 句柄 / 矩形 / 前台。
2. `ltools_uia_tree(title? | exe? | handle?)`：名称 / 类型 / automationId / 矩形。
3. `ltools_screenshot(source, region, window, draftId?)`：传 `draftId` 写进草稿 `files/`。
4. 取字 / 找图 / 取色前用 `ltools_probe` 跑一次真实输入输出。

## 写入参数 {#params}

- 坐标一律物理像素：屏幕 = 图片像素 ÷ `thumbnail.scale` + `bounds.left/top`；多屏原点见 `health.environment.virtualScreen`。
- 点控件优先 `ui.uia`（Name / AutomationId），其次 `input.mouse` 的 `bounds` 中心。
- 桌面注入前先激活目标：`input.mouse` / `input.sendKeys` / `text.send` 的 `target` 填标题；`ui.uia` 要先 `window.operate(activate)`。

## 写法

```text
[action] name="激活记事本并点确定"
[steps]
window.operate operation="activate" title="记事本"
ui.uia name="确定" action="click" timeoutMs=8000
```

- 截图：`screen.capture mode="foreground" -> file=shot`，再 `screen.ocr image=${shot}`。
- 等窗口用 `window.wait` 的 `done` / `found`，不轮询 delay。
- 列窗口 / 置顶 / 透明 / 穿透用 `window.list` + `window.style`；位置与居中用 `window.operate`。

## 坑与修法 {#fix}

- 等待类超时不报错，看 `done` / `found`；要当失败就 `flow.if` + `flow.stop`。
- 命中类（点击 / 读文本 / 点图 / 点字）找不到才是失败。
- 点不动就是没找对：收窄标题 / 调 `minScore` / 换控件。
- `screen.capture(mode=interactive)` 与 `screen.pickPoint` 要人操作，真跑返回 `needs_human`。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- 看界面用 `ltools_screenshot(source="window", window=句柄)`（句柄来自 `ltools_windows_list`）；UWP / 硬件加速截白改 `source="region"` + 窗口 `bounds`，再不行 `source="foreground"`。
- 坐标只从回执换算：图片像素 ÷ `thumbnail.scale` + `bounds.left/top`；不要用 PowerShell `CopyFromScreen` 另截一张来对。
- 保存后的动作截图：`screen.captureWindow`（title / exe / class）或 `screen.capture mode="rect"`。
- 截图 / 识字 / 点控件都有副作用或等人：先 `stopBeforePath` 跑到它之前。

## 自检 / 停

- 参数来自只读工具的真实输出，不猜坐标。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 网页 → `skills/browser`；文本 / 数据 → `skills/data`；窗口内界面 → `skills/ui`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
