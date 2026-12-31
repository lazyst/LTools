# 托盘菜单

一句话：右键托盘图标弹出的菜单 = 固定的「退出 LTools」+ 一份可编辑的条目列表（存 `configs/ui.json` 的 `TrayMenu`）。

## 1. 条目

一项由 `Kind` + `Ref` 组成：

| Kind | Ref | 点什么 |
| --- | --- | --- |
| `feature` | 内置功能引用（`ltools.*` / `common.*`，可带 `#参数`） | `ActionExecutor.RunRef`，带当前光标坐标 |
| `action` | 动作 Id | 同一条 `RunRef` |
| `command` | 托盘专用命令键 | 见下 |
| `separator` | 忽略 | 分隔线 |

托盘专用命令（`Features/Tray/TrayMenuCatalog.cs`）：

- `screenshot`：截图二级菜单。里面仍由 `FeatureCatalog.CaptureMenuOrder` 生成，和面板「内置功能」页同源。
- `running`：运行中的动作列表；标题随运行数显示 `（N）`。
- `closeFloating`：关闭所有悬浮项。
- `pauseTriggers`：暂停 / 恢复自动触发（紧急禁用空文件）。
- `toggleSuperPanel`：启用鼠标弹出（只开关超级面板的鼠标弹出方式；`CapsLock+T` 与托盘「打开超级面板」不受影响）。

**「退出 LTools」不写进 `TrayMenu`**：它固定在菜单最后、不可删除。空列表合法，菜单只剩这一项。

## 2. 默认

全新安装 / `TrayMenu` 为 `null` 时，`TrayMenuCatalog.Defaults()` 给出：

```text
打开速记 / 打开超级面板 / 打开设置 / 辅助工具 / 局域网共享 / 截图 ▸
—— 录制键鼠回放 / 录制操作指南 / 键鼠回放
—— 切换 CapsLock 修饰键 / 启用鼠标弹出 / 暂停自动触发
—— 运行中的动作
—— 关闭所有悬浮项
—— 退出 LTools（固定）
```

标签优先用目录里的名字；带参数的内置功能会追加参数摘要（如「音量 + · 3 格」）。录制两项在录制中会换成纯文字标题——
「开始录制键鼠回放」↔「停止录制键鼠回放」、「开始录制操作指南」↔「停止录制操作指南」——不加 `●` / `■` 等前缀符号
（保留功能图标槽），状态点列只给开关项上色。

## 3. 编辑

设置 → 通用 → **托盘菜单**（`Views/Controls/TrayMenuView`）：

- 「添加功能 / 动作…」复用 `ActionPoolPicker`：一份可搜索列表里同时有内置功能与动作；内置功能带参数时会先弹参数对话框。
- 「托盘命令…」只列上面五个命令；「分隔线」直接插。
- 行内 ↑ / ↓ 排序、✕ 删除；「恢复默认」把 `TrayMenu` 写回 `null`。
- 每次改动都写 `ui.json`（`UiStore.Modify`），宿主通知执行器 `config.changed`，`TrayMenu` 重建，立即生效。

## 4. 归一化与清理

- `TrayMenuCatalog.Normalize`：丢掉失效的功能 / 动作 / 命令引用，合并连续分隔线，去掉首尾分隔线，总条数封顶 `MaxItems = 80`。
- 删除动作：`ActionRemoval.Remove` 同时删掉 `Kind=action` 的托盘条目；启动时 `RepairReferences` 也会按磁盘动作清单清掉悬空引用。
- 不做旧格式迁移：`TrayMenu` 为 `null` / 缺字段就是默认菜单；已有配置里的条目按上面规则读取。
