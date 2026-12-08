> 检索别名：条件组 · when · condition · match · rows · equals · 条件

# 字段：条件组（when）

> `flow.if` / `flow.while` 用步骤字段 `when`（不是 `in`）。校验器与编辑器同一份实现。

## 形状

```json
{
  "unit": "flow.if",
  "when": {
    "match": "all",
    "rows": [
      { "left": { "var": "ok" }, "op": "isFalse" },
      { "left": { "var": "count" }, "op": "greater", "right": 3, "negate": false }
    ]
  },
  "then": [ { "unit": "ui.toast", "in": { "text": "成功" } } ],
  "elif": [ { "when": { "rows": [ { "left": { "var": "retry" }, "op": "isTrue" } ] }, "steps": [] } ],
  "else": [ { "unit": "ui.toast", "in": { "text": "失败" } } ]
}
```

- `match` 省略 = `all`（且）；`any` = 或。
- 一元判断（`isEmpty` / `isNotEmpty` / `isTrue` / `isFalse` / `found` / `notFound` / `active` / `notActive`）不写 `right`。
- `negate` 把这一行结论取反。
- `A 且 (B 或 C)` 用嵌套 `flow.if`；不要试图在一行里写括号。

## 运算符

`equals` `notEquals` `contains` `notContains` `startsWith` `endsWith` `regex`
`isEmpty` `isNotEmpty` `greater` `less` `greaterOrEqual` `lessOrEqual`
`isTrue` `isFalse` `found` `notFound` `active` `notActive`

`needsRight` = `equals notEquals contains notContains startsWith endsWith regex greater less greaterOrEqual lessOrEqual`。

## 常见坑

- `left` 写变量用 `{ "var": "名" }`；写常量可以直接写值。
- `right` 是文本比较就写字符串，是数字比较就写数字；类型不对运行期报错。
- 条件里不要内联动作单元；先单独一步取值，再在条件里引用变量。
- 等待类单元的超时不报错：条件要判 `done` / `found`，别判「没抛异常」。
