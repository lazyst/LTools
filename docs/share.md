# 局域网共享

一句话：**主机（运行 LTools 服务的一端）与连接端（浏览器页面）之间收发文本与文件；仅在主机端安装 LTools，连接端使用浏览器。**

## 1. 配置

`configs/settings.json` 的 `Share` 段（`Core/Share/ShareOptions.cs`）：

| 字段 | 说明 |
| --- | --- |
| `Port` | 默认 18767（有效范围 1024–65535） |
| `Running` | 服务是否运行（窗口关闭后继续运行） |
| `Inbound` | `allow` 自动接收 / `confirm` 每次确认 / `block` 一律 403 `paused` |
| `InboxDir` | 接收文件保存目录，空 = `<数据根>/share/inbox`（绝对路径） |
| `MaxUploadBytes` | 单文件上限（**字节**，`long`），默认 `4294967296`（4 GiB）；`0` = 不限，负数非法；没有旧的 4096 MB 硬顶，也不设整批总量上限 |
| `RequireToken` / `Token` | 地址变为 `/s/<token>`；令牌为 16 位小写十六进制 |
| `DeviceName` | 主机端临时昵称；空 = 使用机器名；最长 40 字符。仅用于显示来源，**不作为安全认证依据** |

- 数据：`share/items.json`（主机「发送」清单）+ `share/received.json`（接收清单，记录 name / size / mtime / dir / 来源 client + 临时昵称 / receivedAt）+ `share/files/` + `inbox/`（默认的「接收目录」）。`share/` 不参与备份；`Share` 偏好本身在 `configs/settings.json` 随完整备份，导入 / 重读时宿主经 `ShareServer.Apply` 同步（运行中且端口不变则原地热更新）；`SharePeerRegistry` 仅在内存，重启即清空。
- `ShareStore.UseInbox` 是更换接收目录的唯一入口（`PartialDir` 随之切换）；界面「更改…」先经 `CheckInboxDir` 探测可写性。
- **暴露范围**：浏览器列表与 `/api/raw/inbox/{name}` 只识别 `share/received.json` 中登记在当前 `InboxDir` 下且文件仍存在的条目；自定义目录内原有的其他文件既不会列出，也无法下载。首次建立清单时，仅将默认 `inbox/` 中既有文件登记为「未知连接端」（保留升级前已接收文件）；自定义目录首次建立清单不扫描目录。重名自动追加 ` (2)`。
- 浏览器连接端的身份是持久 `clientId`（存入 localStorage）；请求携带 `X-Share-Client` 与临时昵称头 `X-Share-Device`（昵称按 UTF-8 经 `encodeURIComponent` 编码，HTTP 头仅允许 ASCII；主机解码后清洗）。原生 `<a download>` / `<img>` 导航无法带自定义头，改由页面 `rawUrl` 附带查询参数 `client`、`device`（`encodeURIComponent`，保留令牌参数 `k`）；主机优先请求头、其次查询参数，清洗与长度限制同请求头，仅用于显示、不作鉴权。
- 主机端与连接端各有临时昵称：主机端默认机器名，可在窗口设置页修改；连接端首次打开且本地无昵称时，默认生成「形容词的名词」随机昵称（自写 48 个形容词 × 40 个名词，写入 localStorage；已有本地昵称保持原样，不迁移），可在页面右上角修改或点「换一个」。首次同步用主机 `/api/state` 的 `peers` 对自动默认名避重（只比对其它 `clientId`，排除当前 `peers` 其它名字，最多重试 8 次，仍冲突则接受），手动保存立即清除自动标记，手动同名保留。主机只在**内存注册表**（`SharePeerRegistry`）中记录连接端昵称，重启服务或退出即清空；刷新、页面重载、断线重连不改变连接端本地昵称；历史接收记录保留当时昵称快照。**昵称与来源仅用于界面显示，不可作为安全认证依据**。

## 2. 服务

`Core/Share/ShareServer.cs`（Kestrel，`http://0.0.0.0:<port>`；共享服务用于局域网，不是仅绑定本机）。
默认关闭：`Running=false` 时 `Apply` / `Stop` 不进入 Kestrel 启动路径，UiHost 不加载 ASP.NET Core / Kestrel；开启后自启动起监听。
- **来源网络**：服务端不按来源 IP 拒绝或放行；任何能连到端口的请求都直接进入令牌与业务处理。限制访问范围由用户在防火墙、路由或网络配置中自行控制，或在设置中开启访问令牌。

| 路由 | 作用 |
| --- | --- |
| `GET /` / `GET /s/{token}` | 浏览器页面 |
| `GET /api/state` | 清单 + 设置摘要（含 `deviceName`、`maxUploadBytes`、`uploadLimitText`、`freeBytes`、`freeText`、`peers`；`freeBytes` / `freeText` 为主机接收目录所在磁盘剩余空间，读取失败为 `0` / `未知`；接收的条目带 `from` / `fromClientId`） |
| `GET /api/raw/item/{id}` / `GET /api/raw/inbox/{name}` | 下载原件 / 接收清单内文件（支持 `Accept-Ranges` 与单段 Range，返回 206；inbox 仅认清单；`preview=1` 只预览，不建任务、不写 `Content-Disposition`） |
| `POST /api/text` | 发送文本（仅进入接收清单，不进入「发送」；记录来源昵称） |
| `POST /api/upload/init` | 开始一次文件接收（返回 `uploadId`、新生成的 `sessionId` 与已存在的 `offset`，可续传；同一 `uploadId` 重新 `init` 生成新会话并替换旧接收任务）；按 `MaxUploadBytes` 校验，`0` 不限；超限返回 `413` JSON `{ ok:false, error:"too_large", limitBytes, limitText }`；主机残留记录存在时返回 `409 { error:"residual" }` |
| `POST /api/upload/append` | 追加分片（必须带匹配当前会话的 `sessionId`；旧会话 / 未初始化返回 `409 stale`，主机残留返回 `409 residual`，已取消返回 `409 cancelled`；超过上限返回 `413 too_large`；磁盘写入失败返回 `507 storage`）；请求体断线 / 空闲超时或发送方取消时保留 `.part` 供续传，主机取消时释放文件流后删除半截文件 |
| `POST /api/upload/finish` | 收尾（必须带匹配当前会话的 `sessionId`，旧会话返回 `409 stale`）并校验大小 / 可选 `sha256`（不一致返回 `422 size_mismatch` / `checksum` 并清理 `.part` + `.json`；写入失败返回 `507 storage`），移入接收目录并登记来源，完成后清理空 `.partial` 目录 |
| `POST /api/upload/cancel` | 发送方显式取消当前接收：JSON `{ uploadId, sessionId }`；校验归属连接端与当前会话（非本人 / 不存在返回 `404 not_found`，旧会话返回 `409 stale`，主机残留返回 `409 residual`），标记发送方取消、终止在途请求并**保留** `.part` + `.json` 供之后续传，返回 `200` |
| `GET /api/upload/pending` | 查询当前连接端自己的未完成接收（按 `.partial/<id>.json` 的 `ClientId` 隔离；无 `ClientId` 的旧 meta 与无主 `.part` 不返回）；仍活跃 / 正在取消 / 主机残留待删除 / 正在删除残留的 `uploadId` 不作为可续传项返回 |
| `POST /api/upload/pending/clear` | 清除当前连接端自己的未完成接收：JSON `{ uploadId }` 清除单项，`{}` 清除全部自己名下未完成项；按 `uploadId` 串行、有界等待取消中的请求释放文件，已不存在按幂等成功返回（`cleared:0, already:true`）；只删除 `.partial/<id>.part` 与对应 `.json` 并仅删除空 `.partial` 目录，不触碰接收文件；真正活跃（未取消）的 `uploadId` 返回 `409 { error:"active" }`，主机残留返回 `409 { error:"residual" }`，非本人 / 不存在返回 `404 { error:"not_found" }`，删除失败返回 `500 { error:"delete_failed", detail }`；整体清除返回 `ok / cleared / clearedIds / blocked / residual / failed`（有失败时 `500 delete_failed`），其中 `blocked` 为活跃项、`residual` 为须在主机窗口处理的残留项 |

- 仅服务清单内 / 接收清单内的路径（防路径穿越）。
- 令牌校验使用定长比较；`RequireToken` 且路径不在 `/s` 下时返回提示页，无令牌返回 401。
- `Inbound = block` 一律返回 403 `paused`；`confirm` 时 `/api/text` 与 `/api/upload/init` 先弹出确认框（一次只询问一个，排队 20 秒、单次 60 秒，对端断开即关闭确认框；框内显示发送端临时昵称），**允许之前不写入任何字节**；允许后将 `uploadId` 记入本进程许可表，`append` / `finish` 仅接受表中的请求（续传 / 重试不重复确认），重启后清空。确认框不得在 Kestrel 回调线程直接打开，且无 Owner、调用 `ConfirmDialog.Confirm(..., topmost: true)` 强制置顶，确保主机窗口在后台或被遮挡时仍显示在最前。
- **启动失败回滚**：`ShareServer.Apply` 在端口绑定 / 启动失败时恢复旧配置并重新拉起原服务（若原本在运行），`LastError` 保留失败原因；窗口与动作单元均不写入错误配置，并给出明确提示（成功启动也提示地址）。
- **同端口热更新**：服务原本在运行、目标仍运行且端口未变时，`ShareServer.Apply` 只原地更新配置 / 接收目录（修改上限 / 接收方式 / 令牌 / 昵称 / 目录），不重启 Kestrel、不清空临时昵称注册表与最近连接；主机端昵称经 `SetDeviceName` 原地更新。仅启动 / 停止或端口变化（含失败恢复）才重启服务。

### 2.1 传输任务与取消

- `Core/Share/ShareTransfers.cs` 维护进程内（UiHost）内存任务表 `ShareTransfers.Default`（类型为 `ShareTransferBoard`，线程安全；任务不跨服务重启持久化）。
- 任务字段：`Id`、`Kind`（`Receive` 连接端发往主机 / `Send` 主机共享内容被连接端下载 / `SaveAs` 主机另存为）、`Name`、`PeerName`（来源或去往临时昵称；另存为记本机）、`SessionId`、`TotalBytes`、`DoneBytes`、`State`（`Active` / `Cancelling` / `Cleaning` / `Residual` / `Interrupted` / `Completed` / `Failed` / `Cancelled`）、`CancelReason`（`Host` / `Peer` / `Disconnected` / `Timeout`）、`Error`、`DiskResidual`（是否由 `.partial` 扫描出的磁盘残留分片）、`StartedAt`、速度与剩余时间（由滑动窗口速度计约 3 秒窗口计算；样本跨度不足 0.25 秒或缺少总量时显示「计算中」）。
- 进度通知节流至约 200ms 一次；状态变化立即通知。窗口仅更新传输卡片行，不重建列表、不打断输入框、勾选与滚动。
- **任务代际与会话**：每次 `upload/init` 生成新的 `sessionId`，`append` / `finish` / `cancel` 必须与任务当前 `SessionId` 一致，并用请求租约统计在途 `append` / `finish`；同一 `uploadId` 重新 `init` 会替换旧接收任务，旧代句柄的 `Report` / `Complete` / `Fail` / `Cancelled` / `AbortByPeer` 均为空操作，旧代取消 / 晚到的取消请求不影响新会话，旧代取消的 1.2 秒兜底定时器也只收尾旧代。
- 停止 / 重启共享服务会取消并清理在途网络任务（`Active` / `Cancelling` 的接收 / 发送），保留本机另存为任务、`Interrupted` 待续传行、`Residual` / `Cleaning` 行与磁盘残留行；在途接收任务在停止时清理失败会留在 `Residual` 供窗口重试，发送 / 下载任务安静移除。客户端断开（`RequestAborted`）时按断连进入 `Interrupted` 并保留断点，不残留僵尸任务；无在途请求的空闲接收任务约每 2 秒扫描一次，超过 15 秒无活动按 `Timeout` 进入 `Interrupted` 并保留断点。
- **接收进度**：`upload/init` 成功并经接收确认后建立 `Receive` 任务，确认等待期间不建立任务也不计字节。`append` 以 1 MiB 缓冲流式写入（`ArrayPool` 复用缓冲，`FileStream` 用 `Asynchronous | SequentialScan`，热路径不创建 `FileInfo`）并上报进度（保留 8MB 分片、offset 校验、断点续传、落盘字节与跨分片累计）；`finish` 仍校验大小 / `sha256` / 清单 / 来源昵称。
  - **主机取消**：停止写入并进入 `Cancelling`，等待在途请求关闭文件流后由任务表清理委托删除 `.part` + `.json` 并触发「已取消接收」Toast；有在途请求时先关流，再丢弃当前请求剩余请求体并返回 `409 { error:"cancelled" }`，确保连接端收到可读的取消原因；删除失败进入 `Residual` 保留记录与原因，窗口行显示「删除残留文件」按钮重试（`Cleaning` → 成功移除并 Toast / 失败回 `Residual`）；已取消的 `uploadId` 在下次 `init` 前保持拒绝，重新 `init` 后生成新会话。
  - **发送方取消 / 断连 / 超时**：`/api/upload/cancel`、连接断开或 `append` 读取停顿 20 秒按 `Peer` / `Disconnected` / `Timeout` 结束当前代，释放文件流后按实际 `.part` 长度保留断点与任务表中的 `Interrupted` 行（不进入活跃接收，显示最后进度 / 百分比 / 原始总大小与中断来源），保留 `.partial` 的 `.part` + `.json` 供之后续传，并在进入 `Interrupted` 时触发对应来源的「连接端已取消 / 已断开 / 长时间未继续传输」Toast；记录在 `pending` 中重新可见。主机点击「清理已传分片」成功后移除行并提示 `split_cleaned`，清理失败进入 `Residual` 保留失败原因可重试；网页清除未完成成功后同步 `ForgetInterruptedReceive` 移除主机 `Interrupted` 行。发送方重新 `init` 同一 `uploadId` 时 `TryStartReceive` 替换旧行恢复 `Active`、清除按钮消失并继续断点进度；旧行正在清理分片时拒绝新 `init` 返回 `409 residual`。
  - **校验 / 落盘失败**：`finish` 大小不符或校验失败通过清理委托删除 `.part` + `.json`；清理失败同样进入 `Residual`；`append` / `finish` 落盘写入失败保留 `Interrupted` 行（`Error = storage`）与已传分片，可续传或由主机清理；提交接收文件时若清单写入失败，`ShareStore.CommitInboxFile` 尽量把文件移回 `.part` 再返回失败，不把未登记文件留在接收目录。
  - **空 `.partial` 目录**：`EnsureLayout` 只创建 `files/` 与接收目录，`.partial/` 仅在 `init` / 实际写入时创建；完成、主机取消、清除、失败与残留清理后只删除空的 `.partial/`（非递归），非空目录、共享中的目录与用户接收目录本身永不删除。
- **磁盘残留分片**：`Core/Share/SharePartials.cs` 统一 `.partial` 的 meta 读写、孤儿扫描与删除。`ShareTransferBoard.SyncDiskResiduals` 在传输窗口初始化与刷新时扫描 `.partial/` 中无法作为连接端「未完成传输」续传的分片：有 `.part` 且可读 meta 带 `ClientId` 的项归网页未完成列表，不列为磁盘残留；其余无 `.json` 的孤儿 `.part`、无 `.part` 的孤立 `.json`、坏 meta 与无 `ClientId` 的旧 meta 均生成 `State = Residual`、`DiskResidual = true` 的传输行（名称取 meta，缺 meta 用 `uploadId`；大小 / 进度取 `.part` 长度与 meta 总量），已有活跃 / 取消中 / `Interrupted` / 其他内存任务行不被扫描覆盖或删除。点击「删除残留文件」删除 `.part` + `.json` 并在目录为空时删空 `.partial/`，成功后移除行；失败保留行与失败原因可重试；文件被外部删除后刷新会自动移除行。清理磁盘残留不触碰活跃接收、待续传行或可续传未完成项对应的分片。
- **下载进度**：`/api/raw/item/{id}` 与 `/api/raw/inbox/{name}` 经自定义 `DownloadResult` 流式写出（保留 200 / 206 / `Content-Range` / `Accept-Ranges` / 字节一致），按本次响应 `Content-Length` 建立 `Send` 任务并上报实际写出字节；主机取消会中止响应流，连接端断开则安静清理任务。缩略图 / 预览请求带 `preview=1`：只返回字节，不建传输任务、不写 `Content-Disposition`、不触发完成 Toast；仅真实下载（无 `preview=1`）建任务。
- **另存为**：`Core/Share/ShareSaveAs.cs` 在目标目录写入唯一临时文件（`.{目标名}.ltools-save-{随机}.tmp`），以 1MB 缓冲异步复制并上报进度 / 速度 / 剩余时间；完成后在任务表锁内原子改名到目标（保留覆盖语义；目标被占用或写入失败给出原因）；取消或异常删除临时文件，不污染目标。同一目标已有进行中的另存为任务时拒绝重复启动并提示。开始 / 取消不弹 Toast（任务卡行状态已显示），完成后 Toast 提供「打开所在位置」动作，失败给原因；任务不依赖窗口存活。
- **未完成传输（续传清理）**：发送方取消 / 断连 / 超时留下的接收分片为 `.part` 与 `.partial/<id>.json` 记录 `name / size / clientId / fromName`（主机取消不保留：删除或进入 `Residual` 残留文件）。`GET /api/upload/pending` 与 `POST /api/upload/pending/clear` 都只处理当前连接端的 `clientId`（优先 `X-Share-Client`，其次 `client` 查询参数）名下的条目；无 `ClientId` 的旧 meta 不归任何连接端、不暴露也不可经接口清除，但会在主机窗口传输卡中作为「磁盘残留分片」发现并可点击「删除残留文件」清理。`pending` 排除活跃 / 取消中 / 残留 / 删除残留中的任务。清除接口只接受纯 `uploadId` 并仅删除 `.partial/` 内的 `.part` / `.json` 与空 `.partial/`，不触碰 `received.json` 与已完成的接收文件；同一 `uploadId` 清除按信号量串行，取消中 / 释放中的任务有界等待后删除，已不存在按幂等成功返回 `already`；真正活跃（未取消）返回 `409 active`，主机残留返回 `409 residual`，删除失败返回 `500 delete_failed` 并带原因，避免在途请求竞争与 500 噪声。

## 3. 界面

`Views/ShareWindow`（窗口位于宿主；Modern 主题白卡片 + 顶部状态条 + 两个 `PanelTabControl` 页签；全部文案使用书面语，主机端统一称「主机」，连接端统一称「连接端」）：

- 顶部状态条：共享状态（共享中地址 / 已关闭 / 启动失败原因）、主机临时昵称（`主机：<昵称>`）、主操作 `开始 / 停止共享`。
- 「收发」页签：右上「发送 / 接收」分段切换（`CaptureTab`，`OutTab` / `InTab`，默认选中「接收」）；左主区为当前分组列表与批量管理（按行键记录勾选，1 秒轮询重建不冲掉；删除前确认并回报成功 / 失败数量；换目录时重置「刚收到」基线，不把新目录既有条目误报为刚收到），底部为发送区；右栏为紧凑卡片（卡片间距 8–10、内边距约 10–12），1040×700 默认窗口含 3 条地址与 1 个进行中任务时不出现纵向滚动。
- 光标约定：页签（`PanelTabItem` 与页签头模板根）、按钮、磁贴、标签、导航、列表行等可交互控件统一 `Arrow`，不再用 `Hand`；输入框为 `IBeam`。仅真正打开外部链接的元素与超级面板左缘分组轨道锚点 / 加号保留 `Hand`。
- 右栏连接卡：标题「连接」+ 右侧状态胶囊（共享中 / 未共享）；左侧 108×108 二维码，正下方有小号「放大」按钮（箭头光标、可聚焦，间距小、不遮挡二维码静区）；右侧提示「手机扫码打开共享页面」→ 主地址单行框（mono、截断、完整 ToolTip）与「打开」「复制」按钮 → 小字「需要访问令牌 · N 个备用地址」（无令牌时「N 个备用地址」）。备用地址默认折叠成一行，点击展开 / 收起；展开后每行为地址文字 +「打开」「复制」按钮。
- 地址交互：主地址行与每条备用地址行都有「打开」「复制」按钮；点击地址行 / 地址文字**只选中该地址作为二维码**（不启动浏览器），点「打开」才经系统默认浏览器打开该行完整地址；地址来自 `Urls()`，仅接受绝对 http / https（含令牌的 `/s/<token>` 完整路径），拒绝 `file:` / `javascript:` 等任意输入；「复制」只复制完整地址、不打开；点二维码 / 点地址行只循环 / 切换当前二维码地址。「打开」是标准可聚焦 `Button`，键盘 Enter / 空格原生生效；1040×700 含 3 条地址（备用折叠）与 1 个进行中任务时右栏仍不纵向滚动。
- 二维码放大弹层：点二维码下方「放大」在窗口根层打开遮罩弹层（`Panel.ZIndex` 高于内容，不在右栏 `ScrollViewer` 里，不会被裁剪）；标题「扫码打开共享页面」、右上「第 i/N 条」、约 360×360 大二维码（复用 `QrCodeAlgorithms` 生成的高清位图，显示 `BitmapScalingMode=NearestNeighbor`）、完整地址文本（含令牌）；按钮「换一条地址」（多条地址时循环，同步大二维码 / 地址 / 序号与主窗口当前二维码）、「打开」（沿用 `TryOpenShareUrl` 的 http/https 校验）、「复制」（完整地址）、「关闭」。支持 Esc、点击遮罩空白、关闭按钮关闭；打开时焦点进入关闭按钮、关闭后恢复到「放大」按钮；弹层与按钮带 `AutomationProperties.Name`，弹层内 Tab 循环。主窗口右栏仍保持紧凑，1040×700 不出现纵向滚动。
- 列表行操作：「发送」「接收」两个列表的每一行（文件 / 文本，含已失效发送行）都有「打开文件位置」按钮，与「另存为」同样使用弱化 `ShareActionBtn` 样式与箭头光标；点击经 `TryRevealInExplorer` 以 `explorer.exe /select,"<完整路径>"` 打开所在目录并选中文件（发送项用 `item.Path`，接收项用 `InboxDir\文件名`）；路径为空 / 文件不存在 / 启动失败给明确 Toast，不打开错误目录；批量勾选模式下点击只打开位置、不影响勾选。测试可注入 `RevealLauncher`。
- 右栏接收目录卡：标题「接收目录」+ 右侧小字「本机 · 默认 / 本机 · 自定义」；单行路径（截断 + 完整 ToolTip）；按钮行「打开接收目录」（浅主色主按钮）、「更改…」，非默认目录时显示「默认」。
- 右栏接收方式卡：标题「接收方式」+ 三档分段（自动接收 / 需要确认 / 不接受，单选即时保存）+ 单行说明。
- 右栏传输卡：标题「传输」+ 右侧胶囊「N 个进行中」（只计 `Active` / `Cancelling`，`Interrupted` 待续传 / 残留 / 删除残留 / 磁盘残留不计入）；有待续传时显示「待续传 N 项」，有残留时显示「残留文件待删除 N 项」（可同时出现）；无任务时一行「当前没有进行中的传输。」；有任务时每行紧凑显示：类型图标 + 名称、状态行「正在接收 / 正在发送 / 正在另存为 · 速度 / 正在取消… / 发送方已取消 · 等待续传或清理 / 连接已断开 · 等待续传或清理 / 长时间未继续传输 · 等待续传或清理 / 接收失败 · 等待续传或清理 / 残留分片待清理 / 正在清理残留分片… / 正在删除残留文件… / 已取消 · 残留文件待删除」与右侧「还剩 N 秒 / 计算中 / 即将完成」、细进度条、字节比「340 / 500 MB」与操作按钮。任务模型、速度 / 剩余时间（约 3 秒滑动窗口，样本不足 0.25 秒或缺少总量显示「计算中」）、约 200ms 节流与句柄代际保护保持不变；取消后立即显示「正在取消…」与禁用的「取消中…」（取消中 / 清理分片 / 删除残留只在任务行显示，不再另弹 Toast）；发送方取消 / 断连 / 超时 / 失败后保留 `Interrupted` 行，按钮为「清理已传分片」（清理中「正在删除…」），清理成功移除并 Toast，失败转 `Residual` 显示原因与「删除残留文件」可重试；磁盘残留行状态「残留分片待清理」、按钮同为「删除残留文件」，失败保留原因可重试；主机取消清理成功后移除任务并 Toast；终态 Toast 区分主机取消、发送方取消、连接端断开、超时与清理分片 / 残留结果（完成 / 失败 / 已取消 / 已清理已传分片 / 已删除残留文件）。
- 主机端视角：主机自己的清单称「发送」，连接端发来的清单称「接收」；接收的每行显示「来自 <临时昵称>」；发送区标明「发送给连接端」，说明发送后连接端可在浏览器中查看 / 下载；接收新内容时提示「已接收来自「<昵称>」的 …」（可点击「打开接收目录」）。
- 「设置」页签：共享服务 / 端口（回车或「应用端口」提交，非法输入就地红字提示并保留原端口，失焦不静默吞错）、单文件上限、接收方式与令牌、目录（共享目录 / 接收目录 + 打开接收目录 / 更改… / 默认）、主机临时昵称。失败 / 警告 / 后台传输结果与设置应用走 ToastService 轻提示（设置应用成功 / 失败、添加跳过、移除 / 删除失败、另存为完成 / 失败、打开接收目录、打开地址失败等）；页内可见的成功（复制、移除 / 删除行、加入发送列表、填入输入框、保存昵称、开始 / 取消另存为）与就地校验（端口 / 单文件上限非法、已是当前值、已是默认目录）不弹 Toast，只留页内红字或行状态。
- 单文件上限：预设 200 MB / 1 / 4 / 16 / 64 GB / 不限；自定义输入支持任意大小与自由写法（`4mb`、`4MB`、`4 MB`、`1.5GB`、`512KB`、`2tb`、`3B`、`1024` 等）：带单位优先于旁侧单位（`B / KB / MB / GB / TB`，大小写不敏感，空格可省略），纯数字按旁侧单位（默认 MB），小数按字节四舍五入；`0` = 不限，范围 1 字节..`long.MaxValue`，无隐藏上限或最低档位。点「应用」或回车提交并落盘；非法值保留输入、显示持久行内红字且不落盘。有未应用编辑（含焦点移到单位下拉 / 应用按钮）时，1 秒轮询不覆盖输入框与单位；仅在初始载入、无未应用编辑且服务端被其它入口改变、保存成功或 Esc 时同步；应用成功 Toast 与摘要显示实际生效值。
- 打开接收目录：右栏卡片、接收空状态、接收完成提示动作、设置页四处入口；使用实际 `InboxDir`，目录不存在先重建，失败给出明确原因。
- 另存为成功后的 Toast 带「打开所在位置」动作；窗口关闭后正在进行的另存为仍在宿主中继续并可完成提示。
- 拖放文件到窗口等同于发送（窗口位于 asInvoker 宿主，OLE 直通）。
- 关闭窗口不停止共享（服务继续运行，下次唤起重建窗口）；宿主管辖进程生命周期，关闭共享窗口不影响面板 / 截图 / 设置窗口；宿主仅在主程序发出 `stop` 意图时退出。

## 4. 动作单元

归「LTools 功能」，统一为模块单元 `ltools.share`（默认 `status`；服务与窗口均在宿主，操作一律经 `share.*` 链路转发）：

- `status`（只读，pure）：运行 / 端口 / 访问地址 / 接收目录 / 清单数量 / 单文件上限字节 `maxUploadBytes`；
  结果里的 `token` 与访问地址中的令牌都按 `TokenUtil.Mask` 打码，且不进入 AI 只读 probe 白名单。
- `start` / `stop`：启动 / 停止服务，状态写入设置；启动失败抛 `precondition` 并保留旧配置。不保留 `toggle` 操作。
- `sendFiles` 将一批文件加入「发送」（`copy` = 复制进 `share/files/`，否则原地共享）。
- `sendText` 将一段文本加入「发送」（落盘文件名可指定）；「发送链接」用 `sendText` 发送 URL 文本，不新增 link 类型。
- `list` 列出「发送」或「接收」（`side=items/inbox` 是普通参数，接收的每项带 `from` / `fromClientId`）；
  `remove` 按 id（发送）/ 文件名（接收）从清单删除（没找到 `removed=false`）。
- `waitIncoming` 等待连接端发来新文件：仅检查本步骤开始后接收清单中新增的条目，超时 `done = false`（不中断动作），轮询走 `ctx.Wait`，停止热键可停止。
- `configure` 修改接收方式 / 端口 / 单文件上限 / 令牌 / 接收目录；语义：`maxUploadBytes`
  **-1 = 不改、0 = 不限、正数 = 字节**；端口 0 / 留空 / `keep` 表示不更改。非法值在落盘前拒绝。
- `cancelTransfer` 取消或清理一项传输（`id` 优先、名称次之）：`Active` 请求取消、`Interrupted` 清理已传分片、
  `Residual` 重试删除残留文件；空参数 `precondition`，找不到任务 `notFound`，输出 `accepted / id / name / state`。
  宿主链路为 `share.cancelTransfer`（`ShareMethods` / `ShareBridge` / `ShareHost` / `ShareActions`）。
- 打开共享窗口仍只保留内置功能入口，不在动作单元里重复；`status` / `list` 不参与只读 probe。

## 5. 浏览器端

`Assets/Share/index.html`：手机优先的响应式单页（浅冷灰底、白卡片、6–8px 圆角、1px 细边框、靛蓝主按钮、触控目标 ≥40px、不引外部资源）；桌面宽屏（≥900px）为「内容流（主机共享 / 主机接收）+ 右侧粘性常驻发送区」两栏，窄屏为单列三页签。

- **顶部与页签**：顶部为连接点 + 「LTools 共享」/「主机「<主机昵称>」」+ 连接状态（已连接 / 连接中断，正在重试… / 令牌已更新，需重新扫码）与右上「本端昵称：<昵称>」。桌面宽屏（≥900px）只显示 **主机共享 / 主机接收** 两个页签（`role=tablist` / `tab` / `tabpanel`、`aria-selected`、数量角标；「发送」页签隐藏且不参与键盘顺序，`activeTab` 为 `send` 时回落「主机共享」，默认「主机共享」），发送区作为右侧粘性常驻栏始终可见；窄屏（<900px）保留 **发送 / 主机共享 / 主机接收** 三个页签（默认「发送」），发送区只在「发送」页签显示。方向键 / Home / End 按当前可见页签循环，跨断点 resize 自动重算。发送区显示「发送给主机「<主机昵称>」」。
- **昵称弹层**：点击右上本端昵称打开页内弹层（不再使用原生 `prompt()`）：连接端首次打开且本地无昵称时默认生成「形容词的名词」随机昵称（自写 48 个形容词 × 40 个名词，localStorage 保存；已有本地昵称不迁移）。说明写出该默认规则、「换一个」只把新的随机结果填入输入框草稿并清除错误，不写 localStorage、不请求主机、不改顶栏；点「保存」才按现有流程清洗（最长 40 字符并去首尾 / 连续空白）、写入 localStorage 并调用 / 等待下一轮 `poll` 同步主机注册表，保存成功 / 取消 / 失败均有书面提示。自动默认名首次同步遇到其它 `clientId` 同名时，改用避开当前 `peers` 其它名字的新随机名并立即再 `poll`（最多 8 次，仍冲突则接受并停止自动避重），手动保存立即清除自动标记、手动同名保留；取消 / Esc / 点击遮罩丢弃草稿，按钮触控 ≥40px，390px 窄屏不横向溢出。**手机触屏**：本端昵称入口及弹层「换一个 / 取消 / 保存」经统一 `bindTap` 绑定——`touchend`（单指、位移 ≤10px）调用 `preventDefault` 后直接执行，消除 300ms 延迟；同时在文档捕获阶段记录已消费的触摸手势，800ms 内吞掉浏览器补发的兼容 `mousedown / mouseup / click`（新手势 `touchstart` 或键盘 `keydown` 清除；`detail === 0` 的键盘 / 读屏 click 永远放行），避免弹层打开 / 关闭后补发 click 被重新命中到新显示的遮罩或下层控件（幽灵点击 / 穿透）。弹层遮罩由 `bindBackdropDismiss` 单独处理：触摸 / 鼠标关闭仅当按下与抬起都在遮罩本身且位移 ≤10px / 无拖动；触摸优先在遮罩上 `touchend` 关闭并吞掉兼容 click，鼠标 `mousedown / mouseup / click` 同源才关闭，键盘 / 读屏无 `mousedown` 的 click 仍可关闭；桌面鼠标 / 键盘 / 读屏仍走 `click`；`renderDevice` 内容未变时不重写 `textContent`，轮询不打断触摸；顶栏与弹层使用 `env(safe-area-inset-*)` 避开刘海 / 圆角，弹层可纵向滚动且输入框在窄屏为 16px 防止 iOS 自动缩放，打开时同步聚焦输入框。「本端昵称」按钮带 `aria-label`、`touch-action: manipulation`。`ShareSmoke` 的 `mobile-web-smoke.mjs`（本机 Edge/Chrome headless + CDP，390×844 / 320×640）覆盖真实触摸序列打开并保持、`touchend` 后补发命中遮罩的兼容 click、`touchcancel`、触摸 / 鼠标真实遮罩关闭（含按下抬起不同源不关闭）、弹层内换一个 / 输入保存 / 取消 / 重复打开、无 touch 仅 click / 键盘 Enter + Tab + Esc；Node 或浏览器缺失时跳过（本机无 WebKit / iOS Safari，无法实机验证 WebKit 差异）。
- **发送区**：拖放 / 选择文件 / 拍照区、文本框（按回车发送 · Shift+回车换行）、待发送列表（逐项移除 / 清空，失败项保留原因与「重试」）、发送 / 取消按钮、进度区。仍遵守先攒后发：选文件 / 填写文本仅加入待发送，点击「发送」后才开始传输；发送进度区显示第 `i/n` 项、目标主机昵称、文件名或文本、百分比进度条、已发送 / 总量、速度、剩余时间与取消按钮；分片追加使用 `XMLHttpRequest` 的 `upload.onprogress` 在 8MB 分片内平滑更新进度（DOM 更新约 80ms 节流）；速度不可测时显示「速度计算中」；保留断点续传与 8MB 分片协议。
- **批量结果**：发送结束后在持久结果区列出本次成功项与失败项（直到下次发送 / 清空待发送 / 关闭结果才更新）：每个文件项都显示大小（成功「已发送：<name> · 1.2 MB」；重命名冲突时「已保存为 <实际保存名> · 1.2 MB」+ 原文件副行；失败「发送失败：<name> · 1.2 MB」+ 原因），文本项显示字数；成功项从待发送列表移除，失败项保留在待发送列表并可逐项「重试」；全部成功也显示简短成功态「已向主机「<昵称>」发送 N 项」；取消后未发送项保留并可续传；不自动重试。
- **文件预检与超限弹窗**：`/api/state` 的 `maxUploadBytes` / `uploadLimitText` 与 `freeBytes` / `freeText` 随轮询更新。选择文件 / 拖放 / 拍照加入待发送时，超过 `maxUploadBytes`（>0）的文件不加入待发送，其余有效文件照常加入；若存在超限文件，弹出页内 `role=alertdialog` 弹层（复用 `.modal-backdrop` / `.modal`、`aria-modal="true"`、`aria-labelledby` / `aria-describedby`）：标题「文件超过主机单文件上限」，正文列出超限文件名与大小（最多前 5 个，其余显示「还有 N 个超限文件未列出」）、主机上限文案「主机单文件上限：<limit>」与建议「请选择不超过 <limit> 的文件；未加入待发送列表。」，单个主按钮「知道了」。点击「发送」时发送前预检发现待发送文件超过当前主机上限，同样阻止发送并弹出该弹窗、不发起请求；服务端 `413 too_large`（init 或 append，例如主机中途调低上限）在保留失败项与批量结果的同时弹出同一弹窗，上限取响应 `limitText` / `limitBytes`（缺省用当前 state 上限）；主机不限（0）不触发；主机磁盘空间不足仍用现有 Toast / 批量失败，不混入此弹窗。弹窗支持「知道了」、Esc、点击遮罩关闭；打开时焦点移到「知道了」，关闭后回到之前的输入 / 按钮（或发送按钮）；弹窗打开期间轮询不重建弹窗内容、不抢焦点；桌面与 390px 移动端均不横向溢出。其它错误码（`storage / cancelled / paused / declined / timeout / busy / size_mismatch / checksum / offset` 等）仍映射为可读中文说明 / Toast。
- **未完成传输与句柄续传**：发送区显示「未完成传输 N 项」提示区（只含当前连接端自己的条目）：说明「点击『重试』可直接续传（会优先使用本机保存的文件句柄，否则请选择同名同大小文件）；清除未完成仅删除主机上的未完成分片。」本批重试的文件在开始发送时立即从提示区隐藏，成功 / 失败 / 取消后再按服务端实际断点恢复。每项有「重试」与「清除未完成」，整体可「全部清除」：
  - **句柄持久化**：文件选择优先 `showOpenFilePicker` 捕获 `FileSystemFileHandle`，正常上传在 `init` 后按 `clientId|uploadId` 为键保存到 IndexedDB（数据库 `ltools-share-files`、对象仓 `uploadHandles`），只存句柄与 `name / size / lastModified` 元数据，不存文件内容；拖放 / input 无句柄及不支持 File System Access 的浏览器不写入。完成、清除未完成、移除待发送项时同步清理句柄与绑定；待发送列表重试沿用原 `uploadId`。
  - **重试**：点击「重试」先读取 IndexedDB 句柄，在点击手势内 `queryPermission({ mode: 'read' })` / `requestPermission({ mode: 'read' })` 后 `getFile()` 并校验名称 / 大小 / `lastModified`，通过即用原 `uploadId` 自动续传，不弹文件选择器；无句柄、不支持、权限被拒或校验失败时同次点击手势回退 `showOpenFilePicker` / 隐藏 `<input type="file" id="retryFile">` 文件选择器，手动选择只校验同名同大小，匹配后绑定到该未完成项并自动 resume。不匹配时给出明确提示并保留原未完成项、服务端分片与元数据，不清除原句柄记录；重试中该项按钮显示「准备中…」并禁用、避免重复点击，多个未完成项互不影响；手机按钮触控高度 ≥40px，桌面 / 键盘可聚焦操作。
  - **清除**：清除请求带超时并在成功后乐观移除该项，再刷新列表对账（`not_found` 后刷新确认项已消失视为成功，取消中竞态短暂重试，真正活跃提示「该传输仍在进行中，请等待结束或先取消后再清除」，残留提示到主机窗口点击「删除残留文件」）；整体清除按 `clearedIds / blocked / residual / failed` 给出明细，唤醒后不会卡住全局清除状态；清除只删本端 `.partial/` 里的未完成分片，不触碰接收文件；旧无主分片不显示也不可经接口清除。网页清除未完成成功后主机同步移除对应 `Interrupted` 行。
- **取消与阶段同步**：`uploadFile` 使用 `init` 返回的 `sessionId`，`append` / `finish` 透传；点击「取消」先带会话调用 `/api/upload/cancel`（`keepalive`，短延迟后再中止 XHR / fetch），页面 `pagehide` 时用 `sendBeacon` / `keepalive` 尽力通知服务端，失败由断连 / 空闲清理兜底；发送方取消保留 `.part` 供续传，`stale / residual / cancelled` 等错误映射为明确中文说明，真实失败仍保留失败项与批量结果提示。
- **主机共享 / 主机接收**：主机共享列出主机共享内容（文本可复制、图片缩略图可点开大图、文件可下载，meta 为「来自 <主机昵称> · 大小 · 时间」）；主机接收列出主机接收的内容（meta 为「来自 <来源临时昵称> · 大小 · 时间」，可下载）。两个分区标题固定为「主机共享」「主机接收」，不加「的」，不出现「电脑 / 设备 / 上传 / 主机发来的 / 主机收到的 / 主机共享的 / 主机接收的 / 副本 / 原地」等字样。
- **握手与可访问性**：下载链接与缩略图通过 `rawUrl` 附带本端 `client` / `device` 查询参数（原生导航无法带自定义头），缩略图另带 `preview=1`；轮询按列表签名（主机昵称 + 共享项 + 接收项）判断，签名未变时不重建列表 DOM，避免重载缩略图与打断输入 / 弹层 / 滚动；Toasts 与连接状态使用 `aria-live`，按钮有可读文字或 `aria-label`，图片有 `alt`；断线、401 令牌更新、主机「不接受」均有明确提示。
- 临时昵称不作为认证依据。

## 6. 硬约束

- 不得改回「选完即发送」。
- 接收档位只有 `ShareInbound` 三档，不识别旧布尔 `AllowInbound`，不留迁移器。
- 接收目录**不再整目录暴露**：列表与下载只识别 `share/received.json` 当前目录的条目。
- 地址按钮只允许 http / https，且必须来自 `Urls()`；不得把任意输入交给系统启动器；点击地址文字 / 行只切换二维码，不得触发打开。二维码放大弹层不得放进右栏 `ScrollViewer` 内；「打开文件位置」只对存在的本地文件执行 `/select`，缺失时不打开父目录且批量勾选不受影响。
- 浏览器超限必须用页内 `alertdialog` 弹窗，不得只靠 Toast；弹窗打开期间轮询不得重建内容或抢走焦点。
- 服务端不做访问频率限制，不得返回 `rate_limited`（429 只用于「需要确认」模式的队列繁忙 `busy`）。
- 临时昵称仅做显示、不参与权限判断；注册表仅驻留内存，重启即清空。
- 连接端随机昵称只在本地无昵称时生成，已有本地昵称不迁移；自动避重只作用于首次同步的自动默认名；历史 `received.json` 与已创建传输任务的来源昵称快照不改写。
- 服务端不做来源 IP 白名单或网段过滤；暴露范围由用户防火墙 / 网络配置控制，令牌为可选应用层校验（先于业务校验）。
- 传输任务仅驻留进程内存，不持久化；停止 / 重启服务取消在途网络任务，但保留待续传（`Interrupted`）、残留 / 清理行与磁盘残留；客户端断开不得留下僵尸任务；主机取消接收必须删除 `.part` + `.json`（失败留在主机窗口 `Residual` 行重试「删除残留文件」），发送方取消 / 断连 / 超时 / 落盘失败保留 `Interrupted` 行与断点供续传或主机「清理已传分片」。
- 未完成传输只按当前连接端 `clientId` 隔离与清除；旧无主（无 `ClientId`）分片不暴露、不归任何连接端、不可经接口清除（只在主机窗口作为磁盘残留分片清理）；真正正在接收（未取消）的 `uploadId` 不可清除，主机残留不能经清除接口删除；清除按 `uploadId` 串行且幂等，只删 `.partial` 内文件并在目录为空时清理空 `.partial`（不删非空目录或接收目录本身）；清除成功同步移除主机 `Interrupted` 行。磁盘残留扫描只能展示 / 清理孤儿 / 坏 meta / 无 `ClientId` 的分片，不得展示或删除活跃接收、`Interrupted` 待续传行与可续传未完成项对应的分片。
- 浏览器重试必须优先读取 IndexedDB 持久化的文件句柄并校验权限与元数据；回退选择器只能在同次点击手势内打开，选中文件必须校验同名同大小，不匹配时保留原未完成项且不发起上传；句柄只存元数据与句柄、不存文件内容，完成 / 清除未完成 / 移除时同步清理。
- append / finish 必须校验每次 `init` 生成的 `sessionId`，旧会话不得影响新代接收；新增上传相关接口与状态必须同步页面、`ShareSuite` 与 `ShareSmoke`。
- 新增接口需同步页面、`ShareSmoke` 与安全边界（路径 / 大小 / 令牌 / 确认 / 清单来源）。
- 验证：`tests/ShareSmoke`（真 Kestrel + 真窗口 + 真拖放；`--uihost` 验证跨进程；`mobile-web-smoke.mjs` 覆盖移动端昵称触摸，`web-retry-smoke.mjs` 覆盖未完成传输重试 / 句柄续传 / 选择器回退 / 句柄清理）；纯逻辑在 `ShareSuite`。
