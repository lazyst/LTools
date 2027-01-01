# 运行期：并发、输入闸、日志

一句话：**所有「开一次运行」都交给 `RunCoordinator`；能不能开只在 `RunAdmission` 判。**

## 1. 入口

- `Features/Running/RunCoordinator`：`SubmitAction` / `SubmitTrial` / `Submit` / `Drain` / `Cancel` / `CancelAll` /
  `CancelTrials` / `Snapshot`。
- 登记表 `RunningActions` 按 `runId`；动作开启「允许动作并发多实例」后同一个动作可以有多份（`#2` / `#3`），默认单实例只有一份。
- 钩子、面板、悬浮、托盘、自动触发**只提交**，不自己判准入。结果（`RunSubmission`）由协调器统一提示。
- 本地接口 `POST /api/exec`（`Features/Api/ApiHost`）也走同一套提交，见 2.3。
- 试运行（编辑器 / MCP / 子动作）与正式运行共用 `AutomationRunner.RunCore`。

## 2. 四档与上限

`configs/settings.json` 的 `ActionRun.Mode`（运行期缓存 `AppState.ActionRun`，钩子只读这份）：

| 档 | 行为 |
| --- | --- |
| `exclusive` | 运行中整段让路，第二个直接拒绝（产品回退档） |
| `interop` | 运行中照常使用 LTools，第二个直接拒绝（不排队） |
| `queue` | 第二个排队，前一个结束自动开始 |
| `concurrent` | 上限内并行，超出排队（默认） |

- 上限只在 `RunLimits` 一处：并发 32 / 队列 32，默认 32 / 8。
- 准入顺序：子运行 / 试运行 / 自动触发特判 → 单实例冲突（未允许并发且同动作正在跑或已排队）→ 空闲直开 →
  并发允许且有位 → 同名已在队列 → 队列有位 → 拒。
- **动作默认单实例**：`program.allowMultipleInstances` 缺省 `false`（旧动作缺字段也是 `false`）：同一个动作已有顶层普通运行
  （含同动作试运行）或已在队列时，第二次从各入口提交直接拒绝并提示，不排队。单实例冲突优先级高于容量与队列；
  只约束顶层提交，`run.start` / 并行分支 / 异步组（Child）与试运行 / 自动触发特判在它之前（Child 复用父动作 Id，
  套单实例会把父自己拦死）。
- **允许动作并发多实例**（动作编辑器右栏「运行」页复选框，写 `program.allowMultipleInstances = true`）：不追加单实例限制，
  完全按全局档位与容量：`concurrent` 有空位就再开一份 `#2/#3`，`queue` 同动作第二次入队、第三次同名去重，
  `exclusive` / `interop` 仍被全局拒绝；队列去重、副本编号、32/8 上限与停止逻辑不变。全局档位与开关是「同时满足才并发」，
  编辑器不因全局非并发档禁用复选框。
- **常驻运行固定单实例**：常驻走 `SubmitResident` / `onRepeat`，不经过普通准入；模型上同时 `resident=true` +
  `allowMultipleInstances=true` 校验只给 warning，运行时忽略该开关。勾选常驻时编辑器禁用并取消多实例复选框。
- 「同一个动作」的并发先看动作开关，再看全局档位；队列去重仍只约束排队。
- 默认单实例拒绝提示用 `ToastKind.info` + `key: "run:singleInstance"`（标题「动作被拒绝」，文案说明单实例及可在动作编辑器「运行」页
  勾选「允许动作并发多实例」），与通用 `run:busy` 分开，并写一条 `Flow` 日志；接口 / 子运行 / 值守 / MCP / 自动触发不弹桌面提示。

## 2.1 常驻运行

- 动作的 `program.resident = true` = **常驻运行**：不设时长 / 步数 / 循环轮次上限，`Unlimited = true`。
  **固定单实例**（`allowMultipleInstances` 对常驻无效，校验只给 warning、运行时按常驻路径忽略）。
- 常驻登记在 `ResidentActions`，**不经过准入、不排队**，同一个动作只允许一份；普通运行的 32 并发 / 队列不数它。
- 常驻在跑时，试运行 / MCP / 自动触发照常可以开（它们只看 `RunningActions`）。
- 事件 / 定时不能拉起常驻动作，**「启动后」可以**（开机自动恢复常驻）；运行时会拒事件 / 定时，触发器编辑按类型放行。
- 常驻只给**正式运行**；编辑器 / MCP / 子动作的试运行永远不是常驻，安全预算照旧。
- **再次运行策略**（`program.onRepeat` = `notify` / `ignore` / `action`，`program.onRepeatAction` = 目标普通动作 Id）：
  常驻已经在跑时的重复提交在 `RunCoordinator.SubmitResident` 判定，纯判定抽成 `Features/Running/ResidentRepeatPolicy`
  （`--selftest` 直接断言）；**副作用在 `StartGate` 锁外执行**（提示 / 再提交不占锁）：
  - `notify`（默认）：原文案「「X」是常驻动作，已经在运行」+ 拒绝（`key = run:resident`）。
  - `ignore`：只写 Debug 日志，不提示、不新起。
  - `action`：走普通动作的正式提交 `ActionExecutor.Run(..., RunSource.Repeat)`（来源记「再次触发」，按普通动作的
    并发 / 排队 / 参数框规则）；目标不存在 / 已变常驻 / 自指时记 Warn 并回落 `notify` 提示。
  - 适用范围：面板 / 热键 / 悬浮 / 托盘 / `[ActionMenu]` / 事件与定时的重复命中都按策略；`AllowResident = true`
    （「启动后」/ 值守）永远静默跳过不看策略；`/api/exec` 固定 409 `resident_action`；`run.start` / 试运行保持拒绝。
  - 常驻仍只有一份，目标必须是存在、非自身、非常驻的普通动作。
- 停止常驻用**常驻停止键**（默认 `CapsLock+F4`，`AutomationRunner.StopResident` → `RunCoordinator.CancelResident`），
  只停 `ResidentActions`，不碰普通运行与队列；普通停止键（默认 `CapsLock+F3`）反过来只停普通 + 宏回放。
  常驻动作里正在放宏时，F4 也会停那段回放（`MacroPlayer.IsPlayingResident`），但不会停普通动作的宏。
  「全部停止」/ 托盘 / 退出仍走 `CancelAll`（两边都停）。

## 2.2 运行句柄与子运行

- 每次提交都先建 **运行句柄**（`Core/Running/RunHandle`）：`runId` / 状态 / 停止原因 / 结果摘要 / 完成信号。
  排队、直接开跑、取消改的都是这同一份；出队时**不重新生成 runId**。
- 最近结束的句柄留在 `RunRegistry`（256 条 / 10 分钟，内存）；`run.wait` 用 Pin 保证等待期间不被淘汰。
- `run.start` / `run.wait` / `run.stop` 是运行原语（`Features/Units/RunUnits`）：
  - `run.start` 只接受目标动作的 input 变量（动态参数表单），子运行固定不问参数、不提示、不写运行历史、不进指示器；
  - `run.wait` 的输出 `outputs` **只带回目标动作变量表里 `direction=output` 的变量**（没声明时是空对象，
    不报错）；运行句柄同样只留这份清单，整份变量表不会挂在句柄上 10 分钟；单个值超过 32 KB 截成文本并注明
    「已截断」（句柄要留约 10 分钟，大列表整个挂上去会吃内存）；
  - 子运行**只在「并发」档**且有空位时开跑，**永不排队**（父运行可能正卡在 `run.wait`，排队会父子互等）；
    子运行（以及并行分支 / 异步组，复用父动作 Id）**不受动作单实例限制**；
  - 默认单实例的 `sameActionRunning` 只数顶层普通运行（含正在跑的同动作试运行），不含子运行与常驻。
  - 父运行被停止 / 失败 → 子运行一起停；父运行正常结束（含 `flow.stop`）→ `run.start` 拉起的子运行继续；
    **异步步骤组例外**：它在父正常收尾前必须汇合或取消（见 2.4.1）；
  - 上限：同一父同时 8 个、累计 256 个、深度 2 层（顶层 = 0）；`run.start` / 并行分支 / 异步步骤组共享这三项。
- 试运行（编辑器 / MCP / 子动作）整段独占输入，`run.*` 一律拒绝；含 `run.*` 的草稿只能保存，不能由 agent 试跑。
- 子运行不计入顶部指示器、托盘计数、面板角标（`RunningActions.SnapshotTopLevel` 过滤）；运行列表仍能看到并按父分组。
- 停止原因（`RunStopReason`）区分 `user / flowStop / budget / parent / supervisor / failed / startFailed / appExit / cancelled`；
  预算耗尽不再和用户停止混成一个 `Stopped`。

## 2.3 本地接口提交的运行

- `POST /api/exec` 走 `RunCoordinator.SubmitCore`，和面板 / 热键同一套准入：按 `ActionRun.Mode` 直接开 / 排队 / 拒。
- 默认单实例动作被拒返回 409 `{ error = "single_instance", submission = "SingleInstance" }`；其余准入拒绝仍是 409 `not_started`。
- 固定 `NeedsAsk=false`、`Notify=false`：不弹参数框、不写运行提示；`RunSource.Api`，运行历史来源「本地接口」。
- 常驻动作直接 409：接口不负责拉起一份永不结束的运行（常驻归「启动后」/ 事件）。
- `AllowExec` 是接口自己的写开关，只挡 POST；关着时 `GET /api/runs` 与 SSE 照常。
- 接口启动的是**顶层运行**，不是试运行：试运行那一套 `run.*` 禁用与它无关。接口与 SSE 的地址 / 令牌见
  [api.md](api.md)。

### 2.3.1 MCP 提交的正式动作

- `ltools_actions_run`（需「允许 AI 真跑」）走同一套 `RunCoordinator.SubmitCore` 准入：按 `ActionRun.Mode`
  直接开 / 排队 / 拒，来源 `RunSource.Mcp`，运行历史来源「AI」；被拒时回 `busy` 且不弹桌面提示
  （默认单实例被拒时 `busy` 文案说明「是单实例动作，已经在运行或等待运行」并提示可在动作编辑器勾选
  「允许动作并发多实例」）。
- 固定 `NeedsAsk=false`、`Notify=false`；`inputs` 只接受声明的 `input` 变量；常驻动作拒绝（`resident_action`）。
- 正式运行与试运行分开：`ltools_staging_run` 仍走整段独占输入的 `AiRuns`，不写运行历史；`ltools_actions_run`
  是真正的顶层运行，可被 `run_stop`（`ltools_run_stop`）、停止热键、运行列表一起停。
- `ltools_staging_run` 传 `notify=false`（`noticeOverride = null`），不弹桌面提示；面板暂存区「试运行」传
  `notify=true`，结果只由 `RunCore` 提示一条。

## 2.4 并行分支

- `flow.parallel` 的每一支都按**子运行**提交（`RunSource.Child`）：父变量全量快照、分支步骤副本、
  父动作的局部子动作；分支与 `run.start` 共用子运行槽位与深度上限。
- 只在「并发运行」档且槽位够时启动；否则整组 precondition 失败，已起来的支立刻取消（不排队）。
- 父运行停止 → 分支一起停；父运行正常结束前会等分支收尾（`wait` / `timeoutMs` 见
  [actions.md](actions.md#23-并行分支flowparallel)）。
- 分支的轨迹回流父运行（路径已带 `/branches/N`，层级换成父视角）；分支不进运行指示器 / 托盘计数，
  运行列表里按父运行归组。
- 分支来自父运行**当时**的剩余预算；常驻父把「不限」交给分支。
- 试运行里不能开并行；并行里的分支不能再开试运行。

### 2.4.1 异步步骤组（`flow.group async=true`）

- 复用并行的子运行通道：组体复制为 `RunSource.Child` 子运行（快照、副本、动作内子动作、资源根、预算、路径前缀
  `/steps/{i}/body`、轨迹回流都与并行分支同口径），作业标记 `RecordHistory / WriteFailureReport / Notify / ShowInIndicator = false`。
- 启动成功立刻返回，外层继续；不排队、只在并发档且槽位够时开，否则当前步骤 precondition 失败，可走步骤 `onFail / retry`。
- 待汇合组挂在本次运行的 `ActionRunState` 上（子动作 / 内联草稿共用）；**每个步骤开始前**检查已结束失败组，
  正常收尾（含 `flow.stop` / 允许 `return` 的出口）汇合等待全部成功；任一子运行非 `done` 即取消其余并使父运行失败，
  失败位置记到异步组步骤，子步骤轨迹与错误文本进入父失败报告；父异常 / 停止 / 预算 / 退出取消整个运行族。
- 子运行日志带自己的 `runId` 记在主日志；父失败报告按父 `runId` 过滤应用日志，只含回流轨迹与子错误文本（同并行口径）。
- 运行列表里父仍在跑（含汇合等待）；子运行显示为 `└ 外层动作 · 组名`，不进顶部指示器 / 托盘计数；只写父一条运行历史。
- 试运行（编辑器 / MCP `staging_run`）拒绝异步组；常驻父可开，子运行继承 `Unlimited`，常驻停止键级联取消。
- 子组内禁用 `flow.break / continue / return / stop`；嵌套仍受 `MaxRunDepth` 限制。

## 2.5 值守

- 只对 `program.resident = true` 且 `program.restart != off` 的动作生效；非常驻设 restart 是校验错误。
- `Features/Running/JobSupervisor` 订阅 `RunEvents.Changed` 的结束事件，**不在事件回调里启动运行**：
  记一条待重启，交给 250ms 定时器提交（`RunSource.Supervisor`、`allowResident=true`、`Notify=false`、
  `NeedsAsk=false`，参数取 `ActionParamMemory` 记住的那份）。
- 重启条件：`onFailure` = `failed` / `budget` / `startFailed`；`always` = 除 `user` / `parent` /
  `supervisor` / `appExit` 外都重启（含成功与 `flowStop`）。退避 500–60000、2 的幂递增、封顶 60 秒；
  连续运行 ≥ 60 秒后次数清零。纯规则在 `Core/Running/JobRestartPolicy`。
- 用户停止（停止热键 / 运行列表 / 面板磁贴 / 全部停止）会取消还在退避里的重启，并清掉该动作的记录；
  退出流程先 `JobSupervisor.Stop()` 再停运行，保证退出过程中不会再拉起常驻。
- 记录写 `state/job-state.json`（`actionId` / `attempts` / `lastExitReason` / `lastStartTick`，最多 20 条，
  后台排队原子写）；运行列表来源列与托盘提示显示「值守中 · 第 N 次」。记录只展示，不跨进程自动恢复。
  退避等待中列表为空，但空状态会提示，并允许「全部停止」取消这次重启。
- 值守重启写运行历史（来源「值守」），但 `Notify=false`：连续失败不刷提示；失败报告照常写最近一份。

## 3. 钩子让路与停止

- `Features/RunHookPolicy`（纯函数）：热键是否接管、CapsLock 是否补 Esc、鼠标手势是否让路、忙提示节流。
  **别往 `KeyboardHook` / `MouseHook` 里写 `if (IsRunning)` 分支。**
- 「禁止弹出」名单内窗口不进入面板鼠标弹出手势（长按右键 / 按住右键移动 / 鼠标中键）：`MouseHook` 在按下时用 `BlockedGesture`
  同步查 `HookMirror.Blocked` 不可变快照（名单为空零解析；口径同 `SuperPanel.ShowCore`），命中即放行整组 down/up
  （不注入、不激活、面板不弹）。快照由 `PanelLibrary` 加载 / 保存后发布，执行器收到 `config.changed` 重载面板配置即更新。
- 面板三种鼠标弹出方式与边缘滚轮都排在 RunHookPolicy / 点选遮罩 / 指南与宏录制等让路之后，自动继承；来源分类同 `docs/hotkeys.md`。
- `Features/StopKeyRouter`：普通停止键（默认 `CapsLock+F3`）停普通动作 + 宏回放，常驻停止键
  （默认 `CapsLock+F4`）只停常驻；只判 keydown，命中的键交给键盘钩子的统一按键所有权表吞掉自动重复与配对 keyup，
  别在路由里再存「已吞 keydown」标志。匹配是**精确**的（修饰键 + CapsLock 必须完全一致）：`F4` 不会顶替 `CapsLock+F4`。
- CapsLock 前缀只走钩子（`RegisterHotKey` 不支持）；匹配读钩子记的 `AppState.CapsLockPhysicallyDown`
  （`GetAsyncKeyState` 兜底），录制 / 独占运行期间状态机不更新也不影响。
  非 CapsLock 的自定义停止键仍由 `MacroHotkey` 注册系统热键兜底（普通 / 常驻两个 id）。
- 键盘钩子命中热键的键记「归热键」：配对 keyup 仍吞，系统自动重复回到 `HotkeyRegistry`；只有
  `HotkeyChord.RepeatsWhileHeld`（CapsLock + 非修饰主键）按 Windows 重复节奏继续触发，其余重复由钩子 /
  路由继续吞。停止热键命中仍整段吞自动重复（`SwallowDown`），不参与热键连发。
- `AutomationRunner.PrepareToRun`（`ActionExecutor.Run` 调用）只在没有运行且 CapsLock **物理未按住**时清残留
  CapsLock 逻辑态；物理按住时保留 `CapsLockIsDown` / 按下时间 / `OtherKeyPressed`，否则长按热键动作一开跑就清掉
  修饰态，后续 repeat 与同一次按住里的其它组合键都匹配不到 CapsLock 前缀。
- `AutomationRunner.StopNormal` / `StopResident` 分别调 `RunCoordinator.CancelNormal` / `CancelResident`；
  `Stop`（托盘 / 「全部停止」/ 退出）仍是 `CancelAll`。常驻不能成为停止键的盲区，但也不该被普通停止键误停。
- 停止 / `run.stop` / `POST /api/runs/{id}/stop` 都能停「排队中」的运行：撤掉排队项、立即把句柄置为
  `cancelled`，不会出现「接口回 404、它稍后照跑」。判上限、出队、开跑与撤队在同一把锁里串行。
- 普通权限 C# 脚本（`normal+ui`）的停止 / 超时：宿主池先发 `cancel`，2 秒不退就杀整棵进程树并丢弃该宿主实例；
  其它空闲实例照常回收，不影响普通权限脚本之间的并发。

## 4. 输入闸

- `Core/InputGate` 是原语级：一次按键 / 点击 / 拖动 / 一次发送 / 一次剪贴板 / 整段宏回放。
- 新增注入入口必须先 `using var gate = InputGate.Enter(...)` 再动键鼠。
- 动作运行线程不占整段闸（否则并发没意义）；**试运行整段独占**。等锁时可被停止热键取消。
- `Features/InputHoldState` 登记按住的鼠标 / 键盘键；`RunCore.finally` 调 `ReleaseAll()` 兜底释放，
  避免中途失败 / 停止后左键一直按着。宏回放有自己的 `finally`，不接这里。

## 5. 每次运行各一份

`RunSession` / `ActionRunState` 持有：按住状态、日志 `runId`（`AppLog.BeginRun`，`AsyncLocal`）、
失败报告、toast key（`run:<runId>`）、运行历史行、轨迹、预算。**别改回全局单份。**

- 开跑前只在「触发源还开着」时让位（`AutomationRunner.WaitInputSettled`）：面板 / 悬浮 / 贴图菜单
  收起前每 5 ms 看一眼，最多 80 ms；快捷键 / 托盘 / 接口 / 自动触发本来就没开着这些界面，直接进引擎。
  别再改回每次固定等待——那会把每次运行的端到端时间白抬 80 ms。
- 日志里的「前台」只读 `ForegroundAppCache.Current`（钩子侧后台线程已解析好的快照）；
  `MainModule` 在卡死进程上可能阻塞几百毫秒，不要为了这行日志同步补解析，缓存为空就写「未知」。

## 6. 可见性

- 指示器栈 `RecordingIndicatorWindow` 在注册表所在进程直接读 `RunningActions.Snapshot()`；
  四种状态（录制 / 回放倒计时 / 自动化运行 / 宏回放）统一受 `AppConfig.ShowRunIndicator`（默认开）控制：
  关掉后整条窗口不显示，录制 / 倒计时 / 自动化都不留窗口或定时器。设置页在宿主里写 `settings.json`，
  沿用既有 `config.changed` → `ConfigStore.ReloadRuntime` → `ApplyRuntime` 链路调用
  `RecordingIndicatorWindow.ApplySetting()` 立即隐藏 / 按当前状态恢复（**不要另加链路事件**）；
  自动化态仍保留指针悬停按钮临时可点与宏回放强制穿透。
  录制 / 倒计时与自动化态都默认带 `WS_EX_TRANSPARENT | WS_EX_LAYERED`（对鼠标命中透明，宏回放里的点击才不会被屏幕顶部这条吃掉）。
  自动化态的 ✕ / 全部… 仍能用：指针真正停在可点按钮上时临时摘掉 `WS_EX_TRANSPARENT`（照全屏画布的工具条），
  宏回放期间（`MacroPlayer.IsPlaying`）整窗强制穿透，指针移出后回到穿透。
  自动化栈按 `RunId` 原地更新已有行（`ObservableCollection` + `INotifyPropertyChanged`），不重设 `ItemsSource`
  重建行模板；重复调用 `ShowAutomation`（步骤进度 / 状态刷新）也不重置指针在按钮上的穿透状态，悬停 ✕ 时按钮不重建、
  不位移、穿透位不来回闪，点击可靠停止对应运行。
  **常驻运行不进这条栈**（否则会一直挂一条），它只出现在运行列表与托盘计数里。
- `Views/RunningActionsWindow` 读 `RunCoordinator.SnapshotAll()`（普通 + 常驻），托盘提示
  （`TrayMenu.TooltipText`）把两边都算上；**不要加 `runs.list` / `runs.stop` 链路命令**。
  跨进程只有试运行（`run.program` / `run.stop` + 事件）。
- 面板运行角标：`run.state` 事件 + `panel.snapshot.Running` 把「动作 Id → 份数」推给宿主；
  磁贴右键「停止运行」走 `panel.op` 的 `stopAction` → `RunCoordinator.CancelAction`
  （普通 + 常驻都停，并撤掉队列里同动作的那一条）。
- 截图前收起指示器用 `using var _ = RecordingIndicatorWindow.SuppressForCapture()`；
  「本来在不在显示」看 `CaptureSuppression.WasShowing`。**别用空文本「恢复」**，那会留一条空指示条。
- 全部运行都在等用户操作（`WaitingForUser`：`ui.xaml` 窗口 / 参数框）时指示器收起；
  有「正在停止」这类说明时仍显示。多运行混排时，等用户的那行写成「等待操作」。
- 编辑器「停止」只停试运行（`CancelTrials`）；`AutomationRunner.Stop()` 停全部（普通 + 常驻，
  托盘 / 「全部停止」/ 退出）。停止热键走 `StopNormal` / `StopResident`，各停各的。

## 7. 交互窗口串行

- 宿主 `Core/Link/UiDialogHost` 一把闸：`ui.input` / `confirm` / `select` / `selectMany` / 文本编辑器读取 / 文件框 / 取点。
- 参数框在 `AutomationRunner.AskParameters` 另有一把闸（`ParamGate`）。
- 排队时标题加「（等前一个输入框）」；等待期间收到 `ui.cancel` 直接给「取消」。
- 交互窗口一律非模态；停止热键 / 超时要能关窗。
- 所有等人步骤（`HumanSteps.IsHuman`：输入框 / 确认框 / 选择器 / 文件框 / 取点 / 网页拾取，
  以及 `ui.textWindow` 读取、`ui.xaml` 等待、交互截图）由**引擎在调用 `Execute` 前统一**
  `ActionRunState.WaitForUser()`，单元自己不用再调；嵌套调用是安全的。等待期间不计 30 分钟运行上限、
  不报慢步骤，运行指示器也收起。
- `ui.xaml` 的窗口不占这把闸：每扇窗口一个事件队列 + 一个 worker，串行跑事件子动作；
  `wait` 阻塞的是步骤线程，不是宿主 UI 线程。停止热键先关窗再中止。

## 8. 等待与超时契约

**别把四种「等」混在一起：**

| 参数 / 单元 | 归谁 | 语义 |
| --- | --- | --- |
| `Step.DelayMs`（执行后等待） | 这一步本身 | 成功后再等；循环步骤是整段跑完后等一次；未显式覆盖时跟随 `stepDefaults.delayMs` |
| `intervalMs`（每轮间隔） | 循环单元 | 两轮之间等；最后一轮与「跳出」后不等 |
| `flow.delay.ms` | 流程单元 | 无条件等 |
| 单元 `timeoutMs` | 该单元 | `0` 只做一次 / `-1` 一直等（按停止热键）/ 其余 1–600000 ms |
| `retryDelayMs` | 步骤重试 | 失败后到下一次重试之间等；未显式覆盖时跟随 `stepDefaults.retryDelayMs` |

动作级默认 `program.stepDefaults`（`onFail` / `delayMs` / `retry` / `retryDelayMs`，缺省 stop / 0 / 0 / 500）是步骤字段
未显式覆盖（`null` / 省略）时的来源；解析唯一入口 `StepOptions.Resolve`，子动作不继承调用方默认（用内置默认值）。

**全局预算**（常驻运行不受限）：

| 预算 | 上限 | 触发后 |
| --- | --- | --- |
| 运行时长 | 30 分钟（等人期间暂停） | 按预算失败停止 |
| 步数 | 100 000 | 按预算失败停止 |
| 循环轮次 | 20 000 | 按预算失败停止 |

**等待类返回值**（到上限是正常返回，**不是失败**）：

| 单元 | 输出 |
| --- | --- |
| `window` 的 `wait` 操作 | `done=false` |
| `clipboard` 的 `waitChange` | `changed=false` |
| `screen#waitChange` | `changed=false` |
| `browser` 的 `wait` 操作 | `done=false` |
| `ui.confirm` / `ui.select` / `ui.selectMany` | `found=false` |
| `ui.xaml` / `ui.form` | `closed=false` / `found=false` |

`ui.selectMany` 还多一档：勾 0 项点确定是**确认空选**，`found=true`、`count=0`——与取消 / 超时（`found=false`）
分开，脚本按 `count` 判断，不会把「点了确定」读成「取消」。

纯读取同样不拿「空」当失败：`window` 的 `list` 操作一条都没枚举到是 `found=false`、`count=0`、这一步成功，
与 `find` 操作同口径；要当失败就 `flow.if` + `flow.stop`。

命中类（`screen#findText` / `screen#findImage` / `input.imageClick` / `input.textClick`）找不到 = 这一步失败（`notFound`）；
勾「直到找到」等同 `timeoutMs=-1`，由停止热键结束。所有带循环的单元每轮走 `ctx.Wait` / `ctx.EnterIteration`，
长任务（上传分片 / 哈希 / 二维码 / 日志行）也在循环里接入，停止热键能打断。

## 9. 目标窗口

`Features/RunTarget.Activate` 是唯一实现（`keyboard` 的键盘操作 / `mouse` 的鼠标操作 / `input.sendText` 的可选参数）。
找不到 = 「未找到」性质；切不到前台就失败，绝不打到别的程序。只有「当前前台」，不做后台注入。

## 10. 结果提示

`AutomationRunner.NotifyFinished` 只按结果性质分流（纯判定在 `Features/Running/RunNoticePolicy`）：

- 失败 / 启动失败：`ToastKind.error` + `ToastService.LongMs`（15 秒，会自己消失），标题带失败位置，
  点击打开 `logs/last-failure.log`，key = `run:<runId>`；失败始终可见，不受「动作结束后」设置影响。
- 步数 / 时长 / 循环轮次预算耗尽自动停止：`ToastKind.warning` + `LongMs`，标题「动作已自动停止（动作名）」，
  正文是真实原因，同样写失败报告并带「查看日志」；也始终可见。
- 成功 / `flow.stop` 正常提前收尾：按 `AppConfig.RunNotice`（只有 `onFailure`（默认，只在失败时提示）/
  `always`（成功也提示 2.5 秒 success）；没有「不提示」档）；`onFailure` 下 `flow.stop` 不弹。
- 用户主动停止（`RunStopReason.user`）不按运行弹「已停止」：显式全局停止入口（停止热键 / 内置功能 / 托盘 /
  提示卡按钮）只在 `StopCore` 给一条聚合提示（标题「已停止」，正文「已停止 N 个动作」/ 单条带动作名
  「已停止「X」」+「· 清空队列 M 项」，只停宏回放为「键鼠回放已停止」，2000ms info，key = `run:stopped`）；
  面板磁贴右键、运行列表、编辑器停止由界面自身反馈，不弹 Toast。父级联 / 值守 / 退出清队列静默。
- 试运行（编辑器 / 设置里的子动作 / 面板暂存区）只由 RunCore 提示一次（成功 2.5 秒 / 失败或预算 LongMs，
  标题「试运行完成」）；`AiRuns` 不再另弹结果，也不再有「试运行中」开始提示。MCP / 子动作试运行传
  `noticeOverride = null`，不弹桌面提示（与 `Notify=false` 契约一致）。
- `ToastService` 未传位置时跟随 `AppConfig.ToastPosition`（设置里的「默认提示位置」对全部提示卡片生效）；
  无 key 提示约 1 秒内同标题 / 正文 / 语气就地合并，`ui.toast` 原样透传不参与同文去重。
- 不要再退回 `TrayService.Notify` / `MouseTip`；不要再给内部提示传 0 时长（失败用 `LongMs`）。
- 屏幕顶部的运行提示窗由 `AppConfig.ShowRunIndicator`（默认开）控制；关掉后整条
  `RecordingIndicatorWindow`（录制 / 回放倒计时 / 自动化运行 / 宏回放）都不显示，但运行列表 / 托盘 /
  停止热键 / 结果提示 / 录制功能都不变。

## 11. 日志与历史

- 应用日志 `logs/ltools-yyyyMMdd.log`（宿主 `ltools-uihost-*`），行首 `[run-xxxxxx]`；单文件 20 MB 滚动。
- 失败报告 `logs/last-failure.log`：错误 / 环境 / 轨迹 / 按 runId 过滤的日志，保留最近 5 份。
- 运行历史 `state/run-history.jsonl`：一次运行一行（时间 / runId / 动作 / 来源 / 结果 / 耗时 / 步数 /
  失败位置 / 单元 / 错误截断），上限 500，倒序；只在 `RunCore` 的 `finally` 记。
- 成功 / 失败 / 停止统计与失败步骤分布是纯函数 `RunHistory.Summarize`，界面只显示。
- 失败报告答「这一次为什么失败」，运行历史答「最近老在哪儿失败」，别混。

## 12. 硬约束

- 新增运行入口：`RunCoordinator.Submit*`，别自己起线程绕过登记。
- 新增注入入口：先进 `InputGate`，并想清楚停止热键怎么中断。
- 新增「读一次就记住」的运行期缓存：在 `Core/RuntimeRefresh` 登记，否则设置改了另一个进程看不到。
- 任何跨进程交互都走 `UiBridge` / `UiDialogHost`，别在动作单元里直接造窗口（宿主连不上才允许本地回落）。
