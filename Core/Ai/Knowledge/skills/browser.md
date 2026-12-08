# 技能：网页自动化

> LTools 控制的是用户正在用的 Chrome / Edge（已登录、已装扩展、已开的标签页），不是隔离浏览器。
> 定位器写法见 `fields/browser-locators`；完整纪律见 `docs_get("browser")`。

## 开跑前

1. `ltools_health` 的 `browser`：`enabled`、`defaultBrowser`、`inputMode`、`allowedHosts`、`sessions`。
   `sessions` 为空 = 没连扩展，先让用户安装 / 启用。
2. 探索页面（**不要建临时动作**）：
   - `ltools_browser_open(url, newTab: true)` 打开 / 导航（别顶掉用户当前页）；
   - `ltools_browser_inspect()` 看大纲；`(locator)` 看元素；`(locator, fields)` 批量取字段；
   - `ltools_browser_tabs(action)` 列 / 切 / 关标签页。
3. 只读工具与真跑都受「允许 AI 真跑」管；关着返回 `real_run_disabled`。

## 写进动作

| 想做的事 | 单元 |
| --- | --- |
| 打开 / 刷新 / 后退 | `browser.open` / `browser.reload` / `browser.back` |
| 点击 / 悬停 / 按键 | `browser.click` / `browser.hover` / `browser.press` |
| 填输入框 | `browser.type`（`clearFirst` 默认 true） |
| 下拉 / 勾选 | `browser.select` / `browser.check` |
| 读文本 / 值 / 属性 / HTML | `browser.getText` / `getValue` / `getAttribute` / `getHtml` |
| 数元素 / 抓列表 / 批量填表 | `browser.getCount` / `browser.extractList` / `browser.fillForm` |
| 等元素 / 地址 / 数量 | `browser.wait`（`exists/visible/hidden/text/url/count`） |
| 截图 / Cookie / 下载 / 等响应 | `browser.screenshot` / `browser.cookie*` / `browser.download` / `browser.waitResponse` |
| 注入脚本 | `browser.script`（`world=MAIN/ISOLATED`） |

会话：`browser.open` / `browser.attach` 输出 `session`；后续步骤留空 = 最近一个会话，多浏览器时显式传。

## 错误与等待

- 找不到 / 不可见 / 禁用 = `notfound`；超时 = `timeout`；扩展没连 / 不能注入 / 白名单 = `precondition`。
- `browser.wait` 超时**不报错**，只把 `done` 置 false；要当失败就 `flow.if` + `flow.stop`。
- 等页面变成某个样子优先 `browser.wait` / `getText(timeoutMs)`，不要固定 `flow.delay`。

## 真实执行

- 没有干跑：`staging_run` 直接作用在真实页面。动作边做边让真实页面验证。
- 不可逆步骤（提交 / 发送 / 付款）放最后，先 `stopBeforePath` 跑到它之前。
- `browser.pick` 需要人拾取，MCP 真跑会 `needs_human`；让用户拾取后把 locator 给你。
- 已有自动化在跑返回 `busy`，不排队。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
