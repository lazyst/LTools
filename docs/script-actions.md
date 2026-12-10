# 脚本动作

一句话：**动作只有一个 `script.action` 步骤时，源码就是动作——`Main` 的参数是动作输入，`return` 的值是结果，
`[ActionMenu]` 方法挂到磁贴 / 悬浮的右键菜单。** 不是第二套引擎：仍是「变量表 + 步骤树」，只是换了一种作者视图。

## 1. 模型

- 单元 `script.action`（`Features/Units/Script/ScriptActionUnit.cs`），输入：
  `source`（Raw 源码）/ `sourceFile`（相对资源根，文件优先）/ `entry`（高级，默认 `Main`）/
  `permission` / `thread` / `references` / `timeoutMs`（与 `script.csharp` 同语义）。
- 运行：解析签名 → 在源码末尾追加一行 `return Main(...);`（参数从 `vars` 按名字取值并转成声明类型）→
  交给 `script.csharp` 的同一套执行路径（编译缓存、普通权限宿主、超时 / 停止、`ctx` 能力都不另写）。
- 输出与 `script.csharp` 对齐：`value`（返回值，类型保真）/ `text` / `found` / `stdout` / `ok` /
  `mode` / `apartment`。
- 追加的那一行在用户源码之后：编译错误的行号仍指用户写的行。

## 2. 参数（代码是唯一真相）

- `Main` 的参数就是动作参数，最多 64 个。支持类型：
  `string` / `string?` / `bool` / `int` / `long` / `short` / `byte` / `double` / `float` / `decimal` /
  `DateTime` / `DateTimeOffset` / `TimeSpan` / `string[]` / `int[]` / `object` / `Value`。
  其它类型在解析时报错（无法从五种值稳定转换）。
- 必填规则：不带 `?` 且没有默认值的必填；`?` 或默认值为可选。
- `[ActionParameter("标题", Description = "...", MultiLine = true, Options = "大写|upper\n小写|lower")]`
  （`LTools.Scripting`，默认 using 已带）：标题 / 说明 / 多行 / 下拉选项都跟着进变量表，参数框按它们画控件。
- **同步**：保存动作时自动按签名重建 `direction = input` 的变量（顺序跟签名，`local` / `output` 保留）；
  编辑器源码视图里也有「同步参数」。代码删掉的参数会从变量表删掉。
- 没同步不拦运行：单元按参数名从变量表取值，缺了用签名默认值；校验器只出一条 warning
  「参数与源码不同步」。MCP / AI 写的草稿因此能直接跑（参数框不会问没声明成变量的参数）。

## 3. 动作级菜单

```csharp
[ActionMenu("工具/重置计数", Description = "清掉计数", Icon = "delete")]
void Reset() { … }
```

- 无参数、返回 `void`；不能标在 `Main` 上；标题必须是字符串常量、路径唯一，
  同一路径不能既是菜单项又是父菜单（解析时就报错）。
- 菜单按**已保存源码**生成：改完源码要保存，右键菜单才会变。
- 点击只跑那个方法：**不跑 `Main`、不弹参数表单**。入口经
  `ActionRunOptions.ScriptEntry` → `RunJob` → `script.action`；`ctx.State.Options.ScriptEntry` 在脚本里可读。
- 挂在**面板磁贴**与**悬浮按钮**的右键菜单（不是全局托盘菜单）；标题里的 `/` 生成子菜单。
- 一个动作只有一个脚本步骤时才有菜单：多个脚本步骤的菜单方法没法确定归属，直接不显示。

## 4. 编辑器

- 动作只含一个 `script.action` 步骤时，中栏默认显示源码视图：检查（只编译）/ 运行（试运行 `Main`）/
  同步参数 / 切回步骤视图；参数与菜单方法只读展示。
- 源码视图的改动随「确定 / 保存」写回步骤；切目标（动作 ↔ 子动作）前也会先写回，不会吞改动。
- `sourceFile` 指了文件时源码视图只读（文件优先），改代码请改文件。
- **独立脚本窗口**（`Views/ScriptAction/ScriptActionWindow`）：「新建脚本动作」（面板 / 分组 / 空白处 /
  面板管理的右键）直接进这个窗口，起始模板可跑（取选区 → 判空提示 → 写一行到
  `files/data/records.md`）。窗口与内嵌源码视图是同一份 `ActionProgram`，保存同样走源码写回 +
  `ScriptParamsSync`；测试面板分「输出 / 变量变化 / 问题」，问题双击跳行。

## 5. 界面（WPF / WinForms）

- 能开窗口，但只有一种组合：`permission: normal` + `thread: ui`。窗口开在 `LTools.ScriptHost.exe`
  （asInvoker）的专用 STA 线程上，装了 `DispatcherSynchronizationContext`，`await` 回到同一线程；
  编译时强制补 WPF。
- `inherit` 下不许有界面：`LTools.exe` 是 `requireAdministrator`，窗口会变成提权窗口，资源管理器拖放与
  UiHost 自动化被 UIPI 挡住。显式写 `inherit` 直接 error；没填权限 / 线程时按源码推断成
  `normal + ui`（与运行期同一套规则，不拦）。
- 代价是动作能力：普通权限模式下 `ctx.Call` / `ctx.RunUnit` 抛 `precondition`——子动作、单元库、提权窗口
  都用不了；变量是启动时的快照、结束才写回；停止是杀宿主进程（先发 cancel，等 2 秒）。
- 生命周期：`ShowDialog()` 阻塞到关窗；`Show()` 的非模态窗口在 `Main` 返回后随线程关。要长期窗口用 `ui.xaml`。
- **界面 + 桌面自动化**（点按钮去操作别的程序）用 `ui.xaml`（事件 → `sub:子动作`）或 `ui.form`，
  不要用脚本窗口：窗口在宿主、动作在执行器，单元与提权都保得住。

## 6. 有意不做的

- **没有第二套引擎 / 第二套叫法**：脚本里的 API 仍是 `vars` / `ctx`；`lt` 只是按域寻址的门面，
  每个成员落到一个已注册单元键（`ctx.RunUnit` 同一条管线），见 [script.md](script.md)。
- **没有每域运行限额**（键鼠次数 / 剪贴板次数这类）：LTools 用全局预算 + 停止热键 + 慢步骤看门狗。
- **没有断点调试**：只有检查语法 + 试运行 + 轨迹。
- **参数表单语义**：LTools 每次交互运行都问 `direction = input` 的变量（问过的记住）；
  没有「全都有默认值就不弹」规则，也没有 `Ask` 开关。
- 没有额外的特殊入口参数：调用方传值走动作的参数变量（`run.start` / 触发器的初始变量）。

## 7. 存储与校验

- 步骤与其它步骤一样存在 `actions/<id>/action.json`；源码文件放该动作的 `files/`。
- 校验（`IValidatingUnit`）：源码为空 / 解析错误 / 入口不存在 / 菜单方法不合规 → error；
  参数未同步 / 常驻动作的超时 → warning。
- 参数同步只动 `direction = input` 的变量，不会碰动作里其它步骤用到的 `local` 变量。
