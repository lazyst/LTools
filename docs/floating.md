# 桌面悬浮

一句话：**悬浮项 = 成员列表；单成员是按钮，多成员是分组；只有偏好落盘，按钮本身关掉就没。**

## 1. 模型

- `Features/Floating/FloatingLibrary.cs`：`FloatAction` / `FloatGroup` / `Merge` / `Split` / `SplitMember`。
- 一个动作只允许一个悬浮实例（`Normalize` 按动作 Id 去重）。
- 按钮只在内存 `Items`，不写配置文件、启动不恢复；落盘的只有 `Floating.Preferences`。
- 悬浮分组方向是**全局记忆**：`Floating.Preferences.GroupVertical` 单个布尔值（`false` = 横向一排默认，`true` = 竖向一列）。
  右键「方向」切换时经 `FloatingLibrary.SetVertical` 写回并落盘；`FloatGroup` 新建多成员分组时按该全局值初始化 `Vertical`。
  下次任何分组悬浮都用最后选择的方向；单按钮忽略方向且不写记忆；关闭 / 清空 / 删除分组都不影响全局记忆，无残留。
- 删除动作时 `ConfigStore.RemoveAction → FloatingManager.RefreshAll → CollectGarbage` 即时摘掉失效成员。
- 悬浮项全局常驻，不绑定进程 / 前台。

## 2. 尺寸

- 按钮是正方形：图标 + 底部动作名。边长 `size + LabelHeight(18)`（默认 44 → 62）。
- 图标用 `ActionIconView`（`IconRef` 带出目标上下文；悬浮保持 Phosphor Bold 矢量，边长 `round(size * 0.38)`，默认 44 → 17；
  目标类简单动作异步换成目标 shell 位图，缺失回退内置）；缺失 / 已删除成员用 `IconCatalog.Missing` + `DangerBrush`。
- 名称不参与量宽：超宽 `TextTrimming` + ToolTip（按名称量宽会让短名扁、长名宽）。
- 窗口尺寸只算一处：`FloatWindow.MemberSide` / `MeasureItem` / `Footprint`。
  `Vertical` 只影响排列方向，单按钮忽略。单按钮与 `Split` / `SplitMember` 拆出的独立悬浮项固定 `Vertical=false`；
  `Merge` 保留存活项自身方向，合并成的分组再切换方向时才更新全局记忆；全局记忆只在分组右键切换方向时更新。
- `Chrome` 必须含卡片边框：`(Shadow 6 + Pad 3) * 2 + BorderWidth 1 * 2 = 20`。
  它同时是阴影留白、内边距与边框；漏算会把内容撑满窗口，右下角圆角被舍掉。

## 3. 窗口行为

- `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `ShowActivated=False`：点按钮不抢焦点（否则注入的键鼠打到自己身上）。
- 点击只投递到后台线程执行，UI 线程不阻塞。
- 模态窗口（编辑器 / 确认框）打开期间也要能点：接 `Views/StayClickable.cs`（被 `WM_ENABLE(0)` 后自愈）。
- 悬浮项永远显示在面板前面：面板显示 / 激活 / `PreviewMouseDown` / 菜单关闭时调 `FloatingManager.RaiseAllAbove()`。
- 右键菜单每次现建、旧的先关；「点外部关闭」只能由 `MouseHook` 按坐标判（悬浮窗不是前台窗口，
  popup 拿不到外部捕获）。菜单卡片此时不要加 `DropShadowEffect`（hover 会重做模糊，菜单变慢）。

## 4. 拖动与吸附

- 拖动阈值 4px；先把 `_dragging` 置位再 `Mouse.Capture(null)`（释放会同步派发挂起的 MouseMove）。
- 按钮挂 `Preview*`、卡片底板挂冒泡事件（用 Preview 会吞掉按钮点击）。
- 靠近就合并（`FindMergeTarget`：矩形最短间距 ≤ `Prefs.SnapDistance`，或重叠超过被拖项一半）；
  新项落点是「鼠标指针处、窗口左上角 = 指针 − 40 DIP」，被占就按格子错开；不做「一建出来就合并」。
- 落点 / 兜底 / 夹取全部走实时 `Screens`（光标所在显示器 `Screens.At` + `ScreenGeometry.WorkAreaDip / VirtualDesktopDip`）；
  不读 `SystemParameters.WorkArea / VirtualScreen*`。`DisplayWatcher.Changed` 时把已显示悬浮项按实时虚拟桌面重夹，避免换屏 / 缩放后丢到屏外。
- 松手吸附按窗口中心所在显示器的实时 `ScreenGeometry`（`rcWork` 物理像素 → 用**该显示器**有效 DPI 换 DIP），阈值 `EdgeSnapDistance = 24`。
  距离取有符号值（拖出屏幕按 0），贴边时让出 `CardInset = Shadow`，让可见卡片贴住屏幕。
- 从面板悬浮后面板不关。

## 5. 入口

- 面板磁贴 / 分组右键「悬浮 / 悬浮整组」；面板管理可「关闭全部悬浮项」（走 `panel.op floatCloseAll`）。
- 设置页只改 `floating.json`；执行器靠 `config.changed` → `FloatingLibrary.Reload()` + `RefreshAll()` 重建。
- 菜单里的「悬浮 / 取消悬浮」标签读 `PanelHostBridge.IsFloating`（来自 `panel.snapshot`）；悬浮库每次
  增删 / 合并 / 拆分 / 成员变化都触发 `FloatingLibrary.Changed` → `FloatingStatePublisher` 推
  `floating.changed` 事件更新宿主镜像（悬浮窗自己的菜单关闭不走 `panel.op`），面板磁贴菜单每次打开也按当前状态重算文字。

## 6. 硬约束

- 不要再引入 `SaveSoon` / `Flush` / `Items` 持久化，也不要「启动恢复」勾选。
- 新增成员类型：只加 `FloatingMemberDto` 与 `MemberSide` 的度量，别为分组另写窗口。
- 悬浮窗不抢焦点、不参与 WindowSizing 的 Dialog/Main 夹取。
