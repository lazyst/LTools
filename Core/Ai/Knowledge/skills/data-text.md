# 技能：文本与数据

> 检索别名：文本处理 · 正则 · JSON · 列表 · 计算 · 编码 · 哈希

## 何时用

- 去空白 / 大小写 / 截取 / 替换 / 拼接：`text.process`。
- 提取一段符合模式的文字：`text.regex`。
- 解析 JSON 文本并按路径取值：`data.json`；序列化：`data.jsonEncode`。
- 列表求和 / 平均 / 去重 / 取项 / 追加：`data.list`。
- 数字换算 / 取整 / 千分位：`data.number`；四则运算 / 取模：`data.calc`。
- 编码 / 解码 / 哈希：`text.encode` / `text.hash` / `crypto.*`。

## Checklist

1. `text.process` 先选 `operation`，再看「选项可见参数」——不同操作只显示该填的框。
2. `text.regex` 的 `group` 从 1 数；`group: 0` 是整段匹配；`list` 输出所有匹配。
3. `data.json` 的路径写 `a.b[0]`；路径不存在是 `found=false`，不是失败。
4. `data.list` 的 `sum/avg` 遇到非数字项整步失败；空列表是 0。
5. `data.calc` 只有 `add/sub/mul/div/mod/round/abs` 等，别把文本直接丢进去。
6. 输出映射 `out` 的键必须在 `units_get(key).outputs` 里。
7. 复杂格式（Excel / PDF / 嵌套解析）先看能否用 `script.*`，不要硬拼正则。

## 硬规则

- 列表参数可以直接绑列表变量；不要先 join 成文本再 split。
- `${变量}` 整串只有一个时保留类型；夹在文本里会被压成字符串。
- `found` 只对查找类操作有意义；其余操作是 `false`（引擎会预清，这里也显式写）。
- 不发明 `operation` 值；以 `units_get` 的 `options` 为准。

## 参数模板

```json
{ "tool": "ltools_staging_patch", "arguments": { "draftId": "<id>", "patch": [
  { "op": "add", "path": "/steps/-", "value": {
    "unit": "data.json",
    "in": { "text": "{\"user\":{\"name\":\"demo\"}}", "path": "user.name" },
    "out": { "value": "名字", "found": "找到了" }
  } }
] } }
```

## Not for

- 不是「等文本出现」：用 `screen.findText` / `browser.wait`。
- 不是加密：加密 / 解密走 `crypto.*`，哈希走 `text.hash` / `file.hash`。
- 不是数据表：屏幕表格用 `screen.table`，别用文本拼。
