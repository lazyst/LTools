# 录屏

一句话：**点「录屏」只摆面板，点开始才倒计时；录制、编码、混音、特效、裁剪每件事只有一个实现。**

## 1. 入口与计划

- 内置功能 `ltools.record` / `common.record` → `RecordPlan.FromSettings(AppState.Record)`（可被功能参数逐次覆盖）。
- `RecordPlan.PromptStart` + `RecordStartGate`：先摆面板，点开始才倒计时；倒计时结束同一条面板切录制态。
- 开录前没有任何「等一会」的固定开销：硬件编码器探测（`RecordEncoders.Prewarm`，六个编码器各试编两帧，
  约一两秒，一进程只跑一次）在**定区域时**就丢到后台跑，框选 / 面板待命 / 倒计时期间正好探完，
  点「开始」时 `Probe` 拿的是同一份缓存结果。
- 格式：MP4（H.264 / HEVC）、GIF、APNG、WebP；Motion 格式的成品扩展名必须跟着走
  （`CaptureCatalog.NormalizeExtension` 认 `gif / apng / webp / mp4`）。切动图时禁用麦克风与扬声器。
- 帧率 5–60（默认 30），倒计时 0–10（默认 3）。系统声音默认开。

## 2. 录制

- `RecordEngine` / `RecordSession` / `RecordController`。
- **计时从编码器就绪那一刻起**：`RecordController.Start()` 由 `RecordEngine.OnReady`（编码器进程起来、
  还没抓第一帧）触发，面板待命 / 探测 / 进程启动的耗时不进成品时间轴，视频开头也就不是一段冻结画面。
  音轨在起点之前的采样直接丢掉（`RecordAudio` 的 `HasStarted` 判定），音画才对得上。
  按下停止 / 取消时计时同样冻住（`_stoppedAt`）：收尾要重封装 / 混音几百毫秒，不算进「录了多久」。
- **一次录制一个会话目录** `cache/record/<会话>/`：分片 `video.mp4` + `audio-*.wav` + 收尾中间产物
  `final.mp4` / `bar.mp4`；方法退出即整目录删掉。恢复只认会话里的 `video.mp4` 与老布局根上的
  `rec-<id>.mp4`（`RecordRecovery.IsRecoverableFragment`）；渲染临时产物在 `cache/render/`，两边互不可见。
- **中断不丢**：`engine.Run()` 失败但已经写出帧时，静默重封装成 MP4、以「录屏（编码中断）」进采集历史；
  连登记都失败才保留会话目录并在提示里给路径。
- **磁盘保护**：开录前余量 < 500 MB 直接拒绝、< 2 GB 提示还能录多久（`RecordStorage.EstimatedMbPerMinute`）；
  录制中每 5s 查一次，< 200 MB 由 `RecordController.StopWithReason("磁盘快满了")` 优雅停止，再走上面的抢救路径。
- **抓帧瞬时失败**（分辨率切换 / 驱动抖动）：连续失败 ≤ 10 帧按补帧继续，超过才判这一轮失败。
- **抓屏引擎 `WgcCapture`（WGC / `Windows.Graphics.Capture`）**，按**显示器**抓、由桌面合成器推帧，
  读回在 `FrameArrived` 回调（线程池）里做，`Grab(rect)` 只「裁 + 拷」；实测整屏 1920×1080
  每帧 4–5 ms（GDI `BitBlt` 是 33 ms，30fps 的预算正好被它吃满）。开不起来（远程桌面 / 老系统 /
  D3D 设备起不来）就整段回退 GDI，`WgcCapture.TryCreate` 的 `problem` 进日志。
  - **建会话要 400 ms 上下**：`RecordSession` 在倒计时 / 摆面板期间用后台任务先 `TryCreate`
    （只建设备与采集项），到 `RecordEngine.CaptureLoop` 开头才 `Start()` 开始推帧——
    别让这几百毫秒挡在开录第一帧前面。
  - **帧节奏 `RecordEngine.WaitUntil`**：先睡到只差 1.5 ms，最后一段用 `SpinWait` 自旋。
    只靠 `Sleep` 对齐不了 60fps（实测每睡一次晚 0.5–1.5 ms，1080p60 会被拖成 ~50fps）。
    录制期间 `timeBeginPeriod(1)` 把系统计时粒度从 15.6 ms 降到 1 ms，退出时还原。
  - 合成器**只在画面有变化时推帧**：静止桌面推得很少，`Grab` / `CopyTo` 复用最近一帧（内容仍然对），
    所以录制时钟照样按帧率写帧；冒烟里用 60Hz 闪的色块量推帧速度。
  - 录制主路径走 `CopyTo(rect, buffer, stride)`：像素从最近的帧**直接拷进帧缓冲**，
    不建位图、不中转（1080p 每帧 8 MB，省下的两份拷贝就是帧率的余量）。
  - **落后就补帧，不丢时间**：一帧落后时把上一帧再写一次（`MaxDuplicateFrames` = 30 帧，
    60fps 下半秒），开场等第一帧、系统卡一下都靠它把时间轴对齐；补满才认「机器真的跟不上」、
    直接对时间轴。成品时长因此和真实时间一致，音画不会越录越错开。
  - 光标由 `RecordEffects` 自己画，`session.IsCursorCaptureEnabled = false`（别让系统叠第二个）；
    Win11 的黄框 `IsBorderRequired` 用反射关掉（老 SDK 没这个属性）。
  - 跟随鼠标挪出这块显示器时 `Grab` 返回 `null`，这一帧回退 GDI。
  - **实测（1920×1080 @ 60Hz）**：抓帧 1.0 + 合成 2.2 + 写管道 1.2 ms/帧，循环整圈 16.7 ms
    （正好 60fps 预算）；五秒 1080p60 录制写出 299 帧、其中补帧 15 张，成品 4983 ms / 真实 4973 ms。
    GDI 时代的抓屏上限是 30fps。
- 「窗口」录制取 `ForegroundAppCache.LastExternal`（最近一个外部前台窗口）：从面板 / 菜单触发时
  前台是 LTools 自己，不能把自己录进去。
- MP4 写分片（`+frag_keyframe+empty_moov`），收尾用 `RecordPlan.FinalizeArgs` 重封装；失败沿用分片文件。
- 启动时 `RecordRecovery.Sweep()` 把 `cache/record/` 残片收进采集历史（别搬进录制会话开场清理）。
- 区域边框 `RecordBorderWindow` 用 `SetWindowRgn` 抠「回」字（2 物理像素 + 1 像素透明缝），
  不用分层窗口（个别系统上 `WDA_EXCLUDEFROMCAPTURE` 不生效，红边会进成品）。
- 跟随鼠标：`RecordFollow`（50ms 半衰期、外侧 1/12 重居中、0.5px 吸附、快跳先追上）。只有这一份。
- 录制期标注层 `RecordAnnotationWindow`：没选工具时全透明 + `WS_EX_TRANSPARENT`；
  选中工具时铺 alpha 2 的输入面并去掉穿透位。标注层从「区域定下来」就存在（空闲也能先画），
  区域变化重建走 150ms 防抖。

## 3. 编码器

`RecordEncoders` 是唯一口径：

- `Probe()` 黑场试编一次并缓存（一进程一次，按 ffmpeg 路径）；`Prewarm()` 就是提前触发这一次。
- `Pick()` 按格式**前缀**认（`h264_nvenc` / `hevc_amf`）；`Arguments()` 是唯一参数表（HEVC 打 `hvc1`）。
- 硬件开不起来 `Fallback()` 换同格式软件编码器重跑一次；实际用到的编码器由 `RecordOutcome.Encoder` 回传。
- 顺序：NVENC → AMF → QSV，都没有用 `libx264` / `libx265`。

## 4. 声音

`RecordAudio`（NAudio）：环回 + 麦克风各写一条 WAV（增益可调），暂停丢缓冲、收尾按活动时长补齐。
混音只在 `RecordPlan.FinalizeArgs`：单轨 `-map`、双轨 `amix`（先 `aresample=48000` + `channel_layouts=stereo`）
→ AAC 192k；混完删临时 WAV。分离音轨由 `separateTracks` 决定。

## 5. 特效

`RecordEffects` / `RecordEffectsMath`（每帧 `GetAsyncKeyState` / `GetCursorPos` 轮询，不挂钩子线程），
由 `RecordComposer.Apply` 叠进 BGRA 帧：

- 涟漪 600ms 7→40；鼠标高亮默认半径 41；拖尾 500ms / 50 点；按键停留 1200ms + 淡出 400ms；
- 摄像头画中画（形状 / 方向 / 偏移）与后期处理（进度条）也在合成器里。

叠加层 `RecordComposer.Create` 永远建（录制中随时可能开特效）。

## 6. 面板

`Views/CapturePro/CaptureRecordWindow.*`：两行。

- 第一行：拖动把手 → 蓝色导出开关 → 选择工具 → 分隔线 → 九个绘制工具 → 分隔线 → 撤销 / 重做 →
  分隔线 → 开始 / 暂停 / 时长 / 麦克风 / 扬声器 → 分隔线 → 文件夹 / 红 ✕ / 裁剪 / 另存 / 复制。
- 第二行：格式胶囊 → 激光色 + 5 色卡 → 点击色 + 5 色卡 → 光标 / 键盘 / 跟随 / 相机 / 后期 → 延迟胶囊 +
  特效设置 + 齿轮。
- 状态只在 `SyncUi()` 一处：开始 / 录制 / 暂停 / 空闲置灰，麦克风 / 扬声器开关，撤销重做空栈灰。
- 色卡：触发器 28 外框 + 内 18 色块；`alpha = 0` 画对角红线；选中只换 28 格底色。
- 面板上不允许有假按钮：色卡写回 `LaserColor` / `ClickColor`，悬停弹层写回鼠标 / 点击 / 滚动开关，
  延迟胶囊点一下归零 / 滚轮 ±1，特效设置真开 `RecordOptionsWindow`。

## 7. 区域框

`Views/CapturePro/RecordRegionWindow` + `RecordRegionGeometry`：蓝框、边缘 6 逻辑像素可抓、右下 32 像素圆钮挪动、
最小 10 物理像素、拖过对边会翻面。命中靠分层窗口的像素 alpha（中间不画 = 点击穿透）。
`CaptureMouse()` 抓在窗口上，所以移动 / 抬起也挂窗口；位移用 `GetCursorPos` 物理像素。

## 8. 裁剪与倍速

### 8.0 剪辑窗口（剪映式轨道）

`Views/CapturePro/RecordTrimWindow.*`：上面预览，中间一条轨道，下面一条动作栏；
导出选项收进弹层，默认不占地方。

- 轨道上是一段段留下的片段，剪辑照剪映：游标放好点「✂ 分割」（或 `S`）切一刀，点一段选中
  （白描边），按 `Delete` 或「删除」删掉它，后面的段接上来；两头的抓手只改片头 / 片尾。
  撤销栈存快照（最多 20 步）。状态都在 `TrimTimeline`（`Features/CapturePro/TrimTimeline.cs`）：
  段按顺序首尾相接、轨道时长 = 各段之和，段与原片之间的空隙就是删掉的内容（导出时作为 cuts）。
- 游标：轨道上沿始终有一个把手（比缩略图高一截），拖它移动游标；点轨道只选段，
  双击顺便把游标放到那儿；`←` `→` 走 100ms（Shift 1s，刚碰过抓手就微调抓手）。
- 轨道里是 12 帧缩略图（`RecordFilmstrip`）：每帧一条 `-ss … -frames:v 1` 快 seek，
  后台取、取到一张摆一张，取不到就保持纯色；段与段之间留 2px 缝，选中的段描一圈。
- 倍速是 4 个胶囊（0.5 / 1 / 1.5 / 2）+「更多」（其余 5 档）；成品时长实时算在动作栏与画面角标上。
- 键盘：空格 试看 / 暂停、`←` `→` 游标 ±100ms、`S` 分割、Delete 删选中段、Ctrl+Z 撤销、
  Enter 存进采集历史、Esc 先取消选中再关窗。
- 导出：没有删除段（只裁两头 / 只分割）→ `Trim`（所有格式都能剪）；删中间留下两段以上 → `Cut`
  （`VideoCompiler.CutArgs`，只支持 MP4，动图只给两头裁）。「快速（不重编码）」只在
  「没有删除段 + 同格式 MP4 + 1.0x + 不压体积」时可勾。

### 8.1 导出参数

`RecordTrim.ExportArgs`：

- `-ss` / `-to` 必须在 `-i` 之前（源时间），输出侧再给一个 `-t` 收口；
- 音轨一律重编码（切点不在音频包边界）；`1.0x` 全片直接复制字节；导出永远写新文件；
- 预览只是锦上添花：导出 / 另存 / 复制只看 `_canExport`（原片在 + 有片长），`_ready` 只控制「播放」。
  系统缺解码器时只收掉播放并写明原因，窗口不能变死。
- **输出格式跟随源记录**（mp4 / gif / apng / webp）：全区间 1.0x 直接复制字节，不再一律落成 `.mp4`；
  动图走 `RecordTrim.AnimatedExportArgs`——用 `trim` 滤镜在解码后取区间（动图解封装器 seek 之后
  `libwebp_anim` 会一个字节都不写），GIF 走两遍调色板、APNG / WebP 用同族编码器，一律 `-an`。
  登记历史时时长 / 尺寸用 `RecordProbe` 读到的文件事实。
- `MediaElement` 必须 `LoadedBehavior="Manual"` + 设完 `Source` 调一次 `Pause()` 踢开文件
  （只设 Source 不会打开文件；`Pause` 起播又会让之后 `Play` 抛 `NotSupportedException`）。
- **试看从游标起播**：游标在段里就从那儿播（点了轨道中段不该被拽回开头），停在轨道末尾才回开头；
  `SyncPlayhead` 用 `TrimTimeline.TimelineOf` 发现游标进了被删掉的缝，就跳到 `NextPieceStart`，
  预览与成品一致。
- **定位是异步的**：设完 `Position` 立刻 `Play()` 会被 MediaElement 丢掉，于是从头播（「裁剪后试看还是完整视频」）。
  正确顺序是「先 Play 再定位」，或等定位落地再起播。
- **拖抓手 / 拖游标要跟手**：连续设 `Position` 同样会被丢掉，最后停在拖之前的那一帧。拖动中由 `_scrubTimer`
  节流（70 ms）落地，`DragCompleted` 再补一次准的；游标 `_playheadMs` 直接跟着把手 / 抓手走，不等解码。

### 8.2 视频任务底座（`VideoJob` / `VideoCompiler` / `VideoPresets`）

裁剪只是「视频任务」的一种。`VideoJob` 描述「几路输入 → 一个成品」（区间 + 倍速、目标格式、
目标体积、成品尺寸 / 帧率），`VideoCompiler` 是**唯一**把任务翻成 ffmpeg 命令的地方，
`VideoPresets` 管扩展名 ↔ 格式、动图上限、按体积换算码率。`RecordTrimSession` 现在也走它，
所以「裁剪」和将来的「合并 / 转格式 / 压缩」共用一套参数。

- `Kind`：`Trim`（单路取区间）、`Merge`（多路拼接）、`Convert`（全片换格式）、`Cut`（删掉中间几段）。
- **裁剪双口径**：`TrimMode.StreamCopy` = 直接 `-c copy` 剪字节（秒出、画质零损失，切点落在
  关键帧上、起点可能比选区早几秒）；`Precise` = 重编码（切点精确到帧）。剪辑窗口上的
  「快速（不重编码）」只在**同格式 MP4 + 不换速 + 没删中间段**时可选，换速 / 动图 / 换格式自动退回精确。
- 同格式 MP4 裁剪仍是 `RecordTrim.ExportArgs`、同格式动图仍是 `RecordTrim.AnimatedExportArgs`
  （调过很多次才对的两条，原样复用，自检里逐字比对）；新加的只有「换格式」与「合并」。
- 合并：每路先 `scale … force_original_aspect_ratio=decrease` + `pad` + `setsar=1` + 统一 `fps`，
  再 `concat`；**带声音时必须按路交错喂 `[v0][a0][v1][a1]`**（只给 `[v0][v1]` 再声明 `a=1` 会直接失败），
  缺音轨的那几路补 `anullsrc`（长度＝那一路的时长）。合并一律重编码，不赌各路参数一致。
- 按目标体积压：`MB × 8192 ÷ 秒数` 扣掉音轨后写成 `-b:v`（夹 150 kbps–40 Mbps），只对 MP4。
  剪辑窗上的档位是「原始画质 / 压到一半 / 压到 1/4」（`RecordTrim.SizeRatio`），目标 MB 由原片字节数算；
  选了压缩就只能重编码，「快速」自动置灰。
- **分段删除**：轨道上「分割」切段 → 点选 → Delete（`TrimTimeline.RemoveAt`，后面的段接上来），
  导出时 `VideoJob.Cuts` 直接取 `TrimTimeline.DeletedRanges`（轨道空隙的补集），交给
  `RecordTrim.KeepSegments` 取补集（删除段先夹回片长、合并重叠），每段 `trim`/`atrim` +
  `setpts=PTS-STARTPTS`（时间戳归零）后再 `concat`，倍速在拼接后统一 `setpts` / `atempo`。
  只对 MP4（动图不支持），且至少要留下一段——删最后一段直接拦住。
- `Validate()` 只判形状（不读盘），文件在不在问 `MissingInput()`——自检因此不用先造素材。
- **每条录屏条目都要有封面帧**（采集历史的卡片预览）：正常录制的封面是抓帧时留下的第一帧
  （`RecordEngine.Poster`，随 `CreateRecord` 一起落成 `thumbnails/<id>.png`）；只有文件没有内存帧的路径
  （中断恢复 / 裁剪 / 合并 / 转格式）用 `RecordPoster.Grab(ffmpeg, file)` 取第 1 秒那一帧
  （不到 1 秒的片子退回首帧）。取帧失败只是没有封面，不挡收尾。
- **采集历史里合并录屏**：批量菜单第三项「合并视频（N 条）」，只在选中 ≥2 条录屏时可用。
  先按 `RecordProbe` 探每路的时长 / 尺寸 / 音轨 / 帧率，统一到**最大的画布 + 最快的帧率**
  （只缩不放），再走同一套渲染进度窗；成功后台线程里搬进 `captures/records` 并 `Reload()`。
  渲染必须离开 UI 线程（`Task.Run`）：进度窗要能在 UI 线程上刷新、接取消。
- **采集历史里转格式**：录屏卡片的「转成其他格式」子菜单只列「不是现在这个格式」的几种；
  目标是动图时按 15fps、宽度不超过 960。合并 / 转格式共用 `RunVideoTask`（后台跑 + 进度窗 +
  失败清 `.part` + 登记历史 + 刷新列表）。

## 9. 默认值与设置

- 默认值在 `configs/settings.json` 的 `Record` 段（`RecordOptions`，运行期 `AppState.Record`）。
- 设置页改动**只有一条写入口** `RecordSettings.Modify`（克隆 → 改 → `Normalized()` → 刷缓存 → 只写 settings）。
- 「录屏选项…」窗口只改这次录什么，保存时 `CopySettingsFrom(previous)` 把全局字段搬回。
- 换算只在一处：质量 → crf（`RecordOptions.CrfOf`）、清晰度只往下缩（`ScaleFilter`）、
  文件名模板每对花括号是一段日期格式（`FileNameFor`）、进度条（`ProgressBarArgs`）。

## 10. 验证

- `--selftest` 的录屏组（设置归一 / 质量换算 / 清晰度 / 进度条 / 跟随算法 / 恢复白名单 / 磁盘估算 /
  动图裁剪参数 / 剪辑时间轴的切·删·还原·平移 / 缩略图取帧参数 /
  视频任务的裁剪·合并·转格式·分段删除命令行）。
- `tests/RecordFfmpegSmoke`：换 ffmpeg 后跑（真命令：rawvideo / 混音 / GIF / APNG / WebP / 进度条 / 裁剪倍速 /
  残片读时长 / GIF·WebP 裁剪保持格式 / 快速无损裁剪 / 分段删除）。
- `tests/CaptureOverlaySmoke` 的 `record*` / `webcam` / `render` / `recordsettings` 段；
  `wgc` 段用真屏幕量「建会话耗时 / 推帧速度 / 每帧成本 / 对 GDI 的倍数」并跑一遍真 WGC 录制，
  WGC 开不起来（远程桌面等）时打印原因并跳过（回退 GDI 是设计行为）。
- 真机：录音设备切换、摄像头、长录制残片恢复。
