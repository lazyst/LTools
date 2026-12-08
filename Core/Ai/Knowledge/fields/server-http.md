> 检索别名：server.http · 本机 HTTP · 路由 · 口令 · loopback · 静态文件 · 子动作

# 字段：server.http 路由与口令

## 路由

`routes` 每行 `路径:方法:子动作`：

- `路径`：.NET 正则（建议 `^…$` 锚定），匹配 URL 的 path 部分，不含查询串。
- `方法`：`GET` / `POST` / …，逗号分隔；`*` = 任意方法。
- `子动作`：本动作 `subActions` 里的 id（或全局子动作）；找不到整步失败。

```
^/hello$:GET,POST:hello
^/api/users/\d+$:GET:getUser
^/hook$:POST:hook
```

## 子动作输入 / 输出

输入对象：`Path` / `Method` / `QueryString` / `QueryDict` / `Body` / `Form` / `Files`。

子动作声明为 `output` 的变量回给服务：

| 输出 | 默认 |
| --- | --- |
| `RespBody`（也认 `body` / `text`） | 空 |
| `ContentType` | `text/html; charset=utf-8` |
| `StatusCode` | 200 |
| `Headers` | 暂不写回（CORS 由服务统一加） |
| `Processed` | 备用，不参与响应 |

## 口令与范围

- 口令必填；请求要带 `X-Token: <口令>` 或 `?token=<口令>`，否则 401。
- `scope=loopback`（默认）只绑 `127.0.0.1`；`scope=lan` 绑所有网卡，口令仍必填。
- 端口被占用 = `precondition`；未命中路由回落 `staticDir`，再没有就 404。
- 长驻到停止热键 / `timeoutMs`；每轮走 `ctx.Wait`，请求在服务线程串行处理（`ctx.Call` 的线程约束）。
- 打开 `lan` 前先确认动作可做的事；不要把口令写进动作默认值，用 `direction: input`。
