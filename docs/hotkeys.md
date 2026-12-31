# CapsLock、钩子与热键

一句话：**CapsLock 只有两种结局——轻按发 Esc、按住当修饰键；所有「要什么效果」都写成动作再绑热键。**

## 1. CapsLock

`Core/CapsLockStateMachine.cs` 只保留四件事：

- 轻按（按住期间没按别的键）→ 发 Esc；
- 按住 → `AppState.CapsLockIsDown = true`，配合其它键交给 `HotkeyRegistry` 匹配；
- 按住期间按了任何别的键 → `AppState.OtherKeyPressed = true`，松开时不再补 Esc；该键（含没绑定的组合）
  一律吞掉，不能退化成单独那个键。
- `Ctrl+CapsLock` 切灯；平时保持关闭，`WatchdogTick` / `ResyncLight` 收回。

**别再往里加手势。** 旧的「CapsLock + 鼠标」已改成内置功能 `common.windowPin`。

## 2. 钩子

`Hooks/` 是纯 P/Invoke，跑在 `HookDispatcher` 专用 STA 线程：

- 回调不碰 WPF、不 `Invoke` / 等 UI、不阻塞 >300ms；阻塞操作走后台线程。
- 键盘钩子忽略 `LLKHF_INJECTED`（防自注入递归）。
- 鼠标钩子按来源分类（`Hooks/MouseHook.cs` 的 `ClassifyMouseOrigin`，纯函数）：自身注入（`Win32.InjectionTag`）
  与带注入位且带非零未知 `dwExtraInfo` 的第三方自动化注入忽略；触控 / 笔（`0xFF5157xx`）、
  无标签注入（`dwExtraInfo == 0`，远程控制 / UU 的 `SendInput` 等）与已知真实输入值（`100` 等）
  按真实用户输入，进入右键长按 / 右键移动 / 短按还原 / 中键弹出、点外关闭、边缘滚轮、长截图滚轮观察与鼠标录制。
- 吞掉 keydown 必须吞掉配对 keyup：统一由 `Hooks/HookKeyOwnership` 记账（自动重复继续吞，配对 keyup 必吞）。
  CapsLock 的抬起按 keydown 时的所有者回送（状态机 / 录制 / 钩子屏蔽），跨模式切换不丢配对。
  例外是命中热键的键：记「归热键」——配对 keyup 照吞，系统自动重复 keydown 回到热键分发，
  由和弦策略决定是否再次触发（见下一节「长按」）。
- 前台进程 / 标题只在 `ForegroundAppCache` 的后台线程取；钩子只做字符串比较，取不到就放行。
- 热键录入期间 `HotkeyCapture.IsCapturing`：CapsLock 必须放行给录入框（否则录不出 `capslock+h`），
  录入结束由 `ResyncLight` 收拾一次灯。
- `MouseHook` 的手势职责只有面板鼠标弹出与屏幕边缘滚轮音量（`EdgeWheelVolume` / `EdgeWheelVolumeEdge`，
  按光标所在显示器的 `rcMonitor` 判边），外加面板 / 悬浮 / 贴图菜单的点外关闭。别再加写死的手势分支。
  面板鼠标弹出由 `PanelPopupGesture` 纯逻辑驱动：裸右键长按（`longPressEnabled`，默认开）、按住右键移动
  （`rightDragEnabled`，默认关，只在 `longPressThresholdMs` 长按阈值之前生效：移动 ≥ `rightDragThresholdPx`（4–24）物理像素触发；
  到阈值后移动失效，按长按开关规则处理）、
  鼠标中键（`middleClickEnabled`，默认关，面板未打开时按下立即弹出并成对吞 down/up）。总开关 `superPanel.enabled` 只管鼠标弹出方式，
  `CapsLock+T` / 托盘「打开超级面板」不受影响；两种右键方式都关时右键整组放行。
  「禁止弹出」名单内（`HookMirror.Blocked` 快照）的窗口右键 / 中键整组**原样放行**：down/up 都 `CallNextHookEx`，不吞、不注入、
  不进候选、不激活窗口；效果与关闭鼠标弹出总开关一致。中键在面板已打开、悬浮项 / 贴图（含隐藏手柄）与自有菜单上让路
  （`HookMirror.Float` / `HookMirror.Pin` 的窗口矩形快照）。
  右键长按 / 移动 / 短按还原与中键弹出对物理鼠标、触控 / 笔与远程无标签注入一视同仁；短按还原用的自身注入带 `Win32.InjectionTag`，
  按自身来源忽略，不会再次进入弹出候选或递归。

## 3. 热键

`configs/hotkeys.json` = 预设组 + 绑定 + 全局默认名单。绑定只存 `Chord`（规范化小写，如 `capslock+s`）+ `ActionId`。

- 匹配在透明分支之后、`CapsLockStateMachine.TryHandle` 之前；**修饰键精确匹配**，按「组顺序 → 绑定顺序」取第一条。
  命中吞键并投递动作；按住 CapsLock（修饰键模式）时没命中也要吞，避免退化成单独那个键；
  没按住 CapsLock 的未命中才照常下传。
- **长按自动重复**：同一按下的系统 repeat keydown 是否再触发只看 `HotkeyChord.RepeatsWhileHeld`——
  只认带 CapsLock 前缀且主键非修饰键（`capslock+s` / `capslock+left` 等）；首次 keydown 正常触发一次，
  后续系统 repeat keydown 按 Windows 键盘重复节奏继续触发同一绑定，松开即停。
  裸单键（`f8` / `a` / `space`）、不带 CapsLock 前缀的组合、主键是修饰键的组合与 CapsLock 自身仍一次按下只触发一次；
  修饰键（Shift / Ctrl / Alt / Win）长按不误触发。不额外起定时器，重复节奏跟随系统设置。
  停止热键 / 录制热键 / 透明录制 / 独占运行 / 录入 / 键盘注入事件仍按原口径吞掉或忽略，不走热键重复。
- 录制默认走透明分支（热键不介入）；打开「录制时保留快捷键」后，匹配被提到录制分支里：
  被 LTools 吃掉的键不进宏，其余键仍然只观察放行（见 `docs/macros.md`）。
- 单键（`f8` / `a` / `space`）合法：命中会吞掉那个键，风险提示只放在录入处（`IsBare` 时弹一次确认）。
- **按下锁存靠 keyup 清**：`HotkeyRegistry.KeyUp` 必须排在键盘注入过滤之后、所有会提前 return 的分支之前
  （自动化 / 录入 / 录制）。自动重复只有锁存还在（同一次按下未松开）才允许按和弦策略再触发，
  松开后迟到的 repeat 不触发；`TryFire` 内另有一层自愈。
- 从热键启动动作前 `AutomationRunner.PrepareToRun` 只清**残留** CapsLock 逻辑态；CapsLock 物理按住时保留
  `CapsLockIsDown` / 按下时间 / `OtherKeyPressed`，否则长按 repeat 与同一次按住里的其它组合键都匹配不到
  CapsLock 前缀，抬起也失去状态机收尾。
- 空 `Chord` 是合法状态（有动作、还没想好键）：显示「（未设置）」，不进命中表，不算冲突。
- 冲突：`FindConflicts` 只算已启用组里的重复组合键，两条都标红；不精确算两份范围是否重叠（宁可多报）。
- `HotkeyRegistry.Revision`：保存 / 导入 / 播种 / 删动作后 `Load` 递增，热键页只在落后时重建。

面板磁贴右键「绑定热键」走同一个录入框（动作预填）：动作已有绑定就改那一条，否则新建一条落
「我的热键」（组不存在就建）。写盘只经 `Features/Hotkeys/HotkeyOps.Save`（读磁盘 → 只改这一条 →
只写 `hotkeys.json`），写完 `HotkeyRegistry.Load`。同一组合键被占用时确认后两条并存：不替换、
不删旧绑定。管理（排序 / 启停 / 删除 / 搬组）只在热键页。

录入框底部「删除热键绑定」是红色危险按钮（`BtnGhostDanger`，只有当前动作已有绑定才显示；动作切换 /
删除后立即刷新显隐）：点击先确认「删除该动作的全部 N 条热键绑定……动作本身、其它动作的绑定和预设组都会保留」，
确认后经 `HotkeyOps.DeleteForAction` 跨所有预设组删光该动作的绑定（组本身保留，不留空绑定），
`HotkeyRegistry.Load` + `ConfigStore.NotifyChanged`，已打开的热键页立即 `Reload` 同步；取消一个字都不写；
删除成功后对话框关闭（`HotkeyEditDialog.Show` 返回 `EditDialogOutcome.Deleted` 与实际删除条数）。

键鼠回放的三个全局热键（`MacroSettings`，存在 `configs/macros.json`）走同一套 `HotkeyChord` 解析，
默认 `CapsLock+F2`（录制）/ `CapsLock+F3`（停普通动作 + 宏回放）/ `CapsLock+F4`（只停常驻动作）：

- CapsLock 前缀**不交给 `RegisterHotKey`**（系统不认，硬注册会抢走裸 F2/F3/F4），只由键盘钩子匹配：
  录制热键在 `MacroRecorder.HandleHotkey`，停止热键在 `StopKeyRouter`。
- 匹配 CapsLock 用键盘钩子记下的物理按下态（`AppState.CapsLockPhysicallyDown`，键盘注入事件不参与），
  再用 `GetAsyncKeyState(VkCapital)` 兜底：录制 / 独占运行期间 CapsLock 被吞掉、状态机上的
  「按下」标记不更新，靠状态机会让停止键失灵。
- 非 CapsLock 的自定义组合仍在运行期间 `RegisterHotKey` 一份兜底（`MacroHotkey`）；
  停止普通与停止常驻是两个独立的注册 id，不互相注销。
- 停止热键也做**精确**匹配：修饰键多按不算，`F4` 与 `CapsLock+F4` 互不顶替。
  `RegisterHotKey` 不认 CapsLock，所以同一主键已有 CapsLock 组合时不再注册裸键，交给钩子区分。
- 旧默认（`ctrl+f2` / `ctrl+f3`）由 `MacroSettings.MigrateLegacyDefaults` 一次性迁移：
  只改仍等于旧默认（或空）的值，`HotkeyDefaultsVersion` 记一次；用户自定义过的保持不动。

## 4. 生效范围

优先级 **绑定 > 组 > 全局默认**（`AppFilterMatch.Allows`）：

- 绑定自己设了范围就只按绑定；「跟随组」才看组；组「跟随全局默认」才落到全局名单。
- 组的「所有窗口」= 组内绑定不看全局名单。
- 编辑 UI 只有 `Views/Controls/AppScopeEditor`（绑定与组共用，第一档文案由调用方给）。
- 名单是「一行一个输入框 + 每行一个删除」：加行 / 点选 / Enter 都只往列表加一行，唯一删除入口是行尾 ✕
  （所以行内输入框要关 `TextBoxClear`）。
- 不硬排除 LTools 自己的窗口；默认「所有窗口」时快捷键在自己的窗口里也生效。要挡就写进名单
  （`LTools.exe` / 标题 / 类名），别加 `IsOwnWindow` 短路。

## 5. 录入

- 组合键录入：`Views/HotkeyEditDialog` 自己的录制框（支持 `capslock` 前缀），显示 `HotkeyChord.Format`、存 `Normalize`。
- 其它录入框（模拟按键、截图快捷键）共用 `HotkeyCapture`，它们不支持 capslock 前缀，
  按到 CapsLock 要明确提示「不支持 CapsLock」，不能静默录成别的键。
- 宏的三个热键（录制 / 停止普通 / 停止常驻）用 `HotkeyCapture.Attach(..., allowCapsLock: true)`：
  先按住 CapsLock 再按主键就录成 `capslock+…`，与「热键」页的写法一致。
- 录入框在宿主、钩子在执行器：`HotkeyCapture.Publish()` 在「要不要让路」变化时经 `input.capture` 推过去；
  断开链路要 `ResetRemote()`。新的录入 UI 走 `HotkeyCapture.Attach` 或 `PushSuspend` / `PopSuspend`，
  **别只写 `HotkeyRegistry.Suspended`**（那是进程内开关）。

## 6. 播种

`Features/HotkeySeeding`（`SeedVersion = 3`）：首次启动写入「CapsLock 经典」组并记版本，用户删掉的条目不会因重启回来。

- 20 条全部是内置功能引用（`ltools.panel` / `ltools.note` / `common.quickSearch` / `common.magnifier` /
  `ltools.settings` + 光标移动 / 文本选择 / 删除与撤销 15 条），**不生成任何动作**。
- `CapsLock+Space` 故意留空。
- 内置组不可删除（`HotkeyGroup.BuiltIn` + `HotkeySeeding.IsBuiltInGroup`）；`StampBuiltIns` 给老配置补标记（幂等）。

## 7. 设置页

「热键」是二级分组，三个子页：

- `hotkeys-groups`：预设组 + 热键表（默认）。表格每列写 `MinWidth`，启用勾选框在 `PreviewMouseLeftButtonDown`
  里先 `cell.Focus()`，否则第一次点不到；`BindingRow` 实现 `INotifyPropertyChanged`，点击即写回 + 保存。
- `hotkeys-macro`：「录制与停止热键」子页，录制 / 停止普通 / 停止常驻三个全局热键（唯一写入口 `MacroSettings.SaveAndReload`）。
- `hotkeys-capture`：截图 / 延时 / 录屏入口与已绑摘要。

### 7.1 移到其他预设组

- 入口只有一处：**右键绑定行** → 「移到其他预设组 ▸」→ 点组名。不做拖拽版本（同一语义一种写法）。
- 候选组每次从当前配置现算（`HotkeyOps.MoveTargets`）：**当前组不列**、**内置组不列**，组增删后菜单跟着变。
  内置组是播种出来的内容，不接收移入；要放进内置组就在那一组里「添加热键…」（新增 / 改绑照旧）。
- 移动**只改归属**：组合键 / 动作或功能 / 作用范围 / 备注 / 启用状态 / Id 全不变，条目总数也不变。
- 多选（Ctrl / Shift 点行）一次移一批；移完切到目标组，并把刚移过去的那几条选中。
- 目标组里已有同一个组合键时先确认「仍然保存」（`HotkeyOps.MoveConflictText`，口径同热键页标红：
  只算目标组里启用着的同键条目）。确认后**两条并存**，不替换、不删目标组那条；取消则一个字节都不动。
- 写盘只经 `HotkeyOps.Move`（`HotkeyStore.Modify` → `HotkeyRegistry.Load`），钩子下一按就按新组顺序匹配。

设置里统一叫「热键」；「覆盖层内快捷键」是另一个概念（在截图 Pro 的常规页）。

## 8. 托盘双击与前台缓存

- 托盘左键双击按 `settings.json` 的 `TrayDoubleClick` 分发（`Core/TrayDoubleClickAction` 0–5，与下拉顺序一一对应）；
  `superpanel` 传父项 tag，由导航落到该组上次的子页；`macros` 直接打开「录制与回放 → 键鼠回放」。右键单击仍是托盘菜单
  （条目与顺序可在 设置 → 通用 →「托盘菜单」改，见 [tray.md](tray.md)）。
- `ForegroundAppCache`：`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 只负责通知换窗口，解析在后台线程；
  按窗口句柄去重（同一窗口的补解析 / 重复事件不再通知）。

## 9. MCP 配置读写（`ltools_config_get / ltools_config_patch`）

标签 `hotkeys`（整份 `hotkeys.json` 的规范化 camelCase 视图；写前严格读、可带 `expectedRevision` 做 CAS），写入口经
`HotkeyStore.Modify` 与共享的 `Features/Hotkeys/HotkeyRules` 校验 / 归一，成功后 `HotkeyRegistry.Load` 立即生效并通知配置变化，
任一失败整批零落盘。

- 预设组：`/groups/-` 新建、`/groups/@组` 改删、`move` 排序；字段 `name / enabled / scope / filter`；`defaultScope / defaultFilter` 可改。
- 绑定：`/groups/@组/bindings/-` 新建，`/groups/@组/bindings/@绑定` 改删；跨组用 `move from=/groups/@g1/bindings/@b path=/groups/@g2/bindings/-`。
  `chord` 非空时必须可解析并 canonical 小写（空串合法但不参与匹配），`actionId` 必须 `BindingRef.Exists`；作用范围与名单按既有 `Normalize` 归一并去空。
- 只读字段：`schemaVersion / seedVersion / captureSeedVersion / builtIn`（`add / replace / remove / move` 路径或值带 `builtIn` 均拒，
  整组替换省略 `builtIn` 时服务端沿用旧值）；写入回 `invalid_config`（`readonly_field`）。
- 内置组（`HotkeySeeding.IsBuiltInGroup`）不可删除（`not_allowed`，`issues[].code=built_in_group`），也不允许把绑定 `move` 进内置组
  （`not_allowed`，`built_in_target`）；内置组内绑定可改、可删、可新增，组可改名 / 启停 / 改绑。
- 保留热键硬冲突：与 `macros.json` 的录制 / 普通停止 / 常驻停止（默认 `capslock+f2/f3/f4`）同键且双方启用时回
  `reserved_hotkey`（字段级定位到 `chord`）；`HotkeyRules.ValidateMacroHotkeys` 给宏侧写入同一口径的对称校验。
- 非阻断提示进 `warnings`：启用组内启用绑定的普通同键冲突 `hotkey_conflict`（带占用者 `with`）与单键 `bare_key`，均不拦截写入。
- 新增组 / 绑定省略 `id` 由 `HotkeyFile.NewId()` 生成并回 `assigned`，自带新 Id 拒绝 `client_id`；重复 / 歧义路径回 `invalid_config`（`ambiguous_id`）。

## 10. 硬约束

- 别在钩子里查进程 / 读文件 / 等锁；需要状态就用 `HookMirror` 快照。
- 别把 CapsLock 的手势加回来；新效果 = 新动作 + 绑定。
- 改 `IdFactory` / `HotkeyFile.Normalize` 前跑 `--selftest --filter hotkeys` 与 `tests/HotkeyScopeSmoke`。
- 改鼠标钩子来源分类 / 注入标记前跑 `--selftest --filter mouse`、`--filter panelPopup` 与 `tests/MouseGestureSmoke`；同源测试仍在业务层，别写特判。
