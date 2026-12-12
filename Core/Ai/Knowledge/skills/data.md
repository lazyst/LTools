# 文本与数据

> 读法：整篇 ≤1,700 字符；读完再动手，中途只查被指向那一节。
> 适用：文本 / JSON / 列表 / 计算 / 类型转换 ｜ 不适用：表格 OCR / 复杂格式 → `skills/script`。

## 何时用 / 不用

- 用：去空白 / 大小写 / 截取 / 替换 / 拼接：`text.process`。
- 用：提取模式、解析 JSON、列表聚合、数字换算、编码 / 哈希。
- 不用：等文字出现 → `screen.findText` / `browser.wait`；加密走 `crypto.*`。

## 形态 {#shape}

- 文本：`text.process` / `text.regex` / `text.encode` / `text.hash`。
- 结构：`data.json` / `data.jsonEncode` / `data.list`；数字 `data.calc` / `data.number`。

## 开工

1. `guide(task)` 命中数据路线时读本页；参数不确定才 `units(key)`。
2. `text.process` 先选 `operation`，只填当前操作可见的参数。
3. `data.json` 路径写 `a.b[0]`；不存在是 `found=false`，不是失败。

## 写入参数 {#params}

- 参数类型是目标类型，绑定一次；text→number 只认纯数字（`12元` / `1,234` 失败）。
- text→bool 认 `true/false/1/0/yes/no/y/n/on/off`；text→list 按换行 / 逗号拆，`[…]` 当 JSON 数组。
- 列表不能喂 number 参数；求和 / 平均用 `data.list`，累加用 `flow.forEach` + `data.calc`。
- `${变量}` 整串只有一个时保留类型；对象 / 列表拼进文本会变 `{k=v}`，要传 JSON 先 `data.jsonEncode`。

## 写法

```text
[action] name="剪贴板百分比求和"
[variables]
var raw: text = ""
var nums: list = []
var sum: number = 0
var text: text = ""
[steps]
text.clipboard operation="read" -> text=raw
text.regex text=${raw} pattern="(-?\\d+(?:\\.\\d+)?)\\s*%" group=1 -> list=nums
data.list operation="sum" list=${nums} -> number=sum text=text
ui.toast text="合计 ${text}%"
```

- `text.regex` 的 `group` 从 1 数；`group: 0` 是整段；`list` 输出所有匹配。
- `data.list` 的 sum / avg 遇到非数字整步失败；空列表是 0。

## 坑与修法 {#fix}

- 输出映射 `out` 的键必须在 `units(key).outputs` 里。
- 不发明 `operation` 值；以 `units(key).options` 为准。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- 数据单元无副作用，可直接 `staging_run` 或 `probe`；结果用 `ui.toast` / `ui.textWindow` 给人看。

## 自检 / 停

- 输出的键与类型对得上；列表别喂数字参数。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 整段解析 → `skills/script`；JSON 路径 → `fields/json-path`；类型错误 → `skills/author#params`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
