# LTools

> Windows 键盘与自动化工具箱：CapsLock 修饰键、组合动作、快捷键 / 面板 / 悬浮三个入口；截图、贴图、录屏、图片工具、速记、回放、共享、浏览器与 AI 助手同程序。

[![Release](https://img.shields.io/github/v/release/lazyst/LTools)](https://github.com/lazyst/LTools/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078d4)](#下载与安装)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4)](#构建与测试)
[![License](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

## 它是什么

**CapsLock 改造。** 轻按 `CapsLock` 发 Esc，按住作修饰键；按住期间按过其他键，松开不再补发 Esc。`Ctrl+CapsLock` 切换大写锁定；关闭接管后恢复系统行为。

**动作与内置工具。** 动作 = 变量表 + 步骤树，步骤可带条件、循环、步骤组、并行分支与子动作；写好后可绑快捷键、放进面板、悬浮或交给自动触发。截图 Pro、贴图、录屏、图片工具、速记、文本编辑器、指南、回放、共享、浏览器与 AI 助手共用数据根。

## 功能一览

| 模块 | 能力 | 文档 |
| --- | --- | --- |
| CapsLock 与热键 | 轻按 Esc、按住修饰键、`Ctrl+CapsLock` 切灯；预设组、精确匹配与生效范围 | [hotkeys.md](docs/hotkeys.md) |
| 动作与动作单元 | 变量表 + 步骤树；11 分类、63 个单元；条件、循环、步骤组、并行分支、子动作 | [actions.md](docs/actions.md)、[action-units.md](docs/action-units.md) |
| 动作编辑器 | 左工具箱（动作单元 / 子动作 / 公共子动作）、中步骤树、右「基本｜变量｜运行｜参数」四页签；图标选择器（内置 60 + 自定义 SVG / PNG / ICO）；抽屉、多选、撤销、校验、试运行 | [action-editor.md](docs/action-editor.md) |
| 文本编辑器 | `ui.textWindow`；Markdown 用 `Ctrl+P` / 底栏「预览」切只读预览（双击选词）；与速记共用自动配对、成对退格、Enter / Tab 缩进、行操作与单次撤销 | [wpf.md](docs/wpf.md)、[quicknote.md](docs/quicknote.md) |
| 面板与悬浮 | 面板（`CapsLock+T` / 长按右键）：场景、分组、磁贴、拖动排序、暂存区；简单动作默认目标图标（目标类跟随文件 / 文件夹 / 程序，含 `.lnk` 与商店应用）；悬浮：置顶按钮，不抢焦点 | [panel.md](docs/panel.md)、[floating.md](docs/floating.md) |
| 内置功能与托盘 | 面板 / 快捷键 / 悬浮 / 托盘的入口（放大镜、音量等），不进动作单元工具箱；托盘菜单可自定义 | [builtin.md](docs/builtin.md)、[tray.md](docs/tray.md) |
| 回放与指南 | 键鼠回放录制操作并内联在步骤参数里；操作指南生成「每步一张截图 + 说明」 | [macros.md](docs/macros.md)、[guide.md](docs/guide.md) |
| 截图 Pro | 框选、标注、OCR（PP-OCRv6 / Windows OCR）、翻译（OpenAI 兼容 / 微软免费）、长截图、采集历史 | [capture.md](docs/capture.md) |
| 贴图、图片与录屏 | 贴图与全屏画布；图片编辑、拼图、切图、PDF、二维码、文本转换；录屏（区域 / 窗口 / 全屏，MP4 / GIF / APNG / WebP） | [pins.md](docs/pins.md)、[image-tools.md](docs/image-tools.md)、[recording.md](docs/recording.md) |
| 速记 | `CapsLock+N`；`速记/<分类>/<日期> <标题>.md` 为真源，附件在 `.files/`；Markdown 源码与只读预览 | [quicknote.md](docs/quicknote.md) |
| 浏览器连接 | 随包 MV3 扩展（1.7.1，Chrome / Edge）：标签页、元素操作、Cookie、上传下载、脚本与拾取 | [browser.md](docs/browser.md) |
| 自动触发与共享 | 按时间、启动或事件触发动作（默认关）；局域网共享用浏览器收发文字与文件 | [triggers.md](docs/triggers.md)、[share.md](docs/share.md) |
| AI 助手与接口 | 本机 MCP（`127.0.0.1`，默认关）：知识包、只读动作库、八域配置、草稿；另有 HTTP / SSE 本地接口 | [ai.md](docs/ai.md)、[api.md](docs/api.md) |
| 存储与备份 | 数据按域分文件、动作一个目录；`.ltbak` 整包备份（含 `icons/` 自定义图标库）；`.ltact` 单动作包；回收站保留 30 天 | [storage.md](docs/storage.md) |

## 下载与安装

到 [Releases](https://github.com/lazyst/LTools/releases) 下载 `LTools-<版本>-win-x64.zip` 或 `.7z`；`.7z` 更小，Windows 11 24H2+ 可直接解压，旧系统需 7-Zip。

1. 解压到任意目录，不要放 `Program Files`；解压出的目录是**数据根**，根部有入口启动器 `LTools.exe` 与程序目录 `app/`。
2. 双击根部的 `LTools.exe`（也可运行 `app\LTools.exe`），会弹一次 UAC：全局钩子与注入需要管理员权限；窗口进程 `UiHost.exe` 以普通权限运行。
3. 启动后托盘出现图标，`CapsLock+\` 打开设置。

- **入口启动器**：根部 `LTools.exe` 是单文件启动器，只负责拉起 `app\LTools.exe` 并原样转发命令行参数 / 退出码；旧快捷方式、旧自启任务指向根部 `LTools.exe` 仍可直接启动。
- **程序目录 `app/`**：`LTools.exe`、`UiHost.exe`、`LTools.ScriptHost.exe`、`LTools.BrowserHost.exe`、dll、`LTools.app.json`、`browser-extension/`、`runtime/`（AutoHotkey、ffmpeg）、`Assets/`、`Icon/`、`licenses/`、`snow_stitch_images_c.dll`。
- **数据目录**（数据根下，与 `app/` 同级）：`configs/`、`actions/`、`subactions/`、`staging/`、`速记/`、`captures/`、`pins/`、`guides/`、`state/`、`resources/`、`icons/`、`cache/`、`logs/`、`trash/`、`backups/`、`ai/`、`api/`、`share/`、`browser/`、`ocr-models/`、`ui-host/`。
- **从旧版升级**：解压覆盖后可直接运行根部 `LTools.exe`（也可运行 `app\LTools.exe`）；旧版散落在数据根根目录的 `UiHost.exe` / dll / `runtime/` / `Assets/` 等旧程序文件可手动清理，但保留 `configs/`、`actions/`、`resources/`、`速记/` 等数据目录。
- **便携与平台**：自包含 .NET 10 运行时；升级覆盖不覆盖已有配置；支持 Windows 10（2004+）/ 11 x64。

## 快速上手

| 键 | 作用 |
| --- | --- |
| 单击 `CapsLock` | 发 Esc |
| 按住 `CapsLock` + 其他键 | 触发快捷键（按过其他键后不再算单击） |
| `Ctrl+CapsLock` | 手动开关大写锁定 |
| `CapsLock+\` | 打开设置 |
| `CapsLock+T` | 面板 |
| `CapsLock+N` | 速记 |
| `CapsLock+Q` | 快速搜索/打开：网址用浏览器打开，文件或目录用资源管理器打开，其余搜索 |
| `CapsLock+Tab` | 放大镜 |
| `CapsLock+W` / `R` | 行首 / 行尾 |
| `CapsLock+E` / `D` | 上移一行 / 下移一行 |
| `CapsLock+S` / `F` | 左移 / 右移一个字符 |
| `CapsLock+I` / `K` / `J` / `L` | 选中上 / 下 / 左 / 右 |
| `CapsLock+,` / `.` | 退格 / 删除 |
| `CapsLock+Backspace` | 删除整行 |
| `CapsLock+Z` / `Y` | 撤销 / 重做 |
| `CapsLock+F2` / `F3` / `F4` | 录制键鼠回放 / 停止普通动作与回放 / 只停常驻动作 |
| `Ctrl+Shift+F2` | 停止操作指南录制 |
| `F1` / `Ctrl+F1` / `F3` / `Ctrl+F3` | 截图 Pro 组默认键：截图 / 截图并复制 / 贴剪贴板 / 恢复上一张关闭的贴图 |

首次启动写入「CapsLock 经典」20 条（`CapsLock+Space` 留空）与「截图 Pro」4 条；可在 设置 →「热键」修改或停用，内置组不可删除，删掉的不会因重启回来。见 [hotkeys.md](docs/hotkeys.md)。

## 核心概念

**动作 / 步骤 / 动作单元。** 动作 = 变量表 + 步骤树；步骤 = 动作单元 + 参数与输出变量，可带条件、循环、步骤组（`flow.group`）、并行分支（输出按「父变量 = 分支变量」合并）与子动作。动作单元是唯一执行单位，共 11 类 63 个：键鼠与输入 / 流程控制 / 运行控制 / 界面交互 / 文本与数据 / 文件与路径 / 屏幕与图片 / 窗口与系统 / 网络与浏览器 / 脚本 / LTools 功能。

**内置功能 ≠ 动作单元。** 内置功能是面板、快捷键、悬浮或托盘菜单的入口（截图、音量），不进编辑器左栏；步骤可用的 LTools 能力归入「LTools 功能」单元。

**三个入口。** 快捷键（预设组 + 生效范围）、面板（全局 / 上下文场景、分组、磁贴）、悬浮（置顶按钮或分组，不抢焦点、重启不恢复）；同一动作可三处都在，也可由托盘或自动触发调用。

**子动作。** 可复用步骤段；动作内子动作随动作保存与分享，公共子动作在 `subactions/`；变量分输入 / 本地 / 输出，用 `sub.run` 调用，嵌套上限 8 层。

**草稿与采纳。** `staging/` 存动作与子动作草稿，草稿只写这里，正式动作库对 agent 只读。草稿在面板 / 设置 →「动作 → 暂存区」试运行、编辑或采纳；也可由 agent 先 `staging_save` 再 `staging_adopt`。

## 动作能做什么

- **找图 / 找字 / 找色 → 点击**：`screen` 的 `findImage` / `findText` / `findColor` 操作输出坐标或匹配；`input.clickImage` / `input.clickText` 直接点击。
- **截图 → 识别 → 判断**：`screen` 的 `capture` / `captureWindow` 操作给区域与图片，`ocr` / `table` 操作读文字与表格，结果可写入变量。
- **取值 → 加工 → 输出**：剪贴板、选中文本、文件、JSON、正则与文本处理等单元可取值，输出写入变量或动作输出。
- **写脚本**：默认 `script.csharp`（Roslyn 与普通权限宿主随包）；`script.action`（整个动作即源码）/ `script.assembly` / `script.ahk` 零依赖；`script.powershell` 用系统；`script.dotnet` / `script.python` 需本机 SDK / CPython。见 [script.md](docs/script.md)、[script-actions.md](docs/script-actions.md)。
- **运行控制**：四档 `exclusive / interop / queue / concurrent`，默认 `concurrent`，仅当槽位满时才排队；动作默认单实例（同动作再次提交直接拒绝并提示），需在动作编辑器「运行」页勾选「允许动作并发多实例」后按全局档位并发 / 排队，常驻固定单实例；子运行仅在并发档有空位时启动，不排队。失败 / 等待 / 重试支持动作级默认与步骤覆盖；常驻独立运行，`CapsLock+F3` 停普通动作与回放，`CapsLock+F4` 只停常驻。见 [runtime.md](docs/runtime.md)。

## AI 助手

在 设置 →「连接 → AI 助手」开启后，LTools 在 `127.0.0.1` 启动 MCP 服务（默认关，带 token）。38 个工具覆盖知识包、只读正式动作、八域配置读写、`staging_*` 草稿工作流与探索。没有直接改写正式动作的文本 / JSON 写工具；草稿只写 `staging/`，采纳由人点或 agent 先 `staging_save` 再 `ltools_staging_adopt`。`AllowRealRun` 默认关，仅当用户开启后才允许草稿真跑与探查；本地接口同样默认关、仅监听 `127.0.0.1`，`AllowExec` 控制启停动作。见 [ai.md](docs/ai.md)、[api.md](docs/api.md)。

## 构建与测试

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 与 Windows 10/11。构建前先停掉正在运行的 LTools；发布必须显式写 `LTools.csproj`，否则会构建 `.sln` 并报 `NETSDK1194`。

```powershell
dotnet build -p:NoWin32Manifest=true   # 开发构建（免 UAC）
dotnet build -c Release                # Release 构建
LTools.exe --selftest                  # 纯逻辑门禁
dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -o publish/app
dotnet publish Launcher\LTools.Launcher.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o publish
# 正式发版第一条另加 ReadyToRun；启动器命令不变
dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false -o publish/app
```

- 目标框架 `net10.0-windows10.0.19041.0`，输出在 `bin/<配置>/net10.0-windows10.0.19041.0/`；构建会把三个宿主 exe 复制到输出目录；根启动器项目 `Launcher/` 也在解决方案里，构建会一起产出。
- 没有 `dotnet test`：纯逻辑进 `--selftest`；真窗口 / 注入 / 进程在 `tests/` 冒烟工程（`cd tests/<工程>; dotnet build -v q; dotnet run --no-build [段名]`），清单见 [tests/README.md](tests/README.md)。详见 [build.md](docs/build.md)、[testing.md](docs/testing.md)。

## 文档地图

| 主题 | 文档 |
| --- | --- |
| 进程 / 链路 / 配置域 / 数据根 | [architecture.md](docs/architecture.md) |
| 动作模型 / 引擎 / 校验 / 子动作 / 步骤文本 | [actions.md](docs/actions.md) |
| 动作单元契约、分类与 63 个单元清单 | [action-units.md](docs/action-units.md) |
| 动作编辑器 / 参数表单 | [action-editor.md](docs/action-editor.md)、[params.md](docs/params.md) |
| 并发 / 子运行 / 并行分支 / 停止热键 / 输入闸 | [runtime.md](docs/runtime.md) |
| 面板 / 悬浮 / 存储 / 构建 / 测试 | [panel.md](docs/panel.md)、[floating.md](docs/floating.md)、[storage.md](docs/storage.md)、[build.md](docs/build.md)、[testing.md](docs/testing.md) |

完整清单在 [docs/README.md](docs/README.md)，术语以 [CONTEXT.md](CONTEXT.md) 为准，版本变更见 [CHANGELOG.md](CHANGELOG.md)，示例见 [图片打印助手](docs/samples/图片打印助手/README.md)。

## 许可

[GPL-3.0](LICENSE)。随包的第三方组件、许可证与源码出处放在 `licenses/`。
