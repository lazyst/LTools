# 动作组

一句话：**动作组是动作库上的用户自管分类：一个有顺序、不嵌套的动作 Id 列表。**
它只保存引用，不拥有动作本体；同一动作可以属于多个动作组；通过显式操作把引用快照写进面板场景 / 分组。

术语以 `CONTEXT.md` 为准：动作组 / 面板分组 / 解散动作组 / 删除动作组 / 添加到场景 / 合并到场景分组 /
导出动作组 / 导入动作组。

## 1. 数据与规则

- 配置域：`configs/actiongroups.json`（第 8 个配置域，`ConfigDomain.actiongroups = 1 << 8`）。
  `ConfigBundle` 负责路径 / `DomainFiles` / 读 / 写 / 规范化；`ActionGroupStore`（`Config/DomainStores.cs`）是唯一写入口，
  走 `ConfigIO.ModifyDomain` 与其它域共用锁与原子写。`AppConfig.ActionGroups` 提供聚合视图。
- 磁盘模型（`Config/ActionGroupConfig.cs`）：
  `ActionGroupFile { SchemaVersion, Groups[] }`；
  `ActionGroupDto { Id, Name, Description, ActionIds, CreatedAt, UpdatedAt }`。
- 规则（`Features/ActionGroups/ActionGroupRules.cs`，纯逻辑，不读写磁盘 / 不碰 WPF）：
  - `Name` trim 后 1–60 字，纯空白拒绝（`动作组名称不能为空。`），同文件内忽略大小写唯一
    （`已有同名动作组。`）；超长给 `动作组名称不能超过 60 个字。`。
  - `Description` trim 后 ≤500 字，可选。
  - `ActionIds` 只存活动作 Id，有序去重（保留首次出现位置）。
  - 空组允许存在；v1 没有图标字段；不支持嵌套。
  - 载入 / 保存时 `Normalize` 补齐 Id、名称去重（`X 2` / `X 3`）、说明截断、成员去重；空组保留。
  - 重名 / 复制名称用 `CopyNaming.Unique`（`X 副本` / `X 副本 2`）；新建默认名 `新建动作组`。
- 无内存镜像：读始终走 `ActionGroupStore.Read`，不维护第二份静态缓存；写后 `ConfigStore.NotifyChanged()`
  会让引用索引与已建设置页失效重读。
- **MCP 配置补丁不开放动作组域**：`ltools_config_get / ltools_config_patch` 的 `domain` 不包含 `actiongroups`（见 `docs/ai.md`）。
- 旧数据根没有 `actiongroups.json` 时读为空列表（新域，不做迁移器）；完整备份 v2 的 `core` 项声明包含
  `configs/actiongroups.json`，缺文件会在预检按「配置与动作」项不完整拒绝并列出文件名；成员里的动作 Id 在导出 / 导入校验时必须存在于 `actions/`。

### 写操作（`Features/ActionGroups/ActionGroupOps.cs`）

`Load` / `Create` / `Rename` / `SetDescription` / `AddActions` / `RemoveActions` / `MoveMember` / `MoveGroup` /
`Copy` / `Dissolve` / `BuildDeletePlan` / `DeleteGroupAndActions` / `AddToScene` / `MergeIntoPanelGroup`。
- 只有真正改变数据时才写盘；无变化（同名改名、说明未变、空操作）不触发写入。
- 新增 / 删除成员保留勾选顺序；排序落盘立即生效；`Copy` 生成新 ULID 并避重名。
- 解散：只删动作组，动作本体与其它引用不动。
- 删除动作组：先算影响清单（`BuildDeletePlan`：组内实际存在的动作、面板位置、其它动作组、热键 / 自动触发 /
  托盘 / 悬浮引用计数、缺失动作数），确认后**先删组**，再对每个动作走既有 `ActionWrites.Delete`（进回收站、
  级联清引用）。部分失败只汇总原因，不回滚已删除项。
- 引用安全：`Core/Storage/ActionRemoval.cs` 在单删 / 批量删时清掉所有动作组里的该动作 Id，并在删除确认文案写出
  动作组引用与清理说明；启动修复 `RepairReferences` 清掉指向不存在动作的成员（空组保留）。
- 引用位置：`ActionReferenceIndex` 增加动作组来源，选项 / 映射 / `DescribeAll` 统一显示 `动作组 · 组名`。

## 2. 设置 → 动作 → 动作组（P2）

导航：`Core/SettingsNav.cs` 的「动作」组顺序为 `动作管理 / 动作组 / 子动作库 / 暂存区`，页 tag `actiongroups`；
`ConfigHelper` 的 `Host_ActionGroups` / `Page_ActionGroups` / 搜索索引已接入。

页面 `Views/Controls/ActionGroupView.xaml(.cs)` 是主从布局：

- 左列：搜索框（名称 / 说明 / 动作名，150ms 防抖）、计数、动作组列表、空状态 / 无匹配提示。
  行显示名称与成员数，支持拖动排序（`ActionGroupDragSort`，Esc 取消）。
- 右列：组名（双击或按钮改名）、说明（失焦或 Ctrl+Enter 保存）、成员计数与多选提示、工具条
  「添加动作… / 移除所选（N）/ 添加到场景… / 合并到场景分组 ▾ / 导出动作组… / 更多」。
  顶部右侧有「导入动作组… / + 新建动作组」；空状态也有「导入动作组… / + 新建动作组」。
- 新建 / 重命名走共用 `InputDialog`：`ActionGroupRules.ValidateName` 在弹窗内校验；错误显示在输入框下方，
  继续编辑会清除错误，输入框保持焦点；**取消按钮、Esc、标题栏右上角 × 都能关闭弹窗且不写盘**
  （`InputDialog` 的取消 / Esc / 关闭统一走 `Close()`）。
- 添加动作走 `ActionPoolPicker.ShowMany` 多选：按勾选顺序返回 Id；已在本组的行动作标注「已在本组」且不可重复勾选。
- 成员列表支持 Ctrl / Shift 多选、拖动排序、行右键移除；「移除所选」只移引用，不删动作。
- 更多菜单（`BuildGroupMenu`）：重命名动作组 / 复制动作组 / 添加到场景… / 合并到场景分组 /
  导出动作组… / 「解散动作组（保留动作）」/「删除动作组（连同组内动作）」（后两项用危险菜单样式与红字确认按钮）。
  解散与删除确认分别由 `ActionGroupText.DissolveMessage` / `DeleteConfirmMessage` 生成文案。
- 整页接受 `.ltag` 拖放直接导入动作组（`PanelActionOps.IsActionGroupDrop` / `TryGetDroppedActionGroups`）；
  `.ltact` 或普通文件不抢。导入成功后自动选中最先导入的新组并刷新。
- 窄窗：顶部与详情区用 `WrapPanel` 收纳工具条，480 宽下列表、详情与场景按钮仍可见可点。
- 状态行统一反馈新建 / 改名 / 说明保存 / 移除 / 排序 / 复制 / 解散 / 删除 / 添加合并结果；失败用红字。

## 3. 面板与场景联动（P3）

全部是**引用快照**：操作完成后动作组保持不变，面板与动作组互不影响。

- 管理页「添加到场景…」：`Views/ActionGroupAddToSceneDialog` 列出当前场景目标（全局场景 / 上下文场景 / 通用），
  选择后实时预览（`ActionGroupRules.PreviewAddToScene`）：场景无同名分组 → 末尾新建同名分组；已有同名分组 →
  并入末尾并去重；全重复 / 空组禁用确定并提示。确定后写盘刷新并给状态行文案。
- 管理页「合并到场景分组 ▾」：`ActionGroupTargetMenu.AppendMergeIntoPanelGroups` 按区域标题列出目标面板分组
  （`场景路径 · 分组名`，排除不存在的目标），点击立即把成员引用追加到目标分组末尾（去重），不弹确认。
- 超级面板：
  - 分组标题 / 分组内空白处右键：「从动作组添加 ▸」→ 动作组 `名称（N）`，点击经 `InvokeAfterMenuClosed`
    并入该分组末尾（`ActionGroupTargetMenu.AppendPickForThisGroup`）。
  - 场景标签右键（`BuildGlobalSceneMenu` / `BuildContextSceneMenu`）：「添加动作组到场景 ▸」/ 通用
    「添加动作组到通用 ▸」→ `ActionGroupTargetMenu.AppendAddToScene`，点击调用 `ActionGroupOps.AddToScene`。
  - 执行后 `RebuildAll()` 刷新面板并弹 `ToastService` 提示（标题「动作组」）。
- 设置 → 面板管理分组卡片右键：「从动作组添加 ▸」，点击入队到 UI 调度后执行并刷新页面与超级面板。
- 无动作组时这些子菜单整项隐藏；空组 / 全重复 / 成功并入都有统一文案（`Features/ActionGroups/ActionGroupText.cs`）。
- 面板侧菜单入口共用 `Views/Controls/ActionGroupTargetMenu.cs`，不在两个视图各拼一份。

## 4. 动作组包 `.ltag` 导出 / 导入（P4）

核心在 `Core/BackupService.ActionGroups.cs`（`BackupService` 的部分类），复用 `.ltbak` / `.ltact` 的
`Manifest` / `WriteZip` / 公共子动作收集 / `ImportHash` / 图标收集与安装 / `run.start` 依赖解析 /
暂存解包与回滚 helper；`.ltact` v3 行为不变。

### 包格式

- 自包含 zip，`manifest.json` 的 `format = "ltools-action-group"`、`formatVersion = 1`（只接受 v1，
  过新提示更新 LTools、过旧提示重新导出）。
- 结构：
  - `manifest.json`：格式标识 / 版本 / 应用版本 / 创建时间 / `includes` / `groupName` /
    `actions[]`（`key`、`role = "member" | "dependency"`、旧动作 Id、名称等）；
  - `group.json`：`name` / `description` / 有序成员 `actions`（动作 key 列表）；
  - `actions/<key>/action.json` + `actions/<key>/files/`：成员动作与 `run.start` 引用的组外依赖动作；
  - `subactions/<key>/subaction.json` + `files/`：公共子动作依赖闭包（递归收集）；
  - `icons/<slug>-<sha16>.png`：动作 / 子动作引用的自定义图标。
- `run.start` 的组外目标动作以 `role = "dependency"` 进包、不进动作组成员；导出时把指向组内动作的标题 /
  Id 寻址归一成旧动作 Id，导入时再按包内旧 Id / 唯一标题映射到新 Id 写回步骤。
- 不打包：热键、自动触发、悬浮、托盘、面板、宏、AI / 本地接口配置、令牌、审计、`state/`、回收站；
  `resources/` 归用户、不随包带走，导出确认与导入预览都会提示相关动作。
- 格式互斥：`InspectAction`（`.ltact`）、`InspectActionGroup`（`.ltag`）与完整备份 `Inspect`（`.ltbak`）
  都按 `format` 标识明确拒绝别的包并给中文原因（说明是单个动作包 / 动作组包 / 完整备份以及应去哪里导入）。
- 坏包 / 缺 `manifest.json` / 缺 `group.json` / 缺动作文件 / 缺公共子动作 / 非法角色 / 缺动态引用等
  均给明确中文错误；不做向后兼容。

### 导出

- 入口：管理页工具条「导出动作组…」与动作组右键菜单「导出动作组…」。
- 预检 `BackupService.InspectActionGroupExport` → `ActionGroupExportPlan`：
  - 空组拒绝并给精确文案 `动作组为空，没有可导出的动作。`；
  - `run.start` 变量目标 / 缺失依赖拒绝导出并说明步骤；
  - 统计成员 / 依赖动作、公共子动作、图标、文件数与体积、引用 `resources/` 或绝对路径的动作。
- 确认文案 `ActionGroupText.DescribeExportConfirm`：包内容摘要、信任提醒
  （动作 / 脚本 / 资源可能含口令或外部路径）、资源引用与大包提示。
- `SaveFileDialog` 默认文件名为安全化的组名 + `.ltag`。
- 后台线程写临时 `.part-*` 再原子替换目标；成功 / 失败更新状态行与 Toast（失败 Toast 带「打开数据目录」）。

### 导入

- 入口：
  - 管理页顶部 / 空状态「导入动作组…」多选 `.ltag`；
  - 把 `.ltag` 拖到动作组管理页；
  - 把 `.ltag` 拖到超级面板或设置 → 面板管理：`PanelDrop.Build` 把它归入
    `Result.ActionGroupImports`（不建成「打开文件」动作、不参与已有动作去重），入口直接导入动作组库并 Toast，
    **不自动挂进任何场景 / 分组**。
- 预检 `ActionGroupImportService.Inspect` → `BackupService.InspectActionGroup` →
  `ActionGroupImportPreview`：原组名 / 同名将命名副本、说明、成员与依赖动作、公共子动作复用情况、
  图标、文件数与大小、各动作私有 `files/` 里的可执行文件警告、缺失自定义图标与资源引用警告、信任提示；
  文案统一由 `ActionGroupText.DescribeImportPreview` 生成。
- 预览确认框 `Views/ActionGroupImportDialog`（`DialogShell` 风格，`PreviewText` / `OkButton` / `CancelButton`）：
  取消不写盘并清掉预检暂存目录；确认后才导入。
- 冲突策略：
  - 动作组与每个动作一律新 ULID；同名组用 `CopyNaming.Unique` 生成 `X 副本` / `X 副本 2`，不覆盖本机；
  - 同名动作同样加「副本」，原有动作名保持不变；
  - 公共子动作按 `ImportHash` 内容哈希：已有同内容复用，否则新建并重映射引用；
  - 自定义图标按 hash 复用 / 安装并保留 `custom:<sha16>`；
  - `run.start` 依赖动作一并新建、重映射到新 Id，依赖动作本身不进动作组。
- 原子性与批量：文件逐个独立预检 / 导入，一个坏包不阻塞其它文件；结束时汇总成功与失败（文件名 + 中文原因）。
  写动作组配置失败时回滚本次新建的动作（已保存的进回收站）、公共子动作、图标、动作库内存与配置，
  提示含 `导入失败，已回滚本次新建的动作。`。
- 写权边界：宿主中的动作组管理页只在本地做预检 / 预览；确认后经 `ActionGroupImportService` →
  `ActionEditBridge.ImportGroup`（120 秒超时）→ 执行器 `ActionEditHost.ImportGroup` →
  `BackupService.ImportActionGroup`（链路方法 `action.importGroup`），成功后执行器推 `actions.changed`，
  回复带 `ActionGroupImportResult`（新组 Id、成员 / 依赖 / 全部新动作 Id、新建子动作 Id）；
  宿主按 `ActionIds` 从磁盘登记到只读 `ActionRegistry`。动作组配置写走 `ActionGroupStore`，
  不在宿主直接写 `ActionLibrary` / `actions/`。执行器 / 冒烟 / 自测直接走 `BackupService.ImportActionGroup`。
- 结果 `ActionGroupImportResult` 供管理页选中新组、状态行 `DescribeImportResult` 与面板 Toast
  `DescribeDraggedImport` 使用；文案统一在 `Features/ActionGroups/ActionGroupText.cs`。

## 5. 测试

- 纯逻辑自测：`LTools.exe --selftest --filter actionGroups`（`Core/SelfTest/Suites/ActionGroupSuite.cs`，11 个用例）
  覆盖规范化 / 名称 / 复制、追加去重、预览与执行、合并 / 解散、删除规划与执行、启动修复 / 引用索引、配置读写与备份域，
  以及 `.ltag` 包结构 / 排除敏感项 / 格式互斥与坏包拒绝 / 动态引用拒绝 / 导出导入往返（新 Id、副本名、files、
  子动作复用、图标、`run.start` 重映射）/ 同名副本 / 缺图标提示 / 失败整体回滚 / 批量汇总。
  相关更新：`BackupSuite`（9 项备份目录 v2 夹具、core 引用闭环、缺声明文件 / v1 拒绝、`.ltag` 互斥与 partial config 合并）、
  `PanelDropSuite`（`.ltag` 归动作组导入）、`LinkSuite`（`action.importGroup` 写命令与答复往返）、`SettingsNavSuite`。
- 真窗口冒烟：`tests/ActionGroupSmoke`（84 项）覆盖管理页全流程、重名校验取消 / 改名 / 清空 / 右上角 × / Esc、
  拖动排序、复制、搜索、解散、删除影响清单、添加场景 / 合并 / 空组 / 全重复、导出 / 导入入口可见、
  空组导出提示、后台导出与可预检、预览对话框取消零写入与确认真实导入落盘、同名副本、坏包中文提示、拖放识别、
  窄窗与设置导航。
  `tests/PanelDragSmoke` 覆盖超级面板分组 / 空白处 / 场景菜单的动作组入口与 Toast；
  `tests/PanelManageDragSmoke` 覆盖设置面板管理分组菜单「从动作组添加」。
