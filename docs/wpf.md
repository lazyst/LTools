# WPF 与界面约定

一句话：**窗口尺寸、置前、主题、输入框、菜单、搜索都有唯一实现；新增窗口照抄最近的一扇。**

## 1. 代码组织

- 1000 行以上的窗口按职责拆 `partial`（`Views/SuperPanel.*.cs`、`Views/ActionEditor/ActionEditorWindow.*.cs`）：
  主文件只留字段 / 构造函数 / 窗口事件，其余按「构建 / 导航 / 菜单」「步骤 / 拖动 / 变量 / 试运行」分文件。
- 共用小工具各只有一份，别再写第 N 份：
  `VisualTree.FindAncestor<T>` / `IsInside`、`ThemeBrush.Frozen/Pen/DashPen`、`AtomicFile`、
  `JsonlHistory<T>`、`HistoryPrune`、`ConfigStore.Anchor`、`FrameCursors.For`、`Native/KeyState`。
  目录名取 `AppPaths` 的属性，别现拼 `Path.Combine(DataRoot, "x")`。
- `GlobalUsings.cs` 已把 `Button` / `Key` / `MessageBox` 统一到 WPF；不要引 WinForms。
  文件夹选择用 `Microsoft.Win32.OpenFolderDialog`。
- 加共用件前先确认它是「同一语义的第 N 份」，不是就别抽。
- **自绘控件 / 分层窗口性能**：`MeasureOverride` / `OnRender` 必须幂等，测量不得在旧结果上持久累积
  （`CaptureTableGrid` 每次从基础列宽重算 + 视口裁剪 + `FormattedText` / 主题画刷缓存）；
  缓存淘汰或后台完成不得形成自失效 `InvalidateVisual` 循环（`CaptureOcrCanvas` 当前层 `OcrPlanSlots` 常驻、
  不可见只落槽不重绘、隐藏取消在途任务）；`AllowsTransparency=True` 分层窗口避免无合并的窗口重排与同步
  `UpdateLayout()`，尺寸 / 视口变化合并到单次 `Dispatcher.BeginInvoke`（`ReplanPreview`、
  `TableScroll.ScrollChanged` 的 `ViewportWidthChange`），预览 `SetImage` / `SetPaneSide` 同输入不重写。

## 2. 窗口尺寸

`Views/WindowSizing.cs`（`App.OnStartup` 挂一次类处理器）：

- 25 个窗口在 XAML 声明 `views:WindowSizing.Mode`：`Dialog`（SizeToContent）/ `Main`（固定尺寸）/
  `Overlay`（全屏遮罩 / 悬浮 / Toast / 提示，完全不干预）。没声明的按属性推断。
- 每次 `Loaded/SizeChanged/LocationChanged/StateChanged` 按**所在显示器工作区**重算：
  整块夹取（含 24 DIP 留白）用于打开与 Dialog 内容变高；宽松夹取（至少留 80 DIP + 标题栏不出顶边）
  用于用户拖动、Main 改尺寸、状态切换还原。
- 边界取有符号值（越过边缘按 0），窗口不会彻底消失；`KeepVisible` 比窗口大时按窗口尺寸算。
- `Dialog` 设 `MaxHeight/MaxWidth`（内容是 `*` 滚动）；`Main` 只夹宽高与位置、**不设 MaxHeight**；`Overlay` 跳过。
- `Main` 默认尺寸 = 工作区 × 0.75，只放大不缩小，`SizeApplied` 保证只跑一次；`Manual` 豁免。
- 状态切换必须幂等：`NormalBounds` 记正常态几何，`WasNonNormal` + `IsIconic` 期间整段跳过夹取，
  `RestoreNormalBounds` 原样恢复；`SaveNormalBounds` 拒绝小于 Min 尺寸。
- 没有可用宿主（null / 未加载 / 隐藏 / 最小化）时由 `WindowSizing.CenterWhenNoOwner(window, owner)` 改成屏幕居中并补
  `ShowInTaskbar = true`；`Loaded` 里的全局兜底 `CenterIfOwnerMissing` 仍兜住漏写 `CenterWhenNoOwner` 的裸
  `CenterOwner` 窗口（居中 + 补任务栏按钮）。普通模态弹窗一律走第 3 节的 `WindowDialogs.ShowDialog`；
  带可选宿主的普通非模态窗口走第 3 节的 `WindowDialogs.ShowWindow`（同一套 `CenterWhenNoOwner` / 任务栏 / 归属决策）。
- 改夹取前跑 `sizing-min-smoke` / `sizing-fix-smoke`（仓库外）与 `tests/TextWindowSmoke`。

### 2.1 屏幕几何与 DPI（唯一入口）

- 所有窗口 / 提示定位统一走 `Native/Screens.cs`（`Screens.At` / `FromWindow` / `Primary` / `VirtualDesktopDip`）：
  每次实时 `MonitorFromPoint／MonitorFromWindow → GetMonitorInfo → GetDpiForMonitor(EFFECTIVE)` 得物理矩形、工作区、有效 DPI；
  `ScreenGeometry` 的 `WorkAreaDip / ToDip / ToPixels` 只用**该显示器自己的 Scale**，保留副屏负坐标。**不缓存屏幕矩形与比例**。
- 纯落点算法只有一份：`Core/ScreenPlacement.cs`（面板居中夹取 `PlacePanelCentered`、Toast 六方向锚点与堆叠 `ToastStack`、
  托盘菜单物理夹取 `PlaceContextMenuPhysical`、物理矩形夹回 `ClampPhysical`）
  与既有 `Core/HintPlacement.cs`（跟随鼠标提示翻边）、`WindowSizing.ClampPosition / ClampMovedPosition`（窗口整块 / 宽松夹取）。
- **业务代码不再用 `SystemParameters.WorkArea / VirtualScreenLeft|Top|Width|Height` 做几何**：它们是进程级静态缓存、只代表主屏，
  DPI / 分辨率 / 任务栏变化或 System DPI Aware 进程下会和窗口实际标尺脱节（`--selftest --filter screen` 守纯逻辑；
  真实几何改动前 grep 确认清零）。合并 `_busy` / 状态切换逻辑保留在 `WindowSizing`。
- 变化重算：`Core/DisplayWatcher.cs` 订阅 `SystemEvents.DisplaySettingsChanged / UserPreferenceChanged` 在 UI 线程防抖广播
  （系统线程回调必须投回 UI 线程；退出时 `Stop` 反订阅）；`WindowSizing` 另接 `Window.DpiChanged / IsVisibleChanged`，
  面板 / Toast / MouseTip 接各自 `DpiChanged`。隐藏待命窗口（面板预热窗、提示）不假设收到 `WM_DPICHANGED`：
  **每次 `Adopt / Show` 都按当前显示器强制重算**，显示后一帧物理钉位 / 重排（`WindowPlacement.ApplyPhysical`）幂等收敛；
  面板若发现 WPF 窗口 DPI 与所在显示器实时缩放不一致，先经 `WindowPlacement.SyncDpi` 补同步（必要时补发一次
  `WM_DPICHANGED`）再钉位。
- 手动定位的覆盖层 / 提示 / 面板：用实时 `ScreenGeometry` 算**物理矩形**，`Show` 后经 `Views/WindowPlacement.cs`
  （`SetWindowPos`，不改 Z 序、不抢焦点）钉位；不要再用隐藏窗口的 `TransformFromDevice` 换算光标 / 物理工作区。
- **Toast 物理钉位**：`ToastService.Reflow` 实时取 `Screens.Primary()` 的物理 `WorkBounds` 与 `Scale`
  （主屏查询失败才退到光标所在屏），卡片物理尺寸优先 `WindowPlacement.PhysicalRect` 实际宽高
  （无句柄才 `DIP × scale` 兜底并告警），边距 / 间距 = `12 / 8 DIP × scale`，沿用 `ScreenPlacement.ToastStack`
  后经 `WindowPlacement.MovePhysical`（`SetWindowPos`）钉位；**不再写 `Window.Left/Top`**
  （仅无 HWND 兜底）。移动后再按物理矩形校验，越出目标工作区就用 `ScreenPlacement.ClampPhysical` 夹回并记 `[Toast]` 告警；
  保留 `DpiChanged / Loaded / DisplayWatcher / ShowAfterCapture` 重排，重排自身防重入。窗口自己的 WPF `DpiScale`
  不参与最终定位（`tests/DpiSmoke` 注入窗口 1.5 / 2.0 失配回归）。
- **托盘右键菜单不经 H.NotifyIcon 的 DPI 换算**：`App.BuildTray` 订阅 `_tray.PreviewTrayContextMenuOpen`，
  `e.Handled = true` 跳过 `TaskbarIcon.ShowContextMenu` 的 `AbsolutePoint` + `ScaleWithDpi` 赋值，改由
  `TrayMenu.OpenAtCursor()`：`Win32.GetCursorPos` 取实时物理光标 + `Screens.At` 取所在屏实时 `Scale / WorkBounds`，
  先按 `cursor / scale` 给 `AbsolutePoint` DIP 初值落首帧，再取 popup HWND（`PresentationSource.FromVisual(Menu)`，
  未就绪在 `Opened` / `DispatcherPriority.Loaded` 重试）、`SetForegroundWindow`，用
  `ScreenPlacement.PlaceContextMenuPhysical` 算物理位置 + `SetWindowPos` 夹取（越右左移、越下上移，兼容负坐标副屏与任务栏换边）。
  **不要调用库的 `ShowContextMenu`，也不要让静态 `DpiFactor / ScaleWithDpi` 参与任何最终定位**；
  菜单条目 / 刷新 / 左键双击仍沿用 `TrayMenu` 与 H.NotifyIcon 原机制。
- 光标拖动（贴图移动 / 成组与多选拖动 / 穿透控制栏移动）统一以**物理像素**为基准：起点取
  `WindowPlacement.CursorPixels` 与 `PhysicalRect`，位移用 `PinMath.VirtualDesktopPhysical` +
  `ConstrainGroupMove`（`KeepVisible` 按光标所在屏缩放换成物理像素）约束，每帧 `WindowPlacement.MovePhysical`
  （`SetWindowPos`，不改尺寸 / Z 序 / 焦点），WPF 自己把 `Left/Top` 更新成所在屏 DIP。**不要再用窗口的
  `TransformFromDevice` 把光标物理坐标折成 DIP 再做位移**（跨异 DPI 屏会混两套比例而跳变 / 漂移）；
  多选的 4 DIP 门槛与抖动采样用 `PinMath.DipFromPixels` 从物理位移折回 DIP（按开始拖动 / 当前光标屏缩放）。
- 多进程边界：跨进程坐标保持物理像素（`panel.show` 的 X/Y 由提权侧 `GetCursorPos` 取得）；DIP 换算只在窗口所在进程内按目标显示器实时做。
- 进程 DPI 感知：`LTools.exe` / `UiHost.exe` / `LTools.ScriptHost.exe` 都声明 `PerMonitorV2`（见 `docs/build.md` §5）；
  新进程 / 新宿主必须带清单，不能靠被引用程序集的模块初始化器兜底。

## 3. 置前与置顶

- 「第一次打开落在当前窗口后面」用 `Views/WindowFront`：`Show` / `Bring`（激活 → Background 再确认 →
  借 Topmost 抬一次再翻回原值 → `WindowAction.ActivateNoWait`）。判断「已在前面」只认 `GetForegroundWindow`。
- **模态弹窗只走 `Views/WindowDialogs.ShowDialog(dialog, owner, topmost)`**（唯一入口）：
  - 宿主判定 `CanOwn`：非空、非自己、已加载、可见、未最小化、同一 UI 线程；隐藏 / 未加载（例如 `StepAside`
    让开的面板）视同无宿主。有可用宿主才挂 `Owner`、`Topmost = 请求置顶 || 宿主.Topmost`、
    `ShowInTaskbar = false`、相对宿主居中；无宿主时 `Owner = null`、`Topmost` 只按显式请求、
    `ShowInTaskbar = true`、屏幕居中。
  - 统一 `WindowFront.Attach(dialog)`（挂 `Loaded` / `ContentRendered`，幂等）显示后激活 / 提到前台；
    宿主是 `SuperPanelWindow` 时包一层 `panel.BeginModal()` 模态镜像（钩子不把点弹窗算点外部）。
  - 各对话框的 `Show(...)` 不再手写 `Owner / Topmost / ShowInTaskbar / CenterWhenNoOwner / WindowFront.Attach`；
    决策纯函数 `WindowDialogs.ResolveChrome / CanOwn` 进 `--selftest`。`WindowSizing.CenterIfOwnerMissing` 只是兜底。
- **普通非模态窗口的用户可见入口统一置前与兜底**（新建 `WindowFront.Show`、复用 / 从最小化还原 `WindowFront.Bring`，
  不得只写裸 `Show()` / `Activate()`）：
  - 带可选宿主的普通非模态窗走 `WindowDialogs.ShowWindow(window, owner, topmost)`：与模态同一套 `CanOwn / ResolveChrome`
    （有可用宿主 → 挂 Owner、跟随宿主置顶、`ShowInTaskbar = false`、相对宿主居中；无宿主 → 不置顶、`ShowInTaskbar = true`、
    屏幕居中），再由 `WindowFront.Show` 显示后提到前台并取得焦点（如采集历史「查看大图」）。
  - 无宿主参数的普通窗口（图片编辑 / 切图 / 拼图 / 全屏画布 / 采集历史 / 贴图管理 / 渲染进度 / 裁剪 / 速记 / 设置 /
    指南 / 动作编辑器 / 用户 XAML 窗口等）保持自带 `CenterScreen` + `ShowInTaskbar = true`（`RecordRenderWindow` 按录制区域
    所在屏手工居中，同样 `ShowInTaskbar = true`），新建走 `WindowFront.Show`，已有窗口重新唤起或从最小化还原走
    `WindowFront.Bring`。
  - 审计范围是用户可见的普通窗口；**遗留例外只有真正的覆盖层与非激活工具窗**，它们不套普通主窗的归属 / 任务栏 / 居中属性：
    截图 / 贴图 / 录屏覆盖层与控制条（`CaptureOverlayWindow` / `CapturePinWindow` / `CaptureRecordWindow` /
    `PinClickThroughBar` / `PinShadowWindow` / `PinHideHandleWindow` / `CaptureFloatingBarWindow` / `CaptureTextSelectWindow` /
    `RecordBorderWindow` / `RecordRegionWindow` / `RecordAnnotationWindow` / `RecordAutoHideTab` / `RecordWebcamWindow` /
    `RecordCountdownWindow` / `GlobalCanvasWindow`）、`FloatWindow`、`ToastWindow`、`MouseTipWindow`、`ProgressWindow`、
    `GuidePill`、`RecordingIndicatorWindow`、`CaptureOriginalPreviewWindow`、`PinDragExport` 预览、`WindowPickOverlay` /
    `ControlPickOverlay` / `ScreenPickerWindow`。隐藏预热窗与 `AiToolHandlers.UiPreview` 的屏幕外渲染窗从不出现在用户面前，
    不在这份入口清单里。
- 全项目除 `App.xaml.cs` 启动期单实例提示（WPF 还没起来）外不再调用 `MessageBox.Show`；确认 / 提示统一走 `ConfirmDialog`。
- **长驻编辑窗口（动作编辑器 / 子动作编辑器）非模态**：`Show()` + `Closed` 回调保存结果。
  用 `ShowDialog` 会把同一 UI 线程上的窗口全禁用，用户就点不了设置页。确认框 / 选择器仍用模态。
- 不抢焦点但要在最前：`ShowNoActivate()` / `RaiseNoActivate()`（TOPMOST → NOTOPMOST，不 `Activate`）；
  用户钉住的窗口（`Topmost=true`）直接返回。
- **常驻 Topmost 只给工具层**：面板 / 悬浮 / 贴图 / 全屏覆盖层 / Toast / 运行指示器 / 鼠标提示 / 截图内部小窗。
  普通弹窗只在有置顶宿主或显式 `topmost` 请求时置顶；无宿主时 `ShowInTaskbar = true`、不强制置顶、显示后抢一次前台。
- 钉住的面板打开的二级窗口（设置 / 非模态动作编辑器）用 `SuperPanel.AdoptWindow` 挂成面板 Owner 并
  `Topmost = true` 跟随置顶；面板主动关闭时 `ReleaseAdoptedWindows` 摘掉 Owner、恢复非置顶（连同它自己开的子窗口）。
  跨进程发来的暂存区对话框（宿主设置页 → 执行器）由 `ActionOpRequest.Topmost` 透传强制置顶，默认仍为 `false`。
- 覆盖层 / Toast / 贴图这类 `WS_EX_NOACTIVATE` 窗口不要接 `WindowFront`。
- 置顶小窗挂 `Views/StayClickable.cs`（被 `WM_ENABLE(0)` 后自愈），别靠等模态窗口关掉。

## 4. 主题与控件

### 4.1 配色（DeepSeek 靛蓝）

- 唯一入口是 `Themes/Modern.xaml`：`Bg / Surface / SurfaceAlt / Border / Text / Primary …` 一组 `*Color`
  + 对应 `*Brush`。窗口里只引用 Brush，别就地写十六进制；查不到语义再加一个 token。
- 大面积是白 + 冷灰：画布 `#F9FAFB`、侧栏 `#F4F6FA`、卡片 `#FFFFFF`、描边 `#E7E9EE` / `#D8DCE4`。
  正文 `#1B1F27`、次要 `#6B7280`、提示 `#9AA3AF`。
- 主色 `#4D6BFE`（悬停变深 `#3A55E5`、按下 `#2A44CC`），**只做交互主色**：主按钮、当前项、勾选、
  焦点边、链接（`#3A55E5`）、编辑器选区（`#DCE4FE`）。不要拿它铺大面积，也不要当深色墨水。
- **`PrimaryBrush` 不当深色墨水**：ToolTip 是白底黑字（`SurfaceBrush` 底 + `TextBrush` 字 + 1px
  `BorderBrush` 描边、`CornerSm` 圆角，不加箭头 / 深色底 / 渐变，深色窗口上也读得清）；代码高亮的
  `Keyword` / `Tag` 也是正文墨色（全蓝会糊成一片）；深色底上的品牌强调用 `AccentOnDarkBrush`（`#7C93FF`）。
- 选中 / 导航统一「浅主色底 + 深主色字」：选中底 `#EAEEFE`（`SelectedBg` / `NavSelectedBg` / `PrimarySoft`），
  导航选中文字用 `NavSelectedTextBrush`（`#2A44CC`，与 `PrimaryInkColor` 同值），不用 `PrimaryBrush`
  （`#4D6BFE` 压浅主色底仅 3.74:1）。别用灰底黑字，也别把选中铺成实心蓝块。
- 左侧导航有独立语义色，不动全局 `SecondaryTextBrush` / `HintTextBrush` / `PrimaryBrush`：一级文字
  `NavTextBrush`（`#374151`）、二级子项 `NavSubTextBrush`（`#4B5563`）、选中文字 `NavSelectedTextBrush`
  （`#2A44CC`）、可展开箭头 `NavChevronBrush`（`#556070`）；均对侧栏底 / 悬停底 / 选中底 ≥ 4.5:1。
  设置左栏 `NavRow` / `SubNavRow` 与共用 `NavRow`（采集历史 / 贴图管理左栏）的选中态都遵守这套字色。
- **轻提示一律白底深色字**：`ToastService`（角落提示卡片）与 `TrayService.Notify`（跟随鼠标的提示）
  共用主题的 `TipCard` / `TipTitle` / `TipBody`（`SurfaceBrush` 底 + `TextBrush` 字 + 1px `BorderBrush`
  描边 + `CornerLg` 圆角 + 克制阴影，字号 13）。语义色只落在左侧 4px 色条 / 图标 / 1px 细边这类小面积上，
  **不把整张卡片铺成红 / 绿深底**；窗口里不许再就地写颜色与字号，调用方只给文字与语气。
  跟随鼠标的落点只有 `Core/HintPlacement.cs` 一份（光标右下角、偏移 16 DIP、贴边自动翻转并留 8 DIP）。
  登记表 `Core/HintRegistry.cs`；`--selftest --filter toast` 断言白底深色字、样式键唯一与三种贴边情形。
- **深色只留给遮罩上的提示**（已登记例外）：屏幕取点 / 取色的顶部说明卡片（`ScreenPickerWindow.HintBox`）、
  窗口点选（`WindowPickOverlay.HintBar`）、控件点选（`ControlPickOverlay.TopBar`）压在实时画面 / 遮罩上方，
  白底遇到浅色画面会失去对比，所以保留深底 + 浅字；理由同时写在 `HintRegistry` 与这几处 XAML 注释里。
  运行指示器 / 录制状态条（`RecordingIndicatorWindow` / `GuidePill`）是常驻状态，不算轻提示，同样保留深底。
  其余深色浮层（截图覆盖层 / 贴图窗口）保持自己的深色配色，不强行染蓝；
  只有品牌小标记 / 描边跟进 `AccentOnDarkBrush`。
- 截图 / 录屏工具条是独立调色板（`CaptureChrome.xaml` 的 `CapturePrimary*`），四色跟主色一致：
  `#4D6BFE / #3A55E5 / #2A44CC / #EAEEFE`。别再写 `#1677FF` / `#3B82F6` 这种随手蓝。
- 状态色各管各的：危险 `#DC2626`、成功 `#16A34A`、警告 `#B45309`。不要为了「清新」把它们染蓝。
- 步骤行是单色正文 + 流程色：结构色只有 `StepDivider` / `StepBlockRule` / `StepCommentBg`；
  流程色（条件 / 循环 / 并行 / 控制）在 `Views/ActionEditor/StepRowText.cs` 的
  `FlowPalette`，按语义分组，只落在关键字 / 折叠箭头 / 2px 竖条 / `├` `└` 连接符。不要再加语法色
  或分类色点。

- 圆角三档：`CornerSm 4`（控件）/ `CornerMd 6`（容器 / 菜单 / 搜索框）/ `CornerLg 8`（浮层 / 窗口）。
  别就地写 5 / 9 / 12 / 14。窗口圆角交给 DWM（`WindowCorners`）；最大化时边框与圆角归零；
  标题栏按钮方角满铺（最大化后能甩到右上角点关闭）。
- `MenuItem` 模板必须保留 `PART_Popup`（双向绑 `IsSubmenuOpen`）、四列布局（22 勾选/图标槽｜Header *｜快捷键 Auto｜14 箭头）：
  勾选态隐藏图标槽只显 ✓/留白，无图标留空不跳字；`Icon` 继承 `Foreground`，`InputGestureText` 为空折叠；
  禁用时字 / 图标 / 快捷键一起灰且不响应 hover；根菜单与子菜单 `ScrollViewer MaxHeight=520`，方向键循环保留。
  子菜单父项走 `MenuFx.Submenu()`（悬停停留 260ms 展开、点了立即展开，离开后 260ms 收起）；
  可点击的子菜单父项走 `MenuFx.CreateActionable` / `MenuBuild.CreateActionableSubmenu`：悬停（260ms）与点右侧
  `Arrow` 只展开子菜单，左键头部（`PreviewMouseLeftButtonDown/Up` 命中本项头部且不在 `PART_Popup` 里）或聚焦按
  Enter/Space 触发一次 `Activate`（一次性防重复；叶子 Click 不冒泡触发父项），仍复用标准模板与
  `PART_Popup` / 四列 / 520 滚动，不改主题模板；
  代码菜单统一走 `Views/Controls/MenuBuild`（`Item` / `Add` / `CheckItem` / `Submenu` / `ActionableSubmenu` / `Separator`），
  破坏性项显式传 `danger: true`（套 `MenuItemDanger`：红字不铺红底，悬停 `DangerHoverBrush`，禁用灰），
  别再按 Header 前缀猜危险项。菜单图标键经 `Features/MenuIcons`（命令词表 + `IconCatalog` 动作图标键 / 单元专用键回退）；
  字形字体统一 `IconCatalog.GlyphFont`（`Segoe Fluent Icons, Segoe MDL2 Assets`：Win11 优先 Fluent，Win10 回退 MDL2；
  只写 MDL2 时 Win11 26H2 的 E8B7 是空白页而非文件夹，分类菜单会显示空方框）。
  动作编辑器「插入动作单元」子菜单的分类与每个单元都要带 `spec.Icon`，不能留空槽；模块行标题默认显示模块原名，
  `UnitCatalog.ModuleMenuTitle` 保留「分类名与模块名相同时显示『{模块名}操作』」的兜底（新 11 类下无同名分类，不触发），
  默认操作提示走 `UnitCatalog.ModuleHint`；
  XAML 内联菜单写 `<MenuItem.Icon><TextBlock Style="{StaticResource MenuGlyph}" Text="…"/></MenuItem.Icon>`。
  动作编辑器左栏工具箱默认按分类列模块行：主行复用 `ToolboxRowButton`、右侧展开箭头用独立
  `ToolboxExpandButton`（只展开/收起内联操作列表，不插入）；模块行点击插默认操作并开抽屉、指针保持箭头。
  低频菜单收尾也统一走 `MenuBuild` / `MenuIcons`：截图工具条参数下拉 / 水印模板（添加模板、删除模板子菜单与删除项显式 `danger`）、
  工具条布局（恢复默认工具栏 `danger`）、「更多」菜单，宏数据选择的录制 / 复制 / 清空（`danger`），
  触发规则「插入变量」，都补齐图标槽或明确危险项，不再裸建 `MenuItem`。
- **输入框编辑菜单**：`Views/Controls/EditContextMenu` 在 `TextBox.Loaded` 类处理器里为未显式设置
  `ContextMenu`（`ReadLocalValue` 仍为 Unset）的输入框挂自绘菜单（撤销 / 重做 / 剪切 / 复制 / 粘贴 / 删除 / 全选，
  按 `ApplicationCommands` CanExecute 置灰）；已有自定义菜单（`SyntaxEditor`、速记 AvalonEdit、`e.Handled=true`）
  原样保留，`PasswordBox` 不挂；每次 `Opened` 把 `CommandTarget` 指向 `PlacementTarget` 并重查 CanExecute。
  两个 `App.OnStartup` 各 `Register()` 一次。
- 「预测锥」`Views/Controls/MenuCone.cs`：斜穿相邻项不换子菜单、划过项压高亮、**停在通道里多久都不让位**
  （明确走出通道才交给指针下那一项；**点击邻项优先于通道**，`MenuCone.Override`）；锥顶在指针离开父项前
  一直跟着指针；`HandOff` 前 `owner.Focus()`、结束显式收子菜单并补高亮。通道里还会停掉 WPF 自己的
  400ms 悬停展开计时器，邻项不会闪一下再收。改菜单后跑 `tests/MenuConeSmoke` 与 `tests/PanelDragSmoke` ⑥⑦。
- **删除 / 清空 / 移除类按钮一律红色**：`BtnDanger` / `BtnGhostDanger` / `BarBtnDanger`（红字红边），
  图标按钮也是；别用 `BtnGhost` / `MiniBtn`。
- **页签三套语言，别混**：截图 Pro 的结果窗是胶囊 `CaptureTab`（RadioButton）；脚本动作的测试面板是
  keyed 的 `PanelTabControl` / `PanelTabItem`（下划线：条高 34、选中主色字 + 2px 贴底主色线、
  悬停浅灰上圆角 4、整条底边 1px）；AI 设置页的接入方式是 `AiView` 里的 keyed `AiModeTab`
  （RadioButton 分组的下划线页签：只有 2px 下划线，无整条底线、无悬停底色盒子，悬停只加深文字，
  左右方向键在 `ModeTabs_PreviewKeyDown` 里显式切）。
  `PanelTabItem` 用 `MinHeight 34` 撑满整条，指示线在页签
  **最底边**（盖住条底那条 1px 分隔线），不是文字下沿；悬停底色也撑满整条（下边直角）。
  `PanelTabItem` 与页签头模板根 `Root` 统一 `Arrow`（可点击控件不再用 `Hand`；仅真正打开站外链接的文字链接与超级面板分组轨道锚点 / 加号保留 `Hand`）。
  条左右内边距统一 8，右侧工具区与页签文字同一条基线（34 高里垂直居中）。
  都是 keyed，**不要**改成隐式 `TabControl` / `TabItem` 样式
  （系统页签在截图快捷键窗还有一处）。`PanelTabControl` 的页签右侧工具区挂在 `Tag` 上
  （模板里的 `ContentPresenter` 绑 `Tag`）；键盘行为保持 TabControl 默认（Tab 进内容、
  方向键 / Ctrl+Tab 切页），别把页签的 `IsTabStop` 关掉，焦点框用 `SubtleFocusVisual`。
  用户 XAML 窗口另有一份只并入 `LTools.Ui/Themes/Ui.xaml` 的隐式 `TabControl / TabItem / RadioButton / ProgressBar`
  （见 [ui-kit.md](ui-kit.md)），不要把它们挪进 `Modern.xaml`。
  组件库 `ui:Icon` / `EmptyState.Glyph` 独立工程不能引用 `IconCatalog`，同样用字体族回退
  `Segoe Fluent Icons, Segoe MDL2 Assets`（`LTools.Ui/Icon.cs` 的 `Icon.GlyphFont`），别写死单一 Fluent。
- **提示卡片只报「看不见的结果」**：失败 / 警告、长任务完成（录屏保存、合并、导出、试运行）、
  排队 / 停止、后台事件（收到 / 发送 / 自动停止）、被拦下的无效操作。截图成功与取消、复制、对话框另存、
  贴图、删除、调大小 / 透明度这些一眼看得见的常规操作不要再 `ToastService.Show`。
  统一口径（细节见 `docs/runtime.md` §10）：
  - 窗口内能看到的成功 / 校验 / 状态（设置页、共享页、速记状态栏、裁剪窗、识别结果、备份页）走页内状态或
    就地红字，不叠 Toast；
  - 失败无法在窗口里显示用 Toast error + `ToastService.LongMs`（15 秒自动消失，**不允许 0 时长**），
    可带「查看日志 / 打开文件夹」；警告 / 被拦下 3.2~4 秒；成功 / 普通信息 2~3.6 秒（成功不用 `LongMs`）；
  - 即时开关 / 置顶 / CapsLock 灯 / 放大镜开关保留跟随鼠标轻提示；重要失败不再用 1.8 秒轻提示承载；
  - `ToastService.Show` 不传位置时跟随设置 → 通用 →「默认提示位置」（`AppConfig.ToastPosition`）；
    `ui.toast` 的显式位置原样生效；
  - 无 key 提示在约 1 秒内同标题 + 正文 + 语气就地合并（`ToastDedupe`），带 key 只按 key 就地替换，
    `ui.toast` 不参与同文去重；一个事件只留一条（停止聚合归 `StopCore`，试运行结果归 `RunCore`）。
- `ComboBox` 模板必须保留 `PART_EditableTextBox`，且选中项 `ContentSite` 带 `ContentTemplateSelector`
  （否则 `DisplayMemberPath` 显示成 `ToString()`）。
- 下拉全局行为统一在 `ComboBoxAssist`：打开时按真实视口校正选中项；**悬停条目不许 `BringIntoView`
  把列表顶下去**（最后一项只露半截时鼠标一上去就跳一格），键盘 ↑↓ / Page / Home / End 仍放行；
  关闭状态下滚轮转交外层 `ScrollViewer`（已注册 `SmoothScroll` 时走 `Nudge`，同样平滑）。改这里跑 `tests/TextWindowSmoke` 的「下拉框」段。
- 下拉折线箭头只有 `ChevronDownGeometry` 一份；别写 `Content="▾"`。
- 可展开 / 折叠箭头统一用 `NavChevronGeometry`（10×5 V）+ `Path` 描边 1.6、圆头圆角、`NavChevronBrush`：
  自然方向向下 = 展开（0°），折叠转 -90° 向右。设置左栏父项、隐式 `Expander` 折叠头、动作编辑器分类标题
  共用这一份；不再用 9px MDL2 `\uE76C` 浅灰字形，也别改 `ChevronDownGeometry`。
- **动作图标统一走 `Views/Controls/ActionIconView`**（`IconRef` = `ActionIconRef(Key, TargetKind, Target)` + 继承的 `Foreground`）：普通键由 `ActionIconResolver` 按 `ActionIconView.Weight` 取 `Themes/ActionIcons.xaml`（Bold）或 `Themes/ActionIconsRegular.xaml`（Regular）的冻结 `StreamGeometry`（256 网格、Nonzero），按控件方形尺寸等比居中绘制；`Weight` 默认 Bold，Regular 缺资源 / 缺键时回退 Bold，再回退 `app`；空值 / 未知键 / 裸 `target` 回退 `app`。`custom:<sha16>` 经 `Views/CustomIconCache` 加载 `icons/` 里的规范化 PNG（按路径 + mtime + 大小缓存冻结位图，缺失 / 坏图不缓存并回退内置：简单动作回退其种类内置键，其余回退 `app`），位图原色绘制不随 `Foreground` 染色。目标类简单动作的 `"target"` 先画回退矢量，控件 `Loaded && IsVisible` 后向 `AppIcons` 请求 shell 位图（`ShellIconCache` 256px，`IShellItemImageFactory` 优先、失败回退 `SHGetFileInfo`；后台 STA 串行队列 + 冻结位图 + 按路径 / 类型 / mtime+size 内存缓存 + 负缓存），缓存命中同步显示；目标缺失 / 提取失败标 `TargetMissing` 并触发 `TargetStateChanged`。所有渲染点（面板磁贴常规 / 紧凑、悬浮、暂存区卡片与设置、动作池、公共子动作库、托盘菜单、配置辅助、截图浮条、动作编辑器 / 分类导航等）都传 `IconRef` 带出目标上下文。`IconCatalog` 管 60 个键名 / 中文标签；`GetGlyph` / `TryGet` / `GlyphFont` 的 Fluent 优先字形只留给动作单元工具箱与 12px 菜单。动作图标尺寸与槽位（`Views/Controls/IconSlot` / `IconMetrics` 收口，列表 / 行内 / 卡片一律 Regular）：
面板磁贴 32（44×44 透明槽，与 Windows 11 开始菜单固定应用同档）、紧凑 15（Bold，26×26 透明槽）、面板管理磁贴 32（44×44 透明槽，不再 30 底框 / Bold17）、
场景行与通用行 12（18×18 透明槽；通用行保留 MDL2 info 12）、暂存卡 18（24×24 透明槽）、
托盘设置行 16（20×20 透明槽，去 IconBox 底）、动作池列表 14（18×18 透明槽）、动作池详情头部 24（44×44 白底 + 细边预览框）、
图标选择器格 20（34×34 格：默认透明无边框，悬停才显 `HoverBg`，选中 `SelectedBg` + `TextBrush` 细边）、
编辑器「基本」与简单动作预览 22（Regular，36×36 浅灰 chip 保留）、选择器默认目标预览 64（Bold）、
上传预览卡 44×44 保留；悬浮 `round(size*0.38)`、配置辅助 / 子动作库 / 截图浮条等未列位置保持原尺寸但统一 Regular、无底无框。
**列表 / 行内 / 卡片 / 磁贴的图标槽一律透明（无填充、无边框）**，悬停 / 选中 / 禁用只由外层表达；只有编辑器 / 简单动作预览 chip
与选择器默认 / 上传预览卡保留浅灰底和细边。菜单项图标是 12px 字形（`MenuGlyph` / `MenuIcons`，Fluent 优先、MDL2 回退），随菜单项字色；动作已删除的磁贴引用用 `IconCatalog.Missing`（`help`）+ `DangerBrush`，自定义图标文件缺失 / 损坏回退内置矢量（简单动作回退种类内置键，其余回退 `app`）。悬停 / 选中 / 禁用仍只改外层背景、边框、`Opacity`，不写第二套着色逻辑。`IconPicker` 的「自定义」页与上传流程在同一控件内实现（`IconPickerDialog` 与动作编辑器共用）。
- **滚轮平滑滚动**：`Views/Controls/SmoothScroll.cs` 在冒泡前接管离鼠标最近的 `ScrollViewer`，
  一格 56 DIP；动画用 `CompositionTarget.Rendering` 驱动的一阶跟随（τ=60ms，约 220ms 收尾），
  **一帧最多写一次偏移**，滚轮连发只累加目标（速度连续、不重新起缓动），收尾立即摘钩子。
  只接管像素滚动；`ListBox` / `ListView` 全局样式已设 `VirtualizingPanel.ScrollUnit=Pixel` +
  `VirtualizationMode=Recycling` + `CacheLength=1,1,Page`（每帧只重排已实化的行，长列表不掉帧），
  新列表别再改回 `Item`。下拉框 / 滑块 / 滚动条 / 日期框不接管；内层滚到底后同一格滚轮平滑交给外层；
  自己吃滚轮缩放的画布（原图预览、查看大图）要 `SmoothScroll.SetEnabled(viewer, false)`。
  拖滚动条 / PageUp/Down 一起步就让位。两个 `App.OnStartup`
  各 `Register()` 一次；系统关闭界面动画时自动不接管。改这里跑 `ParamFormSmoke` 的「平滑滚动」「滚动性能」两段。
  `SmoothScroll.Horizontal` 附加属性：设 `True` 的 `ScrollViewer` 把普通滚轮直接横向映射成同一套 60ms 一阶跟随，
  无需按 Shift；到最左 / 最右边界不吞事件（交回冒泡），不影响其它区域的 Shift+滚轮。
- **场景标签条专属细滚动条**（仅超级面板全局 / 上下文两条，**不改全局隐式 `ScrollBar`**）：
  `SceneTabsScrollBar` 轨道透明、控件高 10px 作不可见命中区；默认 Thumb 为 1px 细下划线（`ScrollThumbBrush`、圆角 0.5），
  鼠标进入该区场景导航栏宿主区（整个标签条，不必压在滑块上；`SceneTabsScrollVisual.IsHot` 附加属性继承到 Thumb）
  或按住滑块拖动时变 5px 圆角胶囊（悬停 `ScrollThumbHoverBrush` / 拖动 `SecondaryTextBrush`），只改内部胶囊高度 /
  圆角 / 颜色、不引发布局跳动；状态逻辑 `SceneTabsHotState`，仅溢出时出现。分组轨道 `RailScrollBar` 仍走自己的细胶囊，不受影响。
  标签条外层 Grid = `*` 滚动区 + 固定 28px 加号列；最右「＋」默认透明不接鼠标，
  hover / 键盘焦点 / 触摸暂留约 120ms 淡入，不占布局不遮最右标签，点击才新建（250ms 去抖，复用
  `NewGlobalSceneFromPanel` / `NewContextSceneFromPanel`），拖动磁贴时隐藏；纯逻辑见 `SceneAddState`。
  拖动磁贴可悬停任意一条标签条的场景标签（含另一区与「通用」）约 650ms 后切换该区场景；标签底色高亮 + 底部 2px
  主色进度，两条标签条行为一致，并都作为拖拽自动滚动禁区；直接落到任一标签按目标场景第一组末尾（同区源场景标签 no-op）。
  场景标签自身也可横向拖动排序（`SceneTabDragSort`）：源半透明 + 幽灵 + 2px 主色竖向插入线（设置页场景行同理，
  纵向）；全局 / 上下文根分别只在同类槽位内换序，「通用」固定不可拖不可作目标，隐藏的停用场景按原数据保留；
  搜索态禁止，Esc / 拖出取消，与磁贴拖动互斥。
  拖拽边缘自动滚动参数单一来源 `DragScrollMath`：边缘区 32 DIP / 停留确认 220ms / 滞回 10 DIP / 渐加速 120ms /
  二次缓起最高约 600px/s（详见 `docs/panel.md` §4）。
- **分组轨道**（超级面板左缘）：列宽 22，整列在区块高度内垂直居中；分组过多溢出时由 `MaxHeight` 约束贴顶并用
  `RailScrollBar` 竖向细滚动条滚动。锚点固定槽位 24×14、末尾加号固定槽位 24×24、中轴统一 x=11；
  `GroupAnchorBar` 常态横线 12×3、当前分组主色 16×4、悬停拉长到 20×4（非当前组深灰 / 当前组主色），宽度与高度按
  `RailBarMetrics` 的 180ms 缓出平滑过渡，锚点与加号手型光标；`RailVisual.IsHot` 只驱动加号悬停底；防误触纯逻辑
  `RailHoverState`（200ms hover-intent / 5px 起拖 / 120ms leave grace / 250ms 加号去抖 / 250ms 重建宽限顺延计时），
  锚点定位直接 `ScrollToVerticalOffset` 不做滚动动画，搜索态整列隐藏。
- 字形按钮必须把 `FontFamily` 写在 TextBlock 的局部值上（全局 TextBlock 样式会压过继承）。
- 输入框的清除 ×（`TextBoxClear`）与占位文字（`TextBoxPlaceholder`）是模板触发器：
  附加属性 `Property=` 不带括号、`Binding Path=` 带括号；`PART_ContentHost` 不加 `Margin`；
  `ComboBox` 的编辑框两个都关。清除按钮自己占一列，业务 XAML 别在 `Padding` 右侧再给 × 预留一遍。
- 输入框点击定位：`Views/Controls/TextBoxCaret` 在两个 `App.OnStartup` 注册类处理器，点在 `TextBoxView`
  之外（Padding / 模板内边距）时用 `GetCharacterIndexFromPoint` 把光标放到点击位置；文本区内与清除 × / 插入变量 /
  滚动条保留原生行为。别在各窗口单独补鼠标处理。
- `InputDialog` 支持可选 `validate`：点确定前返回非空错误文案时留在对话框、显示错误提示并重新聚焦全选；
  所有模态对话框统一经 `WindowDialogs.ShowDialog`（宿主是面板时走面板的 `BeginModal` 模态镜像，供面板 Owner 的
  `InputDialog` / 确认框 / 录入框复用）。
- 多行 / 代码参数走 `SyntaxEditor`（AvalonEdit），不手搓 TextBox 高亮；框内按钮在右侧窄列，
  不压正文。语法高亮按主题现造（`CodeHighlighting`），别提交写死颜色的 `.xshd`。
  放在表单 / 抽屉里的长文本框（多行 / 代码 / XAML 参数、备注、说明、列表 / 对象变量默认值）统一用
  `Views/Controls/LongTextInput.MaxHeight`（320 DIP）夹最大高度：超出在框内滚动，短内容仍按内容 /
  `MinHeight` 紧凑显示；填满可用区域的长文本编辑器（源码视图、文本编辑器正文等）由外层布局夹取，不套这个上限。
- **行号与语言无关**：`SyntaxEditor.ShowLineNumbers` 默认开，纯文本多行、文本编辑器的纯文本模式
  也一样显示；语言（`SyntaxLanguage`）只决定高亮 / 等宽字体 / 格式化，别再把行号绑到 `CodeLanguages.IsCode`。
- `SyntaxEditor` 的 AvalonEdit 在**鼠标移动**（`PreviewMouseMove`）和**输入文字**（`OnTextInput`）里都会调
  `System.Windows.Forms.Cursor.Show/Hide`，和 `HideCursorWhileTyping` 开关无关。所以自包含发布包必须带
  `System.Windows.Forms.dll` + `.Primitives.dll`（`RemoveUnusedSatellitesOnPublish` 只删框架卫星资源，程序集一律不删）。
  缺了会在输入管线里抛 `FileNotFoundException`，异常被宿主的 `DispatcherUnhandledException` 吞掉：
  **只读窗口拖选不跟手、读写窗口打不进字、点一下吃下一次点击**（发布版才复现，开发构建 WinForms 在共享框架里）。
- `SyntaxEditor` 仍保持 `Options.HideCursorWhileTyping = false`：本产品不需要「打字时藏指针」，关掉少一条系统级副作用。
- **文本编辑器与速记共用一套编辑逻辑**：通用纯规则在 `Views/Controls/EditorEditRules.cs`（进 `--selftest`），
  AvalonEdit 接线在 `EditorEditing.cs`（ASCII 自动配对 / 选区包裹 / 跳过右半边 / 成对退格、Enter 缩进与空括号展开、
  Tab / Shift+Tab 单行与多行缩进、复制行 / 上下移行、换行符推导、单次撤销组）；Markdown 专用逻辑在
  `MarkdownEditing.cs`（续列表 / 引用、行首记号、链接 / 表格、Ctrl+B/I/E/K）与 `MarkdownToolbar.cs`
  （11 个按钮的按钮表）。不要在两处各写一份。文本编辑器所有可编辑格式都挂通用辅助，底栏「配对」开关只控制
  配对（含成对 Backspace），不控制缩进；只读与预览不接管。速记用同一核心和同名本地「配对」开关（标题行，
  不写配置），保留 Markdown 2 空格缩进（`BodyBox.Options.IndentationSize = 2`）；文本编辑器按
  `SyntaxEditor` 的 `Options.IndentationSize`（默认 4）。新增行沿用文档现有换行符（空文档或尚无分隔符时默认 CRLF）。
  文本编辑器另有 Ctrl+F / Ctrl+H 查找替换（区分大小写 / 全词 / 正则，源码与预览共用查找条、
  替换只对源码）、Ctrl+G 跳行、Ctrl+P 切换 Markdown 预览（仅 Markdown；与速记一致）、
  Ctrl+滚轮 / Ctrl+±0 缩放、Ctrl+Shift+V 纯文本粘贴；
  正文字号默认 16，只在 `Features/TextWindowFont.cs` 的 12–32 阶梯上取值（0 / 缺省回落 16，非法值归到最近档）；
  源码与 Markdown 预览共用同一个值（`MarkdownRender.Build` 收 `bodySize`），`Ctrl+0` 回到默认 16，
  改后经 `UiStore` 写进 `configs/ui.json` 的 `TextWindowFontSize` 并同步其它已打开的文本编辑器；
  所有入口（`TextWindowService.Open` 新开与复用、`TextViewWindow.ForEditor`）打开时都读已保存值。
  只缩放正文源码与 Markdown 预览，标题栏 / 底栏 / 查找条等窗口 UI 不跟着缩放。保存失败只记日志。
  预览是只读 RichTextBox（`IsReadOnly=True`、`IsInactiveSelectionHighlightEnabled=True`、选区半透明），
  双击只按原生选词，不切回源码、不改文本；要编辑就取消底栏「预览」勾选或再按 Ctrl+P 切回源码
  （速记同样 Ctrl+P /「预览 / 编辑」按钮，见 `docs/quicknote.md` §5）。查找高亮、右键复制、链接点击仍走原有路径。
  改这里跑 `tests/TextWindowSmoke` 与 `tests/QuickNoteSmoke`。
- 搜索输入统一 150ms 防抖（`SearchDebounce`）；带 ↑↓ / Enter 的搜索框读结果前先 `Flush()`。
- `DataGrid` 行高全局 30；模板列别堆两行；每列写 `MinWidth` + 横向滚动；
  `PreviewMouseLeftButtonDown` 先 `cell.Focus()`（否则第一次点不中）。
- 表格内的滚轮：内层 `ScrollViewer` 会标 `Handled`，需要转发的页自己挂 `PreviewMouseWheel`（照 `AuditGrid` / `PathsGrid`），
  转发时优先 `SmoothScroll.Nudge(page, e.Delta)`，让页面也平滑；返回 false 再按原样重发。

## 5. 列表与导航

- 列表行操作列 = 行右侧常驻小图标 + 双击整行编辑；动作标识走 `CommandParameter`（别用 `Tag`，
  `BtnGhost` 把 `Tag` 当悬停色）。低频操作收进 `⋯` 现建菜单。
- `ListBox` / `ListView` / 动作编辑器的步骤栏都走全局平滑滚动（`Views/Controls/SmoothScroll.cs`）：
  一格 56px、约 220ms 收尾，连发只累加目标。是否像素滚动要读**列表**上的
  `VirtualizingPanel.ScrollUnit`——它在面板 / 滚动条上是默认的 `Item`（不继承），照面板读会让所有列表都判成逻辑滚动。
  展开的下拉框列表按像素滚（ComboBox 模板里 `CanContentScroll="False"`）也走它；
  鼠标停在滚动条上滚的仍是它所在的列表。
- **滑块 / 滚动条不接滚动动画**：`Slider` 拖 thumb 是直接取值、`ScrollBar` 拖 thumb 是直接定位（跟手握的
  是滚动内容），加动画只会让 thumb / 值落在指针后面。滑块本来就用滚轮改值，所以滚轮掠过它不滚页面；
  滚动条只是一块可以滚的表面，滚轮掠过它照常平滑滚列表。
- **批量管理页**（动作管理 / 子动作库 / 暂存区，以及分享、贴图管理、采集历史）：工具栏「批量管理」↔「完成」；
  进入后列表上方出同款浅底选择栏（`已选 N 项` + `全选当前列表`↔`取消全选` + 红色 `批量删除`，未选中时禁用），
  行首勾选列 / 整行点击切换选中，选中行用 `SelectedBgBrush` 高亮；`全选当前列表` 只作用于当前筛选结果。
  删除前一次确认（数量 / 不可恢复 / 连带影响），删完退出批量态并清空选择；逐条走既有单条删除入口，
  部分失败汇总成「成功 N 项，失败 M 项」加原因（`Features/BatchDelete.cs` 的 `BatchSelection` / `BatchDeleteOutcome` /
  `BatchDeleteFeedback`）。批量态下 Delete 键触发确认，但焦点在输入框（`TextBoxBase`）时不接管。
- 双击语义抽纯判定函数便于自测（`DoubleClickEditRow` / `IsRowIconDoubleClick` / `SnapshotDoubleClickValue` …）。
- 设置左栏是「主导航 + 二级下拉」，**分组与归属只有 `Core/SettingsNav.cs` 一张表**：
  `SettingsNav.FamilyOf / SubPageOf / TagOf / DefaultSubPage` 取代原来的四张 `switch`；
  子项各有 `GroupName`，切页要清另外几组；父项点击 = 进组 / 展开收起（`PreviewMouseLeftButtonUp`），
  **绝不 `e.Handled = true`**（会卡住鼠标捕获）。
- 分组顺序 = 左栏顺序：通用（常规 / 托盘菜单 / 终端路径 / 快速搜索/打开）、动作（动作管理 / 动作组 / 子动作库 / 暂存区）、
  录制与回放（操作指南 / 键鼠回放）、热键、截图 Pro、文字识别、自动触发、面板管理、
  运行日志、连接（AI 助手 / 本地接口 / 审计 / 翻译配置 / 浏览器连接）、备份与恢复、回收站、关于。
  组内顺序按重要性排，不按字母序。单项分组仍是一级页（文字识别 / 自动触发 / 备份与恢复 / 回收站 / 关于）。
- **每个设置项恰好归属一个分组**：`SettingsNav.Validate()` 是守卫（无孤项、无重复归属、父项 tag 不与页 tag 撞车），
  `--selftest --filter settings` 断言它为空。搬条目只改注册表与左栏 XAML；两边对不上时真机冒烟先炸。
- 叶名要能区分：除各组默认页的「常规 / 设置」外，同名叶会让人在左栏与搜索里分不清（「键鼠回放」就踩过，
  热键那项已按字段改成「录制与停止热键」）；重名守卫在 `SettingsNavSuite`。
- 页面 tag 是 `ui.json` 的 `LastNavPage`，改名时别动（「连接 · 浏览器连接」仍用 `browser`）。
- 左栏一级项 `NavRow`（14、Medium）/ 子项 `SubNavRow`（13、行高 32）的默认 / 悬停 / 选中文字用导航专用色
  （见 §4.1），聚焦框 `SubtleFocusVisual`，禁用 `Opacity 0.5`；选中保留浅主色底 + `NavSelectedTextBrush`
  + SemiBold，子项另有 3px 主色竖条。
- 记住上次子页 / 展开状态（`ui.json`）；启动时当前页所在分组一定展开。
- 设置页搜索：索引从逻辑树自动抓（`SectionLabel` 当分组；`Grid` 里的 `SectionLabel` 是行标签）；
  Popup 用 `StaysOpen=True` + 手动关闭；点结果走 `PreviewMouseLeftButtonUp` + `ContainerFromElement`。
  页面名从导航读（`SettingsNav.TitleOf` 同一套分组），改名后旧词不再命中。

### 设置页：通用 · 快速搜索/打开

CapsLock+Q 的三个参数集中在 `Page_QuickSearch` 一张卡片，写入口是 `Settings.TrySetQuickSearch`
（引擎 + 模板）与 `Settings.SetQuickSearchBrowser`（浏览器），只写 `configs/settings.json` 的 `QuickSearch` 段。

- 引擎：`bing`（默认）/ `google` / `baidu` / `custom`；未知值按 `bing`。
- 模板：仅 `custom` 可编辑；必须含 `{q}` 且是 http(s) 绝对地址。非法时卡片底部红字且**不写盘**；
  手改配置写坏了，运行时也回退 `bing`。关键词用 `Uri.EscapeDataString` 转义。
- 浏览器：空 = 系统默认；非空是 exe 完整路径。文件不存在时允许保存并给警告，运行时回退系统默认。
- 不加「是否启用」：要关就关热键那一条（`Enabled`），否则按键仍被吞但什么都不做。
- 路径判断（盘符 / UNC、成对引号）与三条分支在 `Features/QuickSearchRules` + `QuickSearch.Dispatch`，
  自测用注入的假启动器断言，不真开窗口。

### 设置页：动作 · 暂存区

`Views/Controls/StashSettingsView`：一行一份草稿的列表，覆盖超级面板暂存区的全部能力。

- 列表列：勾选（批量管理时才显示）/ 草稿 / 类型 / 状态 / 来源 / 更新时间 / 操作；顶部搜索框 + 类型筛选（全部 / 动作 / 子动作）
  + 计数 + 刷新 + 批量管理；底部「打开暂存目录 / AI 接入设置 / 清空暂存区」，底部提示写明行操作与右键菜单。
- 行右侧常驻小图标 `▶ 试运行 / ✎ 编辑 / ✓ 采纳 / ✕ 删除 / ⋯ 更多`（`CommandParameter` 分发，别用 `Tag`，
  `BtnGhost` 把 `Tag` 当悬停色）；双击整行打开编辑器；`⋯` 收复制名称 / 复制 Id / 采纳到场景 / 覆盖来源 /
  打开草稿目录 / 刷新；右键完整菜单与面板暂存区的动作 / 子动作两套菜单一致。
- 写操作：宿主（`AppRole.IsUiHost`）经 `panel.op stash.*` 转给执行器，本地走 `StashOps`；转发时带
  `ActionOpRequest.Topmost = 设置窗.Topmost`，执行器开的确认框 / 编辑器不被置顶面板或置顶设置窗挡住。
  `actions.changed` 后宿主调 `ConfigHelper.RefreshOpen()` 刷新已建页；页面可见时按签名 1 秒轮询。
- 批量管理：进入后行首出现勾选列，选择栏可「全选当前列表 / 取消全选」与「批量删除」，Delete 键在非输入状态触发确认。
  确认只弹一次（单条与批量确认都在调用方，`StashOps.Delete` 本身不再确认）；本地走 `StashOps.DeleteMany` →
  `DraftStore.DeleteMany`，宿主转发时先用 `DraftStore.PlanDelete` 按依赖排序（调用方先删、被调子动作后删，
  仍被未选中草稿引用的子动作草稿列为 `Blocked` 并带原因），再顺序发送单条 `panel.op stash.delete` 并逐条等答复。
  结果按「成功 N 项，失败 M 项」提示，失败项写原因；删完退出批量态并刷新列表与计数。
- 入口：左栏「动作 → 暂存区」（`SettingsNav` tag `stash`），动作管理页右上角「暂存区（N）」按钮也跳到这一页
  （`NavigateTo("stash")`），不再打开超级面板；搜索索引含本页（`ConfigHelper.SearchIndex`）。

### 设置页：动作 · 动作组

`Views/Controls/ActionGroupView`：左侧动作组列表（搜索 / 拖动排序 / 空状态），右侧详情（改名 / 说明 / 成员多选 /
拖动排序 / 添加 / 移除 / 添加到场景 / 合并到场景分组 / 导出动作组 / 更多菜单）；顶部与空状态有「导入动作组…」，整页接受 `.ltag` 拖放。
规则、写操作、导出 / 导入（`.ltag`）与场景联动见 [action-groups.md](action-groups.md)。

- 新建 / 改名用共用 `InputDialog` 的 `validate` 回调：错误显示在输入框下方，继续编辑自动收起，输入框保持焦点；
  取消 / Esc / 标题栏关闭统一走 `Close()` 且不写盘（`CancelBtn` 同时 `IsCancel=True` 且有 `Click` 处理）。
- 成员多选支持 Ctrl / Shift，勾选选择器 `ActionPoolPicker.ShowMany` 按勾选顺序返回，已在本组标「已在本组」且不可重复勾；
  移除只移引用，不删动作。
- 解散（只删组、保留动作）与删除动作组（连同组内动作，影响清单 + 级联清理）用 `ConfirmDialog` 危险样式，确认按钮红字。
- 导出确认用 `ConfirmDialog`（含信任 / 资源引用提示），导入预览确认用 `Views/ActionGroupImportDialog`（`DialogShell`，`PreviewText` / `OkButton` / `CancelButton`）；取消不写盘。
- 窄窗工具条用 `WrapPanel`，480 宽下列表、详情与场景按钮仍可用。

### 设置页：连接 · 翻译配置

端点类配置只有这一处（`Views/ConfigHelper.Translation.cs` + `Views/ConfigHelper.xaml` 的 `Page_Translation` 卡片），
识别结果窗只留一颗指路齿轮（`ConfigHelper.OpenTranslation()` 跳到 `link-translation`），不再自带编辑器。
文字识别页只管模型 / 排版 / 标点。

- 字段 = `TranslationClient` 真正用到的那些：翻译服务（`Provider`：`openai` 兼容端点（默认）/ `microsoft-free` 微软免费）、服务端点、模型、API Key、超时（秒）、并发上限（OpenAI 默认 4、1–16；微软免费默认 4、1–8）、
  源语言、目标语言、第二目标语言、语言检测门槛，加上断行处理（`layout_processing`）与两个显示项（译文画进原图 / 复制成图片）。
- 微软免费：内置 `edge.microsoft.com/translate/translatetext`，无需密钥（带诚实的 `User-Agent: LTools/<版本>`，不伪装 Edge / Chrome）；设置页在服务下拉下方常驻提示「文本会发送给 Microsoft；非官方接口，可能限流或失效，失败时请切换其他翻译服务」，不弹首次确认。
  选中免费服务时端点 / 模型 / API Key 禁用但保留值，切回 OpenAI 原样恢复。
- 落盘：文本框失焦 / 回车、下拉与勾选当场写；唯一写入口是 `TranslationStore.Save`（`configs/settings.json`
  的 `Translation` 段），没有「保存」按钮。
- 校验：端点非空必须是 http(s) 绝对地址且不带 `#fragment`、OpenAI 有端点就得有模型、超时 1–120 秒、门槛 30–100、
  并发上限按服务上限（OpenAI 1–16 / 微软免费 1–8）。填错时把原因写在卡片底部且**不写盘**（半截值不覆盖好配置）。
- 密钥默认遮起来（`TokenUtil.Mask`，只读），勾「显示」才显示明文并可编辑。
- OpenAI 端点或模型为空 = 还没配（免费服务不需要端点与模型）：卡片摘要、识别结果窗点「翻译」、`text#translate`
  都按这个事实给一句人话，并提示可切换到免费翻译。摘要显示当前服务与语言链路；「测试连接」按当前服务真发一条
  `Hello, world!`，成功显示 `连接成功（N ms）：译文`。

## 5.1 打开 / 切页：两段式加载

本机是软件渲染（VM 无 GPU）：`Window.Show()` 空窗口约 80ms，一页界面的成本几乎全在**行**上
（一行 3–4 个按钮 ≈ 5–15ms；`DataGrid` 一页 20 行 ≈ 150ms）。所以「打开慢」= 首帧里塞了铺行的活。

规则：

- **窗口 / 页面先出来，行下一帧补**：`DeferredFill.AfterPaint(owner, fill)`（`Views/Controls`）。
  构造期、`Loaded`、`IsVisibleChanged`、切页都调它，同一个控件排队期间只铺一遍。
  页面自己的 `Reload()` 保持同步（测试 / 显式刷新直接用），只有「被打开触发的那次」才延迟。
- **最常用的两扇窗预热待命**：`SuperPanel.Prewarm` / `ConfigHelper.Prewarm` 在宿主空闲
  （`ApplicationIdle`，配置读完后）先把窗口建好、跑完首帧再 `Hide()`；待命窗口不算「已打开」，
  `CapsLock+\` 的开关语义不变。设置窗冷开 300ms → 预热后 20ms 上下。
- 加了延迟填充的页：共享、热键、托盘菜单、指南库、公共子动作、截图快捷键。新增「一进去就铺几十行」的页照这个来。
- 局域网共享窗口（`Views/ShareWindow`）用顶部状态条 + `PanelTabControl` / `PanelTabItem` 两页签（收发 / 设置）与 `ShareCard` 白卡片；
  顶部点亮前有连接卡片；右栏「传输」卡片为真实任务列表（`ItemsControl` 于 `ScrollViewer`，空状态一行），
  行绑定 `ShareTransferRow`（`Percent` 单向绑定，取消按钮走 `CommandParameter`）；
  「发送 / 接收」切换用 `CaptureTab`，默认选「接收」；侧栏卡片主按钮用 `ShareSoftPrimaryBtn`
  （浅主色底 + 主色字，308px 侧栏不抢眼），次要操作仍 `BtnGhost`。图标字体走 `IconCatalog.GlyphFont`（禁止再写死 `Segoe MDL2 Assets` / `Segoe UI Symbol`）；
  失败 / 警告 / 后台传输结果走 ToastService，页内可见的成功与非法输入就地红字（≥12px）不叠 Toast。
- **光标约定**：页签、按钮、磁贴、标签、导航、列表行等可交互控件统一 `Cursor=Arrow`，不再用 `Hand`（页签项与页签头模板根 `Root` 都是 `Arrow`，内容区不会继承手型光标）；输入框走全局 TextBox 样式 `Cursor=IBeam`。只有真正打开外部链接的元素（设置「关于」页的项目主页 / 更新日志 / 下载新版本链接）与超级面板左缘分组轨道锚点 / 加号保留 `Hand`。
- 局域网共享右栏卡片紧凑化（1040×700 含 3 条地址 + 1 个进行中任务无纵向滚动）：连接卡（108px 二维码 + 下方「放大」按钮 + 主地址单行 +「打开」「复制」按钮 + 折叠备用地址）、
  接收目录卡（单行路径 + 打开 / 更改 / 非默认时默认）、接收方式三档分段、传输卡紧凑行（图标 + 名称 / 状态与速度 / 细进度条 / 字节比与取消）；
  点地址行 / 地址文字只切二维码，点「打开」按钮才经 `TryOpenShareUrl` 打开完整 http / https 地址（测试注入 `UrlLauncher`，拒绝 `file:` 等）。
- 二维码放大弹层放在窗口根 `Grid`（`Grid.RowSpan=3`、`Panel.ZIndex` 覆盖内容），不要塞进右栏 `ScrollViewer`；约 360×360 大二维码复用 `QrCodeAlgorithms` 位图并用 `NearestNeighbor`，Esc / 遮罩 / 关闭按钮退出，打开聚焦关闭、退出恢复「放大」；弹层内 Tab 循环并带 `AutomationProperties.Name`。
- 发送 / 接收列表两种行模板都有「打开文件位置」按钮（`ShareActionBtn`、箭头光标）；发送项用 `item.Path`，接收项用 `InboxDir\name`；`TryRevealInExplorer` 校验存在后拼 `/select,"path"`，缺失只 Toast 不打开目录，批量勾选不改状态（测试注入 `RevealLauncher`）。
- 列表本身仍按第 5 节：`ListBox` 走全局回收 + 像素滚动；`ItemsControl` 放在 `ScrollViewer` 里不虚拟化，
  行多了要么换 `ListBox`，要么分页（截图历史 / 贴图管理已经是分页）。
- **列表里的图按显示宽度解码**（`DecodePixelWidth`）：指南步骤 1024、速记正文 `MaxImageWidth × 2`、
  参数缩略图 128。4K 截图原尺寸解码既慢又占内存，软件渲染下缩放还要逐帧插值；
  先读文件头拿原尺寸，比目标大才缩（`DecodePixelWidth` 会放大比它小的图）。

实测（1 万步动作同机，`tests/ParamFormSmoke` 的「窗口性能」一节）：

| 场景 | 之前 | 现在 |
| --- | --- | --- |
| 设置窗冷开 | 313ms | 313ms（预热后 22ms） |
| 切到「热键」页 | 269ms | 30–44ms（行下一帧补，约 300ms） |
| 切页再入 | 60–130ms | 2–66ms |
| 局域网共享打开 | 256ms | 124–136ms |
| 热键页 / 托盘菜单 / 截图快捷键打开 | 391 / 364 / 318ms | 103–145 / 101–120 / 97ms |
| 面板第一次显示 / 整表重建 | 160 / 55ms | 100–123 / 30–44ms |
| 设置页切页（12 页） | 23–300ms | 3–120ms |

剩下的下限：表格页（`DataGrid`）整页重建约 150ms（热键页过滤一次）；行内 4 个按钮是主要单价。
要再压就换 `ListView + GridView` 或把行内按钮改轻量元素，别在每行再挂 `ToolTip` / 触发器。

## 6. 对话框

- `controls:DialogShell` = 标题栏 36 / `*` 滚动内容 / `Auto` 常驻按钮栏；`Footer` 放按钮栏。
  大多数 Dialog 窗口用它；`ChoiceWindow` / `MultiSelectWindow` / `StepEditorDialog` 刻意保留手写三行。
- `MultiSelectWindow`（`ui.selectMany`）与选择器同一条路：非模态 + 动作单元轮询结果。每行一个复选框，
  整行点一下就是勾 / 取消；「全选 / 清空」与已选计数固定在列表上方；空格切当前行、方向键换行、
  Enter 确定（焦点在按钮上时按该按钮）、Esc 取消。列表内滚（`MaxHeight`），按钮栏在窗口底部不跟着滚。
- 别把「确定 / 取消」放进滚动区；`HorizontalScrollBarVisibility="Disabled"`。
- `InputDialog` 的取消 / Esc / 标题栏关闭统一用 `Close()`（`CancelBtn` 显式 `Click`），校验失败只显示错误、不关窗；
  冒烟覆盖重名 / 空名错误后取消、改名提交、清空与 Esc / 右上角关闭。
- 普通弹窗别强制置顶（见第 3 节）。
- 热键绑定 / 自动触发规则录入框底部：**当前动作已有对应配置**时才显示红色危险按钮（`BtnGhostDanger`，`DeleteBtn`），
  点击先确认「删除该动作的全部 N 条…动作本身不受影响」，确认后删光该动作的全部对应绑定 / 规则并关窗；取消不动配置。
  语义见 `docs/hotkeys.md` §3 与 `docs/triggers.md` §8。

## 7. 硬约束

- 新增窗口：声明 `Mode`、设 `ShowInTaskbar` / `CenterWhenNoOwner`、想清楚是否置顶；
  **所有模态弹窗一律调用 `WindowDialogs.ShowDialog`**（不再自写 Owner / Topmost / ShowInTaskbar / CenterWhenNoOwner / Attach），
  普通非模态窗口新建 / 复用 / 从最小化还原统一走 `WindowDialogs.ShowWindow` 或 `WindowFront.Show / Bring`；
  覆盖层 / Toast / 贴图按 `WS_EX_NOACTIVATE` 语义走，不接 `WindowFront`。
- 别改全局 `ListItemTemplate` 来修某个列表的高亮（画在卡片上）。
- 别在 XAML 里手叠占位层 / 清除按钮，走附加属性。
- 改主题模板前跑对应冒烟（`param-form` / `capture-overlay` / `panel-drag` / `menu-cone`）。
