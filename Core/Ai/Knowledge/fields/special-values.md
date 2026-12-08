> 检索别名：特殊值 · specialValues · 0 · -1 · 留空 · 默认值 · 一直等

# 字段：特殊值（0 / -1 / 留空）

> 特殊值会改变语义；界面下拉与 `units_get().inputs[].specialValues` 同一份声明。

## 怎么读

`units_get(key).inputs[]` 里每一项可能带：

```json
"specialValues": [
  { "label": "用默认值", "value": "0", "description": "让单元使用自己的默认值" },
  { "label": "一直等", "value": "-1", "description": "等到找到 / 停止为止" }
]
```

`value` 原样写进步骤的 `in`；空串表示「留空」这种模式。

## 常见语义

- 超时类 `timeoutMs`：`0` = 用默认；`-1` = 一直等（仍受停止热键控制）。
- 循环类 `loops`：`-1` = 无限循环。
- 浏览器 `session`：空串 = 最近连接的会话。
- 截图 `maxWidth`：`0` = 不缩。
- `mode` / `operation` 的默认值在 `default` 里；特殊值只在会换语义时出现。

## 纪律

- 写死特殊值前先看 `units_get` 的 `specialValues`；不要凭经验写 `-1`。
- `-1` 的等待 / 循环要有停止路径：用户能按停止热键，MCP 用 `run_stop`。
- 变量里的数字同样按特殊值解释；不确定就写明确的数值。
