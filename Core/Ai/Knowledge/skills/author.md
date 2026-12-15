# 从零写动作

> 读法：整篇 ≤3,400 字符；读完再动手，中途只查指向的那一节。
> 适用：新建动作、组合流程、变量与子动作 ｜ 不适用：改已有动作 → `skills/edit`；整段 C# → `skills/script`。

## 何时用 / 不用

- 用：用户要一个新动作，以动作单元为主，要逐步查看 / 单步重试；或弹界面、组合 3 个以上单元、复用子动作。
- 不用：只有一段文本 / 表格 / JSON 处理，直接 `script.action`，见 `skills/script`。
- 不用：Python / PS / AHK / dotnet 先看 `skills/runtimes`。

## 形态 {#shape}

- 组合步骤：要逐步查看、单步重试、调整顺序；要弹界面（`ui.xaml` / `ui.textWindow`）；或只 1–2 个单元。
- 脚本：文本 / 数据 / 文件 / 网络 / 循环用代码实现；键鼠、窗口、截屏调 `lt.*` 单元。
- 脚本不写 `permission` / `thread`，见 `skills/script`。
- 形态以 `guide` 为准；用户指定时按用户。
- 组合步骤返回值写 `-> value=变量名`；脚本用 `return`。

## 开工

1. `guide` 拿路线；`read.when` 不成立就直接写。
2. 单元不确定才 `units(query)` 找键，再 `units(key)` 读参数与示例；一张卡只答一步，别连读。
3. 变量先声明：`input` 用户填，`local` 中间值，`output` 只给子动作。
4. 动作只建一份草稿：`staging_create(title, text=整份动作, check=true)`；标题=动作名；同名未保存回 `existingDraftId` 改。
5. 可回退版本用 `staging_save` 冻结（留 3 份），继续改同一份；error 清零后 `save`；交付前 `staging_list` 看草稿，`staging_delete` 清探针。
6. 用户要求或静态判不了才 `run`。
7. `text` 是整份动作文本（`[action]` / `[variables]` / `[steps]` / `[sub 名字]`）；没有 JSON 写入口。
8. `create` / `write` / `edit` / `check` 都回 `revision`；只有 `version_conflict` 才重读。
9. 回执 `next` 只有一件；`detail=true` 才给 `usedSpecs` / `schema` / `sourceDiff`。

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
- 属性：`@note` / `@disabled` / `@onFail=continue` / `@delay=500` / `@retry=3` / `@retryOn=…`；动作级默认 `[action] stepDefaults={…}`，步骤覆盖。
- `->` 的输出变量在这一步前清成零值；参数在清空前求值，`${同名变量}` 可读旧值。
- 子动作写成 `[sub 名字]` 节，跟自己的 `[variables]` / `[steps]`；`flow.return` 结束。
- 常驻用 `[action] resident=true`；不是第四种写法，只有监控 / 服务 / 事件循环才开。

## 坑与修法 {#fix}

- 未知单元 / 参数：按 `fix.edits` 原样 `staging_edit`，不整篇重写、不改键名绕校验。
- 枚举值不在选项里：以 `units(key).options` 为准，不写自造值。
- 缺必填：补参数，不把必填改成默认值。
- 语义错误没有 `fix`：按 `hint` 改那一行，不整篇重写。
- 只做用户要求的事；不加时钟、菜单、额外提示。

## 试跑 {#run}

- `staging_run(wait=true, timeoutMs)` 等终态；超时回 `state` 与 `next`，不停。
- 窗口类动作不会自己结束，超时不是失败；用 `run_stop` 停，不要用外部进程杀 `LTools.ScriptHost`。
- 脚本传参：`inputs:{"Main 参数名":值}`；见 `fields/binding`。
- 不可逆步骤放最后，先用 `stopBeforePath`；等人步骤留给用户。

## 可直接写的单元

- 下列键直接写，不查卡、不重读目录：`text.clipboard` `text.process` `text.regex` `data.json` `data.jsonEncode` `data.list` `data.calc` `data.number` `flow.if` `flow.forEach` `flow.while` `flow.set` `flow.delay` `ui.toast` `ui.textWindow` `window.wait` `window.operate` `ui.uia` `screen.capture` `screen.ocr` `screen.findText` `input.mouse` `file.read` `file.write` `file.list` `app.launch` `app.runCommand`。

## 最小改动 {#minimal}

- 新建后改一两处用 `staging_edit(edits)`：`oldText` 取整行原文，一批全成或全不落盘。
- 同名行给 `lineStart` 或 `replaceAll`；整篇重写只在结构大改时用。

## 自检 / 停

- 每个 `in` 键在 `units(key).inputs` 里，`out` 键在 `outputs` 里，变量已声明。
- 等待类超时不报错；要当失败就 `flow.if` 判 `done` / `found`。
- `check` 无 error 即交付，`runnable=true` 才允许跑；warning 留到 check 后逐条看。

## 离开

- 改已有动作回 `skills/edit`；脚本回 `skills/script`；运行时回 `skills/runtimes`；本页不适用回 `guide`。
- 单元不够且不值得写脚本：说明不支持，不编造。
