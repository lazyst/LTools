# 键鼠回放

一句话：**一段录制就是「键鼠回放」步骤里的一个文本参数；键鼠回放是一个简单动作（1 步 `input.macro`），也可以是组合动作里的一步。**

没有宏文件、没有宏清单、没有 Id 引用：数据内联在步骤的 `data` 里，复制动作 / 复制步骤就是复制文本，
删动作就是删数据，不存在孤儿文件与引用回收。

## 1. 数据

`Features/MacroTypes.cs`：

- `MacroData`：`DurationMs` + 录制时虚拟桌面矩形（左 / 上 / 宽 / 高）+ `List<MacroEvent>`。
- `MacroEvent`：`TimeMs` / `Kind` / `Vk` / `X` / `Y` / `Data` / `Flags`（struct，录制回调里高频追加）。
- 编码（`Serialize` / `Parse`）是一段紧凑文本，第一行 `v1 时长 左,上,宽,高`，
  之后每行 `时间 类型 虚键 x y 数据 标志`。解析用 span、不分配；残行跳过，能放多少放多少；
  头里的时长是 0 时退到最后一个事件的时间。空 / 认不出 = `null`。
- 超过 `MacroData.TooLargeChars`（2,000,000 字符）时校验器给 warning：动作文件与历史都会很大。

`configs/macros.json` 只剩**设置**（`MacroConfig`：开关 / 三个热键 / 采样 / 上限 / 回放默认值），
由 `MacroSettings` 读进运行期缓存，供钩子回调只读访问。三个热键都有 CapsLock 前缀子段的解析结果
（`RecordHotkeyCapsLock` / `PlaybackStopCapsLock` / `ResidentStopCapsLock`），默认分别是
`capslock+f2`（录制）、`capslock+f3`（停普通动作 + 宏回放）、`capslock+f4`（只停常驻动作）。

## 2. 录制

- 入口只有 `MacroRecorder`（执行器里，要钩子）：
  - `Start()` / `Toggle()`：热键、托盘、面板菜单 —— 录完**新建一个键鼠回放动作**。
  - `StartForStep(ticket)`：动作编辑器里「录制 / 重新录制」—— 录完把数据交给那一步。
- 透明录制（默认）：钩子只观察放行，跳过 CapsLock、热键、鼠标手势；与操作指南录制互斥。
- `MacroConfig.KeepHotkeysWhileRecording`（设置 → 录制与回放 →「键鼠回放」）打开后，录制期间 CapsLock 与已绑定
  LTools 热键照常工作：被 LTools 吃掉的键**不录进宏**，其余键照旧录；鼠标手势仍透明。
  默认关闭，录到的输入与目标程序实际收到的一致。
- 停止 = 录制热键 / 界面按钮。`Stop` 不落盘，只触发 `Recorded(MacroRecordResult)`：
  结果里带 `Data` / `Target`（`Action` / `Step`）/ `Ticket`。
- 录制中顶部的状态条 `RecordingIndicatorWindow` 受设置 → 通用 →「运行提示 → 显示顶部运行提示」
  （`ShowRunIndicator`，默认开）控制；关掉后录制照常进行，没有顶部窗，按录制热键或托盘菜单
  「停止录制键鼠回放」结束（托盘菜单文字会随录制状态变化），开着的编辑器 / 简单动作表单仍显示录制中。
  开关切换经执行器配置热更新即时隐藏 / 恢复，不需要重启。
- 拒绝录制（回放停用 / 正在回放 / 有动作运行 / 正在录指南）与没录到内容用 Toast warning（`LongMs`，key `macro:record`）说明原因，不再用跟随鼠标短提示；录制完成挂成动作后仍有 `macro:saved` 结果提示（带「打开键鼠回放设置」）。
- 按键所有权（`Hooks/HookKeyOwnership`）：透明录制中按下的 CapsLock 归录制（吞掉、不录进宏，抬起成对吞掉；
  停止后才松开也一样）；录制开始前就按住的 CapsLock 归 `CapsLockStateMachine`，录制中松开仍送回状态机收尾并清
  `CapsLockIsDown`。录制热键、停止热键等吞掉的 keydown 都由同一张表负责自动重复与配对 keyup
  （命中快捷键的键配对 keyup 照吞、自动重复交回热键分发按和弦策略决定是否再触发），
  模式切换（开始 / 停止录制）不会漏成半截按键；停止后 CapsLock 物理 / 逻辑状态与系统一致，其他键照常放行。
- 生命周期（`RecordingStarted` / `RecordingStopped` / `Recorded`）是**广播**：热键发起的录制，
  开着的编辑器同样要跟着让开；订阅者一律经 `MacroRecording`（进程无关的那一层）再 `Ui.Post` 摸窗口。
- 「让开」= **最小化**（`RecordingStepAside`），不能 `Hide()`：模态窗口一隐藏，`ShowDialog` 当场结束，
  之后 `Show()` 出来的是非模态窗口，确定 / 取消里设 `DialogResult` 抛异常被宿主吞掉 →
  「点了取消关不掉、只剩 ✕」。录制结束按让开前的状态还原（原来是最大化就还原最大化）。

### 两条回传路径

| 发起方 | 路径 |
| --- | --- |
| 热键 / 托盘 / 面板（`Action`） | `App.OnMacroRecorded` → `MacroAction.Attach` + `PlaceOnPanel` → toast |
| 编辑器那一步（`Step`，宿主里） | `MacroRecorder` → `MacroHost` → 链路 `macro.recorded`（带票号）→ `MacroBridge` → `MacroRecording.Recorded` → `MacroDataArgEditor` 认领 |

票号由发起方生成、原样带回：**只有生成它的那个编辑器 / 那一步认领**，别的窗口看到的是「有人录了一段」而已。

## 3. 回放

- 步骤单元 `input.macro`（`Features/Units/Input/MacroUnit.cs`）：参数 `data`（`InputEditor.macroData`，
  必填）/ `speed` / `loops` / `gapMs` / `countdownMs` / `content`。没有数据 = `ActionErrors.Precondition`（这一跑不了）。
- `MacroPlayer.PlaySync(data, playback[, resident])`：按时间戳注入。停止走 `StopKeyRouter` 的**普通停止键**
  （默认 `CapsLock+F3`，与普通动作共用）；常驻停止键（`CapsLock+F4`）只停 `resident: true` 的那段回放，
  不会误停普通动作里的宏。`resident` 由 `StepContext.Resident`（本次运行为常驻）传入。
  回放本身不弹「键鼠回放中」提示（动作步骤有运行指示器，试放也是用户主动发起）；只有停止热键被别的程序占用时才会提示。
  回放倒计时与顶部运行提示同样受 `ShowRunIndicator` 总开关控制；关闭后整条 `RecordingIndicatorWindow` 不显示，回放照常进行。
  顶部运行指示器在运行 / 回放期间对鼠标命中透明（宏回放期间整窗强制穿透），录制的点击会落到下层窗口。
- 坐标按「录制时桌面矩形 → 当前虚拟桌面」等比换算；没记录尺寸的数据（0）按原坐标放。
- 整段回放占住 `InputGate`；每个事件也照常进闸。
- 「回放内容」（全部 / 仅键盘 / 仅鼠标）**只在回放侧过滤**：唯一实现 `MacroPlaybackContents`，
  唯一过滤点 `MacroPlayer.PlayCore`。录制永远整段录，过滤后一条不剩要明确报「没有键盘 / 鼠标事件」。
- 循环 `loops`，`-1` = 无限（按停止热键结束）；两轮之间先补足录制末尾静默，再按 `gapMs`（循环间隔，真实时间、不随速度缩放）多等一会儿。
- 试放：`MacroPlaybackRunner.PlayAction(actionId)`（面板磁贴右键「▶ 试放」）；它不写运行历史、不进重试。

`MacroPlayback`（record struct）就是这几个参数，`Normalized()` 负责夹区间：

| 字段 | 合法区间 | 默认 |
| --- | --- | --- |
| `Speed` | 0.1–5 | 1 |
| `Loops` | 1–99，`-1` = 无限 | 1 |
| `GapMs` | 0–60,000 | 0 |
| `CountdownMs` | 0–10,000 | 0 |
| `Content` | 全部 / 仅键盘 / 仅鼠标 | 全部 |

## 4. 设置只是初值

`MacroView`（设置 → 录制与回放 →「键鼠回放」）改的是**全局默认**：录制新数据时由 `MacroPlayback.FromSettings()`
写进那一步，之后改设置**不影响已有步骤**。每段的微调都在动作自己的表单（简单动作表单 / 那一步的参数）上。

## 5. 键鼠回放 ↔ 动作

- **键鼠回放是简单动作**：`SimpleActions.ReplayMacro`（`SimpleKind = "replayMacro"`），
  单元 `input.macro`，参数 `data` / `speed` / `loops` / `gapMs` / `countdownMs` / `content`。
  面板 / 动作管理里的「编辑」走 `SimpleActionDialog`（数据行 + 回放参数），与「打开网址」同一条路。
- 要加步骤 / 变量 / 分支：先「转换为组合动作」（清掉 `SimpleKind`），进三栏编辑器；
  之后它就是普通组合动作，`input.macro` 只是其中一步。
- `MacroAction.IsMacro` / `StepOf`：结构判定（单步 + `input.macro`），给界面用（回放卡片、摘要、试放、重录横幅）。
- `MacroAction.DataOf` / `PlaybackOf` / `ProgramFor(data, playback)`：动作 ↔ 数据的唯一桥梁。
- `MacroAction.Attach(data, name)`：新建**简单动作**（数据 + `FromSettings()` 初值 + `SimpleKind`）并放进面板当前场景第一个分组。
- 组合动作里要用别的键鼠回放数据：**从宏动作读取（复制文本）**，不是引用；之后各改各的。
- 不做旧数据迁移：老 `macroId` 步骤解析不出数据，显示「还没有录制数据」，重录即可。

## 6. 界面

- **简单动作表单**（`Views/SimpleActionDialog`，键鼠回放这一支）：名称、录制数据（摘要 +「● 录制」+「▾ 来源」）、
  速度 / 循环 / 倒计时 / 回放内容；录制期间窗口让开（最小化，见上一节），录完填回数据行。
- **组合编辑器**（转换为组合动作之后）：`data` 参数用 `Views/MacroDataPicker` 这一行（与简单动作表单同一份实现）；
  动作编辑器横幅（`ActionEditorWindow.Macro.cs`）显示数据摘要 + 回放参数，「重新录制」按票号写回 `data`。
- `Views/ActionEditor/MacroDataArgEditor.cs` 只是把 `MacroDataPicker` 接成参数编辑器的适配层。
- 面板磁贴右键：「▶ 试放」「● 录制键鼠回放…」。
- 设置 → 录制与回放 →「键鼠回放」：录制（含「录制时保留快捷键」）/ 回放默认值 / 高级（采样与上限）+ 去「热键 → 录制与停止热键」改三个全局热键。

## 7. 硬约束

- 生命周期事件是广播、不带 token；只有 `Recorded` 带票号，认领靠票号。
- 别在录制侧丢事件（录完改不回来）；别把回放数据另存一份（没有第二份来源）。
- 组装回放参数只有 `MacroAction.PlaybackOf` / `MacroPlayback.Normalized` 一处。
- MCP 配置读写 `macros` 域经 `MacroFileStore.Modify` 落盘：`hotkeyDefaultsVersion` 只读；三个热键按 `HotkeyChord.TryParse` 校验（非法 `chord_invalid`），留空回落默认并 warning `hotkey_defaulted`，互相重复只 warning `duplicate_hotkey`；与 `hotkeys.json` 启用绑定同键回 `reserved_hotkey`；范围 `countdownMs` 0–10000、`mouseSampleMs` 0–100、`mouseSamplePx` 0–20、`maxEvents` 1000–2000000、`defaultSpeed` 0.1–5、`loops` 1–99、`playbackContent` all / keyboard / mouse；录制 / 回放中写回 `busy`；写后 `ReloadRuntime`，失败不落盘。
- 验证：`--selftest --filter macro` + `tests/MacroPlaybackSmoke` + `tests/LinkSmoke`（录制命令往返）+ 真机回放。
