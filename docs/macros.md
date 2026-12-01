# 键鼠宏

一句话：**宏 = 一段带时间戳的键鼠事件；一个宏就是一个「1 步 · `input.macro`」的动作。**

## 1. 数据

- 事件：`macros/<id>.json`（`MacroDto`：版本、Id、名称、创建时间、时长、录制时桌面矩形、事件数组）。
  事件是 `t`（毫秒）/ `k`（种类）/ `v`（虚拟键）/ `x` `y`（鼠标）/ `d`（滚轮 / 按键）/ `f`（标志）。
- 元数据：`configs/macros.json` 的 `Macros.Items`（名称、时长、事件数、大小、更新时间、每宏回放参数）。
- `MacroStore` 带进程内缓存；**本类之外改了 `configs/macros.json` 要 `Invalidate()`**。
- 回收：`MacroStore.CollectGarbage` 在启动与删除动作时按引用清孤儿宏文件。

## 2. 录制

- 入口：`MacroRecorder.Start/Stop/StartInto`；透明录制——钩子只观察放行，跳过 CapsLock、热键、鼠标手势。
- 录制热键（默认 `Ctrl+F2`）在 `MacroHotkey`；**不要在录制器中再挂一套钩子**。
- 停止 = 录制热键 / 界面按钮；`MacroRecorder.MacroSaved(id)` 是唯一完成信号。
- 录制时窗口要让开：`MacroRecording.Started/Stopped` 是广播事件（不带 token），每个开着宏相关窗口的地方
  自己订阅并 `Ui.Post` 后再摸窗口。面板的让开在 `SuperPanel` 静态构造里订阅，别放回录制器。
- 与操作指南录制互斥（两边 `Start` 互查）。

## 3. 回放

- `MacroPlayer.PlaySync` / `Play`：按事件时间戳注入；停止走 `StopKeyRouter`（与动作共用一个键）。
- 事件按录制时的桌面矩形换算坐标；每个事件都进 `InputGate`（整段宏回放占一份）。
- 回放内容（全部 / 仅键盘 / 仅鼠标）**只在回放侧过滤**：唯一实现 `MacroPlaybackContents`，
  唯一过滤点 `MacroPlayer.PlayCore`。录制永远整段录。过滤后一条不剩要明确报「宏里没有键盘 / 鼠标事件」。
- 循环：`MacroPlayback.Loops`，`-1` = 无限（只存在于每个宏）；全局默认只有 1–99。
- 录制里没有「启动热键」：回放就是跑一个「回放宏」动作。

## 4. 每宏设置

`Views/MacroPlaybackDialog` 改倒计时 / 速度（0.1–5）/ 循环（含无限）/ 回放内容。
写盘走 `MacroStore.SavePlaybackSettings(id, name, override)`；字段 `null` = 跟随全局默认。
`MacroStore.PlaybackOf` 负责回落并 clamp。别再把这些参数搬回全局或另存一份。

## 5. 宏 ↔ 动作

- `MacroAction.MacroIdOf` 是「这是不是一个宏」的唯一判定（单步 + `input.macro` + 字面量 `macroId`）。
- `MacroAction.Attach`：新建或更新「回放宏」动作，并把 `SimpleKind` 设成 `replayMacro`。
- 录制完成闭环只有一条：`MacroSaved` → `App.OnMacroSaved` → `Attach` + `PlaceOnPanel`（当前全局场景第一个分组）→ toast。
- 删宏 = 删引用它的动作 + 删事件文件 + 删元数据（`MacroStore.Delete`）；删动作由 GC 回收宏文件。
- 复制动作时宏一起复制（新建一份同名录制并把 `macroId` 指过去）；复制失败退回共用原宏，别挂半成品。

## 6. 界面

- 设置 →「键鼠宏」两个子页：「录制的宏」（列表占满、自己滚，不套外层 ScrollViewer）/「设置」。
- 列表：名称可编辑、试放、回放设置、重新录制、删除。**改名 / 删除 / 试放走 `MacroWrites`**（属主是执行器）。
- 试放的忙 / 缺文件检查与失败提示只有 `MacroWrites.PlayLocal` 一份，面板「试放」也走它。
- 从本页发起录制 / 试放前把设置窗口藏起来（窗口会被录进去），结束再 `Show()` 回来。
- 动作编辑器有宏横幅：宏名 / 时长 / 事件数 +「重新录制」「键鼠宏设置」；重录沿用同一个宏 Id。

## 7. 硬约束

- 生命周期事件是广播、不带 token；订阅者一律 `Ui.Post` 再摸窗口。
- 别在录制侧丢事件（录完改不回来）；别在 `MacroUnit` 另加参数。
- 回放参数只有一份来源：`MacroStore.PlaybackOf`。
- 验证：`--selftest --filter macro` + `tests/MacroPlaybackSmoke` + 真机回放。
