> 检索别名：HTTP · web.request · web.download · server.http · headers · body · 超时 · 状态码
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：HTTP 请求与下载

## web.request

| 参数 | 怎么填 |
| --- | --- |
| `url` | 完整 `http(s)://…`；本机服务写 `http://127.0.0.1:<端口>/…` |
| `method` | `get` / `post` / `put` / `patch` / `delete` / `head` |
| `headers` | 每行 `名: 值`；也接受 JSON 对象。Cookie 用 `Cookie: a=1; b=2` |
| `body` | 文本或 JSON；`contentType` 决定发送时的类型（`application/json` 等） |
| `timeoutMs` | `0` / `-1` = 不限制，其余 1–600000；超时性质 `timeout` |
| `json` | 勾上时把响应按 JSON 解析，输出 `value` / `list` / `object` |

输出：`text`（原文）、`status`（HTTP 状态码）、`json`（解析后的值，勾了 json 才有意义）、
`headers`（响应头）、`found`（是否拿到响应）。

- 非 2xx 不会自动失败：先看 `status`，要当失败就 `flow.if` + `flow.stop`。
- 需要登录态 / Cookie 的站点优先用 `browser.*`（复用会话），不要手拼 Cookie。

## web.download

- `url` 404 → `notFound`；其它非 2xx → `precondition`；超时 → `timeout`。
- `folder` 是保存目录；同名文件会自动改名，不覆盖。
- 大文件分块写盘，每块走执行器的迭代检查，停止热键能中断。

## 安全边界

- 不要把令牌 / 密码写进动作默认值；需要就让用户运行时填（`direction: input`）。
- 默认只访问用户给的地址；本机服务用 `127.0.0.1`，别监听 `0.0.0.0`。
- `server.http` 是长驻步骤：默认 loopback + 口令（D1 落地后见 docs/action-units.md）。
