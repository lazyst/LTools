# 超级面板

一句话：**面板只当启动器：执行动作、开设置 / 暂存区、管动作与分组；未钉住时操作完就收，钉住时当工具盘一直留着。窗口在宿主，结构也由宿主落盘。**

## 1. 入口与归属

- 「显示 / 切换 / 显示暂存区」一律走 `Features/PanelLauncher`（`Show` / `Toggle` / `ShowStash`）。
  **别直接调 `Features.SuperPanel`**——那只是宿主进程里建窗的类。
- 面板在宿主（普通权限）；宿主没连上时入口先记着、连上补发；宿主连不上时磁贴点击**拦下**，不本地执行。
- 面板的「预览」只挡「要转给执行器去做」的操作，**纯显示不要挡**（例如未配置提示）。
- 窗口常驻一份：宿主启动空闲时 `Prewarm()` 建好藏起来待命，唤起时 `Adopt`（重新解析上下文 / 定位 / 必要时重建），
  收起只 `Hide` 回待命位。别改回「每次唤起都新建窗口」——BAML 与首帧冷启动是几百毫秒，
  会把 150ms 长按阈值变成「按完还要等」。
- 「要不要重建」看内容指纹（`ContentChanged`）：面板配置引用 / 全局场景 / 上下文场景 / 提示条 / 搜索词，
  **外加 `PanelLibrary.Revision` 与唤起时的前台进程**。分组里的动作是原地增删的，只比较 `Current` 引用会让
  待命窗口一直拿旧磁贴（新建动作后不出现、重启才正常）；「尚未为 X 添加专用设置」也靠前台进程这一项换名字。
  `Revision` 在 `PanelLibrary` 加载 / 保存时 +1。
- 左栏：动作面板 / 暂存区 / 内置功能 / 截图（截图是动作不是页）。设置、暂存区与二级窗口都在宿主里就地开；
  设置 →「动作 → 暂存区」是同一份草稿的列表视图。
  「内置功能」页只列会开窗口的那几条（目录见 `docs/builtin.md`），点一行就打开；
  它不另存清单，条目来自 `FeatureCatalog.OnFeaturesPage`，详见 §10。
  从面板 / 内置功能页 / 托盘 / 链路打开的可见普通窗口统一经 `WindowFront.Show`（新建）或 `WindowFront.Bring`
  （复用 / 从最小化还原）置前并取得焦点：图片编辑、切图、拼图、全屏画布、采集历史、贴图管理、渲染进度、裁剪、
  速记、设置、指南等；无宿主时任务栏有按钮、屏幕居中、不强制置顶（规则见 `docs/wpf.md` §3）。覆盖层 / 贴图 / Toast /
  非激活工具窗保持原语义，不强套普通主窗行为。

### 1.1 弹出方式

设置 →「面板管理」→「常规」→「弹出方式」管三种鼠标弹出方式，字段都在 `configs/panel.json` 的 `superPanel`：

- `enabled`（总开关，默认开）：只管鼠标弹出方式；`CapsLock+T`、托盘「打开超级面板」、动作单元 / 悬浮 / 触发入口不受它限制。
- `longPressEnabled`（默认开）+ `longPressThresholdMs`（默认 150，100–800 ms）：长按裸右键弹出；未到阈值松开还原一次原生右键；
  到阈值后右键移动失效，长按开着时到点触发一次（之后移动不重复），长按关着时不弹、抬起还原一次原生右键。
- `rightDragEnabled`（默认关）+ `rightDragThresholdPx`（默认 10，4–24 物理像素）：只在 `longPressThresholdMs` 时间窗内生效——按住右键移动 ≥ 阈值
  立即在光标处弹出并吞配对 up；到达长按阈值后移动不再触发，改按 `longPressEnabled` 规则处理（长按开只由长按弹一次，长按关不弹且抬起还原原生右键）；
  阈值前未触发松开仍还原系统右键菜单；两种右键方式都关时右键整组放行。
- `middleClickEnabled`（默认关）：面板未打开时中键按下立即弹出，并成对吞掉这次 down / up；不注入、不做开关切换。

通用口径：触发位置是触发时的光标处，上下文取按下时光标下的顶层窗口；全局生效，只认总开关、「禁止弹出」名单与运行期让路。
名单命中即整组原样放行（不吞 / 不注入 / 不激活）；独占动作运行、点选遮罩、截图覆盖层、录屏倒计时、操作指南录制、键鼠宏透明录制期间沿用现有让路全部放行；
鼠标来源分类沿用 `ClassifyMouseOrigin`（物理 / 触控笔 / 远程无标签注入算用户，自身注入 / 第三方自动化忽略）。

中键让路：面板已打开不接管（空白处中键关闭未钉住面板照旧）；光标在悬浮项窗口、贴图窗口（含收顶部隐藏手柄）或已打开的悬浮 / 贴图菜单上时原样交给原功能；
覆盖层 / 录屏 / 指南录制 / 宏透明录制 / 独占运行期间照常让路。普通程序里启用后会接管中键（浏览器新标签 / 自动滚动不再触发），因此默认关闭。
纯逻辑在 `Features/Panel/PanelPopupGesture.cs`（`--selftest --filter panelPopup`）；真钩子回归见 `tests/MouseGestureSmoke`，设置页控件与落盘见 `tests/PanelManageDragSmoke`。

## 2. 结构

`Config/PanelConfig.cs`：`Global` + `Context` 两个区域，各含场景（`Scenes`）与 `Common` 分组；
场景有 `Match`（路径 / 进程 / 标题 / 类名）。

- 分组在区域内从上到下平铺；左缘 22px 列是**分组轨道**（`GroupRailController` + `RailHoverState`）：锚点固定槽位 24×14
  （`GroupAnchorBar`：常态短横线 12×3、当前分组主色线 16×4、悬停拉长至 20×4，非当前组悬停为深灰、当前组保持主色；
  宽度与高度以 180ms 缓出平滑伸缩，锚点与末尾加号使用手型光标），悬停只显示分组名 tooltip（首显延迟 350ms）；
  hover-intent 达标后进入拖拽就绪，离开 120ms 宽限收回；整列在区块高度内垂直居中；分组过多溢出时回退贴顶并内部滚动
  （竖向 `RailScrollBar` 细滚动条），末尾「＋」固定槽位 24×24 仅点击新建（250ms 去抖）；搜索时整列隐藏（含 22px 列）。
  防误触：悬停停留 200ms 才直接切到该组（视口不做平滑滚动动画，一次停留只切一次），快速划过无副作用；重建后 250ms 宽限内的进入
  不丢弃，从宽限结束起重新计时，持续悬浮仍会定位；点击 / 键盘 Enter·Space / 触摸点按立即定位；
  只有已过 intent 且进入拖拽就绪后按住移动 ≥5px 才拖动分组重排（`PanelLibrary.MoveGroup`），拖拽中与 hover 定位互斥，
  Esc / 松手在轨道外取消；右键分组菜单仍可用。
- 全新安装的全局场景叫「默认」，里面的第一个分组叫「开始」；上下文兜底分组叫「常用」。分组标题在面板里可直接改。
- 锚点实现要点：末尾留白让最后一个分组也能滚到顶；刚新建高度未量时只重试一次（50ms）；
  **绝不用 `BeginInvoke` 自我排队**（不可滚动时会无限排队卡死 UI）。
- 面板上下文取「按下时鼠标下的窗口」并先激活它（`Win32.TopLevelWindowAtCursor` + `ActivateNoWait`）；
  桌面 / 任务栏只当上下文、不激活。键盘入口用前台窗口。
- 场景匹配由 `PanelSceneResolver`；上下文场景随前台切换。
- **面板显示本身不拿前台**（鼠标 / 键盘 / 托盘 / 动作单元都一样）：目标程序继续拿着键盘焦点与选区，
  点磁贴跑动作（尤其是取词）不会先把目标激活一遍——QQ 这类应用一被激活就把焦点挪进输入框。
  代价：唤起后键盘仍在目标程序里，要输入时先点一下搜索框 / 输入框（`ActivateForInput`）再打字；
  `CapsLock+T` / Esc 由全局钩子处理，不受前台影响。点「启动程序」磁贴跑 `app#launch` 时，面板仍不拿前台，
  由该动作在启动后把新应用窗口提到前台（见 [params.md](params.md) §11）。

- **场景标签条**：全局 / 上下文两条各自放在 `*` 滚动区 + 固定 28px 加号列的外层 Grid 里；
  `SmoothScroll.Horizontal="True"` 让普通滚轮直接横向平滑滚动（到边界不吞），专属 `SceneTabsScrollBar`
  轨道透明、控件高 10px 作隐形命中区：鼠标不在该条场景导航栏区域内时 Thumb 常显为 1px 细下划线（圆角 0.5 贴合）；
  鼠标进入整条标签导航栏宿主区（不必压在滑块上）或按住拖动时变 5px 圆角胶囊（悬停 `ScrollThumbHoverBrush`、拖动
  `SecondaryTextBrush`），只改内部胶囊高度 / 圆角 / 颜色、不引发布局跳动，只在溢出时出现，不改全局隐式 `ScrollBar`。
  最右「＋」hover / 键盘焦点 / 触摸暂留约 120ms 淡入，不占布局不遮最右标签；点击才新建（250ms 去抖，
  复用 `NewGlobalSceneFromPanel` / `NewContextSceneFromPanel`），拖动磁贴期间隐藏。
- **场景标签拖动排序**（`SceneTabDragSort`）：标签横向拖动过 4px 才起拖，未过仍是点击切换；全局标签只在全局场景间
  换序，上下文根标签只在根场景间换序。「通用」固定第一、不可拖也不作落点；临时命中的窗口子场景标签既不参与重排也不作
  落点。拖动中源标签半透明 + 幽灵 + 2px 主色竖向插入线；松手经 `PanelLibrary.MoveSceneToBoundary` 保存并重建标签条，
  保持活动场景与横向滚动位置；Esc 或拖出标签条区域取消，原位 no-op 不写盘。搜索态禁止标签拖动；与磁贴拖动、
  650ms 悬停切场景互斥。停用的全局 / 上下文根场景不出现在标签条（数据保留，设置页仍显示）。
- **场景改名**：全局场景标签与上下文根标签右键菜单有「修改场景名称」（`edit` 图标），通用标签没有。
  点开 `InputDialog` 预填当前名并全选聚焦；确定时 trim，空 / 纯空白留在对话框内提示且不写盘，同名不写盘；
  确认后更新 `scene.Name` 并立即重建面板标签（名称 / tooltip），打开着的设置页同步刷新。对话框以面板为 Owner
  居中并跟随置顶，面板不关不隐藏；显示期间钩子镜像 `Modal` / `Interacting`，点对话框（含坐标落在面板外）
  不算点外部。
- 图标口径见 `docs/wpf.md`：磁贴 / 场景行 / 暂存卡 / 托盘设置行 / 动作池行都走透明 `IconSlot`（Regular），
  只有编辑器 / 简单动作预览 chip 与选择器默认 / 上传预览卡保留浅灰底；`IconPicker` 格默认透明无边框、
  悬停显底、选中显底 + 细边。

## 3. 交互

### 3.1 运行角标

- 动作正在运行（普通 / 常驻都算）时，磁贴右上角亮绿点；同一动作多份时显示数字（>99 显示 `99+`）。
- 状态来自执行器：`RunningActions` / `ResidentActions` 变化 → `run.state` 整份推给宿主（60ms 合并抖动）；
  `panel.snapshot` 也带运行表，宿主重启 / 断线重连立刻恢复。
- 只更新对应磁贴的角标，不重建页面；角标不参与拖动幽灵，也不改变磁贴尺寸。
- 右键「停止运行」：停掉该动作的普通 + 常驻全部份数，并撤掉队列里同动作的那一条；
  面板不关，角标随 `run.state` 消失。
- 宏回放没有独立磁贴，不单独标；作为动作步骤时随所属动作亮。子动作亮的是发起它的顶层动作。

- 空白拖动 = `DragMove`（>4px，且不在磁贴 / 按钮 / 输入框 / 滚动条上）；中键点空白关闭。
- 右键统一由窗口 `ContextMenuOpening` 兜底；有自己菜单的控件（磁贴 / 场景标签 / 分组导航条）继续挂 `ContextMenu`，
  `FindContextMenuOwner` 保证不抢。只有上下两区空白弹区菜单；标题栏 / 左栏空白右键直接不弹空菜单。
  `GroupAt` 先按 `InputHitTest` 找带 `PanelGroupDto` 的视觉祖先；分组块 / `TileGridPanel` 没有背景时空白处会穿透到
  `ScrollViewer`，此时按分组块在滚动视口里的纵向区间归属（该组标题到下一组标题前，最后一组到视口底部），
  所以分组内空白处右键新建 / 粘贴落到该分组，不会回退到默认第一个分组。菜单 / 拖放 / 面板管理页等所有加组入口
  都经 `PanelLibrary.ResolveGroup` 把捕获的分组引用解析成当前内存里的活对象，面板重载后不会往旧对象写丢。
  分组菜单与区空白菜单不再含钉住面板 / 面板设置 / 关闭面板（保留动作、分组、场景管理与跨区域移动 / 合并项）。
- 关闭：Esc、✕、`CapsLock+T`；**钉住 = 工具盘**：执行动作、右键编辑 / 删除 / 导出、暂存区操作、
  内置功能、录制回放、截图、Esc、中键空白都不收。打开编辑器 / 对话框分两种：模态 / 交互类用 `StepAside` 隐藏让开、
  关掉后回来；非模态编辑器保留面板并拿面板当 Owner（`TakeFeatureOwner`）或按置顶标记浮在面板上方（见 §9）。
  **面板内确认框 / 改名弹窗例外**（磁贴右键「删除动作」、删除分组 / 删除场景、合并确认、场景 / 分组改名 `InputDialog` 等）：
  不走 `StepAside`，未钉住与钉住都保持面板可见、不关不隐藏，以面板为 Owner 居中并跟随置顶；显示期间钩子镜像
  `Modal` / `Interacting` 为真，点确认框 / 改名弹窗（即使坐标在面板外）不会被当成点外部收起面板。取消 / Esc 后
  动作与面板原样；删除动作确认后清引用并原地 `RebuildAll` 刷新磁贴，面板仍显示（只剩空分组也保留）。
- 统一关闭出口在 `Features/SuperPanel.cs`：只有主动关闭走真关 `Close()`（✕ / `CapsLock+T` /
  `ltools.panel` 的 `close` 操作）；功能路径走 `CloseAfterUse()`（跑完即收）/ `CloseForFeature()`（打开前先收）/
  `TakeFeatureOwner()`（取 Owner，未钉住先收）。钉住时这三条都不关面板。钉住时打开的设置 / 编辑器由
  `AdoptWindow` 挂成面板 Owner 并跟随置顶，`Close()` 里 `ReleaseAdoptedWindows` 摘掉 Owner、恢复非置顶（连同它自己开的子窗口）。
  录制键鼠回放用 `HideForRecording` 临时隐藏、`RestoreAfterRecording` 恢复，不算关闭。新增面板功能不要再直接写 `Close()`。
- 菜单项点击后一律先真收菜单（`InvokeAfterMenuClosed`），再在下一 Dispatcher 周期执行命令：
  菜单关闭是异步的，直接 Defer 会变成「面板先消失、右键菜单还留在屏幕上慢慢收」。
  **判断“收好了”只能看 `Closed` / `_openMenu`，不能看 `IsOpen`**：真实点击时 WPF 在 `Click` 之前就把
  `IsOpen` 置 false，Popup 还在淡出（`MenuPopupAnimationKey`）；`_openMenu` 要等 `Closed` 才清空。
- 外部点击由钩子按宿主推来的状态判：**一对 down + up 都在面板外**才关；别用「窗口失活」。
- 「在暂存区编辑…」建好草稿后发 `panel.stash` 切页；点悬浮按钮也算点到面板外（`PanelLauncher.Dismiss()`）。
- 分组改名走弹窗：双击分组标题（全局 / 上下文 / 通用）或右键「重命名分组」弹出与「修改场景名称」同一套
  面板 Owner 模态 `InputDialog`（标题「修改分组名称」、提示「输入新的分组名称：」），预填当前分组名并聚焦全选。
  空 / 纯空白点确定留在框内显示错误（`GroupRenameRules.Validate`），同名不写盘；Enter 确定、Esc 取消，取消不改。
  确认后写回 `group.Name`、`PanelLibrary.Save()`、原地 `RebuildAll` 刷新标题并通知设置页同步；弹窗显示期间面板保持
  可见不关不隐藏、镜像 `Modal` / `Interacting`，点弹窗不会被误判点外部。文案、校验与弹窗调用共用
  `GroupRenameRules` + `PanelGroupOps.Rename`。
- 分组末尾不放「＋ 添加」磁贴：添加入口统一走分组 / 空白处右键菜单、左缘导航条、面板管理页和拖入文件。
  这些入口的新建 / 追加（新建组合 / 脚本 / 简单动作、从动作池选择、导入、复制 / 粘贴、内置功能、拖入文件）
  写入前都解析到活动分组，目标已删时给提示且不写旧对象；新建动作保存后同步 `ConfigStore.NotifyChanged()` 与
  `SuperPanel.Refresh()`。

### 3.2 磁贴右键：绑定热键 / 自动触发

- 这一段单起一组，位置在「另存为子动作」之后、「悬浮此动作」之前：
  `绑定热键` / `自动触发`（`Features/Panel/PanelEntryMenu` 是唯一一份项与顺序）。
  与「编辑 / 复制 / 删除」分开，「从此组移除 / 删除动作」仍在最后。动作菜单不再放「在设置中管理」入口。
- `绑定热键`：就地弹既有 `HotkeyEditDialog`，动作已预填。该动作已有绑定就改那一条（条数不增），
  否则新建一条落「我的热键」组（组不存在就建）。同一组合键被占用时先确认「仍然保存」：
  确认后两条并存，不替换、也不删旧绑定（要替换到热键页改绑）。见 `Features/Hotkeys/HotkeyOps`。
- `自动触发`：就地弹既有 `TriggerRuleEditDialog`，目标动作 = 这块磁贴的动作，事件固定「窗口切换」。
  点菜单那一刻的前台窗口拿得到进程名时，把它预填成「进程名」条件（PID 下次启动就变、标题一会儿就飘，
  只有进程名跨会话稳定，也正是事件源投递的 `process` 值）；桌面 / 任务栏 / 我们自己的窗口不预填。
  实测右键菜单开着时前台仍是目标程序（`GetForegroundWindow` 不变），所以直接取实时前台；
  万一被面板 / 菜单抢走，退回面板唤起时记录的那份（`_foreground`）。
  必须至少一条窗口条件（进程 / 标题 / 类名），否则保存被拒、对话框不关：条件太宽等于每次切窗口都跑一遍。
  见 `Features/Triggers/TriggerPrefill`、`TriggerOps`；预填值照常可改。一个动作允许多条规则，
  条件完全相同的才不重复建。
- 面板菜单本身**不做**排序、启停、单条删除——这些在「设置 → 热键」「设置 → 自动触发」两页；
  录入框底部在动作已有绑定 / 规则时显示危险按钮，可一次删掉该动作的全部对应配置（确认框写明条数且
  动作本身不受影响，取消不写盘；见 `docs/hotkeys.md` §3、`docs/triggers.md` §8）。
- 写盘只经 `HotkeyOps` / `TriggerOps`（读磁盘 → 只改这一条 → 只写自己那个域；删除走两者的 `DeleteForAction`）；
  写完 `HotkeyRegistry.Load` / `TriggerService.Reload` + `ConfigStore.NotifyChanged`，设置页与运行期同步刷新。
- 对话框走 `StepAside`：没钉住时面板收起（正好把前台还给目标窗口，关掉后直接按键验证）；
  钉住时隐藏再回来。绑完给一句轻提示「已绑定 CapsLock+X」。
- 内置功能磁贴（`BuildFeatureMenu`）不加这两项：功能没有动作编辑器，热键页 / 触发页本来就能绑。

## 4. 拖动排序

`Views/Controls/DragSortBase.cs` 统一输入会话（4px 起拖、Window 鼠标捕获、Esc 取消、拖拽中滚轮、右侧容器上下边缘自动滚动、结束停表清理）；
子类只算几何与提交：`TileDragSort`（磁贴：虚线占位 + 幽灵 + 220ms 让位 + `TileLayout.InsertIndex`）、
`GroupDragSort`（面板管理分组手柄：半透明源卡 + 主色插入指示线 + `PanelDragLayout.GroupDrop`）、
`SceneTabDragSort`（超级面板场景标签：源标签半透明 + 幽灵 + 2px 主色竖向插入线 + `PanelDragLayout.SceneOrderDrop`）、
`SceneRowDragSort`（设置页面板管理场景行：源行半透明 + 幽灵 + 2px 主色插入线 + 同一份 `SceneOrderDrop`）。
`DragFx` / `DragVisuals` 提供幽灵与让位动画。面板与面板管理共用 `TileDragSort`。

- `ReleaseMouseCapture()` 会同步派发挂起的 MouseMove：清理状态必须在释放**之前**，提交要有重入保护。
- 幽灵不要用 `RenderTargetBitmap` 快照（个别环境空白），磁贴由 `TileGhostBody` 现建同款内容；分组卡用快照。
- 落点按容器矩形算（`ContainsPoint`），别用 `InputHitTest` / `IsMouseOver`（占位是 `IsHitTestVisible=false`，
  会穿过去导致占位闪）。
- 拖拽中滚轮与自动滚动封装在 `DragAutoScroll`（纯计算 `DragScrollMath` / `EdgeScrollState`）：`DragSortBase.AutoScrollHostAt`
  按指针位置解析当前容器；窗口 `PreviewMouseWheel` 仅在拖动中、指针位于解析出的容器内时接管并滚动该容器，滚完立刻重算落点。
  自动滚动采用「停留确认 + 渐加速」：`EdgeZone = 32 DIP`，指针进入容器上 / 下边缘区且容器可向该方向滚动后先进入等待，
  连续停留满 `ActivateDelayMs = 220ms` 才激活；220ms 内离开边缘区、横向移出、切换方向或松手 / 取消立即取消且不滚任何像素
  （再次进入重新等待 220ms）。激活后允许 `Hysteresis = 10 DIP` 滞回带（滞回带内深度比例按 0 算，不跳速），
  离开滞回带、横向移出、到顶 / 到底、松手 / Esc 或反向切侧立即停并清状态。速度按深度二次缓起：
  `ratio = clamp(1 - distance / 32, 0, 1)`、`factor = 0.07 + (1 - 0.07) × ratio²`，边缘区内侧约 `0.7px/16ms`（≈42px/s），
  贴边最高 `MaxStepPerFrame = 10`（`10px/16ms` ≈ 600px/s，约为旧版一半）；激活后以 `RampMs = 120ms` 线性渐加速
  （`clamp(elapsed / 120, 0, 1)`，单调且不超调）到当前深度目标速度，之后随指针深度实时变化。时间取自
  `Environment.TickCount64` 并作为参数注入 `EdgeScrollState`，便于 selftest 用确定性时间戳断言 219/220ms 与 ramp；
  拖拽中滚轮滚动保持原行为不受影响。面板管理把滚动容器固定解析为 `DetailScroll`；超级面板按指针在 `GlobalScroll` /
  `ContextScroll` 或它们的 32px 边缘区内选目标（不误滚源区），并通过 `AutoScrollGuard` 在两条场景标签条上方
  压住顶部误触发。切换目标场景后容器仍按指针重新解析，自动滚动对正确容器继续生效。
- 分组卡片左侧手柄起拖（名称只读显示，不抢双击改名）；`PanelLibrary.MoveGroup` 原地改场景分组列表并立即 `Save` +
  `ConfigStore.NotifyChanged`，`Revision` 让超级面板显示顺序同步。超级面板分组轨道拖拽复用同一 `MoveGroup` 口径。
- 面板管理拖动磁贴悬停左侧场景栏：`SceneHoverState.SwitchDelayMs`（650ms，0.5–0.8s 区间唯一常量）到点后
  `SceneHoverDragSwitch` 请求切场景；切换重建详情后 `TileDragSort.ResetTargetAfterRebuild` 丢掉旧占位，
  下一次鼠标移动按新场景网格重新找槽位，幽灵不中断。指针在左侧栏不算右侧容器范围，不触发自动滚动。
  直接落在左侧任一行（全局场景 / 上下文场景含子场景 / 通用）松手不经 650ms，落到该场景第一组末尾；
  落到源场景行 no-op；取消 / 空白 / 无效行不写模型。
- 超级面板拖动磁贴跨区域（全局 ↔ 上下文 / 通用）：`TileDragSort` 同时接收 `GlobalGroups` 与 `ContextGroups`
  两个落点根容器，占位可插到任一区的磁贴网格；松手经 `PanelLibrary.MoveAction` 提交（同动作去重、源空组保留）。
  - 落点命中（`PanelDragTargets.PickDropGroup`，网格 / 分组块都裁到所在 `ScrollViewer` 视口，滚出视口的隐藏分组不抢落点）：
    先认磁贴网格，再认分组块（标题与上下内边距，空分组点标题也能命中、插入位置 0）；落在区滚动视口内空白处
    （空「常用」或只有一行磁贴的分组下方大片空白）按纵向最近的分组归属，空分组会立刻在网格里插入虚线占位并按磁贴高度撑开。
  - 两区场景标签（含上下文「通用」、非激活标签）都接受 650ms 悬停切换与底色高亮 + 2px 主色进度；切换重建后
    `ResetTargetAfterRebuild` 丢掉旧落点并保持幽灵与鼠标捕获，可继续拖入新场景分组。
  - 直接在任一区标签上松手走 `TileDragSort.SceneDropTarget`（`SceneDropTargetResult` 优先于旧占位）：
    同区源场景标签 no-op；同区其它标签 / 另一区任意标签（含另一区激活标签、通用）落到目标场景第一组末尾；
    标签条空白 / 面板外取消。切换目标场景后自动滚动仍按指针所在容器选择。
  - 搜索态禁止拖动；Esc 取消不切（未到 650ms）/ 不移动 / 清幽灵与占位；分组轨道悬停与按压在全部磁贴拖动期间阻塞。
- 场景排序语义（`PanelLibrary.MoveScene` / `MoveSceneToBoundary`）：全局只在 `Global.Scenes` 内重排、上下文只在同一槽位
  （根场景之间 / 同一父场景的兄弟子场景之间）重排，不回写 Id / 名称 / Enabled / ParentId / Groups / ActiveSceneId；
  停用项按原对象保留，隐藏不影响归属。跨类别、通用行 / 通用标签、原位松手都是 no-op 不写盘；有效重排立即 `Save` +
  `ConfigStore.NotifyChanged`。超级面板标签拖动与设置页场景行拖动共用这套语义：设置页状态栏提示「场景顺序已保存」
  并保持 `_selectedKey` / 详情；超级面板保持活动场景与滚动位置；两者 Esc / 拖出容器取消，4px 阈值未过仍按点击
  （切场景 / 选中行）。设置页场景行拖动与磁贴 / 分组拖动、650ms 悬停切场景互斥并重置悬停状态。
- 移动语义（`PanelLibrary.MoveAction`）：同组重排 / 跨组 / 跨场景 / 跨区域移动引用；目标分组已有同一个动作引用时
  只移除源引用、不重复添加（与 `Normalize` 的组内唯一口径一致）；源分组移空仍保留空分组。
- 纯逻辑在 `--selftest --filter panelDrag`（分组几何 / 场景排序与 `SceneOrderDrop` / 分组改名纯规则 / 滚轮与边缘状态机（32px、220ms 停留、10px 滞回、120ms 渐加速、二次缓起）/
  轨道防误触 / 悬停阈值 / 跨区标签落点 / 跨区自动滚动容器选择 / 分组落点命中（网格 / 空分组标题 / 视口空白就近 / 视口外）/
  跨区磁贴移动去重与落盘 / 窗口空白右键范围）；真鼠标轨迹与落盘同步靠 `tests/PanelManageDragSmoke` 与 `tests/PanelDragSmoke`
  （`PanelDragSmoke` 含两区标签悬停切换、直落、自动滚动真实计时（快扫不滚 / 停留约 220ms 激活 / 渐加速 / 停止）与目标容器、
  空「常用」与全局空分组真实落位、源标签 no-op、三类菜单已移除、磁贴右键删除动作确认框（面板保持 / 取消保留 / 确认刷新 / 钉住态）、
  场景标签拖动排序 / 场景右键改名与校验 / 分组双击与右键「重命名分组」同弹窗、空名校验、取消不改与落盘断言）。

## 5. 复制 / 粘贴

- 磁贴右键把复制相关项收进一个「复制」级联菜单：`复制引用` / `复制为副本`（原子操作：放进进程内剪贴板）/
  `复制引用到` / `复制副本到`（直接选区域 › 场景 · 分组，点击即完成）/ `复制名称` / `复制 Id`。
  `粘贴` 是顶级项（不放进「复制」级联），剪贴板为空时不显示；分组 / 空白处 / 设置页菜单同样只留顶级「粘贴」。
  内置功能只能 `复制引用` / `复制引用到`（没有动作本体可复制副本）。
  磁贴右键末段「从此组移除 / 删除动作」：删除动作先弹面板内 `ConfirmDialog`（owner = 面板，列出引用位置，危险按钮红色），
  面板不关不隐藏；取消 / Esc 动作保留，确认后清引用并原地重建磁贴，面板仍在屏幕上。
- 右键菜单统一走 `MenuBuild`：破坏性项（删除 / 清空 / 覆盖）显式 `danger: true` 套 `MenuItemDanger`（红字不铺红底），
  不再按 Header 前缀猜；菜单项带图标槽与真实绑定的 `InputGestureText`，长菜单限高 520 可滚。
- 剪贴板是进程内静态 `ActionClipboard`（不落盘，关掉 LTools 就没了）：`复制引用` 放引用，`复制为副本` 放副本意图，
  `粘贴` 时才真正落数据——引用 = 插一个 Id；副本 = `ActionDuplicator`（新 Id + 命名「X 副本 / X 副本 2」+
  带走 `files/`，内容相同的素材走硬链接）。源被删时粘贴失败并清空剪贴板。
- `复制引用到`：目标分组末尾追加动作 / 内置功能引用（已有不重复加）；同一动作本体处处生效。
- `复制副本到`：立即走 `ActionDuplicator`（新 Id + 命名「X 副本 / X 副本 2」+ 带走 `files/`，内容相同的素材走硬链接），
  再把新动作追加到目标分组末尾；无需先复制。
- 副本不带快捷键 / 悬浮 / 触发规则；键鼠回放的录制数据在步骤参数里，随动作一起复制。
- 没有可复制目标分组时，直接复制目标项整支抽掉；`复制` 仍保留原子复制与名称 / Id 复制。
- 实现只有 `Features/Panel/PanelActionOps.cs` + `Features/Panel/ActionClipboard.cs` +
  `Views/Controls/PanelCopyMenu.cs` + `Views/Controls/PanelPasteMenu.cs`。

## 6. 从文件 / 文件夹建动作

- 拖进面板或 `Ctrl+V` 投文件：一个路径 = 一个简单动作。文件夹 → `file` 模块的 `explorerOpen` 操作，文件 → `file` 模块的 `open` 操作。
- 名称去扩展名、图标默认 `"target"`（跟随目标图标，解析不到时打开文件按扩展名回退内置图标）、文件夹排在文件前、同批与已有动作去重、找不到的跳过并计数。
- 落位是「光标下磁贴的前后」，虚线占位与拖动排序共用 `TileLayout.InsertIndex`。
- 探测存在性时「目录也算存在」（只写 `File.Exists` 会把文件夹当找不到）。
- `.ltact` 单动作包不走「打开文件」：`PanelDrop.Build` 把它归到 `Imports`，`InsertWithImports` 调 `ActionWrites.Import`。
  `.ltag` 动作组包归 `ActionGroupImports`：拖到超级面板 / 面板管理只导入动作组库并 Toast，**不建成「打开文件」、不自动挂进场景**。
  面板管理页与「动作管理」页也接同一个拖放判定（`PanelActionOps.TryGetDroppedActions` / `TryGetDroppedActionGroups`）。
- 右键菜单没有「从文件创建」：建单个用「新建简单动作 ▸」，批量直接拖。

## 7. 简单动作

`Features/Panel/SimpleActions.cs` + `Views/SimpleActionDialog`：7 种预设——打开文件 / 打开文件夹 / 启动程序 /
打开网址 / 键鼠回放 / 运行命令 / 模拟按键。

- 它是真动作：1 步 `Program` + `ActionDto.SimpleKind`；执行只看 `Program`。
- 新建：右键「新建简单动作 ▸」→ `PanelActionOps.AddSimple` → 表单 → `ActionWrites.Add`。
- 编辑：`PanelActionOps.Edit` 按 `KindOf` 分流——简单动作开极简表单，组合动作开编辑器。
- 图标：目标类（`IsTargetKind` = 打开文件 / 打开文件夹 / 启动程序）新建与「恢复默认」默认值都是 `"target"`，
  MCP 草稿里的单步目标动作（`icon="target"` 的 `app#launch` / `file#open` / `file#explorerOpen`）采纳为简单动作
  （`DraftPromoter` 写入 `SimpleKind`），与暂存卡图标一致；
  运行时跟随目标（`ActionIconRef.ForAction` 从步骤取 path / target，`ActionIconView` 经 `AppIcons` 后台取 shell 图标，
  按目标路径 + 类型 + mtime/size 缓存；目标更新自动换图）；目标缺失 / 提取失败按种类回退内置图标
  （打开文件按扩展名 `IconForExtension`、打开文件夹 `folder`、启动程序 `app`）。其余预设（打开网址 / 键鼠回放 /
  运行命令 / 模拟按键）默认 `kind.Icon`，可选内置或自定义图标；旧简单动作不迁移，编辑时「恢复默认」也改为 `"target"`。
- 编辑表单（`SimpleActionDialog`，470 宽）在参数后、说明前多一行图标：36×36 预览 + 两行文案
  （`使用目标图标` + `目标文件名 · 跟随目标文件` / `内置图标 · key` + `Phosphor Regular · 中文标签` / `自定义图标 · 显示名` +
  `custom:<sha16>`；目标缺失提示「未找到目标，使用默认图标」）+「更换图标…」/「恢复默认」；预览图标 22px Regular，修改目标字段时预览按 250ms 防抖刷新。
- 「更换图标…」开 `IconPickerDialog`（450 宽模态）：目标类有「默认（目标图标）」（选中值 `"target"`，64px 目标预览 +
  文件名 + 说明）/「内置 60」/「自定义 N」三页，非目标类只有「内置」「自定义」；自定义页支持上传 SVG/PNG/ICO
  （规范化预览后「设为图标」才写入 `icons/`）、拖放上传与删除（引用保护 / 移回收站），与动作编辑器共用同一份 `IconPicker`；空选择按默认归一化。
- 自定义图标 `custom:<sha16>` 在转换为组合动作 / 另存为子动作 / 复制副本时原样保留（只有 `"target"` 映射为内置键）；
  删除动作不动 `icons/` 文件；`IconStore` 负责规范化、哈希去重、引用检查与回收站，`ActionValidator` 校验引用格式与存在性。
- 转换为组合动作 / 另存为子动作 / 复制到非简单动作不得残留 `"target"`：按种类映射为内置键（无种类上下文回退 `app`），
  `SubActionTransfer` / `ActionDuplicator` 同口径；`ConfigStore` 仍按字符串原样存取，`Program.Icon` 与 `ActionDto.Icon` 同步。
- 要加步骤必须先「转换为组合动作…」（保存时清掉 `SimpleKind`）。
- 键鼠回放也在这一列（`replayMacro`）：数据行 + 回放参数；它同时是组合动作的 `input.macro` 单元。
- 「启动程序」的「程序」用「选择应用…」打开应用选择器（与编辑器里的「选择应用/程序…」同一份，含商店应用 / 拼音搜索 / 最近使用）；绿色软件在弹窗里点「浏览 exe…」。
- **「工作目录」这三个种类都有一行**（打开文件 / 启动程序 / 运行命令）：留空 = LTools 目录，
  相对路径按它解析；拖进面板自动建的动作会带文件所在目录，编辑时能看见、能改。
  其余参数（解析基准、运行命令的「保持窗口」等）表单不碰，编辑时原样保留——要改就「转换为组合动作…」。
- 动作管理「类型」列显示 键鼠回放 / 简单动作 / 组合动作。

## 8. 面板管理（设置 → 面板）

`Views/Controls/PanelManageView`：左侧场景列表、右侧详情；匹配条件默认折叠成一行摘要；动作管理（分组 + 磁贴）常驻。
切场景重置折叠态，新建上下文 / 子场景直接展开。分组名以只读文本显示，改名走统一弹窗（见下）。

- **场景行排序**：拖动左侧场景行重排，全局场景行只和全局场景行、上下文根只和根、同一父场景的子场景只和兄弟子场景
  互换；「通用」行固定不可拖，跨类别行悬停不显示落点、松手 no-op。4px 阈值未过仍点击选中；拖动中源行半透明 +
  幽灵 + 2px 主色插入线，Esc / 拖出取消；松手落盘、刷新超级面板并保持选中与详情，状态栏提示「场景顺序已保存」。
  停用场景仍在设置页列出并可参与重排（数据保留，面板标签不显示）。与磁贴 / 分组拖动及 650ms 悬停切场景互斥。
- **分组改名**：分组卡片头部是只读名称文本 + 铅笔按钮；双击名称、点铅笔、右键「重命名分组」都弹出同一个
  `InputDialog`（owner = 设置窗口，标题 / 提示 / trim 校验 / 空名提示 / 同名不写盘口径与超级面板共用
  `GroupRenameRules` + `PanelGroupOps.Rename`）。确认后保存分组名、刷新卡片与超级面板并提示「分组名已保存」；
  取消不改。单击 / 双击名称不参与拖动，仅左侧手柄起拖。
- **分组排序**：分组卡片左侧手柄按住拖动（SizeAll 光标 + 幽灵 + 主色插入指示线），松手立即写回并重建；
  提示行写明「按住分组左侧手柄拖动可调整顺序，松开立即保存」。名称文本、铅笔、删除按钮不参与起拖。
- **分组跨区域移动（拖动）**：拖分组手柄到左侧场景行（含「通用」与上下文子场景）停留约 0.65s 自动切换场景 / 区域，
  幽灵与鼠标捕获保持，切换后重建详情、`GroupDragSort.ResetTargetAfterRebuild` 丢掉旧指示线；松手仍在该行
  落到目标场景 / 通用末尾。只做移动，不做拖拽合并；同场景行松手忽略；回到右侧仍按原分组顺序重排。
- **磁贴跨区域**：拖动磁贴到左侧场景行（全局场景 / 上下文场景含子场景 / 通用）停留约 0.65s 自动切换（行先浅灰高亮 + 底部提示），
  右侧详情切到该场景（行切换不写模型）后继续拖动、松手按目标分组落位。也可直接在该行松手，不经 650ms 落到该行场景第一组末尾
  （`TileDragSort.SceneDropTarget` 优先于旧占位）；源场景行松手 no-op；Esc / 空白 / 无效行不写模型。源分组移空仍保留空分组，
  落位立即落盘并与超级面板同步。
- **滚动**：拖动磁贴 / 分组时右侧 `DetailScroll` 支持滚轮滚动与上下边缘自动滚动（详见 §4）。
- **分组跨区域移动 / 合并（菜单）**：超级面板的分组菜单（分组标题、左缘轨道锚点、分组内空白处）与设置页面板管理的分组卡片右键
  都有「移动到场景 ▸ / 合并到分组 ▸ / 合并到场景 ▸」。目标按「全局场景 / 上下文场景 / 通用」分组标题展示，
  跨区域全部合法（全局场景、上下文场景含窗口子场景、通用之间可互相移动 / 合并），子菜单长列表沿用
  `MaxHeight=520` 滚动；排除源所在场景自身与源分组自身。目标枚举只有 `PanelGroupTargets` 一份
  （「复制引用到 / 复制副本到」目标菜单共用同一份场景/通用遍历顺序），菜单构造只有 `Views/Controls/PanelGroupMoveMenu` 一份。
  - **移动到场景**：把整个分组从来源列表移除并追加到目标场景 / 通用末尾，保留分组 Id、名称、动作顺序；
    非破坏性操作不弹确认框；目标为源所在场景本身 / 同列表 no-op。完成后重建超级面板 / 刷新设置页并写底部状态。
  - **合并到分组**：源分组动作按顺序追加到目标分组末尾（按动作引用字符串去重），删除源分组；
    目标为源分组自身时 no-op。
  - **合并到场景**：源分组动作按顺序追加到目标场景**第一个分组**末尾（去重）；目标场景还没有分组时新建一个与源分组的同名分组接收动作；
    目标场景已含同名分组也直接并入第一个分组，不另建重名组；目标为源所在场景本身 no-op。
  - **破坏性确认与空组兜底**：合并到分组 / 合并到场景必须先弹 `ConfirmDialog`（`danger: true`，确认按钮红字），
    写明源分组名与动作数、目标场景 / 分组、预计并入数、跳过重复数、源分组将被移除；若源场景 / 通用只剩这一个分组，
    写明将自动补默认空分组（场景补「开始」，通用补「常用」）。取消不写盘、不推进 Revision；确认才调用
    `PanelLibrary.MergeGroupIntoGroup` / `MergeGroupIntoScene`，Save + NotifyChanged 并返回并入数 / 跳过数 / 目标组名 / 补组信息。
    移动与合并之后源列表为空都由数据层自动补默认空组；全局 / 上下文 / 通用数据互相隔离，落盘重读一致。
- **面板 / 动作组入口**：超级面板分组标题 / 分组内空白处右键与设置页面板管理分组右键都有「从动作组添加 ▸」，
  子菜单列 `名称（N）`，点击并入该分组末尾（去重，动作组不变，不弹确认），执行后重建面板并给 Toast / 状态行；
  超级面板场景标签右键（全局场景 / 上下文场景 / 通用）有「添加动作组到场景 ▸」/「添加动作组到通用 ▸」，
  点击 `ActionGroupOps.AddToScene`：场景无同名分组则末尾新建，已有同名分组则并入末尾（去重），也是引用快照。
  无动作组时这些子菜单整项隐藏；入口构造统一在 `Views/Controls/ActionGroupTargetMenu.cs`，规则与文案见
  [action-groups.md](action-groups.md)。拖入 `.ltag` 动作组包同样只导入动作组库、不自动挂进任何场景分组。
- 右边场景名、匹配条件折叠 / 展开、分组重命名 / 右键菜单 / 删除、添加分组 / 磁贴、`.ltact` / `.ltag` 拖入等原入口不变。

「禁止弹出」页（`PanelManageView` 的 `PageBlocked`）列 `PanelConfig.Blocked`：手动填进程名（如 `game.exe`）或完整路径回车 / 点「添加」，
也可「点选窗口…」走既有窗口点选器（`SystemPickerDialog.PickWindow` / `WindowPickOverlay`）直接取光标下窗口的 exe 文件名
（`BlockedWindowPicker`：优先完整路径的带 `.exe` 文件名，拿不到路径退回进程名补 `.exe`，与前台 `ExeName` 同形；
忽略大小写去重，取消 / 本产品窗口 / 没有可用进程信息时不写入）。

名单内窗口的行为与关闭鼠标弹出总开关一致：鼠标钩子（`MouseHook`）在右键 / 中键按下时经 `HookMirror.Blocked` 不可变快照同步判定光标下目标
（口径同 `SuperPanel.ShowCore`：顶层窗口 → 空 / 本产品浮层回退前台 → 解析失败再回退前台），命中则**整组原样放行**——
不吞 down/up、不注入、不进入长按 / 移动候选或中键弹出、不激活目标窗口，原窗口的右键菜单 / 中键 / 逻辑完全不受影响。
名单外窗口按上面的弹出方式设置弹面板（长按右键 / 按住右键移动 / 鼠标中键）。
`PanelLibrary` 在加载 / 保存后发布快照（宿主保存 → `config.changed` → 执行器重载），名单为空时钩子跳过所有窗口 / 进程解析。
匹配口径只有 `PanelLibrary.MatchesBlocked` 一份（trim、跳过空项、忽略大小写、按 `ExeName` 或 `ExePath` 命中），
宿主 `SuperPanel.ShowCore` 仍保留名单检查拦截键盘等其它入口。

## 9. 暂存区

- 面板左栏的卡片 = 草稿（`DraftStore.List()`），按类型分两段：**动作**在上、**子动作**在下，段标题带数量；
  空的那段整段隐藏。单击直接运行，编辑在右键「在编辑器中打开」。
- 设置 →「动作 → 暂存区」是同一份草稿的列表页（`Views/Controls/StashSettingsView`）：一行一份，列为
  `勾选（批量管理时显示）/ 草稿 / 类型 / 状态 / 来源 / 更新时间 / 操作`；搜索 + 类型筛选 + 计数 + 刷新 + 批量管理；
  行右侧常驻 `▶ 试运行 / ✎ 编辑 / ✓ 采纳 / ✕ 删除 / ⋯ 更多`，双击整行编辑，右键完整菜单与面板卡片一致（含子动作菜单、
  「采纳到场景」子菜单、覆盖来源、复制名称 / Id、打开草稿目录）；底部「打开暂存目录 / AI 接入设置 / 清空暂存区」。
  动作管理页右上角「暂存区（N）」按钮跳到同分组的这一页，不再打开超级面板。
- 批量管理（三页统一：动作管理 / 子动作库 / 暂存区）：工具栏「批量管理」↔「完成」，进入后出现选择栏
  （`已选 N 项`、`全选当前列表`↔`取消全选`、`批量删除`）与行首勾选列；全选只作用于当前筛选后的列表。
  删除前确认一次，写明数量、不可恢复与连带影响；删完退出批量态、清空选择并刷新列表与计数。
  逐条复用既有单条删除入口（动作 `ActionWrites.Delete`、子动作 `SubActionStore.Delete`、草稿 `DraftStore.Delete`），
  个别失败汇总成「成功 N 项，失败 M 项」并列出原因（`BatchDeleteFeedback` 统一提示）。
  草稿批量先按 `DraftStore.PlanDelete` 排序并识别被未选草稿引用的守卫拦截项；单条与批量的确认都在调用方，
  `StashOps.Delete` 只负责删除与失败提示。宿主转发逐条发送 `panel.op stash.delete`，`actions.changed` 回来后
  设置页与面板暂存卡片、左栏计数一起刷新；本地删除后 `StashPane.RefreshCount()` / 面板刷新同样同步计数。
- 动作草稿采纳三项平级：`采纳`（只进动作库）/ `采纳到场景`（全局场景 › 分组，插到末尾）/
  `覆盖「X」`（有来源动作时才出现）。
- 子动作草稿走另一套菜单：`采纳为公共子动作` / `另存为新子动作` / `覆盖「X」`（有来源子动作时），
  不出现「采纳到场景」；卡片会标「公共子动作 · 输入 N / 输出 M」。
- 已采纳过：动作草稿第一项叫「另存为新动作」；子动作草稿叫「另存为新子动作」。
  动作的「采纳到场景」复用 `PromotedActionId`，只插引用。
- 草案之间可以互相调用：动作草稿里的 `sub.run` 能选中「子动作草稿」（选择器里标「草稿 · 未采纳」）。
  解析顺序是动作内 → 子动作草稿 → 正式库，同 id 草稿优先；正式动作只看正式库。
  因此采纳动作草稿前必须先采纳它引用的子动作草稿（`DraftPromoter` 会拦），
  删除还被草稿引用的子动作草稿也会被拦（`DraftStore.Delete` 要 `force` 才删）。
- 「采纳到场景」只列全局场景；要放上下文场景用磁贴右键「复制引用到」。
- 采纳到场景：未钉住时关面板并记成「下次打开停在动作页、滚到那个分组」；钉住时面板保留，原地切到动作页对应分组。
- 写操作只有一份实现 `Features/Panel/StashOps.cs`（宿主经 `panel.op` 调用）；设置页在宿主里同样转发，`actions.changed`
  回来由 `ConfigHelper.RefreshOpen()` 刷新已建页，面板 `Refresh()` 同时刷新暂存区卡片与计数。
- 动作单元：`ltools.stash` 模块（默认 `list`）——`list` 按 `kind` 列草稿（id / 名称 / 类型 / 状态 / 步数 / 更新时间）；
  `run` 按 Id 或名称把一份草稿**内联**跑在本次运行里（`ActionEngine.RunProgramInline`：不另起运行、不抢互斥；
  子动作草稿按变量默认值跑，声明为 `output` 的变量回到步骤输出 `outputs`）。
- 模态框 / 编辑器：未钉住时先关面板（`CloseForFeature()` / `CloseAfterUse()`）；钉住时保留面板，
  编辑器 / 确认框带置顶标记抬到面板 / 置顶设置窗上面（跨进程经 `ActionOpRequest.Topmost`，本地走 `StashOps`
  的可选 `topmost` 参数，默认 `false`），不拿隐藏的 Topmost 面板当模态框 Owner。页内轻提示保留面板。
  动作编辑器这类**非模态**窗口用 `TakeFeatureOwner()` 拿面板当 Owner，随面板一起关闭时解除 Owner 与置顶。

## 10. 内置功能页（左栏第三页）

- 条目**只来自** `FeatureCatalog.OnFeaturesPage`（`FeaturesPageOrder` 那八条：采集历史 / 贴图管理 /
  打开速记 / 打开设置 / 局域网共享 / 键鼠回放 / 辅助工具 / 操作指南）。
  不另写「窗口清单」——想加一个窗口，在目录里加一条（`ltools.*`）再把它写进那个数组。
- 只收**宿主侧、会开窗口 / 一眼能看到结果**的；截图、贴图、录制、停止、退出这类「一下就做完」的留在磁贴 / 快捷键。
  「运行中的动作」的数据在提权执行器（窗口与注册表同进程），宿主页里开出来是空的，所以它的入口仍然只在托盘。
- 页面上按 `FeatureDef.Category` 插小标题，所以页面顺序里同一分类必须连续（`--selftest --filter features` 守着）。
- 点一行 = `CloseAfterUse()`（钉住时不收）→ `FeatureRunner.TryRun(默认引用)`；图标取 `IconCatalog`（`ActionIconView` 渲染 Phosphor Regular，16px，无底无框）。
  非钉住时面板马上收，但停留页保持 `features`：下次打开还停在功能页，接着点别的功能。
- 每次进页重建（九行，比记「哪条变了」便宜）；宿主 / 只读预览下同样能开（窗口本来就在宿主）。
- 动作单元 `ltools.panel` 模块（默认 `open`）——`open`（`page` = 上次的页 / 动作 / 暂存区 / 内置功能）与 `close`
  （钉住时也真关）走 `panel.show` 的 `page` 字段与 `panel.close` 事件，窗口仍只在宿主开 / 关。

## 11. 记住状态

`PanelPreferencesDto`：宽高、显示分组标题、紧凑磁贴、全局占比、`LastPage`（`actions` / `stash` / `features`）。
`LastPage` 只在关窗时写回（与尺寸 / 分割比例同一个 dirty + `PanelLibrary.Save()`），切页不落盘。
未配置提示的 `HintDismissed` 也在关窗写回；设置里可「重新显示未配置提示」。

- 宽高是 **DIP**（`Config/PanelConfig.cs` 注释为准），读回只做上下限钳制；不落物理像素、不新增字段、不做旧值迁移。
  窗口用独立的「偏好 DIP」（`_preferredWidthDip` / `_preferredHeightDip`）做唯一尺寸依据：每次按所在显示器
  **实时缩放**现算物理宽高（`ScreenPlacement.FitPanelPixels`），超出工作区只把这一次显示临时压进工作区，
  不覆盖偏好 DIP；DPI / 缩放放大再缩小（如 100%→150%→200%→100%）后始终按当前档位得到与冷启动一致的尺寸，
  不会停留在放大后的物理尺寸或被系统夹小后越缩越小。
- 唤起定位按**唤起光标所在显示器**实时查询（`Screens.At` 的物理工作区 + 有效 DPI）：面板以光标为中心，
  越界整体平移进工作区（`ScreenPlacement.PlacePanelAtCursor`）；`Show` 后用物理矩形钉位（`WindowPlacement`），
  隐藏待命窗口（`Prewarm` 后 `Hide`）每次 `Adopt` 必重算，不读旧 `TransformFromDevice` / `SystemParameters.WorkArea`。
  WPF 窗口 DPI 与所在显示器实时缩放不一致（隐藏待命期间系统改了缩放、漏收 `WM_DPICHANGED`）时由
  `WindowPlacement.SyncDpi` 补同步后再钉位。
- 显示期间 DPI / 显示设置变化（`DpiChanged` + `DisplayWatcher`）：按当前缩放重算偏好 DIP 对应尺寸（过大压进工作区），
  保留用户位置并把整块夹回当前显示器工作区；系统在 DPI 切换时夹取写回的临时 `Width/Height` 不当作新尺寸；
  钉住时同样只重算尺寸 / 夹位不重置。
- 只有用户手动拖边框调整大小（`WM_SIZING` → `WM_EXITSIZEMOVE`）才更新偏好 DIP（物理矩形按实时缩放折回 DIP）；
  关窗落盘写偏好 DIP，不写系统临时夹取值。

## 12. 硬约束

- 面板结构改动（拖磁贴 / 分组改名 / 增删场景）由宿主直接落 `panel.json`；执行器改的那份走 `data.write`，
  宿主只在「对端写的」时重读，避免打断正在拖的磁贴。
- 动作级操作走 `ActionWrites`（`action.*`）；只有悬浮 / 宏 / 暂存区仍走 `panel.op`。
- MCP 配置读写 `panel` 域经 `PanelStore.Modify` 校验后落 `panel.json`：新增场景 / 分组用 `PanelLibrary.NewSceneId / NewGroupId`（须省略 `id`，自带新 `id` 拒 `client_id`）；上下文子场景 `parentId` 只能指向上下文根场景（不自指 / 悬空 / 成环，`parent_invalid`），删上下文场景级联删子场景并回 `cascaded:{scenes,groups}`；每个场景与 `context.common` 至少保留一个分组（删最后回 `not_allowed`）；新场景缺 `groups` 补默认组「开始」并进 `assigned`；写后 `PanelLibrary.Reload(anchor)` + `ConfigStore.NotifyChanged()` 并回读校验 `revision`。
- 改菜单 / `MenuFx` 后跑 `tests/MenuConeSmoke` 与 `tests/PanelDragSmoke`。
