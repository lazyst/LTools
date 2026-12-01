# 贴图、全屏画布、悬浮工具条

一句话：这三样都是**置顶、不抢焦点**的工具窗，窗口在宿主；键盘靠全局钩子转过来。

## 1. 贴图

- 数据：`pins/pins.json` + `assets/<id>.png` + `thumbnails/`；`PinStore.Maintain` 跟宿主启动跑。
- 窗口：`Views/CapturePro/CapturePinWindow.*`——查看 / 缩放 / 拖动 / 改尺寸 / 透明度 / 点击穿透 / 收顶部 /
  分组 / 文本与 OCR / 实时贴图 / 导出 / 菜单 / 快捷键。
- 关闭的贴图**记录还在** `pins/pins.json`（受 `PinnedHistoryStore` 的保留策略管，默认 30 天 / 200 条），
  所以既能「恢复上一张」，也能在「贴图管理」里列出来批量贴回。
- **贴图管理页**（2026-12-02 改版，与「采集历史」同一套骨架）：页头（标题 + 条数，右侧文字样式 / 刷新 / 清空）、
  日期快捷档（全部时间 / 今天 / 7 天 / 30 天 / 自定义）+ 来源筛选、左栏**分组**、卡片网格、分页。
  左栏的分组来自 `pins.json` 里出现过的 `Group`，**关掉的贴图也算**，所以「66」不会因为最后一张关掉就消失；
  行尾数字只吃日期 + 来源（换分组时数字不变），点一行就是「只看这一组」。
- **分组只是「显隐开关 + 组内叠放顺序」**（`PinGroups` / `PinStackOrder`，窗口左上角挂组名徽标）：
  「分组 → 只看某组」把别的组藏起来（不是关掉），组内后来贴的排最前，拖动顺序会记住。
  它**不是**一整套可以一键贴上 / 收起的东西——最后一张属于该组的贴图关掉后，组名会从菜单里消失
  （`CapturePinManager.Forget` 清空组；记录里仍留着 `Group`）。
- 想把一整组的图贴回来：`贴图管理` 里那几条记录一直在（受「贴图历史」保留策略管），
  勾选后「批量贴到屏幕」（要求同一分组，按记录里的位置与尺寸贴回），或单张「贴回」；
  只想恢复最近一张可用快捷键「恢复上一张关闭的贴图」（默认 `Ctrl+F3`，也登记为内置功能
  `ltools.pinRestoreLast`）。贴回来之后组名会重新出现在「分组」菜单里。
- 内容身份 `PinContentIdentity`；重复贴同一张可以合并 / 复用。
- 拖出为文件走 `PinDragExport` + `%TEMP%\ltools-drag`；复制缓存 `cache/pin-copy`，清理保留 30 分钟内的。
- 无焦点窗口的快捷键：先在同一张贴图上点一下（`PinShortcutRoute.Engage`）且指针还在上面才响应，
  否则会吞掉用户在别的程序里打的 W/A/S/D/L。匹配在执行器（影子 target），命中后经
  `capture.window pinShortcut` 转回宿主执行。
- **右键菜单的「点外关闭」靠执行器的鼠标钩子发现、宿主判定**：贴图是 `WS_EX_NOACTIVATE`，菜单 popup
  拿不到「窗口之外」的鼠标捕获，WPF 那套点外部关闭永远不触发（用户报过「只能点图片关」）。
  现在菜单开 / 关推给执行器（`pin.menu` → `HookMirror.Pin`），钩子在菜单开着时把每一下按下的**坐标**
  送回来（`pin.menuClick`），宿主 `CapturePinManager.CloseMenuOnClick` 判「这一下是不是给了菜单」再关。
  判定用真实窗口（`MenuGeometry.HoldsPoint`：矩形命中 + `WindowFromPoint` 点下面是菜单自己）——
  只按矩形算，菜单被别的窗口压住时会永远认为「点在菜单里」，菜单再也关不掉（用户报过：点 OpenChamber
  关不掉）。**别再改回 UI 线程轮询 `GetAsyncKeyState`**：快一点的单击会被漏掉，也看不出点给了哪扇窗。
- **显示文字**（`CapturePinWindow.Ocr.cs` + `Features/CapturePro/PinOcr.cs`，照 Snow Shot 的
  `show_text_recognition_results`）：右键 →「显示文字」才识别，**贴图不自动识别**（不预取、不建设置项）；
  识别结果留着，退出再进不重跑。
  - 文字层 = **原图作底 + 每行填充 + 重画的文字**（上游 `OcrPresentationMode::BackgroundAndText`），
    不是白纸页；悬停整行淡高亮、拖选/全选与复制同系统文本选择。
  - **双击一行 = 选整行并直接复制**（上游 `mouseDoubleClickEvent` 就是「选整行 + 复制」），贴图不抢焦点，
    这是最快的取字路径。
  - **文字层上没有常驻底栏**（照上游）：复制所选 / 复制全部在右键菜单里，「显示文字」再点一次退出。
  - 隐性文字层（`text_selection_on_recognition_results = always`）复用同一份结果：原图不变、字能直接划选；
    没有结果时不铺（因为不自动识别）。
  - 识别引擎 / 填充样式 / 文字遮罩这些全局项在 `text_recognition` 设置里（`Config/TextRecognition.cs`）。

## 2. 全屏画布

- `Views/CapturePro/GlobalCanvasWindow.*`：全屏透明画布 + 工具条，画笔 / 激光 / 取色 / 文字等。
- 打开时全局快捷键整体挂起、只放行 `ltools.globalCanvas`：状态由 `Core/InputGuard` 持有，
  宿主开关画布时 `SetSuspended`（`input.suspend` 过链路），执行器 `KeyboardHook` 只看 `InputGuard.Suspended && OnlyRef`。
  **别在钩子里读「画布开没开」的本地标记**；宿主断开要 `InputGuard.Reset()`。
- 点击穿透用 `WS_EX_TRANSPARENT | WS_EX_LAYERED`（分层窗口上这一位才是鼠标全透）+ `WS_EX_NOACTIVATE`；
  指针停在工具条矩形上时先摘掉穿透位。判定只有 `GlobalCanvasLayout.MouseTransparent`，16ms 轮询。
  **别用 `WM_NCHITTEST`**（`HTTRANSPARENT` 只在同线程内生效，跨进程不透）。
- 穿透期间 `Window.IsActive` 可能停在 true，判「不抢前台」用 `GetForegroundWindow() != 窗口句柄`。

## 3. 悬浮工具条

- 代码：`Features/CapturePro/FloatingToolbar/`（布局 + 服务 + 存储）。
- 设置项：启用、模式、不透明度（10–100）、落点、全屏隐藏、截图时隐藏、布局。
- 窗口 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `ShowActivated=False`；点按钮走 `ActionExecutor.RunRef`，
  与面板 / 快捷键同一条路。模式窗口打开期间要能点：接 `Views/StayClickable.cs`。
- 一叠只露第一个按钮、悬停弹二级条。
- 隐藏规则只在 `FloatingToolbarService`：截图 / 录屏由 `CaptureSession` 调 `SetCaptureActive(true/false)`；
  全屏靠 1 秒轮询前台窗口的 DWM 可见范围，**不要挂 WinEvent 钩子**。
- 布局存内置功能引用，编辑只改「叠的增删与顺序」；新增入口只改 `Catalog` 与默认布局，别在窗口里写死按钮。

## 4. 共同约束

- 三扇窗都不抢焦点、都不参与 WindowSizing 的 `Dialog` / `Main` 夹取。
- 置顶小窗若可能被模态窗口禁用，统一用 `StayClickable`，别靠「等模态窗口关掉」。
- 截图前按 `ToastService` / `RecordingIndicatorWindow` 的作用域收起提示，别让它们进成品。
