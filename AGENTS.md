# AGENTS.md

LTools：Windows 自动化效率工具。
C# / .NET 10 / WPF；主程序 `LTools.exe`（requireAdministrator）+ 界面宿主 `UiHost.exe`（asInvoker）。

## 1. 先读文档

`docs/README.md` 是地图。改哪块读哪篇：

| 要改的东西 | 文档 |
| --- | --- |
| 两个进程 / 线程 / 链路 / 配置域 / 数据根 | `docs/architecture.md` |
| 动作模型、引擎、步骤 DSL、校验 | `docs/actions.md` |
| 新增或修改动作单元 | `docs/action-units.md` |
| 旧动作离线转换工具（`tools/unit-conversion/`） | `docs/unit-conversion.md` |
| 动作编辑器、抽屉、撤销、自动存盘 | `docs/action-editor.md` |
| 参数模型与参数表单 | `docs/params.md` |
| 并发运行、子运行、并行分支、值守、准入、停止热键、输入闸 | `docs/runtime.md` |
| 热键、预设组、生效范围 | `docs/hotkeys.md` |
| 键鼠宏 | `docs/macros.md` |
| 自动触发 | `docs/triggers.md` |
| 内置功能目录（`common.*` / `ltools.*`） | `docs/builtin.md` |
| 托盘右键菜单（自定义条目 / 默认菜单） | `docs/tray.md` |
| 面板 / 暂存区、悬浮 | `docs/panel.md`、`docs/floating.md` |
| 截图 Pro、贴图、图片工具 | `docs/capture.md`、`docs/pins.md`、`docs/image-tools.md` |
| 录屏 | `docs/recording.md` |
| 操作指南 / 速记 / 辅助工具 / 局域网共享 | `docs/guide.md`、`docs/quicknote.md`、`docs/info-helper.md`、`docs/share.md` |
| 连接（AI 助手 / 本地接口 / 审计）、MCP、草稿、知识包 | `docs/ai.md` |
| Id、目录、资源回收、备份 | `docs/storage.md` |
| 窗口 / 主题 / 控件约定 | `docs/wpf.md` |
| 构建、依赖、发布包 | `docs/build.md` |
| 自测与冒烟 | `docs/testing.md`，细节见 `tests/README.md` |

**术语只认 `CONTEXT.md`**（面板 / 悬浮 / 场景 / 分组 / 动作 / 步骤 / 动作单元 / 草稿 / 采纳…）。
需求里出现表里没有的词、或同一个东西的第二种叫法，先确认一句再当场补进去；改了词要全链路同步。

## 2. 构建

- 先停掉正在跑的 LTools（`Stop-Process -Name LTools`），否则输出被占用会刷 `MSB3026` → `MSB3027`。
- 开发构建：`dotnet build -p:NoWin32Manifest=true`（剥掉提权清单，免 UAC）。
- 发布：`dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -o publish`。
- 发布命令**必须写 `LTools.csproj`**：仓库同时有 `.sln`，省略会去构建 sln 并报 `NETSDK1194`。
- 输出 `bin/Debug/net10.0-windows10.0.19041.0/LTools.exe`；构建必须 **0 错 0 警**。
- `UiHost.exe` 必须和 `LTools.exe` 同目录（开发由 `UiHost.csproj` 拷，发布由 `PublishUiHost` 带）。

## 3. 测试

- 没有 `dotnet test`。纯逻辑进 `--selftest`（CI 门禁），真窗口 / 真注入 / 真进程进 `tests/`（不进 CI）。
- `dotnet build -c Release` 后跑 `LTools.exe --selftest`（退出码非 0 = 失败）。
- 只跑一组：`LTools.exe --selftest --filter run`；`--verbose` 连通过的也列；报告在 `%TEMP%\ltools-selftest\report.txt`。
- 冒烟：`cd tests\<工程>` → `dotnet build -v q` → `dotnet run --no-build [段名]`。
- **改引擎 / 校验器 / `StepText` / 动作单元声明时先加或改断言**，别只靠点一遍。
- 离线转换工具独立构建/测试：`dotnet build tools\unit-conversion\LTools.UnitConversion.csproj -p:NoWin32Manifest=true`、
  `dotnet build tools\unit-conversion\tests\LTools.UnitConversion.Tests.csproj -p:NoWin32Manifest=true`，再运行
  `tools\unit-conversion\tests\bin\Debug\net10.0-windows10.0.19041.0\LTools.UnitConversion.Tests.exe <工具 exe> tools\unit-conversion\fixtures`
  （不进主程序构建与发布包）。
- 日常回归 = 0 警 + `--selftest` 全绿 + 相关冒烟段全绿 + 真机点一遍相关路径。
- **同一代码改动只跑一次全量 `--selftest`**：迭代中用 `--filter` 快速回归；一轮代码改完由实施者跑一次全量 + 相关冒烟并记录结果，复核者不重跑全量、只按风险抽查；只改版本号 / `CHANGELOG` / 文档不重跑本地构建与自测；提交推送后由 CI 构建与发布包自测做最终门禁。

## 4. CI 与发版

- `build.yml`：push / PR 到 `master` → `dotnet restore` → `dotnet build -c Release --no-restore` → `LTools.exe --selftest`。
- `release.yml`：推 `v*` tag → `tools/fetch-ffmpeg.ps1` → publish → 打包 `LTools-<tag>-win-x64.zip` 与 `.7z` 传到该 tag 的 Release。
- 发版靠打 tag，别手工传包。`.7z` 更小但 Win10 要装 7-Zip，所以 zip 保留。

## 5. 协作

- 提交前先给改动清单 + 提交信息，等批准。
- `git push`、打 tag、发版各自还要单独批准。
- **不做向后兼容**：格式变了就改读写代码与 `LTools.example.json`，不写运行期迁移器、不认旧字段、不留别名。
  唯一例外是**离线一次性转换工具**（实现与用法见 `docs/unit-conversion.md`）：用户显式运行、先备份、可 dry-run、
  转换后运行期只认新格式；它不是运行期兼容，代码里不得据此保留旧 key 别名或双轨解析。
- **优化不是叠补丁**：动手前先判断这一处是否该被替换。能删的删、能合并的合并、该重构的重构；
  不新增与被改对象并行的参数、开关、模式或分支，不留「新旧两套并存」。同一语义只允许一种写法，
  旧写法随本次改动消失，而不是被留着「以防万一」。

## 6. 全局硬规则

- **进程边界**：窗口都在宿主、钩子与注入都在执行器。别把窗口搬回提权进程，也别把钩子搬回 UI 线程。
- **钩子回调**跑在 `HookDispatcher` 专用线程：不碰 WPF、不 `Invoke`、不阻塞 >300ms；副作用用 `Ui.Post`，
  只读状态走 `HookMirror`，忽略注入事件，吞 keydown 必须吞配对 keyup。
- **一个模块一个动作单元**：一个功能模块 = 一个 `IStepUnit`，模块内所有操作放在唯一的 `operation`
  枚举参数里（`OperationSpec` 声明表是唯一来源，派生 Options / Labels / OptionParams / Default）；
  新增能力 = 给所属模块加一个 operation，只有新模块才新增单元 + `BuiltInUnits.RegisterAll` 一行。
  显式例外保持独立（共 41 个）：流程 / 运行原语（`flow.*` / `run.*` / `sub.run`）、脚本运行时（`script.*`）、
  通用 UI 交互原语（`ui.select` 与 `ui.selectMany` 保持分离）、`input.macro`、`input.sendText`、`input.readSelection`、
  `input.clickImage`、`input.clickText`、`server.http`。
  模块内命中类与注入类用不同 operation 与操作级元数据区分，不合成一个含糊操作。
  规则全文见 `docs/action-units.md`；P0 过渡期旧式单元（未声明 `Operations`）按单元级字段回落。
- **失败性质只在语义明确处标**（`ActionErrors.NotFound / Timeout / Precondition`），别按错误文本猜。
  等待类超时是 `done = false`；命中类（点击图片 / 文字）找不到就是这一步失败。
- **注入必须进 `InputGate`**；带循环 / 轮询的单元走 `ctx.Wait` / `ctx.EnterIteration`，否则停止热键停不下来。
- **配置只经 `ConfigStore` / `*Store.Modify` / `ConfigIO` 落盘**，别自己拼 `configs/xxx.json`。物理写者是宿主。
- **数据根目录一律取 `AppPaths` 的属性**；新增目录同步 `.gitignore`（带前导斜杠）与备份白名单。
- **Id 只有 `IdFactory.NewId()` 一处生成**（ULID，大端写）；运行期临时路径用 `ShortId()`。
- **资源按引用回收**：新增会引用文件的参数，要接进 `OrphanFiles`（动作 `files/`）或 `MacroStore.CollectGarbage` 的扫描；`resources/` 归用户，不参与任何自动回收。
- **UI 写动作只走 `Features/ActionWrites`**（`Add` / `Update` / `Delete` / `Duplicate`），别直接调 `ConfigStore.*Action`。
- **主题模板三处不能简化**：`MenuItem` 的 `PART_Popup`、`ComboBox` 的 `PART_EditableTextBox`、输入框的清除 × 与占位触发器。
- **新增窗口**：XAML 声明 `views:WindowSizing.Mode`，想清楚是否置顶（普通弹窗不强制置顶）、无 Owner 时自己居中。
- 新增共用件前先确认它是「同一语义的第 N 份」，不是就别抽；`Views/` 里 1000 行以上的窗口按职责拆 `partial`。

## 7. 提交前自检

1. `dotnet build -p:NoWin32Manifest=true` 0 错 0 警。
2. `LTools.exe --selftest` 全绿。
3. 改了哪块就跑对应 `tests/` 段。
4. 代码注释 / 文档里不留指向不存在的文件与章节，不留已退役的类型与字段名。
