# 技能：本机 HTTP 服务（server.http）

> 检索别名：HTTP 服务 · server.http · 路由 · 口令 · loopback · 子动作 · 静态文件

## 何时用

- 要让同机的浏览器页面 / 别的程序点一下就回到动作：`server.http`。
- 要给手机 / 局域网看页面，且能接受口令：`scope=lan`。
- 只要发一个请求 / 下载一个文件：`web.request` / `web.download`，不要起服务。

## Checklist

1. 路由每行 `路径:方法:子动作`，路径用正则并锚定 `^…$`。
2. 子动作先在本动作 `subActions` 里建好；输入用 `Path` / `Method` / `QueryDict` / `Body` / `Form`。
3. 子动作声明 `RespBody` / `ContentType` / `StatusCode` 输出；默认 200 + HTML。
4. 口令放进动作输入变量（`direction: input`），请求带 `X-Token` 或 `?token=`。
5. 默认 `scope=loopback`；要局域网再改 `lan`，并确认防火墙。
6. 静态文件放 `staticDir`；未命中路由才回落，路径越界会被拒绝。
7. 常驻步骤：`timeoutMs = -1`，停止热键收尾；端口占用是 `precondition`。

## 硬规则

- 口令必填，空口令整步失败；不要把口令写进动作默认值或变量默认值。
- 请求在服务线程串行处理；子动作里不要起自己的线程再调 `lt.Actions.CallSub`。
- 子动作必须是同一动作的 `subActions`（或全局子动作）；找不到整步失败。
- 局域网会把这个动作暴露给同网段：只做用户明确要求的事，别默认开 `lan`。
- 不引脚本裸开 `HttpListener`；需要自定义协议才用 `script.csharp`。

## 参数模板

```json
{ "tool": "ltools_staging_patch", "arguments": { "draftId": "<id>", "patch": [
  { "op": "add", "path": "/steps/-", "value": {
    "unit": "server.http",
    "in": {
      "port": 18770,
      "password": { "var": "口令" },
      "routes": "^/hello$:GET:hello",
      "scope": "loopback",
      "timeoutMs": -1
    }
  } }
] } }
```

## Not for

- 不是对外网站 / 公网服务：只做本机或局域网，公网用真正的 Web 服务器。
- 不是本地接口（`api/api.json`）：那个给 agent / 本机程序读运行，不是动作步骤。
- 不是 WebSocket / 上传大文件：用脚本或外部服务。
