> 检索别名：网页定位器 · locator · css · xpath · role · text
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务。

# 字段：网页定位器

> `browser` 模块的 `locator` 同一套；每步重新定位，不缓存元素。

## 写法

```text
css=.order-row                 # 默认 css=
text=登录                      # 精确可见文字
text~=登录                     # 包含
role=button[name="保存"]       # 名称精确
role=button[name~="保存"]      # 名称包含
testid=submit                  # data-testid / data-test / data-qa
label=用户名                    # label for / 包裹 label / aria-label / placeholder
placeholder=请输入手机号
css=.row >> nth=2              # 第 2 个（从 1 开始）
```

- `index` 覆盖末尾 `>> nth`（0 = 不覆盖）。
- `role=` 名称按 aria → label 关联 → 可见文字 → title / alt / value / placeholder，空白折叠。
- 没写 nth / index 且多匹配时先取可见、未禁用、未遮挡的（遮挡只对视口内有效）；显式 nth / index 精确取第 N 个。

## 探索顺序

1. `ltools_browser_inspect()`：每个元素带 `candidates` 与各自 `matches`。
2. `ltools_browser_inspect(locator)`：详情；0 命中给 `near` 与 `hiddenMatches`。
3. `ltools_browser_inspect(locator, fields)`：批量取字段（`{"链接":"a@href"}`，**JSON 对象**）。
4. `browser` 的 extractList 操作，其 `fields` 是 **JSON 文本**。

## 常见坑

- 拾取器过滤易变 id（`:r1:`、`mui-123`）；`candidates` 优先 role / testid / label。
- `a@href` 可能相对；绝对地址用 `new URL(href, location.href).href`。
- 内容后出现：用 `browser` 的 wait 操作 / getText（timeoutMs），别 `flow.delay`。
- `browser` 的 pick 操作要人点；真跑 `needs_human`。
