# 自动触发

一句话：**规则可以按时间 / 启动 / 事件触发一个动作或内置功能；总开关默认关。**

## 1. 配置

`configs/triggers.json`（`Config/Triggers.cs`）：`Enabled`（总开关，默认关）+ `Rules[]`。

`TriggerRule` 字段按三种 `Kind` 分组：

| Kind | 字段 |
| --- | --- |
| `timer` | `IntervalMs` / `DailyAt`（HH:mm）/ `Cron`，三选一，优先级 Cron > 间隔 > 每天时刻 |
| `startup` | `DelaySeconds` / `OnlyFirstStartToday` / `OnlyOnAutoStart` |
| `event` | `EventType` + `Params` |

公共：`Note` / `Enabled` / `ActionRef`（动作 Id 或内置功能引用）/ `ActionParam` / `Scope` /
`DelayMs` / `DebounceMs` / `ThrottleMs` / `SkipFurther` / `LastEditTimeUtc`。

## 2. 运行期

`Features/Triggers/`：

- `TriggerRegistry` 只读快照；`TriggerScheduler` 用 1 秒 `System.Threading.Timer`（**不用 DispatcherTimer**）；
  `TriggerService` 总入口。
- 事件源三个：`WindowForegroundSource` / `ClipboardSource` / `FileSource`，接口
  `ITriggerSource.Start(Action<TriggerEvent>) / Reload() / Stop()`。
- `EventMatcher` 条件匹配，`CronSchedule`（Cronos）解析，`TriggerHistory` 记录。
- `Start` 在 `ForegroundAppCache.Start()` 之后；退出时 `Stop` 不在 UI 线程等后台关停。

## 3. 事件投递

- 事件源只订阅系统事件，命中就交给 `TriggerService.FireEvent`；**不自己筛规则、不自己调执行链、不自己判安全策略**。
- `FireEvent` 按 `Active` 顺序筛规则：事件类型 + `Params` 条件（AND、分号多值 OR、`regex:` 前缀）；
  `excludeOwn` / `ignoreOwnWrites` / `includeSubdirectories` / `path` / `filter` 是事件源消费的控制键，不参与条件。
- `OwnEvent` 默认排除。某条 `SkipFurther=true` 且成功投递即停。
- `ActionParam` 按 `${键}` 插值成 `triggerParam`，连同 `triggerEventType` / `triggerEventTime` 与事件源变量，
  经 `ActionRunOptions.InitialVariables` 注入：只覆盖已声明变量、按类型 Coerce，未声明的忽略并记日志。
- 内置功能引用走 `FeatureRunner`，不接变量。

## 4. 窗口 / 进程切换

- `WindowForegroundSource` 自己维护 `_last`（上一个真实前台应用），只在进程名变化时投递一次；
  `prevProcess` 等一律取自 `_last`。别用缓存里的 `previous` 快照（可能是桌面 / 任务栏 / 自己）。
- 三类透明：shell 窗口（桌面 / 任务栏 / 开始菜单 / 通知区）不投递也不推进 `_last`；解析失败不投递；
  LTools 自己的窗口仍投递（保留 `OwnEvent` / `excludeOwn` 语义）但不推进 `_last`。
- `ForegroundAppCache.ForegroundChanged` 按窗口句柄去重；同进程多窗口切换按设计不投递，要这个粒度得另开事件类型。

## 5. 安全

- 总开关默认关。
- 紧急禁用 = 数据根 `disable-auto-trigger.txt` 存在（空文件即可）+ 托盘菜单同源切换；每次投递前检查。它是**本机临时标记**，不在备份白名单（见 [storage.md](storage.md)），导入备份不会把它带过来或带走。
- 触发规则里的 `ActionRef` 属于备份项「配置与动作」（`configs/triggers.json`）：随 `core` 一起导出导入；导出 / 导入校验会拒绝指向不存在动作 Id 的规则（内置功能引用与空 `ActionRef` 放行）。
- 动作引用在 `AutomationRunner.IsRunning` 时丢弃并记 warning；内置功能不受该锁。
- **常驻动作只能由「启动后」触发**：事件 / 定时在运行时被 `RunCoordinator` 拒绝并记日志，
  触发器编辑保存时也会提示。这样开机能把常驻拉起来，又不会在用户停掉后被事件反复拉起、或叠出多份常驻。
  常驻已经在跑时事件 / 定时的重复命中走该动作的「再次运行策略」（`program.onRepeat`，默认 `notify` = 原提示；
  `ignore` 只记日志；`action` 改为运行目标普通动作）；「启动后」重复始终静默跳过，不看策略。见 `docs/runtime.md` §2.1。
- 作用范围走 `AppFilterMatch.AllowsScope`（名单空 = 不过滤；取不到前台程序放行）。
- 自动触发**永不弹参数框**。

## 6. 启动选项

- `OnlyFirstStartToday`：`state/auto-trigger-last-start.txt` 记当天日期（别放 `cache/`）。
- `OnlyOnAutoStart`：任务计划带 `--autostart`（`AutoStartService` 写任务 XML）。
- 两条件 AND；不满足时整条不排程。
- 「启动后」可以选常驻动作：开机延迟拉起，实现无限自动化自动恢复；事件 / 定时仍拒绝常驻。

## 7. 历史

`state/trigger-history.jsonl`（`JsonlHistory`）：500 条、倒序、`state/` 是备份域。每次 `FireRule` 用 try/finally
记「运行 / 丢弃 + 原因」，同秒限流。设置页只读展开。

## 8. 界面

- 一级页「自动触发」= `Views/Controls/TriggersView` 表格 + `Views/TriggerRuleEditDialog`。
- 保存走 `TriggerService.Reload`（立即生效 + 重算排程 + 通知事件源）+ `TriggerStore.ReplaceRules`：
  整份写回前用「本页读到的快照」核对磁盘，会删掉本页没见过的规则就拒写并说明理由
  （`Config/TriggerWriteGuard.cs`）。空列表保护不能只看「空不许覆盖非空」——那会把「逐条删掉最后一条」也挡住。
- 编辑对话框是 760 左右分栏（左：说明 / 启用 / 方式 / 动作 / 动作参数；右：参数区 / 作用范围 / 高级）。
  字段能选就别让用户抄：可编辑下拉 + 预设、目录浏览、变量插入、窗口 / 进程点选器。
- `ActionParam` / `SkipFurther` 只在事件规则显示，保存时也只对 `event` 写入。
- 表格操作列 5 个常驻图标 `✎ ⧉ ✕ ↑ ↓` + 双击整行编辑；判定抽纯函数便于自测。

面板磁贴右键「自动触发」就地弹同一个对话框：目标动作 = 磁贴动作，事件固定「窗口切换」。
点击那一刻的前台窗口若可用（不是桌面 / 任务栏 / 我们自己的窗口），把它预填成「进程名」条件
（`Features/Triggers/TriggerPrefill`）：进程名跨会话稳定，也正是事件源投递的 `process` 值；不加类名，
同一程序的另一个窗口照常命中。桌面 / 任务栏 / 自己的窗口不预填，条件由用户自己填。预填值可改。
为免「每次切窗口都跑一遍」，面板入口要求至少一条窗口条件（进程 / 标题 / 类名；只有 `excludeOwn`
这类布尔开关不算），否则保存被拒、对话框不关（`Features/Triggers/TriggerOps`）。
写完只 append 一条（`TriggerStore.Modify`），条件完全相同的才不重复建；总开关关着要在提示里说明暂不生效。
管理（排序 / 启停 / 删除）只在触发页。

录入框底部「删除自动触发规则」是红色危险按钮（`BtnGhostDanger`，只有当前动作已有规则才显示；动作切换 /
删除后立即刷新显隐）：点击先确认「删除该动作的全部 N 条自动触发规则……动作本身和其它动作的规则都会保留」，
确认后经 `TriggerOps.DeleteForAction` 删光该动作（同一 `ActionRef`）的规则并 `TriggerService.Reload` +
`ConfigStore.NotifyChanged`，触发页立即 `Reload` 同步；取消一个字都不写；删除成功后对话框关闭
（`TriggerRuleEditDialog.Show` 返回 `EditDialogOutcome.Deleted` 与实际删除条数）。

## 9. MCP 配置读写（`ltools_config_get / ltools_config_patch`）

标签 `triggers`（只读 / 写整份 `triggers.json` 的规范化 camelCase 视图；写前严格读、带 `revision` 校验），写入口只走
`Features/Triggers/TriggerRules`（编辑器与 MCP 共用校验 / 事件参数表 / 归一）与 `TriggerStore.Modify`，成功后
`TriggerService.Reload` 立即重算排程并订阅事件，失败整批零落盘。

- 可写：`/enabled` 总开关；规则用 `/rules/-` 新增、`/rules/@规则` 整条替换 / 删除、`move` 排序（保持 Id 并刷新编辑时间）；
  规则全部可写字段（`note / enabled / kind / intervalMs / dailyAt / cron / delaySeconds / onlyFirstStartToday /
  onlyOnAutoStart / eventType / params / actionRef / actionParam / scope / delayMs / debounceMs / throttleMs / skipFurther`）。
- 只读：`schemaVersion`、`lastEditTimeUtc`、计算属性 `canStartResident`；写入回 `invalid_config`（`issues[].code=readonly_field`）。
- 校验：`actionRef` 必须存在；常驻动作只允许 `kind=startup`；定时三选一互斥（`intervalMs>0`、Cron 合法、`dailyAt` 为 `HH:mm`）；
  `eventType` 仅 `window.foreground / clipboard.change / file.change`，参数键必须在事件表内，`file.change` 必填非空 `path`；
  `delayMs / debounceMs / throttleMs` 非负；新增规则省略 `id` 由 `TriggersFile.NewId()` 生成并回 `assigned`，自带新 Id 拒绝。
- 同动作 / 同触发方式 / 同事件与参数的重复规则允许并存，写后只在 `warnings` 标 `duplicate_rule`（带 `existingRuleId`）。
- 坏文件严格读失败回 `config_invalid` 且不改写原文件；`revision` 是规范化 JSON 的 SHA-256（64 位小写 hex）。

## 10. 硬约束

- `DomainPaths` 必须包含 `triggers.json`，否则配置每次都会整份扩写。
- 宿主只读初始化必须 `TriggerRegistry.Load(cfg)`（照 `HotkeyRegistry.Load`）：触发页只读这份快照，
  漏了它页面首开是 0 条，之后任何一次保存都会把 `Rules` 整份写空。
- 新增事件类型：只改 `EventParams` 表与事件源，别在 `TriggerService` 里写 `if (type == …)`。
- 事件类型中文短名只在 `OptionLabels`；编辑对话框的长名另有一份，两者别混用。
- 删动作由 `ActionRemoval` 清悬空触发引用并 `ReloadFromDisk`。
