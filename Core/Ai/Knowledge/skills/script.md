# 脚本动作

> 读法：整篇 ≤2,600 字符；读完再动手，中途只查指向的那一节。
> 适用：整个动作是一段 C#；只有一步要代码 → `skills/author`；解释器 → `skills/runtimes`。

## 何时用 / 不用

- 用（新建默认）：文本、数据、文件、网络、循环或连续操作；形态见 `rules#shape`。
- 不用：需逐步查看、单步重试、调整顺序或弹 `ui.xaml` 界面 → 组合动作；脚本里 `RunStep("ui.xaml", …)` 为 `precondition`。
- 脚本经 `lt.Actions.RunStep`、`lt.Window`、`lt.Screen` 调单元；自绘 `normal+ui` 下这些门面为 `precondition`。

## 形态 {#shape}

- `staging_create(shape="script", text=脚本体, check=true)`；`text` 就是代码。
- 源码只写 `Main` 与辅助方法；不要顶层语句、字段、`const`。
- 参数只在 `Main` 签名里声明，不写 `[variables]`；保存时按签名同步成 `direction=input`。
- `permission` / `thread` 不写：按源码推断（WPF / WinForms → `normal+ui`，`GetActiveObject` → `normal+sta`，其余 `inherit+background`）；只有 `steps` + 一步 `script.csharp` 才在参数里写；不写 `// @permission` 头。
- 有返回值就 `return`；`void` 表示没有结果。输出变量在动作文本里声明，`-> value=变量名`。
- 常驻脚本 `timeoutMs=-1`，循环里 `lt.Vars.CheckStop()` / `lt.Stop.Check()`。
- 菜单：`[ActionMenu("工具/重置")] void Reset()`；无参、`void`、标题唯一。

## 开工

1. `guide(task)`；参数与返回先定好：`Main` 参数名就是 `staging_run(inputs)` 的键。
2. `create(shape="script", text=脚本体, check=true)`；error 清零再 `save`。
3. 试跑 `staging_run(draftId, inputs={...}, wait=true)`；结果读 `outputs`，没结束用 `run_stop`。

## 写入参数 {#params}

- 参数类型只支持 `string / string? / bool / int / long / short / byte / double / float / decimal / DateTime / DateTimeOffset / TimeSpan / string[] / int[] / object / Value`。
- 默认值写签名里（`string mode = "upper"`），不在变量表里填；没有默认值就是必填。
- 参数绑定（`inputs` 键、空串、同名 `local`）只查 `fields/binding`。
- `-> value=…` 的变量不要与参数同名。

## 写法

```csharp
string Main([ActionParameter("文本", MultiLine = true)] string text,
            [ActionParameter("模式", Options = "大写|upper\n小写|lower")] string mode = "upper")
{
    string trimmed = text.Trim();
    return mode == "upper" ? trimmed.ToUpperInvariant() : trimmed;
}

[ActionMenu("工具/重置", Description = "清掉运行计数")]
void Reset()
{
    lt.State.Remove("count");
}
```

- `lt` 是唯一 API：`lt.Vars` 变量、`lt.State` 状态、`lt.Actions` 子动作、`lt.Window` / `lt.Screen` / `lt.Files` 等。
- 速记用 `lt.Notes` 的成员；不要自己拼 `速记/` 路径。
- 成员不确定就查 `api` 找域，再 `api/<域>` 读单节。
- 复用单元：`lt.Actions.RunStep("键", new { 参数 = 值 })`；键 / 参数名查 `units(key).inputs`。`null` 视为没给，空串仍赋值；子动作 `lt.Actions.CallSub`。

## 坑与修法 {#fix}

- 同名 `local` 或 `out` 变量会让参数取到空值，报「路径为空」时先查这个。
- 脚本语法错误带行列；按行改，不整篇重写。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 自检 / 停

- `check` 无 error 且 `runnable=true` 才算能跑；warning 留到 check 后逐条看。
- 脚本里调 `lt.Ui.Ask` / `Confirm` / `Form` 会等用户：`check` 回 `needsHuman`，真跑回 `needs_human`。
- 要 NuGet / SDK 工程 → `script.dotnet`（`skills/runtimes`）。

## 离开

- 只补一段代码 → `skills/author`；运行时依赖 → `skills/runtimes`；单元 API → `api`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
