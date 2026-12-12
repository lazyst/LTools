# 网页自动化

> 读法：整篇 ≤2,600 字符；读完再动手，中途只查被指向那一节。
> 适用：browser.* / 定位器 / 会话 / 白名单 ｜ 不适用：只要 HTTP → `fields/http`。

## 何时用 / 不用

- 用：操作真实 Chrome / Edge 页面（已登录、已装扩展、已开的标签）。
- 用：抓列表、填表、点按钮、等元素、读文本或属性。
- 不用：只要发请求 / 下载 → `web.request` / `web.download`。
- 不用：为看一眼页面建临时动作；用 `browser_open` + `browser_inspect`。

## 开工

1. `health.browser`：`enabled` / `defaultBrowser` / `inputMode` / `allowedHosts` / `sessions`；`sessions` 空 = 没连扩展。
2. 探索：`browser_open(url, newTab=true)` → `browser_inspect()` 看大纲 → `browser_inspect(locator)` 看元素 → `browser_inspect(locator, fields)` 批量取字段（`fields` 是 JSON 对象）。
3. 定位器：`css=` / `xpath=` / `text=` / `text~=` / `role=` / `testid=`；`>> nth=2` 从 1 开始。
   - 无前缀 = `css=`；默认取第 1 个匹配；`count > 1` 就收窄 class / 父级 / nth。
   - `role=` 的名称取可见文字 / `aria-label` / `title` / `alt` / `value` / `placeholder`。
4. 把验证过的步骤写进草稿；只读工具与真跑都受「允许 AI 真跑」管。

## 写入参数 {#params}

- `browser.open` 输出 `session` / `tab` / `url` / `title`；后续步骤 `session` 留空 = 最近一个会话。
- `browser.extractList` / `fillForm` 的 `fields` 是 JSON 文本；`browser_inspect` 的 `fields` 是 JSON 对象，别混。
- `a@href` 原样返回页面属性，可能是相对链接；要绝对地址用 `browser.script` 的 `new URL(href, location.href).href`。

## 写法

常用：`browser.open` / `reload` / `back` · `click` / `hover` / `press` · `type` / `select` / `check` · `getText` / `getValue` / `getAttribute` / `getHtml` · `getCount` / `extractList` / `fillForm` · `wait`（exists / visible / hidden / text / url / count）· `screenshot` / `cookie*` / `download` / `waitResponse` · `script`（world=MAIN / ISOLATED）。

```text
[action] name="登录示例站并读结果"
[variables]
var session: text = ""
var message: text = ""
[steps]
browser.open url="https://example.com/login" newTab=true -> session=session
browser.type session=${session} locator="css=#user" text="demo"
browser.type session=${session} locator="css=#pass" text="secret"
browser.click session=${session} locator="role=button[name=\"登录\"]"
browser.getText session=${session} locator="css=.message" timeoutMs=10000 -> text=message
ui.toast title="登录结果" text=${message}
```

## 坑与修法 {#fix}

- 找不到 / 不可见 / 禁用 = `notfound`；超时 = `timeout`；扩展没连 / 不能注入 / 白名单 = `precondition`。
- `browser.wait` 超时不报错，`done=false`；要当失败就 `flow.if` + `flow.stop`。
- 等页面变化优先 `browser.wait` / `getText(timeoutMs)`，不要固定 `flow.delay`。
- `browser.pick` 要人拾取，真跑返回 `needs_human`；已有自动化在跑返回 `busy`。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- 没有干跑：`staging_run` 直接作用在真实页面。
- 不可逆步骤（提交 / 发送 / 付款）放最后，先用 `stopBeforePath`。
- 每一步都确认定位器还命中。

## 自检 / 停

- locator 都经 `browser_inspect` 确认过，且 `count` 与预期一致。
- 站点不在白名单时停，先让用户加；不绕过扩展。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 只要 HTTP → `fields/http`；页面内 JS 逻辑大 → `browser.script` 或 `skills/script`。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
