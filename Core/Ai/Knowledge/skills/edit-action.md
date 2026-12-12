# 技能：改用户已有动作

> 正式动作只读。改 = 复制到草稿 → 最小改动 → 校验 → 回归 → 交给用户采纳。

## 顺序

1. `ltools_actions_list(query)` 找 id；`ltools_actions_get(id, view="summary")` 先看每步一行。
2. 需要细节再 `ltools_actions_get(id)` 拿动作文本与 files 清单。
3. `ltools_staging_create(title, copyFromActionId: id)`：program 与 `files/` 一起复制成独立副本。
4. `ltools_staging_read(draftId)` 拿 `revision` 与整份文本；只要一段就给 `lineStart` / `lineCount`。
5. 用 `staging_edit(edits=[{oldText, newText, lineStart?}])` 只换那几行；一批全成或全不落盘。
6. `staging_check(detail=true)` 确认只改了想改的（来源差异在 `sourceDiff`）。
7. 需要真跑就 `staging_run`；最后 `staging_save`，让用户在暂存区采纳 / 覆盖。

## 最小改动

- 改一行：`oldText` 给整行，`newText` 给改后的整行。
- 删一行：`newText` 给空串；插入：把新行并进相邻那一行的 `newText`。
- 两处同名：给 `lineStart`（1 起算）或 `replaceAll=true`，否则整批拒绝。
- 先 `staging_check` 拿 `issues[].fix.edits`，原样回喂 `staging_edit` 最快。
- 别整份重写：整份写容易丢 `note` / `disabled` / `retry` 等用户调过的字段。

## 回归

- `staging_check` 的 error 清零；warning 逐条看。
- 改了不可逆步骤：用 `stopBeforePath` 先跑到它之前，看 `run_output` 轨迹再放开。
- 改了脚本 / 文件引用：确认草稿 `files/` 里有对应素材（`staging_read.files`）。
- 采纳前 `staging_adoption_preview`：素材缺失 / 重复 Id / 需要人步骤都会列出来。

## 边界

- 键鼠宏（`type=macro`）不能 `copyFromActionId`：让用户在编辑器里改，或把某一步搬进组合动作。
- 公共子动作改法相同：`kind="subaction"` + `copyFromSubActionId`；采纳为公共子动作 / 覆盖来源子动作。
