# 技能：从 0 写一个动作

> 目标：用最少往返写出一份 `check.runnable = true` 的草稿，并让用户能看懂、能改。

## 开工前弄清（缺了再问，不要一次问一堆）

1. 触发方式与目标程序（窗口 / 网页 / 文件）。
2. 输入是什么、输出给谁看。
3. 有没有不可逆步骤（提交 / 删除 / 发送 / 付款），是否只对副本操作。

## 开工顺序

1. `ltools_guide(task)` 拿路线（≤2 条）；参数与示例用 `ltools_units(key)` 规格卡。
2. 卡里没有的参数：`ltools_units(query)` 找键 → `ltools_units(key)` 规格卡（参数 / 输出 / 坑 / 示例）。
3. 需要真实取值（窗口 / 控件 / 屏幕 / 文件 / 接口）时用只读工具探一次，不要猜。
4. `staging_create(title, description, text=…, check=true)` 一次建草稿 + 写初稿 + 校验（推荐）；
   或先建空草稿再 `staging_write(text=…)`；只改一两处用 `staging_edit(edits)`。
5. `staging_check`（默认 compact，要 `usedSpecs` 传 `detail=true`）→ 修 error →
   需要时 `staging_run(wait:true)` → `staging_save`。

## 一行一步

步骤直接写文本，一行一步，缩进表示子步骤：

```text
text.clipboard operation="read" -> text=raw
text.process operation="trim" text=${raw} -> text=clean
flow.if left=${clean} op="isEmpty"
  flow.stop
```

- 参数文本写 JSON 字符串（`"a\nb"`），数字 / `true` / `false` 裸写，`${变量}` 是变量引用。
- 行尾属性：`@note="…"` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryOn=notFound,timeout`。
- 变量写进整份动作文本的 `[variables]` 节：

```text
[action] name="剪贴板去空格"
[variables]
var raw: text = ""
[steps]
text.clipboard operation="read" -> text=raw
```

- `staging_read` 读回整份动作文本；写回再 check、再 read，应一字不差。

## 结构要点

- `variables` 先声明：`input` 让人运行时填，`local` 中间值，`output` 只在子动作里有意义。
- 参数只有一种写法：`键=JSON 字面量`（文本带引号，数字 / 布尔裸写）。整串只有一个 `${名}` 表示取变量本身，列表 / 对象不会被压成文本。
- 有条件 / 循环就写 `flow.if` / `flow.forEach` / `flow.while`；条件在步骤行（`left=` / `op=` / `right=`），见 `fields/conditions`。
- 取值单元（`kind=pure`）也要单独一步，结果用 `out` 写进变量；参数里不能内联动作单元。
- 两张「等待」别混：步骤 `delayMs`、单元 `timeoutMs`、`flow.delay.ms`。
- 形态判据见 `rules` 的 `shape` 小节（`write` / `edit` 回执也挂这份），本技能不另列。

## 脚本写法

`script.action` 用于整段逻辑（含返回值、动作菜单）；单步补代码用 `script.csharp`；需要解释器或第三方库时用 `script.python` / `powershell` / `ahk` / `dotnet`，见 `skills/scripts`。

`[action] resident=true` 是开关，不是第四种写法：要一直活着（监控 / 服务 / 事件循环）才开，且用户明确要求；
常驻 + 脚本时脚本 `timeoutMs = -1`。详见 `skills/script-action`。

脚本放草稿 `files/`，动作里用 `app.runCommand`（`workdir: "files"`）；短脚本用 `script.*`。

## 自检清单

- 每个 `in` 的键都在 `ltools_units(key).inputs` 里；写死的选项值在 `options` 里。
- 每个 `out` 的键都在 `outputs` 里，且变量已声明（否则 `check` 给 warning）。
- `${变量}` 都已声明；图片 / 文件在 `files/` 里。
- 等待类单元的超时不报错，要当失败就用 `flow.if` 判 `done` / `found`。
- 不可逆步骤放在最后，并支持 `stopBeforePath` 分步跑。

## 交付

告诉用户草稿标题，请他去面板左栏的暂存区采纳。不要问「要不要采纳」，也不要声称已经采纳。
