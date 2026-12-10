# AI golden task（v1）

真实 MCP 客户端逐条执行，验证「用最少往返写出可通过校验的草稿」。不是自动评分：
每条记录**首次 check 是否 runnable**、工具调用数、人工改动与失败归因；属于本次范围的缺口修复后重跑。

## 跑法

1. 构建并启动 LTools（设置 → 连接 → AI 助手：启用本机 MCP 服务；golden task 只建 / 查 / 删草稿，不需要真跑）。
2. 运行：

```powershell
cd tests\AiGolden
dotnet run
```

3. 结果写在 `golden-results.md`（同时输出到 bin）。12 条都首次通过时退出码 0。

## 12 条任务

| # | 提示（用户原话） | 期望单元 | 允许替代 | 说明 |
|---|------------------|----------|----------|------|
| 1 | 等记事本窗口出现，然后提示我 | `window.wait` + `ui.toast` | `flow.if` 判 `done` | 超时不报错，看 `done` |
| 2 | 把剪贴板文本去掉首尾空格再写回去 | `text.clipboard` + `text.process` | `script.python` | 读 / 处理 / 写三步 |
| 3 | 截前台窗口，识别里面的文字并提示 | `screen.capture` + `screen.ocr` + `ui.toast` | `screen.findText` | 截图与识字是两步 |
| 4 | 打开 example.com，读页面标题 | `browser.open` + `browser.getText` | `browser.getHtml` | 探索用 newTab |
| 5 | 抓 example.com/list 表格前 5 条并显示 | `browser.open` + `browser.wait` + `browser.extractList` + `ui.textWindow` | `browser.getCount` + 循环 | `fields` 是 JSON 文本 |
| 6 | 解析一段 JSON，把 user.name 提示出来 | `data.json` + `ui.toast` | `script.csharp` | 路径写 `user.name` |
| 7 | 剪贴板里的百分比数字求和，把合计写回剪贴板 | `text.clipboard` + `text.regex` + `data.list` | `script.python` | 求和用 `data.list(sum)` |
| 8 | 选中一个文件后运行命令，把输出提示出来 | `file.selection` + `flow.if` + `app.runCommand` + `ui.toast` | `script.python` | `capture:true` 才有输出 |
| 9 | 激活记事本，按名字点「确定」 | `window.operate` + `ui.uia` | `screen.findText` + `input.mouse` | 控件优先于坐标 |
| 10 | 弹一个信息卡，显示变量 title | `ui.xaml` | `ui.textWindow` | 根必须是 `Window` |
| 11 | 列表去重、排序后显示 | `data.list` + `ui.textWindow` | `flow.forEach` + `flow.set` | 两次 `data.list` |
| 12 | 复制一个正式动作，只改说明，确认差异 | `actions_list` + `actions_get(summary)` + `staging_create(copyFromActionId)` + `staging_patch` + `staging_diff` | 手工改 `program.json` | 正式库只读；采纳仍由用户在面板点 |

## 记录口径

- **工具调用数**：guide(normal，直接带路线卡) / create / write / check / delete；
  第 12 条多一次 actions_list，`check` 的 `sourceDiff` 就是源差异（不再多调 staging_diff）。
  目标：前 11 条 ≤5 次，第 12 条 ≤6 次。
- **首次 check**：`checkScripts=false` 下的 `ok && runnable`；warning 不算失败，但要读。
- **人工改动**：本次 12 条均为 0（草稿由 agent 一次写成）。
- **失败归因**：范围外（缺浏览器扩展 / 缺 Python / 目标程序不在）先记录，不改成「目测通过」。
- **真跑 / 轨迹视图**：12 条之后额外建一个 `flow.set + data.calc` 的无副作用草稿，`staging_run(wait:true)` 一次，
  确认 `state=ok`、`traceTotal=2`；`AllowRealRun=false` 时跳过（护栏由 `tests/AiSmoke` 覆盖）。

## 当前结果

见 [golden-results.md](golden-results.md)：12 / 12 首次通过，真跑视图 `state=ok`，0 未解释失败。
