# Web 应用（ui.web）

一个 `ui.web` 单元 = 一份 HTML 片段 + 事件表 + 数据映射。执行器里的 `WebAppHost` 托管它，
本机浏览器打开，页面上的按钮 / 表单事件回到**当前动作**里的子动作。

这不是「HTTP 服务器单元 + Web 界面单元」两个模块：一个单元定义一个应用，服务是运行时宿主。

## 1. 单元

| 参数 | 说明 |
| --- | --- |
| `ui` | 必填。只写 body 里的片段，不要 `html` / `head` / `body`（外壳负责）。 |
| `data` | 界面键=变量名，一行一个；也可以写 JSON 对象。留空 = 动作变量按同名带进去。与 `ui.xaml` 同一份规则（`UiDataMap`）。 |
| `dataScope` | `session`（默认）= 每个浏览器会话一份数据；`shared` = 应用级共享，状态变化推给所有已登录页面。 |
| `auth` | `password`（默认）= 访问密码；`none` = 无密码。密码首次 `serve` 自动生成，存在 `api/web.json`。 |
| `mode` | `serve`（默认）启动并等关闭；`close` 只关掉同 key 的应用。 |
| `key` | 应用 key；留空 = 当前动作 Id。只允许 `[A-Za-z0-9_-]{1,64}`（它同时是 URL 段）。 |
| `open` | `serve` 成功后用默认浏览器打开本机地址。 |

输出：`url`（本机地址）、`appId`（实际 key）、`lanUrls`（未接局域网时为空）、
`closed`（关闭后 true）、`result`（关闭时快照，只有 `shared` 作用域有内容）。

`serve` 会一直等应用关闭：停止热键 / 托盘停止 / `close` 模式 / 同 key 的新应用替换都会唤醒它。
等待期间走 `WaitForUser`，不计运行时长，也不会被判成慢步骤。

## 2. 页面指令

| 属性 | 作用 |
| --- | --- |
| `data-lt-event="名字"` | 声明事件名；它同时是事件 API 的路径段。 |
| `data-lt-action="sub:子动作"` | 事件调当前动作里的子动作。 |
| `data-lt-action="action:动作id"` | 事件启动另一个动作（**还没接上**，调用返回 501）。 |
| `data-lt-action="set:键=值"` | 直接改数据，不调动作。 |
| `data-lt-action="close"` | 关闭当前应用。 |
| `data-lt-action="close:key"` | 关闭指定 key 的应用。 |
| `data-lt-bind="键"` | 把数据写到元素文本 / 表单值；`data-lt-bind="."` 表示列表项自身。 |
| `data-lt-repeat="键"` | 列表模板：按数据里的列表克隆子元素。 |
| `data-lt-disabled` | 静态禁用，不注册事件。 |

规则（注册应用时校验，失败就是这一步的前置条件错误）：

- `data-lt-event` 与 `data-lt-action` 必须成对；事件名 `[A-Za-z0-9_-]{1,64}` 且唯一。
- 不认识的 `data-lt-*` 指令直接报错，防止写错名字静默失效。
- 不允许内联 `<script>`、`on*=` 属性、`javascript:` 链接；页面交互只走指令。
- 片段上限 2 MB。

## 3. 事件与数据

- 浏览器把点击 / 提交 / 变化转成 `POST /app/<key>/event`，body 只有 `{ event, values, control }`。
- **客户端不能传 handler、子动作 id、动作 id**：服务端只在自己解析出来的事件表里查名字。
- 事件进会话的串行队列（与 `ui.xaml` 共用 `UiEventSession`）：同一应用不会并发改状态。
- 子动作的输入从会话数据同名带入（页面刚提交的表单值先并进本次状态）；输出合并回会话数据，
  再推给页面（SSE）。`set:` 同样只改当前作用域的数据。
- `shared` 作用域下所有会话读写同一份数据，仍然串行执行。

## 4. 路由

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/app/<key>/` | 应用页；没登录给登录页 |
| GET | `/app/<key>/runtime.js` | 内置运行时（不用前端框架） |
| GET | `/app/<key>/style.css` | 基础样式 |
| POST | `/app/<key>/login` | 表单登录，成功写会话 Cookie |
| POST | `/app/<key>/logout` | 清会话 |
| GET | `/app/<key>/state` | 当前会话数据 + 角色 |
| POST | `/app/<key>/event` | 浏览器事件（要 CSRF 头） |
| GET | `/app/<key>/events` | SSE：`data` / `closed` |

`/app/<key>` 少了斜杠会 302 到带斜杠的地址；只补这一层，`/state` 这类子路径不改写。

## 5. 安全默认值

- 总开关默认关（`api/web.json` 的 `enabled`）；关着时 `ui.web` 直接前置条件失败，不偷偷起服务。
- 只绑 `127.0.0.1`；Host 必须是 `127.0.0.1` / `localhost` / `::1`。
- 会话 Cookie：`HttpOnly` + `SameSite=Strict` + `Path=/app/<key>`；HTTPS 时带 `Secure`。
- POST 事件要 `X-LTools-CSRF`（页面壳里的 meta 由 runtime 带），还校验同源 `Origin`。
- 默认需要密码；密码只存 PBKDF2 编码（`api/web.json`，文件受 ACL 保护，永不进备份）。
- 限速：普通请求 120 次 / 10 秒 / IP；登录 5 次 / 分钟 / IP + 应用。
- 响应头：`no-store`、`nosniff`、`X-Frame-Options: DENY`、CSP（`script-src 'self'`、`frame-ancestors 'none'`）。
- 登录 / 事件 / 拒绝都写 `api/web-audit.jsonl`（1 MB 轮转），不记密码与令牌。

## 6. 生命周期

- 第一个应用注册时起 `WebAppHost`；最后一个应用关掉时停服务（端口默认 `18768`，避开本地接口 `18767`）。
- 同 key 重跑：旧实例关闭、旧会话全部失效，新定义生效。
- 动作异常 / 停止：`finally` 里关应用，不留孤儿服务。
- 服务起不来（端口被占等）：注册失败，`ui.web` 报前置条件错误，不假装成功。

## 7. 还没接上

这些是排期里后面的层，写在这里避免误以为已经有：

- 局域网绑定与 HTTPS（现在是只绑本机、纯 HTTP）。
- 多用户账号（`auth=users`）、只读角色界面（服务端已按角色拦，单元暂不开放该选项）。
- `action:` 事件（有写法校验，调用返回 501）。
- 应用 manifest、应用级 API 令牌（第三方程序调用事件）。
- 管理器窗口 / 链路命令（设置页看不到运行中的应用，密码要直接看 `api/web.json`）。
- 定时 `tickMs`、自定义 JS / CSS、多页。

## 8. 冒烟

```powershell
dotnet build -p:NoWin32Manifest=true
cd tests\WebAppSmoke; dotnet build -v q; dotnet run
```

真起 Kestrel、真登录、真点事件、真收 SSE；覆盖登录 / CSRF / 事件白名单 / 数据回写 /
`shared` 作用域 / 关闭后 404。不进 CI（要开监听端口）。
