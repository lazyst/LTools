# 存储、资源与备份

一句话：**一个文件一个属主；Id 只有一处生成；写盘先 tmp 再替换；资源按引用回收；不做向后兼容。**

## 1. Id

`Core/Ids.cs` 的 `IdFactory`：

- 落盘 / 跨文件引用的实体一律 `NewId()` = **ULID**（26 位小写 Crockford Base32，时间有序）：
  动作、宏、子动作、草稿、预设组 / 绑定、触发规则、场景 / 分组、悬浮项、动作组。
- 运行期 / 临时路径用 `ShortId()`。
- `NewId(isUsed)` 自带碰撞重试；写入侧「新建」一律「不存在才写」。
- `Create()` 必须**大端**写（最高 5 bit 在最左）；写成小端会让时间序倒置、`IsValid` 认不出自己的 Id。
- 不做向后兼容：旧格式只当普通字符串键读，不解析、不重命名、不写迁移器、不留别名。

## 2. 原子写

`Core/AtomicFile`：建目录 → 写 `.tmp` → 整体替换 → 失败删 tmp。数据根落盘都用它，别再手写这三行。

配置文件：`ConfigBundle.WriteJson` 一处；坏文件按域备份为 `.bad-<时间戳>`（每域只留 3 份）。
备份导入的旧数据按次归组存到 `backups/import/<时间戳-短id>/`（只留最近 3 组，详见第 5 节）。

`state/` 下的运行期状态：`values.json` / `run-history.jsonl` / `trigger-history.jsonl` / `action-params.json` /
`job-state.json` / `worker.token` 等。`job-state.json`（值守重启次数 / 最近结束原因，最多 20 条）只是展示与诊断，
读坏按空表、写失败只记日志，不影响运行；它随 `state/` 一起进备份，但程序启动时不会据此恢复值守。
`worker.token` 是本机进程链路的令牌：导出时跳过、不进任何备份；导入 `state/` 时保留当前数据根里的现有令牌（目标没有就删掉备份带的那份）。

## 3. 动作目录

`Core/Storage/ActionStore`：`actions/<id>/action.json` + `files/` + `history/`。

- **`actions/` 目录存在（含空）就是权威**：删光动作不会被示例或旧清单复活。
- 写入口 `ActionStore.WriteIfChanged`：读到旧内容 → 相同直接返回 → 不同先 `CaptureBeforeChange` 再写。
- 自动快照只在 `ActionHistory`：`history/<yyyyMMdd-HHmmss-fff>-<内容哈希8>.json`，时间排序、哈希去重、
  只存 `action.json`（不复制 `files/`），保留 10 份；失败只记 warn，不挡保存。
- 删除走 `ActionRemoval`，顺序固定：内存清单 → 快捷键绑定 + 面板槽位 → 动作目录（含 `files/`）→
  宏 / 悬浮项 / 触发引用回收。
- 启动时 `ActionRemoval.RepairReferences` 按磁盘动作目录清悬空引用（在动作库 / 面板加载之前跑）。
- 复制走 `ActionDuplicator`：新 Id + 命名 `CopyNaming` + `CopyFilesFrom`（内容相同走硬链接）。
- 写目标文件前先删旧名字：硬链接会连带改掉另一个动作的模板图。

## 4. 资源

| 位置 | 内容 | 回收 |
| --- | --- | --- |
| `actions/<id>/files/` | 动作独占的模板图（编辑期框选 / 选图 / 粘贴的都在这里）、脚本、数据、生成 DLL | 随动作删除 / 备份 |
| `subactions/<id>/files/` | 公共子动作独占的素材（完整组件） | 随子动作删除 / 完整备份 |
| `resources/` | 用户自己放的脚本 / 程序 / 素材（`${__resources}` 指向这里） | **归用户**：启动时只建目录并放一份 `README.txt`，除此之外不写、不建子目录、不清理；随备份项「配置与动作」导出 |
| `icons/` | 自定义动作图标库：SVG / PNG / ICO 规范化为 ≤256×256 透明 PNG，`<slug>-<sha16>.png`，动作里只存 `custom:<sha16>`（`Core/Storage/IconStore.cs`） | **归用户**：不自动回收、`OrphanFiles` 不动；选择器里主动删除时先扫动作 / 子动作引用（被引用阻止并提示数量），未引用移 `trash/<时间戳>/icons/`；随备份项「配置与动作」导出，`.ltact` / `.ltag` 随动作或动作组携带被引用图标 |
| `cache/images/` | 程序生成的临时图（剪贴板读图、MCP 试截、无资源根兜底） | 按写入时间保留 7 天（启动 / 空闲开跑时清），不进备份 |
| `cache/screenshots/` | 「截图」步骤运行期输出 | 下次运行 / 启动清空 |
| `cache/record/<会话>/` | 一次录屏的分片、两路 WAV、收尾中间产物 | 录完 / 取消即删；崩溃残片启动时恢复进采集历史；过期（24h）会话开录前清掉 |
| `cache/render/` | 裁剪 / 转格式 / 合并的临时产物 | 导出完成后由调用方搬走；不参与录制恢复，开录也不清 |
| `cache/clipboard/` | 「复制图片文件到剪贴板」的临时文件（没勾自动保存时） | 每次写入前清理 24 小时前 / 超过 200 份的旧文件 |
| `cache/apps.json` | 「选择应用 / 程序」的应用目录（名称 / 目标 / 来源） | 选择器自己维护：超过 24 小时或为空时后台重扫；可整体删除，下次重扫 |
| `browser/` | 扩展副本 / Native Host manifest / 发现文件 / 网页临时产物 | 可整体删除，安装器 / 扩展重连时重建；不进备份 |

- 运行时资源根：正式运行传 `ActionStore.ResourceRootFor(id)`（= 该动作 `files/`）；草稿传
  `staging/<id>/files`；公共子动作进入自己的 `subactions/<id>/files/` 并在返回时恢复调用方。
  图片可写 `files/x.png` 或裸文件名，文件类单元可用内置变量 `__files` 拼绝对路径。
- **编辑期产图落动作内**：框选 / 选图 / 粘贴（含 Win+V）都写进该动作的 `files/`，引用写
  `files/…`，由 `ImageLibrary.SaveActionImage` / `ImportActionImage` 落盘。编辑器用
  `ActionStore.EditorResourceRootFor(id)`（`files/` 还没建也给路径，第一次写图时创建），
  运行期仍走 `ResourceRootFor`（没有 `files/` 时为 null）：常规运行（面板 / 热键 / 托盘 /
  触发 / 值守）的 job 不必自带资源根，执行前由 `RunJob.ResolveResourceRoot` 按动作 Id 统一补。
  新建动作在打开编辑器时就分配 Id，所以第一张图也进得了动作目录；「不保存」关闭会删掉本次新建的
  `files/`，崩溃残留由 `ActionStore.SweepEmptyActionDirs` 在启动时 / 每天维护时移进 `trash/`。
- `files/` 平时是懒创建（没有素材就不留空目录）；会往动作里写产物的单元（如 `script.assembly`
  生成的 DLL）在 `files/` 还没建时用 `ActionStore.EnsureResourceRootFor` 按需建出来，
  不会因为目录缺失就把产物落到 `cache/`。普通读取仍用 `ResourceRootFor`（没有 `files/` 就按
  用户资源目录 / 数据根解析）。
- **用户资源目录只读**：`resources/` 里的一切归用户；启动时只建目录并放一份 `README.txt`，
  除此之外不建子目录、不写文件、不清理。步骤里用内置变量 `${__resources}` 拼绝对路径；
  编辑器「引用资源目录…」只写模板、不复制。想跨动作共用素材就放这里，想跟随动作走就用 `files/`。
- 引用从动作体（`ActionDto.Program`，含动作内子动作）里扫（`ProgramWalker`）；
  参数**声明为图片**（`InputSpec.Editor = InputEditor.image`，如模板图 `image`、贴图 / 图片信息 `path`）
  就自动参与回收，新增这类参数不必再改 `OrphanFiles`（键鼠回放数据内联在步骤里，不参与回收）。
- 动作目录里的孤儿图由 `OrphanFiles.Collect` 移进 `trash/<时间戳>/orphans/<id>/`（只搬不删）；
  出现 `${变量}` / `{"var":…}` 动态引用的动作整个跳过。启动时全量扫一次；长驻期间每天最多一次，
  只动 24 小时前就没再改过的图（编辑 / AI 采纳 / 运行期刚放进去的先留着），动作编辑器打开时顺延。
- `trash/` 保留 30 天（`ActionStore.PruneTrash`）：启动清一次，长驻期间数据根维护每天再清一次。
- 设置 →「回收站」页（`Views/Controls/TrashView`）列出回收站里的全部东西：删除的动作、操作指南、
  动作空壳（没有 `action.json`）、动作目录的孤儿图、速记附件夹 / 多余图片、选择器里主动删除的自定义图标
  （`trash/<时间戳>/icons/`），以及认不出归属的杂项。
  顶部胶囊按种类筛选（计数跟着列表走），搜索框按名字 / Id / 批次 / 种类分词匹配（多个词要同时命中）。
  列表由宿主直接读盘（`Core/Storage/TrashStore.List`）；恢复 / 彻底删除 / 清空经
  `trash.restore` / `trash.delete` / `trash.empty` 交给执行器——恢复动作后它必须立刻重读内存清单，
  否则下一次 `action.saveAll` 会把刚恢复的目录又当成「清单外」搬回 trash。
- 恢复只给动作和操作指南（移回 `actions/<id>` / `guides/<id>`，目标已存在就拒绝）。空壳 / 孤儿图 /
  速记附件 / 自定义图标只显示 + 彻底删除：空壳没有 `action.json`；孤儿图放回去还是没人引用；速记单张图没有归属信息；
  自定义图标放回去也没有动作引用它。
  动作恢复后快捷键 / 面板 / 触发绑定不会回来，要重新设置。清空 = 删掉所有批次，保留 `trash/` 根目录。
- 每日维护（`Core/Storage/Housekeeping`）的时间记在 `state/housekeeping.txt`：执行器启动跑一次并记时；
  宿主里的 `HousekeepingService` 从 24 小时后开始，每小时检查一次是否到期。

## 5. 备份

完整备份 `.ltbak` 由 `Core/Backup/BackupCatalog.cs` 的 **9 个自包含项目录**驱动（唯一真源）：导出内容、体积估算、manifest 项与导入校验共用同一份映射；每项映射到数据根下互不重叠的文件 / 目录，单独导出到空数据根或已有数据根都能独立工作：

| 项 id | 导出页标签 | 内容 | 默认勾选 |
| --- | --- | --- | --- |
| `core` | 配置与动作 | `configs/` 的 `ui` / `hotkeys` / `panel` / `triggers` / `actiongroups`；目录 `actions/`（含 `files/`、`history/`）、`subactions/`、`icons/`、`resources/`、`staging/` | 是 |
| `settings` | 全局设置 | `configs/` 的 `settings` / `floating` / `macros` | 是 |
| `guides` | 操作指南 | `guides/`（`guide.json` + `images/` + 派生 `guide.md/html`） | 否 |
| `state` | 跨动作状态 | `state/` 除 `worker.token` 外全部 | 是 |
| `notes` | 速记 | `速记/`（Markdown + `<笔记名>.files/` 附件） | 是 |
| `ai` | AI 接入偏好 | 仅 `ai/mcp.json`，只写 `enabled / port / allowRealRun` | 是 |
| `api` | 本地接口偏好 | 仅 `api/api.json`，只写 `enabled / port / allowExec` | 是 |
| `captures` | 采集历史 | `captures/`（`catalog.json` + `assets/` + `thumbnails/` + `records/` + `displays/` + `cursor/`） | 否 |
| `pins` | 贴图历史 | `pins/`（`pins.json` + `assets/` + `thumbnails/`） | 否 |

- **自包含边界**：`core` 合并了配置↔动作之间的结构性引用闭环——热键 / 面板 / 触发 / 动作组 / 托盘里的动作 Id、动作 / 子动作 / 草稿之间的全局子动作、`custom:<sha16>` 自定义图标与 `${__resources}` 资源目录；其它各项只引用自身目录内的文件（指南图片、采集资产、贴图图片、速记附件）。动作步骤里写字面量外部路径或动态变量访问其它目录属于用户运行时行为，**不算**备份项之间的结构依赖（缺内容时按运行时缺文件 / 空结果处理）。
- **导出页**（设置 → 备份与恢复）：按目录分三组动态生成 9 个复选框（配置与动作 / 内容与状态 / 历史记录），每项显示预计大小与文件数或「本机暂无数据」，底部显示合计并能按勾选联动；提供「全选」「全不选」「恢复默认」；每次进入页面恢复默认勾选（不持久化）。未勾选不写入备份；「全不选」时导出按钮禁用并提示；预计超过 50MB 仍需确认；导出后若有缺失资产警告会提示列表。说明写明令牌 / 日志 / 缓存 / 回收站 / AI 知识包与审计不进备份。
- `Estimate(selection)` 同时供界面与体积确认：返回每项 `Exists / SizeBytes / FileCount / Warnings` 与总大小 / 文件数 / 警告；`Export(dest, selection)` 取代旧 bool 重载并返回导出警告列表；无有效项（全未选或所选项目本机都无数据）抛「没有可导出的内容：所选项目在本机都没有数据或未选择任何项」。
- `ltools.backup` 模块的 `export` 操作走同一份 `BackupService.Export`：入参 `items` 为逗号分隔备份项 id，留空 = 默认 6 项（`core, settings, state, notes, ai, api`），未知 id 抛 `precondition`。数据根下 `backups/` 是它没指定目标时的默认导出目录（`LTools-backup-<时间戳>.ltbak`），**不进备份**、可整个删；`backups/import/` 是完整备份导入的统一备份根（见下），同样不进任何 `.ltbak`。
- **manifest v2**：`formatVersion = 2`，`items: [{ id, version }]` 只列实际写入包内的有效项（当前每项 `version = 1`；目录项存在但为空合法——manifest 列出、zip 无文件条目，导入时替换为空目录）；不再有 `includes`。`formatVersion = 1` 的旧包明确拒绝（「备份格式版本过旧（v1 无选择清单，当前仅支持 v2），请用新版 LTools 重新导出备份」）；更高版本提示升级；未知项、重复项、空 `items`、缺失 / 非数组 `items`、不支持的项版本、zip 含清单未声明条目（除 `manifest.json`）都拒绝并给中文原因。`.ltact` / `.ltag` 仍用各自独立的 manifest。
- **导出侧校验**：`core` 要求 5 个配置域文件齐全可读且 `AppConfig.LoadStrict` 通过；动作 / 子动作 / 草稿引用的全局子动作必须在 `subactions/` 或动作内联子动作里，`custom:<sha16>` 图标必须在 `icons/`；`hotkeys.json` 绑定、`panel.json` 分组、`triggers.json` 规则的动作引用允许内置功能（与 `BindingRef.IsLive` 同口径）；`actiongroups.json` 成员与 `ui.json` 托盘菜单（`kind=action`）只认 `actions/` 中的动作 Id（内置功能在托盘用 `kind=feature`）；`RecentActionIds` 只是历史不强制。`settings` 的 3 个域文件可解析；`ai / api` 偏好可解析；`guides / captures / pins` 索引可解析且引用路径不得越界（否则拒绝）。索引里引用的图片 / 录屏等资产缺失只记为 **Warnings**：导出跳过缺失资产文件，估算 / 导出返回 / 导入预览与结果都提示，不阻断；`GuideStore / CaptureCatalog / PinStore` 在资产缺失时安全返回空图或跳过，不崩溃。导入侧对每个声明项只用包内暂存目录做同样校验。
- **永不进包**：`cache/` `logs/` `trash/` `browser/`（扩展副本 / Native Host manifest / 发现文件 / 临时产物）、`share/`（运行期共享清单 / 文件 / 收件箱）、`ui-host/`、`ocr-models/`、`backups/`、`app/`（程序目录，发布态在数据根下）与根部入口启动器 `LTools.exe`；`ai/` 只导出偏好，令牌、`lastError`、知识包 `knowledge/`、审计 `audit.log`、调试日志 `mcp-debug.log` 不进包；`api/` 只导出偏好，令牌、`lastError`、审计 `audit.jsonl` 不进包；`state/worker.token`、根级应急暂停标记 `disable-auto-trigger.txt` 与现场备份 `.bak-*` / `.bad-*` / `.import-*` / 写了一半的 `.tmp` 也跳过。`api/api.json` 落盘后经 `ApiAcl` 收紧到「当前用户 + Administrators」；**令牌 / 审计永远不进备份、不进动作导出**（令牌进备份等于交出管理员动作执行权）。
- **导入（`Import`）**：只替换包内声明的项，未声明项完全不进替换列表、本机原样保留（目录项整目录替换：`core` 固定替换 `actions/subactions/icons/resources/staging` 五个子目录；`guides/state/notes/captures/pins` 各自一对一替换）。`configs/` 按域文件**部分合并**：包内声明的域文件替换，本机未声明的域文件字节原样保留（例如只导入 `settings` 不动本机 `ui/hotkeys/panel/triggers/actiongroups`，只导入 `core` 不动本机 `settings/floating/macros`）；旧 `configs/` 整目录移入导入备份组并参与回滚。`state/` 保留本机 `worker.token`；`ai/api` 偏好字段来自备份，令牌优先保留本机现値（缺失或读坏则生成新令牌），本机知识包 / 审计 / 调试日志原样带进新目录，换入后重新 `ApiAcl.Protect`。所有新内容先复制到目标同卷的 `<目标>.import-<时间戳>-<id>` 并校验（目录树与文件长度；声明配置与保留配置按字节核对），再逐个把旧目录移入同卷 `backups/import/<时间戳-短id>/<域文件夹>/`（一次导入的旧目录同组，如 `configs/` / `ai/` / `api/` / `actions/` / `速记/`）后原子换入；任一步失败按反序回滚、删空组并清理 `.import-*`；换入后用 `AppConfig.LoadStrict` 复验配置（缺失未声明域按 seed 读，不报错）。成功后清掉 `.import-*`，组内写 `info.json`（来源文件名），`backups/import/` 只保留最近 3 组、其余自动清理。旧版本散落在数据根的同级 `<域>.bak-*` 目录不在迁移范围内，**保留不自动删除**，确认无用后可手动清理。
- 导入备份管理：设置 →「备份与恢复」的「导入备份」区域经 `BackupService.ListImportBackups` 列出
  `backups/import/` 下的组（时间 / 来源 / 包含域 / 大小 / 文件数），支持「打开备份位置」、行内「打开 / 删除」与「清空全部导入备份」。
  删除先弹危险确认，只接受 `backups/import/` 下的直接普通子目录（拒绝路径穿越 / 越界 / 链接），被占用或权限失败给提示不崩溃；
  路径解析与删除逻辑统一在 `BackupService.TryResolveImportBackupPath / DeleteImportBackup / DeleteAllImportBackups`。
- 导入后刷新：设置窗走 `ConfigStore.Reload()` 重读八域并把 `settings.json` 的 `Share` 段同步给 `ShareServer`（归一后不同才 `Apply`），
  刷新面板 / 速记 / 贴图 / 指南等页面并通知已打开的贴图与采集历史窗口重读（速记窗口同步置顶 / 上次分类）；
  `DataHost.RefreshRuntime("settings.json")` 与宿主收到配置重读事件时也同步共享设置。
  宿主发 `config.changed`（Reason=`reload`），执行器 `ConfigStore.ReloadRuntime("reload")` 按整份重读（面板、日志配置、运行期缓存），
  作废 `state/` 的进程内缓存（参数记忆 / 跨动作状态 / 运行与触发历史 / 贴图前后序），并后台重启 MCP 与本地接口服务按新开关 / 端口监听，
  不会把旧默认写回磁盘；`state/` 缓存也在 `BackupService.Import` 成功时立即作废。
- 导出先写 `.part-*` 再替换，失败不留半个 zip。
- 格式标识：完整备份 `.ltbak`（`ltools-backup`，`formatVersion = 2`）；单动作 `.ltact`（`ltools-action`）= `manifest.json` + `action.json` + `files/` +
  可选 `subactions/<key>/subaction.json + files/` + 可选 `icons/<slug>-<sha16>.png`。
  单动作包 v2 起带 `dependencies`，导出时收集 `sub.run` / `tickAction` / `ui.xaml` 的 `sub:` 闭包；
  v3 起带自定义图标 `icons/`（导出时附上动作 / 动作内子动作 / 依赖引用的 `custom:<sha16>` 对应 PNG；导入时全局 `icons/`
  没有同 hash 文件才复制进去，有则复用，`Icon` 字符串原样保留；包内与本机都缺文件时预检 `MissingCustomIcons` 提示，
  导入后动作图标回退 `app`）。当前只接受 v3，v1 / v2 按「不做向后兼容」拒绝。
  动态引用（变量）拒绝导出。导入按「与 id 无关」的导入哈希（`SubActionStore.ImportHash`：引用递归
  代入、成环处固定标记）复用或新建依赖，依赖环重复导入也能复用；建立 oldId → newId 映射后改写引用，
  失败回滚本次新建的子动作。单动作包用 `InspectAction` 预检、`ImportAction` 换新 Id + 避重名导入；
  完整备份的 `Inspect` 会拒绝 `.ltact`。
- 动作组包 `.ltag`（`ltools-action-group`，`formatVersion = 1`）= `manifest.json` + `group.json` +
  `actions/<key>/action.json + files/`（成员与 `run.start` 依赖动作）+ 可选 `subactions/<key>/subaction.json + files/` +
  可选 `icons/<slug>-<sha16>.png`。导出不含热键 / 自动触发 / 悬浮 / 托盘 / 面板 / 宏 / AI / 本地接口 / 令牌 /
  审计 / `state/` / 回收站，`resources/` 不随包；`InspectAction` / `InspectActionGroup` / 完整备份 `Inspect`
  按格式标识明确拒绝三种包互混。导入按 `ImportHash` 复用或新建公共子动作、按 hash 安装或复用图标，
  动作组与动作一律新 Id、同名加「副本」、`run.start` 依赖一并导入并重映射到新 Id，写组失败整体回滚
  （新动作 / 子动作 / 图标 / 内存 / 配置）、已保存动作进回收站；详见 [action-groups.md](action-groups.md)。
- 新增要备份的目录：在 `Core/Backup/BackupCatalog.cs` 的 `Items` 表加映射（并同步 `BackupService` 的导出/导入分支），别散写判断。

## 6. 子动作

`subactions/<id>.json` + `subactions/<id>/files/`，一个子动作一个定义文件；写 `.tmp` 再替换，
坏文件改名 `*.json.bad-<时间戳>`（留 3 份）。素材用临时目录整体换入，失败恢复旧目录。
`SubActionStore.Load` 是唯一解析入口；本类之外改了目录要 `Invalidate()`。
`Revision(id)` 算「定义 + files/」的内容哈希；覆盖采纳用它做 CAS。导入去重用
`ImportHash`（跟进依赖、与 id 无关），别拿 `Revision` 去重。
落盘归宿主（`SubActionBridge`），读各读各的。

动作内子动作不在这里：它们存在 `actions/<id>/action.json` 的 `subActions[]` 里，
随动作目录备份 / 分享 / 删除，不产生孤儿文件。

## 7. 配置

见 [architecture.md](architecture.md) 第 6 节：八域、按 store 写、宿主是物理写者、`config.changed` 通知。
动作组域（`configs/actiongroups.json`）的模型、规则与界面见 [action-groups.md](action-groups.md)。

## 8. 硬约束

- 新增数据目录：`AppPaths` 加属性、`.gitignore` 加带前导斜杠的一行、备份映射按需加到 `BackupCatalog`。
- 别在 `Config/` 源码目录旁边建单数 `config/`（Windows 大小写不敏感，会撞源码目录）。
- 回收站的列表 / 恢复 / 删除只经 `TrashStore`（批次 + 相对路径定位，校验是否仍在 `trash/` 下）；
  别在 UI 里直接拼 `trash/` 路径，也别把绝对路径交给链路。
- 导入备份的列表 / 删除只经 `BackupService`（校验名字仍在 `backups/import/` 下且是普通目录）；
  别在 UI 里直接拼 `backups/import/` 路径或递归删目录。
- 改 `IdFactory` / `HotkeyFile.Normalize` 前跑 `--selftest` 与相关冒烟。
