# 图片打印助手（验收样张）

一个**完整带界面**的动作示例：界面写在 `ui.xaml`，事件逻辑全部是动作内子动作。

## 怎么试

1. 把本目录的 `action.json` 放进数据根的 `actions/sample-image-print/action.json`
   （或按 `.ltact` 的目录结构导入）。
2. 在动作编辑器里打开，点「试运行」。
3. 窗口里：

| 入口 | 做什么 |
| --- | --- |
| 添加图片 | `file`（operation=select）选一张图，追加到列表 |
| 拖进左侧区域 | `drop` → `uiFiles`，`addFiles` 过滤图片后追加 |
| Ctrl+V | `keydown` → `uiKey`，`paste` 读剪贴板图片（截图 / 复制的图片文件）追加 |
| 上移 / 下移 | `script.csharp` 交换列表顺序，并更新当前图片 |
| 旋转 | `image#rotate(angle: 90)`，替换列表里的当前图片 |
| 裁剪 | `image#cropRatio` 用 `CropBox` 的归一化选区裁剪，替换当前图片 |
| 合并 | `image#compose(vertical)` 把列表拼成一张，设为当前图片 |
| 另存 | `file`（operation=select）选目标，`file`（operation=copy）复制当前图片 |
| 打印 | `image#print` 把列表发给默认打印机 |
| 关闭 | `close`，等窗口关闭后 `ui.xaml` 返回 `result` |

## 结构

- `program.variables`：窗口状态（`图片` / `当前图片` / `当前下标` / `裁剪` / `状态`）。
- `program.steps[0]`：`ui.xaml`，`data` 留空 = 所有同名变量带进窗口。
- `program.subActions[]`：`add` / `addFiles` / `paste` / `select` / `up` / `down` / `rotate` / `crop` /
  `compose` / `print` / `save`。

## 注意

- 打印用的是**默认打印机**（`image#print` 不弹对话框）；没有打印机时会明确报错。
- 样张里的 `script.csharp` 用默认「继承 LTools」：它们只读写变量，不需要管理员；
  如果你把脚本换成不受信任的代码，把「权限」改成「普通权限（独立进程）」。
- 示例里的图片路径来自 `file`（operation=select），不会随 `.ltact` 打包；界面 XAML 与子动作会随动作保存 / 分享。
- 窗口里的 `CropBox` 输出的是 0–1 的归一化矩形，`image#cropRatio` 直接吃这个格式；
  要先在图上拖出选区（默认整图时拖里面就是重新框选），没拖就点「裁剪」会提示先选区域。
