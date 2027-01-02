# 动作系统

一句话：**动作 = 变量表 + 步骤树；步骤 = 一个动作单元 + 参数 + 输出映射。一个解释器，没有第二套。**

## 1. 数据模型

```text
ActionDto          Id（ULID）/ Name / Icon / Program / SimpleKind（可空）
ActionProgram      Description / Resident / AllowMultipleInstances / Restart / RestartBackoffMs / OnRepeat / OnRepeatAction / StepDefaults / Variables[] / Steps[] / SubActions[]
ActionStepDefaults OnFail / DelayMs / Retry / RetryDelayMs（动作级默认；缺省 stop / 0 / 0 / 500）
Step               Unit / In{} / Out{} / When / Body / Then / Elif[] / Else[] / Branches[]
                   Note / Disabled / OnFail? / DelayMs? / Retry? / RetryDelayMs? / RetryOn
ParallelBranch     Name / Steps[] / Out{父变量 = 分支变量}
VariableDef        Key / Type / Default / Label / Direction（local / input / output）
StepArg            literal（含 ${变量} 模板）或 {"var":"a.b[0]"}
```

- `ActionDto` **没有** `Type`；键鼠回放 = 1 步 `input.macro`，录制数据就在这一步的 `data` 参数里（见 [macros.md](macros.md)）。
- `SimpleKind` 只记「用哪种简单动作预设建的」，决定面板「编辑」开哪种表单；执行只看 `Program`。
  MCP 草稿采纳（`DraftPromoter`）时，满足目标类单步形状（`app#launch` / `file#open` / `file#explorerOpen`）且
  `Program.Icon == "target"` 的新动作会写入对应的 `launchApp` / `openFile` / `openFolder`；从已有简单动作复制出的
  草稿仍保持该种类单步形状（即使换了 `custom:` 图标）时保留 `SimpleKind`，改为多步或其它形状则清空并按转换口径
  处理图标。
- `Icon` 是图标键字符串：60 个内置键之一、自定义图标 `custom:<sha16>`（`icons/` 里的规范化 PNG，见
  [storage.md](storage.md) §4），或目标类简单动作（`openFile` / `openFolder` / `launchApp`）专用的 `"target"`
  （动态跟随目标，见 [panel.md](panel.md) §7）。`"target"` 只允许单步的目标类简单动作程序；普通组合动作 / 非目标
  单步 / 子动作写 `"target"` 由 `ActionValidator` 在 `/icon` 报 error。转换为组合动作 / 另存为子动作 / 复制到
  非简单动作时按种类映射为内置键（无种类上下文回退 `app`）；`custom:` 在复制 / 转换 / 另存子动作时原样保留。
  `ActionValidator` 校验 `custom:`：格式必须是 16 位小写十六进制且 `icons/` 里存在对应文件（AI 草稿 / 手写 JSON
  不能凭空引用），其它未知键照旧渲染回退 `app`、不报错。
- 值只有五种：text / number / bool / list / object。列表 / 对象默认值的文本写法见 `ListText`：列表每行一项或
  逗号分隔（空项丢弃），以 `[` 开头按 JSON 数组解析；项里含逗号 / 换行或要嵌套时必须写 JSON 数组；
  对象必须写 JSON 对象。
- 整串 `${名}` 按引用求值（保留类型），夹在文本里是拼接；这条运行时也成立。变量路径支持列表下标
  `${list[0]}`（从 0 开始）、对象成员 `${obj.name}`、嵌套 `${list[0].name}` / `${obj.items[1]}`；
  列表用 `.count` 取项数，文本用 `.length` 取字符数。

- 运行实例：`program.allowMultipleInstances`（JSON 同名，文本 DSL 动作头 `allowMultipleInstances=true`，缺省 `false` 不写）。
  默认单实例：同动作已有顶层运行（含同动作试运行）或已在队列时再次提交直接拒绝并提示，不排队；开启后完全按全局
  运行档位并发 / 排队（`exclusive` / `interop` 仍拒绝，`queue` 第二次入队、第三次同名去重，`concurrent` 有空位开 `#2/#3`）。
  只约束顶层提交（Child / 试运行 / 触发特判在前）；常驻固定单实例，模型上 `resident=true` + `allowMultipleInstances=true`
  校验给 warning、运行时忽略。完整规则见 [runtime.md](runtime.md)。

## 2. 引擎

`Core/Actions/ActionEngine.cs`：递归跑步骤树，`Core/Actions/Step.cs` 是唯一模型。

- **步骤身份是路径**：`/steps/2/then/0`，同时给人话位置 `#3 · 否则 › 第 1 个`；用户可见的位置文案一律用这个（规则见 [2.2 步骤编号](#22-步骤编号)）。
- **执行前清输出**：这一步 `out` 映射到的变量先清成该输出类型的零值（bool=false、number=0、list/object 空、
  text/any 空串）。参数在清空之前求值，所以自我赋值 / 追加不受影响。
- **分步执行**：`ActionRunOptions.StartPath` 从某一步开始，`StopBeforePath` 跑到该步之前正常收尾
  （编辑器「从选中行开始」与 MCP 的分步真跑共用）。路径写错 / 在起点之前都按失败报出来，不悄悄跑空。
- **不可见参数不解析**：先按 `VisibleWhen` 判定，不可见时不读用户写的值（残留的坏变量不拖垮这一步），
  按 `Default` 回落；只有「可见 + 必填 + 没值」才报缺参。
- **失败重试**：有效值来自 `StepOptions.Resolve(step, 动作级默认)`（见 2.4）——`onFail` / `delayMs` / `retry` /
  `retryDelayMs` 步骤显式设置优先，未显式设置（`null` / 省略）跟随所属动作的 `stepDefaults`（缺省 stop / 0 / 0 / 500）；
  最多 10 次；`RetryOn`（`notFound,timeout,…`）为空 = 任何失败都重试。控制信号（停止 / `break` / `continue` / `return`）
  从不重试。引擎、编辑器 chip / 校验器、试运行与 MCP 全走同一条解析，不另写规则。
- **预算**：`ActionRunOptions` 的 `MaxSteps`（10 万）、`MaxLoopIterations`（2 万）、`MaxDuration`（30 分钟）。
  动作声明 `program.resident = true` 时这三项都不生效（`Unlimited`），慢步骤看门狗也关掉——见「常驻运行」。
- **慢步骤只报告不打断**：默认 30s 一条 warning + 指示器脚注；绝不超时强杀（正在注入键鼠时强杀会失控）。
  带循环 / 轮询的单元必须走 `ctx.Wait` / `ctx.EnterIteration`（停止响应 < 500ms）。
- **等用户不算执行**：`ui.xaml` 窗口 / 参数框期间走 `ActionRunState.WaitForUser()`，时间不计入慢步骤与运行时长；
  全部运行都在等用户时，屏幕顶部的运行指示器自动收起。
- **需要人操作**（模块单元看操作的 `OperationSpec.RequiresHuman` / `HumanWhen`，旧式单元回落 `UnitSpec.RequiresHuman`）：
  拾取 / 选文件 / 输入框 / 确认框 / 表单这类步骤会一直等人，MCP 真跑在开跑前拦住（`needs_human`），不替用户等；
  `ui.xaml` / `screen#capture` / `ui.textWindow` 按 `mode` 判定，`keyboard` 的 `waitKey` 与脚本里的 `lt.Ui.Ask` 这类调用也算，
  见 [action-units.md](action-units.md#6-需要人操作)。
- **试运行 / 正式运行共用** `AutomationRunner.RunCore`（单次运行状态、停止热键、结果提示、运行历史都在这里收口）。

## 2.1 常驻运行

- `program.resident = true`：**正式运行**时 `Unlimited`——不设时长 / 步数 / 循环轮次上限，慢步骤看门狗关闭。
  常驻**固定单实例**，`allowMultipleInstances` 对常驻无效（校验 warning、运行时忽略）。
- 只对正式运行生效；编辑器 / MCP / 子动作的**试运行**仍按普通预算（试运行永远不是常驻）。
- 常驻单独登记（`ResidentActions`），不占普通运行的并发 / 队列；试运行、MCP、自动触发在常驻运行时照常可以开。
- 停止常驻用常驻停止键（默认 `CapsLock+F4`，只停常驻）；普通停止键（默认 `CapsLock+F3`）只停普通 + 宏回放。
  「全部停止」/ 托盘 / 退出才全停；运行列表里也能单独停某一份。
- 事件 / 定时不能拉起常驻动作；「启动后」可以（开机自动恢复常驻），触发器编辑会按类型放行 / 提醒。
- 常驻里的 `script.csharp` 记得把「超时毫秒」设为 `-1`，否则脚本到点会自己结束（校验器会给 warning）。
- **值守**（`restart`）：`off`（默认）/ `onFailure`（失败 / 预算 / 启动失败）/ `always`（除用户停止、父运行停止、
  值守停止、退出外都重启）。只对 `resident = true` 生效，退避 `restartBackoffMs` 500–60000（默认 1000），
  失败后按 2 的幂递增、封顶 60 秒；连续运行满 60 秒视为稳定，下一次重新从基础退避算。
  用户停止会清掉该动作的值守记录，退出时先停值守再停运行。运行列表 / 托盘显示「值守中 · 第 N 次」，
  记录写在 `state/job-state.json`（最多 20 条）；它只记录 / 展示，**不会在程序启动时自动恢复**。
- **再次运行策略**（`onRepeat` / `onRepeatAction`，术语见 `CONTEXT.md`）：常驻动作已经在跑、又提交同一个动作时：
  `notify`（默认，提示「「X」是常驻动作，已经在运行」并拒绝）/ `ignore`（只记日志，不提示、不新起）/
  `action`（改为运行 `onRepeatAction` 指向的普通动作，来源 `RunSource.Repeat`「再次触发」）。
  目标必须是存在、有动作体、非自身、非常驻的普通动作；不合法时校验报 error，运行期回落提示并记 Warn。
  只对 `resident = true` 生效（非常驻设非 `notify` 是校验错误）；「启动后」与值守重复始终静默跳过，不看策略；
  常驻仍只有一份。纯判定在 `Features/Running/ResidentRepeatPolicy`，分派在 `RunCoordinator.SubmitResident`
  （在 `StartGate` 锁外执行提示 / 再提交）。`/api/exec` 对常驻仍固定 409 `resident_action`，
  `run.start` 与试运行仍按原规则拒绝。

## 2.2 步骤编号

位置号只有一套：`Core/Actions/StepLocator.cs` 先序遍历整棵步骤树算出的**扁平步号**。

- **顺序**：本步 → `Then` → `Elif…` → `Else` → `Body` → `Branches…`，与编辑器步骤列表一致。
  别再另写遍历；`ProgramWalker.CollectSteps` 直接用定位器，`Step.SelfAndDescendants` 只保持同序。
- **`Number`**：从 1 开始；折叠、`Disabled`、条件真假、是否执行都不影响它。编辑器左侧的 `N` 就是它，
  变量引用处的「第 N 步」也是它。
- **层级链**：只写「从哪条分支进来、在那一支里排第几个」，顶层为空；步骤组的子步骤链写「分组 › 第 N 个」，路径仍是 `/steps/i/body/…`。
- **显示**：轨迹 / 运行日志 / 运行历史 `#5` 或 `#5 · 满足时 › 第 1 个`；
  并行分支里是 `#5 · 分支「登录」 › 第 1 个`。
  失败提示 / 失败报告正文写 `第 5 步（满足时 › 第 1 个）`。
- **子动作 / `lt.Actions.RunStep`**：没有编辑器行，写 `#— · 子动作「X」 › 第 1 个`，不假造步号。
- **只运行选中**：编辑器把临时动作的路径映射回原步号（`ActionRunOptions.StepPositions`），
  所以 `#5` 永远是编辑器里的第 5 步，不是压紧后的临时顺序。
- **执行计数是另一件事**：`ActionRunResult.Steps` / 运行状态 / 日志的「执行 N 步（含循环）」
  数的是真正跑过多少次（循环每轮都算），不能拿来当位置。
- **`path` 不动**：`/steps/2/then/0` 仍是 MCP、`StartPath` / `StopBeforePath`、轨迹高亮与自测的机器标识。
- **注释（`flow.comment`）**：占位置号、但运行期直接跳过——不执行、不占执行计数、不进轨迹；
  「运行到此步之前」仍可在注释处停。正文原样保存，里面的 `${…}` 不当变量引用。
- `第 N 行` 只留给文本 DSL（`StepText`）的真实文本行号。

## 2.3 并行分支（`flow.parallel`）

- **模型**：`Step.Branches[]`，每支 `ParallelBranch { Name, Steps, Out }`；只有 `flow.parallel` 能带
  （`BodyKind.branches`）。并行步骤下面的 `Then / Elif / Else / Body` 不执行，校验器与引擎都会报出来。
- **运行方式**：每一支合成一个独立动作（父变量**全量快照** + 分支步骤副本 + 父动作的局部子动作），
  以 `RunSource.Child` 交给 `RunCoordinator`。分支是**真子运行**：有自己的运行状态、轨迹与预算。
- **准入**：只在「并发运行」档、且子运行槽位够时启动；否则整组 precondition 失败，已经起来的支立刻取消。
- **路径**：分支里的步骤路径是 `/steps/{父}/branches/{N}/…`，N 从 1 开始；轨迹的步号沿用父运行的位置表，
  链文本写「分支「名」 › …」。同一份并行步骤的 N 与编辑器里第几支一致。
- **预算**：分支继承父运行**当时**的剩余预算（步数 / 循环轮次 / 时长，`RunBudget`）；常驻父把「不限」一并交给分支。
- **等待**：`wait=all` 等全部；`wait=any` 任一支完成就继续（其余支继续跑，不取消）；
  `timeoutMs` 到点停掉未完成的支，写 `state=timeout`，按等待类处理（不算步骤失败）。
- **失败**：任一支失败 = 整组失败，停掉其余支，错误指明是哪一支。
- **输出**：每支 `Out` 是「父变量 = 分支变量」（键 = 父运行变量，值 = 分支里的变量），全部结束后合并；
  同一父变量被两支写 = 校验 error；右边不是这一支写过的变量 = warning（分支里有 `script.*` / 动态参数单元时静态判不出，整支不提醒）。
- **控制信号**：分支里禁用 `flow.break / continue / return / stop`（独立运行，作用不到父运行），
  静态与运行时都拦。
- **试运行**：试运行（含 MCP `staging_run`）里不能开并行——子运行会等父运行的独占输入闸。
- **嵌套**：分支里还能再用并行，但受 `RunLimits.MaxRunDepth`（2 层）限制。

### 2.3.1 步骤组（`flow.group`）

- **模型**：`Step.Body`，`BodyKind.group`；可选组名在 `in.title`（纯文本、`Raw`，原样保存、不求值 `${…}`）；
  开关 `in.async`（布尔，界面「异步运行」，默认 `false`；旧步骤缺字段即 `false`，不做迁移 / 别名）。
  只认 `body`，其它子列表校验报 error；不是循环，不新增存储字段。
- **默认（`async=false`）**：透明容器——子步骤按顺序原样执行，不分作用域、不捕获 `break / continue / return / stop`、不改变失败语义；
  组本身占 1 个执行步数与 1 条轨迹（与如果 / 循环一致）；组 `disabled` 跳过整组。
- **异步运行（`async=true`）**：
  - 组体复制成一个 `RunSource.Child` 子运行：父变量全量快照（全部 local）、组步骤副本、动作内子动作、资源根、光标、
    父剩余预算（常驻父传 `Unlimited`）、路径前缀 `/steps/{i}/body`、轨迹回流父运行；父 `RunId` / 祖先链照传。
  - 启动成功后本步立即返回，外层继续后面的步骤；组步骤只记 1 步、1 条轨迹（子步骤轨迹回流，步号与编辑器一致）。
  - **汇合**：外层动作正常收尾（包括 `flow.stop` 与允许 `return` 的出口）时等待本次运行发起的全部异步组完成；
    在子动作 / `RunInline` 里开的组归外层运行，直到整次运行收尾才汇合。等待期间仍受父预算 / 停止令牌约束。
  - **失败**：启动被拒（试运行 / 非并发档 / 并发或子运行槽位满 / 层数超限）属于当前步骤失败，可走步骤 `onFail` / `retry`；
    子运行启动后失败（`failed / stopped / cancelled`）不受组步骤 `onFail` / `retry` 降级：父在下一个步骤边界或收尾汇合时失败，
    失败位置记到该组步骤，取消其余待汇合组。子运行只有 `done` 才算成功。
  - **变量 / 输出**：子运行只拿启动时快照，写自己的局部变量，不回写父变量；不提供 `out` 合并。
  - **控制信号**：组体整棵子树禁用 `flow.break / continue / return / stop`（静态校验 error + 运行期 precondition）；
    `async=false` 时照旧穿透。
  - **限制与生命周期**：只在「并发运行」档可用、永不排队；与 `run.start` / 并行分支共享同父 8 个同时存活、
    累计 256 个、深度 2 层。父被停止 / 失败 / 预算耗尽 / 应用退出时运行族一起取消；父正常结束前必须汇合或取消，
    不留孤儿后台运行。试运行（编辑器 / MCP `staging_run`）里不能开异步组。空异步组不启动子运行（仍给 warning）。
  - 组步骤的 `retry` / `onFail=continue` 只覆盖启动失败，校验会给对应 warning。
- **限制**：`lt.Actions.RunStep` / `RunUnit` 不能单步调用带 `body` 的单元（`flow.group` 一并被拦）；空组允许运行但校验给 warning；
  嵌套超过 8 层照常 warning。

### 2.4 动作级默认步骤选项

- `ActionProgram.StepDefaults`（JSON `stepDefaults`，文本 DSL 动作头 `stepDefaults={...}`）存四个动作级默认：
  `onFail`（stop / continue）、`delayMs`（默认 0）、`retry`（默认 0）、`retryDelayMs`（默认 500）。
- 步骤字段 `onFail` / `delayMs` / `retry` / `retryDelayMs` 改为可空：`null` / JSON 里省略 = 跟随动作默认；
  显式写了就覆盖对应字段（等于旧默认值也照写，保留「覆盖」与「跟随」的区别）。`retryOn` 仍只属于步骤。
- 解析唯一入口 `StepOptions.Resolve(step, defaults)`（`ActionProgram.ResolveStepOptions` 是门面）。上下文传播：
  - 根动作 `ActionEngine.Run` 用 `program.StepDefaults`；
  - 内联草稿 `RunProgramInline` 用草稿自己的 `program.StepDefaults`；
  - 子动作没有动作级默认，`RunSubAction` 用内置默认值（stop / 0 / 0 / 500）；
  - 脚本按单元调用 `RunUnit` 继承调用方当前默认；`ForStep` 把默认跟随到循环体 / 分支子步骤。
- 旧动作兼容：旧 `action.json` 没有 `stepDefaults` 时用默认值，旧步骤显式写着的 `onFail/delayMs/retry/retryDelayMs`
  读成显式覆盖，运行行为不变；没有迁移层、没有别名。新保存时跟随字段为 `null`，`ConfigBundle.Options`
  按 `WhenWritingNull` 省略它们。
- 校验：动作级默认的 `delayMs` / `retryDelayMs` 不能为负、`retry` 在 0–10，问题路径 `/stepDefaults/...`；
  步骤显式覆盖同样校验负值与越界；块步骤重试提醒 / `retryOn` 无次数提醒用生效的重试次数（跟随动作默认或显式覆盖）。
- 编辑器「运行」页编辑动作级默认；步骤页四项没有「跟随动作」复选框，输入留空（失败时选第一项「跟随动作默认」）
  即跟随动作默认并显示当前继承值，填了 / 选了具体值即显式覆盖；详见 [action-editor.md](action-editor.md)。

## 3. 失败语义

- 性质只有 5 种：`unknown` / `timeout` / `notFound` / `precondition` / `aborted`，判定与文案只在 `ActionErrors` 一处。
- 单元只在语义明确处抛 `ActionErrors.NotFound/Timeout/Precondition`，其余 `new ActionException`；**不按错误文本猜性质**。
- 等待类（`window` 的 `wait`、`screen#waitChange`、`clipboard` 的 `waitChange`、`keyboard` 的 `waitKey`、两个找单元）：**超时不是失败**，返回
  `done = false` / `changed = false` / `found = false`；命中类点击（点图 / 点字）找不到 = 这一步失败。
- `timeoutMs` 三个值：`0` 只做一次、`-1` 一直等到成功或停止、其余 1–600000。统一走 `Timeouts`，
  四个命中类另有「一直等（untilFound）」和「等它消失（gone）」开关。

## 4. 条件

- `flow.if` / `flow.while` 用 `Step.When`；`Branch.When` 同型。`ConditionSet { Match: all|any, Rows[] }`。
- `UnitSpec.Conditioned` 是「这个单元有条件」的唯一判定；`in` 里没有 `left/op/right/negate`。
- 比较方式共 15 个（`FlowUnits.Compare.Ops`）：`equals` / `notEquals` / `contains` / `notContains` /
  `startsWith` / `endsWith` / `regex` / `isEmpty` / `isNotEmpty` / `greater` / `less` / `greaterOrEqual` /
  `lessOrEqual` / `isTrue` / `isFalse`。其中 `BinaryOps` 11 个需要右值：前 7 个文本比较与 `greater` / `less` /
  `greaterOrEqual` / `lessOrEqual`；`isEmpty` / `isNotEmpty` / `isTrue` / `isFalse` 是一元判断，不写右值。
- 显式否定「不等于 / 不包含 / 不为空 / 为假」保留为独立比较方式；条件行上的「取反」（`negate`）仍可用，
  作用于本行结论。`found` / `notFound` / `active` / `notActive` 不再单设，改用 `isTrue` / `isFalse`
  配合真值规则或成员路径判断。
- 引擎只调 `FlowUnits.Compare.Satisfied`（按行短路、空组不成立）；`isTrue` / `isFalse` 的真值：布尔按自身、
  数字非 0、列表 / 对象非空，对象成员按 `active` → `found` → `flag` 优先级取（都没有再看对象是否非空），
  文本只认 true/false/1/0/yes/no/on/off，其余文本报错（提示改用「不为空」）。
  对象同时带 `active` / `found` 时用变量成员路径 `${obj.active}` / `${obj.found}` 判具体成员（`StepArg` 支持 `a.b[0]`）。
- 「如果」支持 `elif…`：`Step.Then` 是第一支，`Step.Elif` 是一串分支，`Step.Else` 可选。
  编辑器的「否则如果」、`ProgramWalker` 的 `/elif1`、`StepText` 的 `elif` 都在这一份列表上。
- 条件组不做嵌套分组：`A 且 (B 或 C)` 用嵌套「如果」；步骤文本写 `left=… op=… negate=true`。

## 5. 子动作

`Core/Actions/SubActionStore.cs`：`subactions/<id>.json` + `subactions/<id>/files/`，
一个子动作一个定义文件（文件名就是 Id），素材跟着它自己走。

- **动作内子动作**：`ActionProgram.subActions[]`，只属于这个动作，随动作保存 / 备份 / 分享；
  `id` 是动作内 slug（如 `print`），不是全局 ULID。`sub.run` 解析时本地优先，找不到再查全局库。
  编辑器里右键步骤 →「调用子动作」的选择器分「动作内 / 全局」两组。
- **暂存区里的子动作草稿**：草稿动作（试运行、编辑器里的草稿、面板卡片、内联跑草稿）解析顺序是
  **动作内 → 子动作草稿 → 正式库**，同 id 时草稿优先，所以试运行能跑到还没采纳的改动。
  正式动作永远只看正式库（资源根不在 `staging/` 下就不认草稿）。
  这类步骤的校验会出一条 warning「引用的是暂存区里的子动作草稿」；采纳动作草稿前必须先把被引用的
  子动作草稿采纳掉（否则正式动作里会指向不存在或不一致的子动作），删除被引用的子动作草稿也会被拦住。
- **公共子动作**：没有嵌套、没有别名。参数名 = 输入变量名，输出按 `out` 写回。
- **输入参数的必填与说明**：`variables[]` 里方向为 `input` 的项可写 `required`（缺省 `false`）与
  `description`（可选，缺省空串）；JSON 不写这两项就是非必填、无说明。判定规则统一收在
  `Core/Actions/SubActionParams.cs`，编辑器右栏、静态校验、运行时共用：
  - 必填检查覆盖静态校验与运行时（`ActionEngine.RunSubAction`，界面事件 / `CallSub` / HTTP 路由 /
    子动作草稿试跑也走同一口径）：缺值或显式空值报错并点名参数；`${变量}` 与变量引用在静态校验 / 编辑期
    视为已填；空文本 / 空列表 / 空对象算空，数字 `0` 与布尔 `false` 不算空。
  - 默认值口径：调用时没传该参数，声明的非空 `Default` 可兜底；没有 `Default` 或默认值为空算缺失；
    显式传空值覆盖默认值仍算缺失（必填数字没默认值、没传值时不会拿 `0` 兜底）。
  - 静态校验：必填缺失或显式空字面量报 `error`（`缺少必填参数「…」` / `必填参数「…」还是空的`）；
    非必填且无默认值仍保留原 `warning`。运行时抛 `Precondition`：
    `子动作「名称」缺少必填参数：参数名…`。
  - 编辑器「调用子动作」右栏按输入变量生成参数行（必填星标、说明、缺失提示），见
    [action-editor.md](action-editor.md) 与 [params.md](params.md#9-动作参数)。
- **资源根按作用域切换**：动作内子动作继承调用方 `files/`；公共子动作进入自己的
  `subactions/<id>/files/`，返回后恢复调用方。相对路径永远按当前作用域的根解析，不会借用调用方素材。
- **内置变量**：`__files` = 当前作用域的资源根（绝对路径），文件类单元需要读组件素材时先拼
  `${__files}/records.json`；`__resources` = 用户资源目录 `resources/` 的绝对路径（跨动作共用素材）。
  用户不能声明或赋值它们（见 `Core/Actions/ActionVariables.cs`）。
- `flow.return` 在两种子动作里都合法；`break` / `continue` 不许穿透到调用方。
- 试运行走 `SubActionRunner`，`ResourceRoot` 是子动作自己的 `files/`。
- 子动作 ↔ 动作互转走 `SubActionTransfer`：只搬变量与步骤，变量方向一律 `local`，不搬 Id；
  `files/` 由调用方在保存时整体复制。
- 落盘归宿主（`SubActionBridge` / `SubActionHost`）；带素材保存时由宿主先写临时目录再替换。

## 5.5 用户界面（`ui.xaml`）

`Features/Units/Ui/UserXamlUnit.cs` + `Features/UserUi/`：用户写一段 XAML，窗口在**宿主**（asInvoker）
渲染，事件逻辑回到**执行器**调用同一动作里的子动作。

- 输入：`xaml`（Raw，根必须是 `<Window>`）或 `xamlFile`（相对资源根的 `.xaml` 文件，写
  `files/ui.xaml` 与 `ui.xaml` 都认；两者都给时文件优先，都空是校验错误）、`data`（窗口键=变量名，
  一行一个或 JSON 对象；空 = 同名变量全部带入）、`mode`（`wait` / `show` / `close`）、
  `key`（同键只留一扇，默认动作 Id）、`tickMs` / `tickAction`。
  文件里的 `sub:` 与内联的一样进引用索引：删子动作 / 导出依赖 / 改 id 与名字都会跟着走。
- 输出：`result`（关窗时的整份窗口状态）、`closed`。
- 事件属性：`lt:Att.Action="sub:print"`，默认按控件推断事件；要别的写 `lt:Att.Event="doubleclick"`
  （支持 click / doubleclick / selectionchanged / textchanged / checked / unchecked / valuechanged /
  loaded / keydown / keyup / drop / mousewheel）。
- 连点合并：`lt:Att.Debounce="300"` 让同一控件同一种动作型事件（click / doubleclick / drop / checked /
  unchecked）在 300ms 内只跑第一下；默认 `0` = 每个都执行。需要「连点转三次」的按钮别加。
- 事件队列：一条串行 worker，入队规则不是 FIFO。
  - 点击 / 双击 / 拖入 / 勾选 / 关闭：进优先队列，**每个都执行**，顺序不变。
  - textchanged / valuechanged / selectionchanged / mousewheel：同一控件同一动作只留**最新一条**，
    中间值直接跳过（输入框连续打字不会把每一下都跑一遍子动作）。
  - tick：只留**一拍**，而且只在没有点击 / 输入等着时才跑——慢 tick 不会把用户操作挤到后面。
  - 优先队列封顶 256 条，溢出丢最旧的并写日志；合并槽和 tick 槽各自最多一条。
- DSL 一条属性只做一件事：`close`、`close:key`、`sub:子动作`、`set:key=value`。
- `sub:` 与 `tickAction` **同时接受动作内子动作的 id 和名字**（id 优先）。名字只在动作内查：公共子动作库
  按 ULID，不按名字找。同一个动作里两个子动作同名 = 歧义，校验 / 运行期都直接报错并列出候选 id，不按先后挑。
  改名字时编辑器会把按名字写的 `sub:旧名` / `tickAction` 同步改到新名字；按 id 写的引用不动。
- 事件子动作用得到的额外输入（声明了才收得到）：`uiControl` / `uiKind` / `uiValue` / `uiIndex` /
  `uiFiles`（拖入的文件路径）/ `uiKey`（键盘事件，形如 `Ctrl+V`，修饰键顺序固定 Ctrl→Shift→Alt→Win）。
- `output` 变量合并回窗口状态并立即 `ui.window.patch`。事件调用会先把窗口里**所有同名变量**带进子动作
  （输入只读、输出合并回去），所以「在事件里改 `图片`」只要把它声明成 `output`，不用再编一对 `图片 / 图片新`。
- `ui.window.patch` 对列表**原地同步**（不重建 `ItemsSource`），应用期间不回发事件、也不让控件把临时值写回状态；
  列表项被替换时由绑定的下标把选中拉回去，避免「旋转」这类更新把窗口卷进「补丁 → 选择事件 → 补丁」的回环。
- 事件子动作失败会在宿主弹错误提示（带事件名与异常），不再只写日志。
- `show` 模式的动作跑完之后窗口还开着：事件子动作改用**会话自己的运行状态**（独立取消令牌，
  不占动作那次运行的步数 / 时长预算），所以不会因为动作收尾释放令牌而报
  `CancellationTokenSource has been disposed`；会话停止时跟着取消。
- 主题：用户窗口自动合并 `Modern.xaml` + `LTools.Ui/Themes/Ui.xaml`；不带 `Style` 的
  `Button` / `TextBox` / `ListBox` / `RadioButton` / `TabControl` / `TabItem` / `ProgressBar` 已跟随主题，
  工具条按钮用 `LtToolbarButton`（主按钮 `BtnPrimary`、次按钮 `BtnGhost`）。`Window.Resources` 可直接写
  隐式 `Style` / `DataTemplate` / 转换器，也支持显式 `ResourceDictionary` 与手动合并主题（不重复注入）。
  组件（含 `ui:Switch` / `ui:Callout`）、附加属性（`lt:Att.Placeholder` 仅 `TextBox` 占位、
  `lt:Att.DragMove` 无边框窗口拖动；仅拖动，无缩放 / 贴靠）、`ui:Icon` 字体回退（Fluent → MDL2）、主题键、
  键控样式、官方模板清单与写法见 [ui-kit.md](ui-kit.md)。
- 链路：执行器 → 宿主 `ui.window.open` / `ui.window.close` / `ui.window.patch`；
  宿主 → 执行器 `ui.window.event` / `ui.window.closed`。宿主没连上时**明确失败**，不降级。
- 窗口都非模态；停止热键关窗并中止运行。等待窗口期间走 `ActionRunState.WaitForUser()`：
  不计 30 分钟运行上限、不报慢步骤，屏幕顶部的运行指示器收起（用户自己的窗口就是反馈）。
- `show` 模式：打开后动作继续跑后面的步骤，窗口留在桌面上。窗口事件在**动作跑完之前只排队**
  （避免事件子动作和步骤线程同时碰同一份运行状态）；动作结束后才开始执行，直到用户关窗。
  关窗时丢掉还没开始跑的事件，只等正在执行的那一条（最多 3 秒）；`wait` 模式同理。
- XAML 只放行 WPF + `LTools.Features.UserUi` / `LTools.UiKit`（程序集 `LTools.Ui`）：拒绝 `x:Class` / `x:Code` / `x:Static` /
  未知 `clr-namespace`；拒绝 `WebBrowser` / `Frame` / `MediaElement` / `Hyperlink` 与远程 / 文件 URI 字面量；
  单份 XAML 上限 512 KB；加载后按程序集再校验一遍可视树。主题资源在解析前注入窗口。
- `DataTemplate` / `ContextMenu` / `Popup` / `ToolTip` 内元素不在构造期逻辑树，`lt:Att.Action` 不保证触发；
  模板与文档明确限制：列表用列表级 `selectionchanged` + 外部按钮，不逐项放事件。

## 6. 校验

`ActionValidator` 与引擎共用 `StepBody`（子步骤归属）与可见性判定。

- `out` 的键必须是该单元 `Outputs` 里的键（拼错 = error）。
- 当前选项不支持的参数 = warning；枚举 / 多选参数填了变量或取值 = error。
- `flow.return` 出现在动作里 = error；子动作输出变量没人赋值 = warning；自调用成环按「正在写的这一份」算。
- `ui.xaml` 的 XAML（或 `xamlFile` 读到的文件）要能过净化（XML / 白名单 / 外部资源字典 / 禁用元素与 URI /
  512 KB 大小上限），`xaml` 与
  `xamlFile` 至少一个；`sub:` 与 `tickAction` 引用的子动作必须存在、同名必须唯一；
  变量拼出来的 XAML 到运行期才知道，静态不猜。
- 结果是可点击诊断列表（见 [action-editor.md](action-editor.md)），不是弹框。

## 7. 步骤文本（DSL）

`Core/Actions/StepText.cs` 是唯一实现（`Write` / `TryParse`）；落盘仍是 `action.json`，DSL 只是交换格式。
一个语义一个家：一行在 `StepText`，整份在 `ProgramText`；文档与知识页只写用法，不复述格式定义。

```text
flow.if left=${计数} op="greaterOrEqual" right=3
    ui.toast text="完成"
elif
    ui.toast text="继续"
else
    flow.stop
```

```text
flow.parallel wait=all timeoutMs=0
    branch "登录" out.savedToken=token
        flow.set name=token value="abc"
    branch "等待"
        flow.delay ms=1000
```

```text
flow.group title="后台" async=true
    flow.delay ms=1000
```

- 参数按 `InputSpec` 顺序写；声明外的键按名字排序；输出按键排序 → 同一份动作每次写出来完全一样。
- 文本用 JSON 字符串（中文不转义）；列表 / 对象写紧凑 JSON；`${名}` = 变量。
- `branch` 只能缩进在「并行」步骤下，第一行是分支名（JSON 字符串；省掉 = 未命名），后面跟若干
  `out.父变量=分支变量`；分支体再缩进一层。`branch` 行不是步骤，不参与步号。
- `@note` / `@disabled` / `@onFail=continue` / `@delay` / `@retry` / `@retryDelay` / `@retryOn` 是步骤附加属性；
  显式写出的四个选项属性就是覆盖动作级默认（即使值等于旧默认值也写），没写 = 跟随动作默认。
- 整份动作文本的动作头可写 `stepDefaults={"onFail":"continue","delayMs":120,"retry":2,"retryDelayMs":700}`
  （只写非默认字段，固定顺序 `onFail / delayMs / retry / retryDelayMs`；缺省即默认值）；见 7.1。
- 读要宽容（公共缩进、空行、注释、顺序），但缩进与 `else` 用栈严格归属；未知单元照读照写。
- 编辑器「复制为文本」把**引用文件的长文本**换成文件内容再写（`script.action.sourceFile` /
  `script.csharp` 等 `codeFile` / `ui.xaml.xamlFile` / `script.dotnet.file`）：粘贴到别的动作后不断链，
  文本里是自足的内联内容；读不到 / 路径越界就保留原路径，不阻断复制。`StepText.Write` 不加读取器时
  仍是原样写出（`ProgramText` / 保存路径不受影响）。
- 改语法只改 `StepText`，并跑冒烟里的往返断言（含真实动作库逐份往返）。

### 7.1 整份动作文本（MCP）

`Core/Actions/ProgramText.cs` 在 `StepText` 外面补一层「整份动作」：动作头 + 变量 + steps + 动作内子动作。
MCP 的 `staging_read` / `staging_write(text)` / `staging_create(text)` 用它：文本是 AI 的唯一编辑形态，
落盘仍是 `program.json`（由程序从文本生成，不手写）。

```text
[action] name="剪贴板去空格"
[variables]
var raw: text = ""
var clean: text = "" @label="干净文本"
[steps]
clipboard operation="readText" -> text=raw
text operation="trim" text=${raw} -> text=clean
[sub print] name="打印"
[variables]
var 张数: number = 1 @direction=input
[steps]
ui.toast text="打印 ${张数} 份"
```

- 节头只有 `[action]` / `[variables]` / `[steps]` / `[sub 名字]`；变量一行一个
  `var 键: 类型 = 默认值 @label=… @description=… @options=… @direction=input @multiLine @required`。
  子动作的输入变量用 `@required` 声明必填、`@description` 写说明（见 §5）。
- 动作头只写非默认字段（`id / icon / description / resident / restart / restartBackoffMs / onRepeat / onRepeatAction / stepDefaults`），
  所以同一份动作每次写出的文本完全一样；写出 → 解析 → 再写出必须一字不差。
  `onRepeat` 只认 `notify` / `ignore` / `action`（默认 `notify` 省略，非法值解析报错）；`onRepeatAction` 只写非空值。
  例：[action] name="常驻设置" resident=true onRepeat=action onRepeatAction="01b3k7m9p2q4r6s8t0v2w4x6y8"。
  `stepDefaults` 是非默认的动作级默认步骤选项（JSON 对象，只含 `onFail` / `delayMs` / `retry` / `retryDelayMs`）。
- MCP 只收整份动作文本：第一个非注释行必须是 `[action]`（子动作草稿也是）。
- `ProgramText` 不碰执行器；它只做 `ActionProgram` 与文本之间的交换。

## 8. 动作参数

- 面板 / 快捷键 / 悬浮 / 编辑器试运行在运行前弹 `ParamInputDialog`，只问变量表里**方向 = 输入**的变量。
- 值经 `ActionRunOptions.InitialVariables` 注入，引擎只覆盖已声明的同名变量并按类型 Coerce。
- **自动触发不弹窗**（四参 `RunRef` 不经过这里）。问参数必须在 UI 线程，且 `HotkeyRegistry.Suspended`。
- 记忆在 `state/action-params.json`（按动作 Id 整组替换），删动作时 `Forget`。
- 「这个动作要填参数」的文案只有 `ActionParams.Describe` 一处，磁贴 / 悬浮 / 动作管理 / 选择器预览共用。

## 9. 存储

见 [storage.md](storage.md)：`actions/<id>/action.json` + `files/` + `history/`；写入口 `ActionStore`；
自动快照只在 `ActionStore.WriteIfChanged` 一处；删除走 `ActionRemoval`（顺序固定）。
动作组只存动作 Id 引用：删除动作时同链路清掉动作组引用，启动修复清悬空成员（空组保留），引用位置显示
`动作组 · 组名`；动作组可整组导出 / 导入自包含 `.ltag` 包（含成员、`run.start` 依赖、公共子动作闭包与自定义图标，
不含热键 / 触发 / 面板 / 令牌 / `resources/`），详见 [action-groups.md](action-groups.md)。

## 10. 硬约束

- **一个模块一个动作单元**：一个功能模块 = 一个 `IStepUnit`，模块内的操作全部放在唯一 `operation` 枚举参数里；
  新增能力优先给模块单元加一个 operation，只有新模块才新增 `IStepUnit`。操作级元数据（可见参数 / 输出集合 /
  Kind / RequiresHuman / 失败性质 / 可 probe / 关键词 / 示例）由 `OperationSpec` 声明表作为唯一来源，不另写第二份。
- 显式例外保持独立（共 41 个）：流程与运行原语（`flow.*` / `run.*` / `sub.run`）、脚本运行时（`script.*`）、
  通用 UI 交互原语（`ui.select` 与 `ui.selectMany` 保持分离）、`input.macro`、`input.sendText`、`input.readSelection`、
  `input.clickImage`、`input.clickText`、`server.http`。
- 别往 `ActionExecutor` 加按类型分支；别在 UI 里另写「可变参数 / 输出类型 / 变量中文名」的第二份实现。
- 校验按当前 operation：未知 operation 是 error；输出按该操作声明的输出集合校验；必填 / 可见性沿用同一份 `VisibilityModel`。
- 旧式（未声明 `Operations`）单元在 P0 过渡期按单元级字段回落；P1/P2 合并模块时按映射表迁移，不保留运行期旧 key 别名。
  离线一次性转换工具的实现与用法见 [unit-conversion.md](unit-conversion.md)。
- 改引擎 / 校验器 / `StepText` / 单元声明时先加 `--selftest` 断言。
