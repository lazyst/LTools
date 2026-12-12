> 检索别名：网页定位器 · locator · css · xpath · role · text · selector
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：网页定位器

> `browser.*` 的 `locator` 全部用同一套定位器；每步重新定位，不跨步骤缓存元素。

## 写法

```text
css=.order-row                 # 默认就是 css=
xpath=//button[text()="保存"]
text=登录                      # 精确匹配可见文字
text~=登录                     # 包含
role=button[name="保存"]
testid=submit                  # data-testid / data-test / data-qa
css=.row >> nth=2              # 第 2 个（从 1 开始）
```

- `index` 参数覆盖定位器末尾的 `>> nth`（0 = 不覆盖）。
- `role=` 的名称取自可见文字 / `aria-label` / `aria-labelledby` / `title` / `alt` / `value` / `placeholder`。
- 默认取第 1 个匹配。`count > 1` 就收窄（class / 父级 / nth），别假定第一个是目标。

## 探索顺序

1. `ltools_browser_inspect()` 不带定位器：看页面大纲与候选 locator / matches。
2. `ltools_browser_inspect(locator)`：看元素详情与匹配数。
3. `ltools_browser_inspect(locator, fields)`：批量取文本 / 属性（`{"链接":"a@href"}`，**JSON 对象**）。
4. 写进动作：`browser.click` / `type` / `getText` 等；`browser.extractList` 的 `fields` 是
   **JSON 文本**，与对象形状别混。

## 常见坑

- `a@href` 是原样属性，可能相对；绝对地址用 `browser.script` 的 `new URL(href, location.href).href`。
- 页面加载后内容才出现：用 `browser.wait` / `getText(timeoutMs)`，不要 `flow.delay` 猜时间。
- 站点不在白名单会被扩展按 `precondition` 拦；白名单只看 `health.browser.allowedHosts`。
- 拾取器（`browser.pick`）要人点；真跑 `needs_human`，让用户拾取后给你 locator。
