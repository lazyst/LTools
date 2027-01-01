# 架构

一句话：**提权执行器 `LTools.exe` 负责钩子、注入、动作运行与数据属主；普通权限 `UiHost.exe` 负责全部窗口与交互，`LTools.ScriptHost.exe` 按需跑普通权限脚本，三方用命名管道通信。**
窗口放在普通权限进程，是因为主程序 `requireAdministrator`，UIPI 会拦掉资源管理器拖进提权窗口的拖放。

## 1. 进程

| 进程 | 清单 | 负责 |
| --- | --- | --- |
| `LTools.exe` | `requireAdministrator` | 单实例、托盘、键鼠钩子、动作引擎、宏录制/回放、自动触发、MCP 服务、数据写入 |
| `UiHost.exe` | `asInvoker` | 面板、设置、速记、截图 Pro、动作编辑器、辅助工具、共享窗口、运行指示器以外的全部窗口 |
| `LTools.ScriptHost.exe` | `asInvoker` | `script.csharp` 的普通权限模式（可带 MTA/STA/UI 线程）与 `script.dotnet` 的普通权限子进程 |

- 拉起宿主只有一条路：`Core/UiHostProcess.Start()` → `Native/ShellToken`（复制 Explorer 的非提权令牌 +
  `CreateProcessWithTokenW`）。`ShellToken` 失败才退回 `explorer.exe`；**别改直接 `CreateProcess`**（会继承高完整性令牌，拖放又坏）。
- 两个进程的窗口意图只靠：命名互斥体 `Local\LToolsUiHost-<数据根标识>` + `<数据根>/ui-host/intent.txt`（`run` / `show` / `stop`，
  宿主 400ms 轮询、执行完删除）。**不要加第二套意图 IPC**。
  互斥体名带 `AppPaths.InstanceKey`（数据根路径哈希取 12 位）：开发版与发布版各用一套宿主，
  长期没退的旧目录宿主不会再把新版本的主程序挡在门外。
- `UiHost.exe` 必须和 `LTools.exe` 同目录（发布态都在数据根下的 `app/`）：开发构建由 `UiHost.csproj` 的 `CopyToAppFolder` 拷贝，
  发布由 `LTools.csproj` 的 `PublishUiHost` 带上。
- `LTools.ScriptHost.exe` 同样必须同目录：开发由 `ScriptHost` 的 `CopyToAppFolder` 拷贝，发布由
  `PublishScriptHost` 带上。它由 `Native/ShellToken` 用 Explorer 令牌启动，管道由宿主创建，
  父进程连接；句柄绑在 Job Object 上，LTools 退出时不留下孤儿。
- `LTools.BrowserHost.exe` 同样从 `app/` 部署到 `%LOCALAPPDATA%\LTools\browser-host\<版本>\`（见 [browser.md](browser.md)）。
- 宿主的 `ProjectReference` **不能加 `Private=false`**：主题按 `pack://application:,,,/LTools;component/Themes/Modern.xaml`
  加载，程序集不在 deps.json 里会启动即崩。

## 2. 线程

| 线程 | 内容 |
| --- | --- |
| 主 UI 线程（WPF Dispatcher） | 全部窗口、托盘、动作库、配置 |
| `Hooks/HookDispatcher`（专用 STA） | 安装/派发 `WH_KEYBOARD_LL` / `WH_MOUSE_LL`，纯消息泵 |

- 钩子回调**不跑**在主 UI 线程：不碰 WPF、不 `Invoke`/等 UI、不阻塞 >300ms。
- WPF 副作用一律 `Ui.Post`（只排队）；只读 UI 状态走 `HookMirror` 不可变快照；改钩子线程自己的状态走
  `HookDispatcher.Post`。`MouseHook` 的面板弹出计时用 `System.Threading.Timer`（钩子线程没有 Dispatcher 泵）。
- 动作在后台线程执行（MTA）。需要 STA 的 COM 走 `Native/StaRunner`（每次一条临时 STA 线程）。

## 3. 启动顺序（执行器）

`--selftest` 与 `--mcp-stdio` 在 `OnStartup` 最前面分流（不建托盘 / 钩子 / 互斥体）。

1. `Ui.Initialize` → 未捕获异常兜底 → 单实例互斥体 → 托盘 → 看门狗（2s）
2. `ConfigLocator.FindPath` → `AppConfig.Load` → `AppLog.Configure`
3. `AppState.ApplySettings` → `ConfigStore.Initialize` → `LinkWorker.Start()`（链路服务端 + 令牌）
4. `MacroHost.Start` → `DataBridge.Attach`（配置转发写）→ 悬浮 / 设置 / 资源 / 模板图回收
5. 知识包、`UiHostProcess.Start`、`McpServer.Apply`、`ApiHost.Apply` 排后台；`FloatingManager.Initialize`。
   MCP / 本地接口默认关闭：关着时 `Apply` / `Stop` 不进 `StopCore` / `StartCore`，不加载 ASP.NET Core / Kestrel；
   启用后才起 Kestrel 并监听。OCR 只有同时开着「模型热启动」与常驻时才后台预热；默认不热启动，
   连 `PaddleOcr` 的类型初始化都不触发，第一次识别才加载 RapidOcrNet / ONNX / Skia。
   Roslyn **不预热**：一次空脚本编译多占 250 MB 常驻内存，脚本只在真用时才编译。
6. `HookDispatcher.Start()` → `ForegroundAppCache.Start()` → `TriggerService.Start`
7. 悬浮工具条、拖拽临时目录清理等收尾；启动后 20 秒的工作集回收走 `Core/MemoryTrim`（不引用
   `ScriptCompiler` / Roslyn；运行结束的回收也走它），别让一次回收把脚本编译层带进常驻进程。

**顺序有意义**：重活必须在装钩子之前做完（否则启动瞬间输入被顶住）；钩子必须在 `ForegroundAppCache` 与动作清单就绪后装。

## 4. 链路

- 传输：命名管道，宿主做**服务端**、执行器做**客户端**（高完整性的执行器能连上低完整性的宿主，
  反过来低完整性进程拿不到高完整性管道的写权限）。
  令牌在 `<数据根>/state/worker.token`（32 位小写十六进制），握手时定长比较。
  管道名 `LToolsLink-<会话>-<数据根标识>`、握手还带客户端数据根——**连错安装直接拒绝并报出两个路径**，
  不会悄悄重连刷「主程序已连接 / 已断开」。
- 协议：`LinkMethods` 一张常量表 + DTO。请求 / 答复带超时（默认 5s），另有单向事件。
- 读循环只负责收发：处理器一律投线程池（`LinkChannel.Dispatch` → `Task.Run`）。处理器常要再向对端发请求，
  在读循环上同步等答复会自锁。处理器要回 UI 线程用 `Ui.Enqueue`（没有 dispatcher 就地执行、绝不丢）。
- 链路断开：执行器侧请求失败要**显式降级或明确报错**，别假装成功；执行器的「先记着、连上补发」只给面板 / 速记 / 设置这类入口用。

主要命令（详见 `Core/Link/LinkCommands.cs`）：

| 方向 | 方法 |
| --- | --- |
| 宿主 → 执行器 | `run.action`、`action.add/update/delete/duplicate`、`panel.snapshot`、`panel.op`、`run.program`、`run.stop`、`macro.*`、`app.autostart`、`app.clearHistory`、`trash.restore/delete/empty`、`mcp.*`、`panel.state`、`input.picker`、`input.swallow`、`input.suspend`、`input.capture`、`input.pin`、`record.keys`、`pin.menu`、`scroll.capture`、`config.changed`、`ui.window.event/closed` |
| 执行器 → 宿主 | `panel.show/toggle/stash/dismiss/close`、`ui.input/choice/textWindow/selectFile/pickPoint/cancel`、`ui.window.open/close/patch`、`note.toggle/write/open/edit`、`share.status/toggle/sendFiles/sendText/list/remove/configure`、`info.toggle`、`settings.show`、`guide.open`、`subaction.save/delete`、`capture.run/direct/window`、`pin.image`、`capture.recordDone`、`pin.menuClick`、`scroll.input`、`client.ready`、`actions.changed`、`run.state`、`config.reload` |

## 5. 身份与写权

- `Core/AppRole.IsUiHost` 回答「窗口 / 交互归谁」；只有 `UiHost.App.OnStartup` 最前面调 `MarkUiHost()`。
- `ConfigStore.ReadOnly` 只回答「这个进程能不能写配置」。**新代码判身份一律用 `AppRole.IsUiHost`**，
  别拿 `ReadOnly` 兼职。
- 宿主启动先 `ConfigStore.UsePathOnly`，再后台 `ConfigStore.InitializeReadOnly`（读得到动作 / 面板 / 热键 /
  触发规则，一个字都不写：不修引用、不播种、不清 trash）；同时灌好 `AppState` 运行期缓存。
  动作库 / trash 的每日维护另起后台定时器（`Features.HousekeepingService`），从 24 小时后开始，不算初始化写入。
- 宿主和主程序一样要注册 `ComboBoxAssist.Register()` / `WindowCorners.Attach()` / `WindowSizing.Attach()`。
- 宿主启动后在 UI 空闲时 `Features.SuperPanel.Prewarm()`：建一扇面板窗口藏到屏幕外待命（不算打开）。
  第一次长按右键直接接上它；收起只 `Hide` 回待命位，不再每次新建（BAML / 首帧是几百毫秒的冷启动）。
  待命窗口内容按「配置对象 + 场景 + 搜索词」指纹判断，没变就不重建。

## 6. 配置域

`configs/` 八个文件，每域一个属主；`AppConfig` 只是内存聚合视图，`ConfigBundle` 负责合并读、只写变更的域。

| 文件 | 内容 | 写入口 |
| --- | --- | --- |
| `settings.json` | 全局行为、运行提示（`RunNotice` 仅 `onFailure` / `always`；`ToastPosition` 是全部提示卡片默认落点）、动作运行档、录屏/截图默认值、快速搜索/打开、共享、脚本解释器 | `SettingsStore` |
| `ui.json` | 导航页、展开分组、最近使用、编辑器折叠、托盘菜单、各类窗口偏好 | `UiStore` |
| `hotkeys.json` | 预设组 + 绑定 + 全局默认白/黑名单 | `HotkeyStore` |
| `panel.json` | 场景 / 分组 / 磁贴 / 面板尺寸 / 上次页 | `PanelStore` |
| `floating.json` | 悬浮偏好（悬浮项本身不落盘） | `FloatingStore` |
| `macros.json` | 键鼠回放的录制 / 回放设置（数据在步骤参数里） | `MacroFileStore` |
| `triggers.json` | 自动触发总开关 + 规则 | `TriggerStore` |
| `actiongroups.json` | 用户自管的动作组（有序动作 Id 引用，见 [action-groups.md](action-groups.md)） | `ActionGroupStore` |

- 物理写者是宿主：`ConfigBundle.WriteIfChanged` 先问 `ConfigBundle.RemoteWriter`（`DataBridge.TryWriteConfig`），
  宿主 `DataHost` 只接受 `DomainFiles` 里的八个文件名（临时文件 + 整体替换）。失败返回 false → 本地写，
  降级只影响「谁写」，不丢改动。
- 新增写配置的代码只走 `ConfigStore` / `*Store.Modify` / `ConfigIO`，别自己拼 `configs/xxx.json` 落盘。
- 宿主写完：`DataHost.RefreshRuntime` 刷自己那份 → `config.changed` 通知执行器 `ConfigStore.ReloadRuntime`。
  执行器自己发起的写入走 `RemoteWriter`，宿主写、不通知。
- 磁盘被整份换过（导入备份 / 设置「重新加载」）走 `ConfigStore.Reload()`：宿主重读内存并把 `settings.json` 的 `Share` 段同步给 `ShareServer`（归一后不同才 `Apply`），再发 `config.changed`（Reason=`reload`）
  给执行器；执行器用 `ConfigReloadBridge` 发 `config.reload` 给宿主；执行器 `ReloadRuntime` 把 `reload` / `null` 当整份重读（含面板、日志配置、运行期缓存），
  作废 `state/` 的进程内缓存（参数记忆 / 跨动作状态 / 运行与触发历史 / 贴图前后序），并后台重启 MCP / 本地接口服务按新开关与端口监听；宿主重读也会同步共享设置与已开窗口。
- 不做向后兼容：格式变了直接改读写代码与 `LTools.example.json`，不写迁移器、不认旧字段、不留别名。
- MCP 配置读写（`Core/Ai/ConfigPatch*.cs` + `ConfigFieldRules.cs`）：八个设置域 `settings / ui / hotkeys / panel / floating / macros / triggers / ai`（动作组域 `actiongroups` 不开放，见 [ai.md](ai.md)）；读盘严格读并给出规范化视图（camelCase、省略计算属性、密钥字段脱敏 `***`）；写走各域属主 Store 的 `Modify`（`ai` 走 `AiSettings.Modify`），校验 / 归一在锁内完成，失败整批零落盘。CAS `expectedRevision`、`requestId` 幂等与 `assigned` 在引擎层统一处理。写后按域刷新（`ConfigStore.ReloadRuntime`；`settings` 另调 `ShareServer.Apply`（同端口配置变更原地热更新，不重启 Kestrel / 不清临时昵称注册表；启动 / 端口失败会恢复旧配置与旧服务））；`panel` 走 `PanelLibrary.Reload` + `ConfigStore.NotifyChanged`；宿主经 `DataHost.RefreshRuntime` 刷新并 `ConfigStore.NotifyChanged`；`ai` 走 `McpHost.RequestRestart` 后台重启）并回读校验 `revision`。新增可写域时必须同时补字段规则、只读名单、脱敏视图与刷新路径。

## 7. 数据根

`AppPaths.DataRoot`（界面上叫「LTools 目录」）的显式约定：

- dev = 仓库根（含 `LTools.csproj`）；
- 发布布局 = 程序目录 `<数据根>/app/` 的**上级目录**：数据根根部只放一个单文件入口启动器 `LTools.exe`（只拉起 `app\LTools.exe`、原样转发参数并透传退出码，与主程序共用 `requireAdministrator` 清单所以只弹一次 UAC）；实际程序文件全部在 `app/` 下并带 `app/LTools.app.json` 标记（只进发布物，不进开发 / 测试输出）：`LTools.exe` / `UiHost.exe` / `LTools.ScriptHost.exe` / `LTools.BrowserHost.exe`、dll、`runtime/`、`Assets/`、`Icon/`、`licenses/`、`browser-extension/`、`LTools.example.json` 全在 `app/` 下；
- 无标记的测试工程 / 独立调试输出 = exe 所在目录（不是分发形态）；
- `--selftest` 始终把数据根隔离到 `%TEMP%\ltools-selftest\data-*`（优先于以上规则）。

`LTools.json` 只是配置锚点（文件可以不存在），不参与数据根定位；没有便携标记 / 环境变量 / 注册表第二套规则。目录一律取 `AppPaths` 的属性，别现拼；随包资源（`Assets/`、`runtime/`、`licenses/`、`browser-extension/`）取 `AppPaths.AppDirectory`，运行期数据取 `AppPaths.DataRoot`。

旧布局（程序文件散落在数据根本身）不写迁移器、不静默删除用户文件：覆盖解压新版后旧根级 dll / `UiHost.exe` 等会留下（根部 `LTools.exe` 现在是合法启动器，不算旧布局残留），启动新版时只在日志写 WARN 提示手动清理旧程序文件（`configs/` `actions/` `resources/` `速记/` 等数据目录保留）。升级后可直接运行根部 `LTools.exe`（也可运行 `app\LTools.exe`）；旧快捷方式 / 旧自启任务指向根部 `LTools.exe` 仍能启动，首次运行后自启任务由 `AutoStartService.HealIfStale` 自动对齐到 `app\LTools.exe`。

```text
LTools.exe           入口启动器（单文件；拉起 app\LTools.exe，转发参数并透传退出码）
app/                 程序目录（LTools.exe / UiHost.exe / LTools.ScriptHost.exe / LTools.BrowserHost.exe、dll、运行时、随包资源、LTools.app.json）
configs/            八个域文件
actions/<id>/       action.json + files/ + history/
subactions/<id>.json
staging/<id>/       草稿：program.json + draft.json + files/
captures/  pins/    采集历史 / 贴图（归宿主）
guides/<id>/        操作指南
速记/<分类>/*.md
state/              values.json / run-history.jsonl / trigger-history.jsonl / action-params.json / job-state.json / worker.token / auto-trigger-last-start.txt / quicknote-maintain.txt / housekeeping.txt
resources/          用户自己的脚本 / 程序 / 素材（启动只放 README.txt，之后不写、不建子目录、不清理）
icons/              自定义动作图标（SVG/PNG/ICO 规范化的 ≤256×256 PNG，<slug>-<sha16>.png；用户资产，随备份 / .ltact / .ltag）
cache/              images/（程序产图，按天清）、screenshots/（运行期截图）、editor/（自动存盘）、record/、info-helper/、pin-copy/
logs/               ltools-*.log、action-*.log、last-failure.log
trash/<时间戳>/      删除的动作 / 操作指南 / 孤儿文件 / 速记附件 / 主动删除的自定义图标（保留 30 天；设置 →「回收站」管理）
ai/                  AI 接入配置（偏好属于备份项「AI 接入偏好」，默认勾选；令牌 / 审计 / 知识包不进备份）
api/                 本地接口配置（偏好属于备份项「本地接口偏好」，默认勾选；令牌 / 审计不进备份）
share/               共享清单 items.json + received.json、files/、inbox/（不进备份）
backups/            ltools.backup#export 默认导出目录（backups/LTools-backup-*.ltbak）+ 导入旧数据组（backups/import/<时间戳-短id>/<域>；不进备份，设置页可管理）
ui-host/            intent.txt
ocr-models/         需下载的 OCR 模型
```

服务都在执行器：`ApiHost`（本地接口，18767）与 `McpServer`（MCP，18766）都是进程级 Kestrel，
按需启动、只绑 `127.0.0.1`。两个开关默认关；关着时加载不到 ASP.NET Core / Kestrel / MCP SDK，
启用后才加载并监听（启用期间服务必须从启动就监听，不做会拒连的懒代理）。`ShareServer` 在 UiHost 同理：
`Running=false` 时不进 Kestrel 启动路径，打开共享才从启动监听。MCP 工具发现只扫 `AiTools` 一个类型，
并且用到时才反射（不要扫描整个程序集的所有类型，`GetMethods` 会把 Roslyn、ASP.NET Core、
Windows SDK 投影等带进启动路径）。

日志：`AppLog` 异步写、单文件 20 MB 滚动 `.1/.2`、队列上限 2 万行；宿主写 `ltools-uihost-*.log`
（两进程共用一份会互相锁死）。滚动 / 清理 / 尾巴只写在 `Core/LogFiles`。失败报告见 [runtime.md](runtime.md)。

## 8. 资源三分法

| 位置 | 用途 | 生命周期 |
| --- | --- | --- |
| `actions/<id>/files/` | 动作独占的模板图（编辑期框选 / 选图 / 粘贴）、脚本、数据 | 随动作删除/备份 |
| `resources/` | 用户自己放的脚本、程序、素材（`${__resources}`） | **归用户**：启动只建目录 + `README.txt`，其余不写、不建子目录、不清理 |
| `icons/` | 自定义动作图标（规范化 PNG，`custom:<sha16>` 引用） | **归用户**：不自动回收（`OrphanFiles` 不动）；选择器里主动删除前查动作 / 子动作引用，未引用移 `trash/<时间戳>/icons/`；随完整备份、`.ltact` 与 `.ltag` 携带 |
| `cache/images/` `cache/screenshots/` | 程序生成的临时图 / 「截图」步骤运行期输出 | 按时间清 / 下次运行与启动清空 |

图片在值模型里一律是 png 文件路径，没有「图片类型」。新增同类资源照这张表放：
**LTools 产出的进 `cache/`（可清），动作独占的进 `actions/<id>/files/`（可回收，见 `OrphanFiles`），
用户的进 `resources/`（永不碰），自定义图标进 `icons/`（用户资产，不自动回收，只在选择器里主动删除，随备份 / `.ltact` / `.ltag`）。**

## 9. 改造阶段（代码注释里按这些编号引用）

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| P1 | 配置分域（`configs/*.json`，现为 8 域） | 完成 |
| P2 | 一个动作一个目录（`actions/<id>/`） | 完成 |
| P3 | 按域 store、删除顺序、自动快照 | 完成 |
| P4 | 菜单组并入 `hotkeys.json` | 完成 |
| P5 | 资源目录与备份（含单动作 `.ltact`） | 完成 |
| M2 / M3 | 配置与动作写入转宿主、窗口搬宿主、链路命令成型 | 完成 |

## 10. 硬约束

- 别把窗口搬回提权进程，也别把钩子搬回 UI 线程。
- 别在链路读循环上同步等对端；处理器一律投线程池，回 UI 用 `Ui.Enqueue`。
- 别在宿主里直接 `ConfigStore.AddAction` / `PanelLibrary.Save` 之类写动作结构（除面板结构本身就是宿主属主）。
- 新增配置域（第 8 个是 `actiongroups`）：`ConfigBundle.DomainFiles` + `DomainPaths` + `ConfigDomain` + 示例文件一起加。
- 新增数据目录：`AppPaths` 加属性、`.gitignore` 加带前导斜杠的一行、备份映射按需加到 `Core/Backup/BackupCatalog.cs`；运行期目录 / 根级文件同步 `tools/release-package.ps1` 的清单（否则打包校验会漏）。

## 11. 内存优化与待办

### 11.1 闲时进程内存惰性化（已落地 · 批次 1）

- 背景：LTools 闲时主要由提权执行器 `LTools.exe` 与普通权限 `UiHost.exe` 组成；两套 .NET/WPF 运行时决定下限。
  批次 1 已把启动路径上的重库加载拆掉：
  - MCP 工具发现改为只扫 `AiTools` 且懒执行，`McpServer` 的默认关闭路径不加载 MCP SDK / Roslyn /
    Windows SDK 投影 / ASP.NET Core；
  - `McpServer` / `ApiHost` / `ShareServer` 的 `StopCore` 加运行态守卫（未运行时不进 JIT），默认关闭时不加载
    ASP.NET Core / Kestrel；
  - OCR 启动预热只在「模型热启动 + 常驻」都开时调用；`PaddleOcr.OnSettingsChanged` 未加载引擎时不碰
    `DisposeEngine`，默认关闭时不加载 RapidOcrNet / ONNX / Skia；
  - 启动后 / 运行结束的工作集回收移到 `Core/MemoryTrim`，不再通过 `ScriptCompiler` 触发 Roslyn。
- 仍未做 / 刻意不做：
  - 启用 MCP / 本地接口 / 共享时，服务仍从启动就监听并加载 Kestrel（外部端点不能拒连；未做 TCP 代理式懒启动）。
  - 用户显式打开「模型热启动」时仍按设置预热 OCR；用过 OCR 后 ONNX / Skia 原生模块会留在进程内（引擎空闲会
    释放会话，模块本身无法卸载），未拆独立 OCR 进程。
  - `inherit` 脚本与脚本检查仍按需在进程内加载 Roslyn，用过后不卸载；`normal` 脚本走 `LTools.ScriptHost.exe`。
  - 批次 2 已落地 `normal+ui` C# 脚本宿主复用池（`Features/Script/ScriptHostPool.cs`）：
    - 按需启动，不在启动时预热；每实例同时只跑一个脚本，最多 2 实例、超出排队；空闲 45 秒宿主自行退出。
    - 每轮成功运行后关遗留窗口、清脚本静态字段、删临时目录，再走 `Core/MemoryTrim.AfterWork`
      （GC×2 + `EmptyWorkingSet`）；任务管理器 PWS 回落到个位数 MB，私有提交等缓存淘汰 / 空闲退出归还。
    - 编译缓存上限 2 条 + 128 KB 源码字节预算；1 / 2 / 3 段 35 KB 大脚本实测私有提交约 180 / 290 / 295 MB。
    - 报错 / 编译失败 / 超时 / 取消 / 连接断开丢弃实例并杀整棵进程树；每次运行新建 STA 线程并由
      `ScriptThread` 关闭窗口、等待线程退出；`inherit` 与其它 `normal` 线程模式不池化。
    - 测量数字见 `docs/script.md` §4.1 / §6。
