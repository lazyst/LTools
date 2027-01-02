# 参数与参数表单

一句话：**参数声明（`InputSpec`）决定控件、取值来源与可见性；表单只是渲染它，不另写规则。**

## 1. 声明

```csharp
new InputSpec("timeoutMs", "最多等待", ValueKind.number, InputEditor.number,
    Default: Value.FromNumber(0),
    Description: "0 = 只找一次；-1 = 一直等；最多 10 分钟",
    Advanced: false,
    VisibleWhen: "untilFound == false",
    Pickers: PickerKind.none)
```

字段：`Key` / `Label` / `Type` / `Editor` / `Required` / `Default` / `VisibleWhen` / `Options` / `Labels` /
`Raw` / `Description` / `Advanced` / `Pickers` / `OptionParams` / `Language` / `SpecialValues`。

- **模块单元的参数表只有一个来源**：`UnitSpec.Operations`（`OperationSpec` 声明表）派生唯一的 `operation`
  输入（`enumList`、必填、`Default = DefaultOperation`、`Options = 操作键顺序`、`Labels` = 中文标签、
  `OptionParams` = 每个操作 `Inputs` 里的专属参数）。手写 `Inputs` 里不得再写 `operation`，各操作共享的
  参数（如 `data` 的 `a` / `b` / `digits`）定义在 `UnitSpec.Inputs`，可见性由操作 `Inputs` 自动收窄；
  操作专属输出是 `UnitSpec.Outputs` 的子集。旧式单元（`Operations` 为空）沿用手写 `Inputs` / `OptionParams`。
- 校验按当前 `operation`：未知操作字面量报 **error**，并收起受管参数避免连锁报必填缺失；输出键按该操作声明的
  `Outputs` 集合校验；`operation` 是变量时按单元级全集回落。运行时 `operation` 缺省取 `DefaultOperation`。

- `Editor` 决定控件：text / multiline / code / number / boolean / enumList / file / folder / image / key / flags /
  macroData / region / variable …
- `Language` 只是多行文本的语法（高亮 / 格式化 / 文本编辑器），默认 `text`。代码类参数不用填，
  编辑器按动作单元键推导；JSON / HTML 这类「编辑器是普通多行、内容有语法」的参数才显式写。
- `Advanced: true` 的参数收进「▸ 高级参数（N）」；**超时这类用户必须看见的不要设 Advanced**。
- `Description` 是输入框下方的「该填什么」；没写时由 `InputHint` 按类型给默认说明。下拉与开关默认不挂说明。
- `SpecialValues` 声明会换语义的字面量（`0` = 默认 / `-1` = 一直等 / 留空 = 当前标签 / `*` = 不限）：
  ▾ 弹层里单独一组「特殊值」，选中就是填这个字面量；当前值精确等于它时状态行前置一个小标签说明含义。
  按参数声明而不是解析 `Description`——同名参数在不同单元语义不同。文本与数字参数都能声明。

## 2. 值形态

- 只有两态：字面量（可写 `${变量}` 模板）与变量引用（`{"var":"a.b[0]"}`）。
- **整串 `${名}`** 存成变量引用并保留原类型；夹在文本里是拼接。运行时也按这个规则求值。
- 参数框 / 表单必须保留用户写的引用，不能在打开后「确定」一次就变成固定值——这是 `ArgFreeze` 的职责（见第 5 节）。

## 3. ValueField（每个参数一行）

`Views/ActionEditor/ValueField.*`：常驻文本输入框 + 右侧「▾ 来源」按钮。

- 除 `boolean` / `flags` / `code` 与 `enumList`（纯下拉、不可编辑）外，所有参数都走它。
- 输入框永远可见，可直接写字面量 / 变量 / 模板；图片缩略图在下方单独一行，区域不再画胶囊。
- 字面量原样保存，不裁首尾空白：只填一个空格的分隔符、查找 / 替换里带首尾空格的文本都会原样写入步骤
  （`ValueField.Value` 只在 `${变量}` 绑定识别、变量名输入框、数字 / 布尔解析时用 Trim）。
  分隔符菜单「空格」填的就是一个空格，保存 / 重开 / 校验 / 运行都保留。
- **图片参数可直接粘贴 / 拖入**（`InputEditor.image`，`ValueField.ImagePaste.cs`）：
  Ctrl+V、右键粘贴、Shift+Insert、Win+V 点历史条目都落到这里；同时有图片文件与位图时用文件
  （保留原格式与文件名），纯文本放行照常粘贴，非图片文件拦下提示。拖入图片文件走同一条导入。
  产出一律写进该动作的 `files/`（草稿是 `staging/<id>/files`），引用写 `files/…`；
  参数已绑定 `${变量}` 时不覆盖，先提示清除引用。落点与回收见 [storage.md](storage.md) 第 4 节。
- **内置变量**（`Core/Actions/ActionVariables.cs`）：不用声明，引擎按当前动作注入，
  弹层「内置」组可直接插入，校验器禁止声明 / 赋值同名变量。
  `__files` = 动作资源根（`files/`；草稿是 `staging/<id>/files`），
  `__resources` = 用户资源目录 `resources/` 的绝对路径。
  图片参数里「引用资源目录…」只写 `${__resources}/…`、不复制文件（复制进动作走「换图…」/ 粘贴）。
- 多行参数（含列表默认值）用 `SyntaxEditor`：AvalonEdit 按 `Language` 高亮，框内右侧是
  清空 / 格式化 / 在文本编辑器中编辑；单行参数仍是主题的 `TextBox`（自带清除 × 与占位文字）。
  嵌入表单的长文本框统一用 `Views/Controls/LongTextInput.MaxHeight` 夹最大高度（320 DIP），超出后框内滚动，短内容仍按内容 / `MinHeight` 紧凑显示；步骤备注、动作说明、列表 / 对象变量默认值同口径。
- 「▾」打开可搜索弹层：变量（名字 + 类型 + 谁写进来的）、特殊值、选择文件 / 文件夹 / 图片 / 窗口 / 进程 / 应用、
  屏幕区域 / 取点 / 取色 / 屏幕拖动、录制按键、速记分类、时间格式、文件筛选、分隔符、清空。搜索同时匹配条目文字与值。
- 弹层只列这个参数适用的项：`InputSpec.Pickers`（`PickerKind`，flags）声明，未声明按 `InputEditor` 推默认
  （`PickerDefaults.For`）。新增参数只在默认不够时补 `Pickers:`，**别在 UI 里按 key 判断**。
- 按钮 `Focusable=False`，点它不抢输入框焦点与选区。
- 状态行只由 `ValueField.StatusText` 决定：该填什么 / 来自变量 X（类型 · 第 2 步写）/ 必填未填 / 这里是文本不是变量。
  当前字面量正好等于 `SpecialValues` 里的一项时，状态行最前面多一个小标签（如「默认值」「一直等」）。
  所以调用方不要再给 `ValueField` 外套一行 `InputHint`。

## 4. 可见性

唯一模型在 `Core/Actions/VisibilityModel.cs`，`VisibleWhen` 只是门面：

1. 选项门槛：驱动参数的 `OptionParams`（`OptionMap.Of(("click", ["x","y"]), …)`）；
2. 参数自己的附加条件：`key == 'value'`、`key in ('a','b')`、裸 `true/false`，`&&` 连接同组 AND、
   `||` 分隔多组 OR（`&&` 优先于 `||`；组内全成立即该组成立，任一组成立即可见）。

选项门槛与附加条件 AND；一句都解析不了按可见处理。**枚举驱动一律写 `OptionParams`**，`VisibleWhen` 只留它
表达不了的（布尔开关、跨键 OR / 跨键 AND）。运行时、校验器、参数对话框、保存时同步全调同一份 `IsVisible`。

## 5. 非字面量冻结

`Views/ActionEditor/ArgFreeze.cs`：`boolean` / `enumList` / `flags` 只能表达字面量；值来自变量或取值时，
控件置灰只读并写「来自变量 ${x}」，读回时**原样返回那个 `StepArg`**。

- 要换成固定值必须由用户点「改用固定值」（只有它 `Thaw()`）。
- `enumList` 冻结时 `SelectedIndex = -1`，点「改用固定值」才落到第一项。
- 「值从哪儿来」的文案只有 `ArgFreeze.Source` 一处。

## 6. 枚举

- `Options`、`VisibleWhen`、单元实现一律用英文键；界面中文由 `OptionLabels`（全局）+ `InputSpec.Labels`（私有覆盖）。
- 模块单元的 `operation` 枚举不写 `Options` / `Labels` / `OptionParams`：全部由 `OperationSpec` 表派生
  （`OptionParams` 只放该操作**专属**参数，共享参数不重复列）。
- 同一个键在不同单元含义不同时用 `Labels` 覆盖（`add` = 加法 / 追加一项）。
- 摘要在模块单元上始终显示当前操作的 `Label`（值为默认 `operation` 也显示，未显式写也按默认显示）。
- 下拉遇到不在 `Options` 里的旧值要原样保留并标「未知选项」，不能静默落到第一项。
- **选项值的大小写就是配置里的真实值**：先 `ToLowerInvariant()` 再 `switch` 时，`case` 也必须小写。

## 7. 屏幕区域 / 取点 / 拖动

- `InputEditor.region` 就是普通输入框，框选入口只有「▾ 来源 → 屏幕区域…」→ `ScreenPicker.TryPickRegion`。
  框完先写文本、再把配套枚举切到 `rect`（顺序反了会被当隐藏行丢掉）。
- 取点：`PickerKind.point`，一次填好同组 `x` / `y`。
- 拖动：`PickerKind.drag`，遮罩按下定起点、松手确认，单击不取值；回填按用户点的那一格分岔
  （`dx/dy` → 起点 + 位移，`toX/toY` → 起点 + 目标）。
- 从「▾」进取点 / 框选 / 点窗口前，弹层必须同步隐藏（`CloseMenuImmediately`），否则会被拍进冻结画面。
- 屏幕取点不显示放大镜，只有取色才显示。

## 8. 参数对话框

- 日常编辑：编辑器右栏抽屉（见 [action-editor.md](action-editor.md)），`StepFormView` 只回传
  `Saved` / `Cancelled` / `NavigateDelta` / `ContinueAdding`，不设 `DialogResult`、不关窗。
- 独立使用：`StepEditorDialog` 薄壳。
- 保存只有一条路径 `TrySave()`：写 `Out` / 失败策略 / 延迟 / 重试 / 只重试 / 跳过 / 备注。空参数（含必填 / 空条件）
  也允许保存，只有格式填错（执行后等待 / 重试次数 / 重试间隔）才拦；缺什么由校验器标 error（行首 `✕`）。
  编辑器「切走自动保存」开启时，离开表单 / 切换步骤 / 关窗也先走同一条 `TrySave()`；格式填错就拦下并留在表单上
  （`ProblemText` + 编辑器底栏失败提示），不写盘、不丢输入；动作名称为空时内部切换 / 自动保存只延后正式落盘，
  不拦内部操作，退出编辑器 / 手动「确定」仍校验名称。关闭开关后只由抽屉「保存」与窗口「确定」手动保存。
- 失败时 / 执行后等待 / 失败时重试 / 重试间隔四项不再有「跟随动作」复选框：输入留空（失败时选第一项
  「跟随动作默认」）= 字段存 `null`，按动作级默认（`program.stepDefaults`，见
  [actions.md](actions.md#24-动作级默认步骤选项)）运行，占位与下方灰字显示当前动作默认值；
  填了 / 选了具体值 = 显式覆盖动作默认（即使输入 0 / 500 也写入字段）。重试条件 `retryOn` 不属于动作级默认，
  留空仍是「任何失败都重试」。
- 表单构造时从 `Program.StepDefaults` 读默认；动作编辑器「运行」页改了默认会调 `UpdateActionDefaults` 实时刷新
  占位、默认提示与「只重试」行显隐，不改输入、不标脏。
- 步骤选项标签旁有帮助问号图标（`Views/Controls/HelpIcon`，悬停鼠标旁说明、移开消失、不抢焦点；
  `ToolTip.StaysOpen` 固定为 `true`，由控件自己开关，隐藏 / 宿主失活 / 卸载时收起）；
  文案与「运行」页动作级默认说明一致，写清「留空跟随动作默认 / 填了即覆盖」。
- Enter / Esc 由表单自己收（多行框里 Enter 是换行）；**别给按钮挂 `IsDefault` / `IsCancel`**。
- 目标步骤在编辑期间被撤销 / 删除 / 拖动过：提示「步骤已经变了」，不按旧下标写。

## 9. 动作参数

运行前问值（变量表方向 = 输入）见 [actions.md](actions.md) 第 8 节；`ParamInputDialog` 是唯一窗口。

- 变量可以带三个可选的表单信息：`description`（输入框下方那行说明）、`options`（text 参数的下拉，
  每行「标题|值」）、`multiLine`（多行输入框）。脚本动作从 `Main` 的 `[ActionParameter]` 同步；
  其它动作可以手写进 `action.json`——编辑器变量行没有这三项的编辑框，保存时原样保留。
- `text + options` 画成下拉：默认值按**选项值**匹配，匹配不到选第一项；下拉里选的就是选项值。
- 多行仍然强制用于列表 / 对象类型；`multiLine` 只把 text 也变成多行。
- 子动作输入参数沿用同一套 `description`（可选）与 `required`（缺省 `false`）：`SubActionParams` 把它们转成
  动态 `InputSpec`（标签「键（类型）」、`Required`、`Description`）。说明非空时显示在输入框下方——状态行
  空闲时直接作为提示行，被「必填：这一项还没填 / 来自变量 / 找不到」占用时另起一行（`ValueField.DescText`）；
  说明为空不占位置，也不改变原有类型提示 / 变量绑定提示。必填参数标签带红色 ` *`。空值与默认值口径见
  [actions.md](actions.md#5-子动作)。
- `sub.run` 的「子动作」字段直接显示候选名称（值仍存 Id）：聚焦编辑时切回 Id，失焦 / 选中 / 加载后恢复名称；
  状态行显示 `Id：{id} · {来源}`，找不到时红字 `找不到子动作「{id}」`。动态参数区按解析结果区分未选择 /
  变量或模板指定 / 找不到 / 正常声明：动态目标保留步骤里已有的参数并提示由变量或模板决定，不误报
  「没有输入参数」；缺失目标显示兜底提示，不崩溃。

## 10. 硬约束

- 新增参数只加 `InputSpec`；别在 UI 里按 key 写特殊逻辑。
- 不要引入「变量驱动时全显示」的分支，那会让可见性失效。
- 改变可见性 / 冻结 / 输出声明的行为时，先确认校验器、引擎、对话框说的是同一件事。
- 参数表单新增外部依赖必须走 `StepFormView` 构造参数（表单在构造函数里就建好了）。

## 11. 选择应用 / 程序（`PickerKind.app`）

「启动程序」的「程序」参数多一个来源：**▾ 来源 → 选择应用/程序…**（`Views/AppPickerWindow`）。
目标是让用户像 uTools 一样打两个字母就能找到装好的软件，而不是去磁盘里翻 exe。

- **收哪些**（`Core/Apps/AppScan`）：
  - `shell:AppsFolder` 一次枚举开始菜单里的全部入口——Win32 与 UWP / 商店应用都在里面，
    名字就是开始菜单显示的那份（本地化过）。Win32 的 `Path` 是 exe 路径，UWP 是 AUMID。
  - 桌面快捷方式（用户 + 公共桌面）用 `WScript.Shell` 解析出目标。
  - 注册表 `App Paths`（HKLM / HKCU × 32 / 64 位）补上没进开始菜单的命令行工具。
- **怎么筛**（`AppCatalog.Build`，纯函数，自测直接喂假候选）：
  只留存在且能启动的 `.exe` 与 ASCII 的 AUMID；去掉卸载器、文档 / 网页 / 协议、回收站、LTools 自己；
  同一个 exe 被多处收到时保留名字最像开始菜单的那条（`appsFolder` > 桌面 > 注册表）。
- **缓存**：`cache/apps.json`（`AppCache`，不是配置域）。选择器先读缓存秒开，
  超过 24 小时 / 为空时后台重扫并替换列表；「刷新」手动重扫。`cache/` 可随时清空。
- **搜索**（`AppSearch`）：名称前缀 → 拼音首字母（`jsq` → 计算器）→ 名称包含 → exe 名 → 路径 → 子序列
  （`vscode` → Visual Studio Code）；最近用过的加权，记录在 `ui.json` 的 `RecentApps`（最多 12 条）。
  拼音首字母用 `zh-CN` 排序边界推算（`AppInitials`），不依赖手工拼音表。
- **唯一规范启动目标**（`AppEntry.LaunchTarget`）：exe 绝对路径，或商店 / 打包应用的
  `shell:AppsFolder\包名!应用`。`AppEntry.Target` 只是缓存里的扫描原值（exe 路径或裸 AUMID），
  选择器写回、`ltools_apps_search` 的 `target`、最近应用 / 去重键、图标查询都只取 `LaunchTarget`，不许在别处拼前缀。
- **执行**：`app` 的 `launch` 操作见到 `shell:` 前缀就用 explorer 激活（提权进程直接 CreateProcess
  起不来商店应用）；回收站等 shell 命名空间目标直接写 `shell:RecycleBinFolder` 这类规范 shell 目标。
  `.lnk` 不直接写进参数（`UseShellExecute=false` 启动不了），一律先解析成目标 exe。
- **启动后置前**（只覆盖 `app#launch`；`ProcessLauncher.StartApp` 复用同一段，目前无调用方）：启动前记下
  现有顶层窗口与当前前台，启动后共用一条后台线程轮询（间隔 40→80→120→200ms，批量循环启动也只占这一条
  线程、每轮枚举一次顶层窗口；整个线程体兜异常并记 `AppLog.Warn`，后台失败不影响启动结果），按「本次启动
  进程的新窗口 → 目标 exe 的新窗口 → 任意新窗口（仅 `shell:` 目标，UWP 外壳不在目标 exe 名下）→ 目标 exe 的
  已有窗口（**只在启动进程已退出并过 500ms 宽限期**，单实例转交语义；进程存活到 6 秒超时也不碰已有窗口）」
  挑窗口，走既有 `WindowAction.TryActivateWindow`（`SetForegroundWindow` + `AttachThreadInput` 兜底）提到
  前台。**前台守卫**：等待期间若当前前台从启动前那个窗口变成别的无关窗口（既不是启动前那个窗口、不是本次
  目标 / 本产品窗口，初始不是 shell 时也包括任务栏 / 开始菜单），立即停止等待不激活（用户切走后不抢回）。
  只等待 / 激活、不改参数与输出，不阻塞 `app#launch` 返回 PID；等待上限 6 秒，无窗口到期自然结束；
  `args` / `workdir` 原样透传。批量启动多个应用时各窗口谁最后出现谁留在前台，不保证严格按启动顺序。
- **已知边界**（不声称无副作用）：
  - `shell:` 目标没有目标 exe 可对，新窗口靠「启动前没有、启动后出现的任意顶层窗口」兜底；若等待期间恰好有
    无关新窗口（更新提示 / 通知）先出现且用户没有切走，可能被当成目标激活（无法可靠区分，前台守卫只能拦
    用户已切走的情况）。
  - 已有 UWP 旧窗口没有可靠新句柄可对应，只保证新出现的窗口置前。
  - 启动器 stub 自己退出、再由子进程 / 异名异目录 exe 开窗（stub 与目标窗口不同 exe、不同 PID）不保证置前；
    进程仍存活但 6 秒内不开窗（后台/命令行式启动）不碰已有窗口，到点静默结束。
  - 终端类窗口归 conhost / WindowsTerminal 宿主（`wt` 还是复用已有 WindowsTerminal 进程的 stub），
    `app#runCommand` 与走终端的命令不接入这套匹配。
  - `file#open` / `web#open` 走 `UseShellExecute`（关联程序 / 浏览器，可能复用已有进程，没有目标 PID 可对），
    `file#explorerOpen` / `file#explorerShow` 走 Explorer 自身激活；均未接入这套匹配（避免为找窗口猜任意新窗
    而误抢），仍由系统 / 关联程序自己决定前台。
- **图标**：`Views/AppIcons` 复用 `ShellIconCache` 的 `ShellIconQuery`（打包应用取 `LaunchTarget`），
  后台 STA 串行队列解（`IShellItemImageFactory` 256/64px 优先，失败回退 `SHGetFileInfo`；打包应用一个要 20–40ms），
  界面先画占位方块，解完再换；冻结位图 + 内存缓存（含负缓存），打字 / 滚动不卡界面。动作目标图标走同一条管线与缓存。
- 别的参数想用这个来源：`Pickers: PickerKind.variable | PickerKind.app`，不要按 key 特判。
