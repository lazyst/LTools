# 技能：改用户已有动作

> 正式动作只读。改 = 复制到草稿 → 最小改动 → 校验 → 回归 → 交给用户采纳。

## 顺序

1. `ltools_actions_list(query)` 找 id；`ltools_actions_get(id, view="summary")` 先看每步一行。
2. 需要细节再 `ltools_actions_get(id)` 拿完整 program 与 files 清单。
3. `ltools_staging_create(title, copyFromActionId: id)`：program 与 `files/` 一起复制成独立副本。
4. `ltools_staging_open(draftId)` 拿 `revision`；用 `staging_patch` 做最小改动（改一个参数就只改那个路径）。
5. `staging_check` → `staging_diff(against="source")` 确认只改了想改的。
6. 需要真跑就 `staging_run`；最后 `staging_save`，让用户在暂存区采纳 / 覆盖。

## 最小改动

- 改参数：`set /steps/N/in/键`；删参数：`remove /steps/N/in/键`。
- 插入步骤：`add /steps/N`（N 是插入位置）；删除：`remove /steps/N`。
- 变量：`set /variables/N` 或 `add /variables/-`。
- 条件 / 循环体：路径进 `then` / `elif` / `else` / `body` / `branches`，与程序结构一致。
- 别整份重写：整份写容易丢 `note` / `disabled` / `retry` 等用户调过的字段。

## 回归

- `staging_check` 的 error 清零；warning 逐条看。
- 改了不可逆步骤：用 `stopBeforePath` 先跑到它之前，看 `run_output` 轨迹再放开。
- 改了脚本 / 文件引用：确认草稿 `files/` 里有对应素材（`staging_open.files`）。
- 采纳前 `staging_adoption_preview`：素材缺失 / 重复 Id / 需要人步骤都会列出来。

## 边界

- 键鼠宏（`type=macro`）不能 `copyFromActionId`：让用户在编辑器里改，或把某一步搬进组合动作。
- 公共子动作改法相同：`kind="subaction"` + `copyFromSubActionId`；采纳为公共子动作 / 覆盖来源子动作。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
