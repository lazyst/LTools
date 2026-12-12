# 声明式表单（ui.form）

> 读法：整篇 ≤1,600 字符；读完再动手，中途只查被指向那一节。
> 适用：ui.form / 字段 / 结果 ｜ 不适用：按钮 / 列表 / 预览 → `skills/ui`。

## 何时用 / 不用

- 用：运行时向用户要一组值（姓名 / 年龄 / 套餐 / 同意）。
- 用：多字段、分组、必填、下拉、单选、日期。
- 不用：只要一个值 → `ui.input` / `ui.select` / `ui.confirm`；动作参数框用 `direction: input`。

## 形态 {#shape}

```text
ui.form title="新建任务" fields="[{\"key\":\"name\",\"label\":\"名称\",\"type\":\"text\",\"required\":true}]" -> values=表单 found=填了
```

- `fields` 是 JSON 数组；输出 `values` 与 `found`。
- 取消 / 关窗 / 超时 = `found: false`，不是失败。

## 写入参数 {#params}

| 键 | 说明 |
| --- | --- |
| `key` | 结果对象的键（必填、同表唯一） |
| `label` / `group` | 显示名 / 分组 |
| `type` | `text` / `textarea` / `number` / `integer` / `boolean` / `select` / `radio` / `dateTime` / `password` |
| `required` | 必填；空值留在窗口提示，不关窗 |
| `options` | `select` / `radio` 的候选，必填 |
| `min` / `max` / `onlyDate` | 数值范围 / 只要日期 |

- 逐字段变量用 `flow.set` 从 `values` 取，不发明输出键。

## 写法

```text
[action] name="收一个任务"
[variables]
var values: object = {}
var found: bool = false
[steps]
ui.form title="新建任务" fields="[{\"key\":\"name\",\"label\":\"名称\",\"type\":\"text\",\"required\":true},{\"key\":\"plan\",\"type\":\"select\",\"options\":[\"基础\",\"专业\"]}]" -> values=values found=found
flow.if left=${found} op="isTrue"
  ui.toast text="已收到"
```

## 坑与修法 {#fix}

- `select` / `radio` 漏 `options`：整步失败或窗口无法提交。
- 必填留空不关窗；要允许空值就不要写 `required`。
- `ui.form` 不是动作参数框，不要代替 `direction: input`。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- `ui.form` 要人填，真跑返回 `needs_human`；`found=false` 当取消，不报错。

## 自检 / 停

- `key` 唯一；类型在九种里；`select` / `radio` 有 `options`。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 自定义界面 → `skills/ui`；动作参数 → `skills/author#params`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
