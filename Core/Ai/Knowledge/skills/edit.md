# 改已有动作

> 读法：整篇 ≤1,300 字符；读完再动手，中途只查被指向那一节。
> 适用：改用户已有动作、回归 ｜ 不适用：从零写 → `skills/author`。

## 何时用 / 不用

- 用：用户点名改一个正式动作，或要复制后改。
- 不用：新建 → `skills/author`；只查参数 → `units(key)`。
- 键鼠宏（`type=macro`）不能复制成草稿：让用户在编辑器里改。

## 开工

1. `actions_list(query)` 找 id；`actions_get(id, view="summary")` 看每步一行。
2. 需要细节再 `actions_get(id)` 拿动作文本与 `files/` 清单。
3. `staging_create(title, copyFromActionId=id)` 复制成独立副本（动作与素材一起）。
4. `staging_read(draftId)` 拿 `revision` 与整份文本；只要一段给 `lineStart` / `lineCount`。
5. `staging_edit(edits)` 只换那几行；`check(detail=true)` 看 `sourceDiff`。
6. 要回归就 `staging_run`；最后 `staging_save`，用户在暂存区采纳。

## 写入参数 {#params}

- 改一行：`oldText` 给整行原文（缩进算内容），`newText` 给改后的整行。
- 删一行：`newText` 空串；插入：把新行并进相邻行的 `newText`。
- 同一段出现两次：给 `lineStart`（1 起）或 `replaceAll=true`，否则整批拒绝。

## 写法

- 只改 `[action]` 行的说明：`oldText` 取那一行，`newText` 给新行。整份重写会丢 `note` / `disabled` / `retry`。
- `check` 的 `issues[].fix.edits` 原样回喂 `staging_edit` 最快。

## 坑与修法 {#fix}

- 改了脚本 / 文件引用：确认草稿 `files/` 里有素材。
- 改了不可逆步骤：先 `stopBeforePath` 跑到它之前看轨迹。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 最小改动 {#minimal}

- `oldText` 取整行原文；同名给 `lineStart` 或 `replaceAll=true`；一批全成或全不落盘。
- 不整篇重写；只改用户要求的那一处。

## 试跑 {#run}

- 需要真跑才 `staging_run`；跑通即停，不补 check。

## 自检 / 停

- error 清零；warning 逐条看；改动超出要求时先问。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 改结构像重写 → `skills/author`；脚本 → `skills/script`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
