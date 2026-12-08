# 技能：脚本（C# / Python / PowerShell / AHK）

> 动作单元做不了的格式（Excel / PDF / 批量重命名 / 复杂解析）才写脚本。
> 短脚本用 `script.*`（不落文件）；要长期维护的脚本放草稿 `files/`，用 `app.runCommand` 跑。

## 先看环境

`ltools_health.environment.runtimes`：python / uv / node / pwsh / powershell / cmd / git / bash / wsl / ffmpeg。
`environment.python` 给出实际解释器与来源。没有解释器就别写 `script.python`。

## 三种放法

1. **短脚本 · `script.python` / `script.powershell` / `script.csharp` / `script.ahk`**
   - `code` 是 Raw，不解析 `${变量}`；报错行号就是写的行。
   - 变量用 `LTOOLS_VARS_IN`（全部变量 JSON，只读）与 `LTOOLS_VARS_OUT`（写回 JSON）交换。
   - Python 优先 `from ltools import vars`：`vars.get / set / list / flush`，类型按 JSON 保留。
   - 退出码非 0 = 这一步失败。
2. **文件脚本 · 草稿 `files/extract.py` + `app.runCommand`**
   - 在草稿目录里先跑通：`cd <directory> && python files/extract.py <参数>`。
   - 动作里 `workdir: "files"`、`command: "python extract.py <参数>"`；草稿与采纳后是同一位置。
   - `capture: true` 才有 `stdout` / `stderr` / `exit` / `ok`；非 0 退出**不算这一步失败**，
     要当失败就加 `flow.if`（`ok isFalse`）。
3. **C# 脚本复用单元 · `script.csharp`**
   - `ctx.RunUnit("单元键", new { 参数 = 值 })` 返回输出字典；`flow.*` / `sub.run` / `script.*` / 带 body 的单元不行。
   - `ctx.Call("子动作id", …)` 调动作内子动作；控制流直接写 C#。
   - 要跟着动作常驻：`program.resident = true` + 脚本 `timeoutMs = -1`。

## 依赖与文件

- 依赖别装进 `files/`（会随动作复制 / 备份 / 导出）：`uv run --with openpyxl extract.py …` 或 PEP 723 头。
- 捕获输出按 UTF-8 → 系统 OEM 自动解码；含空格路径加引号。
- 要把 C# 类库编译成 DLL 给后续脚本加载，用 `script.assembly`（只编译不执行，默认落 `files/generated/assemblies`）。
- 通用 JavaScript 没有独立单元：网页内 JS 用 `browser.script`，通用逻辑用 C# / 文件应用。

## 纪律

- 调试完删临时文件，`files/` 只留动作真正要用的东西。
- 令牌 / 密码不写进代码或默认值；用 `direction: input` 让用户运行时填。
- 能用一个动作单元解决的，别包一层脚本；面板里看得懂、能单独重试更重要。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
