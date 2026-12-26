# 脚本动作

`script.action` 不是一种步骤，而是「整个动作就是一段 C#」这一形态的载体：只有动作里就它一步时，`Main` 参数、
`[ActionMenu]` 与源码编辑窗口才成立；多步动作里要写代码请用 `script.csharp`。AI 写动作时的形态选择
（新建默认脚本动作，逐步查看 / 单步重试 / 调整顺序 / 弹 `ui.xaml` 界面 / 仅 1–2 个单元用组合动作）见
`docs/ai.md` §4.4 与 `rules#shape`；本页只描述脚本动作本身。

具体说：动作只有一个 `script.action` 步骤时，源码就是动作——`Main` 的参数是动作输入，`return` 的值是结果，
`[ActionMenu]` 方法挂到磁贴 / 悬浮的右键菜单。不是第二套引擎：仍是「变量表 + 步骤树」，只是换了一种作者视图。

## 1. 模型

- 单元 `script.action`（`Features/Units/Script/ScriptActionUnit.cs`），输入：
  `source`（Raw 源码）/ `sourceFile`（相对资源根，文件优先）/ `entry`（高级，默认 `Main`）/
  `permission` / `thread` / `references` / `timeoutMs`（与 `script.csharp` 同语义）。
- 运行：解析签名 → 在源码末尾追加一行 `return Main(...);`（参数从 `lt.Vars` 按名字取值并转成声明类型）→
  交给 `script.csharp` 的同一套执行路径（编译缓存、普通权限宿主、超时 / 停止、`lt` 能力都不另写）。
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
- **同步**：保存动作时自动按签名重建 `direction = input` 的变量（顺序跟签名），并删掉与参数同名的
  `local` / `output`；其余 `local` / `output` 保留。编辑器源码视图里也有「同步参数」。代码删掉的参数会从变量表删掉。
- **参数框**：同步后的 `direction = input` 变量在面板磁贴 / 热键 / 悬浮按钮运行前询问一次，填过的值会记住（见第 6 节）。
  脚本参数同样经这条路径；脚本编辑器没有单独的参数列表，参数在源码里改，变量表只读。运行期按参数名取值，
  变量表同名条目会盖掉签名默认值，值为空串时回落默认值（要显式传空串，参数就不要给默认值）。
- 没同步不拦运行：单元按参数名从变量表取值，变量表里没有该名字、或值是空串时用签名默认值；校验器只出一条 warning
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
  `ActionRunOptions.ScriptEntry` → `RunJob` → `script.action`；入口名由运行时决定，脚本里不用自己判断。
- 挂在**面板磁贴**与**悬浮按钮**的右键菜单（不是全局托盘菜单）；标题里的 `/` 生成子菜单。
- 一个动作只有一个脚本步骤时才有菜单：多个脚本步骤的菜单方法没法确定归属，直接不显示。

## 4. 编辑器

- 动作只含一个 `script.action` 步骤时，中栏默认显示源码视图：检查（只编译）/ 运行（试运行 `Main`）/
  同步参数 / 切回步骤视图；参数与菜单方法只读展示。
- 源码视图的改动随「确定 / 保存」写回步骤；切目标（动作 ↔ 子动作）前也会先写回，不会吞改动。
- `sourceFile` 指了文件时源码视图只读（文件优先），改代码请改文件。
- **独立脚本窗口**（`Views/ScriptAction/ScriptActionWindow`）：「新建脚本动作」（面板 / 分组 / 空白处 /
  面板管理的右键）直接进这个窗口，起始模板可跑（取选区 → 判空提示 → 写进
  `files/data/records.md`，首次写表头）。窗口与内嵌源码视图是同一份 `ActionProgram`，保存同样走源码写回 +
  `ScriptParamsSync`；测试面板分「输出 / 变量变化 / 问题」，问题双击跳行。
  - 起始模板读的是**当前选区**：给前台窗口模拟一次 `Ctrl+C`，读前备份整份剪贴板、读完原样还原。
    备份、清空、注入、读取、还原整段都在 `InputGate` 里。用热键 / 面板磁贴 / 悬浮按钮触发，
    触发中途不要切到别的窗口。外部应用和本产品自己的窗口（速记 / 设置 / 脚本窗口等）走同一条路径：
    在脚本窗口点「运行」时前台是源码编辑器，焦点在编辑器且有选区也能读到；没有选区返回空
    （本产品的 AvalonEdit 编辑器关闭了 `CutCopyWholeLine`，不会把整行当选区）。
  - 只有这一条路径：不再先问 UI Automation 的 `TextPattern`，也不再发 `WM_COPY`（Chromium / Electron /
    UWP / WinUI / 终端不认这条消息）。注入后固定停 50ms 再轮询剪贴板，20ms 一步；
    默认轮询 300ms，按参数 `timeoutMs` 放大（整段最多 5000ms）。
    弹窗 / 切窗 / 输入法候选窗不会让已经取到的文本作废。
  - 起始模板用 `lt.Text.MarkdownCell` 转义单元格（内容带 `|` 或换行不会撑坏表格），写入成功后
    再用 `lt.Ui.Notify` 提示「已记录 N 字到 records.md」：提示是宿主右下角的 4 秒卡片，容易错过，
    所以别把「有没有看到提示」当成写没写成功的判据，看文件。
  - `lt.Files.ActionDataDir()` 写的是**动作自己的** `files/data`：动作还没有 `files/` 时按需建出来
    （`ActionStore.EnsureResourceRootFor`），不是本次运行的临时目录；导出 / 备份 / 复制动作都会带上它。
    `lt.Files.ActionDir` 仍是「只有 `files/` 已存在才非空」。
  - 起始模板写的是**带表头的 Markdown 表格**：第一次写先落 `| 时间 | 内容 |` 与 `| --- | --- |`，
    之后只追加数据行（用 `lt.Files.Exists(file)` 判断），所以 `records.md` 可以直接粘进表格工具。
- 测试面板是白卡 + 下划线页签（`PanelTabControl` / `PanelTabItem`），高度 220；页签右侧是整条工具区：
  **复制**（当前页：输出原文 / 变量表 / 问题表；表格是制表符分隔）、**清空**（红字，只清当前页）、
  **自动滚动**（默认勾上，只在输出页可用）。
- **字号**：代码区默认 Consolas 16，输出与代码区同号，行号栏跟随（AvalonEdit 按字号重算）；
  「设置 ▾ → 字号」列 12 / 13 / 14 / 15 / 16 / 18 / 20，选中项打勾；`Ctrl+滚轮` 在代码区、
  `Ctrl+加号 / 减号` 整窗都能按同一阶梯调整。三处改的是同一个值：`configs/ui.json` 的
  `ScriptEditorFontSize`（0 / 缺省 = 16；读写走 `UiStore`），只影响这扇窗口。
- **输出页**：只读 `TextBox`（无第二层边框，选中 / 复制 / 滚轮都是系统行为）。每条轨迹与运行结束都追加；
  「自动滚动」勾着时只在用户本来就在底部才滚到底——手动上滚翻记录时不会被抢走位置。
  前缀仍是 `✓` / `!` / `■` / `✗`，不做 ANSI 着色。
- **变量变化页**：自绘三列（变量 160 / 原值 `min 120, *` / 新值 `min 160, *`），表头 30、数据行 28，
  表头与单元格同为 10px 水平内边距；不再用 `GridView`（表头在行模板外，会与数据行错位）。
  不开横向滚动：ListView 的横向滚动会让星号列按无限宽测量、跑到表头外面；三列最小总宽 440
  小于窗口 `MinWidth 720`，长值单行省略 + tooltip。
  多行值显示前把换行折成 ` ⏎ `（否则撑高行），tooltip 显示原文。空值沿用
  `SnapshotRow.Display` 的（空）/（空列表）/（空对象），用提示色。空状态分两句：
  「还没运行」（从未跑过）与「本次运行没有变量变化」（跑过但没变化）。单批记录：运行开始清空上一次。
- **问题页**：自绘三列（16 字形 / 72 位置 / 说明）：error 红 `✕`、warning 警告色 `!`，不显示
  `error` / `warning` 英文原文；位置是等宽 `行:列`，说明省略 + tooltip；行高 28，双击跳行不变。
  空状态「没有发现问题」，有诊断时页签标题带数量。
- 未勾选「记录变量变化」时不收集：运行开始会清空本页，结束后停在「还没运行」。

## 5. 界面（WPF / WinForms）

界面有两种做法，**互斥**：脚本自绘窗口要 `permission: normal` + `thread: ui`；宿主窗口（`ui.form` /
`ui.toast` / `ui.xaml`）要 `inherit`。

| 做法 | 模式 | 能用的东西 |
| --- | --- | --- |
| 脚本自己 `new Window()` / `new Form()` | `normal` + `ui` | WPF、P/Invoke、任意 .NET API；`lt.Ui.*` / `lt.Actions.*` / `lt.Window.*` / `lt.Screen.*` 全按 `precondition` 失败 |
| 宿主窗口 `lt.Ui.Form` / `Notify` / `Ask` | `inherit` | 全部 `lt.*` 与单元；不能有界面代码 |

- 自绘窗口开在 `LTools.ScriptHost.exe`（asInvoker）的专用 STA 线程上，装了
  `DispatcherSynchronizationContext`，`await` 回到同一线程；编译时强制补 WPF。
- `normal + ui` 的宿主进程会按需复用（最多 2 个实例，每个只跑一个脚本，空闲 45 秒退出）：
  每次运行仍是新的 STA 线程、结束时关掉遗留窗口并清零脚本静态字段；脚本报错 / 超时 / 取消杀进程树并丢弃实例，
  不把坏状态留给下一次。`inherit` 与其它 `normal` 线程模式不参与复用。
- 自绘模式下只剩纯函数门面：`lt.Vars` / `lt.Log` / `lt.Stop` / `lt.State` / `lt.Cache` /
  `lt.Text.Markdown*` / `lt.Files.TempDir|ActionDir|DataRoot|ActionDataDir` / `lt.Fail`。
  变量是启动时的快照、结束才写回；停止是杀宿主进程（先发 cancel，等 2 秒）。
- `inherit` 下不许有界面：`LTools.exe` 是 `requireAdministrator`，窗口会变成提权窗口，资源管理器拖放与
  UiHost 自动化被 UIPI 挡住。显式写 `inherit` + 界面代码直接 error；没填权限 / 线程时按源码推断成
  `normal + ui`（与运行期同一套规则，不拦）。
- 生命周期：`ShowDialog()` 阻塞到关窗；`Show()` 的非模态窗口在 `Main` 返回后随线程关。工具窗要留到用户
  关窗，就 `ShowDialog()` 或自己跑消息泵，并把 `timeoutMs` 设成 `-1`（默认 60 秒，`normal` 到点杀进程树）。
- `ui.xaml` 不能在脚本里调：`lt.Actions.RunStep("ui.xaml", …)` 按 `precondition` 拒绝。要宿主窗口就
  写 `lt.Ui.Form`；要自绘窗口就用 `normal + ui` 自己建。
- NuGet：`script.csharp` / `script.action` 都没有；要第三方库用 `script.dotnet`（`#:package`，同样能开 WPF）。
  界面窗口位于宿主进程，动作单元与提权能力保留在执行器。

## 6. 有意不做的

- **没有第二套引擎 / 第二套叫法**：脚本里的 API 只有 `lt`（`vars` / `ctx` 已退役，check 会报错并给替换）；
  每个成员落到一个已注册单元键（与动作步骤同一条管线），见 [script.md](script.md)。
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
