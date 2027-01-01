# LTools 文档

本目录只记录**当前代码的事实**与**改动时必须守的约束**，按模块组织。
历史方案、一次性评审、外部产品调研不在这里（仓库历史里有）。

## 约定

- `CONTEXT.md` 是术语的唯一来源：面板 / 悬浮 / 场景 / 分组 / 动作 / 步骤 / 动作单元 / 内置功能 / 草稿 / 采纳…
  文档、代码、提交信息都用同一套叫法；出现新词先确认再补进术语表。
- 文档里出现代码中不存在的类型、文件、字段，视为过期，改代码时顺手修正。
- 只写「是什么」「为什么不能那样改」，不写「某年某月修过什么」。
- 路径与命令以仓库根为基准。

## 地图

| 主题 | 文档 |
| --- | --- |
| 进程 / 线程 / 链路 / 配置域 / 数据根 / 待办优化 | [architecture.md](architecture.md) |
| 动作模型、引擎、校验、条件、步骤文本、子动作 | [actions.md](actions.md) |
| 动作组：数据模型、规则、设置页、面板场景联动、`.ltag` 导出 / 导入 | [action-groups.md](action-groups.md) |
| 动作单元契约、分类、清单、取值器 | [action-units.md](action-units.md) |
| 旧动作离线转换工具（`tools/unit-conversion/`） | [unit-conversion.md](unit-conversion.md) |
| C# 脚本：vars / ctx / 引用 / 普通权限宿主 / 文件应用 | [script.md](script.md) |
| 脚本动作（源码即动作、Main 参数、动作级菜单） | [script-actions.md](script-actions.md) |
| 动作编辑器、工具箱、抽屉、撤销、试用 | [action-editor.md](action-editor.md) |
| 参数表单、取值来源、可见性、参数对话框 | [params.md](params.md) |
| `ui.xaml` 组件 / 主题样式 / 官方模板 / 安全边界 | [ui-kit.md](ui-kit.md) |
| 并发运行、子运行、并行分支、值守、输入闸、停止热键、日志与历史 | [runtime.md](runtime.md) |
| CapsLock、钩子、热键、生效范围 | [hotkeys.md](hotkeys.md) |
| 键鼠回放：录制、回放、数据存哪 | [macros.md](macros.md) |
| 自动触发：事件源、Cron、安全 | [triggers.md](triggers.md) |
| 浏览器连接（扩展 / Native Host / 动作单元） | [browser.md](browser.md) |
| 内置功能目录（面板 / 快捷键 / 悬浮的入口） | [builtin.md](builtin.md) |
| 托盘右键菜单（可自定义） | [tray.md](tray.md) |
| 超级面板、场景、暂存区、复制粘贴、简单动作 | [panel.md](panel.md) |
| 桌面悬浮 | [floating.md](floating.md) |
| 截图 Pro：覆盖层、标注、结果窗、采集历史 | [capture.md](capture.md) |
| 录屏 | [recording.md](recording.md) |
| 贴图、全屏画布、悬浮工具条 | [pins.md](pins.md) |
| 图片编辑、拼图、切图、长截图、PDF、识别与转换 | [image-tools.md](image-tools.md) |
| 操作指南 | [guide.md](guide.md) |
| 速记 | [quicknote.md](quicknote.md) |
| 辅助工具（取值卡） | [info-helper.md](info-helper.md) |
| 局域网共享 | [share.md](share.md) |
| 连接（AI 助手 / 本地接口 / 审计 / 翻译配置 / 浏览器连接）与 AI 草稿、知识包 | [ai.md](ai.md) |
| 本地接口（HTTP / SSE） | [api.md](api.md) |
| 存储、资源回收、备份、回收站 | [storage.md](storage.md) |
| WPF 与界面约定 | [wpf.md](wpf.md) |
| 构建、发布、依赖 | [build.md](build.md) |
| 自测与冒烟 | [testing.md](testing.md) |

## 源码目录

| 目录 | 内容 |
| --- | --- |
| `App.xaml.cs` | 执行器入口：单实例 → 配置 → 链路 → 钩子 → 触发 |
| `Hooks/` | 低级键鼠钩子与 `HookDispatcher` 专用 STA 线程 |
| `Native/` | Win32、输入、剪贴板、STA、消息泵 |
| `Core/` | 动作引擎、运行期、配置、存储、AI、共享、自测、日志 |
| `Features/` | 功能模块与动作单元（`Features/Units/`） |
| `Views/` | WPF 窗口与共用控件 |
| `UiHost/` | 普通权限界面宿主（独立 exe） |
| `ScriptHost/` | 普通权限 C# 脚本宿主（独立 exe） |
| `BrowserHost/` | 浏览器 Native Messaging 宿主（独立 exe） |
| `Launcher/` | 数据根根部的入口启动器（单文件 exe，拉起 `app\LTools.exe`） |
| `browser-extension/` | 随包 Chrome / Edge 扩展（MV3，安装器复制到数据根） |
| `Config/` | 配置模型与按域读写 |
| `Themes/` | 主题与控件样式 |
| `tests/` | 端到端冒烟（不进产品编译） |

## 验证

```powershell
dotnet build -p:NoWin32Manifest=true          # 开发构建
dotnet build -c Release                       # Release 构建
LTools.exe --selftest                         # 纯逻辑门禁
cd tests/CaptureOverlaySmoke; dotnet build -v q; dotnet run --no-build   # 某一段冒烟
```

细节见 [build.md](build.md) 与 [testing.md](testing.md)。
