# 浏览器连接

控制**用户正在用的** Chrome / Edge：已登录、已装扩展、已开的标签页。不是另起一个隔离浏览器。

## 1. 链路

```text
LTools.exe（提权，动作执行器）
   │  命名管道：4 字节小端长度 + UTF-8 JSON
   ▼
LTools.BrowserHost.exe（普通权限，随包）
   │  Native Messaging：stdin / stdout，同样的帧格式
   ▼
browser-extension/（MV3，随包，用户本地加载）
   │  chrome.tabs / chrome.scripting / chrome.debugger
   ▼
浏览器
```

- 方向：扩展 → Host（stdin）→ 管道 → LTools；LTools → 管道 → Host（stdout）→ 扩展。
- Host 只做转发、认证与发现文件，不解析业务命令；`auth` 是唯一在 Host 内处理的帧。
- Host 生命周期跟着扩展的 native port：stdin 读到 EOF（浏览器关 / 扩展停用 / 扩展重载）就退出并删发现文件。
- LTools 断开后 Host 仍可重连；没人连着时扩展发来的帧直接丢弃（命令都由 LTools 发起）。
- 实测（Edge 158）扩展空闲 75 秒、native port 仍保持，Host 没有被回收；暂不需要 offscreen。
  若以后某个版本开始休眠丢连接，再按计划加 offscreen 文档持有 port。
  诊断：`BROWSER_SMOKE_IDLE_SECONDS=75` 跑 `tests/BrowserSmoke`。

## 2. 目录与名字

| 名字 | 值 | 出处 |
| --- | --- | --- |
| Native Host 名 | `com.lazyst.ltools.browser` | `BrowserProtocol.NativeHostName` |
| 扩展 ID | `llfenioepbdalgfajlajcfgdhodbngll` | `manifest.key` 的 SHA-256 前 16 字节，nibble 映射 a–p |
| 管道名 | `LTools.Browser.<pid>.<random>` | `BridgeHost` |
| 发现文件 | `<数据根>/browser/hosts/<pid>.json` | `BridgeHost.WriteHostFile` |

数据根下的 `browser/`：

- `extension/`：随包扩展的副本（安装器写入，用户加载这个目录）。
- `native-host/`：每个浏览器一份 Native Host manifest，注册表指向它；`path` 指向宿主副本（见下）。
- `hosts/`：发现文件（pid / 管道 / token / 浏览器 / profile / 版本 / 启动时间）。
- `shots/`：`browser` 的 screenshot 操作默认输出目录。

整个 `browser/` 可删除重建，不进备份、不进仓库。

浏览器宿主运行在程序目录（发布态 `app/`）与数据根之外的版本化副本，副本目录里的 `browser-host.json` 记录 `dataRoot`；缺失时回退 `AppPaths.DataRoot`（发布布局 = `app/` 的上级）：

```text
%LOCALAPPDATA%\LTools\browser-host\<版本>\
     LTools.BrowserHost.exe        # 宿主及运行依赖（自包含发布时按 deps.json 一并复制）
     LTools.BrowserHost.dll
     LTools.BrowserHost.deps.json
     LTools.BrowserHost.runtimeconfig.json
     <运行时依赖文件>
     browser-host.json             # dataRoot，Host 启动时据此找数据根
```

版本取宿主 exe 的版本（与主程序同一版本口径，`LTools.Version.props` 统一声明）。浏览器只拉起这份副本，
所以浏览器或扩展连着时不会锁住程序目录 `app/`，覆盖解压升级可以照常进行。

## 3. 扩展

- `manifest.json`：MV3；`manifest.key` 固定扩展 ID。**改 key 必须同时改 `BrowserProtocol.ExtensionId`**，
  否则 Native Host 的 `allowed_origins` 全部失效。权限：`tabs`、`scripting`、`debugger`、`storage`、
  `nativeMessaging`、`cookies`、`downloads`、`webRequest`、`identity.email`、`contextMenus`。
  Firefox 副本由安装器生成（`background.scripts` + `browser_specific_settings.gecko.id`），
  去掉 Chrome 的 `key`、`identity.email` 与 `debugger`（Firefox 没有这个 API）。
- `background.js`：service worker。`connectNative` 长连接，断线 2 秒重连；命令按 `{id, method, params}`
  分发，回复 `{id, ok, result}` / `{id, ok:false, error:{code,message}}`。
- `content.js`：页面代理。定位、点击、填写、取值。操作同步返回，长等待由 LTools 侧轮询。
- `popup.html/js`：显示连接状态，给用户确认扩展活着。

命令面（`background.js` 的 `dispatch`）：`ping`、`cancel`、`tabs.list/create/newWindow/activate/close/info/focus`、
`page.navigate/reload/back/forward/info/capture/captureRegion/metrics/scrollTo`、`script.execute`、
`cookies.get/set/delete`、`downloads.click/get`、`network.list/wait`、
`element.find/click/type/press/hover/select/check/focus/scroll/getText/getHtml/getAttribute/getValue/getCount/probe/upload/uploadBegin/uploadChunk/uploadEnd/uploadAbort/extractList/fillForm/pick/cancel`。

约束：

- 元素等待、网络响应、下载完成都在 LTools 侧轮询（`ctx.Wait`），停止热键能打断；
  页面加载等待由扩展最多等 15 秒，不在这里做长任务。
- `script.execute` 用 `chrome.scripting.executeScript` + `new Function`；`MAIN` 世界受页面 CSP 限制，
  CSP 拒绝时按 `precondition` 明确报错。默认 `MAIN`，可切 `ISOLATED`。
- 元素操作走 `content.js`；`chrome://`、扩展页、未授权页面注入失败时按 `precondition` 报错，不猜。
- `element.probe` 只读工具（MCP `ltools_browser_inspect`）：不带定位器给页面大纲（URL / 标题 / 可交互元素 /
  标题 / 地标 / 高频 class，每个元素带候选定位器与匹配数），带定位器给元素详情，带 `fields` 批量取字段；
  不点击、不滚动、不等待。受「允许 AI 真跑」开关管。
- **真实输入（调试协议）**：`element.click / hover / press / type` 先 `chrome.debugger.attach` 到当前标签，
  用 `Input.dispatchMouseEvent` / `Input.dispatchKeyEvent` / `Input.insertText` 发受信任事件，
  CSS `:hover`、`event.isTrusted`、原生 Tab / Enter 都成立。连接按标签页缓存，空闲 10 秒、
  标签页关闭或 service worker 休眠时释放；标签页开着开发者工具会 attach 失败，`auto` 模式自动退回合成事件。
  设置里的 `InputMode` 控制 `auto` / `synthetic` / `cdp`。
- 真实输入在页面里只做「滚动到视口 + 返回坐标 / 焦点 / 按键描述」，事件由 background 发；
  可见、尺寸、遮挡检查在 `content.js` 的 `element.rect` 里完成，失败按 `notfound` 报错。
- 真实点击 `<select>` / `<input type="file">` 会弹系统下拉 / 文件选择框，这两类仍走合成点击；
  下拉与上传请用 `browser` 的 select / upload 操作。
- 元素被覆盖层挡住（`pointer-events:none`、自定义控件）时，`auto` 模式会退回合成点击；
  `cdp` 模式按 `notfound` 失败，不会悄悄换实现。
- 扩展版本：`manifest.json`、`background.js` 的 `VERSION`、`BrowserProtocol.ExtensionVersion` 三处同步为
  `1.7.1`。1.7.1 新增拾取自动跳转用的 `tabs.focus`（不进标签页命令队列，把正在拾取的标签页所在窗口切前台，
  最小化时先还原）；1.7.0 的表单定位、可见优先、拾取候选、探针诊断与 1.7.1 的自动跳转都在扩展侧；旧扩展连新程序
  执行任何 `element.*` 操作（含 `browser` 的 pick 操作与只读探针）会按 `precondition` 提示先「安装 / 修复扩展」并到
  扩展页「重新加载」，不会静默按旧规则跑。1.7.0 扩展仍可正常拾取，只是自动跳转的 `tabs.focus` 会按未知命令
  失败并退回手动切换（不阻塞拾取）；要自动跳转需升到 1.7.1。协议新字段（拾取结果的 `candidates`）是可选字段，
  旧字段保持不变。

## 4. 定位器

LTools 侧 `BrowserLocator` 与 `content.js` 的 `parseLocator` 各有一份等价解析，改规则两边一起改。

```text
css=.order-row
xpath=//button[text()="保存"]
text=登录          # 精确
text~=登录         # 包含
role=button[name="保存"]    # 名称精确
role=button[name~="保存"]   # 名称包含
testid=submit      # data-testid / data-test / data-qa
label=用户名        # <label for> / 包裹 label / aria-label，必要时回退 placeholder
placeholder=请输入手机号
css=.row >> nth=2  # 第 2 个，从 1 开始
```

- 无前缀 = `css=`。
- `role=` 的可访问名按 aria → label 关联 → 可见文字 → title / alt / value / placeholder 计算，
  空白折叠；`name=` 精确相等，`name~=` 是包含。
- 没写 `>> nth` 且 `index` 未指定时，多匹配取第一个**可见、未禁用、未被遮挡**的候选；一个都没有
  就按 `notfound` 失败并列出各候选状态。遮挡判断只用 `elementFromPoint`，**只对视口内元素有效**，
  视口外候选不做遮挡判断（视为可操作）。
- 显式 `>> nth=N` 或 `index=N`（含 `nth=1` / `index=1`）仍精确取第 N 个，行为不变；`index` 覆盖
  locator 末尾的 `nth`，`0` 表示不覆盖。
- 每步重新定位，不跨步骤缓存元素句柄。
- 找不到 / 被禁用 = `notFound`；等待超时 = `timeout`；扩展没连 / 页面不能注入 = `precondition`。
- 命中类失败 / 超时的错误保留最后一次具体原因（没有找到 / 不可见 / 被遮挡 / 被禁用 / nth 越界），
  只在失败收尾补一次只读的当前匹配数与 `page.info`，合成「等了多久 + 最后原因 + 当前匹配数 +
  页面标题 / 地址」；不会在每轮轮询里多查一次。

## 4.1 网页元素拾取器

在页面里点选一个元素、生成定位器。三个入口共用 `content.js` 的同一个 `element.pick`：

| 入口 | 结果去向 | 需要 LTools |
| --- | --- | --- |
| 动作编辑器「网页元素」→「▾ 来源 → 拾取网页元素…」 | 回填当前参数 | 是（浏览器会话在执行器） |
| 扩展面板「拾取网页元素」 | 复制到剪贴板 + 记住上次结果 | 否 |
| 浏览器右键「LTools：拾取网页元素…」 | 同上，并从右键元素开始 | 否 |

- 交互：高亮框跟随鼠标，信息条显示元素、当前候选定位器与匹配数；滚轮 / ↑↓ 切父元素与子元素
  （切完先锁定，鼠标移出当前元素范围再恢复跟随）；`Tab` / `]`（`Shift+Tab` / `[` 反向）循环切换候选，
  `←` / `→` 在当前候选的多个匹配里选第 N 个；Enter / 单击确认，Esc 取消。按键都在 capture 阶段
  `preventDefault`，不抢页面按键；信息条用 `textContent` 写，不拼 HTML。
- 候选：同一个元素同时生成 role / testid / label / placeholder / text / 短 CSS / id 多套候选，各带实时
  匹配数；易变 id（`:r1:`、`mui-123`、`radix-` 等）被过滤，优先稳定属性。候选按匹配数比较，
  多匹配时确认的定位器末尾带 `>> nth=N` 精确指向所选第 N 个。
- 返回：`locator`（LTools 定位器，仍是唯一存盘文本）、`css`（纯 CSS）、`tag` / `text` / `id` / `className`
  / `matches`（定位器在当前页的匹配数）/ `attributes`（id / name / type / data-testid / data-test / data-qa /
  aria-label / placeholder / role 里非空的）/ `candidates`（可选数组：每项 `kind` / `locator` / `matches`，
  旧字段不变、旧客户端忽略即可）。`matches > 1` 时 HUD 和编辑器仍提示「可能不唯一」。
- `background.js` 存 `lastPick` 时也带上可选的 `candidates`；编辑器只把选中的 `locator` 文本写回参数，
  不为候选新增动作参数模式。
- 约束：一次只允许一个拾取；正在运行动作时拒绝（先停再拾取）。`browser` 的 pick 操作仍在，供动作运行时拾取。
  MCP agent 不能自己调用它（需要人点选，`ltools_staging_run` 会返回 `needs_human`）；它应改用只读工具
  `ltools_browser_inspect`，或让用户拾取后把定位器交给它。
- 动作编辑器在宿主、浏览器会话在执行器：`browser.pick.start`（带 token）→ 执行器调 `element.pick` →
  `browser.pick.event` 按 token 推回；取消走 `browser.pick.cancel`，执行器转发 `element.cancel` 清覆盖层。
  这条链路不复用试运行，不占运行互斥，也不写运行记录。
- **自动跳转开关**：等待弹窗里有一个复选框「自动跳转：切到浏览器，选完切回编辑窗口」，默认关闭；
  开关状态记在 `configs/settings.json` 的 `Browser.PickAutoJump`，下次打开沿用。关闭时行为与旧版完全一致。
  开启时：拾取真正开始后宿主经 `browser.pick.focus` 让执行器调扩展 `tabs.focus`，把这次拾取的标签页 / 窗口
  切到前台（最小化先还原）；弹窗打开期间从关切到开也立刻切一次。任何结束路径（选中回填、取消按钮 / Esc、
  超时 / 失败、主程序断开、关窗口）只处理一次，按**结束时的开关状态**决定是否把发起本次取值的编辑窗口
  （窗口句柄在打开弹窗时记下，不假设主窗口）切回前台；结束前关掉开关就不切回。切浏览器失败 / 没连上扩展 /
  旧扩展不认命令时只记日志、不报错不阻塞，退回手动切换；编辑窗口已关闭时切回静默跳过。

## 4.2 MCP 探索工具

agent 看页面 / 找定位器不要再建临时动作，直接用这三个工具（都受「允许 AI 真跑」与站点白名单管）：

| 工具 | 作用 |
| --- | --- |
| `ltools_browser_open` | 打开 / 导航页面（`url` / `newTab` / `waitLoad` / `session`），返回 `session` 与 `tab` |
| `ltools_browser_tabs` | 列 / 激活 / 关闭标签页（`action` = `list` / `activate` / `close`） |
| `ltools_browser_inspect` | 只读工具：不带 `locator` = 页面大纲；带 `locator` = 元素详情；再带 `fields` = 批量取字段 |

- 大纲：`url` / `title` / 可交互元素（每个带 `candidates` 多套候选与各自 `matches`；`locator` / `matches`
  是首选候选）/ 标题 / 地标 / 高频 `class`，agent 先看 `classes` 找容器，再看 `elements` 找入口。
- 元素详情：`candidates` 与拾取器共用同一份候选生成规则（过滤易变 id）；0 命中时返回 `count=0`、
  `hiddenMatches`（被可见性过滤掉的隐藏匹配数）与 `near`（最接近的前几个候选：相近文本 / aria-label /
  相似 class / 同角色，各带 `locator` / `matches` / `why`）。
- 批量取字段：`fields` 是 JSON 对象，`"a@href"` = 子元素 `a` 的 `href`，`"@href"` = 元素自己的 `href`，
  `""` = 元素文本；例如 `{"链接":"a@href","标题":".title"}`。
- 不点击、不滚动、不等待；真正改页面的步骤仍写进草稿（`browser` 的 click / type 等操作）。

## 5. 动作单元

分类「网络与浏览器」（与 `web` / `server.http` 同组）。P2 批 C 起 35 个旧单元合并为一个模块单元 `browser`（默认 `status`，
唯一 `operation` 枚举参数；旧动作走离线转换工具映射到 `browser#<operation>`）。`status` 只读列出已连接的扩展；
除 `pick`（整步等人）外都是 action；失败性质均为 `unknown / notFound / timeout / precondition`，
但 `wait` 超时仍按 `done = false` 正常返回，`waitResponse` 超时按 `timeout` 失败。全部 `Probeable = false`。

公共输入由派生 `operation` 按操作收起；共享参数：`session` / `tab` / `locator` / `index` / `timeoutMs` /
`intervalMs` / `follow` / `url` / `value` / `text` / `code` / `fields` 等。`timeoutMs` 默认 `0`，
运行时按操作回落到旧单元默认值（元素类跟随设置里的默认超时；`open/newWindow/script/screenshot/waitResponse` 15000、
`download` 30000、`upload` 10000、`pick` 60000、其馀 5000）；`intervalMs` 默认 200。共享 `url` / `locator` / `value`
的必填按操作由 `IValidatingUnit` 校验：`open` / `newWindow` 要 `url`；`click/hover/focus/type/select/check/upload/download/getText/getValue/getAttribute/getCount` 要 `locator`；`select` 还要 `value`。
`wait` 的 `condition`（`exists/visible/hidden/text/url/count`，默认 `exists`）是非驱动条件参数：
`locator` 在 `url` 条件隐藏，`value` 只在 `text/url/count` 显示；`screenshot` 的 `locator` 只在 `target=element` 显示（`VisibleWhen` 支持 `&&` / `||`）。

| operation | 名称 | 主要输入（共享 `session` / `tab` / `timeoutMs` 省略） | 输出 |
| --- | --- | --- | --- |
| `status` | 浏览器状态 | —（只读，无输入） | `browsers` / `count` |
| `attach` | 连接浏览器 | `browser` / `profile` | `session` / `browser` / `version` / `extension` |
| `open` | 打开网页 | `url`(必填) / `newTab` / `active` / `waitLoad` | `tab` / `url` / `title` / `session` |
| `newWindow` | 新建浏览器窗口 | `url`(必填) / `waitLoad` | `tab` / `url` / `title` / `windowId` / `session` |
| `close` | 断开浏览器 | `session` | `closed` |
| `closeTab` | 关闭标签页 | `tab` | `closed` / `tab` |
| `listTabs` | 列出浏览器标签页 | `session` | `tabs` / `count` |
| `activateTab` | 切换浏览器标签页 | `tab` | `tab` / `url` / `title` / `status` |
| `reload` | 刷新网页 | `tab` / `bypassCache` / `waitLoad` | `tab` / `url` / `title` / `status` |
| `back` | 网页后退 | `tab` / `waitLoad` | `tab` / `url` / `title` / `status` |
| `click` | 点击网页元素 | `locator`(必填) / `index` / `intervalMs` / `follow` | `found` / `count` / `x` / `y` / `tag` / `text` |
| `hover` | 悬停网页元素 | `locator`(必填) / `intervalMs` | `found` / `count` / `tag` / `text` / `x` / `y` |
| `focus` | 聚焦网页元素 | `locator`(必填) / `intervalMs` | `focused` / `tag` / `count` |
| `type` | 填写网页输入框 | `locator`(必填) / `text` / `clearFirst` / `intervalMs` | `value` / `tag` / `count` |
| `press` | 网页按键 | `key`(必填) / `locator` / `intervalMs` / `follow` | `key` / `tag` / `defaultPrevented` |
| `select` | 选择下拉选项 | `locator`(必填) / `value`(必填) / `intervalMs` | `value` / `text` / `index` / `count` |
| `check` | 勾选网页控件 | `locator`(必填) / `checked` / `intervalMs` | `checked` / `tag` / `text` / `count` |
| `scroll` | 滚动网页 | `locator` / `to` / `intervalMs` | `scrolled` / `x` / `y` / `tag` |
| `upload` | 上传网页文件 | `locator`(必填) / `paths`(必填，一行一个，≤48 MB) / `intervalMs` | `count` / `names` / `totalBytes` |
| `download` | 下载网页文件 | `locator`(必填) / `index` / `intervalMs` | `path` / `bytes` / `id` / `state` / `url` |
| `wait` | 等待网页状态 | `condition` / `locator` / `value` / `intervalMs` | `done` / `count` / `text` / `url` / `elapsedMs` / `lastReason` |
| `waitResponse` | 等待网页响应 | `urlContains` / `status` / `tab` / `intervalMs` | `url` / `status` / `method` / `type` / `elapsedMs` |
| `getText` | 读取网页文本 | `locator`(必填) / `index` / `intervalMs` | `text` / `values` / `count` |
| `getValue` | 读取网页值 | `locator`(必填) / `intervalMs` | `value` / `count` |
| `getAttribute` | 读取网页属性 | `locator`(必填) / `attribute`(必填) / `property` / `intervalMs` | `value` / `values` / `count` |
| `getCount` | 数网页元素 | `locator`(必填) | `count` / `found` |
| `getHtml` | 读取网页 HTML | `locator` / `outer` / `maxChars` / `intervalMs` | `html` / `length` / `truncated` / `tag` / `count` |
| `script` | 执行网页脚本 | `code`(必填) / `world` / `awaitPromise` / `follow` | `result` / `json` |
| `screenshot` | 网页截图 | `target`(visible/element/full) / `locator`(仅 element) / `format` / `quality` / `outputPath` | `path` / `width` / `height` / `bytes` / `target` |
| `pick` | 拾取网页元素（等人） | `session` / `tab` | `locator` / `css` / `matches` / `tag` / `text` / `id` / `className` / `candidates` |
| `getCookies` | 读取网页 Cookie | `url` | `cookies` / `count` / `url` |
| `setCookie` | 写入网页 Cookie | `name`(必填) / `value` / `url` / `domain` / `path` / `sameSite` / `secure` / `httpOnly` / `expirationDays` | `cookie` / `name` |
| `deleteCookies` | 删除网页 Cookie | `name`(必填) / `url` | `removed` / `name` |
| `extractList` | 提取网页列表 | `itemLocator`(必填) / `fields`(必填 JSON) / `limit` | `items` / `count` / `total` |
| `fillForm` | 填写网页表单 | `fields`(必填 JSON) | `filled` / `missing` / `count` |

- 「打开网页」的「前台 / 后台」：后台 = `tabs.create({active:false})`，不切换你正在看的标签、不把窗口抬到前台；
  留空 / 跟随设置 = 用设置里的「打开网页默认后台」。`open` 的新窗口 / `newWindow` 仍然是前台窗口——名字就是「新建窗口」。
  后台打开要求扩展 ≥ 1.6.2（旧扩展不按运行记当前标签，会直接报 `precondition`，免得后续步骤打到你的页面上）。
- `status` / `attach` / `open` / `newWindow` / `listTabs` / `close` 和三个 Cookie 操作没有 `tab`；其余带 `tab` 的操作都能选填
  `tab`（`listTabs` 的输出里看 id）；留空才走「本次运行记住的标签 → 活动标签」。
- 点击 / 按键 / 脚本打开的新标签页（`target=_blank` / `window.open`）：默认把上一个活动标签还回去——
  弹窗不抢你正在看的页面，窗口也不抬，后续步骤留在原标签。勾了「跟随新标签页」（`follow`）才跟到新页面：
  如果你正看着被点的那个页面，新标签会接上，让你一直看到过程；动作在后台标签上跑时，新标签也留在后台。
  `follow` 也能由变量决定（运行时取到 true / false）。跟随要求扩展 ≥ 1.6.3，旧扩展会直接报 `precondition`。
- 留空 `tab` = **这一次运行**里最近由「打开网页」/「切换标签页」选中的标签（扩展记在 `storage.session`，
  service worker 被回收也不丢；浏览器重启才清；按根运行 id 分组，子动作和父动作共用一份）。
  这一次运行里没记过，才用窗口的活动标签；上一次运行留下的标签不会被顺走。所以后台标签不需要每一步都填 tab。
- 后台标签上的输入走调试协议：悬停、键盘输入本来就正常；Chrome 不给隐藏页面送「按下 / 抬起」，
  所以点击前会临时打开焦点模拟（`Emulation.setFocusEmulationEnabled`），页面按「已聚焦」跑，
  但标签 / 窗口都不动——冒烟里 `isTrusted`、`:hover`、输入真的落页都有断言。
- 「网页截图」在目标标签不在前台时改走调试协议（`Page.captureScreenshot`），不再先把标签 + 窗口拉到前台；
  「拾取网页元素」需要人看着点，目标标签不在前台就直接按 `precondition` 失败。
- MCP 的 `ltools_browser_open` 也跟随「打开网页默认后台」这个设置。
- `open` 勾「新标签页」时，浏览器只剩后台进程、一个窗口都没有也会开一个新窗口：
  `tabs.create` 失败后再确认 `windows.getAll` 是 0 个窗口，才改走 `windows.create`
  （Chrome 在这种状态下报 `No current window`）；其它失败照原样抛出。
  不勾「新标签页」仍是「当前标签页跳转」——目标是最近打开的标签（没有才用活动标签），没有活动标签页就按 `precondition` 失败。
- `wait` 的六种条件：`exists` / `visible` / `hidden` / `text` / `url` / `count`。
  **超时只把 `done` 置 false，不中断动作**；`lastReason` 输出最后一次没达成的原因（不可见 / 被遮挡 /
  文本不包含 / 地址不包含 / 数量不符等），要按失败处理就在步骤上配「失败时停止 / 重试」。
- 点击 / 悬停 / 按键 / 输入优先走真实输入（见上）；`InputMode = synthetic` 时退回合成事件，
  合成按键只覆盖 Ctrl/Cmd+A 全选、Tab 切换焦点、Escape 失焦、输入框里 Enter 提交表单。
  `cdp` 模式下浏览器不支持 / 开发者工具占用会直接按 `precondition` 失败，不会悄悄换实现。
- `press` 的 `defaultPrevented` 只在合成事件下有意义；真实输入不回传页面是否拦截。
- 真实输入要求元素可编辑且是文本类输入（`text` / `search` / `email` / `url` / `tel` / `password` /
  `number`、`textarea`、contenteditable）；日期 / 颜色 / 单选 / range 等 `auto` 退回原生 setter，
  `cdp` 模式按 `precondition` 失败。
- `getHtml` 默认最多 20 万字符、上限 400 万；超过会截断并输出 `truncated = true`。
- `reload` / `back` 的 `waitLoad` 会等地址变化或页面重新进入 complete，避免把旧页的
  complete 当加载完成。
- `session` 留空 = 当前连接；没有就按设置里的默认浏览器从发现文件里挑一个。
  会话按管道名区分，浏览器重启 / 换 profile 不会串。
- `timeoutMs`：`0` = 用该操作旧默认值（元素类用设置里的默认超时），`-1` = 一直等（按停止热键结束），正数 = 毫秒。
  单次命令本身另有 15 秒上限；整体等待在单元里循环，按 `ctx.Wait` 走。
- 点击 / 取值是命中类：找不到就是这一步失败；等待类超时语义见上（`wait` 为 `done=false`，`waitResponse` 为 `timeout`）。
- 打开网页 / 切换标签页会记住「当前标签」；后续留空 tab 的步骤默认打到它（没有才用窗口的活动标签）。

- 截图：`visible` 用 `tabs.captureVisibleTab`；`element` 滚动到视口后按 DPR 裁剪；
  `full` 优先用调试协议 `Page.captureScreenshot` + `captureBeyondViewport` 按块截取，不滚动页面；
  浏览器不支持（Firefox / 开发者工具占用 / `synthetic`）时退回逐屏滚动拼接。滚动拼接受
  `captureVisibleTab` 2 次/秒限制，每帧之间等 1 秒；两种方式都限制 20000 CSS 像素高、1 亿像素。
  图存数据根 `browser/shots/`（或参数指定的文件 / 目录）。
  整页截图只处理窗口滚动：内部滚动容器（`overflow:auto` 的列表）仍只能截到当前可见区域；
  `position: fixed` 元素在分块边界可能重复出现。调试协议整页截图不滚动页面，依赖滚动懒加载的
  图片可能没加载；需要时先 `scroll` 到底再截。要完整截取内部容器需要后续做容器级拼接。
- 上传：分片发送（每片 512 KB，规避 Native Messaging host→扩展 1 MB 单帧上限），
  内容脚本按 `uploadId` 攒起来，最后一次性构造 `DataTransfer` 并派发 `change`；
  不需要调试端口，单次总量限制 48 MB。
- 下载：点击后扩展只等「下载开始」，完成状态由 LTools 侧轮询 `downloads.get`，停止热键能打断。
- Cookie：`url` 留空用最近打开的标签（没有才用活动标签）；值按原样输出，不会写日志。
- 列表：`fields` 是 JSON 文本（编辑器按 JSON 高亮），键 = 输出字段，值 = 相对选择器；`a@href` 读属性，
  空字符串读元素文本。某个字段的相对选择器非法时按 `precondition` 报错，并写明字段键与选择器。
- 表单：`fields` 是 JSON 文本（编辑器按 JSON 高亮），键 = 选择器，值 = 内容；自动识别输入框 / 下拉 /
  复选框，失败字段进 `missing`，一个都没填上才按失败处理，报错列出全部缺失键（有界前 5 条）。
- 等响应：扩展用 `webRequest.onCompleted` 记最近 300 条响应；`waitResponse` 从命令开始时按序号等，
  地址 / 状态码匹配就返回，超时按 `timeout` 失败。

## 6. 安装

`Features/Browser/BrowserInstaller`：

1. 从 `LTools.exe` 旁边的 `browser-extension/`（发布态 = 数据根下 `app/` 内；开发时回退到仓库根）复制到 `browser/extension/`；
   同时生成 Firefox 副本 `browser/extension-firefox/`（`background.scripts` + gecko id）。
2. 把 `LTools.BrowserHost.exe` 及其运行依赖复制到
   `%LOCALAPPDATA%\LTools\browser-host\<版本>\`（数据根之外；版本取宿主 exe 版本，同版本已存在就跳过，
   先写同级临时目录再整体改名）。自包含发布（`PublishBrowserHost` / `release.yml` 的 self-contained 口径）
   按 `LTools.BrowserHost.deps.json` 声明的 runtime / native 资产一并复制，副本才能独立运行。
3. 在 `browser/native-host/` 写 `chrome/edge/brave/vivaldi/chromium.json`（`allowed_origins`）与
   `firefox.json`（`allowed_extensions`）；`path` 指向**副本**里的
   `%LOCALAPPDATA%\LTools\browser-host\<版本>\LTools.BrowserHost.exe`，不指向程序目录 `app/`；
   Chrome 系只允许固定扩展 ID。
4. 在 `HKCU\Software\<浏览器>\NativeMessagingHosts\com.lazyst.ltools.browser` 写 manifest 路径——
   **不需要管理员**。
5. 在副本目录写 `browser-host.json`（`dataRoot`），Host 启动时据此找数据根（不再写进程序目录 / 数据根）。
6. 用户在浏览器扩展页打开「开发者模式」→「加载已解压的扩展程序」→ 选 `browser/extension/`。
   扩展 ID 由 `manifest.key` 固定，升级 LTools 后扩展版本变化仍点到扩展页点「重新加载」，
   不用重新注册 Host。

**升级时自动换副本**：LTools 每次启动在 `HookDispatcher.Start()` 之后把
`BrowserInstaller.RefreshHostAtStartup` 投到线程池（不占启动主线程、不拖后钩子安装），内部调用
`EnsureHost()`。没装过浏览器桥（没有任何 Native Host manifest）时只做一次存在性检查，不复制任何东西；
已安装时比较程序目录 `app/` 里宿主 exe 的版本与 `%LOCALAPPDATA%\LTools\browser-host\` 下的副本：版本相同且副本存在
就不重复拷贝，版本变化才把新版本复制到新版本目录、覆盖已有 manifest 的 `path` 指向新副本（不新建第二份
manifest），并刷新副本里的 `browser-host.json`。刷新失败只记日志，不改已有 manifest，不影响启动路径。
`EnsureHost`、`Install`、`Uninstall` 共用同一把跨进程部署锁（`browser-host.lock` 文件锁）：
后台正在拷贝 / 写 manifest 时用户点「安装 / 修复扩展」会等锁释放后再接着做，不会写打架。
点「安装 / 修复扩展」也会走同一套副本逻辑。

**旧副本清理**：复制好当前版本后（以及之后每次 `EnsureHost`），遍历 `browser-host/` 下除当前版本外的
目录并尽力 `Directory.Delete`；目录或文件正被浏览器连着的旧宿主占用时删不掉就跳过、不报错、不阻塞，
留在下次启动再清。卸载浏览器桥时也会尽力清理所有副本目录。

设置 →「连接 → 浏览器连接」页提供：允许动作控制浏览器的开关（`Enabled`）、默认浏览器、默认超时、
**输入方式**、**站点白名单**、**安装 / 修复扩展**、**打开扩展目录**、**打开扩展页**、**重新检测**、**卸载**。
状态会显示扩展副本版本、注册了哪些浏览器、哪些 Host 正在跑；副本版本比随包版本旧时提示
「有新版本，点『安装 / 修复扩展』」，浏览器里加载的扩展版本与随包版本不一致时提示「到扩展页点重新加载」。
`BrowserInstaller` 还提供 `Status()`、`EnsureHost()`、`Uninstall()`、`OpenExtensionsPage()` 供其它入口复用。

## 7. 多浏览器 / 多 Profile / 右键菜单

- Chromium 系（Chrome / Edge / Brave / Vivaldi / Chromium）各写自己的
  `HKCU\Software\<浏览器>\NativeMessagingHosts\...`，扩展 ID 固定。
- Firefox：安装器额外生成 `browser/extension-firefox/`（`background.scripts` +
  `browser_specific_settings.gecko.id = ltools@lazyst.local`），Native Host manifest 用
  `allowed_extensions`，注册到 `HKCU\Software\Mozilla\NativeMessagingHosts\...`。
  Firefox 里用 `about:debugging#/runtime/this-firefox` 临时加载（或自行签名打包）。
- 多 Profile：扩展从 `identity.getProfileUserInfo` 取邮箱，只把哈希前缀写进握手（不落邮箱），
  发现文件的 `profile` 因此能区分同一浏览器的不同 Profile；`browser` 的 attach 操作可以按 `profile` 选。
  Firefox 没有这个 Chrome API，所有 Profile 都报 `default`（只支持单 Profile）。
- 右键菜单只有「LTools：拾取网页元素…」：进入同一套拾取器并预选右键元素。原来的「复制元素定位器」
  直连入口已移除——它没有交互和视觉反馈，和拾取器重复。
- 扩展面板显示三段状态：浏览器 / 本地桥（Native Messaging 长连接）/ LTools（BrowserHost 当前有没有
  管道客户端，按需连接，空闲显示「等待动作连接」）。上次拾取存在 `chrome.storage.local` 的 `lastPick`，
  可复制定位器或 CSS；剪贴板被拒时角标显示 `!`，结果仍在，重开面板可手动复制。
- 浏览器名由 UA + `navigator.brave` 判断（Firefox / Edg / Brave / Vivaldi / OPR），Host 写进发现文件，LTools 按名字挑会话。

## 8. 配置

`Config/SettingsFile.Browser`（`configs/settings.json` 的 `Browser` 段，运行期同步到 `AppState.Browser`）：

| 字段 | 默认 | 含义 |
| --- | --- | --- |
| `Enabled` | `false` | 是否允许动作控制浏览器 |
| `DefaultBrowser` | `auto` | `auto` / `chrome` / `edge` / `brave` / `vivaldi` / `chromium` / `firefox` |
| `DefaultTimeoutMs` | `5000` | 元素等待的默认超时 |
| `InputMode` | `auto` | `auto` = 优先真实输入，失败退回合成事件；`synthetic` = 只用合成事件；`cdp` = 只用真实输入 |
| `AllowedHosts` | `*` | 允许操作的站点：换行分隔，`*.example.com` 含子域，`*` = 不限制；`file:` 需显式写 |
| `OpenInBackground` | `false` | 「打开网页」默认在后台打开（不抢焦点）；单个步骤用「前台 / 后台」覆盖 |
| `PickAutoJump` | `false` | 动作编辑器「拾取网页元素」弹窗的自动跳转开关（切到浏览器，结束切回编辑窗口）；下次打开沿用 |

站点白名单由扩展按当前标签 URL 执行（每条命令随 `allowedHosts` 下发）：
`page.navigate` / `tabs.create` 先查目标地址，导航完成后再查最终地址；标签页列表只返回白名单内的标签。
它只拦 LTools 发起的命令，不阻止页面自己跳转（要拦跳转得用 `webRequest` 取消请求）。

## 9. 测试

- L1 / L2 在 `--selftest`：`[browser]` 组（定位器、帧往返、发现文件、安装器、宿主副本按版本落盘 /
  同版本不重拷 / 升级换新清旧 / 旧目录占用跳过 / 宿主 exe 版本与主程序一致、假 Host 的请求 / 超时 / 断线、
  单元声明，以及拾取器的定位器参数契约 / 链路往返 / 执行器开始 / 取消 / 超时）。
  `--filter browser` 只跑这一组。
- L3 真浏览器：`tests/BrowserSmoke`。
  ```powershell
  dotnet build -p:NoWin32Manifest=true
  cd tests\BrowserSmoke; dotnet build -v q; dotnet run --no-build
  ```
  临时数据根 + 临时 profile 启动浏览器，本地 `TcpListener` 测试站（不访问外网），
  用真 `ActionEngine` 跑 P0 + M2 + M4 + M7 + M8 的断言：状态 / 连接 / 打开 / 新窗口 / 点击 / 填写 / 按键 /
  悬停 / 下拉 / 勾选 / 滚动 / 等待 / 取文本 / 取值 / 取属性 / 计数 / 取 HTML / 标签页 / 刷新 / 后退 /
  截图（视口 / 元素 / 整页）/ 上传 / 下载 / Cookie / 列表提取 / 批量表单 / 等响应 / 拾取元素（点击 / 滚轮切父 + Enter /
  Esc 取消 / 右键预选）/ 只读工具（地址 / 标题 / 属性 / 尺寸 / 页面大纲 / 字段提取）/ 直连导航与标签页 / 关标签 / 断开，
  并验真实输入的 `isTrusted`、CSS `:hover`、整页高度、`synthetic` 回退，以及找不到元素时失败性质是 `timeout`。
  另有「后台标签」一节：前台 A + 后台 B 对照，验点击 / 输入 / 悬停 / `isTrusted` / 视口截图都不抢焦点，
  跨运行不沿用上一个运行的标签，关掉后回落到活动标签，设置「默认后台」也生效；
  还有「弹窗」一节：默认不跟随（弹窗压回后台、用户标签不动）、看着被点页面时跟随会接上新标签、
  后台标签上的跟随不抢视图、显式 tab 不受当前标签影响。默认用 Edge：
  - Chrome 137+ 不再接受 `--load-extension`（开发者模式加载不受影响），冒烟默认 Edge；
    要试 Chrome 传 `chrome` 参数。
  - 会临时写 HKCU 的 Native Messaging 项，结束还原；`keep` 参数保留临时目录与浏览器。
  - Firefox 只做安装器 / manifest 的 L1 断言：本机 / CI 不一定装了 Firefox，不能作为门禁。
- 不在 GitHub CI 跑 L3：托管 runner 没有交互桌面，扩展加载不稳定。

## 10. 示例与发布

- 示例动作：`LTools.example.json` 里的「网页标题」= `browser` 的 open 操作（example.com）+ `ui.toast`（读标题）。
  第一次运行前先在设置 → 连接 → 浏览器连接里启用、安装并加载扩展。
- 发布：`dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -o publish/app`
  会在 `app/` 里带上 `LTools.BrowserHost.exe` 与 `browser-extension/`；`PublishBrowserHost` 有断言守着。
  根部入口启动器另用 `dotnet publish Launcher\LTools.Launcher.csproj ... -o publish` 发布（见 [build.md](build.md)）。
- 测试矩阵：
  - L1 / L2：`--selftest --filter browser`，CI 门禁。
  - L3：`tests/BrowserSmoke`，本机 Edge（Chrome 137+ 只支持开发者模式加载）。
  - L4 / L5：连续 20 次、扩展重载、Host 崩溃恢复、干净用户安装，发布前人工 / 自托管 runner 跑。
- Firefox 的扩展副本与 Native Host manifest 由安装器生成；没有安装 Firefox 的机器只验 L1，
  不要把 Firefox 真机用例塞进 CI。
