# 辅助工具（取值卡）

一句话：把窗口 / 控件 / 区域 / 坐标 / 颜色 / 屏幕环境 / 截图 / 选中的文件取成**一张可复制的文本卡**，贴给 agent 写动作。

## 1. 边界

- 卡片只在内存（`ObservableCollection<InfoCard>`），关窗即清空；不落盘、不进备份、不进知识包、不是动作单元。
- 唯一落盘的是截图：`InfoShotStore` 存 `cache/info-helper/`（不是 `cache/screenshots`），只留最近 30 张。
- 取窗口 / 取色 / 框选 / 取点一律走既有交互入口，别另写遮罩或 `EnumWindows`。
- 坐标与矩形一律虚拟桌面物理像素；页首与卡片文本都写明。

## 2. 取值

- 窗口：`WindowPickOverlay.Pick`（点选器，会临时收起 LTools 全部窗口）。
- 控件：`ControlPickOverlay.Pick`（UI Automation 点选 / 控件树，和编辑器里「选控件」同一个入口）。
  卡片正文的标签与 `window` 模块 `uia` 操作的参数同名（窗口标题 / 窗口类名 / 控件名称 / AutomationId / 控件类型），
  可以直接逐行抄进去；空值写「（无名称）/（无）/（未知）」，不伪造。
- 屏幕区域 / 坐标 / 取色：`ScreenPicker`。
- 截图：抓完直接复用内存位图做缩略图；「截一个窗口」点选完要再收起自己一次，否则会把自己截进去。
- 选中的文件：**不能走 `ShellBridge.Foreground`**（辅助工具自己就是前台）——用 `SelectedAny` 按 z 序挑
  有选中项的资源管理器窗口、桌面兜底；跨进程 COM 放 `Task.Run`。

## 3. 卡片

- `Features/InfoHelper/InfoCards.cs` 是文案唯一来源（`InfoText` 出 `x=.., y=.., w=.., h=..` / `x,y,w,h` /
  `#RRGGBB` / `100%` 等格式），取值只采数据。
- 正文是只读 TextBox，**显示的就是 ⧉ 复制的那段文本**：一条信息一行（`标签：值`）。
  用户要能划选、只复制挑中的几行，所以不截断、不另写两列渲染。
- 只读底色由主题 `IsReadOnly` 触发器给；正文纵向滚动禁用，滚动交给外层列表。
- `IsTabStop="False"`，但点击仍可划选。

## 4. 窗口

- 托盘「辅助工具…」打开；窗口在宿主（`InfoHelperWindow.Toggle()` → `info.toggle`）。
- 单实例；点选器让钩子让路走 `input.picker` → 执行器 `MouseHook.SetWindowPickerActive`。

## 5. 验证

`--selftest --filter infoHelper`（文案格式 / 六种卡片正文 / 路径不截断）+ 真机点一遍取窗口 / 取控件 / 取色 / 选文件。
