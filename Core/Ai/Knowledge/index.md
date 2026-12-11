# LTools AI 入口（路由表）

> 先调 `ltools_guide(task)` 拿路线；按路线**只读需要的那一份**，别整份读。知识包由程序生成，改源请改仓库 `Core/Ai/Knowledge/`。

## 任务 → 先读什么

| 你想做 | 技能 | 还要读 | 首选单元 |
| --- | --- | --- | --- |
| 从零写一个动作 | `skills/author-action` | `rules` → `format` → 单元卡片 | 按能力地图挑 |
| 改用户已有动作 | `skills/edit-action` | `format` §4 | `actions_get(view=summary)` |
| 网页自动化 | `skills/browser` | `fields/browser-locators` | `browser.*` |
| 写用户界面 | `skills/ui-xaml` | `fields/ui-xaml` | `ui.xaml` |
| 写脚本（默认 C#，零依赖） | `skills/scripts` | `fields/script-api` → `format` §6 | `script.csharp` / `assembly` |
| 文本 / 表格 / 文件 / JSON / 多分支（整段逻辑） | `skills/script-action` | `fields/script-api` | `script.action` |
| 整个动作写成一段 C#（Main 参数 / 返回值 / 动作菜单） | `skills/script-action` | `fields/script-api` | `script.action` |
| 速记 / 局域网共享 / 面板 / 暂存区 / 备份 | — | `index` 能力地图 | `ltools.*` |
| 图片 / 二维码 / 截图处理 | — | 单元卡片 | `image.*` / `screen.*` |
| 并行 / 后台运行 / 等另一个动作 | `skills/flows` | `fields/conditions` | `flow.parallel` / `run.start` / `run.wait` |
| 找窗口 / 控件 / 屏幕取字取图 | `skills/desktop-inspect` | 单元卡片 | `window.*` / `ui.uia` / `screen.*` |
| 条件 / 循环 / 并行 | — | `fields/conditions` | `flow.if` / `flow.forEach` / `flow.parallel` |
| 复杂参数（特殊值 / 键鼠数据） | — | `fields/special-values` / `fields/macro-data` | — |
| 失败性质 / 重试 | — | `fields/failures` | `retryOn` / `retry` |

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
| 并行跑几件事 | `flow.parallel`（每支一个子运行） | 多个动作硬拼时间 |
| 启动 / 等待 / 停止另一个动作 | `run.start` / `run.wait` / `run.stop` | `flow.delay` 猜它跑完 |
| 跨动作记状态 | `state.get` / `state.set` | 写临时文件 |
| 加密 / 解密 / 哈希 | `crypto.encrypt` / `crypto.decrypt` / `text.hash` | 脚本手写算法 |
| 生成 / 识别二维码 | `image.qrcodeGen` / `image.qrcodeRead` | 外部工具 |
| 弹表单收参数 | `ui.form`（声明式）/ `ui.xaml`（自定义） | 多个 `ui.input` 串联 |
| 本机 HTTP 接口 | `server.http`（默认 loopback + 口令） | 脚本裸开 `HttpListener` |
| 速记 / 分享 / 面板 / 暂存 / 备份 | `ltools.note*` / `share*` / `panel*` / `stash*` / `backupNow` | 自己写文件 / 模拟点界面 |
| 启动程序 | `app.launch`（应用目录） | `app.runCommand` 拼路径 |
| 裁剪 / 缩放 / 拼图 / 打印 | `image.transform` / `image.crop` / `image.compose` / `image.print` | 脚本手写图像库 |
| 查进程 / 关窗口 / 发窗口消息 | `app.process` / `app.processList` / `window.message` | 模拟点任务管理器 |
| 读文件当参数 | 草稿 `files/` + `__files` | 绝对路径写死 |

## 动作单元不直接做（整段逻辑优先 script.action）

PDF 生成与解析、Excel / Word 读写、SMTP 发信、WebSocket 服务、音频采集、输入法 / IME 控制、屏幕亮度、
虚拟桌面切换、网页内嵌窗口、系统级录屏（录屏是内置功能，不是动作单元）。这些整段逻辑优先 `script.action`
（一段 C#，1 张卡开工），要库才换 Python，外部程序用 `app.runCommand`；别硬用鼠标坐标模拟。

## 五步循环

1. `guide(task)` 直接带路线卡；缺参数再 `units_get`（不要发明键）。
2. `staging_create(title, stepsText|program|source, check=true)` 一次建草稿 + 写初稿 + 校验；
   改已有动作传 `copyFromActionId`。
3. 需要微调时 `staging_patch`（或 `staging_write` 整份写）；`create / write / patch / check` 都回 revision。
4. `staging_check` 默认 compact（`ok` / `blocking` / `checkToken`），`runnable` 为真才能交付；
   要 `usedSpecs` / `schema` / `sourceDiff` 传 `sections`。
5. 需要时 `staging_run(wait:true)` 一次拿终态与 `outputs`；最后 `staging_save(checkToken)`。

**写步骤优先一行一步**：`text.clipboard operation="read" -> text=raw`；整份动作文本
（`[action]` / `[variables]` / `[steps]`）用 `staging_open(format="text")` 读回，写回后再 open 一字不差。

## 知识文件

`rules`（硬规则）· `format`（JSON 形状）· `examples`（完整例子）· `browser` / `ui`（领域）·
`skills/<名>`（操作手册）· `fields/<名>`（复杂字段）· 单张单元小卡 `units/<分类>/<key>.md`
（也可 `docs_get("units/<key>")`）· 零散事实用 `knowledge_grep(query)`。
`docs_get("units")` 是全量索引，最后手段。
