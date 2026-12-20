# 改已有动作

> 读法：整篇 ≤1,400；读完再动手，中途只查指向的小节。
> 适用：改正式动作 / 草稿、回归 ｜ 从零写 → `skills/author`。

## 何时用

- 用：用户点名改正式动作、指定草稿，或要复制后改。
- 不用：新建 → `skills/author`；只查参数 → `units(key)`。
- 键鼠宏（`type=macro`）不能复制成草稿：让用户在编辑器里改。

## 开工

1. 改前先 `staging_list(origin="all")` 查同源草稿（`baseActionId=id`，或同名 / 指定的 `draftId`）：命中就 `staging_read` 后原地 `staging_edit` / `staging_write`，不要 `staging_create`；目标就是草稿也直接用它。
2. 无同源草稿才复制：`actions_list(query)` 找 id，`actions_get(id, view="summary")` 看每步，再 `staging_create(title, copyFromActionId=id)`（含素材）。
3. `staging_read` 拿 `revision` 与整份文本；只要一段给 `lineStart` / `lineCount`。
4. `staging_edit(edits)` 只换那几行；`check(detail=true)` 看 `sourceDiff`。
5. 要回归就 `staging_run`；最后 `staging_save`，之后 `staging_adopt`（new / replace）或用户采纳。

## 写入参数 {#params}

- 改一行：`oldText` 给整行原文（缩进算内容），`newText` 给改后的整行。
- 删一行：`newText` 空串；插入：把新行并进相邻行的 `newText`。
- 同一段出现两次：给 `lineStart`（1 起）或 `replaceAll=true`，否则整批拒绝。

## 写法

- 只改 `[action]` 行的说明：`oldText` 取那一行，`newText` 给新行。整份重写会丢 `note` / `disabled` / 选项覆盖。
- `check` 的 `issues[].fix.edits` 可原样回喂 `staging_edit`。

## 坑与修法 {#fix}

- 改了脚本 / 文件引用：确认草稿 `files/` 里有素材。
- 改了不可逆步骤：先 `stopBeforePath` 跑到它之前看轨迹。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 最小改动 {#minimal}

- `oldText` 取整行原文；同名给 `lineStart` 或 `replaceAll=true`；一批全成或全不落盘。
- 不整篇重写；只改用户要求的那一处。

## 试跑 {#run}

- 需要真跑才 `staging_run`；跑通即停，不补 check。

## 离开

- 改结构像重写 → `skills/author`；脚本 → `skills/script`；本页不适用回 `guide`。
