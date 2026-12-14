# 脚本动作

> 读法：整篇 ≤2,600 字符；读完再动手，中途只查指向的那一节。
> 适用：整个动作是一段 C#；只有一步要代码 → `skills/author`；要解释器 → `skills/runtimes`。

## 何时用 / 不用

- 用：用户说「写个脚本 / 一段 C#」；要 `run.wait` 的 `outputs` 或 `[ActionMenu]` 菜单。
- 用：文本 / 表格 / JSON / 文件 / 网络 / 多分支循环，整段代码比步骤树清楚。
- 逐步查看 / 单步重试 → 组合动作 + 一步 `script.csharp`。
- 整个工具要自绘界面 → 整段脚本，`permission=normal` + `thread=ui`；此模式 `lt.Ui` / `lt.Actions.RunStep` 会 `precondition`。
- 1–2 个单元能做完的，不必包脚本。

## 形态 {#shape}

- `staging_create(shape="script", text=脚本体, check=true)`；`text` 就是代码。
- 源码只写 `Main` 与辅助方法；不要顶层语句、字段、`const`。
- 参数只在 `Main` 签名里声明，不写 `[variables]`；保存时按签名同步成 `direction=input`。
- 有返回值就 `return`；`void` 表示没有结果。动作文本里声明输出变量，再 `-> value=变量名`。
- 菜单方法：`[ActionMenu("工具/重置")] void Reset()`；无参、`void`、标题唯一。
- 常驻动作的脚本 `timeoutMs=-1`，循环里 `lt.Vars.CheckStop()` / `lt.Stop.Check()`。

## 开工

1. `guide(task)`；需要脚本形态时路线给 `skills/script`。
2. 参数与返回定好：`Main` 参数名就是 `staging_run(inputs)` 的键。
3. `create(shape="script", text=脚本体, check=true)`；error 清零再 `save`。
4. 要试跑给 `staging_run(draftId, inputs:{"参数名":值}, wait=true)`。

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
- 复用单元：`lt.Actions.RunStep("单元键", new { 参数 = 值 })`；键与参数名用 `units(key)` 的 `inputs` 查。`null` 视为没给，空串仍赋值；子动作用 `lt.Actions.CallSub`。

## 坑与修法 {#fix}

- 同名 `local` 或 `out` 变量会让参数取到空值，报「路径为空」时先查这个。
- 脚本语法错误带行列；按行改，不整篇重写。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- `staging_run(wait=true, inputs={...})`；结果读 `outputs`，轨迹用 `run_output`。

## 自检 / 停

- `check` 无 error 且 `runnable=true` 才算能跑。
- 脚本里调 `lt.Ui.Ask` / `Confirm` / `Form` 会等用户：`check` 回 `needsHuman`，真跑回 `needs_human`。
- 需要 NuGet / .NET SDK 工程 → `script.dotnet`，见 `skills/runtimes`。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 只补一段代码 → `skills/author`；运行时依赖 → `skills/runtimes`；单元 API → `api`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
