# 操作指南

一句话：**录一段操作，自动生成「每步一张截图 + 说明」的图文指南；不是动作单元，也不是宏。**

## 1. 入口

- 内置功能 `ltools.guide`：开始 / 结束（`GuideRecorder.Toggle`）。
- 托盘右键菜单默认有「录制操作指南」（可在 设置 →「托盘菜单」里调整，见 [tray.md](tray.md)）。
- 内置功能 `ltools.guides` 与一级导航 `guides`：打开设置里的「操作指南」库。
- 停止热键：浮条按钮 + `Ctrl+Shift+F2`（吞掉那对键，不进步骤）。
- 与键鼠回放录制互斥：两边 `Start` 互查；指南录制中 `MacroRecorder.HandleHotkey` 不认。

## 2. 录制

- 录制器在执行器（和宏录制一样透明：钩子只观察放行，跳过 CapsLock / 热键 / 鼠标手势）。
- 浮条 `Views/GuidePill` 也在执行器（零链路，点「结束」直接停），用 `WDA_EXCLUDEFROMCAPTURE` 排除出截图；
  点浮条自己不算一步（`GuidePill.ContainsPoint`）。
- 上限 500 步 / 30 分钟，到点自动停并提示。
- 聚类规则只在 `GuideCluster`（纯状态机，可自测）：
  点击；同点 350ms 内连按 = 双击；右键；**按住期间位移 > 10px** 才算拖动（松开后的移动不能把点击改判成拖动）；
  同窗口 800ms 内滚轮合并；2s 内字符合并成输入；Ctrl / Alt / Win 或功能键算快捷键；顶层根窗口一变就断步。
- 抓图 = **动作发生之前那一帧**（聚类说「这里开始新的一步」时同步 BitBlt，画圈与编码排后台）；
  红圈标点击位置；范围是光标所在那块显示器。
  - 唯一例外是「输入」：那一步在结束时补拍一张「打完字之后」的画面（不画圈）。
  - 拖动的图仍是按下那一刻，但终点在抬起时补进同一帧（画一条带箭头的红线）。
- 「开始一步的那次调用永远不关闭它」：抓图槽只有一张，先关旧步再抓新图，顺序反了会把新图挂到上一步。

## 3. 存储

`guides/<id>/`：`guide.json`（真源）+ `images/NNN.png` + 派生的 `guide.md` / `guide.html`。

- 保存 = 写 json 再重写 md / html（`GuideStore.Save`）。
- 图片是用户资产，不参与按引用回收；删除指南 = 整个目录移进 `trash/<时间戳>/guides/`。
- 进备份域。

## 4. 结果窗

- 窗口在宿主（`GuideWindows.Open` → `guide.open`，照 `capture.window`）。
- 每步：截图、标题「步骤 N」、短说明（`GuideStepKinds.Summary`：滚轮写「向上 / 向下滚动 N 格」，
  输入写字符数，快捷键写组合）。
- **不要套第二层 `ScrollViewer`**：`DialogShell` 内容区自带滚动，内层会把 `MouseWheel` 标已处理，整页滚不动。
- 关掉后从「设置 → 操作指南」找回。

## 5. 库页

`Views/Controls/GuideLibraryView`：直接读 `guides/`（新的在前），每行封面缩略图 + 名字 + 步数 / 录制时间 +
「打开 / 打开文件夹 / ✕ 删除」，双击打开；「刷新」重读目录（录制由另一个进程写，页开着会过期）。

## 6. 验证

- `--selftest --filter guide`（聚类 / 文案 / 命名）。
- `tests/GuideSmoke`：真抓屏 + 真录制 + 真渲染结果窗与库页（70 条）。
- 真机：输入法组字、跨窗口步骤边界。
