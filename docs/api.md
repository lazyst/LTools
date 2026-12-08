# 本地接口（HTTP / SSE）

一句话：**执行器上只绑 `127.0.0.1` 的本机 HTTP 入口；默认关闭，开了 `AllowExec` 才能启动 / 停止动作。**

## 1. 开关与配置

设置 →「AI 接入」页里的「本地接口」卡片：

- **启用本地接口**（`Enabled`）：服务监听，可读运行状态与事件。
- **允许接口启动 / 停止动作**（`AllowExec`）：`POST /api/exec` 与 `POST /api/runs/{id}/stop`；默认关。

配置在 `<数据根>/api/api.json`（`Core/Api/ApiSettings`）：

| 字段 | 默认 | 说明 |
| --- | --- | --- |
| `enabled` | false | 是否监听 |
| `allowExec` | false | 是否允许写操作 |
| `port` | 18767 | 避开 MCP 18766 / Quicker 18765 |
| `token` | `la_…` | 首次读取自动生成；只显示打码，可重置 |

`api/` **永不进备份**（见 [storage.md](storage.md)）：令牌进备份等于交出管理员动作执行权。令牌存明文 + 文件 ACL，
不提 DPAPI——提权可能换管理员账户，DPAPI(CurrentUser) 会让宿主解不开。

## 2. 认证

除 `/api` 外所有请求都要带：

```http
Authorization: Bearer la_...
```

也接受 `X-LTools-Token`。比较是定长的；日志 / 回执 / 审计只出现打码形态。

服务只接受环回地址与 `Host: 127.0.0.1 / localhost / ::1`；请求体上限 1 MB；POST 必须是
`Content-Type: application/json`（空 POST 除外，比如停止运行）；同一来源 10 秒最多 120 次请求，超出回 429 + `Retry-After`；
不开 CORS。`GET /api` 是唯一不要令牌的地址，只回名字与版本。

## 3. 路由

### `POST /api/exec`

```json
{ "action": "<动作 Id>", "variables": { "name": "value" }, "wait": false }
```

- `variables` 只接受目标动作声明为 `direction=input` 的变量，未声明直接 400；没传的输入变量用动作自己的默认值。
- 固定 `NeedsAsk=false`、`Notify=false`：不会弹参数框，也不会写运行提示。
- 常驻动作拒绝（409）：接口不负责拉起永不结束的运行。
- 准入被拒（独占 / 队列满 / 并发满）返回 409。
- `wait=true` 最多等 60 秒；到点返回 202 + `runId`。等待发生在这次请求自己的线程上，Kestrel 仍接别的请求；
  客户端断开只取消等待，不默认停运行。

返回：`{ "runId": "run-…", "status": "running" | "queued" }`；`wait` 完成时返回运行摘要。

### `GET /api/runs`

最近 100 个运行（活动 + 最近结束）。

### `GET /api/runs/{id}`

单个运行；找不到 404。

### `POST /api/runs/{id}/stop`

停这一次运行并级联它的子运行（排队中的也能停：撤掉排队项并立即置为 `cancelled`）。
需要 `AllowExec`；返回 `{ "runId": "...", "stopped": true }`。

### `GET /api/events`（SSE）

```text
event: started | queued | finished | cancelled
data: { "runId": "...", "status": "...", "stopReason": "...", ... }
```

每 15 秒发一行 `: ping`；慢客户端用有界队列（256）丢旧事件，不拖住服务。

## 4. 示例

```bash
curl -s -X POST http://127.0.0.1:18767/api/exec \
  -H "Authorization: Bearer la_xxx" \
  -H "Content-Type: application/json" \
  -d '{"action":"01J...","wait":false}'

curl -N http://127.0.0.1:18767/api/events \
  -H "Authorization: Bearer la_xxx"
```

## 5. 威胁模型与硬约束

- 同用户的本地进程拿到令牌 = 可以执行管理员动作；ACL 只挡其他用户，**不宣称强隔离**。
- 默认关闭；`AllowExec` 与 `Enabled` 分开；只绑环回；不提供 `allowRemote`。
- 不提供「创建 / 修改动作」入口：接口只能启动已存在的动作。
- 审计 `api/audit.jsonl`：方法 / 目标 / 结果 / 耗时 / 远端，**绝不写令牌**；超过 1 MB 重开一份。
- 关停照 MCP：`ApiHost.Stop` 只排后台，绝不在 UI 线程 / 链路线程等。

## 6. 实现位置

- `Core/Api/ApiSettings`：配置与令牌。
- `Features/Api/ApiHost`：Kestrel 宿主、路由、SSE、审计。
- `Core/Link/ApiLinkHost` / `ApiBridge`、`Features/Api/ApiControl`：设置页经链路读写执行器。
- `App.xaml.cs`：启动 `ApiHost.Apply`，退出 `ApiHost.Stop`。
- `tests/ApiSmoke`：真 Kestrel + HttpClient 的端到端冒烟（不进 CI）。

## 7. 和 Web 应用事件 API 的区别

`ui.web` 也有一个 HTTP 入口（`/app/<key>/...`，见 [web.md](web.md)），但它**不是**本地接口：

- 服务不同：`WebAppHost`（端口默认 18768）只托管动作自己定义的页面，不提供 `/api/exec`。
- 凭据不同：Web 应用用会话 Cookie + CSRF（或后续的应用级令牌），不接受本地接口的 `la_` 令牌；
  反过来本地接口也不认会话 Cookie。
- 能力不同：Web 应用只能调用**页面声明过的事件**（子动作 / `set:` / `close`），不能按动作 Id 任意执行。
- 开关不同：`api/web.json` 的总开关与本地接口的 `enabled` 互不影响。

两边的配置都在 `api/` 下，都受同一套 ACL、`no-store`、审计与限流约束。
