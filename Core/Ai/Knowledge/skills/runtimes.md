# 运行时与文件脚本

> 读法：整篇 ≤1,600 字符；读完再动手，中途只查被指向那一节。
> 适用：Python / PowerShell / AHK / dotnet / 文件脚本 ｜ 不适用：整段 C# → `skills/script`。

## 何时用 / 不用

- 默认 `script.csharp`：零依赖，解析 / 转换 / 调单元。
- 要第三方库 → `script.python`；要 .NET SDK 工程 / NuGet → `script.dotnet`（WPF/NuGet）。
- PS 命令 → `script.powershell`（`version`：auto 优先 pwsh 7，其次 5.1；可 `pwsh7` / `pwsh5`，缺版本是 precondition）；AHK → `script.ahk`。
- 单个动作单元能做，不写脚本。

## 开工

1. `health.environment.runtimes` 看 python / uv / node / pwsh / git；没有就不写。
2. 短脚本用 `code`；独立文件用 `codeFile`（相对动作 `files/`）。
3. `staging_create(text=整份动作, check=true)`；文件脚本源码放草稿 `files/`。

## 写入参数 {#params}

- `code` 是 Raw，不解析 `${变量}`；与 `codeFile` 至少一个、文件优先，缺文件是 `precondition`。
- Python / PS / AHK 用环境变量 `LTOOLS_VARS_IN`（JSON，只读）与 `LTOOLS_VARS_OUT` 写回；Python 用 `from ltools import vars as v`。
- 退出码非 0 = 这一步失败；要自己判就用 `app.runCommand` 的 `ok`。

## 写法

```text
[action] name="提取表格金额" description="选中 xlsx，把结果另存"
[variables]
var input: text = ""
var stdout: text = ""
var stderr: text = ""
var ok: bool = false
[steps]
app.runCommand command="uv run --with openpyxl extract.py \"${input}\"" workdir="files" capture=true -> stdout=stdout stderr=stderr ok=ok
flow.if left=${ok} op="isFalse"
  ui.toast title="脚本失败" text=${stderr} durationMs=12000
```

- `capture: true` 才有 `stdout` / `stderr` / `exit` / `ok`；非 0 退出不算失败。
- 依赖别装进 `files/`：用 `uv run --with …` 或 PEP 723 头。

## 坑与修法 {#fix}

- 解释器缺失：让用户安装或改 `script.csharp`；不要重试。
- 中文乱码：输出按 UTF-8 → OEM 解码；空格路径加引号。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- 脚本有副作用：先备份或只跑副本；失败先看 `stderr`。

## 自检 / 停

- 调试完删临时文件；密钥不写进代码或默认值。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 整段 C# → `skills/script`；脚本 API → `api`；文件单元 → `units(key)`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
