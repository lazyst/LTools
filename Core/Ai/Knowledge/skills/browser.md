# 网页自动化

> 读法：整篇 ≤2,700 字符；读完再动手，只查被指向的一节。
> 适用：browser 模块 / 定位器 / 会话 / 白名单 ｜ 不适用：只要 HTTP → `fields/http`。

## 何时用 / 不用

- 用：真实 Chrome / Edge 页面（已登录、已装扩展、已开的标签），抓列表、填表、点按钮、等元素、读文本或属性。
- 不用：只要请求 / 下载 → `web#request` / `web#download`；也别为看页面建临时动作，用 `browser_open` + `browser_inspect`。

## 开工

1. `health.browser`：`enabled` / `defaultBrowser` / `inputMode` / `allowedHosts` / `sessions`；`sessions` 空 = 没连扩展。
2. 探索：`browser_open(url, newTab=true)` → `browser_inspect()` 看大纲 → `browser_inspect(locator)` 看元素 → `browser_inspect(locator, fields)` 取字段（`fields` 是 JSON 对象）。
3. 定位器：`css=` / `xpath=` / `text=` / `text~=` / `role=` / `testid=` / `label=` / `placeholder=`；`>> nth=2` 从 1 开始。
   - 无前缀 = `css=`；`role=button[name="保存"]` 精确、`name~="保存"` 包含；名称取 aria / label / 文本 / title / alt / value / placeholder，空白折叠。
   - 没写 nth / index 且多匹配时先取可见、未禁用、未被遮挡的（遮挡只对视口内有效）；显式 nth / index 精确取第 N 个。
   - `count > 1` 仍要收窄。
4. 步骤写进草稿；只读工具与真跑都受「允许 AI 真跑」管。

## 写入参数 {#params}

- `browser` 用唯一 `operation` 选操作（默认 `status`），35 个；清单与可见参数看 `units(browser)` 或 `units(browser, operation=...)`。
- `operation=open` 输出 `session` / `tab` / `url` / `title`；后续 `session` 留空 = 最近会话。
- `operation=extractList` / `fillForm` 的 `fields` 是 JSON 文本；`browser_inspect` 的 `fields` 是 JSON 对象，别混。
- `a@href` 原样返回页面属性，可能相对；绝对地址用 `operation=script` 的 `new URL(href, location.href).href`。

## 写法

```text
[action] name="登录示例站并读结果"
[variables]
var session: text = ""
var message: text = ""
[steps]
browser operation="open" url="https://example.com/login" newTab=true -> session=session
browser operation="type" session=${session} locator="label=用户名" text="demo"
browser operation="type" session=${session} locator="placeholder=密码" text="secret"
browser operation="click" session=${session} locator="role=button[name=\"登录\"]"
browser operation="getText" session=${session} locator="css=.message" timeoutMs=10000 -> text=message
ui.toast title="登录结果" text=${message}
```

## 坑与修法 {#fix}

- 找不到 / 不可见 / 禁用 = `notfound`；超时 = `timeout`；扩展没连 / 不能注入 / 白名单 = `precondition`。
- 失败文案带最后原因、匹配数、页面标题 / 地址；`browser` 的 wait 操作超时 `done=false` 且 `lastReason` 写原因；要当失败就 `flow.if` + `flow.stop`。
- 探针给每个元素 `candidates`（含 `matches`），过滤易变 id；0 命中给 `near` 近邻与 `hiddenMatches`。
- 等页面变化优先 `browser` 的 wait / getText（timeoutMs），别用固定 `flow.delay`。
- `browser` 的 pick 操作要人拾取（HUD Tab/[ ] 切候选、← → 选第 N 个），真跑返回 `needs_human`；已有自动化在跑返回 `busy`。

## 试跑 {#run}

- 没有干跑：`staging_run` 直接作用在真实页面。
- 不可逆步骤（提交 / 发送 / 付款）放最后，先用 `stopBeforePath`。
- 每一步都确认定位器还命中。

## 自检 / 停

- locator 都经 `browser_inspect` 确认过，且 `count` 与预期一致。
- 站点不在白名单时停，先让用户加；不绕过扩展。

## 离开

- 只要 HTTP → `fields/http`；页面内 JS 逻辑大 → `browser` 的 script 操作或 `skills/script`。
