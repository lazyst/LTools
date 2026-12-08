> 检索别名：声明式表单 · ui.form · fields · 字段 · 表单 · 必填 · options

# 字段：ui.form 表单

`fields` 是一段 JSON 数组（也接受 `{"fields": [...]}`）。每个字段：

| 键 | 说明 |
| --- | --- |
| `key` | 结果对象的键（必填、同一张表单内唯一） |
| `label` | 显示名；省略用 key |
| `type` | `text` / `textarea` / `number` / `integer` / `boolean` / `select` / `radio` / `dateTime` / `password` |
| `required` | 必填；空值会留在窗口里提示，不关窗 |
| `default` | 初始值（文本；number / boolean 会按类型转换） |
| `help` | 控件下方的一句说明 |
| `group` | 分组标题；同组字段连在一起 |
| `options` | `select` / `radio` 的候选（字符串数组，必填） |
| `min` / `max` | number / integer 的范围 |
| `onlyDate` | dateTime 只要日期（`yyyy-MM-dd`） |

```json
[
  { "key": "name", "label": "姓名", "type": "text", "required": true },
  { "key": "age", "label": "年龄", "type": "integer", "min": 0, "max": 120 },
  { "key": "plan", "label": "套餐", "type": "select", "options": ["基础", "专业"] },
  { "key": "agree", "label": "同意", "type": "boolean", "required": true }
]
```

- 输出：`values`（对象，number / integer 是数字、boolean 是布尔、其余文本）、`found`（点了确定）。
- 取消 / 关窗 / 超时 = `found: false`，**不是失败**；必需值缺失留在窗口里提示。
- 窗口经宿主（普通权限）弹出；宿主没连上时本地降级。
- 复杂交互（按钮事件、列表、预览）用 `ui.xaml`；`ui.form` 只收一份值。
