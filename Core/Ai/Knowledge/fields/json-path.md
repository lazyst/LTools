> 检索别名：JSON 路径 · data#json · path · a.b[0] · 取值 · json encode
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：JSON 路径（data#json）

`data` 的 `json` 操作的 `path` 只负责在**已经解析好的值**里走一段路，不做表达式求值。

| 写法 | 含义 |
| --- | --- |
| `user.name` | 对象成员 |
| `items[0]` | 列表第 0 项（从 0 数） |
| `a.b[2].c` | 混合路径 |
| `$..` / `..` | 开头的 `$` 与多余的点会被忽略 |
| 空 | 取根 |

- 路径不存在 → `found = false`，`value` / `text` 空，**不是失败**；要失败就 `flow.if` 判 `found`。
- 形状不对（在文本上取成员、列表用名字取项、下标不是非负整数）→ `precondition`。
- `data#json` 的 `text` 必须是 JSON 文本；`web#request` 勾了 `json` 时拿到的已经是值，别再套一层。
- 序列化用 `data#jsonEncode`（`indented` 控制缩进），别手拼字符串。
- 输出：`value`（类型保真）、`text`、`type`、`count`、`found`，列表结果另给 `list`。
