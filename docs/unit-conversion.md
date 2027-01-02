# 旧动作离线转换工具

一句话：**运行期只认新格式、不留旧 key 别名；旧动作由用户显式运行的离线一次性工具按映射表转换，先备份、可 dry-run、逐条报告不可转换项。**

## 1. 边界与完成状态

- 本工具**不是运行期兼容**：`LTools.exe` 启动 / 读动作 / 跑动作 / MCP / 导入导出都不查旧 key、
  不写迁移器、不做双轨解析。规则见 [AGENTS.md](../AGENTS.md) §5。
- 只有这个离线工具按映射表读旧格式；转换产物是标准新格式（`unit` + `operation` + 新参数键 / 新输出键）。
- 用户显式运行：不随升级自动执行，不在后台扫描磁盘。
- **当前目标版本 `63-unit`**（41 个例外单元 + 22 个模块单元、共 233 个操作；在 P2 收尾的 58 单元 / 237 操作基础上拆出
  `keyboard` / `mouse` 与 4 个键鼠例外，原 `input` 模块退役），映射表覆盖全部
  **146 个旧单元**（183 个旧清单里 37 个原本就是例外；其中 `input.clickImage` / `input.clickText` 两条与最终单元同名，
  映射保留覆盖、转换按 unchanged 兼容），没有待补批次：
  - P1 25 个：`ltools.note`（8）、`file`（14）、`path`（3）；
  - 批 A 23 个：text（6）、data（9）、state（2）、crypto（2）、web（4）；
  - 批 B 15 个：input（9）、clipboard（6）；
  - 批 C 35 个：browser；
  - 批 D 15 个：window（8，含 `ui.uia`）、app（5）、system（2）；
  - 批 E 19 个：screen（12）、image（7）；
  - 批 F 14 个：`ltools.share`（8）、`ltools.panel`（2）、`ltools.stash`（2）、`ltools.backup`（1）、`ltools.pins`（1）。
- 映射表与 fixtures 是唯一允许保留旧 unit key 字面量的代码/数据位置（另一个是历史 `CHANGELOG.md`）。

## 2. 入口与 CLI 契约

实现在 `tools/unit-conversion/`（`LTools.UnitConversion.csproj`，.NET 10 控制台项目）：通过
`ProjectReference` 复用主程序集的值模型、`ProgramText` / `StepText`、`ActionValidator`、`ConfigBundle` /
`DraftStore` 等纯逻辑，只做离线 JSON / 包读写，不加载 WPF 窗口、不启动执行器、不连接宿主。主
`LTools.csproj` 已排除 `tools\**` 且不引用工具，工具不进入主程序构建与发布包：

```text
LTools.UnitConversion.exe --root <数据根或目录> [--dry-run] [--report <path.json>]
                          [--mapping <mapping.json>] [--include-samples] [--yes]
LTools.UnitConversion.exe --rollback <备份目录> [--report <path.json>]
```

| 选项 | 含义 |
| --- | --- |
| `--root <dir>` | 必填。扫描目标目录（数据根或单个动作 / 包目录）。 |
| `--dry-run` | 只扫描与生成报告，**不写任何文件、不建备份**；退出码仍按报告状态（有不可转换项 = 2）。 |
| `--report <file>` | 报告输出路径，转换默认 `<root>/unit-conversion-report.json`；dry-run 默认只写标准输出，显式给 `--report` 才落盘。 |
| `--mapping <file>` | 覆盖内置嵌入映射表（升级映射或回退到旧映射版本）。 |
| `--include-samples` | 也扫描 `docs/samples/`、`LTools.example.json` 这类仓库样例（默认不碰仓库文件）。 |
| `--yes` | 跳过交互确认（CI / 脚本用）；没有它时转换前打印统计并要求确认。 |
| `--rollback <dir>` | 读取备份目录的 `manifest.json`，校验 SHA-256 / 大小后原样写回；可与 `--report` 合用。 |

退出码：`0` = 全部可转换且已完成（或 dry-run 无未决项）；`1` = 参数 / IO / 映射表错误；
`2` = 存在不可转换项或需人工处理（其余可转换项照常转换并写报告）。

**校验时的数据根**：转换后的 `ActionValidator` 校验会把 `AppPaths` 数据根临时指向 `--root` 对应的目标数据根，
因此外部子动作引用（`sub.run` 含嵌套调用、`ui.xaml` 的 `sub:` 与 `tickAction`）都按目标数据根里的
`subactions/` 解析，而不是工具进程自己的数据根。`--root` 是 `<数据根>/actions/<id>` 单个动作目录时按目录结构
回到父级数据根；普通单个动作 / 包目录不会被误当数据根。子动作定义只读复制到临时目录再交给 `SubActionStore`，
即使目标根里有损坏子动作文件，`--dry-run` 也不会隔离 / 改写目标根任何文件。

### 推荐使用指引

1. 先完整备份数据根（或用设置页「导出备份」）。
2. 对数据根跑 dry-run，先看报告里的 `manual` / `skipped` / `issues`：
   `LTools.UnitConversion.exe --root <数据根> --dry-run --report conversion-report.json`。
3. 确认可转换项与人工清单后真实转换：`LTools.UnitConversion.exe --root <数据根> --yes`。
4. 按报告手工处理 `manual[]` 项（报告只给文件、步骤路径、旧 key、原因与建议的新写法，不打印整份动作）；
   未知第三方单元在 `skipped[]`，原样保留。
5. 用新版 LTools 打开动作核对 / 试运行；确需回退时用报告里的 `backupDir` 执行 `--rollback`。

### 覆盖范围（固定顺序）

1. `actions/<id>/action.json`（正式动作）
2. `subactions/*.json`（公共子动作；动作内 `subActions` 随 action.json 一起）
3. `staging/<id>/program.json`（`draft.json` 是宿主状态不改；revision 由内容重算）+ 重新生成 `ProgramText`
4. `configs/actiongroups.json` 只引用动作 Id、不含动作本体，不转换
5. `.ltact`（单个动作包，根 `action.json` + `subactions/<key>/subaction.json`）/
   `.ltag`（动作组包，`actions/<key>/action.json` + `subactions/<key>/subaction.json`）：解包 → 转其中动作 / 子动作 → 重新打包，
   保留原文件名与包内 manifest / 图标 / 素材
6. `configs/backups/` 下的历史备份**不转**（作为回滚资产保留）；`backups/`、`cache/`、`logs/` 等目录不扫包
7. `docs/samples/`、`LTools.example.json` 仅在 `--include-samples` 时转（仓库内样例随代码一次性提交）

转换整份动作 JSON 后，按新数据重算文本（`ProgramText` / 子动作 `StepText`）并往返校验，再跑
`ActionValidator` / `ValidateSubAction`；有 manual / issue 的文件跳过校验（保留原样待人工），**不直接改 DSL 文本**，
避免两种真相。

## 3. 映射表数据结构

内置映射 `tools/unit-conversion/mapping.json`（`schemaVersion: 1`、`sourceVersion: "183-unit"`、`targetVersion: "63-unit"`），
共 146 项，按旧单元键列出：

```json
{
  "schemaVersion": 1,
  "sourceVersion": "183-unit",
  "targetVersion": "63-unit",
  "units": {
    "ltools.noteRead": {
      "to": { "unit": "ltools.note", "operation": "read" },
      "inputs": ["category", "filter"],
      "outputs": ["text", "snippet", "title", "time", "path", "found", "count", "value"],
      "paramMap": {}, "outputMap": {}, "defaults": {},
      "manual": "", "unconvertible": "",
      "notes": "同名参数直接透传；读速记默认 operation=read"
    },
    "ltools.shareToggle": {
      "to": { "unit": "ltools.share", "operation": "start" },
      "oldOperationParam": "mode",
      "operationMap": { "on": "start", "off": "stop" },
      "oldDefaultOperation": "toggle",
      "inputs": ["mode"],
      "outputs": ["running", "port", "urls", "url"],
      "paramMap": {}, "outputMap": {}, "defaults": {},
      "manual": "", "unconvertible": "",
      "notes": "mode=on/off 分别平铺到 start/stop；变量 / toggle / 省略 mode 进 manual"
    },
    "file.list": {
      "to": { "unit": "file", "operation": "list" },
      "inputs": ["path", "pattern", "include", "recursive", "limit", "workdir", "sort", "descending"],
      "outputs": ["list", "count", "text", "truncated", "folder", "sizes", "times"],
      "paramMap": { "pattern": "glob", "recursive": "subfolders" },
      "outputMap": {}, "defaults": {},
      "manual": "", "unconvertible": "",
      "notes": "list 保留 sort；参数冲突按 pilot 方案改名为 glob/subfolders"
    }
  }
}
```

字段：

- `to.unit` / `to.operation`：目标模块单元与操作键（必须是当前注册表里存在的 `OperationSpec`）。
- `inputs` / `outputs`：旧单元声明快照，供加载时自检 `paramMap` / `outputMap` 源键；不在目标动作里读写。
- `operationMap` / `oldDefaultOperation`：旧单元自带驱动参数时按旧值映射到目标操作（如 `file.explorer` 的
  `show/open` → `explorerShow/explorerOpen`、`file.operation` → 同名文件操作、`file.zip` → `zip/unzip`、
  `path.parts` → `parse/combine`、`ltools.shareToggle` 的 `on/off` → `start/stop`）；缺省旧操作按
  `oldDefaultOperation` 映射。`oldDefaultOperation` 也可以是不在 `operationMap` 里的值（如 `shareToggle` 的旧默认
  `toggle`）：省略旧驱动参数时无法静态映射，该步骤进 `manual[]`。`operation` / 驱动参数是变量或 `${}` 模板时同样进
  `manual[]`。
- `oldOperationParam`：旧单元的驱动参数键名，默认 `operation`；`input.sendKeys` 的驱动参数叫 `action`、
  `ltools.shareToggle` 的驱动参数叫 `mode`。该键必须出现在旧 `inputs` 快照里，且只与 `operationMap` 搭配；
  转换时把旧驱动值映射成目标 `operation` 并消费旧键（不再写进 `in`）。
- `paramMap`：旧参数键 → 新参数键（只写不同的；同名不写）。值可以是字符串（直接改名）或对象
  `{ "key": "newKey", "coerce": "text|number|boolean|list|json" }`。
- `outputMap`：旧输出键 → 新输出键（同上）。**禁止把多个旧输出合并成一个新输出**（如两个布尔 → `flags`）：
  这类写 `unconvertible` 说明，让用户手改或用 `flow.set` 补齐。
- `defaults`：目标操作额外必填而旧单元没有的参数（仅限常量默认值；动态值列不可转换）；可空对象。
- `unconvertible` / `manual`：已知无法自动转换的原因与人工改法；出现即整条进报告的 `manual[]`，可空。
- `notes`：理由与来源文档，不参与转换。

结构约束（映射表加载时自检，失败退出码 1）：`to.unit` 与 `to.operation` 必须存在于当前代码注册表；
`paramMap` / `outputMap` 的源键必须出现在旧单元（映射表自身记录旧 `inputs` / `outputs` 快照）的声明里；
目标键必须存在于目标单元 / 操作的声明里；旧单元键不得同时出现在两条映射里；已经声明 `Operations` 的
旧单元不能再作为 `from`；`oldOperationParam` 必须在旧 inputs 快照内。

## 4. 转换规则

- **整份动作结构**：递归处理 `Program.Steps`、`Then` / `Elif` / `Else`、`Body`、`Branches[].Steps`、
  动作内 `SubActions[]` 与公共子动作；`When` / `Out` / 失败策略 / 延迟 / 重试 / 备注 / 禁用原样保留。
- **步骤**：`unit` 改 `to.unit`；`in.operation` 写目标操作（有 `operationMap` 时按旧字面驱动值选，
  缺省用 `oldDefaultOperation`；驱动值是无法映射的旧默认值 / 变量时进 `manual[]`）；按 `paramMap` 改键（保留原
  `StepArg`，字面量与变量引用都不求值；`coerce` 仅对字面量转 `text/number/boolean/list/json`）；按 `defaults`
  补缺省常量；按 `outputMap` 改 `out` 键；目标声明里不存在的键 / 多对一输出 / 重名参数、重复输出**不静默丢弃**，
  写入 `issues`（`kind=unknown_param` / `duplicate_param` / `duplicate_output` 等，保留原键，等用户确认）。
- **参数冲突与改名**：
  - 批 A：`data.number` 的 `round` → `roundNumber`（`data.calc` 的 `round` 保留），`data.list` 的 `add` → `append`，
    `data.color` → `colorConvert`；`text.process` / `text.encode` / `data.calc` / `data.time` / `data.random` 等按
    `operationMap` + `oldDefaultOperation` 映射。
  - 批 B：`input.mouse` 的 `down/up` → `mouseDown/mouseUp`（缺省 `click`，目标 `mouse`）；`input.sendKeys` 旧
    `action=tap/down/up` → `tap/keyDown/keyUp`（缺省 `tap`，目标 `keyboard`）；`input.cursor` → `mouse#cursor`；
    `input.keyState` → `keyboard#keyState`；`input.waitKey` → `keyboard#waitKey`；`input.clickImage` / `input.clickText`
    与最终例外单元同名（无 `operation`），映射保留覆盖、转换按 unchanged 兼容；`text.clipboard` /
    `clipboard.image` / `clipboard.files` / `clipboard.history` 的 `read/write/list/delete/restore` 分别改成
    `readText/writeText`、`readImage/writeImage`、`readFiles/writeFiles`、`historyList/historyDelete/historyRestore`；
    `input.waitClipboard` → `clipboard#waitChange`，`text.selection` → 例外 `input.readSelection`、`text.send` → 例外
    `input.sendText`（都无 `operation`）。9 条目标直接指向最终单元，不留 `input` 模块中间态。
  - 批 C：browser 35 个旧单元与 `browser` 的 35 个操作同名一一对应，共享参数与输出键保持原名，不设 `operationMap`
    也不改名；`browser.wait` 的 `condition` 是普通参数。
  - 批 D：`window.operate`（`activate/maximize/minimize/restore/resize/center`）与 `window.message`
    （`send/post/close`）平铺到同名窗口操作与 `messageSend/messagePost/messageClose`（缺省 `activate` / `send`）；
    `ui.uia` → `window#uia`（`className` → `class`、`limit` → `maxElements`）；`app.process`
    （`count/exists/list/kill`，缺省 `count`）平铺到 `app` 操作；`app.processList` → `app#list`；`app.log` → `app#log`；
    `system.registry` → `system#registryRead`；`system.playSound` → `system#playSound`。
  - 批 E：screen 12 个旧单元与 `screen` 12 个操作同名对应；`image.transform` 的旧操作
    `crop/resize/rotate/grayscale/flip/convert` 平铺到 `image` 同名操作（缺省 `crop`）；旧 `image.crop`（归一化裁剪，
    参数 `crop`）改名映射到 `image#cropRatio`，其余 `image.compose/print/qrcodeGen/qrcodeRead/info` 归同名操作。
  - 批 F：`ltools.shareStatus` → `ltools.share#status`；`ltools.shareToggle` 的 `mode` 是旧驱动参数：
    字面量 `on` → `start`、`off` → `stop`（消费 `mode` 键），`mode` 省略（旧默认 `toggle`）/ `toggle` / 变量都进
    `manual[]`；`shareSendFiles/SendText/List/Remove/WaitIncoming/Configure` → `ltools.share` 同名操作
    （`side` / `kind` / `page` 等非驱动参数保留原名）；`ltools.panelOpen` → `ltools.panel#open`、
    `ltools.panelClose` → `ltools.panel#close`；`ltools.stashList` → `ltools.stash#list`（`kind` 保留）、
    `ltools.stashRun` → `ltools.stash#run`；`ltools.backupNow` → `ltools.backup#export`；
    `ltools.pinImage` → `ltools.pins#pin`。参数与输出键全部同名透传。
- **重名不变**：目标单元的 `Inputs` / `Outputs` 标签与默认值不拷贝进动作；旧动作只改 `unit` / `in` / `out`
  键，不补默认参数（运行时用新声明默认值）。
- **已转换的步骤跳过**：`unit` 不在映射表且已在当前注册表的步骤 `unchanged`；未知旧 key / 自定义单元
  进 `skipped[]`（不失败、不自动猜）。
- **幂等**：对已转换目录再次运行 = 全部 `unchanged`，不产生第二份备份。
- **禁止运行期别名**：工具不生成任何兼容字段（不留 `oldUnit` / `legacyKey`）；不写 `x-` 元数据。

## 5. 备份与回滚

- 转换开始前（非 dry-run）在 `<root>/backups/unit-conversion/<yyyyMMdd-HHmmss>/` 下备份本次会改的每个文件，
  保留相对路径 + `manifest.json`（原路径、SHA-256、大小、工具版本、映射表哈希、时间）。
- 备份与改写都先写同目录 `.tmp` 再原子替换；逐文件失败立即停止并保持已写文件清单，报告里标 `partial`。
- 回滚：`LTools.UnitConversion.exe --rollback <备份目录>` 校验 manifest 哈希后原样写回；
  用户也可以手动把目录内文件拷回（manifest 就是清单）。
- 备份目录不进完整备份白名单（`docs/storage.md`）；转换完成后由用户在确认新动作可用后自行清理。

## 6. dry-run 报告格式

`--report` 输出的 JSON（紧凑 / 缩进均可读，字段稳定；stdout 与文件同一结构）：

```json
{
  "schemaVersion": 1,
  "mode": "dry-run",
  "toolVersion": "1.0.0",
  "mappingHash": "sha256:…",
  "startedAt": "2027-01-01T00:00:00Z",
  "backupDir": null,
  "scanned": 12,
  "converted": 9,
  "unchanged": 3,
  "manual": [
    {
      "file": "actions/01J…/action.json",
      "path": "steps/2",
      "unit": "ltools.shareToggle",
      "issue": "operation 由变量给出，静态转换无法决定目标操作",
      "suggestion": "手工改为 ltools.share 的固定 operation"
    }
  ],
  "skipped": [
    { "file": "actions/01J…/action.json", "path": "steps/5", "unit": "my.custom", "reason": "unknown_unit" }
  ],
  "issues": [
    { "file": "actions/01J…/action.json", "path": "steps/0/in/oldName", "kind": "unknown_param",
      "message": "目标操作没有参数 oldName" }
  ],
  "files": [
    { "file": "actions/01J…/action.json", "status": "would-convert",
      "steps": [{ "path": "steps/0", "from": "ltools.noteRead", "to": "ltools.note#read" }] }
  ]
}
```

- 计数口径：`scanned` = 扫描到的步骤总数；`converted` = 被改写（dry-run 为 would-convert）的步骤数；
  `unchanged` = 已是新格式或无需改的步骤数；`manual` / `skipped` / `issues` 按条列，同一文件可多条。
  `files[]` 列出每个被扫描文件的状态（`would-convert` / `converted` / `unchanged`）与步骤旧→新映射。
- 每条 `manual` / `issues` 必须带：文件（相对 root）、步骤路径（`steps/N` 或 `subActions/id/steps/N`）、
  旧单元 key、原因、建议的新写法。**不打印整份动作内容**，只给定位与局部片段。
- 报告不含变量值、密钥、动作名称以外的业务文本（动作名称可省，只留文件路径）。

## 7. 不可自动转换项清单（最终）

| 类别 | 例子 | 处理 |
| --- | --- | --- |
| toggle / 变量驱动旧操作 | `ltools.shareToggle` 的 `mode` 是变量 / `${}`、字面量 `toggle`，或省略 `mode`（旧默认 `toggle`） | `manual[]`：手工改成显式 `ltools.share` 的 `start` 或 `stop`；字面量 `on` / `off` 可自动映射 |
| 动态参数名 / 变量驱动 operation | `file.operation`、`data.calc`、`input.sendKeys.action` 等由 `${x}` 或变量给出 | `manual[]`：静态转换无法决定分支 |
| 输出键改名 / 合并 | 旧 `file.info` / `file.exists` 的输出键改名（`isDirectory→isFolder`、`createTime→created`、`isReadOnly→readOnly`、`isHidden→hidden`）；多对一合并 | 可逐键改名用 `outputMap`；禁止多对一，映射级 `manual` / `unconvertible` 兜底 |
| 同键不同义需改名 | `data.list` 的 `add` → `append`；`data.number` 的 `round` → `roundNumber`；`image.crop` 归一化裁剪 → `image#cropRatio`；`input.mouse` 的 `down/up` → `mouseDown/mouseUp`；`input.sendKeys.action` 的 `down/up` → `keyDown/keyUp` | `paramMap` / `operationMap` 明确改名；目标无对应键则 `manual` |
| 多旧单元合并成一个操作但参数不同 | `file.openFile` / `file.explorer` → `file` 的不同操作；`file.list` → `glob/subfolders`；`ui.uia` → `window#uia`（`className` → `class`、`limit` → `maxElements`）；`app.processList` → `app#list` | 映射表逐 old key 精确映射（`paramMap` / `operationMap`），不猜合并 |
| 旧驱动参数平铺到操作 | `window.operate` / `window.message` / `app.process` / `ltools.shareToggle.mode` | `operationMap` + `oldOperationParam` / `oldDefaultOperation`；变量 / 不可映射默认值进 `manual[]` |
| 输出键合并 / 顺序变化 | 旧操作输出多个键，新操作合并为列表 / 对象 | `manual` + 迁移后自检校验器提示 |
| 旧单元改名后不在目标表 | 自定义 / 第三方单元、已退役 key | `skipped[]`（不失败），列原因 |
| 包内动作引用 | `.ltag` 内 `run.start` 引用动作 Id | 只转包内动作内容，Id 不重映射；包名 / 组名原样 |
| 模板 / 预设 / 内置简单动作 | `SimpleKind` 与 `ActionTemplates` 里的 key 由代码同步，不进用户目录转换 | 仓库内一次性改源码，不靠工具 |

## 8. 与测试 / 门禁的关系

- 工具端到端测试在 `tools/unit-conversion/tests/`（独立 .NET 10 控制台工程，不进主程序构建）：
  内置映射表 **146 项**自检、fixture 旧动作（**166 步**；2 个同名 key 按 unchanged、164 步转换）dry-run 报告与零写盘、
  146 项映射（144 个旧键转换 + 2 个同名 key 身份兼容）/ 参数冲突 /
  `oldOperationParam` / `oldDefaultOperation` 不可映射进 manual / outputMap、
  包 / 子动作 / 草稿转换、转换后 `ActionValidator` 无 error 与 `ProgramText` / `StepText` 往返、二次运行幂等、
  备份 manifest 哈希 → rollback 还原、manual / skipped / issue 退出码 2（含 `shareToggle` 变量 / `toggle` / 省略
  `mode` 与 browser 未知参数 issue）、custom mapping 的 `defaults / coerce / manual / unconvertible`、
  多对一输出合并与 `oldOperationParam` 自检拒绝、错误参数退出码 1；`external-subactions` 夹具验证目标数据根的
  `subactions/` 能为 `sub.run`（含嵌套）与 `ui.xaml` 的 `sub:` / `tickAction` 解析、单个动作目录按结构回到
  父级数据根、缺失子动作仍报 `validation_error`，且 dry-run 不改目标根。
  **外部子动作校验修复 + 键鼠拆分映射更新后实测 1436 条断言全绿**；`--include-samples` 扫描 168 步（fixture 166 + 2 个样例步骤）。
  运行方式见 `AGENTS.md` 第 3 节。
- 主程序 `--selftest` 不加载旧格式、不读映射表；`DeclarationSuite` 只守当前注册表的声明与操作完整性，
  `PilotModulesSuite` 守 pilot 31 个操作 + 批 A 5 模块 74 个操作 + 批 B 3 模块 29 个操作 + 4 个键鼠例外 +
  批 C browser 35 个操作 + 批 D window 15 / app 7 / system 2 个操作 + 批 E screen 12 / image 12 个操作 +
  批 F ltools 5 模块 16 个操作（共 233 个操作 / 63 个注册单元，22 个模块单元）的元数据 / 行为等价 / 脱敏与取消链路，
  以及 **防回流**（注册表 / 知识卡 / 操作卡 / probe；旧 `input` 模块也不在注册表）：144 个迁移旧 key 与 3 个改名退役 key
  不在注册表，`input.clickImage` / `input.clickText` 两条旧 key 与最终单元同名并兼容。
- 主程序与冒烟不依赖 `tools/unit-conversion/`；发布物与 `bin/` 输出不含工具；工具测试不进 CI 主流程，按需独立执行。
