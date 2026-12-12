# 本机 HTTP 服务（server.http）

> 读法：整篇 ≤1,400 字符；读完再动手，中途只查被指向那一节。
> 适用：server.http / 路由 / 口令 / 子动作 ｜ 不适用：单次请求 → `web.request`；公网 → 不支持。

## 何时用 / 不用

- 用：同机页面 / 别的程序点一下就回到动作；给手机 / 局域网看页面（`scope=lan`）。
- 不用：只发请求 / 下载 → `web.request` / `web.download`。

## 形态 {#shape}

```text
server.http port=18770 password=${口令} routes="^/hello$:GET:hello" scope="loopback" timeoutMs=-1
```

- 常驻步骤：`timeoutMs=-1`，停止热键收尾。
- 未命中路由回落 `staticDir`，再没有就 404。

## 写入参数 {#params}

- `routes` 每行 `路径:方法:子动作`；路径是 .NET 正则，建议 `^…$` 锚定，不含查询串；方法逗号分隔，`*` = 任意。
- 子动作是本动作 `subActions` 的 id（或全局子动作）；找不到整步失败。
- 子动作输出：`RespBody`、`ContentType`（默认 `text/html`）、`StatusCode`（默认 200）。
- 口令必填；请求带 `X-Token` 或 `?token=`，否则 401；`loopback` 只绑 127.0.0.1。

## 写法

```text
[action] name="本机问好接口"
[variables]
var 口令: text = "" @direction=input
[steps]
server.http port=18770 password=${口令} routes="^/hello$:GET:hello" scope="loopback" timeoutMs=-1
[sub hello]
[variables]
var RespBody: text = "" @direction=output
[steps]
flow.set name="RespBody" value="<h1>你好</h1>"
```

- 子动作必须是同一动作的 `subActions`（或全局子动作）。
- 令牌 / 密码不写进动作默认值，用 `direction: input`。

## 坑与修法 {#fix}

- 空口令整步失败；不要写默认口令。
- 请求在服务线程串行处理；子动作里不要另起线程再调 `lt.Actions.CallSub`。
- 打开 `lan` 前确认动作只做用户明确要求的事。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- 服务常驻：用 `ltools_http` 调一次 `http://127.0.0.1:端口/hello?token=…`，`run_stop` 收尾。

## 自检 / 停

- 路由锚定；子动作输出键声明为 output；默认 loopback。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 单次请求 → `fields/http`；整套 Web 应用 → 不支持。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
