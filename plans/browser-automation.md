# LTools 浏览器自动化（浏览器扩展方案）

> 状态：M0–M6 全部实现（见 `docs/browser.md`）。
> 目标：控制用户**正在使用**的 Chrome / Edge（已登录、已装扩展、已开标签），做稳定、可维护、可诊断的网页自动化。

## Steps

- [x] M0 方案冻结：扩展 ID、Native Host 注册表、协议、测试站
- [x] M1 闭环：扩展 + BrowserHost + LTools 桥 + P0 单元
- [x] M2 核心单元：输入、等待、取值、标签页、滚动、下拉、勾选
- [x] M3 安装体验：设置页、安装 / 修复 / 卸载、连接状态
- [x] M4 进阶能力：截图、上传、下载、Cookie、元素拾取、列表提取、批量表单
- [x] M5 多浏览器：Brave / Vivaldi / Firefox、多 Profile、右键菜单
- [x] M6 文档与发布：示例动作、知识包、测试矩阵、发布包

## 1. 目标与原则

**目标**

- 用用户当前浏览器的登录态工作，而不是另开一个隔离浏览器。
- 动作里能稳定完成：打开页面、点击、填写、等待、取值、执行脚本、截图、上传、下载、Cookie。
- 失败时能说清楚：连的哪个浏览器、哪个标签、哪个 frame、元素匹配几个、为什么失败。
- 普通用户从安装到跑通第一条动作不超过三步。

**原则**

- 扩展做能力，LTools 做编排：扩展负责标签页与 DOM，LTools 负责变量、条件、循环、重试、日志、AI、MCP。
- 一个动作单元一种语义：不照搬 Quicker `sys:chromecontrol` 的单模块 + 操作类型。
- 进程边界不破：浏览器和 BrowserHost 都是普通权限，提权执行器只做客户端。
- 测试先行：每个单元先有可重复的本地测试页与断言，再接进动作。
- 不做「猜」：选择器、frame、标签页都必须显式解析并输出匹配数量。

## 2. 总体架构

```text
LTools.exe（提权，动作执行器）
   │  命名管道（高完整性 → 低完整性，可连）
   ▼
LTools.BrowserHost.exe（普通权限，新增，随包）
   │  Native Messaging（stdin/stdout，4 字节长度 + JSON）
   ▼
浏览器扩展（MV3，随包，用户本地加载）
   │  chrome.tabs / chrome.scripting / chrome.cookies / chrome.downloads
   ▼
用户正在用的 Chrome / Edge / Brave / Vivaldi
```

| 层 | 负责 | 不负责 |
| --- | --- | --- |
| 扩展 | 标签页、DOM 查询 / 点击 / 输入、等待、取值、截图、Cookie、下载、上传、元素拾取 | 变量、条件、重试、日志、AI |
| BrowserHost | Native Messaging 编解码、管道转发、多浏览器发现、大结果落盘、生命周期 | 业务语义 |
| LTools | 动作单元、参数校验、超时 / 取消、失败分类、会话选择、配置、安装 | 直接碰页面 |

## 3. 扩展设计

### 3.1 清单与权限

- `manifest_version: 3`。
- 固定扩展 ID：`manifest.key` 写 RSA 公钥（DER SPKI 的 base64），保证 Native Host 的 `allowed_origins` 永远匹配。
- 权限：`tabs`、`scripting`、`debugger`、`storage`、`nativeMessaging`、`cookies`、`downloads`、`contextMenus`（P3）。
  `debugger` 只用于真实鼠标键盘与整页截图；Firefox 副本生成时去掉。
- `host_permissions: ["<all_urls>"]`；设置页提供本地站点白名单，扩展侧按 URL 过滤。
- `content_scripts`：`<all_urls>`、`document_idle`、`ISOLATED` world；只注入轻量代理，重活按需 `executeScript`。
- 图标：16 / 32 / 48 / 128。

### 3.2 连接与生命周期

- service worker 启动时 `chrome.runtime.connectNative("com.lazyst.ltools.browser")` 持有长连接。
- 断线自动重连；命令到来时若未连接，先重连再发。
- 握手：`{method:"hello", params:{version, browser, profile}}`；版本不匹配时 LTools 提示「重新加载扩展」。
- 若实测 MV3 休眠丢消息，增加 `offscreen` document 持有 port（Chrome / Edge 116+），service worker 只做转发。
- 所有命令带 `id`；取消命令 `{method:"cancel", params:{id}}`。

### 3.3 页面代理（content script）

提供稳定原语，全部返回 JSON：

- `find(locator, index, strict)` → `{found, count, rect, tag, text, value, visible, enabled, frameId}`
- `click(locator, button, clickCount)` → `scrollIntoView` + 原生鼠标事件
- `type(locator, text, clearFirst, delayMs)` → focus + 清空 + 逐字输入
- `press(key)`、`select(locator, value)`、`check(locator, bool)`、`hover`、`focus`
- `getText`、`getAttribute`、`getValue`、`getHtml`、`getCount`、`getRect`
- `wait(condition, locator, text, pattern, timeoutMs)` → MutationObserver + 轮询
- `script(code, world)` → `ISOLATED` 默认，`MAIN` 可访问页面 JS 变量
- `upload(input, files)` → `DataTransfer` 构造 `File`，派发 `change` / `drop`
- `pick()` → 覆盖层高亮，点选返回选择器

### 3.4 定位器

统一一个 `locator` 字符串，LTools 侧解析成 `{by, value, index}`：

```text
css=.order-row >> nth=2
xpath=//button[text()="保存"]
text=登录
text~=登录
role=button[name="保存"]
testid=submit
```

- 默认 `css=`。
- `>> nth=N` 选第 N 个（从 1 开始）。
- `strict=true` 时多匹配直接失败；默认取第一个并输出 `count`。
- 不跨步骤缓存元素句柄，每步重新定位。

### 3.5 选择器生成（拾取器）

优先级从稳到弱：

1. `id`（唯一且不像随机串）
2. `data-testid` / `data-test` / `data-qa`
3. `name` / `aria-label` / `placeholder`
4. 稳定文本（`text=`，长度 2–40，排除纯数字 / 时间）
5. CSS 路径 + `:nth-of-type`

生成后当场验证 `querySelectorAll(selector).length === 1`；不唯一就加索引或往上一层。拾取器支持滚轮切换父子节点、回车确认、Esc 取消。

### 3.6 等待与事件

- 页面加载：`webNavigation.onCompleted` / `tabs.onUpdated status=complete`。
- 元素等待：content script 轮询 + MutationObserver，每次短返回，LTools 侧循环，保证停止热键能打断。
- 网络空闲（P3）：扩展转发 `webRequest` 事件，LTools 侧聚合。
- 不在扩展里做长阻塞（service worker 会被回收）。

### 3.7 多浏览器 / 多 Profile

- 每个浏览器实例启动自己的 BrowserHost；Host 写 `数据根/browser/hosts/<pid>.json`（管道名、token、浏览器名、profile、启动时间）。
- LTools 扫描发现文件，按默认浏览器或用户选择连接。
- 同一浏览器多 Profile 用 profile 名区分。
- 同一标签页的操作按 `tabId` 串行。

## 4. BrowserHost

- 新项目 `BrowserHost/LTools.BrowserHost.csproj`（`WinExe`、asInvoker、无窗口），与 `UiHost` 同一套发布方式。
- Native Messaging：
  - 读 stdin：4 字节小端长度 + UTF-8 JSON；写 stdout 同理。
  - 大结果（截图 / HTML）由 Host 分片接收并落盘到 `数据根/browser/shots/` 或 `downloads/`，只回路径。
- 管道服务端：
  - 管道名 `LTools.Browser.<pid>.<random>`，token 写发现文件。
  - 协议：长度前缀 + JSON；命令 / 响应 / 事件。
- 生命周期：
  - 扩展 `connectNative` → 浏览器启动 Host。
  - Host 启动管道服务端 → 写发现文件。
  - 扩展 port 断开 / LTools 退出 → Host 清理发现文件并退出。
  - 无连接超时自动退出，避免孤儿进程。
- 安全：
  - Native Host manifest 只允许固定扩展 ID。
  - 管道 token 校验；发现文件只写数据根。
  - 不落页面内容日志。

## 5. LTools 侧

### 5.1 目录与配置

- `AppPaths.BrowserDir = 数据根/browser`：
  - `extension/`：随包扩展的副本。
  - `native-host/`：Native Host manifest。
  - `hosts/`：发现文件。
  - `shots/`、`downloads/`：临时产物。
- `SettingsFile` 新增浏览器段：
  - `Enabled`（默认 false，避免无提示控制浏览器）
  - `DefaultBrowser`（`auto` / `chrome` / `edge` / `brave` / `vivaldi`）
  - `AllowedHosts`（默认 `*`；扩展侧按当前标签域名执行）
  - `DefaultTimeoutMs`（默认 5000）
- `.gitignore` 加 `/browser`；`browser/` 不进备份白名单。

### 5.2 桥与会话

- `Features/Browser/BrowserHostRegistry.cs`：扫描 / 校验发现文件，连接优先级。
- `Features/Browser/BrowserBridge.cs`：命令、响应、超时、取消、断线重连。
- `Features/Browser/BrowserSessions.cs`：会话表、默认会话、标签页绑定。
- `Features/Browser/BrowserLocator.cs`：定位器解析与校验。
- `Features/Browser/BrowserInstaller.cs`：复制扩展、写 manifest、写注册表、打开目录、状态检测、卸载。

### 5.3 动作单元执行规则

- `timeoutMs` 走 `Timeouts.FromArgs`：`0` 试一次、`-1` 一直等、默认 5000。
- `locator` 必填；`index` 默认 1；`strict` 默认 false。
- 找不到 / 不可见 / 不可点：`ActionErrors.NotFound`（命中类失败）。
- 等待超时：`ActionErrors.Timeout`，`done=false`。
- 扩展没连 / 站点未授权 / 标签页已关：`ActionErrors.Precondition`。
- 点击 / 输入 / 上传进 `InputGate`，与宏回放串行；`script` 不进。
- 所有轮询走 `ctx.Wait` + `ctx.EnterIteration`，停止热键可打断。

## 6. 动作单元

分类新增「浏览器」，排在「网络」后；图标 `globe`。

### P0 · 闭环（M1）

| key | 名称 | 关键参数 | 输出 |
| --- | --- | --- | --- |
| `browser.status` | 浏览器状态 | — | browsers / count |
| `browser.attach` | 连接浏览器 | browser / profile | session / version |
| `browser.open` | 打开网址 | url / newTab / waitLoad / timeoutMs | tab / url / title |
| `browser.click` | 点击网页元素 | locator / button / clickCount / timeoutMs | found / count / rect |
| `browser.getText` | 读取网页文本 | locator / index / timeoutMs | text / count |
| `browser.script` | 执行网页脚本 | code / world / awaitPromise / timeoutMs | result / json |
| `browser.closeTab` | 关闭标签页 | tab | closed |
| `browser.close` | 断开浏览器 | session | closed |

### P1 · 核心自动化（M2）

`browser.type`、`browser.press`、`browser.wait`、`browser.getAttribute`、`browser.getValue`、`browser.getHtml`、`browser.getCount`、`browser.listTabs`、`browser.activateTab`、`browser.newWindow`、`browser.hover`、`browser.scroll`、`browser.select`、`browser.check`、`browser.focus`、`browser.reload`、`browser.back`。

### P2 · 常用增强（M3–M4）

`browser.screenshot`、`browser.upload`、`browser.download`、`browser.getCookies`、`browser.setCookie`、`browser.deleteCookies`、`browser.pick`、`browser.extractList`、`browser.fillForm`、`browser.waitResponse`。

### P3 · 最好用形态（M5）

- 网页列表可视化配置：选列表 → 字段 → 预览 → 生成步骤。
- 表单扫描与模板生成。
- 操作录制 → 步骤。
- 右键菜单触发动作。
- Firefox（WebExtensions + Native Messaging）。

## 7. 安装与升级

设置 → 浏览器自动化：

1. **安装 / 修复扩展**：复制随包扩展目录到 `数据根/browser/extension/`，写 Native Host manifest，写注册表（HKCU，无需管理员）。
2. 打开资源管理器到扩展目录；尝试打开 `chrome://extensions`，失败则复制地址并提示。
3. 三步图文：开启开发者模式 → 加载已解压的扩展程序 → 选择该目录。
4. 轮询 `browser.status`，连上后显示「已连接 Chrome · 扩展 v1.0.0」。
5. **打开扩展目录** / **修复注册** / **卸载** / **重新检测**。
6. 升级 LTools 后比较扩展版本，提示在扩展页点「重新加载」。

注册表路径：

| 浏览器 | 键 |
| --- | --- |
| Chrome | `HKCU\Software\Google\Chrome\NativeMessagingHosts\com.lazyst.ltools.browser` |
| Edge | `HKCU\Software\Microsoft\Edge\NativeMessagingHosts\com.lazyst.ltools.browser` |
| Brave | `HKCU\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.lazyst.ltools.browser` |
| Vivaldi | `HKCU\Software\Vivaldi\NativeMessagingHosts\com.lazyst.ltools.browser` |
| Chromium | `HKCU\Software\Chromium\NativeMessagingHosts\com.lazyst.ltools.browser` |
| Firefox | `HKCU\Software\Mozilla\NativeMessagingHosts\com.lazyst.ltools.browser` |

## 8. 安全与隐私

- Native Host 只接受固定扩展 ID；管道带 token。
- 扩展权限显式列出；站点白名单在扩展侧过滤。
- 不记录输入内容、Cookie 值、页面正文到日志；错误只记 locator / URL / 元素数量。
- `browser.script` 标记为高风险；AI 生成的动作仍走采纳确认。
- 上传只允许参数列出的本机文件，不把路径写进页面 DOM。
- 开发者模式扩展的提示照实说明，不隐藏。

## 9. 测试策略（稳定可靠）

测试的目标不是「跑通一次」，而是**同一断言在任何机器、任何顺序、连续多次都成立**。所有测试用例必须能独立运行、独立清理、失败时留下证据。

### 9.1 测试分层

| 层 | 跑在哪 | 覆盖 | 门禁 |
| --- | --- | --- | --- |
| L1 纯逻辑 | `--selftest`（CI） | 定位器、选择器生成、协议编解码、发现文件、超时/取消、错误映射、安装器路径 | 必须全绿 |
| L2 fake host | `--selftest`（CI） | 本地命名管道 + 假扩展：请求/响应/事件/断线/超时/取消 | 必须全绿 |
| L3 真浏览器 | `tests/BrowserSmoke`（本地 / 自托管 runner） | Chrome / Edge 加载扩展，跑真实页面操作 | 发布前必须全绿 |
| L4 稳定性 | `tests/BrowserSmoke --stress` | 连续 20 次、多标签、多浏览器、扩展重载、Host 崩溃恢复 | 发布前必须无 flaky |
| L5 安装验收 | 干净 Windows 用户 / 脚本 | 安装 → 加载扩展 → 连接 → 跑示例 → 卸载 | 每个大版本一次 |

GitHub 托管 runner **不跑 L3**：无桌面会话、开发者模式扩展加载不稳定、Chrome 策略不可控。L3/L4 用本地脚本或 `workflow_dispatch` + 自托管 runner。

### 9.2 L1 纯逻辑断言

- 定位器：
  - `css=` / `xpath=` / `text=` / `text~=` / `role=` / `testid=` / 无前缀默认 css。
  - `>> nth=N` 解析；`N=0`、负数、超大值、重复 nth 报错。
  - 空 locator、只有前缀、超长（> 4096）、控制字符、Unicode、引号转义。
  - 多 `>>` 链、含 `=` 的文本值、含 `|` 的属性值。
- 选择器生成：
  - id / testid / aria-label / placeholder / 文本 / 路径 六条优先级。
  - 随机 id（含长数字、UUID）不被优先采用。
  - 生成后必须唯一；不唯一时加 `nth-of-type`。
  - 同一 DOM 连续生成 100 次结果稳定。
- 协议：
  - 4 字节小端长度 + UTF-8；空消息、最大消息、超限消息。
  - 坏 JSON、缺 `id`、重复 `id`、未知 `method`。
  - 分片消息按序重组；分片丢失/乱序报错。
  - 版本不匹配的握手被拒绝。
- 发现文件：
  - 多 host、坏文件、过期文件、token 不匹配、重复 pid。
  - 目录不存在 / 无权限时给出明确错误。
- 超时 / 取消：
  - `0` 只试一次、`-1` 一直等、默认 5000。
  - 取消后不再回调；重复取消幂等。
  - 取消能打断等待中的 `browser.wait`。
- 错误映射：
  - 扩展错误码 → `NotFound` / `Timeout` / `Precondition`。
  - 未知错误码不猜，落 `ActionErrors.KindOf` 的兜底。
- 安装器：
  - 扩展复制路径、版本比较、注册表键名、扩展 ID 计算。
  - 注册表写入用临时键测试，不碰真实 HKCU。

### 9.3 L2 fake host 场景

本地起一个命名管道服务端，模拟 BrowserHost；用脚本化响应覆盖：

| 场景 | 断言 |
| --- | --- |
| 正常请求 | LTools 发出的 JSON 字段、顺序、id 正确 |
| 延迟响应 | 超时前成功；超时后返回 `Timeout` 且不再回调 |
| 断线 | 连接断开后自动重连；重连期间的命令失败为 `Precondition` |
| 取消 | 发 `cancel` 后扩展不再回结果，LTools 在 500ms 内退出 |
| 事件 | Host 推事件，LTools 会话状态更新 |
| 大结果 | 分片落盘后只回路径，文件内容完整 |
| 坏消息 | 坏 JSON / 缺字段不崩溃，记日志并返回明确错误 |

### 9.4 L3 真浏览器冒烟

`tests/BrowserSmoke`：

- 用 `--user-data-dir=<临时>` + `--load-extension=<数据根/browser/extension>` 启动 Chrome / Edge。
- 打开本地测试站（`tests/BrowserSmoke/site/`，`HttpListener` 起随机端口），不访问外网。
- 每个用例前：清空标签页、重置扩展 storage、重新加载页面；用例后：关标签、清临时文件。
- 失败自动保存：截图、页面 HTML、控制台日志、LTools 日志、Host 日志，放到 `logs/browser-smoke/<case>/`。
- 单用例预算 < 10 秒；整套 < 5 分钟。

测试站必须覆盖：

| 页面 | 覆盖 |
| --- | --- |
| `basic.html` | 静态按钮、输入框、下拉、复选、链接、隐藏元素、禁用元素 |
| `dynamic.html` | 1 秒后出现 / 消失的元素、文本变化、列表追加 |
| `frames.html` | 主 frame + iframe + 嵌套 iframe |
| `shadow.html` | open shadow root、slot、嵌套 shadow |
| `form.html` | 表单、contenteditable、文件输入、拖放区 |
| `download.html` | 点击下载、延时下载、404 下载 |
| `cookies.html` | 设置 / 读取 / 删除 Cookie |
| `list.html` | 表格 / 卡片列表、分页、加载更多 |
| `big.html` | 5000 个元素、长页面、滚动加载 |

### 9.5 L3 用例矩阵（至少）

| 单元 | 正向 | 失败 / 边界 |
| --- | --- | --- |
| `browser.status` | 无扩展时返回空并提示安装 | Host 存在但扩展未连 |
| `browser.attach` | 选 Chrome / Edge、选 profile | 不存在时 `Precondition` |
| `browser.open` | 新标签、当前标签、重定向、等待加载 | URL 非法、超时、标签被关 |
| `browser.click` | css / xpath / text / role / testid、nth、iframe | 不存在、不可见、被遮挡、禁用 |
| `browser.type` | 清空、追加、中文、contenteditable、延迟 | 只读、隐藏、焦点丢失 |
| `browser.press` | Enter / Tab / Esc / Ctrl+A | 页面无焦点、组合键非法 |
| `browser.wait` | 出现、消失、可见、文本、URL、属性、数量 | 超时 `done=false`、页面跳走 |
| `browser.getText` | innerText、隐藏元素、多个值 | 不存在、跨 frame |
| `browser.getAttribute` | attr / prop、布尔属性 | 属性不存在返回空 |
| `browser.script` | string / number / bool / object / array / null、Promise、异常 | 语法错误、超时、CSP、MAIN/ISOLATED |
| `browser.select` / `check` | 下拉、复选、单选 | 非表单元素、值不存在 |
| `browser.scroll` | 元素滚动、页面滚动、滚动加载 | 不可滚动 |
| 标签页 | 列出、激活、新窗口、关闭后操作 | 关闭后 `Precondition` |
| `browser.screenshot` | 视口、元素、整页 | 标签页不可见 |
| `browser.upload` | input[type=file]、拖放区 | 文件不存在、控件拒绝 |
| `browser.download` | 立即、延时、取消 | 404、超时、目录不可写 |
| Cookie | 读、写、删、跨域限制 | 无权限、SameSite |
| `browser.pick` | 生成唯一选择器、滚轮父子切换 | 取消、点不到元素 |

### 9.6 L4 稳定性 / 回归

- 同一组 L3 用例连续跑 20 次，失败率必须为 0。
- 多标签：开 10 个标签，分别点击 / 取值，互不串页。
- 多浏览器：Chrome + Edge 同时连接，默认浏览器切换正确。
- 扩展重载：在扩展页点「重新加载」，LTools 在 5 秒内恢复连接。
- Host 崩溃：任务管理器结束 BrowserHost，下一次命令自动重连或明确失败。
- 浏览器重启：重启后标签页失效，操作返回 `Precondition`，不崩溃。
- 长页面 / 大 DOM：5000 元素页面 `find` 在 200ms 内返回。
- 停止热键：长等待中按停止，500ms 内退出，扩展侧没有残留命令。
- 内存：连续 100 次取值，Host 与扩展内存不持续增长。

### 9.7 测试纪律

- 不用 `Thread.Sleep` 猜页面加载；用轮询断言（带上限）。
- 不依赖外网、公共站点、动态广告；所有页面本地可控。
- 每个用例独立 profile / 标签 / 管道；不共享可变状态。
- 测试数据固定；随机只用于隔离（临时目录、端口、管道名）。
- 失败必须留下可复现信息；不允许「重跑就过」长期存在。
- flaky 用例隔离并标注，修复前不得进入发布门禁。
- 断言失败信息包含：期望、实际、locator、URL、标签页、截图路径。

### 9.8 发布门禁

每个里程碑必须同时满足：

1. `dotnet build` 0 错 0 警。
2. `LTools.exe --selftest` 全绿（含 L1 + L2）。
3. `tests/BrowserSmoke` 对应段全绿。
4. L4 连续 20 次无 flaky（M2 起）。
5. 安装验收通过（M3 起）。
6. 文档与知识包同步（M6）。

## 10. 里程碑与验收

| 里程碑 | 内容 | 测试门槛 |
| --- | --- | --- |
| **M0 方案冻结** | 本文档、扩展 ID / key、注册表路径、协议、测试站骨架 | 评审通过 |
| **M1 闭环** | 扩展 + BrowserHost + 桥 + `status/attach/open/click/getText/script/closeTab/close` | L1 + L2 + L3 八条核心用例连续 3 次全绿 |
| **M2 核心** | type/press/wait/getAttribute/标签页/滚动/下拉/勾选 | L3 矩阵每单元正向 + 失败；L4 连续 20 次 |
| **M3 安装体验** | 设置页、安装/修复/卸载、连接状态、错误提示 | 干净环境 3 步内连上；安装验收脚本通过 |
| **M4 进阶** | 截图、上传、下载、Cookie、pick、extractList、fillForm | 专项用例 + 失败证据检查 |
| **M5 多浏览器** | Brave/Vivaldi/Firefox、多 Profile、右键菜单 | 浏览器矩阵逐项全绿 |
| **M6 发布** | 文档、示例动作、知识包、发布包 | 全部门禁 + 发布包实测 |
| **M7 真实输入** | `chrome.debugger` 真实鼠标键盘、CSS `:hover`、`captureBeyondViewport` 整页截图 | L3 受信任事件 + `:hover` + 整页高度；`synthetic` 回退 |
| **M8 网页元素拾取器** | 编辑器「拾取网页元素…」取值器、扩展面板 / 右键共用拾取器、Host 连接状态回执 | L1 参数契约 + 链路往返；L2 执行器开始 / 取消 / 超时；L3 滚轮切父 + Enter / Esc / 右键预选 |

## 11. 风险与对策

| 风险 | 对策 |
| --- | --- |
| 开发者模式扩展被 Chrome 提示 / 禁用 | 文档写清；提供「修复 / 重新加载」；P3 考虑商店包 |
| MV3 service worker 休眠 | 长连接 + 断线重连；必要时 offscreen 保活 |
| 固定扩展 ID 丢失导致 Host 拒绝 | key 固化在扩展 manifest；安装器校验 ID |
| 页面 CSP 阻止脚本 | DOM 操作用 ISOLATED world；`MAIN` 仅 `browser.script` 显式选择 |
| iframe / shadow DOM | P1 支持 frameId；shadow DOM 用 JS 穿透 |
| 上传控件拒绝 DataTransfer | P2 用 `chrome.debugger` 的 `DOM.setFileInputFiles` 兜底 |
| 多浏览器 / 多 Profile 发现冲突 | 发现文件 + 随机管道名 + profile 名，不猜 |
| 大结果超过 Native Messaging 上限 | Host 分片接收并落盘，只回路径 |
| GitHub CI 无法稳定加载扩展 | L3/L4 本地或自托管 runner；CI 只跑 L1/L2 |

## 12. 工作量

- M1：3–4 天
- M2：2–3 天
- M3：2 天
- M4：4–5 天
- M5：5–7 天
- M6：2–3 天

总计约 **3 周**（完整工作日；业余会拉长）。每个里程碑独立验收，避免「全做完才知道行不行」。
