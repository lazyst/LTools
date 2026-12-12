# 从零写动作

> 读法：整篇 ≤3,400 字符；读完就写，不要顺着链接再读。
> 适用：新建动作、组合流程、变量与子动作 ｜ 不适用：改已有动作 → `skills/edit`；整段 C# → `skills/script`。

## 何时用 / 不用

- 用：用户要一个新动作；步骤以动作单元为主；需要逐步查看、单步重试或调整顺序。
- 用：要弹界面、要组合 3 个以上单元、要把一段流程做成子动作复用。
- 不用：只有一段文本 / 表格 / JSON 处理，直接 `script.action`，见 `skills/script`。
- 不用：要用 Python / PS / AHK / dotnet，先看 `skills/runtimes`。

## 形态 {#shape}

- 默认 `steps`：`[action]` + `[variables]` + `[steps]`，一行一步。
- `script`：整个动作是一段 C#，用 `create(shape="script", text=脚本体)`。
- 用户指定形态时按用户；缺目标、路径、账号、不可逆确认时再问。
- 组合步骤用于要在步骤树里看、要单步重试、要弹界面，或只用 1–2 个单元。

## 开工

1. `guide(task)` 拿路线与 `read`；`read.when` 不成立就直接写。
2. 单元不确定才 `units(query)` 找键，再 `units(key)` 读参数与示例。
3. 变量先声明：`direction=input` 让用户运行时填，`local` 中间值，`output` 只在子动作里用。
4. `staging_create(title, text=整份动作, check=true)` 一次建草稿、写入、校验。
5. error 清零后 `save`；用户要求或静态判不了才 `run`。

## 写入参数 {#params}

- 参数写在这一步：`unit 键=JSON 字面量`；文本带引号，数字 / `true` / `false` 裸写。
- 可见参数省略即取默认值；隐藏参数照原样保留，不要省。
- 键以 `units(key).inputs` 为准，不发明；未知参数是 error，按 `fix.edits` 删。
- 整串只有一个 `${名}` 时取变量本身；夹在文本里才拼成字符串。
- `Raw` 参数不解析 `${…}`：`script.*` / `browser.script` 的 `code`，`ui.xaml` 的 `xaml` / `data`。

## 写法

```text
[action] name="剪贴板去空格" description="读出剪贴板，去掉首尾空白再写回"
[variables]
var raw: text = ""
var clean: text = ""
[steps]
text.clipboard operation="read" -> text=raw
text.process operation="trim" text=${raw} -> text=clean
text.clipboard operation="write" text=${clean}
```

- 条件写在步骤行：`flow.if left=${clean} op="isEmpty"`；子步骤缩进两格。
- 行尾属性：`@note="…"` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryOn=notFound,timeout`。
- `->` 的输出变量在这一步前清成零值；参数在清空前求值，`${同名变量}` 可读旧值。
- 子动作写成 `[sub 名字]` 节，跟自己的 `[variables]` / `[steps]`；`flow.return` 结束。
- 常驻用 `[action] resident=true`；不是第四种写法，只有监控 / 服务 / 事件循环才开。

## 坑与修法 {#fix}

- 未知单元：按 `fix.edits` 原样 `staging_edit`，不整篇重写。
- 未知参数：同上；不要为了绕过校验改键名。
- 枚举值不在选项里：以 `units(key).options` 为准，不写自造值。
- 缺必填：补参数，不把必填改成默认值。
- 语义错误没有 `fix`：按 `hint` 改那一行，不整篇重写。

## 试跑 {#run}

- `staging_run(wait=true)` 一次拿终态、`outputs` 与 `traceTotal`；跑通即停。
- 不可逆步骤放最后，先用 `stopBeforePath` 跑到它之前。
- 需要人操作的步骤（拾取 / 选文件 / 确认）留给用户，真跑返回 `needs_human`。

## 可直接写的单元

常用键直接写，不查卡：`text.clipboard` `text.process` `text.regex` `data.json` `data.jsonEncode` `data.list` `data.calc` `data.number` `flow.if` `flow.forEach` `flow.while` `flow.set` `flow.delay` `ui.toast` `ui.textWindow` `window.wait` `window.operate` `ui.uia` `screen.capture` `screen.ocr` `screen.findText` `input.mouse` `file.read` `file.write` `file.list` `app.launch` `app.runCommand`。
参数或输出不确定才 `units(key)`；一张卡只回答一步。

## 最小改动 {#minimal}

- 新建后改一两处用 `staging_edit(edits)`：`oldText` 取整行原文，一批全成或全不落盘。
- 同名行给 `lineStart` 或 `replaceAll`；整篇重写只在结构大改时用。

## 自检 / 停

- 每个 `in` 键在 `units(key).inputs` 里，`out` 键在 `outputs` 里，变量已声明。
- 等待类超时不报错；要当失败就 `flow.if` 判 `done` / `found`。
- `check` 无 error 即交付；`runnable=true` 才允许跑。

## 离开

- 改已有动作回 `skills/edit`；脚本回 `skills/script`；运行时回 `skills/runtimes`。
- 单元不够且不值得写脚本：说明不支持，不编造。
