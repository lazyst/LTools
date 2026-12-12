> 检索别名：条件组 · when · condition · match · rows · equals · 条件
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：条件（写在步骤行上）

> `flow.if` / `flow.while` 的条件写在这一行上；落盘字段叫什么与写动作无关。

## 形状

```text
flow.if left=${ok} op="isFalse" and left=${count} op="greater" right=3
  ui.toast text="成功"
elif left=${retry} op="isTrue"
  ui.toast text="重试"
else
  ui.toast text="失败"
```

- 连接词只有 `and`（全部满足）与 `or`（任一满足），一行只用一种；混用就改成嵌套的 `flow.if`。
- 一元判断（`isEmpty` / `isNotEmpty` / `isTrue` / `isFalse` / `found` / `notFound` / `active` / `notActive`）不写 `right`。
- `negate=true` 把这一行结论取反。
- `A 且 (B 或 C)` 用嵌套 `flow.if`；不要试图在一行里写括号。

## 运算符

`equals` `notEquals` `contains` `notContains` `startsWith` `endsWith` `regex`
`isEmpty` `isNotEmpty` `greater` `less` `greaterOrEqual` `lessOrEqual`
`isTrue` `isFalse` `found` `notFound` `active` `notActive`

`needsRight` = `equals notEquals contains notContains startsWith endsWith regex greater less greaterOrEqual lessOrEqual`。

## 常见坑

- `left` 写变量用 `${名}`；写常量直接写值。
- `right` 是文本比较就写字符串，是数字比较就写数字；类型不对运行期报错。
- 条件里不要内联动作单元；先单独一步取值，再在条件里引用变量。
- 等待类单元的超时不报错：条件要判 `done` / `found`，别判「没抛异常」。
