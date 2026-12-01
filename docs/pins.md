# 贴图、全屏画布、悬浮工具条

一句话：这三样都是**置顶、不抢焦点**的工具窗，窗口在宿主；键盘靠全局钩子转过来。

## 1. 贴图

- 数据：`pins/pins.json` + `assets/<id>.png` + `thumbnails/`；`PinStore.Maintain` 跟宿主启动跑。
- 窗口：`Views/CapturePro/CapturePinWindow.*`——查看 / 缩放 / 拖动 / 改尺寸 / 透明度 / 点击穿透 / 收顶部 /
  分组 / 文本与 OCR / 实时贴图 / 导出 / 菜单 / 快捷键。
- 关闭的贴图可以「恢复上一张」（`PinnedHistoryStore`）；「贴图管理」列出全部并可批量操作。
- 内容身份 `PinContentIdentity`；重复贴同一张可以合并 / 复用。
- 拖出为文件走 `PinDragExport` + `%TEMP%\ltools-drag`；复制缓存 `cache/pin-copy`，清理保留 30 分钟内的。
- 无焦点窗口的快捷键：先在同一张贴图上点一下（`PinShortcutRoute.Engage`）且指针还在上面才响应，
  否则会吞掉用户在别的程序里打的 W/A/S/D/L。匹配在执行器（影子 target），命中后经
  `capture.window pinShortcut` 转回宿主执行。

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
