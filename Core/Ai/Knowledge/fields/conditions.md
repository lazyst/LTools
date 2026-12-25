> 检索别名：条件组 · when · condition · match · rows · equals · 条件
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：条件（写在步骤行上）

> `flow.if` / `flow.while` 的条件写在这一行上；落盘字段叫什么与写动作无关。

## 形状

```text
flow.if left=${ok} op="isFalse" and left=${count} op="greater" right=3
  ui.toast text="成功"
else
  ui.toast text="失败"
```

- 连接词只有 `and`（全满足）与 `or`（任一满足），一行只用一种；混用改用嵌套 `flow.if`。
- 一元判断（`isEmpty`/`isNotEmpty`/`isTrue`/`isFalse`）不写 `right`。
- 显式否定（如 `notEquals`、`isNotEmpty`）或 `negate=true` 取反本行均可。
- `A 且 (B 或 C)` 用嵌套 `flow.if`。

## 运算符

`equals, notEquals, contains, notContains, startsWith, endsWith, regex, isEmpty, isNotEmpty, greater, less, greaterOrEqual, lessOrEqual, isTrue, isFalse`

`needsRight` = `equals, notEquals, contains, notContains, startsWith, endsWith, regex, greater, less, greaterOrEqual, lessOrEqual`

## 常见坑

- `isTrue` / `isFalse` 真值：布尔自身；数字非 0；列表 / 对象非空；对象看 active、found、flag；文本只认 true/false/1/0/yes/no/on/off，其余报错；需单判成员用路径 `${obj.active}` / `${obj.found}`。
- `left` 变量写 `${名}`；常量直接写值。
- `right` 文本比较写字符串，数字比较写数字；类型不符运行期报错。
- 条件内不要内联动作单元；先单独取值，再引用变量。
- 等待类超时不报错：判 `done` / `found`，不看是否报错。
