# 局域网共享

一句话：**本机和手机 / 别的电脑之间收发文字与文件；只装 LTools 的一端就能开，另一端用浏览器。**

## 1. 配置

`configs/settings.json` 的 `Share` 段（`Core/Share/ShareOptions.cs`）：

| 字段 | 说明 |
| --- | --- |
| `Port` | 默认 18767 |
| `Running` | 服务是否在跑（窗口隐藏也继续） |
| `Inbound` | `allow` 自动接收 / `confirm` 每次确认 / `block` 一律 403 `paused` |
| `InboxDir` | 收到的文件存哪，空 = `<数据根>/share/inbox`（绝对路径） |
| `MaxUploadMb` | 单文件上限，默认 200 |
| `RequireToken` / `Token` | 地址变成 `/s/<token>`；令牌 16 位小写十六进制 |

- 数据：`share/items.json`（发出去的清单）+ `share/files/` + `inbox/`（对方发来的）。`share/` 不进备份。
- `ShareStore.UseInbox` 是改收件目录的唯一入口（`PartialDir` 跟着走）；界面「选…」先 `CheckInboxDir` 探可写。
- 整个收件目录里的文件对方都能下载，界面上要写明。

## 2. 服务

`Core/Share/ShareServer.cs`（Kestrel，`http://0.0.0.0:<port>`；共享就是给局域网用的，不是只绑本机）。
默认关闭：`Running=false` 时 `Apply` / `Stop` 不进 Kestrel 启动路径，UiHost 不加载 ASP.NET Core / Kestrel；
打开后从启动即监听。

| 路由 | 作用 |
| --- | --- |
| `GET /` / `GET /s/{token}` | 浏览器页面 |
| `GET /api/state` | 清单 + 设置摘要 |
| `GET /api/raw/item/{id}` / `GET /api/raw/inbox/{name}` | 下载原件 / 收件箱文件（支持 `Accept-Ranges`） |
| `POST /api/text` | 发一段文字（只进 `inbox/`，不进「发出去的」） |
| `POST /api/upload/init` | 开始上传（返回 `uploadId` 与已存在的 `offset`，可续传） |
| `POST /api/upload/append` | 追加分片 |
| `POST /api/upload/finish` | 收尾并校验 `sha256` |
| `GET /api/upload/pending` | 查未完成上传 |

- 只服务清单内 / 收件箱内的路径（防穿越）。
- 令牌校验用定长比较；`RequireToken` 且路径不在 `/s` 下时返回提示页，不带令牌 401。
- `Inbound = block` 一律 403；`confirm` 时 `/api/text` 与 `/api/upload/init` 先弹确认框（一次只问一个，
  排队 20 秒、单次 60 秒，对端断开就收框），**允许之前不写一个字节**；允许后把 `uploadId` 记进本进程许可表，
  `append` / `finish` 只认表里的（续传 / 重试不反复问），重启清空。
  **别在 Kestrel 回调里直接开模态框**；确认框无 Owner、自己置顶。

## 3. 界面

`Views/ShareWindow`（窗口在宿主）：

- 左栏：接收开关 / 端口 / 收件方式 / 收件目录 / 大小上限 / 令牌；输入框发文字。
- 右栏：两组列表（已发出 / 已收到），每行带时间（今天 `HH:mm`，跨天 `MM-dd HH:mm`）。
- 每组各有「批量管理」：按行键记勾选（1 秒轮询重建不冲掉），删除先确认；发出的删 = 移出清单，
  收到的删 = 删文件。勾选集合别按行下标存。
- 拖文件进窗口 = 发送（窗口在 asInvoker 宿主里，OLE 直通）。
- 关闭窗口不停止共享（服务继续跑，下次唤起会重建窗口）；关窗就是关这一个窗口——宿主只管进程，
  面板 / 截图 / 设置都住在里面，关一个窗不会把它们带走。宿主只跟主程序的 `stop` 意图退出。

## 4. 动作单元

归「LTools 功能」，键 `ltools.share*`（服务与窗口都在宿主，单元一律经 `share.*` 链路转过去）：

- `ltools.shareStatus` 只读：运行 / 端口 / 带令牌的访问地址 / 收件目录 / 清单数量。
- `ltools.shareToggle` 开 / 关服务（`toggle` / `on` / `off`），状态记进设置。
- `ltools.shareSendFiles` 把一批文件加进「已发出」（`copy` = 复制进 `share/files/`，否则原地共享）。
- `ltools.shareSendText` 把文字加进「已发出」（落盘文件名可指定）。
- `ltools.shareList` 列「已发出」或「已收到」；`ltools.shareRemove` 按 id（已发出）/ 文件名（已收到）删。
- `ltools.shareWaitIncoming` 等对方发来新文件：只看这一步开始后收件箱里新出现的，超时 `done = false`
  （不中断动作），轮询走 `ctx.Wait`，停止热键能停。
- `ltools.shareConfigure` 改接收方式 / 端口 / 上限 / 令牌 / 收件目录；`keep` 或留空 = 不改。
  非法值在落盘之前就拒绝。

## 5. 浏览器端

`Assets/Share/index.html`：选文件 = 只进待发送，点唯一的「发送」才上传；已发送 / 已收到两栏 + 时间口径一致。

## 6. 硬约束

- 别改回「选完就上传」。
- 接收档位只有 `ShareInbound` 三档，不认旧的布尔 `AllowInbound`，不留迁移器。
- 新增接口要同步页面、`ShareSmoke` 与安全边界（路径 / 大小 / 令牌 / 确认）。
- 验证：`tests/ShareSmoke`（真 Kestrel + 真窗口 + 真拖放；`--uihost` 验跨进程）。
