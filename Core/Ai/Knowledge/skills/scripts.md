# 技能：脚本（默认 C#，按依赖挑运行时）

> 动作单元做不了的格式（Excel / PDF / 批量重命名 / 复杂解析）才写脚本。
> **默认 `script.csharp`**：Roslyn 和普通权限宿主（`LTools.ScriptHost.exe`）都随 LTools 分发，用户机器上不用装任何东西。
> 只有自包含的做不了、或者复杂度真的过高，才换别的运行时；换之前先 `ltools_health` 看环境。

## 运行时与依赖

| 单元 | 依赖 | 适合 |
| --- | --- | --- |
| `script.csharp` | **无** | 默认：解析 / 转换 / 调单元 / 调子动作 / 常驻 |
| `script.assembly` | **无**（Roslyn 随包） | 编译 DLL 给后续脚本 `Assembly.LoadFrom` |
| `script.ahk` | **无**（`runtime\autohotkey` 随包，不依赖本机安装） | 输入模拟、热键 / 窗口的语义化写法 |
| `script.powershell` | 系统自带（pwsh 7 优先，否则 Windows PowerShell 5.1） | 系统管理、现成的 PS 脚本 |
| `script.dotnet` | 本机 **.NET SDK** | 多文件工程、NuGet、要 `dotnet run --file` |
| `script.python` | 本机 **CPython** | 必须用第三方库（openpyxl / pandas / pdfplumber…） |

**什么时候换**：要 `openpyxl` / `pandas` 这类库 → Python；要 .NET SDK 工程或 NuGet → `script.dotnet`；
要 PowerShell 的系统命令 → `script.powershell`；要 AHK 的输入语义 → `script.ahk`。
`ltools_health.environment.runtimes` 里没有对应解释器就别写：`script.python` / `script.dotnet` 没装会按 `precondition` 失败。

## 先看环境

`ltools_health.environment.runtimes`：python / uv / node / pwsh / powershell / cmd / git / bash / wsl / ffmpeg。
`environment.python` 给出实际解释器与来源。只有真要写 Python / Node 才看这些。

## 三种放法（按依赖从少到多）

1. **短脚本 · `script.csharp`（默认）**
   - 代码放 `code`（Raw，不解析 `${变量}`）或 `codeFile`（相对动作 `files/`，写 `run.csx` 与
     `files/run.csx` 都认；缺失按 `precondition` 报）；两者至少一个，都给时**文件优先**并记一条提示。
   - 最后一行表达式或 `return` 的值就是输出 `value`（保留 list / object / number / bool）；`text` /
     `found` / `stdout` 是它的文本、非空、打印输出。`Task<T>` 会自动等并取结果。
   - 变量用 `vars.Text("名")` / `vars.SetText("名", 值)`；`ctx` 提供状态、日志、`ctx.Call`、`ctx.RunUnit`。
     完整方法表（含 `ctx.ValueOf` / `StateSet` / `TempDir` / `Cache`）见 `fields/script-api`，别靠反射猜。
   - `ctx.RunUnit("单元键", new { 参数 = 值 })` 复用单个动作单元（`flow.*` / `sub.run` / `script.*` / 带 body 的单元不行）；`ctx.Call("子动作id", …)` 调动作内子动作；控制流直接写 C#。
   - 引用：`using System.Diagnostics;`、`new Process()`、`ProcessStartInfo` 自动补 `System.Diagnostics.Process`；
     `#r` 可写 DLL 路径（相对 `files/`）或框架程序集简单名（`#r "System.Diagnostics.Process"`）。
     找不到会报 `precondition`，同时提示两种写法；进程内不支持 NuGet。
   - 要跟着动作常驻：`program.resident = true` + 脚本 `timeoutMs = -1`。
   - 要开窗口：只能 `permission: normal` + `thread: ui`（独立降权进程）；此时 `ctx.Call` / `ctx.RunUnit`
     与提权窗口都不可用。界面 + 自动化用 `ui.xaml`（按钮事件 → `sub:子动作`）。
2. **短脚本 · `script.python` / `script.powershell` / `script.ahk`（要依赖时才用）**
   - 变量用 `LTOOLS_VARS_IN`（全部变量 JSON，只读）与 `LTOOLS_VARS_OUT`（写回 JSON）交换。
   - Python 优先 `from ltools import vars`：`vars.get / set / list / flush`，类型按 JSON 保留。
   - 退出码非 0 = 这一步失败。
3. **文件脚本 · 草稿 `files/extract.py` + `app.runCommand`（要解释器或第三方库、要长期维护）**
   - 在草稿目录里先跑通：`cd <directory> && python files/extract.py <参数>`。
   - 动作里 `workdir: "files"`、`command: "python extract.py <参数>"`；草稿与采纳后是同一位置。
   - `capture: true` 才有 `stdout` / `stderr` / `exit` / `ok`；非 0 退出**不算这一步失败**，
     要当失败就加 `flow.if`（`ok isFalse`）。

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
