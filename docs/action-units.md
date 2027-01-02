# 动作单元

一句话：**一个模块一个动作单元、一个 `IStepUnit`、一份 `UnitSpec`；模块内操作放在唯一 `operation` 枚举参数里；声明是唯一来源，UI 不另写一份。**

## 0. 模块单元与 `operation`（新硬规则）

- 一个功能模块 = 一个动作单元（例如文件 / 文本 / 浏览器 / `ltools.note`）。模块内全部操作放在唯一
  `operation` 枚举参数中，由 `UnitSpec.Operations`（`OperationSpec` 声明表）作为唯一来源派生
  `operation` 的 `Options` / `Labels` / `OptionParams` / `Default`；不要再手写第二份 `operation` 输入。
- 每个操作声明：`Key`、中文 `Label`、`Inputs`（该操作专属可见参数）、`Outputs`（单元输出的子集）、
  `Kind`（pure / action）、`RequiresHuman`、`Failures`（含 `unknown`；非人工操作至少含 `precondition`）、
  `Probeable`（只允许 pure / 不等人 / 无子步骤）、`Keywords`、`Description`；可选 `Example` 与条件型人工
  `HumanWhen`（参数值命中即等人）。`UnitSpec.DefaultOperation` 必须显式声明，优先只读 / 安全 / 最常用；
  用户明确指定的默认（`keyboard` 默认 `tap`、`mouse` 默认 `click`）按指定值。
- `UnitSpec.Validate` 注册时强制校验以上完整性；校验器对模块单元的未知 `operation` 按 **error** 拦截，
  输出按当前操作声明的子集校验；可见性、必填、摘要、知识包、probe、人工判定、失败性质都按当前 operation 工作。
- **显式例外保持独立**（不合并成模块单元，共 41 个）：流程与运行原语（`flow.*` / `run.*` / `sub.run`）、
  脚本运行时（`script.*`）、通用 UI 交互原语（`ui.input` / `ui.confirm` / `ui.select` / `ui.selectMany` / `ui.form` /
  `ui.xaml` / `ui.textWindow` / `ui.toast` / `ui.progress`，其中 `ui.select` 与 `ui.selectMany` 不合并）、
  `input.macro`、`input.sendText`、`input.readSelection`、`input.clickImage`、`input.clickText`、`server.http`。
- P1 试点已完成：`ltools.note`（8 个旧单元）、`file`（14 个旧单元并入 19 个操作）、`path`（3 个旧单元）
  合并为 3 个模块单元；P2 批 A 又把 text / data / state / crypto / web 23 个旧单元合并为 5 个模块单元，批 B 把 input 9 个与
  clipboard 6 个共 15 个旧单元合并为 `keyboard`（5 个操作）/ `mouse`（13 个操作）/ `clipboard`（11 个操作）与 4 个例外
  （`input.sendText` / `input.readSelection` / `input.clickImage` / `input.clickText`），批 C 又把 browser 35 个旧单元合并为 `browser`（35 个操作），批 D 把窗口 / 控件 / 程序 / 系统 15 个旧单元合并为 `window`（15 个操作）/ `app`（7 个操作）/ `system`（2 个操作），批 E 把 screen 12 个与 image 7 个旧单元合并为 `screen`（12 个操作）/ `image`（12 个操作），批 F 把共享 8 个、面板 / 暂存区 / 备份 / 贴图 6 个旧单元合并为 `ltools.share`（10 个操作）/ `ltools.panel`（2 个操作）/ `ltools.stash`（2 个操作）/ `ltools.backup`（1 个操作）/ `ltools.pins`（1 个操作）。
  键鼠二次优化把原 `input`（22 个操作）拆成 `keyboard` / `mouse` 与 4 个例外，`input` 模块退役。
  当前注册总数 63（41 个例外 + 22 个模块单元共 233 个操作），其余旧式单元均保持例外口径。
  旧动作迁移走离线一次性转换工具（[unit-conversion.md](unit-conversion.md)），运行期不留旧 key 别名、不保留双轨解析。

## 1. 契约

```csharp
interface IStepUnit { UnitSpec Spec { get; } void Execute(StepContext ctx, StepArgs args); }

UnitSpec
  Key           稳定身份；模块单元用单段模块名（LTools 保留 `ltools.<模块>`），旧式例外保留 `域.名`；
                支持收藏 / 最近使用的 token 为 `unit` 或 `unit#operation`；工具箱默认按分类列模块行
                （独立例外为叶子），点击模块行插默认操作；搜索 / 收藏 / 最近 / 展开仍按操作行
  Name          这一步做什么（短，够工具箱一行放下）
  Category      编辑器分类（见第 3 节）
  Icon          动作单元图标键（工具箱与插入单元右键菜单按 `MenuIcons.GetGlyph` 的 12–14px 字形渲染）
  Description   一句话说明
  Kind          action（有副作用）| pure（取值 / 计算）；声明 Operations 时须与全部操作的 Kind 一致
  Body          none | body（循环体）| thenElse（分支）| branches（并行分支）| group（步骤组）
  Conditioned   是否带条件组（flow.if / flow.while）
  DynamicInputs 参数随数据变化（如「调用子动作」）
  RequiresHuman 整步都要人操作（仅旧式单元；模块单元写到操作的 RequiresHuman / HumanWhen）
  Failures      可能抛出的失败性质（模块单元为全部操作失败性质的并集）
  Operations[]  OperationSpec（模块单元的操作表；单一来源派生 operation 输入）
  DefaultOperation 模块单元的默认操作（显式声明）
  Inputs[]      InputSpec（模块单元自动在首位派生 operation；手写 Inputs 不要再写 operation）
  Outputs[]     OutputSpec（操作级 Outputs 必须是它的子集）
```

`InputSpec`：键、标签、类型、编辑器、必填、默认值、选项、选项可见参数、可见条件、高级参数、取值来源、说明。
`OutputSpec`：键、标签、类型、默认变量名、说明。

- 注册统一在 `Features/Units/BuiltInUnits.RegisterAll` 与 `Core/Actions/FlowUnits`；新增单元只加一行。
- 目录按实现领域分（`Features/Units/Text|Files|Screen|…`），编辑器分类由 `UnitSpec.Category` 决定，两者不必一致。
- 有专属静态规则的单元实现 `IValidatingUnit`（`Core/Actions/IValidatingUnit.cs`）：返回 / 条件循环 /
  键鼠录制数据 / 常驻脚本超时各自在单元里报；没实现的单元完全走通用规则，不受影响。

## 2. 命名与输出

- `Name` 说「做什么」，不说「它是个什么控件」：`ui.input` = 用户输入、`ui.confirm` = 用户确认。
  只改 `Name`，`Key` 永远不动。名字要短到工具箱一行放得下。
- 输出类型 / 说明只来自 `OutputSpec`；变量中文名只在 `ValueKindText.Of`，默认变量名只在 `OutputNaming.Suggest`。
- 「这一步写了哪个变量」只有一个判定：`VariableWrites`（`Step.Out` + 并行分支的 `Out` + 设置变量的 `name` 字面量）。
- 图片在值模型里是 png 文件路径，没有图片类型。

## 3. 分类顺序

`Core/Actions/UnitCategories.Order`（左栏 / 分类导航 / 知识包共用）：

1. 键鼠与输入 → 2. 流程控制 → 3. 运行控制 → 4. 界面交互 → 5. 文本与数据 → 6. 文件与路径 → 7. 屏幕与图片 → 8. 窗口与系统 → 9. 网络与浏览器 → 10. 脚本 → 11. LTools 功能

不在表里的分类排在最后。动作 JSON 不存分类，旧动作不受影响。分类只由 `UnitSpec.Category` + `UnitCategories.Order` 表达；
新分类下没有分类名与模块名同名，`UnitCatalog.ModuleMenuTitle` 的「{模块名}操作」兜底规则保留但当前不触发。

## 4. 单元清单

以 `StepRegistry.Default` 为准（当前 63 个 = 41 例外 + 22 模块；22 个模块单元共 233 个操作）；`--selftest --filter declaration` 守「键唯一 / 形状 / 声明完整 / 11 类归属」，
`ltools_units(query)` 的回执顶部带一行分类计数，规格卡由 `ltools_units(key)` 现取；知识页改完代码后按内容哈希自动重写。

- **键鼠与输入（3 模块 + 5 例外，共 8 个单元）**：
  - `keyboard` 模块（5 个操作，默认 `tap`）：`tap` 短按 / `keyState` 按键状态（只读、可 probe）/
    `keyDown` 按下键 / `keyUp` 抬起键 / `waitKey` 等待按键（操作级 `RequiresHuman=true`，超时返回
    `found=false` 不是失败）。`tap / keyDown / keyUp` 共用 `key` + `mods`（ctrl / shift / alt / win）+ `target`；
    `waitKey` 用 `keys` / `swallow` / `timeoutMs`。
  - `mouse` 模块（13 个操作，默认 `click`）：`click` 单击 / `cursor` 光标位置（只读、可 probe）/ `move` 移动到 /
    `relativeMove` 相对移动 / `doubleClick` 双击 / `rightClick` 右键 / `middleClick` 中键单击 / `wheelUp` 向上滚 /
    `wheelDown` 向下滚 / `mouseDown` 按下鼠标 / `mouseUp` 抬起鼠标 / `drag` 拖动 / `dragTo` 拖动到。
    鼠标操作（除 `cursor`）的 `Op.Inputs` 都显式声明 `target`（实际读取的可选目标窗口）；
    `steps` / `stepMs` 保留 `gradual == true || operation == 'drag' || operation == 'dragTo'` 可见条件。
  - **剪贴板（`clipboard` 模块，默认 `readText`）**：11 个操作——`readText` / `writeText`
    （旧「剪贴板文字」单元的 `read` / `write`，`format` 选 text / html / rtf）、`readImage` / `writeImage`、
    `readFiles` / `writeFiles`（`writeFiles` 的 `list` 必填，可 `cut`）、`historyList` / `historyDelete` /
    `historyRestore`（旧「剪贴板历史」单元的 `list` / `delete` / `restore`，`restore` 按 `index` 写回剪贴板）、
    `clear`（可 `includeHistory`）、`waitChange`（旧「等待剪贴板变化」单元；等待类，超时返回 `changed=false`，
    不是失败；每轮走执行器的等待，按停止热键可中断；pure 但等待类不可 probe）。
    这些旧单元的分类归「键鼠与输入」，旧参数与输出语义等价。
  - 例外单元（不声明 `Operations`，无 `operation` 参数）：`input.sendText` 发送文本（action）、
    `input.readSelection` 读取选中文本（pure；模拟一次 `Ctrl+C` 并还原剪贴板，不可 probe；失败性质含 timeout）、
    `input.clickImage` 点击图片（action；找不到 `notFound`、超时 `timeout`）、`input.clickText` 点击文字
    （action；找不到 `notFound`、超时 `timeout`）、`input.macro` 键鼠回放（原样保留）。
    `input.clickImage` 未显式写 `intervalMs` 时回退 200ms；`input.clickText` 回退 300ms；
    `input.readSelection` 未显式写 `timeoutMs` 时用选区默认超时。
  - **冲突命名**：旧鼠标 / 键盘的 `down` / `up` 分别改为 `mouseDown` / `mouseUp` 与 `keyDown` / `keyUp`；
    旧「模拟按键」的参数 `action` 升为 `operation`，运行期不再保留 `action` 参数；旧 `input` 模块退役，
    旧 key 由离线转换工具直接映射到 `keyboard` / `mouse` / `input.*` 最终单元。
  - 旧「发送文本」与「读取选中文本」分类保留在「键鼠与输入」；`find` / 命中类点击是独立例外，
    不混进 `mouse` 注入类模块。
- **流程控制（15 个例外单元）**：`flow.set` 设置变量、`flow.if` 如果、`flow.group` 步骤组（默认可读分组，子步骤放 `body` 按顺序原样执行；`async=true` 时在子运行里后台执行、外层继续、动作收尾汇合，变量快照不回写）、`flow.repeat` 重复、`flow.forEach` 遍历列表、
  `flow.while` 条件循环、`flow.break` 跳出循环、`flow.continue` 跳到下一次、`flow.stop` 停止、
  `flow.return` 结束子动作、`flow.delay` 等待、`flow.comment` 注释（只在编辑器显示，运行跳过）、`flow.parallel` 并行分支、`flow.lastError` 最近一次错误、
  `flow.lastErrorStep` 上一次失败的步骤
- **运行控制（4 个例外单元）**：`sub.run` 调用子动作、`run.start` 启动动作（不等待）、`run.wait` 等待运行、`run.stop` 停止运行
- **界面交互（9 个例外单元）**：`ui.input` 用户输入、`ui.form` 声明式表单（JSON 字段 / 取消 found=false）、`ui.select` 用户选择（挑一项）、
  `ui.selectMany` 用户多选（候选可预勾、有全选 / 清空；勾 0 项点确定 = 确认空选：`found = true`、`count = 0`；
  取消 / 超时 `found = false`）、`ui.confirm` 用户确认、`ui.toast` 消息提示、
  `ui.progress` 进度窗（同一复用键就地更新百分比，不阻塞后续步骤）、
  `ui.textWindow` 文本编辑器（`language` 决定高亮：`markdown` 可切只读预览（`Ctrl+P` 或底栏「预览」，预览双击只选词）；**可编辑时**所有格式都有 ASCII 自动配对 / 成对退格（受底栏「配对」开关控制）、Enter 缩进与空括号展开、Tab / Shift+Tab 多行缩进、行操作；Markdown 格式额外给工具栏 / 回车续写列表与引用；Ctrl+F 查找替换 / Ctrl+G 跳行 / Ctrl+滚轮缩放（默认字号 16；源码与 Markdown 预览共用同一个字号，记 `ui.json` 的 `TextWindowFontSize`，窗口其它 UI 不缩放）；`json` / `csharp` / `python` 等按语法高亮；图片按当前素材根解析）、`ui.xaml` 用户自定义界面
  （`xaml` 内联或 `xamlFile` 文件，文件优先；事件 `sub:` / `tickAction` 认动作内子动作的 id 与名字；
  组件 / 主题样式 / 官方模板 / 安全边界见 [ui-kit.md](ui-kit.md)）
  （窗口默认进任务栏、不挂 Owner；显式 `ShowInTaskbar="False"` 的窗口最小化会被还原并提示一次，
  否则关掉任务栏按钮后就没法找回来）
- **文本与数据**：
  - `text` 模块（23 个操作，默认 `trim`，除 `translate` 为 action、`unbase64` 可写文件外均为 pure）：
    `trim / upper / lower / length / stats / substring / replace / split / join / contains / indexOf /
    startsWith / endsWith / regex / initials / translate / hash / base64 / unbase64 / url / unurl / html / unhtml`。
    `stats` 统计行 / 非空行 / 词 / 字符（先去首尾空白）；`replace` 可开 `ignoreCase` / `wholeWord`；
    `regex` 的 `replace` 留空 = 只提取（`group` 从 1 数、0 是整段），填了 = 按 `$1` 替换；
    `translate` 读设置 → 连接 → 翻译配置（`target` 跟随设置，多行按行对齐，单次最多 4000 字，超了 precondition）；
    `hash` 算 MD5 / SHA-1 / SHA-256 / SHA-512 / HMAC；`base64 / url / html` 四组编解码；`initials` 取拼音首字母。
  - `data` 模块（43 个操作，全部 pure / 可只读 probe，默认 `now`）：
    `add / subtract / multiply / divide / modulo / power / min / max / abs / round`（计算）、
    `toBase / fromBase / roundNumber / ceil / floor / thousands / percent`（数字换算）、
    `number / text / guid / pick`（随机）、`now / parse / diff`（时间：`now` / `parse` 输出 `text` /
    `timestamp` / `date` / `clock` 及单独的 `year` / `month` / `day` / `hour` / `minute` / `second`，24 小时制，
    `diff` 只输出 `diffMs` / `diff`）、`colorConvert`（同色换算 hex / RGB / HSL / alpha，不改颜色本身）、
    `json`（按 `a.b[0]` 路径取值，不存在 `found=false`）、`jsonEncode`、`dict`（构造对象）、
    `count / sum / avg / get / join / split / indexOf / contains / sort / unique / reverse / append / removeAt /
    group / chunk`（列表：`group` 按 `key` 分组、`chunk` 每 `size` 项一块，结果都在 `lists`）。
    **冲突命名**：计算 `round` 保留原名，数字格式化的四舍五入改名 `roundNumber`；列表 `add` 改名 `append`
    （计算仍用 `add`）；颜色换算叫 `colorConvert`。`a` / `color` / `pattern` 等按操作可见，`data` 的 `value` /
    `text` 由 `IValidatingUnit` 按操作补必填校验。
  - `state` 模块（2 个操作，默认 `get`，均存 `state/values.json` 且保留类型）：`set`（action）、`get`（pure / 可 probe）。
  - `crypto` 模块（2 个操作，默认 `encrypt`，均 pure / 可 probe）：`encrypt` / `decrypt`（AES / DES / RSA；
    `iv` 用 `VisibleWhen` 只在 aes / des 显示，RSA 密钥填 PEM）。
- **文件与路径（2 个模块）**：
  - `file` 模块（默认 `read`）：19 个操作——
    `open` 用默认程序打开文件、`explorerShow` 定位文件 / `explorerOpen` 打开文件夹 / `explorerPath` 资源管理器路径、
    `read`、`write`、`list`（`glob` 通配、`subfolders` 递归、`include`、`sort` 按名称 / 大小 / 修改时间 + `descending`，
    带 `sizes` / `times`）、`search`（字面内容搜索，保留 `pattern` / `glob` / `ignoreCase` / `maxResults` / `recursive`，
    二进制与读不了的文件计入 `skipped`）、`hash`、`select`（文件 / 文件夹选择框，`kind` 是非驱动参数；
    **RequiresHuman**）、`selection`（选中项，`sortBy` 默认 `none`）、`info`（合并旧路径详情与路径信息两份口径：
    `exists / isFile / isFolder / size / created / modified / accessed / readOnly / hidden / isSystem / fileCount /
    totalSize / lnkTarget`，不存在 `exists=false` 不报错）、`copy` / `move` / `delete` / `mkdir` / `rename`、
    `zip` / `unzip`。`explorerPath` / `read` / `list` / `hash` / `info` 可只读 probe；
    旧的文件 / 路径 / 速记单元已退役，不再注册（首批映射见 [unit-conversion.md](unit-conversion.md)）。
  - `path` 模块（默认 `parse`）：4 个操作，全部可只读 probe——
    `parse` 拆解路径、`combine` 拼接路径、`folder` 系统文件夹、`tempPath` 临时文件路径。
  - **路径参数**：绝对路径正斜杠 / 反斜杠都行（`AppPaths.NormalizePath` 统一成 Windows 形式，并展开 `%环境变量%`）。
    `file` 的 `select` 操作的「起始位置」既可以是文件夹，也可以是完整目标文件；填文件时自动拆成父目录 + 预填文件名。
- **屏幕与图片（2 个模块）**：
  - `screen` 模块（默认 `info`，全部操作 `pure`）：`capture` 截图、`captureWindow` 截取窗口
    （PrintWindow，被遮挡也能截）、`info` 显示器（边界 / 工作区 / DPI）、`ocr` 文字识别、`table` 表格识别、
    `findImage` 找图、`findText` 找文字、`findColor` 区域找色（`tolerance` + `step`；找不到颜色这一步失败，
    不是 `found=false`）、`pickPoint` 屏幕取点、`pickColor` 屏幕取色（弹遮罩让人点一下，取 `#RRGGBB`
    与物理坐标；取消 found=false，与取点同口径）、`pixel` 取像素颜色、`waitChange` 等待区域变化
  - `image` 模块（默认 `info`）：`crop` 像素裁剪、`resize` 缩放、`rotate` 旋转、`grayscale` 灰度、
    `flip` 翻转、`convert` 转格式、`cropRatio` 按归一化矩形裁剪（`crop` 的旧「按比例裁剪」语义改名而来）、
    `compose` 拼图、`print` 打印图片、`qrcodeGen` 生成二维码、`qrcodeRead` 识别二维码、`info` 图片信息
    （从原文件类单元迁入；`crop` 命名冲突按此表处理）
- **窗口与系统**（3 个模块，共 24 个操作）：
  - `window` 模块（15 个操作，默认 `find` 只读安全）：只读 `find` 查找窗口 / `list` 窗口列表
    （z 序：句柄 / 标题 / 进程名 / 类名 / 矩形，三个过滤条件取交集 + 含隐藏窗口 + 条数，与 MCP 的
    `ltools_windows_list` 共用一份枚举）/ `wait` 等待窗口（出现 / 消失 / 成为前台 / 最小化 / 恢复；
    定位条件 = 标题包含 + 进程名 + 类名（AND），默认只找可见窗口，可勾「包含隐藏窗口」；超时 `done=false`
    不是失败）/ `foreground` 前台窗口；操作 `activate` / `maximize` / `minimize` / `restore` / `resize` / `center`
    （旧窗口操作按操作平铺，调整大小四个参数都可选，没填的保持当前值）；`style` 窗口样式（置顶 / 透明度 /
    鼠标穿透，各项留空即不动，输出读回的 `WS_EX_TOPMOST` / alpha / `WS_EX_TRANSPARENT`；别的进程的窗口被系统拒绝时报
    precondition）；`messageSend` / `messagePost` / `messageClose`（旧消息操作平铺，默认消息 0x0010 = WM_CLOSE；
    send 带超时 1000ms，超时按 timeout 失败）；`uia` 控件操作（旧「控件操作」单元；按名称 / AutomationId 找控件并
    点击 / 读值 / 设值，旧 `action` 值保留为辅助枚举参数，`value` 用 `VisibleWhen` 只在 `setValue` 显示，
    `className` 统一为 `class`、`limit` 改名 `maxElements`；窗口可按标题 / 进程名 / 类名定位，给了进程名却
    没命中直接按「未找到」失败，不退回前台；定位条件可用「▾ 来源 → 选控件…」点选）。
  - `app` 模块（7 个操作，默认 `list` 只读安全）：`launch` 启动程序（「程序」可从「选择应用/程序…」挑开始菜单 /
    商店应用；规范目标 = exe 绝对路径或 `shell:AppsFolder\AUMID`，任意 `shell:` 目标如 `shell:RecycleBinFolder`
    执行时交给 explorer；不接受裸 AUMID）、`runCommand` 运行命令、
    `log` 输出日志（旧「输出日志」单元从文本与数据迁入；写 `logs/action-日期.log`，同时进运行日志）、
    `count` 进程数量 / `exists` 进程是否存在 / `kill` 结束进程（按名字或 `pid` 精确操作，`kill` 等进程真的退出）、
    `list` 进程列表（`name` / `pid` 精确匹配时输出 `count / found / pids / value` 并同样生成 `list`；
    都留空按 `filter` 与 `sort` 枚举本机进程，带内存 / 路径 / 标题 / 启动时间 / 线程 / 句柄，支持条数）。
  - `system` 模块（2 个操作，默认 `registryRead` 只读安全）：`registryRead` 读注册表（HKCU / HKLM / HKCR 只读
    读一个值，统一成文本；值与键不存在都是 notFound，不写注册表）、`playSound` 播放声音（旧「播放声音」单元
    从界面迁入；系统提示音 / .wav，异步不阻塞）。
- **网络与浏览器（2 个模块 + 1 例外，共 3 个单元）**：
  - `web` 模块（默认 `html`）：`open` 用浏览器打开网址、`request` HTTP 请求（`cookies` 直接给 Cookie 串，
    响应的 `Set-Cookie` 收进 `setCookies`）、`download` 下载文件、`html` HTML 提取（XPath）；`html` 可只读 probe，`request` / `download` 默认超时 30000 / 60000 ms。
  - `server.http` 本机 HTTP 服务（路由到动作内子动作，默认 loopback + 口令）
  - `browser` 模块（默认 `status`）：35 个操作——
    `status` 已连接的扩展、`attach` 连接浏览器、`open` 打开网页、`newWindow` 新建窗口、
    `close` 断开浏览器、`closeTab` 关闭标签页、`listTabs` / `activateTab` / `reload` / `back` 标签页、
    `click` 点击、`type` 填写、`press` 按键、`hover` 悬停、`select` 下拉、`check` 勾选、`focus` 聚焦、`scroll` 滚动、
    `upload` 上传、`download` 下载、`wait` 等待状态（超时 `done=false`）、`waitResponse` 等响应（超时 `timeout`）、
    `getText` / `getValue` / `getAttribute` / `getCount` / `getHtml` 取值、
    `script` 执行脚本、`screenshot` 截图、`pick` 拾取（RequiresHuman）、
    `getCookies` / `setCookie` / `deleteCookies` Cookie、`extractList` 列表提取、`fillForm` 批量表单。
    公共参数（`session` / `tab` / `locator` / `timeoutMs` 等）统一；`timeoutMs` 默认 `0` 按操作回落旧默认值；
    `wait` 的 `condition` 为非驱动条件参数（`locator` / `value` 用 `VisibleWhen` 按条件收起），
    `url` / `locator` / `value` 的必填按操作由 `IValidatingUnit` 校验（见 [browser.md](browser.md)）
- **脚本**：`script.ahk`、`script.csharp`、`script.assembly`（C# 类库 → DLL）、
  `script.dotnet`、`script.python`、`script.powershell`（前五个都有 `code` 内联与 `codeFile` 文件两个入口，文件优先；
  `script.powershell` 另有 `version` 选 PowerShell 版本：`auto` 默认优先 pwsh 7 其次 5.1，也可固定 `pwsh7` / `pwsh5`，
  选了缺失版本按 precondition 报错）；
  `script.dotnet` 的文件参数叫 `file`）；
  `script.action` 是「整个动作就是源码」的形态（`Main` 参数 = 动作参数、`return` = 结果、`[ActionMenu]` = 动作右键菜单，
  见 [script-actions.md](script-actions.md)）
  （C# 的 vars / ctx / 返回类型 / 引用 / 普通权限宿主见 [script.md](script.md)）
- **LTools 功能**：LTools 自身的能力做成步骤——速记模块 `ltools.note`（默认 `read`；8 个操作：
  `read` 读最近 / `list` 列出 / `get` 按标题或路径精确读 / `write` 新建或 `mode=append` 追加 / `move` 改标题换分类 /
  `replace` 整篇换正文 / `delete` 硬删 / `open` 打开速记窗口；`get/move/replace/delete` 的 `target` 必填，
  `open/write` 可选）；局域网共享模块 `ltools.share`（默认 `status`；10 个操作：`status` 只读且令牌脱敏 /
  `start` / `stop` / `sendFiles` / `sendText` / `list`（`side` 普通参数）/ `remove` / `waitIncoming` 超时 `done=false` /
  `configure` / `cancelTransfer` 取消或清理一项传输）；面板模块 `ltools.panel`（默认 `open`：`open` 带 `page` /
  `close`）；暂存区模块 `ltools.stash`（默认 `list`：`list` 按 `kind` 列草稿 / `run` 内联运行草稿）；备份模块
  `ltools.backup`（默认 `export` 导出 `.ltbak`）；贴图模块 `ltools.pins`（默认 `pin` 把一张图片贴到屏幕上，
  窗口在宿主建；输出窗口的实际屏幕矩形）。
  速记窗口 / 写者与共享服务都在宿主，跨进程的单元走链路（见 [quicknote.md](quicknote.md)、[share.md](share.md)、
  [panel.md](panel.md)、[storage.md](storage.md)）

  `script.python` 会自动把 `ltools` helper 追加到 `PYTHONPATH`（不覆盖已有路径），变量不必手拼 JSON：

  ```python
  from ltools import vars as v

  name = v.get("名字", "")
  v.set("结果", {"文本": name, "数字": 42, "列表": [1, 2]})
  v.flush()   # 显式落盘；正常退出 atexit 也会 flush
  ```

  `v.list()` 返回变量名，`v.items()` 返回当前变量副本；`v.flush()` 是 best-effort，
  写临时文件后原子替换 `out.json`。步骤超时 / 停止时 `ScriptHost` 会先尝试收回已 flush 的变量。
  Quicker 迁移：`quicker.context.SetVarValue("名", 值)` → `v.set("名", 值)`。
  第一版仍只接受 `code` 正文；已有 `.py` 文件用「运行命令」跑（可随动作备份 / 单独维护）。

**没有通用 JavaScript 单元。** 网页内 JS 用 `browser` 的 script 操作，通用逻辑用 `script.csharp` / `script.dotnet`；
不引入 ClearScript / V8（几十 MB 原生依赖）、Jint（生态与性能有限）或外部 Node（依赖用户安装），
除非出现具体的高频需求再单独立项。

P1 试点已把文件打开类并入 `file` 模块：`open` / `explorerShow` / `explorerOpen`。P2 批 A 已把文本 / 数据 /
状态 / 加解密 / 网络旧单元并入 `text` / `data` / `state` / `crypto` / `web` 模块（不再为单个操作新建单元）。

## 5. 取值器

`Features/Flow/*Probe` 是「取一个值」的实现（截图、找图、找字、OCR、窗口、进程、剪贴板、选中文字…），
动作单元与参数表单共用。新增取值方式时：

- 取值实现放 `Features/Flow`，抛 `FlowException` / `FlowAbortException`；
- 单元侧经 `ProbeContext.Evaluate` 翻译成引擎认识的异常（否则停止热键会被记成失败并进重试）；
- 区域语义共用 `ScreenRegion`，鼠标注入共用 `Features/MouseOps`，模板匹配共用 `ImageProbe`，文字定位共用 `TextLocator`。

## 6. 需要人操作

模块单元按操作声明：`OperationSpec.RequiresHuman = true` 表示该操作**整步**停下来等人；条件型人工操作写在
`OperationSpec.HumanWhen`（参数键 → 触发等人的值，缺省取参数 Default；变量判不了按会等）。旧式单元继续用
`UnitSpec.RequiresHuman`：`browser` 的 `pick` 操作 / `file` 的 `select` 操作 / `ui.input` / `ui.confirm` / `ui.select` /
`ui.selectMany` / `ui.form` / `screen#pickPoint` / `screen#pickColor` 仍按原声明；`keyboard` 的 `waitKey` 是操作级
`RequiresHuman = true`（默认一直等用户按键，判定层同样算）；4 个键鼠例外与其余例外一样不等人。MCP 的 `ltools_staging_run` 在开跑前扫一遍要执行的步骤，
命中就返回 `needs_human`，不替用户等（否则 agent 会卡到超时）；写作面 `create` / `write` / `check` 先用 `needsHuman` 提示。

旧式单元的条件型步骤继续由 `Core/Ai/HumanSteps` 按字面量判定：

- `ui.textWindow`：`read` 会等用户点确定；`show` 只有勾了 `wait` 才等；`close` 不等；
- `ui.xaml`：`wait`（默认）等关窗，`show` / `close` 不等；
- `screen#capture`：`interactive`（默认，空也算）等用户框选，其它模式不等。

`mode` / `wait` / `operation` 是变量拼出来的判不了，按「会等」保守处理（模块单元只要有任一操作会等人就按会等）。
脚本里的调用也扫（`Core/Ai/ScriptHumanSteps`）：`lt.Ui.Ask` / `lt.Ui.Form` 这类门面调用按映射到的单元判，
`lt.Actions.RunStep("单元键", …)` 认字面量键与字面量参数；包了一层辅助方法、`CallSub` / `Call` 跨动作、
非字面量键扫不到，按漏报处理。索引行带 `需要人操作` 的判定用单元级 `AnyRequiresHuman`；`ltools_units(key)`
的单元卡返回 `requiresHuman`，`ltools_units(key, operation=…)` 的操作卡返回该操作的 `requiresHuman` /
`conditionalHuman`。

## 7. 新增 / 扩展单元清单

1. **先判断是不是新模块**：属于已有模块（文件 / 文本 / 浏览器 / 速记 / 共享…）就只加一个 `operation`，
   不新建 `IStepUnit`；只有新能力模块才在 `Features/Units/<领域>/` 新建一个文件并在
   `BuiltInUnits.RegisterAll` 注册一行。流程 / 脚本 / UI 交互原语 / `input.macro` / `input.sendText` / `input.readSelection` /
   `input.clickImage` / `input.clickText` / `server.http` 属于例外，可独立成单元。
2. 写 `UnitSpec`：`Key`（模块用单段名，LTools 用 `ltools.<模块>`）、`Name`、`Category`、`Icon`、`Description`、
   `Kind`（与 Operations 一致）；模块单元写 `Operations` 与 `DefaultOperation`，**不要**再手写 `operation` 输入，
   它的 `Options` / `Labels` / `OptionParams` / `Default` 由 `OperationSpec` 表自动派生。旧式例外单元才写单元级
   `Inputs` / `Outputs` / `Kind` / `RequiresHuman`。
3. 模块单元的每个 `OperationSpec` 写全：`Key`（英文小写开头）、中文 `Label`、`Description`、`Inputs`（专属可见参数）、
   `Outputs`（单元输出的子集）、`Kind`、`RequiresHuman`、`Failures`（至少 `unknown` + `precondition`，带 `timeoutMs` 加 `timeout`）、
   `Probeable`（仅 pure / 不等人 / 无子步骤）、`Keywords`；可选 `Example` / `HumanWhen`。`DefaultOperation` 显式声明，
   **优先只读 / 安全 / 最常用**（用户指定时按指定值，如 `keyboard` 的 `tap`、`mouse` 的 `click`），不按数组第一项猜。
4. 输出写在 `Outputs`，并在 `Execute` 里每个操作分支都写掉（引擎只清零值，不替你补）；操作级 `Outputs` 用于校验 /
   知识包 / 编辑器提示，别让声明和实现漂移。
5. 可选参数给 `Default`，读取时用安全取数（空文本不能直接 `args.Number`）。
6. 需要「一直等」就给 `untilFound` / `timeoutMs`，走 `Timeouts.FromArgs`；循环 / 轮询走 `ctx.Wait` / `ctx.EnterIteration`。
7. 需要新图标：动作单元 `UnitSpec.Icon` 经 `MenuIcons.GetGlyph` 取字形（先查命令词表与 `IconCatalog` 的 60 个动作图标键，再查 `IconCatalog` 的单元专用键；未收录键回退 app），字形字体为 `IconCatalog.GlyphFont`（Win11 优先 Segoe Fluent Icons，缺失回退 Segoe MDL2 Assets）；动作自身的图标取值为 `IconCatalog` 的 60 个内置语义键（`Themes/ActionIcons.xaml` 的 Bold / `Themes/ActionIconsRegular.xaml` 的 Regular Phosphor 矢量，`ActionIconView` 按 `Weight` 渲染）、`custom:<sha16>` 自定义图标（`IconStore` 规范化 PNG）或目标类简单动作专用的 `"target"`。新增 / 改名内置键须同步 `IconCatalog`、`tools/generate-action-icons.ps1` 与 `ActionIconSuite`；自定义图标由选择器上传，不走 `IconCatalog`。
8. 跑 `--selftest --filter declaration`、`--filter operations` 与 `--filter contract`；必要时在 `ContractSuite` 补「枚举值能被派发」。
9. 知识页由 `KnowledgePack` 按内容哈希自动重写，不用手改；分类计数、规格卡与操作卡由 `ltools_units`
   现算（`ltools_units(key, operation=…)` 取某操作）；`unit#operation` 收藏 / 最近使用 token 由 `UnitCatalog` 统一。
10. 旧动作迁移：运行期不保留旧 key 别名；按模块映射走离线转换工具（[unit-conversion.md](unit-conversion.md)）。
    P1 已落地 `ltools.note` / `file` / `path` 25 个旧单元的映射；P2 批 A 补齐 text / data / state / crypto / web 23 个旧单元的映射；
    P2 批 B 补齐 input / clipboard 15 个旧单元的映射（共 63 个），含鼠标与键盘旧单元的冲突改名；键鼠拆分后这 9 个
    旧 key（`input.mouse` / `input.sendKeys` / `input.cursor` / `input.keyState` / `input.waitKey` / `input.clickImage` /
    `input.clickText` / `text.selection` / `text.send`）直接指向最终单元 `keyboard` / `mouse` / `input.sendText` /
    `input.readSelection` / `input.clickImage` / `input.clickText`，映射仍为 146 条，`targetVersion` 为 `63-unit`；
    其中 `input.clickImage` / `input.clickText` 与最终单元同名（identity，转换按 unchanged 兼容）；
    P2 批 C 补齐 browser 35 个旧单元（共 98 个）；P2 批 D 补齐窗口 / 控件 / 程序 / 系统 15 个旧单元（共 113 个）；
    P2 批 E 补齐 screen 12 个与 image 7 个旧单元（共 132 个），旧归一化裁剪单元改名映射到 `image#cropRatio`（像素裁剪保留 `crop`）；
    P2 批 F 补齐共享 8 个、面板 / 暂存区 / 备份 / 贴图 6 个旧单元（共 146 个），`shareToggle` 的 `mode=on/off`
    字面量分别映射到 `ltools.share#start` / `stop`，变量、`toggle` 或省略 `mode` 进报告 `manual[]`。
    P2 映射与 fixtures 已收尾；运行期仍只认新格式。
