# LTools

> Windows 上的键盘与自动化工具箱：把 CapsLock 改造成修饰键，用「动作」把一串操作拼成自动化，
> 再配上面板、桌面悬浮与快捷键三个入口，外加截图、录屏、贴图、速记、键鼠回放。

[![Release](https://img.shields.io/github/v/release/lazyst/LTools)](https://github.com/lazyst/LTools/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078d4)](#下载与安装)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4)](#构建与测试)
[![License](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

## 它是什么

**CapsLock 改造。** 轻按发 Esc，按住当修饰键，配合别的键触发你绑的动作；`Ctrl+CapsLock` 手动开关大写锁。
不想要这套接管，设置里关掉就恢复原生 CapsLock。

**动作。** 一个动作就是一串步骤，每一步是一个「动作单元」——启动程序、等窗口出现、找图点击、识别文字、跑脚本……
中间可以插条件、循环、变量和子动作。写好之后绑快捷键、放进面板、悬浮到桌面，或者交给自动触发。

**顺手的功能。** 截图、贴图、录屏、图片工具、操作指南、速记、键鼠回放、局域网共享都在同一个程序里，
不用再装一堆小工具。

## 功能一览

| 模块 | 一句话 | 文档 |
| --- | --- | --- |
| CapsLock 与快捷键 | 单击 / 按住 / 预设组 / 生效范围（白名单、黑名单） | [hotkeys.md](docs/hotkeys.md) |
| 动作与动作单元 | 变量表 + 步骤树；一个单元一种语义，13 个分类 | [actions.md](docs/actions.md)、[action-units.md](docs/action-units.md) |
| 动作编辑器 | 三栏、工具箱、参数抽屉、多选与撤销、试运行与运行轨迹 | [action-editor.md](docs/action-editor.md) |
| 面板 | `CapsLock+T` 唤起；全局场景 / 上下文场景 + 分组，磁贴可拖动重排 | [panel.md](docs/panel.md) |
| 桌面悬浮 | 单个动作或整组变成置顶按钮，点一下就跑 | [floating.md](docs/floating.md) |
| 内置功能 | 能放面板 / 快捷键 / 悬浮的入口（截图、音量、光标移动…），不进编辑器左栏 | [builtin.md](docs/builtin.md) |
| 键鼠回放 | 录一段真实操作，之后原样重放；数据就存在步骤参数里 | [macros.md](docs/macros.md) |
| 操作指南 | 录一遍操作，自动生成「每步一张截图 + 说明」的图文教程 | [guide.md](docs/guide.md) |
| 截图 Pro | 框选 / 标注 / 识别 / 翻译 / 长截图 / 采集历史 | [capture.md](docs/capture.md) |
| 贴图与画布 | 截图钉在屏幕上、全屏画布、悬浮工具条 | [pins.md](docs/pins.md) |
| 图片工具 | 拼图、切图、长截图拼接、PDF、二维码、格式转换 | [image-tools.md](docs/image-tools.md) |
| 录屏 | 区域 / 窗口 / 全屏录制 | [recording.md](docs/recording.md) |
| 速记 | `CapsLock+N` 打开；Markdown 源码 + 渲染预览 + 附件随笔记走 | [quicknote.md](docs/quicknote.md) |
| 浏览器连接 | 随包扩展 + 动作单元：导航、点、读、截图、标签页 | [browser.md](docs/browser.md) |
| 自动触发 | 按时间（Cron）或事件自动跑动作，默认关 | [triggers.md](docs/triggers.md) |
| 局域网共享 | 同一局域网里互发文件与文本 | [share.md](docs/share.md) |
| AI 助手 | 本地 MCP 服务：agent 读知识、写草稿，采纳由人点 | [ai.md](docs/ai.md) |
| 本地接口 | 只监听 `127.0.0.1` 的 HTTP / SSE，默认关 | [api.md](docs/api.md) |
| 存储与备份 | 按域分文件、动作一个目录、`.ltbak` 整包备份 | [storage.md](docs/storage.md) |

## 下载与安装

到 [Releases](https://github.com/lazyst/LTools/releases) 下最新的 `LTools-<版本>-win-x64.zip` 或 `.7z`
（`.7z` 体积更小；Windows 11 24H2 及以上的资源管理器能直接解开，更早的系统需要装 7-Zip）。

1. 解压到任意目录（不要放进 `Program Files`，数据就写在程序目录里）。
2. 双击 `LTools.exe`。**会弹 UAC**：全局键鼠钩子与按键注入需要管理员权限，这是清单里写死的。
3. 启动后托盘出现图标，`CapsLock+\` 打开设置。

- **自包含**：发布包带 .NET 运行时，机器上不用另装。
- **便携**：配置与数据都在程序目录（`configs/`、`actions/`、`速记/`、`resources/`…），升级直接覆盖解压，
  配置不会被覆盖（首次保存才生成）。
- **同目录必须齐**：`LTools.exe` 是执行器（提权，跑钩子与注入），`UiHost.exe` 是界面宿主（普通权限，所有窗口都在这里），
  另有 `ScriptHost.exe`、`BrowserHost.exe` 与随包运行时 `runtime/`、`licenses/`。
- 支持 Windows 10（2004 及以上）/ Windows 11，x64。

## 30 秒上手

| 键 | 作用 |
| --- | --- |
| 单击 `CapsLock` | 发 Esc |
| 按住 `CapsLock` + 其它键 | 触发快捷键（按住后按了别的键就不再算单击） |
| `Ctrl+CapsLock` | 手动开关大写锁定 |
| `CapsLock+\` | 打开设置 |
| `CapsLock+T` | 动作面板 |
| `CapsLock+N` | 速记 |
| `CapsLock+Q` | 快速搜索/打开：选中网址用浏览器打开、文件或目录用资源管理器打开、其余搜索 |
| `CapsLock+Tab` | 放大镜 |
| `CapsLock+W` / `R` | 行首 / 行尾 |
| `CapsLock+E` / `D` | 上移一行 / 下移一行 |
| `CapsLock+S` / `F` | 左移 / 右移一个字符 |
| `CapsLock+I` / `K` / `J` / `L` | 选中上 / 下 / 左 / 右 |
| `CapsLock+,` / `.` | 退格 / 删除 |
| `CapsLock+Backspace` | 删除整行 |
| `CapsLock+Z` / `Y` | 撤销 / 重做 |
| `CapsLock+F2` / `F3` / `F4` | 开始录制 / 停止 / 只停常驻动作 |
| `Ctrl+Shift+F2` | 停止操作指南录制 |

这些是首次启动播种的「CapsLock 经典」组，可以在设置 →「快捷键」里改、停用或整组删掉。
完整规则（精确匹配、单键绑定、生效范围）见 [hotkeys.md](docs/hotkeys.md)。

## 核心概念

**动作 / 步骤 / 动作单元。** 动作 = 变量表 + 步骤树；步骤 = 一个动作单元 + 参数，可以带子步骤（如果 / 循环）。
动作单元是唯一的执行单位，分类顺序：键鼠与输入 / 流程 / 文本与数据 / 剪贴板 / 文件 / 网络 / 浏览器 /
窗口与程序 / 屏幕 / 图片 / 界面 / 脚本 / LTools 功能。

**内置功能 ≠ 动作单元。** 内置功能是能放进面板、绑成快捷键、悬浮到桌面的**入口**（放大镜、截图、音量、光标移动…），
不进动作编辑器左栏；步骤里用得上的能力才做成动作单元。

**三个入口。** 快捷键（预设组 + 每条的生效范围）、面板（全局场景与按前台程序切换的上下文场景，里面是分组与磁贴）、
悬浮（置顶按钮，点一下直接跑）。同一个动作可以三处都在。

**子动作。** 可复用的步骤段，变量分输入 / 本地 / 输出，用「调用子动作」按名字调用，最多 8 层。

**草稿与采纳。** AI 和「先试试」写出来的动作只落在 `staging/` 里，是草稿；跑通、看对之后由人在面板暂存区或 设置 →「动作 → 暂存区」点采纳，
才会进正式动作库。正式动作对 agent 只读。

## 动作能做什么

- **找图 / 找字 → 点它**：`screen.findImage`、`screen.findText` 出坐标，鼠标操作填 `${m.x}` / `${m.y}`。
- **截图 → 识别 → 判断**：截图步骤给区域和 png，文字识别直接读它，结果按行进变量。
- **取值 → 加工 → 输出**：剪贴板、选中文本、文件列表、JSON、正则都是取值来源，结果可以映射到变量给后面的步骤用。
- **写脚本**：默认 `script.csharp`（Roslyn 与普通权限脚本宿主都随包，机器上不用装任何东西）；
  `script.assembly`、`script.ahk` 同样零依赖；`script.powershell` 用系统自带；`script.dotnet` 要本机 .NET SDK，
  `script.python` 要本机 CPython。详见 [script.md](docs/script.md)。
- **运行控制**：`CapsLock+F3` 随时停，`CapsLock+F4` 只停常驻动作；普通动作按档位并发或排队，
  每一步可单独设延迟与失败策略。详见 [runtime.md](docs/runtime.md)。

## AI 助手

设置 →「连接 → AI 助手」打开后，LTools 在本机起一个 MCP 服务（只监听 `127.0.0.1`，默认关，带 token）。
AI 客户端接上以后能查知识包（路由 / 规则 / 格式 / 单元卡片 / 技能）、读你的正式动作、写草稿、做检查。

- 写只能写 `staging/`；采纳是人在暂存区点的动作，agent 没有这个权限。
- 检查只证明结构与语法；真要它跑，还得单独打开「允许 AI 真跑」。
- 同一套能力也能用 HTTP / SSE 直接调。详见 [ai.md](docs/ai.md)、[api.md](docs/api.md)。

## 构建与测试

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 与 Windows 10/11。

```powershell
dotnet build -p:NoWin32Manifest=true    # 开发构建：剥掉提权清单，不弹 UAC
dotnet build -c Release                 # 发布构建
LTools.exe --selftest                   # 纯逻辑门禁，退出码非 0 即失败

dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -o publish
```

- 目标框架 `net10.0-windows10.0.19041.0`，输出在 `bin/<配置>/net10.0-windows10.0.19041.0/`。
- **两个进程**：窗口全在 `UiHost.exe`（普通权限），钩子与注入全在 `LTools.exe`（提权）。构建会把宿主一起拷到输出目录。
- 没有 `dotnet test`：纯逻辑进 `--selftest`，真窗口 / 真注入进 `tests/` 下的冒烟工程。见 [testing.md](docs/testing.md)。

## 文档地图

| 想改什么 | 文档 |
| --- | --- |
| 进程、线程、链路、配置域、数据根 | [architecture.md](docs/architecture.md) |
| 动作模型、引擎、校验、条件、子动作 | [actions.md](docs/actions.md) |
| 动作单元契约与清单 | [action-units.md](docs/action-units.md) |
| 编辑器、参数表单、抽屉 | [action-editor.md](docs/action-editor.md)、[params.md](docs/params.md) |
| 并发、停止热键、输入闸、日志与历史 | [runtime.md](docs/runtime.md) |
| 面板 / 悬浮 / 场景 / 分组 | [panel.md](docs/panel.md)、[floating.md](docs/floating.md) |
| 存储、资源回收、备份 | [storage.md](docs/storage.md) |
| 构建、发布、依赖 | [build.md](docs/build.md) |
| 自测与冒烟 | [testing.md](docs/testing.md) |

完整清单（含截图、录屏、浏览器、AI、共享等）在 [docs/README.md](docs/README.md)，
术语以 [CONTEXT.md](CONTEXT.md) 为准，版本变更见 [CHANGELOG.md](CHANGELOG.md)。

## 许可

[GPL-3.0](LICENSE)。随包的第三方组件、许可证与源码出处放在 `licenses/`。
