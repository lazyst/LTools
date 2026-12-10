# 技能：脚本动作（`script.action`）

> 整个动作就是一段 C#：`Main` 的参数 = 动作参数，`return` = 结果，`[ActionMenu]` 方法 = 磁贴 / 悬浮右键菜单。
> 比「组合动作 + 一步脚本」少一层壳；逻辑复杂、条件循环多、要返回值时首选。

## 何时用

- 用户说「写个脚本 / 一段 C# 解决」，或要 `run.wait` 的 `outputs`、`[ActionMenu]` 旁路菜单。
- 整个动作的实质就是一段代码：复杂文本 / JSON / 文件、多分支循环。
- 只有一步要代码、其它步骤还要给人看 → 普通动作 + 一步 `script.csharp`，不升级成整段脚本。
- 三种写法怎么选（含常驻开关）见 `skills/author-action`。
- 常驻 + 脚本：脚本 `timeoutMs` 设 `-1`，循环里调 `lt.Vars.CheckStop()` / `lt.Stop.Check()`；不然到点会自己结束，或者停不下来。

## Checklist

1. 用 `staging_create` 建动作草稿，写一个步骤：`{ "unit": "script.action", "in": { "source": "..." } }`。
2. 源码只写方法：`Main(...)` + 辅助方法；不要顶层语句、字段、`const`。
3. 参数用 `[ActionParameter]` 标标题 / 说明 / 多行 / 选项；没有默认值的参数就是必填。
4. 要返回值就 `return`；返回 `void` 表示没有结果。MCP 试跑要读它：program 里声明输出变量并写
   `"out": { "value": "变量名" }`，结果在 `run_output` 的 trace `outputs`；窗口「运行」直接显示「返回值」。
5. 旁路操作写成 `[ActionMenu("工具/重置")] void Reset() { … }`：无参、`void`、标题唯一。
6. `staging_check` 看 `blocking`；`runnable=true` 才能跑。

## 硬规则

- **代码是参数的唯一真相**：在编辑器保存时按签名同步输入变量；AI 直接写变量表会被下一次同步覆盖。
- 参数类型只支持：`string / string? / bool / int / long / short / byte / double / float / decimal /
  DateTime / DateTimeOffset / TimeSpan / string[] / int[] / object / Value`；别的类型检查就报错。
- 菜单方法：不能是 `Main`，不能带参数，必须 `void`，标题是字符串常量且唯一；
  同一路径不能既是菜单项又是父菜单。
- 菜单点击**只跑那个方法**：不跑 `Main`、不弹参数表单。
- 动作只有一个 `script.action` 步骤时才有菜单；多个脚本步骤的菜单不显示。
- 用 `lt`（见 `fields/script-api`）：变量 `lt.Vars`、状态 `lt.State`、子动作 `lt.Actions`，别造第二套 API。
- 要开窗口：只能 `permission: normal` + `thread: ui`（独立降权进程）；这时 `lt.Actions.CallSub` / `lt.Actions.RunStep`
  与提权窗口都不可用。界面 + 自动化（点按钮去操作别的程序）用 `ui.xaml`（事件 → `sub:子动作`）。

## 模板

```json
{
  "name": "清理剪贴板",
  "variables": [ { "key": "result", "type": "text" } ],
  "steps": [
    {
      "unit": "script.action",
      "in": {
        "source": "string Main([ActionParameter(\"文本\", MultiLine = true)] string text)\n{\n    return text.Trim();\n}",
        "permission": "inherit"
      },
      "out": { "value": "result" }
    }
  ]
}
```

```csharp
string Main([ActionParameter("文本", MultiLine = true)] string text, [ActionParameter("模式", Options = "大写|upper\n小写|lower")] string mode = "upper")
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

## Not for

- 需要按步编排、每步单独重试 / 看轨迹 → 用普通组合动作（`script.csharp` 作为其中一步）。
- 需要 NuGet / .NET SDK 工程 → `script.dotnet`。
- 需要每域限额、断点调试 → 目前没有（LTools 用全局预算 + 停止热键）。
