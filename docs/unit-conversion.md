# 旧动作离线转换工具（设计）

一句话：**运行期只认新格式、不留旧 key 别名；旧动作由用户显式运行的离线一次性工具按映射表转换，先备份、可 dry-run、逐条报告不可转换项。**

## 1. 边界

- 本工具**不是运行期兼容**：`LTools.exe` 启动 / 读动作 / 跑动作 / MCP / 导入导出都不查旧 key、
  不写迁移器、不做双轨解析。规则见 [AGENTS.md](../AGENTS.md) §5。
- 只有这个离线工具按映射表读旧格式；转换产物是标准新格式（`unit` + `operation` + 新参数键 / 新输出键）。
- 用户显式运行：不随升级自动执行，不在后台扫描磁盘。
- 分批落地：P1 做工具骨架 + 首批模块（`ltools.note` / `file` / `path`）映射与端到端演练；
  P2 补齐 183 → 58 的完整映射（[action-units.md](action-units.md) 的单元清单按模块归并）。

## 2. 入口与 CLI 契约

计划落 `tools/unit-conversion/`（.NET 10 控制台项目，独立于主程序；只链接 `Core/Actions` 的值模型与
`StepText` / `ProgramText` 读写代码，不引用 WPF / 窗口 / 执行器）：

```text
LTools.UnitConversion.exe --root <数据根或目录> [--dry-run] [--report <path.json>]
                          [--mapping <mapping.json>] [--include-samples] [--yes]
```

| 选项 | 含义 |
| --- | --- |
| `--root <dir>` | 必填。扫描目标目录（数据根或单个动作 / 包目录）。 |
| `--dry-run` | 只扫描与生成报告，**不写任何文件、不建备份**；退出码仍按报告状态（有不可转换项 = 2）。 |
| `--report <file>` | 报告输出路径，默认 `<root>/unit-conversion-report.json`（dry-run 时默认只写标准输出）。 |
| `--mapping <file>` | 覆盖内置映射表（升级映射或回退到旧映射版本）。 |
| `--include-samples` | 也扫描 `docs/samples/`、`LTools.example.json` 这类仓库样例（默认不碰仓库文件）。 |
| `--yes` | 跳过交互确认（CI / 脚本用）；没有它时转换前打印统计并要求确认。 |

退出码：`0` = 全部可转换且已完成（或 dry-run 无未决项）；`1` = 参数 / IO / 映射表错误；
`2` = 存在不可转换项或需人工处理（其余可转换项照常转换并写报告）。

### 覆盖范围（固定顺序）

1. `actions/<id>/action.json`（正式动作）
2. `subactions/*.json`（公共子动作；动作内 `subActions` 随 action.json 一起）
3. `staging/<id>/program.json`（或草稿实际落盘文件）+ 草稿文本由程序重新生成
4. `configs/actiongroups.json` 只改引用到的动作包路径，不改动作本体
5. `.ltact`（单个动作包）/ `.ltag`（动作组包）：解包 → 转其中动作 / 子动作 → 重新打包，保留原文件名与包内元数据
6. `configs/backups/` 下的历史备份**不转**（作为回滚资产保留）
7. `docs/samples/`、`LTools.example.json` 仅在 `--include-samples` 时转（仓库内样例随代码一次性提交）

转换整份动作 JSON 后，按新数据重算文本（`ProgramText`）与校验；**不直接改 DSL 文本**，避免两种真相。

## 3. 映射表数据结构

内置映射 `tools/unit-conversion/mapping.json`（带 `schemaVersion` 与 `sourceVersion`），按旧单元键列出：

```json
{
  "schemaVersion": 1,
  "sourceVersion": "183-unit",
  "targetVersion": "58-unit",
  "units": {
    "ltools.noteRead": {
      "to": { "unit": "ltools.note", "operation": "read" },
      "paramMap": {},
      "outputMap": {},
      "notes": "同名参数直接透传；默认 operation 为 read"
    },
    "ltools.shareToggle": {
      "to": { "unit": "ltools.share", "operation": "start" },
      "paramMap": { "port": "port" },
      "outputMap": { "urls": "urls" },
      "manual": "toggle 语义要拆成 start / stop 两步；旧动作按当前状态取反，转换器只改 key + operation=start 并记 warning",
      "notes": "P3"
    },
    "file.info": {
      "to": { "unit": "file", "operation": "info" },
      "paramMap": { "path": "target" },
      "outputMap": {
        "size": "size",
        "exists": "exists",
        "created": "created",
        "modified": "modified",
        "accessed": "accessed"
      },
      "unconvertible": "旧 readonly / hidden 两个布尔合并成 flags 列表需表达式，无法逐键改名",
      "notes": "只自动转换可直接改名的输出；其余进报告 manual[]"
    }
  }
}
```

字段：

- `to.unit` / `to.operation`：目标模块单元与操作键（必须是当前注册表里存在的 `OperationSpec`）。
- `paramMap`：旧参数键 → 新参数键（只写不同的；同名不写）。值可以是字符串（直接改名）或对象
  `{ "key": "newKey", "coerce": "text|number|boolean|list|json" }`。
- `outputMap`：旧输出键 → 新输出键（同上）。**禁止把多个旧输出合并成一个新输出**（如两个布尔 → `flags`）：
  这类写 `unconvertible` 说明，让用户手改或用 `flow.set` 补齐。
- `defaults`：目标操作额外必填而旧单元没有的参数（仅限常量默认值；动态值列不可转换）。
- `unconvertible` / `manual`：已知无法自动转换的原因与人工改法；出现即进报告的 `manual[]`。
- `notes`：理由与来源文档，不参与转换。

结构约束（映射表加载时自检，失败退出码 1）：`to.unit` 与 `to.operation` 必须存在于当前代码注册表；
`paramMap` / `outputMap` 的源键必须出现在旧单元（映射表自身记录旧 `inputs` / `outputs` 快照）的声明里；
目标键必须存在于目标单元 / 操作的声明里；旧单元键不得同时出现在两条映射里；已经声明 `Operations` 的
旧单元不能再作为 `from`。

## 4. 转换规则

- **整份动作结构**：递归处理 `Program.Steps`、`Then` / `Elif` / `Else`、`Body`、`Branches[].Steps`、
  动作内 `SubActions[]` 与公共子动作；`When` / `Out` / 失败策略 / 延迟 / 重试 / 备注 / 禁用原样保留。
- **步骤**：`unit` 改 `to.unit`；`in.operation` 写 `to.operation`；按 `paramMap` 改键（保留原 `StepArg`，
  字面量与变量引用都不求值）；按 `outputMap` 改 `out` 键；删除目标声明里不存在的键时**不静默丢弃**，
  写入 `issues`（`kind=unknown_param`，保留在原键并标 manual，等用户确认）。
- **参数冲突**：同模块合并后的同键不同义（如 `data.calc` 的 `add` 与 `data.list` 的 `add`）不在映射表里
  猜；映射表按旧单元精确到操作，目标键以该操作的 `OperationSpec.Inputs` 为准。若旧参数在目标操作里没有
  对应键且不能改名，进 `manual[]`。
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
  "converted": 0,
  "unchanged": 3,
  "manual": [
    {
      "file": "actions/01J…/action.json",
      "path": "steps/2",
      "unit": "ltools.shareToggle",
      "issue": "toggle 语义需拆成 start / stop",
      "suggestion": "改为 ltools.share operation=start 或 stop"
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
- 每条 `manual` / `issues` 必须带：文件（相对 root）、步骤路径（`steps/N` 或 `subActions/id/steps/N`）、
  旧单元 key、原因、建议的新写法。**不打印整份动作内容**，只给定位与局部片段。
- 报告不含变量值、密钥、动作名称以外的业务文本（动作名称可省，只留文件路径）。

## 7. 不可自动转换项清单（P1 起逐项登记）

| 类别 | 例子 | 处理 |
| --- | --- | --- |
| 布尔合并 / 输出拆分 | 旧 `file.info` 的只读 / 隐藏两个布尔 → `flags` 列表；`file.exists` 并入 `file.info` | `manual` + 建议用 `flow.set` 或 `file` 新操作组合 |
| toggle 语义 | `ltools.shareToggle`（on/off 取反）→ `ltools.share` 只留 `start` / `stop` | `manual`：改成显式 start 或 stop |
| 同键不同义需改名 | `data.calc` / `data.list` 的 `add`；`data.number` / `data.list` / `data.random` 的 `value`；`image.crop` 的 `image` | `paramMap` 明确改名；目标无对应键则 `manual` |
| 多旧单元合并成一个操作但参数不同 | `file.openFile` / `file.explorer` → `file` 的不同操作 | 映射表逐 old key 精确映射，不猜合并 |
| 输出键合并 / 顺序变化 | 旧操作输出多个键，新操作合并为列表 / 对象 | `manual` + 迁移后自检校验器提示 |
| 动态参数名 / 变量驱动 operation | `operation` 由 `${x}` 给出 | `manual`：静态转换无法决定分支 |
| 旧单元改名后不在目标表 | 自定义 / 第三方单元、已退役 key | `skipped`（不失败），列原因 |
| 包内动作引用 | `.ltag` 内 `run.start` 引用动作 Id | 只转包内动作内容，Id 不重映射；包名 / 组名原样 |
| 模板 / 预设 / 内置简单动作 | `SimpleKind` 与 `ActionTemplates` 里的 key 由代码同步，不进用户目录转换 | 仓库内一次性改源码，不靠工具 |

## 8. 与测试 / 门禁的关系

- 工具自身测试（P1）：映射表自检（目标必须存在、键必须合法）、fixture 旧动作 dry-run 报告快照、
  转换后 `ActionValidator` 无 error、二次运行幂等、备份 → 改写 → rollback 哈希一致。
- 主程序 `--selftest` 不加载旧格式、不读映射表；`DeclarationSuite` 只守当前注册表的声明与操作完整性。
- 主程序与冒烟不依赖 `tools/unit-conversion/`；工具构建不进 CI 主流程（P1 单独加一段测试）。
